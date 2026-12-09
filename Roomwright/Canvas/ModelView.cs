using Microsoft.UI.Input;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Rendering;
using Roomwright.Core.Scene;
using Roomwright.Presentation;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Roomwright.Canvas;

public sealed class ModelSurface : SKCanvasElement
{
    private readonly ModelPainter _painter = new();
    private ModelFrame? _frame;

    public void Show(ModelFrame frame)
    {
        Volatile.Write(ref _frame, frame);
        Invalidate();
    }

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (Volatile.Read(ref _frame) is { } f)
        {
            _painter.Paint(canvas, f, (float)area.Width, (float)area.Height);
        }
    }
}

/// <summary>
/// The 3D view: orbit, pan and dolly around the model, with the walls nearest the camera cut down so
/// rooms stay visible. Picking, moving, placing and painting work here as on the plan.
/// </summary>
public sealed partial class ModelView : UserControl
{
    private readonly ModelSurface _surface = new();
    private EditorViewModel? _vm;
    private CameraPose _pose = new(new Vec3(4.8, 0.6, 2.6), 13, 0.75, 0.62, 50);
    private DispatcherTimer? _animation;
    private Point _last;
    private Point _pressPoint;
    private Mode _mode;
    private Item? _dragOriginal;
    private Vec2 _dragGrab;
    private Item? _dragCurrent;
    private Entity? _hover;
    private (Project Doc, string Key, RenderScene Scene)? _sceneCache;
    private bool _framed;
    private Action? _pendingFit;

    private enum Mode { None, Orbit, Pan, MoveItem }

