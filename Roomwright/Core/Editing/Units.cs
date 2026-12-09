using System.Globalization;
using System.Text.RegularExpressions;

namespace Roomwright.Core.Editing;

/// <summary>Length entry and display. The model is in metres; typed values accept m, cm, mm, ft and in.</summary>
public static partial class Units
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Dimension-string text: "3.42" (metres, two decimals), the way a drawing set labels lengths.</summary>
    public static string Dimension(double metres) => metres.ToString("0.00", Invariant);

    /// <summary>Field text: "3.420 m".</summary>
    public static string Length(double metres) => metres.ToString("0.000", Invariant) + " m";

    public static string Area(double squareMetres) => squareMetres.ToString("0.0", Invariant) + " m²";

    public static string Angle(double degrees) => degrees.ToString("0.#", Invariant) + "°";

    /// <summary>
    /// Parses "3.4", "3.4 m", "340cm", "3400 mm", "11'", "11' 2\"", "134in". A bare number is metres,
    /// unless it is 100 or more, which reads as centimetres ("340" → 3.40 m), the way people type room sizes.
    /// </summary>
    public static bool TryParseLength(string? text, out double metres)
    {
        metres = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var t = text.Trim().ToLowerInvariant().Replace(',', '.');

        var imperial = ImperialPattern().Match(t);
        if (imperial.Success && (imperial.Groups["ft"].Success || imperial.Groups["in"].Success))
        {
            var ft = imperial.Groups["ft"].Success ? double.Parse(imperial.Groups["ft"].Value, Invariant) : 0;
            var inches = imperial.Groups["in"].Success ? double.Parse(imperial.Groups["in"].Value, Invariant) : 0;
            metres = ft * 0.3048 + inches * 0.0254;
            return metres > 0;
        }

        var m = MetricPattern().Match(t);
        if (!m.Success)
        {
            return false;
        }
        var value = double.Parse(m.Groups["v"].Value, Invariant);
        metres = m.Groups["u"].Value switch
        {
            "mm" => value / 1000,
            "cm" => value / 100,
            "m" => value,
            _ => value >= 100 ? value / 100 : value,
        };
        return metres > 0 && double.IsFinite(metres);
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

    [GeneratedRegex(@"^((?<ft>\d+(\.\d+)?)\s*('|ft))?\s*((?<in>\d+(\.\d+)?)\s*(""|in))?$")]
    private static partial Regex ImperialPattern();
}
