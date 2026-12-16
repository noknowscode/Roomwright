using NUnit.Framework;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Core.Model;
using Roomwright.Core.Persistence;
using Roomwright.Core.Samples;

namespace Roomwright.Tests;

public class UnitSystemTests
{
    [TestCase(UnitSystem.Metres, "3.40")]
    [TestCase(UnitSystem.Centimetres, "340")]
    [TestCase(UnitSystem.Millimetres, "3400")]
    [TestCase(UnitSystem.FeetInches, "11'-1¾\"")]
    [TestCase(UnitSystem.Inches, "133¾\"")]
    public void Dimensions_read_in_each_system(UnitSystem u, string expected) =>
        Assert.That(Units.Dimension(3.4, u), Is.EqualTo(expected));

    [TestCase(UnitSystem.Metres, "3.40 m")]
    [TestCase(UnitSystem.Centimetres, "340 cm")]
    [TestCase(UnitSystem.Millimetres, "3400 mm")]
    [TestCase(UnitSystem.FeetInches, "11'-1¾\"")]
    public void Lengths_carry_their_unit(UnitSystem u, string expected) =>
        Assert.That(Units.Length(3.4, u), Is.EqualTo(expected));

    [TestCase(UnitSystem.Metres, "0.785 m")]
    [TestCase(UnitSystem.Centimetres, "78.5 cm")]
    [TestCase(UnitSystem.Millimetres, "785 mm")]
    [TestCase(UnitSystem.Inches, "31\"")]
    public void Fields_show_the_precision_you_type(UnitSystem u, string expected) =>
        Assert.That(Units.Field(0.785, u), Is.EqualTo(expected));

    [TestCase(UnitSystem.Metres, "790 mm")]
    [TestCase(UnitSystem.Millimetres, "790 mm")]
    [TestCase(UnitSystem.Centimetres, "79 cm")]
    [TestCase(UnitSystem.FeetInches, "31\"")]
    public void Small_sizes_read_at_the_study_precision(UnitSystem u, string expected) =>
        Assert.That(Units.Fine(0.787, u), Is.EqualTo(expected));

    [Test]
    public void Feet_and_inches_round_to_the_quarter_and_carry_into_feet()
    {
        Assert.That(Units.Dimension(0.3048 * 12 - 0.001, UnitSystem.FeetInches), Is.EqualTo("12'-0\""), "11'-11.96\" rounds up to a whole foot");
        Assert.That(Units.Dimension(0.0254 * 2.5, UnitSystem.FeetInches), Is.EqualTo("0'-2½\""));
        Assert.That(Units.Dimension(0, UnitSystem.FeetInches), Is.EqualTo("0'-0\""));
        Assert.That(Units.Dimension(-0.3048, UnitSystem.FeetInches), Is.EqualTo("-1'-0\""));
    }

    [Test]
    public void Area_is_square_feet_in_imperial() =>
        Assert.Multiple(() =>
        {
            Assert.That(Units.Area(12.4, UnitSystem.Centimetres), Is.EqualTo("12.4 m²"));
            Assert.That(Units.Area(12.4, UnitSystem.FeetInches), Is.EqualTo("133 ft²"));
        });

    [TestCase("11", UnitSystem.FeetInches, 3.3528)]
    [TestCase("11'-2\"", UnitSystem.Metres, 3.4036)]
    [TestCase("11' 2½\"", UnitSystem.Metres, 3.4163)]
    [TestCase("11'2", UnitSystem.Metres, 3.4036)]
    [TestCase("11 ft 2 in", UnitSystem.Metres, 3.4036)]
    [TestCase("2 1/2\"", UnitSystem.Metres, 0.0635)]
    [TestCase("½\"", UnitSystem.Metres, 0.0127)]
    [TestCase("134", UnitSystem.Inches, 3.4036)]
    [TestCase("340", UnitSystem.Centimetres, 3.4)]
    [TestCase("34", UnitSystem.Centimetres, 0.34)]
    [TestCase("3400", UnitSystem.Millimetres, 3.4)]
    [TestCase("3.4 m", UnitSystem.FeetInches, 3.4)]
    [TestCase("340cm", UnitSystem.Inches, 3.4)]
    [TestCase("11’-2”", UnitSystem.Metres, 3.4036)]
    [TestCase("11' 2 1/2\"", UnitSystem.Metres, 3.4163)]
    [TestCase("134\"", UnitSystem.Metres, 3.4036)]
    [TestCase("11 ft", UnitSystem.Metres, 3.3528)]
    public void Bare_numbers_read_in_the_system_and_typed_units_win(string text, UnitSystem u, double expected)
    {
        Assert.That(Units.TryParseLength(text, u, out var m), Is.True, text);
        Assert.That(m, Is.EqualTo(expected).Within(1e-6));
    }

    [TestCase("", UnitSystem.FeetInches)]
    [TestCase("abc", UnitSystem.FeetInches)]
    [TestCase("-2", UnitSystem.Inches)]
    [TestCase("1/0\"", UnitSystem.Metres)]
    [TestCase("11'-x\"", UnitSystem.Metres)]
    public void Rejects_bad_imperial_lengths(string text, UnitSystem u) =>
        Assert.That(Units.TryParseLength(text, u, out _), Is.False);

    [Test]
    public void What_a_field_shows_parses_back_to_the_same_length([Values] UnitSystem u)
    {
        foreach (var metres in new[] { 0.05, 0.785, 2.4, 3.4036, 11.3 })
        {
            Assert.That(Units.TryParseLength(Units.Field(metres, u), u, out var back), Is.True, $"{u} {metres}");
            var tolerance = Units.IsImperial(u) ? 0.0254 / 8 : 0.0006;
            Assert.That(back, Is.EqualTo(metres).Within(tolerance), $"{u} {Units.Field(metres, u)}");
        }
    }

    [Test]
    public void The_unit_saves_with_the_project_and_old_files_read_in_metres()
    {
        var p = SampleProject.CreateBlank("Units") with { Units = UnitSystem.FeetInches };
        Assert.That(ProjectJson.Deserialize(ProjectJson.Serialize(p)).Units, Is.EqualTo(UnitSystem.FeetInches));

        var old = System.Text.RegularExpressions.Regex.Replace(ProjectJson.Serialize(p), @",\s*""units"": ""\w+""", "");
        Assert.That(old, Does.Not.Contain("\"units\""));
        Assert.That(ProjectJson.Deserialize(old).Units, Is.EqualTo(UnitSystem.Metres));
    }

    [Test]
    public void Checks_read_in_the_project_units()
    {
        var p = SampleProject.Create();
        var metric = Checks.For(p).Select(i => i.Figure).ToList();
        var imperial = Checks.For(p with { Units = UnitSystem.FeetInches }).Select(i => i.Figure).ToList();
        Assert.That(metric.Count, Is.EqualTo(imperial.Count), "the units change the text, never the findings");
        Assert.That(metric.Any(f => f.Contains(" mm") || f.Contains(" m")), Is.True);
        Assert.That(imperial.Any(f => f.Contains(" mm") || f.Contains(" m²")), Is.False);
        Assert.That(imperial.Any(f => f.Contains('"')), Is.True);
    }
}
