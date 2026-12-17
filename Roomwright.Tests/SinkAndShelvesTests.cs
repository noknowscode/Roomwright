using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class SinkAndShelvesTests
{
    private static List<Part> Solids(FurnitureDef def, double? width = null) =>
        def.Build(width ?? def.Width, def.Depth, def.Height).Where(p => !p.IsMark).ToList();

    /// <summary>The bowl's outside: the box round its walls and floor.</summary>
    private static (Vec3 Min, Vec3 Max) Bowl(List<Part> solids)
    {
        var bowl = solids.Where(p => p.Slot == "bowl").ToList();
        return (new Vec3(bowl.Min(p => p.Min.X), bowl.Min(p => p.Min.Y), bowl.Min(p => p.Min.Z)),
            new Vec3(bowl.Max(p => p.Max.X), bowl.Max(p => p.Max.Y), bowl.Max(p => p.Max.Z)));
    }

    [Test]
    public void The_farmhouse_sink_fits_and_spaces_like_the_sink_run()
    {
        var def = Furniture.Get("farmhouse-sink");
        Assert.That((def.Category, def.HugsWall, def.IsSurface), Is.EqualTo(("Kitchen & bath", true, true)));
        Assert.That(Furniture.BaseOf("farmhouse-sink"), Is.EqualTo("kitchen-run"));
        Assert.That(Furniture.IsFitted("farmhouse-sink"), Is.True);
        Assert.That(Clearances.For("farmhouse-sink"), Is.EqualTo(Clearances.For("kitchen-run")));
        Assert.That(Snapper.ModuleFor("farmhouse-sink", UnitSystem.Metres), Is.EqualTo(0.15));
    }

    [Test]
    public void Its_apron_stands_proud_of_the_doors_and_the_worktop_is_cut_round_the_bowl()
    {
        var def = Furniture.Get("farmhouse-sink");
        var solids = Solids(def);
        var bowl = Bowl(solids);
        Assert.That(bowl.Max.X - bowl.Min.X, Is.EqualTo(0.84).Within(1e-6));
        var floor = solids.Where(p => p.Slot == "bowl").Min(p => p.Max.Y);
        Assert.That(bowl.Max.Y - floor, Is.GreaterThan(0.15), "a hollow bowl");
        Assert.That(bowl.Max.Z, Is.GreaterThan(solids.Where(p => p.Slot == "cabinets").Max(p => p.Max.Z)), "the apron is proud of the doors");
        Assert.That(bowl.Max.Z, Is.LessThanOrEqualTo(def.Depth / 2), "and behind the worktop's nose");

        var worktop = solids.Where(p => p.Slot == "counter" && p.Max.Y <= def.Height + 1e-6).ToList();
        Assert.That(worktop, Has.Count.EqualTo(3));
        foreach (var top in worktop)
        {
            var overX = Math.Min(top.Max.X, bowl.Max.X) - Math.Max(top.Min.X, bowl.Min.X);
            var overZ = Math.Min(top.Max.Z, bowl.Max.Z) - Math.Max(top.Min.Z, bowl.Min.Z);
            Assert.That(overX < 1e-6 || overZ < 1e-6, Is.True, "no worktop over the bowl");
        }
    }

    [Test]
    public void Its_tap_stands_on_the_deck_behind_the_bowl_and_reaches_over_it()
    {
        var def = Furniture.Get("farmhouse-sink");
        var solids = Solids(def);
        var bowl = Bowl(solids);
        var tap = solids.Where(p => p.Slot == "metal" && p.Min.Y >= def.Height - 1e-6).ToList();
        var feet = tap.Where(p => p.Kind == PartKind.Cylinder && Math.Abs(p.Min.Y - def.Height) < 1e-6).ToList();
        Assert.That(feet, Has.Count.EqualTo(2), "two valves");
        Assert.That(feet.All(p => p.Max.Z <= bowl.Min.Z + 1e-6), Is.True);
        Assert.That(tap.Max(p => p.Max.Z), Is.GreaterThan(bowl.Min.Z + 0.1), "the spout reaches over the bowl");
    }

    [Test]
    public void A_farmhouse_sink_counts_as_the_kitchen_sink()
    {
        var sample = SampleProject.Create();
        var run = sample.Items.Single(i => i.CatalogId == "kitchen-run");
        var farmhouse = sample.ReplaceItem(run with { CatalogId = "farmhouse-sink", Width = 0.9 });
        var issues = Checks.For(farmhouse);
        Assert.That(issues.Any(i => i.Key.StartsWith("brief:counter:")), Is.False);
        Assert.That(issues.Any(i => i.Key.StartsWith("brief:cooktop:")), Is.True, "a sink with no hob still needs a cooktop");
    }

    [Test]
    public void Pantry_shelves_have_a_centre_upright_when_wide_and_stock_on_every_shelf()
    {
        var def = Furniture.Get("pantry-shelves");
        Assert.That((def.Category, def.HugsWall, def.IsSurface), Is.EqualTo(("Storage", true, false)));
        Assert.That(Clearances.For("pantry-shelves"), Is.EqualTo(Clearances.For("bookcase")));
        Assert.That(Furniture.IsFitted("pantry-shelves"), Is.False);

        static int Uprights(List<Part> s, double h) => s.Count(p => p.Slot == "shelves" && p.Min.Y < 1e-6 && p.Max.Y > h - 1e-6);
        Assert.That(Uprights(Solids(def), def.Height), Is.EqualTo(3));
        Assert.That(Uprights(Solids(def, 0.8), def.Height), Is.EqualTo(2));

        var solids = Solids(def);
        var shelves = solids.Where(p => p.Slot == "shelves" && p.Kind == PartKind.Box && p.Max.Y - p.Min.Y < 0.03 && p.Max.Z - p.Min.Z > def.Depth - 1e-6 && p.Min.Y > 0.1 && p.Max.Y < def.Height - 0.03).ToList();
        var levels = shelves.Select(p => Math.Round(p.Max.Y, 3)).Distinct().Order().ToList();
        Assert.That(levels, Has.Count.GreaterThanOrEqualTo(5));
        Assert.That(levels.Zip(levels.Skip(1), (a, b) => b - a).All(g => g is > 0.33 and < 0.4), Is.True, "about 36 cm apart");
        foreach (var y in levels)
        {
            Assert.That(solids.Any(p => p.Slot is "canisters" or "tins" or "stock" && Math.Abs(p.Min.Y - y) < 1e-3), Is.True, $"stock on the shelf at {y}");
        }
        Assert.That(solids.Count(p => p.Slot == "basket" && p.Max.Y < levels[0]), Is.EqualTo(4), "a basket and its rim under the first shelf of each bay");
    }

    [Test]
    public void Pantry_shelves_that_turn_a_corner_do_not_block_their_own_reach()
    {
        // A 2 × 2 m pantry with a door on its south wall: shelves along the north wall, and a second run down the east
        // wall butted against their front.
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(2, 2));
        var south = p.Walls.Single(w => Math.Abs(w.A.Y) < 1e-6 && Math.Abs(w.B.Y) < 1e-6);
        p = Edits.AddOpening(p, new Opening("d", south.Id, OpeningKind.Door, 0.6, 0.8, 2.0, 0));
        var t = p.Walls.Max(w => w.Thickness) / 2;
        p = Edits.AddItem(p, new Item("north", "pantry-shelves", new Vec2(1, 2 - t - 0.2), 180, 2 - 2 * t, 0.4, 2.3));
        p = Edits.AddItem(p, new Item("east", "pantry-shelves", new Vec2(2 - t - 0.2, (2 - t - 0.4 + 0.6) / 2), 90, 2 - t - 0.4 - 0.6, 0.4, 2.3));
        var issues = Checks.For(p).Where(i => i.Related.Contains("north") || i.Related.Contains("east")).Select(i => i.Key).ToList();
        Assert.That(issues, Is.Empty);
    }
}
