using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;
using Roomwright.Presentation;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>
/// Fixed structure the way a drawing set shows it: columns in solid poché, and stairs as treads with a
/// walking line from "UP" at the foot, broken by a 45° line at the plan's cut height, past which the
/// treads are above the cut and drawn dashed. A stair going down lies wholly below the cut: every tread
/// solid, the walking line from "DN" at its head, and the guard round its well.
/// </summary>
public sealed partial class PlanPainter
{
    /// <summary>The height a plan is cut at: anything higher is above the viewer and drawn dashed.</summary>
    private const double PlanCutHeight = 1.2;

    private void DrawStairs(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, SKFont mono)
    {
        foreach (var stair in f.Document.Stairs)
        {
            DrawStair(c, cam, t, stair, MarkOf(f, EntityKind.Stair, stair.Id), ghost: false, mono, f);
        }
    }

    private void DrawColumns(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t)
    {
        foreach (var column in f.Document.Columns)
        {
            DrawColumn(c, cam, t, column, MarkOf(f, EntityKind.Column, column.Id), ghost: false);
        }
    }

    private static Mark MarkOf(PlanFrame f, EntityKind kind, string id) =>
        f.Selection is { } s && s.Kind == kind && s.Id == id ? Mark.Selected
        : f.Hover is { } h && h.Kind == kind && h.Id == id ? Mark.Hover
        : Mark.None;

    private static SKColor Poche(CanvasTheme t) => t.Poche;

    private readonly SKPathEffect _chain = SKPathEffect.CreateDash([16, 4, 2, 4], 0);

    /// <summary>
    /// The section line as a drawing set marks it: a chain line between two end marks, each an arrow
    /// pointing the way the section looks and the letter A. Shown while the shell is the subject, and
    /// in ink-blue while it is being drawn.
    /// </summary>
    private void DrawSection(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, SKFont ui)
    {
        var ghost = f.Overlay.GhostSection;
        var line = ghost ?? (f.Stage is Stage.Construct or Stage.Study || f.Tool == Tool.Section ? f.Document.Section : null);
        if (line is null)
        {
            return;
        }
        var ink = ghost is not null ? t.Primary : t.OnSurface;
        var a = cam.ToScreen(line.A);
        var b = cam.ToScreen(line.B);
        _stroke.Color = CanvasTheme.WithAlpha(ink, 0.7);
        _stroke.StrokeWidth = 1.2f;
        _stroke.PathEffect = _chain;
        c.DrawLine(a, b, _stroke);
        _stroke.PathEffect = null;

        // Plan and screen share their axes (Y down), so the look direction carries over unscaled.
        var look = line.Looking;
        var lx = (float)look.X;
        var ly = (float)look.Y;
        var d = line.Direction;
        var dx = (float)d.X;
        var dy = (float)d.Y;
        foreach (var (end, outward) in new[] { (a, -1f), (b, 1f) })
        {
            // A short heavy bar past the end, then the arrow from it.
            var tip = new SKPoint(end.X + dx * outward * 10, end.Y + dy * outward * 10);
            _stroke.Color = ink;
            _stroke.StrokeWidth = 2.4f;
            c.DrawLine(end, tip, _stroke);
            var head = new SKPoint(tip.X + lx * 16, tip.Y + ly * 16);
            _stroke.StrokeWidth = 1.4f;
            c.DrawLine(tip, head, _stroke);
            _builder.MoveTo(head.X + lx * 6, head.Y + ly * 6);
            _builder.LineTo(head.X - dy * 4.5f, head.Y + dx * 4.5f);
            _builder.LineTo(head.X + dy * 4.5f, head.Y - dx * 4.5f);
            _builder.Close();
            Fill(c, Rebuilt(), ink);
            var label = new SKPoint(tip.X + dx * outward * 10 + lx * 8, tip.Y + dy * outward * 10 + ly * 8);
            Text(c, "A", label.X, label.Y + 4, ui, ink, SKTextAlign.Center, t.Background);
        }
    }

    private void DrawColumn(SKCanvas c, PlanCamera cam, CanvasTheme t, Column column, Mark mark, bool ghost)
    {
        if (!ghost)
        {
            DrawColumnJoinery(c, cam, t, column);
        }
        var path = Scratch(column.Footprint(), cam);
        Fill(c, path, ghost ? CanvasTheme.WithAlpha(t.Primary, 0.45) : Poche(t));
        if (ghost || mark != Mark.None)
        {
            Stroke(c, path, CanvasTheme.WithAlpha(t.Primary, ghost || mark == Mark.Selected ? 1 : 0.55), mark == Mark.Selected ? 2 : 1.5f);
        }
    }

