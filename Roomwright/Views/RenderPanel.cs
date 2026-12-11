using System.ComponentModel;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;
using Roomwright.Core.Rendering;
using Roomwright.Presentation;

namespace Roomwright.Views;

/// <summary>
/// The Render stage's property panel: frame (aspect, straight verticals), quality presets with a
/// time estimate for this machine, the Render action, progress drawn as a dimension line, and what
/// to do with the result (export, compare, before/after denoising).
/// </summary>
public sealed partial class RenderPanel : UserControl
{
    private readonly StackPanel _root = new() { Spacing = 22, Padding = new Thickness(16, 16, 16, 24) };
    private readonly List<(ToggleButton Button, RenderAspect Aspect)> _aspects = [];
    private readonly List<(Button Button, RenderQuality Quality, TextBlock Caption, TextBlock Estimate)> _qualities = [];
    private readonly ToggleSwitch _verticals = new() { OnContent = null, OffContent = null, MinWidth = 0 };
    private readonly Button _render = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 40 };
    private readonly TextBlock _renderLabel = new() { Text = "Render", FontSize = 14 };
    private readonly StackPanel _progress = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly DimensionProgress _bar = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _cancel = new() { Content = "Stop and keep passes" };
    private readonly Button _retry = new() { Content = "Retry" };
    private readonly StackPanel _result = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly Button _export = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ToggleButton _compare = new() { Content = "Compare", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ToggleButton _noisy = new() { Content = "Before denoising", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _compareHint = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private RenderViewModel? _vm;

    public event Action? RenderRequested;
    public event Action? ExportRequested;

    public RenderPanel()
    {
        Content = new ScrollViewer { Content = _root, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public void Attach(RenderViewModel vm, EditorViewModel editor)
    {
        _vm = vm;
        Build();
        vm.PropertyChanged += OnChanged;
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EditorViewModel.SchemeName))
            {
                Refresh();
            }
        };
        Refresh();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void Build()
    {
        var vm = _vm!;
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock { Text = "Render", FontFamily = (FontFamily)Application.Current.Resources["DisplayFontFamily"], FontSize = 30 });
        header.Children.Add(new TextBlock
        {
            Text = "Frame the shot in the 3D view, then render. Light is path traced on this computer.",
            Style = StyleOf("CaptionTextStyle"),
            TextWrapping = TextWrapping.Wrap,
        });
        _root.Children.Add(header);

        // Frame.
        var frame = Section("Frame");
        var aspectRow = new Grid { ColumnSpacing = 2 };
        foreach (var aspect in Enum.GetValues<RenderAspect>())
        {
            aspectRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var t = new ToggleButton
            {
                Style = StyleOf("SegmentToggleStyle"),
                Content = RenderViewModel.Label(aspect),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                FontFamily = (FontFamily)Application.Current.Resources["MonoFontFamily"],
                Padding = new Thickness(4, 0, 4, 0),
            };
            AutomationProperties.SetName(t, $"Aspect ratio {RenderViewModel.Label(aspect)}");
            t.Click += (_, _) =>
            {
                vm.Aspect = aspect;
                Refresh();
            };
            Grid.SetColumn(t, _aspects.Count);
            aspectRow.Children.Add(t);
            _aspects.Add((t, aspect));
        }
        frame.Children.Add(Row("Aspect", new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Background = Res("SurfaceVariantBrush"), Child = aspectRow }));
        AutomationProperties.SetName(_verticals, "Straight verticals");
        _verticals.Toggled += (_, _) => vm.StraightVerticals = _verticals.IsOn;
        frame.Children.Add(Row("Verticals", _verticals));
        frame.Children.Add(new TextBlock
        {
            Text = "Straight keeps walls vertical, the way a shift lens does in architectural photography.",
            Style = StyleOf("CaptionTextStyle"),
            TextWrapping = TextWrapping.Wrap,
        });

        // Quality.
        var quality = Section("Quality");
        foreach (var q in Enum.GetValues<RenderQuality>())
        {
            var title = new TextBlock { Text = q.ToString(), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            var caption = new TextBlock { Style = StyleOf("MonoTextStyle"), FontSize = 11, Foreground = Res("OnSurfaceVariantBrush") };
            var estimate = new TextBlock { Style = StyleOf("MonoTextStyle"), FontSize = 11, Foreground = Res("OnSurfaceVariantBrush"), HorizontalAlignment = HorizontalAlignment.Right };
            var content = new Grid { RowSpacing = 2, ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(title);
            Grid.SetRow(caption, 1);
            Grid.SetColumnSpan(caption, 2);
            content.Children.Add(caption);
            Grid.SetColumn(estimate, 1);
            content.Children.Add(estimate);
            var button = new Button
            {
                Style = StyleOf("TileButtonStyle"),
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
            };
            AutomationProperties.SetName(button, $"{q} quality");
            button.Click += (_, _) =>
            {
                vm.Quality = q;
                Refresh();
            };
            quality.Children.Add(button);
            _qualities.Add((button, q, caption, estimate));
        }

        // Action and progress.
        var action = new StackPanel { Spacing = 12 };
        _render.Style = StyleOf("FilledButtonStyle");
        var renderContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        renderContent.Children.Add(new FontIcon { Glyph = "", FontSize = 15 });
        renderContent.Children.Add(_renderLabel);
        _render.Content = renderContent;
        AutomationProperties.SetName(_render, "Render");
        ToolTipService.SetToolTip(_render, "Render the framed shot (Ctrl+Enter)");
        _render.Click += (_, _) => RenderRequested?.Invoke();
        action.Children.Add(_render);

        _status.Style = StyleOf("BodyTextStyle");
        _detail.Style = StyleOf("MonoTextStyle");
        _detail.FontSize = 11;
        _detail.Foreground = Res("OnSurfaceVariantBrush");
        _cancel.Style = StyleOf("OutlinedButtonStyle");
        _cancel.HorizontalAlignment = HorizontalAlignment.Stretch;
        _cancel.Click += (_, _) => vm.Cancel();
        _retry.Style = StyleOf("OutlinedButtonStyle");
        _retry.HorizontalAlignment = HorizontalAlignment.Stretch;
        _retry.Click += async (_, _) => await vm.RetryAsync();
        AutomationProperties.SetName(_bar, "Render progress");
        _progress.Children.Add(_bar);
        _progress.Children.Add(_status);
        _progress.Children.Add(_detail);
        _progress.Children.Add(_cancel);
        _progress.Children.Add(_retry);
        action.Children.Add(_progress);
        _root.Children.Add(action);

        // Result.
        _result.Children.Add(new TextBlock { Text = "RESULT", Style = StyleOf("SectionHeaderStyle") });
        _export.Style = StyleOf("OutlinedButtonStyle");
        var exportContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        exportContent.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        exportContent.Children.Add(new TextBlock { Text = "Export PNG", FontSize = 13 });
        _export.Content = exportContent;
        AutomationProperties.SetName(_export, "Export PNG");
        _export.Click += (_, _) => ExportRequested?.Invoke();
        _result.Children.Add(_export);
        var toggles = new Grid { ColumnSpacing = 2 };
        toggles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var t in new[] { _compare, _noisy })
        {
            t.Style = StyleOf("SegmentToggleStyle");
            t.HorizontalContentAlignment = HorizontalAlignment.Center;
        }
        _compare.Click += (_, _) =>
        {
            vm.ToggleCompare();
            Refresh();
        };
        _noisy.Click += (_, _) =>
        {
            vm.ShowNoisy = _noisy.IsChecked == true;
            Refresh();
        };
        ToolTipService.SetToolTip(_compare, "Wipe between this render and another one from the strip");
        ToolTipService.SetToolTip(_noisy, "Show the raw samples, before the denoiser");
        Grid.SetColumn(_noisy, 1);
        toggles.Children.Add(_compare);
        toggles.Children.Add(_noisy);
        // The same track as the aspect switch, so the active view lifts visibly onto the sheet colour.
        _result.Children.Add(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Background = Res("SurfaceVariantBrush"), Child = toggles });
        _compareHint.Style = StyleOf("CaptionTextStyle");
        _compareHint.Text = "Drag the divider, or use the arrow keys. Click another render in the strip to compare against it.";
        _result.Children.Add(_compareHint);
        _root.Children.Add(_result);

        // Honest labelling of what is simulated.
        var note = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Background = Res("SurfaceVariantBrush"),
            Child = new TextBlock
            {
                Text = "The light transport is real: a CPU path tracer with soft shadows, reflections and bounce light, then a denoiser. "
                    + "Furniture is simplified geometry, materials are procedural and the sky is analytic, so treat renders as design studies.",
                Style = StyleOf("CaptionTextStyle"),
                TextWrapping = TextWrapping.Wrap,
            },
        };
        _root.Children.Add(note);
    }

    private StackPanel Section(string title)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Style = StyleOf("SectionHeaderStyle") });
        _root.Children.Add(panel);
        return panel;
    }

    private static Grid Row(string label, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 34 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = label, Style = StyleOf("CaptionTextStyle"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        return grid;
    }

    public void Refresh()
    {
        if (_vm is not { } vm)
        {
            return;
        }
        foreach (var (button, aspect) in _aspects)
        {
            button.IsChecked = vm.Aspect == aspect;
        }
        _verticals.IsOn = vm.StraightVerticals;
        foreach (var (button, q, caption, estimate) in _qualities)
        {
            var s = RenderSettings.For(q, vm.AspectRatio);
            caption.Text = $"{s.SizeLabel} · {s.Passes} passes";
            estimate.Text = vm.EstimateFor(q);
            if (q == vm.Quality)
            {
                button.BorderBrush = Res("PrimaryBrush");
                button.BorderThickness = new Thickness(2);
            }
            else
            {
                button.ClearValue(Control.BorderBrushProperty);
                button.ClearValue(Control.BorderThicknessProperty);
            }
        }

        var busy = vm.IsBusy;
        _render.IsEnabled = !busy;
        _renderLabel.Text = busy ? "Rendering…" : vm.Shots.Count > 0 ? "Render again" : "Render";
        foreach (var (button, _, _, _) in _qualities)
        {
            button.IsEnabled = !busy;
        }
        foreach (var (button, _) in _aspects)
        {
            button.IsEnabled = !busy;
        }
        _verticals.IsEnabled = !busy;

        _progress.Visibility = vm.State == RenderState.Idle ? Visibility.Collapsed : Visibility.Visible;
        _bar.Fraction = vm.State switch
        {
            RenderState.Done => 1,
            RenderState.Failed => 0,
            _ => vm.Fraction,
        };
        _bar.Failed = vm.State == RenderState.Failed;
        _bar.Label = vm.State switch
        {
            RenderState.Preparing => "preparing",
            RenderState.Denoising => "denoising",
            RenderState.Failed => "failed",
            _ => $"{Math.Round(_bar.Fraction * 100):0}%",
        };
        _status.Text = vm.StatusText;
        _status.Foreground = vm.State == RenderState.Failed ? Res("ErrorBrush") : Res("OnSurfaceBrush");
        _detail.Text = vm.DetailText;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _cancel.IsEnabled = vm.State != RenderState.Preparing;
        _retry.Visibility = vm.State == RenderState.Failed ? Visibility.Visible : Visibility.Collapsed;

        var hasResult = vm.Shown is not null && !busy;
        _result.Visibility = hasResult ? Visibility.Visible : Visibility.Collapsed;
        _compare.IsEnabled = vm.Shots.Count > 1;
        _compare.IsChecked = vm.CompareWith is not null;
        _noisy.IsChecked = vm.ShowNoisy;
        _noisy.IsEnabled = vm.CompareWith is null;
        _compareHint.Visibility = vm.CompareWith is not null ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>
/// Progress drawn as a dimension line: end ticks, a tick every tenth, a filled run and its value
/// set above the line the way a drawing labels a measurement.
/// </summary>
// xaml-lint: allow builtin - the drafting signature: a dimension line with tenth ticks and its value set above; ProgressBar has neither part.
public sealed partial class DimensionProgress : UserControl
{
    private readonly Microsoft.UI.Xaml.Controls.Canvas _canvas = new() { Height = 30 };
    private readonly Rectangle _line = new() { Height = 1 };
    private readonly Rectangle _fill = new() { Height = 3, RadiusX = 1.5, RadiusY = 1.5 };
    private readonly List<Rectangle> _ticks = [];
    private readonly TextBlock _label = new() { FontSize = 11 };
    private double _fraction;
    private bool _failed;

    public DimensionProgress()
    {
        Content = _canvas;
        _canvas.Children.Add(_line);
        for (var i = 0; i <= 10; i++)
        {
            var tick = new Rectangle { Width = 1, Height = i is 0 or 10 ? 11 : 5 };
            _ticks.Add(tick);
            _canvas.Children.Add(tick);
        }
        _canvas.Children.Add(_fill);
        _label.Style = (Style)Application.Current.Resources["MonoTextStyle"];
        _label.FontSize = 11;
        _canvas.Children.Add(_label);
        SizeChanged += (_, _) => Layout();
        ActualThemeChanged += (_, _) => UpdateFill();
        UpdateFill();
    }

    public double Fraction
    {
        get => _fraction;
        set
        {
            _fraction = Math.Clamp(value, 0, 1);
            Layout();
        }
    }

    public bool Failed
    {
        get => _failed;
        set
        {
            _failed = value;
            UpdateFill();
        }
    }

    public string Label
    {
        get => _label.Text;
        set
        {
            _label.Text = value;
            AutomationProperties.SetItemStatus(this, value);
            Layout();
        }
    }

    private void UpdateFill()
    {
        var outline = (Brush)Application.Current.Resources["OutlineBrush"];
        _line.Fill = outline;
        foreach (var tick in _ticks)
        {
            tick.Fill = outline;
        }
        _fill.Fill = (Brush)Application.Current.Resources[_failed ? "ErrorBrush" : "PrimaryBrush"];
    }

    private void Layout()
    {
        var w = ActualWidth;
        if (w <= 0)
        {
            return;
        }
        const double y = 22;
        _canvas.Width = w;
        _line.Width = w;
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(_line, y);
        for (var i = 0; i < _ticks.Count; i++)
        {
            var tick = _ticks[i];
            Microsoft.UI.Xaml.Controls.Canvas.SetLeft(tick, Math.Min(w - 1, i * w / 10));
            Microsoft.UI.Xaml.Controls.Canvas.SetTop(tick, y - tick.Height / 2 + 0.5);
        }
        _fill.Width = Math.Max(0, _fraction * w);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(_fill, y - 1);
        _label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var lw = _label.DesiredSize.Width;
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(_label, Math.Clamp(_fraction * w - lw / 2, 0, Math.Max(0, w - lw)));
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(_label, 0);
    }
}
