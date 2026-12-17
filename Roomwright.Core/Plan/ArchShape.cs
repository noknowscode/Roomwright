using Roomwright.Core.Model;

namespace Roomwright.Core.Plan;

/// <summary>
/// The circle an arched head follows, in the opening's own frame: x runs across the opening from its start
/// (0 to <see cref="Width"/>), y is the height above the floor. The arc springs from both jambs at
/// <see cref="Spring"/> and rises to <see cref="Crown"/> in the middle.
/// </summary>
public sealed record ArchShape(double Width, double Spring, double Crown, double Radius, double CenterX, double CenterY)
{
    /// <summary>A segmental arch rises a sixth of its width: a 3-4-5 arc, springing at about 53°.</summary>
    public const double SegmentalRise = 1 / 6.0;

    public double Rise => Crown - Spring;

    /// <summary>The angle of the springing above the horizontal, in radians: 0 for a round arch.</summary>
    public double StartAngle => Math.Asin(Math.Clamp((Spring - CenterY) / Radius, -1, 1));

    /// <summary>The arch of an opening, or null when its head is square or it is a window.</summary>
    public static ArchShape? Of(Opening o)
    {
        if (o.Head == OpeningHead.Square || o.Kind == OpeningKind.Window || o.Width < 0.05)
        {
            return null;
        }
        var crown = o.Sill + o.Height;
        var rise = Math.Min(o.Head == OpeningHead.Round ? o.Width / 2 : o.Width * SegmentalRise, o.Height - 0.1);
        if (rise < 0.01)
        {
            return null;
        }
        var half = o.Width / 2;
        var radius = (rise * rise + half * half) / (2 * rise);
        return new ArchShape(o.Width, crown - rise, crown, radius, half, crown - radius);
    }

    /// <summary>The height of the head's underside at <paramref name="x"/> across the opening; the springing beyond the jambs.</summary>
    public double SoffitAt(double x)
    {
        var dx = x - CenterX;
        var h = Radius * Radius - dx * dx;
        return h <= 0 ? Spring : Math.Max(Spring, CenterY + Math.Sqrt(h));
    }

    /// <summary>The point on a circle concentric with the arch, <paramref name="offset"/> outside it, at angle <paramref name="angle"/> (0 is toward x = Width, π toward x = 0).</summary>
    public (double X, double Y) At(double angle, double offset = 0) =>
        (CenterX + (Radius + offset) * Math.Cos(angle), CenterY + (Radius + offset) * Math.Sin(angle));

    /// <summary>
    /// Angles that split the arc from the springing at x = 0 (angle π − start) to the springing at x = Width (angle start)
    /// into steps no longer than <paramref name="step"/> metres on the arc, in order across the opening.
    /// </summary>
    public double[] Angles(double step)
    {
        var a0 = Math.PI - StartAngle;
        var a1 = StartAngle;
        var n = Math.Max(2, (int)Math.Ceiling((a0 - a1) * Radius / step));
        var angles = new double[n + 1];
        for (var i = 0; i <= n; i++)
        {
            angles[i] = a0 + (a1 - a0) * i / n;
        }
        return angles;
    }
}
