using NUnit.Framework;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

/// <summary>The building fabric at anatomy density: floors, skirting, openings, columns and stairs.</summary>
public class FabricTests
{
    private const double Tolerance = 0.0015;

    /// <summary>The sample home with a column in the living room and a stair against its north wall.</summary>
    private static Project Home()
    {
        var p = SampleProject.Create();
        p = Edits.AddColumn(p, new Column("c-1", new Vec2(3.2, 2.6), 0.3, 0.3));
        var stair = Edits.CreateStair(p, new Vec2(7.5, 3), 0);
        return Edits.AddStair(p, stair);
    }

    private static bool Of(RenderScene scene, Prim prim, EntityKind kind, string? id = null) =>
        prim.Surface.Entity >= 0 && scene.Entities[prim.Surface.Entity] is var e && e.Kind == kind && (id is null || e.Id == id);

    /// <summary>How far a point is from a primitive's surface.</summary>
    internal static double OffSurface(Prim prim, Vec3 p)
    {
        switch (prim)
        {
            case PrismPrim pr:
            {
                // On the boundary of a convex solid, the largest signed plane distance is zero.
                var d = Math.Max(pr.Y0 - p.Y, p.Y - pr.Y1);
                var poly = pr.Polygon;
                for (var i = 0; i < poly.Length; i++)
                {
                    var a = poly[i];
                    var e = (poly[(i + 1) % poly.Length] - a).Normalized();
                    d = Math.Max(d, (p.X - a.X) * e.Y - (p.Z - a.Y) * e.X);
                }
                return Math.Abs(d);
            }
            case BoxPrim b:
            {
                var r = p - b.Center;
                var d = Math.Max(Math.Abs(Vec3.Dot(r, b.Axes[0])) - b.Half.X, Math.Max(Math.Abs(Vec3.Dot(r, b.Axes[1])) - b.Half.Y, Math.Abs(Vec3.Dot(r, b.Axes[2])) - b.Half.Z));
                return Math.Abs(d);
            }
            case FlatPolyPrim f:
                return Math.Abs(p.Y - f.Y) + (Polygon.Contains(f.Polygon, p.ToPlan()) ? 0 : DistanceToOutline(f.Polygon, p.ToPlan()));
            case SpherePrim s:
                return Math.Abs((p - s.Center).Length - s.Radius);
            default:
                return double.MaxValue;
        }

        static double DistanceToOutline(Vec2[] poly, Vec2 q)
        {
            var best = double.MaxValue;
            for (var i = 0; i < poly.Length; i++)
            {
                best = Math.Min(best, Segment.Distance(poly[i], poly[(i + 1) % poly.Length], q));
            }
            return best;
        }
    }

    [Test]
    public void Every_mark_in_the_scene_lies_on_its_prim()
    {
        var scene = SceneBuilder.Build(Home());
        var marks = 0;
        foreach (var prim in scene.Prims)
        {
            foreach (var m in prim.Marks ?? [])
            {
                marks++;
                foreach (var q in new[] { m.A, m.B, Vec3.Lerp(m.A, m.B, 0.5) })
                {
                    Assert.That(OffSurface(prim, q), Is.LessThan(Tolerance), $"{prim.GetType().Name} of {(prim.Surface.Entity >= 0 ? scene.Entities[prim.Surface.Entity] : default)}: mark {m}");
                }
            }
        }
        TestContext.Out.WriteLine($"{scene.Prims.Count} prims, {marks} marks");
    }

