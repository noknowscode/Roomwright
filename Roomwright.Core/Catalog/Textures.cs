using System.Runtime.CompilerServices;
using Roomwright.Core.Geometry;

namespace Roomwright.Core.Catalog;

/// <summary>
/// Procedural albedo for each <see cref="Pattern"/>, evaluated at surface coordinates in metres.
/// The same function feeds the library swatches, the 3D preview's average colours and the path tracer,
/// so a finish looks the same everywhere it appears.
/// </summary>
public static class Textures
{
    public static Vec3 Albedo(MaterialDef m, double u, double v)
    {
        var albedo = PatternAlbedo(m, u, v);
        if (JointGrid(m) is { } grid && (OnJoint(u, grid.Spacing, grid.Width) || OnJoint(v, grid.Spacing, grid.Width)))
        {
            // Grout and saw cuts darken; terrazzo's divider strips are brass.
            return grid.Strong ? Brass : Mix(albedo, m.Accent * 0.7, 0.8);
        }
        return albedo;
    }

    /// <summary>
    /// Joints a laid floor has on top of its pattern: tile grout for stone tiles, brass strips for
    /// terrazzo, saw cuts for poured concrete. Null for every other material.
    /// </summary>
    public static (double Spacing, double Width, bool Strong)? JointGrid(MaterialDef m) => m.Group != MaterialGroup.Flooring ? null : m.Pattern switch
    {
        Pattern.Marble => (0.6, 0.003, false),
        Pattern.Terrazzo => (1.2, 0.004, true),
        Pattern.Concrete => (2.4, 0.004, false),
        _ => null,
    };

    private static readonly Vec3 Brass = new(0.56, 0.42, 0.19);

    private static bool OnJoint(double x, double spacing, double width)
    {
        var f = x / spacing - Math.Floor(x / spacing);
        return f * spacing < width;
    }

    /// <summary>
    /// The seams of a material's pattern over a box of surface coordinates (metres): board edges and
    /// ends, grout lines, strips and cuts, laid out exactly where <see cref="Albedo"/> draws them, so the
    /// preview's ink lines and the render agree. Strong seams are inlays; the rest are grooves.
    /// </summary>
    /// <summary>The material's seams over a floor polygon in plan coordinates, clipped to it; pieces under a centimetre go.</summary>
    public static List<(Vec2 A, Vec2 B, bool Strong)> SeamsIn(MaterialDef m, IReadOnlyList<Vec2> polygon)
    {
        var (minX, minY, maxX, maxY) = Polygon.Bounds(polygon);
        var result = new List<(Vec2, Vec2, bool)>();
        foreach (var (a, b, strong) in Seams(m, minX, minY, maxX, maxY))
        {
            foreach (var (t0, t1) in Polygon.Inside(polygon, a, b))
            {
                var p = Vec2.Lerp(a, b, t0);
                var q = Vec2.Lerp(a, b, t1);
                if (p.DistanceTo(q) > 0.01)
                {
                    result.Add((p, q, strong));
                }
            }
        }
        return result;
    }

