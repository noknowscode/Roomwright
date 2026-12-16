using System.Collections.Immutable;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Analysis;

/// <summary>
/// One generated layout: the whole project with its furniture rearranged, its figures, and the pieces
/// that moved (a nudge of a centimetre or two leaves a piece off the list). <see cref="Letter"/> names it on its card ("Test fit B").
/// </summary>
public sealed record TestFitOption(
    string Letter,
    Project Project,
    int Fix,
    int Review,
    double UsableFloor,
    double LongestRoute,
    IReadOnlyList<string> Moved);

/// <summary>The figures a test-fit card shows, for any layout: issues, usable floor in m², the longest walk from the entrance in m.</summary>
public readonly record struct TestFitFigures(int Fix, int Review, double UsableFloor, double LongestRoute);

/// <summary>
/// Test fits: alternative furniture layouts inside the shell you drew, each checked like your own.
/// For every room the generator tries <see cref="TriesPerRoom"/> arrangements of the movable pieces:
/// first keeping every clearance whole and the walk to other rooms clear, then with clearances at a
/// reviewable share, then wherever pieces fit. Each trial is checked on the whole project and kept only
/// when it is viable: no room cut off, nothing new to fix. Options combine each room's best trials.
/// <para>
/// Guarantees: an option never overlaps two pieces, never puts a piece in a doorway, a door's swing,
/// a stair or its landing, never stands a tall piece in front of a window, never moves a fixed piece,
/// and never has more to fix than the current layout. Options read as different plans: each moves some piece
/// at least <see cref="VisibleMove"/> from where it stands in the others, and from yours unless it checks better.
/// The same project and seed give the same options.
/// </para>
/// </summary>
public static class TestFit
{
    public const int OptionCount = 3;
    public const int TriesPerRoom = 10;

    /// <summary>Poses tried per group before the search steps back to the group before it.</summary>
    private const int BranchesPerGroup = 3;

    /// <summary>Most group placements one arrangement may try, backtracking included.</summary>
    private const int SearchBudget = 40;

    /// <summary>A piece the generator moves, and the pieces that go with it (chairs, nightstands, a rug, a lamp on top).</summary>
    private sealed record Group(Item Anchor, FurnitureDef Def, IReadOnlyList<Item> Riders);

    private readonly record struct Shape(Vec2[] Points, double MinX, double MinY, double MaxX, double MaxY)
    {
        public static Shape Of(Vec2[] points)
        {
            var (minX, minY, maxX, maxY) = Polygon.Bounds(points);
            return new Shape(points, minX, minY, maxX, maxY);
        }

        public bool Overlaps(in Shape o) =>
            MinX < o.MaxX && o.MinX < MaxX && MinY < o.MaxY && o.MinY < MaxY && Polygon.ConvexOverlap(Points, o.Points);
    }

    /// <summary>The card figures for a layout, the generated ones and your own alike.</summary>
    public static TestFitFigures Measure(Project p)
    {
        var issues = Checks.For(p);
        var study = Study.For(p);
        return new TestFitFigures(
            issues.Count(i => i.Severity == Severity.Fix),
            issues.Count(i => i.Severity == Severity.Review),
            study.Rooms.Sum(r => r.UsableArea),
            study.Rooms.Select(r => RouteLength(r.Route)).DefaultIfEmpty(0).Max());
    }

