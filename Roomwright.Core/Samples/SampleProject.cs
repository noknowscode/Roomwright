using System.Collections.Immutable;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Samples;

/// <summary>
/// "Loft on Clark": a fictional 50 m² apartment (living/kitchen, bedroom, bath), furnished, with two
/// finish schemes to compare. Used on first launch and from "Open sample".
/// </summary>
public static class SampleProject
{
    public static Project Create()
    {
        const double ext = 0.15, inner = 0.10, h = 2.8;
        // The outside walls carry the building; the partitions don't.
        Wall W(string id, double ax, double ay, double bx, double by, double t) => new(id, new Vec2(ax, ay), new Vec2(bx, by), t, h, Structural: t >= ext);

        var walls = ImmutableArray.Create(
            W("w-n1", 0, 0, 6, 0, ext),
            W("w-n2", 6, 0, 9.6, 0, ext),
            W("w-e1", 9.6, 0, 9.6, 3.2, ext),
            W("w-e2", 9.6, 3.2, 9.6, 5.2, ext),
            W("w-s2", 9.6, 5.2, 6, 5.2, ext),
            W("w-s1", 6, 5.2, 0, 5.2, ext),
            W("w-w1", 0, 5.2, 0, 0, ext),
            W("w-i1", 6, 0, 6, 3.2, inner),
            W("w-i2", 6, 3.2, 6, 5.2, inner),
            W("w-i3", 6, 3.2, 9.6, 3.2, inner));

        var openings = ImmutableArray.Create(
            new Opening("n-living-1", "w-s1", OpeningKind.Window, 1.7, 1.6, 1.95, 0.45),
            new Opening("n-living-2", "w-s1", OpeningKind.Window, 4.5, 1.6, 1.95, 0.45),
            new Opening("d-entry", "w-w1", OpeningKind.Door, 0.95, 0.95, 2.1, 0, SwingToNormalSide: true),
            new Opening("n-bed-1", "w-n2", OpeningKind.Window, 2.2, 1.4, 1.0, 1.3),
            new Opening("n-bed-2", "w-e1", OpeningKind.Window, 2.4, 1.0, 1.5, 0.8),
            new Opening("n-bath", "w-e2", OpeningKind.Window, 1.0, 0.7, 0.7, 1.35),
            new Opening("d-bed", "w-i1", OpeningKind.Door, 2.6, 0.85, 2.05, 0),
            new Opening("d-bath", "w-i2", OpeningKind.Door, 0.8, 0.8, 2.05, 0));

        // Plumbed fittings stay where they are when you try other layouts.
        string[] plumbed = ["kitchen-run", "wall-cabinets", "bathtub", "vanity", "mirror"];
        Item I(string id, string catalog, double x, double y, double rot, double w, double d, double ht, double elev = 0) =>
            new(id, catalog, new Vec2(x, y), rot, w, d, ht, elev, Fixed: plumbed.Contains(catalog));

        var items = ImmutableArray.Create(
            // Living: the sofa faces the media wall, with the walkway from the front door along the windows.
            // The lounge chair sits in the front door's swing, one of the things Study is there to catch.
            I("i-console", "tv-console", 0.285, 2.6, 270, 1.8, 0.42, 0.5),
            I("i-tv", "tv", 0.1, 2.6, 270, 1.4, 0.05, 0.82, 0.95),
            I("i-rug", "rug", 1.55, 2.7, 90, 2.4, 1.7, 0.012),
            I("i-sofa", "sofa", 2.6, 2.8, 90, 2.2, 0.92, 0.82),
            I("i-coffee", "coffee-table", 1.5, 2.6, 90, 1.1, 0.55, 0.4),
            I("i-armchair", "armchair", 1.25, 3.95, 180, 0.86, 0.86, 0.78),
            I("i-lamp", "floor-lamp", 0.45, 1.25, 0, 0.42, 0.42, 1.62),
            I("i-side", "side-table", 2.6, 4.16, 0, 0.46, 0.46, 0.55),
            I("i-vase", "vase", 2.6, 4.16, 0, 0.2, 0.2, 0.36, 0.55),
            I("i-plant", "plant", 0.5, 0.55, 0, 0.55, 0.55, 1.45),
            I("i-books", "bookcase", 1.6, 0.25, 0, 1.0, 0.35, 2.0),
            I("i-art", "wall-art", 2.9, 5.105, 180, 0.9, 0.04, 0.66, 1.3),
            // Kitchen & dining: the island's aisle is tight (68 cm against the 1 m a cook needs).
            I("i-kitchen", "kitchen-run", 4.75, 0.385, 0, 2.4, 0.62, 0.92),
            I("i-uppers", "wall-cabinets", 4.75, 0.25, 0, 2.4, 0.35, 0.72, 1.5),
            I("i-fridge", "fridge", 3.1, 0.425, 0, 0.75, 0.7, 1.85),
            I("i-island", "island", 4.5, 1.85, 0, 1.5, 0.95, 0.92),
            I("i-table", "dining-table", 4.4, 3.55, 0, 1.4, 0.85, 0.75),
            I("i-chair-1", "dining-chair", 4.05, 2.93, 0, 0.46, 0.52, 0.82),
            I("i-chair-2", "dining-chair", 4.75, 2.93, 0, 0.46, 0.52, 0.82),
            I("i-chair-3", "dining-chair", 4.05, 4.17, 180, 0.46, 0.52, 0.82),
            I("i-chair-4", "dining-chair", 4.75, 4.17, 180, 0.46, 0.52, 0.82),
            I("i-pendant", "pendant", 4.4, 3.55, 0, 0.36, 0.36, 0.55),
            // Bedroom
            I("i-bed", "bed", 8.2, 1.125, 0, 1.6, 2.1, 1.05),
            I("i-night-1", "nightstand", 7.12, 0.275, 0, 0.5, 0.4, 0.55),
            I("i-night-2", "nightstand", 9.26, 0.275, 0, 0.5, 0.4, 0.55),
            I("i-tlamp-1", "table-lamp", 7.12, 0.28, 0, 0.3, 0.3, 0.5, 0.55),
            I("i-tlamp-2", "table-lamp", 9.26, 0.28, 0, 0.3, 0.3, 0.5, 0.55),
            I("i-wardrobe", "wardrobe", 6.35, 1.35, 270, 1.2, 0.6, 2.2),
            I("i-bedrug", "rug", 8.2, 2.45, 0, 2.0, 1.3, 0.012),
            I("i-bedlight", "ceiling-light", 7.8, 1.6, 0, 0.5, 0.5, 0.1),
            // Bath
            I("i-tub", "bathtub", 8.65, 4.75, 180, 1.7, 0.75, 0.56),
            I("i-vanity", "vanity", 8.0, 3.5, 0, 1.0, 0.5, 0.86),
            I("i-mirror", "mirror", 8.0, 3.27, 0, 0.62, 0.035, 0.9, 1.05),
            I("i-bathlight", "ceiling-light", 7.3, 4.2, 0, 0.4, 0.4, 0.1));

        var rooms = ImmutableArray.Create(
            new RoomInfo("r-living", "Living & kitchen", new Vec2(3, 2.6), h, RoomUses.Living | RoomUses.Kitchen | RoomUses.Dining),
            new RoomInfo("r-bed", "Bedroom", new Vec2(7.8, 1.6), h, RoomUses.Sleeping),
            new RoomInfo("r-bath", "Bath", new Vec2(7.8, 4.2), h, RoomUses.Bathing));

        var schemeA = new Scheme("scheme-a", "Warm oak", ImmutableDictionary<string, string>.Empty
            .Add(Scheme.RoomFloorKey("r-living"), "oak-planks")
            .Add(Scheme.RoomFloorKey("r-bed"), "oak-planks")
            .Add(Scheme.RoomFloorKey("r-bath"), "marble-tile")
            .Add(Scheme.RoomWallsKey("r-living"), "warm-white")
            .Add(Scheme.RoomWallsKey("r-bed"), "sage")
            .Add(Scheme.RoomWallsKey("r-bath"), "subway-tile")
            .Add(Scheme.FrameKey, "black-metal"),
            new Atmosphere(TimeOfDay: 16.25));

        var schemeB = new Scheme("scheme-b", "Terrazzo & ink", ImmutableDictionary<string, string>.Empty
            .Add(Scheme.RoomFloorKey("r-living"), "terrazzo")
            .Add(Scheme.RoomFloorKey("r-bed"), "walnut-planks")
            .Add(Scheme.RoomFloorKey("r-bath"), "slate-tile")
            .Add(Scheme.RoomWallsKey("r-living"), "limewash")
            .Add(Scheme.RoomWallsKey("r-bed"), "ink-blue")
            .Add(Scheme.RoomWallsKey("r-bath"), "subway-tile")
            .Add(Scheme.FrameKey, "oak")
            .Add(Scheme.ItemSlotKey("i-sofa", "fabric"), "velvet-emerald")
            .Add(Scheme.ItemSlotKey("i-armchair", "fabric"), "leather-cognac")
            .Add(Scheme.ItemSlotKey("i-rug", "fabric"), "rug-indigo")
            .Add(Scheme.ItemSlotKey("i-kitchen", "cabinets"), "white-lacquer")
            .Add(Scheme.ItemSlotKey("i-uppers", "cabinets"), "white-lacquer")
            .Add(Scheme.ItemSlotKey("i-island", "cabinets"), "black-ash")
            .Add(Scheme.ItemSlotKey("i-kitchen", "counter"), "soapstone")
            .Add(Scheme.ItemSlotKey("i-island", "counter"), "soapstone")
            .Add(Scheme.ItemSlotKey("i-table", "top"), "walnut")
            .Add(Scheme.ItemSlotKey("i-table", "legs"), "walnut")
            .Add(Scheme.ItemSlotKey("i-console", "body"), "oak"),
            new Atmosphere(TimeOfDay: 9.5));

        var viewpoints = ImmutableArray.Create(
            new Viewpoint("v-living", "Living, from the hall",
                CameraPose.FromEyeTarget(new Vec3(5.55, 1.45, 4.75), new Vec3(1.6, 1.05, 1.9), 62), true),
            new Viewpoint("v-kitchen", "Kitchen and dining",
                CameraPose.FromEyeTarget(new Vec3(0.9, 1.5, 4.6), new Vec3(4.9, 1.0, 1.4), 60), true),
            new Viewpoint("v-bed", "Bedroom",
                CameraPose.FromEyeTarget(new Vec3(6.6, 1.5, 2.95), new Vec3(8.6, 0.85, 0.8), 64), true),
            new Viewpoint("v-overview", "Overview",
                new CameraPose(new Vec3(4.8, 0, 2.6), 13.5, 0.55, 0.9, 45), false));

        var project = new Project
        {
            Name = "Loft on Clark",
            Walls = walls,
            Openings = openings,
            Items = items,
            Rooms = rooms,
            Schemes = [schemeA, schemeB],
            ActiveSchemeId = "scheme-a",
            Viewpoints = viewpoints,
            // A couple who both work from home some days.
            Brief = new Brief(Occupants: 2, Bedrooms: 1, DiningSeats: 4, Desks: 1, Storage: 2.4),
            DefaultWallHeight = h,
            DefaultWallThickness = inner,
        };
        return WallGraph.Normalize(project);
    }

    /// <summary>An empty project with one scheme.</summary>
    public static Project CreateBlank(string name = "Untitled project") => new() { Name = name };
}
