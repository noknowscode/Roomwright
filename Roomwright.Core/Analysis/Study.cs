using System.Runtime.CompilerServices;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Analysis;

public enum ObstacleKind { Wall, Item, Column, Stair }

/// <summary>Something on the floor that people walk around, with its footprint (convex).</summary>
public sealed record Obstacle(string Id, ObstacleKind Kind, Vec2[] Shape, string Name, string? CatalogId = null);

/// <summary>
/// A door or passage: its clear width, the zones its leaves sweep or its panel runs along (none for passages,
/// convex pieces from <see cref="DoorGeometry"/>), whether it is the way in, and what stands in those zones.
/// </summary>
public sealed record DoorStudy(OpeningShape Shape, double ClearWidth, IReadOnlyList<Vec2[]> Sweeps, bool IsEntry, IReadOnlyList<Obstacle> InSwing);

/// <summary>
/// The floor one side of a piece needs: from its face along <see cref="Normal"/>, <see cref="Required"/> deep.
/// <see cref="Available"/> is how deep it actually stays clear, and <see cref="BlockedBy"/> what stops it.
/// </summary>
public sealed record ZoneStudy(
    Item Item,
    string Side,
    Vec2 FaceA,
    Vec2 FaceB,
    Vec2 Normal,
    double Required,
    double Available,
    string Purpose,
    Obstacle? BlockedBy,
    bool Optional)
{
    public bool Short => Available < Required - Standards.Tolerance;

    public Vec2[] Shape(double depth) => [FaceA, FaceB, FaceB + Normal * depth, FaceA + Normal * depth];
}

/// <summary>The narrowest point on the best route to a room: its clear width, what that kind of gap needs, and the two edges across it.</summary>
public sealed record Pinch(Vec2 At, double Width, double Needs, Vec2 EdgeA, Vec2 EdgeB, string? DoorId);

/// <summary>One room studied: free and usable floor, its most open spot (the turning circle), and how it is reached from the entrance.</summary>
public sealed record RoomStudy(
    RoomShape Room,
    double FreeArea,
    double UsableArea,
    Vec2? Heart,
    double TurningDiameter,
    bool Reachable,
    Pinch? WalkPinch,
    bool Accessible,
    Pinch? AccessPinch,
    IReadOnlyList<Vec2> Route,
    double MinWidth);

/// <summary>
/// Everything Study knows about a project: the floor grid, rooms, routes, doors and clearances.
/// Computed once per immutable project and cached, like <see cref="PlanModel"/>.
/// </summary>
public sealed class Study
{
    private static readonly ConditionalWeakTable<Project, Study> Cache = new();

    public static Study For(Project project) => Cache.GetValue(project, p => new Study(p));

    public Project Project { get; }
    public PlanModel Plan { get; }
    public FloorGrid? Grid { get; }
    public IReadOnlyList<Obstacle> Walls { get; } = [];
    public IReadOnlyList<Obstacle> Obstacles { get; } = [];
    public IReadOnlyList<DoorStudy> Doors { get; } = [];
    public IReadOnlyList<ZoneStudy> Zones { get; } = [];
    public IReadOnlyList<RoomStudy> Rooms { get; } = [];
    public IReadOnlyList<(Obstacle A, Obstacle B)> Overlaps { get; } = [];
    public DoorStudy? Entry { get; }

    /// <summary>Per grid cell: floor someone can reach and stand on. Free cells outside it are dead space. Empty with no entrance.</summary>
    public bool[] UsableCells { get; private set; } = [];

    private readonly short[] _doorZone = [];

    /// <summary>How far either side of a door its own width governs, in metres.</summary>
    private const double DoorThroat = 0.25;

    /// <summary>Open ground kept outside an exterior door: this far either side of it, and twice this far out.</summary>
    private const double Porch = 0.3;

