using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Scene;
using Roomwright.Presentation;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>
/// Draws the plan like a sheet from a drawing set: poché walls, door swings, furniture symbols taken
/// from the same parts the 3D views use, and dimension strings for every measurement.
/// </summary>
public sealed partial class PlanPainter : IDisposable
{
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _halo = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPathEffect _dash = SKPathEffect.CreateDash([5, 4], 0);
    private readonly SKPathEffect _dot = SKPathEffect.CreateDash([2, 3], 0);
    private readonly SKPathBuilder _builder = new();
    private SKPath _scratch = new();

    public void Paint(SKCanvas c, PlanFrame f)
    {
        var t = f.Theme;
        var cam = f.Camera;
        c.Clear(t.Background);
        DrawGrid(c, cam, t);

        using var ui = new SKFont(CanvasTheme.UiMedium, 12);
        using var mono = new SKFont(CanvasTheme.Mono, 10.5f);
        // Construct and Study draw on paper; finishes arrive with the clay and light of the later stages.
        var showFinishes = f.Stage is not (Stage.Construct or Stage.Study);
        var scheme = f.Document.ActiveScheme;

        // Floors.
        foreach (var room in f.Plan.Rooms)
        {
            var floor = FloorTone(f, room, t);
            Fill(c, Scratch(room.Polygon, cam), floor);
            if (f.Selection is { Kind: EntityKind.Room } sr && sr.Id == room.Info.Id)
            {
                Fill(c, Scratch(room.Polygon, cam), CanvasTheme.WithAlpha(t.PrimaryContainer, 0.55));
            }
            if (f.Overlay.PaintTarget is { Kind: EntityKind.Room } pt && pt.Id == room.Info.Id && f.Overlay.HoverWallFace is null)
            {
                Fill(c, Scratch(room.Polygon, cam), CanvasTheme.WithAlpha(t.Primary, 0.14));
            }
        }
        if (showFinishes)
        {
            DrawFloorSeams(c, f, cam, t);
        }
        DrawDeadSpace(c, f, cam, t);
        DrawStairs(c, f, cam, t, mono);

        // Furniture: rugs and floor items first, ceiling fixtures last (dashed, above the cut plane).
        var items = f.Document.Items
            .Select(i => (Item: i, Def: Furniture.Find(i.CatalogId)))
            .Where(x => x.Def is not null)
            .OrderBy(x => x.Def!.Placement == Placement.Ceiling ? 2 : x.Item.Height < 0.03 ? 0 : 1)
            .ThenBy(x => x.Item.Elevation + x.Item.Height);
        foreach (var (item, def) in items)
        {
            var state = f.Selection is { Kind: EntityKind.Item } s && s.Id == item.Id ? Mark.Selected
                : f.Hover is { Kind: EntityKind.Item } h && h.Id == item.Id ? Mark.Hover
                : f.Overlay.PaintTarget is { Kind: EntityKind.Item } p && p.Id == item.Id ? Mark.Hover
                : Mark.None;
            DrawItem(c, cam, t, item, def!, showFinishes ? scheme : null, state, ghost: false, conflict: false);
        }
        DrawClearances(c, f, cam, t, mono);

        // Walls (poché), openings and columns.
        DrawWalls(c, f, cam, t);
        DrawColumns(c, f, cam, t);
        DrawCirculation(c, f, cam, t, mono);

        // Room labels.
        foreach (var room in f.Plan.Rooms)
        {
            var p = cam.ToScreen(room.LabelPoint);
            var screenArea = room.Area * cam.Scale * cam.Scale;
            if (screenArea < 2500)
            {
                continue;
            }
            var paper = FloorTone(f, room, t);
            Text(c, room.Info.Name, p.X, p.Y - 2, ui, t.OnSurface, SKTextAlign.Center, paper);
            var detail = f.Stage == Stage.Construct
                ? $"{Units.Area(room.FloorArea)} · h {Units.Dimension(room.Info.CeilingHeight)}"
                : AreaDetail(f, cam, room) ?? Units.Area(room.FloorArea);
            Text(c, detail, p.X, p.Y + 13, mono, t.OnSurfaceVariant, SKTextAlign.Center, paper);
        }

        // Dimension strings: exterior walls while constructing, and the selected wall at any stage.
        if (f.Stage == Stage.Construct && cam.Scale > 28)
        {
            foreach (var w in f.Document.Walls)
            {
                var (offset, exterior) = ExteriorOffset(f.Plan, w);
                if (exterior && !(f.Selection is { Kind: EntityKind.Wall } sw && sw.Id == w.Id))
                {
                    DrawDim(c, cam, t, new Dim(w.A, w.B, offset, Units.Dimension(w.Length), DimStyle.Quiet), mono);
                }
            }
        }
        if (f.Selection is { Kind: EntityKind.Wall } selWall && f.Document.FindWall(selWall.Id) is { } sel)
        {
            var (offset, _) = ExteriorOffset(f.Plan, sel);
            DrawDim(c, cam, t, new Dim(sel.A, sel.B, offset, Units.Dimension(sel.Length), DimStyle.Selected), mono);
        }

        DrawSection(c, f, cam, t, ui);
        DrawFocus(c, f, cam, t);
        DrawWallFix(c, f, cam, t, mono);
        DrawOverlay(c, f, cam, t, mono);
        DrawSelectionHandles(c, f, cam, t);
        DrawScaleBar(c, cam, t, mono);
        DrawNorth(c, cam, t, f.Document.ActiveScheme.Atmosphere.NorthDegrees);
    }

