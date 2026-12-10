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
        return new ModelMesh { Faces = faces, Shadows = shadows, Bounds = BoundsOf(faces) };
    }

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

    /// <summary>
    /// Sides of wall slices that another slice covers face to face (a wall split around its openings).
    /// Such a side isn't drawn, nor are the lines along it; its top edge also goes when the two tops are flush.
    /// </summary>
    private static Dictionary<PrismPrim, (bool[] Covered, bool[] FlushTop)> CoveredWallSides(IReadOnlyList<Prim> prims)
    {
        static (long, long, long, long) Key(Vec2 a, Vec2 b) =>
            ((long)Math.Round(a.X * 1e4), (long)Math.Round(a.Y * 1e4), (long)Math.Round(b.X * 1e4), (long)Math.Round(b.Y * 1e4));
        var sides = new Dictionary<(long, long, long, long), List<PrismPrim>>();
        foreach (var prim in prims)
        {
            if (prim is PrismPrim { Surface.Kind: SurfaceKind.Wall } w)
            {
                for (var i = 0; i < w.Polygon.Length; i++)
                {
                    var key = Key(w.Polygon[i], w.Polygon[(i + 1) % w.Polygon.Length]);
                    if (!sides.TryGetValue(key, out var list))
                    {
                        sides[key] = list = [];
                    }
                    list.Add(w);
                }
            }
        }
        var result = new Dictionary<PrismPrim, (bool[], bool[])>();
        foreach (var prim in prims)
        {
            if (prim is not PrismPrim { Surface.Kind: SurfaceKind.Wall } w)
            {
                continue;
            }
            var n = w.Polygon.Length;
            bool[]? covered = null, flush = null;
            for (var i = 0; i < n; i++)
            {
                if (!sides.TryGetValue(Key(w.Polygon[(i + 1) % n], w.Polygon[i]), out var others))
                {
                    continue;
                }
                foreach (var o in others)
                {
                    if (o.Y0 <= w.Y0 + 1e-4 && o.Y1 >= w.Y1 - 1e-4)
                    {
                        covered ??= new bool[n];
                        flush ??= new bool[n];
                        covered[i] = true;
                        flush[i] |= Math.Abs(o.Y1 - w.Y1) < 1e-4;
                    }
                }
            }
            if (covered is not null)
            {
                result[w] = (covered, flush!);
            }
        }
        return result;
    }

    private static ModelMesh Build(RenderScene scene)
    {
        var faces = new List<MeshFace>();
        var covered = CoveredWallSides(scene.Prims);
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
                case FlatPolyPrim f when f.FacesUp:
                {
                    var pts = f.Polygon.Select(v => new Vec3(v.X, f.Y, v.Y)).ToArray();
                    faces.Add(new MeshFace { Points = pts, Normal = Vec3.UnitY, Albedo = albedo, Role = FaceRole.Floor, Entity = s.Entity, Material = MaterialOf(s), Center = Average(pts), Marks = f.Marks?.ToArray() });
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

    private static void AddPrism(RenderScene scene, List<MeshFace> faces, PrismPrim p, Vec3 albedo, (bool[] Covered, bool[] FlushTop)? joins = null)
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
            _ => p.Y1 - p.Y0 < 0.03 && p.Y0 < 0.03 ? FaceRole.Rug : FaceRole.Solid,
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
        if (lifted)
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
            var next = joins is { } jx && jx.Covered[(i + 1) % n] ? new EdgeNeighbor(nrm, true) : new EdgeNeighbor(sideNormals[(i + 1) % n], smooth);
            var previous = joins is { } jp && jp.Covered[(i + n - 1) % n] ? new EdgeNeighbor(nrm, true) : new EdgeNeighbor(sideNormals[(i + n - 1) % n], smooth);
            var maxU = isWall ? 0.5 : 0.6;
            var maxV = isWall ? 0.9 : 0.6;
            var nu = Math.Max(1, (int)Math.Ceiling(len / maxU));
            var nv = Math.Max(1, (int)Math.Ceiling((p.Y1 - p.Y0) / maxV));
            var onSide = sideMarks?[i];
            for (var iu = 0; iu < nu; iu++)
            {
                var u0 = len * iu / nu;
                var u1 = len * (iu + 1) / nu;
                var p0 = a + dir * u0;
                var p1 = a + dir * u1;
                for (var iv = 0; iv < nv; iv++)
                {
                    var y0 = p.Y0 + (p.Y1 - p.Y0) * iv / nv;
                    var y1 = p.Y0 + (p.Y1 - p.Y0) * (iv + 1) / nv;
                    Vec3[] q = [new(p0.X, y0, p0.Y), new(p1.X, y0, p1.Y), new(p1.X, y1, p1.Y), new(p0.X, y1, p0.Y)];
                    byte edges = 0;
                    if (iv == 0) edges |= 1;
                    if (iu == nu - 1) edges |= 2;
                    if (iv == nv - 1) edges |= 4;
                    if (iu == 0) edges |= 8;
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
                        Neighbors = [below, next, above, previous],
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