    private Study(Project project)
    {
        Project = project;
        Plan = PlanModel.For(project);
        if (project.Walls.IsEmpty || Plan.Rooms.Count == 0)
        {
            return;
        }

        Walls = WallObstacles(project, Plan);
        Obstacles = FloorObstacles(project);

        var pts = Plan.Footprints.Values.SelectMany(q => q).ToList();
        var (minX, minY, maxX, maxY) = Polygon.Bounds(pts);
        var margin = 2 * Porch + 0.1;
        var grid = new FloorGrid(minX - margin, minY - margin, maxX + margin, maxY + margin);
        Grid = grid;

        for (var r = 0; r < Plan.Rooms.Count; r++)
        {
            var room = (short)r;
            grid.Fill(Plan.Rooms[r].Polygon, i =>
            {
                grid.Kinds[i] = CellKind.Free;
                grid.Rooms[i] = room;
            });
        }
        foreach (var w in Walls)
        {
            grid.Fill(w.Shape, i => grid.Kinds[i] = CellKind.Wall);
        }
        var doors = new List<DoorStudy>();
        foreach (var o in Plan.Openings.Where(o => o.Opening.Kind != OpeningKind.Window))
        {
            var n = o.Wall.Normal * (o.Wall.Thickness / 2 + 0.03);
            grid.Fill([o.Start + n, o.End + n, o.End - n, o.Start - n], i => grid.Kinds[i] = CellKind.Door);
            if (o.IsExterior)
            {
                // An outside door opens onto a landing, not onto nothing: open ground beyond it,
                // so the clearance just inside isn't measured to the doorway.
                var probe = grid.IndexOf(o.Center + o.Wall.Normal * (o.Wall.Thickness / 2 + 0.08));
                var outward = probe >= 0 && grid.Kinds[probe] == CellKind.Outside ? o.Wall.Normal : -o.Wall.Normal;
                var along = (o.End - o.Start).Normalized() * Porch;
                var face = o.Center + outward * (o.Wall.Thickness / 2);
                var half = (o.End - o.Start) / 2 + along;
                grid.Fill([face - half, face + half, face + half + outward * Porch * 2, face - half + outward * Porch * 2], i =>
                {
                    if (grid.Kinds[i] == CellKind.Outside) grid.Kinds[i] = CellKind.Door;
                });
            }
        }
        foreach (var ob in Obstacles)
        {
            grid.Fill(ob.Shape, i =>
            {
                if (grid.Passable(i))
                {
                    grid.Kinds[i] = CellKind.Blocked;
                }
            });
        }
        grid.ComputeClearance();

        // Doors: clear width, swing and what stands in it.
        foreach (var o in Plan.Openings.Where(o => o.Opening.Kind != OpeningKind.Window))
        {
            var isDoor = o.Opening.Kind == OpeningKind.Door;
            var clear = isDoor ? o.Opening.Width - Standards.DoorFrameLoss : o.Opening.Width;
            var sweeps = DoorGeometry.Of(o.Wall, o.Opening).Clear;
            var inSwing = Obstacles.Where(ob => sweeps.Any(sw => Polygon.ConvexOverlap(sw, ob.Shape))).ToList();
            doors.Add(new DoorStudy(o, clear, sweeps, isDoor && o.IsExterior, inSwing));
        }
        if (!doors.Any(d => d.IsEntry))
        {
            // No outside door: an exterior passage will do.
            var passage = doors.FindIndex(d => d.Shape.IsExterior);
            if (passage >= 0)
            {
                doors[passage] = doors[passage] with { IsEntry = true };
            }
        }
        Doors = doors;
        Entry = doors.FirstOrDefault(d => d.IsEntry);

        // Door throats: through a door and a step either side of it, the width that counts is the
        // door's own, judged against the door rule. Beyond that, the route rule applies again.
        _doorZone = new short[grid.Count];
        Array.Fill(_doorZone, (short)-1);
        for (var d = 0; d < doors.Count; d++)
        {
            var o = doors[d].Shape;
            var n = o.Wall.Normal * (o.Wall.Thickness / 2 + DoorThroat);
            var index = (short)d;
            grid.Fill([o.Start + n, o.End + n, o.End - n, o.Start - n], i =>
            {
                if (grid.Passable(i) && _doorZone[i] < 0)
                {
                    _doorZone[i] = index;
                }
            });
        }

        Zones = ClearanceZones(project);
        Overlaps = FindOverlaps(project);
        Rooms = Entry is null ? Unreached(grid) : StudyRooms(grid, doors);
    }