    private enum Mark { None, Hover, Selected }

    // ── Grid ───────────────────────────────────────────────────────────────

    private void DrawGrid(SKCanvas c, PlanCamera cam, CanvasTheme t)
    {
        var tl = cam.ToWorld(0, 0);
        var br = cam.ToWorld(cam.Width, cam.Height);
        var minor = cam.Scale >= 160 ? 0.1 : cam.Scale >= 45 ? 0.5 : 1.0;
        var major = cam.Scale >= 25 ? 1.0 : 5.0;
        void Lines(double step, SKColor color)
        {
            _stroke.Color = color;
            _stroke.StrokeWidth = 1;
            _stroke.PathEffect = null;
            for (var x = Math.Floor(tl.X / step) * step; x <= br.X; x += step)
            {
                var sx = (float)Math.Round(cam.ToScreen(new Vec2(x, 0)).X) + 0.5f;
                c.DrawLine(sx, 0, sx, (float)cam.Height, _stroke);
            }
            for (var y = Math.Floor(tl.Y / step) * step; y <= br.Y; y += step)
            {
                var sy = (float)Math.Round(cam.ToScreen(new Vec2(0, y)).Y) + 0.5f;
                c.DrawLine(0, sy, (float)cam.Width, sy, _stroke);
            }
        }
        if (minor < major)
        {
            Lines(minor, CanvasTheme.WithAlpha(t.OutlineVariant, t.IsDark ? 0.45 : 0.55));
        }
        Lines(major, CanvasTheme.WithAlpha(t.Outline, t.IsDark ? 0.3 : 0.28));
    }

    // ── Walls and openings ─────────────────────────────────────────────────

