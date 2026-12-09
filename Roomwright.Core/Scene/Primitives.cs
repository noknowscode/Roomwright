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
    public readonly bool Intersects(in Vec3 o, in Vec3 inv, double tMax)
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
        return tmax >= Math.Max(tmin, 0) && tmin < tMax;
    }
}

public abstract class Prim
{
    public required Surface Surface { get; init; }
    public Aabb Bounds;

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
        if (!Geometry.Polygon.Contains(Polygon, new Vec2(p.X, p.Z)))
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
}

/// <summary>The infinite ground outside, just below the floors.</summary>
public sealed class GroundPrim : Prim
{
    public double Y { get; init; } = -0.02;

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
        tMax = t;
        hit.T = t;
        hit.Point = ray.Origin + ray.Dir * t;
        hit.Normal = Vec3.UnitY;
        hit.Prim = this;
        return true;
    }
}

/// <summary>Bounding volume hierarchy over the finite primitives (median split on the widest axis).</summary>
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

    private readonly Prim[] _prims;
    private readonly List<Node> _nodes = [];

    public Bvh(IEnumerable<Prim> prims)
    {
        _prims = prims.ToArray();
        if (_prims.Length > 0)
        {
            Build(0, _prims.Length);
        }
    }

    private int Build(int start, int count)
    {
        var box = Aabb.Empty;
        for (var i = start; i < start + count; i++)
        {
            box = box.Union(_prims[i].Bounds);
        }
        var index = _nodes.Count;
        _nodes.Add(default);
        if (count <= 4)
        {
            _nodes[index] = new Node { Box = box, Left = -1, Right = -1, Start = start, Count = count };
            return index;
        }
        var ext = box.Max - box.Min;
        var axis = ext.X > ext.Y && ext.X > ext.Z ? 0 : ext.Y > ext.Z ? 1 : 2;
        Array.Sort(_prims, start, count, Comparer<Prim>.Create((a, b) =>
        {
            var ca = a.Bounds.Center;
            var cb = b.Bounds.Center;
            return axis switch { 0 => ca.X.CompareTo(cb.X), 1 => ca.Y.CompareTo(cb.Y), _ => ca.Z.CompareTo(cb.Z) };
        }));
        var half = count / 2;
        var left = Build(start, half);
        var right = Build(start + half, count - half);
        _nodes[index] = new Node { Box = box, Left = left, Right = right, Start = 0, Count = 0 };
        return index;
    }

    public bool Intersect(in Ray ray, double tMin, ref double tMax, ref Hit hit, Func<Prim, bool>? skip = null)
    {
        if (_nodes.Count == 0)
        {
            return false;
        }
        var inv = new Vec3(1 / ray.Dir.X, 1 / ray.Dir.Y, 1 / ray.Dir.Z);
        Span<int> stack = stackalloc int[64];
        var sp = 0;
        stack[sp++] = 0;
        var found = false;
        while (sp > 0)
        {
            var node = _nodes[stack[--sp]];
            if (!node.Box.Intersects(ray.Origin, inv, tMax))
            {
                continue;
            }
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
            }
            else if (sp < 62)
            {
                stack[sp++] = node.Left;
                stack[sp++] = node.Right;
            }
        }
        return found;
    }
}
