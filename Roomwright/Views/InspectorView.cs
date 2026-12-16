using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Roomwright.Canvas;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Model;
using Roomwright.Presentation;
using Windows.System;

namespace Roomwright.Views;

/// <summary>
/// Renders <see cref="InspectorContent"/>. The layout is rebuilt only when its key changes; otherwise
/// values refresh in place, so typing in one field and tabbing to the next keeps focus.
/// </summary>
public sealed partial class InspectorView : UserControl
{
    private readonly StackPanel _root = new() { Spacing = 20, Padding = new Thickness(16, 16, 16, 24) };
    private readonly List<Action> _refreshers = [];
    private EditorViewModel? _vm;
    private string? _key;
    private bool _refreshing;

    /// <summary>What the panel shows: the selection's properties by default, or another source (Study's brief).</summary>
    public Func<EditorViewModel, InspectorContent> Source { get; set; } = Inspector.Build;

    public InspectorView()
    {
        Content = new ScrollViewer { Content = _root, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    public void Attach(EditorViewModel vm)
    {
        _vm = vm;
        vm.DocumentChanged += Refresh;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EditorViewModel.Selection) or nameof(EditorViewModel.Stage) or nameof(EditorViewModel.PaintMaterialId))
            {
                Refresh();
            }
        };
        Refresh();
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    public void Refresh()
    {
        if (_vm is null)
        {
            return;
        }
        var content = Source(_vm);
        // A change of units rebuilds too: titles and subtitles carry lengths.
        var key = $"{content.Key}|{Units.Display}";
        if (key != _key)
        {
            _key = key;
            Rebuild(content);
            return;
        }
        _refreshing = true;
        foreach (var r in _refreshers)
        {
            r();
        }
        _refreshing = false;
    }

    private void Rebuild(InspectorContent content)
    {
        _root.Children.Clear();
        _refreshers.Clear();
        if (_vm is not null)
        {
            // A rebuilt panel has nothing under the pointer.
            _vm.HighlightMaterialId = null;
        }

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock { Text = content.Title, Style = StyleOf("PanelTitleStyle") });
        if (!string.IsNullOrEmpty(content.Subtitle))
        {
            header.Children.Add(new TextBlock { Text = content.Subtitle, Style = StyleOf("CaptionTextStyle") });
        }
        _root.Children.Add(header);

        foreach (var section in content.Sections)
        {
            var panel = new StackPanel { Spacing = 10 };
            if (!string.IsNullOrEmpty(section.Title))
            {
                panel.Children.Add(new TextBlock { Text = section.Title.ToUpperInvariant(), Style = StyleOf("SectionHeaderStyle") });
            }
            foreach (var field in section.Fields)
            {
                panel.Children.Add(Build(field));
            }
            _root.Children.Add(panel);
        }

