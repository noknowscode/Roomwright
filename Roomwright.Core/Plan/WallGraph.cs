using System.Collections.Immutable;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;

namespace Roomwright.Core.Plan;

/// <summary>
/// Keeps the wall set a clean planar graph: walls meet only at their ends. Walls are split where an
/// end lands on another wall (a T-junction) or where two walls cross; nearby ends are merged; zero-length
/// and duplicate walls are dropped. Openings follow the piece that holds their centre. Rooms are the
/// bounded faces of this graph.
/// </summary>
public static class WallGraph
{
    public const double MergeTolerance = 0.003;
    public const double MinWallLength = 0.02;

    /// <summary>Normalizes walls and openings, then re-syncs room identities.</summary>
    public static Project Normalize(Project project)
    {
        var walls = MergeEndpoints(project.Walls);
        var (split, pieces) = SplitAtJunctions(walls);
        var (deduped, aliases) = RemoveDuplicates(split);
        deduped = MergeEndpoints(deduped);

        var openings = ReassignOpenings(project.Openings, walls, pieces, aliases, deduped);
        var result = project with { Walls = deduped, Openings = openings };
        return SyncRooms(result);
    }

    private static ImmutableArray<Wall> MergeEndpoints(ImmutableArray<Wall> walls)
    {
        var reps = new List<Vec2>();
        Vec2 Rep(Vec2 p)
        {
            foreach (var r in reps)
            {
                if (r.DistanceTo(p) <= MergeTolerance)
                {
                    return r;
                }
            }
            reps.Add(p);
            return p;
        }

        var builder = ImmutableArray.CreateBuilder<Wall>(walls.Length);
        foreach (var w in walls)
        {
            var a = Rep(w.A);
            var b = Rep(w.B);
            if (a.DistanceTo(b) >= MinWallLength)
            {
                builder.Add(w with { A = a, B = b });
            }
        }
        return builder.ToImmutable();
    }

    private sealed record Piece(Wall Wall, double Start, double End);

    private static (ImmutableArray<Wall> Walls, Dictionary<string, List<Piece>> Pieces) SplitAtJunctions(ImmutableArray<Wall> walls)
    {
        var result = ImmutableArray.CreateBuilder<Wall>();
        var pieces = new Dictionary<string, List<Piece>>();

        for (var i = 0; i < walls.Length; i++)
        {
            var w = walls[i];
            var len = w.Length;
            var ts = new List<double>();
            var minT = MergeTolerance / len;

            for (var j = 0; j < walls.Length; j++)
            {
                if (i == j)
                {
                    continue;
                }
                var o = walls[j];
                foreach (var p in new[] { o.A, o.B })
                {
                    var t = Segment.ClosestT(w.A, w.B, p);
                    if (t > minT && t < 1 - minT && Vec2.Lerp(w.A, w.B, t).DistanceTo(p) <= MergeTolerance)
                    {
                        ts.Add(t);
                    }
                }
                if (Segment.Intersect(w.A, w.B, o.A, o.B, out var ti, out var ui) &&
                    ti > minT && ti < 1 - minT && ui > MergeTolerance / o.Length && ui < 1 - MergeTolerance / o.Length)
                {
                    ts.Add(ti);
                }
            }

            ts.Sort();
            var cuts = new List<double> { 0 };
            foreach (var t in ts)
            {
                if ((t - cuts[^1]) * len > MinWallLength)
                {
                    cuts.Add(t);
                }
            }
            if ((1 - cuts[^1]) * len <= MinWallLength && cuts.Count > 1)
            {
                cuts.RemoveAt(cuts.Count - 1);
            }
            cuts.Add(1);

            var list = new List<Piece>();
            for (var k = 0; k + 1 < cuts.Count; k++)
            {
                var a = Vec2.Lerp(w.A, w.B, cuts[k]);
                var b = Vec2.Lerp(w.A, w.B, cuts[k + 1]);
                var piece = w with { Id = k == 0 ? w.Id : Ids.New("w"), A = a, B = b };
                result.Add(piece);
                list.Add(new Piece(piece, cuts[k] * len, cuts[k + 1] * len));
            }
            pieces[w.Id] = list;
        }
        return (result.ToImmutable(), pieces);
    }

    private static (ImmutableArray<Wall> Walls, Dictionary<string, (string Id, bool Reversed)> Aliases) RemoveDuplicates(ImmutableArray<Wall> walls)
    {
        var kept = ImmutableArray.CreateBuilder<Wall>();
        var aliases = new Dictionary<string, (string, bool)>();
        foreach (var w in walls)
        {
            var dup = kept.FirstOrDefault(k =>
                (k.A.DistanceTo(w.A) <= MergeTolerance && k.B.DistanceTo(w.B) <= MergeTolerance) ||
                (k.A.DistanceTo(w.B) <= MergeTolerance && k.B.DistanceTo(w.A) <= MergeTolerance));
            if (dup is null)
            {
                kept.Add(w);
            }
            else
            {
                aliases[w.Id] = (dup.Id, dup.A.DistanceTo(w.A) > MergeTolerance);
            }
        }
        return (kept.ToImmutable(), aliases);
    }

