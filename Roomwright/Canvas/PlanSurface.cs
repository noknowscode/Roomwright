using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Roomwright.Canvas;

/// <summary>The Skia surface of the plan. It only draws the latest immutable <see cref="PlanFrame"/>.</summary>
public sealed class PlanSurface : SKCanvasElement
{
    private readonly PlanPainter _painter = new();
    private PlanFrame? _frame;

    public void Show(PlanFrame frame)
    {
        Volatile.Write(ref _frame, frame);
        Invalidate();
    }

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (Volatile.Read(ref _frame) is { } f)
        {
            _painter.Paint(canvas, f with { Camera = f.Camera with { Width = area.Width, Height = area.Height } });
        }
    }
}
