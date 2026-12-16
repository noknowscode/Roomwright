using System.Runtime.CompilerServices;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;

namespace Roomwright.Core.Plan;

/// <summary>A detected room: its persistent info and its current centreline polygon.</summary>
public sealed record RoomShape(RoomInfo Info, Vec2[] Polygon, double Area, double FloorArea, Vec2 LabelPoint);

/// <summary>One side face of a wall, as a segment with the outward normal of that side.</summary>
public readonly record struct WallFace(string WallId, Vec2 A, Vec2 B, Vec2 Normal, string? RoomId);

/// <summary>An opening placed on its wall: the two end points on the centreline and whether it opens to the outside.</summary>
public sealed record OpeningShape(Opening Opening, Wall Wall, Vec2 Start, Vec2 End, Vec2 Center, bool IsExterior);

/// <summary>
/// Geometry derived from a <see cref="Project"/>: rooms, mitred wall footprints, wall faces and
/// placed openings. Computed once per project instance and cached; projects are immutable.
/// </summary>
public sealed class PlanModel
{
    private static readonly ConditionalWeakTable<Project, PlanModel> Cache = new();

    public Project Project { get; }
    public IReadOnlyList<RoomShape> Rooms { get; }
    public IReadOnlyDictionary<string, Vec2[]> Footprints { get; }
    public IReadOnlyList<WallFace> Faces { get; }
    public IReadOnlyList<OpeningShape> Openings { get; }

    private PlanModel(Project project)
    {
        Project = project;
        Rooms = BuildRooms(project);
        Footprints = WallFootprints.Compute(project.Walls);
        Faces = BuildFaces(project, Footprints, Rooms);
        Openings = project.Openings
            .Select(o => (o, w: project.FindWall(o.WallId)))
            .Where(x => x.w is not null)
            .Select(x => Place(x.o, x.w!))
            .ToList();
    }

    public static PlanModel For(Project project) => Cache.GetValue(project, p => new PlanModel(p));

    public RoomShape? RoomAt(Vec2 p)
    {
        foreach (var r in Rooms)
        {
            if (Polygon.Contains(r.Polygon, p))
            {
                return r;
            }
        }
        return null;
    }

    public RoomShape? FindRoom(string id) => Rooms.FirstOrDefault(r => r.Info.Id == id);

    /// <summary>
    /// Whether a wall runs along one side of a stair (-1 left, +1 right, in the stair's own frame):
    /// two of three probes just past that side land in a wall. A walled side takes a closed string;
    /// an open one, the balustrade.
    /// </summary>
    public bool WallAlongside(Stair stair, int side)
    {
        var hl = stair.Length / 2;
        var probes = 0;
        foreach (var y in new[] { -hl * 0.5, 0, hl * 0.5 })
        {
            var probe = stair.LocalToPlan(new Vec2(side * (stair.Width / 2 + 0.06), y));
            if (Footprints.Values.Any(fp => Polygon.Contains(fp, probe)))
            {
                probes++;
            }
        }
        return probes >= 2;
    }

    /// <summary>
    /// Whether a wall closes the end of a stair on this floor (the foot going up, the head going down): two of
    /// three probes just past that end land in a wall. Such a stair is entered from the side, beside its end step.
    /// </summary>
    public bool WallAcrossEnd(Stair stair)
    {
        var hw = stair.Width / 2;
        var y = -stair.Length / 2 - 0.06;
        var probes = new[] { -hw * 0.5, 0, hw * 0.5 }
            .Count(x => Footprints.Values.Any(fp => Polygon.Contains(fp, stair.LocalToPlan(new Vec2(x, y)))));
        return probes >= 2;
    }

    private OpeningShape Place(Opening o, Wall w)
    {
        var start = w.PointAt(o.Offset - o.Width / 2);
        var end = w.PointAt(o.Offset + o.Width / 2);
        var center = w.PointAt(o.Offset);
        var probe = w.Thickness / 2 + 0.06;
        var left = RoomAt(center + w.Normal * probe) is not null;
        var right = RoomAt(center - w.Normal * probe) is not null;
        return new OpeningShape(o, w, start, end, center, !(left && right));
    }

    private static List<RoomShape> BuildRooms(Project project)
    {
        var polygons = WallGraph.DetectRoomPolygons(project.Walls);
        var avgThickness = project.Walls.IsEmpty ? project.DefaultWallThickness : project.Walls.Average(w => w.Thickness);
        var rooms = new List<RoomShape>();
        foreach (var poly in polygons)
        {
            var info = project.Rooms.FirstOrDefault(r => Polygon.Contains(poly, r.Anchor))
                ?? new RoomInfo("unsynced", "Room", Polygon.InteriorPoint(poly), project.DefaultWallHeight);
            if (rooms.Any(r => r.Info.Id == info.Id))
            {
                continue;
            }
            var area = Polygon.SignedArea(poly);
            // Clear floor area: centreline area less half a wall all round.
            var floor = Math.Max(0, area - Polygon.Perimeter(poly) * avgThickness / 2);
            rooms.Add(new RoomShape(info, poly, area, floor, Polygon.InteriorPoint(poly)));
        }
        return rooms;
    }

