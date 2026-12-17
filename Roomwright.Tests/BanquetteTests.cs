using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class BanquetteTests
{
    /// <summary>
    /// A 4 × 3 dining room with a door on its west wall, a 1.5 m banquette against the north wall, a table pushed
    /// against it with 5 cm over the seat, and <paramref name="chairs"/> chairs on the far side.
    /// </summary>
    private static Project Nook(int chairs)
    {
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(4, 3));
        p = p with { Rooms = [p.Rooms[0] with { Name = "Dining", Uses = RoomUses.Dining }] };
        var west = p.Walls.Single(w => Math.Abs(w.A.X) < 1e-6 && Math.Abs(w.B.X) < 1e-6);
        p = Edits.AddOpening(p, new Opening("d-front", west.Id, OpeningKind.Door, 2.2, 0.9, 2.05, 0, SwingToNormalSide: true));
        p = Edits.AddItem(p, new Item("i-bench", "banquette", new Vec2(2, 0.4), 0, 1.5, 0.55, 0.9));
        p = Edits.AddItem(p, new Item("i-table", "dining-table", new Vec2(2, 0.4 + 0.275 + 0.4 - 0.05), 0, 1.4, 0.8, 0.75));
        for (var i = 0; i < chairs; i++)
        {
            p = Edits.AddItem(p, new Item($"i-chair-{i}", "dining-chair", new Vec2(1.6 + 0.8 * i, 1.65), 180, 0.46, 0.52, 0.82));
        }
        return p;
    }

    [Test]
    public void A_banquette_seats_one_per_60_cm()
    {
        Assert.That(Furniture.BanquetteSeats(1.5), Is.EqualTo(2));
        Assert.That(Furniture.BanquetteSeats(1.8), Is.EqualTo(3));
        Assert.That(Furniture.BanquetteSeats(0.5), Is.EqualTo(1));
    }

    [Test]
    public void Its_seats_count_toward_the_brief()
    {
        Assert.That(Checks.For(Nook(2)).Any(i => i.Key == "brief:dining"), Is.False, "2 on the bench and 2 chairs seat 4");
        var short1 = Checks.For(Nook(1)).Single(i => i.Key == "brief:dining");
        Assert.That(short1.Figure, Is.EqualTo("3 of 4"));
    }

    [Test]
    public void A_table_pushed_against_it_is_not_an_overlap_or_a_tight_pull_out()
    {
        var p = Nook(2);
        Assert.That(Study.For(p).Overlaps.Where(o => o.A.Id == "i-bench" || o.B.Id == "i-bench"), Is.Empty);
        Assert.That(Checks.For(p).Where(i => i.Key.StartsWith("clear:") && i.Key.Contains("i-bench")), Is.Empty);
    }

    [Test]
    public void The_table_side_along_the_bench_needs_no_chair_pull_out()
    {
        var zones = Study.For(Nook(2)).Zones.Where(z => z.Item.Id == "i-table").Select(z => z.Side).ToList();
        Assert.That(zones, Is.EqualTo(new[] { "front" }), "the chairs' side keeps its pull-out; the bench side has none");
        Assert.That(Checks.For(Nook(2)).Where(i => i.Key.StartsWith("clear:i-table")), Is.Empty);
    }

    [Test]
    public void A_bench_at_one_corner_of_a_side_does_not_excuse_the_rest()
    {
        var p = Nook(2);
        p = p with { Items = [.. p.Items.Select(i => i.Id == "i-bench" ? i with { Position = new Vec2(1.45, 0.4), Width = 0.6 } : i)] };
        Assert.That(Study.For(p).Zones.Count(z => z.Item.Id == "i-table"), Is.EqualTo(2), "the bench covers 45 cm of the 1.4 m side");
    }
}
