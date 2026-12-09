using NUnit.Framework;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class ParametricTests
{
    /// <summary>
    /// Two 4 × 3 rooms side by side, a door in the shared wall at x 4, a window in the east room's north
    /// wall centred at x 6, and a sofa backed against the shared wall in the east room.
    /// </summary>
    private static Project TwoRooms(bool sharedStructural = false, bool westStructural = false)
    {
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(4, 3));
        p = Edits.AddRoomRectangle(p, new Vec2(4, 0), new Vec2(8, 3));
        var shared = p.Walls.Single(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6);
        var west = p.Walls.Single(w => Math.Abs(w.A.X) < 1e-6 && Math.Abs(w.B.X) < 1e-6);
        var north = p.Walls.Single(w => Math.Abs(w.A.Y) < 1e-6 && Math.Abs(w.B.Y) < 1e-6 && Math.Min(w.A.X, w.B.X) > 3.9);
        p = p.ReplaceWall(shared with { Structural = sharedStructural }).ReplaceWall(west with { Structural = westStructural });
        p = Edits.AddOpening(p, new Opening("d-inner", shared.Id, OpeningKind.Door, 1.5, 0.85, 2.05, 0));
        var windowOffset = Vec2.Dot(new Vec2(6, 0) - north.A, north.Direction);
        p = Edits.AddOpening(p, new Opening("n-east", north.Id, OpeningKind.Window, windowOffset, 1.2, 1.2, 0.9));
        var t = p.DefaultWallThickness;
        var sofa = new Item("i-sofa", "sofa", new Vec2(4 + t / 2 + 0.45 + 0.01, 0.9), 270, 2.0, 0.9, 0.8);
        var lone = new Item("i-chair", "armchair", new Vec2(6.5, 2.0), 0, 0.8, 0.8, 0.8);
        return Edits.AddItem(Edits.AddItem(p, sofa), lone);
    }

    private static string RoomAt(Project p, double x, double y) => PlanModel.For(p).RoomAt(new Vec2(x, y))!.Info.Id;

    [Test]
    public void A_rectangular_room_measures_wall_face_to_wall_face()
    {
        var p = TwoRooms();
        var size = Parametric.MeasureRoom(p, RoomAt(p, 2, 1.5));
        Assert.That(size, Is.Not.Null);
        Assert.That(size!.Width, Is.EqualTo(4 - p.DefaultWallThickness).Within(1e-6));
        Assert.That(size.Depth, Is.EqualTo(3 - p.DefaultWallThickness).Within(1e-6));
        Assert.That(size.WidthLock, Is.Null);
    }

    [Test]
    public void Widening_moves_the_east_wall_and_its_neighbour_gives_way()
    {
        var p = TwoRooms();
        var west = RoomAt(p, 2, 1.5);
        var east = RoomAt(p, 6, 1.5);
        var before = Parametric.MeasureRoom(p, east)!;
        var (q, problem) = Parametric.ResizeRoom(p, west, RoomAxis.Width, Parametric.MeasureRoom(p, west)!.Width + 0.5);
        Assert.That(problem, Is.Null);
        Assert.That(Parametric.MeasureRoom(q, west)!.Width, Is.EqualTo(4.5 - q.DefaultWallThickness).Within(1e-6));
        Assert.That(Parametric.MeasureRoom(q, east)!.Width, Is.EqualTo(before.Width - 0.5).Within(1e-6));
        Assert.That(q.Rooms.Select(r => r.Id), Is.EquivalentTo(p.Rooms.Select(r => r.Id)), "rooms keep their identities");
    }

    [Test]
    public void Furniture_against_the_moving_wall_goes_with_it_and_the_rest_stays()
    {
        var p = TwoRooms();
        var (q, _) = Parametric.ResizeRoom(p, RoomAt(p, 2, 1.5), RoomAxis.Width, Parametric.MeasureRoom(p, RoomAt(p, 2, 1.5))!.Width + 0.5);
        Assert.That(q.FindItem("i-sofa")!.Position.X - p.FindItem("i-sofa")!.Position.X, Is.EqualTo(0.5).Within(1e-6));
        Assert.That(q.FindItem("i-chair")!.Position, Is.EqualTo(p.FindItem("i-chair")!.Position));
    }

    [Test]
    public void Openings_ride_the_moving_wall_and_stay_put_on_stretched_ones()
    {
        var p = TwoRooms();
        var (q, _) = Parametric.ResizeRoom(p, RoomAt(p, 2, 1.5), RoomAxis.Width, Parametric.MeasureRoom(p, RoomAt(p, 2, 1.5))!.Width + 0.5);
        var plan = PlanModel.For(q);
        Assert.That(plan.Openings.Single(o => o.Opening.Id == "d-inner").Center.X, Is.EqualTo(4.5).Within(1e-6));
        Assert.That(plan.Openings.Single(o => o.Opening.Id == "n-east").Center.X, Is.EqualTo(6).Within(1e-6));
    }

    [Test]
    public void A_structural_wall_stays_and_the_opposite_one_moves()
    {
        var p = TwoRooms(sharedStructural: true);
        var west = RoomAt(p, 2, 1.5);
        var (q, problem) = Parametric.ResizeRoom(p, west, RoomAxis.Width, Parametric.MeasureRoom(p, west)!.Width + 0.5);
        Assert.That(problem, Is.Null);
        Assert.That(q.Walls.Any(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6 && w.Structural), "the structural wall stays");
        Assert.That(q.Walls.Min(w => Math.Min(w.A.X, w.B.X)), Is.EqualTo(-0.5).Within(1e-6), "the west wall moves out");
    }

    [Test]
    public void Two_structural_walls_lock_the_size()
    {
        var p = TwoRooms(sharedStructural: true, westStructural: true);
        var west = RoomAt(p, 2, 1.5);
        Assert.That(Parametric.MeasureRoom(p, west)!.WidthLock, Is.Not.Null);
        var (q, problem) = Parametric.ResizeRoom(p, west, RoomAxis.Width, 5);
        Assert.That(problem, Is.Not.Null);
        Assert.That(q, Is.SameAs(p));
    }

    [Test]
    public void A_neighbour_never_closes_up()
    {
        var p = TwoRooms();
        var west = RoomAt(p, 2, 1.5);
        var (q, problem) = Parametric.ResizeRoom(p, west, RoomAxis.Width, 7.9);
        Assert.That(problem, Is.Not.Null);
        Assert.That(q, Is.SameAs(p));
    }

    [Test]
    public void An_l_shaped_room_has_no_width_or_depth()
    {
        var p = Edits.AddWallChain(SampleProject.CreateBlank("Test"),
            [new(0, 0), new(4, 0), new(4, 2), new(2, 2), new(2, 4), new(0, 4)], closed: true);
        Assert.That(Parametric.MeasureRoom(p, p.Rooms.Single().Id), Is.Null);
    }

    [Test]
    public void Dragging_a_wall_takes_the_furniture_against_it()
    {
        var p = TwoRooms();
        var shared = p.Walls.Single(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6);
        var q = Edits.MoveWall(p, shared.Id, new Vec2(-0.3, 0));
        Assert.That(q.FindItem("i-sofa")!.Position.X - p.FindItem("i-sofa")!.Position.X, Is.EqualTo(-0.3).Within(1e-6));
        Assert.That(q.FindItem("i-chair")!.Position, Is.EqualTo(p.FindItem("i-chair")!.Position));
    }
}
