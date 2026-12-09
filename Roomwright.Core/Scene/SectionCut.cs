using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Scene;

/// <summary>A level on a section's dimension string: a height above the floor and what sits there.</summary>
public readonly record struct SectionLevel(double Height, string Name);

/// <summary>
/// The geometry of a section cut: what stays (the half the section looks into), where the cut plane
/// crosses solids, and the levels a section drawing dimensions. The 3D preview clips its faces with
/// these and caps what it cut.
/// </summary>
public static class SectionCut
{
    /// <summary>How far a point lies into the kept half, in metres; negative is cut away.</summary>
    public static double Side(SectionLine s, Vec2 p) => Vec2.Dot(p - s.A, s.Looking);

    /// <summary>A point's distance along the cut line from A.</summary>
    public static double Along(SectionLine s, Vec2 p) => Vec2.Dot(p - s.A, s.Direction);

    /// <summary>The point on the cut line at distance <paramref name="t"/> from A.</summary>
    public static Vec2 At(SectionLine s, double t) => s.A + s.Direction * t;

    /// <summary>The part of a plan polygon in the kept half, or null when none of it is.</summary>
    public static Vec2[]? Clip(IReadOnlyList<Vec2> polygon, SectionLine s)
    {
        var output = new List<Vec2>(polygon.Count + 2);
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            var da = Side(s, a);
            var db = Side(s, b);
            if (da >= 0)
            {
                output.Add(a);
            }
            if ((da >= 0) != (db >= 0))
            {
                output.Add(Vec2.Lerp(a, b, da / (da - db)));
            }
        }
        return output.Count >= 3 ? output.ToArray() : null;
    }

    /// <summary>
    /// Sutherland–Hodgman against the vertical cut plane, for a 3D face. Bit i of <paramref name="edges"/>
    /// marks edge i (point i to i+1) as a drawn edge; the clipped face keeps the flags of the pieces of
    /// those edges, and the new edge along the cut is drawn. Null when the face is cut away entirely.
    /// </summary>
    public static (Vec3[] Points, byte Edges)? Clip(IReadOnlyList<Vec3> points, byte edges, SectionLine s)
    {
        var n = points.Count;
        var inside = 0;
        for (var i = 0; i < n; i++)
        {
            if (Side(s, points[i].ToPlan()) >= -1e-9)
            {
                inside++;
            }
        }
        if (inside == n)
        {
            return (points as Vec3[] ?? points.ToArray(), edges);
        }
        if (inside == 0)
        {
            return null;
        }

        var output = new List<(Vec3 Point, bool Edge)>(n + 2);
        for (var i = 0; i < n; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % n];
            var da = Side(s, a.ToPlan());
            var db = Side(s, b.ToPlan());
            var edge = i >= 8 || (edges & (1 << i)) != 0;
            if (da >= 0)
            {
                // The edge leaving a kept point runs along edge i, to b or to the crossing.
                output.Add((a, edge));
                if (db < 0)
                {
                    // From the exit crossing, the face runs along the cut to where it comes back in.
                    output.Add((Vec3.Lerp(a, b, da / (da - db)), true));
                }
            }
            else if (db >= 0)
            {
                output.Add((Vec3.Lerp(a, b, da / (da - db)), edge));
            }
        }
        if (output.Count < 3)
        {
            return null;
        }
        byte flags = 0;
        for (var i = 0; i < output.Count && i < 8; i++)
        {
            if (output[i].Edge)
            {
                flags |= (byte)(1 << i);
            }
        }
        return (output.Select(o => o.Point).ToArray(), flags);
    }

    /// <summary>
    /// Where the cut line runs inside a plan polygon, as (from, to) distances along the line from A,
    /// in order. A convex polygon gives at most one span.
    /// </summary>
    public static IReadOnlyList<(double From, double To)> Spans(IReadOnlyList<Vec2> polygon, SectionLine s)
    {
        var hits = new List<double>();
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            var da = Side(s, a);
            var db = Side(s, b);
            // Half-open, so a vertex on the line counts once and an edge along it not at all.
            if ((da > 0) != (db > 0))
            {
                hits.Add(Along(s, Vec2.Lerp(a, b, da / (da - db))));
            }
        }
        hits.Sort();
        var spans = new List<(double, double)>();
        for (var i = 0; i + 1 < hits.Count; i += 2)
        {
            if (hits[i + 1] - hits[i] > 1e-6)
            {
                spans.Add((hits[i], hits[i + 1]));
            }
        }
        return spans;
    }

    /// <summary>Where the cut crosses the building, from its first wall face to its last, or null when it misses.</summary>
    public static (double From, double To)? Extent(Project project, SectionLine s)
    {
        var plan = PlanModel.For(project);
        double from = double.MaxValue, to = double.MinValue;
        foreach (var quad in plan.Footprints.Values)
        {
            foreach (var (a, b) in Spans(quad, s))
            {
                from = Math.Min(from, a);
                to = Math.Max(to, b);
            }
        }
        foreach (var room in plan.Rooms)
        {
            foreach (var (a, b) in Spans(room.Polygon, s))
            {
                from = Math.Min(from, a);
                to = Math.Max(to, b);
            }
        }
        return from < to ? (from, to) : null;
    }

    /// <summary>
    /// The levels a section dimensions: the floor, each ceiling the cut passes under, and the sill and
    /// head of the windows it cuts or looks at (those on walls facing the cut, in the kept half).
    /// Lowest first; heights closer than a centimetre are one level.
    /// </summary>
    public static IReadOnlyList<SectionLevel> Levels(Project project, SectionLine s)
    {
        var plan = PlanModel.For(project);
        var levels = new List<SectionLevel> { new(0, "Floor") };
        foreach (var room in plan.Rooms)
        {
            if (Spans(room.Polygon, s).Count > 0)
            {
                levels.Add(new SectionLevel(room.Info.CeilingHeight, "Ceiling"));
            }
        }
        foreach (var os in plan.Openings)
        {
            if (os.Opening.Kind != OpeningKind.Window)
            {
                continue;
            }
            var cut = (Side(s, os.Start) > 0) != (Side(s, os.End) > 0);
            var facing = Math.Abs(Vec2.Dot(os.Wall.Direction, s.Direction)) > 0.7 && Side(s, os.Center) > 0;
            if (cut || facing)
            {
                levels.Add(new SectionLevel(os.Opening.Sill, "Sill"));
                levels.Add(new SectionLevel(os.Opening.Sill + os.Opening.Height, "Head"));
            }
        }
        var merged = new List<SectionLevel>();
        foreach (var level in levels.OrderBy(l => l.Height))
        {
            if (merged.Count > 0 && level.Height - merged[^1].Height < 0.01)
            {
                continue;
            }
            merged.Add(level);
        }
        return merged;
    }
}