    // ── Obstacles ───────────────────────────────────────────────────────────

    /// <summary>Wall footprints cut around doors and passages; windows leave the wall solid.</summary>
    private static List<Obstacle> WallObstacles(Project p, PlanModel plan)
    {
        var result = new List<Obstacle>();
        foreach (var w in p.Walls)
        {
            if (!plan.Footprints.TryGetValue(w.Id, out var quad))
            {
                continue;
            }
            var gaps = plan.Openings
                .Where(o => o.Wall.Id == w.Id && o.Opening.Kind != OpeningKind.Window)
                .Select(o => (S0: o.Opening.Offset - o.Opening.Width / 2, S1: o.Opening.Offset + o.Opening.Width / 2))
                .OrderBy(g => g.S0)
                .ToList();
            var s = 0.0;
            var k = 0;
            foreach (var (s0, s1) in gaps.Append((w.Length, w.Length)))
            {
                if (s0 > s + 1e-3)
                {
                    result.Add(new Obstacle($"{w.Id}#{k++}", ObstacleKind.Wall, WallFootprints.Slice(w, quad, s, Math.Min(s0, w.Length)), "wall"));
                }
                s = Math.Max(s, s1);
            }
        }
        return result;
    }

    /// <summary>Whether an item stands on the floor in the way: rugs, surface pieces, wall and ceiling fittings don't.</summary>
    public static bool Obstructs(Item item) =>
        Furniture.Find(item.CatalogId) is { Placement: Placement.Floor } && item.Height >= Standards.ObstructionHeight && item.Elevation < 0.3;

    private static List<Obstacle> FloorObstacles(Project p)
    {
        var result = new List<Obstacle>();
        foreach (var item in p.Items.Where(Obstructs))
        {
            result.Add(new Obstacle(item.Id, ObstacleKind.Item, item.Footprint(), Furniture.Find(item.CatalogId)?.Name ?? "piece", item.CatalogId));
        }
        foreach (var c in p.Columns)
        {
            result.Add(new Obstacle(c.Id, ObstacleKind.Column, c.Footprint(), "column"));
        }
        foreach (var s in p.Stairs)
        {
            result.Add(new Obstacle(s.Id, ObstacleKind.Stair, s.Footprint(), "stair"));
        }
        return result;
    }


    // ── Clearances ──────────────────────────────────────────────────────────

    private List<ZoneStudy> ClearanceZones(Project p)
    {
        var result = new List<ZoneStudy>();
        foreach (var item in p.Items.Where(Obstructs))
        {
            if (Clearances.For(item.CatalogId) is not { } c)
            {
                continue;
            }
            var hw = item.Width / 2;
            var hd = item.Depth / 2;
            var sideFrom = -hd + Math.Min(c.SideStart, item.Depth);
            var oneSideEnough = item.CatalogId == "bed" && item.Width < Standards.DoubleBedWidth;
            var sides = new List<(string Name, Vec2 A, Vec2 B, Vec2 N, double Depth, bool Optional)>();
            if (c.Front > 0) sides.Add(("front", new(hw, hd), new(-hw, hd), new(0, 1), c.Front, false));
            if (c.Back > 0) sides.Add(("back", new(-hw, -hd), new(hw, -hd), new(0, -1), c.Back, false));
            if (c.Sides > 0)
            {
                sides.Add(("left", new(-hw, hd), new(-hw, sideFrom), new(-1, 0), c.Sides, oneSideEnough));
                sides.Add(("right", new(hw, sideFrom), new(hw, hd), new(1, 0), c.Sides, oneSideEnough));
            }
            foreach (var (name, la, lb, ln, depth, optional) in sides)
            {
                var a = item.LocalToPlan(la);
                var b = item.LocalToPlan(lb);
                var normal = ln.Rotate(item.RotationRadians);
                if (c.Allows("banquette") && BenchAlong(a, b, normal))
                {
                    continue;
                }
                var (available, blocker) = Measure(item, c, a, b, normal, depth);
                result.Add(new ZoneStudy(item, name, a, b, normal, depth, available, c.Purpose, blocker, optional));
            }
        }
        return result;
    }

