using Roomwright.Core.Geometry;
using Roomwright.Core.Rendering;
using Roomwright.Core.Scene;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>
/// The anatomy look: every face is a paper-coloured solid shaded by how it faces a light on the plan
/// (sides graded from the darkest shade to the lightest, tops lightest of all), then drawn in ink. An
/// edge whose neighbour on the same solid turns away is a silhouette in strong ink; one whose
/// neighbour also faces the camera is a crease in faint ink; a smooth edge (cylinder and sphere
/// facets) draws only as a silhouette. Marks (seams, joints, screws) are drawn right after their
/// face, so whatever hides the face hides them too. The selection is the one lit accent.
/// </summary>
public sealed partial class ModelPainter
{
    private readonly SKPaint _ink = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPaint _rivet = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    // Set once per frame in BeginAnatomy.
    private Vec3 _clayLight;
    private Vec3 _finishLight;
    private double _markFade;
    private float _dotRadius;
    private int _marks;

    /// <summary>Finished faces keep their colour: their sides take these ratios of it, from facing away to facing the light.</summary>
    private const double FinishShadeLo = 0.76, FinishShadeHi = 0.94;

    private void BeginAnatomy(ModelFrame f, Camera cam, double ppm)
    {
        // Clay is lit from the viewer's upper left, as the kit's figures are, so it reads the same from every side.
        _clayLight = ((cam.Right * -0.55 - cam.Forward * 0.25) with { Y = 0 }).Normalized();
        // Finished faces take the sun's azimuth: the tones follow the time of day.
        var sun = f.Scene.Sky.SunDirection with { Y = 0 };
        _finishLight = sun.Length > 1e-3 ? sun.Normalized() : _clayLight;
        // Marks fade out between 40 and 20 pixels per metre, so a far view doesn't go grey with seams.
        _markFade = SmoothStep(20, 40, ppm);
        _dotRadius = (float)Math.Clamp(0.0035 * ppm, 0.55, 1.6);
        _marks = 0;
    }

    /// <summary>How much a face turns toward a light on the plan: 0 facing away, 1 facing it.</summary>
    private static double Lit(Vec3 normal, Vec3 light) => (normal.X * light.X + normal.Z * light.Z + 1) / 2;

    /// <summary>The clay tone of a face: paper, graded by facing, from the theme so both themes work.</summary>
    private SKColor ClayTone(MeshFace face, CanvasTheme t)
    {
        var paper = t.Background;
        if (face.Role is FaceRole.Floor or FaceRole.Rug)
        {
            // A shade toward the ink, so rooms read against the ground.
            return CanvasTheme.Mix(paper, t.OnSurface, t.IsDark ? 0.05 : 0.045);
        }
        if (face.Normal.Y > 0.7)
        {
            return t.IsDark ? CanvasTheme.Mix(paper, SKColors.White, 0.09) : CanvasTheme.Mix(paper, SKColors.White, 0.6);
        }
        if (face.Normal.Y < -0.7)
        {
            return CanvasTheme.Mix(paper, SKColors.Black, t.IsDark ? 0.3 : 0.16);
        }
        var lit = Lit(face.Normal, _clayLight);
        if (t.IsDark)
        {
            var v = -0.22 + 0.3 * lit;
            return v < 0 ? CanvasTheme.Mix(paper, SKColors.Black, -v) : CanvasTheme.Mix(paper, SKColors.White, v);
        }
        return CanvasTheme.Mix(paper, SKColors.Black, 0.135 - 0.105 * lit);
    }

    /// <summary>The finished tone of a face: its material under the scheme's light, graded by facing the sun.</summary>
    private SKColor FinishTone(MeshFace face, Camera cam, Lighting light)
    {
        // The light level where the face is (sky, sun height, nearby lamps), as an upward face would see it.
        var level = light.Shade(Vec3.One, Vec3.UnitY, face.Center);
        var ratio = face.Normal.Y > 0.7 ? 1.0
            : face.Normal.Y < -0.7 ? 0.7
            : FinishShadeLo + (FinishShadeHi - FinishShadeLo) * Lit(face.Normal, _finishLight);
        var lin = face.Albedo * level * ratio + face.Emission * 0.06;
        if (face.Role == FaceRole.Glow && face.Emission.MaxComponent > 0)
        {
            lin = Vec3.Lerp(lin, new Vec3(1, 0.92, 0.78), 0.65);
        }
        return ToColor(lin);
    }

