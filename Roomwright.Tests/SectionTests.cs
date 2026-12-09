using NUnit.Framework;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class SectionTests
{
    /// <summary>Two 4 × 3 rooms side by side with a 1.2 m window (sill 0.9, head 2.1) in the north wall at x 6.</summary>
    private static Project TwoRooms()
    {
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(4, 3));
        p = Edits.AddRoomRectangle(p, new Vec2(4, 0), new Vec2(8, 3));
        var north = p.Walls.Single(w => Math.Abs(w.A.Y) < 1e-6 && Math.Abs(w.B.Y) < 1e-6 && Math.Min(w.A.X, w.B.X) > 3.9);
        var offset = Vec2.Dot(new Vec2(6, 0) - north.A, north.Direction);
        return Edits.AddOpening(p, new Opening("n-east", north.Id, OpeningKind.Window, offset, 1.2, 1.2, 0.9));
    }

    // A cut along y = 1.5 from east to west looks north, toward y = 0.
    private static readonly SectionLine LookingNorth = new(new Vec2(9, 1.5), new Vec2(-1, 1.5));

    [Test]
    public void The_kept_half_is_the_side_the_section_looks_into()
    {
        Assert.That(LookingNorth.Looking.Y, Is.EqualTo(-1).Within(1e-9));
        Assert.That(SectionCut.Side(LookingNorth, new Vec2(3, 0.5)), Is.GreaterThan(0));
        Assert.That(SectionCut.Side(LookingNorth, new Vec2(3, 2.5)), Is.LessThan(0));
        Assert.That(SectionCut.Side(LookingNorth with { Flip = true }, new Vec2(3, 2.5)), Is.GreaterThan(0));
    }

    [Test]
    public void Clipping_a_plan_polygon_keeps_the_part_in_front_of_the_cut()
    {
        Vec2[] square = [new(0, 0), new(2, 0), new(2, 2), new(0, 2)];
        var kept = SectionCut.Clip(square, new SectionLine(new Vec2(2, 1), new Vec2(0, 1)));
        Assert.That(kept, Is.Not.Null);
        Assert.That(Math.Abs(Polygon.SignedArea(kept!)), Is.EqualTo(2).Within(1e-9));
        Assert.That(kept!.Max(v => v.Y), Is.EqualTo(1).Within(1e-9));

        var behind = SectionCut.Clip(square, new SectionLine(new Vec2(5, -1), new Vec2(-5, -1)));
        Assert.That(behind, Is.Null, "a polygon wholly behind the cut is dropped");
    }

    [Test]
    public void Clipping_a_face_keeps_its_drawn_edges_and_draws_the_cut()
    {
        // A level face from z 0 to 2, edges 0 (z = 0) and 2 (z = 2) drawn; the cut at z 1 looks toward +z.
        Vec3[] face = [new(0, 1, 0), new(2, 1, 0), new(2, 1, 2), new(0, 1, 2)];
        var cut = new SectionLine(new Vec2(0, 1), new Vec2(2, 1));
        var clipped = SectionCut.Clip(face, 0b0101, cut);

        Assert.That(clipped, Is.Not.Null);
        var (points, edges) = clipped!.Value;
        Assert.That(points, Has.Length.EqualTo(4));
        Assert.That(points.All(p => p.Z >= 1 - 1e-9), Is.True);
        for (var i = 0; i < points.Length; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Length];
            var drawn = (edges & (1 << i)) != 0;
            var farEdge = Math.Abs(a.Z - 2) < 1e-9 && Math.Abs(b.Z - 2) < 1e-9;
            var cutEdge = Math.Abs(a.Z - 1) < 1e-9 && Math.Abs(b.Z - 1) < 1e-9;
            Assert.That(drawn, Is.EqualTo(farEdge || cutEdge), $"edge {i} from {a} to {b}");
        }

        Assert.That(SectionCut.Clip(face, 0xFF, new SectionLine(new Vec2(0, 3), new Vec2(2, 3))), Is.Null);
        Assert.That(SectionCut.Clip(face, 0b0101, new SectionLine(new Vec2(0, -1), new Vec2(2, -1)))!.Value.Edges, Is.EqualTo(0b0101),
            "a face wholly kept is unchanged");
    }

    [Test]
    public void The_cut_line_runs_through_a_polygon_in_spans()
    {
        var line = new SectionLine(new Vec2(-1, 1), new Vec2(9, 1));
        var rect = SectionCut.Spans(Polygon.Rectangle(0, 0, 4, 3), line);
        Assert.That(rect, Has.Count.EqualTo(1));
        Assert.That(rect[0].From, Is.EqualTo(1).Within(1e-9));
        Assert.That(rect[0].To, Is.EqualTo(5).Within(1e-9));

        // A U open to the north: the line at y 1 crosses both arms.
        Vec2[] u = [new(0, 0), new(1, 0), new(1, 2), new(3, 2), new(3, 0), new(4, 0), new(4, 3), new(0, 3)];
        var arms = SectionCut.Spans(u, line);
        Assert.That(arms, Has.Count.EqualTo(2));
        Assert.That(arms[0].To - arms[0].From, Is.EqualTo(1).Within(1e-9));
        Assert.That(arms[1].To - arms[1].From, Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void The_extent_runs_from_the_first_wall_face_to_the_last()
    {
        var p = TwoRooms();
        var t = p.DefaultWallThickness;
        var extent = SectionCut.Extent(p, LookingNorth);
        Assert.That(extent, Is.Not.Null);
        // Along the line from A at x 9 going west: the east face is at x 8 + t/2, the west face at −t/2.
        Assert.That(extent!.Value.From, Is.EqualTo(1 - t / 2).Within(1e-6));
        Assert.That(extent.Value.To, Is.EqualTo(9 + t / 2).Within(1e-6));

        Assert.That(SectionCut.Extent(p, new SectionLine(new Vec2(-1, 9), new Vec2(9, 9))), Is.Null);
    }

    [Test]
    public void Levels_are_the_floor_the_ceilings_and_the_windows_in_view()
    {
        var p = TwoRooms();
        var ceiling = PlanModel.For(p).Rooms[0].Info.CeilingHeight;

        var north = SectionCut.Levels(p, LookingNorth);
        Assert.That(north.Select(l => l.Name), Is.EqualTo(new[] { "Floor", "Sill", "Head", "Ceiling" }));
        Assert.That(north.Select(l => l.Height), Is.EqualTo(new[] { 0, 0.9, 2.1, ceiling }).Within(1e-9));

        // Looking south, the window is behind the cut.
        var south = SectionCut.Levels(p, LookingNorth with { Flip = true });
        Assert.That(south.Select(l => l.Name), Is.EqualTo(new[] { "Floor", "Ceiling" }));

        // A cut through the window itself dimensions it too.
        var through = SectionCut.Levels(p, new SectionLine(new Vec2(6, -1), new Vec2(6, 4)));
        Assert.That(through.Select(l => l.Name), Does.Contain("Sill").And.Contain("Head"));
    }
}