        // A short fade + rise as the panel's subject changes.
        if (_vm is { ReduceMotion: false })
        {
            Entrance.Play(_root);
        }
    }

    private static Grid Row(string label, UIElement control)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 34 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = new TextBlock { Text = label, Style = StyleOf("CaptionTextStyle"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        grid.Children.Add(text);
        Grid.SetColumn((FrameworkElement)control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private UIElement Build(Field field) => field switch
    {
        LengthField f => BuildText(f.Label, () => Units.Field(f.Get()), text =>
        {
            if (Units.TryParseLength(text, out var v) && v >= f.Min - 1e-9 && v <= f.Max + 1e-9)
            {
                if (Math.Abs(v - f.Get()) > 1e-6) f.Set(v);
                return true;
            }
            return false;
        }, mono: true, error: $"Type a length between {Units.Length(f.Min)} and {Units.Length(f.Max)}, like 3.4 m, 340 cm or 11'-2\""),
        NumberField f => BuildText(f.Label, () => f.Get().ToString(f.Format, System.Globalization.CultureInfo.InvariantCulture) + f.Unit, text =>
        {
            if (Units.TryParseNumber(text, out var v) && v >= f.Min && v <= f.Max)
            {
                if (Math.Abs(v - f.Get()) > 1e-6) f.Set(v);
                return true;
            }
            return false;
        }, mono: true, error: $"Type a number between {f.Min} and {f.Max}"),
        TextField f => BuildText(f.Label, f.Get, text => { if (text != f.Get()) f.Set(text); return true; }, mono: false, error: ""),
        ReadoutField f => BuildReadout(f),
        ChoiceField f => BuildChoice(f),
        ToggleField f => BuildToggle(f),
        SliderField f => BuildSlider(f),
        MaterialField f => BuildMaterial(f),
        SampleBoardField f => BuildSampleBoard(f),
        NoteField f => new TextBlock { Text = f.Text, Style = StyleOf("CaptionTextStyle"), FontSize = 12, LineHeight = 17 },
        ActionsField f => BuildActions(f),
        UsesField f => BuildUses(f),
        _ => new TextBlock(),
    };

    private UIElement BuildText(string label, Func<string> get, Func<string, bool> commit, bool mono, string error)
    {
        var box = new TextBox
        {
            Style = StyleOf(mono ? "FieldTextBoxStyle" : "FieldNameTextBoxStyle"),
            Text = get(),
            IsSpellCheckEnabled = false,
        };
        AutomationProperties.SetName(box, label);
        var normalBrush = box.BorderBrush;
        void Apply()
        {
            if (_refreshing)
            {
                return;
            }
            // Unchanged text commits nothing: a rounded display (¼", 1 mm) must never rewrite the model.
            if (box.Text == get())
            {
                box.BorderBrush = normalBrush;
                ToolTipService.SetToolTip(box, null);
                return;
            }
            if (commit(box.Text))
            {
                box.BorderBrush = normalBrush;
                ToolTipService.SetToolTip(box, null);
                box.Text = get();
            }
            else
            {
                box.BorderBrush = Res("ErrorBrush");
                ToolTipService.SetToolTip(box, error);
                _vm?.ShowToast(error, null, null);
            }
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                Apply();
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Escape)
            {
                box.Text = get();
                box.BorderBrush = normalBrush;
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => Apply();
        box.GotFocus += (_, _) => box.SelectAll();
        _refreshers.Add(() =>
        {
            if (box.FocusState == FocusState.Unfocused)
            {
                box.Text = get();
            }
        });
        return Row(label, box);
    }

    private UIElement BuildReadout(ReadoutField f)
    {
        var text = new TextBlock { Text = f.Get(), Style = StyleOf("MonoTextStyle"), Foreground = Res("OnSurfaceBrush"), VerticalAlignment = VerticalAlignment.Center };
        _refreshers.Add(() => text.Text = f.Get());
        return Row(f.Label, text);
    }

    private UIElement BuildChoice(ChoiceField f)
    {
        if (f.Options.Count <= 3 && f.Options.All(o => o.Length <= 9))
        {
            // Short choices read best as a segmented switch, the same control as the view switch.
            var row = new Grid { ColumnSpacing = 2 };
            var toggles = new List<ToggleButton>();
            for (var i = 0; i < f.Options.Count; i++)
            {
                var index = i;
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var t = new ToggleButton
                {
                    Style = StyleOf("SegmentToggleStyle"),
                    Content = new TextBlock { Text = f.Options[i], TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(2, 0, 2, 0),
                };
                AutomationProperties.SetName(t, $"{f.Label}: {f.Options[i]}");
                t.Click += (_, _) =>
                {
                    if (f.Get() != index)
                    {
                        f.Set(index);
                    }
                    t.IsChecked = f.Get() == index;
                };
                Grid.SetColumn(t, i);
                row.Children.Add(t);
                toggles.Add(t);
            }
            void Update()
            {
                var active = f.Get();
                for (var i = 0; i < toggles.Count; i++)
                {
                    toggles[i].IsChecked = i == active;
                }
            }
            Update();
            _refreshers.Add(Update);
            var well = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Background = Res("SurfaceVariantBrush"), Child = row };
            return Row(f.Label, well);
        }
        var combo = new ComboBox { ItemsSource = f.Options, SelectedIndex = f.Get(), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 34, FontSize = 13 };
        AutomationProperties.SetName(combo, f.Label);
        combo.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && combo.SelectedIndex >= 0 && combo.SelectedIndex != f.Get())
            {
                f.Set(combo.SelectedIndex);
            }
        };
        _refreshers.Add(() => combo.SelectedIndex = f.Get());
        return Row(f.Label, combo);
    }

    private UIElement BuildUses(UsesField f)
    {
        var panel = new StackPanel { Spacing = 6 };
        TextBlock? hint = null;
        if (!string.IsNullOrEmpty(f.Label))
        {
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            name.Children.Add(new TextBlock { Text = f.Label, Style = StyleOf("BodyTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center });
            // A room with no use can't be checked: say so beside its name, in words.
            hint = new TextBlock { Text = "Set a use", Style = StyleOf("CaptionTextStyle"), FontSize = 12, Foreground = Res("TertiaryBrush"), VerticalAlignment = VerticalAlignment.Center };
            name.Children.Add(hint);
            head.Children.Add(name);
            var detail = new TextBlock { Text = f.Detail(), Style = StyleOf("MonoTextStyle"), FontSize = 11, Foreground = Res("OnSurfaceVariantBrush"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(detail, 1);
            head.Children.Add(detail);
            _refreshers.Add(() => detail.Text = f.Detail());
            panel.Children.Add(head);
        }

        // Eight chips in two rows of four: the panel is too narrow for a wrapping row to read as a set.
        // They sit in the same SurfaceVariant well as the other segmented rows, so a checked chip
        // (Surface fill) shows on both the Surface inspector and the Background study pane.
        var chips = new Grid { ColumnSpacing = 2, RowSpacing = 2 };
        for (var c = 0; c < 4; c++) chips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toggles = new List<(ToggleButton Button, RoomUses Use)>();
        for (var i = 0; i < RoomUse.All.Length; i++)
        {
            var use = RoomUse.All[i];
            var t = new ToggleButton
            {
                Style = StyleOf("SegmentToggleStyle"),
                Content = new TextBlock { Text = RoomUse.Label(use), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(2, 0, 2, 0),
                Height = 26,
            };
            AutomationProperties.SetName(t, string.IsNullOrEmpty(f.Label) ? RoomUse.Label(use) : $"{f.Label}: {RoomUse.Label(use)}");
            t.Click += (_, _) =>
            {
                var next = t.IsChecked == true ? f.Get() | use : f.Get() & ~use;
                if (next != f.Get())
                {
                    f.Set(next);
                }
            };
            Grid.SetColumn(t, i % 4);
            Grid.SetRow(t, i / 4);
            chips.Children.Add(t);
            toggles.Add((t, use));
        }
        void Update()
        {
            var uses = f.Get();
            foreach (var (button, use) in toggles)
            {
                button.IsChecked = uses.HasFlag(use);
            }
            if (hint is not null)
            {
                hint.Visibility = uses == RoomUses.None ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        Update();
        _refreshers.Add(Update);
        panel.Children.Add(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Background = Res("SurfaceVariantBrush"), Child = chips });
        return panel;
    }

    private UIElement BuildToggle(ToggleField f)
    {
        var toggle = new ToggleSwitch { IsOn = f.Get(), OnContent = "", OffContent = "", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 0 };
        AutomationProperties.SetName(toggle, f.Label);
        toggle.Toggled += (_, _) =>
        {
            if (!_refreshing && toggle.IsOn != f.Get())
            {
                f.Set(toggle.IsOn);
            }
        };
        _refreshers.Add(() => toggle.IsOn = f.Get());
        var grid = new Grid { MinHeight = 34 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = f.Label, Style = StyleOf("BodyTextStyle"), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return grid;
    }

    private UIElement BuildSlider(SliderField f)
    {
        var value = new TextBlock { Text = f.Format(f.Get()), Style = StyleOf("MonoTextStyle"), Foreground = Res("OnSurfaceBrush"), HorizontalAlignment = HorizontalAlignment.Right };
        var slider = new Slider { Minimum = f.Min, Maximum = f.Max, StepFrequency = f.Step, Value = f.Get(), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(slider, f.Label);
        var commit = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
        commit.Tick += (_, _) =>
        {
            commit.Stop();
            if (Math.Abs(slider.Value - f.Get()) > 1e-9)
            {
                f.Set(slider.Value);
            }
        };
        slider.ValueChanged += (_, e) =>
        {
            value.Text = f.Format(e.NewValue);
            if (_refreshing)
            {
                return;
            }
            f.Preview(e.NewValue);
            commit.Stop();
            commit.Start();
        };
        _refreshers.Add(() =>
        {
            if (!commit.IsEnabled)
            {
                slider.Value = f.Get();
                value.Text = f.Format(f.Get());
            }
        });
        var top = new Grid();
        top.Children.Add(new TextBlock { Text = f.Label, Style = StyleOf("CaptionTextStyle"), FontSize = 12 });
        top.Children.Add(value);
        var panel = new StackPanel { Spacing = 0 };
        panel.Children.Add(top);
        panel.Children.Add(slider);
        return panel;
    }

    private UIElement BuildMaterial(MaterialField f)
    {
        var swatch = new Image { Width = 22, Height = 22, Stretch = Stretch.UniformToFill };
        var swatchHost = new Border { CornerRadius = (CornerRadius)Application.Current.Resources["Radius100CornerRadius"], Child = swatch, Width = 22, Height = 22 };
        var name = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        content.Children.Add(swatchHost);
        content.Children.Add(name);
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Style = StyleOf("OutlinedButtonStyle"),
            Padding = new Thickness(6, 4, 10, 4),
            MinHeight = 34,
        };
        void Update()
        {
            var id = f.Get();
            swatch.Source = Thumbnails.Material(id, 44);
            name.Text = Materials.Get(id).Name;
            AutomationProperties.SetName(button, $"{f.Label}: {name.Text}");
        }
        Update();
        _refreshers.Add(Update);

        var flyout = new Flyout { Placement = FlyoutPlacementMode.LeftEdgeAlignedTop };
        button.Click += (_, _) =>
        {
            flyout.Content = MaterialPicker(f, () => flyout.Hide());
            flyout.ShowAt(button);
        };
        return Row(f.Label, button);
    }

    /// <summary>
    /// The sample board: the leading floor and wall share the first row, the other floors and walls the
    /// second, then the chips six to a row, each keyed with its schedule code. The line underneath reads
    /// out the sample under the pointer (or keyboard focus), like a drawing's title block.
    /// </summary>
    private UIElement BuildSampleBoard(SampleBoardField f)
    {
        const int Columns = 6;
        const string Idle = "Hover a sample to find it in the model · click to paint with it";
        var root = new StackPanel { Spacing = 10 };
        var board = new Grid { RowSpacing = 6, ColumnSpacing = 6 };
        for (var i = 0; i < Columns; i++)
        {
            board.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        var legend = new TextBlock { Style = StyleOf("CaptionTextStyle"), FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, MinHeight = 34 };
        root.Children.Add(board);
        root.Children.Add(legend);

        var rings = new List<(Sample Sample, Border Ring)>();
        string? signature = null;
        var radius = (CornerRadius)Application.Current.Resources["Radius100CornerRadius"];
        var mono = (FontFamily)Application.Current.Resources["MonoFontFamily"];

        void ShowLegend(Sample? s)
        {
            legend.Inlines.Clear();
            if (s is null)
            {
                legend.Inlines.Add(new Run { Text = rings.Count == 0 ? "Draw a room to start the board: its floor and walls come first." : Idle });
                return;
            }
            legend.Inlines.Add(new Run { Text = s.Code + "  ", FontFamily = mono, Foreground = Res("PrimaryBrush") });
            legend.Inlines.Add(new Run { Text = Materials.Get(s.MaterialId).Name, Foreground = Res("OnSurfaceBrush") });
            legend.Inlines.Add(new Run { Text = " — " + s.Where });
        }

        void Hover(Sample s, bool on)
        {
            ShowLegend(on ? s : null);
            if (_vm is null)
            {
                return;
            }
            if (on)
            {
                _vm.HighlightMaterialId = s.MaterialId;
            }
            else if (_vm.HighlightMaterialId == s.MaterialId)
            {
                _vm.HighlightMaterialId = null;
            }
        }

        bool Active(Sample s) => _vm is { Tool: Tool.Paint } vm && vm.PaintMaterialId == s.MaterialId;

        void Ring(Border ring, Sample s)
        {
            var active = Active(s);
            ring.BorderThickness = new Thickness(active ? 2 : 1);
            ring.BorderBrush = active ? Res("PrimaryBrush") : Res("OutlineVariantBrush");
        }

        Button Tile(Sample s, bool large, int thumb)
        {
            var swatch = new Grid();
            swatch.Children.Add(new Image { Source = Thumbnails.Material(s.MaterialId, thumb), Stretch = Stretch.UniformToFill });
            if (large)
            {
                // The schedule code on a paper tag, as pinned samples are labelled.
                swatch.Children.Add(new Border
                {
                    Background = Res("SurfaceBrush"),
                    CornerRadius = (CornerRadius)Application.Current.Resources["Radius050CornerRadius"],
                    Padding = new Thickness(4, 1, 4, 1),
                    Margin = new Thickness(5),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Child = new TextBlock { Text = s.Code, FontFamily = mono, FontSize = 10, Foreground = Res("OnSurfaceBrush") },
                });
            }
            var ring = new Border { CornerRadius = radius, Child = swatch };
            Ring(ring, s);
            rings.Add((s, ring));
            UIElement content = ring;
            if (!large)
            {
                var stack = new StackPanel { Spacing = 3 };
                ring.Height = 40;
                stack.Children.Add(ring);
                stack.Children.Add(new TextBlock { Text = s.Code, FontFamily = mono, FontSize = 10, Style = StyleOf("MonoTextStyle"), HorizontalAlignment = HorizontalAlignment.Center });
                content = stack;
            }
            var button = new Button { Style = StyleOf("PlainButtonStyle"), Content = content };
            AutomationProperties.SetName(button, $"{s.Code} {Materials.Get(s.MaterialId).Name}: {s.Where}. Paint with it.");
            button.PointerEntered += (_, _) => Hover(s, true);
            button.PointerExited += (_, _) => Hover(s, false);
            button.GotFocus += (_, _) => Hover(s, true);
            button.LostFocus += (_, _) => Hover(s, false);
            var id = s.MaterialId;
            button.Click += (_, _) => _vm?.StartPainting(id);
            return button;
        }

        void Place(FrameworkElement e, int row, int column, int span)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            Grid.SetColumnSpan(e, span);
            board.Children.Add(e);
        }

        void Update()
        {
            var samples = f.Get();
            var sig = string.Join("|", samples.Select(s => $"{s.Code}:{s.MaterialId}:{s.Where}"));
            if (sig == signature)
            {
                foreach (var (s, ring) in rings)
                {
                    Ring(ring, s);
                }
                return;
            }
            signature = sig;
            board.Children.Clear();
            board.RowDefinitions.Clear();
            rings.Clear();
            var large = samples.Where(s => s.Large).ToList();
            var chips = samples.Where(s => !s.Large).ToList();
            var row = 0;
            void AddRow(double height)
            {
                board.RowDefinitions.Add(new RowDefinition { Height = height > 0 ? new GridLength(height) : GridLength.Auto });
            }

            // Row one: the leading floor wide, the leading wall beside it.
            var floor = large.FirstOrDefault(s => s.Code.StartsWith("FL", StringComparison.Ordinal));
            var wall = large.FirstOrDefault(s => s.Code.StartsWith("WL", StringComparison.Ordinal));
            if (floor is not null || wall is not null)
            {
                AddRow(92);
                if (floor is not null)
                {
                    Place(Tile(floor, true, 192), row, 0, wall is null ? Columns : 4);
                }
                if (wall is not null)
                {
                    Place(Tile(wall, true, 128), row, floor is null ? 0 : 4, floor is null ? Columns : 2);
                }
                row++;
            }
            // Then the other floors and walls, three to a row. They keep one size, so a short last row
            // stays left-aligned: on a board, a bigger sample would read as a more important finish.
            var rest = large.Where(s => s != floor && s != wall).ToList();
            const int span = Columns / 3;
            for (var i = 0; i < rest.Count; i += 3)
            {
                AddRow(58);
                var chunk = rest.Skip(i).Take(3).ToList();
                for (var j = 0; j < chunk.Count; j++)
                {
                    Place(Tile(chunk[j], true, 128), row, j * span, span);
                }
                row++;
            }
            // Then the chips.
            for (var i = 0; i < chips.Count; i += Columns)
            {
                AddRow(0);
                var chunk = chips.Skip(i).Take(Columns).ToList();
                for (var j = 0; j < chunk.Count; j++)
                {
                    Place(Tile(chunk[j], false, 64), row, j, 1);
                }
                row++;
            }
            ShowLegend(null);
        }

        Update();
        _refreshers.Add(Update);
        return root;
    }

    private static UIElement MaterialPicker(MaterialField f, Action close)
    {
        var panel = new StackPanel { Spacing = 12, Width = 312, Padding = new Thickness(4) };
        foreach (var group in f.Groups)
        {
            panel.Children.Add(new TextBlock { Text = group.ToString().ToUpperInvariant(), Style = StyleOf("SectionHeaderStyle") });
            var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 74, ItemHeight = 84, MaximumRowsOrColumns = 4 };
            foreach (var m in Materials.Group(group))
            {
                var tile = new StackPanel { Spacing = 4, Padding = new Thickness(4) };
                var border = new Border
                {
                    CornerRadius = (CornerRadius)Application.Current.Resources["Radius200CornerRadius"],
                    Width = 58,
                    Height = 50,
                    BorderThickness = new Thickness(m.Id == f.Get() ? 2 : 0),
                    BorderBrush = Res("PrimaryBrush"),
                    Child = new Image { Source = Thumbnails.Material(m.Id, 64), Stretch = Stretch.UniformToFill },
                };
                tile.Children.Add(border);
                tile.Children.Add(new TextBlock { Text = m.Name, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 66 });
                var b = new Button { Content = tile, Padding = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
                AutomationProperties.SetName(b, m.Name);
                ToolTipService.SetToolTip(b, m.Name);
                var id = m.Id;
                b.Click += (_, _) => { close(); if (id != f.Get()) f.Set(id); };
                grid.Children.Add(b);
            }
            panel.Children.Add(grid);
        }
        return new ScrollViewer { Content = panel, MaxHeight = 460 };
    }

    private static UIElement BuildActions(ActionsField f)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var a in f.Actions)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(new FontIcon { Glyph = a.Glyph, FontSize = 14 });
            content.Children.Add(new TextBlock { Text = a.Label, FontSize = 13 });
            var b = new Button { Content = content, Style = StyleOf("TextButtonStyle"), Padding = new Thickness(8, 4, 10, 4) };
            if (a.Destructive)
            {
                b.Foreground = Res("ErrorBrush");
            }
            AutomationProperties.SetName(b, a.Label);
            var run = a.Run;
            b.Click += (_, _) => run();
            panel.Children.Add(b);
        }
        return panel;
    }
}