    [Test]
    public void Floor_seams_fall_where_the_texture_draws_them()
    {
        foreach (var id in new[] { "oak-planks", "walnut-planks", "herringbone", "slate-tile", "terrazzo", "marble-tile", "concrete" })
        {
            var m = Materials.Get(id);
            var seams = Textures.Seams(m, 0.31, 0.17, 3.4, 2.9);
            Assert.That(seams, Is.Not.Empty, id);
            var dark = 0;
            foreach (var (a, b, strong) in seams)
            {
                // Just to either side of the seam's middle, the texture shows the seam colour: darker than the
                // surface around it.
                var mid = Vec2.Lerp(a, b, 0.5);
                var across = (b - a).Normalized().Perp();
                static double Luma(Vec3 c) => c.X * 0.3 + c.Y * 0.59 + c.Z * 0.11;
                var onSeam = Math.Min(Luma(Textures.Albedo(m, mid.X + across.X * 0.0008, mid.Y + across.Y * 0.0008)), Luma(Textures.Albedo(m, mid.X - across.X * 0.0008, mid.Y - across.Y * 0.0008)));
                // The surface around it: the median of samples 2–5 cm to either side, so a chip or a dark board doesn't decide.
                var around = new[] { 0.02, 0.03, 0.04, 0.05, -0.02, -0.03, -0.04, -0.05 }
                    .Select(o => Luma(Textures.Albedo(m, mid.X + across.X * o, mid.Y + across.Y * o)))
                    .Order()
                    .ToList();
                var face = (around[3] + around[4]) / 2;
                // A groove reads darker than the surface; an inlay (terrazzo's brass strips) reads distinct from it.
                var max = Math.Max(Luma(Textures.Albedo(m, mid.X + across.X * 0.0008, mid.Y + across.Y * 0.0008)), Luma(Textures.Albedo(m, mid.X - across.X * 0.0008, mid.Y - across.Y * 0.0008)));
                if (strong ? Math.Abs(max - face) > 0.02 || Math.Abs(onSeam - face) > 0.02 : onSeam < face)
                {
                    dark++;
                }
                else
                {
                    TestContext.Out.WriteLine($"  {id}: seam {a}→{b} reads {onSeam:0.000} beside {face:0.000} [{string.Join(" ", around.Select(x => x.ToString("0.000")))}]");
                }
            }
            TestContext.Out.WriteLine($"{id,-14} {seams.Count,4} seams, {dark * 100 / seams.Count}% on the texture's seam");
            Assert.That(dark, Is.GreaterThanOrEqualTo(seams.Count * 0.97), id);
        }
    }

