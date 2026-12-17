using System.Runtime.CompilerServices;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;

namespace Roomwright.Canvas;

public enum FaceRole : byte { Floor, Rug, Solid, WallSide, WallTop, Glass, Glow, Cut }

/// <summary>The face across one edge of a mesh face, on the same solid: its normal (zero when there is none), and
/// whether the edge is smooth (between facets of a cylinder or a sphere), which only draws as a silhouette.</summary>
public readonly record struct EdgeNeighbor(Vec3 Normal, bool Smooth);

public sealed class MeshFace
{
    public required Vec3[] Points { get; init; }
    public required Vec3 Normal { get; init; }
    public required Vec3 Albedo { get; init; }
    public Vec3 Emission { get; init; }
    public required FaceRole Role { get; init; }
    public int Entity { get; init; } = -1;
    /// <summary>Index into <c>Materials.All</c>, or −1 for tinted or unknown surfaces.</summary>
    public int Material { get; init; } = -1;
    /// <summary>Bit i set: edge Points[i]→Points[i+1] is a real edge of the object (drawn as a hairline).</summary>
    public byte Edges { get; init; } = 0xFF;
    public Vec3 Center { get; init; }
    /// <summary>Per edge, the face across it on the same solid. Null when unknown (a clipped face): every drawn edge is then an outline.</summary>
    public EdgeNeighbor[]? Neighbors { get; init; }
    /// <summary>Seams, joints and screws lying on this face, already clipped to it.</summary>
    public SurfaceMark[]? Marks { get; init; }
    /// <summary>Openings through a floor face (stairwells), in the face's plane.</summary>
    public Vec3[][]? Holes { get; init; }
    /// <summary>
    /// Wall faces this face sits just in front of (skirting, architraves, a frame on the wall). The
    /// painter draws it after them: centroid depth alone can put a tall wall tile over thin trim.
    /// </summary>
    public MeshFace[]? Hosts { get; set; }
    /// <summary>
    /// Wall faces this face lies wholly behind, close by (a window frame set back in its opening). Wherever
    /// the two overlap on screen the wall is in front, so the painter draws this face before them.
    /// </summary>
    public MeshFace[]? Behind { get; set; }
    /// <summary>How many hosts stand behind this face, one behind another (a button on a panel on a door is 2). The mesh
    /// lists faces by it, so the painter meets every host before the faces standing on it.</summary>
    public int HostLevel { get; set; }
}

/// <summary>Faces for the painter's-algorithm preview, built once per <see cref="RenderScene"/>.</summary>
public sealed class ModelMesh
{
    private static readonly ConditionalWeakTable<RenderScene, ModelMesh> Cache = new();

    public required IReadOnlyList<MeshFace> Faces { get; init; }
    public required IReadOnlyList<(Vec2[] Footprint, double Height)> Shadows { get; init; }
    public required (Vec3 Min, Vec3 Max) Bounds { get; init; }

    public static ModelMesh For(RenderScene scene) => Cache.GetValue(scene, Build);

    /// <summary>Depth of the floor slab a section draws under the rooms.</summary>
    public const double SlabDepth = 0.2;

    private static readonly ConditionalWeakTable<ModelMesh, SectionSlot> Sections = new();

    private sealed class SectionSlot
    {
        // Swapped whole, so a reader on the render thread never sees a line paired with another line's mesh.
        public (SectionLine Line, ModelMesh Mesh)? Last;
    }

    /// <summary>The scene's mesh cut by a section, or the whole mesh when there is none. The last cut per scene is kept.</summary>
    public static ModelMesh For(RenderScene scene, SectionLine? section)
    {
        var mesh = For(scene);
        if (section is null)
        {
            return mesh;
        }
        var slot = Sections.GetValue(mesh, _ => new SectionSlot());
        if (slot.Last is { } last && last.Line == section)
        {
            return last.Mesh;
        }
        var cut = Cut(scene, mesh, section);
        slot.Last = (section, cut);
        return cut;
    }

    /// <summary>
    /// Clips every face to the half the section looks into, then caps what the plane cuts: walls,
    /// columns, stairs and the slab in poché (openings stay open, since walls are already split around
    /// them), and furniture with a plain face of its own colour so it reads as solid.
    /// </summary>
    private static ModelMesh Cut(RenderScene scene, ModelMesh whole, SectionLine s)
    {
        var faces = new List<MeshFace>(whole.Faces.Count);
        foreach (var f in whole.Faces)
        {
            if (SectionCut.Clip(f.Points, f.Edges, s) is not { } kept)
            {
                continue;
            }
            faces.Add(ReferenceEquals(kept.Points, f.Points) ? f : new MeshFace
            {
                Points = kept.Points,
                Normal = f.Normal,
                Albedo = f.Albedo,
                Emission = f.Emission,
                Role = f.Role,
                Entity = f.Entity,
                Material = f.Material,
                Edges = kept.Edges,
                Center = Average(kept.Points),
                Marks = f.Marks?.Where(m => SectionCut.Side(s, m.A.ToPlan()) >= 0 && SectionCut.Side(s, m.B.ToPlan()) >= 0).ToArray(),
                Hosts = f.Hosts,
                Behind = f.Behind,
            });
        }

        var toViewer = new Vec3(-s.Looking.X, 0, -s.Looking.Y);
        void Cap(Vec2 a, Vec2 b, double y0, double y1, FaceRole role, Vec3 albedo, int entity, int material)
        {
            Vec3[] q = [new(a.X, y0, a.Y), new(b.X, y0, b.Y), new(b.X, y1, b.Y), new(a.X, y1, a.Y)];
            faces.Add(new MeshFace { Points = q, Normal = toViewer, Albedo = albedo, Role = role, Entity = entity, Material = material, Edges = 0x0F, Center = Average(q) });
        }

        foreach (var prim in scene.Prims)
        {
            if (prim is not PrismPrim p || p.Surface.Kind is SurfaceKind.Ceiling or SurfaceKind.Glass || p.Y1 - p.Y0 < 0.03)
            {
                continue;
            }
            var surface = p.Surface;
            var kind = surface.Entity >= 0 ? scene.Entities[surface.Entity].Kind : (EntityKind?)null;
            var structure = surface.Kind == SurfaceKind.Wall || kind is EntityKind.Column or EntityKind.Stair;
            var albedo = AlbedoOf(surface);
            var role = structure ? FaceRole.Cut : surface.Kind is SurfaceKind.Shade or SurfaceKind.Emitter ? FaceRole.Glow : FaceRole.Solid;
            foreach (var (from, to) in SectionCut.Spans(p.Polygon, s))
            {
                Cap(SectionCut.At(s, from), SectionCut.At(s, to), p.Y0, p.Y1, role, albedo, surface.Entity, structure ? -1 : MaterialOf(surface));
            }
        }
        if (SectionCut.Extent(scene.Project, s) is { } extent)
        {
            Cap(SectionCut.At(s, extent.From), SectionCut.At(s, extent.To), -SlabDepth, 0, FaceRole.Cut, Vec3.One * 0.2, -1, -1);
        }

        var shadows = new List<(Vec2[], double)>();
        foreach (var (footprint, height) in whole.Shadows)
        {
            if (SectionCut.Clip(footprint, s) is { } kept)
            {
                shadows.Add((kept, height));
            }
        }
        FindHosts(faces);
        FindPartHosts(faces);
        return new ModelMesh { Faces = faces, Shadows = shadows, Bounds = BoundsOf(faces) };
    }