    public static IReadOnlyList<TestFitOption> Generate(Project project, int seed = 1, CancellationToken cancel = default)
    {
        var plan = PlanModel.For(project);
        var groups = BuildGroups(project, plan);
        var moving = groups.SelectMany(g => g.Riders.Prepend(g.Anchor)).Select(i => i.Id).ToHashSet();
        var baseline = Grade.Of(project);
        var obstacles = StaticObstacles(project, plan, moving);
        var study = Study.For(project);

        // Per room: viable item sets, best first. The current arrangement is always the first candidate,
        // and a trial is viable only when the whole project keeps every room it could reach and gains no
        // issue to fix: a sofa that closes the hall to the bedroom is not an option. Rooms are independent
        // (each has its own random stream), so they run side by side.
        var rooms = plan.Rooms
            .Select(room => (Room: room, Groups: groups.Where(g => plan.RoomAt(g.Anchor.Position)?.Info.Id == room.Info.Id).ToList()))
            .Where(r => r.Groups.Count > 0)
            .ToList();
        var perRoom = new List<(double Score, IReadOnlyList<Item> Items)>[rooms.Count];
        Parallel.For(0, rooms.Count, new ParallelOptions { CancellationToken = cancel }, r =>
        {
            var (room, roomGroups) = rooms[r];
            var current = roomGroups.SelectMany(g => g.Riders.Prepend(g.Anchor)).ToList();
            var candidates = new List<(double Score, IReadOnlyList<Item> Items)> { (baseline.Score, current) };
            // HashCode.Combine is seeded per process; options must repeat across runs.
            var rng = new Random(unchecked(seed * 7919 + StableHash(room.Info.Id)));
            // Walking routes to the other rooms that cross this one: pieces keep off them.
            var throughRoutes = study.Rooms.Where(o => o.Room.Info.Id != room.Info.Id && o.Reachable).SelectMany(o => Corridor(o.Route)).ToList();
            for (var attempt = 0; attempt < TriesPerRoom; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                // The whole room at full clearances first, then at a reviewable share, then as it fits.
                IReadOnlyList<Item>? items = null;
                for (var tier = 0; tier < 3 && items is null; tier++)
                {
                    items = Arrange(room, roomGroups, plan, obstacles, throughRoutes, rng, tier);
                }
                if (items is null || candidates.Any(c => SameLayout(c.Items, items)))
                {
                    continue;
                }
                var grade = Grade.Of(WithItems(project, items));
                if (grade.ViableAgainst(baseline))
                {
                    candidates.Add((grade.Score, items));
                }
            }
            perRoom[r] = candidates.OrderBy(c => c.Score).ToList();
        });

        // Compose options: first every room's k-th best, then one room at a time on its next best with
        // the others at their best. Each composed layout is checked whole again.
        var combos = new List<int[]>();
        for (var k = 0; k < OptionCount; k++)
        {
            combos.Add(perRoom.Select(r => Math.Min(k, r.Count - 1)).ToArray());
        }
        for (var j = 1; j < OptionCount + 1; j++)
        {
            for (var r = 0; r < perRoom.Length; r++)
            {
                if (j < perRoom[r].Count)
                {
                    var combo = new int[perRoom.Length];
                    combo[r] = j;
                    combos.Add(combo);
                }
            }
        }

        var options = new List<(Project Project, Grade Grade)>();
        foreach (var combo in combos)
        {
            if (options.Count == OptionCount)
            {
                break;
            }
            cancel.ThrowIfCancellationRequested();
            var layout = project;
            for (var r = 0; r < perRoom.Length; r++)
            {
                layout = WithItems(layout, perRoom[r][combo[r]].Items);
            }
            if (SameLayout(layout.Items, project.Items))
            {
                continue;
            }
            var grade = Grade.Of(layout);
            // A layout that reads as yours earns a card only by checking better than yours.
            if (!grade.ViableAgainst(baseline) || (LooksAlike(layout.Items, project.Items) && !grade.ChecksBetterThan(baseline)))
            {
                continue;
            }
            // Two that read as one plan share a card: the better one keeps it.
            var twin = options.FindIndex(o => LooksAlike(o.Project.Items, layout.Items));
            if (twin < 0)
            {
                options.Add((layout, grade));
            }
            else if (grade.Score < options[twin].Grade.Score)
            {
                options[twin] = (layout, grade);
            }
        }

        var letters = "ABC";
        return options
            .OrderBy(o => o.Grade.Fix).ThenBy(o => o.Grade.Review).ThenByDescending(o => o.Grade.Usable)
            .Select((o, i) => new TestFitOption(
                letters[i].ToString(),
                o.Project,
                o.Grade.Fix,
                o.Grade.Review,
                o.Grade.Usable,
                Measure(o.Project).LongestRoute,
                o.Project.Items.Where(it => project.FindItem(it.Id) is { } before && !Stayed(before, it, Nudge, NudgeTurn)).Select(it => it.Id).ToList()))
            .ToList();
    }

