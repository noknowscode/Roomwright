using System.Collections.Immutable;
using Roomwright.Core.Geometry;

namespace Roomwright.Core.Model;

/// <summary>How lengths read: metric in metres, centimetres or millimetres, or imperial in feet and inches or inches alone.</summary>
public enum UnitSystem
{
    Metres,
    Centimetres,
    Millimetres,
    FeetInches,
    Inches,
}

/// <summary>
/// The whole design. Immutable: every edit produces a new instance, so the undo history is a list
/// of snapshots and readers (canvases, the renderer) can hold one without locking.
/// </summary>
public sealed record Project
{
    /// <summary>File format. Version 2 added columns, stairs, structural walls, room uses, the brief and the section line.</summary>
    public int FormatVersion { get; init; } = CurrentFormat;

    public const int CurrentFormat = 2;
    public string Name { get; init; } = "Untitled";
    public ImmutableArray<Wall> Walls { get; init; } = [];
    public ImmutableArray<Opening> Openings { get; init; } = [];
    public ImmutableArray<Item> Items { get; init; } = [];

    /// <summary>Persistent room identity (name, ceiling). Room polygons are detected from the walls.</summary>
    public ImmutableArray<RoomInfo> Rooms { get; init; } = [];

    /// <summary>Free-standing structure: columns and piers. Always fixed.</summary>
    public ImmutableArray<Column> Columns { get; init; } = [];

    /// <summary>Straight flights to the floor above. Always fixed.</summary>
    public ImmutableArray<Stair> Stairs { get; init; } = [];

    /// <summary>What the home has to do: the numbers the checks and test fits work to.</summary>
    public Brief Brief { get; init; } = new();

    /// <summary>The cut line for the section view, or none.</summary>
    public SectionLine? Section { get; init; }

    public ImmutableArray<Scheme> Schemes { get; init; } = [Scheme.CreateDefault("scheme-a", "Scheme A")];
    public string ActiveSchemeId { get; init; } = "scheme-a";
    public ImmutableArray<Viewpoint> Viewpoints { get; init; } = [];

    public double DefaultWallHeight { get; init; } = 2.7;
    public double DefaultWallThickness { get; init; } = 0.12;

    /// <summary>The unit lengths show in. The model is always metres; this is how the drawing reads.</summary>
    public UnitSystem Units { get; init; } = UnitSystem.Metres;

    public Scheme ActiveScheme => Schemes.FirstOrDefault(s => s.Id == ActiveSchemeId) ?? Schemes[0];

    public Wall? FindWall(string id) => Walls.FirstOrDefault(w => w.Id == id);
    public Opening? FindOpening(string id) => Openings.FirstOrDefault(o => o.Id == id);
    public Item? FindItem(string id) => Items.FirstOrDefault(i => i.Id == id);
    public RoomInfo? FindRoom(string id) => Rooms.FirstOrDefault(r => r.Id == id);
    public Column? FindColumn(string id) => Columns.FirstOrDefault(c => c.Id == id);
    public Stair? FindStair(string id) => Stairs.FirstOrDefault(s => s.Id == id);

    public Project WithScheme(Scheme scheme) =>
        this with { Schemes = Schemes.Select(s => s.Id == scheme.Id ? scheme : s).ToImmutableArray() };

    public Project ReplaceItem(Item item) =>
        this with { Items = Items.Select(i => i.Id == item.Id ? item : i).ToImmutableArray() };

    public Project ReplaceWall(Wall wall) =>
        this with { Walls = Walls.Select(w => w.Id == wall.Id ? wall : w).ToImmutableArray() };

    public Project ReplaceOpening(Opening opening) =>
        this with { Openings = Openings.Select(o => o.Id == opening.Id ? opening : o).ToImmutableArray() };

    public Project ReplaceRoom(RoomInfo room) =>
        this with { Rooms = Rooms.Select(r => r.Id == room.Id ? room : r).ToImmutableArray() };

    public Project ReplaceColumn(Column column) =>
        this with { Columns = Columns.Select(c => c.Id == column.Id ? column : c).ToImmutableArray() };

    public Project ReplaceStair(Stair stair) =>
        this with { Stairs = Stairs.Select(s => s.Id == stair.Id ? stair : s).ToImmutableArray() };
}

/// <summary>
/// A straight wall between two plan points (its centreline), with thickness and height in metres.
/// A <see cref="Structural"/> wall carries load: it is drawn in poché and room dimension edits leave it in place.
/// </summary>
public sealed record Wall(string Id, Vec2 A, Vec2 B, double Thickness, double Height, bool Structural = false)
{
    public double Length => A.DistanceTo(B);
    public Vec2 Direction => (B - A).Normalized();

