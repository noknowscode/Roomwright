using Roomwright.Core.Geometry;

namespace Roomwright.Core.Catalog;

public enum PartKind
{
    Box,
    Cylinder,
    Sphere,
    /// <summary>A light-emitting sphere sampled by the renderer (a bulb or globe).</summary>
    Bulb,
    /// <summary>A line from <see cref="Part.Min"/> to <see cref="Part.Max"/> drawn on the surface of the solid part
    /// just before it: a seam, a groove, a door gap, piping. Preview only: the path tracer never sees it.</summary>
    Line,
    /// <summary>A dot at <see cref="Part.Center"/> on the surface of the solid part just before it: a screw head,
    /// a rivet, a button. Preview only.</summary>
    Dot,
}

[Flags]
public enum PartFlags
{
    None = 0,
    /// <summary>Glows when lamps are on and does not cast shadows (lamp shades, diffusers).</summary>
    Shade = 1,
    /// <summary>A bulb the camera can see directly (opal globes).</summary>
    Visible = 2,
    /// <summary>A small solid only the preview draws (glides, hinges, screws, beads): the path tracer skips it.</summary>
    Detail = 4,
    /// <summary>A <see cref="PartKind.Line"/> drawn in the faint ink (stitching, grain, joints between boards).</summary>
    Faint = 8,
}

/// <summary>
/// One solid of a furniture model, in item-local metres: X across the width, Y up from the item's
/// elevation, Z across the depth with the front at +Z. Cylinders fill the X/Z extent of the box.
/// <see cref="Tint"/>, when set, replaces the slot material's colour (book spines).
/// </summary>
public readonly record struct Part(PartKind Kind, Vec3 Min, Vec3 Max, string Slot, int Sides = 12, PartFlags Flags = PartFlags.None, Vec3? Tint = null)
{
    public Vec3 Center => (Min + Max) * 0.5;
    public double Radius => (Max.X - Min.X) / 2;
}

public enum Placement
{
    Floor,
    /// <summary>Sits on top of a table, counter or nightstand when dropped onto one.</summary>
    Surface,
    /// <summary>Hangs on a wall at an elevation (art, mirrors, wall cabinets, screens).</summary>
    Wall,
    /// <summary>Hangs from the ceiling of the room it is in.</summary>
    Ceiling,
}

public sealed record SlotDef(string Name, string Label, string DefaultMaterial, bool Editable = true);

public sealed record FurnitureDef(
    string Id,
    string Name,
    string Category,
    double Width,
    double Depth,
    double Height,
    bool HugsWall,
    Placement Placement,
    double DefaultElevation,
    bool IsSurface,
    double LightPower,
    IReadOnlyList<SlotDef> Slots,
    Func<double, double, double, List<Part>> Build)
{
    public bool IsLight => LightPower > 0;
}

/// <summary>
/// The furniture library. Every model is a parametric assembly of simple solids: resizing an item
/// rebuilds it, so legs keep their thickness while a sofa grows a seat. These are placeholder models
/// (no product geometry), sized to real-world dimensions.
/// </summary>
public static class Furniture
{
    public static readonly IReadOnlyList<string> Categories = ["Seating", "Tables", "Storage", "Beds", "Lighting", "Kitchen & bath", "Décor"];

    private static Part Box(double x0, double x1, double y0, double y1, double z0, double z1, string slot, Vec3? tint = null) =>
        new(PartKind.Box, new Vec3(x0, y0, z0), new Vec3(x1, y1, z1), slot, Tint: tint);

    private static Part Cyl(double cx, double cz, double r, double y0, double y1, string slot, int sides = 16, PartFlags flags = PartFlags.None) =>
        new(PartKind.Cylinder, new Vec3(cx - r, y0, cz - r), new Vec3(cx + r, y1, cz + r), slot, sides, flags);

    private static Part Sph(double cx, double cy, double cz, double r, string slot) =>
        new(PartKind.Sphere, new Vec3(cx - r, cy - r, cz - r), new Vec3(cx + r, cy + r, cz + r), slot);

    private static Part Bulb(double cx, double cy, double cz, double r, bool visible = false) =>
        new(PartKind.Bulb, new Vec3(cx - r, cy - r, cz - r), new Vec3(cx + r, cy + r, cz + r), "light", Flags: visible ? PartFlags.Visible : PartFlags.None);

