using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class StructureTests
{
    [TestCase(2.4)]
    [TestCase(2.8)]
    [TestCase(3.75)]
    public void A_new_stair_passes_every_stair_rule(double ceiling)
    {
        var p = Edits.AddRoomRectangle(new Project(), new Vec2(0, 0), new Vec2(6, 9));
        p = p.ReplaceRoom(p.Rooms[0] with { CeilingHeight = ceiling });
        var stair = Edits.CreateStair(p, new Vec2(3, 5), 0);

        Assert.That(stair.Rise, Is.EqualTo(ceiling + 0.25).Within(1e-9));
        var issues = Checks.For(Edits.AddStair(p, stair)).Where(i => i.Key.StartsWith("stair:", StringComparison.Ordinal)).ToList();
        Assert.That(issues, Is.Empty, string.Join(", ", issues.Select(i => i.Key)));
    }

    [Test]
    public void Stretching_a_stair_keeps_its_foot_in_place()
    {
        var stair = new Stair("s", new Vec2(2, 2), 90, 0.9, 3, 13, 2.6);
        var longer = Edits.StretchStair(stair, 3.6);

        Assert.That(longer.Bottom.DistanceTo(stair.Bottom), Is.LessThan(1e-9));
        Assert.That(longer.Top.DistanceTo(longer.Bottom), Is.EqualTo(3.6).Within(1e-9));
        Assert.That(longer.Going, Is.EqualTo(0.3).Within(1e-9));
    }

    [Test]
    public void Columns_and_stairs_become_pickable_solids()
    {
        var p = SampleProject.Create();
        var column = new Column("c-1", new Vec2(1, 1), 0.3, 0.3);
        var stair = Edits.CreateStair(p, new Vec2(7.5, 3), 0);
        p = Edits.AddStair(Edits.AddColumn(p, column), stair);

        var scene = RenderScene.For(p);
        var columnPrims = scene.Prims.Count(x => x.Surface.Entity >= 0 && scene.Entities[x.Surface.Entity] == new Entity(EntityKind.Column, "c-1"));
        var stairPrims = scene.Prims.OfType<PrismPrim>().Where(x => x.Surface.Entity >= 0 && scene.Entities[x.Surface.Entity] == new Entity(EntityKind.Stair, stair.Id)).ToList();
        // Plinth, shaft, astragal and capital.
        Assert.That(columnPrims, Is.EqualTo(4));
        // Every step has a walking surface at its riser height: the tread board's top.
        for (var k = 0; k < stair.Treads; k++)
        {
            // The floor above isn't modelled: steps above the ceiling stop just under it.
            var ceiling = PlanModel.For(p).RoomAt(stair.Position)?.Info.CeilingHeight ?? p.DefaultWallHeight;
            var h = Math.Min((k + 1) * stair.RiserHeight, ceiling - 0.002);
            Assert.That(stairPrims.Any(x => Math.Abs(x.Y1 - h) < 1e-6), Is.True, $"tread {k} at {h:0.000} m; tops {string.Join(", ", stairPrims.Select(x => x.Y1.ToString("0.000")).Distinct())}");
        }

        // Looking straight down onto the column picks it.
        var hit = scene.Pick(new Ray(new Vec3(1, 5, 1), new Vec3(0, -1, 0)));
        Assert.That(hit, Is.EqualTo(new Entity(EntityKind.Column, "c-1")));
    }

    [Test]
    public void Deleting_structure_removes_only_that_record()
    {
        var p = Edits.AddColumn(Edits.AddColumn(new Project(), new Column("a", new Vec2(0, 0), 0.3, 0.3)), new Column("b", new Vec2(1, 0), 0.3, 0.3));
        p = Edits.AddStair(p, new Stair("s", new Vec2(3, 3), 0, 0.9, 3, 13, 2.6));

        var q = Edits.DeleteStair(Edits.DeleteColumn(p, "a"), "s");
        Assert.That(q.Columns.Select(c => c.Id), Is.EqualTo(new[] { "b" }));
        Assert.That(q.Stairs, Is.Empty);
    }
}