    private void DrawAnatomyFace(SKCanvas c, ModelFrame f, Projected p, Camera cam, Lighting light, Func<Vec3, SKPoint> project, CanvasTheme t)
    {
        var face = p.Face;
        Polygon(p.Points);
        if (face.Holes is { } holes)
        {
            CutHoles(cam, holes, project);
        }
        if (face.Role == FaceRole.Cut)
        {
            DrawCut(c, f, face, t);
            return;
        }
        var selected = face.Entity >= 0 && face.Entity == f.SelectedEntity;
        var hovered = !selected && face.Entity >= 0 && face.Entity == f.HoverEntity;
        var ghost = face.Entity >= 0 && face.Entity == f.GhostEntity;
        var conflict = ghost && f.GhostConflict;
        var ink = t.OnSurface;

        if (face.Role == FaceRole.Glass)
        {
            _fill.Color = CanvasTheme.WithAlpha(CanvasTheme.Mix(t.Primary, t.Surface, 0.8), 0.2);
            c.DrawPath(_path, _fill);
            return;
        }

        // Clay, finished, or a face partway through the Furnish ↔ Refine sweep.
        var finish = f.Style == ModelStyle.Blueprint ? FinishAt(f, face.Center) : 1;
        SKColor color;
        if (face.Role == FaceRole.WallTop)
        {
            color = ClayTone(face, t);
        }
        else if (finish <= 0)
        {
            color = ClayTone(face, t);
        }
        else if (finish >= 1)
        {
            color = FinishTone(face, cam, light);
        }
        else
        {
            color = CanvasTheme.Mix(ClayTone(face, t), FinishTone(face, cam, light), finish);
        }

        if (ghost)
        {
            // A piece being placed isn't real yet: a wash of ink, outlined, dashed on a conflict.
            var wash = conflict ? CanvasTheme.Mix(t.Error, t.Surface, 0.72) : t.PrimaryContainer;
            var accent = conflict ? t.Error : t.Primary;
            _fill.Color = CanvasTheme.WithAlpha(CanvasTheme.Mix(wash, accent, face.Normal.Y > 0.7 ? 0.04 : 0.14), 0.62);
            c.DrawPath(_path, _fill);
            _ink.PathEffect = conflict ? _dash : null;
            DrawInk(c, p, face, cam, accent, 1.4f, CanvasTheme.WithAlpha(accent, 0.35), 0.7f);
            _ink.PathEffect = null;
            return;
        }
        if (selected)
        {
            // The one lit accent: lifted toward the light, outlined in the drawing's accent ink.
            color = t.IsDark ? CanvasTheme.Mix(color, t.OnSurface, 0.22) : CanvasTheme.Mix(color, SKColors.White, 0.45);
        }

        _fill.Color = color;
        _seam.Color = color;
        c.DrawPath(_path, _fill);
        c.DrawPath(_path, _seam);

        // Finished faces carry colour, so their ink steps back a little, and turns to whichever of
        // the drawing's two inks reads on that colour: dark on linen, light on a black leather.
        var weight = finish >= 1 ? 0.8 : finish <= 0 ? 1.0 : 1.0 - 0.2 * finish;
        if (finish > 0 && !selected)
        {
            ink = CanvasTheme.Mix(ink, ContrastInk(color, t), finish);
        }

        if (face.Marks is { } marks && _markFade > 0.01)
        {
            DrawMarks(c, marks, cam, project, ink, weight * _markFade, selected);
        }

        if (f.HighlightMaterial >= 0 && face.Material == f.HighlightMaterial)
        {
            // A sample hovered on the board: every surface that wears it takes an ink wash and outline.
            _fill.Color = CanvasTheme.WithAlpha(t.PrimaryContainer, t.IsDark ? 0.45 : 0.55);
            c.DrawPath(_path, _fill);
            DrawInk(c, p, face, cam, t.Primary, 1.2f, CanvasTheme.WithAlpha(t.Primary, 0.4), 0.7f);
            return;
        }
        if (face.Role is FaceRole.Floor)
        {
            // The skirting and wall bases outline the floors.
            return;
        }
        if (selected)
        {
            DrawInk(c, p, face, cam, t.Primary, 1.4f, CanvasTheme.WithAlpha(t.Primary, 0.4), 0.7f);
            return;
        }
        if (hovered)
        {
            DrawInk(c, p, face, cam, CanvasTheme.WithAlpha(t.Primary, 0.75), 1.2f, CanvasTheme.WithAlpha(ink, 0.28 * weight), 0.6f);
            return;
        }
        DrawInk(c, p, face, cam, CanvasTheme.WithAlpha(ink, 0.85 * weight), 0.9f, CanvasTheme.WithAlpha(ink, 0.28 * weight), 0.6f);
    }

