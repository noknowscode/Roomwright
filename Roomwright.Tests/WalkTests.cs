using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class WalkTests
{
    /// <summary>
    /// Two 4 × 3 rooms side by side: a front door in the west wall centred at y 1.5, an inner door in the
    /// shared wall at x 4 centred at y 2.4 (unless left out), and an armchair in the west room at (2, 0.8)
    /// (or wherever <paramref name="chairAt"/> puts it).
    /// </summary>
    private static Project TwoRooms(bool innerDoor = true, Vec2? chairAt = null)
    {
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(4, 3));
        p = Edits.AddRoomRectangle(p, new Vec2(4, 0), new Vec2(8, 3));
        var west = p.Walls.Single(w => Math.Abs(w.A.X) < 1e-6 && Math.Abs(w.B.X) < 1e-6);
        var shared = p.Walls.Single(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6);
        p = Edits.AddOpening(p, new Opening("d-front", west.Id, OpeningKind.Door, Vec2.Dot(new Vec2(0, 1.5) - west.A, west.Direction), 0.9, 2.05, 0));
        if (innerDoor)
        {
            p = Edits.AddOpening(p, new Opening("d-inner", shared.Id, OpeningKind.Door, Vec2.Dot(new Vec2(4, 2.4) - shared.A, shared.Direction), 0.85, 2.05, 0));
        }
        return Edits.AddItem(p, new Item("i-chair", "armchair", chairAt ?? new Vec2(2, 0.8), 0, 0.8, 0.8, 0.8));
    }

    private static FloorGrid Grid(Project p) => Study.For(p).Grid!;

    [Test]
    public void You_can_stand_on_open_floor_but_not_in_a_wall_or_a_chair()
    {
        var grid = Grid(TwoRooms());
        Assert.That(Walk.CanStand(grid, new Vec2(1, 2.2)), Is.True);
        Assert.That(Walk.CanStand(grid, new Vec2(4, 1)), Is.False, "inside the shared wall");
        Assert.That(Walk.CanStand(grid, new Vec2(2, 0.8)), Is.False, "inside the armchair");
        Assert.That(Walk.CanStand(grid, new Vec2(0.15, 2.2)), Is.False, "closer to the wall than a body's half-width");
    }

    [Test]
    public void A_step_into_a_wall_stops_short_and_a_slanting_step_slides_along_it()
    {
        var grid = Grid(TwoRooms());
        var from = new Vec2(3, 1);
        var blocked = Walk.Step(grid, from, new Vec2(2, 0));
        Assert.That(blocked.X, Is.LessThan(4 - Walk.BodyClearance + 0.06));
        Assert.That(blocked.X, Is.GreaterThan(3.5));
        Assert.That(Walk.CanStand(grid, blocked), Is.True);

        var slid = Walk.Step(grid, from, new Vec2(2, 0.5));
        Assert.That(slid.Y, Is.GreaterThan(1.4), "the step keeps its run along the wall");
        Assert.That(slid.X, Is.LessThan(4));
    }

    [Test]
    public void A_route_goes_through_the_door_on_standable_floor()
    {
        var grid = Grid(TwoRooms());
        var from = new Vec2(1, 1.5);
        var to = new Vec2(6, 1);
        var route = Walk.Route(grid, from, to);

        Assert.That(route, Is.Not.Null);
        Assert.That(route![0], Is.EqualTo(from));
        Assert.That(route[^1], Is.EqualTo(to));
        for (var i = 1; i < route.Count; i++)
        {
            Assert.That(Walk.Clear(grid, route[i - 1], route[i]), Is.True, $"leg {i} runs through something");
        }
        // The door is at y 2.4, so the walk bends up to it and is longer than the straight line.
        Assert.That(route.Any(v => Math.Abs(v.X - 4) < 0.6 && Math.Abs(v.Y - 2.4) < 0.4), Is.True);
        Assert.That(Walk.Length(route), Is.GreaterThan(from.DistanceTo(to) + 0.3));
        Assert.That(route.Count, Is.LessThan(8), "pulled taut into a few straight runs");
    }

    [Test]
    public void There_is_no_route_into_a_room_without_a_door()
    {
        var grid = Grid(TwoRooms(innerDoor: false));
        Assert.That(Walk.Route(grid, new Vec2(1, 1.5), new Vec2(6, 1)), Is.Null);
    }

    [Test]
    public void A_click_on_furniture_finds_the_nearest_spot_to_stand()
    {
        var grid = Grid(TwoRooms());
        var spot = Walk.NearestStand(grid, new Vec2(2, 0.8));
        Assert.That(spot, Is.Not.Null);
        Assert.That(Walk.CanStand(grid, spot!.Value), Is.True);
        Assert.That(spot.Value.DistanceTo(new Vec2(2, 0.8)), Is.LessThan(1));
    }

    [Test]
    public void A_walk_starts_just_inside_the_front_door_facing_in()
    {
        var p = TwoRooms();
        var start = Walk.Start(Study.For(p));
        Assert.That(start, Is.Not.Null);
        var (at, facing) = start!.Value;
        Assert.That(Walk.CanStand(Grid(p), at), Is.True);
        Assert.That(at.X, Is.InRange(0.3, 1.2));
        Assert.That(at.Y, Is.EqualTo(1.5).Within(0.3));
        Assert.That(facing.X, Is.EqualTo(1).Within(1e-6), "facing east, into the room");
    }

    [Test]
    public void A_chair_in_front_of_the_door_moves_the_start_aside_so_the_first_step_goes_somewhere()
    {
        // The chair spans x 0.8 to 1.6 and y 1.1 to 1.9, square in front of the door.
        var p = TwoRooms(chairAt: new Vec2(1.2, 1.5));
        var grid = Grid(p);
        var (at, facing) = Walk.Start(Study.For(p))!.Value;

        Assert.That(Walk.CanStand(grid, at), Is.True);
        Assert.That(facing.X, Is.EqualTo(1).Within(1e-6), "still facing into the room");
        Assert.That(at.X, Is.LessThan(1.5), "still just inside the door");
        Assert.That(Walk.ClearRun(grid, at, facing, 2.0), Is.GreaterThan(1.5), "open floor ahead");
    }
}
