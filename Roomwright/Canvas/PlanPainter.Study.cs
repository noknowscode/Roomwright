using System.Runtime.CompilerServices;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Plan;
using Roomwright.Presentation;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>
/// Study's markup, drawn the way a planner marks up trace over a plan: dashed clearance envelopes,
/// arrowed routes, pinch points as dimension strings, turning circles and hatched dead space.
/// Pass is ink blue; a fix is red and hatched; a review is brass and dashed. A figure goes with
/// every measurement, so no state rests on colour alone.
/// </summary>
public sealed partial class PlanPainter
{
    private const float HatchPitch = 6;
    private readonly SKPathEffect _routeDash = SKPathEffect.CreateDash([6, 4], 0);
    private readonly SKPathEffect _circleDash = SKPathEffect.CreateDash([4, 3], 0);
    private static readonly ConditionalWeakTable<Study, SKPath> DeadSpaceCache = new();

    private static string Millimetres(double metres) => $"{Math.Round(metres * 100) * 10:0}";

    private static SKMatrix CameraMatrix(PlanCamera cam) => new(
        (float)cam.Scale, 0, (float)(cam.Width / 2 - cam.Center.X * cam.Scale),
        0, (float)cam.Scale, (float)(cam.Height / 2 - cam.Center.Y * cam.Scale),
        0, 0, 1);

    /// <summary>45° lines at a fixed screen pitch, clipped to the path: the drafted hatch.</summary>
    private void Hatch(SKCanvas c, SKPath path, SKColor color, float width = 1)
    {
        var b = path.Bounds;
        if (!b.IntersectsWith(c.LocalClipBounds))
        {
            return;
        }
        b.Intersect(c.LocalClipBounds);
        c.Save();
        c.ClipPath(path, SKClipOperation.Intersect, antialias: true);
        _stroke.PathEffect = null;
        _stroke.Color = color;
        _stroke.StrokeWidth = width;
        var h = b.Height;
        for (var x = b.Left - h; x < b.Right; x += HatchPitch)
        {
            c.DrawLine(x, b.Bottom, x + h, b.Top, _stroke);
        }
        c.Restore();
    }

    private void Dashed(SKCanvas c, SKPath path, SKColor color, float width, SKPathEffect dash)
    {
        _stroke.PathEffect = dash;
        _stroke.Color = color;
        _stroke.StrokeWidth = width;
        c.DrawPath(path, _stroke);
        _stroke.PathEffect = null;
    }

    private static SKColor Ink(CanvasTheme t, Severity s) => s switch
    {
        Severity.Fix => t.Error,
        Severity.Review => t.Tertiary,
        _ => t.OnSurfaceVariant,
    };

    private static bool Shows(PlanFrame f, StudyLayers layer) => f.Study is { } s && s.Layers.HasFlag(layer);

    /// <summary>Below this many pixels a metre, the study's secondary figures (usable area, circle sizes) give way to the plan.</summary>
    private const double FineScale = 45;

    // ── Areas: dead space and room figures ─────────────────────────────────

