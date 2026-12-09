using NUnit.Framework;
using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;

namespace Roomwright.Tests;

public class SceneTests
{
    [Test]
    public void Sample_project_has_three_named_rooms()
    {
        var p = SampleProject.Create();
        Assert.That(p.Rooms.Select(r => r.Name), Is.EquivalentTo(new[] { "Living & kitchen", "Bedroom", "Bath" }));
    }

    [Test]
    public void Json_round_trip_preserves_the_project()
    {
        var p = SampleProject.Create();
        var json = ProjectJson.Serialize(p);
        var back = ProjectJson.Deserialize(json);
        Assert.That(back.Walls, Is.EqualTo(p.Walls).AsCollection);
        Assert.That(back.Openings, Is.EqualTo(p.Openings).AsCollection);
        Assert.That(back.Items, Is.EqualTo(p.Items).AsCollection);
        Assert.That(back.Rooms.Select(r => r.Id), Is.EqualTo(p.Rooms.Select(r => r.Id)));
        Assert.That(back.Schemes.Select(s => s.Finishes.Count), Is.EqualTo(p.Schemes.Select(s => s.Finishes.Count)));
        Assert.That(back.Viewpoints, Is.EqualTo(p.Viewpoints).AsCollection);
        Assert.That(json, Does.Contain("\"kind\": \"Window\""));
    }

    [Test]
    public void Malformed_json_throws_a_json_exception()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => ProjectJson.Deserialize("{ not json"));
    }

    [Test]
    public void Only_exterior_openings_become_sky_portals()
    {
        var scene = RenderScene.For(SampleProject.Create());
        // 5 windows + the entry door open to the outside; the bedroom and bath doors are interior.
        Assert.That(scene.Portals, Has.Count.EqualTo(6));
    }

    [Test]
    public void Lamps_become_lights_only_when_switched_on()
    {
        var p = SampleProject.Create();
        Assert.That(RenderScene.For(p).Lights, Has.Count.EqualTo(6));
        var scheme = p.ActiveScheme with { Atmosphere = p.ActiveScheme.Atmosphere with { LampsOn = false } };
        Assert.That(RenderScene.For(p.WithScheme(scheme)).Lights, Is.Empty);
    }

    [Test]
    public void Picking_a_ray_into_the_sofa_returns_the_sofa()
    {
        var p = SampleProject.Create();
        var scene = RenderScene.For(p);
        var sofa = p.FindItem("i-sofa")!;
        var origin = new Core.Geometry.Vec3(sofa.Position.X, 3, sofa.Position.Y);
        var hit = scene.Pick(new Ray(origin, new Core.Geometry.Vec3(0, -1, 0)), e => e.Kind == EntityKind.Item);
        Assert.That(hit?.Id, Is.EqualTo("i-sofa"));
    }
}
