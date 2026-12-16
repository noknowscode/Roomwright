using NUnit.Framework;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

/// <summary>The anatomy redraw: pieces built from many true parts, with every mark on the solid it follows.</summary>
public class AnatomyTests
{
    /// <summary>A mark may sit this far off its host's surface (the mesh sorts marks to faces at the same tolerance).</summary>
    private const double Tolerance = 0.0015;

    private static IEnumerable<(FurnitureDef Def, double Scale)> Sizes() =>
        Furniture.All.SelectMany(def => new[] { 1.0, 0.5, 2.0 }.Select(scale => (def, scale)));

    private static List<Part> Build(FurnitureDef def, double scale) =>
        def.Build(Math.Clamp(def.Width * scale, 0.1, 8), Math.Clamp(def.Depth * scale, 0.02, 8), Math.Clamp(def.Height * scale, 0.005, 4));

    [Test]
    public void Every_piece_is_built_from_forty_parts_or_more()
    {
        foreach (var (def, scale) in Sizes())
        {
            var parts = Build(def, scale);
            var solids = parts.Count(p => !p.IsMark);
            TestContext.Out.WriteLine($"{def.Id,-14} ×{scale,-3} {parts.Count,4} parts, {solids,3} solids");
            Assert.That(parts, Has.Count.GreaterThanOrEqualTo(40), $"{def.Id} at ×{scale}");
        }
    }

    [Test]
    public void Every_mark_lies_on_the_solid_before_it()
    {
        foreach (var (def, scale) in Sizes())
        {
            Part? host = null;
            foreach (var part in Build(def, scale))
            {
                if (!part.IsMark)
                {
                    host = part.Kind == PartKind.Bulb ? null : part;
                    continue;
                }
                Assert.That(host, Is.Not.Null, $"{def.Id} ×{scale}: a mark follows no solid");
                var points = part.Kind == PartKind.Dot ? [part.Min] : new[] { part.Min, part.Max, (part.Min + part.Max) * 0.5 };
                foreach (var p in points)
                {
                    Assert.That(Distance(host!.Value, p), Is.LessThanOrEqualTo(Tolerance),
                        $"{def.Id} ×{scale}: {part.Kind} at {p} is off its {host.Value.Kind} ({host.Value.Min}–{host.Value.Max})");
                }
            }
        }
    }

    [Test]
    public void No_solid_is_inside_out_even_at_the_smallest_size()
    {
        foreach (var def in Furniture.All)
        {
            foreach (var (w, d, h) in new[] { (0.1, 0.02, 0.005), (def.Width, def.Depth, def.Height), (8.0, 8.0, 4.0) })
            {
                foreach (var part in def.Build(w, d, h).Where(p => !p.IsMark))
                {
                    var size = part.Max - part.Min;
                    Assert.That(size.X > 0 && size.Y > 0 && size.Z > 0, Is.True, $"{def.Id} at {w}×{d}×{h}: {part.Kind} {part.Min}–{part.Max}");
                }
            }
        }
    }

    [Test]
    public void The_scene_carries_marks_on_its_prims_and_keeps_detail_out_of_the_tracer()
    {
        var scene = SceneBuilder.Build(SampleProject.Create());
        Assert.That(scene.Prims.Sum(p => p.Marks?.Count ?? 0), Is.GreaterThan(1000));
        var detail = scene.Prims.Where(p => p.PreviewOnly).ToList();
        Assert.That(detail, Is.Not.Empty);
        Assert.That(scene.Bvh.Prims.Intersect(detail), Is.Empty);
        Assert.That(scene.Bvh.Prims, Has.Count.EqualTo(scene.Prims.Count - detail.Count));
    }

    /// <summary>How far <paramref name="p"/> lies from the surface of a solid part (0 on it).</summary>
    private static double Distance(Part host, Vec3 p)
    {
        switch (host.Kind)
        {
            case PartKind.Sphere:
                return Math.Abs((p - host.Center).Length - host.Radius);
            case PartKind.Cylinder:
            {
                // Inside the prism every facet's signed distance is ≤ 0; on its surface one of them, or a cap, is 0.
                var (cx, cz) = (host.Center.X, host.Center.Z);
                var (rx, rz) = ((host.Max.X - host.Min.X) / 2, (host.Max.Z - host.Min.Z) / 2);
                var n = host.Sides;
                var outside = Math.Max(host.Min.Y - p.Y, p.Y - host.Max.Y);
                var nearest = Math.Min(Math.Abs(p.Y - host.Min.Y), Math.Abs(p.Y - host.Max.Y));
                for (var i = 0; i < n; i++)
                {
                    var a0 = (i + 0.5) * 2 * Math.PI / n;
                    var a1 = (i + 1.5) * 2 * Math.PI / n;
                    var v0 = new Vec2(cx + Math.Cos(a0) * rx, cz + Math.Sin(a0) * rz);
                    var v1 = new Vec2(cx + Math.Cos(a1) * rx, cz + Math.Sin(a1) * rz);
                    var edge = v1 - v0;
                    var normal = new Vec2(edge.Y, -edge.X) * (1 / edge.Length);
                    var signed = Vec2.Dot(new Vec2(p.X, p.Z) - v0, normal);
                    outside = Math.Max(outside, signed);
                    nearest = Math.Min(nearest, Math.Abs(signed));
                }
                return Math.Max(outside, nearest);
            }
            default:
            {
                // A box or a wedge: the same test against the plan polygon its corners make, turned with it.
                var corners = host.PlanCorners();
                var outside = Math.Max(host.Min.Y - p.Y, p.Y - host.Max.Y);
                var nearest = Math.Min(Math.Abs(p.Y - host.Min.Y), Math.Abs(p.Y - host.Max.Y));
                for (var i = 0; i < corners.Length; i++)
                {
                    var (v0, v1) = (corners[i], corners[(i + 1) % corners.Length]);
                    var edge = v1 - v0;
                    var normal = new Vec2(edge.Y, -edge.X) * (1 / edge.Length);
                    var signed = Vec2.Dot(new Vec2(p.X, p.Z) - v0, normal);
                    outside = Math.Max(outside, signed);
                    nearest = Math.Min(nearest, Math.Abs(signed));
                }
                return Math.Max(outside, nearest);
            }
        }
    }
}
