using Microsoft.UI.Xaml.Controls.Primitives;
using Roomwright.Canvas;
using Roomwright.Core.Analysis;
using Roomwright.Core.Editing;
using Roomwright.Presentation;

namespace Roomwright.Views;

/// <summary>
/// Study's right pane, two pages on a segmented switch. Checks: a one-line verdict, then every issue
/// grouped by what it's about, each a button that finds it on the plan, rebuilt only when the issues
/// themselves change. Test fits: generated layouts as cards that preview on the plan while hovered or focused.
/// </summary>
public sealed partial class ChecksView : UserControl
{
    private readonly StackPanel _root = new() { Spacing = 20, Padding = new Thickness(16, 12, 16, 24) };
    private readonly StackPanel _checksPage = new() { Spacing = 20 };
    private readonly ToggleButton _checksTab = new() { Content = "Checks" };
    private readonly ToggleButton _fitsTab = new() { Content = "Test fits" };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _verdict = new();
    private readonly StackPanel _list = new() { Spacing = 18 };
    private readonly List<(Button Button, Issue Issue)> _rows = [];
    private readonly StackPanel _fits = new() { Spacing = 12 };
    private readonly Button _generate = new();
    private readonly StackPanel _cards = new() { Spacing = 12 };
    private readonly List<(Border Card, TestFitOption Option)> _cardRows = [];
    private EditorViewModel? _vm;
    private string? _signature;
    private IReadOnlyList<TestFitOption>? _shownFits;

