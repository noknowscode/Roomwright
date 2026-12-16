using Microsoft.UI.Input;
using Roomwright.Core.Analysis;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Scene;
using Roomwright.Presentation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Roomwright.Canvas;

/// <summary>
/// The 2D plan: owns the plan camera and turns pointer and key input into tool gestures. Gestures
/// preview the document on every move and commit once on release, so undo sees whole actions.
/// </summary>
public sealed partial class PlanView : UserControl
{
    private const double PickPixels = 7;

    private readonly PlanSurface _surface = new();
    private EditorViewModel? _vm;
    private PlanCamera _camera = new(new Vec2(0, 0), 60, 800, 600);
    /// <summary>True until the user pans or zooms: until then the camera refits whenever the view resizes.</summary>
    private bool _followLayout = true;
    private PlanOverlay _overlay = PlanOverlay.Empty;
    private Selection? _hover;
    private Gesture? _gesture;
    private Point _lastPointer;
    private readonly List<Vec2> _chain = [];
    private string _typed = "";
    private Vec2 _cursorWorld;
    private DispatcherTimer? _cameraAnimation;
    private DispatcherTimer? _pulseAnimation;
    /// <summary>The located issue's markup opacity: 1 at rest, dipping once to 0.4 after the camera arrives.</summary>
    private double _pulse = 1;
    private WallFixMarkup? _wallFix;
    private DispatcherTimer? _wallFixAnimation;

