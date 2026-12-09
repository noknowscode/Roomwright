using Roomwright.Core.Catalog;
using Roomwright.Core.Model;

namespace Roomwright.Core.Editing;

public enum PaintSurface { Floor, Walls, Item, Opening }

/// <summary>What a paint click lands on. <see cref="Slot"/> is known when the 3D view picked an exact part.</summary>
public sealed record PaintTarget(PaintSurface Surface, string Id, string? Slot = null);

public static class Paint
{
    /// <summary>
    /// The finish key a material goes to, and a label for feedback ("Sofa · Upholstery"). For furniture
    /// without an exact part, the first editable slot whose default material is the same kind
    /// (fabric on upholstery, wood on legs) wins, so a click does what the material suggests.
    /// </summary>
    public static (string Key, string Label)? Resolve(Project p, PaintTarget target, MaterialDef material)
    {
        switch (target.Surface)
        {
            case PaintSurface.Floor:
                return (Scheme.RoomFloorKey(target.Id), $"{p.FindRoom(target.Id)?.Name ?? "Room"} floor");
            case PaintSurface.Walls:
                return (Scheme.RoomWallsKey(target.Id), $"{p.FindRoom(target.Id)?.Name ?? "Room"} walls");
            case PaintSurface.Opening:
            {
                var o = p.FindOpening(target.Id);
                if (o is null)
                {
                    return null;
                }
                var key = o.Kind == OpeningKind.Window || material.Group == MaterialGroup.Metal ? Scheme.FrameKey : Scheme.DoorKey;
                return (key, key == Scheme.FrameKey ? "Window and door frames" : "Doors and casings");
            }
            default:
            {
                var item = p.FindItem(target.Id);
                var def = item is null ? null : Furniture.Find(item.CatalogId);
                if (item is null || def is null)
                {
                    return null;
                }
                var editable = def.Slots.Where(s => s.Editable).ToList();
                if (editable.Count == 0)
                {
                    return null;
                }
                var slot = editable.FirstOrDefault(s => s.Name == target.Slot)
                    ?? editable.FirstOrDefault(s => Materials.Get(s.DefaultMaterial).Group == material.Group)
                    ?? editable[0];
                return (Scheme.ItemSlotKey(item.Id, slot.Name), $"{def.Name} · {slot.Label}");
            }
        }
    }
}