    /// <summary>How far in front of a wall face a face may stand and still count as fixed to it, in metres.</summary>
    private const double HostReach = 0.15;

    /// <summary>How far behind a wall face, and how far to either side of it, a face is still sorted against it.</summary>
    private const double BehindReach = 0.4;

    /// <summary>
    /// Sorts faces near a wall by which side of each wall tile's plane they lie on. A thin face standing on a wall
    /// face (within <see cref="HostReach"/>) is linked to the tiles behind it, and a face wholly behind a tile's
    /// plane (a frame set back in its opening) to that tile. Plane separation is exact where centroids are not.
    /// </summary>
    private static void FindHosts(List<MeshFace> faces)
    {
        const double cell = 1.0;
        var grid = new Dictionary<(int, int), List<MeshFace>>();
        static (int, int, int, int) Cells(IEnumerable<Vec3> pts, double pad)
        {
            double x0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, z1 = double.MinValue;
            foreach (var p in pts)
            {
                x0 = Math.Min(x0, p.X);
                z0 = Math.Min(z0, p.Z);
                x1 = Math.Max(x1, p.X);
                z1 = Math.Max(z1, p.Z);
            }
            return ((int)Math.Floor((x0 - pad) / cell), (int)Math.Floor((z0 - pad) / cell), (int)Math.Floor((x1 + pad) / cell), (int)Math.Floor((z1 + pad) / cell));
        }
        foreach (var w in faces)
        {
            // Only upright wall faces host: a soffit has no along-the-wall axis to measure against.
            if (w.Role != FaceRole.WallSide || Math.Abs(w.Normal.Y) > 0.5)
            {
                continue;
            }
            var (cx0, cz0, cx1, cz1) = Cells(w.Points, BehindReach);
            for (var cx = cx0; cx <= cx1; cx++)
            {
                for (var cz = cz0; cz <= cz1; cz++)
                {
                    if (!grid.TryGetValue((cx, cz), out var list))
                    {
                        grid[(cx, cz)] = list = [];
                    }
                    list.Add(w);
                }
            }
        }
        if (grid.Count == 0)
        {
            return;
        }
        foreach (var f in faces)
        {
            if (f.Role is not (FaceRole.Solid or FaceRole.Glass or FaceRole.Glow))
            {
                continue;
            }
            List<MeshFace>? hosts = null;
            List<MeshFace>? behind = null;
            var (cx0, cz0, cx1, cz1) = Cells(f.Points, 0);
            for (var cx = cx0; cx <= cx1; cx++)
            {
                for (var cz = cz0; cz <= cz1; cz++)
                {
                    if (!grid.TryGetValue((cx, cz), out var list))
                    {
                        continue;
                    }
                    foreach (var w in list)
                    {
                        switch (SideOf(f, w))
                        {
                            case 1 when hosts is null || !hosts.Contains(w):
                                (hosts ??= []).Add(w);
                                break;
                            case -1 when behind is null || !behind.Contains(w):
                                (behind ??= []).Add(w);
                                break;
                        }
                    }
                }
            }
            f.Hosts = hosts?.ToArray();
            f.Behind = behind?.ToArray();
        }

        // 1: the face stands on the wall face; -1: it lies wholly behind it, close by; 0: neither.
        static int SideOf(MeshFace f, MeshFace w)
        {
            var o = w.Points[0];
            var n = w.Normal;
            var u = new Vec3(-n.Z, 0, n.X);
            double dMin = double.MaxValue, dMax = double.MinValue, fu0 = double.MaxValue, fu1 = double.MinValue, fy0 = double.MaxValue, fy1 = double.MinValue;
            foreach (var p in f.Points)
            {
                var r = p - o;
                var d = Vec3.Dot(r, n);
                dMin = Math.Min(dMin, d);
                dMax = Math.Max(dMax, d);
                var pu = Vec3.Dot(r, u);
                fu0 = Math.Min(fu0, pu);
                fu1 = Math.Max(fu1, pu);
                fy0 = Math.Min(fy0, p.Y);
                fy1 = Math.Max(fy1, p.Y);
            }
            var front = dMax > 1e-4 && dMax <= HostReach && dMin >= -0.5;
            var back = dMax <= 1e-4 && dMin < -1e-4 && dMin >= -BehindReach;
            if (!front && !back)
            {
                return 0;
            }
            double wu0 = double.MaxValue, wu1 = double.MinValue, wy0 = double.MaxValue, wy1 = double.MinValue;
            foreach (var p in w.Points)
            {
                var pu = Vec3.Dot(p - o, u);
                wu0 = Math.Min(wu0, pu);
                wu1 = Math.Max(wu1, pu);
                wy0 = Math.Min(wy0, p.Y);
                wy1 = Math.Max(wy1, p.Y);
            }
            if (back)
            {
                // Behind: close beside the tile is enough, since the opening's own frame sits off to its side.
                return Math.Min(fu1, wu1 + BehindReach) - Math.Max(fu0, wu0 - BehindReach) > 0
                    && Math.Min(fy1, wy1 + BehindReach) - Math.Max(fy0, wy0 - BehindReach) > 0 ? -1 : 0;
            }
            return Overlaps(fu0, fu1, wu0, wu1) && Overlaps(fy0, fy1, wy0, wy1) ? 1 : 0;
        }

    }

    /// <summary>How far in front of another face of the same piece a part may stand and count as mounted on it, in metres.</summary>
    private const double PartReach = 0.08;

