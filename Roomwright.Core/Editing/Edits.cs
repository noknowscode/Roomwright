using System.Collections.Immutable;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Editing;

/// <summary>
/// Pure document operations. Each returns a new <see cref="Project"/>; wall edits come back normalized
/// (junctions split, rooms re-detected), so callers can commit the result directly.
/// </summary>
public static class Edits
{
    private const double Tolerance = 0.004;

    public static Project AddWallChain(Project p, IReadOnlyList<Vec2> points, bool closed)
    {
        if (points.Count < 2)
        {
            return p;
        }
        var walls = p.Walls.ToBuilder();
        var count = closed ? points.Count : points.Count - 1;
        for (var i = 0; i < count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            if (a.DistanceTo(b) >= WallGraph.MinWallLength)
            {
                walls.Add(new Wall(Ids.New("w"), a, b, p.DefaultWallThickness, p.DefaultWallHeight));
            }
        }
        return WallGraph.Normalize(p with { Walls = walls.ToImmutable() });
    }

    public static Project AddRoomRectangle(Project p, Vec2 a, Vec2 b)
    {
        var minX = Math.Min(a.X, b.X);
        var maxX = Math.Max(a.X, b.X);
        var minY = Math.Min(a.Y, b.Y);
        var maxY = Math.Max(a.Y, b.Y);
        if (maxX - minX < 0.3 || maxY - minY < 0.3)
        {
            return p;
        }
        return AddWallChain(p, [new(minX, minY), new(maxX, minY), new(maxX, maxY), new(minX, maxY)], closed: true);
    }

    /// <summary>Moves a wall by a delta with the furniture against it; walls joined at its ends stretch to follow.</summary>
    public static Project MoveWall(Project p, string wallId, Vec2 delta) => Parametric.MoveWall(p, wallId, delta);

    /// <summary>Moves a corner: every wall end at <paramref name="from"/> goes to <paramref name="to"/>.</summary>
    public static Project MoveVertex(Project p, Vec2 from, Vec2 to) =>
        WallGraph.Normalize(MovePoints(p, [(from, to)]));

    /// <summary>Moves points without normalizing: for live previews during a drag.</summary>
    public static Project MovePoints(Project p, IReadOnlyList<(Vec2 From, Vec2 To)> moves)
    {
        Vec2 Map(Vec2 v)
        {
            foreach (var (from, to) in moves)
            {
                if (v.DistanceTo(from) < Tolerance)
                {
                    return to;
                }
            }
            return v;
        }
        var walls = p.Walls.Select(w => w with { A = Map(w.A), B = Map(w.B) })
            .Where(w => w.Length >= WallGraph.MinWallLength)
            .ToImmutableArray();
        return p with { Walls = walls };
    }

    /// <summary>Sets a wall's length by moving its B end along its direction (joined walls follow).</summary>
    public static Project SetWallLength(Project p, string wallId, double length)
    {
        var w = p.FindWall(wallId);
        if (w is null || length < 0.05)
        {
            return p;
        }
        var newB = w.A + w.Direction * length;
        return WallGraph.Normalize(MovePoints(p, [(w.B, newB)]));
    }

    public static Project SetWall(Project p, string wallId, double? thickness = null, double? height = null)
    {
        var w = p.FindWall(wallId);
        if (w is null)
        {
            return p;
        }
        var next = w with
        {
            Thickness = Math.Clamp(thickness ?? w.Thickness, 0.05, 0.6),
            Height = Math.Clamp(height ?? w.Height, 1.8, 6),
        };
        return WallGraph.SyncRooms(p.ReplaceWall(next));
    }

    public static Project DeleteWall(Project p, string wallId) =>
        WallGraph.Normalize(p with
        {
            Walls = p.Walls.RemoveAll(w => w.Id == wallId),
            Openings = p.Openings.RemoveAll(o => o.WallId == wallId),
        });

    public static Project AddOpening(Project p, Opening opening) =>
        WallGraph.Normalize(p with { Openings = p.Openings.Add(opening) });

    public static Project DeleteOpening(Project p, string openingId) =>
        p with { Openings = p.Openings.RemoveAll(o => o.Id == openingId) };

