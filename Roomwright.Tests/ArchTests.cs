using NUnit.Framework;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class ArchTests
{
    /// <summary>Two 4 × 3 rooms side by side, the wall between them at x = 4 holding <paramref name="opening"/>.</summary>
    private static Project TwoRooms(Func<string, Opening> opening)
    {
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(4, 3));
        p = Edits.AddRoomRectangle(p, new Vec2(4, 0), new Vec2(8, 3));
        var shared = p.Walls.First(w => Math.Abs(w.A.X - 4) < 1e-6 && Math.Abs(w.B.X - 4) < 1e-6);
        return Edits.AddOpening(p, opening(shared.Id));
    }

    private static Opening Passage(string wallId, OpeningHead head) => new("p-arch", wallId, OpeningKind.Passage, 1.5, 1.0, 2.2, 0, Head: head);

    private static Opening Door(string wallId) => new("d-arch", wallId, OpeningKind.Door, 1.5, 0.9, 2.13, 0, Head: OpeningHead.Round);

    [Test]
    public void The_head_round_trips_and_older_files_load_square()
    {
        var p = TwoRooms(w => Passage(w, OpeningHead.Round));
        var json = ProjectJson.Serialize(p);
        Assert.That(json, Does.Contain("\"head\": \"Round\""));
        Assert.That(ProjectJson.Deserialize(json).FindOpening("p-arch")!.Head, Is.EqualTo(OpeningHead.Round));

        var old = json.Replace(",\n      \"head\": \"Round\"", "");
        Assert.That(old, Does.Not.Contain("\"head\""));
        Assert.That(ProjectJson.Deserialize(old).FindOpening("p-arch")!.Head, Is.EqualTo(OpeningHead.Square));
    }

    [Test]
    public void A_round_arch_is_a_semicircle_and_a_segmental_one_a_3_4_5_arc()
    {
        var round = ArchShape.Of(new Opening("p", "w", OpeningKind.Passage, 2, 0.9, 2.1, 0, Head: OpeningHead.Round))!;
        Assert.That((round.Spring, round.Crown, round.Radius, round.StartAngle), Is.EqualTo((1.65, 2.1, 0.45, 0.0)).Within(1e-9));
        Assert.That(round.SoffitAt(0), Is.EqualTo(1.65).Within(1e-9));
        Assert.That(round.SoffitAt(0.45), Is.EqualTo(2.1).Within(1e-9));

        var segmental = ArchShape.Of(new Opening("p", "w", OpeningKind.Passage, 2, 1.2, 2.1, 0, Head: OpeningHead.Segmental))!;
        Assert.That(segmental.Rise, Is.EqualTo(0.2).Within(1e-9));
        Assert.That(segmental.Radius, Is.EqualTo(1.0).Within(1e-9));
        Assert.That(segmental.StartAngle, Is.EqualTo(Math.Asin(0.8)).Within(1e-9));
        Assert.That(segmental.SoffitAt(0), Is.EqualTo(1.9).Within(1e-9));
        Assert.That(segmental.SoffitAt(1.2), Is.EqualTo(1.9).Within(1e-9));

        Assert.That(ArchShape.Of(new Opening("n", "w", OpeningKind.Window, 2, 1.2, 1.4, 0.9, Head: OpeningHead.Round)), Is.Null, "windows stay square");
        Assert.That(ArchShape.Of(new Opening("p", "w", OpeningKind.Passage, 2, 1.2, 2.1, 0)), Is.Null);
        // A wide, low opening keeps its springing above the floor.
        var low = ArchShape.Of(new Opening("p", "w", OpeningKind.Passage, 2, 3, 1.0, 0, Head: OpeningHead.Round))!;
        Assert.That(low.Spring, Is.EqualTo(0.1).Within(1e-9));
    }

    [Test]
    public void An_arched_passage_is_called_an_archway()
    {
        Assert.That(new Opening("p", "w", OpeningKind.Passage, 2, 1, 2.2, 0, Head: OpeningHead.Round).DisplayName, Is.EqualTo("Archway"));
        Assert.That(new Opening("d", "w", OpeningKind.Door, 2, 1, 2.2, 0, Head: OpeningHead.Segmental).DisplayName, Is.EqualTo("Arched door"));
        Assert.That(new Opening("p", "w", OpeningKind.Passage, 2, 1, 2.2, 0).DisplayName, Is.EqualTo("Passage"));
    }

    [TestCase(OpeningHead.Round)]
    [TestCase(OpeningHead.Segmental)]
    public void The_wall_over_an_arch_follows_it_without_hanging_into_it(OpeningHead head)
    {
        var p = TwoRooms(w => Passage(w, head));
        var o = p.FindOpening("p-arch")!;
        var wall = p.FindWall(o.WallId)!;
        var arch = ArchShape.Of(o)!;
        var start = o.Offset - o.Width / 2;
        var scene = SceneBuilder.Build(p);
        var covered = 0.0;
        foreach (var prim in scene.Prims.OfType<PrismPrim>().Where(pr => pr.Surface.Kind == SurfaceKind.Wall))
        {
            var along = prim.Polygon.Select(v => Vec2.Dot(v - wall.A, wall.Direction) - start).ToArray();
            var (x0, x1) = (along.Min(), along.Max());
            if (x0 < -1e-6 || x1 > o.Width + 1e-6 || Vec2.Dot(prim.Polygon[0] - wall.A, wall.Normal) is > 0.2 or < -0.2)
            {
                continue;
            }
            var lowest = Math.Min(arch.SoffitAt(x0), arch.SoffitAt(x1));
            Assert.That(prim.Y0, Is.GreaterThanOrEqualTo(Math.Max(arch.SoffitAt(x0), arch.SoffitAt(x1)) - 1e-9), $"strip {x0:F3}–{x1:F3} hangs into the arch");
            Assert.That(prim.Y0 - lowest, Is.LessThanOrEqualTo(Fabric.ArchStep + 1e-9), $"strip {x0:F3}–{x1:F3} steps more than the trim covers");
            Assert.That(prim.UndersideHidden, Is.True, $"strip {x0:F3}–{x1:F3} would draw its underside behind the lining");
            covered += x1 - x0;
        }
        Assert.That(covered, Is.EqualTo(o.Width).Within(1e-6), "strips span the opening");
    }

    [Test]
    public void An_arched_door_trims_its_head_with_chained_boxes_whose_marks_lie_on_them()
    {
        var p = TwoRooms(Door);
        var scene = SceneBuilder.Build(p);
        var boxes = scene.Prims.OfType<BoxPrim>().Where(b => b.Surface.Entity >= 0 && scene.Entities[b.Surface.Entity] is { Kind: EntityKind.Opening, Id: "d-arch" }).ToList();
        // Lining, stops, an architrave on each face and the leaf's top rail.
        Assert.That(boxes.Count(b => !b.JoinStart), Is.EqualTo(5));
        Assert.That(boxes.Count(b => !b.JoinEnd), Is.EqualTo(5));
        foreach (var box in boxes)
        {
            foreach (var m in box.Marks ?? [])
            {
                Assert.That(FabricTests.OffSurface(box, Vec3.Lerp(m.A, m.B, 0.5)), Is.LessThan(0.0015));
            }
        }
        Assert.That(boxes.Sum(b => b.Marks?.Count ?? 0), Is.GreaterThan(0), "the architraves' reeds run round the arch");
    }
}
