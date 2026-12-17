namespace Roomwright.Core.Catalog;

/// <summary>
/// The floor a piece needs around it to be used, in metres from its footprint: in front (local +Y), at each
/// side and behind. Side zones start <see cref="SideStart"/> from the back, so a bed's sides leave room for
/// nightstands at the head. <see cref="Companions"/> may stand inside the zone (chairs at a table).
/// </summary>
public sealed record Clearance(
    double Front,
    string Purpose,
    double Sides = 0,
    double Back = 0,
    double SideStart = 0,
    params string[] Companions)
{
    public bool Allows(string catalogId) => Companions.Contains(catalogId);
}

/// <summary>
/// Planning clearances per catalogue piece: the floor each needs to be used. Passing by is a separate
/// question, answered by the circulation routes. Values follow common planning practice, NKBA kitchen and bath
/// guidelines and ADA reach ranges, rounded; see the spec's Standards table. Pieces with no entry need none.
/// </summary>
public static class Clearances
{
    private static readonly Dictionary<string, Clearance> ById = new()
    {
        ["sofa"] = new(0.35, "knee room"),
        ["armchair"] = new(0.35, "knee room"),
        // Chairs pull out from the long sides; the ends are judged as circulation, like every walkway. A banquette
        // stands in the pull-out on its side: diners slide in along it. Stools stand in it at a counter-height table.
        ["dining-table"] = new(0.9, "chair pull-out", Back: 0.9, Companions: ["dining-chair", "office-chair", "banquette", "counter-stool"]),
        ["desk"] = new(0.9, "chair", Companions: ["office-chair", "dining-chair"]),
        ["tv-console"] = new(0.6, "access"),
        ["sideboard"] = new(0.7, "doors and drawers"),
        ["bookcase"] = new(0.6, "reach"),
        ["pantry-shelves"] = new(0.6, "reach"),
        ["wardrobe"] = new(0.9, "doors and dressing"),
        ["bed"] = new(0.6, "getting in", Sides: 0.6, SideStart: 0.45, Companions: ["nightstand"]),
        ["kitchen-run"] = new(1.0, "work aisle"),
        // The working side faces the counter run (the island's back); its other sides are walkways, and stools tuck
        // under the overhang on the seating side.
        ["island"] = new(0, "work aisle", Back: 1.0, Companions: ["counter-stool"]),
        ["fridge"] = new(0.9, "door swing"),
        ["oven-tower"] = new(1.0, "oven door"),
        ["range"] = new(1.0, "oven door"),
        ["washer"] = new(0.9, "loading"),
        ["dryer"] = new(0.9, "loading"),
        ["pantry"] = new(0.9, "doors"),
        ["bathtub"] = new(0.6, "getting in"),
        ["vanity"] = new(0.7, "standing at the basin"),
        ["wc"] = new(0.6, "seating", Sides: 0.2),
        ["shower"] = new(0.6, "stepping out"),
    };

    /// <summary>The space a piece needs in front of it; a variant needs what its base piece needs (<see cref="Furniture.BaseOf"/>).</summary>
    public static Clearance? For(string catalogId) =>
        ById.TryGetValue(Furniture.BaseOf(catalogId), out var c) ? c : null;
}
