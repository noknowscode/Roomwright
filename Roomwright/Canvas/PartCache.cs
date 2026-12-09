using System.Collections.Concurrent;
using Roomwright.Core.Catalog;
using Roomwright.Core.Model;

namespace Roomwright.Canvas;

/// <summary>Furniture parts per size, so plan symbols and previews don't rebuild them every frame.</summary>
public static class PartCache
{
    private static readonly ConcurrentDictionary<(string, double, double, double), IReadOnlyList<Part>> Cache = new();

    public static IReadOnlyList<Part> For(FurnitureDef def, double width, double depth, double height)
    {
        var key = (def.Id, Math.Round(width, 3), Math.Round(depth, 3), Math.Round(height, 3));
        if (Cache.Count > 4000)
        {
            Cache.Clear();
        }
        return Cache.GetOrAdd(key, k => def.Build(k.Item2, k.Item3, k.Item4));
    }

    public static IReadOnlyList<Part> For(Item item) =>
        Furniture.Find(item.CatalogId) is { } def ? For(def, item.Width, item.Depth, item.Height) : [];
}
