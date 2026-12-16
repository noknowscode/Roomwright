using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Scene;
using Roomwright.Services;

namespace Roomwright.Presentation;

public enum Stage { Construct, Study, Furnish, Refine, Render }

/// <summary>The analysis drawn over the plan in Study, each toggled from the layer bar.</summary>
[Flags]
public enum StudyLayers { None = 0, Routes = 1, Clearances = 2, Access = 4, Areas = 8, All = Routes | Clearances | Access | Areas }

public enum Tool { Select, Wall, Room, Door, Window, Passage, Column, Stair, Section, Place, Paint }

public enum ViewMode { Plan, Split, Model }

public enum SaveState { Saved, Saving, Unsaved, Failed }

public readonly record struct Selection(EntityKind Kind, string Id);

/// <summary>A transient message; <see cref="Action"/> is the recovery path ("Undo").</summary>
public sealed record Toast(string Message, string? ActionLabel, Action? Action, long Id);

/// <summary>
/// The editor's state: the document (with a live preview during gestures), history, stage, tool,
/// view mode, selection and save status. Canvases and panels read it; only <see cref="Preview"/>
/// and <see cref="Commit"/> write the document.
/// </summary>
public sealed partial class EditorViewModel : ObservableObject
{
    private readonly History _history;
    private readonly ProjectStore _store;
    private long _toastIds;

    public EditorViewModel(Project initial, ProjectStore store)
    {
        _history = new History(initial);
        _store = store;
        Document = initial;
        Hint = HintFor(Stage, Tool);
    }

