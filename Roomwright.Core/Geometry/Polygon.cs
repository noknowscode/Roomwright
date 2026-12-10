namespace Roomwright.Core.Geometry;

/// <summary>Plan-polygon helpers. Polygons are vertex lists without a repeated closing vertex.</summary>
public static class Polygon
{
    /// <summary>Signed area (shoelace). Positive for counter-clockwise in the math frame.</summary>
    public static double SignedArea(IReadOnlyList<Vec2> p)
    {
        double a = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            a += p[j].X * p[i].Y - p[i].X * p[j].Y;
        }
        return a / 2;
    }

    public static double Perimeter(IReadOnlyList<Vec2> p)
    {
        double l = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            l += p[i].DistanceTo(p[j]);
        }
        return l;
    }

    public static Vec2 Centroid(IReadOnlyList<Vec2> p)
    {
        double a = 0, cx = 0, cy = 0;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            var f = p[j].X * p[i].Y - p[i].X * p[j].Y;
            a += f;
            cx += (p[j].X + p[i].X) * f;
            cy += (p[j].Y + p[i].Y) * f;
        }
        if (Math.Abs(a) < 1e-12)
        {
            return Average(p);
        }
        return new Vec2(cx / (3 * a), cy / (3 * a));
    }

    public static Vec2 Average(IReadOnlyList<Vec2> p)
    {
        double x = 0, y = 0;
        foreach (var v in p)
        {
            x += v.X;
            y += v.Y;
        }
        return new Vec2(x / p.Count, y / p.Count);
    }

    /// <summary>Even-odd point-in-polygon; works for concave polygons.</summary>
    public static bool Contains(IReadOnlyList<Vec2> p, Vec2 q)
    {
        var inside = false;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            var a = p[i];
            var b = p[j];
            if ((a.Y > q.Y) != (b.Y > q.Y) &&
                q.X < (b.X - a.X) * (q.Y - a.Y) / (b.Y - a.Y) + a.X)
            {
                inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>
    /// A point guaranteed inside a simple polygon: the centroid when it is inside, otherwise the
    /// midpoint of the widest span on the horizontal line through the centroid.
    /// </summary>
    public static Vec2 InteriorPoint(IReadOnlyList<Vec2> p)
    {
        var c = Centroid(p);
        if (Contains(p, c))
        {
            return c;
        }

        foreach (var y in new[] { c.Y, (c.Y + Bounds(p).MinY) / 2, (c.Y + Bounds(p).MaxY) / 2 })
        {
            var xs = new List<double>();
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            {
                var a = p[i];
                var b = p[j];
                if ((a.Y > y) != (b.Y > y))
                {
                    xs.Add(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                }
            }
            xs.Sort();
            double best = -1;
            Vec2 bestPoint = c;
            for (var k = 0; k + 1 < xs.Count; k += 2)
            {
                var w = xs[k + 1] - xs[k];
                if (w > best)
                {
                    best = w;
                    bestPoint = new Vec2((xs[k] + xs[k + 1]) / 2, y);
                }
            }
            if (best > 0)
            {
                return bestPoint;
            }
        }
        return c;
    }

    public static (double MinX, double MinY, double MaxX, double MaxY) Bounds(IEnumerable<Vec2> p)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var v in p)
        {
            minX = Math.Min(minX, v.X);
            minY = Math.Min(minY, v.Y);
            maxX = Math.Max(maxX, v.X);
            maxY = Math.Max(maxY, v.Y);
        }
        return (minX, minY, maxX, maxY);
    }

    public static bool IsConvex(IReadOnlyList<Vec2> p)
    {
        if (p.Count < 3)
        {
            return false;
        }
        var sign = 0;
        for (var i = 0; i < p.Count; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % p.Count];
            var c = p[(i + 2) % p.Count];
            var cr = Vec2.Cross(b - a, c - b);
            if (Math.Abs(cr) < 1e-10)
            {
                continue;
            }
            var s = Math.Sign(cr);
            if (sign == 0)
            {
                sign = s;
            }
            else if (s != sign)
            {
                return false;
            }
        }
        return sign != 0;
    }

    /// <summary>Returns the polygon in counter-clockwise order (positive signed area).</summary>
    public static Vec2[] ToCounterClockwise(IReadOnlyList<Vec2> p)
    {
        var arr = p.ToArray();
        if (SignedArea(arr) < 0)
        {
            Array.Reverse(arr);
        }
        return arr;
    }

    /// <summary>Regular n-gon approximating a circle, counter-clockwise.</summary>
    public static Vec2[] Circle(Vec2 center, double radius, int sides)
    {
        var pts = new Vec2[sides];
        for (var i = 0; i < sides; i++)
        {
            var a = (i + 0.5) * 2 * Math.PI / sides;
            pts[i] = new Vec2(center.X + Math.Cos(a) * radius, center.Y + Math.Sin(a) * radius);
        }
        return pts;
    }

    public static Vec2[] Rectangle(double minX, double minY, double maxX, double maxY) =>
        [new(minX, minY), new(maxX, minY), new(maxX, maxY), new(minX, maxY)];

    /// <summary>
    /// The parts of segment a→b inside a simple polygon (convex or not), as parameter spans in [0, 1]
    /// along the segment, in order.
    /// </summary>
    public static List<(double From, double To)> Inside(IReadOnlyList<Vec2> p, Vec2 a, Vec2 b)
    {
        var cuts = new List<double> { 0, 1 };
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            if (Segment.Intersect(a, b, p[j], p[i], out var t, out _) && t > 0 && t < 1)
            {
                cuts.Add(t);
            }
        }
        cuts.Sort();
        var spans = new List<(double, double)>();
        for (var k = 0; k + 1 < cuts.Count; k++)
        {
            var t0 = cuts[k];
            var t1 = cuts[k + 1];
            if (t1 - t0 < 1e-9 || !Contains(p, Vec2.Lerp(a, b, (t0 + t1) / 2)))
            {
                continue;
            }
            // Join spans that a vertex split in two.
            if (spans.Count > 0 && Math.Abs(spans[^1].Item2 - t0) < 1e-9)
            {
                spans[^1] = (spans[^1].Item1, t1);
            }
            else
            {
                spans.Add((t0, t1));
            }
        }
        return spans;
    }

    /// <summary>Separating-axis overlap test for two convex polygons, with a tolerance that ignores touching.</summary>
    public static bool ConvexOverlap(IReadOnlyList<Vec2> a, IReadOnlyList<Vec2> b, double tolerance = 0.002)
    {
        return !HasSeparatingAxis(a, b, tolerance) && !HasSeparatingAxis(b, a, tolerance);

        static bool HasSeparatingAxis(IReadOnlyList<Vec2> p, IReadOnlyList<Vec2> q, double tol)
        {
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            {
                var axis = (p[i] - p[j]).Perp();
                if (axis.LengthSquared < 1e-14)
                {
                    continue;
                }
                axis = axis.Normalized();
                var (minP, maxP) = Project(p, axis);
                var (minQ, maxQ) = Project(q, axis);
                if (maxP <= minQ + tol || maxQ <= minP + tol)
                {
                    return true;
                }
            }
            return false;
        }

        static (double, double) Project(IReadOnlyList<Vec2> p, Vec2 axis)
        {
            double min = double.MaxValue, max = double.MinValue;
            foreach (var v in p)
            {
                var d = Vec2.Dot(v, axis);
                min = Math.Min(min, d);
                max = Math.Max(max, d);
            }
            return (min, max);
        }
    }
}

