using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Scene;

/// <summary>
/// Chooses the dollhouse cutaway for a camera: from outside and above, room-facing walls that turn
/// their back to the camera are cut down, and wall-mounted items near them are hidden. From inside a
/// room nothing is cut and ceilings stay, so light bounces the way it would in the real room. The 3D
/// preview and the renderer share this, so a render frames exactly what the preview shows.
/// </summary>
public static class Cutaway
{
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

        var cut = new HashSet<string>();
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
                cut.Add(face.WallId);
            }
        }
        if (cut.Count == 0)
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
                if (cut.Contains(w.Id) && Segment.Distance(w.A, w.B, item.Position) < w.Thickness / 2 + item.Depth / 2 + 0.08)
                {
                    hidden.Add(item.Id);
                }
            }
        }
        return new SceneOptions(cut, 0.25, Ceilings: false, HiddenItems: hidden);
    }

    /// <summary>A stable key for caching the scene built from <paramref name="options"/>.</summary>
    public static string Key(SceneOptions? options) => options is null
        ? "full"
        : string.Join(",", options.CutWalls.Order()) + "|" + string.Join(",", (options.HiddenItems ?? new HashSet<string>()).Order());

    /// <summary>Builds the scene a camera at <paramref name="pose"/> sees.</summary>
    public static RenderScene SceneFor(Project doc, CameraPose pose) =>
        For(doc, pose) is { } options ? SceneBuilder.Build(doc, options) : RenderScene.For(doc);
}
