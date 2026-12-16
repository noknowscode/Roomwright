using System.Text.Json.Nodes;
using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class StairDownTests
{
    /// <summary>A 6 × 9 m room with a stair going down in its middle, clear of every wall.</summary>
    private static (Project Project, Stair Stair) Basement()
    {
        var p = Edits.AddRoomRectangle(new Project(), new Vec2(0, 0), new Vec2(6, 9));
        var stair = Edits.CreateStair(p, new Vec2(3, 4.5), 0) with { Direction = StairDirection.Down };
        return (Edits.AddStair(p, stair), stair);
    }

    private static Hit Down(RenderScene scene, Vec2 at)
    {
        Assert.That(scene.Trace(new Ray(new Vec3(at.X, 5, at.Y), new Vec3(0, -1, 0)), 100, out var hit), Is.True, $"nothing below {at}");
        return hit;
    }

    [Test]
    public void Direction_round_trips_and_files_without_it_go_up()
    {
        var (p, _) = Basement();
        var json = ProjectJson.Serialize(p);
        Assert.That(ProjectJson.Deserialize(json).Stairs.Single().Direction, Is.EqualTo(StairDirection.Down));

        var node = JsonNode.Parse(json)!;
        node["stairs"]![0]!.AsObject().Remove("direction");
        Assert.That(ProjectJson.Deserialize(node.ToJsonString()).Stairs.Single().Direction, Is.EqualTo(StairDirection.Up));
    }

    [Test]
    public void The_well_cuts_the_floor_and_the_ground()
    {
        var (p, stair) = Basement();
        var scene = SceneBuilder.Build(p);

        var floor = scene.Prims.OfType<FlatPolyPrim>().Single(f => f.FacesUp);
        Assert.That(floor.Holes, Has.Count.EqualTo(1));
        Assert.That(floor.Holes[0], Is.EqualTo(Fabric.WellOf(stair)));

        // Beside the well, the floor; down the well, a tread below it.
        Assert.That(Down(scene, new Vec2(1, 1)).Point.Y, Is.EqualTo(0).Within(1e-9));
        var hit = Down(scene, stair.Position);
        Assert.That(hit.Point.Y, Is.LessThan(-0.5));
        Assert.That(scene.Entities[hit.Prim!.Surface.Entity], Is.EqualTo(new Entity(EntityKind.Stair, stair.Id)));
    }

    [Test]
    public void Each_tread_steps_down_one_riser_from_the_head()
    {
        var (p, stair) = Basement();
        var scene = SceneBuilder.Build(p);
        var hl = stair.Length / 2;
        for (var k = 0; k < stair.Treads; k++)
        {
            var at = stair.LocalToPlan(new Vec2(0.1, -hl + (k + 0.5) * stair.Going));
            Assert.That(Down(scene, at).Point.Y, Is.EqualTo(-(k + 1) * stair.RiserHeight).Within(1e-6), $"tread {k}");
        }
    }

    [Test]
    public void The_guard_runs_along_open_sides_and_the_far_end_and_leaves_the_head_open()
    {
        var (p, stair) = Basement();
        var scene = SceneBuilder.Build(p);
        var hw = stair.Width / 2;
        var hl = stair.Length / 2;

        // On the guard's line: the top rail at 1.0 m, or a post's cap just above it.
        foreach (var local in new[] { new Vec2(-hw - 0.035, 0.3), new Vec2(hw + 0.035, -0.3), new Vec2(0.2, hl + 0.035) })
        {
            Assert.That(Down(scene, stair.LocalToPlan(local)).Point.Y, Is.InRange(1.0 - 1e-6, 1.06 + 1e-6), $"guard at {local}");
        }
        // Past the head's lining, the floor.
        Assert.That(Down(scene, stair.LocalToPlan(new Vec2(0, -hl - 0.05))).Point.Y, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void Floor_seams_stop_at_the_well()
    {
        var (p, stair) = Basement();
        var floor = SceneBuilder.Build(p).Prims.OfType<FlatPolyPrim>().Single(f => f.FacesUp);
        var inner = (stair with { Width = stair.Width - 0.01, Length = stair.Length - 0.01 }).Footprint();
        Assert.That(floor.Marks, Is.Not.Null.And.Not.Empty);
        foreach (var m in floor.Marks!)
        {
            for (var i = 0; i <= 20; i++)
            {
                var q = Vec3.Lerp(m.A, m.B, i / 20.0);
                Assert.That(Polygon.Contains(inner, new Vec2(q.X, q.Z)), Is.False, $"a seam crosses the well at {q}");
            }
        }
    }

    [Test]
    public void A_blocked_landing_is_at_the_head_of_a_stair_going_down()
    {
        var (p, stair) = Basement();
        p = Edits.AddColumn(p, new Column("c", stair.Start - stair.Travel * 0.4, 0.4, 0.4));

        var landing = Checks.For(p).Single(i => i.Key == $"stair:landing:{stair.Id}");
        Assert.That(landing.Title, Is.EqualTo("No landing at the head of the stair"));
    }
}
