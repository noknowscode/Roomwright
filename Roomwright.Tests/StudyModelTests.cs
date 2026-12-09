using NUnit.Framework;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class StudyModelTests
{
    private const string FormatOneFile = """
        {
          "formatVersion": 1,
          "name": "Old flat",
          "walls": [
            { "id": "w1", "a": { "x": 0, "y": 0 }, "b": { "x": 4, "y": 0 }, "thickness": 0.1, "height": 2.7 },
            { "id": "w2", "a": { "x": 4, "y": 0 }, "b": { "x": 4, "y": 3 }, "thickness": 0.1, "height": 2.7 },
            { "id": "w3", "a": { "x": 4, "y": 3 }, "b": { "x": 0, "y": 3 }, "thickness": 0.1, "height": 2.7 },
            { "id": "w4", "a": { "x": 0, "y": 3 }, "b": { "x": 0, "y": 0 }, "thickness": 0.1, "height": 2.7 }
          ],
          "items": [
            { "id": "i1", "catalogId": "sofa", "position": { "x": 2, "y": 1 }, "rotation": 0, "width": 2, "depth": 0.9, "height": 0.8 }
          ],
          "rooms": [
            { "id": "r1", "name": "Living & kitchen", "anchor": { "x": 2, "y": 1.5 }, "ceilingHeight": 2.7 }
          ]
        }
        """;

    [Test]
    public void A_format_one_file_loads_with_uses_inferred_and_saves_as_format_two()
    {
        var p = ProjectJson.Deserialize(FormatOneFile);

        Assert.That(p.FormatVersion, Is.EqualTo(Project.CurrentFormat));
        Assert.That(p.Rooms.Single().Uses, Is.EqualTo(RoomUses.Living | RoomUses.Kitchen | RoomUses.Dining));
        Assert.That(p.Walls.All(w => !w.Structural), Is.True);
        Assert.That(p.Items.Single().Fixed, Is.False);
        Assert.That(p.Columns, Is.Empty);
        Assert.That(p.Stairs, Is.Empty);
        Assert.That(p.Brief, Is.EqualTo(new Brief()));
        Assert.That(p.Section, Is.Null);
    }

    [Test]
    public void A_newer_format_is_refused()
    {
        var json = FormatOneFile.Replace("\"formatVersion\": 1", "\"formatVersion\": 3");
        Assert.Throws<System.Text.Json.JsonException>(() => ProjectJson.Deserialize(json));
    }

    [Test]
    public void Columns_stairs_the_brief_and_the_section_round_trip()
    {
        var p = SampleProject.Create() with
        {
            Columns = [new Column("c1", new Vec2(3, 2.5), 0.3, 0.3), new Column("c2", new Vec2(1, 1), 0.35, 0.35, Round: true)],
            Stairs = [Stair.CreateDefault(new Vec2(2, 2), 3.0) with { Id = "s1", Rotation = 90 }],
            Brief = new Brief(Occupants: 3, Bedrooms: 2, DiningSeats: 6, Desks: 1, Storage: 4.2, StepFree: true),
            Section = new SectionLine(new Vec2(0, 2), new Vec2(9.6, 2), Flip: true),
        };

        var back = ProjectJson.Deserialize(ProjectJson.Serialize(p));

        Assert.That(back.Columns, Is.EqualTo(p.Columns));
        Assert.That(back.Stairs, Is.EqualTo(p.Stairs));
        Assert.That(back.Brief, Is.EqualTo(p.Brief));
        Assert.That(back.Section, Is.EqualTo(p.Section));
        Assert.That(back.Rooms.Select(r => r.Uses), Is.EqualTo(p.Rooms.Select(r => r.Uses)));
        Assert.That(back.Walls.Count(w => w.Structural), Is.EqualTo(p.Walls.Count(w => w.Structural)).And.GreaterThan(0));
        Assert.That(back.Items.Where(i => i.Fixed).Select(i => i.CatalogId), Does.Contain("kitchen-run").And.Contain("bathtub"));
    }

    [Test]
    public void A_stair_derives_its_riser_and_going()
    {
        var s = Stair.CreateDefault(Vec2.Zero, 3.0);
        Assert.That(s.RiserHeight, Is.EqualTo(0.1875).Within(1e-9));
        Assert.That(s.Going, Is.EqualTo(0.25).Within(1e-9));
        Assert.That(s.Top.DistanceTo(s.Bottom), Is.EqualTo(s.Length).Within(1e-9));
    }

    [TestCase("Bedroom 2", RoomUses.Sleeping)]
    [TestCase("Home office", RoomUses.Work)]
    [TestCase("Entry hall", RoomUses.Hall)]
    [TestCase("Room 4", RoomUses.None)]
    public void Room_uses_are_inferred_from_names(string name, RoomUses expected) =>
        Assert.That(RoomUse.Infer(name), Is.EqualTo(expected));
}
