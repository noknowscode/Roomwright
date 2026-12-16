using Roomwright.Canvas;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Model;
using Roomwright.Core.Samples;
using Roomwright.Presentation;
using Windows.ApplicationModel.DataTransfer;

namespace Roomwright.Views;

/// <summary>
/// The asset library on the left. Its content follows the stage: build tools while constructing,
/// furniture while furnishing, materials while refining and viewpoints while rendering.
/// </summary>
public sealed partial class LibraryView : UserControl
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly StackPanel _body = new() { Spacing = 20, Padding = new Thickness(16, 4, 16, 24) };
    private readonly Grid _root = new();
    private EditorViewModel? _vm;
    private Stage? _builtFor;
    private UnitSystem _builtUnits;
    private string _query = "";
    private string? _category;
    private readonly List<(Button Button, string Id)> _materialTiles = [];
    private readonly List<(Button Button, string Id)> _furnitureTiles = [];
    private (Button Button, TextBlock Caption)? _fixWalls;

    public LibraryView()
    {
        _title.Style = StyleOf("PanelTitleStyle");
        _subtitle.Style = StyleOf("CaptionTextStyle");
        _subtitle.TextWrapping = TextWrapping.Wrap;
        var header = new StackPanel { Spacing = 2, Padding = new Thickness(16, 16, 16, 12) };
        header.Children.Add(_title);
        header.Children.Add(_subtitle);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(header);
        var scroll = new ScrollViewer { Content = _body, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        _root.Children.Add(scroll);
        Content = _root;
    }

    /// <summary>Raised when a viewpoint is picked, so the 3D view can fly to it.</summary>
    public event Action<Viewpoint>? ViewpointPicked;

    /// <summary>Raised by "Save this view": the page supplies the current camera.</summary>
    public event Action? SaveViewRequested;

    public void Attach(EditorViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(EditorViewModel.Stage):
                    Rebuild();
                    break;
                case nameof(EditorViewModel.PaintMaterialId):
                case nameof(EditorViewModel.PlacingCatalogId):
                    UpdateActiveTiles();
                    break;
                case nameof(EditorViewModel.WallFixCaption):
                    UpdateFixWalls();
                    break;
            }
        };
        vm.DocumentChanged += () =>
        {
            // Tile captions carry sizes, so a change of units rebuilds them.
            if (vm.Stage == Stage.Render || Units.Display != _builtUnits)
            {
                Rebuild(force: true);
            }
        };
        Rebuild();
    }

    private EditorViewModel Vm => _vm!;

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private bool IsDark => ActualTheme == ElementTheme.Dark;

    private void Rebuild(bool force = false)
    {
        if (_vm is null || (!force && _builtFor == Vm.Stage))
        {
            return;
        }
        var changedStage = _builtFor != Vm.Stage;
        _builtFor = Vm.Stage;
        _builtUnits = Units.Display;
        _body.Children.Clear();
        _materialTiles.Clear();
        _furnitureTiles.Clear();
        _fixWalls = null;
        switch (Vm.Stage)
        {
            case Stage.Construct:
                BuildConstruct();
                break;
            case Stage.Furnish:
                BuildFurnish();
                break;
            case Stage.Refine:
                BuildRefine();
                break;
            case Stage.Render:
                BuildRender();
                break;
        }
        UpdateActiveTiles();
        if (changedStage && !Vm.ReduceMotion)
        {
            Entrance.Play(_body);
        }
    }

    private static TextBlock Section(string text) => new() { Text = text.ToUpperInvariant(), Style = StyleOf("SectionHeaderStyle") };

    private static TextBlock Note(string text) => new() { Text = text, Style = StyleOf("CaptionTextStyle"), FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap };

    // ── Construct ──────────────────────────────────────────────────────────

    private void BuildConstruct()
    {
        _title.Text = "Build";
        _subtitle.Text = "Draw the shell first: walls, rooms, openings and structure.";

        var draw = new StackPanel { Spacing = 8 };
        draw.Children.Add(Section("Draw"));
        draw.Children.Add(ToolTile("", "Walls", "Click corner to corner", "W", Tool.Wall));
        draw.Children.Add(ToolTile("", "Room", "Drag a rectangle", "R", Tool.Room));
        _body.Children.Add(draw);

        var openings = new StackPanel { Spacing = 8 };
        openings.Children.Add(Section("Openings"));
        openings.Children.Add(ToolTile("", "Door", "Hover a wall, click to set", "D", Tool.Door));
        openings.Children.Add(ToolTile("", "Window", "Sill and head height in properties", "N", Tool.Window));
        openings.Children.Add(ToolTile("", "Passage", "An open cased opening", "P", Tool.Passage));
        _body.Children.Add(openings);

        var structure = new StackPanel { Spacing = 8 };
        structure.Children.Add(Section("Structure"));
        structure.Children.Add(ToolTile("\uE73B", "Column", "Click to place · fixed, full height", "K", Tool.Column));
        structure.Children.Add(ToolTile("\uE7DE", "Stair", "Click the foot · R turns it", "T", Tool.Stair));
        _body.Children.Add(structure);

        var tidy = new StackPanel { Spacing = 8 };
        tidy.Children.Add(Section("Tidy"));
        tidy.Children.Add(FixWallsTile());
        _body.Children.Add(tidy);

        var study = new StackPanel { Spacing = 8 };
        study.Children.Add(Section("Section"));
        study.Children.Add(ToolTile("\uE8C6", "Section line", "Drag across the plan, then view it in 3D", "X", Tool.Section));
        _body.Children.Add(study);

        var tips = new StackPanel { Spacing = 8 };
        tips.Children.Add(Section("Precision"));
        tips.Children.Add(Note("While drawing a wall, type a length and press Enter: 3.4, 340cm or 11'6\". Hold Alt to turn snapping off for a moment."));
        tips.Children.Add(Note("Select a wall to type its exact length, thickness and height. Drag a wall to stretch the rooms on both sides."));
        _body.Children.Add(tips);

        var start = new StackPanel { Spacing = 8 };
        start.Children.Add(Section("Start over"));
        start.Children.Add(TextAction("", "Load the sample apartment", () =>
        {
            Vm.Commit(SampleProject.Create(), "Load sample");
            Vm.ShowToast("Sample apartment loaded", "Undo", () => Vm.UndoCommand.Execute(null));
        }));
        start.Children.Add(TextAction("", "Clear the plan", () =>
        {
            var empty = Vm.Committed with { Walls = [], Openings = [], Items = [], Rooms = [] };
            Vm.Selection = null;
            Vm.Commit(empty, "Clear plan");
            Vm.ShowToast("Plan cleared", "Undo", () => Vm.UndoCommand.Execute(null));
        }));
        _body.Children.Add(start);
    }

    private Button ToolTile(string glyph, string title, string caption, string key, Tool tool)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 10, 12, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Medium });
        text.Children.Add(new TextBlock { Text = caption, Style = StyleOf("CaptionTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var keycap = new Border
        {
            BorderBrush = Res("OutlineVariantBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = key, Style = StyleOf("MonoTextStyle"), FontSize = 11, Foreground = Res("OnSurfaceVariantBrush") },
        };
        Grid.SetColumn(keycap, 2);
        grid.Children.Add(keycap);
        var button = new Button { Style = StyleOf("TileButtonStyle"), Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(button, $"{title} tool ({key})");
        ToolTipService.SetToolTip(button, $"{title} ({key})");
        button.Click += (_, _) => Vm.Tool = tool;
        return button;
    }

    /// <summary>
    /// Fix walls: its caption says what a click would do, and hovering or focusing it rings those spots on the plan.
    /// It stays enabled when there is nothing to fix, so the caption reads at full contrast and a click still answers.
    /// </summary>
    private Button FixWallsTile()
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 10, 12, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new FontIcon { Glyph = "\uE90F", FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock { Text = "Fix walls", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Medium });
        var caption = new TextBlock { Style = StyleOf("CaptionTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        text.Children.Add(caption);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var button = new Button { Style = StyleOf("TileButtonStyle"), Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ToolTipService.SetToolTip(button, "Join wall ends that miss by up to 25 cm, trim ends that run past a corner and merge walls drawn over each other");
        button.Command = Vm.FixWallsCommand;
        button.PointerEntered += (_, _) => Vm.PreviewWallFix(true);
        button.PointerExited += (_, _) => Vm.PreviewWallFix(button.FocusState == FocusState.Keyboard);
        button.GotFocus += (_, _) => Vm.PreviewWallFix(button.FocusState == FocusState.Keyboard);
        button.LostFocus += (_, _) => Vm.PreviewWallFix(false);
        button.Unloaded += (_, _) => Vm.PreviewWallFix(false);
        _fixWalls = (button, caption);
        UpdateFixWalls();
        return button;
    }

    private void UpdateFixWalls()
    {
        if (_fixWalls is not (var button, var caption))
        {
            return;
        }
        caption.Text = Vm.WallFixCaption;
        AutomationProperties.SetName(button, $"Fix walls, {Vm.WallFixCaption}");
    }

    private static Button TextAction(string glyph, string label, Action run)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        row.Children.Add(new TextBlock { Text = label });
        var button = new Button { Style = StyleOf("TextButtonStyle"), Content = row, Padding = new Thickness(8, 6, 8, 6), HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => run();
        return button;
    }

    // ── Furnish ────────────────────────────────────────────────────────────

    private void BuildFurnish()
    {
        _title.Text = "Furniture";
        _subtitle.Text = "Drag onto the plan or the 3D view, or click a piece and then click where it goes.";

        var search = new TextBox { PlaceholderText = "Search furniture", Text = _query, Style = StyleOf("FieldNameTextBoxStyle") };
        AutomationProperties.SetName(search, "Search furniture");
        _body.Children.Add(search);

        var chips = new ChipGroup { Style = StyleOf("FilterChipGroupStyle"), SelectionMode = ChipSelectionMode.SingleOrNone };
        var allChip = new Chip { Content = "All", Style = StyleOf("FilterChipStyle"), IsChecked = _category is null };
        chips.Items.Add(allChip);
        foreach (var cat in Furniture.Categories)
        {
            chips.Items.Add(new Chip { Content = cat, Style = StyleOf("FilterChipStyle"), IsChecked = _category == cat, Tag = cat });
        }
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 116, ItemHeight = 140, MaximumRowsOrColumns = 2 };
        var empty = Note("Nothing matches. Try “chair”, “lamp” or “rug”.");

        void Apply()
        {
            grid.Children.Clear();
            _furnitureTiles.Clear();
            var q = _query.Trim();
            var matches = Furniture.All
                .Where(f => _category is null || f.Category == _category)
                .Where(f => q.Length == 0 || f.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || f.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var def in matches)
            {
                var tile = FurnitureTile(def);
                grid.Children.Add(tile);
                _furnitureTiles.Add((tile, def.Id));
            }
            empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateActiveTiles();
        }

        search.TextChanged += (_, _) => { _query = search.Text; Apply(); };
        foreach (var item in chips.Items.OfType<Chip>())
        {
            item.Click += (s, _) =>
            {
                var chip = (Chip)s;
                _category = chip.Tag as string;
                foreach (var other in chips.Items.OfType<Chip>())
                {
                    other.IsChecked = ReferenceEquals(other, chip) || (other == allChip && _category is null);
                }
                Apply();
            };
        }
        var chipScroll = new ScrollViewer
        {
            Content = chips,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            Margin = new Thickness(0, -8, 0, 0),
        };
        _body.Children.Add(chipScroll);
        _body.Children.Add(grid);
        _body.Children.Add(empty);
        Apply();

        _body.Children.Add(Note("Models are simple parametric stand-ins sized to real furniture: resize one and its legs keep their thickness."));
    }

    private Button FurnitureTile(FurnitureDef def)
    {
        var panel = new StackPanel { Spacing = 2, Padding = new Thickness(6, 6, 6, 8) };
        panel.Children.Add(new Image
        {
            Source = Thumbnails.Furniture(def.Id, CanvasTheme.Current(IsDark)),
            Width = 88,
            Height = 88,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock { Text = def.Name, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, MaxLines = 1, HorizontalAlignment = HorizontalAlignment.Center });
        // Furniture is sized in inches in catalogs, and two feet-and-inches values overflow a tile.
        var size = Units.Display == UnitSystem.FeetInches ? UnitSystem.Inches : Units.Display;
        panel.Children.Add(new TextBlock
        {
            Text = $"{Units.Dimension(def.Width, size)} × {Units.Dimension(def.Depth, size)}",
            Style = StyleOf("MonoTextStyle"),
            FontSize = 10,
            Foreground = Res("OnSurfaceVariantBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var button = new Button
        {
            Style = StyleOf("TileButtonStyle"),
            Content = panel,
            Width = 110,
            Height = 134,
            CanDrag = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(button, $"{def.Name}, {Units.Spoken(def.Width)} by {Units.Spoken(def.Depth)}");
        ToolTipService.SetToolTip(button, $"{def.Name} · {def.Category} · drag or click to place");
        button.Click += (_, _) =>
        {
            if (Vm.PlacingCatalogId == def.Id)
            {
                Vm.Tool = Tool.Select;
            }
            else
            {
                Vm.StartPlacing(def.Id);
            }
        };
        button.DragStarting += (_, e) =>
        {
            PlanView.DraggingCatalogId = def.Id;
            e.Data.SetText(def.Id);
            e.Data.RequestedOperation = DataPackageOperation.Copy;
        };
        button.DropCompleted += (_, _) =>
        {
            PlanView.DraggingCatalogId = null;
            Vm.CancelPreview();
        };
        return button;
    }

    // ── Refine ─────────────────────────────────────────────────────────────

    private void BuildRefine()
    {
        _title.Text = "Materials";
        _subtitle.Text = "Pick a finish, then click a floor, a wall or a piece of furniture. Each scheme keeps its own finishes.";
        (MaterialGroup Group, string Title)[] groups =
        [
            (MaterialGroup.Flooring, "Flooring"),
            (MaterialGroup.Walls, "Wall finishes"),
            (MaterialGroup.Fabric, "Fabrics"),
            (MaterialGroup.Wood, "Wood"),
            (MaterialGroup.Stone, "Stone"),
            (MaterialGroup.Metal, "Metal"),
            (MaterialGroup.Ceramic, "Ceramic and lacquer"),
        ];
        foreach (var (group, title) in groups)
        {
            var mats = Materials.Group(group).ToList();
            if (mats.Count == 0)
            {
                continue;
            }
            var section = new StackPanel { Spacing = 8 };
            section.Children.Add(Section(title));
            var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 60, ItemHeight = 88 };
            foreach (var m in mats)
            {
                var tile = MaterialTile(m);
                wrap.Children.Add(tile);
                _materialTiles.Add((tile, m.Id));
            }
            section.Children.Add(wrap);
            _body.Children.Add(section);
        }
        _body.Children.Add(Note("Materials are procedural approximations (no photographed textures), shared by the 3D preview and the renderer."));
    }

    private Button MaterialTile(MaterialDef m)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(6),
            Child = new Image { Source = Thumbnails.Material(m.Id, 96), Stretch = Stretch.UniformToFill },
        });
        // Two lines at the tile's full width: one line cut half the catalogue names to their first word.
        panel.Children.Add(new TextBlock
        {
            Text = m.Name,
            FontSize = 10,
            TextWrapping = TextWrapping.WrapWholeWords,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 54,
        });
        var button = new Button { Style = StyleOf("TileButtonStyle"), Content = panel, Width = 56, Height = 84, Padding = new Thickness(0, 3, 0, 3) };
        AutomationProperties.SetName(button, m.Name);
        ToolTipService.SetToolTip(button, m.Name);
        button.Click += (_, _) =>
        {
            if (Vm.PaintMaterialId == m.Id)
            {
                Vm.Tool = Tool.Select;
            }
            else
            {
                Vm.StartPainting(m.Id);
            }
        };
        return button;
    }

    private void UpdateActiveTiles()
    {
        if (_vm is null)
        {
            return;
        }
        foreach (var (button, id) in _materialTiles)
        {
            Mark(button, Vm.PaintMaterialId == id);
        }
        foreach (var (button, id) in _furnitureTiles)
        {
            Mark(button, Vm.PlacingCatalogId == id);
        }

        static void Mark(Button b, bool active)
        {
            if (active)
            {
                b.BorderBrush = Res("PrimaryBrush");
                b.BorderThickness = new Thickness(2);
            }
            else
            {
                b.ClearValue(Control.BorderBrushProperty);
                b.ClearValue(Control.BorderThicknessProperty);
            }
        }
    }

    // ── Render ─────────────────────────────────────────────────────────────

    private void BuildRender()
    {
        _title.Text = "Viewpoints";
        _subtitle.Text = "Saved cameras. Frame a shot in 3D, save it, and render it from here any time.";

        var list = new StackPanel { Spacing = 6 };
        foreach (var vp in Vm.Committed.Viewpoints)
        {
            list.Children.Add(ViewpointRow(vp));
        }
        if (Vm.Committed.Viewpoints.Length == 0)
        {
            list.Children.Add(Note("No saved views yet."));
        }
        _body.Children.Add(list);

        var save = new Button { Style = StyleOf("OutlinedButtonStyle"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        row.Children.Add(new TextBlock { Text = "Save this view" });
        save.Content = row;
        save.Click += (_, _) => SaveViewRequested?.Invoke();
        _body.Children.Add(save);

        var tips = new StackPanel { Spacing = 8 };
        tips.Children.Add(Section("Composition"));
        tips.Children.Add(Note("Orbit with a left drag, pan with a right drag, dolly with the wheel. Double-click a room to frame it."));
        tips.Children.Add(Note("Straight verticals keeps walls upright, the way an architectural photographer shifts the lens."));
        _body.Children.Add(tips);
    }

    private Grid ViewpointRow(Viewpoint vp)
    {
        var grid = new Grid { ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        content.Children.Add(new FontIcon { Glyph = "", FontSize = 16 });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = vp.Name, FontSize = 13 });
        text.Children.Add(new TextBlock
        {
            Text = $"{vp.Pose.FovDegrees:0}° · {(vp.StraightVerticals ? "straight verticals" : "free")}",
            Style = StyleOf("CaptionTextStyle"),
        });
        content.Children.Add(text);
        var go = new Button { Style = StyleOf("TileButtonStyle"), Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8) };
        AutomationProperties.SetName(go, $"Go to {vp.Name}");
        go.Click += (_, _) => ViewpointPicked?.Invoke(vp);
        grid.Children.Add(go);
        var remove = new Button { Style = StyleOf("QuietIconButtonStyle"), Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(remove, $"Delete {vp.Name}");
        ToolTipService.SetToolTip(remove, "Delete view");
        remove.Click += (_, _) =>
        {
            Vm.Commit(Vm.Committed with { Viewpoints = Vm.Committed.Viewpoints.RemoveAll(v => v.Id == vp.Id) }, "Delete view");
            Vm.ShowToast($"Deleted {vp.Name}", "Undo", () => Vm.UndoCommand.Execute(null));
        };
        Grid.SetColumn(remove, 1);
        grid.Children.Add(remove);
        return grid;
    }
}
