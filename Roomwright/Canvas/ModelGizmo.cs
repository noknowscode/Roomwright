using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Rendering;
using Roomwright.Core.Scene;
using Roomwright.Presentation;
using SkiaSharp;

namespace Roomwright.Canvas;

public enum GizmoHandle { None, WidthStart, WidthEnd, Height }

/// <summary>A dimension string in world space: the measured line, where its extension lines start on the object, and its label.</summary>
public readonly record struct GizmoDimension(Vec3 A, Vec3 B, Vec3 FromA, Vec3 FromB, string Label);

/// <summary>
/// The blueprint view's measurements for the selected item or opening: its width along the side
/// facing the camera, its height at the jamb or corner on the right, and two handles on the base
/// corners. Built in world space from the document on screen, so the painter draws exactly what the
/// view hit-tests, and a resize in progress updates the figures live.
/// </summary>
public sealed record ModelGizmo(Entity Target, GizmoDimension Width, GizmoDimension Height, Vec3 StartHandle, Vec3 EndHandle, double BaseY)
{
    public const float HandleRadius = 5.5f;
    public const float HandleHitRadius = 12;
    public const float PillHeight = 20;
    public const float PillFontSize = 11;
    /// <summary>Room for the up/down grip drawn in the height pill.</summary>
    public const float GripWidth = 12;

    /// <summary>Width of a pill holding <paramref name="label"/>, shared by the painter and hit-testing.</summary>
    public static float PillWidth(string label, bool grip)
    {
        using var font = new SKFont(CanvasTheme.MonoMedium, PillFontSize);
        return font.MeasureText(label) + 16 + (grip ? GripWidth : 0);
    }

    public static string Label(double metres) => Units.Length(metres);

    /// <summary>
    /// The gizmo for <paramref name="selection"/>, or null when it is not an item or opening.
    /// <paramref name="screenX"/> projects a world point to a screen x, to pick the right-hand side.
    /// </summary>
    public static ModelGizmo? For(Project doc, Selection? selection, Camera cam, double pixelsPerMetre, Func<Vec3, double> screenX)
    {
        // Dimension lines sit about 22 px off the object, whatever the zoom.
        var off = Math.Clamp(22 / Math.Max(1e-3, pixelsPerMetre), 0.12, 0.6);
        var eye = new Vec2(cam.Eye.X, cam.Eye.Z);
        return selection switch
        {
            { Kind: EntityKind.Item } s when doc.FindItem(s.Id) is { } item && Furniture.Find(item.CatalogId) is not null => ForItem(item, eye, off, screenX),
            { Kind: EntityKind.Opening } s when doc.FindOpening(s.Id) is { } o && doc.FindWall(o.WallId) is { } wall => ForOpening(o, wall, eye, off, screenX),
            _ => null,
        };
    }

    private static Vec3 At(Vec2 p, double y) => new(p.X, y, p.Y);

    private static ModelGizmo ForItem(Item item, Vec2 eye, double off, Func<Vec3, double> screenX)
    {
        var hw = item.Width / 2;
        var hd = item.Depth / 2;
        // Measure along the long side that faces the camera.
        var sy = Vec2.Dot(item.Front, eye - item.Position) >= 0 ? 1 : -1;
        var n = item.Front * sy;
        var y0 = item.Elevation + 0.004;
        var y1 = item.Elevation + item.Height;
        var e0 = item.LocalToPlan(new Vec2(-hw, sy * hd));
        var e1 = item.LocalToPlan(new Vec2(hw, sy * hd));
        var width = new GizmoDimension(At(e0 + n * off, y0), At(e1 + n * off, y0), At(e0, y0), At(e1, y0), Label(item.Width));
        var x = new Vec2(1, 0).Rotate(item.RotationRadians);
        var height = HeightAt(e0, e1, x, y0, y1, off, item.Height, screenX, Vec2.Zero);
        return new ModelGizmo(new Entity(EntityKind.Item, item.Id), width, height, At(e0, y0), At(e1, y0), item.Elevation);
    }

    private static ModelGizmo ForOpening(Opening o, Wall wall, Vec2 eye, double off, Func<Vec3, double> screenX)
    {
        var d = wall.Direction;
        var n = wall.Normal;
        var mid = wall.PointAt(o.Offset);
        var side = Vec2.Dot(n, eye - mid) >= 0 ? 1 : -1;
        var face = n * (side * wall.Thickness / 2);
        var y0 = o.Sill + 0.004;
        var y1 = o.Sill + o.Height;
        var e0 = wall.PointAt(o.Offset - o.Width / 2) + face;
        var e1 = wall.PointAt(o.Offset + o.Width / 2) + face;
        var width = new GizmoDimension(At(e0 + n * (side * off), y0), At(e1 + n * (side * off), y0), At(e0, y0), At(e1, y0), Label(o.Width));
        // The height line stands just proud of the wall face, beside the right-hand jamb.
        var height = HeightAt(e0, e1, d, y0, y1, off * 0.8, o.Height, screenX, n * (side * 0.01));
        return new ModelGizmo(new Entity(EntityKind.Opening, o.Id), width, height, At(e0, y0), At(e1, y0), o.Sill);
    }

