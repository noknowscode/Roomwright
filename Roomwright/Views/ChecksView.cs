using Microsoft.UI.Xaml.Controls.Primitives;
using Roomwright.Canvas;
using Roomwright.Core.Analysis;
using Roomwright.Presentation;

namespace Roomwright.Views;

/// <summary>
/// Study's right pane: a one-line verdict, then every issue grouped by what it's about, each a button
/// that finds it on the plan. Rebuilt only when the issues themselves change.
/// </summary>
public sealed partial class ChecksView : UserControl
{
    private readonly StackPanel _root = new() { Spacing = 20, Padding = new Thickness(16, 16, 16, 24) };
    private readonly TextBlock _verdict = new();
    private readonly StackPanel _list = new() { Spacing = 18 };
    private readonly List<(Button Button, Issue Issue)> _rows = [];
    private EditorViewModel? _vm;
    private string? _signature;

    public ChecksView()
    {
        _verdict.Style = StyleOf("CaptionTextStyle");
        _verdict.TextWrapping = TextWrapping.Wrap;
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock { Text = "Checks", Style = StyleOf("PanelTitleStyle") });
        header.Children.Add(_verdict);
        _root.Children.Add(header);
        _root.Children.Add(_list);
        Content = new ScrollViewer { Content = _root, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    public void Attach(EditorViewModel vm)
    {
        _vm = vm;
        vm.DocumentChanged += Refresh;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.FocusedIssue))
            {
                MarkFocus();
            }
        };
        Refresh();
    }

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>The colour, glyph and word for a severity: never the colour alone.</summary>
    public static (string Brush, string Glyph, string Word) Look(Severity s) => s switch
    {
        Severity.Fix => ("ErrorBrush", "", "To fix"),
        Severity.Review => ("TertiaryBrush", "", "To review"),
        _ => ("OnSurfaceVariantBrush", "", "Note"),
    };

    private static string GroupName(CheckGroup g) => g switch
    {
        CheckGroup.Brief => "Brief",
        CheckGroup.Circulation => "Circulation",
        CheckGroup.Access => "Access",
        CheckGroup.Clearance => "Clearances",
        _ => "Structure",
    };

    public void Refresh()
    {
        if (_vm is null)
        {
            return;
        }
        var issues = _vm.Issues;
        var rooms = _vm.Committed.Rooms.Length;
        var signature = rooms + "#" + string.Join("|", issues.Select(i => $"{i.Key}:{i.Severity}:{i.Figure}"));
        if (signature == _signature)
        {
            return;
        }
        // No entrance on rebuild: the list changes under the user's hand as they edit, and a moving list is hard to read.
        _signature = signature;
        _list.Children.Clear();
        _rows.Clear();

        if (rooms == 0)
        {
            _verdict.Text = "Nothing to study yet.";
            var empty = new StackPanel { Spacing = 10 };
            empty.Children.Add(new TextBlock { Text = "Draw a room in Construct to study it.", Style = StyleOf("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
            var go = new Button { Style = StyleOf("OutlinedButtonStyle"), Content = "Go to Construct" };
            go.Click += (_, _) => _vm.Stage = Stage.Construct;
            empty.Children.Add(go);
            _list.Children.Add(empty);
            return;
        }

        _verdict.Text = Verdict(issues);
        if (!issues.Any(i => i.Severity is Severity.Fix or Severity.Review))
        {
            var study = Study.For(_vm.Committed);
            var allAccessible = study.Rooms.All(r => r.Accessible);
            _list.Children.Add(new TextBlock
            {
                Text = allAccessible ? "Nothing to fix. Routes reach every room at 900 mm." : "Nothing to fix. Every room can be walked to.",
                Style = StyleOf("BodyTextStyle"),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        // Groups in order of their worst issue, so the panel opens on what matters most.
        foreach (var group in issues.GroupBy(i => i.Group).OrderBy(g => g.Min(i => i.Severity)).ThenBy(g => g.Key))
        {
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(new TextBlock { Text = GroupName(group.Key).ToUpperInvariant(), Style = StyleOf("SectionHeaderStyle"), Margin = new Thickness(0, 0, 0, 4) });
            foreach (var issue in group)
            {
                panel.Children.Add(Row(issue));
            }
            _list.Children.Add(panel);
        }
        MarkFocus();
    }

    private static string Verdict(IReadOnlyList<Issue> issues)
    {
        var fix = issues.Count(i => i.Severity == Severity.Fix);
        var review = issues.Count(i => i.Severity == Severity.Review);
        var notes = issues.Count(i => i.Severity == Severity.Note);
        var parts = new List<string>();
        if (fix > 0) parts.Add($"{fix} to fix");
        if (review > 0) parts.Add($"{review} to review");
        if (notes > 0) parts.Add($"{notes} {(notes == 1 ? "note" : "notes")}");
        return parts.Count == 0 ? "Every check passes." : string.Join(" · ", parts);
    }

    private Button Row(Issue issue)
    {
        var (brush, glyph, word) = Look(issue.Severity);
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Res(brush), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = issue.Title, Style = StyleOf("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(issue.Figure))
        {
            text.Children.Add(new TextBlock { Text = issue.Figure, Style = StyleOf("MonoTextStyle"), FontSize = 11, Foreground = Res("OnSurfaceVariantBrush"), TextWrapping = TextWrapping.Wrap });
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var button = new Button
        {
            Style = StyleOf("TileButtonStyle"),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = grid,
            Padding = new Thickness(8, 8, 8, 8),
        };
        AutomationProperties.SetName(button, $"{word}: {issue.Spoken}");
        ToolTipService.SetToolTip(button, $"{word} · show on the plan");
        button.Click += (_, _) => _vm?.Locate(issue);
        _rows.Add((button, issue));
        return button;
    }

    private void MarkFocus()
    {
        var focus = _vm?.FocusedIssue?.Key;
        foreach (var (button, issue) in _rows)
        {
            button.BorderBrush = issue.Key == focus ? Res("PrimaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }
}