    /// <summary>
    /// Whether a banquette runs along at least half of the face from <paramref name="a"/> to <paramref name="b"/>, its seat
    /// within 10 cm of it: diners slide in along the bench, so that side needs no room to pull a chair out.
    /// </summary>
    private bool BenchAlong(Vec2 a, Vec2 b, Vec2 normal)
    {
        var length = (b - a).Length;
        var along = (b - a) / length;
        Vec2[] strip = [a, b, b + normal * 0.1, a + normal * 0.1];
        return Obstacles.Any(o => o.CatalogId == "banquette" && Polygon.ConvexOverlap(strip, o.Shape) && Covered(o.Shape) >= length / 2);

        double Covered(Vec2[] shape)
        {
            var t = shape.Select(v => Vec2.Dot(v - a, along)).ToList();
            return Math.Min(length, t.Max()) - Math.Max(0, t.Min());
        }
    }

    /// <summary>How deep the zone off a face stays clear, up to <paramref name="depth"/>, and what stops it.</summary>
    private (double Available, Obstacle? Blocker) Measure(Item item, Catalog.Clearance c, Vec2 a, Vec2 b, Vec2 normal, double depth)
    {
        // Start a whisker off the face and narrow it slightly, so pieces that only touch don't count.
        var along = (b - a).Normalized();
        var a0 = a + along * 0.01 + normal * 0.005;
        var b0 = b - along * 0.01 + normal * 0.005;
        Vec2[] Rect(double t) => [a0, b0, b0 + normal * t, a0 + normal * t];

        var full = Rect(depth);
        // Fitted kitchen pieces or shelving butted against this face (a run turning a corner) are part of the run, not in its way.
        var leg = Furniture.RunsAlongWalls(item.CatalogId) ? LegOff(item.Id, Rect(0.03)) : [];
        var candidates = Walls.Concat(Obstacles)
            .Where(o => o.Id != item.Id && (o.CatalogId is null || !c.Allows(o.CatalogId)))
            .Where(o => !leg.Contains(o.Id))
            .Where(o => Polygon.ConvexOverlap(full, o.Shape))
            .ToList();
        if (candidates.Count == 0)
        {
            return (depth, null);
        }
        double lo = 0, hi = depth;
        for (var k = 0; k < 12; k++)
        {
            var mid = (lo + hi) / 2;
            var rect = Rect(mid);
            if (candidates.Any(o => Polygon.ConvexOverlap(rect, o.Shape)))
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }
        var probe = Rect(hi + 0.005);
        var blocker = candidates.FirstOrDefault(o => Polygon.ConvexOverlap(probe, o.Shape)) ?? candidates[0];
        return (lo, blocker);
    }