/// <summary>Segment helpers on the plan.</summary>
public static class Segment
{
    /// <summary>Parameter t in [0, 1] of the closest point on segment ab to p.</summary>
    public static double ClosestT(Vec2 a, Vec2 b, Vec2 p)
    {
        var ab = b - a;
        var l2 = ab.LengthSquared;
        if (l2 < 1e-14)
        {
            return 0;
        }
        return Math.Clamp(Vec2.Dot(p - a, ab) / l2, 0, 1);
    }

    public static Vec2 ClosestPoint(Vec2 a, Vec2 b, Vec2 p) => Vec2.Lerp(a, b, ClosestT(a, b, p));

    public static double Distance(Vec2 a, Vec2 b, Vec2 p) => ClosestPoint(a, b, p).DistanceTo(p);

    /// <summary>Intersection of segments ab and cd, returning parameters on each.</summary>
    public static bool Intersect(Vec2 a, Vec2 b, Vec2 c, Vec2 d, out double t, out double u)
    {
        var r = b - a;
        var s = d - c;
        var den = Vec2.Cross(r, s);
        t = u = 0;
        if (Math.Abs(den) < 1e-12)
        {
            return false;
        }
        var ac = c - a;
        t = Vec2.Cross(ac, s) / den;
        u = Vec2.Cross(ac, r) / den;
        return t >= 0 && t <= 1 && u >= 0 && u <= 1;
    }

    /// <summary>Intersection of infinite lines (p + t·r) and (q + u·s).</summary>
    public static bool LineIntersect(Vec2 p, Vec2 r, Vec2 q, Vec2 s, out Vec2 point)
    {
        var den = Vec2.Cross(r, s);
        point = p;
        if (Math.Abs(den) < 1e-9)
        {
            return false;
        }
        var t = Vec2.Cross(q - p, s) / den;
        point = p + r * t;
        return true;
    }

    /// <summary>Distance along a ray (origin, unit dir) to segment ab, or +∞.</summary>
    public static double RayDistance(Vec2 origin, Vec2 dir, Vec2 a, Vec2 b)
    {
        var s = b - a;
        var den = Vec2.Cross(dir, s);
        if (Math.Abs(den) < 1e-12)
        {
            return double.PositiveInfinity;
        }
        var ao = a - origin;
        var t = Vec2.Cross(ao, s) / den;
        var u = Vec2.Cross(ao, dir) / den;
        return t >= 0 && u >= 0 && u <= 1 ? t : double.PositiveInfinity;
    }
}
