using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;

namespace Roomwright.Canvas;

/// <summary>
/// The solar study drawn over the Refine model, as architects draw it: a ground ring with the compass
/// points around the plan, and the day's sun on a dome of the same radius with hour ticks. Built in
/// world space from the document on screen, so the painter draws exactly what the view hit-tests.
/// </summary>
public sealed record SunPath(Vec3 Centre, double Radius, double NorthDegrees, double Time, bool Hover = false, bool Active = false, double Opacity = 1)
{
    /// <summary>The draggable range: an hour of twilight either side of the 06:00–20:00 day.</summary>
    public const double FirstHour = 5;
    public const double LastHour = 21;
    public const double Sunrise = 6;
    public const double Sunset = 20;

    public const float SunRadius = 7;
    public const float SunHoverRadius = 8.5f;
    public const float SunHitRadius = 14;
    public const float LabelFontSize = 10;

    /// <summary>Gap between the sun disc's centre and its time pill.</summary>
    public const float PillOffset = 24;

    /// <summary>Ring radius over the plan's half-diagonal: the ring clears the corners.</summary>
    private const double RingMargin = 1.12;

    /// <summary>
    /// Height of the dome over its radius. A true hemisphere (1) is seen nearly edge-on from the
    /// blueprint's isometric angle when the camera faces north, and the arc collapses to a line; drawn
    /// 1.4 times taller it reads as an arch. Bearings stay true; altitudes are exaggerated, as relief is on a map.
    /// </summary>
    public const double DomeHeight = 1.4;

    public static SunPath? For(Project doc)
    {
        if (doc.Walls.Length == 0)
        {
            return null;
        }
        var (x0, z0, x1, z1) = Polygon.Bounds(doc.Walls.SelectMany(w => new[] { w.A, w.B }).ToArray());
        var radius = Math.Max(3, new Vec2(x1 - x0, z1 - z0).Length / 2 * RingMargin);
        var a = doc.ActiveScheme.Atmosphere;
        return new SunPath(new Vec3((x0 + x1) / 2, 0, (z0 + z1) / 2), radius, a.NorthDegrees, a.TimeOfDay);
    }

    /// <summary>The sun on the dome at <paramref name="time"/>.</summary>
    public Vec3 At(double time)
    {
        var d = SunSky.DirectionAt(time, NorthDegrees);
        return Centre + new Vec3(d.X * Radius, d.Y * Radius * DomeHeight, d.Z * Radius);
    }

    public Vec3 Sun => At(Time);

    /// <summary>The point on the ground ring at <paramref name="degrees"/> clockwise from north, at <paramref name="scale"/> × the radius.</summary>
    public Vec3 Compass(double degrees, double scale = 1)
    {
        var d = new Vec2(0, -1).Rotate((NorthDegrees + degrees) * Math.PI / 180);
        return Centre + new Vec3(d.X, 0, d.Y) * (Radius * scale);
    }

    /// <summary>Where the sun's plumb line meets the ground.</summary>
    public Vec3 Foot => Sun with { Y = Centre.Y };

    public bool IsDown => Time <= Sunrise || Time >= Sunset;

    /// <summary>Where the time pill sits for a sun at (<paramref name="x"/>, <paramref name="y"/>): above it, or below near the top edge.</summary>
    public static (float X, float Y) PillCentre(float x, float y) => (x, y - PillOffset < ModelGizmo.PillHeight ? y + PillOffset : y - PillOffset);

    public static string Clock(double time)
    {
        var m = (int)Math.Round(time * 60);
        return $"{m / 60:00}:{m % 60:00}";
    }

    public string Label => Time <= Sunrise ? $"{Clock(Time)} · before sunrise" : Time >= Sunset ? $"{Clock(Time)} · after sunset" : Clock(Time);

    /// <summary>Rounds to whole steps of <paramref name="minutes"/> and keeps to the draggable range.</summary>
    public static double Snap(double time, double minutes) =>
        Math.Clamp(Math.Round(time * 60 / minutes) * minutes / 60, FirstHour, LastHour);
}