    /// <summary>How a whole layout checks out. Lower <see cref="Score"/> is better.</summary>
    private readonly record struct Grade(int Fix, int Review, int Unreachable, double Usable)
    {
        public static Grade Of(Project p)
        {
            var issues = Checks.For(p);
            var study = Study.For(p);
            return new Grade(
                issues.Count(i => i.Severity == Severity.Fix),
                issues.Count(i => i.Severity == Severity.Review),
                study.Rooms.Count(r => !r.Reachable),
                study.Rooms.Sum(r => r.UsableArea));
        }

        /// <summary>What still fails, then what to review, then the floor left usable.</summary>
        public double Score => 1000 * Unreachable + 100 * Fix + 20 * Review - Usable;

        /// <summary>No room cut off that was reachable, and nothing new to fix.</summary>
        public bool ViableAgainst(Grade baseline) => Unreachable <= baseline.Unreachable && Fix <= baseline.Fix;

        /// <summary>Less to fix, or as much to fix and less to review.</summary>
        public bool ChecksBetterThan(Grade other) => Fix < other.Fix || (Fix == other.Fix && Review < other.Review);
    }

    /// <summary>A walking route widened to a 900 mm corridor, one convex piece per leg.</summary>
    private static IEnumerable<Shape> Corridor(IReadOnlyList<Vec2> route)
    {
        const double half = 0.45;
        for (var i = 1; i < route.Count; i++)
        {
            var a = route[i - 1];
            var b = route[i];
            if (a.DistanceTo(b) < 1e-6)
            {
                continue;
            }
            var d = (b - a).Normalized();
            var n = new Vec2(-d.Y, d.X);
            yield return Shape.Of([a - d * half - n * half, b + d * half - n * half, b + d * half + n * half, a - d * half + n * half]);
        }
    }

    private static double RouteLength(IReadOnlyList<Vec2> route)
    {
        var length = 0.0;
        for (var i = 1; i < route.Count; i++)
        {
            length += route[i - 1].DistanceTo(route[i]);
        }
        return length;
    }

    private static Project WithItems(Project p, IReadOnlyList<Item> items)
    {
        var byId = items.ToDictionary(i => i.Id);
        return p with { Items = p.Items.Select(i => byId.TryGetValue(i.Id, out var moved) ? moved : i).ToImmutableArray() };
    }

    /// <summary>A piece that moved less than this and turned less than <see cref="NudgeTurn"/> stayed put.</summary>
    private const double Nudge = 0.02;
    private const double NudgeTurn = 1;

    /// <summary>
    /// Two layouts look different only when some piece moved at least this far, or turned at least
    /// <see cref="VisibleTurn"/>: cards a few centimetres apart read as the same plan.
    /// </summary>
    internal const double VisibleMove = 0.15;
    private const double VisibleTurn = 5;

    private static bool Stayed(Item a, Item b, double move, double turn) =>
        a.Position.DistanceTo(b.Position) < move && Math.Abs(Snapper.NormalizeDegrees(a.Rotation - b.Rotation)) < turn;

    /// <summary>Every piece of one layout within <paramref name="move"/> and <paramref name="turn"/> of itself in the other.</summary>
    private static bool Alike(IReadOnlyList<Item> a, IReadOnlyList<Item> b, double move, double turn)
    {
        if (a.Count != b.Count)
        {
            return false;
        }
        var byId = b.ToDictionary(i => i.Id);
        return a.All(i => byId.TryGetValue(i.Id, out var o) && Stayed(i, o, move, turn));
    }

