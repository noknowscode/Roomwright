using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class KitchenPieceTests
{
    private static readonly string[] Ids = ["sink-counter", "island-cooktop", "oven-tower", "pantry", "corner-oven-tower", "corner-pantry", "corner-pantry-arched"];

    private static List<Part> Raised(FurnitureDef def) =>
        def.Build(def.Width, def.Depth, def.Height).Where(p => !p.IsMark && p.Slot == "metal" && p.Min.Y >= def.Height - 1e-6).ToList();

    [Test]
    public void The_four_pieces_are_in_the_kitchen_library()
    {
        foreach (var id in Ids)
        {
            Assert.That(Furniture.Get(id).Category, Is.EqualTo("Kitchen & bath"), id);
        }
        Assert.That(Furniture.Get("island-cooktop").HugsWall, Is.False);
        foreach (var id in new[] { "oven-tower", "pantry" })
        {
            var def = Furniture.Get(id);
            Assert.That((def.HugsWall, def.IsSurface, def.Height > 2), Is.EqualTo((true, false, true)), id);
        }
    }

    [Test]
    public void The_sink_counter_holds_a_sink_and_tap_in_one_bay_and_no_hob()
    {
        var def = Furniture.Get("sink-counter");
        var raised = Raised(def);
        Assert.That(raised, Is.Not.Empty);

        // Two 60 cm bays: everything on the worktop stands over the first.
        Assert.That(raised.All(p => p.Max.X <= 0 + 1e-6), Is.True);
        Assert.That(raised.Count, Is.LessThan(Raised(Furniture.Get("kitchen-run")).Count), "the sink run adds a hob");
    }

    [Test]
    public void The_cooktop_island_has_a_hob_with_its_knobs_on_the_working_side()
    {
        Assert.That(Raised(Furniture.Get("island")), Is.Empty);
        var raised = Raised(Furniture.Get("island-cooktop"));
        var knobs = raised.Where(p => p.Kind == PartKind.Cylinder && p.Radius < 0.02).ToList();
        var burners = raised.Where(p => p.Kind == PartKind.Cylinder && p.Radius >= 0.04).ToList();
        Assert.That((knobs.Count, burners.Count), Is.EqualTo((4, 4)));
        Assert.That(knobs.Max(p => p.Center.Z), Is.LessThan(burners.Min(p => p.Center.Z)), "the knobs face the cook at -Z");
    }

    [Test]
    public void The_sink_island_has_its_bowl_toward_the_cook_and_its_tap_behind_it()
    {
        var raised = Raised(Furniture.Get("island-sink"));
        var rim = raised.Where(p => p.Kind == PartKind.Box).MaxBy(p => p.Max.X - p.Min.X)!;
        var column = raised.Single(p => p.Kind == PartKind.Cylinder && Math.Abs(p.Radius - 0.014) < 1e-9);
        var spout = raised.Where(p => p.Kind == PartKind.Box && p.Max.Y > rim.Max.Y + 0.2).MaxBy(p => p.Max.Z - p.Min.Z)!;

        Assert.That(rim.Center.Z, Is.LessThan(column.Center.Z), "the bowl is on the working side, -Z");
        Assert.That(spout.Min.Z, Is.LessThan(column.Center.Z - 0.1), "the spout reaches toward the cook");
        Assert.That(spout.Min.Z, Is.GreaterThan(rim.Min.Z), "and ends over the bowl");
    }

    [Test]
    public void A_sink_island_is_the_kitchens_sink_and_still_wants_a_cooktop()
    {
        var sample = SampleProject.Create();
        var run = sample.Items.Single(i => i.CatalogId == "kitchen-run");
        var island = sample.Items.Single(i => i.CatalogId == "island");
        bool Flags(Project p, string key) => Checks.For(p).Any(i => i.Key.StartsWith(key));

        var sinkIsland = sample.ReplaceItem(run with { CatalogId = "counter-240" }).ReplaceItem(island with { CatalogId = "island-sink" });
        Assert.That(Flags(sinkIsland, "brief:counter:"), Is.False);
        Assert.That(Flags(sinkIsland, "brief:cooktop:"), Is.True);

        var range = new Item("i-range", "range", new Vec2(run.Position.X + 0.8, run.Position.Y), 0, 0.76, 0.66, 0.92, Fixed: true);
        Assert.That(Flags(sinkIsland with { Items = sinkIsland.Items.Add(range) }, "brief:cooktop:"), Is.False);
    }

    [Test]
    public void Stools_tuck_under_the_islands_overhang_but_chairs_do_not()
    {
        var sample = SampleProject.Create();
        var island = sample.Items.Single(i => i.CatalogId == "island");
        var at = new Vec2(island.Position.X, island.Position.Y + island.Depth / 2 + 0.21 - 0.15);
        var stool = new Item("i-stool", "counter-stool", at, 180, 0.42, 0.42, 0.86);
        var chair = stool with { Id = "i-chair-x", CatalogId = "dining-chair", Depth = 0.5 };
        IEnumerable<string> Partners(Project p, string id) =>
            Study.For(p).Overlaps.Where(o => o.A.Id == id || o.B.Id == id).Select(o => o.A.Id == id ? o.B.Id : o.A.Id);

        Assert.That(Partners(sample with { Items = sample.Items.Add(stool) }, stool.Id), Does.Not.Contain(island.Id));
        Assert.That(Partners(sample with { Items = sample.Items.Add(chair) }, chair.Id), Does.Contain(island.Id));
        Assert.That(Clearances.For("island-sink"), Is.EqualTo(Clearances.For("island")));
        Assert.That(Furniture.IsPlainCounter("counter-stool") || Furniture.IsFitted("counter-stool"), Is.False);
        Assert.That(Clearances.For("counter-stool"), Is.Null);
        Assert.That(Snapper.ModuleFor("island-sink", UnitSystem.Metres), Is.EqualTo(0.15));
    }

    [Test]
    public void Counter_stools_count_toward_the_dining_brief()
    {
        var sample = SampleProject.Create();
        var island = sample.Items.Single(i => i.CatalogId == "island");
        var bare = sample with { Items = [.. sample.Items.Where(i => i.CatalogId is not ("dining-chair" or "banquette" or "counter-stool"))] };
        Assert.That(Checks.For(bare).Single(i => i.Key == "brief:dining").Figure, Is.EqualTo("0 of 4"));

        var stools = Enumerable.Range(0, 4).Select(k =>
            new Item($"i-stool-{k}", "counter-stool", new Vec2(island.Position.X - 0.75 + 0.5 * k, island.Position.Y + island.Depth / 2 + 0.06), 180, 0.42, 0.42, 0.86));
        Assert.That(Checks.For(bare with { Items = bare.Items.AddRange(stools) }).Any(i => i.Key == "brief:dining"), Is.False, "4 stools seat 4");
    }

    [Test]
    public void Stools_at_a_counter_height_table_are_its_seats_not_in_its_way()
    {
        var p = Edits.AddRoomRectangle(SampleProject.CreateBlank("Test"), new Vec2(0, 0), new Vec2(4, 3));
        p = Edits.AddItem(p, new Item("i-table", "dining-table", new Vec2(2, 1.5), 0, 1.4, 0.84, 0.92));
        foreach (var (x, y, rot) in new[] { (1.65, 0.86, 0.0), (2.35, 0.86, 0.0), (1.65, 2.14, 180.0), (2.35, 2.14, 180.0) })
        {
            p = Edits.AddItem(p, new Item($"i-stool-{x}-{y}", "counter-stool", new Vec2(x, y), rot, 0.42, 0.42, 0.86));
        }
        Assert.That(Checks.For(p).Where(i => i.Key.StartsWith("clear:") && i.Key.Contains("i-table")), Is.Empty);
    }

    [Test]
    public void Variants_are_spaced_and_finished_like_their_base_piece()
    {
        Assert.That(Clearances.For("sink-counter"), Is.EqualTo(Clearances.For("kitchen-run")));
        Assert.That(Clearances.For("island-cooktop"), Is.EqualTo(Clearances.For("island")));
        Assert.That(Clearances.For("oven-tower")!.Front, Is.EqualTo(1.0));
        Assert.That(Clearances.For("pantry")!.Front, Is.EqualTo(0.9));
        Assert.That(Clearances.For("corner-oven-tower"), Is.EqualTo(Clearances.For("oven-tower")));
        Assert.That(Clearances.For("corner-pantry"), Is.EqualTo(Clearances.For("pantry")));
        Assert.That(Clearances.For("corner-pantry-arched"), Is.EqualTo(Clearances.For("pantry")));
        Assert.That(Furniture.IsFitted("corner-oven-tower") && Furniture.IsFitted("corner-pantry") && Furniture.IsFitted("corner-pantry-arched"), Is.True);

        var farmhouse = InteriorStyles.Find("farmhouse")!;
        Assert.That(farmhouse.ForSlot("island-cooktop", "cabinets", "sage-lacquer"), Is.EqualTo(farmhouse.ForSlot("island", "cabinets", "sage-lacquer")));
        Assert.That(farmhouse.ForSlot("sink-counter", "metal", "steel"), Is.EqualTo("black-metal"));
    }

    [Test]
    public void Kitchen_cabinetry_resizes_on_the_cabinet_module()
    {
        foreach (var id in Ids)
        {
            Assert.That(Snapper.ModuleFor(id, UnitSystem.Metres), Is.EqualTo(0.15), id);
        }
    }

    [Test]
    public void A_sink_counter_and_a_cooktop_island_make_a_working_kitchen()
    {
        var sample = SampleProject.Create();
        var run = sample.Items.Single(i => i.CatalogId == "kitchen-run");
        var island = sample.Items.Single(i => i.CatalogId == "island");
        bool Flags(Project p, string key) => Checks.For(p).Any(i => i.Key.StartsWith(key));

        var sinkOnly = sample.ReplaceItem(run with { CatalogId = "sink-counter" });
        Assert.That(Flags(sinkOnly, "brief:counter:"), Is.False);
        var cooktop = Checks.For(sinkOnly).Single(i => i.Key.StartsWith("brief:cooktop:"));
        Assert.That(cooktop.Severity, Is.EqualTo(Severity.Review));
        Assert.That(cooktop.Title, Does.EndWith("has no cooktop"));

        var both = sinkOnly.ReplaceItem(island with { CatalogId = "island-cooktop" });
        Assert.That(Flags(both, "brief:counter:") || Flags(both, "brief:cooktop:"), Is.False);
        Assert.That(Flags(sample, "brief:cooktop:"), Is.False, "the sink run has its own hob");
    }

    [Test]
    public void A_run_that_turns_a_corner_does_not_block_its_own_aisle()
    {
        var sample = SampleProject.Create();
        var run = sample.Items.Single(i => i.CatalogId == "kitchen-run");
        var island = sample.Items.Single(i => i.CatalogId == "island");
        var before = Checks.For(sample).Single(i => i.Key == $"clear:{island.Id}|{run.Id}");

        // A counter down the partition, butted against the run's front at the corner.
        var corner = new Item("i-corner", "counter-90", new Vec2(5.95 - 0.31, run.Position.Y + 0.31 + 0.45), 90, 0.9, 0.62, 0.92, Fixed: true);
        var l = sample with { Items = sample.Items.Add(corner) };
        var issues = Checks.For(l);
        Assert.That(issues.Any(i => i.Key == $"clear:{corner.Id}|{run.Id}" || i.Key == $"clear:{run.Id}|{corner.Id}"), Is.False);
        Assert.That(issues.Single(i => i.Key == $"clear:{island.Id}|{run.Id}").Figure, Is.EqualTo(before.Figure), "the island still pinches the run's aisle");

        // A counter facing the run across a 50 cm aisle is still in the way.
        var galley = sample with { Items = sample.Items.Remove(island).Add(new Item("i-galley", "counter-120", new Vec2(run.Position.X, run.Position.Y + 0.31 + 0.5 + 0.31), 180, 1.2, 0.62, 0.92)) };
        Assert.That(Checks.For(galley).Any(i => i.Key is "clear:i-galley|i-kitchen" or "clear:i-kitchen|i-galley"), Is.True);
    }

    [Test]
    public void A_dishwasher_at_the_corner_keeps_the_rest_of_its_leg_out_of_the_aisle()
    {
        var sample = SampleProject.Create();
        var run = sample.Items.Single(i => i.CatalogId == "kitchen-run");
        var front = run.Position.Y + 0.31;

        // Down the partition from the corner: a dishwasher butted against the run's front, then a counter past it.
        var dishwasher = new Item("i-dw", "dishwasher", new Vec2(5.95 - 0.31, front + 0.30), 90, 0.6, 0.62, 0.92, Fixed: true);
        var counter = new Item("i-leg", "counter-90", new Vec2(5.95 - 0.31, front + 0.6 + 0.45), 90, 0.9, 0.62, 0.92, Fixed: true);
        var l = sample with { Items = sample.Items.Add(dishwasher).Add(counter) };
        static bool Blocks(Project p, Item a, Item b) =>
            Checks.For(p).Any(i => i.Key == $"clear:{a.Id}|{b.Id}" || i.Key == $"clear:{b.Id}|{a.Id}");
        Assert.That(Blocks(l, run, counter), Is.False, "the counter is the same leg as the dishwasher");

        // A counter facing the run across 50 cm, butted against that leg (a U), is still in the run's way.
        var opposite = new Item("i-opposite", "counter-120", new Vec2(5.95 - 0.62 - 0.6, front + 0.5 + 0.31), 180, 1.2, 0.62, 0.92, Fixed: true);
        var u = l with { Items = l.Items.Add(opposite) };
        Assert.That(Blocks(u, run, opposite), Is.True);
    }

    [TestCase("corner-oven-tower")]
    [TestCase("corner-pantry")]
    [TestCase("corner-pantry-arched")]
    public void A_corner_unit_puts_its_face_between_the_front_corners_of_its_neighbours(string id)
    {
        var def = Furniture.Get(id);
        var (w, d) = (def.Width, def.Depth);
        var solids = def.Build(w, d, def.Height).Where(p => !p.IsMark && p.Kind is PartKind.Box or PartKind.Wedge).ToList();
        var corners = solids.SelectMany(p => p.PlanCorners()).ToList();

        // A 62 cm base cabinet butts each return: along the back wall on the right, along the left wall in front.
        var right = new Vec2(w / 2, -d / 2 + 0.62);
        var front = new Vec2(-w / 2 + 0.62, d / 2);
        Assert.That(corners.Min(c => (c - right).Length), Is.LessThan(1e-6));
        Assert.That(corners.Min(c => (c - front).Length), Is.LessThan(1e-6));

        // No cabinetry stands in front of the diagonal (handles stand proud of it), and nothing leaves the footprint.
        var face = right.X + right.Y;
        Assert.That(solids.Where(p => p.Slot == "cabinets").SelectMany(p => p.PlanCorners()).Max(c => c.X + c.Y), Is.LessThanOrEqualTo(face + 1e-6));
        Assert.That(corners.Max(c => c.X + c.Y), Is.LessThanOrEqualTo(face + 0.03 * Math.Sqrt(2)));
        Assert.That(corners.All(c => Math.Abs(c.X) <= w / 2 + 1e-6 && Math.Abs(c.Y) <= d / 2 + 1e-6), Is.True);

        // The cabinet behind the face is turned onto the diagonal; the corner behind it is closed by wedges.
        // Every solid but the wedges belongs to it: at 1.16 m the returns are all wedge, their boxes empty.
        Assert.That(solids.Count(p => Math.Abs(p.Turn + Math.PI / 4) < 1e-6 || Math.Abs(p.Turn - 3 * Math.PI / 4) < 1e-6), Is.EqualTo(solids.Count - 3));
        Assert.That(solids.Count(p => p.Kind == PartKind.Wedge), Is.EqualTo(3));
    }

    [Test]
    public void The_arched_corner_pantry_closes_its_doors_in_one_arch()
    {
        // The arch is a bead applied to the doors: its legs on the curve are tilted, neither level nor plumb.
        static List<Part> OnTheCurve(string id)
        {
            var def = Furniture.Get(id);
            return def.Build(def.Width, def.Depth, def.Height)
                .Where(p => !p.IsMark && Math.Abs(Math.Sin(2 * p.Roll)) > 1e-3)
                .ToList();
        }
        Assert.That(OnTheCurve("corner-pantry"), Is.Empty);

        var arch = OnTheCurve("corner-pantry-arched");
        Assert.That(arch, Has.Count.GreaterThanOrEqualTo(16), "an arch over each of the pair");
        // It rises to just under the crown, from a spring line above the door's middle.
        var h = Furniture.Get("corner-pantry-arched").Height;
        Assert.That(arch.Max(p => p.Center.Y), Is.InRange(h - 0.2, h - 0.08));
        Assert.That(arch.Min(p => p.Center.Y), Is.GreaterThan(h / 2));
    }

    [Test]
    public void A_tilted_bead_reaches_the_renderer_as_joined_boxes_in_the_face_plane()
    {
        var sample = SampleProject.Create();
        var pantry = new Item("i-arched", "corner-pantry-arched", new Vec2(2, 2), 30, 1.16, 1.16, 2.13);
        var scene = SceneBuilder.Build(sample with { Items = sample.Items.Add(pantry) });
        var bead = scene.Prims.OfType<BoxPrim>().Where(b => b.Surface.Slot == "cabinets").ToList();

        Assert.That(bead, Has.Count.GreaterThanOrEqualTo(20));
        // Each leg lies in the doors' plane, which stands upright: its depth axis is level.
        Assert.That(bead.All(b => Math.Abs(b.Axes[2].Y) < 1e-9), Is.True);
        // Round the curve the legs run on into each other: no end face or ink across the moulding.
        Assert.That(bead.Count(b => b.JoinStart && b.JoinEnd), Is.GreaterThanOrEqualTo(bead.Count / 2));
        // In plan the legs keep to the cabinet's footprint.
        var footprint = pantry.Footprint();
        Assert.That(bead.All(b => Polygon.Contains(footprint, new Vec2(b.Center.X, b.Center.Z))), Is.True);
    }
}