    public static Project DeleteRoom(Project p, string roomId)
    {
        // A room is its bounding walls: remove the ones that bound no other room.
        var plan = PlanModel.For(p);
        var faces = plan.Faces.Where(f => f.RoomId == roomId).Select(f => f.WallId).ToHashSet();
        var shared = plan.Faces.Where(f => f.RoomId is not null && f.RoomId != roomId && faces.Contains(f.WallId)).Select(f => f.WallId).ToHashSet();
        var remove = faces.Except(shared).ToHashSet();
        return WallGraph.Normalize(p with
        {
            Walls = p.Walls.RemoveAll(w => remove.Contains(w.Id)),
            Openings = p.Openings.RemoveAll(o => remove.Contains(o.WallId)),
        });
    }

    /// <summary>A new item at its catalogue size. Surface items sit on whatever surface is under them.</summary>
    public static Item CreateItem(Project p, FurnitureDef def, Vec2 position, double rotation)
    {
        var item = new Item(Ids.New("i"), def.Id, position, rotation, def.Width, def.Depth, def.Height, def.DefaultElevation);
        return item with { Elevation = ElevationAt(p, item, def) };
    }

    public static double ElevationAt(Project p, Item item, FurnitureDef def)
    {
        if (def.Placement != Placement.Surface)
        {
            return def.Placement == Placement.Floor ? 0 : item.Elevation;
        }
        var top = 0.0;
        foreach (var other in p.Items)
        {
            if (other.Id == item.Id || Furniture.Find(other.CatalogId) is not { IsSurface: true })
            {
                continue;
            }
            if (Polygon.Contains(other.Footprint(), item.Position))
            {
                top = Math.Max(top, other.Elevation + other.Height);
            }
        }
        return top > 0 ? top : def.DefaultElevation;
    }

    public static Project AddItem(Project p, Item item) => p with { Items = p.Items.Add(item) };