    private void DrawWalls(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t)
    {
        var poche = Poche(t);
        // While the shell is the subject, load-bearing walls keep the solid poché and partitions read
        // lighter, outlined: the drawing-set convention that tells you which walls can move.
        var shell = f.Stage is Stage.Construct or Stage.Study;
        var partition = CanvasTheme.Mix(t.Surface, poche, t.IsDark ? 0.4 : 0.34);
        foreach (var w in f.Document.Walls)
        {
            if (!f.Plan.Footprints.TryGetValue(w.Id, out var quad))
            {
                continue;
            }
            var light = shell && !w.Structural;
            void Solid(Vec2[] slice)
            {
                var path = Scratch(slice, cam);
                Fill(c, path, light ? partition : poche);
                if (light)
                {
                    Stroke(c, path, poche, 1);
                }
            }
            var openings = f.Plan.Openings.Where(o => o.Wall.Id == w.Id).OrderBy(o => o.Opening.Offset).ToList();
            var cursor = 0.0;
            foreach (var os in openings)
            {
                var s0 = Math.Max(cursor, os.Opening.Offset - os.Opening.Width / 2);
                var s1 = Math.Min(w.Length, os.Opening.Offset + os.Opening.Width / 2);
                if (s0 > cursor + 1e-4)
                {
                    Solid(WallFootprints.Slice(w, quad, cursor, s0));
                }
                DrawOpening(c, cam, t, os, quad, s0, s1, f);
                cursor = Math.Max(cursor, s1);
            }
            if (cursor < w.Length - 1e-4)
            {
                Solid(WallFootprints.Slice(w, quad, cursor, w.Length));
            }

            var selected = f.Selection is { Kind: EntityKind.Wall } s && s.Id == w.Id;
            var hovered = f.Hover is { Kind: EntityKind.Wall } h && h.Id == w.Id;
            if (selected || hovered)
            {
                Stroke(c, Scratch(quad, cam), CanvasTheme.WithAlpha(t.Primary, selected ? 1 : 0.55), selected ? 2 : 1.5f);
            }
        }

        // Paint tool: highlight the faces of the room whose walls would change.
        if (f.Overlay.HoverWallFace is { } roomId)
        {
            _stroke.StrokeCap = SKStrokeCap.Round;
            foreach (var face in f.Plan.Faces.Where(x => x.RoomId == roomId))
            {
                Line(c, cam.ToScreen(face.A), cam.ToScreen(face.B), t.Primary, 3);
            }
            _stroke.StrokeCap = SKStrokeCap.Butt;
        }
    }

    private void DrawOpening(SKCanvas c, PlanCamera cam, CanvasTheme t, OpeningShape os, Vec2[] quad, double s0, double s1, PlanFrame? f)
    {
        var o = os.Opening;
        var w = os.Wall;
        var d = w.Direction;
        var n = w.Normal;
        var half = w.Thickness / 2;
        var ink = t.IsDark ? CanvasTheme.Mix(t.OnSurface, t.Background, 0.18) : t.OnSurface;
        var column = WallFootprints.Slice(w, quad, s0, s1);
        var selected = f?.Selection is { Kind: EntityKind.Opening } s && s.Id == o.Id;
        var hovered = f?.Hover is { Kind: EntityKind.Opening } h && h.Id == o.Id;

        Vec2 At(double along, double across) => w.A + d * along + n * across;

        if (o.Kind == OpeningKind.Window)
        {
            Fill(c, Scratch(column, cam), t.Surface);
            Stroke(c, Scratch(column, cam), ink, 1);
            DrawWindowJoinery(c, cam, t, os, s0, s1, f);
        }
        else
        {
            Fill(c, Scratch(column, cam), t.Background);
            Line(c, cam.ToScreen(At(s0, -half)), cam.ToScreen(At(s0, half)), ink, 1.5f);
            Line(c, cam.ToScreen(At(s1, -half)), cam.ToScreen(At(s1, half)), ink, 1.5f);
            if (o.Head != OpeningHead.Square && o.Kind != OpeningKind.Window)
            {
                // An arch overhead: dashed lines across the opening on both faces, the usual mark for a head above the cut.
                _stroke.PathEffect = _dash;
                var thin = CanvasTheme.WithAlpha(t.OnSurfaceVariant, 0.9);
                foreach (var across in new[] { -half, half })
                {
                    Line(c, cam.ToScreen(At(s0, across)), cam.ToScreen(At(s1, across)), thin, 1);
                }
                _stroke.PathEffect = null;
            }
            if (o.Kind == OpeningKind.Door)
            {
                var door = DoorGeometry.Of(w, o);
                var thin = CanvasTheme.WithAlpha(t.OnSurfaceVariant, 0.9);
                _stroke.PathEffect = null;
                foreach (var line in door.Lines)
                {
                    Stroke(c, Open(line, cam), thin, 1);
                }
                _stroke.PathEffect = _dash;
                foreach (var ghost in door.Ghosts)
                {
                    Stroke(c, Scratch(ghost, cam), thin, 1);
                }
                _stroke.PathEffect = null;
                DrawDoorJoinery(c, cam, t, os, s0, s1, door, f);
            }
        }

        if (selected || hovered)
        {
            Stroke(c, Scratch(column, cam), CanvasTheme.WithAlpha(t.Primary, selected ? 1 : 0.55), 2);
        }
    }

