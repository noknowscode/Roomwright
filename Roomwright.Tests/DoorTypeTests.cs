using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class DoorTypeTests
{
    /// <summary>A 4 × 3 room with a 90 cm front door centred on its west wall, opening in.</summary>
    private static Project Room(DoorType type, double width = 0.9, double offset = 1.5, bool parkAtEnd = false)
    {
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(4, 3));
        var west = p.Walls.Single(w => Math.Abs(w.A.X) < 1e-6 && Math.Abs(w.B.X) < 1e-6);
        return Edits.AddOpening(p, new Opening("d-front", west.Id, OpeningKind.Door, offset, width, 2.05, 0, SwingToNormalSide: true, HingeAtEnd: parkAtEnd, DoorType: type));
    }

    private static DoorPlan PlanOf(Project p)
    {
        var o = p.FindOpening("d-front")!;
        return DoorGeometry.Of(p.FindWall(o.WallId)!, o);
    }

    private static Item Chair(double x, double y) => new("i-chair", "armchair", new Vec2(x, y), 90, 0.8, 0.8, 0.8);

    [Test]
    public void Each_type_draws_its_own_leaves_and_needs_its_own_floor()
    {
        var hinged = PlanOf(Room(DoorType.Hinged));
        Assert.That((hinged.Leaves.Count, hinged.Lines.Count, hinged.Clear.Count), Is.EqualTo((1, 1, 1)));

        var french = PlanOf(Room(DoorType.French, 1.4));
        Assert.That((french.Leaves.Count, french.Lines.Count, french.Clear.Count), Is.EqualTo((2, 2, 2)));
        // Each leaf of a pair is half the clear width.
        var leaf = french.Leaves[0][0].DistanceTo(french.Leaves[0][1]);
        Assert.That(leaf, Is.EqualTo((1.4 - 2 * DoorGeometry.Jamb) / 2).Within(1e-9));

        var sliding = PlanOf(Room(DoorType.Sliding));
        Assert.That((sliding.Leaves.Count, sliding.Ghosts.Count, sliding.Clear.Count), Is.EqualTo((1, 1, 1)));

        Assert.That(PlanOf(Room(DoorType.Bifold, 0.9)).Leaves, Has.Count.EqualTo(2), "one pair up to a metre clear");
        Assert.That(PlanOf(Room(DoorType.Bifold, 1.6)).Leaves, Has.Count.EqualTo(4), "a pair at each jamb past it");
    }

    [Test]
    public void A_sliding_door_clears_the_armchair_a_hinged_door_hits()
    {
        // The chair stands 14 cm off the wall face: inside a 90 cm leaf's swing, clear of a panel's lane.
        foreach (var (type, hits) in new[] { (DoorType.Hinged, true), (DoorType.French, true), (DoorType.Bifold, true), (DoorType.Sliding, false) })
        {
            var p = Edits.AddItem(Room(type), Chair(0.6, 1.5));
            var door = Study.For(p).Doors.Single(d => d.Shape.Opening.Id == "d-front");
            Assert.That(door.InSwing.Any(), Is.EqualTo(hits), type.ToString());
            Assert.That(Checks.For(p).Any(i => i.Key == "door:swing:d-front"), Is.EqualTo(hits), type.ToString());
        }
    }

    [Test]
    public void A_sliding_panel_against_the_wall_is_in_its_lane()
    {
        // A bookcase against the wall face where the panel parks.
        var room = Room(DoorType.Sliding);
        var o = room.FindOpening("d-front")!;
        var wall = room.FindWall(o.WallId)!;
        var (p0, p1) = DoorGeometry.ParkRange(o);
        var at = wall.PointAt((p0 + p1) / 2) + wall.Normal * (wall.Thickness / 2 + 0.18);
        var p = Edits.AddItem(room, new Item("i-shelf", "bookcase", at, 90, 0.8, 0.35, 1.8));
        var issue = Checks.For(p).Single(i => i.Key == "door:swing:d-front");
        Assert.That(issue.Related, Does.Contain("i-shelf"));
        Assert.That(issue.Figure, Does.StartWith("its panel runs along"));
    }

    [Test]
    public void A_sliding_panel_that_runs_past_the_wall_end_is_a_fix()
    {
        // A 1.2 m door 20 cm from the wall's start: its 1.3 m panel can't park on that side.
        var o = Room(DoorType.Sliding, 1.2, 0.8).FindOpening("d-front")!;
        var p = Room(DoorType.Sliding, 1.2, 0.8);
        var flipped = Room(DoorType.Sliding, 1.2, 0.8, parkAtEnd: true);

        Assert.That(DoorGeometry.ParkRange(o).From, Is.LessThan(0));
        Assert.That(Checks.For(p).Single(i => i.Key == "door:park:d-front").Severity, Is.EqualTo(Severity.Fix));
        Assert.That(Checks.For(flipped).Any(i => i.Key == "door:park:d-front"), Is.False, "parked the other way it fits");
    }

    [Test]
    public void A_sliding_panel_parked_over_a_window_is_flagged()
    {
        var p = Room(DoorType.Sliding, 0.8, 2.2);
        var wall = p.FindOpening("d-front")!.WallId;
        p = Edits.AddOpening(p, new Opening("n-west", wall, OpeningKind.Window, 1.0, 0.8, 1.2, 0.9));
        var issue = Checks.For(p).Single(i => i.Key == "door:park:d-front");
        Assert.That(issue.Severity, Is.EqualTo(Severity.Review));
        Assert.That(issue.Related, Is.EquivalentTo(new[] { "d-front", "n-west" }));
    }

    [Test]
    public void Door_type_survives_a_save_and_old_files_load_as_hinged()
    {
        var p = Room(DoorType.French, 1.4);
        Assert.That(ProjectJson.Deserialize(ProjectJson.Serialize(p)).FindOpening("d-front")!.DoorType, Is.EqualTo(DoorType.French));

        var json = ProjectJson.Serialize(p);
        var old = System.Text.RegularExpressions.Regex.Replace(json, @",\s*""doorType"": ""\w+""", "");
        Assert.That(old, Does.Not.Contain("doorType"));
        Assert.That(ProjectJson.Deserialize(old).FindOpening("d-front")!.DoorType, Is.EqualTo(DoorType.Hinged));
    }

    [Test]
    public void The_display_name_follows_the_type()
    {
        Assert.That(Room(DoorType.Sliding).FindOpening("d-front")!.DisplayName, Is.EqualTo("Sliding door"));
        Assert.That(Room(DoorType.French).FindOpening("d-front")!.DisplayName, Is.EqualTo("French doors"));
    }
}
