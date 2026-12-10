using System.Collections.Immutable;
using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class TestFitTests
{
    private static readonly Lazy<(Project Base, IReadOnlyList<TestFitOption> Options)> Sample = new(() =>
    {
        var p = SampleProject.Create();
        return (p, TestFit.Generate(p, seed: 1));
    });

    /// <summary>
    /// The sample loft with a column beside a shorter sofa and a stair along the living room's south wall,
    /// its dining set, side table and lounge chair cleared away. Its bedroom has room only for small shifts.
    /// </summary>
    private static Project StairLoft()
    {
        string[] gone = ["i-armchair", "i-side", "i-vase", "i-art", "i-table", "i-chair-1", "i-chair-2", "i-chair-3", "i-chair-4", "i-pendant"];
        var p = SampleProject.Create();
        p = p with
        {
            Items = p.Items
                .Where(i => !gone.Contains(i.Id))
                .Select(i => i.Id == "i-sofa" ? i with { Width = 1.9, Position = new Vec2(2.6, 2.65) } : i)
                .ToImmutableArray(),
        };
        p = Edits.AddColumn(p, new Column("c-1", new Vec2(2.9, 1.6), 0.3, 0.3));
        return Edits.AddStair(p, new Stair("s-1", new Vec2(4.0, 4.65), 90, 0.9, 3.75, 16, 2.8));
    }

    [Test]
    public void The_sample_gets_options_that_move_furniture()
    {
        var (_, options) = Sample.Value;
        Assert.That(options, Has.Count.InRange(1, TestFit.OptionCount));
        Assert.That(options.Select(o => o.Letter), Is.EqualTo("ABC"[..options.Count].Select(c => c.ToString())));
        Assert.That(options.All(o => o.Moved.Count > 0));
    }

    [Test]
    public void Options_never_move_fixed_pieces_or_the_kitchen()
    {
        var (p, options) = Sample.Value;
        foreach (var o in options)
        {
            foreach (var before in p.Items.Where(i => i.Fixed || Furniture.Find(i.CatalogId)?.Category == "Kitchen & bath"))
            {
                Assert.That(o.Project.FindItem(before.Id), Is.EqualTo(before), $"{o.Letter}: {before.Id}");
            }
        }
    }

    [Test]
    public void Options_never_overlap_pieces_or_put_a_moved_piece_in_a_door()
    {
        foreach (var o in Sample.Value.Options)
        {
            var study = Study.For(o.Project);
            Assert.That(study.Overlaps, Is.Empty, $"{o.Letter}: " + string.Join(", ", study.Overlaps.Select(x => $"{x.A.Id}+{x.B.Id}")));
            // A room an option leaves as it was keeps what was there; nothing the generator moved lands in a swing.
            Assert.That(study.Doors.SelectMany(d => d.InSwing).Where(x => o.Moved.Contains(x.Id)), Is.Empty, o.Letter);
            Assert.That(study.Rooms.All(r => r.Reachable), o.Letter);
        }
    }

    [Test]
    public void Every_option_is_no_worse_than_the_current_layout_and_one_is_better()
    {
        var (p, options) = Sample.Value;
        var fix = Checks.For(p).Count(i => i.Severity == Severity.Fix);
        Assert.That(options.Select(o => o.Fix), Is.All.LessThanOrEqualTo(fix));
        Assert.That(options.Min(o => o.Fix), Is.LessThan(fix));
    }

    [Test]
    public void Options_are_ranked_by_what_is_left_to_fix()
    {
        var options = Sample.Value.Options;
        Assert.That(options.Select(o => o.Fix), Is.Ordered);
    }

    [Test]
    public void The_same_seed_gives_the_same_options()
    {
        var p = SampleProject.Create();
        var again = TestFit.Generate(p, seed: 1);
        var first = Sample.Value.Options;
        Assert.That(again.Count, Is.EqualTo(first.Count));
        for (var i = 0; i < first.Count; i++)
        {
            Assert.That(again[i].Project.Items, Is.EqualTo(first[i].Project.Items).AsCollection);
        }
    }

    [Test]
    public void Chairs_travel_with_their_table()
    {
        var (p, options) = Sample.Value;
        var table = p.FindItem("i-table")!;
        var chair = p.FindItem("i-chair-1")!;
        var local = (chair.Position - table.Position).Rotate(-table.RotationRadians);
        foreach (var o in options)
        {
            var t2 = o.Project.FindItem("i-table")!;
            var c2 = o.Project.FindItem("i-chair-1")!;
            var local2 = (c2.Position - t2.Position).Rotate(-t2.RotationRadians);
            Assert.That(local2.DistanceTo(local), Is.LessThan(1e-6), o.Letter);
        }
    }

    [Test]
    public void Options_read_as_different_plans_from_each_other_and_from_yours()
    {
        foreach (var (name, p) in new[] { ("sample", SampleProject.Create()), ("stair loft", StairLoft()) })
        {
            var issues = Checks.For(p);
            var fix = issues.Count(i => i.Severity == Severity.Fix);
            var review = issues.Count(i => i.Severity == Severity.Review);
            var options = TestFit.Generate(p, seed: 1);
            Assert.That(options, Is.Not.Empty, name);
            foreach (var o in options.Where(o => TestFit.LooksAlike(o.Project.Items, p.Items)))
            {
                // A card that looks like your plan is there because it checks better.
                Assert.That(o.Fix < fix || (o.Fix == fix && o.Review < review), $"{name} {o.Letter} looks like the current layout");
            }
            for (var i = 0; i < options.Count; i++)
            {
                for (var j = i + 1; j < options.Count; j++)
                {
                    Assert.That(TestFit.LooksAlike(options[i].Project.Items, options[j].Project.Items), Is.False, $"{name} {options[i].Letter}-{options[j].Letter}");
                }
            }
        }
    }

    [Test]
    public void A_nudge_does_not_count_as_a_move()
    {
        var p = StairLoft();
        foreach (var o in TestFit.Generate(p, seed: 1))
        {
            foreach (var id in o.Moved)
            {
                var before = p.FindItem(id)!;
                var after = o.Project.FindItem(id)!;
                Assert.That(after.Position.DistanceTo(before.Position) >= 0.02 || after.Rotation != before.Rotation, $"{o.Letter}: {id}");
            }
        }
    }
}
