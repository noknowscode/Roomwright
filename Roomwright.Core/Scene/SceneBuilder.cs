using System.Runtime.CompilerServices;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Scene;

/// <summary>A spherical lamp the renderer samples directly.</summary>
public readonly record struct SphereLight(Vec3 Center, double Radius, Vec3 Radiance);

/// <summary>An exterior window or doorway: the renderer samples sky light through it.</summary>
public readonly record struct Portal(Vec3 Center, Vec3 HalfU, Vec3 HalfV, Vec3 Normal, double Area);

/// <summary>
/// Everything the renderers need, built from a project and its active scheme: primitives with
/// finishes resolved, lamps, sky portals, rooms for finish lookup, and the daylight model.
/// </summary>
public sealed class RenderScene
{
    private static readonly ConditionalWeakTable<Project, RenderScene> Cache = new();

    public required Project Project { get; init; }
    public required IReadOnlyList<Prim> Prims { get; init; }
    public required Bvh Bvh { get; init; }
    public required GroundPrim Ground { get; init; }
    public required IReadOnlyList<SphereLight> Lights { get; init; }
    public required IReadOnlyList<Portal> Portals { get; init; }
    public required IReadOnlyList<(string Id, Vec2[] Polygon, int WallMaterial)> Rooms { get; init; }
    public required SunSky Sky { get; init; }
    public required IReadOnlyList<Entity> Entities { get; init; }
    public int ExteriorMaterial { get; init; }

    public static RenderScene For(Project project) => Cache.GetValue(project, SceneBuilder.Build);

