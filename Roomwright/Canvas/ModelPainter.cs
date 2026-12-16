using Roomwright.Core.Editing;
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
public sealed partial class ModelPainter : IDisposable
{
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _seam = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.7f };
    private readonly SKPaint _edge = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f };
    private readonly SKPaint _shadow = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _dots = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = 2.2f };
    private readonly SKPathBuilder _builder = new();
    private SKPath _path = new();

    /// <summary>Faces drawn in the last frame, for the frame log.</summary>
    public int LastFaceCount { get; private set; }

    /// <summary>Surface marks (seams, joints, screws) drawn in the last frame, for the frame log.</summary>
    public int LastMarkCount { get; private set; }
    private readonly List<Projected> _list = [];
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
        /// <summary>How far in front of the wall tile it was pulled to the face stands; 0 when not pulled.</summary>
        public double Offset;
        public int Layer;
        public int Index;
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
        // Clay faces take paper tones; finished faces take their material under the scheme's light.
        var light = Lighting.From(f.Scene, lifted: blueprint);
        SetSweep(f, cam, mesh);
        // Pixels per metre at the camera target: sets dot pitch and blur sizes so they scale with zoom.
        var ppm = height / (2 * f.Pose.Distance * cam.TanHalf);
        BeginAnatomy(f, cam, ppm);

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
        for (var index = 0; index < mesh.Faces.Count; index++)
        {
            var face = mesh.Faces[index];
            var toEye = cam.Eye - face.Center;
            if (face.Role != FaceRole.Glass && Vec3.Dot(face.Normal, toEye) <= 0)
            {
                continue;
            }
            var pts = ClipAndProject(cam, face.Points, Project);
            if (pts is null || Tiny(pts))
            {
                continue;
            }
            var depth = toEye.Length;
            if (face.Behind is { } walls)
            {
                // A frame set back in its opening draws just before the wall tiles in front of it that face the eye.
                foreach (var w in walls)
                {
                    var toWall = cam.Eye - w.Center;
                    if (Vec3.Dot(w.Normal, toWall) > 0)
                    {
                        depth = Math.Max(depth, toWall.Length + 1e-3);
                    }
                }
            }
            var offset = 0.0;
            if (face.Hosts is { } hosts)
            {
                // Trim on a wall draws just after the wall tiles behind it that face the eye; a piece lying on the
                // wall draws there whole, even a face of it whose own middle is nearer.
                var nearest = face.Layered ? double.MaxValue : depth;
                foreach (var h in hosts)
                {
                    var toHost = cam.Eye - h.Center;
                    if (Vec3.Dot(h.Normal, toHost) > 0 && toHost.Length - 1e-3 < nearest)
                    {
                        nearest = toHost.Length - 1e-3;
                        offset = Vec3.Dot(face.Center - h.Points[0], h.Normal);
                    }
                }
                if (nearest < double.MaxValue)
                {
                    depth = nearest;
                }
            }
            _list.Add(new Projected
            {
                Face = face,
                Points = pts,
                Depth = depth,
                Offset = offset,
                Layer = face.Role switch { FaceRole.Floor => 0, FaceRole.Rug => 1, _ => BelowFloor(face) ? -1 : 2 },
                Index = index,
            });
        }
        // Faces pulled to the same wall tile tie. Seen from in front of that tile, the one standing further off
        // the wall is nearer: a picture's mount, then its print, then the frame around the print. Build order
        // settles what is left, where an unstable sort would reorder it whenever another face is added.
        _list.Sort((a, b) => a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer)
            : a.Depth != b.Depth ? b.Depth.CompareTo(a.Depth)
            : a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset)
            : a.Index.CompareTo(b.Index));
        LastFaceCount = _list.Count;

        var shadowsDrawn = false;
        // Faces down a stairwell show only through the well's opening in the floor.
        using var wells = WellOpenings(mesh, cam, Project);
        var inWell = false;
        foreach (var p in _list)
        {
            if (p.Layer == -1 && !inWell)
            {
                c.Save();
                c.ClipPath(wells, antialias: true);
                inWell = true;
            }
            else if (p.Layer != -1 && inWell)
            {
                c.Restore();
                inWell = false;
            }
            if (p.Layer == 2 && !shadowsDrawn)
            {
                DrawSunPathGround(c, f.SunPath, cam, Project, t);
                DrawSunlight(c, f, cam, Project, ppm, t);
                DrawGroundContact(c, f, cam, mesh, Project, ppm, t);
                shadowsDrawn = true;
            }
            DrawAnatomyFace(c, f, p, cam, light, Project, t);
        }
        if (inWell)
        {
            c.Restore();
        }
        LastMarkCount = _marks;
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
            var value = level.Height < 0.005 ? "±" + Units.Dimension(0) : "+" + Units.Dimension(level.Height);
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

    /// <summary>The door's footprint on the floor, as the plan draws it: open leaves or panels, swing arcs and tracks, dashed.</summary>
    private void DrawDoorSwing(SKCanvas c, Camera cam, Func<Vec3, SKPoint> project, Wall wall, Opening o, CanvasTheme t)
    {
        const double y = 0.006;
        SKPoint? P(Vec2 v) => cam.ToView(new Vec3(v.X, y, v.Y)) is { Z: > 0.05 } view ? project(view) : null;

        var door = DoorGeometry.Of(wall, o);
        using var path = new SKPathBuilder();
        foreach (var (pts, closed) in door.Leaves.Select(q => (q, true)).Concat(door.Lines.Select(l => (l, false))))
        {
            var first = true;
            foreach (var v in pts)
            {
                if (P(v) is not { } pt)
                {
                    continue;
                }
                if (first) path.MoveTo(pt); else path.LineTo(pt);
                first = false;
            }
            if (closed && !first)
            {
                path.Close();
            }
        }
        using var swing = path.Detach();
        _edge.Color = CanvasTheme.WithAlpha(t.Primary, 0.8);
        _edge.StrokeWidth = 1.2f;
        _edge.PathEffect = _dash;
        c.DrawPath(swing, _edge);
        _edge.PathEffect = null;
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
    /// <summary>True when a projected face is smaller than half a pixel across: it is skipped with its marks.</summary>
    private static bool Tiny(SKPoint[] pts)
    {
        float x0 = pts[0].X, x1 = x0, y0 = pts[0].Y, y1 = y0;
        for (var i = 1; i < pts.Length; i++)
        {
            x0 = MathF.Min(x0, pts[i].X);
            x1 = MathF.Max(x1, pts[i].X);
            y0 = MathF.Min(y0, pts[i].Y);
            y1 = MathF.Max(y1, pts[i].Y);
        }
        return x1 - x0 < 0.5f && y1 - y0 < 0.5f;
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

    /// <summary>Sets <see cref="_path"/> to the closed polygon; the previous path is released.</summary>
    /// <summary>The floors' stairwell openings on screen, joined into one path.</summary>
    private SKPath WellOpenings(ModelMesh mesh, Camera cam, Func<Vec3, SKPoint> project)
    {
        var wells = new SKPath();
        foreach (var face in mesh.Faces)
        {
            if (face.Holes is not { } holes)
            {
                continue;
            }
            foreach (var hole in holes)
            {
                if (ClipAndProject(cam, hole, project) is not { } pts)
                {
                    continue;
                }
                _builder.AddPoly(pts, close: true);
                using var opening = _builder.Detach();
                if (wells.Op(opening, SKPathOp.Union) is { } joined)
                {
                    wells.Dispose();
                    wells = joined;
                }
            }
        }
        return wells;
    }

    /// <summary>
    /// A face wholly under the floor, down a stairwell. It draws before the floors, whose holes then
    /// show it only through the well.
    /// </summary>
    private static bool BelowFloor(MeshFace face)
    {
        foreach (var q in face.Points)
        {
            if (q.Y > 1e-3)
            {
                return false;
            }
        }
        return true;
    }

    private void Polygon(SKPoint[] pts)
    {
        _builder.AddPoly(pts, close: true);
        _path.Dispose();
        _path = _builder.Detach();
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
        _builder.Dispose();
        _shadedBlur.Dispose();
        _sun.Dispose();
        _sunBlur?.Dispose();
        _tightBlur?.Dispose();
        _wideBlur?.Dispose();
        _ink.Dispose();
        _rivet.Dispose();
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

        public Vec3 Shade(Vec3 albedo, Vec3 n, Vec3 p)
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
