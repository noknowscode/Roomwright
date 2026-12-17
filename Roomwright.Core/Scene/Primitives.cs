using System.Runtime.CompilerServices;
using Roomwright.Core.Geometry;

namespace Roomwright.Core.Scene;

public readonly record struct Ray(Vec3 Origin, Vec3 Dir);

public struct Hit
{
    public double T;
    public Vec3 Point;
    public Vec3 Normal;
    public Prim Prim;
}

public enum SurfaceKind
{
    Solid,
    /// <summary>Wall: its finish comes from the room on the side that was hit.</summary>
    Wall,
    Floor,
    Ceiling,
    Ground,
    Glass,
    /// <summary>Lamp shade or diffuser: glows, never blocks light.</summary>
    Shade,
    /// <summary>A visible emitter (opal globe).</summary>
    Emitter,
}

public enum UvMode
{
    Plan,
    WallAlong,
    Box,
}

public enum EntityKind
{
    Room,
    Wall,
    Opening,
    Item,
    Column,
    Stair,
}

public readonly record struct Entity(EntityKind Kind, string Id);

/// <summary>Shading inputs carried by every primitive.</summary>
public sealed class Surface
{
    public int Material = -1;
    public SurfaceKind Kind;
    public UvMode Uv;
    public Vec2 WallOrigin;
    public Vec2 WallDir;
    public bool HasTint;
    public Vec3 Tint;
    public Vec3 Emission;
    public int Entity = -1;
    public string? Slot;
}

public struct Aabb
{
    public Vec3 Min;
    public Vec3 Max;

    public Aabb(Vec3 min, Vec3 max)
    {
        Min = min;
        Max = max;
    }

    public static Aabb Empty => new(new Vec3(double.MaxValue, double.MaxValue, double.MaxValue), new Vec3(double.MinValue, double.MinValue, double.MinValue));

    public readonly Vec3 Center => (Min + Max) * 0.5;

    public readonly Aabb Union(Aabb b) => new(Vec3.Min(Min, b.Min), Vec3.Max(Max, b.Max));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Intersects(in Vec3 o, in Vec3 inv, double tMax) => Intersects(o, inv, tMax, out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Intersects(in Vec3 o, in Vec3 inv, double tMax, out double tNear)
    {
        var t1 = (Min.X - o.X) * inv.X;
        var t2 = (Max.X - o.X) * inv.X;
        var tmin = Math.Min(t1, t2);
        var tmax = Math.Max(t1, t2);
        t1 = (Min.Y - o.Y) * inv.Y;
        t2 = (Max.Y - o.Y) * inv.Y;
        tmin = Math.Max(tmin, Math.Min(t1, t2));
        tmax = Math.Min(tmax, Math.Max(t1, t2));
        t1 = (Min.Z - o.Z) * inv.Z;
        t2 = (Max.Z - o.Z) * inv.Z;
        tmin = Math.Max(tmin, Math.Min(t1, t2));
        tmax = Math.Min(tmax, Math.Max(t1, t2));
        tNear = tmin;
        return tmax >= Math.Max(tmin, 0) && tmin < tMax;
    }
}

public enum MarkKind : byte
{
    /// <summary>A seam, groove or gap in the line ink.</summary>
    Line,
    /// <summary>A joint or stitch in the faint ink.</summary>
    Faint,
    /// <summary>A screw head, rivet or button at <see cref="SurfaceMark.A"/>.</summary>
    Dot,
}

/// <summary>A line or dot drawn on a primitive's surface, in world space. Only the preview draws marks.</summary>
public readonly record struct SurfaceMark(Vec3 A, Vec3 B, MarkKind Kind);

public abstract class Prim
{
    public required Surface Surface { get; init; }
    public Aabb Bounds;

    /// <summary>Lines and dots on this primitive's surface (seams, joints, screws), or null.</summary>
    public List<SurfaceMark>? Marks;

    /// <summary>Drawn by the preview only: small parts the path tracer and picking skip.</summary>
    public bool PreviewOnly;

    public void AddMark(SurfaceMark mark) => (Marks ??= []).Add(mark);

    public abstract bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit);
}

/// <summary>
/// A convex polygon on the plan extruded between two heights: walls, boxes and cylinders all use it,
/// including rotated furniture. Intersection clips the ray against every face plane.
/// </summary>
public sealed class PrismPrim : Prim
{
    public Vec2[] Polygon { get; }
    public double Y0 { get; }
    public double Y1 { get; }
    private readonly double[] _nx;
    private readonly double[] _nz;
    private readonly double[] _d;

