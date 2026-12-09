using System.ComponentModel;
using Microsoft.UI.Xaml.Controls.Primitives;
using Roomwright.Canvas;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Samples;
using Roomwright.Core.Scene;
using Roomwright.Presentation;
using Roomwright.Services;
using Roomwright.Views;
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
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly List<(ToggleButton Button, Tool Tool)> _railTools = [];
    private Stage? _railStage;
    private ViewMode? _shownMode;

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
        EmptyRoomButton.Click += (_, _) => _vm.Tool = Tool.Room;
        NewSchemeButton.Click += (_, _) => _vm.DuplicateSchemeCommand.Execute(null);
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
        Root.AddHandler(KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);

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
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorViewModel.Stage):
                UpdateSchemeBar();
                BuildRail();
                UpdateEmptyState();
                UpdateStatus();
                break;
            case nameof(EditorViewModel.Tool):
                SyncRail();
                PlaceContextBar(null);
                break;
            case nameof(EditorViewModel.ViewMode):
                ApplyViewMode();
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
        UpdateSchemeBar();
        UpdateEmptyState();
        UpdateStatus();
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
        var motion = new ToggleSwitch { Header = "Reduce motion", IsOn = _vm.ReduceMotion, OnContent = "Camera moves and panels cut instead of gliding", OffContent = "Smooth camera moves and panel entrances" };
        motion.Toggled += (_, _) => _vm.ReduceMotion = motion.IsOn;
        panel.Children.Add(motion);

        panel.Children.Add(new TextBlock { Text = "ABOUT THIS PROTOTYPE", Style = StyleOf("SectionHeaderStyle"), Margin = new Thickness(0, 6, 0, 0) });
        string[] notes =
        [
            "Simulated: furniture models are parametric stand-ins built from boxes, cylinders and spheres, sized to real pieces. There is no product geometry.",
            "Simulated: materials are procedural textures (planks, tiles, weaves, marble) generated in code. There are no photographed textures.",
            "Simulated: daylight comes from an analytic sun and sky model in place of a captured HDR environment.",
            "Real: the Render stage runs a CPU path tracer. Soft shadows, reflections, bounce light and glass come from light transport, followed by a denoiser and tone mapping. The 3D view is a fast flat-shaded preview.",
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

    private void UpdateSchemeBar()
    {
        var show = _vm.Stage is Stage.Refine or Stage.Render;
        SchemeBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            return;
        }
        var doc = _vm.Document;
        var key = string.Join("|", doc.Schemes.Select(x => x.Id + ":" + x.Name)) + "#" + doc.ActiveSchemeId;
        if (key == _schemeKey)
        {
            return;
        }
        _schemeKey = key;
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
        }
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

        var showPlan = mode != ViewMode.Model;
        var showModel = mode != ViewMode.Plan;
        PlanColumn.Width = showPlan ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ModelColumn.Width = showModel ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PlanHost.Visibility = showPlan ? Visibility.Visible : Visibility.Collapsed;
        ModelHost.Visibility = showModel ? Visibility.Visible : Visibility.Collapsed;
        ModelHost.BorderThickness = new Thickness(mode == ViewMode.Split ? 1 : 0, 0, 0, 0);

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
        Model.AnimateTo(vp.Pose);
    }

    // ── Contextual toolbar ─────────────────────────────────────────────────

    private void PlaceContextBar(Rect? bounds)
    {
        if (bounds is not { } r || _vm.Selection is not { } s || _vm.Tool != Tool.Select || _vm.ViewMode == ViewMode.Model)
        {
            ContextBar.Visibility = Visibility.Collapsed;
            ContextBar.Tag = null;
            return;
        }
        var key = $"{s.Kind}:{s.Id}";
        if (!Equals(ContextBar.Tag, key))
        {
            ContextBar.Tag = key;
            BuildContextItems(s);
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
                    Add("", "Flip swing (R)", () => _vm.RotateSelectionCommand.Execute(null));
                }
                Add("", "Delete (Del)", () => _vm.DeleteSelectionCommand.Execute(null), destructive: true);
                break;
            default:
                Add("", "Delete (Del)", () => _vm.DeleteSelectionCommand.Execute(null), destructive: true);
                break;
        }
    }

    // ── Toasts, empty state, status ────────────────────────────────────────

    private void ShowToast(Toast? toast)
    {
        _toastTimer.Stop();
        if (toast is null)
        {
            ToastHost.Visibility = Visibility.Collapsed;
            return;
        }
        ToastText.Text = toast.Message;
        ToastAction.Content = toast.ActionLabel;
        ToastAction.Visibility = toast.ActionLabel is null ? Visibility.Collapsed : Visibility.Visible;
        var wasHidden = ToastHost.Visibility == Visibility.Collapsed;
        ToastHost.Visibility = Visibility.Visible;
        if (wasHidden)
        {
            Entrance.Play(ToastHost);
        }
        _toastTimer.Start();
    }

    private void UpdateEmptyState()
    {
        var empty = _vm.Committed.Walls.Length == 0 && _vm.Stage == Stage.Construct && _vm.ViewMode != ViewMode.Model && _vm.Tool == Tool.Select;
        var visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (EmptyState.Visibility != visibility)
        {
            EmptyState.Visibility = visibility;
            if (empty)
            {
                Entrance.Play(EmptyState);
            }
        }
    }

    private void UpdateStatus()
    {
        CursorText.Text = _vm.CursorText;
        HintText.Text = _vm.Hint;
        var plan = _vm.Plan;
        var area = plan.Rooms.Sum(r => r.FloorArea);
        var rooms = plan.Rooms.Count;
        TitleBlock.Text = $"A-101 · {_vm.SchemeName} · {rooms} room{(rooms == 1 ? "" : "s")} · {area:0.0} m²";
    }

    private void BuildSnapToggles()
    {
        void Add(string label, Func<SnapSettings, bool> get, Func<SnapSettings, bool, SnapSettings> set)
        {
            var t = new ToggleButton { Style = StyleOf("SegmentToggleStyle"), Content = label, Height = 20, Padding = new Thickness(8, 0, 8, 0), FontSize = 11, IsChecked = get(_vm.Snap) };
            AutomationProperties.SetName(t, $"Snap to {label.ToLowerInvariant()}");
            t.Click += (_, _) => _vm.Snap = set(_vm.Snap, t.IsChecked == true);
            SnapToggles.Children.Add(t);
        }
        Add("Grid", s => s.Grid, (s, v) => s with { Grid = v });
        Add("Walls", s => s.Walls, (s, v) => s with { Walls = v });
        Add("Angles", s => s.Angles, (s, v) => s with { Angles = v });
        Add("Guides", s => s.Guides, (s, v) => s with { Guides = v });
    }

    // ── Keyboard ───────────────────────────────────────────────────────────

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or ComboBox)
        {
            return;
        }
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var key = e.Key;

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
                default:
                    handled = false;
                    break;
            }
            e.Handled = handled;
            return;
        }

        var construct = _vm.Stage == Stage.Construct;
        var step = shift ? 0.1 : 0.01;
        switch (key)
        {
            case VirtualKey.Escape:
                if (_vm.Tool != Tool.Select)
                {
                    _vm.Tool = Tool.Select;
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
            case VirtualKey.Number2: _vm.Stage = Stage.Furnish; break;
            case VirtualKey.Number3: _vm.Stage = Stage.Refine; break;
            case VirtualKey.Number4: _vm.Stage = Stage.Render; break;
            case VirtualKey.V: _vm.Tool = Tool.Select; break;
            case VirtualKey.R when _vm.Selection is { Kind: EntityKind.Item or EntityKind.Opening }:
                _vm.RotateSelectionCommand.Execute(null);
                break;
            case VirtualKey.W when construct: _vm.Tool = Tool.Wall; break;
            case VirtualKey.R when construct: _vm.Tool = Tool.Room; break;
            case VirtualKey.D when construct: _vm.Tool = Tool.Door; break;
            case VirtualKey.N when construct: _vm.Tool = Tool.Window; break;
            case VirtualKey.P when construct: _vm.Tool = Tool.Passage; break;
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