    public PlanView()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        AllowDrop = true;
        var host = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        host.Children.Add(_surface);
        Content = host;
        AutomationProperties.SetName(this, "Floor plan");

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += (_, _) => CancelGesture();
        PointerCaptureLost += (_, _) => { if (_gesture is not null) EndGesture(commit: true); };
        PointerExited += (_, _) => { if (_gesture is null) { _hover = null; _overlay = PlanOverlay.Empty; Redraw(); } };
        PointerWheelChanged += OnWheel;
        DoubleTapped += (_, _) => EndChain();
        SizeChanged += (_, e) =>
        {
            _camera = _camera with { Width = e.NewSize.Width, Height = e.NewSize.Height };
            if (e.NewSize.Width > 10 && _pendingLocate is { } issue)
            {
                // The plan just appeared to show an issue: go to it, not to the whole drawing.
                _fitPending = null;
                _pendingLocate = null;
                Locate(issue);
            }
            else if (e.NewSize.Width > 10 && _fitPending is { } animate)
            {
                _fitPending = null;
                FrameAll(animate);
            }
            else if (_followLayout && e.NewSize.Width > 10)
            {
                FrameAll(animate: false);
            }
            Redraw();
        };
        DragOver += OnDragOver;
        DragLeave += (_, _) => { _overlay = PlanOverlay.Empty; Redraw(); };
        Drop += OnDrop;
        ActualThemeChanged += (_, _) => Redraw();
        CanvasTheme.FontsLoaded += Redraw;
    }

    /// <summary>Screen bounds of the selection (for the floating toolbar), or null when nothing is selected.</summary>
    public event Action<Rect?>? SelectionBoundsChanged;

    public static string? DraggingCatalogId { get; set; }

    private bool? _fitPending;

    /// <summary>Fits the drawing once the view has its new size (after a Plan / Split / 3D switch).</summary>
    public void RequestFit(bool animate) => _fitPending = animate;

    public void Attach(EditorViewModel vm)
    {
        _vm = vm;
        vm.DocumentChanged += Redraw;
        vm.WallFixMarksShown += ShowWallFix;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EditorViewModel.Tool))
            {
                _chain.Clear();
                _typed = "";
                _overlay = PlanOverlay.Empty;
                UpdateCursor();
            }
            if (e.PropertyName is nameof(EditorViewModel.Selection) or nameof(EditorViewModel.Stage) or nameof(EditorViewModel.Tool)
                or nameof(EditorViewModel.Layers) or nameof(EditorViewModel.FocusedIssue))
            {
                Redraw();
            }
        };
        Redraw();
    }

    private EditorViewModel Vm => _vm!;

    private double Tolerance => PickPixels / _camera.Scale;

    private double GridStep => _camera.Scale >= 120 ? 0.05 : 0.1;

    // ── Camera ─────────────────────────────────────────────────────────────

    public void FrameAll(bool animate)
    {
        // The camera carries the size from the last SizeChanged; ActualWidth can still be the old one then.
        if (_vm is null || _camera.Width < 10)
        {
            return;
        }
        var doc = Vm.Document;
        var pts = doc.Walls.SelectMany(w => new[] { w.A, w.B }).Concat(doc.Items.Select(i => i.Position)).ToArray();
        var bounds = pts.Length == 0 ? (-3.0, -3.0, 3.0, 3.0) : Polygon.Bounds(pts);
        var target = PlanCamera.Fit((bounds.Item1 - 0.8, bounds.Item2 - 0.8, bounds.Item3 + 0.8, bounds.Item4 + 0.8), _camera.Width, _camera.Height);
        _followLayout = true;
        AnimateCamera(target, animate);
    }

    private void AnimateCamera(PlanCamera target, bool animate, Action? done = null)
    {
        _cameraAnimation?.Stop();
        if (!animate || Vm.ReduceMotion)
        {
            _camera = target;
            Redraw();
            done?.Invoke();
            return;
        }
        var from = _camera;
        _cameraAnimation = Motion.Animate(Motion.CameraMs, Motion.EaseInOut, t =>
        {
            _camera = target with
            {
                Center = Vec2.Lerp(from.Center, target.Center, t),
                Scale = from.Scale * Math.Pow(target.Scale / from.Scale, t),
            };
            Redraw();
        }, done);
    }

    private Issue? _pendingLocate;

    /// <summary>Brings an issue to the middle of the plan, closing in if the drawing is too small to read it, then pulses its markup once.</summary>
    public void Locate(Issue issue)
    {
        if (_camera.Width < 10 || _fitPending is not null)
        {
            // The plan is still opening: locate once it has its size.
            _pendingLocate = issue;
            return;
        }
        _followLayout = false;
        _pulseAnimation?.Stop();
        _pulse = 1;
        var target = _camera with { Center = issue.At, Scale = Math.Max(_camera.Scale, 70) };
        AnimateCamera(target, animate: true, done: Pulse);
    }

    private void Pulse()
    {
        if (Vm.ReduceMotion)
        {
            return;
        }
        _pulseAnimation = Motion.Animate(600, t => t, t =>
        {
            _pulse = 1 - 0.6 * Math.Sin(Math.PI * t);
            Redraw();
        });
    }

    /// <summary>
    /// Rings Fix walls' spots. A preview stays until cleared; after a fix the rings pulse once, hold, then fade,
    /// 1.6 s in all (with reduced motion they hold still and then go), and previews wait until they have.
    /// </summary>
    private void ShowWallFix(IReadOnlyList<WallFixMark> marks, bool fade)
    {
        if (!fade && _wallFixAnimation is not null)
        {
            return; // the click that fixed also moves focus and hover: let the fix's rings play out
        }
        _wallFixAnimation?.Stop();
        _wallFixAnimation = null;
        _wallFix = marks.Count == 0 ? null : new WallFixMarkup(marks, 1, 1);
        Redraw();
        if (!fade || _wallFix is null)
        {
            return;
        }
        var reduce = Vm.ReduceMotion;
        _wallFixAnimation = Motion.Animate(1600, t => t, t =>
        {
            if (reduce || _wallFix is null)
            {
                return;
            }
            var pulse = t < 0.35 ? 1 - 0.6 * Math.Sin(Math.PI * t / 0.35) : 1;
            var alpha = t < 0.6 ? 1 : 1 - (t - 0.6) / 0.4;
            _wallFix = _wallFix with { Pulse = pulse, Alpha = alpha };
            Redraw();
        }, () =>
        {
            _wallFix = null;
            _wallFixAnimation = null;
            Redraw();
        });
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(this);
        var delta = p.Properties.MouseWheelDelta;
        _cameraAnimation?.Stop();
        _followLayout = false;
        _camera = _camera.ZoomAbout(p.Position.X, p.Position.Y, Math.Pow(1.0015, delta));
        Redraw();
        e.Handled = true;
    }

    // ── Frame ──────────────────────────────────────────────────────────────

    public void Redraw()
    {
        if (_vm is null)
        {
            return;
        }
        // Study draws its analysis of the document on screen, so a drag re-checks as it moves.
        var study = Vm.Stage == Stage.Study
            ? new StudyMarkup(Study.For(Vm.Document), Checks.For(Vm.Document), Vm.Layers, Vm.FocusedIssue, _pulse)
            : null;
        var frame = new PlanFrame(Vm.Document, Vm.Plan, Vm.Stage, Vm.Tool, Vm.Selection, _hover, _camera, _overlay, CanvasTheme.Current(ActualTheme == ElementTheme.Dark), study, _wallFix);
        _surface.Show(frame);
        SelectionBoundsChanged?.Invoke(SelectionBounds());
    }

    private Rect? SelectionBounds()
    {
        if (Vm.Selection is not { } s || _gesture is not null)
        {
            return null;
        }
        Vec2[]? pts = s.Kind switch
        {
            EntityKind.Item => Vm.Document.FindItem(s.Id)?.Footprint(),
            EntityKind.Wall => Vm.Plan.Footprints.TryGetValue(s.Id, out var q) ? q : null,
            EntityKind.Opening => Vm.Plan.Openings.FirstOrDefault(o => o.Opening.Id == s.Id) is { } os ? [os.Start, os.End] : null,
            EntityKind.Room => Vm.Plan.FindRoom(s.Id)?.Polygon,
            EntityKind.Column => Vm.Document.FindColumn(s.Id)?.Footprint(),
            EntityKind.Stair => Vm.Document.FindStair(s.Id)?.Footprint(),
            _ => null,
        };
        if (pts is null || pts.Length == 0)
        {
            return null;
        }
        var screen = pts.Select(_camera.ToScreen).ToArray();
        var minX = screen.Min(p => p.X);
        var minY = screen.Min(p => p.Y);
        return new Rect(minX, minY, screen.Max(p => p.X) - minX, screen.Max(p => p.Y) - minY);
    }

    private void UpdateCursor()
    {
        var shape = Vm.Tool switch
        {
            Tool.Wall or Tool.Room or Tool.Door or Tool.Window or Tool.Passage or Tool.Column or Tool.Stair or Tool.Section => InputSystemCursorShape.Cross,
            Tool.Paint or Tool.Place => InputSystemCursorShape.Hand,
            _ => InputSystemCursorShape.Arrow,
        };
        ProtectedCursor = InputSystemCursor.Create(shape);
    }

    // ── Hit testing ────────────────────────────────────────────────────────

    private enum HandleKind { None, Corner, Rotate, WallEnd, StairEnd }

    private (HandleKind Kind, int Index) HitHandle(Point screen)
    {
        bool Near(Windows.Foundation.Point p, SkiaSharp.SKPoint h) => Math.Abs(p.X - h.X) <= 8 && Math.Abs(p.Y - h.Y) <= 8;
        if (Vm.SelectedItem is { } item)
        {
            if (Near(screen, PlanPainter.RotateHandle(item, _camera).Handle))
            {
                return (HandleKind.Rotate, 0);
            }
            var corners = item.Footprint();
            for (var i = 0; i < 4; i++)
            {
                if (Near(screen, _camera.ToScreen(corners[i])))
                {
                    return (HandleKind.Corner, i);
                }
            }
        }
        if (Vm.Selection is { Kind: EntityKind.Stair } ss && Vm.Document.FindStair(ss.Id) is { } stair && Near(screen, _camera.ToScreen(stair.End)))
        {
            return (HandleKind.StairEnd, 0);
        }
        if (Vm.Selection is { Kind: EntityKind.Wall } s && Vm.Document.FindWall(s.Id) is { } w)
        {
            if (Near(screen, _camera.ToScreen(w.A)))
            {
                return (HandleKind.WallEnd, 0);
            }
            if (Near(screen, _camera.ToScreen(w.B)))
            {
                return (HandleKind.WallEnd, 1);
            }
        }
        return (HandleKind.None, 0);
    }

    private Selection? Pick(Vec2 p)
    {
        var doc = Vm.Document;
        var plan = Vm.Plan;
        var items = doc.Items.Select(i => (Item: i, Def: Furniture.Find(i.CatalogId))).Where(x => x.Def is not null).ToList();
        foreach (var pass in new[] { false, true })
        {
            foreach (var (item, def) in items.OrderByDescending(x => x.Item.Elevation + x.Item.Height))
            {
                if ((def!.Placement == Placement.Ceiling) == pass && Polygon.Contains(item.Footprint(), p))
                {
                    return new Selection(EntityKind.Item, item.Id);
                }
            }
        }
        foreach (var col in doc.Columns)
        {
            if (Polygon.Contains(col.Footprint(), p))
            {
                return new Selection(EntityKind.Column, col.Id);
            }
        }
        foreach (var st in doc.Stairs)
        {
            if (Polygon.Contains(st.Footprint(), p))
            {
                return new Selection(EntityKind.Stair, st.Id);
            }
        }
        foreach (var os in plan.Openings)
        {
            if (Segment.Distance(os.Start, os.End, p) <= os.Wall.Thickness / 2 + Tolerance)
            {
                return new Selection(EntityKind.Opening, os.Opening.Id);
            }
        }
        foreach (var w in doc.Walls)
        {
            if (Segment.Distance(w.A, w.B, p) <= w.Thickness / 2 + Tolerance * 0.5)
            {
                return new Selection(EntityKind.Wall, w.Id);
            }
        }
        return plan.RoomAt(p) is { } room ? new Selection(EntityKind.Room, room.Info.Id) : null;
    }

    private PaintTarget? PaintTargetAt(Vec2 p)
    {
        var hit = Pick(p);
        if (hit is { Kind: EntityKind.Item } i)
        {
            return new PaintTarget(PaintSurface.Item, i.Id);
        }
        if (hit is { Kind: EntityKind.Opening } o)
        {
            return new PaintTarget(PaintSurface.Opening, o.Id);
        }
        // Near a wall face (or on the wall itself): that room's walls. Otherwise the floor.
        var plan = Vm.Plan;
        WallFace? best = null;
        var bestDistance = 0.3;
        foreach (var f in plan.Faces)
        {
            if (f.RoomId is null)
            {
                continue;
            }
            var d = Segment.Distance(f.A, f.B, p);
            var side = Vec2.Dot(p - f.A, f.Normal);
            var wall = Vm.Document.FindWall(f.WallId);
            if (d < bestDistance && side > -(wall?.Thickness ?? 0.1) - 0.01)
            {
                best = f;
                bestDistance = d;
            }
        }
        if (best is { RoomId: { } roomId })
        {
            return new PaintTarget(PaintSurface.Walls, roomId);
        }
        return plan.RoomAt(p) is { } room ? new PaintTarget(PaintSurface.Floor, room.Info.Id) : null;
    }

    // ── Pointer ────────────────────────────────────────────────────────────

    private static bool Has(PointerRoutedEventArgs e, VirtualKeyModifiers m) => (e.KeyModifiers & m) == m;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }
        Focus(FocusState.Pointer);
        _cameraAnimation?.Stop();
        var pt = e.GetCurrentPoint(this);
        var props = pt.Properties;
        _lastPointer = pt.Position;
        var world = _camera.ToWorld(pt.Position.X, pt.Position.Y);
        CapturePointer(e.Pointer);
        e.Handled = true;

        if (props.IsMiddleButtonPressed || props.IsRightButtonPressed)
        {
            _gesture = new PanGesture(this);
            return;
        }

        var shift = Has(e, VirtualKeyModifiers.Shift);
        switch (Vm.Tool)
        {
            case Tool.Wall:
                WallClick(world, shift);
                return;
            case Tool.Room:
                _gesture = new RoomGesture(this, SnapCorner(world, null, shift).Point);
                return;
            case Tool.Section:
                _gesture = new SectionGesture(this, SnapCorner(world, null, shift).Point);
                return;
            case Tool.Door or Tool.Window or Tool.Passage:
                PlaceOpening(world);
                return;
            case Tool.Place when Vm.PlacingCatalogId is { } catalogId:
                PlaceItem(catalogId, world, keepPlacing: shift);
                return;
            case Tool.Column:
                PlaceColumn(world, Has(e, VirtualKeyModifiers.Menu), keepPlacing: shift);
                return;
            case Tool.Stair:
                PlaceStair(world, Has(e, VirtualKeyModifiers.Menu), keepPlacing: shift);
                return;
            case Tool.Paint:
                ApplyPaint(world);
                return;
        }

        // Select tool.
        var (handle, index) = HitHandle(pt.Position);
        if (handle == HandleKind.Rotate && Vm.SelectedItem is { } ri)
        {
            _gesture = new RotateGesture(this, ri);
            return;
        }
        if (handle == HandleKind.Corner && Vm.SelectedItem is { } ci)
        {
            _gesture = new ResizeGesture(this, ci, index);
            return;
        }
        if (handle == HandleKind.StairEnd && Vm.Selection is { Kind: EntityKind.Stair } ses && Vm.Document.FindStair(ses.Id) is { } se)
        {
            _gesture = new StairLengthGesture(this, se);
            return;
        }
        if (handle == HandleKind.WallEnd && Vm.Selection is { Kind: EntityKind.Wall } ws && Vm.Document.FindWall(ws.Id) is { } wall)
        {
            _gesture = new VertexGesture(this, index == 0 ? wall.A : wall.B);
            return;
        }

        var hit = Pick(world);
        Vm.Selection = hit;
        _gesture = hit switch
        {
            { Kind: EntityKind.Item } h when Vm.Document.FindItem(h.Id) is { } item => new MoveItemGesture(this, item, world),
            { Kind: EntityKind.Wall } h when Vm.Document.FindWall(h.Id) is { } w => new MoveWallGesture(this, w, world),
            { Kind: EntityKind.Opening } h when Vm.Document.FindOpening(h.Id) is { } o => new MoveOpeningGesture(this, o),
            { Kind: EntityKind.Column } h when Vm.Document.FindColumn(h.Id) is { } col => new MoveStructureGesture(this, h, col.Position, world),
            { Kind: EntityKind.Stair } h when Vm.Document.FindStair(h.Id) is { } st => new MoveStructureGesture(this, h, st.Position, world),
            _ => new PanGesture(this),
        };
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }
        var pt = e.GetCurrentPoint(this);
        var world = _camera.ToWorld(pt.Position.X, pt.Position.Y);
        _cursorWorld = world;
        Vm.CursorText = $"X {Units.Dimension(world.X)}  Y {Units.Dimension(world.Y)} {Units.Suffix(Units.Display)}".TrimEnd();
        var alt = Has(e, VirtualKeyModifiers.Menu);
        var shift = Has(e, VirtualKeyModifiers.Shift);

        if (_gesture is not null)
        {
            _gesture.Move(pt.Position, world, alt, shift);
            _lastPointer = pt.Position;
            Redraw();
            return;
        }

        UpdateHover(world, alt, shift);
        _lastPointer = pt.Position;
    }

    private void UpdateHover(Vec2 world, bool alt, bool shift)
    {
        _hover = null;
        switch (Vm.Tool)
        {
            case Tool.Wall:
                _overlay = WallPreview(world, alt, shift);
                break;
            case Tool.Room or Tool.Section:
            {
                var snap = SnapCorner(world, null, shift, alt);
                _overlay = new PlanOverlay { Snap = Marker(snap), Guides = snap.Guides };
                break;
            }
            case Tool.Door or Tool.Window or Tool.Passage:
                _overlay = OpeningPreview(world);
                break;
            case Tool.Place when Vm.PlacingCatalogId is { } id:
                _overlay = ItemPreview(id, world, alt);
                break;
            case Tool.Column:
                _overlay = new PlanOverlay { GhostColumn = GhostColumn(world, alt) };
                break;
            case Tool.Stair:
                _overlay = StairPreview(world, alt);
                break;
            case Tool.Paint:
            {
                var target = PaintTargetAt(world);
                _overlay = new PlanOverlay
                {
                    PaintTarget = target switch
                    {
                        { Surface: PaintSurface.Item } t => new Selection(EntityKind.Item, t.Id),
                        { Surface: PaintSurface.Floor or PaintSurface.Walls } t => new Selection(EntityKind.Room, t.Id),
                        { Surface: PaintSurface.Opening } t => new Selection(EntityKind.Opening, t.Id),
                        _ => null,
                    },
                    HoverWallFace = target is { Surface: PaintSurface.Walls } w ? w.Id : null,
                };
                if (target is { Surface: PaintSurface.Opening } op)
                {
                    _hover = new Selection(EntityKind.Opening, op.Id);
                }
                break;
            }
            default:
                _overlay = PlanOverlay.Empty;
                _hover = Pick(world);
                break;
        }
        Redraw();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        ReleasePointerCapture(e.Pointer);
        if (_gesture is not null)
        {
            EndGesture(commit: true);
        }
    }

    private void EndGesture(bool commit)
    {
        var g = _gesture;
        _gesture = null;
        if (g is null)
        {
            return;
        }
        if (commit)
        {
            g.Complete();
        }
        else
        {
            Vm.CancelPreview();
        }
        _overlay = PlanOverlay.Empty;
        Redraw();
    }

    public void CancelGesture() => EndGesture(commit: false);

    // ── Keys ───────────────────────────────────────────────────────────────

    /// <summary>Keys the plan handles before page shortcuts: typed lengths, Enter, Esc.</summary>
    public bool HandleKey(VirtualKey key, bool shift)
    {
        if (_vm is null)
        {
            return false;
        }
        if (_gesture is not null && key == VirtualKey.Escape)
        {
            CancelGesture();
            return true;
        }
        if (Vm.Tool == Tool.Wall && _chain.Count > 0)
        {
            var ch = KeyChar(key, shift);
            if (ch is not null)
            {
                _typed += ch;
                _overlay = WallPreview(_cursorWorld, false, false);
                Redraw();
                return true;
            }
            if (key == VirtualKey.Back && _typed.Length > 0)
            {
                _typed = _typed[..^1];
                _overlay = WallPreview(_cursorWorld, false, false);
                Redraw();
                return true;
            }
            if (key == VirtualKey.Enter)
            {
                if (_typed.Length > 0 && Units.TryParseLength(_typed, out var length))
                {
                    var last = _chain[^1];
                    var dir = (_lastSnap - last).Length > 1e-6 ? (_lastSnap - last).Normalized() : new Vec2(1, 0);
                    _typed = "";
                    WallClick(last + dir * length, false, typed: true);
                }
                else
                {
                    EndChain();
                }
                return true;
            }
            if (key == VirtualKey.Escape)
            {
                EndChain();
                return true;
            }
        }
        if (key == VirtualKey.R && Vm.Tool == Tool.Stair)
        {
            _ghostStairRotation = Snapper.NormalizeDegrees(_ghostStairRotation + 90);
            _overlay = StairPreview(_cursorWorld, false);
            Redraw();
            return true;
        }
        if (key == VirtualKey.Escape && Vm.Tool != Tool.Select)
        {
            Vm.Tool = Tool.Select;
            return true;
        }
        return false;
    }

    private static string? KeyChar(VirtualKey key, bool shift) => key switch
    {
        >= VirtualKey.Number0 and <= VirtualKey.Number9 when !shift => ((int)(key - VirtualKey.Number0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
        >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9 => ((int)(key - VirtualKey.NumberPad0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
        VirtualKey.Decimal or (VirtualKey)190 => ".",
        (VirtualKey)222 => shift ? "\"" : "'",
        VirtualKey.M => "m",
        VirtualKey.C => "c",
        _ => null,
    };

    // ── Walls ──────────────────────────────────────────────────────────────

    private Vec2 _lastSnap;

    private SnapResult SnapCorner(Vec2 world, Vec2? anchor, bool shift, bool alt = false)
    {
        if (alt)
        {
            return SnapResult.Free(world);
        }
        return Snapper.SnapPoint(world, anchor, Vm.Document.Walls, _chain, Vm.Snap, Tolerance * 1.4, GridStep, shift);
    }

    private static SnapMarker? Marker(SnapResult s) => s.Kind switch
    {
        SnapKind.Endpoint => new SnapMarker(s.Point, s.Kind, "Endpoint"),
        SnapKind.Midpoint => new SnapMarker(s.Point, s.Kind, "Midpoint"),
        SnapKind.OnWall => new SnapMarker(s.Point, s.Kind, "On wall"),
        SnapKind.Intersection => new SnapMarker(s.Point, s.Kind, "Intersection"),
        SnapKind.Angle when s.AngleDegrees is { } a => new SnapMarker(s.Point, s.Kind, Units.Angle(Math.Round(a))),
        SnapKind.Guide => new SnapMarker(s.Point, s.Kind, "Aligned"),
        SnapKind.Grid => new SnapMarker(s.Point, s.Kind, null),
        _ => new SnapMarker(s.Point, SnapKind.None, null),
    };

    private PlanOverlay WallPreview(Vec2 world, bool alt, bool shift)
    {
        var anchor = _chain.Count > 0 ? _chain[^1] : (Vec2?)null;
        var snap = SnapCorner(world, anchor, shift, alt);
        _lastSnap = snap.Point;
        if (anchor is not { } a)
        {
            return new PlanOverlay { Snap = Marker(snap), Guides = snap.Guides };
        }
        var end = snap.Point;
        if (_typed.Length > 0 && Units.TryParseLength(_typed, out var typedLength))
        {
            var dir = (end - a).Length > 1e-6 ? (end - a).Normalized() : new Vec2(1, 0);
            end = a + dir * typedLength;
        }
        var length = a.DistanceTo(end);
        var ghost = length >= WallGraph.MinWallLength
            ? ImmutableArray.Create(new Wall("ghost", a, end, Vm.Document.DefaultWallThickness, Vm.Document.DefaultWallHeight))
            : [];
        var angle = Math.Atan2(-(end.Y - a.Y), end.X - a.X) * 180 / Math.PI;
        return new PlanOverlay
        {
            GhostWalls = ghost,
            Guides = snap.Guides,
            Snap = Marker(snap) is { } m && m.Label is null && snap.Kind != SnapKind.Grid
                ? m with { Label = Units.Angle(Math.Round(Snapper.NormalizeDegrees(angle))) }
                : Marker(snap),
            Dims = length > 0.05 ? [new Dim(a, end, Vm.Document.DefaultWallThickness / 2 + 0.35, Units.Dimension(length), DimStyle.Live)] : [],
            TypedLength = _typed.Length > 0 ? _typed : null,
            TypedAt = end,
        };
    }

    private void WallClick(Vec2 world, bool shift, bool typed = false)
    {
        var point = typed ? world : SnapCorner(world, _chain.Count > 0 ? _chain[^1] : null, shift).Point;
        if (_chain.Count == 0)
        {
            _chain.Add(point);
            _overlay = WallPreview(world, false, shift);
            Redraw();
            return;
        }
        var last = _chain[^1];
        if (last.DistanceTo(point) < WallGraph.MinWallLength)
        {
            return;
        }
        var closes = _chain.Count >= 3 && point.DistanceTo(_chain[0]) < 1e-3;
        var roomsBefore = Vm.Plan.Rooms.Count;
        Vm.Commit(Edits.AddWallChain(Vm.Committed, [last, point], closed: false), "Draw wall");
        if (closes)
        {
            EndChain();
        }
        else
        {
            _chain.Add(point);
            _overlay = WallPreview(point, false, false);
        }
        if (Vm.Plan.Rooms.Count > roomsBefore)
        {
            var room = Vm.Plan.Rooms.OrderByDescending(r => r.Info.Id == Vm.Plan.Rooms[^1].Info.Id).First();
            Vm.ShowToast($"Room enclosed · {Units.Area(room.FloorArea)}", "Undo", () => Vm.UndoCommand.Execute(null));
            EndChain();
        }
        Redraw();
    }

    private void EndChain()
    {
        _chain.Clear();
        _typed = "";
        _overlay = Vm.Tool == Tool.Wall ? WallPreview(_cursorWorld, false, false) : PlanOverlay.Empty;
        Redraw();
    }

    // ── Openings, items, paint ─────────────────────────────────────────────

    private Opening? OpeningAt(Vec2 world, out Wall? wall)
    {
        wall = null;
        var kind = Vm.Tool switch { Tool.Door => OpeningKind.Door, Tool.Window => OpeningKind.Window, _ => OpeningKind.Passage };
        var template = Opening.CreateDefault(kind, "", 0);
        var hit = Snapper.SnapOpening(world, Vm.Document.Walls, template.Width, Math.Max(0.25, Tolerance * 2), Vm.Snap.Grid);
        if (hit is not { } h)
        {
            return null;
        }
        wall = h.Wall;
        // Doors swing into the room on the cursor's side.
        var side = Vec2.Dot(world - h.Wall.A, h.Wall.Normal) > 0;
        return template with { WallId = h.Wall.Id, Offset = h.Offset, SwingToNormalSide = side };
    }

    private static OpeningShape Shape(Opening o, Wall w) =>
        new(o, w, w.PointAt(o.Offset - o.Width / 2), w.PointAt(o.Offset + o.Width / 2), w.PointAt(o.Offset), false);

    private PlanOverlay OpeningPreview(Vec2 world)
    {
        if (OpeningAt(world, out var wall) is not { } o || wall is null)
        {
            return new PlanOverlay { Snap = new SnapMarker(world, SnapKind.None, null) };
        }
        var s0 = o.Offset - o.Width / 2;
        var s1 = o.Offset + o.Width / 2;
        var offset = -(wall.Thickness / 2 + 0.3);
        return new PlanOverlay
        {
            GhostOpening = Shape(o, wall),
            Dims =
            [
                new Dim(wall.A, wall.PointAt(s0), offset, Units.Dimension(s0), DimStyle.Live),
                new Dim(wall.PointAt(s1), wall.B, offset, Units.Dimension(wall.Length - s1), DimStyle.Live),
            ],
        };
    }

    private void PlaceOpening(Vec2 world)
    {
        if (OpeningAt(world, out _) is { } o)
        {
            Vm.Commit(Edits.AddOpening(Vm.Committed, o), $"Add {o.DisplayName.ToLowerInvariant()}");
            Vm.Selection = new Selection(EntityKind.Opening, o.Id);
            _overlay = OpeningPreview(world);
            Redraw();
        }
    }

    private (Item Item, ItemSnap? Snap) SnapNewItem(FurnitureDef def, Item item, bool alt)
    {
        if (alt || Vm.Plan.Rooms.Count == 0 && Vm.Document.Walls.Length == 0)
        {
            return (item with { Elevation = Edits.ElevationAt(Vm.Committed, item, def) }, null);
        }
        var snap = Snapper.SnapItem(item, def.HugsWall || def.Placement == Placement.Wall, PlanModel.For(Vm.Committed), Vm.Committed.Items.Where(i => i.Id != item.Id).ToList(), Vm.Snap, Math.Max(0.12, Tolerance * 2.5));
        var placed = snap.Item with { Elevation = Edits.ElevationAt(Vm.Committed, snap.Item, def) };
        return (placed, snap);
    }

    private PlanOverlay ItemOverlay(Item item, ItemSnap? snap, FurnitureDef def, string? label = null)
    {
        var conflict = def.Placement is Placement.Floor && Snapper.OverlapsWalls(item, PlanModel.For(Vm.Committed));
        var dims = Snapper.Clearances(item, PlanModel.For(Vm.Committed), 1.6)
            .Where(c => c.Distance > 0.015)
            .Select(c => new Dim(c.From, c.To, 0, Units.Dimension(c.Distance), DimStyle.Clearance))
            .ToImmutableArray();
        return new PlanOverlay
        {
            Guides = snap?.Guides ?? [],
            Dims = dims,
            GhostConflict = conflict,
            GhostLabel = conflict ? "Overlaps wall" : label ?? (snap?.Face is not null ? "Against wall" : null),
        };
    }

    private Item? _ghostItem;

    private PlanOverlay ItemPreview(string catalogId, Vec2 world, bool alt)
    {
        var def = Furniture.Get(catalogId);
        var rotation = _ghostItem?.CatalogId == catalogId ? _ghostItem.Rotation : 0;
        var (item, snap) = SnapNewItem(def, Edits.CreateItem(Vm.Committed, def, world, rotation) with { Id = "ghost" }, alt);
        _ghostItem = item;
        return ItemOverlay(item, snap, def) with { GhostItem = item };
    }

    private void PlaceItem(string catalogId, Vec2 world, bool keepPlacing)
    {
        var def = Furniture.Get(catalogId);
        var (item, _) = SnapNewItem(def, Edits.CreateItem(Vm.Committed, def, world, _ghostItem?.Rotation ?? 0), alt: false);
        Vm.Commit(Edits.AddItem(Vm.Committed, item), $"Place {def.Name}");
        if (!keepPlacing)
        {
            Vm.Tool = Tool.Select;
        }
        Vm.Selection = new Selection(EntityKind.Item, item.Id);
        _overlay = keepPlacing ? ItemPreview(catalogId, world, false) : PlanOverlay.Empty;
        Redraw();
    }

    // ── Structure ──────────────────────────────────────────────────────────

    private double _ghostStairRotation;

    /// <summary>Columns and stair feet land on the grid unless Alt is held or grid snapping is off.</summary>
    private Vec2 SnapToGrid(Vec2 world, bool alt) =>
        alt || !Vm.Snap.Grid ? world : new Vec2(Snapper.RoundTo(world.X, GridStep), Snapper.RoundTo(world.Y, GridStep));

    private Column GhostColumn(Vec2 world, bool alt) => Column.CreateDefault(SnapToGrid(world, alt)) with { Id = "ghost" };

    /// <summary>The click sets the foot of the flight; it climbs away from it along the current rotation.</summary>
    private Stair GhostStair(Vec2 world, bool alt)
    {
        var foot = SnapToGrid(world, alt);
        var stair = Edits.CreateStair(Vm.Committed, foot, _ghostStairRotation) with { Id = "ghost" };
        return stair with { Position = foot + stair.Travel * (stair.Length / 2) };
    }

    private PlanOverlay StairPreview(Vec2 world, bool alt)
    {
        var stair = GhostStair(world, alt);
        var fp = stair.Footprint();
        return new PlanOverlay
        {
            GhostStair = stair,
            Dims = [new Dim(fp[0], fp[3], 0.3, Units.Dimension(stair.Length), DimStyle.Live)],
        };
    }

    private void PlaceColumn(Vec2 world, bool alt, bool keepPlacing)
    {
        var column = Column.CreateDefault(SnapToGrid(world, alt));
        Vm.Commit(Edits.AddColumn(Vm.Committed, column), "Place column");
        AfterPlacing(new Selection(EntityKind.Column, column.Id), keepPlacing);
        _overlay = keepPlacing ? new PlanOverlay { GhostColumn = GhostColumn(world, alt) } : PlanOverlay.Empty;
        Redraw();
    }

    private void PlaceStair(Vec2 world, bool alt, bool keepPlacing)
    {
        var stair = GhostStair(world, alt) with { Id = Ids.New("s") };
        Vm.Commit(Edits.AddStair(Vm.Committed, stair), "Place stair");
        AfterPlacing(new Selection(EntityKind.Stair, stair.Id), keepPlacing);
        _overlay = keepPlacing ? StairPreview(world, alt) : PlanOverlay.Empty;
        Redraw();
    }

    private void AfterPlacing(Selection placed, bool keepPlacing)
    {
        if (!keepPlacing)
        {
            Vm.Tool = Tool.Select;
        }
        Vm.Selection = placed;
    }

    private void ApplyPaint(Vec2 world)
    {
        if (Vm.PaintMaterialId is not { } materialId)
        {
            Vm.ShowToast("Pick a material in the library first", null, null);
            return;
        }
        if (PaintTargetAt(world) is { } target)
        {
            ApplyPaint(Vm, target, materialId);
        }
    }

    public static void ApplyPaint(EditorViewModel vm, PaintTarget target, string materialId)
    {
        var material = Materials.Get(materialId);
        if (Paint.Resolve(vm.Committed, target, material) is { } r)
        {
            if (Edits.FinishOf(vm.Committed, r.Key, "") == materialId)
            {
                return;
            }
            vm.Commit(Edits.SetFinish(vm.Committed, r.Key, materialId), $"Apply {material.Name}");
            vm.ShowToast($"{material.Name} on {r.Label}", "Undo", () => vm.UndoCommand.Execute(null));
        }
    }

    // ── Drag and drop from the library ─────────────────────────────────────

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (DraggingCatalogId is not { } id || _vm is null)
        {
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
        var p = e.GetPosition(this);
        _cursorWorld = _camera.ToWorld(p.X, p.Y);
        _overlay = ItemPreview(id, _cursorWorld, alt: false);
        Redraw();
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DraggingCatalogId is not { } id || _vm is null)
        {
            return;
        }
        var p = e.GetPosition(this);
        Vm.Tool = Tool.Select;
        PlaceItem(id, _camera.ToWorld(p.X, p.Y), keepPlacing: false);
        DraggingCatalogId = null;
    }

    // ── Gestures ───────────────────────────────────────────────────────────

    private abstract class Gesture(PlanView view)
    {
        protected PlanView View { get; } = view;
        protected EditorViewModel Vm => View.Vm;

        public abstract void Move(Point screen, Vec2 world, bool alt, bool shift);

        public virtual void Complete()
        {
        }
    }

    private sealed class PanGesture(PlanView view) : Gesture(view)
    {
        private bool _moved;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var dx = screen.X - View._lastPointer.X;
            var dy = screen.Y - View._lastPointer.Y;
            _moved |= Math.Abs(dx) + Math.Abs(dy) > 0;
            View._followLayout &= !_moved;
            View._camera = View._camera with { Center = View._camera.Center - new Vec2(dx, dy) / View._camera.Scale };
        }
    }

    private sealed class MoveItemGesture(PlanView view, Item original, Vec2 press) : Gesture(view)
    {
        private readonly Vec2 _grab = original.Position - press;
        private Item? _current;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var def = Furniture.Get(original.CatalogId);
            var candidate = original with { Position = world + _grab };
            if (candidate.Position.DistanceTo(original.Position) < 2 / View._camera.Scale && _current is null)
            {
                return;
            }
            var (item, snap) = View.SnapNewItem(def, candidate, alt);
            _current = item;
            Vm.Preview(Vm.Committed.ReplaceItem(item));
            View._overlay = View.ItemOverlay(item, snap, def);
        }

        public override void Complete()
        {
            if (_current is { } item && item != original)
            {
                Vm.Commit(Vm.Committed.ReplaceItem(item), $"Move {Furniture.Get(item.CatalogId).Name}");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
    }

    private sealed class RotateGesture(PlanView view, Item original) : Gesture(view)
    {
        private Item? _current;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var d = world - original.Position;
            var degrees = Math.Atan2(-d.X, d.Y) * 180 / Math.PI;
            degrees = Snapper.NormalizeDegrees(alt ? Math.Round(degrees) : Math.Round(degrees / 15) * 15);
            _current = original with { Rotation = degrees };
            Vm.Preview(Vm.Committed.ReplaceItem(_current));
            View._overlay = new PlanOverlay { Snap = new SnapMarker(world, SnapKind.Angle, Units.Angle(degrees)) };
        }

        public override void Complete()
        {
            if (_current is { } item && item != original)
            {
                Vm.Commit(Vm.Committed.ReplaceItem(item), $"Rotate {Furniture.Get(item.CatalogId).Name}");
            }
        }
    }

    private sealed class ResizeGesture(PlanView view, Item original, int corner) : Gesture(view)
    {
        private Item? _current;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var hw = original.Width / 2;
            var hd = original.Depth / 2;
            Vec2[] corners = [new(-hw, -hd), new(hw, -hd), new(hw, hd), new(-hw, hd)];
            var fixedLocal = corners[(corner + 2) % 4];
            var local = original.PlanToLocal(world);
            var step = alt ? 0.001 : 0.01;
            var sx = Math.Sign(corners[corner].X);
            // The width butts against a neighbour or a wall end, else rounds to the cabinet module; Alt keeps 1 mm steps.
            var (width, joint) = alt
                ? (Snapper.RoundTo(Math.Abs(local.X - fixedLocal.X), step), null)
                : Snapper.SnapWidth(original, sx > 0, Math.Abs(local.X - fixedLocal.X), PlanModel.For(Vm.Committed), Vm.Committed.Items.Where(i => i.Id != original.Id).ToList(),
                    Vm.Snap, Snapper.ModuleFor(original.CatalogId, Units.Display), Math.Max(0.12, View.Tolerance * 2.5));
            width = Math.Max(0.2, width);
            var depth = Math.Max(0.2, Snapper.RoundTo(Math.Abs(local.Y - fixedLocal.Y), step));
            var sy = Math.Sign(corners[corner].Y);
            var centerLocal = fixedLocal + new Vec2(sx * width / 2, sy * depth / 2);
            _current = original with { Width = width, Depth = depth, Position = original.LocalToPlan(centerLocal) };
            Vm.Preview(Vm.Committed.ReplaceItem(_current));
            var fp = _current.Footprint();
            View._overlay = new PlanOverlay
            {
                Dims =
                [
                    new Dim(fp[3], fp[2], -0.25, Units.Dimension(width), DimStyle.Live),
                    new Dim(fp[2], fp[1], -0.25, Units.Dimension(depth), DimStyle.Live),
                ],
                Guides = joint is { } g ? [g] : [],
            };
        }

        public override void Complete()
        {
            if (_current is { } item && item != original)
            {
                Vm.Commit(Vm.Committed.ReplaceItem(item), $"Resize {Furniture.Get(item.CatalogId).Name}");
            }
        }
    }

    /// <summary>Moves a column or a stair; its centre lands on the grid unless Alt is held.</summary>
    private sealed class MoveStructureGesture(PlanView view, Selection target, Vec2 origin, Vec2 press) : Gesture(view)
    {
        private readonly Vec2 _grab = origin - press;
        private Vec2? _to;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var to = View.SnapToGrid(world + _grab, alt);
            if (_to is null && to.DistanceTo(origin) < 2 / View._camera.Scale)
            {
                return;
            }
            _to = to;
            Vm.Preview(Apply(Vm.Committed, to));
            View._overlay = new PlanOverlay { Snap = new SnapMarker(to, SnapKind.Grid, null) };
        }

        private Project Apply(Project p, Vec2 to) => target.Kind == EntityKind.Column
            ? p.FindColumn(target.Id) is { } c ? p.ReplaceColumn(c with { Position = to }) : p
            : p.FindStair(target.Id) is { } s ? p.ReplaceStair(s with { Position = to }) : p;

        public override void Complete()
        {
            if (_to is { } to && to != origin)
            {
                Vm.Commit(Apply(Vm.Committed, to), target.Kind == EntityKind.Column ? "Move column" : "Move stair");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
    }

    /// <summary>
    /// Drags the top of a stair: the foot stays, the riser count stays, and the length snaps so the
    /// going is a whole 5 mm (Alt: 1 mm). The live dimension gives the length and the going it makes.
    /// </summary>
    private sealed class StairLengthGesture(PlanView view, Stair original) : Gesture(view)
    {
        private Stair? _current;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var along = Vec2.Dot(world - original.Start, original.Travel);
            var going = Snapper.RoundTo(Math.Max(0.12, along / original.Treads), alt ? 0.001 : 0.005);
            _current = Edits.StretchStair(original, going * original.Treads);
            Vm.Preview(Vm.Committed.ReplaceStair(_current));
            var fp = _current.Footprint();
            View._overlay = new PlanOverlay
            {
                Dims = [new Dim(fp[0], fp[3], 0.3, $"{Units.Dimension(_current.Length)} · going {Units.Fine(_current.Going, unit: false, step: 0.001)}", DimStyle.Live)],
            };
        }

        public override void Complete()
        {
            if (_current is { } stair && stair != original)
            {
                Vm.Commit(Vm.Committed.ReplaceStair(stair), "Set stair length");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
    }

    private sealed class MoveWallGesture(PlanView view, Wall original, Vec2 press) : Gesture(view)
    {
        private Vec2 _delta;

        // Pieces against the wall when the drag starts move with it, live.
        private readonly IReadOnlyList<string> _hugging = Parametric.HuggingItems(view.Vm.Committed, [original]);

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var n = original.Normal;
            var along = Vec2.Dot(world - press, n);
            if (!alt)
            {
                along = Snapper.RoundTo(along, View.GridStep / 2);
            }
            _delta = n * along;
            Vm.Preview(Parametric.Stretch(Vm.Committed, [(original.A, original.A + _delta), (original.B, original.B + _delta)], _hugging, _delta));
            var mid = (original.A + original.B) / 2;
            View._overlay = Math.Abs(along) > 0.005
                ? new PlanOverlay { Dims = [new Dim(mid, mid + _delta, 0, Units.Dimension(Math.Abs(along)), DimStyle.Live)] }
                : PlanOverlay.Empty;
        }

        public override void Complete()
        {
            if (_delta.Length > 1e-4)
            {
                Vm.Commit(Edits.MoveWall(Vm.Committed, original.Id, _delta), "Move wall");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
    }

    private sealed class VertexGesture(PlanView view, Vec2 from) : Gesture(view)
    {
        private readonly Vec2 _from = from;
        private Vec2 _to = from;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var others = Vm.Committed.Walls.Where(w => w.A.DistanceTo(_from) > 0.004 && w.B.DistanceTo(_from) > 0.004).ToList();
            var snap = alt ? SnapResult.Free(world) : Snapper.SnapPoint(world, null, others, [], Vm.Snap, View.Tolerance * 1.4, View.GridStep, shift);
            _to = snap.Point;
            var doc = Edits.MovePoints(Vm.Committed, [(_from, _to)]);
            Vm.Preview(doc);
            var dims = doc.Walls.Where(w => w.A.DistanceTo(_to) < 1e-6 || w.B.DistanceTo(_to) < 1e-6)
                .Select(w => new Dim(w.A, w.B, w.Thickness / 2 + 0.3, Units.Dimension(w.Length), DimStyle.Live))
                .ToImmutableArray();
            View._overlay = new PlanOverlay { Dims = dims, Snap = Marker(snap), Guides = snap.Guides };
        }

        public override void Complete()
        {
            if (_to.DistanceTo(_from) > 1e-4)
            {
                Vm.Commit(Edits.MoveVertex(Vm.Committed, _from, _to), "Move corner");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
    }

    private sealed class MoveOpeningGesture(PlanView view, Opening original) : Gesture(view)
    {
        private Opening? _current;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var hit = Snapper.SnapOpening(world, Vm.Committed.Walls, original.Width, Math.Max(0.3, View.Tolerance * 3), !alt);
            if (hit is not { } h)
            {
                return;
            }
            _current = original with { WallId = h.Wall.Id, Offset = h.Offset };
            Vm.Preview(Vm.Committed.ReplaceOpening(_current));
            var s0 = h.Offset - original.Width / 2;
            var s1 = h.Offset + original.Width / 2;
            var offset = -(h.Wall.Thickness / 2 + 0.3);
            View._overlay = new PlanOverlay
            {
                Dims =
                [
                    new Dim(h.Wall.A, h.Wall.PointAt(s0), offset, Units.Dimension(s0), DimStyle.Live),
                    new Dim(h.Wall.PointAt(s1), h.Wall.B, offset, Units.Dimension(h.Wall.Length - s1), DimStyle.Live),
                ],
            };
        }

        public override void Complete()
        {
            if (_current is { } o && o != original)
            {
                Vm.Commit(Vm.Committed.ReplaceOpening(o), $"Move {o.DisplayName.ToLowerInvariant()}");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
    }

    /// <summary>Drags out the section line; it replaces any earlier one, then the tool hands back to Select.</summary>
    private sealed class SectionGesture(PlanView view, Vec2 start) : Gesture(view)
    {
        private const double MinLength = 0.5;
        private readonly Vec2 _start = start;
        private Vec2 _end = start;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var snap = View.SnapCorner(world, _start, shift, alt);
            _end = snap.Point;
            var line = _start.DistanceTo(_end) >= MinLength ? new SectionLine(_start, _end) : null;
            View._overlay = new PlanOverlay
            {
                GhostSection = line,
                Snap = Marker(snap),
                Guides = snap.Guides,
                Dims = line is null ? [] : [new Dim(_start, _end, 0.35, Units.Dimension(_start.DistanceTo(_end)), DimStyle.Live)],
            };
        }

        public override void Complete()
        {
            if (_start.DistanceTo(_end) < MinLength)
            {
                return;
            }
            var had = Vm.Committed.Section is not null;
            Vm.Commit(Vm.Committed with { Section = new SectionLine(_start, _end) }, had ? "Redraw section" : "Draw section");
            Vm.Tool = Tool.Select;
            Vm.ShowToast("Section A–A drawn", "View section", Vm.RequestSection);
        }
    }

    private sealed class RoomGesture(PlanView view, Vec2 start) : Gesture(view)
    {
        private readonly Vec2 _start = start;
        private Vec2 _end = start;

        public override void Move(Point screen, Vec2 world, bool alt, bool shift)
        {
            var snap = View.SnapCorner(world, null, false, alt);
            _end = snap.Point;
            var a = _start;
            var b = _end;
            var walls = ImmutableArray.Create(
                new Wall("g1", new Vec2(a.X, a.Y), new Vec2(b.X, a.Y), Vm.Document.DefaultWallThickness, 2.7),
                new Wall("g2", new Vec2(b.X, a.Y), new Vec2(b.X, b.Y), Vm.Document.DefaultWallThickness, 2.7),
                new Wall("g3", new Vec2(b.X, b.Y), new Vec2(a.X, b.Y), Vm.Document.DefaultWallThickness, 2.7),
                new Wall("g4", new Vec2(a.X, b.Y), new Vec2(a.X, a.Y), Vm.Document.DefaultWallThickness, 2.7));
            var top = Math.Min(a.Y, b.Y);
            var right = Math.Max(a.X, b.X);
            var left = Math.Min(a.X, b.X);
            var bottom = Math.Max(a.Y, b.Y);
            View._overlay = new PlanOverlay
            {
                GhostWalls = Math.Abs(b.X - a.X) > 0.05 && Math.Abs(b.Y - a.Y) > 0.05 ? walls : [],
                Snap = Marker(snap),
                Guides = snap.Guides,
                Dims =
                [
                    new Dim(new Vec2(left, top), new Vec2(right, top), 0.5, Units.Dimension(right - left), DimStyle.Live),
                    new Dim(new Vec2(right, top), new Vec2(right, bottom), 0.5, Units.Dimension(bottom - top), DimStyle.Live),
                ],
            };
        }

        public override void Complete()
        {
            var doc = Edits.AddRoomRectangle(Vm.Committed, _start, _end);
            if (!ReferenceEquals(doc, Vm.Committed))
            {
                Vm.Commit(doc, "Draw room");
                var room = PlanModel.For(Vm.Committed).RoomAt((_start + _end) / 2);
                if (room is not null)
                {
                    Vm.Selection = new Selection(EntityKind.Room, room.Info.Id);
                    Vm.ShowToast($"{room.Info.Name} added · {Units.Area(room.FloorArea)}", "Undo", () => Vm.UndoCommand.Execute(null));
                }
            }
        }
    }
}
