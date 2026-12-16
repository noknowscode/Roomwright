using System.Collections.Immutable;
using NUnit.Framework;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Tests;

public class PlanTests
{
    private static Wall W(double ax, double ay, double bx, double by, string? id = null) =>
        new(id ?? Ids.New("w"), new Vec2(ax, ay), new Vec2(bx, by), 0.1, 2.7);

    private static Project Box(double x0, double y0, double x1, double y1) => new()
    {
        Walls = [W(x0, y0, x1, y0), W(x1, y0, x1, y1), W(x1, y1, x0, y1), W(x0, y1, x0, y0)],
    };

    [Test]
    public void Polygon_area_and_containment_work_for_concave_shapes()
    {
        Vec2[] l = [new(0, 0), new(4, 0), new(4, 2), new(2, 2), new(2, 4), new(0, 4)];
        Assert.That(Polygon.SignedArea(l), Is.EqualTo(12).Within(1e-9));
        Assert.That(Polygon.Contains(l, new Vec2(1, 3)), Is.True);
        Assert.That(Polygon.Contains(l, new Vec2(3, 3)), Is.False);
        Assert.That(Polygon.Contains(l, Polygon.InteriorPoint(l)), Is.True);
    }

    [Test]
    public void A_closed_rectangle_of_walls_is_one_room()
    {
        var p = WallGraph.Normalize(Box(0, 0, 4, 3));
        Assert.That(p.Rooms, Has.Length.EqualTo(1));
        var plan = PlanModel.For(p);
        Assert.That(plan.Rooms[0].Area, Is.EqualTo(12).Within(1e-6));
        Assert.That(plan.Rooms[0].FloorArea, Is.LessThan(12));
    }

    [Test]
    public void A_wall_ending_on_another_splits_it_and_makes_two_rooms()
    {
        var p = Box(0, 0, 6, 4);
        p = p with { Walls = p.Walls.Add(W(3, 0, 3, 4)) };
        p = WallGraph.Normalize(p);
        Assert.That(p.Walls, Has.Length.EqualTo(7), "top and bottom walls split at the T-junctions");
        Assert.That(p.Rooms, Has.Length.EqualTo(2));
        Assert.That(PlanModel.For(p).Rooms.Select(r => r.Area), Is.All.EqualTo(12).Within(1e-6));
    }

    [Test]
    public void Crossing_walls_split_each_other()
    {
        var p = new Project { Walls = [W(0, 1, 4, 1), W(2, -1, 2, 3)] };
        p = WallGraph.Normalize(p);
        Assert.That(p.Walls, Has.Length.EqualTo(4));
        Assert.That(p.Rooms, Is.Empty, "a cross bounds no room");
    }

    [Test]
    public void Dangling_walls_do_not_create_rooms()
    {
        var p = Box(0, 0, 4, 4);
        p = p with { Walls = p.Walls.Add(W(2, 2, 3, 3)) };
        p = WallGraph.Normalize(p);
        Assert.That(p.Rooms, Has.Length.EqualTo(1));
    }

    [Test]
    public void Room_identity_survives_moving_a_wall()
    {
        var p = WallGraph.Normalize(Box(0, 0, 4, 3));
        var room = p.Rooms[0] with { Name = "Studio" };
        p = p.ReplaceRoom(room);
        var east = p.Walls.Single(w => Math.Abs(w.A.X - 4) < 1e-9 && Math.Abs(w.B.X - 4) < 1e-9);
        var moved = p.Walls.Select(w => w with
        {
            A = Math.Abs(w.A.X - 4) < 1e-9 ? w.A with { X = 5 } : w.A,
            B = Math.Abs(w.B.X - 4) < 1e-9 ? w.B with { X = 5 } : w.B,
        }).ToImmutableArray();
        var next = WallGraph.Normalize(p with { Walls = moved });
        Assert.That(next.Rooms, Has.Length.EqualTo(1));
        Assert.That(next.Rooms[0].Id, Is.EqualTo(room.Id));
        Assert.That(next.Rooms[0].Name, Is.EqualTo("Studio"));
        Assert.That(east, Is.Not.Null);
    }

    [Test]
    public void Openings_follow_the_piece_that_holds_them_after_a_split()
    {
        var bottom = W(0, 0, 6, 0, "bottom");
        var p = new Project
        {
            Walls = [bottom, W(6, 0, 6, 4), W(6, 4, 0, 4), W(0, 4, 0, 0)],
            Openings = [new Opening("win", "bottom", OpeningKind.Window, 4.5, 1.0, 1.2, 0.9)],
        };
        p = p with { Walls = p.Walls.Add(W(3, 0, 3, 4)) };
        p = WallGraph.Normalize(p);
        var o = p.Openings.Single();
        var wall = p.FindWall(o.WallId)!;
        Assert.That(wall.A.X, Is.EqualTo(3).Within(1e-9));
        Assert.That(o.Offset, Is.EqualTo(1.5).Within(1e-9));
    }