    private void DrawStair(SKCanvas c, PlanCamera cam, CanvasTheme t, Stair stair, Mark mark, bool ghost, SKFont mono, PlanFrame? f = null)
    {
        var ink = ghost ? t.Primary : CanvasTheme.WithAlpha(t.OnSurfaceVariant, 0.95);
        var down = stair.GoesDown;
        var hw = stair.Width / 2;
        var y0 = -stair.Length / 2;
        SKPoint P(double x, double y) => cam.ToScreen(stair.LocalToPlan(new Vec2(x, y)));

        var outline = Scratch(stair.Footprint(), cam);
        Fill(c, outline, ghost ? CanvasTheme.WithAlpha(t.Primary, 0.1) : t.Surface);
        Stroke(c, outline, ink, 1.25f);

        // The break falls on the first tread whose nosing is above the cut; a flight going down has none.
        var cutTread = down ? stair.Treads : Math.Clamp((int)Math.Floor(PlanCutHeight / stair.RiserHeight), 1, stair.Treads);
        var breakY = y0 + cutTread * stair.Going;
        var slope = Math.Min(stair.Width * 0.35, stair.Going * 1.5);
        double BreakAt(double x) => breakY + x / hw * slope;
        if (!ghost)
        {
            DrawStairGrooves(c, cam, t, stair, down ? breakY : breakY - slope);
        }

        // Treads: solid below the cut, dashed above it.
        for (var k = 1; k < stair.Treads; k++)
        {
            var y = y0 + k * stair.Going;
            // A tread line can straddle the break: the part where the break is still ahead of it is below the cut.
            var xCross = down ? -hw : Math.Clamp((y - breakY) / slope * hw, -hw, hw);
            if (xCross < hw)
            {
                Line(c, P(xCross, y), P(hw, y), ink, 1);
            }
            if (xCross > -hw)
            {
                _stroke.PathEffect = _dash;
                Line(c, P(-hw, y), P(xCross, y), CanvasTheme.WithAlpha(ink, 0.6), 1);
                _stroke.PathEffect = null;
            }
        }

        // The break line: a diagonal across the flight with a short zigzag at its centre.
        var z = Math.Min(hw * 0.18, 0.08);
        if (!down)
        {
            Line(c, P(-hw, BreakAt(-hw)), P(-z, BreakAt(-z)), ink, 1.25f);
            Line(c, P(-z, BreakAt(-z)), P(0, BreakAt(0) + 2 * z), ink, 1.25f);
            Line(c, P(0, BreakAt(0) + 2 * z), P(0, BreakAt(0) - 2 * z), ink, 1.25f);
            Line(c, P(0, BreakAt(0) - 2 * z), P(z, BreakAt(z)), ink, 1.25f);
            Line(c, P(z, BreakAt(z)), P(hw, BreakAt(hw)), ink, 1.25f);
        }

        // Walking line: a dot at the end on this floor, solid up to the break, dashed beyond, an arrow at the far end.
        var footY = y0 + Math.Min(stair.Going / 2, 0.15);
        var topY = -y0 - Math.Min(stair.Going / 2, 0.15);
        var walk = ghost ? t.Primary : ink;
        Line(c, P(0, footY), P(0, down ? topY : Math.Min(breakY - 2 * z, topY)), walk, 1.25f);
        if (!down)
        {
            _stroke.PathEffect = _dash;
            Line(c, P(0, breakY + 2 * z), P(0, topY), CanvasTheme.WithAlpha(walk, 0.6), 1.25f);
            _stroke.PathEffect = null;
        }
        var foot = P(0, footY);
        _fill.Color = walk;
        c.DrawCircle(foot, 2.5f, _fill);
        var tip = P(0, topY);
        var back = P(0, topY - Math.Min(0.18, stair.Length * 0.08));
        var dir = new SKPoint(tip.X - back.X, tip.Y - back.Y);
        var len = MathF.Max(1e-3f, MathF.Sqrt(dir.X * dir.X + dir.Y * dir.Y));
        var n = new SKPoint(-dir.Y / len * 4, dir.X / len * 4);
        _builder.MoveTo(tip);
        _builder.LineTo(back.X + n.X, back.Y + n.Y);
        _builder.LineTo(back.X - n.X, back.Y - n.Y);
        _builder.Close();
        Fill(c, Rebuilt(), CanvasTheme.WithAlpha(walk, 0.8));

        // "UP" or "DN" beside the start, when the flight is wide enough on screen to hold it.
        if (stair.Width * cam.Scale > 34)
        {
            var label = P(hw * 0.5, footY);
            Text(c, down ? "DN" : "UP", label.X, label.Y + 4, mono, walk, SKTextAlign.Center, ghost ? null : t.Surface);
        }

        if (!ghost && f is not null)
        {
            DrawStairSides(c, f, cam, t, stair);
        }

        if (mark != Mark.None)
        {
            Stroke(c, Scratch(stair.Footprint(), cam), CanvasTheme.WithAlpha(t.Primary, mark == Mark.Selected ? 1 : 0.55), mark == Mark.Selected ? 1.75f : 1.5f);
        }
    }
}
