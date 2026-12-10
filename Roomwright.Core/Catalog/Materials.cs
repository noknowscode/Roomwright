using Roomwright.Core.Geometry;

namespace Roomwright.Core.Catalog;

public enum MaterialGroup
{
    Flooring,
    Walls,
    Fabric,
    Wood,
    Stone,
    Metal,
    Ceramic,
    Glass,
    Fixed,
}

public enum Pattern
{
    None,
    Planks,
    WidePlanks,
    Herringbone,
    Tiles,
    Subway,
    Terrazzo,
    Marble,
    Concrete,
    Plaster,
    Weave,
    Boucle,
    Slats,
    WoodGrain,
    Art,
    Brushed,
}

/// <summary>
/// A surface finish. Colours are linear RGB. The look is procedural (see <see cref="Textures"/>):
/// these are stand-ins for scanned materials, tuned to read correctly in the renderer.
/// </summary>
public sealed record MaterialDef(
    string Id,
    string Name,
    MaterialGroup Group,
    Vec3 BaseColor,
    double Roughness,
    double Coat,
    double Metallic,
    Pattern Pattern,
    Vec3 Accent,
    double Scale = 1.0,
    bool IsGlass = false)
{
    public string Swatch => "#" + Hex(BaseColor);

    private static string Hex(Vec3 c)
    {
        static int B(double v) => (int)Math.Round(Math.Clamp(Vec3.LinearToSrgb(Math.Clamp(v, 0, 1)), 0, 1) * 255);
        return $"{B(c.X):X2}{B(c.Y):X2}{B(c.Z):X2}";
    }
}

public static class Materials
{
    private static MaterialDef M(string id, string name, MaterialGroup g, string hex, double rough, double coat, double metal, Pattern p, string accent, double scale = 1) =>
        new(id, name, g, Vec3.FromSrgbHex(hex), rough, coat, metal, p, Vec3.FromSrgbHex(accent), scale);

