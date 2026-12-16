using System.Collections.Immutable;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;

namespace Roomwright.Core.Plan;

/// <summary>What one fix did: closed a gap, trimmed a stub past a junction, or merged walls drawn over each other.</summary>
public enum WallFixKind
{
    Gap,
    Overshoot,
    Overlap,
}

/// <summary>Where a fix happened on the plan.</summary>
public sealed record WallFixMark(WallFixKind Kind, Vec2 At);

/// <summary>The fixed project and the marks of what changed. With no marks, <see cref="Project"/> is the input unchanged.</summary>
public sealed record WallFixResult(Project Project, IReadOnlyList<WallFixMark> Marks)
{
    public int Gaps => Marks.Count(m => m.Kind == WallFixKind.Gap);
    public int Overshoots => Marks.Count(m => m.Kind == WallFixKind.Overshoot);
    public int Overlaps => Marks.Count(m => m.Kind == WallFixKind.Overlap);
    public bool Changed => Marks.Count > 0;

    /// <summary>What a fix would do, for the button: "2 gaps and 1 overlap to fix".</summary>
    public string Pending => Changed
        ? $"{Join(Count(Gaps, "gap"), Count(Overshoots, "overshoot"), Count(Overlaps, "overlap"))} to fix"
        : "Every wall end is joined";

    /// <summary>What a fix did, for the toast: "closed 2 gaps and merged 1 overlap".</summary>
    public string Done => Join(
        Gaps > 0 ? $"closed {Count(Gaps, "gap")}" : null,
        Overshoots > 0 ? $"trimmed {Count(Overshoots, "overshoot")}" : null,
        Overlaps > 0 ? $"merged {Count(Overlaps, "overlap")}" : null);

    private static string? Count(int n, string noun) => n == 0 ? null : $"{n} {noun}{(n == 1 ? "" : "s")}";

    private static string Join(params string?[] parts)
    {
        var p = parts.OfType<string>().ToList();
        return p.Count <= 1 ? string.Concat(p) : $"{string.Join(", ", p.Take(p.Count - 1))} and {p[^1]}";
    }
}

/// <summary>
/// Tidies walls that miss each other by up to <see cref="Reach"/>, which <see cref="WallGraph.Normalize"/>
/// (3 mm) leaves alone: walls drawn over each other are merged onto one centreline, stubs that run past a
/// corner or a crossed wall are trimmed, and loose ends are joined to the nearest end, corner or wall ahead.
/// Openings keep their place on the plan; furniture, columns and stairs stay put.
/// </summary>
public static class WallFix
{
    /// <summary>The farthest a wall end moves, and the longest stub trimmed.</summary>
    public const double Reach = 0.25;

    /// <summary>A hit on another wall this close to its end joins that end instead, so no sliver wall is made.</summary>
    private const double CornerSnap = 0.15;

    private const double Touch = WallGraph.MergeTolerance * 2;
    private static readonly double ParallelSine = Math.Sin(3 * Math.PI / 180);
    private static readonly double StraightCosine = Math.Cos(3 * Math.PI / 180);
    private static readonly double SkewSine = Math.Sin(10 * Math.PI / 180);

    public static WallFixResult Fix(Project project)
    {
        var marks = new List<WallFixMark>();
        var p = WallGraph.Normalize(project);
        var guard = 4 * p.Walls.Length + 16;

        while (guard-- > 0 && MergeOverlap(p) is (var merged, var overlap))
        {
            p = merged;
            marks.Add(overlap);
        }
        p = TrimOvershoots(p, marks);
        while (guard-- > 0 && CloseGap(p) is (var closed, var gap))
        {
            p = closed;
            marks.Add(gap);
        }
        p = TrimOvershoots(p, marks);

        return new WallFixResult(marks.Count == 0 ? project : p, marks);
    }

    // ── Overlaps ───────────────────────────────────────────────────────────

