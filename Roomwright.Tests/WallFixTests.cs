using NUnit.Framework;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Tests;

public class WallFixTests
{
    private static Wall W(double ax, double ay, double bx, double by) =>
        new(Ids.New("w"), new Vec2(ax, ay), new Vec2(bx, by), 0.1, 2.7);

    private static Project Plan(params Wall[] walls) => WallGraph.Normalize(new Project { Walls = [.. walls] });

    private static Project Box(double w, double h, params Wall[] extra) =>
        Plan([W(0, 0, w, 0), W(w, 0, w, h), W(w, h, 0, h), W(0, h, 0, 0), .. extra]);

    private static double[] Areas(Project p) =>
        PlanModel.For(p).Rooms.Select(r => Math.Round(r.Area, 3)).OrderBy(a => a).ToArray();

    private static void AssertSettled(WallFixResult fix) =>
        Assert.That(WallFix.Fix(fix.Project).Changed, Is.False, "a second fix finds nothing");

    [Test]
    public void A_clean_plan_is_left_as_it_is()
    {
        var p = Box(6, 4, W(3, 0, 3, 4));
        var fix = WallFix.Fix(p);
        Assert.That(fix.Changed, Is.False);
        Assert.That(fix.Project, Is.SameAs(p));
        Assert.That(fix.Pending, Is.EqualTo("Every wall end is joined"));
    }

    [Test]
    public void The_sample_apartment_has_nothing_to_fix() =>
        Assert.That(WallFix.Fix(Roomwright.Core.Samples.SampleProject.Create()).Changed, Is.False);

    [Test]
    public void Two_walls_stopping_short_of_a_corner_meet_where_their_lines_cross()
    {
        var p = Plan(W(0.1, 0, 4, 0), W(4, 0, 4, 3), W(4, 3, 0, 3), W(0, 3, 0, 0.12));
        Assert.That(p.Rooms, Is.Empty, "the open corner leaves no room");

        var fix = WallFix.Fix(p);
        Assert.That((fix.Gaps, fix.Overshoots, fix.Overlaps), Is.EqualTo((1, 0, 0)));
        Assert.That(fix.Marks[0].At.DistanceTo(Vec2.Zero), Is.LessThan(1e-9));
        Assert.That(Areas(fix.Project), Is.EqualTo(new[] { 12.0 }));
        AssertSettled(fix);
    }

    [Test]
    public void A_partition_stopping_short_of_a_wall_extends_onto_it()
    {
        var p = Box(6, 4, W(3, 4, 3, 0.1));
        Assert.That(p.Rooms, Has.Length.EqualTo(1));

        var fix = WallFix.Fix(p);
        Assert.That(fix.Gaps, Is.EqualTo(1));
        Assert.That(fix.Marks[0].At.DistanceTo(new Vec2(3, 0)), Is.LessThan(1e-9));
        Assert.That(Areas(fix.Project), Is.EqualTo(new[] { 12.0, 12.0 }));
        AssertSettled(fix);
    }

    [Test]
    public void A_wall_running_past_a_corner_is_trimmed_back_to_it()
    {
        var p = Plan(W(0, 0, 4.15, 0), W(4, 0, 4, 3), W(4, 3, 0, 3), W(0, 3, 0, 0));
        var fix = WallFix.Fix(p);
        Assert.That((fix.Gaps, fix.Overshoots, fix.Overlaps), Is.EqualTo((0, 1, 0)));
        Assert.That(fix.Marks[0].At.DistanceTo(new Vec2(4, 0)), Is.LessThan(1e-9));
        Assert.That(fix.Project.Walls.Max(w => Math.Max(w.A.X, w.B.X)), Is.EqualTo(4).Within(1e-9));
        Assert.That(Areas(fix.Project), Is.EqualTo(new[] { 12.0 }));
        AssertSettled(fix);
    }

    [Test]
    public void A_partition_crossing_past_a_wall_loses_its_stub()
    {
        var p = Box(6, 4, W(3, -0.12, 3, 4));
        var fix = WallFix.Fix(p);
        Assert.That(fix.Overshoots, Is.EqualTo(1));
        Assert.That(fix.Project.Walls.Min(w => Math.Min(w.A.Y, w.B.Y)), Is.EqualTo(0).Within(1e-9));
        Assert.That(Areas(fix.Project), Is.EqualTo(new[] { 12.0, 12.0 }));
        AssertSettled(fix);
    }