    [Test]
    public void Mitred_corner_meets_at_the_outer_corner()
    {
        var p = Box(0, 0, 4, 3);
        var fp = WallFootprints.Compute(p.Walls);
        var all = fp.Values.SelectMany(q => q).ToList();
        // Outer corner of the (0,0) junction sits half a thickness out on both axes.
        Assert.That(all.Any(v => v.DistanceTo(new Vec2(-0.05, -0.05)) < 1e-9), Is.True);
        Assert.That(all.Any(v => v.DistanceTo(new Vec2(0.05, 0.05)) < 1e-9), Is.True);
        Assert.That(fp.Values.All(q => Polygon.IsConvex(q)), Is.True);
    }

    [Test]
    public void History_commits_undoes_and_clears_redo_on_new_commit()
    {
        var a = new Project { Name = "a" };
        var b = a with { Name = "b" };
        var c = a with { Name = "c" };
        var h = new History(a);
        h.Commit(b, "Rename");
        Assert.That(h.UndoLabel, Is.EqualTo("Rename"));
        Assert.That(h.Undo(), Is.EqualTo("Rename"));
        Assert.That(h.Current, Is.SameAs(a));
        Assert.That(h.CanRedo, Is.True);
        h.Commit(c, "Other");
        Assert.That(h.CanRedo, Is.False);
        Assert.That(h.Current.Name, Is.EqualTo("c"));
        Assert.That(h.Commit(h.Current, "noop"), Is.False);
    }

    [Test]
    public void Snapping_prefers_wall_ends_over_the_grid()
    {
        var walls = new[] { W(0, 0, 3, 0) };
        var s = Snapper.SnapPoint(new Vec2(3.04, 0.03), null, walls, [], new SnapSettings(), 0.1, 0.1);
        Assert.That(s.Kind, Is.EqualTo(SnapKind.Endpoint));
        Assert.That(s.Point, Is.EqualTo(new Vec2(3, 0)));
    }

