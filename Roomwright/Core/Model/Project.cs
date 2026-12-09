using System.Collections.Immutable;
using Roomwright.Core.Geometry;

namespace Roomwright.Core.Model;

/// <summary>
/// The whole design. Immutable: every edit produces a new instance, so the undo history is a list
/// of snapshots and readers (canvases, the renderer) can hold one without locking.
/// </summary>
public sealed record Project
{
    public int FormatVersion { get; init; } = 1;
    public string Name { get; init; } = "Untitled";
    public ImmutableArray<Wall> Walls { get; init; } = [];
    public ImmutableArray<Opening> Openings { get; init; } = [];
    public ImmutableArray<Item> Items { get; init; } = [];

    /// <summary>Persistent room identity (name, ceiling). Room polygons are detected from the walls.</summary>
    public ImmutableArray<RoomInfo> Rooms { get; init; } = [];

    public ImmutableArray<Scheme> Schemes { get; init; } = [Scheme.CreateDefault("scheme-a", "Scheme A")];
    public string ActiveSchemeId { get; init; } = "scheme-a";
    public ImmutableArray<Viewpoint> Viewpoints { get; init; } = [];

    public double DefaultWallHeight { get; init; } = 2.7;
    public double DefaultWallThickness { get; init; } = 0.12;

    public Scheme ActiveScheme => Schemes.FirstOrDefault(s => s.Id == ActiveSchemeId) ?? Schemes[0];

    public Wall? FindWall(string id) => Walls.FirstOrDefault(w => w.Id == id);
    public Opening? FindOpening(string id) => Openings.FirstOrDefault(o => o.Id == id);
    public Item? FindItem(string id) => Items.FirstOrDefault(i => i.Id == id);
    public RoomInfo? FindRoom(string id) => Rooms.FirstOrDefault(r => r.Id == id);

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
}

/// <summary>A straight wall between two plan points (its centreline), with thickness and height in metres.</summary>
public sealed record Wall(string Id, Vec2 A, Vec2 B, double Thickness, double Height)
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

/// <summary>
/// A door, window or open passage cut into a wall. <see cref="Offset"/> is the distance from the
/// wall's A end to the opening's centre.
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
    bool HingeAtEnd = false)
{
    public static Opening CreateDefault(OpeningKind kind, string wallId, double offset) => kind switch
    {
        OpeningKind.Door => new Opening(Ids.New("d"), wallId, kind, offset, 0.85, 2.05, 0),
        OpeningKind.Window => new Opening(Ids.New("n"), wallId, kind, offset, 1.4, 1.5, 0.85),
        _ => new Opening(Ids.New("p"), wallId, kind, offset, 1.2, 2.2, 0),
    };

    public string DisplayName => Kind switch
    {
        OpeningKind.Door => "Door",
        OpeningKind.Window => "Window",
        _ => "Passage",
    };
}

/// <summary>
/// A placed catalogue item. Position is the footprint centre on the plan; rotation is in degrees;
/// size is width (local X) × depth (local Y on the plan) × height. The item's front faces local +Y.
/// </summary>
public sealed record Item(
    string Id,
    string CatalogId,
    Vec2 Position,
    double Rotation,
    double Width,
    double Depth,
    double Height,
    double Elevation = 0)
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

/// <summary>Persistent identity for a detected room. <see cref="Anchor"/> is a point inside it, used to match the room after edits.</summary>
public sealed record RoomInfo(string Id, string Name, Vec2 Anchor, double CeilingHeight);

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
/// </summary>
public sealed record Scheme(string Id, string Name, ImmutableDictionary<string, string> Finishes, Atmosphere Atmosphere)
{
    public static Scheme CreateDefault(string id, string name) =>
        new(id, name, ImmutableDictionary<string, string>.Empty, new Atmosphere());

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
