using System.Diagnostics;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;

namespace Roomwright.Core.Rendering;

public enum RenderQuality
{
    Draft,
    Standard,
    High,
}

/// <summary>Image size, samples per pixel (one per pass) and path depth for a render.</summary>
public sealed record RenderSettings(RenderQuality Quality, int Width, int Height, int Passes, int MaxBounces)
{
    /// <summary>The preset for a quality at an aspect ratio (width / height); the long edge is fixed.</summary>
    public static RenderSettings For(RenderQuality quality, double aspect)
    {
        var (edge, passes, bounces) = quality switch
        {
            RenderQuality.Draft => (640, 12, 3),
            RenderQuality.Standard => (960, 32, 4),
            _ => (1440, 64, 5),
        };
        double edgeD = edge;
        var (w, h) = aspect >= 1 ? (edgeD, edgeD / aspect) : (edgeD * aspect, edgeD);
        return new RenderSettings(quality, (int)Math.Round(w), (int)Math.Round(h), passes, bounces);
    }

    public string SizeLabel => $"{Width} × {Height}";
}

public enum RenderPhase
{
    Preparing,
    Tracing,
    Denoising,
}

/// <summary>Display pixels: premultiplied, opaque BGRA8.</summary>
public sealed record RenderFrame(int Width, int Height, byte[] Pixels);

public sealed record RenderProgress(RenderPhase Phase, int Pass, int Passes, TimeSpan Elapsed, TimeSpan? Remaining, RenderFrame? Preview)
{
    public double Fraction => Phase switch
    {
        RenderPhase.Preparing => 0,
        RenderPhase.Tracing => Passes == 0 ? 0 : 0.97 * Pass / Passes,
        _ => 0.97,
    };
}

/// <summary>A finished (or cancelled with passes kept) render.</summary>
public sealed record RenderResult(RenderFrame Image, RenderFrame Noisy, int Passes, RenderSettings Settings, TimeSpan Elapsed, bool Cancelled);

/// <summary>
/// Runs a render: builds the scene the camera sees, traces progressive passes (one sample per pixel
/// each) and streams previews, then denoises and tone-maps. Cancelling keeps every completed pass.
/// Desktop spreads each pass's rows across cores; the browser has one thread, so it traces in short
/// slices and yields between them to keep the UI responsive.
/// </summary>
public static class RenderJob
{
    private static readonly TimeSpan PreviewInterval = TimeSpan.FromMilliseconds(250);

    public static async Task<RenderResult> RunAsync(
        Project project,
        CameraPose pose,
        bool straightVerticals,
        RenderSettings settings,
        IProgress<RenderProgress>? progress,
        CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        progress?.Report(new RenderProgress(RenderPhase.Preparing, 0, settings.Passes, TimeSpan.Zero, null, null));

        var browser = OperatingSystem.IsBrowser();
        var scene = browser
            ? Cutaway.SceneFor(project, pose)
            : await Task.Run(() => Cutaway.SceneFor(project, pose), cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();

        var tracer = new PathTracer(scene, pose, straightVerticals, settings.Width, settings.Height, settings.MaxBounces);
        var buffer = new RenderBuffer(settings.Width, settings.Height);
        var bias = Math.Pow(2, project.ActiveScheme.Atmosphere.ExposureBias);
        var lastPreview = TimeSpan.Zero;
        var tracingStarted = clock.Elapsed;

        for (var pass = 0; pass < settings.Passes; pass++)
        {
            // Passes are whole: cancelling waits for the pass in flight, so every kept pixel has the same sample count.
            if (cancel.IsCancellationRequested)
            {
                break;
            }
            if (browser)
            {
                await TraceSlicedAsync(tracer, buffer, settings.Height, pass).ConfigureAwait(true);
            }
            else
            {
                await TraceParallelAsync(tracer, buffer, settings.Height, pass).ConfigureAwait(false);
            }
            buffer.Passes = pass + 1;

            var elapsed = clock.Elapsed;
            var perPass = (elapsed - tracingStarted) / buffer.Passes;
            var remaining = perPass * (settings.Passes - buffer.Passes) + perPass * 0.6; // the denoiser costs about half a pass
            RenderFrame? preview = null;
            if (progress is not null && (elapsed - lastPreview >= PreviewInterval || buffer.Passes == 1 || buffer.Passes == settings.Passes))
            {
                preview = Display(Denoiser.Mean(buffer), settings, bias);
                lastPreview = elapsed;
            }
            progress?.Report(new RenderProgress(RenderPhase.Tracing, buffer.Passes, settings.Passes, elapsed, remaining, preview));
        }

        if (buffer.Passes == 0)
        {
            throw new OperationCanceledException(cancel);
        }

        progress?.Report(new RenderProgress(RenderPhase.Denoising, buffer.Passes, settings.Passes, clock.Elapsed, null, null));
        if (browser)
        {
            await Task.Yield();
        }
        var noisy = Denoiser.Mean(buffer);
        var clean = browser ? Denoiser.Run(buffer, parallelism: 1) : await Task.Run(() => Denoiser.Run(buffer, parallelism: Workers)).ConfigureAwait(false);
        var exposure = ToneMap.AutoExposure(clean) * bias;
        var image = new RenderFrame(settings.Width, settings.Height, ToneMap.ToBgra(clean, settings.Width, settings.Height, exposure));
        var raw = new RenderFrame(settings.Width, settings.Height, ToneMap.ToBgra(noisy, settings.Width, settings.Height, exposure));
        return new RenderResult(image, raw, buffer.Passes, settings, clock.Elapsed, buffer.Passes < settings.Passes);
    }

    /// <summary>
    /// Tracing threads: one core is left for the UI. They are dedicated threads, not thread-pool work,
    /// because a saturated pool delays the UI framework's own work items and the window stops repainting.
    /// </summary>
    public static int Workers { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("ROOMWRIGHT_RENDER_THREADS"), out var n) && n > 0 ? n : Math.Max(1, Environment.ProcessorCount - 1);

    private static Task TraceParallelAsync(PathTracer tracer, RenderBuffer buffer, int height, int pass)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextRow = -1;
        var running = Workers;
        Exception? failure = null;
        for (var i = 0; i < Workers; i++)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    int y;
                    while ((y = Interlocked.Increment(ref nextRow)) < height)
                    {
                        tracer.TraceRow(buffer, y, pass);
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                    Interlocked.Exchange(ref nextRow, height);
                }
                if (Interlocked.Decrement(ref running) == 0)
                {
                    if (failure is not null)
                    {
                        done.SetException(failure);
                    }
                    else
                    {
                        done.SetResult();
                    }
                }
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "Roomwright tracer",
            };
            thread.Start();
        }
        return done.Task;
    }

    private static RenderFrame Display(float[] rgb, RenderSettings s, double bias) =>
        new(s.Width, s.Height, ToneMap.ToBgra(rgb, s.Width, s.Height, ToneMap.AutoExposure(rgb) * bias));

    private static async Task TraceSlicedAsync(PathTracer tracer, RenderBuffer buffer, int height, int pass)
    {
        var slice = Stopwatch.StartNew();
        for (var y = 0; y < height; y++)
        {
            tracer.TraceRow(buffer, y, pass);
            if (slice.ElapsedMilliseconds > 30)
            {
                await Task.Delay(1).ConfigureAwait(true);
                slice.Restart();
            }
        }
    }
}
