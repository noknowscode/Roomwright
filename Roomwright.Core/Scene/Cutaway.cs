using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Scene;

/// <summary>
/// Chooses the dollhouse cutaway for a camera: from outside and above, walls that turn their back to the
/// camera are cut down, and wall-mounted items that rise above a cut are hidden. An outside wall drops to a
/// low curb; a wall between two rooms, which always turns one side away, stops at the plan's cut height,
/// so every room keeps its outline and the furniture behind it stays in view. From inside a room nothing
/// is cut and ceilings stay, so light bounces the way it would in the real room. The 3D preview and the
/// renderer share this, so a render frames exactly what the preview shows.
/// </summary>
public static class Cutaway
{
    /// <summary>Where an outside wall facing away from the camera stops.</summary>
    public const double CurbHeight = 0.25;

    /// <summary>Where a wall between rooms stops when it hides one of them: the height a plan is cut at.</summary>
    public const double PartitionHeight = 1.2;

    /// <summary>The scene options for a pose, or null when the full scene (with ceilings) applies.</summary>
    public static SceneOptions? For(Project doc, CameraPose pose)
    {
        var plan = PlanModel.For(doc);
        var eye = pose.Eye;
        var inside = plan.RoomAt(eye.ToPlan()) is { } room && eye.Y < room.Info.CeilingHeight;
        if (inside || pose.Pitch <= 0.1)
        {
            return null;
        }

        // A wall with rooms on both sides.
        var interior = plan.Faces.Where(f => f.RoomId is not null).GroupBy(f => f.WallId)
            .Where(g => g.Select(f => f.RoomId).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        var cut = new HashSet<string>();
        var half = new HashSet<string>();
        foreach (var face in plan.Faces)
        {
            if (face.RoomId is null)
            {
                continue;
            }
            var mid = (face.A + face.B) / 2;
            var toEye = new Vec2(eye.X - mid.X, eye.Z - mid.Y).Normalized();
            if (Vec2.Dot(face.Normal, toEye) < -0.25)
            {
                (interior.Contains(face.WallId) ? half : cut).Add(face.WallId);
            }
        }
        if (cut.Count == 0 && half.Count == 0)
        {
            return null;
        }

        var hidden = new HashSet<string>();
        foreach (var item in doc.Items)
        {
            if (Furniture.Find(item.CatalogId) is not { Placement: Placement.Wall })
            {
                continue;
            }
            foreach (var w in doc.Walls)
            {
                var top = cut.Contains(w.Id) ? CurbHeight : half.Contains(w.Id) ? PartitionHeight : double.MaxValue;
                if (item.Elevation + item.Height > top && Segment.Distance(w.A, w.B, item.Position) < w.Thickness / 2 + item.Depth / 2 + 0.08)
                {
                    hidden.Add(item.Id);
                }
            }
        }
        return new SceneOptions(cut, CurbHeight, Ceilings: false, HiddenItems: hidden, HalfWalls: half, HalfHeight: PartitionHeight);
    }

    /// <summary>A stable key for caching the scene built from <paramref name="options"/>.</summary>
    public static string Key(SceneOptions? options) => options is null
        ? "full"
        : string.Join(",", options.CutWalls.Order()) + "|" + string.Join(",", (options.HalfWalls ?? new HashSet<string>()).Order())
            + "|" + string.Join(",", (options.HiddenItems ?? new HashSet<string>()).Order());

    /// <summary>Builds the scene a camera at <paramref name="pose"/> sees.</summary>
    public static RenderScene SceneFor(Project doc, CameraPose pose) =>
        For(doc, pose) is { } options ? SceneBuilder.Build(doc, options) : RenderScene.For(doc);
}