    /// <summary>
    /// The underside and the steps up to the next slice are hidden behind trim (the wall strips over an arch, under
    /// its lining): the preview draws neither, so a face it can't sort against the trim never shows through.
    /// </summary>
    public bool UndersideHidden;

    public PrismPrim(Vec2[] polygonCcw, double y0, double y1)
    {
        Polygon = polygonCcw;
        Y0 = y0;
        Y1 = y1;
        var n = polygonCcw.Length;
        _nx = new double[n];
        _nz = new double[n];
        _d = new double[n];
        for (var i = 0; i < n; i++)
        {
            var a = polygonCcw[i];
            var b = polygonCcw[(i + 1) % n];
            var e = (b - a).Normalized();
            // Outward normal of a counter-clockwise polygon edge.
            _nx[i] = e.Y;
            _nz[i] = -e.X;
            _d[i] = _nx[i] * a.X + _nz[i] * a.Y;
        }
        var (minX, minY, maxX, maxY) = Geometry.Polygon.Bounds(polygonCcw);
        Bounds = new Aabb(new Vec3(minX, y0, minY), new Vec3(maxX, y1, maxY));
    }

    public override bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit)
    {
        var o = ray.Origin;
        var d = ray.Dir;
        double tEnter = double.MinValue, tExit = double.MaxValue;
        var enterNormal = Vec3.Zero;

        // Bottom and top.
        if (Math.Abs(d.Y) < 1e-12)
        {
            if (o.Y < Y0 || o.Y > Y1)
            {
                return false;
            }
        }
        else
        {
            var t0 = (Y0 - o.Y) / d.Y;
            var t1 = (Y1 - o.Y) / d.Y;
            if (d.Y > 0)
            {
                tEnter = t0;
                enterNormal = new Vec3(0, -1, 0);
                tExit = t1;
            }
            else
            {
                tEnter = t1;
                enterNormal = new Vec3(0, 1, 0);
                tExit = t0;
            }
        }

        for (var i = 0; i < _d.Length; i++)
        {
            var denom = _nx[i] * d.X + _nz[i] * d.Z;
            var num = _d[i] - (_nx[i] * o.X + _nz[i] * o.Z);
            if (Math.Abs(denom) < 1e-12)
            {
                if (num < 0)
                {
                    return false;
                }
                continue;
            }
            var t = num / denom;
            if (denom < 0)
            {
                if (t > tEnter)
                {
                    tEnter = t;
                    enterNormal = new Vec3(_nx[i], 0, _nz[i]);
                }
            }
            else if (t < tExit)
            {
                tExit = t;
            }
            if (tEnter > tExit)
            {
                return false;
            }
        }

        if (tEnter <= tMin || tEnter >= tMax || tEnter > tExit)
        {
            return false;
        }
        tMax = tEnter;
        hit.T = tEnter;
        hit.Point = o + d * tEnter;
        hit.Normal = enterNormal;
        hit.Prim = this;
        return true;
    }
}

/// <summary>
/// A box at any orientation: the stair's handrail and its sloped strings. <see cref="Axes"/> are
/// orthonormal; the box spans ±<see cref="Half"/> along them from <see cref="Center"/>.
/// </summary>
public sealed class BoxPrim : Prim
{
    public Vec3 Center { get; }
    public Vec3[] Axes { get; }
    public Vec3 Half { get; }

    /// <summary>The box carries on into the next one of a chain at its −U end (an arch band): no end face, no ink across the joint.</summary>
    public bool JoinStart;

    /// <summary>The box carries on into the next one of a chain at its +U end.</summary>
    public bool JoinEnd;

    public BoxPrim(Vec3 center, Vec3 axisU, Vec3 axisV, Vec3 half)
    {
        var u = axisU.Normalized();
        var w = Vec3.Cross(u, axisV).Normalized();
        var v = Vec3.Cross(w, u);
        Center = center;
        Axes = [u, v, w];
        Half = half;
        var ext = new Vec3(
            Math.Abs(u.X) * half.X + Math.Abs(v.X) * half.Y + Math.Abs(w.X) * half.Z,
            Math.Abs(u.Y) * half.X + Math.Abs(v.Y) * half.Y + Math.Abs(w.Y) * half.Z,
            Math.Abs(u.Z) * half.X + Math.Abs(v.Z) * half.Y + Math.Abs(w.Z) * half.Z);
        Bounds = new Aabb(center - ext, center + ext);
    }