    /// <summary>Offset for a wall's dimension string: outside the building when one side is exterior.</summary>
    private static (double Offset, bool Exterior) ExteriorOffset(PlanModel plan, Wall w)
    {
        var faces = plan.Faces.Where(x => x.WallId == w.Id).ToList();
        var outside = faces.FirstOrDefault(x => x.RoomId is null);
        var inside = faces.Any(x => x.RoomId is not null);
        var gap = w.Thickness / 2 + 0.45;
        if (outside.WallId is not null && inside)
        {
            var sign = Vec2.Dot(outside.Normal, w.Direction.Perp()) > 0 ? 1 : -1;
            return (sign * gap, true);
        }
        return (gap, false);
    }

    // ── Furniture ──────────────────────────────────────────────────────────

    private static byte ToByte(double linear) => (byte)Math.Clamp(Vec3.LinearToSrgb(Math.Clamp(linear, 0, 1)) * 255, 0, 255);

    private static SKPath? PartOutline(Part part, Item item, PlanCamera cam)
    {
        switch (part.Kind)
        {
            case PartKind.Box or PartKind.Wedge:
            {
                return PolyPath(part.PlanCorners().Select(item.LocalToPlan).ToArray(), cam);
            }
            case PartKind.Cylinder:
            {
                var cx = (part.Min.X + part.Max.X) / 2;
                var cz = (part.Min.Z + part.Max.Z) / 2;
                var rx = (part.Max.X - part.Min.X) / 2;
                var rz = (part.Max.Z - part.Min.Z) / 2;
                var pts = new Vec2[24];
                for (var i = 0; i < pts.Length; i++)
                {
                    var a = i * 2 * Math.PI / pts.Length;
                    pts[i] = item.LocalToPlan(new Vec2(cx + Math.Cos(a) * rx, cz + Math.Sin(a) * rz));
                }
                return PolyPath(pts, cam);
            }
            default:
            {
                var center = cam.ToScreen(item.LocalToPlan(new Vec2(part.Center.X, part.Center.Z)));
                using var b = new SKPathBuilder();
                b.AddCircle(center.X, center.Y, (float)(part.Radius * cam.Scale));
                return b.Detach();
            }
        }
    }

    // ── Overlay ────────────────────────────────────────────────────────────

