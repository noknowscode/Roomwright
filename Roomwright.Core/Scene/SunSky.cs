using Roomwright.Core.Geometry;
using Roomwright.Core.Model;

namespace Roomwright.Core.Scene;

/// <summary>
/// Daylight from a scheme's atmosphere: an analytic sky (gradient + sun glow, or an overcast
/// dome) and a sun with a small angular radius for soft shadow edges. An approximation, not a
/// measured sky model.
/// </summary>
public sealed class SunSky
{
    public const double SunAngularRadius = 0.0105; // ~0.6°, a little larger than the real sun for softer edges

    public Vec3 SunDirection { get; }
    public Vec3 SunIrradiance { get; }
    public bool SunUp => SunIrradiance.MaxComponent > 1e-4;
    public double CosSunRadius { get; } = Math.Cos(SunAngularRadius);
    private readonly Vec3 _zenith;
    private readonly Vec3 _horizon;
    private readonly Vec3 _groundRadiance;
    private readonly bool _overcast;
    private readonly Vec3 _glow;

    public SunSky(Atmosphere a)
    {
        SunDirection = DirectionAt(a.TimeOfDay, a.NorthDegrees);

        var sinE = SunDirection.Y;
        var day = SmoothStep(-0.08, 0.3, sinE);
        var warm = SmoothStep(0.0, 0.45, sinE);
        var sunColor = Vec3.Lerp(new Vec3(1.0, 0.52, 0.26), new Vec3(1.0, 0.94, 0.86), warm);
        _overcast = a.Sky == SkyKind.Overcast;

        SunIrradiance = _overcast ? Vec3.Zero : sunColor * (3.4 * SmoothStep(0.0, 0.12, sinE));
        var k = 0.02 + 0.55 * day;
        if (_overcast)
        {
            _zenith = new Vec3(0.92, 0.94, 0.97) * (0.015 + 0.85 * day);
            _horizon = _zenith * 0.42;
        }
        else
        {
            _zenith = new Vec3(0.20, 0.36, 0.72) * k;
            _horizon = Vec3.Lerp(new Vec3(0.95, 0.62, 0.42), new Vec3(0.66, 0.76, 0.88), warm) * k * 1.3;
        }
        _glow = sunColor * (_overcast ? 0 : 0.5 * day);
        var skyIrr = (_zenith + _horizon) * 0.5 * Math.PI;
        var groundAlbedo = 0.22;
        _groundRadiance = (SunIrradiance * Math.Max(0, SunDirection.Y) + skyIrr) * (groundAlbedo / Math.PI);
    }

    /// <summary>Sky radiance in a direction, without the sun disk. Below the horizon: the lit ground.</summary>
    public Vec3 Sky(Vec3 d)
    {
        if (d.Y < 0)
        {
            return _groundRadiance;
        }
        if (_overcast)
        {
            return _zenith * ((1 + 2 * d.Y) / 3);
        }
        var t = Math.Pow(Math.Clamp(d.Y, 0, 1), 0.45);
        var c = Vec3.Lerp(_horizon, _zenith, t);
        var cos = Math.Max(0, Vec3.Dot(d, SunDirection));
        return c + _glow * (Math.Pow(cos, 24) * 0.8 + Math.Pow(cos, 4) * 0.08);
    }

    /// <summary>Radiance of the sun disk, for mirror-like reflections only.</summary>
    public Vec3 SunDisk(Vec3 d)
    {
        if (!SunUp || Vec3.Dot(d, SunDirection) < CosSunRadius)
        {
            return Vec3.Zero;
        }
        var solidAngle = 2 * Math.PI * (1 - CosSunRadius);
        return SunIrradiance / solidAngle;
    }

    /// <summary>
    /// Unit vector toward the sun at a time of day (hours) for a plan whose north is rotated
    /// <paramref name="northDegrees"/> from "up". Daylight runs 06:00–20:00, rising in the east and
    /// peaking at 58°; outside it the sun sits just below the horizon.
    /// </summary>
    public static Vec3 DirectionAt(double timeOfDay, double northDegrees)
    {
        var north = new Vec2(0, -1).Rotate(northDegrees * Math.PI / 180);
        var east = north.Rotate(Math.PI / 2);
        var south = -north;
        var f = (timeOfDay - 6) / 14.0;
        var azimuth = east * Math.Cos(Math.PI * f) + south * Math.Sin(Math.PI * f);
        var elevation = f is < 0 or > 1 ? -0.05 : 58 * Math.PI / 180 * Math.Sin(Math.PI * f);
        return new Vec3(azimuth.X * Math.Cos(elevation), Math.Sin(elevation), azimuth.Y * Math.Cos(elevation)).Normalized();
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        var t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