    private static List<WallFace> BuildFaces(Project project, IReadOnlyDictionary<string, Vec2[]> footprints, IReadOnlyList<RoomShape> rooms)
    {
        var faces = new List<WallFace>();
        foreach (var w in project.Walls)
        {
            if (!footprints.TryGetValue(w.Id, out var q))
            {
                continue;
            }
            var n = w.Normal;
            // Footprint order: leftA, leftB, rightB, rightA.
            faces.Add(MakeFace(w.Id, q[0], q[1], n));
            faces.Add(MakeFace(w.Id, q[3], q[2], -n));
        }
        return faces;

        WallFace MakeFace(string id, Vec2 a, Vec2 b, Vec2 normal)
        {
            var mid = Vec2.Lerp(a, b, 0.5) + normal * 0.05;
            var room = rooms.FirstOrDefault(r => Polygon.Contains(r.Polygon, mid));
            return new WallFace(id, a, b, normal, room?.Info.Id);
        }
    }
}

/// <summary>
/// Mitred wall outlines. At every junction each wall's left side meets the right side of the next wall
/// counter-clockwise, so L-corners, T-junctions and crossings close cleanly without overlaps.
/// </summary>
public static class WallFootprints
{
    /// <summary>Returns, per wall id, the quad [leftA, leftB, rightB, rightA] ("left" is the wall's +Normal side).</summary>
    public static Dictionary<string, Vec2[]> Compute(IReadOnlyList<Wall> walls)
    {
        var nodes = new List<(Vec2 P, List<(Wall W, bool AtA)> Ends)>();
        void AddEnd(Vec2 p, Wall w, bool atA)
        {
            foreach (var n in nodes)
            {
                if (n.P.DistanceTo(p) <= WallGraph.MergeTolerance * 2)
                {
                    n.Ends.Add((w, atA));
                    return;
                }
            }
            nodes.Add((p, [(w, atA)]));
        }
        foreach (var w in walls)
        {
            AddEnd(w.A, w, true);
            AddEnd(w.B, w, false);
        }

        var corners = new Dictionary<(string, bool), (Vec2 Plus, Vec2 Minus)>();
        foreach (var (p, ends) in nodes)
        {
            // Directions leaving the node, sorted counter-clockwise.
            var spokes = ends
                .Select(e => (e.W, e.AtA, Dir: e.AtA ? e.W.Direction : -e.W.Direction, H: e.W.Thickness / 2))
                .OrderBy(s => Math.Atan2(s.Dir.Y, s.Dir.X))
                .ToList();

            for (var i = 0; i < spokes.Count; i++)
            {
                var s = spokes[i];
                var perp = s.Dir.Perp();
                var plusBase = p + perp * s.H;
                var minusBase = p - perp * s.H;
                Vec2 plus = plusBase, minus = minusBase;
                if (spokes.Count > 1)
                {
                    var next = spokes[(i + 1) % spokes.Count];      // counter-clockwise neighbour
                    var prev = spokes[(i - 1 + spokes.Count) % spokes.Count]; // clockwise neighbour
                    plus = Miter(plusBase, s.Dir, p - next.Dir.Perp() * next.H, next.Dir, p, s.H);
                    minus = Miter(minusBase, s.Dir, p + prev.Dir.Perp() * prev.H, prev.Dir, p, s.H);
                }
                corners[(s.W.Id, s.AtA)] = (plus, minus);
            }
        }

        var result = new Dictionary<string, Vec2[]>();
        foreach (var w in walls)
        {
            var a = corners[(w.Id, true)];
            var b = corners[(w.Id, false)];
            // At A the leaving direction is +Direction, so "plus" is the wall's left side.
            // At B the leaving direction is −Direction, so "plus" is the wall's right side.
            result[w.Id] = [a.Plus, b.Minus, b.Plus, a.Minus];
        }
        return result;
    }

    private static Vec2 Miter(Vec2 p1, Vec2 d1, Vec2 p2, Vec2 d2, Vec2 node, double h)
    {
        if (!Segment.LineIntersect(p1, d1, p2, d2, out var q))
        {
            return p1;
        }
        // Very sharp corners would throw the mitre far away; fall back to a square end.
        return q.DistanceTo(node) > h * 6 ? p1 : q;
    }

    /// <summary>
    /// Cuts a wall footprint between distances s0 and s1 along the centreline (perpendicular cuts),
    /// keeping the mitred end where the cut reaches the wall's end.
    /// </summary>
    public static Vec2[] Slice(Wall w, Vec2[] quad, double s0, double s1)
    {
        var d = w.Direction;
        var n = w.Normal;
        var h = w.Thickness / 2;
        var len = w.Length;
        var leftA = s0 <= 1e-6 ? quad[0] : w.A + d * s0 + n * h;
        var rightA = s0 <= 1e-6 ? quad[3] : w.A + d * s0 - n * h;
        var leftB = s1 >= len - 1e-6 ? quad[1] : w.A + d * s1 + n * h;
        var rightB = s1 >= len - 1e-6 ? quad[2] : w.A + d * s1 - n * h;
        return [leftA, leftB, rightB, rightA];
    }
}
