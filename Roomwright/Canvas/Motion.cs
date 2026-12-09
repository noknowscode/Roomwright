namespace Roomwright.Canvas;

/// <summary>
/// Cubic-bezier easing for code-driven animation (camera moves), mirroring the KeySplines in
/// Styles/MotionTokens.xaml, and a one-shot frame pump that stops when the animation ends.
/// </summary>
public static class Motion
{
    public static double EaseInOut(double t) => Bezier(0.77, 0, 0.175, 1, t);

    public static double EaseSmooth(double t) => Bezier(0.23, 1, 0.32, 1, t);

    public static double EaseHover(double t) => Bezier(0.25, 0.1, 0.25, 1, t);

    public const double CameraMs = 520;

    public static double Bezier(double x1, double y1, double x2, double y2, double x)
    {
        x = Math.Clamp(x, 0, 1);
        // Solve x(s) = x with Newton steps, then evaluate y(s).
        var s = x;
        for (var i = 0; i < 8; i++)
        {
            var xs = Cubic(x1, x2, s) - x;
            var dx = Derivative(x1, x2, s);
            if (Math.Abs(xs) < 1e-5 || Math.Abs(dx) < 1e-6)
            {
                break;
            }
            s = Math.Clamp(s - xs / dx, 0, 1);
        }
        return Cubic(y1, y2, s);
    }

    private static double Cubic(double p1, double p2, double s) =>
        3 * (1 - s) * (1 - s) * s * p1 + 3 * (1 - s) * s * s * p2 + s * s * s;

    private static double Derivative(double p1, double p2, double s) =>
        3 * (1 - s) * (1 - s) * p1 + 6 * (1 - s) * s * (p2 - p1) + 3 * s * s * (1 - p2);

    /// <summary>
    /// Runs <paramref name="step"/> with eased progress 0→1 over the duration, then stops its timer.
    /// The clock starts at the first tick: work that holds the UI thread right after the call (a stage
    /// change rebuilding its panels) delays the animation instead of swallowing it.
    /// </summary>
    public static DispatcherTimer Animate(double milliseconds, Func<double, double> easing, Action<double> step, Action? done = null)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        long? start = null;
        timer.Tick += (_, _) =>
        {
            start ??= Environment.TickCount64;
            var t = Math.Min(1, (Environment.TickCount64 - start.Value) / milliseconds);
            step(easing(t));
            if (t >= 1)
            {
                timer.Stop();
                done?.Invoke();
            }
        };
        timer.Start();
        step(0);
        return timer;
    }
}