    /// <summary>
    /// The leg a run turns into at <paramref name="butted"/>: the fitted pieces butted against that strip, and the pieces
    /// joined end to end beyond them facing the same way (a dishwasher at the corner, then the counter past it). A piece
    /// facing another way starts another leg, which can still pinch the aisle.
    /// </summary>
    private HashSet<string> LegOff(string itemId, Vec2[] butted)
    {
        var fitted = Obstacles.Where(o => o.Id != itemId && o.CatalogId is { } id && Furniture.RunsAlongWalls(id)).ToList();
        var leg = fitted.Where(o => Polygon.ConvexOverlap(butted, o.Shape)).ToList();
        var ids = leg.Select(o => o.Id).ToHashSet();
        for (var k = 0; k < leg.Count; k++)
        {
            var turn = TurnOf(leg[k].Id);
            foreach (var o in fitted)
            {
                // A negative tolerance counts pieces within 1 cm of each other as joined.
                if (!ids.Contains(o.Id) && Math.Abs(Math.IEEERemainder(TurnOf(o.Id) - turn, 360)) < 1 && Polygon.ConvexOverlap(leg[k].Shape, o.Shape, -0.01))
                {
                    ids.Add(o.Id);
                    leg.Add(o);
                }
            }
        }
        return ids;

        double TurnOf(string id) => Project.Items.FirstOrDefault(i => i.Id == id)?.Rotation ?? double.NaN;
    }

    /// <summary>Pieces that sit inside each other or inside a wall, column or stair.</summary>
    private List<(Obstacle, Obstacle)> FindOverlaps(Project p)
    {
        var result = new List<(Obstacle, Obstacle)>();
        var items = Obstacles.Where(o => o.Kind == ObstacleKind.Item).ToList();
        var structure = Walls.Concat(Obstacles.Where(o => o.Kind != ObstacleKind.Item)).ToList();
        var shrunk = items.ToDictionary(o => o.Id, o => Shrink(p.FindItem(o.Id)!));
        for (var i = 0; i < items.Count; i++)
        {
            var a = items[i];
            for (var j = i + 1; j < items.Count; j++)
            {
                var b = items[j];
                if (Companions(a, b))
                {
                    continue;
                }
                if (Polygon.ConvexOverlap(shrunk[a.Id], shrunk[b.Id]))
                {
                    result.Add((a, b));
                }
            }
            foreach (var s in structure)
            {
                if (Polygon.ConvexOverlap(shrunk[a.Id], s.Shape))
                {
                    result.Add((a, s));
                    break;
                }
            }
        }
        return result;

        static bool Companions(Obstacle a, Obstacle b) =>
            (a.CatalogId is { } ca && Clearances.For(ca) is { } c1 && b.CatalogId is { } cb1 && c1.Allows(cb1)) ||
            (b.CatalogId is { } cb && Clearances.For(cb) is { } c2 && a.CatalogId is { } ca2 && c2.Allows(ca2));

        static Vec2[] Shrink(Item item) =>
            (item with { Width = Math.Max(0.01, item.Width - 0.02), Depth = Math.Max(0.01, item.Depth - 0.02) }).Footprint();
    }

    // ── Rooms and routes ────────────────────────────────────────────────────

    private List<RoomStudy> Unreached(FloorGrid grid) =>
        Plan.Rooms.Select((r, k) => new RoomStudy(r, FreeArea(grid, k), 0, null, 0, false, null, false, null, [], MinWidth(r))).ToList();

    private static double FreeArea(FloorGrid grid, int room)
    {
        var n = 0;
        for (var i = 0; i < grid.Count; i++)
        {
            if (grid.Rooms[i] == room && grid.Kinds[i] == CellKind.Free) n++;
        }
        return n * grid.CellArea;
    }

    /// <summary>A room's narrowest dimension across, between wall faces (the smallest width of its minimum bounding rectangle).</summary>
    private double MinWidth(RoomShape room)
    {
        var poly = room.Polygon;
        var thickness = Project.Walls.IsEmpty ? 0 : Project.Walls.Average(w => w.Thickness);
        var best = double.MaxValue;
        for (var k = 0; k < poly.Length; k++)
        {
            var e = (poly[(k + 1) % poly.Length] - poly[k]).Normalized();
            var n = e.Perp();
            var lo = poly.Min(q => Vec2.Dot(q, n));
            var hi = poly.Max(q => Vec2.Dot(q, n));
            best = Math.Min(best, hi - lo);
        }
        return Math.Max(0, best - thickness);
    }

