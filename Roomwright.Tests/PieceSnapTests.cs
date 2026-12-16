using NUnit.Framework;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Tests;

/// <summary>Counters butting into a run, into a corner and into the front of the run on the next wall, and resizing to joints.</summary>
public class PieceSnapTests
{
    private const double Tolerance = 0.12;

    // A 5 × 4 m room of 10 cm walls: the inside faces are at x 0.05 and 4.95, y 0.05 and 3.95.
    private static readonly PlanModel Room = PlanModel.For(WallGraph.Normalize(new Project
    {
        Walls = [W(0, 0, 5, 0), W(5, 0, 5, 4), W(5, 4, 0, 4), W(0, 4, 0, 0)],
    }));

    private static Wall W(double ax, double ay, double bx, double by) => new(Ids.New("w"), new Vec2(ax, ay), new Vec2(bx, by), 0.1, 2.7);

    /// <summary>A counter against the south wall, centred on <paramref name="x"/>.</summary>
    private static Item South(string id, double x, double width) => new(id, $"counter-{Math.Round(width * 100)}", new Vec2(x, 0.05 + 0.31 + 0.004), 0, width, 0.62, 0.92);

    private static ItemSnap Drag(Item item, params Item[] others) => Drag(item, new SnapSettings(), others);

    private static ItemSnap Drag(Item item, SnapSettings settings, params Item[] others) => Snapper.SnapItem(item, true, Room, others, settings, Tolerance);

    [Test]
    public void A_counter_butts_against_the_end_of_the_last_one()
    {
        var first = South("a", 1.0, 0.9);                     // 0.55 to 1.45
        var snap = Drag(South("b", 1.80, 0.6), first);        // 1.50 to 2.10, a 5 cm gap
        Assert.That(snap.Item.Position.X, Is.EqualTo(1.75).Within(1e-6));
        Assert.That(snap.Guides, Has.Length.EqualTo(1));
        Assert.That(snap.Guides[0].From.X, Is.EqualTo(1.45).Within(1e-6), "the guide sits on the joint");
    }

    [Test]
    public void A_counter_clicks_into_the_corner()
    {
        var snap = Drag(South("b", 4.60, 0.6));
        Assert.That(snap.Item.Position.X, Is.EqualTo(4.95 - 0.3).Within(1e-6));
    }

    [Test]
    public void A_counter_meets_the_front_of_the_run_on_the_next_wall()
    {
        // A run against the west wall, facing east, filling the corner: its front is at x 0.674.
        var west = new Item("w1", "counter-120", new Vec2(0.05 + 0.31 + 0.004, 0.65), 270, 1.2, 0.62, 0.92);
        var snap = Drag(South("b", 1.184, 0.9), west);
        Assert.That(snap.Item.Position.X, Is.EqualTo(0.674 + 0.45).Within(1e-6));
    }

    [Test]
    public void A_joint_that_would_push_a_counter_into_another_is_skipped()
    {
        var west = new Item("w1", "counter-120", new Vec2(0.05 + 0.31 + 0.004, 0.65), 270, 1.2, 0.62, 0.92);
        var snap = Drag(South("b", 0.52, 0.9), west);
        Assert.That(snap.Item.Position.X, Is.EqualTo(0.52).Within(1e-6), "the corner is taken by the west run");
        Assert.That(snap.Guides, Is.Empty);
    }

    [Test]
    public void A_wall_cabinet_above_does_not_stop_a_counter()
    {
        var above = new Item("u", "wall-cabinets", new Vec2(1.0, 0.05 + 0.175 + 0.004), 0, 0.9, 0.35, 0.7, Elevation: 1.45);
        var snap = Drag(South("b", 1.80, 0.6), above);
        Assert.That(snap.Item.Position.X, Is.EqualTo(1.80).Within(1e-6));
    }

    [Test]
    public void With_pieces_off_a_counter_slides_free_but_still_finds_the_corner()
    {
        var off = new SnapSettings(Pieces: false);
        Assert.That(Drag(South("b", 1.80, 0.6), off, South("a", 1.0, 0.9)).Item.Position.X, Is.EqualTo(1.80).Within(1e-6));
        Assert.That(Drag(South("b", 4.60, 0.6), off).Item.Position.X, Is.EqualTo(4.65).Within(1e-6));
    }

    [Test]
    public void Freestanding_pieces_line_up_with_neighbours_only_while_pieces_snap()
    {
        var table = new Item("t", "coffee-table", new Vec2(2.0, 2.0), 0, 1.2, 0.62, 0.42);
        var chair = new Item("c", "armchair", new Vec2(3.43, 2.04), 0, 0.86, 0.86, 0.8); // its centre 4 cm off the table's
        var on = Snapper.SnapItem(chair, false, Room, [table], new SnapSettings(Grid: false), Tolerance);
        var off = Snapper.SnapItem(chair, false, Room, [table], new SnapSettings(Grid: false, Pieces: false), Tolerance);
        Assert.That(on.Item.Position.Y, Is.EqualTo(2.0).Within(1e-6));
        Assert.That(off.Item.Position, Is.EqualTo(chair.Position));
    }

    [Test]
    public void Resizing_a_counter_stops_at_its_neighbour()
    {
        var first = South("a", 1.0, 0.9);                     // ends at 1.45
        var second = South("b", 2.0, 0.6);                    // 1.70 to 2.30
        var (width, joint) = Snapper.SnapWidth(second, movingRight: false, 0.82, Room, [first], new SnapSettings(), 0.15, Tolerance);
        Assert.That(width, Is.EqualTo(0.85).Within(1e-6));
        Assert.That(joint?.From.X, Is.EqualTo(1.45).Within(1e-6));
    }

    [Test]
    public void Resizing_a_counter_stops_at_the_end_of_its_wall()
    {
        var (width, joint) = Snapper.SnapWidth(South("b", 4.0, 0.6), movingRight: true, 1.2, Room, [], new SnapSettings(), 0.15, Tolerance);
        Assert.That(width, Is.EqualTo(4.95 - 3.7).Within(1e-6));
        Assert.That(joint, Is.Not.Null);
    }

    [Test]
    public void Away_from_joints_a_resize_rounds_to_the_module()
    {
        var counter = South("b", 2.0, 0.6);
        Assert.That(Snapper.SnapWidth(counter, true, 0.83, Room, [], new SnapSettings(), Snapper.ModuleFor("counter-60", UnitSystem.Metres), Tolerance).Width, Is.EqualTo(0.9).Within(1e-9));
        Assert.That(Snapper.SnapWidth(counter, true, 0.83, Room, [], new SnapSettings(), Snapper.ModuleFor("counter-60", UnitSystem.FeetInches), Tolerance).Width, Is.EqualTo(33 * 0.0254).Within(1e-9));
        Assert.That(Snapper.ModuleFor("kitchen-run", UnitSystem.Metres), Is.EqualTo(0.15));
        Assert.That(Snapper.ModuleFor("sofa", UnitSystem.Metres), Is.EqualTo(0.01));
    }
}