    /// <summary>
    /// Links each face of a piece to the faces of the same piece it stands wholly in front of, close by: a knob on
    /// its control rail, an oven door on the carcass behind it. A face can never hide what lies wholly on its
    /// viewer's side, so the painter draws the part after it, where centroid depth alone can put a wide panel's
    /// centre nearer the eye than the door in front of it. Faces end up ordered so every host comes before its parts.
    /// </summary>
    private static void FindPartHosts(List<MeshFace> faces)
    {
        var byEntity = new Dictionary<int, List<(MeshFace Face, Vec3 Min, Vec3 Max)>>();
        foreach (var f in faces)
        {
            // A section cut shares faces with the whole mesh: keep only the wall hosts FindHosts just set.
            if (f.Hosts is { } linked && Array.Exists(linked, h => h.Role != FaceRole.WallSide))
            {
                var walls = Array.FindAll(linked, h => h.Role == FaceRole.WallSide);
                f.Hosts = walls.Length > 0 ? walls : null;
            }
            f.HostLevel = f.Hosts is null ? 0 : 1;
            if (f.Entity < 0 || f.Role is not (FaceRole.Solid or FaceRole.Glow) || f.Points.Length < 3)
            {
                continue;
            }
            if (!byEntity.TryGetValue(f.Entity, out var list))
            {
                byEntity[f.Entity] = list = [];
            }
            var (min, max) = BoundsOf(f.Points);
            list.Add((f, min, max));
        }
        foreach (var list in byEntity.Values)
        {
            var n = list.Count;
            var on = new List<int>?[n];
            for (var i = 0; i < n; i++)
            {
                var (a, aMin, aMax) = list[i];
                for (var j = i + 1; j < n; j++)
                {
                    var (b, bMin, bMax) = list[j];
                    if (aMin.X > bMax.X + PartReach || aMax.X < bMin.X - PartReach
                        || aMin.Y > bMax.Y + PartReach || aMax.Y < bMin.Y - PartReach
                        || aMin.Z > bMax.Z + PartReach || aMax.Z < bMin.Z - PartReach)
                    {
                        continue;
                    }
                    // Each in front of the other (a concave corner): neither can hide the other, so no order.
                    var ab = StandsOn(a, b);
                    if (ab == StandsOn(b, a))
                    {
                        continue;
                    }
                    if (ab)
                    {
                        (on[i] ??= []).Add(j);
                    }
                    else
                    {
                        (on[j] ??= []).Add(i);
                    }
                }
            }
            var state = new byte[n];
            for (var i = 0; i < n; i++)
            {
                Level(i);
                if (on[i] is { } hosts)
                {
                    var f = list[i].Face;
                    var parts = hosts.Select(h => list[h].Face);
                    f.Hosts = f.Hosts is { } walls ? [.. walls, .. parts] : parts.ToArray();
                }
            }

            // Longest chain of hosts behind a face; a cycle (never between parallel faces) counts as none.
            int Level(int i)
            {
                var f = list[i].Face;
                if (state[i] != 0)
                {
                    return state[i] == 2 ? f.HostLevel : 0;
                }
                state[i] = 1;
                if (on[i] is { } hosts)
                {
                    foreach (var h in hosts)
                    {
                        f.HostLevel = Math.Max(f.HostLevel, Level(h) + 1);
                    }
                }
                state[i] = 2;
                return f.HostLevel;
            }
        }
        faces.Sort((a, b) => a.HostLevel.CompareTo(b.HostLevel));

        // The part lies on the face's front side, within reach, and over it when seen square on.
        static bool StandsOn(MeshFace f, MeshFace w)
        {
            var n = w.Normal;
            var o = w.Points[0];
            var dMax = double.MinValue;
            foreach (var p in f.Points)
            {
                var d = Vec3.Dot(p - o, n);
                if (d < -1e-4 || d > PartReach)
                {
                    return false;
                }
                dMax = Math.Max(dMax, d);
            }
            if (dMax <= 1e-4)
            {
                return false;
            }
            var u = (w.Points[1] - o).Normalized();
            var v = Vec3.Cross(n, u);
            var (fu0, fu1, fv0, fv1) = Span(f.Points, o, u, v);
            var (wu0, wu1, wv0, wv1) = Span(w.Points, o, u, v);
            return Overlaps(fu0, fu1, wu0, wu1) && Overlaps(fv0, fv1, wv0, wv1);
        }

        static (double, double, double, double) Span(Vec3[] pts, Vec3 o, Vec3 u, Vec3 v)
        {
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            foreach (var p in pts)
            {
                var r = p - o;
                var pu = Vec3.Dot(r, u);
                var pv = Vec3.Dot(r, v);
                u0 = Math.Min(u0, pu);
                u1 = Math.Max(u1, pu);
                v0 = Math.Min(v0, pv);
                v1 = Math.Max(v1, pv);
            }
            return (u0, u1, v0, v1);
        }
    }