    public static List<(Vec2 A, Vec2 B, bool Strong)> Seams(MaterialDef m, double u0, double v0, double u1, double v1)
    {
        var seams = new List<(Vec2, Vec2, bool)>();
        var s = m.Scale;
        void Add(double ua, double va, double ub, double vb, bool strong = false) => seams.Add((new Vec2(ua * s, va * s), new Vec2(ub * s, vb * s), strong));
        // Work in the pattern's own units, then scale back.
        var a0 = u0 / s;
        var b0 = v0 / s;
        var a1 = u1 / s;
        var b1 = v1 / s;
        switch (m.Pattern)
        {
            case Pattern.Planks:
            case Pattern.WidePlanks:
            {
                var (width, length) = m.Pattern == Pattern.Planks ? (0.19, 1.6) : (0.26, 2.2);
                for (var row = Math.Floor(b0 / width); row * width <= b1; row++)
                {
                    Add(a0, row * width, a1, row * width);
                    var offset = Hash(row, 7.7) * length;
                    for (var col = Math.Floor((a0 + offset) / length); col * length - offset <= a1; col++)
                    {
                        var x = col * length - offset;
                        if (x >= a0)
                        {
                            Add(x, row * width, x, (row + 1) * width);
                        }
                    }
                }
                break;
            }
            case Pattern.Herringbone:
            {
                // Blocks in a 45° lattice of square cells, alternating direction, as Herringbone() draws them.
                const double w = 0.09, l = 0.45;
                var r = Math.Sqrt(2);
                Vec2 Back(double x, double y) => new((x - y) / r, (x + y) / r);
                double xMin = double.MaxValue, xMax = double.MinValue, yMin = double.MaxValue, yMax = double.MinValue;
                foreach (var (u, v) in new[] { (a0, b0), (a1, b0), (a1, b1), (a0, b1) })
                {
                    var x = (u + v) / r;
                    var y = (v - u) / r;
                    xMin = Math.Min(xMin, x);
                    xMax = Math.Max(xMax, x);
                    yMin = Math.Min(yMin, y);
                    yMax = Math.Max(yMax, y);
                }
                for (var cx = Math.Floor(xMin / l); cx * l <= xMax; cx++)
                {
                    for (var cy = Math.Floor(yMin / l); cy * l <= yMax; cy++)
                    {
                        var x0 = cx * l;
                        var y0 = cy * l;
                        var alongX = ((long)(cx + cy) & 1) == 0;
                        for (var k = 0; k < 5; k++)
                        {
                            // Long edges of the five blocks, then the cell's end joint.
                            var (p, q) = alongX
                                ? (Back(x0, y0 + k * w), Back(x0 + l, y0 + k * w))
                                : (Back(x0 + k * w, y0), Back(x0 + k * w, y0 + l));
                            Add(p.X, p.Y, q.X, q.Y);
                        }
                        var (e0, e1) = alongX ? (Back(x0, y0), Back(x0, y0 + l)) : (Back(x0, y0), Back(x0 + l, y0));
                        Add(e0.X, e0.Y, e1.X, e1.Y);
                    }
                }
                break;
            }
            case Pattern.Tiles:
            case Pattern.Subway:
            {
                var (tw, th, bond) = m.Pattern == Pattern.Tiles ? (0.6, 0.6, false) : (0.15, 0.075, true);
                for (var row = Math.Floor(b0 / th); row * th <= b1; row++)
                {
                    Add(a0, row * th, a1, row * th);
                    var shift = bond && ((long)row & 1) == 1 ? tw / 2 : 0;
                    for (var col = Math.Floor((a0 + shift) / tw); col * tw - shift <= a1; col++)
                    {
                        var x = col * tw - shift;
                        if (x >= a0)
                        {
                            Add(x, row * th, x, (row + 1) * th);
                        }
                    }
                }
                break;
            }
        }
        if (JointGrid(m) is { } grid)
        {
            // The grid is in surface metres, unscaled.
            for (var x = Math.Ceiling(u0 / grid.Spacing) * grid.Spacing; x <= u1; x += grid.Spacing)
            {
                seams.Add((new Vec2(x, v0), new Vec2(x, v1), grid.Strong));
            }
            for (var y = Math.Ceiling(v0 / grid.Spacing) * grid.Spacing; y <= v1; y += grid.Spacing)
            {
                seams.Add((new Vec2(u0, y), new Vec2(u1, y), grid.Strong));
            }
        }
        return seams;
    }