    private void DrawOverlay(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, SKFont mono)
    {
        var o = f.Overlay;

        // Guides first, under everything else in the overlay.
        _stroke.PathEffect = _dot;
        foreach (var g in o.Guides)
        {
            Line(c, cam.ToScreen(g.From), cam.ToScreen(g.To), CanvasTheme.WithAlpha(t.Primary, 0.75), 1);
        }
        _stroke.PathEffect = null;

        if (!o.GhostWalls.IsEmpty)
        {
            var quads = WallFootprints.Compute(o.GhostWalls);
            foreach (var w in o.GhostWalls)
            {
                if (quads.TryGetValue(w.Id, out var q))
                {
                    Fill(c, Scratch(q, cam), CanvasTheme.WithAlpha(t.Primary, 0.28));
                    Stroke(c, Scratch(q, cam), t.Primary, 1.25f);
                }
            }
        }

        if (o.GhostRect is { } rect)
        {
            var a = cam.ToScreen(rect.A);
            var b = cam.ToScreen(rect.B);
            var r = SKRect.Create(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
            _fill.Color = CanvasTheme.WithAlpha(t.Primary, 0.08);
            c.DrawRect(r, _fill);
        }

        if (o.GhostOpening is { } go && f.Plan.Footprints.TryGetValue(go.Wall.Id, out var gq))
        {
            var s0 = go.Opening.Offset - go.Opening.Width / 2;
            var s1 = go.Opening.Offset + go.Opening.Width / 2;
            DrawOpening(c, cam, t, go, gq, s0, s1, null);
            Stroke(c, Scratch(WallFootprints.Slice(go.Wall, gq, s0, s1), cam), t.Primary, 2);
        }

        if (o.GhostColumn is { } gc)
        {
            DrawColumn(c, cam, t, gc, Mark.None, ghost: true);
        }
        if (o.GhostStair is { } gs)
        {
            DrawStair(c, cam, t, gs, Mark.None, ghost: true, mono);
        }

        if (o.GhostItem is { } gi && Furniture.Find(gi.CatalogId) is { } gdef)
        {
            DrawItem(c, cam, t, gi, gdef, null, Mark.None, ghost: true, conflict: o.GhostConflict);
            if (o.GhostLabel is { } label)
            {
                var p = cam.ToScreen(gi.Position);
                Pill(c, label, p.X, p.Y - (float)(Math.Max(gi.Width, gi.Depth) * cam.Scale / 2) - 16, mono, o.GhostConflict ? t.Error : t.Primary, t.Surface);
            }
        }

        foreach (var d in o.Dims)
        {
            DrawDim(c, cam, t, d, mono);
        }

        if (o.Snap is { } snap)
        {
            DrawSnap(c, cam, t, snap, mono);
        }

        if (o.TypedLength is { } typed && o.TypedAt is { } at)
        {
            var p = cam.ToScreen(at);
            Pill(c, typed + " m▏", p.X + 18, p.Y + 26, mono, t.Primary, t.OnPrimary, filled: true);
        }
    }

    private void DrawSnap(SKCanvas c, PlanCamera cam, CanvasTheme t, SnapMarker snap, SKFont mono)
    {
        var p = cam.ToScreen(snap.Point);
        _stroke.PathEffect = null;
        _stroke.Color = t.Primary;
        _stroke.StrokeWidth = 1.5f;
        _fill.Color = t.Surface;
        switch (snap.Kind)
        {
            case SnapKind.Endpoint:
                c.DrawRect(p.X - 5, p.Y - 5, 10, 10, _fill);
                c.DrawRect(p.X - 5, p.Y - 5, 10, 10, _stroke);
                break;
            case SnapKind.Midpoint:
            {
                _builder.MoveTo(p.X, p.Y - 6);
                _builder.LineTo(p.X + 6, p.Y + 4.5f);
                _builder.LineTo(p.X - 6, p.Y + 4.5f);
                _builder.Close();
                var tri = Rebuilt();
                c.DrawPath(tri, _fill);
                c.DrawPath(tri, _stroke);
                break;
            }
            case SnapKind.Grid:
                c.DrawLine(p.X - 4, p.Y, p.X + 4, p.Y, _stroke);
                c.DrawLine(p.X, p.Y - 4, p.X, p.Y + 4, _stroke);
                break;
            case SnapKind.None:
                c.DrawCircle(p.X, p.Y, 3, _stroke);
                break;
            default:
                c.DrawLine(p.X - 5, p.Y - 5, p.X + 5, p.Y + 5, _stroke);
                c.DrawLine(p.X - 5, p.Y + 5, p.X + 5, p.Y - 5, _stroke);
                break;
        }
        if (snap.Label is { } label)
        {
            Pill(c, label, p.X + 14, p.Y - 14, mono, t.Primary, t.Surface, align: SKTextAlign.Left);
        }
    }

    /// <summary>A dimension string: extension lines, a dimension line with 45° ticks, and set-in figures.</summary>
    public void DrawDim(SKCanvas c, PlanCamera cam, CanvasTheme t, Dim d, SKFont mono)
    {
        var len = d.A.DistanceTo(d.B);
        if (len < 1e-4)
        {
            return;
        }
        var dir = (d.B - d.A) / len;
        var n = dir.Perp();
        var color = d.Style switch
        {
            DimStyle.Quiet => CanvasTheme.WithAlpha(t.OnSurfaceVariant, 0.9),
            DimStyle.Conflict => t.Error,
            DimStyle.Warning => t.Tertiary,
            _ => t.Primary,
        };
        var a = d.A + n * d.Offset;
        var b = d.B + n * d.Offset;
        var sa = cam.ToScreen(a);
        var sb = cam.ToScreen(b);
        _stroke.PathEffect = null;

        if (Math.Abs(d.Offset) > 0.05)
        {
            var sign = Math.Sign(d.Offset);
            var gap = Math.Min(Math.Abs(d.Offset) - 0.02, 0.12) * sign;
            var over = sign * 0.08;
            Line(c, cam.ToScreen(d.A + n * gap), cam.ToScreen(d.A + n * (d.Offset + over)), CanvasTheme.WithAlpha(color, 0.7), 1);
            Line(c, cam.ToScreen(d.B + n * gap), cam.ToScreen(d.B + n * (d.Offset + over)), CanvasTheme.WithAlpha(color, 0.7), 1);
        }
        Line(c, sa, sb, color, 1);

        // 45° ticks, the drawing-set signature.
        var sdx = sb.X - sa.X;
        var sdy = sb.Y - sa.Y;
        var sl = MathF.Sqrt(sdx * sdx + sdy * sdy);
        if (sl < 1)
        {
            return;
        }
        var ux = sdx / sl;
        var uy = sdy / sl;
        var tx = (ux - uy) * 0.7071f * 5;
        var ty = (uy + ux) * 0.7071f * 5;
        Line(c, new SKPoint(sa.X - tx, sa.Y - ty), new SKPoint(sa.X + tx, sa.Y + ty), color, 1.5f);
        Line(c, new SKPoint(sb.X - tx, sb.Y - ty), new SKPoint(sb.X + tx, sb.Y + ty), color, 1.5f);

        var width = mono.MeasureText(d.Text);
        if (sl < width + 14)
        {
            return;
        }
        var angle = MathF.Atan2(uy, ux) * 180 / MathF.PI;
        if (angle > 90) angle -= 180;
        if (angle < -90) angle += 180;
        var mid = new SKPoint((sa.X + sb.X) / 2, (sa.Y + sb.Y) / 2);
        c.Save();
        c.Translate(mid.X, mid.Y);
        c.RotateDegrees(angle);
        if (d.Style is DimStyle.Live or DimStyle.Clearance or DimStyle.Conflict or DimStyle.Warning or DimStyle.Selected)
        {
            _fill.Color = t.Background;
            c.DrawRoundRect(new SKRect(-width / 2 - 4, -15, width / 2 + 4, -2), 2, 2, _fill);
        }
        using var font = new SKFont(d.Style == DimStyle.Quiet ? CanvasTheme.Mono : CanvasTheme.MonoMedium, mono.Size);
        Text(c, d.Text, 0, -5, font, color, SKTextAlign.Center);
        c.Restore();
    }

    // ── Fix walls ──────────────────────────────────────────────────────────

    /// <summary>A primary ring at each spot Fix walls will change or just changed, labelled with what it does there.</summary>
    private void DrawWallFix(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, SKFont mono)
    {
        if (f.WallFix is not { } fix)
        {
            return;
        }
        var ink = CanvasTheme.WithAlpha(t.Primary, fix.Alpha * fix.Pulse);
        var radius = 14 + (float)(1 - fix.Pulse) * 10;
        _stroke.PathEffect = null;
        foreach (var mark in fix.Marks)
        {
            var at = cam.ToScreen(mark.At);
            _stroke.Color = CanvasTheme.WithAlpha(t.Primary, fix.Alpha * fix.Pulse * 0.3);
            _stroke.StrokeWidth = 6;
            c.DrawCircle(at, radius + 4, _stroke);
            _stroke.Color = ink;
            _stroke.StrokeWidth = 2;
            c.DrawCircle(at, radius, _stroke);
            var label = mark.Kind switch
            {
                WallFixKind.Gap => "gap",
                WallFixKind.Overshoot => "overshoot",
                _ => "overlap",
            };
            Pill(c, label, at.X + radius + 6, at.Y - radius - 2, mono, CanvasTheme.WithAlpha(t.Primary, fix.Alpha),
                CanvasTheme.WithAlpha(t.Surface, fix.Alpha), align: SKTextAlign.Left);
        }
    }

    // ── Selection handles ──────────────────────────────────────────────────

    public const float HandleRadius = 5;

    private void DrawSelectionHandles(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t)
    {
        _stroke.PathEffect = null;
        if (f.Selection is { Kind: EntityKind.Item } si && f.Document.FindItem(si.Id) is { } item)
        {
            foreach (var corner in item.Footprint())
            {
                Handle(c, cam.ToScreen(corner), t, square: true);
            }
            var (rotate, stem) = RotateHandle(item, cam);
            Line(c, stem, rotate, t.Primary, 1);
            Handle(c, rotate, t, square: false);
        }
        else if (f.Selection is { Kind: EntityKind.Wall } sw && f.Document.FindWall(sw.Id) is { } wall)
        {
            Handle(c, cam.ToScreen(wall.A), t, square: false);
            Handle(c, cam.ToScreen(wall.B), t, square: false);
        }
        else if (f.Selection is { Kind: EntityKind.Stair } ss && f.Document.FindStair(ss.Id) is { } stair)
        {
            // The top of the flight drags to set its length; the foot stays put.
            Handle(c, cam.ToScreen(stair.End), t, square: false);
        }
    }

    /// <summary>Rotation handle position (and the point on the item's front edge it hangs from).</summary>
    public static (SKPoint Handle, SKPoint Stem) RotateHandle(Item item, PlanCamera cam)
    {
        var stem = item.LocalToPlan(new Vec2(0, item.Depth / 2));
        var handle = stem + item.Front * (26 / cam.Scale);
        return (cam.ToScreen(handle), cam.ToScreen(stem));
    }

    private void Handle(SKCanvas c, SKPoint p, CanvasTheme t, bool square)
    {
        _fill.Color = t.Surface;
        _stroke.Color = t.Primary;
        _stroke.StrokeWidth = 1.5f;
        if (square)
        {
            var r = new SKRect(p.X - 4.5f, p.Y - 4.5f, p.X + 4.5f, p.Y + 4.5f);
            c.DrawRect(r, _fill);
            c.DrawRect(r, _stroke);
        }
        else
        {
            c.DrawCircle(p, HandleRadius, _fill);
            c.DrawCircle(p, HandleRadius, _stroke);
        }
    }

    // ── Furniture of the sheet: scale bar and north point ──────────────────

    private void DrawScaleBar(SKCanvas c, PlanCamera cam, CanvasTheme t, SKFont mono)
    {
        // Round lengths in the drawing's own units: metres, or feet in imperial.
        var imperial = Units.IsImperial(Units.Display);
        double[] options = imperial ? [0.6096, 0.9144, 1.524, 3.048, 6.096, 15.24] : [0.5, 1, 2, 5, 10, 20];
        var length = options.FirstOrDefault(l => l * cam.Scale >= 70, options[^1]);
        var px = (float)(length * cam.Scale);
        var x0 = 20f;
        var y = (float)cam.Height - 22;
        var color = t.OnSurfaceVariant;
        Line(c, new SKPoint(x0, y), new SKPoint(x0 + px, y), color, 1);
        for (var i = 0; i <= 2; i++)
        {
            var x = x0 + px * i / 2;
            Line(c, new SKPoint(x - 3.5f, y + 3.5f), new SKPoint(x + 3.5f, y - 3.5f), color, 1.5f);
        }
        Text(c, "0", x0, y - 7, mono, color, SKTextAlign.Center);
        var label = Units.Display switch
        {
            UnitSystem.Metres => FormattableString.Invariant($"{length:0.#} m"),
            UnitSystem.Inches => Units.Length(length),
            UnitSystem.FeetInches => FormattableString.Invariant($"{Math.Round(length / 0.3048):0}'"),
            _ => Units.Length(length),
        };
        Text(c, label, x0 + px, y - 7, mono, color, SKTextAlign.Center);
    }

    private void DrawNorth(SKCanvas c, PlanCamera cam, CanvasTheme t, double northDegrees)
    {
        var cx = (float)cam.Width - 34;
        var cy = 34f;
        _stroke.Color = CanvasTheme.WithAlpha(t.OnSurfaceVariant, 0.8);
        _stroke.StrokeWidth = 1;
        _stroke.PathEffect = null;
        c.DrawCircle(cx, cy, 14, _stroke);
        c.Save();
        c.Translate(cx, cy);
        c.RotateDegrees((float)northDegrees);
        _builder.MoveTo(0, -12);
        _builder.LineTo(5, 6);
        _builder.LineTo(0, 3);
        _builder.LineTo(-5, 6);
        _builder.Close();
        _fill.Color = t.OnSurface;
        c.DrawPath(Rebuilt(), _fill);
        using var font = new SKFont(CanvasTheme.UiMedium, 10);
        Text(c, "N", 0, -18, font, t.OnSurfaceVariant, SKTextAlign.Center);
        c.Restore();
    }

    // ── Primitives ─────────────────────────────────────────────────────────

    /// <summary>The polygon as a screen path, valid until the next <see cref="Scratch"/> or <see cref="Rebuilt"/>.</summary>
    private SKPath Scratch(IReadOnlyList<Vec2> pts, PlanCamera cam)
    {
        AddPoly(_builder, pts, cam);
        return Rebuilt();
    }

    /// <summary>Takes what <see cref="_builder"/> holds as the scratch path and releases the previous one.</summary>
    private SKPath Rebuilt()
    {
        _scratch.Dispose();
        return _scratch = _builder.Detach();
    }

    /// <summary>The polygon as a path the caller owns.</summary>
    private static SKPath PolyPath(IReadOnlyList<Vec2> pts, PlanCamera cam)
    {
        using var b = new SKPathBuilder();
        AddPoly(b, pts, cam);
        return b.Detach();
    }

    /// <summary>The polyline as a screen path, valid until the next <see cref="Scratch"/> or <see cref="Rebuilt"/>.</summary>
    private SKPath Open(IReadOnlyList<Vec2> pts, PlanCamera cam)
    {
        for (var i = 0; i < pts.Count; i++)
        {
            var p = cam.ToScreen(pts[i]);
            if (i == 0) _builder.MoveTo(p); else _builder.LineTo(p);
        }
        return Rebuilt();
    }

    private static void AddPoly(SKPathBuilder p, IReadOnlyList<Vec2> pts, PlanCamera cam)
    {
        for (var i = 0; i < pts.Count; i++)
        {
            var s = cam.ToScreen(pts[i]);
            if (i == 0) p.MoveTo(s); else p.LineTo(s);
        }
        p.Close();
    }

    private void Fill(SKCanvas c, SKPath path, SKColor color)
    {
        _fill.Color = color;
        c.DrawPath(path, _fill);
    }

    private void Stroke(SKCanvas c, SKPath path, SKColor color, float width)
    {
        _stroke.Color = color;
        _stroke.StrokeWidth = width;
        c.DrawPath(path, _stroke);
    }

    private void Line(SKCanvas c, SKPoint a, SKPoint b, SKColor color, float width)
    {
        _stroke.Color = color;
        _stroke.StrokeWidth = width;
        c.DrawLine(a, b, _stroke);
    }

    private static SKColor FloorTone(PlanFrame f, RoomShape room, CanvasTheme t) => f.Stage is not (Stage.Construct or Stage.Study)
        ? CanvasTheme.Mix(t.Surface, CanvasTheme.MaterialColor(Edits.FinishOf(f.Document, Scheme.RoomFloorKey(room.Info.Id), Materials.DefaultFloor)), t.IsDark ? 0.35 : 0.42)
        : t.Surface;

    private void Text(SKCanvas c, string text, float x, float y, SKFont font, SKColor color, SKTextAlign align, SKColor? halo = null)
    {
        if (halo is { } h)
        {
            // Knock the label out of the linework beneath it, the way drafted room names read over furniture.
            _halo.Color = h;
            c.DrawText(text, x, y, align, font, _halo);
        }
        _text.Color = color;
        c.DrawText(text, x, y, align, font, _text);
    }

    private void Pill(SKCanvas c, string text, float x, float y, SKFont font, SKColor ink, SKColor paper, bool filled = false, SKTextAlign align = SKTextAlign.Center)
    {
        var w = font.MeasureText(text);
        var left = align == SKTextAlign.Center ? x - w / 2 - 6 : x - 6;
        var r = new SKRect(left, y - 12, left + w + 12, y + 6);
        _fill.Color = filled ? ink : paper;
        c.DrawRoundRect(r, 3, 3, _fill);
        if (!filled)
        {
            _stroke.Color = CanvasTheme.WithAlpha(ink, 0.5);
            _stroke.StrokeWidth = 1;
            _stroke.PathEffect = null;
            c.DrawRoundRect(r, 3, 3, _stroke);
        }
        Text(c, text, left + 6, y, font, filled ? paper : ink, SKTextAlign.Left);
    }

    public void Dispose()
    {
        _fill.Dispose();
        _stroke.Dispose();
        _text.Dispose();
        _halo.Dispose();
        _dash.Dispose();
        _dot.Dispose();
        _routeDash.Dispose();
        _circleDash.Dispose();
        _scratch.Dispose();
        _builder.Dispose();
    }
}