    /// <summary>Left-hand normal in the math frame: Direction rotated +90°.</summary>
    public Vec2 Normal => Direction.Perp();

    public Vec2 PointAt(double distanceFromA) => A + Direction * distanceFromA;
}

public enum OpeningKind
{
    Door,
    Window,
    Passage,
}

/// <summary>How a door opens: one hinged leaf, a hinged pair (French), a panel sliding along the wall face, or folding panels.</summary>
public enum DoorType
{
    Hinged,
    French,
    Sliding,
    Bifold,
}

/// <summary>The top of a door or passage: square, a shallow segmental arch, or a round (semicircular) arch.</summary>
public enum OpeningHead
{
    Square,
    Segmental,
    Round,
}

/// <summary>
/// A door, window or open passage cut into a wall. <see cref="Offset"/> is the distance from the
/// wall's A end to the opening's centre. <see cref="Height"/> runs from the sill to the top of the head,
/// the crown of an arch.
/// </summary>
public sealed record Opening(
    string Id,
    string WallId,
    OpeningKind Kind,
    double Offset,
    double Width,
    double Height,
    double Sill,
    bool SwingToNormalSide = false,
    bool HingeAtEnd = false,
    DoorType DoorType = DoorType.Hinged,
    OpeningHead Head = OpeningHead.Square)
{
    public static Opening CreateDefault(OpeningKind kind, string wallId, double offset) => kind switch
    {
        OpeningKind.Door => new Opening(Ids.New("d"), wallId, kind, offset, 0.85, 2.05, 0),
        OpeningKind.Window => new Opening(Ids.New("n"), wallId, kind, offset, 1.4, 1.5, 0.85),
        _ => new Opening(Ids.New("p"), wallId, kind, offset, 1.2, 2.2, 0),
    };

    public string DisplayName => Kind switch
    {
        OpeningKind.Door => DoorType switch
        {
            DoorType.French => "French doors",
            DoorType.Sliding => "Sliding door",
            DoorType.Bifold => "Bifold door",
            _ => Head == OpeningHead.Square ? "Door" : "Arched door",
        },
        OpeningKind.Window => "Window",
        _ => Head == OpeningHead.Square ? "Passage" : "Archway",
    };
}

/// <summary>
/// A placed catalogue item. Position is the footprint centre on the plan; rotation is in degrees;
/// size is width (local X) × depth (local Y on the plan) × height. The item's front faces local +Y.
/// A <see cref="Fixed"/> item is built in (plumbing, a fitted kitchen): test fits leave it where it is.
/// </summary>
public sealed record Item(
    string Id,
    string CatalogId,
    Vec2 Position,
    double Rotation,
    double Width,
    double Depth,
    double Height,
    double Elevation = 0,
    bool Fixed = false)
{
    public double RotationRadians => Rotation * Math.PI / 180;

    public Vec2 LocalToPlan(Vec2 local) => Position + local.Rotate(RotationRadians);

    public Vec2 PlanToLocal(Vec2 plan) => (plan - Position).Rotate(-RotationRadians);

    /// <summary>Front direction on the plan.</summary>
    public Vec2 Front => new Vec2(0, 1).Rotate(RotationRadians);

    public Vec2[] Footprint()
    {
        var hw = Width / 2;
        var hd = Depth / 2;
        return
        [
            LocalToPlan(new Vec2(-hw, -hd)),
            LocalToPlan(new Vec2(hw, -hd)),
            LocalToPlan(new Vec2(hw, hd)),
            LocalToPlan(new Vec2(-hw, hd)),
        ];
    }
}

/// <summary>
/// Persistent identity for a detected room. <see cref="Anchor"/> is a point inside it, used to match the room after edits.
/// <see cref="Uses"/> says what the room is for; an open-plan room has several.
/// </summary>
public sealed record RoomInfo(string Id, string Name, Vec2 Anchor, double CeilingHeight, RoomUses Uses = RoomUses.None);

/// <summary>What a room is for. Checks and test fits work from these, never from the room's name.</summary>
[Flags]
public enum RoomUses
{
    None = 0,
    Living = 1,
    Kitchen = 2,
    Dining = 4,
    Sleeping = 8,
    Bathing = 16,
    Work = 32,
    Storage = 64,
    Hall = 128,
}

public static class RoomUse
{
    /// <summary>The uses in the order the brief lists them.</summary>
    public static readonly RoomUses[] All =
        [RoomUses.Living, RoomUses.Kitchen, RoomUses.Dining, RoomUses.Sleeping, RoomUses.Bathing, RoomUses.Work, RoomUses.Storage, RoomUses.Hall];

