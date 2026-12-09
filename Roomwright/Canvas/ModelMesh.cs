using System.Runtime.CompilerServices;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;

namespace Roomwright.Canvas;

public enum FaceRole : byte { Floor, Rug, Solid, WallSide, WallTop, Glass, Glow }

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
}

/// <summary>Faces for the painter's-algorithm preview, built once per <see cref="RenderScene"/>.</summary>
public sealed class ModelMesh
{
    private static readonly ConditionalWeakTable<RenderScene, ModelMesh> Cache = new();

    public required IReadOnlyList<MeshFace> Faces { get; init; }
    public required IReadOnlyList<(Vec2[] Footprint, double Height)> Shadows { get; init; }
    public required (Vec3 Min, Vec3 Max) Bounds { get; init; }

    public static ModelMesh For(RenderScene scene) => Cache.GetValue(scene, Build);

    private static ModelMesh Build(RenderScene scene)
    {
        var faces = new List<MeshFace>();
        foreach (var prim in scene.Prims)
        {
            var s = prim.Surface;
            if (s.Kind == SurfaceKind.Ceiling)
            {
                continue;
            }
            var albedo = s.HasTint ? s.Tint : s.Material >= 0 ? Textures.Average(Materials.All[s.Material]) : Vec3.One * 0.7;
            switch (prim)
            {
                case PrismPrim p:
                    AddPrism(scene, faces, p, albedo);
                    break;
                case SpherePrim sp:
                    AddSphere(faces, sp, albedo, s);
                    break;
                case FlatPolyPrim f when f.FacesUp:
                {
                    var pts = f.Polygon.Select(v => new Vec3(v.X, f.Y, v.Y)).ToArray();
                    faces.Add(new MeshFace { Points = pts, Normal = Vec3.UnitY, Albedo = albedo, Role = FaceRole.Floor, Entity = s.Entity, Material = MaterialOf(s), Center = Average(pts) });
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
        if (faces.Count == 0)
        {
            min = new Vec3(-2, 0, -2);
            max = new Vec3(2, 2.7, 2);
        }
        return new ModelMesh { Faces = faces, Shadows = shadows, Bounds = (min, max) };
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

    private static void AddPrism(RenderScene scene, List<MeshFace> faces, PrismPrim p, Vec3 albedo)
    {
        var s = p.Surface;
        var poly = p.Polygon;
        var isWall = s.Kind == SurfaceKind.Wall;
        var role = s.Kind switch
        {
            SurfaceKind.Glass => FaceRole.Glass,
            SurfaceKind.Shade or SurfaceKind.Emitter => FaceRole.Glow,
            SurfaceKind.Wall => FaceRole.WallSide,
            _ => p.Y1 - p.Y0 < 0.03 && p.Y0 < 0.03 ? FaceRole.Rug : FaceRole.Solid,
        };
        var emission = s.Emission;
        var smooth = poly.Length > 8;

        var top = poly.Select(v => new Vec3(v.X, p.Y1, v.Y)).ToArray();
        faces.Add(new MeshFace
        {
            Points = top,
            Normal = Vec3.UnitY,
            Albedo = isWall ? albedo : albedo,
            Emission = emission,
            Role = isWall ? FaceRole.WallTop : role,
            Entity = s.Entity,
            Material = isWall ? -1 : MaterialOf(s),
            Center = Average(top),
        });
        if (p.Y0 > 0.02)
        {
            var bottom = poly.Reverse().Select(v => new Vec3(v.X, p.Y0, v.Y)).ToArray();
            faces.Add(new MeshFace { Points = bottom, Normal = -Vec3.UnitY, Albedo = albedo, Emission = emission, Role = role == FaceRole.Rug ? FaceRole.Solid : role, Entity = s.Entity, Material = MaterialOf(s), Center = Average(bottom) });
        }
        if (role == FaceRole.Rug)
        {
            return;
        }
        for (var i = 0; i < poly.Length; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Length];
            var e = b - a;
            var len = e.Length;
            if (len < 1e-5)
            {
                continue;
            }
            var n = new Vec3(e.Y, 0, -e.X) / len;
            var sideAlbedo = albedo;
            var sideMaterial = MaterialOf(s);
            if (isWall)
            {
                var mid = new Vec3((a.X + b.X) / 2, (p.Y0 + p.Y1) / 2, (a.Y + b.Y) / 2);
                sideMaterial = scene.WallMaterialAt(mid, n);
                sideAlbedo = Textures.Average(Materials.All[sideMaterial]);
            }
            var maxU = isWall ? 0.5 : 0.6;
            var maxV = isWall ? 0.9 : 0.6;
            var nu = Math.Max(1, (int)Math.Ceiling(len / maxU));
            var nv = Math.Max(1, (int)Math.Ceiling((p.Y1 - p.Y0) / maxV));
            for (var iu = 0; iu < nu; iu++)
            {
                var u0 = Vec2.Lerp(a, b, (double)iu / nu);
                var u1 = Vec2.Lerp(a, b, (double)(iu + 1) / nu);
                for (var iv = 0; iv < nv; iv++)
                {
                    var y0 = p.Y0 + (p.Y1 - p.Y0) * iv / nv;
                    var y1 = p.Y0 + (p.Y1 - p.Y0) * (iv + 1) / nv;
                    Vec3[] q = [new(u0.X, y0, u0.Y), new(u1.X, y0, u1.Y), new(u1.X, y1, u1.Y), new(u0.X, y1, u0.Y)];
                    byte edges = 0;
                    if (iv == 0) edges |= 1;
                    if (iu == nu - 1 && !smooth) edges |= 2;
                    if (iv == nv - 1) edges |= 4;
                    if (iu == 0 && !smooth) edges |= 8;
                    faces.Add(new MeshFace { Points = q, Normal = n, Albedo = sideAlbedo, Emission = emission, Role = role, Entity = s.Entity, Material = sideMaterial, Edges = edges, Center = Average(q) });
                }
            }
        }
    }

    private static void AddSphere(List<MeshFace> faces, SpherePrim sp, Vec3 albedo, Surface s)
    {
        const int seg = 12;
        const int rings = 8;
        var role = s.Kind is SurfaceKind.Shade or SurfaceKind.Emitter ? FaceRole.Glow : FaceRole.Solid;
        for (var r = 0; r < rings; r++)
        {
            var t0 = Math.PI * r / rings;
            var t1 = Math.PI * (r + 1) / rings;
            for (var k = 0; k < seg; k++)
            {
                var p0 = 2 * Math.PI * k / seg;
                var p1 = 2 * Math.PI * (k + 1) / seg;
                Vec3 P(double t, double ph) => new(Math.Sin(t) * Math.Cos(ph), Math.Cos(t), Math.Sin(t) * Math.Sin(ph));
                Vec3[] dirs = [P(t0, p0), P(t1, p0), P(t1, p1), P(t0, p1)];
                var pts = dirs.Select(d => sp.Center + d * sp.Radius).ToArray();
                var n = (dirs[0] + dirs[1] + dirs[2] + dirs[3]).Normalized();
                faces.Add(new MeshFace { Points = pts, Normal = n, Albedo = albedo, Emission = s.Emission, Role = role, Entity = s.Entity, Material = MaterialOf(s), Edges = 0, Center = sp.Center + n * sp.Radius });
            }
        }
    }
}
