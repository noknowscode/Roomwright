using System.Collections.Immutable;
using Roomwright.Core.Model;

namespace Roomwright.Core.Catalog;

/// <summary>
/// A named interior style: which material each kind of surface takes. Rooms go by their uses: a bath
/// takes the wet floor and walls, a bedroom its own walls, every other room the main floor and walls.
/// Furniture goes by piece (<see cref="Pieces"/>, keyed <c>catalogId:slot</c>), then by the slot's
/// catalogue default (<see cref="Remap"/>). A slot the style says nothing about keeps its default.
/// </summary>
public sealed record InteriorStyle(
    string Id,
    string Name,
    string Description,
    string Floor,
    string WetFloor,
    string Walls,
    string BedroomWalls,
    string WetWalls,
    string Frame,
    string Door,
    (string First, string Second) Dot,
    ImmutableDictionary<string, string> Remap,
    ImmutableDictionary<string, string> Pieces)
{
    public string FloorFor(RoomUses uses) => uses.HasFlag(RoomUses.Bathing) ? WetFloor : Floor;

    public string WallsFor(RoomUses uses) =>
        uses.HasFlag(RoomUses.Bathing) ? WetWalls
        : uses.HasFlag(RoomUses.Sleeping) && !uses.HasFlag(RoomUses.Living) ? BedroomWalls
        : Walls;

    /// <summary>
    /// The material for a furniture slot, or null where the style leaves the catalogue default. A variant takes its
    /// base piece's finishes (<see cref="Furniture.BaseOf"/>), so plain counters and the sink counter match the sink run.
    /// </summary>
    public string? ForSlot(string catalogId, string slot, string defaultMaterial) =>
        Pieces.TryGetValue($"{Furniture.BaseOf(catalogId)}:{slot}", out var piece) ? piece
        : Remap.TryGetValue(defaultMaterial, out var mapped) ? mapped
        : null;

    /// <summary>Every material the style names.</summary>
    public IEnumerable<string> MaterialIds =>
        new[] { Floor, WetFloor, Walls, BedroomWalls, WetWalls, Frame, Door, Dot.First, Dot.Second }
            .Concat(Remap.Values).Concat(Pieces.Values);
}

public static class InteriorStyles
{
    private static ImmutableDictionary<string, string> Map(params (string From, string To)[] pairs) =>
        pairs.ToImmutableDictionary(p => p.From, p => p.To);

    public static readonly IReadOnlyList<InteriorStyle> All =
    [
        new("scandinavian", "Scandinavian", "Pale ash, white walls and soft grey wool, with matte black for line.",
            Floor: "ash-planks", WetFloor: "marble-tile",
            Walls: "chalk-white", BedroomWalls: "fog", WetWalls: "subway-tile",
            Frame: "white-lacquer", Door: "white-lacquer",
            Dot: ("ash-planks", "fog"),
            Remap: Map(("oak", "ash"), ("walnut", "ash"), ("black-ash", "ash"), ("sage-lacquer", "white-lacquer"),
                ("travertine", "marble"), ("brass", "black-metal"), ("velvet-rust", "wool-charcoal"), ("ceramic-clay", "ceramic-white")),
            Pieces: Map(("sofa:fabric", "pebble"), ("bed:headboard", "pebble"))),

        new("japandi", "Japandi", "Warm oak against black ash, limewash walls, linen and jute.",
            Floor: "oak-planks", WetFloor: "travertine",
            Walls: "limewash", BedroomWalls: "limewash", WetWalls: "limewash",
            Frame: "black-metal", Door: "oak",
            Dot: ("oak-planks", "black-ash"),
            Remap: Map(("walnut", "black-ash"), ("white-lacquer", "oak"), ("sage-lacquer", "oak"), ("marble", "travertine"),
                ("brass", "black-metal"), ("chrome", "black-metal"), ("boucle", "linen"), ("velvet-rust", "jute"), ("rug-ivory", "jute")),
            Pieces: Map(("armchair:fabric", "wool-charcoal"), ("kitchen-run:metal", "black-metal"))),

        new("mid-century", "Mid-century Modern", "Walnut and brass, oak herringbone and terrazzo, with mustard and cognac.",
            Floor: "herringbone", WetFloor: "terrazzo",
            Walls: "warm-white", BedroomWalls: "clay", WetWalls: "subway-tile",
            Frame: "walnut", Door: "walnut",
            Dot: ("walnut", "mustard"),
            Remap: Map(("oak", "walnut"), ("black-ash", "walnut"), ("white-lacquer", "walnut"), ("sage-lacquer", "walnut"),
                ("black-metal", "brass"), ("chrome", "brass"), ("travertine", "terrazzo"),
                ("linen", "mustard"), ("boucle", "leather-cognac"), ("wool-charcoal", "leather-cognac")),
            Pieces: Map(("bed:bedding", "linen"), ("bed:headboard", "walnut"))),

        new("coastal", "Coastal", "Limed oak, sea-mist walls, chambray and jute, with brushed steel.",
            Floor: "limed-planks", WetFloor: "marble-tile",
            Walls: "chalk-white", BedroomWalls: "sea-mist", WetWalls: "subway-tile",
            Frame: "white-lacquer", Door: "white-lacquer",
            Dot: ("limed-planks", "chambray"),
            Remap: Map(("oak", "ash"), ("walnut", "ash"), ("black-ash", "ash"), ("sage-lacquer", "white-lacquer"),
                ("travertine", "marble"), ("brass", "steel"), ("black-metal", "steel"),
                ("velvet-rust", "chambray"), ("rug-ivory", "jute"), ("wool-charcoal", "linen"), ("ceramic-clay", "ceramic-white")),
            Pieces: Map(("armchair:fabric", "chambray"))),

        new("farmhouse", "Modern Farmhouse", "Rustic oak and white beadboard, soapstone and black metal, linen and leather.",
            Floor: "rustic-planks", WetFloor: "slate-tile",
            Walls: "warm-white", BedroomWalls: "beadboard", WetWalls: "subway-tile",
            Frame: "black-metal", Door: "reclaimed",
            Dot: ("beadboard", "black-metal"),
            Remap: Map(("oak", "reclaimed"), ("walnut", "reclaimed"), ("black-ash", "black-metal"), ("sage-lacquer", "white-lacquer"),
                ("marble", "soapstone"), ("travertine", "soapstone"), ("brass", "black-metal"), ("chrome", "black-metal"),
                ("boucle", "linen"), ("velvet-rust", "wool-charcoal"), ("rug-ivory", "rug-indigo")),
            Pieces: Map(("island:cabinets", "black-ash"), ("armchair:fabric", "leather-cognac"),
                ("kitchen-run:metal", "black-metal"), ("dining-table:legs", "black-metal"))),
    ];