    public static string Label(RoomUses use) => use switch
    {
        RoomUses.Living => "Living",
        RoomUses.Kitchen => "Kitchen",
        RoomUses.Dining => "Dining",
        RoomUses.Sleeping => "Sleeping",
        RoomUses.Bathing => "Bathing",
        RoomUses.Work => "Work",
        RoomUses.Storage => "Storage",
        RoomUses.Hall => "Hall",
        _ => "Unassigned",
    };

    /// <summary>A best guess from a room's name, for files saved before rooms had uses.</summary>
    public static RoomUses Infer(string name)
    {
        var n = name.ToLowerInvariant();
        var uses = RoomUses.None;
        if (n.Contains("living") || n.Contains("lounge") || n.Contains("salon")) uses |= RoomUses.Living;
        if (n.Contains("kitchen") || n.Contains("cuisine")) uses |= RoomUses.Kitchen;
        if (n.Contains("dining")) uses |= RoomUses.Dining;
        if (n.Contains("bed") || n.Contains("chambre")) uses |= RoomUses.Sleeping;
        if (n.Contains("bath") || n.Contains("wc") || n.Contains("toilet") || n.Contains("shower") || n.Contains("salle de bain")) uses |= RoomUses.Bathing;
        if (n.Contains("office") || n.Contains("study") || n.Contains("work") || n.Contains("bureau")) uses |= RoomUses.Work;
        if (n.Contains("storage") || n.Contains("closet") || n.Contains("pantry")) uses |= RoomUses.Storage;
        if (n.Contains("hall") || n.Contains("entry") || n.Contains("corridor")) uses |= RoomUses.Hall;
        // An open-plan living room with a kitchen almost always eats in it.
        if (uses.HasFlag(RoomUses.Living) && uses.HasFlag(RoomUses.Kitchen)) uses |= RoomUses.Dining;
        return uses;
    }
}

/// <summary>
/// A column or pier, full height. Position is the centre; width and depth are along the rotated local axes.
/// </summary>
public sealed record Column(string Id, Vec2 Position, double Width, double Depth, double Rotation = 0, bool Round = false)
{
    public static Column CreateDefault(Vec2 position) => new(Ids.New("c"), position, 0.3, 0.3);

    public double RotationRadians => Rotation * Math.PI / 180;

    public Vec2[] Footprint()
    {
        if (Round)
        {
            return Polygon.Circle(Position, Width / 2, 20);
        }
        var r = RotationRadians;
        var hw = Width / 2;
        var hd = Depth / 2;
        return [Position + new Vec2(-hw, -hd).Rotate(r), Position + new Vec2(hw, -hd).Rotate(r), Position + new Vec2(hw, hd).Rotate(r), Position + new Vec2(-hw, hd).Rotate(r)];
    }
}

/// <summary>Which way a stair leaves this floor: up to the floor above, or down to the one below.</summary>
public enum StairDirection
{
    Up,
    Down,
}

/// <summary>
/// A straight flight. Position is the centre of its footprint. Travel runs along local +Y (rotated by
/// <see cref="Rotation"/> degrees) from the end on this floor at −Length/2: an up stair climbs from its
/// foot there, a down stair descends from its head there through a well in the floor.
/// <see cref="Rise"/> is floor to floor.
/// </summary>
public sealed record Stair(string Id, Vec2 Position, double Rotation, double Width, double Length, int Risers, double Rise,
    StairDirection Direction = StairDirection.Up)
{
    public static Stair CreateDefault(Vec2 position, double rise) =>
        new(Ids.New("s"), position, 0, 0.9, 3.75, 16, Math.Round(rise, 3));

    public double RotationRadians => Rotation * Math.PI / 180;

    public bool GoesDown => Direction == StairDirection.Down;

    /// <summary>The plan direction of travel, away from the end on this floor.</summary>
    public Vec2 Travel => new Vec2(0, 1).Rotate(RotationRadians);

    /// <summary>Treads between the floors: one fewer than the risers, the last riser landing on the other floor.</summary>
    public int Treads => Math.Max(1, Risers - 1);

    public double RiserHeight => Rise / Math.Max(1, Risers);

    public double Going => Length / Treads;

    /// <summary>The middle of the end on this floor: the foot of an up stair, the head of a down stair.</summary>
    public Vec2 Start => Position - Travel * (Length / 2);

    /// <summary>The middle of the far end.</summary>
    public Vec2 End => Position + Travel * (Length / 2);

    /// <summary>
    /// How far along the stair, from the end on this floor, a side entry is open when a wall closes that end:
    /// a square beside the end step, or the whole stair when it is shorter than wide.
    /// </summary>
    public double SideEntry => Math.Min(Width, Length);

    public Vec2 LocalToPlan(Vec2 local) => Position + local.Rotate(RotationRadians);

    public Vec2[] Footprint()
    {
        var hw = Width / 2;
        var hl = Length / 2;
        return [LocalToPlan(new Vec2(-hw, -hl)), LocalToPlan(new Vec2(hw, -hl)), LocalToPlan(new Vec2(hw, hl)), LocalToPlan(new Vec2(-hw, hl))];
    }
}

