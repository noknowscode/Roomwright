using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class ApplianceTests
{
    private static readonly string[] Ids = ["dishwasher", "range", "range-hood", "otr-microwave", "washer", "dryer"];

    private static List<Part> Solids(string id)
    {
        var def = Furniture.Get(id);
        return def.Build(def.Width, def.Depth, def.Height).Where(p => !p.IsMark).ToList();
    }

    [Test]
    public void The_appliances_are_in_the_kitchen_library_where_they_are_installed()
    {
        foreach (var id in Ids)
        {
            var def = Furniture.Get(id);
            Assert.That((def.Category, def.HugsWall), Is.EqualTo(("Kitchen & bath", true)), id);
        }
        Assert.That(Furniture.Get("range-hood").Placement, Is.EqualTo(Placement.Wall));
        Assert.That(Furniture.Get("otr-microwave").Placement, Is.EqualTo(Placement.Wall));
        Assert.That(Furniture.Get("range-hood").DefaultElevation, Is.GreaterThan(Furniture.Get("otr-microwave").DefaultElevation), "a hood hangs higher than a microwave");
        Assert.That(Furniture.Get("dishwasher").Height, Is.EqualTo(Furniture.Get("kitchen-run").Height), "under the same worktop");
    }

    [Test]
    public void Every_appliance_stays_inside_its_footprint()
    {
        // The dishwasher's handle stands proud like the cabinet pulls beside it; the rest keep within their depth.
        foreach (var id in Ids.Where(i => i != "dishwasher"))
        {
            var def = Furniture.Get(id);
            foreach (var p in Solids(id))
            {
                Assert.That(p.Min.X >= -def.Width / 2 - 1e-9 && p.Max.X <= def.Width / 2 + 1e-9, Is.True, $"{id}: {p.Min}–{p.Max} across");
                Assert.That(p.Min.Z >= -def.Depth / 2 - 1e-9 && p.Max.Z <= def.Depth / 2 + 1e-9, Is.True, $"{id}: {p.Min}–{p.Max} deep");
                Assert.That(p.Min.Y, Is.GreaterThanOrEqualTo(-1e-9), id);
            }
        }
    }

    [Test]
    public void The_range_has_four_burners_its_cooktop_at_counter_height_and_five_knobs_facing_the_cook()
    {
        var def = Furniture.Get("range");
        var solids = Solids("range");
        var burners = solids.Where(p => p.Kind == PartKind.Cylinder && p.Slot == "grates" && p.Radius >= 0.04).ToList();
        var knobs = solids.Where(p => p.Kind == PartKind.Box && p.Slot == "grates" && p.Max.Y < 0.9).ToList();
        Assert.That((burners.Count, knobs.Count), Is.EqualTo((4, 5)));
        Assert.That(burners.Min(p => p.Min.Y), Is.EqualTo(Furniture.Get("kitchen-run").Height).Within(0.02), "the cooktop meets the worktops either side");
        Assert.That(knobs.Min(p => p.Min.Z), Is.GreaterThan(burners.Max(p => p.Max.Z)), "the knobs are on the front, ahead of the burners");
        Assert.That(solids.Max(p => p.Max.Y), Is.EqualTo(def.Height).Within(1e-9), "the backguard is the top");
    }

    [Test]
    public void The_dishwasher_is_spaced_fitted_and_resized_like_the_sink_run()
    {
        Assert.That(Furniture.BaseOf("dishwasher"), Is.EqualTo("kitchen-run"));
        Assert.That(Clearances.For("dishwasher"), Is.EqualTo(Clearances.For("kitchen-run")));
        Assert.That(Furniture.IsFitted("dishwasher") && Furniture.IsFitted("range"), Is.True);
        Assert.That(Snapper.ModuleFor("dishwasher", UnitSystem.Metres), Is.EqualTo(0.15));
        Assert.That(Clearances.For("range")!.Front, Is.EqualTo(1.0));
        Assert.That(Clearances.For("washer")!.Front, Is.EqualTo(0.9));
        Assert.That(Clearances.For("dryer"), Is.EqualTo(Clearances.For("washer")));
    }

    [Test]
    public void A_range_beside_a_sink_counter_is_the_kitchen_cooktop()
    {
        var sample = SampleProject.Create();
        var run = sample.Items.Single(i => i.CatalogId == "kitchen-run");
        var sinkOnly = sample.ReplaceItem(run with { CatalogId = "sink-counter", Width = 1.2 });
        Assert.That(Checks.For(sinkOnly).Any(i => i.Key.StartsWith("brief:cooktop:")), Is.True);

        var range = new Item("i-range", "range", run.Position + new Vec2(0.98, 0), run.Rotation, 0.76, 0.66, 1.12, Fixed: true);
        var withRange = sinkOnly with { Items = sinkOnly.Items.Add(range) };
        Assert.That(Checks.For(withRange).Any(i => i.Key.StartsWith("brief:cooktop:")), Is.False);
    }

    [Test]
    public void The_washer_and_dryer_differ_where_the_real_ones_do()
    {
        var washer = Solids("washer");
        var dryer = Solids("dryer");
        // The washer's detergent drawer is one more solid on the control panel.
        Assert.That(washer.Count, Is.EqualTo(dryer.Count + 1));
        // Both doors carry a porthole: three closed circles on the bezel.
        foreach (var id in new[] { "washer", "dryer" })
        {
            var def = Furniture.Get(id);
            var parts = def.Build(def.Width, def.Depth, def.Height);
            var bezel = parts.FindIndex(p => p.Kind == PartKind.Box && p.Slot == "metal" && p.Max.X - p.Min.X > def.Width * 0.5);
            var rings = parts.Skip(bezel + 1).TakeWhile(p => p.IsMark).ToList();
            Assert.That(rings, Has.Count.EqualTo(3 * 32), id);
        }
    }

    [Test]
    public void A_circle_mark_is_closed_and_lies_on_its_face()
    {
        var r = new Rig().Box(-0.5, 0.5, 0, 1, -0.2, 0.2, "body").Circle(Face.Front, 0.1, 0.5, 0.3, 12);
        var lines = r.Parts.Skip(1).ToList();
        Assert.That(lines, Has.Count.EqualTo(12));
        for (var i = 0; i < lines.Count; i++)
        {
            Assert.That((lines[i].Max - lines[(i + 1) % lines.Count].Min).Length, Is.LessThan(1e-9), "each segment ends where the next begins");
            Assert.That(lines[i].Min.Z, Is.EqualTo(0.2));
            Assert.That((new Vec2(lines[i].Min.X, lines[i].Min.Y) - new Vec2(0.1, 0.5)).Length, Is.EqualTo(0.3).Within(1e-9));
        }
    }
}
