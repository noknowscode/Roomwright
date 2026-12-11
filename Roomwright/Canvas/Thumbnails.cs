using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>Library and swatch images, generated from the same procedural materials and parts the renderer uses.</summary>
public static class Thumbnails
{
    private static readonly Dictionary<string, ImageSource> MaterialCache = [];

    /// <summary>A square patch of a material's procedural texture, lit with a soft top-left falloff.</summary>
    public static ImageSource Material(string materialId, int size = 56)
    {
        var key = $"{materialId}:{size}";
        if (MaterialCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var m = Materials.Get(materialId);
        var pixels = new byte[size * size * 4];
        // Patch size in metres: large enough to show a plank or tile pattern.
        var span = m.Group is MaterialGroup.Flooring or MaterialGroup.Stone ? 1.2 : m.Group == MaterialGroup.Walls ? 1.0 : 0.6;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var u = (x + 0.5) / size * span;
                var v = (y + 0.5) / size * span;
                var c = Textures.Albedo(m, u, v);
                // Gentle light falloff and a sheen for coated or metallic finishes.
                var nx = (x + 0.5) / size - 0.3;
                var ny = (y + 0.5) / size - 0.25;
                var shade = 1.08 - 0.22 * Math.Sqrt(nx * nx + ny * ny);
                var sheen = (m.Coat + m.Metallic) * 0.25 * Math.Exp(-((nx * nx) + (ny * ny)) * 18);
                c = c * shade + new Vec3(sheen, sheen, sheen);
                var i = (y * size + x) * 4;
                pixels[i] = ToByte(c.Z);
                pixels[i + 1] = ToByte(c.Y);
                pixels[i + 2] = ToByte(c.X);
                pixels[i + 3] = 255;
            }
        }
        var bitmap = FromBgra(pixels, size, size);
        MaterialCache[key] = bitmap;
        return bitmap;
    }

    private static readonly Dictionary<string, ImageSource> FurnitureCache = [];
    private static ModelPainter? _painter;

    /// <summary>
    /// A three-quarter view of one catalogue item on a transparent ground, drawn by the 3D preview
    /// painter from the same parts the renderer uses. Rendered at <paramref name="scale"/>× for crisp tiles.
    /// </summary>
    public static ImageSource Furniture(string catalogId, CanvasTheme theme, int size = 88, int scale = 2)
    {
        var key = $"{catalogId}:{size}:{theme.IsDark}";
        if (FurnitureCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var def = Core.Catalog.Furniture.Get(catalogId);
        var item = new Item("thumb", def.Id, Vec2.Zero, 0, def.Width, def.Depth, def.Height, 0);
        var project = new Project { Items = [item] };
        var scene = SceneBuilder.Build(project, new SceneOptions(new HashSet<string>(), Ceilings: false));

        var radius = 0.5 * Math.Sqrt(def.Width * def.Width + def.Depth * def.Depth + def.Height * def.Height);
        const double Fov = 30;
        var distance = radius / Math.Sin(Fov * Math.PI / 360) * 1.02;
        var pose = new CameraPose(new Vec3(0, def.Height * 0.46, 0), distance, 0.62, 0.42, Fov);

        var px = size * scale;
        using var surface = SKSurface.Create(new SKImageInfo(px, px, SKColorType.Bgra8888, SKAlphaType.Premul));
        _painter ??= new ModelPainter();
        _painter.Paint(surface.Canvas, new ModelFrame(scene, pose, true, theme, Transparent: true), px, px);
        surface.Canvas.Flush();
        using var image = surface.Snapshot();
        using var pixmap = image.PeekPixels();
        var pixels = pixmap.GetPixelSpan().ToArray();
        var bitmap = FromBgra(pixels, px, px);
        FurnitureCache[key] = bitmap;
        return bitmap;
    }

    /// <summary>
    /// A test fit at card size: rooms on the surface, walls in poché, the pieces that moved in the primary
    /// colour and the rest in a quiet tint, so the cards compare at a glance. Drawn at <paramref name="scale"/>×.
    /// </summary>
    public static ImageSource Layout(Project project, IReadOnlyCollection<string> moved, CanvasTheme theme, int width, int height, int scale = 2)
    {
        var plan = Core.Plan.PlanModel.For(project);
        var walls = Core.Analysis.Study.For(project).Walls;
        var points = plan.Rooms.SelectMany(r => r.Polygon).Concat(walls.SelectMany(w => w.Shape)).ToList();
        var (pw, ph) = (width * scale, height * scale);
        using var surface = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        if (points.Count > 0)
        {
            var (minX, minY) = (points.Min(v => v.X), points.Min(v => v.Y));
            var (maxX, maxY) = (points.Max(v => v.X), points.Max(v => v.Y));
            var pad = 6.0 * scale;
            var k = Math.Min((pw - 2 * pad) / Math.Max(maxX - minX, 0.1), (ph - 2 * pad) / Math.Max(maxY - minY, 0.1));
            var ox = (pw - (maxX - minX) * k) / 2 - minX * k;
            var oy = (ph - (maxY - minY) * k) / 2 - minY * k;
            SKPath Path(IEnumerable<Vec2> poly)
            {
                using var path = new SKPathBuilder();
                var first = true;
                foreach (var v in poly)
                {
                    var pt = new SKPoint((float)(v.X * k + ox), (float)(v.Y * k + oy));
                    if (first)
                    {
                        path.MoveTo(pt);
                        first = false;
                    }
                    else
                    {
                        path.LineTo(pt);
                    }
                }
                path.Close();
                return path.Detach();
            }

            using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            fill.Color = theme.Surface;
            foreach (var room in plan.Rooms)
            {
                using var path = Path(room.Polygon);
                c.DrawPath(path, fill);
            }
            foreach (var item in project.Items)
            {
                if (Core.Catalog.Furniture.Find(item.CatalogId) is not { Placement: Placement.Floor } def)
                {
                    continue;
                }
                var isMoved = moved.Contains(item.Id);
                using var path = Path(item.Footprint());
                if (def.Id == "rug")
                {
                    fill.Color = (isMoved ? theme.Primary : theme.OnSurfaceVariant).WithAlpha(28);
                }
                else
                {
                    fill.Color = isMoved ? theme.Primary.WithAlpha(210) : theme.OnSurfaceVariant.WithAlpha(70);
                }
                c.DrawPath(path, fill);
            }
            fill.Color = theme.OnSurface;
            foreach (var w in walls)
            {
                using var path = Path(w.Shape);
                c.DrawPath(path, fill);
            }
        }
        c.Flush();
        using var image = surface.Snapshot();
        using var pixmap = image.PeekPixels();
        return FromBgra(pixmap.GetPixelSpan().ToArray(), pw, ph);
    }

    public static WriteableBitmap FromBgra(byte[] pixels, int width, int height)
    {
        var bitmap = new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(pixels, 0, pixels.Length);
        }
        bitmap.Invalidate();
        return bitmap;
    }

    private static byte ToByte(double linear) => (byte)Math.Clamp(Vec3.LinearToSrgb(Math.Clamp(linear, 0, 1)) * 255 + 0.5, 0, 255);
}