/// <summary>
/// What the home has to do. <see cref="Storage"/> is metres of wardrobe, shelving and sideboard;
/// <see cref="StepFree"/> asks for an accessible home, which turns access warnings into failures.
/// </summary>
public sealed record Brief(
    int Occupants = 2,
    int Bedrooms = 1,
    int DiningSeats = 4,
    int Desks = 0,
    double Storage = 2.4,
    bool StepFree = false);

/// <summary>A vertical section cut along A→B, looking to the cut's left (its +Normal side) unless <see cref="Flip"/>.</summary>
public sealed record SectionLine(Vec2 A, Vec2 B, bool Flip = false)
{
    public Vec2 Direction => (B - A).Normalized();

    /// <summary>The direction the section looks in, on the plan.</summary>
    public Vec2 Looking => Flip ? -Direction.Perp() : Direction.Perp();
}

public enum SkyKind
{
    Clear,
    Overcast,
}

/// <summary>Light conditions for a scheme. Time of day in hours; north is the plan direction of north, in degrees from "up".</summary>
public sealed record Atmosphere(
    double TimeOfDay = 15.5,
    SkyKind Sky = SkyKind.Clear,
    double NorthDegrees = 0,
    bool LampsOn = true,
    double LampWarmth = 0.6,
    double LampIntensity = 1.0,
    double ExposureBias = 0);

/// <summary>
/// A finish scheme: material choices and atmosphere layered over the shared layout. Finish keys are
/// <c>room:{id}:floor</c>, <c>room:{id}:walls</c>, <c>item:{id}:{slot}</c>, <c>openings:frame</c>, <c>openings:door</c>.
/// A key the scheme doesn't set takes its <see cref="Style"/>'s material, then the catalogue default.
/// </summary>
public sealed record Scheme(string Id, string Name, ImmutableDictionary<string, string> Finishes, Atmosphere Atmosphere)
{
    public static Scheme CreateDefault(string id, string name) =>
        new(id, name, ImmutableDictionary<string, string>.Empty, new Atmosphere());

    /// <summary>The interior style the scheme follows, by id, or none. Files from before styles load without one.</summary>
    public string? Style { get; init; }

    /// <summary>The material set on the key in this scheme, ignoring its style. Read finishes through <c>InteriorStyles.Resolve</c>.</summary>
    public string? Finish(string key) => Finishes.TryGetValue(key, out var v) ? v : null;

    public Scheme WithFinish(string key, string materialId) => this with { Finishes = Finishes.SetItem(key, materialId) };

    public static string RoomFloorKey(string roomId) => $"room:{roomId}:floor";
    public static string RoomWallsKey(string roomId) => $"room:{roomId}:walls";
    public static string ItemSlotKey(string itemId, string slot) => $"item:{itemId}:{slot}";
    public const string FrameKey = "openings:frame";
    public const string DoorKey = "openings:door";
}

/// <summary>Orbit-style camera pose: the eye sits <see cref="Distance"/> from <see cref="Target"/> at yaw/pitch (radians).</summary>
public readonly record struct CameraPose(Vec3 Target, double Distance, double Yaw, double Pitch, double FovDegrees)
{
    public Vec3 Eye => Target + new Vec3(
        Math.Cos(Pitch) * Math.Sin(Yaw),
        Math.Sin(Pitch),
        Math.Cos(Pitch) * Math.Cos(Yaw)) * Distance;

    public static CameraPose FromEyeTarget(Vec3 eye, Vec3 target, double fov)
    {
        var d = eye - target;
        var dist = Math.Max(0.05, d.Length);
        var pitch = Math.Asin(Math.Clamp(d.Y / dist, -1, 1));
        var yaw = Math.Atan2(d.X, d.Z);
        return new CameraPose(target, dist, yaw, pitch, fov);
    }

    public static CameraPose Lerp(CameraPose a, CameraPose b, double t)
    {
        var dy = b.Yaw - a.Yaw;
        while (dy > Math.PI) dy -= 2 * Math.PI;
        while (dy < -Math.PI) dy += 2 * Math.PI;
        return new CameraPose(
            Vec3.Lerp(a.Target, b.Target, t),
            a.Distance * Math.Pow(b.Distance / a.Distance, t),
            a.Yaw + dy * t,
            a.Pitch + (b.Pitch - a.Pitch) * t,
            a.FovDegrees + (b.FovDegrees - a.FovDegrees) * t);
    }
}

public sealed record Viewpoint(string Id, string Name, CameraPose Pose, bool StraightVerticals);

public static class Ids
{
    public static string New(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];
}
