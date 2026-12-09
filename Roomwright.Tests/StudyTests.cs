using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class StudyTests
{
    private static Project Blank() => SampleProject.CreateBlank("Test");

    /// <summary>
    /// Two 4 × 3 rooms side by side: a front door centred on the west wall at y 1.5, opening in,
    /// and a door centred on the shared wall at y 1.5, opening into the east room.
    /// </summary>
    private static Project TwoRooms(double innerDoorWidth = 0.85)
    {
        var p = Edits.AddRoomRectangle(Blank(), new Vec2(0, 0), new Vec2(4, 3));
        p = Edits.AddRoomRectangle(p, new Vec2(4, 0), new Vec2(8, 3));
        var west = p.Walls.Single(w => Math.Abs(w.A.X) < 1e-6 && Math.Abs(w.B.X) < 1e-6);
        var shared = p.Walls.Single(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6);
        p = Edits.AddOpening(p, new Opening("d-front", west.Id, OpeningKind.Door, 1.5, 0.9, 2.05, 0, SwingToNormalSide: true));
        p = Edits.AddOpening(p, new Opening("d-inner", shared.Id, OpeningKind.Door, 1.5, innerDoorWidth, 2.05, 0));
        return p;
    }

    private static Item Piece(string id, string catalogId, double x, double y, double rotation, double width, double depth, double height = 0.8) =>
        new(id, catalogId, new Vec2(x, y), rotation, width, depth, height);

    private static RoomStudy RoomAt(Study s, double x) => s.Rooms.Single(r => Math.Abs(r.Room.LabelPoint.X - x) < 1.5);

    [Test]
    public void Clearance_is_the_exact_euclidean_distance_to_the_nearest_obstruction()
    {
        var g = new FloorGrid(0, 0, 1, 1);
        Array.Fill(g.Kinds, CellKind.Free);
        g.Kinds[0] = CellKind.Blocked;
        g.ComputeClearance();

        // Three cells across and four up is five cells between centres: a chamfer distance would say 5.6 or 7.
        var i = 4 * g.Width + 3;
        Assert.That(g.Clear[i], Is.EqualTo(5 * g.Size - g.Size / 2).Within(1e-6));
        Assert.That(g.Clear[1], Is.EqualTo(g.Size / 2).Within(1e-6));
        Assert.That(g.Clear[0], Is.Zero);
    }

    [Test]
    public void An_empty_box_room_is_reachable_and_turnable()
    {
        var s = Study.For(TwoRooms());

        Assert.That(s.Entry?.Shape.Opening.Id, Is.EqualTo("d-front"));
        Assert.That(s.Rooms, Has.Count.EqualTo(2));
        foreach (var r in s.Rooms)
        {
            Assert.That(r.Reachable, Is.True);
            Assert.That(r.Accessible, Is.True);
            Assert.That(r.TurningDiameter, Is.GreaterThanOrEqualTo(Standards.TurningDiameter));
            Assert.That(r.UsableArea, Is.EqualTo(r.FreeArea).Within(r.FreeArea * 0.05));
        }
        Assert.That(RoomAt(s, 6).Route, Has.Count.GreaterThanOrEqualTo(2), "a route is drawn to the far room");
    }

    [Test]
    public void A_narrow_door_lets_people_walk_but_not_wheel_through()
    {
        var p = TwoRooms(innerDoorWidth: 0.7);
        var far = RoomAt(Study.For(p), 6);

        Assert.That(far.Reachable, Is.True);
        Assert.That(far.Accessible, Is.False);
        Assert.That(far.AccessPinch?.DoorId, Is.EqualTo("d-inner"));
        Assert.That(far.AccessPinch!.Width, Is.EqualTo(0.65).Within(0.01), "a door's clear width loses its frame and leaf");

        var issue = Checks.For(p).Single(i => i.Group == CheckGroup.Access && i.Key.StartsWith("access:route"));
        Assert.That(issue.Severity, Is.EqualTo(Severity.Note), "step-free access is a Note until the brief asks for it");

        var stepFree = p with { Brief = p.Brief with { StepFree = true } };
        Assert.That(Checks.For(stepFree).Single(i => i.Key.StartsWith("access:route")).Severity, Is.EqualTo(Severity.Fix));
    }

    [Test]
    public void Furniture_that_leaves_less_than_a_walkway_closes_off_the_room_beyond()
    {
        // A sideboard runs from the north wall and stops 50 cm short of the south one.
        var p = Edits.AddItem(TwoRooms(), Piece("i-board", "sideboard", 2, 1.2, 90, 2.4, 0.5));
        var s = Study.For(p);
        var far = RoomAt(s, 6);

        Assert.That(far.Reachable, Is.False);
        Assert.That(far.WalkPinch, Is.Not.Null);
        Assert.That(far.WalkPinch!.Width, Is.LessThan(Standards.WalkWidth).And.GreaterThan(0.45));
        Assert.That(far.WalkPinch.At.X, Is.EqualTo(2).Within(0.4), "the pinch is at the sideboard");

        var issue = Checks.For(p).Single(i => i.Key.StartsWith("route:walk"));
        Assert.That(issue.Severity, Is.EqualTo(Severity.Fix));
        Assert.That(issue.Title, Does.StartWith("Can't walk to"));
    }

    [Test]
    public void A_clearance_zone_measures_how_much_room_a_piece_has_to_be_used()
    {
        // A wardrobe faces a bed 50 cm away: it needs 90 cm to open and dress.
        var p = TwoRooms();
        p = Edits.AddItem(p, Piece("i-ward", "wardrobe", 6, 0.36, 0, 1.6, 0.6, 2.1));
        p = Edits.AddItem(p, Piece("i-bed", "bed", 6, 1.66, 0, 1.4, 1.0, 0.5));
        var zone = Study.For(p).Zones.Single(z => z.Item.Id == "i-ward");

        Assert.That(zone.Required, Is.EqualTo(0.9));
        Assert.That(zone.Available, Is.EqualTo(0.5).Within(0.03));
        Assert.That(zone.Short, Is.True);
        Assert.That(zone.BlockedBy?.Id, Is.EqualTo("i-bed"));

        var issue = Checks.For(p).Single(i => i.Key.StartsWith("clear:") && i.Related.Contains("i-ward"));
        Assert.That(issue.Severity, Is.EqualTo(Severity.Fix), "half of what it needs is a Fix");
    }

    [Test]
    public void A_door_that_swings_into_furniture_is_caught()
    {
        // The front door spans y 1.05–1.95 on the west wall; an armchair sits just inside it.
        var p = Edits.AddItem(TwoRooms(), Piece("i-chair", "armchair", 0.6, 1.5, 90, 0.8, 0.8));
        var front = Study.For(p).Doors.Single(d => d.Shape.Opening.Id == "d-front");

        Assert.That(front.InSwing.Select(o => o.Id), Is.EquivalentTo(new[] { "i-chair" }));
        Assert.That(Checks.For(p).Any(i => i.Key == "door:swing:d-front" && i.Severity == Severity.Fix), Is.True);
    }

    [Test]
    public void Overlaps_are_reported_but_chairs_tucked_under_a_table_are_not()
    {
        var p = TwoRooms();
        p = Edits.AddItem(p, Piece("i-table", "dining-table", 6, 1.5, 0, 1.4, 0.85, 0.75));
        p = Edits.AddItem(p, Piece("i-chair", "dining-chair", 6, 1.0, 0, 0.45, 0.5, 0.9));
        p = Edits.AddItem(p, Piece("i-sofa", "sofa", 2, 1.5, 0, 2.0, 0.9));
        p = Edits.AddItem(p, Piece("i-lamp", "floor-lamp", 2.8, 1.5, 0, 0.4, 0.4, 1.6));
        var pairs = Study.For(p).Overlaps.Select(o => string.Join("+", new[] { o.A.Id, o.B.Id }.Order())).ToList();

        Assert.That(pairs, Is.EquivalentTo(new[] { "i-lamp+i-sofa" }));
    }

    [Test]
    public void Stairs_are_checked_against_the_riser_and_going_rules()
    {
        var p = TwoRooms();
        var steep = Stair.CreateDefault(new Vec2(6, 0.2), 3.4) with { Id = "s1" };
        p = p with { Stairs = [steep] };
        var keys = Checks.For(p).Where(i => i.Group == CheckGroup.Structure).Select(i => i.Key).ToList();

        Assert.That(steep.RiserHeight, Is.GreaterThan(Standards.RiserMax));
        Assert.That(keys, Does.Contain("stair:riser:s1"));
    }

    [Test]
    public void The_sample_flat_shows_the_four_things_it_was_planned_to_show()
    {
        var p = SampleProject.Create();
        var fixes = Checks.For(p).Where(i => i.Severity == Severity.Fix).Select(i => i.Key).ToList();

        Assert.That(fixes, Is.EquivalentTo(new[]
        {
            "brief:desks",
            "brief:wc:r-bath",
            "door:swing:d-entry",
            "clear:i-island|i-kitchen",
        }), string.Join(", ", fixes));

        var s = Study.For(p);
        Assert.That(s.Rooms.All(r => r.Reachable), Is.True, "every room can be walked to");
    }

    [Test]
    public void Study_is_computed_once_per_project()
    {
        var p = SampleProject.Create();
        Assert.That(Study.For(p), Is.SameAs(Study.For(p)));
        Assert.That(Checks.For(p), Is.SameAs(Checks.For(p)));
    }
}