    /// <summary>Free floor nobody can reach or stand on: behind furniture, in pinched corners. Built once per study, in metres.</summary>
    private static SKPath DeadSpace(Study study) => DeadSpaceCache.GetValue(study, s =>
    {
        var path = new SKPath();
        if (s.Grid is not { } g || s.UsableCells.Length != g.Count)
        {
            return path;
        }
        for (var y = 0; y < g.Height; y++)
        {
            var x = 0;
            while (x < g.Width)
            {
                bool Dead(int cx) => g.Kinds[y * g.Width + cx] == CellKind.Free && !s.UsableCells[y * g.Width + cx];
                if (!Dead(x))
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < g.Width && Dead(x)) x++;
                path.AddRect(new SKRect(
                    (float)(g.OriginX + start * g.Size), (float)(g.OriginY + y * g.Size),
                    (float)(g.OriginX + x * g.Size), (float)(g.OriginY + (y + 1) * g.Size)));
            }
        }
        return path;
    });

    private void DrawDeadSpace(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t)
    {
        if (!Shows(f, StudyLayers.Areas))
        {
            return;
        }
        var world = DeadSpace(f.Study!.Analysis);
        if (world.IsEmpty)
        {
            return;
        }
        using var screen = new SKPath(world);
        screen.Transform(CameraMatrix(cam));
        Hatch(c, screen, CanvasTheme.WithAlpha(t.OnSurfaceVariant, 0.4));
    }

    /// <summary>Room label figures in Study: net floor, then the floor you can actually use.</summary>
    private static string? AreaDetail(PlanFrame f, PlanCamera cam, RoomShape room)
    {
        if (!Shows(f, StudyLayers.Areas) || cam.Scale < FineScale || f.Study!.Analysis.Rooms.FirstOrDefault(r => r.Room.Info.Id == room.Info.Id) is not { } rs)
        {
            return null;
        }
        return $"{Units.Area(room.FloorArea)} · {rs.UsableArea:0.0} usable";
    }

    // ── Clearances: envelopes, swings and overlaps ─────────────────────────

    private void DrawClearances(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, SKFont mono)
    {
        if (!Shows(f, StudyLayers.Clearances))
        {
            return;
        }
        var study = f.Study!.Analysis;
        using var small = new SKFont(CanvasTheme.Mono, 9.5f);
        // Two pieces facing across one gap (a counter and an island) share it: mark the gap once.
        var marked = new HashSet<string>();

        foreach (var zones in study.Zones.GroupBy(z => z.Item.Id))
        {
            // As in the checks: a bed needs one free side, so a tight optional side stays quiet when the other is clear.
            var optionalOk = zones.Any(z => z.Optional && !z.Short);
            foreach (var z in zones)
            {
                var envelope = Scratch(z.Shape(z.Required), cam);
                if (!z.Short || (z.Optional && optionalOk))
                {
                    Dashed(c, envelope, CanvasTheme.WithAlpha(t.Primary, z.Short ? 0.3 : 0.55), 1, _dash);
                    LabelDepth(c, cam, t, z, small);
                    continue;
                }
                var severity = z.Available < z.Required * Standards.FailShare ? Severity.Fix : Severity.Review;
                var ink = Ink(t, severity);
                Dashed(c, envelope, ink, 1.25f, _dash);
                if (z.BlockedBy is { Kind: ObstacleKind.Item } other && !marked.Add(string.Join("|", new[] { z.Item.Id, other.Id }.Order())))
                {
                    continue;
                }
                // The part of the envelope something stands in.
                Vec2[] intruded = [z.FaceA + z.Normal * z.Available, z.FaceB + z.Normal * z.Available, z.FaceB + z.Normal * z.Required, z.FaceA + z.Normal * z.Required];
                using (var lost = new SKPath())
                {
                    AddPoly(lost, intruded, cam);
                    Hatch(c, lost, CanvasTheme.WithAlpha(ink, 0.75));
                }
                var mid = Vec2.Lerp(z.FaceA, z.FaceB, 0.5);
                if (z.Available > 0.02)
                {
                    DrawDim(c, cam, t, new Dim(mid, mid + z.Normal * z.Available, 0, Millimetres(z.Available),
                        severity == Severity.Fix ? DimStyle.Conflict : DimStyle.Warning), mono);
                }
            }
        }

        // Door leaves sweeping through furniture.
        foreach (var d in study.Doors.Where(d => d.InSwing.Count > 0 && d.Swing.Length > 2))
        {
            using var swing = new SKPath();
            AddPoly(swing, d.Swing, cam);
            Hatch(c, swing, CanvasTheme.WithAlpha(t.Error, 0.75));
            Stroke(c, swing, t.Error, 1.25f);
        }

        // Pieces standing in each other: the shared floor, hatched.
        foreach (var (a, b) in study.Overlaps)
        {
            using var pa = new SKPath();
            using var pb = new SKPath();
            AddPoly(pa, a.Shape, cam);
            AddPoly(pb, b.Shape, cam);
            using var shared = pa.Op(pb, SKPathOp.Intersect);
            if (shared is not null)
            {
                Hatch(c, shared, t.Error);
            }
            Stroke(c, pa, t.Error, 1.25f);
            Stroke(c, pb, t.Error, 1.25f);
        }
    }

    /// <summary>A passing envelope's depth, written inside its far edge when there's room for it.</summary>
    private void LabelDepth(SKCanvas c, PlanCamera cam, CanvasTheme t, ZoneStudy z, SKFont font)
    {
        var depthPx = z.Required * cam.Scale;
        var facePx = z.FaceA.DistanceTo(z.FaceB) * cam.Scale;
        if (depthPx < 22 || facePx < 34)
        {
            return;
        }
        var at = cam.ToScreen(Vec2.Lerp(z.FaceA, z.FaceB, 0.5) + z.Normal * (z.Required - 8 / cam.Scale));
        Text(c, Millimetres(z.Required), at.X, at.Y + 3, font, CanvasTheme.WithAlpha(t.Primary, 0.8), SKTextAlign.Center);
    }

    // ── Routes, pinch points and turning circles ───────────────────────────

    private void DrawCirculation(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, SKFont mono)
    {
        if (f.Study is not { } s)
        {
            return;
        }
        var study = s.Analysis;
        var drawn = new HashSet<string>();
        string PinchKey(Pinch p) => $"{Math.Round(p.At.X, 1)},{Math.Round(p.At.Y, 1)}";

        if (s.Layers.HasFlag(StudyLayers.Routes))
        {
            foreach (var room in study.Rooms.Where(r => r.Route.Count >= 2))
            {
                _scratch.Rewind();
                for (var i = 0; i < room.Route.Count; i++)
                {
                    var p = cam.ToScreen(room.Route[i]);
                    if (i == 0) _scratch.MoveTo(p); else _scratch.LineTo(p);
                }
                Dashed(c, _scratch, CanvasTheme.WithAlpha(t.Primary, 0.85), 1.5f, _routeDash);
                Arrowhead(c, cam.ToScreen(room.Route[^2]), cam.ToScreen(room.Route[^1]), t.Primary);
            }
            // Where a room can't be walked to, the gap that stops it, as a dimension string.
            foreach (var room in study.Rooms.Where(r => !r.Reachable && r.WalkPinch is not null))
            {
                var p = room.WalkPinch!;
                if (drawn.Add(PinchKey(p)))
                {
                    DrawDim(c, cam, t, new Dim(p.EdgeA, p.EdgeB, 0, Millimetres(p.Width), DimStyle.Conflict), mono);
                }
            }
        }

        if (s.Layers.HasFlag(StudyLayers.Access))
        {
            var stepFree = study.Project.Brief.StepFree;
            foreach (var room in study.Rooms.Where(r => r.Reachable && !r.Accessible && r.AccessPinch is not null))
            {
                var p = room.AccessPinch!;
                if (drawn.Add(PinchKey(p)))
                {
                    DrawDim(c, cam, t, new Dim(p.EdgeA, p.EdgeB, 0, Millimetres(p.Width), stepFree ? DimStyle.Conflict : DimStyle.Warning), mono);
                }
            }
            using var small = new SKFont(CanvasTheme.Mono, 10);
            foreach (var room in study.Rooms.Where(r => r.Heart is not null))
            {
                DrawTurningCircle(c, cam, t, s, room, small);
            }
        }
    }

    private void DrawTurningCircle(SKCanvas c, PlanCamera cam, CanvasTheme t, StudyMarkup s, RoomStudy room, SKFont font)
    {
        var centre = cam.ToScreen(room.Heart!.Value);
        var fits = room.TurningDiameter >= Standards.TurningDiameter - Standards.Tolerance;
        var diameter = fits ? Standards.TurningDiameter : room.TurningDiameter;
        var radius = (float)(diameter / 2 * cam.Scale);
        if (radius < 6)
        {
            return;
        }
        _scratch.Rewind();
        _scratch.AddCircle(centre.X, centre.Y, radius);
        SKColor ink;
        if (fits)
        {
            ink = t.Primary;
            Dashed(c, _scratch, CanvasTheme.WithAlpha(ink, 0.8), 1, _circleDash);
        }
        else
        {
            // Short of Ø1500: hatched where the check asks for it, quiet where the room's use doesn't need one.
            var issue = s.Issues.FirstOrDefault(i => i.Key == $"access:turn:{room.Room.Info.Id}");
            ink = issue is null ? CanvasTheme.WithAlpha(t.OnSurfaceVariant, 0.8) : Ink(t, issue.Severity);
            if (issue is not null)
            {
                Hatch(c, _scratch, CanvasTheme.WithAlpha(ink, 0.55));
            }
            Dashed(c, _scratch, ink, 1.25f, issue is null ? _circleDash : _dash);
        }
        if (cam.Scale < FineScale)
        {
            return;
        }
        Text(c, $"Ø{Millimetres(diameter)}", centre.X, centre.Y + radius + 12, font, ink, SKTextAlign.Center, t.Surface);
    }

    private void Arrowhead(SKCanvas c, SKPoint from, SKPoint to, SKColor color)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1)
        {
            return;
        }
        var ux = dx / len;
        var uy = dy / len;
        const float size = 7;
        _scratch.Rewind();
        _scratch.MoveTo(to);
        _scratch.LineTo(to.X - ux * size - uy * size * 0.55f, to.Y - uy * size + ux * size * 0.55f);
        _scratch.LineTo(to.X - ux * size + uy * size * 0.55f, to.Y - uy * size - ux * size * 0.55f);
        _scratch.Close();
        Fill(c, _scratch, color);
    }

    // ── The located issue ──────────────────────────────────────────────────

    private void DrawFocus(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t)
    {
        if (f.Study is not { Focus: { } issue } s)
        {
            return;
        }
        var ink = CanvasTheme.WithAlpha(Ink(t, issue.Severity), s.Pulse);
        foreach (var id in issue.Related)
        {
            var footprint = f.Document.FindItem(id)?.Footprint() ?? f.Document.FindStair(id)?.Footprint() ?? f.Document.FindColumn(id)?.Footprint();
            if (footprint is not null)
            {
                Stroke(c, Scratch(footprint, cam), ink, 2);
            }
        }
        var at = cam.ToScreen(issue.At);
        var radius = 16 + (float)(1 - s.Pulse) * 10;
        _stroke.PathEffect = null;
        _stroke.Color = ink;
        _stroke.StrokeWidth = 2;
        c.DrawCircle(at, radius, _stroke);
        _stroke.Color = CanvasTheme.WithAlpha(ink, s.Pulse * 0.35);
        _stroke.StrokeWidth = 6;
        c.DrawCircle(at, radius + 4, _stroke);
    }
}