    private static bool SameLayout(IReadOnlyList<Item> a, IReadOnlyList<Item> b) => Alike(a, b, Nudge, NudgeTurn);

    /// <summary>Whether two layouts read as the same plan: nothing moved <see cref="VisibleMove"/> or turned.</summary>
    internal static bool LooksAlike(IReadOnlyList<Item> a, IReadOnlyList<Item> b) => Alike(a, b, VisibleMove, VisibleTurn);

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 17;
            foreach (var ch in s)
            {
                h = h * 31 + ch;
            }
            return h;
        }
    }

    // ── Groups ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Movable floor pieces and what travels with them. Fixed pieces and kitchen and bath fittings stay;
    /// companions (chairs, nightstands) go with the piece whose clearance they stand in; table-top pieces
    /// with what they stand on; a rug with the piece covering most of it; a pendant with the table under
    /// it; a wall piece (a screen) with the piece right in front of it.
    /// </summary>
    private static List<Group> BuildGroups(Project p, PlanModel plan)
    {
        var defs = p.Items.ToDictionary(i => i.Id, i => Furniture.Find(i.CatalogId));
        bool Movable(Item i) => defs[i.Id] is { Placement: Placement.Floor } d && !i.Fixed && d.Category != "Kitchen & bath" && d.Id != "rug";

        var candidates = p.Items.Where(Movable).ToList();
        var riderOf = new Dictionary<string, string>();

        // Companions first: a chair at a table is part of the table's group.
        foreach (var item in candidates)
        {
            var host = candidates
                .Where(h => h.Id != item.Id && Clearances.For(h.CatalogId)?.Allows(item.CatalogId) == true)
                .Select(h => (Host: h, Gap: DistanceTo(h.Footprint(), item.Position)))
                .Where(x => x.Gap < 0.8)
                .OrderBy(x => x.Gap)
                .FirstOrDefault();
            if (host.Host is not null)
            {
                riderOf[item.Id] = host.Host.Id;
            }
        }
        var anchors = candidates.Where(i => !riderOf.ContainsKey(i.Id)).ToList();
        string RootOf(string id) => riderOf.TryGetValue(id, out var h) ? RootOf(h) : id;

        foreach (var item in p.Items.Where(i => !i.Fixed && !candidates.Contains(i)))
        {
            var def = defs[item.Id];
            Item? host = def switch
            {
                { Placement: Placement.Surface } => candidates.FirstOrDefault(h => defs[h.Id]!.IsSurface && Polygon.Contains(h.Footprint(), item.Position)),
                { Placement: Placement.Ceiling } => anchors.FirstOrDefault(h => defs[h.Id]!.IsSurface && Polygon.Contains(h.Footprint(), item.Position)),
                { Placement: Placement.Wall } => anchors.FirstOrDefault(h => DistanceTo(h.Footprint(), item.Position) < 0.25),
                { Id: "rug" } => Coverer(item, anchors),
                _ => null,
            };
            if (host is not null)
            {
                riderOf[item.Id] = host.Id;
            }
        }

        return anchors
            .Where(a => plan.RoomAt(a.Position) is not null)
            .Select(a => new Group(a, defs[a.Id]!, p.Items.Where(i => i.Id != a.Id && riderOf.ContainsKey(i.Id) && RootOf(i.Id) == a.Id).ToList()))
            .ToList();
    }

    /// <summary>The anchor covering most of a rug, sampled on a 7 × 7 grid; none when nothing stands on it.</summary>
    private static Item? Coverer(Item rug, IReadOnlyList<Item> anchors)
    {
        var best = (Item: (Item?)null, Count: 0);
        foreach (var a in anchors)
        {
            var fp = a.Footprint();
            var count = 0;
            for (var u = 0; u < 7; u++)
            {
                for (var v = 0; v < 7; v++)
                {
                    var local = new Vec2((u / 6.0 - 0.5) * rug.Width, (v / 6.0 - 0.5) * rug.Depth);
                    count += Polygon.Contains(fp, rug.LocalToPlan(local)) ? 1 : 0;
                }
            }
            if (count > best.Count)
            {
                best = (a, count);
            }
        }
        return best.Item;
    }

    private static double DistanceTo(Vec2[] polygon, Vec2 p)
    {
        if (Polygon.Contains(polygon, p))
        {
            return 0;
        }
        var d = double.MaxValue;
        for (var i = 0; i < polygon.Length; i++)
        {
            d = Math.Min(d, Segment.Distance(polygon[i], polygon[(i + 1) % polygon.Length], p));
        }
        return d;
    }

    // ── Obstacles ───────────────────────────────────────────────────────────

    /// <summary>A clearance zone: floor a piece needs to be used, which only its companions may stand in.</summary>
    private readonly record struct Zone(Shape Shape, Catalog.Clearance Clearance);

    /// <summary>
    /// Clearances shrunk to this share when no layout keeps them whole: still above
    /// <see cref="Standards.FailShare"/>, so what remains is worth a review and nothing needs fixing.
    /// </summary>
    private const double Reduced = Standards.FailShare + 0.05;

    /// <summary>
    /// What a layout keeps clear of. <see cref="Solid"/>: walls, columns, stairs and the pieces that stay, which
    /// nothing overlaps and no clearance reaches into. <see cref="Walkways"/>: door throats and stair landings,
    /// which pieces keep off but clearances may share. <see cref="Keep"/>: the pieces that stay and have clearances.
    /// </summary>
    private sealed record Obstacles(List<Shape> Solid, List<Shape> Walkways, List<(Shape Strip, double Sill)> Windows, List<Item> Keep);

    private static Obstacles StaticObstacles(Project p, PlanModel plan, HashSet<string> moving)
    {
        var solid = new List<Shape>();
        var walkways = new List<Shape>();
        foreach (var w in Study.For(p).Walls)
        {
            solid.Add(Shape.Of(w.Shape));
        }
        foreach (var c in p.Columns)
        {
            solid.Add(Shape.Of(c.Footprint()));
        }
        foreach (var s in p.Stairs)
        {
            solid.Add(Shape.Of(s.Footprint()));
            var hw = s.Width / 2;
            var foot = -s.Length / 2;
            walkways.Add(Shape.Of([s.LocalToPlan(new Vec2(-hw, foot)), s.LocalToPlan(new Vec2(hw, foot)), s.LocalToPlan(new Vec2(hw, foot - Standards.StairLanding)), s.LocalToPlan(new Vec2(-hw, foot - Standards.StairLanding))]));
        }

        var windows = new List<(Shape, double)>();
        foreach (var os in plan.Openings)
        {
            var n = os.Wall.Normal;
            if (os.Opening.Kind == OpeningKind.Window)
            {
                // A tall piece in front of a window blocks its light; a low one under the sill is fine.
                var reach = os.Wall.Thickness / 2 + 0.35;
                windows.Add((Shape.Of([os.Start - n * reach, os.End - n * reach, os.End + n * reach, os.Start + n * reach]), os.Opening.Sill));
            }
            else
            {
                // Doorways and passages keep a clear throat on both sides, which also covers the leaf's swing.
                var reach = os.Wall.Thickness / 2 + 0.9;
                var d = (os.End - os.Start).Normalized() * 0.05;
                walkways.Add(Shape.Of([os.Start - d - n * reach, os.End + d - n * reach, os.End + d + n * reach, os.Start - d + n * reach]));
                // What the door itself needs: a wide leaf's swing past the throat, or a sliding panel's lane along the wall.
                walkways.AddRange(DoorGeometry.Of(os.Wall, os.Opening).Clear.Select(c => Shape.Of(c)));
            }
        }

        var keep = new List<Item>();
        foreach (var item in p.Items)
        {
            if (!moving.Contains(item.Id) && Furniture.Find(item.CatalogId) is { Placement: Placement.Floor } def && def.Id != "rug")
            {
                solid.Add(Shape.Of(item.Footprint()));
                keep.Add(item);
            }
        }
        return new Obstacles(solid, walkways, windows, keep);
    }

    /// <summary>The clearance zones off a piece's faces, as <see cref="Study"/> measures them, at a share of their depth.</summary>
    private static IEnumerable<Zone> ZonesOf(Item item, double share)
    {
        if (Clearances.For(item.CatalogId) is not { } c || !Study.Obstructs(item))
        {
            yield break;
        }
        var hw = item.Width / 2;
        var hd = item.Depth / 2;
        var sideFrom = -hd + Math.Min(c.SideStart, item.Depth);
        Zone Of(double x0, double y0, double x1, double y1) =>
            new(Shape.Of([item.LocalToPlan(new Vec2(x0, y0)), item.LocalToPlan(new Vec2(x1, y0)), item.LocalToPlan(new Vec2(x1, y1)), item.LocalToPlan(new Vec2(x0, y1))]), c);
        if (c.Front > 0)
        {
            yield return Of(-hw, hd, hw, hd + c.Front * share);
        }
        if (c.Back > 0)
        {
            yield return Of(-hw, -hd - c.Back * share, hw, -hd);
        }
        // A single bed needs one free side; the generator asks for both only on wider beds.
        if (c.Sides > 0 && !(item.CatalogId == "bed" && item.Width < Standards.DoubleBedWidth))
        {
            yield return Of(-hw - c.Sides * share, sideFrom, -hw, hd);
            yield return Of(hw, sideFrom, hw + c.Sides * share, hd);
        }
    }

    // ── Arranging one room ──────────────────────────────────────────────────

    /// <summary>A piece already placed in this trial: its footprint, and whether it blocks a clearance.</summary>
    private readonly record struct Placed(Shape Shape, string CatalogId, bool Obstructs);

    /// <summary>
    /// One random arrangement of a room's groups, largest first, or null when none is found within
    /// <paramref name="maxTier"/>: 0 keeps every clearance whole, 1 keeps them at <see cref="Reduced"/>, 2 takes
    /// any pose that fits, preferring the best tier on offer. When a group finds no pose, the search steps back
    /// and moves the group before it (a few tries per group, <see cref="SearchBudget"/> placements in all), so a
    /// bed that took the only good wall still leaves room for the wardrobe.
    /// </summary>
    private static IReadOnlyList<Item>? Arrange(RoomShape room, IReadOnlyList<Group> groups, PlanModel plan, Obstacles fixedObstacles, IReadOnlyList<Shape> throughRoutes, Random rng, int maxTier)
    {
        var ordered = groups.OrderByDescending(g => g.Anchor.Width * g.Anchor.Depth).ToList();
        var placed = new List<Placed>();
        var full = fixedObstacles.Keep.SelectMany(i => ZonesOf(i, 1)).ToList();
        var reduced = fixedObstacles.Keep.SelectMany(i => ZonesOf(i, Reduced)).ToList();
        var result = new List<Item>();
        var faces = plan.Faces.Where(f => f.RoomId == room.Info.Id && f.A.DistanceTo(f.B) > 0.3).ToList();
        // Square to the room: free pieces turn in 90° steps from its longest wall.
        var longest = faces.OrderByDescending(f => f.A.DistanceTo(f.B)).FirstOrDefault();
        var baseAngle = longest.WallId is null ? 0 : FacingDegrees(longest.Normal);
        var budget = SearchBudget;

        return Place(0) ? result : null;

        bool Place(int index)
        {
            if (index == ordered.Count)
            {
                return true;
            }
            if (budget-- <= 0)
            {
                return false;
            }
            var g = ordered[index];

            // Poses in three tiers: every clearance whole (this piece's and its neighbours'), clearances
            // shrunk to a reviewable share, or merely fitting.
            var tiers = new[] { new List<(IReadOnlyList<Item> Items, double Weight)>(), [], [] };
            foreach (var (position, rotation) in Poses(g, room, faces, baseAngle))
            {
                var moved = Move(g, position, rotation);
                if (!Fits(moved, room, fixedObstacles, placed))
                {
                    continue;
                }
                // A piece on the walk to another room only fits; the first two tiers keep that walk clear.
                var onRoute = FloorShapes(moved).Any(sh => throughRoutes.Any(r => sh.Overlaps(r)));
                var tier = onRoute ? 2 : Clear(moved, fixedObstacles, placed, full, 1) ? 0 : Clear(moved, fixedObstacles, placed, reduced, Reduced) ? 1 : 2;
                tiers[tier].Add((moved, 1.0));
            }
            var poses = maxTier switch
            {
                0 => tiers[0],
                1 => [.. tiers[0], .. tiers[1]],
                _ => tiers.First(t => t.Count > 0 || t == tiers[^1]),
            };

            if (poses.Count == 0)
            {
                if (maxTier < 2)
                {
                    return false;
                }
                // Nowhere new fits: it stays, if it still fits where it was.
                var stay = g.Riders.Prepend(g.Anchor).ToList();
                return Fits(stay, room, fixedObstacles, placed) && Try(stay);
            }

            // A few poses, drawn by weight without replacement.
            for (var attempt = 0; attempt < BranchesPerGroup && poses.Count > 0 && budget > 0; attempt++)
            {
                var pick = rng.NextDouble() * poses.Sum(x => x.Weight);
                var at = poses.Count - 1;
                for (var i = 0; i < poses.Count; i++)
                {
                    if ((pick -= poses[i].Weight) <= 0)
                    {
                        at = i;
                        break;
                    }
                }
                var chosen = poses[at].Items;
                poses.RemoveAt(at);
                if (Try(chosen))
                {
                    return true;
                }
            }
            return false;

            bool Try(IReadOnlyList<Item> chosen)
            {
                var (r, p, f, d) = (result.Count, placed.Count, full.Count, reduced.Count);
                result.AddRange(chosen);
                placed.AddRange(chosen.Where(IsFloorPiece).Select(i => new Placed(Shape.Of(i.Footprint()), i.CatalogId, Study.Obstructs(i))));
                full.AddRange(chosen.SelectMany(i => ZonesOf(i, 1)));
                reduced.AddRange(chosen.SelectMany(i => ZonesOf(i, Reduced)));
                if (Place(index + 1))
                {
                    return true;
                }
                result.RemoveRange(r, result.Count - r);
                placed.RemoveRange(p, placed.Count - p);
                full.RemoveRange(f, full.Count - f);
                reduced.RemoveRange(d, reduced.Count - d);
                return false;
            }
        }
    }

    /// <summary>No piece of the group stands in another's clearance, and the group's own clearances reach no wall or piece.</summary>
    private static bool Clear(IReadOnlyList<Item> group, Obstacles fixedObstacles, List<Placed> placed, List<Zone> zones, double share)
    {
        foreach (var item in group.Where(i => IsFloorPiece(i) && Study.Obstructs(i)))
        {
            var shape = Shape.Of(item.Footprint());
            foreach (var z in zones)
            {
                if (!z.Clearance.Allows(item.CatalogId) && shape.Overlaps(z.Shape))
                {
                    return false;
                }
            }
        }
        foreach (var z in group.SelectMany(i => ZonesOf(i, share)))
        {
            foreach (var o in fixedObstacles.Solid)
            {
                if (z.Shape.Overlaps(o))
                {
                    return false;
                }
            }
            foreach (var o in placed)
            {
                if (o.Obstructs && !z.Clearance.Allows(o.CatalogId) && z.Shape.Overlaps(o.Shape))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Front (local +Y) facing <paramref name="normal"/>, in degrees.</summary>
    private static double FacingDegrees(Vec2 normal) => Snapper.NormalizeDegrees(Math.Atan2(-normal.X, normal.Y) * 180 / Math.PI);

    private static IEnumerable<(Vec2 Position, double Rotation)> Poses(Group g, RoomShape room, IReadOnlyList<WallFace> faces, double baseAngle)
    {
        var a = g.Anchor;
        if (g.Def.HugsWall)
        {
            // Back to a wall face, front into the room, sliding along it in 5 cm steps.
            foreach (var f in faces)
            {
                var length = f.A.DistanceTo(f.B);
                if (length < a.Width)
                {
                    continue;
                }
                var d = (f.B - f.A).Normalized();
                var rotation = FacingDegrees(f.Normal);
                for (var t = a.Width / 2; t <= length - a.Width / 2 + 1e-9; t += 0.05)
                {
                    yield return (f.A + d * t + f.Normal * (a.Depth / 2 + 0.01), rotation);
                }
            }
            yield break;
        }

        // Free-standing: a 20 cm grid across the room, square to it.
        var (minX, minY, maxX, maxY) = Polygon.Bounds(room.Polygon);
        var turns = g.Def.Id is "dining-table" or "coffee-table" or "desk" or "rug" ? new[] { 0.0, 90 } : [0.0, 90, 180, 270];
        for (var x = Math.Ceiling(minX / 0.2) * 0.2; x <= maxX; x += 0.2)
        {
            for (var y = Math.Ceiling(minY / 0.2) * 0.2; y <= maxY; y += 0.2)
            {
                var p = new Vec2(Math.Round(x, 3), Math.Round(y, 3));
                if (!Polygon.Contains(room.Polygon, p))
                {
                    continue;
                }
                foreach (var turn in turns)
                {
                    yield return (p, Snapper.NormalizeDegrees(baseAngle + turn));
                }
            }
        }
    }

    /// <summary>The group moved rigidly so its anchor lands at the pose.</summary>
    private static IReadOnlyList<Item> Move(Group g, Vec2 position, double rotation)
    {
        var a = g.Anchor;
        var delta = Snapper.NormalizeDegrees(rotation - a.Rotation);
        var radians = delta * Math.PI / 180;
        var list = new List<Item>(g.Riders.Count + 1) { a with { Position = position, Rotation = rotation } };
        foreach (var r in g.Riders)
        {
            list.Add(r with { Position = position + (r.Position - a.Position).Rotate(radians), Rotation = Snapper.NormalizeDegrees(r.Rotation + delta) });
        }
        return list;
    }

    private static bool IsFloorPiece(Item i) => Furniture.Find(i.CatalogId) is { Placement: Placement.Floor } d && d.Id != "rug";

    private static IEnumerable<Shape> FloorShapes(IEnumerable<Item> items) => items.Where(IsFloorPiece).Select(i => Shape.Of(i.Footprint()));

    /// <summary>Every floor piece of the group inside the room, clear of walls, structure, walkways, placed pieces and, if tall, windows.</summary>
    private static bool Fits(IReadOnlyList<Item> group, RoomShape room, Obstacles fixedObstacles, List<Placed> placed)
    {
        foreach (var item in group.Where(IsFloorPiece))
        {
            var shape = Shape.Of(item.Footprint());
            if (!shape.Points.All(pt => Polygon.Contains(room.Polygon, pt)))
            {
                return false;
            }
            foreach (var o in fixedObstacles.Solid)
            {
                if (shape.Overlaps(o))
                {
                    return false;
                }
            }
            foreach (var o in fixedObstacles.Walkways)
            {
                if (shape.Overlaps(o))
                {
                    return false;
                }
            }
            foreach (var o in placed)
            {
                if (shape.Overlaps(o.Shape))
                {
                    return false;
                }
            }
            foreach (var (strip, sill) in fixedObstacles.Windows)
            {
                if (item.Elevation + item.Height > sill - 0.02 && shape.Overlaps(strip))
                {
                    return false;
                }
            }
        }
        return true;
    }
}
