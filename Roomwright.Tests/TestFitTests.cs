using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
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
}