    public static Project DeleteItem(Project p, string itemId)
    {
        var prefix = $"item:{itemId}:";
        return p with
        {
            Items = p.Items.RemoveAll(i => i.Id == itemId),
            Schemes = p.Schemes.Select(s => s with { Finishes = s.Finishes.RemoveRange(s.Finishes.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))) }).ToImmutableArray(),
        };
    }

    /// <summary>Copies an item beside the original (to its right, or behind it if that overlaps a wall) with its finishes.</summary>
    public static (Project Project, Item Copy) DuplicateItem(Project p, string itemId)
    {
        var item = p.FindItem(itemId) ?? throw new ArgumentException("Unknown item", nameof(itemId));
        var copy = item with { Id = Ids.New("i") };
        var plan = PlanModel.For(p);
        Vec2[] offsets =
        [
            new Vec2(item.Width + 0.1, 0).Rotate(item.RotationRadians),
            new Vec2(-(item.Width + 0.1), 0).Rotate(item.RotationRadians),
            new Vec2(0, -(item.Depth + 0.1)).Rotate(item.RotationRadians),
            new Vec2(0.3, 0.3),
        ];
        foreach (var o in offsets)
        {
            var candidate = copy with { Position = item.Position + o };
            if (!Snapper.OverlapsWalls(candidate, plan) && plan.RoomAt(candidate.Position) is not null)
            {
                copy = candidate;
                break;
            }
            copy = candidate;
        }
        var prefix = $"item:{item.Id}:";
        var schemes = p.Schemes.Select(s =>
        {
            var b = s.Finishes.ToBuilder();
            foreach (var (k, v) in s.Finishes.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal)))
            {
                b[$"item:{copy.Id}:{k[prefix.Length..]}"] = v;
            }
            return s with { Finishes = b.ToImmutable() };
        }).ToImmutableArray();
        return (p with { Items = p.Items.Add(copy), Schemes = schemes }, copy);
    }

    // ── Structure ───────────────────────────────────────────────────────────

    public static Project AddColumn(Project p, Column column) => p with { Columns = p.Columns.Add(column) };

    public static Project DeleteColumn(Project p, string columnId) => p with { Columns = p.Columns.RemoveAll(c => c.Id == columnId) };

    public static Project AddStair(Project p, Stair stair) => p with { Stairs = p.Stairs.Add(stair) };

    public static Project DeleteStair(Project p, string stairId) => p with { Stairs = p.Stairs.RemoveAll(s => s.Id == stairId) };

    /// <summary>Floor-to-floor height under a point: the room's ceiling plus a 250 mm floor build-up above it.</summary>
    public static double FloorToFloor(Project p, Vec2 at) =>
        (PlanModel.For(p).RoomAt(at)?.Info.CeilingHeight ?? p.DefaultWallHeight) + 0.25;

    /// <summary>
    /// A straight flight sized to sit inside the comfortable band: risers no taller than 185 mm and a
    /// 260 mm going, which gives 2R+G inside 600–650 mm for any floor-to-floor height from 2.4 m to 4 m.
    /// </summary>
    public static Stair CreateStair(Project p, Vec2 position, double rotation)
    {
        var rise = FloorToFloor(p, position);
        var risers = Math.Clamp((int)Math.Ceiling(rise / 0.185 - 1e-9), 3, 24);
        return new Stair(Ids.New("s"), position, rotation, 0.9, (risers - 1) * 0.26, risers, Math.Round(rise, 3));
    }

    /// <summary>Sets a stair's length with its foot held in place, so dragging the top end grows the flight upward.</summary>
    public static Stair StretchStair(Stair stair, double length)
    {
        length = Math.Clamp(length, 0.5, 12);
        var start = stair.Start;
        return stair with { Length = length, Position = start + stair.Travel * (length / 2) };
    }

    public static Project RotateItem(Project p, string itemId, double degrees)
    {
        var item = p.FindItem(itemId);
        return item is null ? p : p.ReplaceItem(item with { Rotation = Snapper.NormalizeDegrees(item.Rotation + degrees) });
    }

    public static Project SetFinish(Project p, string key, string materialId) =>
        p.WithScheme(p.ActiveScheme.WithFinish(key, materialId));

    public static Project SetAtmosphere(Project p, Atmosphere atmosphere) =>
        p.WithScheme(p.ActiveScheme with { Atmosphere = atmosphere });

    /// <summary>Copies the active scheme under a new letter and makes it active.</summary>
    public static Project DuplicateScheme(Project p)
    {
        var letter = (char)('A' + p.Schemes.Length);
        var copy = p.ActiveScheme with { Id = Ids.New("scheme"), Name = $"Scheme {letter}" };
        return p with { Schemes = p.Schemes.Add(copy), ActiveSchemeId = copy.Id };
    }

    public static Project DeleteScheme(Project p, string schemeId)
    {
        if (p.Schemes.Length <= 1)
        {
            return p;
        }
        var schemes = p.Schemes.RemoveAll(s => s.Id == schemeId);
        return p with { Schemes = schemes, ActiveSchemeId = p.ActiveSchemeId == schemeId ? schemes[0].Id : p.ActiveSchemeId };
    }

    /// <summary>Material currently on a finish key in the active scheme: its own choice, then its style's, then the catalogue default.</summary>
    public static string FinishOf(Project p, string key, string fallback) => InteriorStyles.Resolve(p, p.ActiveScheme, key, fallback);

    /// <summary>
    /// Puts the active scheme on an interior style. The scheme's own finishes are cleared so the style shows
    /// everywhere, and the scheme takes the style's name (numbered if another scheme has it). Light is left alone.
    /// </summary>
    public static Project ApplyStyle(Project p, string styleId)
    {
        var style = InteriorStyles.Find(styleId) ?? throw new ArgumentException($"Unknown interior style '{styleId}'.", nameof(styleId));
        var scheme = p.ActiveScheme;
        var taken = p.Schemes.Where(s => s.Id != scheme.Id).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = style.Name;
        for (var n = 2; taken.Contains(name); n++)
        {
            name = $"{style.Name} {n}";
        }
        return p.WithScheme(scheme with { Style = style.Id, Name = name, Finishes = ImmutableDictionary<string, string>.Empty });
    }
}
