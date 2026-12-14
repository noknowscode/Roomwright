using Uno.Toolkit.UI;

namespace Roomwright.Views;

/// <summary>
/// On/off switches drawn as Material filter chips with a leading check when on. Toolkit 11.0.1's
/// FilterChipStyle marks the on state with a fill only, and a chip outside a ChipGroup shows a remove button.
/// </summary>
internal static class FilterChips
{
    public static Chip Create(string label, bool isChecked, double fontSize, double checkSize)
    {
        var chip = new Chip { Style = (Style)Application.Current.Resources["FilterChipStyle"], Content = label, FontSize = fontSize, CanRemove = false };
        void Mark() => chip.Icon = chip.IsChecked == true ? new FontIcon { Glyph = "", FontSize = checkSize } : null;
        chip.Checked += (_, _) => Mark();
        chip.Unchecked += (_, _) => Mark();
        chip.IsChecked = isChecked;
        Mark();
        return chip;
    }
}
