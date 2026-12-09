using System.Collections.Immutable;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Editing;

public enum RoomAxis { Width, Depth }

/// <summary>
/// A rectangular room's clear size. Width runs along the room's side nearest the plan's X axis, depth
/// across it. A lock names why that size can't change (both of its walls are structural); null when it can.
/// </summary>
public sealed record RoomSize(double Width, double Depth, string? WidthLock, string? DepthLock);

/// <summary>
/// Parametric edits: a room's width and depth, and the rule both they and wall drags share. A wall that
/// moves takes with it the furniture standing against it (within <see cref="HugDistance"/> of a face), what
/// stands on that furniture, and the openings it holds; walls joined to it stretch, and their openings stay
/// where they were.
/// </summary>
public static class Parametric
{
    /// <summary>How close a piece must stand to a wall's face to move with it.</summary>
    public const double HugDistance = 0.05;

    /// <summary>The smallest clear width or depth a room can be set to.</summary>
    public const double MinRoomSize = 0.6;

    /// <summary>The shortest a joined wall may become when a room shrinks.</summary>
    private const double MinJoinedWall = 0.3;

    private const double Tolerance = 0.004;

    // ── The shared rule ─────────────────────────────────────────────────────

    /// <summary>Pieces standing against any of the walls, and the pieces standing on those.</summary>
    public static IReadOnlyList<string> HuggingItems(Project p, IReadOnlyCollection<Wall> walls)
    {
        var hugging = new List<Item>();
        foreach (var item in p.Items)
        {
            if (Furniture.Find(item.CatalogId) is not { Placement: Placement.Floor or Placement.Wall } def || def.Id == "rug")
            {
                continue;
            }
            var footprint = item.Footprint();
            if (walls.Any(w => footprint.Min(v => Segment.Distance(w.A, w.B, v)) - w.Thickness / 2 <= HugDistance))
            {
                hugging.Add(item);
            }
        }
        var ids = hugging.Select(i => i.Id).ToList();
        foreach (var item in p.Items)
        {
            if (Furniture.Find(item.CatalogId) is { Placement: Placement.Surface } && hugging.Any(h => Polygon.Contains(h.Footprint(), item.Position)))
            {
                ids.Add(item.Id);
            }
        }
        return ids;
    }

    /// <summary>
    /// Moves wall ends (walls joined at them stretch) and the listed items by <paramref name="delta"/>, keeps
    /// openings on stretched walls where they stood, and re-anchors rooms so each keeps its name and use.
    /// Not normalized: previews call it every frame; commits normalize the result.
    /// </summary>
    public static Project Stretch(Project p, IReadOnlyList<(Vec2 From, Vec2 To)> moves, IReadOnlyCollection<string> items, Vec2 delta)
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

        var before = p.Walls.ToDictionary(w => w.Id);
        var walls = p.Walls.Select(w => w with { A = Map(w.A), B = Map(w.B) }).Where(w => w.Length >= WallGraph.MinWallLength).ToImmutableArray();
        var after = walls.ToDictionary(w => w.Id);

        var openings = p.Openings.Select(o =>
        {
            if (!before.TryGetValue(o.WallId, out var old) || !after.TryGetValue(o.WallId, out var now) || (old.A == now.A && old.B == now.B))
            {
                return o;
            }
            // Keep the opening where it stood, projected onto the wall's new line, and inside the wall.
            var at = Vec2.Dot(old.PointAt(o.Offset) - now.A, now.Direction);
            var half = Math.Min(o.Width / 2, now.Length / 2);
            return o with { Offset = Math.Clamp(at, half, now.Length - half) };
        }).ToImmutableArray();

        var moved = items as ISet<string> ?? items.ToHashSet();
        var placed = p.Items.Select(i => moved.Contains(i.Id) ? i with { Position = i.Position + delta } : i).ToImmutableArray();

