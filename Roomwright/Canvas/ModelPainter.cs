using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Rendering;
using Roomwright.Core.Scene;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>
/// How the 3D preview draws. <see cref="Shaded"/> is the lit architectural model (Construct, Render);
/// <see cref="Blueprint"/> is the building stages' look: contact shadows, light tops with white
/// edges, no dark outlines, a dot-grid ground and blueprint-blue selection.
/// </summary>
public enum ModelStyle { Shaded, Blueprint }

/// <summary>Everything one 3D preview frame draws. Immutable, so drawing on the render thread is safe.</summary>
public sealed record ModelFrame(
    RenderScene Scene,
    CameraPose Pose,
    bool StraightVerticals,
    CanvasTheme Theme,
    int SelectedEntity = -1,
    int HoverEntity = -1,
    int GhostEntity = -1,
    bool GhostConflict = false,
    double? FrameAspect = null,
    bool Transparent = false,
    ModelStyle Style = ModelStyle.Shaded,
    double Finish = 1,
    bool FinishUniform = false,
    ModelGizmo? Gizmo = null,
    GizmoHandle ActiveHandle = GizmoHandle.None,
    double Sunlight = 0,
    SunPath? SunPath = null,
    int HighlightMaterial = -1,
    SectionLine? Section = null,
    IReadOnlyList<SectionLevel>? Levels = null);