    public static InteriorStyle? Find(string? id) => id is null ? null : All.FirstOrDefault(s => s.Id == id);

    /// <summary>
    /// The material on a finish key: the scheme's own choice, then its style's, then
    /// <paramref name="fallback"/>, the catalogue default (for a furniture slot, the slot's default).
    /// </summary>
    public static string Resolve(Project project, Scheme scheme, string key, string fallback)
    {
        var own = scheme.Finish(key);
        if (own is not null && Materials.Exists(own))
        {
            return own;
        }
        var styled = Find(scheme.Style) is { } style ? StyledFinish(style, project, key, fallback) : null;
        return styled is not null && Materials.Exists(styled) ? styled : fallback;
    }

    /// <summary>The material on one furniture slot, as <see cref="Resolve"/>, for a caller that already holds the item.</summary>
    public static string ResolveSlot(Scheme scheme, Item item, SlotDef slot)
    {
        var own = scheme.Finish(Scheme.ItemSlotKey(item.Id, slot.Name));
        if (own is not null && Materials.Exists(own))
        {
            return own;
        }
        var styled = Find(scheme.Style)?.ForSlot(item.CatalogId, slot.Name, slot.DefaultMaterial);
        return styled is not null && Materials.Exists(styled) ? styled : slot.DefaultMaterial;
    }

    /// <summary>The style's material for a key built by <see cref="Scheme"/>'s key helpers, or null.</summary>
    private static string? StyledFinish(InteriorStyle style, Project project, string key, string fallback)
    {
        switch (key)
        {
            case Scheme.FrameKey:
                return style.Frame;
            case Scheme.DoorKey:
                return style.Door;
        }
        var (kind, id, part) = Split(key);
        return kind switch
        {
            "room" when part == "floor" => style.FloorFor(project.FindRoom(id)?.Uses ?? RoomUses.None),
            "room" when part == "walls" => style.WallsFor(project.FindRoom(id)?.Uses ?? RoomUses.None),
            "item" => project.FindItem(id) is { } item ? style.ForSlot(item.CatalogId, part, fallback) : null,
            _ => null,
        };
    }

    /// <summary><c>room:{id}:floor</c> → (room, id, floor). The id sits between the first and the last colon.</summary>
    private static (string Kind, string Id, string Part) Split(string key)
    {
        var first = key.IndexOf(':');
        var last = key.LastIndexOf(':');
        return first < 0 || last <= first ? ("", "", "") : (key[..first], key[(first + 1)..last], key[(last + 1)..]);
    }
}
