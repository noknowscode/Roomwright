using System.Diagnostics;
using NUnit.Framework;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Rendering;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class RenderTests
{
    private static readonly CameraPose SofaShot = CameraPose.FromEyeTarget(new Vec3(4.2, 1.4, 2.2), new Vec3(2.65, 0.45, 2.2), 30);

    private static RenderBuffer Trace(Project p, CameraPose pose, int w, int h, int passes, int bounces = 3)
    {
        var tracer = new PathTracer(Cutaway.SceneFor(p, pose), pose, false, w, h, bounces);
        var buffer = new RenderBuffer(w, h);
        for (var pass = 0; pass < passes; pass++)
        {
            for (var y = 0; y < h; y++)
            {
                tracer.TraceRow(buffer, y, pass);
            }
            buffer.Passes = pass + 1;
        }
        return buffer;
    }

    private static double MeanLuminance(float[] rgb)
    {
        double sum = 0;
        for (var i = 0; i < rgb.Length; i += 3)
        {
            sum += 0.2126 * rgb[i] + 0.7152 * rgb[i + 1] + 0.0722 * rgb[i + 2];
        }
        return sum / (rgb.Length / 3);
    }

    private static Project WithAtmosphere(Project p, Func<Atmosphere, Atmosphere> change) =>
        p.WithScheme(p.ActiveScheme with { Atmosphere = change(p.ActiveScheme.Atmosphere) });

    [Test]
    public void The_same_pass_traces_the_same_pixels()
    {
        var p = SampleProject.Create();
        var a = Trace(p, SofaShot, 24, 16, 2);
        var b = Trace(p, SofaShot, 24, 16, 2);
        Assert.That(a.Color, Is.EqualTo(b.Color).AsCollection);
    }

    [Test]
    public void Daylight_makes_the_room_brighter_than_night_without_lamps()
    {
        var p = SampleProject.Create();
        var day = WithAtmosphere(p, a => a with { TimeOfDay = 13, LampsOn = false });
        var night = WithAtmosphere(p, a => a with { TimeOfDay = 23, LampsOn = false });
        var lit = MeanLuminance(Denoiser.Mean(Trace(day, SofaShot, 24, 16, 8)));
        var dark = MeanLuminance(Denoiser.Mean(Trace(night, SofaShot, 24, 16, 8)));
        Assert.That(lit, Is.GreaterThan(dark * 10));
    }

    [Test]
    public void Lamps_light_the_room_at_night()
    {
        var p = SampleProject.Create();
        var on = WithAtmosphere(p, a => a with { TimeOfDay = 23, LampsOn = true });
        var off = WithAtmosphere(p, a => a with { TimeOfDay = 23, LampsOn = false });
        Assert.That(
            MeanLuminance(Denoiser.Mean(Trace(on, SofaShot, 24, 16, 8))),
            Is.GreaterThan(MeanLuminance(Denoiser.Mean(Trace(off, SofaShot, 24, 16, 8))) * 3));
    }

    [Test]
    public void The_sofa_fabric_colour_reaches_the_image()
    {
        // Rust velvet on the sofa; the camera looks down onto its seat.
        var p = SampleProject.Create();
        p = p.WithScheme(p.ActiveScheme.WithFinish(Scheme.ItemSlotKey("i-sofa", "fabric"), "velvet-rust"));
        var buffer = Trace(p, SofaShot, 24, 16, 16);
        var mean = Denoiser.Run(buffer);
        double r = 0, g = 0, b = 0;
        for (var y = 6; y < 10; y++)
        {
            for (var x = 10; x < 14; x++)
            {
                var c = (y * 24 + x) * 3;
                r += mean[c];
                g += mean[c + 1];
                b += mean[c + 2];
            }
        }
        Assert.That(r, Is.GreaterThan(g * 1.5));
        Assert.That(r, Is.GreaterThan(b * 1.5));
    }

    [Test]
    public void Denoising_keeps_the_overall_brightness()
    {
        var buffer = Trace(SampleProject.Create(), SofaShot, 48, 32, 4);
        var noisy = MeanLuminance(Denoiser.Mean(buffer));
        var clean = MeanLuminance(Denoiser.Run(buffer));
        Assert.That(clean, Is.EqualTo(noisy).Within(15).Percent);
    }

    [Test]
    public async Task Cancelling_keeps_the_completed_passes()
    {
        using var cts = new CancellationTokenSource();
        var settings = new RenderSettings(RenderQuality.Draft, 32, 20, 50, 2);
        var progress = new CancelAfter(cts, pass: 2);
        var result = await RenderJob.RunAsync(SampleProject.Create(), SofaShot, false, settings, progress, cts.Token);
        Assert.That(result.Cancelled, Is.True);
        Assert.That(result.Passes, Is.InRange(2, 3));
        Assert.That(result.Image.Pixels, Has.Length.EqualTo(32 * 20 * 4));
    }

    [Test]
    public void Presets_follow_the_aspect_ratio()
    {
        var wide = RenderSettings.For(RenderQuality.Standard, 16 / 9.0);
        var tall = RenderSettings.For(RenderQuality.Standard, 4 / 5.0);
        Assert.That((wide.Width, wide.Height), Is.EqualTo((960, 540)));
        Assert.That((tall.Width, tall.Height), Is.EqualTo((768, 960)));
    }

    /// <summary>Times a preset on a sample viewpoint; set ROOMWRIGHT_RENDER_OUT to a folder to save the images.</summary>
    [Test, Explicit("Benchmark"), TestCase(RenderQuality.Draft), TestCase(RenderQuality.Standard)]
    public async Task Benchmark(RenderQuality quality)
    {
        var p = SampleProject.Create();
        foreach (var view in p.Viewpoints)
        {
            var settings = RenderSettings.For(quality, 3 / 2.0);
            var clock = Stopwatch.StartNew();
            var result = await RenderJob.RunAsync(p, view.Pose, view.StraightVerticals, settings, null, CancellationToken.None);
            TestContext.Out.WriteLine($"{quality} {view.Name}: {settings.SizeLabel}, {result.Passes} passes, {clock.Elapsed.TotalSeconds:0.0} s");
            if (Environment.GetEnvironmentVariable("ROOMWRIGHT_RENDER_OUT") is { Length: > 0 } dir)
            {
                WriteBmp(Path.Combine(dir, $"{quality}-{view.Id}.bmp"), result.Image);
                WriteBmp(Path.Combine(dir, $"{quality}-{view.Id}-noisy.bmp"), result.Noisy);
            }
        }
    }

    private static void WriteBmp(string path, RenderFrame frame)
    {
        var rowSize = (frame.Width * 3 + 3) & ~3;
        using var s = new BinaryWriter(File.Create(path));
        s.Write((byte)'B');
        s.Write((byte)'M');
        s.Write(54 + rowSize * frame.Height);
        s.Write(0);
        s.Write(54);
        s.Write(40);
        s.Write(frame.Width);
        s.Write(frame.Height);
        s.Write((short)1);
        s.Write((short)24);
        s.Write(0);
        s.Write(rowSize * frame.Height);
        s.Write(2835);
        s.Write(2835);
        s.Write(0);
        s.Write(0);
        var row = new byte[rowSize];
        for (var y = frame.Height - 1; y >= 0; y--)
        {
            for (var x = 0; x < frame.Width; x++)
            {
                var i = (y * frame.Width + x) * 4;
                row[x * 3] = frame.Pixels[i];
                row[x * 3 + 1] = frame.Pixels[i + 1];
                row[x * 3 + 2] = frame.Pixels[i + 2];
            }
            s.Write(row);
        }
    }

    private sealed class CancelAfter(CancellationTokenSource cts, int pass) : IProgress<RenderProgress>
    {
        public void Report(RenderProgress value)
        {
            if (value.Phase == RenderPhase.Tracing && value.Pass >= pass)
            {
                cts.Cancel();
            }
        }
    }
}