    /// <summary>The document on screen: the committed state, or a gesture's preview of it. Its unit is the app's display unit.</summary>
    public Project Document
    {
        get => _document;
        [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_document))]
        private set
        {
            _document = value;
            Units.Display = value.Units;
        }
    }

    private Project _document;

    /// <summary>The status bar's unit: "m", "cm", "mm", "ft-in" or "in".</summary>
    public string UnitLabel => Units.Abbreviation(Document.Units);

    public Project Committed => _history.Current;

    public PlanModel Plan => PlanModel.For(Document);

    /// <summary>Raised whenever <see cref="Document"/> changes (preview or commit).</summary>
    public event Action? DocumentChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStudy), nameof(IsRender), nameof(ShowsLibrary), nameof(ShowsInspector), nameof(ShowsSchemeBar),
        nameof(ShowsLayerBar), nameof(ShowsChecksStatus), nameof(ShowsEmptyState))]
    public partial Stage Stage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEmptyState))]
    public partial Tool Tool { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPlan), nameof(ShowsModel), nameof(ShowsLayerBar), nameof(ShowsEmptyState))]
    public partial ViewMode ViewMode { get; set; }
    [ObservableProperty] public partial Selection? Selection { get; set; }
    [ObservableProperty] public partial SnapSettings Snap { get; set; } = new();
    [ObservableProperty] public partial string? PlacingCatalogId { get; set; }
    [ObservableProperty] public partial string? PaintMaterialId { get; set; }

    /// <summary>A finish hovered on the sample board: the 3D view outlines every surface that wears it.</summary>
    [ObservableProperty] public partial string? HighlightMaterialId { get; set; }
    [ObservableProperty] public partial SaveState SaveState { get; set; } = SaveState.Saved;
    [ObservableProperty] public partial string Hint { get; set; }
    [ObservableProperty] public partial string CursorText { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasToast), nameof(HasToastAction))]
    public partial Toast? Toast { get; set; }
    [ObservableProperty] public partial bool ReduceMotion { get; set; }
    [ObservableProperty] public partial StudyLayers Layers { get; set; } = StudyLayers.All;

    /// <summary>The issue last located from the checks list: the plan marks it until another is picked.</summary>
    [ObservableProperty] public partial Issue? FocusedIssue { get; set; }

    /// <summary>Raised when an issue is picked in the checks list, so the plan can move to it.</summary>
    public event Action<Issue>? LocateRequested;

    /// <summary>The checks for the committed document (a drag's preview is checked by the plan markup, not the list).</summary>
    public IReadOnlyList<Issue> Issues => Checks.For(Committed);

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public string UndoTip => _history.UndoLabel is { } l ? $"Undo {l} (Ctrl+Z)" : "Nothing to undo";
    public string RedoTip => _history.RedoLabel is { } l ? $"Redo {l} (Ctrl+Y)" : "Nothing to redo";

    public string SaveText => SaveState switch
    {
        SaveState.Saved => "Saved",
        SaveState.Saving => "Saving…",
        SaveState.Unsaved => "Unsaved changes",
        _ => "Not saved — Retry",
    };

    public string ProjectName => Committed.Name;

    public string SchemeName => Document.ActiveScheme.Name;

    /// <summary>Shows every length in <paramref name="units"/>. Saved with the project and undoable.</summary>
    public void SetUnits(UnitSystem units)
    {
        if (Committed.Units == units)
        {
            return;
        }
        Commit(Committed with { Units = units }, units switch
        {
            UnitSystem.Centimetres => "Show lengths in centimetres",
            UnitSystem.Millimetres => "Show lengths in millimetres",
            UnitSystem.FeetInches => "Show lengths in feet and inches",
            UnitSystem.Inches => "Show lengths in inches",
            _ => "Show lengths in metres",
        });
    }

    // ── Workspace: what each stage and view shows ───────────────────────────

    /// <summary>Study swaps the library for the brief and the properties for the checks.</summary>
    public bool IsStudy => Stage == Stage.Study;

    /// <summary>Render swaps the properties for the render settings.</summary>
    public bool IsRender => Stage == Stage.Render;

    public bool ShowsLibrary => !IsStudy;

    public bool ShowsInspector => Stage is not (Stage.Study or Stage.Render);

    public bool ShowsSchemeBar => Stage is Stage.Refine or Stage.Render;

    /// <summary>The study layers draw on the plan, so their bar goes with it.</summary>
    public bool ShowsLayerBar => IsStudy && ShowsPlan;

    public bool ShowsPlan => ViewMode != ViewMode.Model;

    public bool ShowsModel => ViewMode != ViewMode.Plan;

    /// <summary>Outside Study, the status bar counts the checks to fix or review, as a way back to them.</summary>
    public bool ShowsChecksStatus => !IsStudy && Issues.Any(i => i.Severity is Severity.Fix or Severity.Review);

    /// <summary>An empty site invites the first room, until a tool or another stage takes over.</summary>
    public bool ShowsEmptyState => Committed.Walls.Length == 0 && Stage == Stage.Construct && ShowsPlan && Tool == Tool.Select;

    public bool HasSection => Document.Section is not null;

    public bool HasToast => Toast is not null;

    public bool HasToastAction => Toast?.ActionLabel is not null;

    // ── Document ────────────────────────────────────────────────────────────

    public void Preview(Project doc)
    {
        if (ReferenceEquals(doc, Document))
        {
            return;
        }
        Document = doc;
        DocumentChanged?.Invoke();
        OnPropertyChanged(nameof(HasSection));
    }

    public void CancelPreview() => Preview(_history.Current);

    /// <summary>Commits a document as one undoable step. Wall and opening edits are normalized here.</summary>
    public void Commit(Project doc, string label)
    {
        var current = _history.Current;
        if (!doc.Walls.Equals(current.Walls) || !doc.Openings.Equals(current.Openings))
        {
            doc = WallGraph.Normalize(doc);
        }
        if (_history.Commit(doc, label))
        {
            AfterHistoryChange();
            ScheduleSave();
        }
        else
        {
            Preview(current);
        }
    }

    [RelayCommand]
    private void Undo()
    {
        var label = _history.Undo();
        if (label is not null)
        {
            AfterHistoryChange();
            ScheduleSave();
            ShowToast($"Undid {label}", "Redo", () => Redo());
        }
    }

    [RelayCommand]
    private void Redo()
    {
        var label = _history.Redo();
        if (label is not null)
        {
            AfterHistoryChange();
            ScheduleSave();
            ShowToast($"Redid {label}", "Undo", () => Undo());
        }
    }

    private void AfterHistoryChange()
    {
        // Always notify: committing the previewed document keeps the same reference, and listeners still need the commit.
        Document = _history.Current;
        DocumentChanged?.Invoke();
        OnPropertyChanged(nameof(UnitLabel));
        if (Selection is { } s && !Exists(Document, s))
        {
            Selection = null;
        }
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTip));
        OnPropertyChanged(nameof(RedoTip));
        OnPropertyChanged(nameof(SchemeName));
        OnPropertyChanged(nameof(ProjectName));
        OnPropertyChanged(nameof(HasSection));
        OnPropertyChanged(nameof(ShowsChecksStatus));
        OnPropertyChanged(nameof(ShowsEmptyState));
        OnPropertyChanged(nameof(WallFixCaption));
        SyncTestFits();
        if (Tool == Tool.Select)
        {
            // The Refine hint depends on the plan: no exterior window, no sun to drag.
            Hint = HintFor(Stage, Tool);
        }
    }

    private static bool Exists(Project p, Selection s) => s.Kind switch
    {
        EntityKind.Item => p.FindItem(s.Id) is not null,
        EntityKind.Wall => p.FindWall(s.Id) is not null,
        EntityKind.Opening => p.FindOpening(s.Id) is not null,
        EntityKind.Room => p.FindRoom(s.Id) is not null,
        EntityKind.Column => p.FindColumn(s.Id) is not null,
        EntityKind.Stair => p.FindStair(s.Id) is not null,
        _ => false,
    };

    /// <summary>Replaces the whole project (open sample, new project): history starts over.</summary>
    public void Load(Project project)
    {
        _history.Reset(project);
        Selection = null;
        AfterHistoryChange();
        ScheduleSave();
    }

    // ── Saving ──────────────────────────────────────────────────────────────

    private void ScheduleSave()
    {
        SaveState = SaveState.Unsaved;
        _ = _store.SaveSoonAsync(_history.Current, state => SaveState = state);
    }

    [RelayCommand]
    private void RetrySave() => ScheduleSave();

    partial void OnSaveStateChanged(SaveState value) => OnPropertyChanged(nameof(SaveText));

    // ── Stage, tool, view ───────────────────────────────────────────────────

    /// <summary>
    /// The view each stage shows, remembered per stage while the app runs: the plan to construct, the
    /// 3D model to furnish, refine and render.
    /// </summary>
    private readonly Dictionary<Stage, ViewMode> _stageViews = new()
    {
        [Stage.Construct] = ViewMode.Plan,
        [Stage.Study] = ViewMode.Plan,
        [Stage.Furnish] = ViewMode.Model,
        [Stage.Refine] = ViewMode.Model,
        [Stage.Render] = ViewMode.Model,
    };

    partial void OnStageChanged(Stage oldValue, Stage newValue)
    {
        _stageViews[oldValue] = ViewMode;
        Tool = Tool.Select;
        PlacingCatalogId = null;
        PaintMaterialId = null;
        FocusedIssue = null;
        var view = _stageViews[newValue];
        ViewMode = newValue == Stage.Render && view == ViewMode.Plan ? ViewMode.Model : view;
        Hint = HintFor(newValue, Tool);
    }

    partial void OnToolChanged(Tool value)
    {
        if (value != Tool.Place)
        {
            PlacingCatalogId = null;
        }
        if (value != Tool.Paint)
        {
            PaintMaterialId = null;
        }
        Hint = HintFor(Stage, value);
    }

    [RelayCommand]
    private void SetStage(string stage) => Stage = Enum.Parse<Stage>(stage);

    [RelayCommand]
    private void SetTool(string tool) => Tool = Enum.Parse<Tool>(tool);

    [RelayCommand]
    private void SetViewMode(string mode) => ViewMode = Enum.Parse<ViewMode>(mode);

    public void StartPlacing(string catalogId)
    {
        Tool = Tool.Place;
        PlacingCatalogId = catalogId;
        Selection = null;
        Hint = $"Click to place the {Furniture.Get(catalogId).Name.ToLowerInvariant()} · Shift keeps placing · Esc stops";
    }

    /// <summary>Puts back the stage and tool's own hint after a mode that set its own (walking).</summary>
    public void ResetHint() => Hint = HintFor(Stage, Tool);

    /// <summary>Raised to show the project's section in the 3D view; the page owns the views.</summary>
    public event Action? SectionRequested;

    public void RequestSection()
    {
        if (Committed.Section is not null)
        {
            SectionRequested?.Invoke();
        }
    }

    public void StartPainting(string materialId)
    {
        Tool = Tool.Paint;
        PaintMaterialId = materialId;
        Hint = $"Click a floor, a wall or a piece of furniture to apply {Materials.Get(materialId).Name} · Esc stops";
    }

    private string HintFor(Stage stage, Tool tool) => tool switch
    {
        Tool.Wall => "Click to start a wall, click again for each corner · type a length + Enter · click the start to close · Esc ends",
        Tool.Room => "Drag to draw a rectangular room",
        Tool.Door or Tool.Window or Tool.Passage => $"Hover a wall and click to add a {tool.ToString().ToLowerInvariant()}",
        Tool.Column => "Click to place a column · Shift keeps placing · Alt places off the grid",
        Tool.Stair => "Click to place the foot of a stair · R turns it · drag its top handle to set the length",
        Tool.Section => "Drag across the plan to cut a section · it looks to the right of the way you drag · Esc ends",
        Tool.Paint => "Pick a material in the library, then click a surface",
        _ => stage switch
        {
            Stage.Construct => "Draw walls (W) or a room (R), then columns (K), stairs (T) and a section (X) · select a wall to set its exact length",
            Stage.Study => "Set the brief and what each room is for · click an issue to find it · move a piece and the plan re-checks",
            Stage.Furnish => "Drag furniture from the library into the room · select a piece and drag its handles to resize",
            Stage.Refine when !Plan.Openings.Any(o => o.IsExterior && o.Opening.Kind == OpeningKind.Window) =>
                "Add windows to let the sun in · pick a material and click a surface",
            Stage.Refine => "Drag the sun along its arc to follow the light · pick a material and click a surface",
            _ => "Frame the shot in 3D, choose a quality and render",
        },
    };

    // ── Selection operations ────────────────────────────────────────────────

    public Item? SelectedItem => Selection is { Kind: EntityKind.Item } s ? Document.FindItem(s.Id) : null;

    [RelayCommand]
    private void DeleteSelection()
    {
        if (Selection is not { } s)
        {
            return;
        }
        var name = NameOf(s);
        var (doc, label) = s.Kind switch
        {
            EntityKind.Item => (Edits.DeleteItem(Committed, s.Id), $"Delete {NameOf(s)}"),
            EntityKind.Wall => (Edits.DeleteWall(Committed, s.Id), "Delete wall"),
            EntityKind.Opening => (Edits.DeleteOpening(Committed, s.Id), $"Delete {NameOf(s).ToLowerInvariant()}"),
            EntityKind.Room => (Edits.DeleteRoom(Committed, s.Id), $"Delete {NameOf(s)}"),
            EntityKind.Column => (Edits.DeleteColumn(Committed, s.Id), "Delete column"),
            EntityKind.Stair => (Edits.DeleteStair(Committed, s.Id), "Delete stair"),
            _ => (Committed, ""),
        };
        Selection = null;
        Commit(doc, label);
        ShowToast($"Deleted {(s.Kind is EntityKind.Wall or EntityKind.Column or EntityKind.Stair ? name.ToLowerInvariant() : name)}", "Undo", () => Undo());
    }

    [RelayCommand]
    private void DuplicateSelection()
    {
        if (Selection is { Kind: EntityKind.Item } s && Committed.FindItem(s.Id) is not null)
        {
            var (doc, copy) = Edits.DuplicateItem(Committed, s.Id);
            Commit(doc, $"Duplicate {NameOf(s)}");
            Selection = new Selection(EntityKind.Item, copy.Id);
        }
    }

    [RelayCommand]
    private void RotateSelection()
    {
        if (Selection is { Kind: EntityKind.Item } s)
        {
            Commit(Edits.RotateItem(Committed, s.Id, 90), $"Rotate {NameOf(s)}");
        }
        else if (Selection is { Kind: EntityKind.Opening } o && Committed.FindOpening(o.Id) is { } op)
        {
            // Cycle the side/hand combinations the way you'd flip a door on a drawing; a door with no hand only changes side.
            var next = !DoorGeometry.HasHand(op) ? op with { SwingToNormalSide = !op.SwingToNormalSide } : (op.SwingToNormalSide, op.HingeAtEnd) switch
            {
                (false, false) => op with { HingeAtEnd = true },
                (false, true) => op with { SwingToNormalSide = true },
                (true, true) => op with { HingeAtEnd = false },
                _ => op with { SwingToNormalSide = false },
            };
            Commit(Committed.ReplaceOpening(next), "Flip door");
        }
        else if (Selection is { Kind: EntityKind.Column } c && Committed.FindColumn(c.Id) is { } column)
        {
            Commit(Committed.ReplaceColumn(column with { Rotation = Snapper.NormalizeDegrees(column.Rotation + 90) }), "Rotate column");
        }
        else if (Selection is { Kind: EntityKind.Stair } st && Committed.FindStair(st.Id) is { } stair)
        {
            // A stair turns about its foot, so the first step stays where it was placed.
            var turned = stair with { Rotation = Snapper.NormalizeDegrees(stair.Rotation + 90) };
            Commit(Committed.ReplaceStair(turned with { Position = stair.Start + turned.Travel * (stair.Length / 2) }), "Rotate stair");
        }
    }

    public void Nudge(Vec2 delta)
    {
        if (Selection is { Kind: EntityKind.Item } s && Committed.FindItem(s.Id) is { } item)
        {
            Commit(Committed.ReplaceItem(item with { Position = item.Position + delta }), $"Nudge {NameOf(s)}");
        }
        else if (Selection is { Kind: EntityKind.Wall } w)
        {
            Commit(Edits.MoveWall(Committed, w.Id, delta), "Nudge wall");
        }
        else if (Selection is { Kind: EntityKind.Column } c && Committed.FindColumn(c.Id) is { } column)
        {
            Commit(Committed.ReplaceColumn(column with { Position = column.Position + delta }), "Nudge column");
        }
        else if (Selection is { Kind: EntityKind.Stair } st && Committed.FindStair(st.Id) is { } stair)
        {
            Commit(Committed.ReplaceStair(stair with { Position = stair.Position + delta }), "Nudge stair");
        }
    }

    public string NameOf(Selection s) => s.Kind switch
    {
        EntityKind.Item => Document.FindItem(s.Id) is { } i ? Furniture.Find(i.CatalogId)?.Name ?? "Item" : "Item",
        EntityKind.Wall => "Wall",
        EntityKind.Opening => Document.FindOpening(s.Id)?.DisplayName ?? "Opening",
        EntityKind.Room => Document.FindRoom(s.Id)?.Name ?? "Room",
        EntityKind.Column => Document.FindColumn(s.Id) is { Round: true } ? "Round column" : "Column",
        EntityKind.Stair => "Stair",
        _ => "",
    };

    // ── Study ───────────────────────────────────────────────────────────────

    public void SetBrief(Func<Brief, Brief> change, string label) =>
        Commit(Committed with { Brief = change(Committed.Brief) }, label);

    public void SetRoomUses(string roomId, RoomUses uses)
    {
        if (Committed.FindRoom(roomId) is { } room && room.Uses != uses)
        {
            Commit(Committed.ReplaceRoom(room with { Uses = uses }), $"Set {room.Name} use");
        }
    }

    /// <summary>Sets a rectangular room's clear width or depth; when it can't, says why and leaves the plan as it is.</summary>
    public void ResizeRoom(string roomId, RoomAxis axis, double size)
    {
        var (doc, problem) = Parametric.ResizeRoom(Committed, roomId, axis, size);
        if (problem is not null)
        {
            ShowToast(problem, null, null);
        }
        else if (!ReferenceEquals(doc, Committed))
        {
            var name = Committed.FindRoom(roomId)?.Name ?? "room";
            Commit(doc, $"Set {name} {(axis == RoomAxis.Width ? "width" : "depth")}");
        }
    }

    /// <summary>Selects what an issue is about and asks the plan to show it.</summary>
    public void Locate(Issue issue)
    {
        FocusedIssue = issue;
        foreach (var id in issue.Related)
        {
            Selection? s = Document.FindItem(id) is not null ? new Selection(EntityKind.Item, id)
                : Document.FindOpening(id) is not null ? new Selection(EntityKind.Opening, id)
                : Document.FindStair(id) is not null ? new Selection(EntityKind.Stair, id)
                : Document.FindColumn(id) is not null ? new Selection(EntityKind.Column, id)
                : Document.FindRoom(id) is not null ? new Selection(EntityKind.Room, id)
                : null;
            if (s is not null)
            {
                Selection = s;
                break;
            }
        }
        LocateRequested?.Invoke(issue);
    }

    // ── Test fits ───────────────────────────────────────────────────────────

    private (Project Project, IReadOnlyList<TestFitOption> Options)? _fits;
    private CancellationTokenSource? _fitRun;
    private Project? _fitRunFor;
    private int _fitSeed;

    /// <summary>Generated layouts for the committed document; empty once it changes (undo brings them back).</summary>
    [ObservableProperty] public partial IReadOnlyList<TestFitOption> TestFits { get; set; } = [];

    /// <summary>True from Generate until the options arrive or the run is dropped.</summary>
    [ObservableProperty] public partial bool IsTestingFits { get; set; }

    /// <summary>True once a run has taken long enough to say so ("Testing layouts…").</summary>
    [ObservableProperty] public partial bool ShowTestingFits { get; set; }

    /// <summary>True when the last run found nothing at least as good as the current layout.</summary>
    [ObservableProperty] public partial bool NoBetterFit { get; set; }

    /// <summary>The option shown on the plan while its card is hovered or focused.</summary>
    [ObservableProperty] public partial TestFitOption? PreviewedFit { get; set; }

    /// <summary>The figures the cards compare against: the committed layout.</summary>
    public TestFitFigures CurrentFigures => TestFit.Measure(Committed);

    /// <summary>
    /// Generates test fits for the committed document in the background. Each run uses a new seed, so
    /// "Try again" gives other arrangements. Editing while it runs drops the run.
    /// </summary>
    public async Task GenerateTestFitsAsync()
    {
        if (IsTestingFits)
        {
            return;
        }
        var project = Committed;
        var seed = ++_fitSeed;
        var run = new CancellationTokenSource();
        (_fitRun, _fitRunFor) = (run, project);
        IsTestingFits = true;
        NoBetterFit = false;
        var browser = OperatingSystem.IsBrowser();
        if (browser)
        {
            // WebAssembly runs the work on the UI thread: say so first, and let it paint.
            ShowTestingFits = true;
            await Task.Delay(60);
        }
        var work = Task.Run(() => TestFit.Generate(project, seed, run.Token), run.Token);
        try
        {
            if (!browser && await Task.WhenAny(work, Task.Delay(150)) != work)
            {
                ShowTestingFits = true;
            }
            var options = await work;
            if (ReferenceEquals(project, Committed))
            {
                _fits = (project, options);
                TestFits = options;
                NoBetterFit = options.Count == 0;
            }
        }
        catch (OperationCanceledException)
        {
            // Dropped by an edit: the options would describe a layout that no longer exists.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            ShowToast("Couldn't test layouts", "Try again", () => _ = GenerateTestFitsAsync());
        }
        finally
        {
            if (_fitRun == run)
            {
                (_fitRun, _fitRunFor) = (null, null);
                IsTestingFits = false;
                ShowTestingFits = false;
            }
            run.Dispose();
        }
    }

    /// <summary>Shows an option on the plan and in 3D without committing it; null puts the committed layout back.</summary>
    public void PreviewTestFit(TestFitOption? option)
    {
        if (option is null)
        {
            if (PreviewedFit is not null)
            {
                PreviewedFit = null;
                Hint = HintFor(Stage, Tool);
                CancelPreview();
            }
            return;
        }
        if (_fits?.Project is { } p && ReferenceEquals(p, Committed) && TestFits.Contains(option))
        {
            PreviewedFit = option;
            Hint = $"Previewing test fit {option.Letter} · {Pieces(option.Moved.Count)} moved · Use this layout keeps it";
            Preview(option.Project);
        }
    }

    public void ApplyTestFit(TestFitOption option)
    {
        if (_fits?.Project is not { } p || !ReferenceEquals(p, Committed) || !TestFits.Contains(option))
        {
            return;
        }
        PreviewedFit = null;
        Hint = HintFor(Stage, Tool);
        Selection = null;
        Commit(option.Project, $"Apply test fit {option.Letter}");
        ShowToast($"Applied test fit {option.Letter} · {Pieces(option.Moved.Count)} moved", "Undo", () => Undo());
    }

    private static string Pieces(int n) => n == 1 ? "1 piece" : $"{n} pieces";

    private void SyncTestFits()
    {
        if (_fitRun is { } run && !ReferenceEquals(_fitRunFor, Committed))
        {
            run.Cancel();
            (_fitRun, _fitRunFor) = (null, null);
            IsTestingFits = false;
            ShowTestingFits = false;
        }
        var current = _fits is { } f && ReferenceEquals(f.Project, Committed);
        TestFits = current ? _fits!.Value.Options : [];
        NoBetterFit = current && TestFits.Count == 0;
        if (PreviewedFit is not null && !TestFits.Contains(PreviewedFit))
        {
            PreviewedFit = null;
        }
        OnPropertyChanged(nameof(CurrentFigures));
    }

    // ── Schemes ─────────────────────────────────────────────────────────────

    public void ActivateScheme(string schemeId)
    {
        if (Committed.ActiveSchemeId != schemeId)
        {
            Commit(Committed with { ActiveSchemeId = schemeId }, "Switch scheme");
        }
    }

    [RelayCommand]
    private void DuplicateScheme()
    {
        Commit(Edits.DuplicateScheme(Committed), "Duplicate scheme");
        ShowToast($"{SchemeName} created from the previous scheme · layout is shared", null, null);
    }

    /// <summary>
    /// Puts the active scheme on an interior style. Picking the style it already follows resets the
    /// finishes picked since; with none to reset, nothing changes.
    /// </summary>
    public void ApplyStyle(string styleId)
    {
        var style = InteriorStyles.Find(styleId);
        var scheme = Committed.ActiveScheme;
        if (style is null || (scheme.Style == style.Id && scheme.Finishes.IsEmpty))
        {
            return;
        }
        var reset = scheme.Style == style.Id;
        var count = scheme.Finishes.Count;
        Commit(Edits.ApplyStyle(Committed, style.Id), reset ? $"Reset to {style.Name}" : $"Apply {style.Name}");
        ShowToast(reset ? $"Back to {style.Name}: {count} finish{(count == 1 ? "" : "es")} picked by hand cleared" : $"{style.Name} on this scheme",
            "Undo", () => UndoCommand.Execute(null));
    }

    // ── Fix walls ───────────────────────────────────────────────────────────

    private WallFixResult? _wallFix;
    private (ImmutableArray<Wall> Walls, ImmutableArray<Opening> Openings) _wallFixFor;

    /// <summary>What Fix walls would do to the committed plan, worked out once per change of walls or openings. Its project is never committed.</summary>
    public WallFixResult WallFixPreview
    {
        get
        {
            var c = Committed;
            if (_wallFix is null || _wallFixFor.Walls != c.Walls || _wallFixFor.Openings != c.Openings)
            {
                _wallFix = WallFix.Fix(c);
                _wallFixFor = (c.Walls, c.Openings);
            }
            return _wallFix;
        }
    }

    /// <summary>The Fix walls caption: "2 gaps and 1 overlap to fix", or that every end is joined.</summary>
    public string WallFixCaption => WallFixPreview.Pending;

    /// <summary>Raised with the marks to ring on the plan, and whether they pulse and fade (after a fix) or stay (a preview).</summary>
    public event Action<IReadOnlyList<WallFixMark>, bool>? WallFixMarksShown;

    /// <summary>Rings what Fix walls would change while its button is hovered or focused; false clears them.</summary>
    public void PreviewWallFix(bool show) => WallFixMarksShown?.Invoke(show ? WallFixPreview.Marks : [], false);

    [RelayCommand]
    private void FixWalls()
    {
        var fix = WallFix.Fix(Committed);
        if (!fix.Changed)
        {
            ShowToast("Every wall end is already joined, with nothing overlapping", null, null);
            return;
        }
        Commit(fix.Project, "Fix walls");
        ShowToast($"Fixed walls: {fix.Done}", "Undo", () => UndoCommand.Execute(null));
        WallFixMarksShown?.Invoke(fix.Marks, true);
    }

    // ── Toasts ──────────────────────────────────────────────────────────────

    public void ShowToast(string message, string? actionLabel, Action? action) =>
        Toast = new Toast(message, actionLabel, action, ++_toastIds);

    [RelayCommand]
    private void RunToastAction()
    {
        var action = Toast?.Action;
        Toast = null;
        action?.Invoke();
    }

    [RelayCommand]
    private void DismissToast() => Toast = null;
}
