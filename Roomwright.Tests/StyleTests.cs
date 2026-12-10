using NUnit.Framework;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class StyleTests
{
    private static Project Styled(string styleId) => Edits.ApplyStyle(SampleProject.Create(), styleId);

    [Test]
    public void Every_style_names_only_materials_in_the_catalogue()
    {
        Assert.That(InteriorStyles.All.Select(s => s.Id), Is.Unique);
        foreach (var style in InteriorStyles.All)
        {
            foreach (var id in style.MaterialIds)
            {
                Assert.That(Materials.Exists(id), Is.True, $"{style.Name} names '{id}'");
            }
            foreach (var key in style.Pieces.Keys)
            {
                var (catalogId, slot) = (key[..key.IndexOf(':')], key[(key.IndexOf(':') + 1)..]);
                var def = Furniture.Find(catalogId);
                Assert.That(def, Is.Not.Null, $"{style.Name} names piece '{catalogId}'");
                Assert.That(def!.Slots.Any(s => s.Name == slot && s.Editable), Is.True, $"{style.Name} names slot '{key}'");
            }
        }
    }

    [Test]
    public void Applying_a_style_clears_the_schemes_finishes_and_takes_its_name()
    {
        var before = SampleProject.Create();
        Assert.That(before.ActiveScheme.Finishes, Is.Not.Empty);
        var p = Edits.ApplyStyle(before, "japandi");
        Assert.That(p.ActiveScheme.Style, Is.EqualTo("japandi"));
        Assert.That(p.ActiveScheme.Name, Is.EqualTo("Japandi"));
        Assert.That(p.ActiveScheme.Finishes, Is.Empty);
        Assert.That(p.ActiveScheme.Atmosphere, Is.EqualTo(before.ActiveScheme.Atmosphere), "light is left alone");
        Assert.That(p.Schemes[1], Is.EqualTo(before.Schemes[1]), "other schemes are untouched");
    }

    [Test]
    public void Rooms_take_the_styles_floor_and_walls_by_use()
    {
        var p = Styled("scandinavian");
        Assert.That(Edits.FinishOf(p, Scheme.RoomFloorKey("r-living"), Materials.DefaultFloor), Is.EqualTo("ash-planks"));
        Assert.That(Edits.FinishOf(p, Scheme.RoomWallsKey("r-living"), Materials.DefaultWalls), Is.EqualTo("chalk-white"));
        Assert.That(Edits.FinishOf(p, Scheme.RoomWallsKey("r-bed"), Materials.DefaultWalls), Is.EqualTo("fog"));
        Assert.That(Edits.FinishOf(p, Scheme.RoomFloorKey("r-bath"), Materials.DefaultFloor), Is.EqualTo("marble-tile"));
        Assert.That(Edits.FinishOf(p, Scheme.RoomWallsKey("r-bath"), Materials.DefaultWalls), Is.EqualTo("subway-tile"));
        Assert.That(Edits.FinishOf(p, Scheme.FrameKey, Materials.DefaultFrame), Is.EqualTo("white-lacquer"));
    }

    [Test]
    public void A_studio_where_you_live_and_sleep_keeps_the_main_walls()
    {
        var style = InteriorStyles.Find("mid-century")!;
        Assert.That(style.WallsFor(RoomUses.Living | RoomUses.Sleeping), Is.EqualTo(style.Walls));
        Assert.That(style.WallsFor(RoomUses.Sleeping), Is.EqualTo(style.BedroomWalls));
        Assert.That(style.FloorFor(RoomUses.Bathing | RoomUses.Sleeping), Is.EqualTo(style.WetFloor));
    }

    [Test]
    public void Furniture_takes_a_piece_rule_ahead_of_the_remap_and_keeps_unmapped_defaults()
    {
        var p = Styled("farmhouse");
        // The island breaks the rule: black ash where the remap would make its cabinets white.
        Assert.That(Edits.FinishOf(p, Scheme.ItemSlotKey("i-island", "cabinets"), "sage-lacquer"), Is.EqualTo("black-ash"));
        Assert.That(Edits.FinishOf(p, Scheme.ItemSlotKey("i-kitchen", "cabinets"), "sage-lacquer"), Is.EqualTo("white-lacquer"));
        Assert.That(Edits.FinishOf(p, Scheme.ItemSlotKey("i-sofa", "legs"), "walnut"), Is.EqualTo("reclaimed"));
        // Linen isn't remapped in this style: the sofa keeps its catalogue default.
        Assert.That(Edits.FinishOf(p, Scheme.ItemSlotKey("i-sofa", "fabric"), "linen"), Is.EqualTo("linen"));
    }

    [Test]
    public void A_finish_picked_by_hand_wins_over_the_style()
    {
        var p = Styled("coastal");
        var key = Scheme.RoomFloorKey("r-living");
        p = Edits.SetFinish(p, key, "concrete");
        Assert.That(Edits.FinishOf(p, key, Materials.DefaultFloor), Is.EqualTo("concrete"));
        Assert.That(Edits.FinishOf(p, Scheme.RoomFloorKey("r-bed"), Materials.DefaultFloor), Is.EqualTo("whitewash-planks"));
    }

    [Test]
    public void A_piece_added_after_the_style_wears_it()
    {
        var p = Styled("mid-century");
        p = Edits.AddItem(p, new Item("i-new", "armchair", new Vec2(2, 2), 0, 0.86, 0.86, 0.78));
        var def = Furniture.Get("armchair");
        var item = p.FindItem("i-new")!;
        Assert.That(InteriorStyles.ResolveSlot(p.ActiveScheme, item, def.Slots.Single(s => s.Name == "fabric")), Is.EqualTo("leather-cognac"));
        Assert.That(InteriorStyles.ResolveSlot(p.ActiveScheme, item, def.Slots.Single(s => s.Name == "legs")), Is.EqualTo("walnut"));
    }

    [Test]
    public void The_scene_is_built_from_the_styles_materials()
    {
        var plain = SceneBuilder.Build(SampleProject.Create() with { Schemes = [Scheme.CreateDefault("s", "S")], ActiveSchemeId = "s" });
        var styled = SceneBuilder.Build(Styled("coastal"));
        var floor = Materials.IndexOf("whitewash-planks");
        Assert.That(plain.Prims.Any(pr => pr.Surface.Material == floor), Is.False);
        Assert.That(styled.Prims.Any(pr => pr.Surface.Material == floor), Is.True);
    }

    [Test]
    public void A_second_scheme_on_the_same_style_is_numbered()
    {
        var p = Styled("coastal");
        p = Edits.DuplicateScheme(p);
        p = Edits.ApplyStyle(p, "coastal");
        Assert.That(p.Schemes.Select(s => s.Name), Is.EqualTo(new[] { "Coastal", "Terrazzo & ink", "Coastal 2" }));
    }

    [Test]
    public void The_style_survives_a_save_and_files_without_one_still_load()
    {
        var p = Styled("japandi");
        var back = ProjectJson.Deserialize(ProjectJson.Serialize(p));
        Assert.That(back.ActiveScheme.Style, Is.EqualTo("japandi"));
        Assert.That(back.Schemes[1].Style, Is.Null);

        var old = ProjectJson.Serialize(SampleProject.Create());
        Assert.That(old, Does.Not.Contain("\"style\": \"j"));
        Assert.That(ProjectJson.Deserialize(old).ActiveScheme.Style, Is.Null);
    }

    [Test]
    public void Applying_an_unknown_style_is_an_error()
    {
        Assert.Throws<ArgumentException>(() => Edits.ApplyStyle(SampleProject.Create(), "baroque"));
    }
}
