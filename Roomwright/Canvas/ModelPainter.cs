using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Rendering;
using Roomwright.Core.Scene;
using SkiaSharp;

namespace Roomwright.Canvas;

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
    bool Transparent = false);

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
    private readonly SKPath _path = new();
    private readonly List<Projected> _list = [];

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
        var mesh = ModelMesh.For(f.Scene);
        var light = Lighting.From(f.Scene);

        SKPoint Project(Vec3 view) =>
            cam.ViewToNdc(view) is var (x, y) ? new SKPoint((float)((x + 1) * 0.5 * width), (float)((1 - y) * 0.5 * height)) : default;

        // Ground plane.
        if (!f.Transparent)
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
        foreach (var face in mesh.Faces)
        {
            var toEye = cam.Eye - face.Center;
            if (face.Role != FaceRole.Glass && Vec3.Dot(face.Normal, toEye) <= 0)
            {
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

        var shadowsDrawn = false;
        foreach (var p in _list)
        {
            if (p.Layer == 2 && !shadowsDrawn)
            {
                DrawContactShadows(c, cam, mesh, Project, t);
                shadowsDrawn = true;
            }
            DrawFace(c, f, p, cam, light, t);
        }
        if (!shadowsDrawn)
        {
            DrawContactShadows(c, cam, mesh, Project, t);
        }

        if (f.FrameAspect is { } aspect)
        {
            DrawFrameGuides(c, width, height, aspect, t);
        }
    }

    private void DrawFace(SKCanvas c, ModelFrame f, Projected p, Camera cam, Lighting light, CanvasTheme t)
    {
        var face = p.Face;
        Polygon(p.Points);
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
        var n = p.Points.Length;
        // Clipping can change the vertex count; then outline everything.
        var edges = n == face.Points.Length ? face.Edges : (byte)0xFF;
        for (var i = 0; i < n; i++)
        {
            if ((edges & (1 << i)) != 0 || ((selected || ghost) && face.Edges != 0))
            {
                c.DrawLine(p.Points[i], p.Points[(i + 1) % n], _edge);
            }
        }
    }

    private void DrawContactShadows(SKCanvas c, Camera cam, ModelMesh mesh, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6);
        _shadow.MaskFilter = blur;
        _shadow.Color = CanvasTheme.WithAlpha(SKColors.Black, t.IsDark ? 0.35 : 0.16);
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
        _path.Dispose();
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

        public static Lighting From(RenderScene scene)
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
            var ambient = 0.22 + 0.36 * daylight;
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