    private static (Vec3 Min, Vec3 Max) BoundsOf(Vec3[] pts)
    {
        var min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
        var max = new Vec3(double.MinValue, double.MinValue, double.MinValue);
        foreach (var p in pts)
        {
            min = new Vec3(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
            max = new Vec3(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
        }
        return (min, max);
    }

    // A face seen edge-on along an axis (a jamb's front against its reveal, the top of a skirting)
    // overlaps where it falls inside the wall face's span.
    private static bool Overlaps(double f0, double f1, double w0, double w1) =>
        f1 - f0 < 1e-4
            ? f0 > w0 + 1e-4 && f1 < w1 - 1e-4
            : Math.Min(f1, w1) - Math.Max(f0, w0) > 1e-4;

    private static Vec3 AlbedoOf(Surface s) =>
        s.HasTint ? s.Tint : s.Material >= 0 ? Textures.Average(Materials.All[s.Material]) : Vec3.One * 0.7;

    private static (Vec3 Min, Vec3 Max) BoundsOf(IReadOnlyList<MeshFace> faces)
    {
        if (faces.Count == 0)
        {
            return (new Vec3(-2, 0, -2), new Vec3(2, 2.7, 2));
        }
        var min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
        var max = new Vec3(double.MinValue, double.MinValue, double.MinValue);
        foreach (var f in faces)
        {
            foreach (var v in f.Points)
            {
                min = Vec3.Min(min, v);
                max = Vec3.Max(max, v);
            }
        }
        return (min, max);
    }

    /// <summary>How the sides of one prism meet other prisms face to face.</summary>
    /// <param name="Covered">Side i is hidden whole by another prism's side.</param>
    /// <param name="FlushTop">Side i is covered by a wall slice whose top is flush, so the top edge goes too.</param>
    /// <param name="Base">The height up to which side i is covered from below; the side is drawn above it.</param>
    /// <param name="Continues">The covering prism continues this one's sides (wall slices), so the edges between them go.</param>
    /// <param name="StartFlush">Up to what height side i runs on flush into a coplanar side of the prism before it: no edge there.</param>
    /// <param name="EndFlush">Up to what height side i runs on flush into a coplanar side of the prism after it.</param>
    /// <param name="CoverFrom">The height from which side i is covered up to its top by a wall slice that starts higher (the strips over an arch).</param>
    private sealed record SideCover(bool[] Covered, bool[] FlushTop, double[] Base, bool Continues, double[] StartFlush, double[] EndFlush, double[] CoverFrom)
    {
        /// <summary>The top lies flat against the underside of another prism (a frame head under its lintel).</summary>
        public bool TopHidden { get; set; }

        /// <summary>The underside lies flat on the top of another prism (a tread on its block).</summary>
        public bool BottomHidden { get; set; }

        public SideCover(int n, bool wall) : this(new bool[n], new bool[n], new double[n], wall, new double[n], new double[n], Enumerable.Repeat(double.MaxValue, n).ToArray())
        {
        }
    }

    /// <summary>
    /// Sides of prisms that another prism covers face to face: wall slices split around their openings,
    /// or the stacked blocks under a stair. A side covered whole isn't drawn, nor are the lines along it;
    /// a side covered from below is drawn only above the cover. Wall slices only cover wall slices,
    /// and other prisms only other prisms.
    /// </summary>
    private static Dictionary<PrismPrim, SideCover> CoveredSides(IReadOnlyList<Prim> prims)
    {
        static (long, long, long, long, bool) Key(Vec2 a, Vec2 b, bool wall) =>
            ((long)Math.Round(a.X * 1e4), (long)Math.Round(a.Y * 1e4), (long)Math.Round(b.X * 1e4), (long)Math.Round(b.Y * 1e4), wall);
        static bool Takes(PrismPrim p) =>
            p.Surface.Kind is not (SurfaceKind.Glass or SurfaceKind.Shade or SurfaceKind.Emitter or SurfaceKind.Ceiling);
        var sides = new Dictionary<(long, long, long, long, bool), List<(PrismPrim Prim, int Side)>>();
        foreach (var prim in prims)
        {
            if (prim is PrismPrim w && Takes(w))
            {
                var wall = w.Surface.Kind == SurfaceKind.Wall;
                for (var i = 0; i < w.Polygon.Length; i++)
                {
                    var key = Key(w.Polygon[i], w.Polygon[(i + 1) % w.Polygon.Length], wall);
                    if (!sides.TryGetValue(key, out var list))
                    {
                        sides[key] = list = [];
                    }
                    list.Add((w, i));
                }
            }
        }
        var result = new Dictionary<PrismPrim, SideCover>();
        foreach (var prim in prims)
        {
            if (prim is not PrismPrim w || !Takes(w))
            {
                continue;
            }
            var wall = w.Surface.Kind == SurfaceKind.Wall;
            var n = w.Polygon.Length;
            SideCover? cover = null;
            for (var i = 0; i < n; i++)
            {
                if (!sides.TryGetValue(Key(w.Polygon[(i + 1) % n], w.Polygon[i], wall), out var others))
                {
                    continue;
                }
                var reach = w.Y0;
                foreach (var (o, j) in others.OrderBy(o => o.Prim.Y0))
                {
                    if (wall && !ReferenceEquals(o, w) && o.Y0 > w.Y0 + 1e-4 && o.Y0 < w.Y1 - 1e-4 && o.Y1 >= w.Y1 - 1e-4)
                    {
                        // A slice beside this one that starts higher and runs to the top: the two are one face above its foot.
                        cover ??= new SideCover(n, wall);
                        cover.CoverFrom[i] = Math.Min(cover.CoverFrom[i], o.Y0);
                        cover.FlushTop[i] |= Math.Abs(o.Y1 - w.Y1) < 1e-4;
                    }
                    if (ReferenceEquals(o, w) || o.Y0 > reach + 1e-4)
                    {
                        continue;
                    }
                    reach = Math.Max(reach, o.Y1);
                    if (o.Y1 >= w.Y1 - 1e-4)
                    {
                        cover ??= new SideCover(n, wall);
                        cover.FlushTop[i] |= wall && Math.Abs(o.Y1 - w.Y1) < 1e-4 && o.Y0 <= w.Y0 + 1e-4;
                    }
                    if (wall || o.Y0 > w.Y0 + 1e-4)
                    {
                        continue;
                    }
                    // Stacked blocks side by side: where the other prism's sides carry on in line with this one's,
                    // the two read as one face up to the lower top.
                    var m = o.Polygon.Length;
                    var flushTo = Math.Min(o.Y1, w.Y1);
                    if (InLine(w.Polygon[(i + n - 1) % n], w.Polygon[i], o.Polygon[(j + 2) % m]))
                    {
                        cover ??= new SideCover(n, wall);
                        var before = (i + n - 1) % n;
                        cover.EndFlush[before] = Math.Max(cover.EndFlush[before], flushTo);
                    }
                    if (InLine(o.Polygon[(j + m - 1) % m], w.Polygon[(i + 1) % n], w.Polygon[(i + 2) % n]))
                    {
                        cover ??= new SideCover(n, wall);
                        var after = (i + 1) % n;
                        cover.StartFlush[after] = Math.Max(cover.StartFlush[after], flushTo);
                    }
                }
                if (reach >= w.Y1 - 1e-4)
                {
                    cover ??= new SideCover(n, wall);
                    cover.Covered[i] = true;
                }
                else if (!wall && reach > w.Y0 + 1e-4)
                {
                    cover ??= new SideCover(n, wall);
                    cover.Base[i] = reach;
                }
            }
            if (cover is not null)
            {
                result[w] = cover;
            }
        }
        HideContacts(prims, result);
        return result;
    }

    /// <summary>
    /// Faces of trim and furniture that lie flat inside a face of another prism turned the other way: a window
    /// jamb against its reveal, a frame head under its lintel, a tread on its block. They can never be seen,
    /// and drawn in painter's order they would show through whatever covers them.
    /// </summary>
    private static void HideContacts(IReadOnlyList<Prim> prims, Dictionary<PrismPrim, SideCover> result)
    {
        const double tol = 1e-4;
        static (int, int, long) Plane(Vec2 normal, double offset, long shift = 0) =>
            ((int)Math.Round(normal.X * 1e3), (int)Math.Round(normal.Y * 1e3), (long)Math.Round(offset * 1e3) + shift);
        var solids = prims.OfType<PrismPrim>()
            .Where(p => p.Surface.Kind is not (SurfaceKind.Glass or SurfaceKind.Shade or SurfaceKind.Emitter or SurfaceKind.Ceiling))
            .ToList();
        var sides = new Dictionary<(int, int, long), List<(PrismPrim P, Vec2 A, Vec2 B)>>();
        var bottoms = new Dictionary<long, List<PrismPrim>>();
        var tops = new Dictionary<long, List<PrismPrim>>();
        foreach (var p in solids)
        {
            var n = p.Polygon.Length;
            for (var i = 0; i < n; i++)
            {
                var a = p.Polygon[i];
                var b = p.Polygon[(i + 1) % n];
                var e = b - a;
                var len = e.Length;
                if (len < 1e-5)
                {
                    continue;
                }
                var nrm = new Vec2(e.Y / len, -e.X / len);
                var key = Plane(nrm, nrm.X * a.X + nrm.Y * a.Y);
                if (!sides.TryGetValue(key, out var list))
                {
                    sides[key] = list = [];
                }
                list.Add((p, a, b));
            }
            Add(bottoms, (long)Math.Round(p.Y0 * 1e4), p);
            Add(tops, (long)Math.Round(p.Y1 * 1e4), p);
        }

        static void Add(Dictionary<long, List<PrismPrim>> map, long key, PrismPrim p)
        {
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }
            list.Add(p);
        }

        static bool Inside(Vec2[] outer, Vec2[] inner)
        {
            var n = outer.Length;
            foreach (var v in inner)
            {
                for (var i = 0; i < n; i++)
                {
                    var a = outer[i];
                    var e = outer[(i + 1) % n] - a;
                    if (e.X * (v.Y - a.Y) - e.Y * (v.X - a.X) < -tol * e.Length)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        bool Pressed(Dictionary<long, List<PrismPrim>> map, double y, PrismPrim w)
        {
            var k = (long)Math.Round(y * 1e4);
            for (var d = -1; d <= 1; d++)
            {
                if (map.TryGetValue(k + d, out var list) && list.Any(o => !ReferenceEquals(o, w) && Inside(o.Polygon, w.Polygon)))
                {
                    return true;
                }
            }
            return false;
        }

        foreach (var w in solids)
        {
            if (w.Surface.Kind == SurfaceKind.Wall)
            {
                continue;
            }
            var n = w.Polygon.Length;
            result.TryGetValue(w, out var cover);
            SideCover Cover() => cover ??= result[w] = new SideCover(n, false);
            for (var i = 0; i < n; i++)
            {
                if (cover is { } c && c.Covered[i])
                {
                    continue;
                }
                var a = w.Polygon[i];
                var b = w.Polygon[(i + 1) % n];
                var e = b - a;
                var len = e.Length;
                if (len < 1e-5)
                {
                    continue;
                }
                var dir = e / len;
                var nrm = new Vec2(dir.Y, -dir.X);
                var offset = nrm.X * a.X + nrm.Y * a.Y;
                var u0 = dir.X * a.X + dir.Y * a.Y;
                var u1 = u0 + len;
                var hidden = false;
                for (var d = -1; d <= 1 && !hidden; d++)
                {
                    if (!sides.TryGetValue(Plane(-nrm, -offset, d), out var facing))
                    {
                        continue;
                    }
                    foreach (var (o, oa, ob) in facing)
                    {
                        if (ReferenceEquals(o, w) || o.Y0 > w.Y0 + tol || o.Y1 < w.Y1 - tol
                            || Math.Abs(nrm.X * oa.X + nrm.Y * oa.Y - offset) > 1e-3)
                        {
                            continue;
                        }
                        var ua = dir.X * oa.X + dir.Y * oa.Y;
                        var ub = dir.X * ob.X + dir.Y * ob.Y;
                        if (Math.Min(ua, ub) <= u0 + tol && Math.Max(ua, ub) >= u1 - tol)
                        {
                            hidden = true;
                            break;
                        }
                    }
                }
                if (hidden)
                {
                    Cover().Covered[i] = true;
                }
            }
            if (Pressed(bottoms, w.Y1, w))
            {
                Cover().TopHidden = true;
            }
            if (w.Y0 > 0.02 && Pressed(tops, w.Y0, w))
            {
                Cover().BottomHidden = true;
            }
        }
    }

    /// <summary>Whether b lies on the straight line from a, with c carrying on past it in the same direction.</summary>
    private static bool InLine(Vec2 a, Vec2 b, Vec2 c)
    {
        var d0 = b - a;
        var d1 = c - b;
        var l0 = d0.Length;
        var l1 = d1.Length;
        if (l0 < 1e-6 || l1 < 1e-6)
        {
            return false;
        }
        return Math.Abs(d0.X * d1.Y - d0.Y * d1.X) < 1e-4 * l0 * l1 && d0.X * d1.X + d0.Y * d1.Y > 0;
    }

    private static ModelMesh Build(RenderScene scene)
    {
        var faces = new List<MeshFace>();
        var covered = CoveredSides(scene.Prims);
        foreach (var prim in scene.Prims)
        {
            var s = prim.Surface;
            if (s.Kind == SurfaceKind.Ceiling)
            {
                continue;
            }
            var albedo = AlbedoOf(s);
            switch (prim)
            {
                case PrismPrim p:
                    AddPrism(scene, faces, p, albedo, covered.TryGetValue(p, out var hidden) ? hidden : null);
                    break;
                case SpherePrim sp:
                    AddSphere(faces, sp, albedo, s);
                    break;
                case BoxPrim b:
                    AddBox(faces, b, albedo);
                    break;
                case FlatPolyPrim f when f.FacesUp:
                {
                    var pts = f.Polygon.Select(v => new Vec3(v.X, f.Y, v.Y)).ToArray();
                    var holes = f.Holes.Count == 0 ? null : f.Holes.Select(h => h.Select(v => new Vec3(v.X, f.Y, v.Y)).ToArray()).ToArray();
                    faces.Add(new MeshFace { Points = pts, Normal = Vec3.UnitY, Albedo = albedo, Role = FaceRole.Floor, Entity = s.Entity, Material = MaterialOf(s), Center = Average(pts), Marks = f.Marks?.ToArray(), Holes = holes });
                    break;
                }
            }
        }

        var shadows = new List<(Vec2[], double)>();
        foreach (var item in scene.Project.Items)
        {
            var def = Furniture.Find(item.CatalogId);
            if (def is { Placement: Placement.Floor } && item.Height > 0.05)
            {
                shadows.Add((item.Footprint(), item.Height));
            }
        }

        FindHosts(faces);
        FindPartHosts(faces);
        return new ModelMesh { Faces = faces, Shadows = shadows, Bounds = BoundsOf(faces) };
    }

    private static int MaterialOf(Surface s) => s.HasTint ? -1 : s.Material;

    private static Vec3 Average(IReadOnlyList<Vec3> pts)
    {
        var sum = Vec3.Zero;
        foreach (var p in pts)
        {
            sum += p;
        }
        return sum / pts.Count;
    }

    /// <summary>How far a mark may sit off a face and still lie on it, in metres.</summary>
    private const double MarkTolerance = 0.0015;

    private static void AddPrism(RenderScene scene, List<MeshFace> faces, PrismPrim p, Vec3 albedo, SideCover? joins = null)
    {
        var s = p.Surface;
        var poly = p.Polygon;
        var n = poly.Length;
        var isWall = s.Kind == SurfaceKind.Wall;
        var role = s.Kind switch
        {
            SurfaceKind.Glass => FaceRole.Glass,
            SurfaceKind.Shade or SurfaceKind.Emitter => FaceRole.Glow,
            SurfaceKind.Wall => FaceRole.WallSide,
            _ => p.Y1 - p.Y0 < 0.03 && p.Y0 is > -0.005 and < 0.03 ? FaceRole.Rug : FaceRole.Solid,
        };
        var emission = s.Emission;
        var smooth = n > 8;
        var lifted = p.Y0 > 0.02;

        var sideNormals = new Vec3[n];
        for (var i = 0; i < n; i++)
        {
            var e = poly[(i + 1) % n] - poly[i];
            var len = Math.Max(e.Length, 1e-9);
            sideNormals[i] = new Vec3(e.Y, 0, -e.X) / len;
        }

        // Sort the prim's marks onto the face they lie on: top, bottom or one of the sides.
        List<SurfaceMark>? topMarks = null, bottomMarks = null;
        List<SurfaceMark>?[]? sideMarks = null;
        if (p.Marks is { } marks)
        {
            foreach (var m in marks)
            {
                if (Math.Abs(m.A.Y - p.Y1) < MarkTolerance && Math.Abs(m.B.Y - p.Y1) < MarkTolerance)
                {
                    (topMarks ??= []).Add(m);
                    continue;
                }
                if (Math.Abs(m.A.Y - p.Y0) < MarkTolerance && Math.Abs(m.B.Y - p.Y0) < MarkTolerance)
                {
                    (bottomMarks ??= []).Add(m);
                    continue;
                }
                for (var i = 0; i < n; i++)
                {
                    var a = poly[i];
                    var ni = sideNormals[i];
                    double Off(Vec3 q) => (q.X - a.X) * ni.X + (q.Z - a.Y) * ni.Z;
                    if (Math.Abs(Off(m.A)) < MarkTolerance && Math.Abs(Off(m.B)) < MarkTolerance)
                    {
                        sideMarks ??= new List<SurfaceMark>?[n];
                        (sideMarks[i] ??= []).Add(m);
                        break;
                    }
                }
            }
        }

        var top = poly.Select(v => new Vec3(v.X, p.Y1, v.Y)).ToArray();
        var topNeighbors = new EdgeNeighbor[n];
        for (var i = 0; i < n; i++)
        {
            topNeighbors[i] = role == FaceRole.Rug ? default
                : joins is { } j && j.FlushTop[i] ? new EdgeNeighbor(Vec3.UnitY, true)
                : new EdgeNeighbor(sideNormals[i], false);
        }
        if (joins is not { TopHidden: true })
        {
            faces.Add(new MeshFace
            {
                Points = top,
                Normal = Vec3.UnitY,
                Albedo = albedo,
                Emission = emission,
                Role = isWall ? FaceRole.WallTop : role,
                Entity = s.Entity,
                Material = isWall ? -1 : MaterialOf(s),
                Center = Average(top),
                Neighbors = topNeighbors,
                Marks = topMarks?.ToArray(),
            });
        }
        if (lifted && joins is not { BottomHidden: true } && !p.UndersideHidden)
        {
            var bottom = poly.Reverse().Select(v => new Vec3(v.X, p.Y0, v.Y)).ToArray();
            var bottomNeighbors = new EdgeNeighbor[n];
            for (var j = 0; j < n; j++)
            {
                // Bottom edge j runs from poly[n-1-j] to poly[n-2-j]: side n-2-j, reversed.
                bottomNeighbors[j] = new EdgeNeighbor(sideNormals[(n - 2 - j + 2 * n) % n], false);
            }
            faces.Add(new MeshFace
            {
                Points = bottom,
                Normal = -Vec3.UnitY,
                Albedo = albedo,
                Emission = emission,
                Role = role == FaceRole.Rug ? FaceRole.Solid : role,
                Entity = s.Entity,
                Material = MaterialOf(s),
                Center = Average(bottom),
                Neighbors = bottomNeighbors,
                Marks = bottomMarks?.ToArray(),
            });
        }
        if (role == FaceRole.Rug)
        {
            return;
        }
        for (var i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            var len = (b - a).Length;
            if (len < 1e-5 || joins is { } jn && jn.Covered[i])
            {
                continue;
            }
            var nrm = sideNormals[i];
            var dir = (b - a) / len;
            var sideAlbedo = albedo;
            var sideMaterial = MaterialOf(s);
            if (isWall)
            {
                var mid = new Vec3((a.X + b.X) / 2, (p.Y0 + p.Y1) / 2, (a.Y + b.Y) / 2);
                sideMaterial = scene.WallMaterialAt(mid, nrm);
                sideAlbedo = Textures.Average(Materials.All[sideMaterial]);
            }
            var below = lifted ? new EdgeNeighbor(-Vec3.UnitY, false) : default;
            var above = new EdgeNeighbor(Vec3.UnitY, false);
            // A neighbouring side covered by the next slice continues this face: the edge between them goes.
            var next = joins is { Continues: true } jx && jx.Covered[(i + 1) % n] ? new EdgeNeighbor(nrm, true) : new EdgeNeighbor(sideNormals[(i + 1) % n], smooth);
            var previous = joins is { Continues: true } jp && jp.Covered[(i + n - 1) % n] ? new EdgeNeighbor(nrm, true) : new EdgeNeighbor(sideNormals[(i + n - 1) % n], smooth);
            // A neighbouring side covered from a height up by a higher slice continues this face above that height.
            var nextFrom = joins?.CoverFrom[(i + 1) % n] ?? double.MaxValue;
            var previousFrom = joins?.CoverFrom[(i + n - 1) % n] ?? double.MaxValue;
            // Covered from below by a stacked prism: the side starts where the cover ends, on the crease with its top.
            var y0Side = joins is { } jb && jb.Base[i] > p.Y0 ? jb.Base[i] : p.Y0;
            // Covered from a height to the top by a wall slice beside it: the side stops there.
            var y1Side = joins is { } jc && jc.CoverFrom[i] < p.Y1 ? jc.CoverFrom[i] : p.Y1;
            if (y1Side <= y0Side + 1e-4 || p.UndersideHidden && y1Side < p.Y1)
            {
                continue;
            }
            if (y0Side > p.Y0)
            {
                below = new EdgeNeighbor(Vec3.UnitY, false);
            }
            var maxU = isWall ? 0.5 : 0.6;
            var maxV = isWall ? 0.9 : 0.6;
            var nu = Math.Max(1, (int)Math.Ceiling(len / maxU));
            // Rows of cells, broken where the side stops running flush into a neighbour, so the edge
            // between them goes only as high as they are flush.
            var startFlush = joins?.StartFlush[i] ?? 0;
            var endFlush = joins?.EndFlush[i] ?? 0;
            var breaks = new List<double> { y0Side };
            foreach (var y in new[] { startFlush, endFlush, nextFrom, previousFrom }.Where(y => y > y0Side + 1e-4 && y < y1Side - 1e-4).Order())
            {
                if (y > breaks[^1] + 1e-4)
                {
                    breaks.Add(y);
                }
            }
            breaks.Add(y1Side);
            var rows = new List<(double Y0, double Y1)>();
            for (var r = 0; r + 1 < breaks.Count; r++)
            {
                var nb = Math.Max(1, (int)Math.Ceiling((breaks[r + 1] - breaks[r]) / maxV));
                for (var iv = 0; iv < nb; iv++)
                {
                    rows.Add((breaks[r] + (breaks[r + 1] - breaks[r]) * iv / nb, breaks[r] + (breaks[r + 1] - breaks[r]) * (iv + 1) / nb));
                }
            }
            var nv = rows.Count;
            var onSide = sideMarks?[i];
            for (var iu = 0; iu < nu; iu++)
            {
                var u0 = len * iu / nu;
                var u1 = len * (iu + 1) / nu;
                var p0 = a + dir * u0;
                var p1 = a + dir * u1;
                for (var iv = 0; iv < nv; iv++)
                {
                    var (y0, y1) = rows[iv];
                    Vec3[] q = [new(p0.X, y0, p0.Y), new(p1.X, y0, p1.Y), new(p1.X, y1, p1.Y), new(p0.X, y1, p0.Y)];
                    byte edges = 0;
                    var runsOn = y0 >= nextFrom - 1e-4;
                    var runsBack = y0 >= previousFrom - 1e-4;
                    if (iv == 0) edges |= 1;
                    if (iu == nu - 1 && y1 > endFlush + 1e-4 && !runsOn) edges |= 2;
                    if (iv == nv - 1) edges |= 4;
                    if (iu == 0 && y1 > startFlush + 1e-4 && !runsBack) edges |= 8;
                    faces.Add(new MeshFace
                    {
                        Points = q,
                        Normal = nrm,
                        Albedo = sideAlbedo,
                        Emission = emission,
                        Role = role,
                        Entity = s.Entity,
                        Material = sideMaterial,
                        Edges = edges,
                        Center = Average(q),
                        Neighbors = [below, runsOn ? new EdgeNeighbor(nrm, true) : next, above, runsBack ? new EdgeNeighbor(nrm, true) : previous],
                        Marks = onSide is null ? null : ClipMarks(onSide, a, dir, u0, u1, y0, y1, iu == nu - 1, iv == nv - 1),
                    });
                }
            }
        }
    }

    /// <summary>The parts of side marks inside one cell of the side, in the side's (along, height) coordinates.</summary>
    private static SurfaceMark[]? ClipMarks(List<SurfaceMark> marks, Vec2 origin, Vec2 dir, double u0, double u1, double y0, double y1, bool lastU, bool lastV)
    {
        List<SurfaceMark>? kept = null;
        double U(Vec3 q) => (q.X - origin.X) * dir.X + (q.Z - origin.Y) * dir.Y;
        foreach (var m in marks)
        {
            var ua = U(m.A);
            if (m.Kind == MarkKind.Dot)
            {
                // Half-open cells, so a dot on a cell boundary is drawn once.
                if (ua >= u0 && (ua < u1 || lastU) && m.A.Y >= y0 && (m.A.Y < y1 || lastV))
                {
                    (kept ??= []).Add(m);
                }
                continue;
            }
            var ub = U(m.B);
            double t0 = 0, t1 = 1;
            if (!Clip(ub - ua, ua - u0, ref t0, ref t1) || !Clip(ua - ub, u1 - ua, ref t0, ref t1)
                || !Clip(m.B.Y - m.A.Y, m.A.Y - y0, ref t0, ref t1) || !Clip(m.A.Y - m.B.Y, y1 - m.A.Y, ref t0, ref t1))
            {
                continue;
            }
            if (t1 - t0 < 1e-6)
            {
                continue;
            }
            (kept ??= []).Add(t0 <= 0 && t1 >= 1 ? m : new SurfaceMark(Vec3.Lerp(m.A, m.B, t0), Vec3.Lerp(m.A, m.B, t1), m.Kind));
        }
        return kept?.ToArray();

        // Liang–Barsky: keeps p·t + q ≥ 0 written as the pair (p, q).
        static bool Clip(double pp, double q, ref double t0, ref double t1)
        {
            if (Math.Abs(pp) < 1e-12)
            {
                return q >= -1e-9;
            }
            var t = -q / pp;
            if (pp > 0)
            {
                t0 = Math.Max(t0, t);
            }
            else
            {
                t1 = Math.Min(t1, t);
            }
            return t0 <= t1;
        }
    }

    /// <summary>
    /// An oriented box's six faces. Faces running along the box's long axis are cut into tiles no
    /// longer than a prism side's, so a long sloped rail sorts piece by piece like everything else.
    /// </summary>
    /// <summary>The longest cell along a box's length, about one stair going.</summary>
    private const double BoxCell = 0.25;

    private static void AddBox(List<MeshFace> faces, BoxPrim b, Vec3 albedo)
    {
        var s = b.Surface;
        var role = s.Kind switch
        {
            SurfaceKind.Glass => FaceRole.Glass,
            SurfaceKind.Shade or SurfaceKind.Emitter => FaceRole.Glow,
            _ => FaceRole.Solid,
        };
        var axes = b.Axes;
        double[] half = [b.Half.X, b.Half.Y, b.Half.Z];
        for (var k = 0; k < 3; k++)
        {
            foreach (var sign in new[] { -1.0, 1.0 })
            {
                // A box chained to the next one along an arch draws no face at the joint.
                if (k == 0 && (sign < 0 ? b.JoinStart : b.JoinEnd))
                {
                    continue;
                }
                var nrm = axes[k] * sign;
                // The face's own axes: P runs along the box's length where the face has it.
                var (pi, qi) = k == 0 ? (1, 2) : k == 1 ? (0, 2) : (0, 1);
                var pAxis = axes[pi];
                var qAxis = axes[qi];
                var hp = half[pi];
                var hq = half[qi];
                var c = b.Center + nrm * half[k];
                List<SurfaceMark>? onFace = null;
                if (b.Marks is { } marks)
                {
                    foreach (var m in marks)
                    {
                        if (Math.Abs(Vec3.Dot(m.A - c, nrm)) < MarkTolerance && Math.Abs(Vec3.Dot(m.B - c, nrm)) < MarkTolerance)
                        {
                            (onFace ??= []).Add(m);
                        }
                    }
                }
                // Short cells along the length: a sloped string or rail sorts against each step it rides over.
                var tiles = pi == 0 ? Math.Max(1, (int)Math.Ceiling(2 * hp / BoxCell)) : 1;
                for (var t = 0; t < tiles; t++)
                {
                    var p0 = -hp + 2 * hp * t / tiles;
                    var p1 = -hp + 2 * hp * (t + 1) / tiles;
                    Vec3 At(double pp, double qq) => c + pAxis * pp + qAxis * qq;
                    Vec3[] pts = [At(p0, -hq), At(p1, -hq), At(p1, hq), At(p0, hq)];
                    // Along the length, the ends of a chained box run on into the next box: no edge there.
                    var joinEnd = pi == 0 && b.JoinEnd;
                    var joinStart = pi == 0 && b.JoinStart;
                    byte edges = 1 | 4;
                    if (t == tiles - 1 && !joinEnd) edges |= 2;
                    if (t == 0 && !joinStart) edges |= 8;
                    EdgeNeighbor[] neighbors =
                    [
                        new(-qAxis, false),
                        t == tiles - 1 && !joinEnd ? new(pAxis, false) : new(nrm, true),
                        new(qAxis, false),
                        t == 0 && !joinStart ? new(-pAxis, false) : new(nrm, true),
                    ];
                    SurfaceMark[]? kept = null;
                    if (onFace is not null)
                    {
                        var list = new List<SurfaceMark>();
                        foreach (var m in onFace)
                        {
                            var pa = Vec3.Dot(m.A - c, pAxis);
                            var pb = Vec3.Dot(m.B - c, pAxis);
                            if (m.Kind == MarkKind.Dot || Math.Abs(pb - pa) < 1e-9)
                            {
                                if (pa >= p0 - 1e-9 && (pa < p1 || t == tiles - 1))
                                {
                                    list.Add(m);
                                }
                                continue;
                            }
                            var ta = (p0 - pa) / (pb - pa);
                            var tb = (p1 - pa) / (pb - pa);
                            var lo = Math.Max(0, Math.Min(ta, tb));
                            var hi = Math.Min(1, Math.Max(ta, tb));
                            if (hi - lo > 1e-9)
                            {
                                list.Add(lo <= 0 && hi >= 1 ? m : new SurfaceMark(Vec3.Lerp(m.A, m.B, lo), Vec3.Lerp(m.A, m.B, hi), m.Kind));
                            }
                        }
                        kept = list.Count > 0 ? list.ToArray() : null;
                    }
                    faces.Add(new MeshFace
                    {
                        Points = pts,
                        Normal = nrm,
                        Albedo = albedo,
                        Emission = s.Emission,
                        Role = role,
                        Entity = s.Entity,
                        Material = MaterialOf(s),
                        Edges = edges,
                        Center = Average(pts),
                        Neighbors = neighbors,
                        Marks = kept,
                    });
                }
            }
        }
    }

    private static void AddSphere(List<MeshFace> faces, SpherePrim sp, Vec3 albedo, Surface s)
    {
        const int seg = 12;
        const int rings = 8;
        var role = s.Kind is SurfaceKind.Shade or SurfaceKind.Emitter ? FaceRole.Glow : FaceRole.Solid;
        static Vec3 P(double t, double ph) => new(Math.Sin(t) * Math.Cos(ph), Math.Cos(t), Math.Sin(t) * Math.Sin(ph));
        static Vec3 FacetNormal(int r, int k)
        {
            var t0 = Math.PI * r / rings;
            var t1 = Math.PI * (r + 1) / rings;
            var p0 = 2 * Math.PI * k / seg;
            var p1 = 2 * Math.PI * (k + 1) / seg;
            return (P(t0, p0) + P(t1, p0) + P(t1, p1) + P(t0, p1)).Normalized();
        }
        for (var r = 0; r < rings; r++)
        {
            var t0 = Math.PI * r / rings;
            var t1 = Math.PI * (r + 1) / rings;
            for (var k = 0; k < seg; k++)
            {
                var p0 = 2 * Math.PI * k / seg;
                var p1 = 2 * Math.PI * (k + 1) / seg;
                Vec3[] dirs = [P(t0, p0), P(t1, p0), P(t1, p1), P(t0, p1)];
                var pts = dirs.Select(d => sp.Center + d * sp.Radius).ToArray();
                var nrm = FacetNormal(r, k);
                // Every facet edge is smooth: only the sphere's silhouette draws.
                EdgeNeighbor[] neighbors =
                [
                    new(FacetNormal(r, (k + seg - 1) % seg), true),
                    r < rings - 1 ? new(FacetNormal(r + 1, k), true) : new(nrm, true),
                    new(FacetNormal(r, (k + 1) % seg), true),
                    r > 0 ? new(FacetNormal(r - 1, k), true) : new(nrm, true),
                ];
                faces.Add(new MeshFace { Points = pts, Normal = nrm, Albedo = albedo, Emission = s.Emission, Role = role, Entity = s.Entity, Material = MaterialOf(s), Edges = 0x0F, Center = sp.Center + nrm * sp.Radius, Neighbors = neighbors });
            }
        }
    }
}