    /// <summary>Takes a floor's stairwells out of the current path.</summary>
    private void CutHoles(Camera cam, Vec3[][] holes, Func<Vec3, SKPoint> project)
    {
        foreach (var hole in holes)
        {
            if (ClipAndProject(cam, hole, project) is not { } pts)
            {
                continue;
            }
            _builder.AddPoly(pts, close: true);
            using var cut = _builder.Detach();
            if (_path.Op(cut, SKPathOp.Difference) is { } rest)
            {
                _path.Dispose();
                _path = rest;
            }
        }
    }

    /// <summary>The paper or graphite ink, whichever stands out on <paramref name="fill"/>, blended across mid tones.</summary>
    private static SKColor ContrastInk(SKColor fill, CanvasTheme t)
    {
        var (dark, light) = t.IsDark ? (t.Surface, t.OnSurface) : (t.OnSurface, t.Surface);
        var lum = (0.2126 * fill.Red + 0.7152 * fill.Green + 0.0722 * fill.Blue) / 255;
        var x = Math.Clamp((lum - 0.32) / (0.58 - 0.32), 0, 1);
        return CanvasTheme.Mix(light, dark, x * x * (3 - 2 * x));
    }

    /// <summary>
    /// Strokes a face's real edges: silhouettes in <paramref name="outline"/>, creases in <paramref name="crease"/>.
    /// A crease between two sides is drawn once, by the side on its left, and a crease along a top by the top.
    /// </summary>
    private void DrawInk(SKCanvas c, Projected p, MeshFace face, Camera cam, SKColor outline, float outlineWidth, SKColor crease, float creaseWidth)
    {
        var n = p.Points.Length;
        var exact = n == face.Points.Length;
        // Clipping (near plane, section) can change the vertex count: then every edge is an outline.
        var all = !exact || face.Edges == 0xFF;
        var neighbors = exact ? face.Neighbors : null;
        var side = exact && n == 4 && Math.Abs(face.Normal.Y) < 0.2;
        for (var i = 0; i < n; i++)
        {
            if (!all && (face.Edges & (1 << i)) == 0)
            {
                continue;
            }
            var isCrease = false;
            if (neighbors is not null && i < neighbors.Length && neighbors[i].Normal.LengthSquared > 0)
            {
                var a = face.Points[i];
                var b = face.Points[(i + 1) % face.Points.Length];
                var front = Vec3.Dot(neighbors[i].Normal, cam.Eye - (a + b) * 0.5) > 0;
                if (neighbors[i].Smooth)
                {
                    if (front)
                    {
                        continue;
                    }
                }
                else if (front)
                {
                    if (side && i is 2 or 3)
                    {
                        continue;
                    }
                    isCrease = true;
                }
            }
            _ink.Color = isCrease ? crease : outline;
            _ink.StrokeWidth = isCrease ? creaseWidth : outlineWidth;
            c.DrawLine(p.Points[i], p.Points[(i + 1) % n], _ink);
        }
    }

    private void DrawMarks(SKCanvas c, SurfaceMark[] marks, Camera cam, Func<Vec3, SKPoint> project, SKColor ink, double weight, bool selected)
    {
        const double near = 0.05;
        _ink.StrokeWidth = 0.6f;
        _ink.PathEffect = null;
        var line = CanvasTheme.WithAlpha(ink, (selected ? 0.3 : 0.45) * weight);
        var faint = CanvasTheme.WithAlpha(ink, (selected ? 0.16 : 0.22) * weight);
        _rivet.Color = CanvasTheme.WithAlpha(ink, 0.6 * weight);
        foreach (var m in marks)
        {
            var va = cam.ToView(m.A);
            if (va.Z < near)
            {
                continue;
            }
            if (m.Kind == MarkKind.Dot)
            {
                var at = project(va);
                c.DrawCircle(at, _dotRadius, _rivet);
                _marks++;
                continue;
            }
            var vb = cam.ToView(m.B);
            if (vb.Z < near)
            {
                continue;
            }
            _ink.Color = m.Kind == MarkKind.Faint ? faint : line;
            c.DrawLine(project(va), project(vb), _ink);
            _marks++;
        }
    }
}