    /// <summary>A cell's capacity on a route, as a share of what it needs: door width near doors, route width elsewhere.</summary>
    private double Capacity(FloorGrid grid, int i, double route, double door)
    {
        if (!grid.Passable(i))
        {
            return 0;
        }
        var d = _doorZone[i];
        if (d >= 0)
        {
            return Doors[d].ClearWidth / door;
        }
        return 2 * grid.Clear[i] / route;
    }

    private List<RoomStudy> StudyRooms(FloorGrid grid, List<DoorStudy> doors)
    {
        var entryIndex = doors.FindIndex(d => d.IsEntry);
        var starts = Enumerable.Range(0, grid.Count).Where(i => _doorZone[i] == entryIndex).ToList();

        var walkCapacity = Capacities(grid, Standards.WalkWidth, Standards.WalkWidth);
        var accessCapacity = Capacities(grid, Standards.AccessWidth, Standards.DoorAccessWidth);
        var (walk, walkFrom) = Widest(grid, starts, walkCapacity);
        var (access, accessFrom) = Widest(grid, starts, accessCapacity);
        var usable = Usable(grid, starts);
        UsableCells = usable;
        var routeFrom = Cheapest(grid, starts, walk);

        var result = new List<RoomStudy>();
        for (var r = 0; r < Plan.Rooms.Count; r++)
        {
            int heart = -1, bestWalk = -1, bestAccess = -1;
            int free = 0, use = 0;
            for (var i = 0; i < grid.Count; i++)
            {
                if (grid.Rooms[i] != r || !grid.Passable(i))
                {
                    continue;
                }
                if (grid.Kinds[i] == CellKind.Free)
                {
                    free++;
                    if (usable[i]) use++;
                }
                if (_doorZone[i] < 0 && grid.Kinds[i] == CellKind.Free && (heart < 0 || Better(walk, i, heart) || (Same(walk, i, heart) && grid.Clear[i] > grid.Clear[heart])))
                {
                    heart = i;
                }
                // Ties go to the more open cell, so the target is the room itself and never a corner.
                if (bestWalk < 0 || Better(walk, i, bestWalk) || (Same(walk, i, bestWalk) && grid.Clear[i] > grid.Clear[bestWalk])) bestWalk = i;
                if (bestAccess < 0 || Better(access, i, bestAccess) || (Same(access, i, bestAccess) && grid.Clear[i] > grid.Clear[bestAccess])) bestAccess = i;
            }
            var room = Plan.Rooms[r];
            var reachable = bestWalk >= 0 && walk[bestWalk] >= 1 - 1e-6;
            var accessible = bestAccess >= 0 && access[bestAccess] >= 1 - 1e-6;
            var walkPinch = bestWalk >= 0 && walk[bestWalk] > 0 ? PinchOn(grid, walkFrom, bestWalk, Standards.WalkWidth, Standards.WalkWidth) : null;
            var accessPinch = bestAccess >= 0 && access[bestAccess] > 0 ? PinchOn(grid, accessFrom, bestAccess, Standards.AccessWidth, Standards.DoorAccessWidth) : null;
            var route = heart >= 0 && walk[heart] >= 1 - 1e-6 ? Trace(grid, routeFrom, heart) : [];
            result.Add(new RoomStudy(
                room,
                free * grid.CellArea,
                use * grid.CellArea,
                heart >= 0 ? grid.Center(heart) : null,
                heart >= 0 ? 2 * grid.Clear[heart] : 0,
                reachable,
                walkPinch,
                accessible,
                accessPinch,
                route,
                MinWidth(room)));
        }
        return result;

        // The heart is the most open reachable spot: reachability first, then clearance.
        static bool Better(double[] w, int a, int b) => Math.Min(w[a], 1) > Math.Min(w[b], 1) + 1e-9;
        static bool Same(double[] w, int a, int b) => Math.Abs(Math.Min(w[a], 1) - Math.Min(w[b], 1)) <= 1e-9;
    }