    private static Vec3 PatternAlbedo(MaterialDef m, double u, double v)
    {
        var s = m.Scale;
        u /= s;
        v /= s;
        var b = m.BaseColor;
        var a = m.Accent;
        switch (m.Pattern)
        {
            case Pattern.Planks:
                return Planks(b, a, u, v, 0.19, 1.6);
            case Pattern.WidePlanks:
                return Planks(b, a, u, v, 0.26, 2.2);
            case Pattern.Herringbone:
                return Herringbone(b, a, u, v);
            case Pattern.Tiles:
                return Tiles(b, a, u, v, 0.6, 0.6, 0.004, false);
            case Pattern.Subway:
                return Tiles(b, a, u, v, 0.15, 0.075, 0.0025, true);
            case Pattern.Terrazzo:
                return Terrazzo(b, a, u, v);
            case Pattern.Marble:
                return Marble(b, a, u, v);
            case Pattern.Concrete:
                return Mix(b, a, Fbm(u * 1.3, v * 1.3) * 0.7 + Fbm(u * 9, v * 9) * 0.3);
            case Pattern.Plaster:
                return b * (0.97 + 0.05 * (Fbm(u * 2.2, v * 2.2) - 0.5));
            case Pattern.Weave:
            {
                var w = (Math.Sin(u * 2 * Math.PI * 140) * Math.Sin(v * 2 * Math.PI * 140) + 1) * 0.5;
                var n = Fbm(u * 6, v * 6);
                return Mix(b, a, 0.25 * w + 0.35 * n) * (0.96 + 0.06 * Hash(Math.Floor(u * 300), Math.Floor(v * 300)));
            }
            case Pattern.Boucle:
                return Mix(b, a, 0.6 * Fbm(u * 40, v * 40) + 0.2 * Fbm(u * 4, v * 4));
            case Pattern.Slats:
            {
                var x = u / 0.06;
                var f = x - Math.Floor(x);
                var gap = f > 0.78 ? 1.0 : 0.0;
                var grain = WoodGrain(b, b * 0.82, Math.Floor(x) * 0.37 + v * 0.1, v);
                return Mix(grain, a, gap);
            }
            case Pattern.WoodGrain:
                return WoodGrain(b, a, u, v);
            case Pattern.Art:
                return Art(b, a, u, v);
            case Pattern.Brushed:
                return b * (0.93 + 0.1 * Hash(Math.Floor(v * 600), 3.1));
            default:
                return b;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Vec3> Averages = new();

    /// <summary>Mean albedo over a patch, for flat-shaded preview faces (cached per material).</summary>
    public static Vec3 Average(MaterialDef m) => Averages.GetOrAdd(m.Id, _ => ComputeAverage(m));

    private static Vec3 ComputeAverage(MaterialDef m)
    {
        if (m.Pattern is Pattern.None or Pattern.Plaster or Pattern.Brushed)
        {
            return m.BaseColor;
        }
        var sum = Vec3.Zero;
        const int n = 12;
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                sum += Albedo(m, i * 0.173 + 0.05, j * 0.211 + 0.07);
            }
        }
        return sum / (n * n);
    }

    private static Vec3 Planks(Vec3 b, Vec3 a, double u, double v, double width, double length)
    {
        var row = Math.Floor(v / width);
        var offset = Hash(row, 7.7) * length;
        var col = Math.Floor((u + offset) / length);
        var fu = (u + offset) / length - col;
        var fv = v / width - row;
        var seam = fu < 0.004 || fv < 0.025 ? 1.0 : 0.0;
        var tone = 0.84 + 0.3 * Hash(row, col);
        var grain = WoodGrain(b * tone, a * tone, u * 0.6 + row * 3.1, v + col * 1.7);
        return Mix(grain, a * 0.6, seam * 0.75);
    }

    private static Vec3 Herringbone(Vec3 b, Vec3 a, double u, double v)
    {
        const double w = 0.09, l = 0.45;
        // Rotate into a 45° lattice and alternate plank orientation per cell.
        var x = (u + v) / Math.Sqrt(2);
        var y = (v - u) / Math.Sqrt(2);
        var cx = Math.Floor(x / l);
        var cy = Math.Floor(y / l);
        var odd = ((long)(cx + cy) & 1) == 0;
        var lu = odd ? x : y;
        var lv = odd ? y : x;
        var row = Math.Floor(lv / w);
        var fv = lv / w - row;
        var fu = lu / l - Math.Floor(lu / l);
        var seam = fv < 0.04 || fu < 0.01 ? 1.0 : 0.0;
        var tone = 0.85 + 0.28 * Hash(row, Math.Floor(lu / l) + (odd ? 0.5 : 0));
        return Mix(WoodGrain(b * tone, a * tone, lu * 0.7, lv * 2), a * 0.6, seam * 0.7);
    }

    private static Vec3 Tiles(Vec3 b, Vec3 a, double u, double v, double tw, double th, double grout, bool runningBond)
    {
        var row = Math.Floor(v / th);
        var uu = runningBond && ((long)row & 1) == 1 ? u + tw / 2 : u;
        var col = Math.Floor(uu / tw);
        var fu = uu - col * tw;
        var fv = v - row * th;
        var g = fu < grout || fv < grout ? 1.0 : 0.0;
        var tone = 0.95 + 0.08 * Hash(row, col);
        var face = b * tone * (0.97 + 0.05 * Fbm(u * 5, v * 5));
        return Mix(face, a, g);
    }

