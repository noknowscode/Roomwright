using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Editing;

/// <summary>
/// One finish on a scheme's sample board: the material, its schedule code (FL-01, WL-01, FB-01…),
/// where it is used, and roughly how much of the home it covers, in square metres.
/// </summary>
public sealed record Sample(string MaterialId, string Code, string Where, double Area, bool Large);

/// <summary>
/// The scheme as an interior designer pins it up: floors and walls as large samples, then the
/// fabrics, woods and metals as chips, each keyed with a finish-schedule code as on a drawing set.
/// </summary>
public static class SampleBoard
{
    private enum Part { Floor, Walls, Other }

    private sealed record Use(string MaterialId, Part Part, string Name, double Area, string? ItemId = null);

    public static IReadOnlyList<Sample> For(Project p)
    {
        var uses = new List<Use>();
        foreach (var room in PlanModel.For(p).Rooms.OrderByDescending(r => r.FloorArea))
        {
            var id = room.Info.Id;
            uses.Add(new(Edits.FinishOf(p, Scheme.RoomFloorKey(id), Materials.DefaultFloor), Part.Floor, room.Info.Name, room.FloorArea));
            var walls = Polygon.Perimeter(room.Polygon) * room.Info.CeilingHeight;
            uses.Add(new(Edits.FinishOf(p, Scheme.RoomWallsKey(id), Materials.DefaultWalls), Part.Walls, room.Info.Name, walls));
        }
        foreach (var item in p.Items)
        {
            if (Furniture.Find(item.CatalogId) is not { } def)
            {
                continue;
            }
            var area = Math.Max(0.05, item.Width * item.Depth);
            foreach (var slot in def.Slots.Where(s => s.Editable))
            {
                uses.Add(new(Edits.FinishOf(p, Scheme.ItemSlotKey(item.Id, slot.Name), slot.DefaultMaterial), Part.Other, def.Name, area, item.Id));
            }
        }
        if (p.Openings.Length > 0)
        {
            uses.Add(new(Edits.FinishOf(p, Scheme.FrameKey, Materials.DefaultFrame), Part.Other, "Window frames", 0.1));
        }
        if (p.Openings.Any(o => o.Kind == OpeningKind.Door))
        {
            uses.Add(new(Edits.FinishOf(p, Scheme.DoorKey, Materials.DefaultDoor), Part.Other, "Doors", 0.2));
        }

        var samples = uses
            .GroupBy(u => u.MaterialId)
            .Select(g =>
            {
                var m = Materials.Get(g.Key);
                var large = g.Any(u => u.Part is Part.Floor or Part.Walls);
                return (Material: m, Large: large, Area: g.Sum(u => u.Area), Where: Describe(g.ToList()),
                    Prefix: g.Any(u => u.Part == Part.Floor) ? "FL" : g.Any(u => u.Part == Part.Walls) ? "WL" : PrefixOf(m.Group));
            })
            .Where(s => s.Material.Group is not (MaterialGroup.Glass or MaterialGroup.Fixed))
            // Floors lead, then walls, then the chips by kind; the most used first within each.
            .OrderBy(s => s.Prefix == "FL" ? -2 : s.Prefix == "WL" ? -1 : (int)s.Material.Group)
            .ThenByDescending(s => s.Area)
            .ToList();

        var numbers = new Dictionary<string, int>();
        return samples.Select(s =>
        {
            numbers[s.Prefix] = numbers.GetValueOrDefault(s.Prefix) + 1;
            return new Sample(s.Material.Id, $"{s.Prefix}-{numbers[s.Prefix]:00}", s.Where, s.Area, s.Large);
        }).ToList();
    }

    /// <summary>"Floors · Living, Bedroom", "Walls · Bath", "Dining chair ×4 · Armchair".</summary>
    private static string Describe(List<Use> uses)
    {
        var parts = new List<string>();
        var floors = uses.Where(u => u.Part == Part.Floor).Select(u => u.Name).Distinct().ToList();
        if (floors.Count > 0)
        {
            parts.Add($"{(floors.Count == 1 ? "Floor" : "Floors")} · {string.Join(", ", floors)}");
        }
        var walls = uses.Where(u => u.Part == Part.Walls).Select(u => u.Name).Distinct().ToList();
        if (walls.Count > 0)
        {
            parts.Add($"Walls · {string.Join(", ", walls)}");
        }
        // One count per piece, not per slot: a chair with oak legs and an oak seat is one chair.
        var pieces = uses.Where(u => u.Part == Part.Other)
            .GroupBy(u => u.Name)
            .Select(g => (Name: g.Key, Count: g.Select(u => u.ItemId ?? u.Name).Distinct().Count(), Area: g.Sum(u => u.Area)))
            .OrderByDescending(x => x.Area)
            .Select(x => x.Count > 1 ? $"{x.Name} ×{x.Count}" : x.Name);
        parts.AddRange(pieces);
        return string.Join(" · ", parts);
    }

    private static string PrefixOf(MaterialGroup g) => g switch
    {
        MaterialGroup.Fabric => "FB",
        MaterialGroup.Wood => "WD",
        MaterialGroup.Metal => "MT",
        MaterialGroup.Stone => "ST",
        MaterialGroup.Ceramic => "CR",
        MaterialGroup.Walls => "PT",
        _ => "FN",
    };
}