    /// <summary>
    /// Widest-path search: for every cell, the best route's narrowest capacity from the entrance,
    /// with each cell's predecessor on that route.
    /// </summary>
    private double[] Capacities(FloorGrid grid, double route, double door)
    {
        var capacity = new double[grid.Count];
        for (var i = 0; i < capacity.Length; i++)
        {
            capacity[i] = Capacity(grid, i, route, door);
        }
        return capacity;
    }

    private static (double[] Bottleneck, int[] From) Widest(FloorGrid grid, List<int> starts, double[] capacity)
    {
        var best = new double[grid.Count];
        var from = new int[grid.Count];
        Array.Fill(from, -1);
        var queue = new PriorityQueue<int, double>();
        Span<int> next = stackalloc int[8];
        Span<double> steps = stackalloc double[8];
        foreach (var s in starts)
        {
            var c = capacity[s];
            if (c <= 0) continue;
            best[s] = c;
            queue.Enqueue(s, -c);
        }
        while (queue.TryDequeue(out var i, out var negative))
        {
            if (-negative < best[i] - 1e-12)
            {
                continue;
            }
            var count = grid.Neighbours(i, next, steps);
            for (var k = 0; k < count; k++)
            {
                var j = next[k];
                var cj = capacity[j];
                if (cj <= 0) continue;
                var b = Math.Min(best[i], cj);
                if (b > best[j] + 1e-9)
                {
                    best[j] = b;
                    from[j] = i;
                    queue.Enqueue(j, -b);
                }
            }
        }
        return (best, from);
    }

    /// <summary>Least-cost routes through walkable cells, drawn away from obstructions the way people walk.</summary>
    private static int[] Cheapest(FloorGrid grid, List<int> starts, double[] walk)
    {
        var cost = new double[grid.Count];
        Array.Fill(cost, double.MaxValue);
        var from = new int[grid.Count];
        Array.Fill(from, -1);
        var queue = new PriorityQueue<int, double>();
        Span<int> next = stackalloc int[8];
        Span<double> steps = stackalloc double[8];
        foreach (var s in starts.Where(s => walk[s] >= 1 - 1e-6))
        {
            cost[s] = 0;
            queue.Enqueue(s, 0);
        }
        while (queue.TryDequeue(out var i, out var c))
        {
            if (c > cost[i]) continue;
            var count = grid.Neighbours(i, next, steps);
            for (var k = 0; k < count; k++)
            {
                var j = next[k];
                var step = steps[k];
                if (walk[j] < 1 - 1e-6) continue;
                var nc = c + step * (1 + 0.15 / Math.Max(grid.Clear[j], 0.05));
                if (nc < cost[j])
                {
                    cost[j] = nc;
                    from[j] = i;
                    queue.Enqueue(j, nc);
                }
            }
        }
        return from;
    }

    /// <summary>Floor someone can stand on: within a step of anywhere reachable through a sideways squeeze.</summary>
    private bool[] Usable(FloorGrid grid, List<int> starts)
    {
        var reach = new bool[grid.Count];
        var queue = new Queue<int>();
        Span<int> next = stackalloc int[8];
        Span<double> steps = stackalloc double[8];
        foreach (var s in starts)
        {
            reach[s] = true;
            queue.Enqueue(s);
        }
        while (queue.TryDequeue(out var i))
        {
            var count = grid.Neighbours(i, next, steps);
            for (var k = 0; k < count; k++)
            {
                var j = next[k];
                if (!reach[j] && grid.Passable(j) && (2 * grid.Clear[j] >= Standards.SqueezeWidth || _doorZone[j] >= 0))
                {
                    reach[j] = true;
                    queue.Enqueue(j);
                }
            }
        }
        // Dilate by a step (25 cm): you stand next to a wall, not only where there's room to pass.
        var usable = (bool[])reach.Clone();
        var frontier = Enumerable.Range(0, grid.Count).Where(i => reach[i]).ToList();
        for (var step = 0; step < 5; step++)
        {
            var ring = new List<int>();
            foreach (var i in frontier)
            {
                var count = grid.Neighbours(i, next, steps);
                for (var k = 0; k < count; k++)
                {
                    var j = next[k];
                    if (!usable[j] && grid.Kinds[j] == CellKind.Free)
                    {
                        usable[j] = true;
                        ring.Add(j);
                    }
                }
            }
            frontier = ring;
        }
        return usable;
    }