    [Test]
    public void Every_room_floor_carries_its_seams_inside_the_room()
    {
        var scene = SceneBuilder.Build(Home());
        var floors = scene.Prims.OfType<FlatPolyPrim>().Where(f => f.FacesUp && f.Surface.Kind == SurfaceKind.Floor).ToList();
        Assert.That(floors, Is.Not.Empty);
        foreach (var f in floors)
        {
            Assert.That(f.Marks, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public void Skirting_runs_round_each_room_and_stops_at_every_doorway()
    {
        // Without furniture: pieces pushed back into the skirting stop it too (see the counter test below).
        var project = Home() with { Items = [] };
        var scene = SceneBuilder.Build(project);
        var plan = PlanModel.For(project);
        var skirting = scene.Prims.OfType<PrismPrim>()
            .Where(p => Of(scene, p, EntityKind.Wall) && p.Surface.Kind == SurfaceKind.Solid && p.Y0 == 0 && Math.Abs(p.Y1 - Fabric.SkirtingHeight) < 1e-9)
            .ToList();
        Assert.That(skirting, Is.Not.Empty);
        foreach (var room in plan.Rooms)
        {
            // The skirting's front edges inside this room add up to most of its perimeter.
            var length = skirting.Where(s => Polygon.Contains(room.Polygon, Polygon.Average(s.Polygon))).Sum(s => Polygon.Perimeter(s.Polygon) / 2);
            Assert.That(length, Is.GreaterThan(Polygon.Perimeter(room.Polygon) * 0.6), room.Info.Name);
        }
        foreach (var os in plan.Openings.Where(o => o.Opening.Kind == OpeningKind.Door))
        {
            var w = os.Wall;
            foreach (var side in new[] { 1, -1 })
            {
                // The middle of the doorway, on each wall face, has no skirting across it.
                var probe = w.PointAt(os.Opening.Offset) + w.Normal * side * (w.Thickness / 2 + Fabric.SkirtingThickness / 2);
                Assert.That(skirting.Any(s => Polygon.Contains(s.Polygon, probe)), Is.False, $"{os.Opening.Id} side {side}");
            }
        }
    }

    [Test]
    public void Skirting_stops_behind_a_counter_pushed_back_into_it_and_runs_on_beside_it()
    {
        var project = SampleProject.Create();
        var run = project.Items.Single(i => i.CatalogId == "kitchen-run");
        var wall = PlanModel.For(project).Faces.First(f => f.RoomId is not null && Vec2.Dot(f.Normal, new Vec2(0, 1).Rotate(run.RotationRadians)) > 0.99
            && Math.Abs(Vec2.Dot(run.Position - f.A, f.Normal) - run.Depth / 2) < 0.03);
        bool Board(RenderScene scene, Vec2 at) => scene.Prims.OfType<PrismPrim>().Any(p => Of(scene, p, EntityKind.Wall)
            && p.Y0 == 0 && Math.Abs(p.Y1 - Fabric.SkirtingHeight) < 1e-9 && Polygon.Contains(p.Polygon, at));
        var along = (wall.B - wall.A).Normalized();
        var behind = run.LocalToPlan(new Vec2(0, -run.Depth / 2)) + wall.Normal * (Fabric.SkirtingThickness / 2 - Vec2.Dot(run.LocalToPlan(new Vec2(0, -run.Depth / 2)) - wall.A, wall.Normal));
        var beside = behind + along * (run.Width / 2 + 0.1) * Math.Sign(Vec2.Dot(wall.B - behind, along));

        var scene = SceneBuilder.Build(project);
        Assert.That(Board(scene, behind), Is.False, "no board inside the run");
        Assert.That(Board(scene, beside), Is.True, "the board runs on past its end");
        var moved = SceneBuilder.Build(project, SceneOptions.Full with { HiddenItems = new HashSet<string> { run.Id } });
        Assert.That(Board(moved, behind), Is.True, "with the run hidden, the board is whole");
    }

    [Test]
    public void A_door_has_a_lining_architraves_a_panelled_leaf_and_ironmongery()
    {
        var scene = SceneBuilder.Build(Home());
        var parts = scene.Prims.Where(p => Of(scene, p, EntityKind.Opening, "d-bed")).ToList();
        var marks = parts.Sum(p => p.Marks?.Count ?? 0);
        TestContext.Out.WriteLine($"d-bed: {parts.Count} solids, {marks} marks");
        Assert.That(parts.Count + marks, Is.GreaterThanOrEqualTo(40));
        // The leaf: the tallest solid that stands out from the wall, with two panels a face (8 grooves each).
        var leaf = parts.OfType<PrismPrim>().Where(p => !p.PreviewOnly).MaxBy(p => (p.Y1 - p.Y0) * Polygon.Perimeter(p.Polygon))!;
        Assert.That(leaf.Marks, Has.Count.GreaterThanOrEqualTo(32));
        // Hinges and levers are preview-only, so the tracer keeps to the solids that matter.
        var hardware = parts.Where(p => p.PreviewOnly).ToList();
        Assert.That(hardware, Has.Count.GreaterThanOrEqualTo(3 + 2 * 4));
        Assert.That(scene.Bvh.Prims.Intersect(hardware), Is.Empty);
    }

    [Test]
    public void A_wide_window_has_two_glazed_sashes_and_a_stool()
    {
        var scene = SceneBuilder.Build(Home());
        var parts = scene.Prims.Where(p => Of(scene, p, EntityKind.Opening, "n-living-1")).ToList();
        Assert.That(parts.Count(p => p.Surface.Kind == SurfaceKind.Glass), Is.EqualTo(2));
        var window = SampleProject.Create().Openings.Single(o => o.Id == "n-living-1");
        // The stool's top is the window's sill.
        Assert.That(parts.OfType<PrismPrim>().Any(p => Math.Abs(p.Y1 - window.Sill) < 1e-9 && Math.Abs(p.Y0 - (window.Sill - Fabric.StoolThickness)) < 1e-9), Is.True);
    }

    [Test]
    public void A_stair_against_a_wall_gets_a_closed_string_and_an_open_balustrade()
    {
        var project = Home();
        var scene = SceneBuilder.Build(project);
        var stair = project.Stairs.Single();
        var parts = scene.Prims.Where(p => Of(scene, p, EntityKind.Stair)).ToList();
        var boxes = parts.OfType<BoxPrim>().ToList();
        TestContext.Out.WriteLine($"stair: {parts.Count} solids, {parts.Sum(p => p.Marks?.Count ?? 0)} marks, {boxes.Count} sloped");
        // A sloped part (rail or string) rises at the stair's pitch.
        Assert.That(boxes, Is.Not.Empty);
        var pitch = Math.Atan2(stair.RiserHeight, stair.Going);
        foreach (var b in boxes)
        {
            Assert.That(Math.Asin(Math.Abs(b.Axes[0].Y)), Is.EqualTo(pitch).Within(1e-6));
        }
        // Risers and treads: two solids a step at least, plus newels and balusters.
        Assert.That(parts.OfType<PrismPrim>().Count(), Is.GreaterThan(2 * stair.Treads));
    }

    [Test]
    public void A_sloped_box_is_hit_where_its_surface_is()
    {
        var along = new Vec3(1, 0.6, 0.2).Normalized();
        var box = new BoxPrim(new Vec3(0, 1, 0), along, Vec3.UnitY, new Vec3(1, 0.05, 0.03)) { Surface = new Surface() };
        for (var i = 0; i < 8; i++)
        {
            var c = box.Corner(i);
            Assert.That(c.X, Is.InRange(box.Bounds.Min.X - 1e-9, box.Bounds.Max.X + 1e-9));
            Assert.That(c.Y, Is.InRange(box.Bounds.Min.Y - 1e-9, box.Bounds.Max.Y + 1e-9));
            Assert.That(c.Z, Is.InRange(box.Bounds.Min.Z - 1e-9, box.Bounds.Max.Z + 1e-9));
        }
        // Straight down through the centre: the hit lies on the upper face, its normal up the face's axis.
        var t = double.MaxValue;
        Hit hit = default;
        Assert.That(box.Intersect(new Ray(new Vec3(0, 5, 0), new Vec3(0, -1, 0)), 1e-6, ref t, ref hit), Is.True);
        Assert.That(Vec3.Dot(hit.Point - box.Center, box.Axes[1]), Is.EqualTo(box.Half.Y).Within(1e-9));
        Assert.That(Vec3.Dot(hit.Normal, box.Axes[1]), Is.EqualTo(1).Within(1e-9));
        // Beside it: a miss.
        t = double.MaxValue;
        Assert.That(box.Intersect(new Ray(new Vec3(0, 5, 0.5), new Vec3(0, -1, 0)), 1e-6, ref t, ref hit), Is.False);
    }

    [Test]
    public void A_cut_wall_takes_its_trim_down_with_it()
    {
        var project = Home();
        var cut = SceneBuilder.Build(project, new SceneOptions(project.Walls.Select(w => w.Id).ToHashSet(), 0.25));
        foreach (var prim in cut.Prims.Where(p => Of(cut, p, EntityKind.Opening) || Of(cut, p, EntityKind.Wall)))
        {
            Assert.That(prim.Bounds.Max.Y, Is.LessThanOrEqualTo(0.25 + 1e-9), prim.GetType().Name);
            foreach (var m in prim.Marks ?? [])
            {
                Assert.That(Math.Max(m.A.Y, m.B.Y), Is.LessThanOrEqualTo(0.25 + 1e-9));
            }
        }
    }
}