    /// <summary>The eight corners: bit 0 picks +U, bit 1 +V, bit 2 +W.</summary>
    public Vec3 Corner(int i) =>
        Center
        + Axes[0] * ((i & 1) != 0 ? Half.X : -Half.X)
        + Axes[1] * ((i & 2) != 0 ? Half.Y : -Half.Y)
        + Axes[2] * ((i & 4) != 0 ? Half.Z : -Half.Z);

    public override bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit)
    {
        var rel = ray.Origin - Center;
        double tEnter = double.MinValue, tExit = double.MaxValue;
        var enter = Vec3.Zero;
        for (var k = 0; k < 3; k++)
        {
            var axis = Axes[k];
            var h = k == 0 ? Half.X : k == 1 ? Half.Y : Half.Z;
            var o = Vec3.Dot(rel, axis);
            var d = Vec3.Dot(ray.Dir, axis);
            if (Math.Abs(d) < 1e-12)
            {
                if (o < -h || o > h)
                {
                    return false;
                }
                continue;
            }
            var t0 = (-h - o) / d;
            var t1 = (h - o) / d;
            var n = -axis;
            if (t0 > t1)
            {
                (t0, t1) = (t1, t0);
                n = axis;
            }
            if (t0 > tEnter)
            {
                tEnter = t0;
                enter = n;
            }
            tExit = Math.Min(tExit, t1);
            if (tEnter > tExit)
            {
                return false;
            }
        }
        if (tEnter <= tMin || tEnter >= tMax)
        {
            return false;
        }
        tMax = tEnter;
        hit.T = tEnter;
        hit.Point = ray.Origin + ray.Dir * tEnter;
        hit.Normal = enter;
        hit.Prim = this;
        return true;
    }
}

public sealed class SpherePrim : Prim
{
    public Vec3 Center { get; }
    public double Radius { get; }

    public SpherePrim(Vec3 center, double radius)
    {
        Center = center;
        Radius = radius;
        Bounds = new Aabb(center - new Vec3(radius, radius, radius), center + new Vec3(radius, radius, radius));
    }

    public override bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit)
    {
        var oc = ray.Origin - Center;
        var b = Vec3.Dot(oc, ray.Dir);
        var c = oc.LengthSquared - Radius * Radius;
        var disc = b * b - c;
        if (disc < 0)
        {
            return false;
        }
        var sq = Math.Sqrt(disc);
        var t = -b - sq;
        if (t <= tMin)
        {
            t = -b + sq;
            if (t <= tMin || c < 0)
            {
                return false; // ignore hits from inside
            }
        }
        if (t >= tMax)
        {
            return false;
        }
        tMax = t;
        hit.T = t;
        hit.Point = ray.Origin + ray.Dir * t;
        hit.Normal = (hit.Point - Center) / Radius;
        hit.Prim = this;
        return true;
    }
}

/// <summary>A horizontal polygon (floor or ceiling); concave outlines are fine.</summary>
public sealed class FlatPolyPrim : Prim
{
    public Vec2[] Polygon { get; }
    public double Y { get; }
    public bool FacesUp { get; }
    /// <summary>Openings cut through it, such as a stairwell going down.</summary>
    public IReadOnlyList<Vec2[]> Holes { get; init; } = [];

    public FlatPolyPrim(Vec2[] polygon, double y, bool facesUp)
    {
        Polygon = polygon;
        Y = y;
        FacesUp = facesUp;
        var (minX, minY, maxX, maxY) = Geometry.Polygon.Bounds(polygon);
        Bounds = new Aabb(new Vec3(minX, y - 1e-4, minY), new Vec3(maxX, y + 1e-4, maxY));
    }