    private Pinch PinchOn(FloorGrid grid, int[] from, int target, double route, double door)
    {
        // Walking back from the room, a tie moves the pinch toward the entrance: the first gap you meet.
        var worst = target;
        var worstCap = double.MaxValue;
        for (var i = target; i >= 0; i = from[i])
        {
            var c = Capacity(grid, i, route, door);
            if (c <= worstCap + 1e-9)
            {
                worstCap = c;
                worst = i;
            }
        }
        var at = grid.Center(worst);
        var d = _doorZone[worst];
        if (d >= 0)
        {
            var s = Doors[d].Shape;
            return new Pinch(s.Center, Doors[d].ClearWidth, door, s.Start, s.End, s.Opening.Id);
        }
        var (a, b) = Across(grid, worst);
        return new Pinch(at, 2 * grid.Clear[worst], route, a, b, null);
    }

    /// <summary>The two obstruction edges either side of a cell, through its nearest obstruction.</summary>
    private static (Vec2 A, Vec2 B) Across(FloorGrid grid, int cell)
    {
        var c = grid.Center(cell);
        var r = grid.Clear[cell] + grid.Size;
        var nearest = c;
        var nearestD = double.MaxValue;
        var reach = (int)Math.Ceiling(r / grid.Size) + 1;
        var cx = cell % grid.Width;
        var cy = cell / grid.Width;
        for (var y = Math.Max(0, cy - reach); y <= Math.Min(grid.Height - 1, cy + reach); y++)
        {
            for (var x = Math.Max(0, cx - reach); x <= Math.Min(grid.Width - 1, cx + reach); x++)
            {
                var i = y * grid.Width + x;
                if (grid.Passable(i)) continue;
                var p = grid.Center(i);
                var dd = p.DistanceTo(c);
                if (dd < nearestD)
                {
                    nearestD = dd;
                    nearest = p;
                }
            }
        }
        var u = nearestD < double.MaxValue && nearestD > 1e-9 ? (c - nearest) / nearestD : new Vec2(1, 0);
        var radius = grid.Clear[cell];
        return (c - u * radius, c + u * radius);
    }

    private static List<Vec2> Trace(FloorGrid grid, int[] from, int target)
    {
        var cells = new List<Vec2>();
        for (var i = target; i >= 0; i = from[i])
        {
            cells.Add(grid.Center(i));
        }
        cells.Reverse();
        return Simplify(cells, 0.06);
    }

    /// <summary>Douglas–Peucker: keeps the corners of a grid path and drops the staircase in between.</summary>
    public static List<Vec2> Simplify(IReadOnlyList<Vec2> pts, double tolerance)
    {
        if (pts.Count < 3)
        {
            return pts.ToList();
        }
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            var worst = -1;
            var worstD = tolerance;
            for (var k = a + 1; k < b; k++)
            {
                var d = Segment.Distance(pts[a], pts[b], pts[k]);
                if (d > worstD)
                {
                    worstD = d;
                    worst = k;
                }
            }
            if (worst > 0)
            {
                keep[worst] = true;
                stack.Push((a, worst));
                stack.Push((worst, b));
            }
        }
        return pts.Where((_, k) => keep[k]).ToList();
    }

    /// <summary>The room a plan point is in, by index into <see cref="Rooms"/>, or −1.</summary>
    public int RoomIndexAt(Vec2 p)
    {
        for (var k = 0; k < Rooms.Count; k++)
        {
            if (Polygon.Contains(Rooms[k].Room.Polygon, p)) return k;
        }
        return -1;
    }
}
