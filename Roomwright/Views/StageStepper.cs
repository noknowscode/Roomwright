using Microsoft.UI.Xaml.Shapes;
using Roomwright.Canvas;
using Roomwright.Presentation;

namespace Roomwright.Views;

/// <summary>
/// The stage stepper drawn as a dimension string: one ruled line, 45° ticks at each stage boundary,
/// and an ink segment that slides to the active stage. Stages before the active one read as done.
/// </summary>
public sealed partial class StageStepper : UserControl
{
    private static readonly (Stage Stage, string Name)[] Stages =
    [
        (Stage.Construct, "Construct"),
        (Stage.Study, "Study"),
        (Stage.Furnish, "Furnish"),
        (Stage.Refine, "Refine"),
        (Stage.Render, "Render"),
    ];

    private readonly Grid _grid = new() { ColumnSpacing = 0 };
    private readonly Rectangle _ink = new() { Height = 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Microsoft.UI.Xaml.Controls.Canvas _inkLayer = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom, Height = 12 };
    private readonly List<(Button Button, TextBlock Number, TextBlock Label)> _segments = [];
    private EditorViewModel? _vm;
    private DispatcherTimer? _slide;
    private double _inkLeft;
    private double _inkWidth;

    public StageStepper()
    {
        var root = new Grid();
        root.Children.Add(_grid);
        root.Children.Add(_inkLayer);
        _inkLayer.Children.Add(_ink);
        Content = root;

        for (var i = 0; i < Stages.Length; i++)
        {
            var (stage, name) = Stages[i];
            // Segments share the width by label length, so "Construct" keeps room in a narrow window.
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Weight(name), GridUnitType.Star) });
            var number = new TextBlock
            {
                Text = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                FontFamily = (FontFamily)Application.Current.Resources["MonoFontFamily"],
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = new TextBlock { Text = name, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
            var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            text.Children.Add(number);
            text.Children.Add(label);

            var line = new Grid { Height = 12, VerticalAlignment = VerticalAlignment.Bottom };
            line.Children.Add(new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Center, Fill = Brush("OutlineBrush") });
            line.Children.Add(Tick(HorizontalAlignment.Left));
            if (i == Stages.Length - 1)
            {
                line.Children.Add(Tick(HorizontalAlignment.Right));
            }

            var content = new Grid { RowSpacing = 4 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            content.Children.Add(text);
            Grid.SetRow(line, 1);
            content.Children.Add(line);

            var button = new Button
            {
                Style = (Style)Application.Current.Resources["PlainButtonStyle"],
                Content = content,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(0),
            };
            ToolTipService.SetToolTip(button, $"{name} ({i + 1})");
            AutomationProperties.SetName(button, $"Stage {i + 1}: {name}");
            button.Click += (_, _) => { if (_vm is not null) _vm.Stage = stage; };
            Grid.SetColumn(button, i);
            _grid.Children.Add(button);
            _segments.Add((button, number, label));
        }

        Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(_inkLayer, 1);
        SizeChanged += (_, _) => Update(animate: false);
        ActualThemeChanged += (_, _) => Update(animate: false);
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private static double Weight(string name) => name.Length + 4;

    private static double TotalWeight => Stages.Sum(s => Weight(s.Name));

    private static Rectangle Tick(HorizontalAlignment side) => new()
    {
        Width = 1.5,
        Height = 9,
        Fill = Brush("OnSurfaceVariantBrush"),
        HorizontalAlignment = side,
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
        RenderTransform = new RotateTransform { Angle = 45 },
    };

    public void Attach(EditorViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.Stage))
            {
                Update(animate: true);
            }
        };
        Update(animate: false);
    }

    private void Update(bool animate)
    {
        if (_vm is null || _grid.ActualWidth <= 0)
        {
            return;
        }
        var active = (int)_vm.Stage;
        // In a narrow window the stage numbers give way so every name still reads in full; the
        // keyboard shortcuts (1–5) stay in each tooltip.
        var compact = _grid.ActualWidth * Weight(Stages[0].Name) / TotalWeight < 112;
        for (var i = 0; i < _segments.Count; i++)
        {
            var (_, number, label) = _segments[i];
            number.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            var brush = i == active ? Brush("PrimaryBrush") : i < active ? Brush("OnSurfaceBrush") : Brush("OnSurfaceVariantBrush");
            label.Foreground = brush;
            number.Foreground = brush;
            label.FontWeight = i == active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Medium;
        }
        _ink.Fill = Brush("PrimaryBrush");
        _inkLayer.Width = _grid.ActualWidth;

        // The ink runs from the start of the string to the end of the active stage: progress, measured.
        var targetLeft = 0.0;
        var targetWidth = _grid.ActualWidth * Stages.Take(active + 1).Sum(s => Weight(s.Name)) / TotalWeight;
        _slide?.Stop();
        if (!animate || _vm.ReduceMotion)
        {
            SetInk(targetLeft, targetWidth);
            return;
        }
        var fromLeft = _inkLeft;
        var fromWidth = _inkWidth;
        _slide = Motion.Animate(280, Motion.EaseInOut, t => SetInk(fromLeft + (targetLeft - fromLeft) * t, fromWidth + (targetWidth - fromWidth) * t));
    }

    private void SetInk(double left, double width)
    {
        _inkLeft = left;
        _inkWidth = width;
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(_ink, left);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(_ink, 5);
        _ink.Width = Math.Max(0, width);
    }
}