/// <summary>
/// The 3D preview: a painter's-algorithm renderer over the scene the path tracer uses. Flat shading
/// from the scheme's sun and lamps, soft contact shadows under furniture, and hairline edges give the
/// look of a clean architectural model. Runs on every Skia head with no GPU 3D API.
/// </summary>
public sealed class ModelPainter : IDisposable
{
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _seam = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.7f };
    private readonly SKPaint _edge = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f };
    private readonly SKPaint _shadow = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _dots = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = 2.2f };
    private readonly SKPath _path = new();

    /// <summary>Faces drawn in the last frame, for the frame log.</summary>
    public int LastFaceCount { get; private set; }

    /// <summary>Surface marks (seams, joints, screws) drawn in the last frame, for the frame log.</summary>
    public int LastMarkCount { get; private set; }
    private readonly List<Projected> _list = [];
    private readonly List<Projected> _hidden = [];
    private readonly SKPathEffect _dash = SKPathEffect.CreateDash([4, 3], 0);
    private readonly List<SKPoint> _dotPoints = [];
    private readonly SKMaskFilter _shadedBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6);
    private readonly SKPaint _sun = new() { IsAntialias = true, Style = SKPaintStyle.Fill, BlendMode = SKBlendMode.Screen };
    private SKMaskFilter? _sunBlur;
    private float _sunSigma;
    private SKMaskFilter? _tightBlur;
    private SKMaskFilter? _wideBlur;
    private (float Tight, float Wide) _blurSigma;

    private struct Projected
    {
        public MeshFace Face;
        public SKPoint[] Points;
        public double Depth;
        public int Layer;
    }

    public void Paint(SKCanvas c, ModelFrame f, float width, float height)
    {
        var t = f.Theme;
        if (f.Transparent)
        {
            c.Clear(SKColors.Transparent);
        }
        else
        {
            c.Clear(t.Background);
        }
        if (width < 2 || height < 2)
        {
            return;
        }
        var cam = new Camera(f.Pose, width / height, f.StraightVerticals);
        var mesh = ModelMesh.For(f.Scene, f.Section);
        var blueprint = f.Style == ModelStyle.Blueprint;
        // Blueprint faces mix the clay model under studio light with the finishes under the scheme's
        // light, by each face's share of the Furnish ↔ Refine sweep. Settled, only one is needed.
        var light = blueprint && f.Finish <= 0 ? Lighting.Studio(cam) : Lighting.From(f.Scene, lifted: blueprint);
        var clayLight = blueprint && f.Finish is > 0 and < 1 ? Lighting.Studio(cam) : null;
        SetSweep(f, cam, mesh);
        // Pixels per metre at the camera target: sets dot pitch and blur sizes so they scale with zoom.
        var ppm = height / (2 * f.Pose.Distance * cam.TanHalf);

        SKPoint Project(Vec3 view) =>
            cam.ViewToNdc(view) is var (x, y) ? new SKPoint((float)((x + 1) * 0.5 * width), (float)((1 - y) * 0.5 * height)) : default;

        // Ground plane.
        if (!f.Transparent && blueprint)
        {
            DrawDotGrid(c, cam, mesh, Project, ppm, width, height, t);
        }
        else if (!f.Transparent)
        {
            var (bmin, bmax) = mesh.Bounds;
            var cx = (bmin.X + bmax.X) / 2;
            var cz = (bmin.Z + bmax.Z) / 2;
            const double R = 60;
            Vec3[] ground = [new(cx - R, -0.02, cz - R), new(cx + R, -0.02, cz - R), new(cx + R, -0.02, cz + R), new(cx - R, -0.02, cz + R)];
            if (ClipAndProject(cam, ground, Project) is { } gp && cam.Eye.Y > 0)
            {
                Polygon(gp);
                _fill.Color = CanvasTheme.Mix(t.Background, t.SurfaceVariant, 0.9);
                c.DrawPath(_path, _fill);
            }
        }

        _list.Clear();
        _hidden.Clear();
        foreach (var face in mesh.Faces)
        {
            var toEye = cam.Eye - face.Center;
            if (face.Role != FaceRole.Glass && Vec3.Dot(face.Normal, toEye) <= 0)
            {
                // The far side of the selection shows through as dashed hidden lines.
                if (blueprint && face.Entity >= 0 && (face.Entity == f.SelectedEntity || face.Entity == f.GhostEntity)
                    && ClipAndProject(cam, face.Points, Project) is { } hidden)
                {
                    _hidden.Add(new Projected { Face = face, Points = hidden });
                }
                continue;
            }
            var pts = ClipAndProject(cam, face.Points, Project);
            if (pts is null)
            {
                continue;
            }
            _list.Add(new Projected
            {
                Face = face,
                Points = pts,
                Depth = toEye.Length,
                Layer = face.Role switch { FaceRole.Floor => 0, FaceRole.Rug => 1, _ => 2 },
            });
        }
        _list.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : b.Depth.CompareTo(a.Depth));
        LastFaceCount = _list.Count;

        var shadowsDrawn = false;
        foreach (var p in _list)
        {
            if (p.Layer == 2 && !shadowsDrawn)
            {
                DrawSunPathGround(c, f.SunPath, cam, Project, t);
                DrawSunlight(c, f, cam, Project, ppm, t);
                DrawGroundContact(c, f, cam, mesh, Project, ppm, t);
                shadowsDrawn = true;
            }
            if (blueprint)
            {
                DrawBlueprintFace(c, f, p, cam, light, clayLight, Project, t);
            }
            else
            {
                DrawFace(c, f, p, cam, light, t);
            }
        }
        if (!shadowsDrawn)
        {
            DrawSunPathGround(c, f.SunPath, cam, Project, t);
            DrawSunlight(c, f, cam, Project, ppm, t);
            DrawGroundContact(c, f, cam, mesh, Project, ppm, t);
        }

        DrawSectionLevels(c, f, cam, Project, t);

        if (blueprint)
        {
            DrawBlueprintOverlay(c, f, cam, Project, t);
            if (f.Gizmo is { } gizmo)
            {
                DrawGizmo(c, gizmo, f.ActiveHandle, cam, Project, t);
            }
            if (f.SunPath is { } sunPath)
            {
                DrawSunPathSky(c, sunPath, cam, Project, t);
            }
        }

        if (f.FrameAspect is { } aspect)
        {
            DrawFrameGuides(c, width, height, aspect, t);
        }
    }

    /// <summary>
    /// The selection drawn like a blueprint on top of the model: hidden edges dashed, front edges in
    /// ink, a door's swing dashed on the floor. Hover gets a lighter outline; a conflicting ghost
    /// goes red and dashed.
    /// </summary>
    private void DrawBlueprintOverlay(SKCanvas c, ModelFrame f, Camera cam, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        _edge.PathEffect = _dash;
        _edge.StrokeWidth = 1;
        foreach (var p in _hidden)
        {
            var conflict = p.Face.Entity == f.GhostEntity && f.GhostConflict;
            _edge.Color = CanvasTheme.WithAlpha(conflict ? t.Error : t.Primary, 0.55);
            StrokeEdges(c, p, p.Face, all: false);
        }
        foreach (var p in _list)
        {
            var e = p.Face.Entity;
            if (e < 0)
            {
                continue;
            }
            if (e == f.SelectedEntity)
            {
                _edge.Color = t.Primary;
                _edge.StrokeWidth = 1.5f;
                _edge.PathEffect = null;
            }
            else if (e == f.GhostEntity)
            {
                _edge.Color = f.GhostConflict ? t.Error : t.Primary;
                _edge.StrokeWidth = 1.5f;
                _edge.PathEffect = f.GhostConflict ? _dash : null;
            }
            else if (e == f.HoverEntity)
            {
                _edge.Color = CanvasTheme.WithAlpha(t.Primary, 0.55);
                _edge.StrokeWidth = 1.2f;
                _edge.PathEffect = null;
            }
            else
            {
                continue;
            }
            StrokeEdges(c, p, p.Face, all: false);
        }
        _edge.PathEffect = null;

        var doc = f.Scene.Project;
        if (f.SelectedEntity >= 0 && f.SelectedEntity < f.Scene.Entities.Count
            && f.Scene.Entities[f.SelectedEntity] is { Kind: EntityKind.Opening } en
            && doc.FindOpening(en.Id) is { Kind: OpeningKind.Door } door
            && doc.FindWall(door.WallId) is { } wall)
        {
            DrawDoorSwing(c, cam, project, wall, door, t);
        }
    }

    /// <summary>
    /// Dimension strings and handles for the selection: width in ink with a filled pill, height in
    /// pencil with a paper pill and a grip (it drags), white handles that fill with ink when active.
    /// </summary>
    private void DrawGizmo(SKCanvas c, ModelGizmo g, GizmoHandle active, Camera cam, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        SKPoint? P(Vec3 w) => cam.ToView(w) is { Z: > 0.05 } v ? project(v) : null;
        using var font = new SKFont(CanvasTheme.MonoMedium, ModelGizmo.PillFontSize);

        var pencil = t.OnSurfaceVariant;
        if (DrawDimensionLine(c, g.Width, P, t.Primary) is { } wmid)
        {
            DrawPill(c, font, g.Width.Label, wmid, t.Primary, t.OnPrimary, filled: true, grip: false, active: false, t);
        }
        if (DrawDimensionLine(c, g.Height, P, active == GizmoHandle.Height ? t.Primary : pencil) is { } hmid)
        {
            DrawPill(c, font, g.Height.Label, hmid, active == GizmoHandle.Height ? t.Primary : pencil, t.Surface, filled: false, grip: true, active: active == GizmoHandle.Height, t);
        }
        DrawHandle(c, P(g.StartHandle), active == GizmoHandle.WidthStart, t);
        DrawHandle(c, P(g.EndHandle), active == GizmoHandle.WidthEnd, t);
    }

    /// <summary>Draws extension lines, the dimension line and 45° ticks; returns the label's centre.</summary>
    private SKPoint? DrawDimensionLine(SKCanvas c, GizmoDimension d, Func<Vec3, SKPoint?> p, SKColor ink)
    {
        if (p(d.A) is not { } a || p(d.B) is not { } b)
        {
            return null;
        }
        _edge.PathEffect = null;
        _edge.StrokeWidth = 1;
        _edge.Color = CanvasTheme.WithAlpha(ink, 0.4);
        if (p(d.FromA) is { } fa)
        {
            c.DrawLine(fa, Beyond(fa, a, 4), _edge);
        }
        if (p(d.FromB) is { } fb)
        {
            c.DrawLine(fb, Beyond(fb, b, 4), _edge);
        }
        _edge.Color = ink;
        _edge.StrokeWidth = 1.2f;
        c.DrawLine(a, b, _edge);
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1)
        {
            return null;
        }
        var ux = dx / len;
        var uy = dy / len;
        var tx = (ux - uy) * 0.7071f * 5;
        var ty = (uy + ux) * 0.7071f * 5;
        _edge.StrokeWidth = 1.5f;
        c.DrawLine(a.X - tx, a.Y - ty, a.X + tx, a.Y + ty, _edge);
        c.DrawLine(b.X - tx, b.Y - ty, b.X + tx, b.Y + ty, _edge);
        return new SKPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    }

    /// <summary>Structure the section cuts, in solid poché like the plan's walls; a selected piece takes an ink tint.</summary>
    private void DrawCut(SKCanvas c, ModelFrame f, MeshFace face, CanvasTheme t)
    {
        var color = face.Entity >= 0 && face.Entity == f.SelectedEntity ? CanvasTheme.Mix(t.Poche, t.Primary, 0.4) : t.Poche;
        _fill.Color = color;
        c.DrawPath(_path, _fill);
        // The seam closes the hairline gaps between neighbouring caps.
        _seam.Color = color;
        c.DrawPath(_path, _seam);
    }

    /// <summary>How far beyond the cut's left end the level string stands, in metres.</summary>
    public const double SectionLevelGap = 0.55;

    /// <summary>
    /// The section's level string: a vertical dimension line beyond the cut's left end on screen, a 45°
    /// tick and an extension line at each level, and the level in metres above the floor.
    /// </summary>
    private void DrawSectionLevels(SKCanvas c, ModelFrame f, Camera cam, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        if (f.Section is not { } s || f.Levels is not { Count: > 1 } levels || SectionCut.Extent(f.Scene.Project, s) is not { } extent)
        {
            return;
        }
        SKPoint? P(Vec2 plan, double y) => cam.ToView(new Vec3(plan.X, y, plan.Y)) is { Z: > 0.05 } v ? project(v) : null;
        var a = SectionCut.At(s, extent.From);
        var b = SectionCut.At(s, extent.To);
        if (P(a, 0) is not { } pa || P(b, 0) is not { } pb)
        {
            return;
        }
        var (end, other) = pa.X <= pb.X ? (a, b) : (b, a);
        var outward = (end - other).Normalized();
        var line = end + outward * SectionLevelGap;
        if (P(line, levels[0].Height) is not { } bottom || P(line, levels[^1].Height) is not { } top)
        {
            return;
        }

        var ink = t.OnSurfaceVariant;
        _edge.PathEffect = null;
        _edge.Color = ink;
        _edge.StrokeWidth = 1.2f;
        c.DrawLine(bottom, top, _edge);
        using var font = new SKFont(CanvasTheme.Mono, 10.5f);
        var metrics = font.Metrics;
        var lastLabel = float.MaxValue;
        foreach (var level in levels)
        {
            if (P(end + outward * 0.08, level.Height) is not { } from || P(line, level.Height) is not { } at)
            {
                continue;
            }
            _edge.Color = CanvasTheme.WithAlpha(ink, 0.4);
            _edge.StrokeWidth = 1;
            c.DrawLine(from, Beyond(from, at, 4), _edge);
            _edge.Color = ink;
            _edge.StrokeWidth = 1.5f;
            c.DrawLine(at.X - 3.5f, at.Y + 3.5f, at.X + 3.5f, at.Y - 3.5f, _edge);
            // Levels closer on screen than a line of text keep their tick and lose their label.
            if (Math.Abs(lastLabel - at.Y) < 13)
            {
                continue;
            }
            lastLabel = at.Y;
            var value = level.Height < 0.005 ? "±0.00" : $"+{level.Height:0.00}";
            _fill.Shader = null;
            _fill.Color = ink;
            c.DrawText($"{value} {level.Name}", at.X - 9, at.Y - (metrics.Ascent + metrics.Descent) / 2, SKTextAlign.Right, font, _fill);
        }
    }

    private static SKPoint Beyond(SKPoint from, SKPoint to, float extra)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        return len < 1e-3f ? to : new SKPoint(to.X + dx / len * extra, to.Y + dy / len * extra);
    }

    private void DrawPill(SKCanvas c, SKFont font, string label, SKPoint centre, SKColor ink, SKColor paper, bool filled, bool grip, bool active, CanvasTheme t, SKColor? edge = null)
    {
        var w = ModelGizmo.PillWidth(label, grip);
        var h = ModelGizmo.PillHeight;
        var r = SKRect.Create(centre.X - w / 2, centre.Y - h / 2, w, h);
        _fill.Shader = null;
        _fill.Color = filled ? ink : paper;
        c.DrawRoundRect(r, h / 2, h / 2, _fill);
        if (!filled)
        {
            _edge.PathEffect = null;
            _edge.Color = active ? ink : edge ?? t.Outline;
            _edge.StrokeWidth = active ? 1.5f : 1;
            c.DrawRoundRect(r, h / 2, h / 2, _edge);
        }
        var text = filled ? paper : t.OnSurface;
        var x = r.Left + 8;
        if (grip)
        {
            // An up/down grip: two small chevrons, drawn so no glyph can fall back to a missing box.
            _edge.Color = active ? ink : t.OnSurfaceVariant;
            _edge.StrokeWidth = 1.3f;
            var gx = x + 3.5f;
            c.DrawLine(gx - 3, centre.Y - 2.5f, gx, centre.Y - 5.5f, _edge);
            c.DrawLine(gx, centre.Y - 5.5f, gx + 3, centre.Y - 2.5f, _edge);
            c.DrawLine(gx - 3, centre.Y + 2.5f, gx, centre.Y + 5.5f, _edge);
            c.DrawLine(gx, centre.Y + 5.5f, gx + 3, centre.Y + 2.5f, _edge);
            x += ModelGizmo.GripWidth;
        }
        _fill.Color = text;
        font.GetFontMetrics(out var m);
        c.DrawText(label, x, centre.Y - (m.Ascent + m.Descent) / 2, SKTextAlign.Left, font, _fill);
    }

    private void DrawHandle(SKCanvas c, SKPoint? at, bool active, CanvasTheme t)
    {
        if (at is not { } p)
        {
            return;
        }
        _fill.Shader = null;
        _fill.Color = active ? t.Primary : t.Surface;
        c.DrawCircle(p, ModelGizmo.HandleRadius, _fill);
        _edge.PathEffect = null;
        _edge.Color = t.Primary;
        _edge.StrokeWidth = 1.5f;
        c.DrawCircle(p, ModelGizmo.HandleRadius, _edge);
    }

    /// <summary>The door's swing on the floor, as the plan draws it: the open leaf and its arc, dashed.</summary>
    private void DrawDoorSwing(SKCanvas c, Camera cam, Func<Vec3, SKPoint> project, Wall wall, Opening o, CanvasTheme t)
    {
        var d = wall.Direction;
        var n = wall.Normal;
        var half = wall.Thickness / 2;
        var s0 = o.Offset - o.Width / 2;
        var s1 = o.Offset + o.Width / 2;
        var side = o.SwingToNormalSide ? 1 : -1;
        var leaf = s1 - s0 - 0.08;
        var hinge = wall.A + d * (o.HingeAtEnd ? s1 - 0.04 : s0 + 0.04) + n * (side * half);
        var closedDir = d * (o.HingeAtEnd ? -1 : 1);
        var openDir = n * side;
        const double y = 0.006;
        SKPoint? P(Vec2 v) => cam.ToView(new Vec3(v.X, y, v.Y)) is { Z: > 0.05 } view ? project(view) : null;

        using var path = new SKPathBuilder();
        if (P(hinge) is not { } h || P(hinge + openDir * leaf) is not { } open)
        {
            return;
        }
        path.MoveTo(h);
        path.LineTo(open);
        const int steps = 24;
        for (var i = 0; i <= steps; i++)
        {
            var a = Math.PI / 2 * i / steps;
            var dir = openDir * Math.Cos(a) + closedDir * Math.Sin(a);
            if (P(hinge + dir * leaf) is { } pt)
            {
                path.LineTo(pt);
            }
        }
        using var swing = path.Detach();
        _edge.Color = CanvasTheme.WithAlpha(t.Primary, 0.8);
        _edge.StrokeWidth = 1.2f;
        _edge.PathEffect = _dash;
        c.DrawPath(swing, _edge);
        _edge.PathEffect = null;
    }

    private void DrawFace(SKCanvas c, ModelFrame f, Projected p, Camera cam, Lighting light, CanvasTheme t)
    {
        var face = p.Face;
        Polygon(p.Points);
        if (face.Role == FaceRole.Cut)
        {
            DrawCut(c, f, face, t);
            return;
        }
        SKColor color;
        if (face.Role == FaceRole.WallTop)
        {
            color = t.IsDark ? CanvasTheme.Mix(t.OnSurface, t.Background, 0.45) : CanvasTheme.Mix(t.OnSurface, t.Background, 0.12);
        }
        else
        {
            var lin = light.Shade(face.Albedo, face.Normal, face.Center, cam.Eye) + face.Emission * 0.06;
            if (face.Role == FaceRole.Glow && face.Emission.MaxComponent > 0)
            {
                lin = Vec3.Lerp(lin, new Vec3(1, 0.92, 0.78), 0.65);
            }
            color = ToColor(lin);
        }

        var selected = face.Entity >= 0 && face.Entity == f.SelectedEntity;
        var hovered = face.Entity >= 0 && face.Entity == f.HoverEntity;
        var ghost = face.Entity >= 0 && face.Entity == f.GhostEntity;
        if (ghost)
        {
            color = CanvasTheme.Mix(color, f.GhostConflict ? t.Error : t.Primary, 0.45);
        }
        else if (selected)
        {
            color = CanvasTheme.Mix(color, t.Primary, 0.22);
        }

        if (face.Role == FaceRole.Glass)
        {
            _fill.Color = CanvasTheme.WithAlpha(CanvasTheme.Mix(t.Primary, t.Surface, 0.75), 0.22);
            c.DrawPath(_path, _fill);
            return;
        }
        _fill.Color = color;
        c.DrawPath(_path, _fill);
        _seam.Color = color;
        c.DrawPath(_path, _seam);

        if (face.Edges == 0 && !selected && !hovered && !ghost)
        {
            return;
        }
        var edgeColor = selected || ghost ? (f.GhostConflict && ghost ? t.Error : t.Primary)
            : hovered ? CanvasTheme.WithAlpha(t.Primary, 0.7)
            : CanvasTheme.WithAlpha(CanvasTheme.Mix(color, SKColors.Black, t.IsDark ? 0.45 : 0.32), 0.75);
        _edge.Color = edgeColor;
        _edge.StrokeWidth = selected || hovered || ghost ? 1.4f : 0.8f;
        StrokeEdges(c, p, face, selected || ghost);
    }

    private void DrawGroundContact(SKCanvas c, ModelFrame f, Camera cam, ModelMesh mesh, Func<Vec3, SKPoint> project, double ppm, CanvasTheme t)
    {
        if (f.Style != ModelStyle.Blueprint)
        {
            DrawContactShadows(c, cam, mesh, project, _shadedBlur, t.IsDark ? 0.35 : 0.16);
            return;
        }
        DrawWallBaseOcclusion(c, cam, f.Scene, project, t);
        // Two layers read as ambient occlusion: a wide soft spread and a tight dark core.
        var tight = (float)Math.Clamp(0.035 * ppm, 1, 6);
        var wide = (float)Math.Clamp(0.14 * ppm, 2, 26);
        if (_tightBlur is null || Math.Abs(_blurSigma.Tight - tight) > 0.25f || Math.Abs(_blurSigma.Wide - wide) > 0.5f)
        {
            _tightBlur?.Dispose();
            _wideBlur?.Dispose();
            _tightBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, tight);
            _wideBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, wide);
            _blurSigma = (tight, wide);
        }
        DrawContactShadows(c, cam, mesh, project, _wideBlur!, t.IsDark ? 0.24 : 0.10);
        DrawContactShadows(c, cam, mesh, project, _tightBlur, t.IsDark ? 0.30 : 0.15);
    }

    private void DrawContactShadows(SKCanvas c, Camera cam, ModelMesh mesh, Func<Vec3, SKPoint> project, SKMaskFilter blur, double alpha)
    {
        _shadow.MaskFilter = blur;
        _shadow.Shader = null;
        _shadow.Color = CanvasTheme.WithAlpha(SKColors.Black, alpha);
        foreach (var (fp, _) in mesh.Shadows)
        {
            var pts = fp.Select(v => new Vec3(v.X, 0.003, v.Y)).ToArray();
            if (ClipAndProject(cam, pts, project) is { } sp)
            {
                Polygon(sp);
                c.DrawPath(_path, _shadow);
            }
        }
        _shadow.MaskFilter = null;
    }

    /// <summary>
    /// Soft darkening on the floor along every wall base. Bands overlap in corners, so inside corners
    /// come out darker, as real ambient occlusion does. Cut-down walls cast a weaker, narrower band.
    /// </summary>
    private void DrawWallBaseOcclusion(SKCanvas c, Camera cam, RenderScene scene, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        var k = t.IsDark ? 0.36 : 0.24;
        foreach (var prim in scene.Prims)
        {
            if (prim is not PrismPrim { Surface.Kind: SurfaceKind.Wall } p || p.Y0 > 0.05)
            {
                continue;
            }
            var strength = Math.Clamp((p.Y1 - p.Y0) / 1.2, 0.35, 1);
            var reach = WallBaseReach * (0.5 + 0.5 * strength);
            var poly = p.Polygon;
            for (var i = 0; i < poly.Length; i++)
            {
                var a = poly[i];
                var b = poly[(i + 1) % poly.Length];
                var e = b - a;
                var len = e.Length;
                if (len < 0.02)
                {
                    continue;
                }
                var n = new Vec2(e.Y, -e.X) / len;
                const double y = 0.004;
                Vec3[] band = [new(a.X, y, a.Y), new(b.X, y, b.Y), new(b.X + n.X * reach, y, b.Y + n.Y * reach), new(a.X + n.X * reach, y, a.Y + n.Y * reach)];
                var va = cam.ToView(band[0]);
                var vb = cam.ToView(band[1]);
                var vr = cam.ToView(band[3]);
                if (va.Z < 0.05 || vb.Z < 0.05 || vr.Z < 0.05 || ClipAndProject(cam, band, project) is not { } pts)
                {
                    continue;
                }
                Polygon(pts);
                var alpha = k * strength;
                using var shader = AlignedGradient(project(va), project(vb), project(vr),
                    [CanvasTheme.WithAlpha(SKColors.Black, alpha), CanvasTheme.WithAlpha(SKColors.Black, alpha * 0.38), SKColors.Transparent],
                    [0, 0.3f, 1]);
                _shadow.Shader = shader;
                c.DrawPath(_path, _shadow);
            }
        }
        _shadow.Shader = null;
    }

    /// <summary>How far the floor darkening reaches out from a full-height wall, in metres.</summary>
    private const double WallBaseReach = 0.38;

    /// <summary>Height over which vertical faces darken toward the floor, in metres.</summary>
    private const double FaceOcclusionReach = 0.6;

    /// <summary>
    /// The ground as a dot lattice: a pitch from 0.25 to 4 m that keeps dots at least 16 px apart,
    /// fading out away from the model.
    /// </summary>
    private void DrawDotGrid(SKCanvas c, Camera cam, ModelMesh mesh, Func<Vec3, SKPoint> project, double ppm, float width, float height, CanvasTheme t)
    {
        double[] steps = [0.25, 0.5, 1, 2, 4];
        var step = steps.FirstOrDefault(s => s * ppm >= 16, 4);
        var (bmin, bmax) = mesh.Bounds;
        const double margin = 7;
        var x0 = Math.Floor((bmin.X - margin) / step) * step;
        var z0 = Math.Floor((bmin.Z - margin) / step) * step;
        var nx = (int)Math.Ceiling((bmax.X - bmin.X + 2 * margin) / step);
        var nz = (int)Math.Ceiling((bmax.Z - bmin.Z + 2 * margin) / step);
        if (nx * nz > 40000)
        {
            return;
        }
        _dotPoints.Clear();
        for (var ix = 0; ix <= nx; ix++)
        {
            for (var iz = 0; iz <= nz; iz++)
            {
                var v = cam.ToView(new Vec3(x0 + ix * step, 0, z0 + iz * step));
                if (v.Z < 0.2)
                {
                    continue;
                }
                var pt = project(v);
                if (pt.X > -4 && pt.Y > -4 && pt.X < width + 4 && pt.Y < height + 4)
                {
                    _dotPoints.Add(pt);
                }
            }
        }
        var centre = (bmin + bmax) / 2;
        var cv = cam.ToView(new Vec3(centre.X, 0, centre.Z));
        if (cv.Z < 0.2 || _dotPoints.Count == 0)
        {
            return;
        }
        var radius = (float)Math.Max(80, (new Vec2(bmax.X - bmin.X, bmax.Z - bmin.Z).Length / 2 + 4.5) * ppm);
        var dot = t.Outline;
        using var fade = SKShader.CreateRadialGradient(project(cv), radius,
            [CanvasTheme.WithAlpha(dot, t.IsDark ? 0.75 : 0.85), CanvasTheme.WithAlpha(dot, t.IsDark ? 0.5 : 0.6), CanvasTheme.WithAlpha(dot, 0)],
            [0, 0.6f, 1], SKShaderTileMode.Clamp);
        _dots.Shader = fade;
        _dots.StrokeWidth = (float)Math.Clamp(step * ppm * 0.07, 1.6, 2.6);
        c.DrawPoints(SKPointMode.Points, [.. _dotPoints], _dots);
        _dots.Shader = null;
    }

    /// <summary>
    /// A face in the blueprint look: soft matte shading, darkening toward the floor on vertical faces,
    /// white highlights on the edges of upward faces and only a faint same-hue line elsewhere.
    /// </summary>
    private void DrawBlueprintFace(SKCanvas c, ModelFrame f, Projected p, Camera cam, Lighting light, Lighting? clayLight, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        var face = p.Face;
        Polygon(p.Points);
        if (face.Role == FaceRole.Cut)
        {
            DrawCut(c, f, face, t);
            return;
        }
        if (face.Role == FaceRole.Glass)
        {
            _fill.Color = CanvasTheme.WithAlpha(CanvasTheme.Mix(t.Primary, t.Surface, 0.8), 0.2);
            c.DrawPath(_path, _fill);
            return;
        }

        SKColor color;
        if (face.Role == FaceRole.WallTop)
        {
            color = t.IsDark ? CanvasTheme.Mix(t.OnSurface, t.Background, 0.2) : CanvasTheme.Mix(t.Surface, SKColors.White, 0.5);
        }
        else
        {
            var finish = FinishAt(f, face.Center);
            Vec3 Clay(Lighting l)
            {
                var albedo = Vec3.Lerp(ClayAlbedo, face.Albedo, ClayTint);
                if (face.Role == FaceRole.Floor)
                {
                    // A shade below the paper, so rooms read against the ground.
                    albedo *= ClayFloor;
                }
                return l.Shade(albedo, face.Normal, face.Center, cam.Eye);
            }
            Vec3 Finished(Lighting l)
            {
                var lin = l.Shade(face.Albedo, face.Normal, face.Center, cam.Eye) + face.Emission * 0.06;
                return face.Role == FaceRole.Glow && face.Emission.MaxComponent > 0 ? Vec3.Lerp(lin, new Vec3(1, 0.92, 0.78), 0.65) : lin;
            }
            color = ToColor(finish <= 0 ? Clay(light)
                : finish >= 1 ? Finished(light)
                : Vec3.Lerp(Clay(clayLight ?? light), Finished(light), finish));
        }

        var selected = face.Entity >= 0 && face.Entity == f.SelectedEntity;
        var ghost = face.Entity >= 0 && face.Entity == f.GhostEntity;
        if (selected || ghost)
        {
            // Translucent ink wash, a touch deeper on the sides so the volume still reads; the overlay
            // adds the edges.
            var wash = ghost && f.GhostConflict ? CanvasTheme.Mix(t.Error, t.Surface, 0.72) : t.PrimaryContainer;
            var ink = ghost && f.GhostConflict ? t.Error : t.Primary;
            _fill.Color = CanvasTheme.WithAlpha(CanvasTheme.Mix(wash, ink, face.Normal.Y > 0.7 ? 0.04 : 0.14), 0.62);
            c.DrawPath(_path, _fill);
            return;
        }

        // Vertical faces near the floor darken toward it: the floor and the face occlude each other.
        var vertical = Math.Abs(face.Normal.Y) < 0.2 && face.Role is FaceRole.WallSide or FaceRole.Solid;
        SKShader? occlusion = null;
        if (vertical && MinY(face.Points) < FaceOcclusionReach)
        {
            // Isolines of height run along the face, so the gradient lines up across neighbouring cells.
            var along = new Vec3(face.Normal.Z, 0, -face.Normal.X) * 0.5;
            var v0 = cam.ToView(new Vec3(face.Center.X, 0, face.Center.Z));
            var v1 = cam.ToView(new Vec3(face.Center.X, 0, face.Center.Z) + along);
            var v2 = cam.ToView(new Vec3(face.Center.X, FaceOcclusionReach, face.Center.Z));
            if (v0.Z > 0.05 && v1.Z > 0.05 && v2.Z > 0.05)
            {
                var k = t.IsDark ? 0.34 : 0.26;
                occlusion = AlignedGradient(project(v0), project(v1), project(v2),
                    [CanvasTheme.Mix(color, SKColors.Black, k), CanvasTheme.Mix(color, SKColors.Black, k * 0.42), CanvasTheme.Mix(color, SKColors.Black, k * 0.12), color],
                    [0, 0.22f, 0.55f, 1]);
            }
        }
        _fill.Color = color;
        _fill.Shader = occlusion;
        _seam.Color = color;
        _seam.Shader = occlusion;
        c.DrawPath(_path, _fill);
        c.DrawPath(_path, _seam);
        _fill.Shader = null;
        _seam.Shader = null;
        occlusion?.Dispose();

        if (f.HighlightMaterial >= 0 && face.Material == f.HighlightMaterial)
        {
            // A sample hovered on the board: every surface that wears it takes an ink wash and outline.
            _fill.Color = CanvasTheme.WithAlpha(t.PrimaryContainer, t.IsDark ? 0.45 : 0.55);
            c.DrawPath(_path, _fill);
            _edge.Color = t.Primary;
            _edge.StrokeWidth = 1.2f;
            _edge.PathEffect = null;
            StrokeEdges(c, p, face, all: false);
            return;
        }

        var upward = face.Normal.Y > 0.7;
        if (face.Role is FaceRole.Floor or FaceRole.Rug || face.Edges == 0)
        {
            return;
        }
        SKColor edgeColor;
        if (upward)
        {
            edgeColor = CanvasTheme.WithAlpha(SKColors.White, t.IsDark ? 0.55 : 0.85);
            _edge.StrokeWidth = 1.1f;
        }
        else
        {
            edgeColor = CanvasTheme.WithAlpha(CanvasTheme.Mix(color, SKColors.Black, 0.3), 0.14);
            _edge.StrokeWidth = 0.8f;
        }
        _edge.Color = edgeColor;
        StrokeEdges(c, p, face, all: false);
    }

    private void StrokeEdges(SKCanvas c, Projected p, MeshFace face, bool all)
    {
        var n = p.Points.Length;
        // Clipping can change the vertex count; then outline everything.
        var edges = n == face.Points.Length ? face.Edges : (byte)0xFF;
        for (var i = 0; i < n; i++)
        {
            if ((edges & (1 << i)) != 0 || (all && face.Edges != 0))
            {
                c.DrawLine(p.Points[i], p.Points[(i + 1) % n], _edge);
            }
        }
    }

    /// <summary>
    /// A linear gradient whose isolines run from <paramref name="origin"/> toward <paramref name="along"/>,
    /// reaching its last colour on the parallel line through <paramref name="toward"/>. In a (near)
    /// parallel projection that matches a gradient across a face in world space.
    /// </summary>
    private static SKShader AlignedGradient(SKPoint origin, SKPoint along, SKPoint toward, SKColor[] colors, float[] positions)
    {
        var d = along - origin;
        var len = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
        if (len < 1e-3f)
        {
            return SKShader.CreateLinearGradient(origin, toward, colors, positions, SKShaderTileMode.Clamp);
        }
        var g = new SKPoint(-d.Y / len, d.X / len);
        var reach = (toward.X - origin.X) * g.X + (toward.Y - origin.Y) * g.Y;
        var end = new SKPoint(origin.X + g.X * reach, origin.Y + g.Y * reach);
        return SKShader.CreateLinearGradient(origin, end, colors, positions, SKShaderTileMode.Clamp);
    }

    private static double MinY(Vec3[] points)
    {
        var min = double.MaxValue;
        foreach (var v in points)
        {
            min = Math.Min(min, v.Y);
        }
        return min;
    }

    /// <summary>The neutral of the Furnish clay model (linear), and how much of each material's colour stays.</summary>
    private static readonly Vec3 ClayAlbedo = new(0.7, 0.7, 0.68);
    private const double ClayTint = 0.2;
    private const double ClayFloor = 0.82;

    /// <summary>The render frame guide's size relative to the largest rectangle of its aspect that fits.</summary>
    public const double FrameGuideScale = 0.92;

    private void DrawFrameGuides(SKCanvas c, float width, float height, double aspect, CanvasTheme t)
    {
        var (fw, fh) = width / height > aspect ? (height * aspect, (double)height) : (width, width / aspect);
        fw *= FrameGuideScale;
        fh *= FrameGuideScale;
        var r = SKRect.Create((float)((width - fw) / 2), (float)((height - fh) / 2), (float)fw, (float)fh);
        _fill.Color = CanvasTheme.WithAlpha(t.Background, 0.55);
        c.Save();
        c.ClipRect(r, SKClipOperation.Difference);
        c.DrawRect(0, 0, width, height, _fill);
        c.Restore();
        _edge.Color = CanvasTheme.WithAlpha(t.OnSurface, 0.5);
        _edge.StrokeWidth = 1;
        c.DrawRect(r, _edge);
        _edge.Color = CanvasTheme.WithAlpha(t.OnSurface, 0.16);
        for (var i = 1; i <= 2; i++)
        {
            c.DrawLine(r.Left + r.Width * i / 3, r.Top, r.Left + r.Width * i / 3, r.Bottom, _edge);
            c.DrawLine(r.Left, r.Top + r.Height * i / 3, r.Right, r.Top + r.Height * i / 3, _edge);
        }
    }

    /// <summary>
    /// Sunlight through the exterior windows, doors and passages: each opening's clear area cast
    /// along the sun onto the floor of the room behind it, with frames and mullions left out. Light
    /// needs shade to read on a pale floor, so while the sun is up every room floor takes a gentle
    /// cool shade with the patches cut softly out of it, then the patches add warm light on top.
    /// Drawn over floors and rugs and under walls and furniture, so furniture stands in the light.
    /// </summary>
    private void DrawSunlight(SKCanvas c, ModelFrame f, Camera cam, Func<Vec3, SKPoint> project, double ppm, CanvasTheme t)
    {
        var scene = f.Scene;
        var sky = scene.Sky;
        var sun = sky.SunDirection;
        if (f.Sunlight <= 0 || !sky.SunUp || sun.Y < 0.03 || scene.Rooms.Count == 0)
        {
            return;
        }
        // Fades in over the first hour of daylight and out over the last.
        var strength = f.Sunlight * SmoothStep(0.03, 0.22, sun.Y);
        var sigma = (float)Math.Clamp(0.018 * ppm, 0.8, 4);
        if (_sunBlur is null || Math.Abs(sigma - _sunSigma) > 0.05f)
        {
            _sunBlur?.Dispose();
            _sunBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma);
            _sunSigma = sigma;
        }

        // Patches per room.
        var patches = new List<SKPath>?[scene.Rooms.Count];
        foreach (var os in PlanModel.For(scene.Project).Openings)
        {
            if (!os.IsExterior)
            {
                continue;
            }
            var w = os.Wall;
            var o = os.Opening;
            // Light comes in on the side away from the sun; skip a sun that only grazes the wall.
            var facing = w.Normal.X * sun.X + w.Normal.Y * sun.Z;
            if (Math.Abs(facing) < 0.03)
            {
                continue;
            }
            var inward = facing > 0 ? -w.Normal : w.Normal;
            var probe = os.Center + inward * (w.Thickness / 2 + 0.15);
            var roomIndex = scene.RoomIndexAt(probe.X, probe.Y);
            if (roomIndex < 0)
            {
                continue;
            }
            var length = os.Start.DistanceTo(os.End);
            var top = Math.Min(w.Height, o.Sill + o.Height);
            var window = o.Kind == OpeningKind.Window;
            var frame = window ? 0.05 : 0.04;
            var y0 = window ? o.Sill + frame : 0.0;
            var y1 = top - frame;
            if (y1 <= y0 || length <= 2 * frame)
            {
                continue;
            }
            // A wide window has a mullion down the middle, and so does its patch of light.
            var panes = window && length > 1.2
                ? new[] { (frame, length / 2 - 0.02), (length / 2 + 0.02, length - frame) }
                : new[] { (frame, length - frame) };
            var dir = w.Direction;
            var face = os.Start + inward * (w.Thickness / 2);
            foreach (var (a0, a1) in panes)
            {
                Vec3 Cast(double along, double y)
                {
                    var q = face + dir * along;
                    return new Vec3(q.X, y, q.Y) - sun * (y / sun.Y) + new Vec3(0, 0.003, 0);
                }
                Vec3[] quad = [Cast(a0, y0), Cast(a1, y0), Cast(a1, y1), Cast(a0, y1)];
                if (ClipAndProject(cam, quad, project) is { } pts)
                {
                    (patches[roomIndex] ??= []).Add(PathOf(pts));
                }
            }
        }

        var tint = Vec3.Lerp(sky.SunIrradiance / Math.Max(1e-6, sky.SunIrradiance.MaxComponent), new Vec3(1, 0.86, 0.62), 0.35);
        _sun.Color = Rgba(tint, (t.IsDark ? 0.5 : 0.62) * strength);
        _sun.BlendMode = SKBlendMode.Screen;
        _sun.MaskFilter = _sunBlur;
        var shadeAmount = (t.IsDark ? 0.16 : 0.12) * strength;
        var shade = Rgba(new Vec3(1 - shadeAmount, 1 - shadeAmount * 0.9, 1 - shadeAmount * 0.6), 1);
        using var layer = new SKPaint { BlendMode = SKBlendMode.Multiply };
        using var cut = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.DstOut, MaskFilter = _sunBlur, Color = SKColors.Black };
        using var flat = new SKPaint { IsAntialias = true, Color = shade };

        for (var r = 0; r < scene.Rooms.Count; r++)
        {
            var polygon = scene.Rooms[r].Polygon;
            var floor = new Vec3[polygon.Length];
            for (var i = 0; i < floor.Length; i++)
            {
                floor[i] = new Vec3(polygon[i].X, 0.003, polygon[i].Y);
            }
            if (ClipAndProject(cam, floor, project) is not { } clip)
            {
                continue;
            }
            using var room = PathOf(clip);
            c.Save();
            c.ClipPath(room, antialias: true);
            // The shade, with this room's patches erased from it, multiplied over the floor.
            c.SaveLayer(room.Bounds, layer);
            c.DrawPath(room, flat);
            foreach (var patch in patches[r] ?? [])
            {
                c.DrawPath(patch, cut);
            }
            c.Restore();
            foreach (var patch in patches[r] ?? [])
            {
                c.DrawPath(patch, _sun);
                patch.Dispose();
            }
            c.Restore();
        }
    }

    // ── Clay ↔ light sweep ─────────────────────────────────────────────────

    /// <summary>How long each face takes to turn, as a share of the sweep's travel.</summary>
    private const double SweepWidth = 0.35;

    private Vec3 _sweepAxis;
    private double _sweepMin;
    private double _sweepRange = 1;

    /// <summary>
    /// Lays the sweep's axis along the sun's bearing: the finishes arrive from the side the light comes
    /// from, and leave toward it when the model goes back to clay.
    /// </summary>
    private void SetSweep(ModelFrame f, Camera cam, ModelMesh mesh)
    {
        var sun = f.Scene.Sky.SunDirection;
        var axis = new Vec3(sun.X, 0, sun.Z);
        _sweepAxis = axis.Length > 1e-3 ? axis.Normalized() : (cam.Right * -1) with { Y = 0 };
        var (min, max) = mesh.Bounds;
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var x in new[] { min.X, max.X })
        foreach (var z in new[] { min.Z, max.Z })
        {
            var d = Vec3.Dot(new Vec3(x, 0, z), _sweepAxis);
            (lo, hi) = (Math.Min(lo, d), Math.Max(hi, d));
        }
        _sweepMin = lo;
        _sweepRange = Math.Max(1e-3, hi - lo);
    }

    /// <summary>A face's share of the finishes: 0 clay, 1 finished. The sunward side turns first.</summary>
    private double FinishAt(ModelFrame f, Vec3 p)
    {
        if (f.Finish <= 0 || f.Finish >= 1 || f.FinishUniform)
        {
            return f.Finish;
        }
        var fromSun = 1 - (Vec3.Dot(p, _sweepAxis) - _sweepMin) / _sweepRange;
        return SmoothStep(0, 1, (f.Finish * (1 + SweepWidth) - fromSun) / SweepWidth);
    }

    // ── Sun path ───────────────────────────────────────────────────────────

    /// <summary>The compass on the ground: a dashed ring around the plan, ticks at the four points and an N.</summary>
    private void DrawSunPathGround(SKCanvas c, SunPath? s, Camera cam, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        if (s is null || s.Opacity <= 0)
        {
            return;
        }
        using var fade = FadeLayer(c, s.Opacity);
        SKPoint? P(Vec3 w) => cam.ToView(w) is { Z: > 0.05 } v ? project(v) : null;
        using (var b = new SKPathBuilder())
        {
            var started = false;
            for (var i = 0; i <= 96; i++)
            {
                if (P(s.Compass(i * 360.0 / 96)) is not { } q)
                {
                    started = false;
                    continue;
                }
                if (started) b.LineTo(q); else b.MoveTo(q);
                started = true;
            }
            using var ring = b.Detach();
            _edge.Color = t.Outline;
            _edge.StrokeWidth = 1;
            _edge.PathEffect = _dash;
            c.DrawPath(ring, _edge);
            _edge.PathEffect = null;
        }
        for (var k = 0; k < 4; k++)
        {
            if (P(s.Compass(k * 90, 0.94)) is { } a && P(s.Compass(k * 90, 1.06)) is { } z)
            {
                _edge.Color = k == 0 ? t.OnSurfaceVariant : t.Outline;
                _edge.StrokeWidth = k == 0 ? 1.4f : 1;
                c.DrawLine(a, z, _edge);
            }
        }
        if (P(s.Compass(0, 1.15)) is { } n)
        {
            using var font = new SKFont(CanvasTheme.MonoMedium, SunPath.LabelFontSize);
            font.GetFontMetrics(out var m);
            _fill.Shader = null;
            _fill.Color = t.OnSurfaceVariant;
            c.DrawText("N", n.X, n.Y - (m.Ascent + m.Descent) / 2, SKTextAlign.Center, font, _fill);
        }
    }

    /// <summary>
    /// The day's arc on its dome, hour ticks and labels, the brass sun and its time pill. Twilight
    /// either side of the day is dashed; a sun below the horizon is drawn hollow. While the sun is
    /// hovered or dragged a plumb line drops to the ground, so its bearing reads on the compass.
    /// </summary>
    private void DrawSunPathSky(SKCanvas c, SunPath s, Camera cam, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        if (s.Opacity <= 0)
        {
            return;
        }
        using var fade = FadeLayer(c, s.Opacity);
        SKPoint? P(Vec3 w) => cam.ToView(w) is { Z: > 0.05 } v ? project(v) : null;
        var brass = t.Tertiary;
        var centre = P(s.Centre) ?? default;

        void Arc(double from, double to, bool dashed)
        {
            using var b = new SKPathBuilder();
            var started = false;
            var steps = (int)Math.Ceiling((to - from) * 6);
            for (var i = 0; i <= steps; i++)
            {
                if (P(s.At(from + (to - from) * i / steps)) is not { } q)
                {
                    started = false;
                    continue;
                }
                if (started) b.LineTo(q); else b.MoveTo(q);
                started = true;
            }
            using var path = b.Detach();
            // A paper halo under the line keeps it legible where it crosses the model, as on a map.
            _edge.PathEffect = null;
            _edge.Color = CanvasTheme.WithAlpha(t.Background, dashed ? 0.35 : 0.6);
            _edge.StrokeWidth = 4;
            c.DrawPath(path, _edge);
            _edge.Color = CanvasTheme.WithAlpha(brass, dashed ? 0.5 : 0.85);
            _edge.StrokeWidth = 1.2f;
            _edge.PathEffect = dashed ? _dash : null;
            c.DrawPath(path, _edge);
            _edge.PathEffect = null;
        }
        Arc(SunPath.FirstHour, SunPath.Sunrise, dashed: true);
        Arc(SunPath.Sunrise, SunPath.Sunset, dashed: false);
        Arc(SunPath.Sunset, SunPath.LastHour, dashed: true);

        // The time pill outranks the hour labels: a label it would cover is left out.
        var sunAt = P(s.Sun);
        SKRect? pill = null;
        if (sunAt is { } at)
        {
            var (cx, cy) = SunPath.PillCentre(at.X, at.Y);
            var w = ModelGizmo.PillWidth(s.Label, grip: false);
            pill = SKRect.Create(cx - w / 2 - 3, cy - ModelGizmo.PillHeight / 2 - 3, w + 6, ModelGizmo.PillHeight + 6);
        }

        // Hour ticks point away from the dome's centre; every third hour is labelled.
        using (var font = new SKFont(CanvasTheme.Mono, SunPath.LabelFontSize))
        {
            font.GetFontMetrics(out var m);
            for (var h = (int)SunPath.Sunrise; h <= (int)SunPath.Sunset; h++)
            {
                if (P(s.At(h)) is not { } q || P(s.At(h - 0.1)) is not { } q0 || P(s.At(h + 0.1)) is not { } q1)
                {
                    continue;
                }
                var tx = q1.X - q0.X;
                var ty = q1.Y - q0.Y;
                var len = MathF.Sqrt(tx * tx + ty * ty);
                if (len < 1e-3f)
                {
                    continue;
                }
                var nx = -ty / len;
                var ny = tx / len;
                if (nx * (q.X - centre.X) + ny * (q.Y - centre.Y) < 0)
                {
                    (nx, ny) = (-nx, -ny);
                }
                _edge.Color = CanvasTheme.WithAlpha(brass, 0.8);
                _edge.StrokeWidth = 1.2f;
                c.DrawLine(q.X, q.Y, q.X + nx * 4, q.Y + ny * 4, _edge);
                if (h % 3 == 0)
                {
                    var label = h.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var lx = q.X + nx * 13;
                    var ly = q.Y + ny * 13 - (m.Ascent + m.Descent) / 2;
                    var half = font.MeasureText(label) / 2;
                    if (pill is { } r && r.IntersectsWith(new SKRect(lx - half, ly + m.Ascent, lx + half, ly + m.Descent)))
                    {
                        continue;
                    }
                    _edge.Color = CanvasTheme.WithAlpha(t.Background, 0.85);
                    _edge.StrokeWidth = 3;
                    c.DrawText(label, lx, ly, SKTextAlign.Center, font, _edge);
                    _fill.Shader = null;
                    _fill.Color = t.OnSurfaceVariant;
                    c.DrawText(label, lx, ly, SKTextAlign.Center, font, _fill);
                }
            }
        }

        if (sunAt is not { } sun)
        {
            return;
        }
        var engaged = s.Hover || s.Active;
        if (engaged && P(s.Foot) is { } foot)
        {
            _edge.Color = CanvasTheme.WithAlpha(brass, 0.7);
            _edge.StrokeWidth = 1;
            _edge.PathEffect = _dash;
            c.DrawLine(sun, foot, _edge);
            _edge.PathEffect = null;
            _fill.Shader = null;
            _fill.Color = brass;
            c.DrawCircle(foot, 2, _fill);
        }

        var radius = engaged ? SunPath.SunHoverRadius : SunPath.SunRadius;
        _fill.Shader = null;
        _fill.Color = s.IsDown ? t.Surface : brass;
        c.DrawCircle(sun, radius, _fill);
        _edge.PathEffect = null;
        if (s.IsDown)
        {
            _edge.Color = brass;
            _edge.StrokeWidth = 1.5f;
            c.DrawCircle(sun, radius - 0.75f, _edge);
        }
        _edge.Color = t.Surface;
        _edge.StrokeWidth = 1.5f;
        c.DrawCircle(sun, radius + 0.75f, _edge);

        var (px, py) = SunPath.PillCentre(sun.X, sun.Y);
        using var pillFont = new SKFont(CanvasTheme.MonoMedium, ModelGizmo.PillFontSize);
        DrawPill(c, pillFont, s.Label, new SKPoint(px, py), brass, t.Surface, filled: s.Active, grip: false, active: false, t, edge: brass);
    }

    /// <summary>A layer at <paramref name="opacity"/> until disposed; nothing when fully opaque.</summary>
    private static SKAutoCanvasRestore? FadeLayer(SKCanvas c, double opacity)
    {
        if (opacity >= 1)
        {
            return null;
        }
        var restore = new SKAutoCanvasRestore(c, false);
        using var paint = new SKPaint { Color = SKColors.Black.WithAlpha((byte)(255 * Math.Clamp(opacity, 0, 1))) };
        c.SaveLayer(paint);
        return restore;
    }

    private static SKColor Rgba(Vec3 rgb, double alpha) => new(
        (byte)(255 * Math.Clamp(rgb.X, 0, 1)), (byte)(255 * Math.Clamp(rgb.Y, 0, 1)), (byte)(255 * Math.Clamp(rgb.Z, 0, 1)),
        (byte)(255 * Math.Clamp(alpha, 0, 1)));

    private static SKPath PathOf(SKPoint[] pts)
    {
        using var b = new SKPathBuilder();
        b.MoveTo(pts[0]);
        for (var i = 1; i < pts.Length; i++)
        {
            b.LineTo(pts[i]);
        }
        b.Close();
        return b.Detach();
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        var u = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return u * u * (3 - 2 * u);
    }

    private void Polygon(SKPoint[] pts)
    {
        _path.Rewind();
        _path.MoveTo(pts[0]);
        for (var i = 1; i < pts.Length; i++)
        {
            _path.LineTo(pts[i]);
        }
        _path.Close();
    }

    /// <summary>Clips a world polygon against the near plane and projects it; null when fully behind.</summary>
    private static SKPoint[]? ClipAndProject(Camera cam, IReadOnlyList<Vec3> world, Func<Vec3, SKPoint> project)
    {
        const double near = 0.05;
        Span<Vec3> view = stackalloc Vec3[world.Count];
        var behind = 0;
        for (var i = 0; i < world.Count; i++)
        {
            view[i] = cam.ToView(world[i]);
            if (view[i].Z < near)
            {
                behind++;
            }
        }
        if (behind == world.Count)
        {
            return null;
        }
        if (behind == 0)
        {
            var result = new SKPoint[world.Count];
            for (var i = 0; i < world.Count; i++)
            {
                result[i] = project(view[i]);
            }
            return result;
        }
        var clipped = new List<SKPoint>(world.Count + 2);
        for (var i = 0; i < world.Count; i++)
        {
            var a = view[i];
            var b = view[(i + 1) % world.Count];
            var aIn = a.Z >= near;
            var bIn = b.Z >= near;
            if (aIn)
            {
                clipped.Add(project(a));
            }
            if (aIn != bIn)
            {
                var s = (near - a.Z) / (b.Z - a.Z);
                clipped.Add(project(Vec3.Lerp(a, b, s)));
            }
        }
        return clipped.Count >= 3 ? clipped.ToArray() : null;
    }

    private static SKColor ToColor(Vec3 linear)
    {
        // Gentle shoulder so bright lamps don't clip harshly.
        static byte B(double v) => (byte)Math.Clamp(Vec3.LinearToSrgb(v / (1 + v * 0.15) * 1.15) * 255 + 0.5, 0, 255);
        return new SKColor(B(linear.X), B(linear.Y), B(linear.Z));
    }

    public void Dispose()
    {
        _fill.Dispose();
        _seam.Dispose();
        _edge.Dispose();
        _shadow.Dispose();
        _dots.Dispose();
        _dash.Dispose();
        _path.Dispose();
        _shadedBlur.Dispose();
        _sun.Dispose();
        _sunBlur?.Dispose();
        _tightBlur?.Dispose();
        _wideBlur?.Dispose();
    }

    /// <summary>Preview lighting: hemisphere ambient, the scheme's sun as a key light, and lamps as soft point lights.</summary>
    private sealed class Lighting
    {
        private Vec3 _keyDir;
        private Vec3 _keyColor;
        private Vec3 _skyColor;
        private Vec3 _groundColor;
        private double _exposure;
        private (Vec3 Pos, Vec3 Color)[] _lamps = [];

        /// <summary>
        /// A neutral studio light for the clay model: soft sky, and a key from the viewer's upper left so
        /// faces read the same way whichever way the camera turns, day or night.
        /// </summary>
        public static Lighting Studio(Camera cam) => new()
        {
            _keyDir = (cam.Right * -0.55 + Vec3.UnitY * 0.9 - cam.Forward * 0.25).Normalized(),
            _keyColor = Vec3.One * 0.42,
            _skyColor = new Vec3(1, 1, 1.02) * 0.62,
            _groundColor = Vec3.One * 0.36,
            _exposure = 1.3,
        };

        /// <summary>The scheme's light. Lifted keeps the sun and lamps but raises the ambient floor, for the blueprint look.</summary>
        public static Lighting From(RenderScene scene, bool lifted = false)
        {
            var a = scene.Project.ActiveScheme.Atmosphere;
            var sky = scene.Sky;
            var l = new Lighting { _exposure = Math.Pow(2, a.ExposureBias * 0.5) };
            var daylight = Math.Clamp(sky.SunDirection.Y * 4, 0, 1);
            if (sky.SunUp)
            {
                l._keyDir = sky.SunDirection;
                var sun = sky.SunIrradiance / Math.Max(1e-6, sky.SunIrradiance.MaxComponent);
                l._keyColor = sun * (a.Sky == SkyKind.Clear ? 0.62 : 0.2);
            }
            else
            {
                l._keyDir = new Vec3(-0.4, 0.8, 0.45).Normalized();
                l._keyColor = new Vec3(0.12, 0.13, 0.17);
            }
            var ambient = lifted ? 0.42 + 0.3 * daylight : 0.22 + 0.36 * daylight;
            if (lifted)
            {
                l._keyColor *= 0.8;
            }
            l._skyColor = new Vec3(0.95, 0.98, 1.05) * ambient;
            l._groundColor = new Vec3(1.0, 0.97, 0.92) * (ambient * 0.62);
            l._lamps = scene.Lights.Select(x => (x.Center, x.Radiance * (x.Radius * x.Radius) * 2.4)).ToArray();
            return l;
        }

        public Vec3 Shade(Vec3 albedo, Vec3 n, Vec3 p, Vec3 eye)
        {
            var hemi = Vec3.Lerp(_groundColor, _skyColor, n.Y * 0.5 + 0.5);
            var key = _keyColor * Math.Max(0, Vec3.Dot(n, _keyDir));
            var lamps = Vec3.Zero;
            foreach (var (pos, color) in _lamps)
            {
                var d = pos - p;
                var dist2 = d.LengthSquared;
                var cos = Math.Max(0, Vec3.Dot(n, d / Math.Sqrt(dist2)));
                lamps += color * ((0.25 + 0.75 * cos) / (dist2 + 0.35));
            }
            return albedo * (hemi + key + lamps) * _exposure;
        }
    }
}