    public override bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit)
    {
        var dy = ray.Dir.Y;
        if (FacesUp ? dy >= -1e-12 : dy <= 1e-12)
        {
            return false;
        }
        var t = (Y - ray.Origin.Y) / dy;
        if (t <= tMin || t >= tMax)
        {
            return false;
        }
        var p = ray.Origin + ray.Dir * t;
        var q = new Vec2(p.X, p.Z);
        if (!Geometry.Polygon.Contains(Polygon, q) || InHole(Holes, q))
        {
            return false;
        }
        tMax = t;
        hit.T = t;
        hit.Point = p;
        hit.Normal = FacesUp ? Vec3.UnitY : -Vec3.UnitY;
        hit.Prim = this;
        return true;
    }

    internal static bool InHole(IReadOnlyList<Vec2[]> holes, Vec2 p)
    {
        foreach (var h in holes)
        {
            if (Geometry.Polygon.Contains(h, p))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>The infinite ground outside, just below the floors.</summary>
public sealed class GroundPrim : Prim
{
    public double Y { get; init; } = -0.02;
    /// <summary>Stairwells going down: the ground stops there so the flight shows through.</summary>
    public IReadOnlyList<Vec2[]> Holes { get; init; } = [];

    public override bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit)
    {
        if (ray.Dir.Y >= -1e-9)
        {
            return false;
        }
        var t = (Y - ray.Origin.Y) / ray.Dir.Y;
        if (t <= tMin || t >= tMax)
        {
            return false;
        }
        var p = ray.Origin + ray.Dir * t;
        if (FlatPolyPrim.InHole(Holes, new Vec2(p.X, p.Z)))
        {
            return false;
        }
        tMax = t;
        hit.T = t;
        hit.Point = p;
        hit.Normal = Vec3.UnitY;
        hit.Prim = this;
        return true;
    }
}

/// <summary>
/// Bounding volume hierarchy over the finite primitives: a binned surface-area-heuristic build, which
/// suits rooms full of long thin walls far better than a median split, and front-to-back traversal.
/// <see cref="Occluded"/> is the shadow-ray query: it stops at the first opaque hit.
/// </summary>
public sealed class Bvh
{
    private struct Node
    {
        public Aabb Box;
        public int Left;
        public int Right;
        public int Start;
        public int Count;
    }

    private const int Bins = 12;
    private readonly Prim[] _prims;
    private readonly Node[] _nodes;

    /// <summary>The prims the tracer and picking see.</summary>
    public IReadOnlyList<Prim> Prims => _prims;

    public Bvh(IEnumerable<Prim> prims)
    {
        _prims = prims.ToArray();
        var nodes = new List<Node>(Math.Max(1, _prims.Length * 2));
        if (_prims.Length > 0)
        {
            Build(nodes, 0, _prims.Length);
        }
        _nodes = [.. nodes];
    }

    private int Build(List<Node> nodes, int start, int count)
    {
        var box = Aabb.Empty;
        var centroids = Aabb.Empty;
        for (var i = start; i < start + count; i++)
        {
            box = box.Union(_prims[i].Bounds);
            var c = _prims[i].Bounds.Center;
            centroids = centroids.Union(new Aabb(c, c));
        }
        var index = nodes.Count;
        nodes.Add(default);
        if (count <= 2)
        {
            nodes[index] = new Node { Box = box, Left = -1, Right = -1, Start = start, Count = count };
            return index;
        }

        // Pick the axis and bin boundary with the lowest SAH cost.
        var bestAxis = -1;
        var bestSplit = 0.0;
        var bestCost = Area(box) * count; // cost of keeping a leaf
        Span<int> binCount = stackalloc int[Bins];
        Span<Aabb> binBox = stackalloc Aabb[Bins];
        for (var axis = 0; axis < 3; axis++)
        {
            var lo = Axis(centroids.Min, axis);
            var hi = Axis(centroids.Max, axis);
            if (hi - lo < 1e-9)
            {
                continue;
            }
            binCount.Clear();
            binBox.Fill(Aabb.Empty);
            for (var i = start; i < start + count; i++)
            {
                var b = Math.Min(Bins - 1, (int)((Axis(_prims[i].Bounds.Center, axis) - lo) / (hi - lo) * Bins));
                binCount[b]++;
                binBox[b] = binBox[b].Union(_prims[i].Bounds);
            }
            for (var split = 1; split < Bins; split++)
            {
                var lb = Aabb.Empty;
                var rb = Aabb.Empty;
                int lc = 0, rc = 0;
                for (var b = 0; b < split; b++)
                {
                    if (binCount[b] > 0)
                    {
                        lb = lb.Union(binBox[b]);
                        lc += binCount[b];
                    }
                }
                for (var b = split; b < Bins; b++)
                {
                    if (binCount[b] > 0)
                    {
                        rb = rb.Union(binBox[b]);
                        rc += binCount[b];
                    }
                }
                if (lc == 0 || rc == 0)
                {
                    continue;
                }
                var cost = 0.5 * Area(box) + Area(lb) * lc + Area(rb) * rc;
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestAxis = axis;
                    bestSplit = lo + (hi - lo) * split / Bins;
                }
            }
        }

        if (bestAxis < 0)
        {
            if (count <= 6)
            {
                nodes[index] = new Node { Box = box, Left = -1, Right = -1, Start = start, Count = count };
                return index;
            }
            // Everything shares a centroid: split by order.
            bestAxis = 0;
            bestSplit = double.NaN;
        }

        int mid;
        if (double.IsNaN(bestSplit))
        {
            mid = start + count / 2;
        }
        else
        {
            var axis = bestAxis;
            var split = bestSplit;
            mid = start;
            for (var i = start; i < start + count; i++)
            {
                if (Axis(_prims[i].Bounds.Center, axis) < split)
                {
                    (_prims[i], _prims[mid]) = (_prims[mid], _prims[i]);
                    mid++;
                }
            }
            if (mid == start || mid == start + count)
            {
                mid = start + count / 2;
            }
        }

        var left = Build(nodes, start, mid - start);
        var right = Build(nodes, mid, start + count - mid);
        nodes[index] = new Node { Box = box, Left = left, Right = right };
        return index;
    }

    private static double Axis(Vec3 v, int axis) => axis switch { 0 => v.X, 1 => v.Y, _ => v.Z };

    private static double Area(Aabb b)
    {
        var e = b.Max - b.Min;
        return e.X < 0 ? 0 : 2 * (e.X * e.Y + e.Y * e.Z + e.Z * e.X);
    }

    /// <summary>Closest hit between <paramref name="tMin"/> and <paramref name="tMax"/>, optionally skipping some primitives.</summary>
    public bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit, Func<Prim, bool>? skip = null)
    {
        if (_nodes.Length == 0)
        {
            return false;
        }
        var o = ray.Origin;
        var inv = new Vec3(1 / ray.Dir.X, 1 / ray.Dir.Y, 1 / ray.Dir.Z);
        if (!_nodes[0].Box.Intersects(o, inv, tMax, out var tRoot))
        {
            return false;
        }
        // Each node is pushed with the distance where the ray enters its box, tested once by its
        // parent. tMax only shrinks, so on the pop a comparison redoes that test exactly.
        Span<int> stack = stackalloc int[64];
        Span<double> enter = stackalloc double[64];
        var sp = 0;
        stack[sp] = 0;
        enter[sp++] = tRoot;
        var found = false;
        while (sp > 0)
        {
            --sp;
            if (enter[sp] >= tMax)
            {
                continue;
            }
            ref readonly var node = ref _nodes[stack[sp]];
            if (node.Left < 0)
            {
                for (var i = node.Start; i < node.Start + node.Count; i++)
                {
                    var p = _prims[i];
                    if (skip is not null && skip(p))
                    {
                        continue;
                    }
                    if (p.Intersect(ray, tMin, ref tMax, ref hit))
                    {
                        found = true;
                    }
                }
                continue;
            }
            // Visit the nearer child first so later boxes are culled by the closer hit.
            var hl = _nodes[node.Left].Box.Intersects(o, inv, tMax, out var tl);
            var hr = _nodes[node.Right].Box.Intersects(o, inv, tMax, out var tr);
            if (hl && hr)
            {
                if (tl <= tr)
                {
                    stack[sp] = node.Right;
                    enter[sp++] = tr;
                    stack[sp] = node.Left;
                    enter[sp++] = tl;
                }
                else
                {
                    stack[sp] = node.Left;
                    enter[sp++] = tl;
                    stack[sp] = node.Right;
                    enter[sp++] = tr;
                }
            }
            else if (hl)
            {
                stack[sp] = node.Left;
                enter[sp++] = tl;
            }
            else if (hr)
            {
                stack[sp] = node.Right;
                enter[sp++] = tr;
            }
        }
        return found;
    }

    /// <summary>True when an opaque primitive lies on the ray before <paramref name="tMax"/>. Lamp shades, glass and bulbs let light through.</summary>
    public bool Occluded(in Ray ray, double tMin, double tMax)
    {
        if (_nodes.Length == 0)
        {
            return false;
        }
        var o = ray.Origin;
        var inv = new Vec3(1 / ray.Dir.X, 1 / ray.Dir.Y, 1 / ray.Dir.Z);
        Span<int> stack = stackalloc int[64];
        var sp = 0;
        stack[sp++] = 0;
        Hit hit = default;
        while (sp > 0)
        {
            ref readonly var node = ref _nodes[stack[--sp]];
            if (!node.Box.Intersects(o, inv, tMax, out _))
            {
                continue;
            }
            if (node.Left < 0)
            {
                for (var i = node.Start; i < node.Start + node.Count; i++)
                {
                    var p = _prims[i];
                    if (p.Surface.Kind is SurfaceKind.Shade or SurfaceKind.Glass or SurfaceKind.Emitter)
                    {
                        continue;
                    }
                    var t = tMax;
                    if (p.Intersect(ray, tMin, ref t, ref hit))
                    {
                        return true;
                    }
                }
                continue;
            }
            stack[sp++] = node.Left;
            stack[sp++] = node.Right;
        }
        return false;
    }
}
