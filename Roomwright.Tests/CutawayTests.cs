using NUnit.Framework;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class CutawayTests
{
    // Above and beyond the loft's far corner, looking down at its middle, as the Overview does.
    private static readonly CameraPose Overview = CameraPose.FromEyeTarget(new Vec3(14, 9, 12), new Vec3(4.8, 0, 2.6), 40);

    private static HashSet<string> BetweenRooms(Project p) => PlanModel.For(p).Faces
        .Where(f => f.RoomId is not null)
        .GroupBy(f => f.WallId)
        .Where(g => g.Select(f => f.RoomId).Distinct().Count() > 1)
        .Select(g => g.Key)
        .ToHashSet();

    private static double TopOf(RenderScene scene, string wallId) => scene.Prims
        .Where(prim => prim.Surface.Entity >= 0 && scene.Entities[prim.Surface.Entity] is { Kind: EntityKind.Wall } e && e.Id == wallId)
        .Max(prim => prim.Bounds.Max.Y);

    [Test]
    public void From_above_outside_walls_drop_to_a_curb_and_walls_between_rooms_stop_at_the_plan_cut()
    {
        var p = SampleProject.Create();
        var options = Cutaway.For(p, Overview)!;
        var between = BetweenRooms(p);

        Assert.That(between, Is.Not.Empty);
        Assert.That(options.CutWalls, Is.Not.Empty);
        Assert.That(options.CutWalls.Intersect(between), Is.Empty, "no wall between rooms drops to the curb");
        Assert.That(options.HalfWalls, Is.Not.Empty);
        Assert.That(options.HalfWalls, Is.SubsetOf(between));

        var scene = SceneBuilder.Build(p, options);
        foreach (var id in options.HalfWalls!)
        {
            Assert.That(TopOf(scene, id), Is.EqualTo(Cutaway.PartitionHeight).Within(1e-6), id);
        }
        foreach (var id in options.CutWalls)
        {
            Assert.That(TopOf(scene, id), Is.EqualTo(Cutaway.CurbHeight).Within(1e-6), id);
        }
        var standing = p.Walls.Select(w => w.Id).Except(options.CutWalls).Except(options.HalfWalls!).ToList();
        Assert.That(standing, Is.Not.Empty, "the walls facing the camera stay up");
        foreach (var id in standing)
        {
            Assert.That(TopOf(scene, id), Is.GreaterThan(2), id);
        }
    }

    [Test]
    public void Only_wall_items_that_rise_above_a_cut_partition_are_hidden()
    {
        var p = SampleProject.Create();
        var id = Cutaway.For(p, Overview)!.HalfWalls!.First();
        var wall = p.FindWall(id)!;
        var at = wall.PointAt(wall.Length / 2);
        // A mirror hung from 0.3 m reaches 1.9 m; a print hung at 0.3 m with its top at 0.96 m stays under the cut.
        p = p with
        {
            Items =
            [
                .. p.Items,
                new Item("t-mirror", "mirror", at + wall.Normal * 0.1, 0, 0.62, 0.035, 1.6, 0.3),
                new Item("t-print", "wall-art", at - wall.Normal * 0.1, 0, 0.9, 0.04, 0.66, 0.3),
            ],
        };

        var hidden = Cutaway.For(p, Overview)!.HiddenItems!;

        Assert.That(hidden, Does.Contain("t-mirror"));
        Assert.That(hidden, Does.Not.Contain("t-print"));
    }

    [Test]
    public void From_inside_a_room_nothing_is_cut()
    {
        var p = SampleProject.Create();
        var inside = CameraPose.FromEyeTarget(new Vec3(2.5, 1.6, 2.5), new Vec3(5, 1.2, 2.5), 60);

        Assert.That(Cutaway.For(p, inside), Is.Null);
    }
}