        // A room's anchor goes to the middle of its stretched shape, so a room that shrinks past its old
        // anchor keeps its identity when the plan is rebuilt.
        var plan = PlanModel.For(p);
        var rooms = p.Rooms.Select(r =>
        {
            if (plan.FindRoom(r.Id) is not { } shape)
            {
                return r;
            }
            var stretched = shape.Polygon.Select(Map).ToArray();
            return Math.Sign(Polygon.SignedArea(stretched)) == Math.Sign(Polygon.SignedArea(shape.Polygon)) && Math.Abs(Polygon.SignedArea(stretched)) > 0.01
                ? r with { Anchor = Polygon.InteriorPoint(stretched) }
                : r;
        }).ToImmutableArray();

        return p with { Walls = walls, Openings = openings, Items = placed, Rooms = rooms };
    }

    /// <summary>Moves one wall by <paramref name="delta"/> with the furniture against it; joined walls stretch.</summary>
    public static Project MoveWall(Project p, string wallId, Vec2 delta)
    {
        if (p.FindWall(wallId) is not { } wall || delta.Length < 1e-9)
        {
            return p;
        }
        return WallGraph.Normalize(Stretch(p, [(wall.A, wall.A + delta), (wall.B, wall.B + delta)], HuggingItems(p, [wall]), delta));
    }

    // ── Rooms ───────────────────────────────────────────────────────────────

    /// <summary>One side of a rectangular room: its outward normal, where it lies along it, and the straight wall line it belongs to.</summary>
    private sealed record Side(Vec2 Outward, double At, double Thickness, IReadOnlyList<Wall> Line)
    {
        public bool Structural => Line.Any(w => w.Structural);
    }

    private sealed record Frame(Side Left, Side Right, Side Front, Side Back)
    {
        public double Width => Right.At + Left.At - Right.Thickness / 2 - Left.Thickness / 2;
        public double Depth => Back.At + Front.At - Back.Thickness / 2 - Front.Thickness / 2;
    }

    /// <summary>The clear width and depth of a rectangular room; null for any other shape.</summary>
    public static RoomSize? MeasureRoom(Project p, string roomId)
    {
        if (FrameOf(p, roomId) is not { } f)
        {
            return null;
        }
        const string Locked = "Both walls are structural";
        return new RoomSize(f.Width, f.Depth,
            f.Left.Structural && f.Right.Structural ? Locked : null,
            f.Front.Structural && f.Back.Structural ? Locked : null);
    }

    /// <summary>
    /// Sets a rectangular room's clear width or depth by moving one side: the far side (east or south), or
    /// the near one when the far side is structural. The whole straight wall line moves, so the rooms along
    /// it stretch too. Returns the project unchanged and a reason when the change can't be made.
    /// </summary>
    public static (Project Project, string? Problem) ResizeRoom(Project p, string roomId, RoomAxis axis, double size)
    {
        if (FrameOf(p, roomId) is not { } f)
        {
            return (p, "Only rectangular rooms have a width and depth");
        }
        var (near, far, current) = axis == RoomAxis.Width ? (f.Left, f.Right, f.Width) : (f.Front, f.Back, f.Depth);
        size = Math.Max(size, MinRoomSize);
        var change = size - current;
        if (Math.Abs(change) < 1e-4)
        {
            return (p, null);
        }
        if (near.Structural && far.Structural)
        {
            return (p, "Both walls are structural, so this room can't change " + (axis == RoomAxis.Width ? "width" : "depth"));
        }
        var side = far.Structural ? near : far;
        var delta = side.Outward * change;

        var points = side.Line.SelectMany(w => new[] { w.A, w.B }).Distinct().ToList();
        var moves = points.Select(v => (v, v + delta)).ToList();

        // A joined wall that would shrink to nothing or turn back on itself means a neighbour would close up.
        bool OnLine(Vec2 v) => points.Any(q => q.DistanceTo(v) < Tolerance);
        foreach (var w in p.Walls.Where(w => OnLine(w.A) != OnLine(w.B)))
        {
            var a = OnLine(w.A) ? w.A + delta : w.A;
            var b = OnLine(w.B) ? w.B + delta : w.B;
            if (a.DistanceTo(b) < MinJoinedWall || Vec2.Dot(b - a, w.B - w.A) <= 0)
            {
                return (p, "Not enough room: the space next to it would close up");
            }
        }

        var stretched = Stretch(p, moves, HuggingItems(p, side.Line.ToList()), delta);
        return (WallGraph.Normalize(stretched), null);
    }

    private static Frame? FrameOf(Project p, string roomId)
    {
        if (PlanModel.For(p).FindRoom(roomId) is not { } shape)
        {
            return null;
        }
        var poly = WithoutStraightCorners(shape.Polygon);
        if (poly.Count != 4)
        {
            return null;
        }
        for (var i = 0; i < 4; i++)
        {
            var e1 = (poly[(i + 1) % 4] - poly[i]).Normalized();
            var e2 = (poly[(i + 2) % 4] - poly[(i + 1) % 4]).Normalized();
            if (Math.Abs(Vec2.Dot(e1, e2)) > 0.01)
            {
                return null;
            }
        }

        // Width runs along the edge closest to the plan's X axis, pointing east; depth points south.
        var edge = Enumerable.Range(0, 4).Select(i => (poly[(i + 1) % 4] - poly[i]).Normalized()).MaxBy(d => Math.Abs(d.X));
        var u = edge.X < 0 ? edge * -1 : edge;
        var v = new Vec2(-u.Y, u.X);
        if (v.Y < 0)
        {
            v *= -1;
        }
        var center = poly.Aggregate(Vec2.Zero, (a, b) => a + b) / 4;

        Side? SideAt(Vec2 outward)
        {
            // The corners on this side, and the walls along the line through them.
            var at = poly.Max(q => Vec2.Dot(q - center, outward));
            var corners = poly.Where(q => Math.Abs(Vec2.Dot(q - center, outward) - at) < Tolerance).ToList();
            if (corners.Count != 2)
            {
                return null;
            }
            bool OnSideLine(Vec2 q) => Math.Abs(Vec2.Dot(q - center, outward) - at) < Tolerance;
            var along = (corners[1] - corners[0]).Normalized();
            var (lo, hi) = (Math.Min(Vec2.Dot(corners[0], along), Vec2.Dot(corners[1], along)), Math.Max(Vec2.Dot(corners[0], along), Vec2.Dot(corners[1], along)));
            var onLine = p.Walls.Where(w => OnSideLine(w.A) && OnSideLine(w.B)).ToList();
            var own = onLine.Where(w => Math.Max(Vec2.Dot(w.A, along), Vec2.Dot(w.B, along)) > lo + Tolerance && Math.Min(Vec2.Dot(w.A, along), Vec2.Dot(w.B, along)) < hi - Tolerance).ToList();
            if (own.Count == 0)
            {
                return null;
            }
            // The straight line of walls this side belongs to: collinear walls joined end to end.
            var line = new List<Wall>(own);
            var grew = true;
            while (grew)
            {
                grew = false;
                foreach (var w in onLine.Except(line).ToList())
                {
                    if (line.Any(l => l.A.DistanceTo(w.A) < Tolerance || l.A.DistanceTo(w.B) < Tolerance || l.B.DistanceTo(w.A) < Tolerance || l.B.DistanceTo(w.B) < Tolerance))
                    {
                        line.Add(w);
                        grew = true;
                    }
                }
            }
            return new Side(outward, at, own.Max(w => w.Thickness), line);
        }

        return SideAt(u * -1) is { } left && SideAt(u) is { } right && SideAt(v * -1) is { } front && SideAt(v) is { } back
            ? new Frame(left, right, front, back)
            : null;
    }

    private static List<Vec2> WithoutStraightCorners(IReadOnlyList<Vec2> poly)
    {
        var result = new List<Vec2>();
        for (var i = 0; i < poly.Count; i++)
        {
            var prev = poly[(i + poly.Count - 1) % poly.Count];
            var next = poly[(i + 1) % poly.Count];
            var a = (poly[i] - prev).Normalized();
            var b = (next - poly[i]).Normalized();
            if (Math.Abs(a.X * b.Y - a.Y * b.X) > 1e-4 || Vec2.Dot(a, b) < 0)
            {
                result.Add(poly[i]);
            }
        }
        return result;
    }
}
