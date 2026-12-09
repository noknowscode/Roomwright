using Roomwright.Core.Rendering;
using Roomwright.Presentation;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;
using Windows.System;

namespace Roomwright.Canvas;

/// <summary>What the render canvas shows: one image, or two sharing a wipe at <see cref="Wipe"/> (0..1).</summary>
public sealed record RenderDisplay(
    RenderFrame? A,
    RenderFrame? B,
    double Aspect,
    double Wipe,
    string? LabelA,
    string? LabelB,
    string? Badge,
    CanvasTheme Theme);

/// <summary>
/// Draws render frames. Images are created and disposed here, on the render thread, from the
/// immutable pixel frames the UI thread publishes, so no SKImage crosses threads.
/// </summary>
public sealed class RenderSurface : SKCanvasElement
{
    public const float ImageMargin = 28;
    private RenderDisplay? _display;
    private (RenderFrame Frame, SKImage Image)? _a;
    private (RenderFrame Frame, SKImage Image)? _b;
    private readonly SKPaint _fill = new() { IsAntialias = true };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _ambient = new() { IsAntialias = true, Color = SKColors.Black.WithAlpha(14), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10) };
    private readonly SKPaint _contact = new() { IsAntialias = true, Color = SKColors.Black.WithAlpha(18), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.5f) };
    private readonly SKPaint _text = new() { IsAntialias = true };
    private readonly SKSamplingOptions _sampling = new(SKCubicResampler.Mitchell);

    public void Show(RenderDisplay display)
    {
        Volatile.Write(ref _display, display);
        Invalidate();
    }

    /// <summary>The image rectangle for an aspect in a canvas of the given size.</summary>
    public static Rect Fit(double aspect, double width, double height, float bottomInset)
    {
        var w = Math.Max(1, width - 2 * ImageMargin);
        var h = Math.Max(1, height - 2 * ImageMargin - bottomInset);
        var (fw, fh) = w / h > aspect ? (h * aspect, h) : (w, w / aspect);
        return new Rect((width - fw) / 2, ImageMargin + (h - fh) / 2, fw, fh);
    }

    /// <summary>Room left below the image for the results strip.</summary>
    public float BottomInset { get; set; }

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (Volatile.Read(ref _display) is not { } d)
        {
            return;
        }
        var t = d.Theme;
        canvas.Clear(t.Background);
        var aspect = d.A is { } fa ? (double)fa.Width / fa.Height : d.Aspect;
        var fit = Fit(aspect, area.Width, area.Height, BottomInset);
        var r = SKRect.Create((float)fit.X, (float)fit.Y, (float)fit.Width, (float)fit.Height);

        // Layered depth: a wide ambient shadow and a tight contact shadow, then a hairline ring.
        if (!t.IsDark)
        {
            canvas.DrawRect(SKRect.Create(r.Left, r.Top + 6, r.Width, r.Height), _ambient);
            canvas.DrawRect(SKRect.Create(r.Left, r.Top + 1, r.Width, r.Height), _contact);
        }

        var imageA = Image(ref _a, d.A);
        var imageB = Image(ref _b, d.B);
        if (imageA is null)
        {
            // Nothing traced yet: the empty frame of the shot.
            _fill.Color = t.Surface;
            canvas.DrawRect(r, _fill);
        }
        else
        {
            canvas.DrawImage(imageA, r, _sampling);
        }

        if (imageB is not null)
        {
            var x = r.Left + (float)(Math.Clamp(d.Wipe, 0, 1) * r.Width);
            canvas.Save();
            canvas.ClipRect(SKRect.Create(x, r.Top, r.Right - x, r.Height));
            canvas.DrawImage(imageB, r, _sampling);
            canvas.Restore();

            _stroke.Color = SKColors.White.WithAlpha(230);
            _stroke.StrokeWidth = 1.5f;
            canvas.DrawLine(x, r.Top, x, r.Bottom, _stroke);
            var cy = r.MidY;
            _fill.Color = SKColors.White.WithAlpha(240);
            canvas.DrawCircle(x, cy, 14, _fill);
            _stroke.Color = SKColors.Black.WithAlpha(60);
            _stroke.StrokeWidth = 1;
            canvas.DrawCircle(x, cy, 14, _stroke);
            // Chevrons: drag either way.
            _stroke.Color = SKColors.Black.WithAlpha(170);
            _stroke.StrokeWidth = 1.5f;
            canvas.DrawLine(x - 3, cy - 4, x - 7, cy, _stroke);
            canvas.DrawLine(x - 7, cy, x - 3, cy + 4, _stroke);
            canvas.DrawLine(x + 3, cy - 4, x + 7, cy, _stroke);
            canvas.DrawLine(x + 7, cy, x + 3, cy + 4, _stroke);
        }

        _stroke.Color = CanvasTheme.WithAlpha(t.OnSurface, t.IsDark ? 0.14 : 0.10);
        _stroke.StrokeWidth = 1;
        canvas.DrawRect(r, _stroke);

        if (d.LabelA is { } la)
        {
            Chip(canvas, la, r.Left + 10, r.Top + 10, alignRight: false, t);
        }
        if (imageB is not null && d.LabelB is { } lb)
        {
            Chip(canvas, lb, r.Right - 10, r.Top + 10, alignRight: true, t);
        }
        if (d.Badge is { } badge)
        {
            Chip(canvas, badge, r.Left + 10, r.Bottom - 34, alignRight: false, t, mono: true);
        }
    }

    private static SKImage? Image(ref (RenderFrame Frame, SKImage Image)? slot, RenderFrame? frame)
    {
        if (frame is null)
        {
            slot?.Image.Dispose();
            slot = null;
            return null;
        }
        if (slot is { } s && ReferenceEquals(s.Frame, frame))
        {
            return s.Image;
        }
        slot?.Image.Dispose();
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var image = SKImage.FromPixelCopy(info, frame.Pixels);
        slot = (frame, image);
        return image;
    }

    private void Chip(SKCanvas canvas, string text, float x, float y, bool alignRight, CanvasTheme t, bool mono = false)
    {
        using var font = new SKFont(mono ? CanvasTheme.Mono : CanvasTheme.UiMedium, 12);
        var width = font.MeasureText(text, _text);
        var w = width + 18;
        var left = alignRight ? x - w : x;
        var rect = SKRect.Create(left, y, w, 24);
        _fill.Color = CanvasTheme.WithAlpha(t.Surface, 0.9);
        canvas.DrawRoundRect(rect, 4, 4, _fill);
        _text.Color = t.OnSurface;
        canvas.DrawText(text, left + 9, y + 16, SKTextAlign.Left, font, _text);
    }
}

