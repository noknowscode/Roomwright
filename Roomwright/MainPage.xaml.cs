using System.ComponentModel;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;
using Roomwright.Canvas;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;
using Roomwright.Presentation;
using Roomwright.Services;
using Roomwright.Views;
using Uno.Toolkit.UI;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Roomwright;

/// <summary>
/// The drafting table: top bar, tool rail, library, workspace (plan and 3D), properties and status bar.
/// Wiring lives here; behaviour lives in <see cref="EditorViewModel"/> and the canvas views.
/// </summary>
public sealed partial class MainPage : Page
{
    private readonly ProjectStore _store = new();
    private readonly EditorViewModel _vm;
    private readonly RenderViewModel _render;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly List<(ToggleButton Button, Tool Tool)> _railTools = [];
    private Stage? _railStage;
    private ViewMode? _shownMode;
    // The bindings show and hide; these remember what was on screen, so an entrance plays only when something appears.
    private bool _emptyShown;
    private bool _toastShown;
    private bool _resultShown;

    /// <summary>The editor state the page binds to (x:Bind).</summary>
    public EditorViewModel ViewModel => _vm;

    /// <summary>The render state the page binds to (x:Bind).</summary>
    public RenderViewModel RenderModel => _render;

    public MainPage()
    {
        InitializeComponent();

        var project = _store.Load() ?? SampleProject.Create();
        _vm = new EditorViewModel(project, _store);

        Stepper.Attach(_vm);
        Library.Attach(_vm);
        Plan.Attach(_vm);
        Model.Attach(_vm);
        Inspector.Attach(_vm);
        BriefPanel.Source = Presentation.Inspector.ForBrief;
        BriefPanel.Attach(_vm);
        ChecksPanel.Attach(_vm);
        _vm.LocateRequested += issue =>
        {
            if (_vm.ViewMode == ViewMode.Model)
            {
                _vm.ViewMode = ViewMode.Split;
            }
            Plan.Locate(issue);
        };
        ChecksStatusButton.Click += (_, _) => _vm.Stage = Stage.Study;

        _render = new RenderViewModel(_vm);
        RenderPanel.Attach(_render, _vm);
        RenderResult.Attach(_render);
        RenderPanel.RenderRequested += () => _ = StartRenderAsync();
        RenderPanel.ExportRequested += () => _ = ExportRenderAsync();
        _render.PropertyChanged += OnRenderChanged;
        _render.Shots.CollectionChanged += (_, _) =>
        {
            BuildResultsStrip();
            UpdateRenderWorkspace();
            RenderPanel.Refresh();
        };
        BackToCameraButton.Click += (_, _) => _render.ShowingResult = false;
        LastRenderButton.Click += (_, _) =>
        {
            if (_render.Shots.FirstOrDefault() is { } latest)
            {
                _render.Pick(latest);
            }
        };

        _vm.PropertyChanged += OnViewModelChanged;
        _vm.DocumentChanged += OnDocumentChanged;

        UndoButton.Click += (_, _) => _vm.UndoCommand.Execute(null);
        RedoButton.Click += (_, _) => _vm.RedoCommand.Execute(null);
        SaveStatusButton.Click += (_, _) => { if (_vm.SaveState == SaveState.Failed) _vm.RetrySaveCommand.Execute(null); };
        PlanModeButton.Click += (_, _) => _vm.ViewMode = ViewMode.Plan;
        SplitModeButton.Click += (_, _) => _vm.ViewMode = ViewMode.Split;
        ModelModeButton.Click += (_, _) => _vm.ViewMode = ViewMode.Model;
        SettingsButton.Click += (_, _) => ShowSettings();
        OverviewButton.Click += (_, _) => Model.FrameAll(animate: true);
        EyeLevelButton.Click += (_, _) => StandInRoom();
        SectionButton.Click += (_, _) =>
        {
            if (Model.SectionView)
            {
                Model.LeaveSection();
            }
            else
            {
                _vm.RequestSection();
            }
        };
        Model.SectionViewChanged += UpdateSectionButton;
        WalkButton.Click += (_, _) => Model.ToggleWalk();
        Model.WalkingChanged += () =>
        {
            WalkButtonText.Text = Model.Walking ? "Stop walking" : "Walk";
            ToolTipService.SetToolTip(WalkButton, Model.Walking ? "Back to the orbit camera (G or Esc)" : "Walk through at eye height (G)");
        };
        _vm.SectionRequested += () =>
        {
            // The plan stays beside the section, so the line and what it cuts read together.
            if (_vm.ViewMode == ViewMode.Plan)
            {
                _vm.ViewMode = ViewMode.Split;
            }
            Model.ShowSectionWhenReady();
        };
        EmptyRoomButton.Click += (_, _) => _vm.Tool = Tool.Room;
        NewSchemeButton.Click += (_, _) => _vm.DuplicateSchemeCommand.Execute(null);
        StyleButton.Click += (_, _) => ShowStyleMenu();
        UnitsButton.Click += (_, _) => ShowUnitsMenu();
        // The scheme bar and the camera bar share the top edge: refit whenever either side changes size.
        Workspace.SizeChanged += (_, _) => FitSchemeBar();
        ModelHost.SizeChanged += (_, _) => FitSchemeBar();
        CameraBar.SizeChanged += (_, _) => FitSchemeBar();
        SchemeScroller.SizeChanged += (_, _) => RevealActiveTab();
        EmptySampleButton.Click += (_, _) =>
        {
            _vm.Commit(SampleProject.Create(), "Load sample");
            Plan.FrameAll(animate: true);
        };

        ToastAction.Click += (_, _) => { _toastTimer.Stop(); _vm.RunToastActionCommand.Execute(null); };
        ToastClose.Click += (_, _) => _vm.Toast = null;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _vm.Toast = null; };

        Plan.SelectionBoundsChanged += PlaceContextBar;
        Library.SaveViewRequested += SaveView;
        Library.ViewpointPicked += GoToViewpoint;