    /// <summary>Index of the room containing a plan point, or −1 outside.</summary>
    public int RoomIndexAt(double x, double z)
    {
        var p = new Vec2(x, z);
        for (var i = 0; i < Rooms.Count; i++)
        {
            if (Polygon.Contains(Rooms[i].Polygon, p))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>The material index of a wall surface at a hit, from the room on that side.</summary>
    public int WallMaterialAt(Vec3 point, Vec3 normal)
    {
        var probe = point + normal * 0.06;
        var r = RoomIndexAt(probe.X, probe.Z);
        return r >= 0 ? Rooms[r].WallMaterial : ExteriorMaterial;
    }

    public bool Trace(in Ray ray, double tMax, out Hit hit)
    {
        hit = default;
        var found = Bvh.Intersect(ray, 1e-4, ref tMax, ref hit);
        if (Ground.Intersect(ray, 1e-4, ref tMax, ref hit))
        {
            found = true;
        }
        return found;
    }

    /// <summary>True when something opaque lies between the origin and distance <paramref name="tMax"/>.</summary>
    public bool Occluded(in Ray ray, double tMax)
    {
        if (ray.Dir.Y < 0)
        {
            Hit hit = default;
            var t = tMax;
            if (Ground.Intersect(ray, 1e-4, ref t, ref hit))
            {
                return true;
            }
        }
        return Bvh.Occluded(ray, 1e-4, tMax);
    }

    /// <summary>Picks the entity under a ray (3D selection).</summary>
    public Entity? Pick(in Ray ray, Func<Entity, bool>? filter = null)
    {
        var tMax = double.MaxValue;
        Hit hit = default;
        var origin = ray;
        for (var guard = 0; guard < 8; guard++)
        {
            hit = default;
            tMax = double.MaxValue;
            if (!Bvh.Intersect(origin, 1e-4, ref tMax, ref hit, p => p.Surface.Kind is SurfaceKind.Ceiling))
            {
                return null;
            }
            var idx = hit.Prim.Surface.Entity;
            if (idx >= 0 && (filter is null || filter(Entities[idx])))
            {
                return Entities[idx];
            }
            origin = new Ray(hit.Point + ray.Dir * 1e-3, ray.Dir);
        }
        return null;
    }
}

/// <summary>
/// Options for a cutaway build: walls in <see cref="CutWalls"/> (and their openings) are cut down to
/// <see cref="CutHeight"/>, the way a dollhouse view lowers the walls between the camera and the room, and
/// walls in <see cref="HalfWalls"/> to <see cref="HalfHeight"/>.
/// </summary>
public sealed record SceneOptions(IReadOnlySet<string> CutWalls, double CutHeight = 0.25, bool Ceilings = true, IReadOnlySet<string>? HiddenItems = null,
    IReadOnlySet<string>? HalfWalls = null, double HalfHeight = 1.2)
{
    public static SceneOptions Full { get; } = new(new HashSet<string>());
}

public static class SceneBuilder
{
    public static RenderScene Build(Project project) => Build(project, SceneOptions.Full);

    public static RenderScene Build(Project project, SceneOptions options)
    {
        var cap = double.MaxValue;
        var plan = PlanModel.For(project);
        var scheme = project.ActiveScheme;
        var atmosphere = scheme.Atmosphere;
        var prims = new List<Prim>();
        var lights = new List<SphereLight>();
        var portals = new List<Portal>();
        var entities = new List<Entity>();
        var entityIndex = new Dictionary<(EntityKind, string), int>();

        int EntityOf(EntityKind kind, string id)
        {
            if (!entityIndex.TryGetValue((kind, id), out var i))
            {
                i = entities.Count;
                entities.Add(new Entity(kind, id));
                entityIndex[(kind, id)] = i;
            }
            return i;
        }

        string Finish(string key, string fallback) => InteriorStyles.Resolve(project, scheme, key, fallback);

        var frameMat = Materials.IndexOf(Finish(Scheme.FrameKey, Materials.DefaultFrame));
        var doorMat = Materials.IndexOf(Finish(Scheme.DoorKey, Materials.DefaultDoor));
        var fabric = new Fabric(prims, plan) { TrimMaterial = doorMat, FrameMaterial = frameMat, GlassMaterial = Materials.IndexOf("glass") };

        // Rooms: floors with their seams, and ceilings. A stair going down cuts its well through the floor.
        var wells = project.Stairs.Where(st => st.GoesDown).Select(Fabric.WellOf).ToArray();
        var rooms = new List<(string, Vec2[], int)>();
        foreach (var r in plan.Rooms)
        {
            var e = EntityOf(EntityKind.Room, r.Info.Id);
            var floorId = Finish(Scheme.RoomFloorKey(r.Info.Id), Materials.DefaultFloor);
            var floorMat = Materials.IndexOf(floorId);
            var wallMat = Materials.IndexOf(Finish(Scheme.RoomWallsKey(r.Info.Id), Materials.DefaultWalls));
            rooms.Add((r.Info.Id, r.Polygon, wallMat));
            var floor = new FlatPolyPrim(r.Polygon, 0, true)
            {
                Surface = new Surface { Material = floorMat, Kind = SurfaceKind.Floor, Uv = UvMode.Plan, Entity = e },
                Holes = wells.Where(w => Overlaps(w, r.Polygon)).ToArray(),
            };
            prims.Add(floor);
            fabric.FloorSeams(floor, Materials.Get(floorId));
            if (options.Ceilings)
            {
                prims.Add(new FlatPolyPrim(r.Polygon, r.Info.CeilingHeight, false)
                {
                    Surface = new Surface { Material = Materials.IndexOf("ceiling"), Kind = SurfaceKind.Ceiling, Uv = UvMode.Plan, Entity = e },
                });
            }
        }

        // Walls, cut around their openings.
        foreach (var w in project.Walls)
        {
            if (!plan.Footprints.TryGetValue(w.Id, out var quad))
            {
                continue;
            }
            var e = EntityOf(EntityKind.Wall, w.Id);
            cap = options.CutWalls.Contains(w.Id) ? options.CutHeight
                : options.HalfWalls?.Contains(w.Id) == true ? options.HalfHeight
                : double.MaxValue;
            fabric.Cap = cap;
            Surface WallSurface() => new() { Kind = SurfaceKind.Wall, Uv = UvMode.WallAlong, WallOrigin = w.A, WallDir = w.Direction, Entity = e };

            var openings = plan.Openings.Where(o => o.Wall.Id == w.Id).OrderBy(o => o.Opening.Offset).ToList();
            var cursor = 0.0;
            foreach (var os in openings)
            {
                var o = os.Opening;
                var s0 = Math.Max(cursor, o.Offset - o.Width / 2);
                var s1 = Math.Min(w.Length, o.Offset + o.Width / 2);
                if (s0 > cursor + 1e-4)
                {
                    Cut(WallFootprints.Slice(w, quad, cursor, s0), 0, w.Height, WallSurface());
                }
                var column = WallFootprints.Slice(w, quad, s0, s1);
                // Under a window the wall stops at the stool, which runs through the wall's thickness.
                var under = o.Kind == OpeningKind.Window && o.Sill > Fabric.StoolThickness + 0.01 ? o.Sill - Fabric.StoolThickness : o.Sill;
                if (under > 0.005)
                {
                    Cut(column, 0, Math.Min(under, w.Height), WallSurface());
                }
                var head = o.Sill + o.Height;
                if (ArchShape.Of(o) is { } arch)
                {
                    // Over an arch the wall comes down in strips that follow the curve. Each stops at the higher
                    // end of its stretch of the curve, so none hangs into the opening; the arched lining and
                    // architraves cover the steps.
                    var start = o.Offset - o.Width / 2;
                    var xs = arch.Angles(Fabric.ArchStep).Select(a => arch.At(a).X).ToArray();
                    for (var k = 0; k + 1 < xs.Length; k++)
                    {
                        var a = Math.Max(s0, start + xs[k]);
                        var b = Math.Min(s1, start + xs[k + 1]);
                        var bottom = xs[k] <= arch.CenterX && xs[k + 1] >= arch.CenterX ? arch.Crown : Math.Max(arch.SoffitAt(xs[k]), arch.SoffitAt(xs[k + 1]));
                        if (b - a > 1e-4 && bottom < w.Height - 0.005 && Cut(WallFootprints.Slice(w, quad, a, b), bottom, w.Height, WallSurface()) is { } strip)
                        {
                            strip.UndersideHidden = true;
                        }
                    }
                }
                else if (head < w.Height - 0.005)
                {
                    Cut(column, head, w.Height, WallSurface());
                }
                AddOpening(os, s0, s1);
                cursor = Math.Max(cursor, s1);
            }
            if (cursor < w.Length - 1e-4)
            {
                Cut(WallFootprints.Slice(w, quad, cursor, w.Length), 0, w.Height, WallSurface());
            }
        }

        cap = double.MaxValue;
        fabric.Cap = cap;

        // Skirting round every room, stopped at doorways, stairs, columns and the pieces that stand in it.
        var standing = project.Items
            .Where(i => options.HiddenItems?.Contains(i.Id) != true && i.Elevation < Fabric.SkirtingHeight && i.Elevation + i.Height > Fabric.SkirtingHeight)
            .Select(i => i.Footprint())
            .ToList();
        foreach (var r in plan.Rooms)
        {
            fabric.Skirting(r, w => EntityOf(EntityKind.Wall, w.Id), standing);
        }

        PrismPrim? Cut(Vec2[] polygon, double y0, double y1, Surface surface) =>
            y0 < cap ? AddPrism(prims, polygon, y0, Math.Min(y1, cap), surface) : null;

        void AddOpening(OpeningShape os, double s0, double s1)
        {
            var o = os.Opening;
            var w = os.Wall;
            var e = EntityOf(EntityKind.Opening, o.Id);
            var d = w.Direction;
            var n = w.Normal;
            var top = Math.Min(w.Height, o.Sill + o.Height);

            if (o.Kind == OpeningKind.Window)
            {
                fabric.Window(os, s0, s1, e);
            }
            else
            {
                fabric.Doorway(os, s0, s1, e);
            }

            if (os.IsExterior && plan.Rooms.Count > 0)
            {
                var c = w.PointAt(o.Offset);
                var width = s1 - s0;
                var height = top - o.Sill;
                portals.Add(new Portal(
                    new Vec3(c.X, o.Sill + height / 2, c.Y),
                    new Vec3(d.X, 0, d.Y) * (width / 2),
                    new Vec3(0, height / 2, 0),
                    new Vec3(n.X, 0, n.Y),
                    width * height));
            }
        }

        // Structure: columns rise to the ceiling in the room's wall finish on a painted plinth; a stair is
        // a flight with painted risers and treads in the room's floor finish, stopping at the ceiling
        // (the floor above isn't modelled).
        double CeilingAt(Vec2 p) => plan.RoomAt(p)?.Info.CeilingHeight ?? project.DefaultWallHeight;
        foreach (var col in project.Columns)
        {
            var room = plan.RoomAt(col.Position);
            var mat = Materials.IndexOf(room is null ? Materials.DefaultWalls : Finish(Scheme.RoomWallsKey(room.Info.Id), Materials.DefaultWalls));
            fabric.Column(col, CeilingAt(col.Position), mat, EntityOf(EntityKind.Column, col.Id));
        }
        foreach (var st in project.Stairs)
        {
            var room = plan.RoomAt(st.Position);
            var mat = Materials.IndexOf(room is null ? Materials.DefaultFloor : Finish(Scheme.RoomFloorKey(room.Info.Id), Materials.DefaultFloor));
            fabric.Stair(st, CeilingAt(st.Position), mat, EntityOf(EntityKind.Stair, st.Id));
        }

        // Furniture.
        var lampColor = Vec3.Lerp(new Vec3(1.0, 0.95, 0.88), new Vec3(1.0, 0.78, 0.55), atmosphere.LampWarmth);
        foreach (var item in project.Items)
        {
            var def = Furniture.Find(item.CatalogId);
            if (def is null || options.HiddenItems?.Contains(item.Id) == true)
            {
                continue;
            }
            var e = EntityOf(EntityKind.Item, item.Id);
            var elevation = ItemElevation(item, def, plan);
            var parts = def.Build(item.Width, item.Depth, item.Height);
            var power = def.LightPower * atmosphere.LampIntensity * (atmosphere.LampsOn ? 1 : 0);
            Prim? host = null;
            Vec3 World(Vec3 local)
            {
                var plan2 = item.LocalToPlan(new Vec2(local.X, local.Z));
                return new Vec3(plan2.X, elevation + local.Y, plan2.Y);
            }
            foreach (var part in parts)
            {
                if (part.Kind is PartKind.Line or PartKind.Dot)
                {
                    // A mark rides the solid drawn just before it.
                    host?.AddMark(part.Kind == PartKind.Dot
                        ? new SurfaceMark(World(part.Center), World(part.Center), MarkKind.Dot)
                        : new SurfaceMark(World(part.Min), World(part.Max), part.Flags.HasFlag(PartFlags.Faint) ? MarkKind.Faint : MarkKind.Line));
                    continue;
                }
                var slot = def.Slots.FirstOrDefault(s => s.Name == part.Slot);
                var matId = slot is null ? "shade" : slot.Editable ? InteriorStyles.ResolveSlot(scheme, item, slot) : slot.DefaultMaterial;
                var surface = new Surface
                {
                    Material = Materials.IndexOf(matId),
                    Kind = part.Flags.HasFlag(PartFlags.Shade) ? SurfaceKind.Shade : SurfaceKind.Solid,
                    Uv = UvMode.Box,
                    Entity = e,
                    Slot = part.Slot,
                    HasTint = part.Tint.HasValue,
                    Tint = part.Tint ?? Vec3.One,
                };
                if (matId == "glass")
                {
                    // Screens and panes: the preview washes them, the tracer refracts them.
                    surface.Kind = SurfaceKind.Glass;
                }
                if (surface.Kind == SurfaceKind.Shade)
                {
                    surface.Material = Materials.IndexOf("shade");
                    surface.Emission = lampColor * (0.55 * power);
                }

                switch (part.Kind)
                {
                    case PartKind.Box when part.Roll != 0:
                    {
                        // A tilted box (a leg of an arched moulding) is an oriented box. Legs that meet end to end
                        // are joined, so no end face or ink crosses the moulding at the joint.
                        var (rs, rc) = Math.SinCos(part.Roll);
                        var (ts, tc) = Math.SinCos(part.Turn);
                        var c = World(part.Center);
                        Vec3 Dir(double x, double y) => World(part.Center + new Vec3(x * tc, y, x * ts)) - c;
                        var bar = new BoxPrim(c, Dir(rc, rs), Dir(-rs, rc), (part.Max - part.Min) * 0.5) { Surface = surface };
                        prims.Add(bar);
                        if (host is BoxPrim before && before.Surface.Slot == part.Slot)
                        {
                            var end = before.Center + before.Axes[0] * before.Half.X;
                            var start = bar.Center - bar.Axes[0] * bar.Half.X;
                            if ((end - start).Length <= before.Half.Y + bar.Half.Y + 1e-6)
                            {
                                before.JoinEnd = true;
                                bar.JoinStart = true;
                            }
                        }
                        host = bar;
                        break;
                    }
                    case PartKind.Box or PartKind.Wedge:
                    {
                        var local = part.PlanCorners();
                        host = AddPrism(prims, local.Select(item.LocalToPlan).ToArray(), elevation + part.Min.Y, elevation + part.Max.Y, surface);
                        break;
                    }
                    case PartKind.Cylinder:
                    {
                        var c = new Vec2((part.Min.X + part.Max.X) / 2, (part.Min.Z + part.Max.Z) / 2);
                        var rx = (part.Max.X - part.Min.X) / 2;
                        var rz = (part.Max.Z - part.Min.Z) / 2;
                        var pts = new Vec2[part.Sides];
                        for (var i = 0; i < part.Sides; i++)
                        {
                            var a = (i + 0.5) * 2 * Math.PI / part.Sides;
                            pts[i] = item.LocalToPlan(new Vec2(c.X + Math.Cos(a) * rx, c.Y + Math.Sin(a) * rz));
                        }
                        host = AddPrism(prims, pts, elevation + part.Min.Y, elevation + part.Max.Y, surface);
                        break;
                    }
                    case PartKind.Sphere:
                    {
                        var c = item.LocalToPlan(new Vec2(part.Center.X, part.Center.Z));
                        host = new SpherePrim(new Vec3(c.X, elevation + part.Center.Y, c.Y), part.Radius) { Surface = surface };
                        prims.Add(host);
                        break;
                    }
                    case PartKind.Bulb:
                    {
                        host = null;
                        var c = item.LocalToPlan(new Vec2(part.Center.X, part.Center.Z));
                        var center = new Vec3(c.X, elevation + part.Center.Y, c.Y);
                        var r = part.Radius;
                        // Flux stays constant as the bulb's radius changes: radiance ∝ power / r².
                        var radiance = lampColor * (0.33 * power / (r * r));
                        if (power > 0)
                        {
                            lights.Add(new SphereLight(center, r, radiance));
                        }
                        if (part.Flags.HasFlag(PartFlags.Visible))
                        {
                            prims.Add(new SpherePrim(center, r)
                            {
                                Surface = new Surface
                                {
                                    Material = Materials.IndexOf("shade"),
                                    Kind = SurfaceKind.Emitter,
                                    Uv = UvMode.Box,
                                    Entity = e,
                                    Emission = power > 0 ? radiance : Vec3.Zero,
                                },
                            });
                        }
                        break;
                    }
                }
                if (part.Flags.HasFlag(PartFlags.Detail) && host is not null)
                {
                    host.PreviewOnly = true;
                }
            }
        }

        return new RenderScene
        {
            Project = project,
            Prims = prims,
            // Detail parts are for the preview: the tracer and picking work on the solids that matter.
            Bvh = new Bvh(prims.Where(p => !p.PreviewOnly)),
            Ground = new GroundPrim { Surface = new Surface { Material = Materials.IndexOf("ground"), Kind = SurfaceKind.Ground, Uv = UvMode.Plan }, Holes = wells },
            Lights = lights,
            Portals = portals,
            Rooms = rooms,
            Sky = new SunSky(atmosphere),
            Entities = entities,
            ExteriorMaterial = Materials.IndexOf("exterior"),
        };
    }

    /// <summary>Whether a stairwell reaches into a room: their bounds meet and one has a corner in the other.</summary>
    private static bool Overlaps(Vec2[] well, Vec2[] room)
    {
        var (ax0, ay0, ax1, ay1) = Polygon.Bounds(well);
        var (bx0, by0, bx1, by1) = Polygon.Bounds(room);
        if (ax1 < bx0 || bx1 < ax0 || ay1 < by0 || by1 < ay0)
        {
            return false;
        }
        return well.Any(v => Polygon.Contains(room, v)) || room.Any(v => Polygon.Contains(well, v))
            || Polygon.Contains(room, Polygon.Average(well));
    }

    /// <summary>
    /// The height an item sits at: ceiling fixtures hang from their room's ceiling, everything else
    /// uses the stored elevation.
    /// </summary>
    public static double ItemElevation(Item item, FurnitureDef def, PlanModel plan)
    {
        if (def.Placement == Placement.Ceiling)
        {
            var room = plan.RoomAt(item.Position);
            var ceiling = room?.Info.CeilingHeight ?? plan.Project.DefaultWallHeight;
            return Math.Max(0, ceiling - item.Height);
        }
        return item.Elevation;
    }

    internal static PrismPrim? AddPrism(List<Prim> prims, Vec2[] polygon, double y0, double y1, Surface surface)
    {
        if (y1 - y0 < 1e-4)
        {
            return null;
        }
        var ccw = Polygon.ToCounterClockwise(polygon);
        if (!Polygon.IsConvex(ccw))
        {
            // Defensive: a degenerate mitre. Use the convex hull's bounding rectangle instead of failing.
            var (minX, minY, maxX, maxY) = Polygon.Bounds(ccw);
            ccw = Polygon.Rectangle(minX, minY, maxX, maxY);
        }
        var prism = new PrismPrim(ccw, y0, y1) { Surface = surface };
        prims.Add(prism);
        return prism;
    }
}