    /// <summary>Two walls within 3° of parallel whose bodies overlap: the lesser one moves onto the keeper's centreline.</summary>
    private static (Project, WallFixMark)? MergeOverlap(Project p)
    {
        var walls = p.Walls;
        for (var i = 0; i < walls.Length; i++)
        {
            for (var j = i + 1; j < walls.Length; j++)
            {
                if (Math.Abs(Vec2.Cross(walls[i].Direction, walls[j].Direction)) > ParallelSine)
                {
                    continue;
                }
                var (keep, move) = Keeper(walls[i], walls[j]);
                var offA = Vec2.Dot(move.A - keep.A, keep.Normal);
                var offB = Vec2.Dot(move.B - keep.A, keep.Normal);
                var off = Math.Max(Math.Abs(offA), Math.Abs(offB));
                if (off <= WallGraph.MergeTolerance || off >= (keep.Thickness + move.Thickness) / 2 - 0.005)
                {
                    continue; // already on one line (Normalize's job), or apart with at most their faces touching
                }
                var sa = Vec2.Dot(move.A - keep.A, keep.Direction);
                var sb = Vec2.Dot(move.B - keep.A, keep.Direction);
                var s0 = Math.Max(0, Math.Min(sa, sb));
                var s1 = Math.Min(keep.Length, Math.Max(sa, sb));
                if (s1 - s0 <= WallGraph.MinWallLength)
                {
                    continue;
                }
                var moved = MoveEnds(p, [(move.A, move.A - keep.Normal * offA), (move.B, move.B - keep.Normal * offB)]);
                return (WallGraph.Normalize(moved), new WallFixMark(WallFixKind.Overlap, keep.PointAt((s0 + s1) / 2)));
            }
        }
        return null;
    }

    private static (Wall Keep, Wall Move) Keeper(Wall a, Wall b) =>
        a.Structural != b.Structural ? (a.Structural ? (a, b) : (b, a))
        : b.Length > a.Length + 1e-9 ? (b, a)
        : (a, b);

    // ── Overshoots ─────────────────────────────────────────────────────────

    /// <summary>
    /// Removes stubs no longer than <see cref="Reach"/> that have one loose end and carry straight on from a
    /// wall at a junction of three or more: what is left past a corner or a crossed wall.
    /// </summary>
    private static Project TrimOvershoots(Project p, List<WallFixMark> marks)
    {
        for (var guard = p.Walls.Length; guard > 0; guard--)
        {
            if (FindOvershoot(p) is not (var wall, var junction))
            {
                break;
            }
            p = WallGraph.Normalize(p with { Walls = p.Walls.Remove(wall) });
            marks.Add(new WallFixMark(WallFixKind.Overshoot, junction));
        }
        return p;
    }

    private static (Wall, Vec2)? FindOvershoot(Project p)
    {
        foreach (var w in p.Walls)
        {
            if (w.Length > Reach || p.Openings.Any(o => o.WallId == w.Id))
            {
                continue;
            }
            foreach (var (free, joint) in new[] { (w.A, w.B), (w.B, w.A) })
            {
                if (Degree(p, free) != 1 || Degree(p, joint) < 3)
                {
                    continue;
                }
                var outward = (free - joint).Normalized();
                var straight = p.Walls.Any(o => o.Id != w.Id && FarEnd(o, joint) is { } far &&
                    Vec2.Dot((joint - far).Normalized(), outward) >= StraightCosine);
                if (straight)
                {
                    return (w, joint);
                }
            }
        }
        return null;
    }

    // ── Gaps ───────────────────────────────────────────────────────────────

    private sealed record Candidate(double Cost, (Vec2 From, Vec2 To)[] Moves, Vec2 At);

