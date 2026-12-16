using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class CounterTests
{
    [Test]
    public void Plain_counters_come_in_five_widths_with_nothing_on_the_worktop()
    {
        foreach (var cm in new[] { 60, 90, 120, 180, 240 })
        {
            var def = Furniture.Get($"counter-{cm}");
            Assert.That(def.Name, Is.EqualTo("Counter"));
            Assert.That(def.Width, Is.EqualTo(cm / 100.0).Within(1e-9));
            Assert.That((def.HugsWall, def.IsSurface, def.Category), Is.EqualTo((true, true, "Kitchen & bath")));

            // Only the upstand rises above the worktop: no sink rim, tap, burners or knobs.
            var raised = def.Build(def.Width, def.Depth, def.Height).Where(p => !p.IsMark && p.Max.Y > def.Height + 1e-6 && p.Slot != "counter");
            Assert.That(raised, Is.Empty, $"counter-{cm}");
        }
    }

    [Test]
    public void The_run_with_a_sink_keeps_its_id_and_is_named_for_what_it_holds()
    {
        var run = Furniture.Get("kitchen-run");
        Assert.That(run.Name, Is.EqualTo("Sink & stove"));
        var onTop = run.Build(run.Width, run.Depth, run.Height).Where(p => !p.IsMark && p.Slot == "metal" && p.Min.Y >= run.Height - 1e-6);
        Assert.That(onTop, Is.Not.Empty, "the sink and hob sit on its worktop");
    }

    [Test]
    public void A_plain_counter_needs_the_same_work_aisle_as_the_sink_run() =>
        Assert.That(Clearances.For("counter-120"), Is.EqualTo(Clearances.For("kitchen-run")));

    [Test]
    public void Every_style_finishes_a_plain_counter_like_the_sink_run()
    {
        var run = Furniture.Get("kitchen-run");
        foreach (var style in InteriorStyles.All)
        {
            foreach (var slot in run.Slots)
            {
                Assert.That(style.ForSlot("counter-180", slot.Name, slot.DefaultMaterial), Is.EqualTo(style.ForSlot("kitchen-run", slot.Name, slot.DefaultMaterial)), $"{style.Id} {slot.Name}");
            }
        }
    }

    [Test]
    public void A_kitchen_with_only_plain_counters_is_told_it_has_no_sink()
    {
        var sample = SampleProject.Create();
        var run = sample.Items.Single(i => i.CatalogId == "kitchen-run");
        var plain = sample.ReplaceItem(run with { CatalogId = "counter-240" });

        Assert.That(Checks.For(sample).Any(i => i.Key.StartsWith("brief:counter:")), Is.False);
        var issue = Checks.For(plain).Single(i => i.Key.StartsWith("brief:counter:"));
        Assert.That(issue.Title, Does.EndWith("has no sink"));

        var bare = sample with { Items = sample.Items.Remove(run) };
        Assert.That(Checks.For(bare).Single(i => i.Key.StartsWith("brief:counter:")).Title, Does.EndWith("has no counter or sink"));
    }
}