/// <summary>
/// The render result area: the live preview while tracing, then the denoised image. In compare mode
/// a wipe splits two results; drag it, or use the arrow keys when the canvas has focus.
/// </summary>
public sealed partial class RenderView : UserControl
{
    private readonly RenderSurface _surface = new();
    private RenderViewModel? _vm;
    private double _wipe = 0.5;
    private bool _dragging;

    public RenderView()
    {
        // A UserControl draws no background of its own, so a transparent Grid makes the result area
        // hit-testable: a wipe drag lands here and never falls through to the 3D view underneath.
        Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { _surface } };
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        AutomationProperties.SetName(this, "Render result");
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
        CanvasTheme.FontsLoaded += Redraw;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCanceled += (_, _) => _dragging = false;
        KeyDown += OnKey;
    }

    /// <summary>Space reserved under the image (the results strip overlays it).</summary>
    public float BottomInset
    {
        get => _surface.BottomInset;
        set
        {
            _surface.BottomInset = value;
            Redraw();
        }
    }

    public void Attach(RenderViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(RenderViewModel.CompareWith))
            {
                _wipe = 0.5;
            }
            Redraw();
        };
        Redraw();
    }

    public void Redraw()
    {
        if (_vm is not { } vm)
        {
            return;
        }
        var theme = CanvasTheme.Current(ActualTheme == ElementTheme.Dark);
        RenderDisplay display;
        if (vm.IsBusy)
        {
            var badge = vm.State switch
            {
                RenderState.Tracing => $"{vm.StatusText.Replace("Tracing · ", "")} · noisy preview",
                RenderState.Denoising => "Denoising",
                _ => "Preparing the scene",
            };
            display = new RenderDisplay(vm.Live, null, vm.Settings.Width / (double)vm.Settings.Height, _wipe, null, null, badge, theme);
        }
        else if (vm.Shown is { } shown)
        {
            var a = vm.ShowNoisy ? shown.Result.Noisy : shown.Result.Image;
            var b = vm.CompareWith?.Result.Image;
            var labelA = b is null ? null : $"{shown.Title} · {shown.SchemeName}";
            var labelB = vm.CompareWith is { } c ? $"{c.Title} · {c.SchemeName}" : null;
            var badge = vm.ShowNoisy ? $"Before denoising · {shown.Result.Passes} samples per pixel" : null;
            display = new RenderDisplay(a, b, (double)a.Width / a.Height, _wipe, labelA, labelB, badge, theme);
        }
        else
        {
            display = new RenderDisplay(null, null, vm.AspectRatio, _wipe, null, null, null, theme);
        }
        _surface.Show(display);
    }

    private Rect ImageRect()
    {
        var aspect = _vm?.Shown?.Result is { } r ? r.Image.Width / (double)r.Image.Height : _vm?.AspectRatio ?? 1.5;
        return RenderSurface.Fit(aspect, ActualWidth, ActualHeight, _surface.BottomInset);
    }

    private bool Comparing => _vm is { IsBusy: false, CompareWith: not null, Shown: not null };

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        // Own the press, as the plan and 3D canvases do: an unhandled press loses the keyboard focus
        // taken here, and with it the arrow keys and Esc.
        Focus(FocusState.Pointer);
        e.Handled = true;
        if (!Comparing)
        {
            return;
        }
        var p = e.GetCurrentPoint(this).Position;
        var r = ImageRect();
        if (p.X >= r.Left - 16 && p.X <= r.Right + 16 && p.Y >= r.Top && p.Y <= r.Bottom)
        {
            _dragging = true;
            CapturePointer(e.Pointer);
            SetWipe((p.X - r.Left) / r.Width);
        }
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }
        var r = ImageRect();
        SetWipe((e.GetCurrentPoint(this).Position.X - r.Left) / r.Width);
        e.Handled = true;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (!Comparing)
        {
            return;
        }
        var step = e.Key switch { VirtualKey.Left => -0.05, VirtualKey.Right => 0.05, _ => 0.0 };
        if (step != 0)
        {
            SetWipe(_wipe + step);
            e.Handled = true;
        }
    }

    private void SetWipe(double value)
    {
        _wipe = Math.Clamp(value, 0, 1);
        Redraw();
    }
}