    /// <summary>Applies the cheapest join of one loose end (the least total movement), or returns null when none is in reach.</summary>
    private static (Project, WallFixMark)? CloseGap(Project p)
    {
        var loose = new List<(Wall Wall, Vec2 End, Vec2 Out)>();
        var nodes = new List<Vec2>();
        foreach (var w in p.Walls)
        {
            foreach (var (end, other) in new[] { (w.A, w.B), (w.B, w.A) })
            {
                if (Degree(p, end) == 1)
                {
                    loose.Add((w, end, (end - other).Normalized()));
                }
                else if (!nodes.Any(n => n.DistanceTo(end) <= Touch))
                {
                    nodes.Add(end);
                }
            }
        }

        Candidate? best = null;
        void Offer(Candidate c)
        {
            if (best is null || c.Cost < best.Cost - 1e-9)
            {
                best = c;
            }
        }

        foreach (var (w, e, d) in loose)
        {
            // Another loose end: meet where the centrelines cross, or halfway when they run on one line.
            foreach (var (v, f, dv) in loose)
            {
                if (v.Id == w.Id || e.DistanceTo(f) > Reach)
                {
                    continue;
                }
                if (Math.Abs(Vec2.Cross(d, dv)) >= SkewSine)
                {
                    if (Segment.LineIntersect(e, d, f, dv, out var x) &&
                        x.DistanceTo(e) <= Reach && x.DistanceTo(f) <= Reach && Keeps(w, e, x) && Keeps(v, f, x))
                    {
                        Offer(new(x.DistanceTo(e) + x.DistanceTo(f), [(e, x), (f, x)], x));
                    }
                }
                else if (Math.Abs(Vec2.Cross(d, f - e)) <= 0.03 && Vec2.Dot(d, f - e) > 0 && Vec2.Dot(d, dv) < 0)
                {
                    var mid = Vec2.Lerp(e, f, 0.5);
                    Offer(new(e.DistanceTo(f), [(e, mid), (f, mid)], mid));
                }
            }

            // A joined corner nearby.
            foreach (var q in nodes)
            {
                var dist = e.DistanceTo(q);
                if (dist <= Reach && Keeps(w, e, q))
                {
                    Offer(new(dist, [(e, q)], q));
                }
            }

            // Another wall straight ahead: extend onto its centreline.
            foreach (var v in p.Walls)
            {
                if (v.Id == w.Id || Math.Abs(Vec2.Cross(d, v.Direction)) < SkewSine)
                {
                    continue;
                }
                var t = Segment.RayDistance(e, d, v.A, v.B);
                if (t > Reach)
                {
                    continue;
                }
                var x = e + d * t;
                if (x.DistanceTo(v.A) >= CornerSnap && x.DistanceTo(v.B) >= CornerSnap)
                {
                    Offer(new(t, [(e, x)], x));
                }
            }
        }

        if (best is null)
        {
            return null;
        }
        return (WallGraph.Normalize(MoveEnds(p, best.Moves)), new WallFixMark(WallFixKind.Gap, best.At));
    }

    /// <summary>Moving end <paramref name="e"/> to <paramref name="x"/> leaves the wall at least 10 cm long and within 30° of its old direction.</summary>
    private static bool Keeps(Wall w, Vec2 e, Vec2 x)
    {
        var other = e.DistanceTo(w.A) <= Touch ? w.B : w.A;
        var before = e - other;
        var after = x - other;
        return after.Length >= 0.1 && Vec2.Dot(before.Normalized(), after.Normalized()) >= Math.Cos(Math.PI / 6);
    }

    // ── Shared ─────────────────────────────────────────────────────────────

    /// <summary>How many walls end at a point.</summary>
    private static int Degree(Project p, Vec2 at) =>
        p.Walls.Count(w => w.A.DistanceTo(at) <= Touch || w.B.DistanceTo(at) <= Touch);

    private static Vec2? FarEnd(Wall w, Vec2 at) =>
        w.A.DistanceTo(at) <= Touch ? w.B : w.B.DistanceTo(at) <= Touch ? w.A : null;

    /// <summary>Moves every wall end at each From to its To; openings are re-measured so they stay where they are on the plan.</summary>
    private static Project MoveEnds(Project p, IReadOnlyList<(Vec2 From, Vec2 To)> moves)
    {
        Vec2 Map(Vec2 v)
        {
            foreach (var (from, to) in moves)
            {
                if (v.DistanceTo(from) <= Touch)
                {
                    return to;
                }
            }
            return v;
        }

        var walls = ImmutableArray.CreateBuilder<Wall>(p.Walls.Length);
        var openings = p.Openings.ToBuilder();
        foreach (var w in p.Walls)
        {
            var next = w with { A = Map(w.A), B = Map(w.B) };
            if (next.Length < WallGraph.MinWallLength)
            {
                continue;
            }
            if (next.A != w.A || next.B != w.B)
            {
                for (var i = 0; i < openings.Count; i++)
                {
                    if (openings[i].WallId == w.Id)
                    {
                        var centre = w.PointAt(openings[i].Offset);
                        openings[i] = openings[i] with { Offset = Vec2.Dot(centre - next.A, next.Direction) };
                    }
                }
            }
            walls.Add(next);
        }
        return p with { Walls = walls.ToImmutable(), Openings = openings.ToImmutable() };
    }
}