    [Test]
    public void A_wall_drawn_over_another_merges_onto_its_centreline()
    {
        var p = Box(4, 3, W(0.5, 0.03, 3.5, 0.03));
        var fix = WallFix.Fix(p);
        Assert.That((fix.Gaps, fix.Overshoots, fix.Overlaps), Is.EqualTo((0, 0, 1)));
        Assert.That(fix.Project.Walls.Any(w => Math.Abs(w.A.Y - 0.03) < 1e-6 || Math.Abs(w.B.Y - 0.03) < 1e-6), Is.False);
        var bottom = fix.Project.Walls.Where(w => Math.Abs(w.A.Y) < 1e-9 && Math.Abs(w.B.Y) < 1e-9).Sum(w => w.Length);
        Assert.That(bottom, Is.EqualTo(4).Within(1e-9), "one run of wall along the bottom, not two");
        Assert.That(Areas(fix.Project), Is.EqualTo(new[] { 12.0 }));
        AssertSettled(fix);
    }

    [Test]
    public void Walls_side_by_side_with_their_faces_touching_stay_apart()
    {
        var p = Box(4, 3, W(1, 0.1, 3, 0.1));
        Assert.That(WallFix.Fix(p).Changed, Is.False);
    }

    [Test]
    public void Two_walls_on_one_line_meet_halfway_across_the_gap()
    {
        var p = Plan(W(0, 0, 2, 0), W(2.1, 0, 4, 0));
        var fix = WallFix.Fix(p);
        Assert.That(fix.Gaps, Is.EqualTo(1));
        Assert.That(fix.Marks[0].At.DistanceTo(new Vec2(2.05, 0)), Is.LessThan(1e-9));
        Assert.That(fix.Project.Walls.Sum(w => w.Length), Is.EqualTo(4).Within(1e-9));
    }

    [Test]
    public void A_gap_wider_than_the_reach_is_left_alone()
    {
        var p = Plan(W(0, 0, 4, 0), W(4, 0, 4, 3), W(4, 3, 0, 3), W(0, 3, 0, 0.4));
        Assert.That(WallFix.Fix(p).Changed, Is.False);
    }

    [Test]
    public void A_freestanding_wall_away_from_the_rest_is_untouched()
    {
        var p = Box(4, 3, W(6, 1, 8, 1));
        Assert.That(WallFix.Fix(p).Changed, Is.False);
    }

    [Test]
    public void An_open_end_near_a_corner_joins_the_corner()
    {
        // A wall heading for the room's corner stops 10 cm short of it, a little off line.
        var p = Box(4, 3, W(4, -2, 4.04, -0.1));
        var fix = WallFix.Fix(p);
        Assert.That(fix.Gaps, Is.EqualTo(1));
        Assert.That(fix.Marks[0].At.DistanceTo(new Vec2(4, 0)), Is.LessThan(1e-9));
        Assert.That(fix.Project.Walls.Count(w => w.A.DistanceTo(new Vec2(4, 0)) < 1e-6 || w.B.DistanceTo(new Vec2(4, 0)) < 1e-6), Is.EqualTo(3));
    }

    [Test]
    public void Openings_stay_where_they_are_on_the_plan()
    {
        var bottom = W(0.1, 0, 4, 0);
        var door = Opening.CreateDefault(OpeningKind.Door, bottom.Id, 2.0);
        var p = WallGraph.Normalize(new Project
        {
            Walls = [bottom, W(4, 0, 4, 3), W(4, 3, 0, 3), W(0, 3, 0, 0.12)],
            Openings = [door],
        });
        var before = Centre(p, door.Id);

        var fix = WallFix.Fix(p);
        Assert.That(fix.Gaps, Is.EqualTo(1));
        Assert.That(Centre(fix.Project, door.Id).DistanceTo(before), Is.LessThan(1e-9));

        static Vec2 Centre(Project p, string id)
        {
            var o = p.Openings.Single(x => x.Id == id);
            return p.FindWall(o.WallId)!.PointAt(o.Offset);
        }
    }

    [Test]
    public void Several_problems_are_fixed_in_one_pass_and_described()
    {
        var p = Plan(
            W(0.1, 0, 6, 0), W(6, 0, 6, 4), W(6, 4, 0, 4), W(0, 4, 0, 0.12), // open corner
            W(3, 4, 3, 0.1),                                                 // partition short of the wall
            W(1, 3.97, 2.5, 3.97));                                          // drawn over the back wall
        var preview = WallFix.Fix(p);
        Assert.That(preview.Pending, Is.EqualTo("2 gaps and 1 overlap to fix"));
        Assert.That(preview.Done, Is.EqualTo("closed 2 gaps and merged 1 overlap"));
        Assert.That(Areas(preview.Project), Is.EqualTo(new[] { 12.0, 12.0 }));
        AssertSettled(preview);
    }
}