    public ChecksView()
    {
        _verdict.Style = StyleOf("CaptionTextStyle");
        _verdict.TextWrapping = TextWrapping.Wrap;
        _checksPage.Children.Add(_verdict);
        _checksPage.Children.Add(_list);
        _root.Children.Add(_checksPage);

        var fitsHeader = new StackPanel { Spacing = 2 };
        fitsHeader.Children.Add(new TextBlock
        {
            Text = "Your furniture rearranged inside these walls, each layout checked like yours. Kitchen and bath fittings stay put.",
            Style = StyleOf("CaptionTextStyle"),
            TextWrapping = TextWrapping.Wrap,
        });
        _generate.Style = StyleOf("OutlinedButtonStyle");
        _generate.Click += async (_, _) =>
        {
            if (_vm is not null)
            {
                await _vm.GenerateTestFitsAsync();
            }
        };
        _fits.Children.Add(fitsHeader);
        _fits.Children.Add(_generate);
        _fits.Children.Add(_cards);
        _root.Children.Add(_fits);

        // The two pages share the pane: the cards stay in view while you compare them on the plan.
        var tabs = new Grid { ColumnSpacing = 2 };
        foreach (var (tab, column) in new[] { (_checksTab, 0), (_fitsTab, 1) })
        {
            tabs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tab.Style = StyleOf("SegmentToggleStyle");
            tab.HorizontalAlignment = HorizontalAlignment.Stretch;
            tab.HorizontalContentAlignment = HorizontalAlignment.Center;
            tab.Click += (_, _) => ShowPage(tab == _fitsTab);
            Grid.SetColumn(tab, column);
            tabs.Children.Add(tab);
        }
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Border
        {
            Margin = new Thickness(16, 16, 16, 0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3),
            Background = Res("SurfaceVariantBrush"),
            Child = tabs,
        });
        _scroll.Content = _root;
        Grid.SetRow(_scroll, 1);
        grid.Children.Add(_scroll);
        Content = grid;
        ShowPage(fits: false);
    }

    private void ShowPage(bool fits)
    {
        _checksTab.IsChecked = !fits;
        _fitsTab.IsChecked = fits;
        UpdatePages();
        _scroll.ChangeView(null, 0, null, disableAnimation: true);
        if (!fits)
        {
            _vm?.PreviewTestFit(null);
        }
    }

    /// <summary>The chosen page; with no rooms, the Checks page and its way back to Construct.</summary>
    private void UpdatePages()
    {
        var fits = _fitsTab.IsChecked == true && (_vm?.Committed.Rooms.Length ?? 0) > 0;
        _fits.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
        _checksPage.Visibility = fits ? Visibility.Collapsed : Visibility.Visible;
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
            else if (e.PropertyName is nameof(EditorViewModel.TestFits) or nameof(EditorViewModel.IsTestingFits)
                or nameof(EditorViewModel.ShowTestingFits) or nameof(EditorViewModel.NoBetterFit))
            {
                RefreshFits();
            }
            else if (e.PropertyName == nameof(EditorViewModel.PreviewedFit))
            {
                MarkPreview();
            }
        };
        ActualThemeChanged += (_, _) =>
        {
            // Thumbnails are drawn in the theme's colours.
            _shownFits = null;
            RefreshFits();
        };
        Refresh();
        RefreshFits();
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

        UpdatePages();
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

    // ── Test fits ───────────────────────────────────────────────────────────

    private void RefreshFits()
    {
        if (_vm is null)
        {
            return;
        }
        var fits = _vm.TestFits;
        _generate.IsEnabled = !_vm.IsTestingFits;
        _generate.Content = _vm.ShowTestingFits ? "Testing layouts…" : fits.Count > 0 || _vm.NoBetterFit ? "Try other layouts" : "Generate layouts";
        AutomationProperties.SetName(_generate, _vm.ShowTestingFits ? "Testing layouts" : (string)_generate.Content);
        if (ReferenceEquals(fits, _shownFits) && !(_vm.NoBetterFit && _cards.Children.Count == 0))
        {
            return;
        }
        _shownFits = fits;
        _cards.Children.Clear();
        _cardRows.Clear();
        if (_vm.NoBetterFit)
        {
            _cards.Children.Add(new TextBlock
            {
                Text = "No layout tested beats this one. Try other layouts, or change the shell or the brief.",
                Style = StyleOf("BodyTextStyle"),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }
        var now = _vm.CurrentFigures;
        foreach (var option in fits)
        {
            _cards.Children.Add(Card(option, now));
        }
        MarkPreview();
    }

    private Border Card(TestFitOption option, TestFitFigures now)
    {
        var body = new StackPanel { Spacing = 10 };

        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(new TextBlock { Text = $"Test fit {option.Letter}", Style = StyleOf("BodyTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var moved = new TextBlock { Text = $"{option.Moved.Count} moved", Style = StyleOf("CaptionTextStyle"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(moved, 1);
        title.Children.Add(moved);
        body.Children.Add(title);

        const int ThumbWidth = 244;
        const int ThumbHeight = 120;
        var thumb = new Image
        {
            Source = Thumbnails.Layout(option.Project, option.Moved.ToHashSet(), CanvasTheme.Current(ActualTheme == ElementTheme.Dark), ThumbWidth, ThumbHeight),
            Width = ThumbWidth,
            Height = ThumbHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(thumb, $"Plan of test fit {option.Letter}, moved pieces highlighted");
        body.Children.Add(new Border
        {
            Background = Res("SurfaceVariantBrush"),
            CornerRadius = (CornerRadius)Application.Current.Resources["Radius100CornerRadius"],
            Child = thumb,
        });

        // Three figures against the current layout. The sign carries better or worse, never the colour alone.
        var figures = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < 3; i++)
        {
            figures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        AddFigure(figures, 0, "To fix", $"{option.Fix}", Delta(option.Fix - now.Fix, 0.5, Count), option.Fix < now.Fix);
        AddFigure(figures, 1, "Usable floor", Units.Area(option.UsableFloor), Delta(option.UsableFloor - now.UsableFloor, 0.05, Units.Area), option.UsableFloor > now.UsableFloor + 0.05);
        AddFigure(figures, 2, "Longest walk", Units.Length(option.LongestRoute), Delta(option.LongestRoute - now.LongestRoute, 0.05, Units.Length), option.LongestRoute < now.LongestRoute - 0.05);
        body.Children.Add(figures);
        if (option.Review != now.Review)
        {
            body.Children.Add(new TextBlock
            {
                Text = $"{option.Review} to review ({Delta(option.Review - now.Review, 0.5, Count)})",
                Style = StyleOf("CaptionTextStyle"),
            });
        }

        var use = new Button { Style = StyleOf("OutlinedButtonStyle"), Content = "Use this layout" };
        AutomationProperties.SetName(use, $"Use test fit {option.Letter}: {option.Fix} to fix, {Units.Area(option.UsableFloor)} usable");
        use.Click += (_, _) => _vm?.ApplyTestFit(option);
        body.Children.Add(use);

        var card = new Border
        {
            Background = Res("SurfaceBrush"),
            BorderBrush = Res("OutlineVariantBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)Application.Current.Resources["Radius200CornerRadius"],
            Padding = new Thickness(12),
            Child = body,
        };
        // Hover or keyboard focus previews the layout on the plan; leaving puts yours back.
        card.PointerEntered += (_, _) => _vm?.PreviewTestFit(option);
        card.PointerExited += (_, _) =>
        {
            if (_vm?.PreviewedFit == option && (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) != use))
            {
                _vm.PreviewTestFit(null);
            }
        };
        use.GotFocus += (_, _) => _vm?.PreviewTestFit(option);
        use.LostFocus += (_, _) =>
        {
            if (_vm?.PreviewedFit == option)
            {
                _vm.PreviewTestFit(null);
            }
        };
        _cardRows.Add((card, option));
        return card;
    }

    private void AddFigure(Grid grid, int column, string label, string value, string delta, bool better)
    {
        var cell = new StackPanel { Spacing = 1 };
        cell.Children.Add(new TextBlock { Text = label, Style = StyleOf("CaptionTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        cell.Children.Add(new TextBlock { Text = value, Style = StyleOf("MonoTextStyle"), FontSize = 13 });
        cell.Children.Add(new TextBlock
        {
            Text = delta,
            Style = StyleOf("MonoTextStyle"),
            FontSize = 11,
            Foreground = Res(better ? "PrimaryBrush" : "OnSurfaceVariantBrush"),
        });
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    /// <summary>"−1", "+0.4 m²" or "same": the change against the current layout, "same" below <paramref name="threshold"/>.</summary>
    private static string Delta(double d, double threshold, Func<double, string> format) =>
        Math.Abs(d) < threshold ? "same" : (d > 0 ? "+" : "\u2212") + format(Math.Abs(d));

    private static string Count(double n) => n.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    private void MarkPreview()
    {
        var shown = _vm?.PreviewedFit;
        foreach (var (card, option) in _cardRows)
        {
            card.BorderBrush = Res(option == shown ? "PrimaryBrush" : "OutlineVariantBrush");
        }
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