    [Test]
    public void Drawing_snaps_to_15_degree_rays_and_grid_lengths()
    {
        var s = Snapper.SnapPoint(new Vec2(2.03, 0.04), new Vec2(0, 0), [], [], new SnapSettings(Guides: false), 0.05, 0.1);
        Assert.That(s.Kind, Is.EqualTo(SnapKind.Angle));
        Assert.That(s.Point.Y, Is.EqualTo(0).Within(1e-9));
        Assert.That(s.Point.X, Is.EqualTo(2.0).Within(1e-9));
        Assert.That(s.AngleDegrees, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void Wall_hugging_items_turn_their_back_to_the_wall()
    {
        var p = WallGraph.Normalize(Box(0, 0, 4, 3));
        var plan = PlanModel.For(p);
        var sofa = new Item("s", "sofa", new Vec2(2, 0.6), 37, 2.0, 0.9, 0.8);
        var snap = Snapper.SnapItem(sofa, true, plan, [], new SnapSettings(), 0.1);
        Assert.That(snap.Face, Is.Not.Null);
        Assert.That(snap.Item.Rotation, Is.EqualTo(0).Within(1e-6), "front faces into the room (+Y)");
        Assert.That(snap.Item.Position.Y, Is.EqualTo(0.05 + 0.45 + 0.004).Within(1e-6));
        Assert.That(snap.OverlapsWall, Is.False);
    }
}

public class UnitsTests
{
    [TestCase("3.4", 3.4)]
    [TestCase("3.4 m", 3.4)]
    [TestCase("340", 3.4)]
    [TestCase("340cm", 3.4)]
    [TestCase("3400 mm", 3.4)]
    [TestCase("10'", 3.048)]
    [TestCase("10' 6\"", 3.2004)]
    [TestCase("12in", 0.3048)]
    [TestCase("2,5", 2.5)]
    public void ParsesLengths(string text, double expected)
    {
        Assert.That(Roomwright.Core.Editing.Units.TryParseLength(text, UnitSystem.Metres, out var m), Is.True);
        Assert.That(m, Is.EqualTo(expected).Within(1e-6));
    }

    [TestCase("")]
    [TestCase("abc")]
    [TestCase("-2")]
    [TestCase("0")]
    public void RejectsBadLengths(string text) =>
        Assert.That(Roomwright.Core.Editing.Units.TryParseLength(text, UnitSystem.Metres, out _), Is.False);
}

public class EditsTests
{
    private static Project Blank() => Roomwright.Core.Samples.SampleProject.CreateBlank("Test");

    [Test]
    public void RoomRectangleMakesOneRoom()
    {
        var p = Edits.AddRoomRectangle(Blank(), new Vec2(0, 0), new Vec2(4, 3));
        Assert.That(p.Walls, Has.Length.EqualTo(4));
        Assert.That(PlanModel.For(p).Rooms, Has.Count.EqualTo(1));
    }

    [Test]
    public void MovingAWallStretchesItsNeighbours()
    {
        var p = Edits.AddRoomRectangle(Blank(), new Vec2(0, 0), new Vec2(4, 3));
        var east = p.Walls.Single(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6);
        var roomId = p.Rooms[0].Id;
        var moved = Edits.MoveWall(p, east.Id, new Vec2(1, 0));
        var room = PlanModel.For(moved).Rooms.Single();
        Assert.That(room.Area, Is.EqualTo(15).Within(1e-6));
        Assert.That(room.Info.Id, Is.EqualTo(roomId), "room identity survives the edit");
    }

    [Test]
    public void SettingWallLengthMovesItsEnd()
    {
        var p = Edits.AddWallChain(Blank(), [new Vec2(0, 0), new Vec2(2, 0)], closed: false);
        var w = p.Walls.Single();
        var next = Edits.SetWallLength(p, w.Id, 3.25);
        Assert.That(next.Walls.Single().Length, Is.EqualTo(3.25).Within(1e-9));
    }

    [Test]
    public void DeletingARoomKeepsSharedWalls()
    {
        var p = Edits.AddRoomRectangle(Blank(), new Vec2(0, 0), new Vec2(4, 3));
        p = Edits.AddRoomRectangle(p, new Vec2(4, 0), new Vec2(7, 3));
        Assert.That(PlanModel.For(p).Rooms, Has.Count.EqualTo(2));
        var west = PlanModel.For(p).Rooms.First(r => r.LabelPoint.X < 4).Info.Id;
        var after = Edits.DeleteRoom(p, west);
        Assert.That(PlanModel.For(after).Rooms, Has.Count.EqualTo(1));
        Assert.That(after.Walls.Any(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6), Is.True);
    }

    [Test]
    public void DuplicateCopiesFinishes()
    {
        var p = Roomwright.Core.Samples.SampleProject.Create();
        var sofa = p.FindItem("i-sofa")!;
        p = Edits.SetFinish(p, Scheme.ItemSlotKey(sofa.Id, "fabric"), "velvet-rust");
        var (next, copy) = Edits.DuplicateItem(p, sofa.Id);
        Assert.That(next.Items, Has.Length.EqualTo(p.Items.Length + 1));
        Assert.That(next.ActiveScheme.Finish(Scheme.ItemSlotKey(copy.Id, "fabric")), Is.EqualTo("velvet-rust"));
        Assert.That(Edits.DeleteItem(next, copy.Id).ActiveScheme.Finish(Scheme.ItemSlotKey(copy.Id, "fabric")), Is.Null);
    }

    [Test]
    public void Sample_board_keys_the_schemes_finishes()
    {
        var p = Roomwright.Core.Samples.SampleProject.Create();
        var board = SampleBoard.For(p);

        // Floors and walls lead, as large samples, then the chips; every code is unique.
        Assert.That(board.TakeWhile(s => s.Large).Count(), Is.GreaterThanOrEqualTo(4));
        Assert.That(board.SkipWhile(s => s.Large).All(s => !s.Large), Is.True);
        Assert.That(board.Select(s => s.Code).Distinct().Count(), Is.EqualTo(board.Count));
        Assert.That(board[0].Code, Is.EqualTo("FL-01"));

        // Oak planks run through the living room and the bedroom: one sample, both rooms named.
        var oak = board.Single(s => s.MaterialId == "oak-planks");
        Assert.That(oak.Where, Does.StartWith("Floors · "));
        Assert.That(oak.Where, Does.Contain(p.FindRoom("r-living")!.Name).And.Contain(p.FindRoom("r-bed")!.Name));

        // A finish that is no longer used leaves the board.
        var retiled = Edits.SetFinish(p, Scheme.RoomFloorKey("r-bath"), "oak-planks");
        Assert.That(SampleBoard.For(retiled).Any(s => s.MaterialId == "marble-tile"), Is.False);
    }
}