    private static Vec3 Terrazzo(Vec3 b, Vec3 a, double u, double v)
    {
        var c = b * (0.97 + 0.04 * Fbm(u * 3, v * 3));
        const double cell = 0.035;
        var cu = Math.Floor(u / cell);
        var cv = Math.Floor(v / cell);
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                var hx = cu + dx;
                var hy = cv + dy;
                if (Hash(hx, hy) < 0.55)
                {
                    continue;
                }
                var px = (hx + Hash(hx, hy + 11)) * cell;
                var py = (hy + Hash(hx + 5, hy)) * cell;
                var r = cell * (0.18 + 0.32 * Hash(hx + 3, hy + 9));
                var du = u - px;
                var dv = v - py;
                if (du * du + dv * dv < r * r)
                {
                    var pick = Hash(hx + 17, hy + 23);
                    var chip = pick < 0.4 ? a : pick < 0.7 ? a * 1.35 : new Vec3(0.55, 0.33, 0.22);
                    return chip;
                }
            }
        }
        return c;
    }

    private static Vec3 Marble(Vec3 b, Vec3 a, double u, double v)
    {
        var t = u * 2.1 + v * 1.3 + 2.8 * Fbm(u * 1.6, v * 1.6) + 0.6 * Fbm(u * 6, v * 6);
        var vein = Math.Pow(Math.Abs(Math.Sin(t * Math.PI)), 0.12);
        var fine = Math.Pow(Math.Abs(Math.Sin((u * 7 + v * 4 + 3 * Fbm(u * 4, v * 4)) * Math.PI)), 0.05);
        return Mix(a, b, 0.25 + 0.75 * Math.Min(vein, 0.55 + 0.45 * fine)) * (0.98 + 0.03 * Fbm(u * 12, v * 12));
    }

    private static Vec3 WoodGrain(Vec3 b, Vec3 a, double u, double v)
    {
        var rings = Math.Sin((v * 38 + 6 * Fbm(u * 0.8, v * 3)) * Math.PI);
        var streak = Fbm(u * 0.5, v * 18);
        return Mix(b, a, 0.18 * (rings * 0.5 + 0.5) + 0.35 * streak);
    }

    private static Vec3 Art(Vec3 b, Vec3 a, double u, double v)
    {
        // An abstract print: a paper ground with three soft colour fields.
        var c = b;
        var fields = new (double X, double Y, double R, Vec3 Col)[]
        {
            (0.30, 0.42, 0.20, a),
            (0.62, 0.55, 0.24, new Vec3(0.10, 0.16, 0.22)),
            (0.48, 0.30, 0.12, new Vec3(0.62, 0.46, 0.18)),
        };
        var fu = u - Math.Floor(u);
        var fv = v - Math.Floor(v);
        foreach (var f in fields)
        {
            var d = Math.Sqrt((fu - f.X) * (fu - f.X) + (fv - f.Y) * (fv - f.Y));
            if (d < f.R)
            {
                c = Mix(c, f.Col, Math.Clamp((f.R - d) / 0.01, 0, 1) * 0.92);
            }
        }
        return c * (0.97 + 0.05 * Fbm(u * 30, v * 30));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 Mix(Vec3 x, Vec3 y, double t) => x + (y - x) * Math.Clamp(t, 0, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Hash(double x, double y)
    {
        var h = (long)x * 374761393L + (long)y * 668265263L;
        h = (h ^ (h >> 13)) * 1274126177L;
        h ^= h >> 16;
        return (h & 0xFFFFFF) / (double)0x1000000;
    }

    public static double ValueNoise(double x, double y)
    {
        var ix = Math.Floor(x);
        var iy = Math.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        var ux = fx * fx * (3 - 2 * fx);
        var uy = fy * fy * (3 - 2 * fy);
        var a = Hash(ix, iy);
        var b = Hash(ix + 1, iy);
        var c = Hash(ix, iy + 1);
        var d = Hash(ix + 1, iy + 1);
        return a + (b - a) * ux + (c - a) * uy + (a - b - c + d) * ux * uy;
    }

    public static double Fbm(double x, double y)
    {
        double sum = 0, amp = 0.5, norm = 0;
        for (var o = 0; o < 3; o++)
        {
            sum += ValueNoise(x, y) * amp;
            norm += amp;
            x = x * 2.03 + 17.1;
            y = y * 2.03 + 9.2;
            amp *= 0.5;
        }
        return sum / norm;
    }
}
