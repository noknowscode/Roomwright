using System.Globalization;
using System.Text.RegularExpressions;
using Roomwright.Core.Model;

namespace Roomwright.Core.Editing;

/// <summary>
/// Length entry and display. The model is in metres; text follows a <see cref="UnitSystem"/>. Every
/// formatter has an overload that takes the system, which Core analysis uses, and one that reads
/// <see cref="Display"/>, which the app sets from the open project.
/// </summary>
public static partial class Units
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private const double MetresPerInch = 0.0254;
    private const double SquareFeetPerSquareMetre = 10.763910417;

    /// <summary>The app's display unit: the open project's. Core analysis never reads it.</summary>
    public static UnitSystem Display { get; set; } = UnitSystem.Metres;

    public static bool IsImperial(UnitSystem u) => u is UnitSystem.FeetInches or UnitSystem.Inches;

    /// <summary>The unit's short name: "m", "cm", "mm", "ft-in", "in".</summary>
    public static string Abbreviation(UnitSystem u) => u switch
    {
        UnitSystem.Centimetres => "cm",
        UnitSystem.Millimetres => "mm",
        UnitSystem.FeetInches => "ft-in",
        UnitSystem.Inches => "in",
        _ => "m",
    };

    /// <summary>The unit a metric number is followed by, or "" in imperial, where the marks are part of the number.</summary>
    public static string Suffix(UnitSystem u) => u switch
    {
        UnitSystem.Centimetres => "cm",
        UnitSystem.Millimetres => "mm",
        UnitSystem.Metres => "m",
        _ => "",
    };

    /// <summary>A drawing's dimension string, with no unit in metric: "3.42", "342", "3420", <c>11'-2½"</c>, <c>134½"</c>.</summary>
    public static string Dimension(double metres) => Dimension(metres, Display);

    public static string Dimension(double metres, UnitSystem u) => u switch
    {
        UnitSystem.Centimetres => (metres * 100).ToString("0", Invariant),
        UnitSystem.Millimetres => (metres * 1000).ToString("0", Invariant),
        UnitSystem.FeetInches => FeetAndInches(metres),
        UnitSystem.Inches => InchesOnly(metres),
        _ => metres.ToString("0.00", Invariant),
    };

    /// <summary>A length with its unit: "3.42 m", "342 cm", "3420 mm", <c>11'-2½"</c>.</summary>
    public static string Length(double metres) => Length(metres, Display);

    public static string Length(double metres, UnitSystem u) => WithSuffix(Dimension(metres, u), u);

    /// <summary>An entry field's text, at the precision you type: "3.420 m", "342.0 cm", "3420 mm", <c>11'-2½"</c>.</summary>
    public static string Field(double metres) => Field(metres, Display);

    public static string Field(double metres, UnitSystem u) => u switch
    {
        UnitSystem.Metres => metres.ToString("0.000", Invariant) + " m",
        UnitSystem.Centimetres => (metres * 100).ToString("0.0", Invariant) + " cm",
        _ => Length(metres, u),
    };

    /// <summary>
    /// Small sizes: clearances, sweeps, risers. Millimetres in metres and mm, centimetres in cm, inches in
    /// imperial. Metric rounds to <paramref name="step"/> (10 mm by default, the study's own precision);
    /// imperial rounds to ¼".
    /// </summary>
    public static string Fine(double metres, bool unit = true, double step = 0.01) => Fine(metres, Display, unit, step);

    public static string Fine(double metres, UnitSystem u, bool unit = true, double step = 0.01)
    {
        if (IsImperial(u))
        {
            return InchesOnly(metres);
        }
        var rounded = Math.Round(metres / step) * step;
        return u == UnitSystem.Centimetres
            ? (rounded * 100).ToString(step < 0.01 ? "0.#" : "0", Invariant) + (unit ? " cm" : "")
            : (rounded * 1000).ToString("0", Invariant) + (unit ? " mm" : "");
    }

    /// <summary>Floor area: "12.4 m²" in metric, "133 ft²" in imperial.</summary>
    public static string Area(double squareMetres) => Area(squareMetres, Display);

    public static string Area(double squareMetres, UnitSystem u) => IsImperial(u)
        ? (squareMetres * SquareFeetPerSquareMetre).ToString("0", Invariant) + " ft²"
        : squareMetres.ToString("0.0", Invariant) + " m²";

    /// <summary>A length read aloud: "1.20 metres", "120 centimetres", "3 feet 11.25 inches".</summary>
    public static string Spoken(double metres) => Spoken(metres, Display);

    public static string Spoken(double metres, UnitSystem u)
    {
        switch (u)
        {
            case UnitSystem.Centimetres:
                return Dimension(metres, u) + " centimetres";
            case UnitSystem.Millimetres:
                return Dimension(metres, u) + " millimetres";
            case UnitSystem.Metres:
                return Dimension(metres, u) + " metres";
        }
        var quarters = (long)Math.Round(Math.Abs(metres) / MetresPerInch * 4);
        var inches = (quarters / 4.0).ToString("0.##", Invariant);
        if (u == UnitSystem.Inches || quarters < 48)
        {
            return inches + " inches";
        }
        return $"{quarters / 48} feet {(quarters % 48 / 4.0).ToString("0.##", Invariant)} inches";
    }

    public static string Angle(double degrees) => degrees.ToString("0.#", Invariant) + "°";

    private static string WithSuffix(string number, UnitSystem u) => Suffix(u) is { Length: > 0 } s ? number + " " + s : number;

    /// <summary><c>11'-2½"</c>: feet, a dash, inches to the nearest quarter.</summary>
    private static string FeetAndInches(double metres)
    {
        var quarters = (long)Math.Round(Math.Abs(metres) / MetresPerInch * 4);
        var sign = metres < 0 && quarters > 0 ? "-" : "";
        return $"{sign}{quarters / 48}'-{Quarters(quarters % 48)}\"";
    }

    /// <summary><c>134½"</c>: inches to the nearest quarter.</summary>
    private static string InchesOnly(double metres)
    {
        var quarters = (long)Math.Round(Math.Abs(metres) / MetresPerInch * 4);
        var sign = metres < 0 && quarters > 0 ? "-" : "";
        return $"{sign}{Quarters(quarters)}\"";
    }

    private static string Quarters(long quarters) => (quarters / 4).ToString(Invariant) + (quarters % 4) switch
    {
        1 => "¼",
        2 => "½",
        3 => "¾",
        _ => "",
    };

    /// <summary>Parses a length with the project's display unit for bare numbers. See the overload.</summary>
    public static bool TryParseLength(string? text, out double metres) => TryParseLength(text, Display, out metres);

    /// <summary>
    /// Parses "3.4 m", "340cm", "3400 mm", "11'", <c>11'-2"</c>, <c>11' 2½"</c>, <c>2 1/2"</c>, "134in". A unit
    /// you type always wins. A bare number reads in <paramref name="u"/>: feet in feet and inches, inches in
    /// inches, and in metres a number of 100 or more reads as centimetres ("340" → 3.40 m), the way
    /// people type room sizes.
    /// </summary>
    public static bool TryParseLength(string? text, UnitSystem u, out double metres)
    {
        metres = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var t = text.Trim().ToLowerInvariant().Replace(',', '.')
            .Replace('’', '\'').Replace('′', '\'').Replace('”', '"').Replace('″', '"')
            .Replace("¼", " 1/4").Replace("½", " 1/2").Replace("¾", " 3/4");

        var feet = FeetPattern().Match(t);
        var inchMark = InchMarkPattern().Match(t);
        if (feet.Success || inchMark.Success || IsImperial(u) && !MetricPattern().Match(t).Groups["u"].Success)
        {
            double ft = 0;
            var rest = t;
            if (feet.Success)
            {
                ft = double.Parse(feet.Groups["ft"].Value, Invariant);
                rest = feet.Groups["rest"].Value;
            }
            var inchText = InchMarkPattern().Match(rest) is { Success: true } im ? im.Groups["v"].Value : rest;
            if (!TryInches(inchText.Trim(), out var value))
            {
                return false;
            }
            // A bare number with no marks at all reads in the display unit.
            var bareFeet = !feet.Success && !inchMark.Success && u == UnitSystem.FeetInches;
            metres = bareFeet ? value * 12 * MetresPerInch : (ft * 12 + value) * MetresPerInch;
            return metres > 0 && double.IsFinite(metres);
        }

        var m = MetricPattern().Match(t);
        if (!m.Success)
        {
            return false;
        }
        var number = double.Parse(m.Groups["v"].Value, Invariant);
        metres = m.Groups["u"].Value switch
        {
            "mm" => number / 1000,
            "cm" => number / 100,
            "m" => number,
            _ => u switch
            {
                UnitSystem.Centimetres => number / 100,
                UnitSystem.Millimetres => number / 1000,
                _ => number >= 100 ? number / 100 : number,
            },
        };
        return metres > 0 && double.IsFinite(metres);
    }

    /// <summary>"2", "2.5", "2 1/2", "1/2" or nothing (zero) as a number.</summary>
    private static bool TryInches(string text, out double value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return true;
        }
        var m = InchesPattern().Match(text);
        if (!m.Success || !m.Groups["whole"].Success && !m.Groups["num"].Success)
        {
            return false;
        }
        value = m.Groups["whole"].Success ? double.Parse(m.Groups["whole"].Value, Invariant) : 0;
        if (m.Groups["num"].Success)
        {
            var den = double.Parse(m.Groups["den"].Value, Invariant);
            if (den == 0)
            {
                return false;
            }
            value += double.Parse(m.Groups["num"].Value, Invariant) / den;
        }
        return true;
    }

    public static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var t = text.Trim().TrimEnd('°', '%').Trim().Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, Invariant, out value) && double.IsFinite(value);
    }

    [GeneratedRegex(@"^(?<v>\d+(\.\d+)?|\.\d+)\s*(?<u>mm|cm|m)?$")]
    private static partial Regex MetricPattern();

    [GeneratedRegex(@"^(?<ft>\d+(\.\d+)?)\s*('|ft|feet|foot)\s*-?\s*(?<rest>.*)$")]
    private static partial Regex FeetPattern();

    [GeneratedRegex(@"^(?<v>.*?)\s*(""|in|inch|inches)$")]
    private static partial Regex InchMarkPattern();

    [GeneratedRegex(@"^(?<whole>\d+(\.\d+)?)?\s*((?<num>\d+)/(?<den>\d+))?$")]
    private static partial Regex InchesPattern();
}