    private static GizmoDimension HeightAt(Vec2 e0, Vec2 e1, Vec2 x, double y0, double y1, double off, double value, Func<Vec3, double> screenX, Vec2 proud)
    {
        var endIsRight = screenX(At(e1, y0)) >= screenX(At(e0, y0));
        var corner = endIsRight ? e1 : e0;
        var p = corner + x * (endIsRight ? off : -off) + proud;
        return new GizmoDimension(At(p, y0), At(p, y1), At(corner, y0), At(corner, y1), Label(value));
    }

    // ── Edits ────────────────────────────────────────────────────────────

    /// <summary>
    /// The document with the target's width dragged to <paramref name="floor"/> (a point on the plane at
    /// <see cref="BaseY"/>): the far side stays put, the size rounds to <paramref name="step"/>. With
    /// <paramref name="snap"/>, a piece's end butts against a neighbour or a wall end, else rounds to its module.
    /// </summary>
    public static Project? DragWidth(Project doc, Entity target, GizmoHandle handle, Vec2 floor, double step, SnapSettings? snap)
    {
        var end = handle == GizmoHandle.WidthEnd;
        if (target.Kind == EntityKind.Item && doc.FindItem(target.Id) is { } item)
        {
            var hw = item.Width / 2;
            var fixedX = end ? -hw : hw;
            var local = item.PlanToLocal(floor);
            var raw = Math.Abs(local.X - fixedX);
            var snapped = snap is null
                ? Snapper.RoundTo(raw, step)
                : Snapper.SnapWidth(item, end, raw, PlanModel.For(doc), doc.Items.Where(i => i.Id != item.Id).ToList(), snap, Snapper.ModuleFor(item.CatalogId, Units.Display), 0.15).Width;
            var width = Math.Clamp(snapped, 0.1, 8);
            var centre = item.LocalToPlan(new Vec2(fixedX + (end ? width : -width) / 2, 0));
            return doc.ReplaceItem(item with { Width = width, Position = centre });
        }
        if (target.Kind == EntityKind.Opening && doc.FindOpening(target.Id) is { } o && doc.FindWall(o.WallId) is { } wall)
        {
            var fixedAlong = end ? o.Offset - o.Width / 2 : o.Offset + o.Width / 2;
            var along = Math.Clamp(Vec2.Dot(floor - wall.A, wall.Direction), 0.05, wall.Length - 0.05);
            var width = Math.Clamp(Snapper.RoundTo(Math.Abs(along - fixedAlong), step), 0.4, 4);
            // Keep the opening inside the wall.
            width = Math.Min(width, end ? wall.Length - 0.05 - fixedAlong : fixedAlong - 0.05);
            var offset = fixedAlong + (end ? width : -width) / 2;
            return doc.ReplaceOpening(o with { Width = width, Offset = offset });
        }
        return null;
    }

    /// <summary>The document with the target's height set to <paramref name="height"/>, rounded and clamped as the inspector does.</summary>
    public static Project? SetHeight(Project doc, Entity target, double height, double step)
    {
        height = Snapper.RoundTo(height, step);
        if (target.Kind == EntityKind.Item && doc.FindItem(target.Id) is { } item)
        {
            return doc.ReplaceItem(item with { Height = Math.Clamp(height, 0.005, 4) });
        }
        if (target.Kind == EntityKind.Opening && doc.FindOpening(target.Id) is { } o && doc.FindWall(o.WallId) is { } wall)
        {
            return doc.ReplaceOpening(o with { Height = Math.Clamp(height, 0.3, Math.Min(3, wall.Height - o.Sill)) });
        }
        return null;
    }

    /// <summary>Whether the target differs between two documents (so a gesture that changed nothing adds no undo step).</summary>
    public static bool Changed(Project before, Project after, Entity target) => target.Kind switch
    {
        EntityKind.Item => before.FindItem(target.Id) != after.FindItem(target.Id),
        EntityKind.Opening => before.FindOpening(target.Id) != after.FindOpening(target.Id),
        _ => false,
    };

    public static double HeightOf(Project doc, Entity target) => target.Kind switch
    {
        EntityKind.Item => doc.FindItem(target.Id)?.Height ?? 0,
        EntityKind.Opening => doc.FindOpening(target.Id)?.Height ?? 0,
        _ => 0,
    };

    public static string UndoLabel(Project doc, Entity target, GizmoHandle handle) => target.Kind switch
    {
        EntityKind.Item when doc.FindItem(target.Id) is { } item => $"Resize {Furniture.Get(item.CatalogId).Name}",
        _ => handle == GizmoHandle.Height ? "Set opening height" : "Set opening width",
    };
}