        BuildSnapToggles();
        BuildLayerToggles();
        Root.AddHandler(KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);
        // Walking reads held keys, so it needs to hear them let go.
        Root.AddHandler(KeyUpEvent, new KeyEventHandler((_, e) => Model.HandleKeyUp(e.Key)), handledEventsToo: true);
        Root.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => DispatcherQueue.TryEnqueue(KeepKeyboardHome)), handledEventsToo: true);

        Loaded += async (_, _) =>
        {
            RefreshAll();
            Plan.Focus(FocusState.Programmatic);
            if (_store.LoadProblem is { } problem)
            {
                _vm.ShowToast(problem, null, null);
            }
            await CanvasTheme.LoadFontsAsync();
        };
    }

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    private void RefreshAll()
    {
        UpdateSchemeBar();
        UpdateTopBar();
        BuildRail();
        ApplyViewMode();
        UpdateStatus();
        UpdateEmptyState();
        UpdateRenderWorkspace();
        UpdateChecksStatus();
    }

    // xaml-lint: allow codebehind - bridges view-model changes to the Skia canvases and the bars built in code (rail, scheme tabs, chips); panel visibility is bound in XAML.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorViewModel.Stage):
                UpdateSchemeBar();
                BuildRail();
                UpdateStatus();
                UpdateRenderWorkspace();
                UpdateChecksStatus();
                break;
            case nameof(EditorViewModel.Layers):
                SyncLayerToggles();
                break;
            case nameof(EditorViewModel.Tool):
                SyncRail();
                PlaceContextBar(null);
                break;
            case nameof(EditorViewModel.ViewMode):
                ApplyViewMode();
                break;
            case nameof(EditorViewModel.ShowsEmptyState):
                UpdateEmptyState();
                break;
            case nameof(EditorViewModel.Selection):
                if (_vm.Selection is null)
                {
                    PlaceContextBar(null);
                }
                break;
            case nameof(EditorViewModel.SaveState):
            case nameof(EditorViewModel.CanUndo):
            case nameof(EditorViewModel.CanRedo):
            case nameof(EditorViewModel.ProjectName):
                UpdateTopBar();
                break;
            case nameof(EditorViewModel.Hint):
            case nameof(EditorViewModel.CursorText):
            case nameof(EditorViewModel.SchemeName):
                UpdateStatus();
                break;
            case nameof(EditorViewModel.Toast):
                ShowToast(_vm.Toast);
                break;
            case nameof(EditorViewModel.ReduceMotion):
                Entrance.ReduceMotion = _vm.ReduceMotion;
                break;
        }
    }

    private void OnDocumentChanged()
    {
        UpdateSectionButton();
        UpdateSchemeBar();
        UpdateStatus();
        UpdateChecksStatus();
    }

    // ── Top bar ────────────────────────────────────────────────────────────

    private void UpdateTopBar()
    {
        ProjectNameText.Text = _vm.ProjectName;
        SaveText.Text = _vm.SaveText;
        (SaveIcon.Glyph, SaveIcon.Foreground) = _vm.SaveState switch
        {
            SaveState.Saving => ("", Res("OnSurfaceVariantBrush")),
            SaveState.Unsaved => ("", Res("OnSurfaceVariantBrush")),
            SaveState.Failed => ("", Res("ErrorBrush")),
            _ => ("", Res("OnSurfaceVariantBrush")),
        };
        SaveText.Foreground = _vm.SaveState == SaveState.Failed ? Res("ErrorBrush") : Res("OnSurfaceVariantBrush");
        ToolTipService.SetToolTip(SaveStatusButton, _vm.SaveState == SaveState.Failed ? "Saving failed: click to retry" : "Saved automatically on this device");
        UndoButton.IsEnabled = _vm.CanUndo;
        RedoButton.IsEnabled = _vm.CanRedo;
        ToolTipService.SetToolTip(UndoButton, _vm.UndoTip);
        ToolTipService.SetToolTip(RedoButton, _vm.RedoTip);
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private void ShowSettings()
    {
        var panel = new StackPanel { Spacing = 14, Width = 340, Padding = new Thickness(4) };
        panel.Children.Add(new TextBlock { Text = "Settings", Style = StyleOf("PanelTitleStyle") });
        var motion = new ToggleSwitch { IsOn = _vm.ReduceMotion, OnContent = null, OffContent = null, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(motion, "Reduce motion");
        motion.Toggled += (_, _) => _vm.ReduceMotion = motion.IsOn;
        var motionRow = new Grid();
        motionRow.Children.Add(new TextBlock { Text = "Reduce motion", VerticalAlignment = VerticalAlignment.Center });
        motionRow.Children.Add(motion);
        panel.Children.Add(motionRow);
        panel.Children.Add(new TextBlock { Text = "Camera moves and panel entrances cut instead of gliding.", Style = StyleOf("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -8, 0, 0) });

        panel.Children.Add(new TextBlock { Text = "ABOUT THIS PROTOTYPE", Style = StyleOf("SectionHeaderStyle"), Margin = new Thickness(0, 6, 0, 0) });
        string[] notes =
        [
            "Simulated: furniture models are parametric stand-ins built from boxes, cylinders and spheres, sized to real pieces. There is no product geometry.",
            "Simulated: materials are procedural textures (planks, tiles, weaves, marble) generated in code. There are no photographed textures.",
            "Simulated: daylight comes from an analytic sun and sky model in place of a captured HDR environment.",
            "Simulated: the 3D view's ambient occlusion is drawn from analytic contact shadows and wall-base shading. Nothing in it is traced.",
            "Simulated: the sunlight on Refine's floors projects each window along the true sun direction. Furniture doesn't block it; the Render stage traces the real light.",
            "Real: the Render stage runs a CPU path tracer. Soft shadows, reflections, bounce light and glass come from light transport, followed by a denoiser and tone mapping.",
            "Your project saves automatically to this device only.",
        ];
        foreach (var note in notes)
        {
            panel.Children.Add(new TextBlock { Text = note, Style = StyleOf("CaptionTextStyle"), FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap });
        }
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        flyout.ShowAt(SettingsButton);
    }

    // ── Schemes ────────────────────────────────────────────────────────────

    private string? _schemeKey;

    /// <summary>Keeps the scheme bar left of the camera bar. When the gap is too narrow for a usable tab strip,
    /// the bar drops below the camera bar and takes the full width.</summary>
    private void FitSchemeBar()
    {
        const double margin = 12, gap = 8, minimum = 300;
        var full = Math.Max(0, Workspace.ActualWidth - 2 * margin);
        var room = full;
        // xaml-lint: allow responsive - not a breakpoint: fits the scheme bar into the space left of the camera bar, measured from the live layout.
        if (ModelHost.ActualWidth > 0 && CameraBar.ActualWidth > 0)
        {
            var cameraLeft = CameraBar.TransformToVisual(Workspace).TransformPoint(new Point(0, 0)).X;
            room = Math.Min(full, cameraLeft - margin - gap);
        }
        var below = room < minimum;
        SchemeBar.Margin = below ? new Thickness(margin, margin + CameraBar.ActualHeight + gap, margin, margin) : new Thickness(margin);
        SchemeBar.MaxWidth = below ? full : room;

        // The lettered tabs already say what they are: give the caption's width to the tabs before one is cut.
        // xaml-lint: allow codebehind - layout fit measured from the live tab strip, so the caption is in the measure.
        SchemeLabel.Visibility = Visibility.Visible;
        var content = (UIElement)SchemeBar.Content;
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var chrome = SchemeBar.Padding.Left + SchemeBar.Padding.Right + SchemeBar.BorderThickness.Left + SchemeBar.BorderThickness.Right;
        var fits = content.DesiredSize.Width + chrome <= SchemeBar.MaxWidth;
        // xaml-lint: allow codebehind - same layout fit: not view state.
        SchemeLabel.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSchemeBar()
    {
        if (!_vm.ShowsSchemeBar)
        {
            return;
        }
        var doc = _vm.Document;
        var key = string.Join("|", doc.Schemes.Select(x => x.Id + ":" + x.Name + ":" + x.Style)) + "#" + doc.ActiveSchemeId;
        if (key == _schemeKey)
        {
            return;
        }
        _schemeKey = key;
        var style = InteriorStyles.Find(doc.ActiveScheme.Style);
        // The active tab already reads the style's name: the button keeps to its dot and "Style".
        StyleDot.Fill = style is null ? null : StyleDotFill(style);
        ToolTipService.SetToolTip(StyleButton, style is null ? "Interior style for this scheme" : $"Interior style: {style.Name} · {style.Description}");
        AutomationProperties.SetName(StyleButton, style is null ? "Interior style: none" : $"Interior style: {style.Name}");
        SchemeToggles.Children.Clear();
        for (var i = 0; i < doc.Schemes.Length; i++)
        {
            var scheme = doc.Schemes[i];
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(new TextBlock { Text = ((char)('A' + i)).ToString(), Style = StyleOf("MonoTextStyle"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
            content.Children.Add(new TextBlock { Text = scheme.Name, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis });
            var t = new ToggleButton { Style = StyleOf("SegmentToggleStyle"), Content = content, Height = 28, IsChecked = scheme.Id == doc.ActiveSchemeId };
            AutomationProperties.SetName(t, $"Scheme {(char)('A' + i)}: {scheme.Name}");
            ToolTipService.SetToolTip(t, $"Switch to {scheme.Name} · the layout stays the same");
            var id = scheme.Id;
            t.Click += (_, _) =>
            {
                t.IsChecked = true;
                if (_vm.Committed.ActiveSchemeId != id)
                {
                    _vm.ActivateScheme(id);
                    _vm.ShowToast($"Showing {_vm.SchemeName}", "Undo", () => _vm.UndoCommand.Execute(null));
                }
            };
            SchemeToggles.Children.Add(t);
            if (scheme.Id == doc.ActiveSchemeId)
            {
                _activeTab = t;
                t.SizeChanged += (_, _) => RevealActiveTab();
            }
        }
        FitSchemeBar();
    }

    private ToggleButton? _activeTab;

    /// <summary>Scrolls the tab strip just enough to show the active scheme's tab whole.</summary>
    private void RevealActiveTab()
    {
        if (_activeTab is not { ActualWidth: > 0 } tab || SchemeScroller.ViewportWidth <= 0)
        {
            return;
        }
        var x = tab.TransformToVisual(SchemeToggles).TransformPoint(new Point(0, 0)).X;
        var offset = SchemeScroller.HorizontalOffset;
        var view = SchemeScroller.ViewportWidth;
        // xaml-lint: allow responsive - not a breakpoint: scrolls the chosen scheme tab into view.
        var target = x < offset ? x : x + tab.ActualWidth > offset + view ? x + tab.ActualWidth - view : offset;
        if (Math.Abs(target - offset) > 0.5)
        {
            SchemeScroller.ChangeView(target, null, null, true);
        }
    }

    /// <summary>The style menu: a row per style with its dot, its name and a check on the current one.</summary>
    private void ShowStyleMenu()
    {
        var current = _vm.Document.ActiveScheme.Style;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, FlyoutPresenterStyle = StyleOf("CompactFlyoutPresenterStyle") };
        var list = new StackPanel { Spacing = 2, Width = 252 };
        var ring = (Brush)Application.Current.Resources["OutlineVariantBrush"];
        Button? focus = null;
        foreach (var style in InteriorStyles.All)
        {
            var selected = style.Id == current;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = StyleDotFill(style), Stroke = ring, StrokeThickness = 1, VerticalAlignment = VerticalAlignment.Center });
            var name = new TextBlock { Text = style.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            if (selected)
            {
                var check = new FontIcon { Glyph = "\uE73E", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }
            var button = new Button { Style = StyleOf("MenuRowButtonStyle"), Content = row };
            if (selected)
            {
                button.Background = (Brush)Application.Current.Resources["SurfaceVariantBrush"];
                focus = button;
            }
            AutomationProperties.SetName(button, selected ? $"{style.Name}, current style" : style.Name);
            ToolTipService.SetToolTip(button, style.Description);
            var id = style.Id;
            button.Click += (_, _) =>
            {
                flyout.Hide();
                _vm.ApplyStyle(id);
            };
            list.Children.Add(button);
        }
        list.Children.Add(new Rectangle { Height = 1, Fill = ring, Margin = new Thickness(6, 4, 6, 2) });
        list.Children.Add(new TextBlock
        {
            Text = "Sets this scheme's floors, walls and furniture finishes. Finishes you pick afterwards stay on top.",
            Style = StyleOf("CaptionTextStyle"), FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 2, 10, 6),
        });
        flyout.Content = list;
        flyout.Opened += (_, _) => (focus ?? (Button)list.Children[0]).Focus(FocusState.Programmatic);
        flyout.ShowAt(StyleButton);
    }

    private static readonly (UnitSystem Units, string Name)[] UnitChoices =
    [
        (UnitSystem.Metres, "Metres"),
        (UnitSystem.Centimetres, "Centimetres"),
        (UnitSystem.Millimetres, "Millimetres"),
        (UnitSystem.FeetInches, "Feet and inches"),
        (UnitSystem.Inches, "Inches"),
    ];

    /// <summary>The project's units: each row shows what a 3.4 m wall reads as in them.</summary>
    private void ShowUnitsMenu()
    {
        var current = _vm.Document.Units;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.TopEdgeAlignedLeft, FlyoutPresenterStyle = StyleOf("CompactFlyoutPresenterStyle") };
        var list = new StackPanel { Spacing = 2, Width = 252 };
        var ring = (Brush)Application.Current.Resources["OutlineVariantBrush"];
        Button? focus = null;
        foreach (var (units, label) in UnitChoices)
        {
            var selected = units == current;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            row.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var sample = new TextBlock
            {
                Text = Units.Length(3.4, units), Style = StyleOf("MonoTextStyle"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["OnSurfaceVariantBrush"],
            };
            Grid.SetColumn(sample, 1);
            row.Children.Add(sample);
            if (selected)
            {
                var check = new FontIcon { Glyph = "\uE73E", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }
            var button = new Button { Style = StyleOf("MenuRowButtonStyle"), Content = row };
            if (selected)
            {
                button.Background = (Brush)Application.Current.Resources["SurfaceVariantBrush"];
                focus = button;
            }
            AutomationProperties.SetName(button, selected ? $"{label}, current units" : label);
            button.Click += (_, _) =>
            {
                flyout.Hide();
                _vm.SetUnits(units);
            };
            list.Children.Add(button);
        }
        list.Children.Add(new Rectangle { Height = 1, Fill = ring, Margin = new Thickness(6, 4, 6, 2) });
        list.Children.Add(new TextBlock
        {
            Text = "Saved with this project. Lengths you type can use any unit: 3.4 m, 340 cm or 11'-2\".",
            Style = StyleOf("CaptionTextStyle"), FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 2, 10, 6),
        });
        flyout.Content = list;
        flyout.Opened += (_, _) => (focus ?? (Button)list.Children[0]).Focus(FocusState.Programmatic);
        flyout.ShowAt(UnitsButton);
    }

    /// <summary>A style's dot: its two materials split on the diagonal, as the sample board shows them.</summary>
    private static Brush StyleDotFill(InteriorStyle style)
    {
        static Windows.UI.Color C(string materialId)
        {
            var c = CanvasTheme.MaterialColor(materialId);
            return Windows.UI.Color.FromArgb(255, c.Red, c.Green, c.Blue);
        }
        var (a, b) = (C(style.Dot.First), C(style.Dot.Second));
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        brush.GradientStops.Add(new GradientStop { Color = a, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = a, Offset = 0.5 });
        brush.GradientStops.Add(new GradientStop { Color = b, Offset = 0.5 });
        brush.GradientStops.Add(new GradientStop { Color = b, Offset = 1 });
        return brush;
    }

    // ── Rail ───────────────────────────────────────────────────────────────

    private void BuildRail()
    {
        if (_railStage == _vm.Stage)
        {
            return;
        }
        _railStage = _vm.Stage;
        Rail.Children.Clear();
        _railTools.Clear();
        AddRailTool("", "Select", "V", Tool.Select);
        switch (_vm.Stage)
        {
            case Stage.Construct:
                AddRailTool("", "Wall", "W", Tool.Wall);
                AddRailTool("", "Room", "R", Tool.Room);
                AddRailDivider();
                AddRailTool("", "Door", "D", Tool.Door);
                AddRailTool("", "Window", "N", Tool.Window);
                AddRailTool("", "Passage", "P", Tool.Passage);
                AddRailDivider();
                AddRailTool("\uE73B", "Column", "K", Tool.Column);
                AddRailTool("\uE7DE", "Stair", "T", Tool.Stair);
                AddRailTool("\uE8C6", "Section", "X", Tool.Section);
                break;
            case Stage.Furnish:
                AddRailTool("", "Place", "", Tool.Place, enabled: false);
                break;
            case Stage.Refine:
                AddRailTool("", "Paint", "B", Tool.Paint);
                break;
        }
        SyncRail();

        if (RailFooter.Children.Count == 0)
        {
            var fit = RailButton("", "Fit", "Fit the drawing to the view (F)");
            fit.Click += (_, _) => { fit.IsChecked = false; FrameAll(); };
            RailFooter.Children.Add(fit);
        }
    }

    private void AddRailDivider() =>
        Rail.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Height = 1, Width = 28, Fill = Res("OutlineVariantBrush"), Margin = new Thickness(0, 4, 0, 4) });

    private static ToggleButton RailButton(string glyph, string label, string tip)
    {
        var content = new StackPanel { Spacing = 3 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18 });
        content.Children.Add(new TextBlock { Text = label, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center });
        var button = new ToggleButton { Style = StyleOf("RailToggleStyle"), Content = content };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, tip);
        return button;
    }

    private void AddRailTool(string glyph, string label, string key, Tool tool, bool enabled = true)
    {
        var tip = tool == Tool.Place ? "Place: pick a piece in the library, or drag it onto the plan" : $"{label} ({key})";
        var button = RailButton(glyph, label, tip);
        button.IsEnabled = enabled || _vm.Tool == tool;
        button.Click += (_, _) => _vm.Tool = tool;
        Rail.Children.Add(button);
        _railTools.Add((button, tool));
    }

    private void SyncRail()
    {
        foreach (var (button, tool) in _railTools)
        {
            button.IsChecked = _vm.Tool == tool;
            if (tool == Tool.Place)
            {
                button.IsEnabled = _vm.Tool == Tool.Place;
            }
        }
    }

    private void FrameAll()
    {
        if (_vm.ViewMode != ViewMode.Model)
        {
            Plan.FrameAll(animate: true);
        }
        if (_vm.ViewMode != ViewMode.Plan)
        {
            Model.FrameAll(animate: true);
        }
    }

    // ── View mode ──────────────────────────────────────────────────────────

    private void ApplyViewMode()
    {
        var mode = _vm.ViewMode;
        PlanModeButton.IsChecked = mode == ViewMode.Plan;
        SplitModeButton.IsChecked = mode == ViewMode.Split;
        ModelModeButton.IsChecked = mode == ViewMode.Model;
        if (_shownMode == mode)
        {
            return;
        }
        var previous = _shownMode;
        _shownMode = mode;

        // The hosts' visibility is bound (ShowsPlan, ShowsModel); the columns and the split line follow here.
        var showPlan = _vm.ShowsPlan;
        var showModel = _vm.ShowsModel;
        var focused = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
        PlanColumn.Width = showPlan ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ModelColumn.Width = showModel ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ModelHost.BorderThickness = new Thickness(mode == ViewMode.Split ? 1 : 0, 0, 0, 0);
        // A view that collapses takes the keyboard focus with it; hand it to the view that stays, once
        // the binding has shown it (bindings update after this handler).
        if (!showPlan && ReferenceEquals(focused, Plan))
        {
            DispatcherQueue.TryEnqueue(() => Model.Focus(FocusState.Programmatic));
        }
        else if (!showModel && ReferenceEquals(focused, Model))
        {
            DispatcherQueue.TryEnqueue(() => Plan.Focus(FocusState.Programmatic));
        }

        if (previous is null)
        {
            return;
        }
        PlaceContextBar(null);
        // Each switch resizes the views that stay visible; they refit when their new size arrives.
        if (showPlan)
        {
            Plan.RequestFit(animate: previous != ViewMode.Model);
            if (previous == ViewMode.Model)
            {
                Entrance.Play(PlanHost);
            }
        }
        if (showModel)
        {
            // From the plan, the camera starts straight down and swings into perspective.
            Model.RequestFit(flyIn: previous == ViewMode.Plan);
        }
    }

    /// <summary>The camera bar's Section button (shown by <see cref="RenderViewModel.ShowsSectionButton"/>): to the section, and a way back while it is in view.</summary>
    private void UpdateSectionButton()
    {
        SectionButtonText.Text = Model.SectionView ? "Whole model" : "Section";
        ToolTipService.SetToolTip(SectionButton, Model.SectionView ? "Back to the whole model" : "Look square-on at section A–A, cut through the model");
    }

    private void StandInRoom()
    {
        var plan = _vm.Plan;
        var room = _vm.Selection is { Kind: EntityKind.Room } s ? plan.FindRoom(s.Id) : null;
        if (room is null && _vm.SelectedItem is { } item)
        {
            room = plan.RoomAt(item.Position);
        }
        room ??= plan.Rooms.OrderByDescending(r => r.Area).FirstOrDefault();
        if (room is not null)
        {
            Model.FrameRoom(room.Info.Id, eyeLevel: true);
        }
    }

    // ── Viewpoints ─────────────────────────────────────────────────────────

    private void SaveView()
    {
        var doc = _vm.Committed;
        var name = $"View {doc.Viewpoints.Length + 1}";
        var vp = new Viewpoint(Ids.New("v"), name, Model.Pose, Model.StraightVerticals);
        _vm.Commit(doc with { Viewpoints = doc.Viewpoints.Add(vp) }, "Save view");
        _vm.ShowToast($"Saved {name}", "Undo", () => _vm.UndoCommand.Execute(null));
    }

    private void GoToViewpoint(Viewpoint vp)
    {
        if (_vm.ViewMode == ViewMode.Plan)
        {
            _vm.ViewMode = ViewMode.Model;
        }
        Model.StraightVerticals = vp.StraightVerticals;
        _render.StraightVerticals = vp.StraightVerticals;
        _render.ShowingResult = false;
        Model.GoTo(vp.Pose);
    }

    // ── Study ──────────────────────────────────────────────────────────────

    private readonly List<(Chip Button, StudyLayers Layer)> _layerToggles = [];

    private void BuildLayerToggles()
    {
        void Add(string label, StudyLayers layer, string tip)
        {
            var t = FilterChips.Create(label, _vm.Layers.HasFlag(layer), fontSize: 12, checkSize: 14);
            AutomationProperties.SetName(t, $"Show {label.ToLowerInvariant()}");
            ToolTipService.SetToolTip(t, tip);
            t.Click += (_, _) => _vm.Layers = t.IsChecked == true ? _vm.Layers | layer : _vm.Layers & ~layer;
            LayerToggles.Children.Add(t);
            _layerToggles.Add((t, layer));
        }
        Add("Routes", StudyLayers.Routes, "Routes from the front door to every room, and the gaps that stop them");
        Add("Clearances", StudyLayers.Clearances, "The floor each piece needs to be used, door swings and overlaps");
        Add("Access", StudyLayers.Access, "Wheelchair routes (900 mm) and Ø1500 turning circles");
        Add("Areas", StudyLayers.Areas, "Usable floor in each room, and dead space hatched");
        SyncLayerToggles();
    }

    private void SyncLayerToggles()
    {
        foreach (var (button, layer) in _layerToggles)
        {
            button.IsChecked = _vm.Layers.HasFlag(layer);
        }
    }

    /// <summary>Outside Study, the status bar keeps count of what fails, and opens Study on a click.</summary>
    private void UpdateChecksStatus()
    {
        if (!_vm.ShowsChecksStatus)
        {
            return;
        }
        var issues = _vm.Issues;
        var fix = issues.Count(i => i.Severity == Severity.Fix);
        var review = issues.Count(i => i.Severity == Severity.Review);
        var parts = new List<string>();
        if (fix > 0) parts.Add($"{fix} to fix");
        if (review > 0) parts.Add($"{review} to review");
        ChecksStatusText.Text = string.Join(" · ", parts);
        ChecksStatusIcon.Glyph = fix > 0 ? "\uE783" : "\uE7BA";
        ChecksStatusIcon.Foreground = Res(fix > 0 ? "ErrorBrush" : "TertiaryBrush");
        ChecksStatusText.Foreground = Res("OnSurfaceVariantBrush");
        AutomationProperties.SetName(ChecksStatusButton, $"Checks: {ChecksStatusText.Text}. Open Study.");
    }

    // ── Render stage ───────────────────────────────────────────────────────

    // xaml-lint: allow codebehind - bridges render state to the 3D canvas (frame, style, redraw) and the code-built results strip.
    private void OnRenderChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RenderViewModel.ShowsResult):
                UpdateResultShown();
                break;
            case nameof(RenderViewModel.ShowingResult):
            case nameof(RenderViewModel.State):
                UpdateRenderWorkspace();
                break;
            case nameof(RenderViewModel.Shown):
            case nameof(RenderViewModel.CompareWith):
                UpdateResultsSelection();
                break;
            case nameof(RenderViewModel.Aspect):
                UpdateRenderWorkspace();
                break;
            case nameof(RenderViewModel.StraightVerticals):
                Model.StraightVerticals = _render.StraightVerticals;
                Model.Redraw();
                break;
        }
    }

    /// <summary>
    /// Frame guides, model style and insets for the Render stage, or back to editing. Which panels,
    /// results and camera buttons show is bound in XAML (EditorViewModel and RenderViewModel Shows*).
    /// </summary>
    private void UpdateRenderWorkspace()
    {
        var render = _vm.IsRender;
        if (render)
        {
            Model.StraightVerticals = _render.StraightVerticals;
        }
        Model.FrameAspect = render ? _render.AspectRatio : null;
        // Study, Furnish and Refine draw the blueprint model; Study and Furnish as clay, so layout reads before finish.
        Model.SetStyle(_vm.Stage is Stage.Study or Stage.Furnish or Stage.Refine ? ModelStyle.Blueprint : ModelStyle.Shaded, clay: _vm.Stage is Stage.Study or Stage.Furnish,
            sunlight: _vm.Stage is Stage.Refine or Stage.Render);

        var strip = _render.ShowsResultsStrip;
        RenderResult.BottomInset = strip ? 112 : 0;
        UpdateSectionButton();
        ToastHost.Margin = new Thickness(0, 0, 0, strip ? 136 : 24);
        Model.Redraw();
    }

    /// <summary>The result view comes in with the house entrance, and hands the keyboard back when it goes.</summary>
    private void UpdateResultShown()
    {
        var showResult = _render.ShowsResult;
        var wasShown = _resultShown;
        _resultShown = showResult;
        if (showResult && !wasShown && !_vm.ReduceMotion)
        {
            Entrance.Play(RenderResult);
        }
        // A collapsed result view takes the keyboard focus with it, so Esc and Ctrl+Enter would go
        // nowhere. Hand the focus to the 3D view that replaces it, once the binding has collapsed it.
        if (wasShown && !showResult)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (XamlRoot is { } root && FocusManager.GetFocusedElement(root) is null or RenderView)
                {
                    Model.Focus(FocusState.Programmatic);
                }
            });
        }
    }

    private readonly Dictionary<RenderShot, Border> _shotTiles = [];

    private void BuildResultsStrip()
    {
        ResultsItems.Children.Clear();
        _shotTiles.Clear();
        foreach (var shot in _render.Shots)
        {
            var image = new Image
            {
                Source = Thumbnails.FromBgra(shot.Result.Image.Pixels, shot.Result.Image.Width, shot.Result.Image.Height),
                Height = 60,
                Stretch = Stretch.Uniform,
            };
            var label = new TextBlock { Text = $"{shot.Title} · {shot.SchemeName}", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 };
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(image);
            content.Children.Add(label);
            var button = new Button { Style = StyleOf("TileButtonStyle"), Content = content, Padding = new Thickness(4) };
            AutomationProperties.SetName(button, $"{shot.Title}, {shot.Caption}");
            ToolTipService.SetToolTip(button, $"{shot.Caption}\n{shot.Details}");
            button.Click += (_, _) => _render.Pick(shot);

            var remove = new MenuFlyoutItem { Text = "Remove", Icon = new FontIcon { Glyph = "\uE74D" } };
            remove.Click += (_, _) => _render.Remove(shot);
            var menu = new MenuFlyout();
            menu.Items.Add(remove);
            button.ContextFlyout = menu;

            var frame = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Child = button };
            ResultsItems.Children.Add(frame);
            _shotTiles[shot] = frame;
        }
        UpdateResultsSelection();
    }

    private void UpdateResultsSelection()
    {
        foreach (var (shot, frame) in _shotTiles)
        {
            frame.BorderBrush = shot == _render.Shown || shot == _render.CompareWith
                ? (Brush)Application.Current.Resources["PrimaryBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    private async Task StartRenderAsync()
    {
        if (_render.IsBusy)
        {
            return;
        }
        if (_vm.ViewMode == ViewMode.Plan)
        {
            _vm.ViewMode = ViewMode.Model;
        }
        var pose = Model.FramedPose(_render.AspectRatio);
        await _render.RenderAsync(pose, ViewNameFor(Model.Pose));
    }

    /// <summary>The saved viewpoint the camera sits at, or "Custom view".</summary>
    private string ViewNameFor(CameraPose pose)
    {
        foreach (var vp in _vm.Committed.Viewpoints)
        {
            var p = vp.Pose;
            if ((p.Target - pose.Target).Length < 0.02 && Math.Abs(p.Distance - pose.Distance) < 0.02
                && Math.Abs(p.Yaw - pose.Yaw) < 0.002 && Math.Abs(p.Pitch - pose.Pitch) < 0.002)
            {
                return vp.Name;
            }
        }
        return "Custom view";
    }

    private async Task ExportRenderAsync()
    {
        if (_render.Shown is not { } shot)
        {
            return;
        }
        var frame = _render.ShowNoisy ? shot.Result.Noisy : shot.Result.Image;
        try
        {
            var outcome = await ImageExport.SaveAsync(frame, $"{_vm.ProjectName} - {shot.Title}");
            if (outcome.Saved)
            {
                _vm.ShowToast($"Exported {shot.Title} to {outcome.Where}", null, null);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Export failed: {ex}");
            _vm.ShowToast($"Couldn't export {shot.Title}: {ex.Message}", "Retry", () => _ = ExportRenderAsync());
        }
    }

    // ── Contextual toolbar ─────────────────────────────────────────────────

    private void PlaceContextBar(Rect? bounds)
    {
        if (bounds is not { } r || _vm.Selection is not { } s || _vm.Tool != Tool.Select || _vm.ViewMode == ViewMode.Model)
        {
            // xaml-lint: allow codebehind - the bar rides on a selection rectangle only the plan canvas knows, and is measured and placed here.
            ContextBar.Visibility = Visibility.Collapsed;
            ContextBar.Tag = null;
            return;
        }
        var key = $"{s.Kind}:{s.Id}";
        if (!Equals(ContextBar.Tag, key))
        {
            ContextBar.Tag = key;
            BuildContextItems(s);
            // xaml-lint: allow codebehind - shown before it is measured, so it can be placed over the selection.
            ContextBar.Visibility = Visibility.Visible;
            ContextBar.UpdateLayout();
            Entrance.Play(ContextBar);
        }
        ContextBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ContextBar.DesiredSize;
        var hostWidth = PlanHost.ActualWidth;
        var x = Math.Clamp(r.X + r.Width / 2 - size.Width / 2, 8, Math.Max(8, hostWidth - size.Width - 8));
        var y = r.Y - size.Height - 14;
        if (y < 8)
        {
            y = r.Bottom + 14;
        }
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(ContextBar, x);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(ContextBar, y);
    }

    private void BuildContextItems(Selection s)
    {
        ContextBarItems.Children.Clear();
        ContextBarItems.Children.Add(new TextBlock
        {
            Text = _vm.NameOf(s),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 6, 0),
        });
        void Add(string glyph, string tip, Action run, bool destructive = false)
        {
            var b = new Button { Style = StyleOf("QuietIconButtonStyle"), Content = new FontIcon { Glyph = glyph, FontSize = 15 } };
            if (destructive)
            {
                b.Foreground = Res("ErrorBrush");
            }
            AutomationProperties.SetName(b, tip);
            ToolTipService.SetToolTip(b, tip);
            b.Click += (_, _) => run();
            ContextBarItems.Children.Add(b);
        }
        switch (s.Kind)
        {
            case EntityKind.Item:
                Add("", "Rotate 90° (R)", () => _vm.RotateSelectionCommand.Execute(null));
                Add("", "Duplicate (Ctrl+D)", () => _vm.DuplicateSelectionCommand.Execute(null));
                Add("", "Delete (Del)", () => _vm.DeleteSelectionCommand.Execute(null), destructive: true);
                break;
            case EntityKind.Opening:
                if (_vm.Document.FindOpening(s.Id) is { Kind: OpeningKind.Door })
                {
                    Add("", "Flip door (R)", () => _vm.RotateSelectionCommand.Execute(null));
                }
                Add("", "Delete (Del)", () => _vm.DeleteSelectionCommand.Execute(null), destructive: true);
                break;
            case EntityKind.Column or EntityKind.Stair:
                Add("\uE7AD", "Rotate 90° (R)", () => _vm.RotateSelectionCommand.Execute(null));
                Add("\uE74D", "Delete (Del)", () => _vm.DeleteSelectionCommand.Execute(null), destructive: true);
                break;
            default:
                Add("", "Delete (Del)", () => _vm.DeleteSelectionCommand.Execute(null), destructive: true);
                break;
        }
    }

    // ── Toasts, empty state, status ────────────────────────────────────────

    /// <summary>The toast's text and visibility are bound; here it enters, and its dismiss timer restarts.</summary>
    private void ShowToast(Toast? toast)
    {
        _toastTimer.Stop();
        var wasShown = _toastShown;
        _toastShown = toast is not null;
        if (toast is null)
        {
            return;
        }
        if (!wasShown)
        {
            Entrance.Play(ToastHost);
        }
        _toastTimer.Start();
    }

    /// <summary>The empty state is bound to <see cref="EditorViewModel.ShowsEmptyState"/>; here it enters when it appears.</summary>
    private void UpdateEmptyState()
    {
        var empty = _vm.ShowsEmptyState;
        if (empty && !_emptyShown)
        {
            Entrance.Play(EmptyState);
        }
        _emptyShown = empty;
    }

    private void UpdateStatus()
    {
        CursorText.Text = _vm.CursorText;
        HintText.Text = _vm.Hint;
        var plan = _vm.Plan;
        var area = plan.Rooms.Sum(r => r.FloorArea);
        var rooms = plan.Rooms.Count;
        TitleBlock.Text = $"A-101 · {_vm.SchemeName} · {rooms} room{(rooms == 1 ? "" : "s")} · {Units.Area(area)}";
    }

    private void BuildSnapToggles()
    {
        void Add(string label, Func<SnapSettings, bool> get, Func<SnapSettings, bool, SnapSettings> set)
        {
            var t = FilterChips.Create(label, get(_vm.Snap), fontSize: 11, checkSize: 11);
            AutomationProperties.SetName(t, $"Snap to {label.ToLowerInvariant()}");
            t.Click += (_, _) => _vm.Snap = set(_vm.Snap, t.IsChecked == true);
            SnapToggles.Children.Add(t);
        }
        Add("Grid", s => s.Grid, (s, v) => s with { Grid = v });
        Add("Walls", s => s.Walls, (s, v) => s with { Walls = v });
        Add("Angles", s => s.Angles, (s, v) => s with { Angles = v });
        Add("Guides", s => s.Guides, (s, v) => s with { Guides = v });
        Add("Pieces", s => s.Pieces, (s, v) => s with { Pieces = v });
    }

    // ── Keyboard ───────────────────────────────────────────────────────────

    // Shortcuts need a focused element: key events go nowhere once a click on a non-interactive area
    // (the status bar, a panel's background) has cleared the focus. Give it back to the canvas in use.
    private void KeepKeyboardHome()
    {
        if (XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not null)
        {
            return;
        }
        UIElement canvas = _vm.Stage == Stage.Render && _render.ShowingResult ? RenderResult
            : _vm.ViewMode == ViewMode.Model ? Model
            : Plan;
        canvas.Focus(FocusState.Programmatic);
    }

    // xaml-lint: allow codebehind - global shortcuts: walk mode takes the movement keys first, text fields keep theirs, and handledEventsToo catches keys the canvases saw.
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (XamlRoot is { } root && FocusManager.GetFocusedElement(root) is TextBox or PasswordBox or ComboBox)
        {
            return;
        }
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var key = e.Key;

        // While walking, the 3D view owns the movement keys, even beside the plan in Split.
        if (!ctrl && Model.Walking && Model.HandleKey(key))
        {
            e.Handled = true;
            return;
        }
        if (!ctrl && _vm.ViewMode != ViewMode.Model && Plan.HandleKey(key, shift))
        {
            e.Handled = true;
            return;
        }
        if (!ctrl && Model.HandleKey(key))
        {
            e.Handled = true;
            return;
        }

        var handled = true;
        if (ctrl)
        {
            switch (key)
            {
                case VirtualKey.Z when shift:
                case VirtualKey.Y:
                    _vm.RedoCommand.Execute(null);
                    break;
                case VirtualKey.Z:
                    _vm.UndoCommand.Execute(null);
                    break;
                case VirtualKey.D:
                    _vm.DuplicateSelectionCommand.Execute(null);
                    break;
                case VirtualKey.Enter when _vm.Stage == Stage.Render:
                    _ = StartRenderAsync();
                    break;
                default:
                    handled = false;
                    break;
            }
            e.Handled = handled;
            return;
        }

        var construct = _vm.Stage == Stage.Construct;
        var step = shift ? 0.1 : 0.01;
        if (_vm.Stage == Stage.Render && key == VirtualKey.Escape && (_render.IsBusy || _render.ShowingResult))
        {
            if (_render.IsBusy)
            {
                _render.Cancel();
            }
            else
            {
                _render.ShowingResult = false;
            }
            e.Handled = true;
            return;
        }
        if (e.Handled)
        {
            // A canvas used the key already (the render wipe's arrow keys).
            return;
        }
        switch (key)
        {
            case VirtualKey.Escape:
                if (_vm.Tool != Tool.Select)
                {
                    _vm.Tool = Tool.Select;
                }
                else if (_vm.FocusedIssue is not null)
                {
                    _vm.FocusedIssue = null;
                }
                else
                {
                    _vm.Selection = null;
                }
                break;
            case VirtualKey.Delete:
            case VirtualKey.Back:
                _vm.DeleteSelectionCommand.Execute(null);
                break;
            case VirtualKey.Number1: _vm.Stage = Stage.Construct; break;
            case VirtualKey.Number2: _vm.Stage = Stage.Study; break;
            case VirtualKey.Number3: _vm.Stage = Stage.Furnish; break;
            case VirtualKey.Number4: _vm.Stage = Stage.Refine; break;
            case VirtualKey.Number5: _vm.Stage = Stage.Render; break;
            case VirtualKey.V: _vm.Tool = Tool.Select; break;
            case VirtualKey.R when _vm.Selection is { Kind: EntityKind.Item or EntityKind.Opening or EntityKind.Column or EntityKind.Stair }:
                _vm.RotateSelectionCommand.Execute(null);
                break;
            case VirtualKey.W when construct: _vm.Tool = Tool.Wall; break;
            case VirtualKey.R when construct: _vm.Tool = Tool.Room; break;
            case VirtualKey.D when construct: _vm.Tool = Tool.Door; break;
            case VirtualKey.N when construct: _vm.Tool = Tool.Window; break;
            case VirtualKey.P when construct: _vm.Tool = Tool.Passage; break;
            case VirtualKey.K when construct: _vm.Tool = Tool.Column; break;
            case VirtualKey.T when construct: _vm.Tool = Tool.Stair; break;
            case VirtualKey.X when construct: _vm.Tool = Tool.Section; break;
            case VirtualKey.B when _vm.Stage == Stage.Refine: _vm.Tool = Tool.Paint; break;
            case VirtualKey.F: FrameAll(); break;
            case VirtualKey.Left: _vm.Nudge(new Vec2(-step, 0)); break;
            case VirtualKey.Right: _vm.Nudge(new Vec2(step, 0)); break;
            case VirtualKey.Up: _vm.Nudge(new Vec2(0, -step)); break;
            case VirtualKey.Down: _vm.Nudge(new Vec2(0, step)); break;
            default:
                handled = false;
                break;
        }
        e.Handled = handled;
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