    private static ImmutableArray<Opening> ReassignOpenings(
        ImmutableArray<Opening> openings,
        ImmutableArray<Wall> originalWalls,
        Dictionary<string, List<Piece>> pieces,
        Dictionary<string, (string Id, bool Reversed)> aliases,
        ImmutableArray<Wall> finalWalls)
    {
        var builder = ImmutableArray.CreateBuilder<Opening>();
        foreach (var o in openings)
        {
            if (!pieces.TryGetValue(o.WallId, out var list) || list.Count == 0)
            {
                continue; // wall deleted: the opening goes with it
            }
            var piece = list.FirstOrDefault(p => o.Offset >= p.Start && o.Offset < p.End) ?? list[^1];
            var wallId = piece.Wall.Id;
            var offset = o.Offset - piece.Start;
            var pieceLength = piece.End - piece.Start;
            if (aliases.TryGetValue(wallId, out var alias))
            {
                wallId = alias.Id;
                if (alias.Reversed)
                {
                    offset = pieceLength - offset;
                }
            }

            var wall = finalWalls.FirstOrDefault(w => w.Id == wallId);
            if (wall is null)
            {
                continue;
            }
            var half = Math.Min(o.Width, wall.Length - 0.1) / 2;
            offset = Math.Clamp(offset, Math.Min(half + 0.05, wall.Length / 2), Math.Max(wall.Length - half - 0.05, wall.Length / 2));
            builder.Add(o with { WallId = wallId, Offset = offset });
        }
        return builder.ToImmutable();
    }

    /// <summary>
    /// Detects rooms as the bounded faces of the wall graph (dangling walls pruned first) and returns
    /// their centreline polygons in counter-clockwise order.
    /// </summary>
    public static List<Vec2[]> DetectRoomPolygons(IReadOnlyList<Wall> walls)
    {
        var nodes = new List<Vec2>();
        int NodeOf(Vec2 p)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].DistanceTo(p) <= MergeTolerance * 2)
                {
                    return i;
                }
            }
            nodes.Add(p);
            return nodes.Count - 1;
        }

        var edges = new HashSet<(int, int)>();
        foreach (var w in walls)
        {
            var a = NodeOf(w.A);
            var b = NodeOf(w.B);
            if (a != b)
            {
                edges.Add((Math.Min(a, b), Math.Max(a, b)));
            }
        }

        var adj = new Dictionary<int, HashSet<int>>();
        foreach (var (a, b) in edges)
        {
            (adj.TryGetValue(a, out var la) ? la : adj[a] = []).Add(b);
            (adj.TryGetValue(b, out var lb) ? lb : adj[b] = []).Add(a);
        }

        // Prune dangling walls: they bound nothing.
        bool pruned;
        do
        {
            pruned = false;
            foreach (var (n, set) in adj.ToList())
            {
                if (set.Count <= 1)
                {
                    foreach (var m in set)
                    {
                        adj[m].Remove(n);
                    }
                    adj.Remove(n);
                    pruned = true;
                }
            }
        }
        while (pruned);

        double Angle(int from, int to) => Math.Atan2(nodes[to].Y - nodes[from].Y, nodes[to].X - nodes[from].X);

        var sorted = adj.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(m => Angle(kv.Key, m)).ToList());
        var visited = new HashSet<(int, int)>();
        var faces = new List<Vec2[]>();

        foreach (var (start, outs) in sorted)
        {
            foreach (var first in outs)
            {
                if (visited.Contains((start, first)))
                {
                    continue;
                }
                var face = new List<int>();
                int u = start, v = first;
                var guard = 0;
                while (!visited.Contains((u, v)) && guard++ < 10_000)
                {
                    visited.Add((u, v));
                    face.Add(u);
                    // At v, take the outgoing edge just before the reverse edge (v→u) in angular order:
                    // this walks each bounded face with its interior on the left (counter-clockwise).
                    var around = sorted[v];
                    var idx = around.IndexOf(u);
                    var next = around[(idx - 1 + around.Count) % around.Count];
                    u = v;
                    v = next;
                }
                if (face.Count >= 3)
                {
                    var poly = face.Select(i => nodes[i]).ToArray();
                    if (Polygon.SignedArea(poly) > 0.2)
                    {
                        faces.Add(Simplify(poly));
                    }
                }
            }
        }
        return faces;
    }

    /// <summary>Removes collinear vertices (e.g. where a wall was split for a T-junction on the far side).</summary>
    private static Vec2[] Simplify(Vec2[] poly)
    {
        var list = poly.ToList();
        var changed = true;
        while (changed && list.Count > 3)
        {
            changed = false;
            for (var i = 0; i < list.Count; i++)
            {
                var a = list[(i - 1 + list.Count) % list.Count];
                var b = list[i];
                var c = list[(i + 1) % list.Count];
                if (Math.Abs(Vec2.Cross(b - a, c - b)) < 1e-6 && Vec2.Dot(b - a, c - b) > 0)
                {
                    list.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        return list.ToArray();
    }

    /// <summary>Matches detected room polygons to persistent <see cref="RoomInfo"/> records by anchor point.</summary>
    public static Project SyncRooms(Project project)
    {
        var polygons = DetectRoomPolygons(project.Walls).OrderByDescending(p => Polygon.SignedArea(p)).ToList();
        var unused = project.Rooms.ToList();
        var result = ImmutableArray.CreateBuilder<RoomInfo>();
        var counter = project.Rooms.Length;

        foreach (var poly in polygons)
        {
            var anchor = Polygon.InteriorPoint(poly);
            var match = unused.FirstOrDefault(r => Polygon.Contains(poly, r.Anchor));
            if (match is not null)
            {
                unused.Remove(match);
                result.Add(match with { Anchor = anchor });
            }
            else
            {
                string name;
                do
                {
                    name = $"Room {++counter}";
                }
                while (project.Rooms.Any(r => r.Name == name) || result.Any(r => r.Name == name));

                var height = project.Walls
                    .Where(w => poly.Any(p => p.DistanceTo(w.A) < 0.01) && poly.Any(p => p.DistanceTo(w.B) < 0.01))
                    .Select(w => w.Height)
                    .DefaultIfEmpty(project.DefaultWallHeight)
                    .Max();
                result.Add(new RoomInfo(Ids.New("r"), name, anchor, height));
            }
        }
        return project with { Rooms = result.ToImmutable() };
    }
}