    public ModelView()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        AllowDrop = true;
        var host = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        host.Children.Add(_surface);
        Content = host;
        AutomationProperties.SetName(this, "3D view");

        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCanceled += (_, _) => EndDrag(commit: false);
        PointerExited += (_, _) => { if (_mode == Mode.None && _hover is not null) { _hover = null; Redraw(); } };
        PointerWheelChanged += OnWheel;
        DoubleTapped += OnDoubleTapped;
        SizeChanged += (_, _) =>
        {
            if (ActualWidth > 10 && _vm is not null)
            {
                if (_pendingFit is { } fit)
                {
                    _pendingFit = null;
                    fit();
                }
                else if (!_framed)
                {
                    _framed = true;
                    FrameAll(animate: false);
                }
            }
            Redraw();
        };
        DragOver += OnDragOver;
        DragLeave += (_, _) => { _vm?.CancelPreview(); };
        Drop += OnDrop;
        ActualThemeChanged += (_, _) => Redraw();
    }

    public CameraPose Pose => _pose;

    public bool StraightVerticals { get; set; }

    /// <summary>Aspect of the render frame to show as composition guides (Render stage), or null.</summary>
    public double? FrameAspect { get; set; }

    public event Action? PoseChanged;

    public void Attach(EditorViewModel vm)
    {
        _vm = vm;
        vm.DocumentChanged += Redraw;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EditorViewModel.Selection) or nameof(EditorViewModel.Tool) or nameof(EditorViewModel.Stage))
            {
                Redraw();
            }
        };
        Redraw();
    }

    private EditorViewModel Vm => _vm!;

    // ── Scene with cutaway ─────────────────────────────────────────────────

    /// <summary>The scene for the current camera: walls between the camera and a room are cut down.</summary>
    public RenderScene SceneFor(Project doc, CameraPose pose, bool cutaway = true)
    {
        var plan = PlanModel.For(doc);
        var eye = pose.Eye;
        var inside = plan.RoomAt(eye.ToPlan()) is { } room && eye.Y < room.Info.CeilingHeight;
        var cut = new HashSet<string>();
        if (cutaway && !inside && pose.Pitch > 0.1)
        {
            var target = pose.Target;
            foreach (var face in plan.Faces)
            {
                if (face.RoomId is null)
                {
                    continue;
                }
                var mid = (face.A + face.B) / 2;
                var toEye = new Vec2(eye.X - mid.X, eye.Z - mid.Y).Normalized();
                if (Vec2.Dot(face.Normal, toEye) < -0.25)
                {
                    cut.Add(face.WallId);
                }
            }
        }
        var hidden = new HashSet<string>();
        if (cut.Count > 0)
        {
            foreach (var item in doc.Items)
            {
                if (Furniture.Find(item.CatalogId) is not { Placement: Placement.Wall })
                {
                    continue;
                }
                foreach (var w in doc.Walls)
                {
                    if (cut.Contains(w.Id) && Segment.Distance(w.A, w.B, item.Position) < w.Thickness / 2 + item.Depth / 2 + 0.08)
                    {
                        hidden.Add(item.Id);
                    }
                }
            }
        }
        var key = string.Join(",", cut.Order()) + "|" + string.Join(",", hidden.Order());
        if (_sceneCache is { } c && ReferenceEquals(c.Doc, doc) && c.Key == key)
        {
            return c.Scene;
        }
        var scene = cut.Count == 0 ? RenderScene.For(doc) : SceneBuilder.Build(doc, new SceneOptions(cut, 0.25, Ceilings: false, HiddenItems: hidden));
        if (cut.Count == 0 && inside == false)
        {
            // Without cutaway from outside, ceilings would hide nothing useful: keep the cached full scene.
        }
        _sceneCache = (doc, key, scene);
        return scene;
    }

    private RenderScene CurrentScene => SceneFor(Vm.Document, _pose);

    public void Redraw()
    {
        if (_vm is null)
        {
            return;
        }
        var scene = CurrentScene;
        int Index(Entity? e) => e is { } x ? IndexOf(scene, x) : -1;
        var selected = Vm.Selection is { } s ? Index(new Entity(s.Kind, s.Id)) : -1;
        var ghost = IndexOf(scene, new Entity(EntityKind.Item, "ghost"));
        var conflict = ghost >= 0 && Vm.Document.FindItem("ghost") is { } g && Furniture.Find(g.CatalogId) is { Placement: Placement.Floor } && Snapper.OverlapsWalls(g, PlanModel.For(Vm.Committed));
        _surface.Show(new ModelFrame(scene, _pose, StraightVerticals, CanvasTheme.Current(ActualTheme == ElementTheme.Dark),
            selected, Index(_hover), ghost, conflict, FrameAspect));
    }

    private static int IndexOf(RenderScene scene, Entity e)
    {
        for (var i = 0; i < scene.Entities.Count; i++)
        {
            if (scene.Entities[i] == e)
            {
                return i;
            }
        }
        return -1;
    }

    // ── Camera ─────────────────────────────────────────────────────────────

    public void SetPose(CameraPose pose)
    {
        _pose = pose;
        PoseChanged?.Invoke();
        Redraw();
    }

    public void AnimateTo(CameraPose target)
    {
        _animation?.Stop();
        if (_vm is null || Vm.ReduceMotion)
        {
            SetPose(target);
            return;
        }
        var from = _pose;
        _animation = Motion.Animate(Motion.CameraMs, Motion.EaseInOut, t => SetPose(CameraPose.Lerp(from, target, t)));
    }

    public CameraPose OverviewPose()
    {
        var doc = Vm.Document;
        var pts = doc.Walls.SelectMany(w => new[] { w.A, w.B }).Concat(doc.Items.Select(i => i.Position)).ToArray();
        var b = pts.Length == 0 ? (-2.0, -2.0, 2.0, 2.0) : Polygon.Bounds(pts);
        var center = new Vec3((b.Item1 + b.Item3) / 2, 0.4, (b.Item2 + b.Item4) / 2);
        var radius = Math.Max(2, new Vec2(b.Item3 - b.Item1, b.Item4 - b.Item2).Length / 2 + 0.6);
        var aspect = Math.Max(0.5, ActualWidth / Math.Max(1, ActualHeight));
        var fov = 45.0;
        var halfV = fov * Math.PI / 360;
        var halfH = Math.Atan(Math.Tan(halfV) * aspect);
        var distance = radius / Math.Sin(Math.Min(halfV, halfH)) * 0.92;
        return new CameraPose(center, distance, 0.62, 0.68, fov);
    }

    /// <summary>
    /// The plan-to-3D transition: start looking straight down, oriented like the plan, then swing
    /// the camera into perspective.
    /// </summary>
    public void FlyIn()
    {
        if (_vm is null)
        {
            return;
        }
        var target = _framed ? _pose : OverviewPose();
        _framed = true;
        SetPose(target with { Yaw = 0, Pitch = 1.45, Distance = target.Distance * 1.1 });
        AnimateTo(target);
    }

    /// <summary>Refits once the view has its new size: a fly-in from the plan, or a smooth reframe.</summary>
    public void RequestFit(bool flyIn) => _pendingFit = flyIn ? FlyIn : () => FrameAll(animate: _framed);

    public void FrameAll(bool animate)
    {
        if (_vm is null)
        {
            return;
        }
        var pose = OverviewPose() with { Yaw = _framed && animate ? _pose.Yaw : 0.62 };
        if (animate) AnimateTo(pose); else SetPose(pose);
    }

    /// <summary>Flies to a room: from above for an overview, or to standing eye height in a corner.</summary>
    public void FrameRoom(string roomId, bool eyeLevel)
    {
        var room = Vm.Plan.FindRoom(roomId);
        if (room is null)
        {
            return;
        }
        var (minX, minY, maxX, maxY) = Polygon.Bounds(room.Polygon);
        var c = room.LabelPoint;
        if (!eyeLevel)
        {
            var r = Math.Max(1.5, new Vec2(maxX - minX, maxY - minY).Length / 2);
            AnimateTo(new CameraPose(new Vec3(c.X, 0.5, c.Y), r * 2.1, _pose.Yaw, 0.85, 45));
            return;
        }
        // Stand near the corner farthest from the room's main window wall, looking across the room.
        var corners = room.Polygon;
        var best = corners.OrderByDescending(p => p.DistanceTo(c)).First();
        var eye = Vec2.Lerp(best, c, 0.18);
        AnimateTo(CameraPose.FromEyeTarget(new Vec3(eye.X, 1.45, eye.Y), new Vec3(c.X, 1.05, c.Y), 62));
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        _animation?.Stop();
        SetPose(_pose with { Distance = Math.Clamp(_pose.Distance * Math.Pow(1.0015, -delta), 0.6, 120) });
        e.Handled = true;
    }

    // ── Picking ────────────────────────────────────────────────────────────

    private Ray RayAt(Point p)
    {
        var cam = new Camera(_pose, ActualWidth / Math.Max(1, ActualHeight), StraightVerticals);
        return cam.RayAt(p.X / ActualWidth * 2 - 1, 1 - p.Y / ActualHeight * 2);
    }

    private (Entity Entity, Hit Hit)? PickAt(Point p)
    {
        var scene = CurrentScene;
        var ray = RayAt(p);
        if (!scene.Trace(ray, 1e9, out var hit) || hit.Prim is null || hit.Prim.Surface.Entity < 0)
        {
            return null;
        }
        return (scene.Entities[hit.Prim.Surface.Entity], hit);
    }

    private static Vec2? FloorPoint(Ray ray, double y = 0)
    {
        if (Math.Abs(ray.Dir.Y) < 1e-6)
        {
            return null;
        }
        var t = (y - ray.Origin.Y) / ray.Dir.Y;
        return t > 0 ? (ray.Origin + ray.Dir * t).ToPlan() : null;
    }

    private PaintTarget? PaintTargetAt(Point p)
    {
        if (PickAt(p) is not { } pick)
        {
            return null;
        }
        var (entity, hit) = pick;
        var surface = hit.Prim.Surface;
        return entity.Kind switch
        {
            EntityKind.Item => new PaintTarget(PaintSurface.Item, entity.Id, surface.Slot),
            EntityKind.Opening => new PaintTarget(PaintSurface.Opening, entity.Id),
            EntityKind.Room => new PaintTarget(PaintSurface.Floor, entity.Id),
            EntityKind.Wall => WallTarget(hit),
            _ => null,
        };
    }

    private PaintTarget? WallTarget(Hit hit)
    {
        var probe = hit.Point + hit.Normal * 0.06;
        var room = Vm.Plan.RoomAt(probe.ToPlan());
        return room is null ? null : new PaintTarget(PaintSurface.Walls, room.Info.Id);
    }

    // ── Pointer ────────────────────────────────────────────────────────────

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }
        Focus(FocusState.Pointer);
        _animation?.Stop();
        var pt = e.GetCurrentPoint(this);
        _last = _pressPoint = pt.Position;
        CapturePointer(e.Pointer);
        e.Handled = true;
        if (pt.Properties.IsRightButtonPressed || pt.Properties.IsMiddleButtonPressed)
        {
            _mode = Mode.Pan;
            return;
        }

        switch (Vm.Tool)
        {
            case Tool.Place when Vm.PlacingCatalogId is { } id:
                PlaceAt(id, pt.Position, (e.KeyModifiers & VirtualKeyModifiers.Shift) != 0);
                return;
            case Tool.Paint:
                if (Vm.PaintMaterialId is { } m && PaintTargetAt(pt.Position) is { } target)
                {
                    PlanView.ApplyPaint(Vm, target, m);
                }
                _mode = Mode.Orbit;
                return;
        }

        var pick = PickAt(pt.Position);
        if (pick is { Entity: { Kind: EntityKind.Item } item } && Vm.Committed.FindItem(item.Id) is { } it)
        {
            Vm.Selection = new Selection(EntityKind.Item, it.Id);
            var floor = FloorPoint(RayAt(pt.Position), it.Elevation) ?? it.Position;
            _dragOriginal = it;
            _dragGrab = it.Position - floor;
            _dragCurrent = null;
            _mode = Mode.MoveItem;
            return;
        }
        _mode = Mode.Orbit;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }
        var pt = e.GetCurrentPoint(this).Position;
        var dx = pt.X - _last.X;
        var dy = pt.Y - _last.Y;
        _last = pt;
        switch (_mode)
        {
            case Mode.Orbit:
                SetPose(_pose with { Yaw = _pose.Yaw - dx * 0.008, Pitch = Math.Clamp(_pose.Pitch + dy * 0.006, -0.2, 1.48) });
                return;
            case Mode.Pan:
            {
                var right = new Vec3(Math.Cos(_pose.Yaw), 0, -Math.Sin(_pose.Yaw));
                var forward = new Vec3(-Math.Sin(_pose.Yaw), 0, -Math.Cos(_pose.Yaw));
                var k = _pose.Distance * 0.0016;
                SetPose(_pose with { Target = _pose.Target - right * (dx * k) + forward * (dy * k) });
                return;
            }
            case Mode.MoveItem when _dragOriginal is { } original:
            {
                if (_dragCurrent is null && Math.Abs(pt.X - _pressPoint.X) + Math.Abs(pt.Y - _pressPoint.Y) < 4)
                {
                    return;
                }
                if (FloorPoint(RayAt(pt), original.Elevation) is { } floor)
                {
                    var def = Furniture.Get(original.CatalogId);
                    var candidate = original with { Position = floor + _dragGrab };
                    var alt = (e.KeyModifiers & VirtualKeyModifiers.Menu) != 0;
                    var placed = alt ? candidate : Snapper.SnapItem(candidate, def.HugsWall || def.Placement == Placement.Wall, PlanModel.For(Vm.Committed),
                        Vm.Committed.Items.Where(i => i.Id != original.Id).ToList(), Vm.Snap, 0.15).Item;
                    _dragCurrent = placed with { Elevation = Edits.ElevationAt(Vm.Committed, placed, def) };
                    Vm.Preview(Vm.Committed.ReplaceItem(_dragCurrent));
                }
                return;
            }
        }

        // Hover feedback.
        Entity? hover = null;
        if (Vm.Tool == Tool.Place && Vm.PlacingCatalogId is { } placing)
        {
            PreviewPlacement(placing, pt);
            return;
        }
        if (Vm.Tool == Tool.Paint)
        {
            hover = PaintTargetAt(pt) switch
            {
                { Surface: PaintSurface.Item } t => new Entity(EntityKind.Item, t.Id),
                { Surface: PaintSurface.Opening } t => new Entity(EntityKind.Opening, t.Id),
                { Surface: PaintSurface.Floor } t => new Entity(EntityKind.Room, t.Id),
                _ => null,
            };
        }
        else if (PickAt(pt) is { Entity: { Kind: EntityKind.Item or EntityKind.Opening } en })
        {
            hover = en;
        }
        if (hover != _hover)
        {
            _hover = hover;
            Redraw();
        }
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        ReleasePointerCapture(e.Pointer);
        var wasClick = Math.Abs(_last.X - _pressPoint.X) + Math.Abs(_last.Y - _pressPoint.Y) < 4;
        if (_mode == Mode.Orbit && wasClick && Vm.Tool == Tool.Select)
        {
            // A click (not a drag) on an opening, wall or room selects it; on empty space clears.
            Vm.Selection = PickAt(_pressPoint) is { } pick ? new Selection(pick.Entity.Kind, pick.Entity.Id) : null;
        }
        EndDrag(commit: true);
    }

    private void EndDrag(bool commit)
    {
        if (_mode == Mode.MoveItem && _dragOriginal is { } original)
        {
            if (commit && _dragCurrent is { } item && item != original)
            {
                Vm.Commit(Vm.Committed.ReplaceItem(item), $"Move {Furniture.Get(item.CatalogId).Name}");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
        _mode = Mode.None;
        _dragOriginal = null;
        _dragCurrent = null;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (PickAt(e.GetPosition(this)) is { Entity: var en, Hit: var hit })
        {
            var room = en.Kind == EntityKind.Room ? Vm.Plan.FindRoom(en.Id) : Vm.Plan.RoomAt(hit.Point.ToPlan());
            if (room is not null)
            {
                FrameRoom(room.Info.Id, eyeLevel: false);
            }
        }
    }

    // ── Placement ──────────────────────────────────────────────────────────

    private Item? GhostAt(string catalogId, Point p)
    {
        var def = Furniture.Get(catalogId);
        if (FloorPoint(RayAt(p)) is not { } floor)
        {
            return null;
        }
        var item = Edits.CreateItem(Vm.Committed, def, floor, 0) with { Id = "ghost" };
        var placed = Snapper.SnapItem(item, def.HugsWall || def.Placement == Placement.Wall, PlanModel.For(Vm.Committed), Vm.Committed.Items, Vm.Snap, 0.15).Item;
        return placed with { Elevation = Edits.ElevationAt(Vm.Committed, placed, def) };
    }

    private void PreviewPlacement(string catalogId, Point p)
    {
        if (GhostAt(catalogId, p) is { } ghost)
        {
            Vm.Preview(Edits.AddItem(Vm.Committed, ghost));
        }
    }

    private void PlaceAt(string catalogId, Point p, bool keepPlacing)
    {
        if (GhostAt(catalogId, p) is not { } ghost)
        {
            return;
        }
        var item = ghost with { Id = Ids.New("i") };
        Vm.Commit(Edits.AddItem(Vm.Committed, item), $"Place {Furniture.Get(catalogId).Name}");
        if (!keepPlacing)
        {
            Vm.Tool = Tool.Select;
        }
        Vm.Selection = new Selection(EntityKind.Item, item.Id);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (PlanView.DraggingCatalogId is not { } id || _vm is null)
        {
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
        PreviewPlacement(id, e.GetPosition(this));
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (PlanView.DraggingCatalogId is not { } id || _vm is null)
        {
            return;
        }
        Vm.CancelPreview();
        PlaceAt(id, e.GetPosition(this), keepPlacing: false);
        PlanView.DraggingCatalogId = null;
    }

    public bool HandleKey(VirtualKey key)
    {
        if (key == VirtualKey.Escape && _mode == Mode.MoveItem)
        {
            EndDrag(commit: false);
            return true;
        }
        return false;
    }
}
