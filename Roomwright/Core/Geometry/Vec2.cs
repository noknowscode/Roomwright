namespace Roomwright.Core.Geometry;

/// <summary>
/// A point or direction on the floor plan, in metres. X runs right, Y runs down the screen
/// (south). In 3D the plan's Y becomes Z: plan (x, y) is world (x, 0, y).
/// </summary>
public readonly record struct Vec2(double X, double Y)
{
    public static readonly Vec2 Zero = new(0, 0);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static Vec2 operator *(double s, Vec2 a) => new(a.X * s, a.Y * s);
    public static Vec2 operator /(Vec2 a, double s) => new(a.X / s, a.Y / s);

    public double Length => Math.Sqrt(X * X + Y * Y);
    public double LengthSquared => X * X + Y * Y;

    public Vec2 Normalized()
    {
        var l = Length;
        return l < 1e-12 ? Zero : new Vec2(X / l, Y / l);
    }

    /// <summary>Rotates +90° in the plan's math frame: (x, y) → (−y, x).</summary>
    public Vec2 Perp() => new(-Y, X);

    public Vec2 Rotate(double radians)
    {
        var c = Math.Cos(radians);
        var s = Math.Sin(radians);
        return new Vec2(X * c - Y * s, X * s + Y * c);
    }

    public double DistanceTo(Vec2 other) => (this - other).Length;

    public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;
    public static Vec2 Lerp(Vec2 a, Vec2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    public Vec3 ToWorld(double y = 0) => new(X, y, Y);

    public override string ToString() => FormattableString.Invariant($"({X:0.###}, {Y:0.###})");
}