    private static IEnumerable<Part> Legs(double w, double d, double h, double inset, double size, string slot)
    {
        var x = w / 2 - inset - size / 2;
        var z = d / 2 - inset - size / 2;
        foreach (var (sx, sz) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
        {
            yield return Box(sx * x - size / 2, sx * x + size / 2, 0, h, sz * z - size / 2, sz * z + size / 2, slot);
        }
    }

    private static List<Part> Sofa(double w, double d, double h, int seats)
    {
        const double arm = 0.16, legH = 0.08, seatTop = 0.44;
        var parts = new List<Part>(Legs(w, d, legH, 0.04, 0.04, "legs"))
        {
            Box(-w / 2, w / 2, legH, seatTop - 0.1, -d / 2, d / 2, "fabric"),
            Box(-w / 2 + arm, w / 2 - arm, seatTop - 0.1, h, -d / 2, -d / 2 + 0.2, "fabric"),
            Box(-w / 2, -w / 2 + arm, legH, 0.64, -d / 2, d / 2, "fabric"),
            Box(w / 2 - arm, w / 2, legH, 0.64, -d / 2, d / 2, "fabric"),
        };
        var inner = w - 2 * arm;
        var cw = inner / seats;
        for (var i = 0; i < seats; i++)
        {
            var x0 = -inner / 2 + i * cw + 0.006;
            var x1 = x0 + cw - 0.012;
            parts.Add(Box(x0, x1, seatTop - 0.1, seatTop, -d / 2 + 0.2, d / 2 - 0.01, "fabric"));
            parts.Add(Box(x0, x1, seatTop, h - 0.05, -d / 2 + 0.2, -d / 2 + 0.36, "fabric"));
        }
        return parts;
    }

    private static List<Part> Table(double w, double d, double h, double top = 0.04, double leg = 0.05, double inset = 0.06)
    {
        var parts = new List<Part> { Box(-w / 2, w / 2, h - top, h, -d / 2, d / 2, "top") };
        parts.AddRange(Legs(w, d, h - top, inset, leg, "legs"));
        return parts;
    }

    private static List<Part> Cabinet(double w, double d, double h, double plinth, int doors, string body, double frontInset = 0.0)
    {
        var parts = new List<Part>
        {
            Box(-w / 2 + 0.02, w / 2 - 0.02, 0, plinth, -d / 2 + 0.02, d / 2 - 0.06, "legs"),
            Box(-w / 2, w / 2, plinth, h, -d / 2, d / 2 - 0.02 - frontInset, body),
        };
        var dw = w / doors;
        for (var i = 0; i < doors; i++)
        {
            var x0 = -w / 2 + i * dw + 0.002;
            parts.Add(Box(x0, x0 + dw - 0.004, plinth + 0.004, h - 0.004, d / 2 - 0.02 - frontInset, d / 2 - frontInset, body));
        }
        return parts;
    }

    private static Vec3 BookTint(int i)
    {
        string[] palette = ["#7E3B2C", "#2F4A5E", "#C9B28A", "#3E5B45", "#B9774A", "#E3DACB", "#3A3633", "#8B7B5E", "#5D6E7E", "#A8432F"];
        return Vec3.FromSrgbHex(palette[i % palette.Length]);
    }

    private static List<Part> Bookcase(double w, double d, double h)
    {
        const double t = 0.025;
        var parts = new List<Part>
        {
            Box(-w / 2, -w / 2 + t, 0, h, -d / 2, d / 2, "frame"),
            Box(w / 2 - t, w / 2, 0, h, -d / 2, d / 2, "frame"),
            Box(-w / 2 + t, w / 2 - t, h - t, h, -d / 2, d / 2, "frame"),
            Box(-w / 2 + t, w / 2 - t, 0, 0.08, -d / 2, d / 2, "frame"),
            Box(-w / 2 + t, w / 2 - t, 0.08, h - t, -d / 2, -d / 2 + 0.012, "frame"),
        };
        var shelves = Math.Max(2, (int)Math.Round((h - 0.1) / 0.38));
        var pitch = (h - 0.08 - t) / shelves;
        var seed = 0;
        for (var s = 0; s < shelves; s++)
        {
            var y = 0.08 + s * pitch;
            if (s > 0)
            {
                parts.Add(Box(-w / 2 + t, w / 2 - t, y - t / 2, y + t / 2, -d / 2, d / 2, "frame"));
            }
            var x = -w / 2 + t + 0.01;
            var end = w / 2 - t - 0.01 - (s % 2 == 0 ? w * 0.25 : 0);
            while (x < end - 0.02)
            {
                var bw = 0.018 + 0.03 * Textures.Hash(seed, 3);
                var bh = Math.Min(pitch - 0.05, 0.17 + 0.12 * Textures.Hash(seed, 9));
                var bd = d * (0.62 + 0.2 * Textures.Hash(seed, 5));
                parts.Add(Box(x, Math.Min(end, x + bw), y + t / 2, y + t / 2 + bh, -d / 2 + 0.015, -d / 2 + 0.015 + bd, "books", BookTint(seed)));
                x += bw + 0.002;
                seed++;
            }
        }
        return parts;
    }

    private static List<Part> Plant(double w, double d, double h)
    {
        var r = Math.Min(w, d) / 2;
        var pot = Math.Min(0.4, h * 0.28);
        var parts = new List<Part>
        {
            Cyl(0, 0, r * 0.62, 0, pot, "pot", 14),
            Cyl(0, 0, 0.015, pot, h * 0.7, "wood", 6),
        };
        for (var i = 0; i < 9; i++)
        {
            var a = i * 2.39996;
            var rr = r * (0.25 + 0.45 * Textures.Hash(i, 2));
            var y = pot + (h - pot) * (0.45 + 0.5 * Textures.Hash(i, 4));
            var s = r * (0.32 + 0.18 * Textures.Hash(i, 8));
            parts.Add(Sph(Math.Cos(a) * rr, Math.Min(h - s, y), Math.Sin(a) * rr, s, "foliage"));
        }
        return parts;
    }

    public static readonly IReadOnlyList<FurnitureDef> All =
    [
        new("sofa", "Sofa", "Seating", 2.2, 0.92, 0.82, true, Placement.Floor, 0, false, 0,
            [new("fabric", "Upholstery", "linen"), new("legs", "Legs", "walnut")],
            (w, d, h) => Sofa(w, d, h, w > 1.9 ? 3 : w > 1.2 ? 2 : 1)),
        new("armchair", "Lounge chair", "Seating", 0.86, 0.86, 0.78, false, Placement.Floor, 0, false, 0,
            [new("fabric", "Upholstery", "boucle"), new("legs", "Legs", "oak")],
            (w, d, h) => Sofa(w, d, h, 1)),
        new("dining-chair", "Dining chair", "Seating", 0.46, 0.52, 0.82, false, Placement.Floor, 0, false, 0,
            [new("frame", "Frame", "oak"), new("seat", "Seat", "wool-charcoal")],
            (w, d, h) =>
            {
                var p = new List<Part>(Legs(w, d, 0.43, 0.02, 0.03, "frame"))
                {
                    Box(-w / 2, w / 2, 0.43, 0.48, -d / 2, d / 2, "seat"),
                    Box(-w / 2 + 0.01, w / 2 - 0.01, 0.48, h, -d / 2, -d / 2 + 0.03, "frame"),
                };
                return p;
            }),
        new("office-chair", "Task chair", "Seating", 0.62, 0.62, 0.98, false, Placement.Floor, 0, false, 0,
            [new("seat", "Upholstery", "wool-charcoal"), new("frame", "Frame", "black-metal")],
            (w, d, h) =>
            [
                Cyl(0, 0, w / 2, 0.03, 0.06, "frame", 5),
                Cyl(0, 0, 0.025, 0.06, 0.42, "frame", 8),
                Box(-w * 0.4, w * 0.4, 0.42, 0.5, -d * 0.38, d * 0.42, "seat"),
                Box(-w * 0.36, w * 0.36, 0.55, h, -d * 0.4, -d * 0.33, "seat"),
            ]),
        new("pouf", "Pouf", "Seating", 0.55, 0.55, 0.42, false, Placement.Floor, 0, false, 0,
            [new("fabric", "Upholstery", "velvet-rust")],
            (w, d, h) => [Cyl(0, 0, w / 2, 0, h, "fabric", 20)]),

        new("coffee-table", "Coffee table", "Tables", 1.2, 0.62, 0.4, false, Placement.Floor, 0, true, 0,
            [new("top", "Top", "oak"), new("legs", "Legs", "oak")],
            (w, d, h) => Table(w, d, h, 0.045, 0.05, 0.05)),
        new("side-table", "Side table", "Tables", 0.46, 0.46, 0.55, false, Placement.Floor, 0, true, 0,
            [new("top", "Top", "marble"), new("legs", "Base", "brass")],
            (w, d, h) =>
            [
                Cyl(0, 0, w / 2, h - 0.03, h, "top", 20),
                Cyl(0, 0, 0.022, 0.02, h - 0.03, "legs", 8),
                Cyl(0, 0, w * 0.34, 0, 0.02, "legs", 16),
            ]),
        new("dining-table", "Dining table", "Tables", 1.8, 0.9, 0.75, false, Placement.Floor, 0, true, 0,
            [new("top", "Top", "oak"), new("legs", "Legs", "oak")],
            (w, d, h) => Table(w, d, h, 0.04, 0.07, 0.08)),
        new("desk", "Desk", "Tables", 1.4, 0.7, 0.75, true, Placement.Floor, 0, true, 0,
            [new("top", "Top", "oak"), new("legs", "Legs", "black-metal")],
            (w, d, h) => Table(w, d, h, 0.03, 0.035, 0.03)),

        new("tv-console", "Media console", "Storage", 1.8, 0.42, 0.5, true, Placement.Floor, 0, true, 0,
            [new("body", "Body", "walnut"), new("legs", "Base", "black-metal")],
            (w, d, h) => Cabinet(w, d, h, 0.12, 3, "body")),
        new("sideboard", "Sideboard", "Storage", 1.6, 0.45, 0.8, true, Placement.Floor, 0, true, 0,
            [new("body", "Body", "walnut"), new("legs", "Base", "black-metal")],
            (w, d, h) => Cabinet(w, d, h, 0.14, 4, "body")),
        new("bookcase", "Bookcase", "Storage", 1.0, 0.35, 2.0, true, Placement.Floor, 0, false, 0,
            [new("frame", "Frame", "oak"), new("books", "Books", "paper", false)],
            Bookcase),
        new("wardrobe", "Wardrobe", "Storage", 1.2, 0.6, 2.2, true, Placement.Floor, 0, false, 0,
            [new("body", "Body", "white-lacquer"), new("legs", "Plinth", "black-ash")],
            (w, d, h) => Cabinet(w, d, h, 0.06, w > 0.8 ? 2 : 1, "body")),
        new("nightstand", "Nightstand", "Storage", 0.5, 0.4, 0.55, true, Placement.Floor, 0, true, 0,
            [new("body", "Body", "oak"), new("legs", "Legs", "black-metal")],
            (w, d, h) => Cabinet(w, d, h, 0.14, 1, "body")),

        new("bed", "Bed", "Beds", 1.6, 2.1, 1.05, true, Placement.Floor, 0, false, 0,
            [new("frame", "Frame", "oak"), new("headboard", "Headboard", "linen"), new("bedding", "Bedding", "boucle")],
            (w, d, h) =>
            {
                var p = new List<Part>(Legs(w, d, 0.1, 0.03, 0.05, "frame"))
                {
                    Box(-w / 2, w / 2, 0.1, 0.32, -d / 2 + 0.07, d / 2, "frame"),
                    Box(-w / 2, w / 2, 0.1, h, -d / 2, -d / 2 + 0.07, "headboard"),
                    Box(-w / 2 + 0.03, w / 2 - 0.03, 0.32, 0.55, -d / 2 + 0.09, d / 2 - 0.03, "bedding"),
                    Box(-w / 2 + 0.01, w / 2 - 0.01, 0.4, 0.58, -d / 2 + 0.62, d / 2 - 0.01, "bedding"),
                };
                var pw = (w - 0.2) / 2;
                p.Add(Box(-w / 2 + 0.08, -w / 2 + 0.08 + pw - 0.03, 0.55, 0.68, -d / 2 + 0.12, -d / 2 + 0.5, "bedding"));
                p.Add(Box(w / 2 - 0.08 - pw + 0.03, w / 2 - 0.08, 0.55, 0.68, -d / 2 + 0.12, -d / 2 + 0.5, "bedding"));
                return p;
            }),

        new("floor-lamp", "Floor lamp", "Lighting", 0.42, 0.42, 1.62, false, Placement.Floor, 0, false, 1.0,
            [new("metal", "Stand", "brass"), new("shade", "Shade", "shade", false)],
            (w, d, h) =>
            [
                Cyl(0, 0, w * 0.36, 0, 0.025, "metal", 16),
                Cyl(0, 0, 0.012, 0.025, h - 0.3, "metal", 6),
                Cyl(0, 0, w / 2, h - 0.36, h, "shade", 16, PartFlags.Shade),
                Bulb(0, h - 0.2, 0, 0.05),
            ]),
        new("table-lamp", "Table lamp", "Lighting", 0.3, 0.3, 0.5, false, Placement.Surface, 0, false, 0.55,
            [new("base", "Base", "ceramic-white"), new("shade", "Shade", "shade", false)],
            (w, d, h) =>
            [
                Cyl(0, 0, w * 0.26, 0, h * 0.45, "base", 14),
                Cyl(0, 0, w / 2, h * 0.45, h, "shade", 16, PartFlags.Shade),
                Bulb(0, h * 0.66, 0, 0.035),
            ]),
        new("pendant", "Pendant globe", "Lighting", 0.36, 0.36, 0.55, false, Placement.Ceiling, 0, false, 0.9,
            [new("metal", "Cord & canopy", "brass")],
            (w, d, h) =>
            [
                Cyl(0, 0, 0.004, w * 0.95, h - 0.02, "metal", 4),
                Cyl(0, 0, 0.05, h - 0.02, h, "metal", 10),
                Bulb(0, w / 2, 0, w / 2, visible: true),
            ]),
        new("ceiling-light", "Ceiling light", "Lighting", 0.5, 0.5, 0.1, false, Placement.Ceiling, 0, false, 1.2,
            [new("body", "Body", "white-lacquer")],
            (w, d, h) =>
            [
                Cyl(0, 0, w / 2, h * 0.55, h, "body", 20),
                Cyl(0, 0, w * 0.46, 0, h * 0.55, "shade", 20, PartFlags.Shade),
                Bulb(0, h * 0.3, 0, w * 0.18),
            ]),

        new("kitchen-run", "Kitchen counter", "Kitchen & bath", 2.4, 0.62, 0.92, true, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("metal", "Sink & tap", "steel")],
            (w, d, h) =>
            {
                var p = Cabinet(w, d - 0.02, h - 0.04, 0.1, Math.Max(1, (int)Math.Round(w / 0.6)), "cabinets");
                p.Add(Box(-w / 2, w / 2, h - 0.04, h, -d / 2, d / 2, "counter"));
                p.Add(Box(w * 0.08, w * 0.08 + 0.55, h - 0.002, h + 0.004, -d / 2 + 0.12, d / 2 - 0.08, "metal"));
                p.Add(Cyl(w * 0.08 + 0.275, -d / 2 + 0.07, 0.016, h, h + 0.3, "metal", 8));
                p.Add(Box(w * 0.08 + 0.26, w * 0.08 + 0.29, h + 0.27, h + 0.3, -d / 2 + 0.07, -d / 2 + 0.25, "metal"));
                return p;
            }),
        new("wall-cabinets", "Wall cabinets", "Kitchen & bath", 2.4, 0.35, 0.72, true, Placement.Wall, 1.45, false, 0,
            [new("cabinets", "Cabinets", "sage-lacquer")],
            (w, d, h) =>
            {
                var p = new List<Part> { Box(-w / 2, w / 2, 0, h, -d / 2, d / 2 - 0.02, "cabinets") };
                var doors = Math.Max(1, (int)Math.Round(w / 0.6));
                var dw = w / doors;
                for (var i = 0; i < doors; i++)
                {
                    var x0 = -w / 2 + i * dw + 0.002;
                    p.Add(Box(x0, x0 + dw - 0.004, 0.003, h - 0.003, d / 2 - 0.02, d / 2, "cabinets"));
                }
                return p;
            }),
        new("island", "Kitchen island", "Kitchen & bath", 1.8, 0.95, 0.92, false, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble")],
            (w, d, h) =>
            {
                var p = Cabinet(w - 0.04, d - 0.3, h - 0.04, 0.1, Math.Max(1, (int)Math.Round(w / 0.6)), "cabinets");
                for (var i = 0; i < p.Count; i++)
                {
                    p[i] = p[i] with { Min = p[i].Min + new Vec3(0, 0, -0.13), Max = p[i].Max + new Vec3(0, 0, -0.13) };
                }
                p.Add(Box(-w / 2, w / 2, h - 0.04, h, -d / 2, d / 2, "counter"));
                return p;
            }),
        new("fridge", "Refrigerator", "Kitchen & bath", 0.75, 0.7, 1.85, true, Placement.Floor, 0, false, 0,
            [new("body", "Finish", "steel")],
            (w, d, h) =>
            [
                Box(-w / 2, w / 2, 0.02, h, -d / 2, d / 2 - 0.04, "body"),
                Box(-w / 2 + 0.003, w / 2 - 0.003, h * 0.62, h - 0.003, d / 2 - 0.04, d / 2, "body"),
                Box(-w / 2 + 0.003, w / 2 - 0.003, 0.03, h * 0.62 - 0.006, d / 2 - 0.04, d / 2, "body"),
                Box(w / 2 - 0.08, w / 2 - 0.06, h * 0.68, h * 0.9, d / 2, d / 2 + 0.03, "body"),
            ]),
        new("bathtub", "Bathtub", "Kitchen & bath", 1.7, 0.75, 0.56, true, Placement.Floor, 0, false, 0,
            [new("body", "Tub", "ceramic-white"), new("metal", "Tap", "chrome")],
            (w, d, h) =>
            [
                Box(-w / 2, w / 2, 0, 0.08, -d / 2, d / 2, "body"),
                Box(-w / 2, w / 2, 0.08, h, -d / 2, -d / 2 + 0.07, "body"),
                Box(-w / 2, w / 2, 0.08, h, d / 2 - 0.07, d / 2, "body"),
                Box(-w / 2, -w / 2 + 0.08, 0.08, h, -d / 2 + 0.07, d / 2 - 0.07, "body"),
                Box(w / 2 - 0.08, w / 2, 0.08, h, -d / 2 + 0.07, d / 2 - 0.07, "body"),
                Cyl(-w / 2 + 0.04, 0, 0.016, h, h + 0.22, "metal", 8),
                Box(-w / 2 + 0.03, -w / 2 + 0.2, h + 0.19, h + 0.22, -0.015, 0.015, "metal"),
            ]),
        new("vanity", "Vanity", "Kitchen & bath", 1.0, 0.5, 0.86, true, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinet", "oak"), new("counter", "Top", "travertine"), new("basin", "Basin", "ceramic-white"), new("metal", "Tap", "chrome")],
            (w, d, h) =>
            [
                Box(-w / 2, w / 2, 0.22, h - 0.03, -d / 2, d / 2 - 0.02, "cabinets"),
                Box(-w / 2 + 0.003, -0.003, 0.225, h - 0.035, d / 2 - 0.02, d / 2, "cabinets"),
                Box(0.003, w / 2 - 0.003, 0.225, h - 0.035, d / 2 - 0.02, d / 2, "cabinets"),
                Box(-w / 2, w / 2, h - 0.03, h, -d / 2, d / 2, "counter"),
                Box(-0.25, 0.25, h, h + 0.12, -d / 2 + 0.12, d / 2 - 0.06, "basin"),
                Cyl(0, -d / 2 + 0.06, 0.014, h, h + 0.26, "metal", 8),
                Box(-0.012, 0.012, h + 0.23, h + 0.26, -d / 2 + 0.06, -d / 2 + 0.2, "metal"),
            ]),
        new("wc", "WC", "Kitchen & bath", 0.38, 0.7, 0.8, true, Placement.Floor, 0, false, 0,
            [new("body", "Ceramic", "ceramic-white"), new("metal", "Flush plate", "chrome")],
            (w, d, h) =>
            [
                Box(-w / 2, w / 2, 0.36, h, -d / 2, -d / 2 + 0.17, "body"),
                Box(-0.12, 0.12, 0, 0.32, -d / 2 + 0.17, d / 2 - 0.2, "body"),
                Cyl(0, d / 2 - 0.2, Math.Min(w / 2, 0.19), 0.28, 0.4, "body", 20),
                Box(-0.13, 0.13, 0.28, 0.4, -d / 2 + 0.17, d / 2 - 0.2, "body"),
                Box(-0.07, 0.07, h - 0.12, h - 0.02, -d / 2 + 0.17, -d / 2 + 0.18, "metal"),
            ]),
        new("shower", "Shower", "Kitchen & bath", 0.9, 0.9, 2.05, true, Placement.Floor, 0, false, 0,
            [new("tray", "Tray", "ceramic-white"), new("metal", "Frame & head", "chrome")],
            (w, d, h) =>
            [
                Box(-w / 2, w / 2, 0, 0.05, -d / 2, d / 2, "tray"),
                // A fixed screen: a slim frame along the open side and a post at its end.
                Box(-w / 2, w * 0.1, h - 0.03, h, d / 2 - 0.02, d / 2, "metal"),
                Box(w * 0.1 - 0.02, w * 0.1, 0.05, h, d / 2 - 0.02, d / 2, "metal"),
                Box(-w / 2, -w / 2 + 0.02, 0.05, h, d / 2 - 0.02, d / 2, "metal"),
                Cyl(0, -d / 2 + 0.05, 0.012, 0.9, h - 0.05, "metal", 8),
                Cyl(0, -d / 2 + 0.2, 0.1, h - 0.1, h - 0.08, "metal", 16),
                Box(-0.01, 0.01, h - 0.08, h - 0.05, -d / 2 + 0.03, -d / 2 + 0.2, "metal"),
            ]),

        new("rug", "Rug", "Décor", 2.4, 1.7, 0.012, false, Placement.Floor, 0, false, 0,
            [new("fabric", "Weave", "rug-ivory")],
            (w, d, h) => [Box(-w / 2, w / 2, 0, h, -d / 2, d / 2, "fabric")]),
        new("plant", "Fiddle-leaf plant", "Décor", 0.55, 0.55, 1.45, false, Placement.Floor, 0, false, 0,
            [new("pot", "Planter", "ceramic-clay"), new("foliage", "Foliage", "foliage", false), new("wood", "Stem", "walnut", false)],
            Plant),
        new("tv", "Screen", "Décor", 1.4, 0.05, 0.82, true, Placement.Wall, 0.95, false, 0,
            [new("screen", "Screen", "screen", false)],
            (w, d, h) => [Box(-w / 2, w / 2, 0, h, -d / 2, d / 2, "screen")]),
        new("wall-art", "Framed print", "Décor", 0.9, 0.04, 0.66, true, Placement.Wall, 1.25, false, 0,
            [new("frame", "Frame", "black-ash"), new("art", "Print", "art", false)],
            (w, d, h) =>
            [
                Box(-w / 2, w / 2, 0, h, -d / 2, d / 2 - 0.006, "frame"),
                Box(-w / 2 + 0.05, w / 2 - 0.05, 0.05, h - 0.05, d / 2 - 0.006, d / 2, "art"),
            ]),
        new("mirror", "Mirror", "Décor", 0.62, 0.035, 1.6, true, Placement.Wall, 0.3, false, 0,
            [new("frame", "Frame", "brass"), new("mirror", "Glass", "mirror", false)],
            (w, d, h) =>
            [
                Box(-w / 2, w / 2, 0, h, -d / 2, d / 2 - 0.004, "frame"),
                Box(-w / 2 + 0.03, w / 2 - 0.03, 0.03, h - 0.03, d / 2 - 0.004, d / 2, "mirror"),
            ]),
        new("vase", "Vase", "Décor", 0.2, 0.2, 0.36, false, Placement.Surface, 0, false, 0,
            [new("body", "Glaze", "ceramic-clay")],
            (w, d, h) =>
            [
                Cyl(0, 0, w * 0.42, 0, h * 0.68, "body", 16),
                Cyl(0, 0, w * 0.2, h * 0.68, h, "body", 12),
            ]),
    ];

    private static readonly Dictionary<string, FurnitureDef> ById = All.ToDictionary(f => f.Id);

    public static FurnitureDef? Find(string id) => ById.TryGetValue(id, out var f) ? f : null;

    public static FurnitureDef Get(string id) => ById[id];
}
