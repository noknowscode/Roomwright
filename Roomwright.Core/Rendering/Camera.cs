using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;

namespace Roomwright.Core.Rendering;

/// <summary>
/// A pinhole camera shared by the 3D preview (projection) and the path tracer (ray generation), so a
/// render frames exactly what the preview shows. "Straight verticals" keeps the image plane vertical
/// and shifts the lens instead of tilting, the way an architectural photographer uses a shift lens.
/// </summary>
public sealed class Camera
{
    public Camera(CameraPose pose, double aspect, bool straightVerticals = false)
    {
        Pose = pose;
        Aspect = aspect;
        Eye = pose.Eye;
        var look = (pose.Target - Eye).Normalized();
        StraightVerticals = straightVerticals;
        if (straightVerticals)
        {
            var flat = new Vec3(look.X, 0, look.Z);
            Forward = flat.Length > 1e-6 ? flat.Normalized() : new Vec3(0, 0, -1);
            Right = Vec3.Cross(Forward, Vec3.UnitY).Normalized();
            Up = Vec3.UnitY;
            // Shift the image centre so the target stays where a tilted camera would put it.
            Shift = look.Y / Math.Max(1e-6, Math.Sqrt(look.X * look.X + look.Z * look.Z));
        }
        else
        {
            Forward = look;
            var right = Vec3.Cross(Forward, Vec3.UnitY);
            Right = right.Length > 1e-6 ? right.Normalized() : new Vec3(1, 0, 0);
            Up = Vec3.Cross(Right, Forward).Normalized();
        }
        TanHalf = Math.Tan(pose.FovDegrees * Math.PI / 360);
    }

    public CameraPose Pose { get; }
    public double Aspect { get; }
    public bool StraightVerticals { get; }
    public Vec3 Eye { get; }
    public Vec3 Forward { get; }
    public Vec3 Right { get; }
    public Vec3 Up { get; }
    public double TanHalf { get; }
    public double Shift { get; }

    /// <summary>Ray through normalized device coordinates (−1..1, y up).</summary>
    public Ray RayAt(double ndcX, double ndcY)
    {
        var d = Forward + Right * (ndcX * TanHalf * Aspect) + Up * (ndcY * TanHalf + Shift);
        return new Ray(Eye, d.Normalized());
    }

    /// <summary>Camera-space coordinates: x right, y up, z depth along the view axis.</summary>
    public Vec3 ToView(Vec3 world)
    {
        var p = world - Eye;
        return new Vec3(Vec3.Dot(p, Right), Vec3.Dot(p, Up), Vec3.Dot(p, Forward));
    }

    /// <summary>Projects a camera-space point (z &gt; 0) to normalized device coordinates.</summary>
    public (double X, double Y) ViewToNdc(Vec3 v) =>
        (v.X / (v.Z * TanHalf * Aspect), (v.Y / v.Z - Shift) / TanHalf);
}