    public static readonly IReadOnlyList<MaterialDef> All =
    [
        // Flooring
        M("oak-planks", "Natural oak", MaterialGroup.Flooring, "#B48A5E", 0.45, 0.35, 0, Pattern.Planks, "#8C6540"),
        M("walnut-planks", "Smoked walnut", MaterialGroup.Flooring, "#6A4A33", 0.4, 0.4, 0, Pattern.WidePlanks, "#4A3222"),
        M("ash-planks", "Pale ash", MaterialGroup.Flooring, "#D6C3A3", 0.5, 0.3, 0, Pattern.Planks, "#B8A27E"),
        M("herringbone", "Oak herringbone", MaterialGroup.Flooring, "#BC9161", 0.45, 0.35, 0, Pattern.Herringbone, "#91693F"),
        M("concrete", "Polished concrete", MaterialGroup.Flooring, "#A7A49E", 0.3, 0.45, 0, Pattern.Concrete, "#8E8B85"),
        M("terrazzo", "Terrazzo", MaterialGroup.Flooring, "#E4DED3", 0.25, 0.5, 0, Pattern.Terrazzo, "#9C8E7B"),
        M("marble-tile", "Carrara tile", MaterialGroup.Flooring, "#E9E7E3", 0.15, 0.6, 0, Pattern.Marble, "#9EA2A6"),
        M("slate-tile", "Slate tile", MaterialGroup.Flooring, "#4E5357", 0.55, 0.2, 0, Pattern.Tiles, "#2E3134"),
        M("wool-carpet", "Wool carpet", MaterialGroup.Flooring, "#9C968C", 0.95, 0, 0, Pattern.Boucle, "#857F75"),
        M("whitewash-planks", "Whitewashed oak", MaterialGroup.Flooring, "#DCD3C4", 0.5, 0.3, 0, Pattern.Planks, "#C2B6A2"),
        M("rustic-planks", "Rustic oak", MaterialGroup.Flooring, "#A27954", 0.55, 0.25, 0, Pattern.WidePlanks, "#775639"),

        // Walls
        M("warm-white", "Warm white", MaterialGroup.Walls, "#EFEBE3", 0.9, 0.02, 0, Pattern.Plaster, "#E3DED4"),
        M("chalk-white", "Chalk white", MaterialGroup.Walls, "#F5F5F2", 0.9, 0.02, 0, Pattern.None, "#EDEDEA"),
        M("sage", "Sage", MaterialGroup.Walls, "#A7B29B", 0.9, 0.02, 0, Pattern.Plaster, "#98A38C"),
        M("clay", "Clay", MaterialGroup.Walls, "#C08A6E", 0.9, 0.02, 0, Pattern.Plaster, "#AE7A5F"),
        M("ink-blue", "Ink blue", MaterialGroup.Walls, "#34435B", 0.85, 0.03, 0, Pattern.None, "#2C394E"),
        M("limewash", "Limewash stone", MaterialGroup.Walls, "#D8CEBE", 0.95, 0, 0, Pattern.Concrete, "#C7BBA8"),
        M("subway-tile", "White subway tile", MaterialGroup.Walls, "#F1F0EC", 0.15, 0.6, 0, Pattern.Subway, "#C9C6BF"),
        M("oak-slats", "Oak slats", MaterialGroup.Walls, "#B08657", 0.5, 0.2, 0, Pattern.Slats, "#3A2B1E"),
        M("fog", "Fog", MaterialGroup.Walls, "#D3D5D2", 0.9, 0.02, 0, Pattern.Plaster, "#C6C8C4"),
        M("sea-mist", "Sea mist", MaterialGroup.Walls, "#C3D2D5", 0.9, 0.02, 0, Pattern.Plaster, "#B4C4C7"),
        M("beadboard", "White beadboard", MaterialGroup.Walls, "#EDEAE3", 0.6, 0.15, 0, Pattern.Slats, "#CDC7BC"),

        // Fabrics
        M("linen", "Natural linen", MaterialGroup.Fabric, "#CFC5B4", 0.95, 0, 0, Pattern.Weave, "#BDB29F"),
        M("boucle", "Cream bouclé", MaterialGroup.Fabric, "#E6DFD2", 0.98, 0, 0, Pattern.Boucle, "#D4CBBB"),
        M("velvet-emerald", "Emerald velvet", MaterialGroup.Fabric, "#2D5A47", 0.7, 0.08, 0, Pattern.Weave, "#21463A"),
        M("velvet-rust", "Rust velvet", MaterialGroup.Fabric, "#9A4C2E", 0.7, 0.08, 0, Pattern.Weave, "#7C3B23"),
        M("wool-charcoal", "Charcoal wool", MaterialGroup.Fabric, "#4A4B4D", 0.95, 0, 0, Pattern.Weave, "#3A3B3D"),
        M("leather-cognac", "Cognac leather", MaterialGroup.Fabric, "#8F5532", 0.45, 0.25, 0, Pattern.None, "#6E3F24"),
        M("rug-ivory", "Ivory flatweave", MaterialGroup.Fabric, "#DCD3C2", 0.98, 0, 0, Pattern.Weave, "#B9AE99"),
        M("rug-indigo", "Indigo flatweave", MaterialGroup.Fabric, "#3B4A6B", 0.98, 0, 0, Pattern.Weave, "#C9C2B2"),
        M("pebble", "Pebble wool", MaterialGroup.Fabric, "#B7B5AF", 0.95, 0, 0, Pattern.Weave, "#A4A29C"),
        M("jute", "Jute", MaterialGroup.Fabric, "#B89F76", 0.98, 0, 0, Pattern.Weave, "#9C845E"),
        M("chambray", "Chambray", MaterialGroup.Fabric, "#8DA2B4", 0.95, 0, 0, Pattern.Weave, "#7A8FA1"),
        M("mustard", "Mustard wool", MaterialGroup.Fabric, "#C2973C", 0.95, 0, 0, Pattern.Weave, "#A47D2C"),

        // Wood
        M("oak", "Oak", MaterialGroup.Wood, "#B99063", 0.5, 0.25, 0, Pattern.WoodGrain, "#97714A"),
        M("walnut", "Walnut", MaterialGroup.Wood, "#6B4A32", 0.45, 0.3, 0, Pattern.WoodGrain, "#4D3423"),
        M("black-ash", "Black ash", MaterialGroup.Wood, "#2B2926", 0.5, 0.25, 0, Pattern.WoodGrain, "#1C1A18"),
        M("ash", "Pale ash", MaterialGroup.Wood, "#D4BE9A", 0.5, 0.25, 0, Pattern.WoodGrain, "#B9A07B"),
        M("reclaimed", "Reclaimed pine", MaterialGroup.Wood, "#9A7450", 0.6, 0.15, 0, Pattern.WoodGrain, "#6F5236"),
        M("white-lacquer", "White lacquer", MaterialGroup.Wood, "#EEECE7", 0.2, 0.55, 0, Pattern.None, "#E6E3DC"),
        M("sage-lacquer", "Sage lacquer", MaterialGroup.Wood, "#8E9C86", 0.25, 0.5, 0, Pattern.None, "#7F8D77"),

        // Stone & ceramic
        M("marble", "White marble", MaterialGroup.Stone, "#ECEAE6", 0.12, 0.65, 0, Pattern.Marble, "#A2A6AA"),
        M("travertine", "Travertine", MaterialGroup.Stone, "#D9C8AE", 0.35, 0.35, 0, Pattern.Terrazzo, "#BFA987"),
        M("soapstone", "Soapstone", MaterialGroup.Stone, "#55595B", 0.3, 0.4, 0, Pattern.Marble, "#7A7F82"),
        M("ceramic-white", "Glazed ceramic", MaterialGroup.Ceramic, "#F3F2EE", 0.08, 0.7, 0, Pattern.None, "#E6E4DE"),
        M("ceramic-clay", "Terracotta", MaterialGroup.Ceramic, "#B8673F", 0.7, 0.1, 0, Pattern.None, "#9C5532"),

        // Metal
        M("brass", "Brushed brass", MaterialGroup.Metal, "#C9A15A", 0.3, 0, 1, Pattern.Brushed, "#B08A47"),
        M("black-metal", "Matte black", MaterialGroup.Metal, "#262626", 0.55, 0, 0.6, Pattern.None, "#1C1C1C"),
        M("steel", "Brushed steel", MaterialGroup.Metal, "#B8BBBE", 0.28, 0, 1, Pattern.Brushed, "#9FA2A5"),
        M("chrome", "Polished chrome", MaterialGroup.Metal, "#D8DADC", 0.05, 0, 1, Pattern.None, "#C8CACC"),

        // Fixed materials used by the scene builder
        M("mirror", "Mirror", MaterialGroup.Fixed, "#E8EAEB", 0.0, 0, 1, Pattern.None, "#E8EAEB"),
        M("screen", "Screen", MaterialGroup.Fixed, "#0E0F11", 0.08, 0.6, 0, Pattern.None, "#0E0F11"),
        M("ceiling", "Ceiling white", MaterialGroup.Fixed, "#F2F1EE", 0.95, 0, 0, Pattern.None, "#F2F1EE"),
        M("exterior", "Exterior render", MaterialGroup.Fixed, "#CFCAC1", 0.95, 0, 0, Pattern.Concrete, "#BEB8AE"),
        M("ground", "Paving", MaterialGroup.Fixed, "#8E8A82", 0.9, 0, 0, Pattern.Tiles, "#77736B", 3),
        M("foliage", "Foliage", MaterialGroup.Fixed, "#3F6634", 0.8, 0.05, 0, Pattern.Boucle, "#2F5226"),
        M("art", "Print", MaterialGroup.Fixed, "#E7E1D5", 0.85, 0.05, 0, Pattern.Art, "#C35F3C"),
        M("paper", "Book spines", MaterialGroup.Fixed, "#C9BBA2", 0.8, 0.05, 0, Pattern.None, "#C9BBA2"),
        M("shade", "Lamp shade", MaterialGroup.Fixed, "#F1E6D2", 0.95, 0, 0, Pattern.Weave, "#E8DCC6"),
        new MaterialDef("glass", "Glass", MaterialGroup.Glass, new Vec3(0.92, 0.95, 0.95), 0, 1, 0, Pattern.None, new Vec3(0.9, 0.93, 0.93), 1, IsGlass: true),
    ];

    private static readonly Dictionary<string, MaterialDef> ById = All.ToDictionary(m => m.Id);
    private static readonly Dictionary<string, int> IndexById = All.Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i);

    public static MaterialDef Get(string id) => ById.TryGetValue(id, out var m) ? m : ById["warm-white"];
    public static int IndexOf(string id) => IndexById.TryGetValue(id, out var i) ? i : IndexById["warm-white"];
    public static bool Exists(string id) => ById.ContainsKey(id);

    public const string DefaultFloor = "oak-planks";
    public const string DefaultWalls = "warm-white";
    public const string DefaultFrame = "black-metal";
    public const string DefaultDoor = "white-lacquer";

    public static IEnumerable<MaterialDef> Group(MaterialGroup g) => All.Where(m => m.Group == g);
}
