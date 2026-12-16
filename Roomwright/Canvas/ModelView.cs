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

    // ROOMWRIGHT_FRAME_LOG=1 prints the mean paint time and the faces drawn every 30 frames, to measure the look's cost.
    private static readonly bool FrameLog = Environment.GetEnvironmentVariable("ROOMWRIGHT_FRAME_LOG") is not null;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private int _frames;

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (Volatile.Read(ref _frame) is { } f)
        {
            if (FrameLog)
            {
                _clock.Start();
            }
            _painter.Paint(canvas, f, (float)area.Width, (float)area.Height);
            if (FrameLog)
            {
                _clock.Stop();
                if (++_frames == 30)
                {
                    Console.Error.WriteLine($"frame: {_clock.Elapsed.TotalMilliseconds / _frames:0.0} ms, {_painter.LastFaceCount} faces, {_painter.LastMarkCount} marks");
                    _frames = 0;
                    _clock.Reset();
                }
            }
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
    private CameraPose? _animationTarget;
    private ModelStyle _style;
    private bool _clay;
    private bool _sunlight;

    /// <summary>Progress of the clay ↔ light sweep in the blueprint look: 0 clay (Furnish), 1 finished and lit (Refine).</summary>
    private double _finish = 1;
    private bool _finishUniform;
    private double _finishTarget = 1;
    private DispatcherTimer? _finishAnimation;

    /// <summary>The sweep's length; each face turns over about a third of it.</summary>
    private const double SweepMs = 480;
    private const double ReducedSweepMs = 200;
    private Point _last;
    private Point _pressPoint;
    private Mode _mode;
    private Item? _dragOriginal;
    private Vec2 _dragGrab;
    private Item? _dragCurrent;
    private Entity? _hover;
    private (Project Doc, string Key, RenderScene Scene)? _sceneCache;
    private bool _framed;

    /// <summary>True until the user moves the camera or picks a framing: until then a resize refits the overview.</summary>
    private bool _followLayout = true;
    private Action? _pendingFit;

    private ModelGizmo? _gizmo;
    private GizmoHandle _handle;
    private Vec2 _resizeGrab;
    private double _heightOriginal;
    private (double X, double Y) _heightPixelsPerMetre;
    private InputSystemCursorShape _cursor = InputSystemCursorShape.Arrow;

    private SunPath? _sunPath;
    private bool _sunHover;
    private Point _sunGrab;

    private enum Mode { None, Orbit, Pan, MoveItem, ResizeWidth, ResizeHeight, Sun, Look }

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
        PointerExited += (_, _) =>
        {
            if (_mode == Mode.None && (_hover is not null || _handle != GizmoHandle.None || _sunHover))
            {
                _hover = null;
                _handle = GizmoHandle.None;
                _sunHover = false;
                Redraw();
            }
        };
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
                else if (_followLayout && _animationTarget is null)
                {
                    SetPose(OverviewPose(_pose.Yaw));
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

    /// <summary>Vertical field of view of the blueprint lens: far enough away to read as isometric.</summary>
    public const double BlueprintFov = 2;

    /// <summary>Vertical field of view of the shaded view's overview.</summary>
    public const double PerspectiveFov = 45;

    /// <summary>Room left around the projected model when the blueprint overview fits it.</summary>
    private const double BlueprintFitMargin = 1.16;

    private double LensFov => _style == ModelStyle.Blueprint ? BlueprintFov : PerspectiveFov;

    /// <summary>The shift lens applies to the shaded (render) look; the blueprint lens keeps verticals parallel already.</summary>
    private bool Straight => StraightVerticals && _style == ModelStyle.Shaded;

    /// <summary>
    /// Sets the look for the stage. Changing between shaded and blueprint also changes the lens with a
    /// dolly zoom, the field of view narrowing to near-parallel or widening back. A camera that follows
    /// the layout ends on the new lens's overview; a view the user chose keeps its target and framing.
    /// </summary>
    public void SetStyle(ModelStyle style, bool clay, bool sunlight)
    {
        var lensChanges = style != _style;
        var hadSunPath = ShowsSunPath;
        var clayChanges = clay != _clay;
        _style = style;
        _clay = clay;
        _sunlight = sunlight;
        var finish = clay ? 0.0 : 1.0;
        if (clayChanges && !lensChanges && style == ModelStyle.Blueprint && _framed && _vm is not null && ActualWidth > 10)
        {
            AnimateFinish(finish);
        }
        else if (lensChanges || _finishAnimation is null || _finishTarget != finish)
        {
            // A repeat call for the same stage leaves a sweep in flight alone.
            _finishAnimation?.Stop();
            _finishAnimation = null;
            _finish = finish;
        }
        if (lensChanges && _framed && _vm is not null)
        {
            // A camera that follows the layout lands on the new lens's overview; a view the user chose keeps its framing.
            var from = _animationTarget ?? _pose;
            AnimateTo(_followLayout ? OverviewPose(from.Yaw) : WithLens(from, LensFov));
        }
        else if (hadSunPath != ShowsSunPath && _framed && _followLayout && _vm is not null)
        {
            // The sun-path diagram comes or goes: the overview widens to take in its ring and arc.
            AnimateTo(OverviewPose(_pose.Yaw));
        }
        else
        {
            Redraw();
        }
    }

    /// <summary>The sun-path diagram floats over the blueprint model when sunlight is on (Refine).</summary>
    private bool ShowsSunPath => _style == ModelStyle.Blueprint && _sunlight;

    /// <summary>
    /// Runs the sweep toward <paramref name="target"/>: the finishes arrive from the sun's side, then the
    /// light and the sun-path diagram fade in. Reduced motion: a short uniform crossfade, no wave.
    /// </summary>
    private void AnimateFinish(double target)
    {
        _finishAnimation?.Stop();
        var from = _finish;
        _finishTarget = target;
        _finishUniform = Vm.ReduceMotion;
        var ms = _finishUniform ? ReducedSweepMs : SweepMs * Math.Max(0.35, Math.Abs(target - from));
        // A colour change across the model: the gentle EaseHover lets the wave be seen travelling,
        // where EaseInOut would pack it into the middle fifth of the time.
        _finishAnimation = Motion.Animate(ms, _finishUniform ? t => t : Motion.EaseHover, t =>
        {
            _finish = from + (target - from) * t;
            Redraw();
        }, () => _finishAnimation = null);
    }

    /// <summary>In the blueprint look the light comes with the finishes, over the last 40% of the sweep.</summary>
    private double LightFade => _style == ModelStyle.Blueprint ? SmoothStep(0.6, 1, _finish) : _sunlight ? 1 : 0;

    private static double SmoothStep(double e0, double e1, double x)
    {
        var u = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return u * u * (3 - 2 * u);
    }

    /// <summary>Height of the view at the camera target, in metres.</summary>
    private static double Framing(CameraPose p) => 2 * p.Distance * Math.Tan(p.FovDegrees * Math.PI / 360);

    private static CameraPose WithDistanceFor(CameraPose p, double framing) =>
        p with { Distance = framing / (2 * Math.Tan(p.FovDegrees * Math.PI / 360)) };

    /// <summary>
    /// The same view through another lens. At equal framing a wide lens crops the near half of the
    /// model, so widening frames a little more (and narrowing a little less); a round trip returns the
    /// same framing. A long lens looks down a little more so floors read.
    /// </summary>
    private static CameraPose WithLens(CameraPose p, double fov)
    {
        if (Math.Abs(p.FovDegrees - fov) < 0.01)
        {
            return p;
        }
        const double wideningMargin = 1.25;
        var framing = Framing(p) * (fov > p.FovDegrees ? wideningMargin : 1 / wideningMargin);
        var lens = WithDistanceFor(p with { FovDegrees = fov }, framing);
        return fov <= BlueprintFov ? lens with { Pitch = Math.Max(lens.Pitch, 0.5) } : lens;
    }

    /// <summary>
    /// Interpolates poses with lens changes in mind: framing and the half-angle tangent move
    /// geometrically and the distance follows, so a lens change is a steady dolly zoom.
    /// </summary>
    private static CameraPose LensLerp(CameraPose a, CameraPose b, double t)
    {
        var p = CameraPose.Lerp(a, b, t);
        var ta = Math.Tan(a.FovDegrees * Math.PI / 360);
        var tb = Math.Tan(b.FovDegrees * Math.PI / 360);
        var tan = ta * Math.Pow(tb / ta, t);
        var framing = Framing(a) * Math.Pow(Framing(b) / Framing(a), t);
        return p with { FovDegrees = Math.Atan(tan) * 360 / Math.PI, Distance = framing / (2 * tan) };
    }

    /// <summary>Aspect of the render frame to show as composition guides (Render stage), or null.</summary>
    public double? FrameAspect { get; set; }

    /// <summary>
    /// The pose that frames exactly the guide rectangle for <paramref name="aspect"/>: same eye and
    /// centre, with the vertical field of view narrowed to the guide's share of the view height.
    /// </summary>
    public CameraPose FramedPose(double aspect)
    {
        var w = Math.Max(1, ActualWidth);
        var h = Math.Max(1, ActualHeight);
        var guideHeight = ModelPainter.FrameGuideScale * (w / h > aspect ? h : w / aspect);
        var tan = Math.Tan(_pose.FovDegrees * Math.PI / 360) * guideHeight / h;
        return _pose with { FovDegrees = Math.Atan(tan) * 360 / Math.PI };
    }

    public event Action? PoseChanged;

    public void Attach(EditorViewModel vm)
    {
        _vm = vm;
        vm.DocumentChanged += () =>
        {
            if (_sectionView && Vm.Document.Section is null)
            {
                // The line was removed or undone away: back to the view from before the section.
                LeaveSection();
            }
            else
            {
                Redraw();
            }
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EditorViewModel.Selection) or nameof(EditorViewModel.Tool) or nameof(EditorViewModel.Stage) or nameof(EditorViewModel.HighlightMaterialId))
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
        var options = cutaway ? Cutaway.For(doc, pose) : null;
        var key = Cutaway.Key(options);
        if (_sceneCache is { } c && ReferenceEquals(c.Doc, doc) && c.Key == key)
        {
            return c.Scene;
        }
        var scene = options is null ? RenderScene.For(doc) : SceneBuilder.Build(doc, options);
        _sceneCache = (doc, key, scene);
        return scene;
    }

    // A section shows the walls beyond at full height, so the dollhouse cutaway stays off.
    private RenderScene CurrentScene => SceneFor(Vm.Document, _pose, cutaway: ActiveSection is null);

    // ── Section ────────────────────────────────────────────────────────────

    /// <summary>True while the 3D view shows the project's section cut. Orbiting keeps it; framing a view ends it.</summary>
    public bool SectionView
    {
        get => _sectionView;
        private set
        {
            if (_sectionView != value)
            {
                _sectionView = value;
                if (!value)
                {
                    _beforeSection = null;
                }
                SectionViewChanged?.Invoke();
            }
        }
    }

    private bool _sectionView;

    /// <summary>The camera from before the section view, to go back to when it ends. Set only while the section is in view.</summary>
    private (CameraPose Pose, bool FollowLayout)? _beforeSection;

    public event Action? SectionViewChanged;

    /// <summary>The cut in force: the project's section line while the section view is on.</summary>
    private SectionLine? ActiveSection => _sectionView ? _vm?.Document.Section : null;

    /// <summary>Flies square-on to the section through the blueprint lens and turns the cut on.</summary>
    public void ShowSection()
    {
        if (_vm is null || Vm.Document.Section is null)
        {
            return;
        }
        EndWalk();
        if (!SectionView)
        {
            _beforeSection = (_animationTarget ?? _pose, _followLayout);
        }
        SectionView = true;
        _followLayout = false;
        AnimateTo(SectionPose(Vm.Document, Vm.Document.Section));
    }

    /// <summary>Shows the section now, or once the view has its size when it has just been made visible.</summary>
    public void ShowSectionWhenReady()
    {
        if (ActualWidth > 10 && _pendingFit is null)
        {
            ShowSection();
            return;
        }
        _pendingFit = () =>
        {
            _framed = true;
            ShowSection();
        };
        LayoutUpdated -= FitAfterLayout;
        LayoutUpdated += FitAfterLayout;
    }

    /// <summary>Turns the cut off and flies back to the view from before the section.</summary>
    public void LeaveSection()
    {
        if (!SectionView)
        {
            return;
        }
        var back = PoseBeforeSection(out var follow);
        SectionView = false;
        _followLayout = follow;
        AnimateTo(back);
    }

    /// <summary>
    /// Where the camera goes when the section ends: the pose the user had chosen, or the overview from the
    /// angle it had when the camera was following the layout. Never the section's own side-on angle.
    /// </summary>
    private CameraPose PoseBeforeSection(out bool followLayout)
    {
        followLayout = _beforeSection is not { FollowLayout: false };
        return _beforeSection is { FollowLayout: false } b
            ? WithLens(b.Pose, LensFov)
            : OverviewPose(_beforeSection?.Pose.Yaw ?? 0.62);
    }

    /// <summary>Looking along the section, level with its middle, framing the cut extent, the slab and the level string.</summary>
    private CameraPose SectionPose(Project doc, SectionLine s)
    {
        var extent = SectionCut.Extent(doc, s) ?? (0, s.A.DistanceTo(s.B));
        var middle = SectionCut.At(s, (extent.From + extent.To) / 2);
        var top = Math.Max(doc.Walls.Length == 0 ? doc.DefaultWallHeight : doc.Walls.Max(w => w.Height),
            SectionCut.Levels(doc, s).Max(l => l.Height));
        var bottom = -ModelMesh.SlabDepth;
        // The eye sits behind the cut and looks along Looking (plan Y is world Z).
        var yaw = Math.Atan2(-s.Looking.X, -s.Looking.Y);
        // Fit in pixels: the level labels are a fixed size on screen, left of the level line, which
        // stands a gap beyond the building's left end. The whole group is centred.
        const double labelPx = 120, padPx = 32;
        const double levelGap = ModelPainter.SectionLevelGap;
        var w = Math.Max(200, ActualWidth);
        var h = Math.Max(150, ActualHeight);
        var span = extent.To - extent.From + levelGap;
        var pxPerMetre = Math.Max(1, Math.Min((w - labelPx - 2 * padPx) / span, (h - 2 * padPx) / (top - bottom)));
        var right = new Vec2(Math.Cos(yaw), -Math.Sin(yaw));
        var centre = middle - right * (labelPx / 2 / pxPerMetre + levelGap / 2);
        var pose = new CameraPose(new Vec3(centre.X, (top + bottom) / 2, centre.Y), 1, yaw, 0, BlueprintFov);
        return WithDistanceFor(pose, h / pxPerMetre);
    }

    public void Redraw()
    {
        if (_vm is null)
        {
            return;
        }
        if (_sectionView && Vm.Document.Section is null)
        {
            // The line went (removed or undone) before the document handler could fly back: jump back instead.
            StopAnimation();
            _pose = PoseBeforeSection(out _followLayout);
            SectionView = false;
        }
        var scene = CurrentScene;
        int Index(Entity? e) => e is { } x ? IndexOf(scene, x) : -1;
        var selected = Vm.Selection is { } s ? Index(new Entity(s.Kind, s.Id)) : -1;
        var ghost = IndexOf(scene, new Entity(EntityKind.Item, "ghost"));
        var conflict = ghost >= 0 && Vm.Document.FindItem("ghost") is { } g && Furniture.Find(g.CatalogId) is { Placement: Placement.Floor } && Snapper.OverlapsWalls(g, PlanModel.For(Vm.Committed));
        _gizmo = _style == ModelStyle.Blueprint && Vm.Tool == Tool.Select && ActualWidth > 10
            ? ModelGizmo.For(Vm.Document, Vm.Selection, ViewCamera(), ActualHeight / Framing(_pose), w => ToScreen(w)?.X ?? 0)
            : null;
        if (_gizmo is null)
        {
            _handle = GizmoHandle.None;
        }
        var section = ActiveSection;
        var light = LightFade;
        var sunPath = _style == ModelStyle.Blueprint && light > 0 && ActualWidth > 10 && section is null ? SunPath.For(Vm.Document) : null;
        // Only a settled diagram takes the pointer; one fading in or out is just drawn.
        _sunPath = ShowsSunPath && light >= 1 ? sunPath : null;
        if (_sunPath is null)
        {
            _sunHover = false;
        }
        _surface.Show(new ModelFrame(scene, _pose, Straight, CanvasTheme.Current(ActualTheme == ElementTheme.Dark),
            selected, Index(_hover), ghost, conflict, FrameAspect, Style: _style, Finish: _finish, FinishUniform: _finishUniform,
            Gizmo: _gizmo, ActiveHandle: _handle, Sunlight: light,
            SunPath: sunPath is null ? null : sunPath with { Hover = _sunHover, Active = _mode == Mode.Sun, Opacity = light },
            HighlightMaterial: Vm.HighlightMaterialId is { } m && Materials.Exists(m) ? Materials.IndexOf(m) : -1,
            Section: section, Levels: section is null ? null : SectionCut.Levels(Vm.Document, section)));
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

    /// <summary>Flies to a chosen framing (a saved viewpoint) and keeps it through resizes.</summary>
    public void GoTo(CameraPose target)
    {
        EndWalk();
        SectionView = false;
        _followLayout = false;
        AnimateTo(target);
    }

    public void AnimateTo(CameraPose target)
    {
        StopAnimation();
        if (_vm is null || Vm.ReduceMotion || ActualWidth < 10)
        {
            SetPose(target);
            return;
        }
        var from = _pose;
        _animationTarget = target;
        _animation = Motion.Animate(Motion.CameraMs, Motion.EaseInOut, t => SetPose(LensLerp(from, target, t)), () => _animationTarget = null);
    }

    private void StopAnimation()
    {
        _animation?.Stop();
        _animationTarget = null;
    }

    public CameraPose OverviewPose(double yaw = 0.62)
    {
        var doc = Vm.Document;
        var pts = doc.Walls.SelectMany(w => new[] { w.A, w.B }).Concat(doc.Items.Select(i => i.Position)).ToArray();
        var b = pts.Length == 0 ? (-2.0, -2.0, 2.0, 2.0) : Polygon.Bounds(pts);
        var center = new Vec3((b.Item1 + b.Item3) / 2, 0.4, (b.Item2 + b.Item4) / 2);
        var radius = Math.Max(2, new Vec2(b.Item3 - b.Item1, b.Item4 - b.Item2).Length / 2 + 0.6);
        var aspect = Math.Max(0.5, ActualWidth / Math.Max(1, ActualHeight));
        var fov = LensFov;
        if (_style == ModelStyle.Blueprint)
        {
            // The long lens is close to orthographic, so fit the projected box exactly: the sphere
            // estimate below crops tall, narrow views, where the plan's width sets the fit.
            var pose = new CameraPose(center, 1, yaw, 0.62, fov);
            var cam = new Camera(pose, aspect, false);
            var top = doc.Walls.Length == 0 ? doc.DefaultWallHeight : doc.Walls.Max(w => w.Height);
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            void Include(Vec3 w)
            {
                var d = w - center;
                var u = Vec3.Dot(d, cam.Right);
                var v = Vec3.Dot(d, cam.Up);
                (x0, x1, y0, y1) = (Math.Min(x0, u), Math.Max(x1, u), Math.Min(y0, v), Math.Max(y1, v));
            }
            foreach (var x in new[] { b.Item1, b.Item3 })
            foreach (var z in new[] { b.Item2, b.Item4 })
            foreach (var y in new[] { 0.0, top })
            {
                Include(new Vec3(x, y, z));
            }
            if (ShowsSunPath && SunPath.For(doc) is { } sun)
            {
                // The ring with its N, and the whole draggable arc.
                for (var k = 0; k < 24; k++)
                {
                    Include(sun.Compass(k * 15, 1.18));
                }
                for (var h = SunPath.FirstHour; h <= SunPath.LastHour; h += 0.5)
                {
                    Include(sun.At(h));
                }
            }
            var framing = Math.Max(y1 - y0, (x1 - x0) / aspect) * BlueprintFitMargin;
            var centred = pose with { Target = center + cam.Right * ((x0 + x1) / 2) + cam.Up * ((y0 + y1) / 2) };
            return WithDistanceFor(centred, framing);
        }
        if (FrameAspect is { } frame)
        {
            // Render stage: the whole room goes inside the guide (the image edges), not the whole view.
            var t = doc.Walls.Length == 0 ? 0 : doc.Walls.Max(w => w.Thickness) / 2;
            var wallTop = doc.Walls.Length == 0 ? doc.DefaultWallHeight : doc.Walls.Max(w => w.Height);
            return GuideFit((b.Item1 - t, b.Item2 - t, b.Item3 + t, b.Item4 + t), wallTop, center, yaw, 0.68, fov, frame);
        }
        var halfV = fov * Math.PI / 360;
        var halfH = Math.Atan(Math.Tan(halfV) * aspect);
        var distance = radius / Math.Sin(Math.Min(halfV, halfH)) * 0.92;
        // The blueprint lens looks down at close to the isometric angle (35°).
        return new CameraPose(center, distance, yaw, _style == ModelStyle.Blueprint ? 0.62 : 0.68, fov);
    }

    /// <summary>
    /// The Render stage's overview: the room's box, floor to wall tops, fitted inside the frame guide through the
    /// view's own lens, lens shift included, then centred in it. A bounding-sphere fit misses with straight
    /// verticals on: the shift moves the picture up and the near corner spills below the guide.
    /// </summary>
    private CameraPose GuideFit((double X0, double Z0, double X1, double Z1) box, double top, Vec3 center, double yaw, double pitch, double fov, double frame)
    {
        var (vw, vh) = (Math.Max(1, ActualWidth), Math.Max(1, ActualHeight));
        var gh = ModelPainter.FrameGuideScale * (vw / vh > frame ? vh : vw / frame);
        var (gx, gy) = (gh * frame / vw, gh / vh);
        Vec3[] corners = [.. from x in new[] { box.X0, box.X1 } from z in new[] { box.Z0, box.Z1 } from y in new[] { 0.0, top } select new Vec3(x, y, z)];
        Camera At(Vec3 target, double distance) => new(new CameraPose(target, distance, yaw, pitch, fov), vw / vh, Straight);

        // The box on the image in halves of the guide: inside it when every value is within ±1.
        (double X0, double X1, double Y0, double Y1)? Extent(Camera cam)
        {
            var (x0, x1, y0, y1) = (double.MaxValue, double.MinValue, double.MaxValue, double.MinValue);
            foreach (var p in corners)
            {
                var v = cam.ToView(p);
                if (v.Z < 0.05)
                {
                    return null;
                }
                var (x, y) = cam.ViewToNdc(v);
                (x0, x1, y0, y1) = (Math.Min(x0, x / gx), Math.Max(x1, x / gx), Math.Min(y0, y / gy), Math.Max(y1, y / gy));
            }
            return (x0, x1, y0, y1);
        }
        bool Fits(Vec3 target, double distance) => Extent(At(target, distance)) is { } e && e.X0 >= -1 && e.X1 <= 1 && e.Y0 >= -1 && e.Y1 <= 1;

        var (aim, dist) = (center, 200.0);
        for (var pass = 0; pass < 3; pass++)
        {
            var (lo, hi) = (0.1, 200.0);
            for (var i = 0; i < 48; i++)
            {
                var mid = Math.Sqrt(lo * hi);
                (lo, hi) = Fits(aim, mid) ? (lo, mid) : (mid, hi);
            }
            dist = hi;
            // Move the aim so the box sits in the middle of the guide, then fit again from there.
            var cam = At(aim, dist);
            if (Extent(cam) is not { } e)
            {
                break;
            }
            var depth = cam.ToView(aim).Z;
            aim += cam.Right * ((e.X0 + e.X1) / 2 * gx * depth * cam.TanHalf * cam.Aspect) + cam.Up * ((e.Y0 + e.Y1) / 2 * gy * depth * cam.TanHalf);
        }
        return new CameraPose(aim, dist, yaw, pitch, fov);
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
        EndWalk();
        var target = _framed && !_followLayout ? WithLens(_animationTarget ?? _pose, LensFov) : OverviewPose();
        _framed = true;
        SetPose(target with { Yaw = 0, Pitch = 1.45, Distance = target.Distance * 1.1 });
        AnimateTo(target);
    }

    /// <summary>Refits once the view has its new size: a fly-in from the plan, or a smooth reframe.</summary>
    public void RequestFit(bool flyIn)
    {
        _pendingFit = flyIn ? FlyIn : () => { if (_followLayout || !_framed) FrameAll(animate: _framed); };
        // When the view comes back at the size it had, no SizeChanged arrives: fit after the next layout.
        LayoutUpdated -= FitAfterLayout;
        LayoutUpdated += FitAfterLayout;
    }

    private void FitAfterLayout(object? sender, object e)
    {
        LayoutUpdated -= FitAfterLayout;
        if (_pendingFit is { } fit && ActualWidth > 10 && _vm is not null)
        {
            _pendingFit = null;
            fit();
        }
    }

    public void FrameAll(bool animate)
    {
        if (_vm is null)
        {
            return;
        }
        EndWalk();
        // From the section, frame from the angle the camera had before it: the section's own angle is side-on.
        var yaw = _beforeSection is { } before ? before.Pose.Yaw : _framed && animate ? _pose.Yaw : 0.62;
        SectionView = false;
        var pose = OverviewPose(yaw);
        if (animate) AnimateTo(pose); else SetPose(pose);
        _followLayout = true;
    }

    /// <summary>Flies to a room: from above for an overview, or to standing eye height in a corner.</summary>
    public void FrameRoom(string roomId, bool eyeLevel)
    {
        var room = Vm.Plan.FindRoom(roomId);
        if (room is null)
        {
            return;
        }
        EndWalk();
        SectionView = false;
        _followLayout = false;
        var (minX, minY, maxX, maxY) = Polygon.Bounds(room.Polygon);
        var c = room.LabelPoint;
        if (!eyeLevel)
        {
            var r = Math.Max(1.5, new Vec2(maxX - minX, maxY - minY).Length / 2);
            AnimateTo(WithLens(new CameraPose(new Vec3(c.X, 0.5, c.Y), r * 2.1, _pose.Yaw, 0.85, PerspectiveFov), LensFov));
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
        StopAnimation();
        if (_walking)
        {
            WalkWheel(delta);
            e.Handled = true;
            return;
        }
        _followLayout = false;
        // Zoom by framing height, so a wheel notch feels the same through the long lens and the wide one.
        SetPose(WithDistanceFor(_pose, Math.Clamp(Framing(_pose) * Math.Pow(1.0015, -delta), 0.5, 100)));
        e.Handled = true;
    }

    // ── Picking ────────────────────────────────────────────────────────────

    private Camera ViewCamera() => new(_pose, ActualWidth / Math.Max(1, ActualHeight), Straight);

    private Ray RayAt(Point p) => ViewCamera().RayAt(p.X / ActualWidth * 2 - 1, 1 - p.Y / ActualHeight * 2);

    /// <summary>Where a world point lands in the view, or null when it is behind the camera.</summary>
    private Point? ToScreen(Vec3 world)
    {
        var cam = ViewCamera();
        var v = cam.ToView(world);
        if (v.Z < 0.05)
        {
            return null;
        }
        var (x, y) = cam.ViewToNdc(v);
        return new Point((x + 1) * 0.5 * ActualWidth, (1 - y) * 0.5 * ActualHeight);
    }

    /// <summary>The gizmo handle under <paramref name="p"/>: a width handle, or the height pill (it drags).</summary>
    private GizmoHandle HitHandle(Point p)
    {
        if (_gizmo is not { } g)
        {
            return GizmoHandle.None;
        }
        static bool Near(Point? a, Point b, double r) => a is { } q && (q.X - b.X) * (q.X - b.X) + (q.Y - b.Y) * (q.Y - b.Y) <= r * r;
        if (Near(ToScreen(g.EndHandle), p, ModelGizmo.HandleHitRadius))
        {
            return GizmoHandle.WidthEnd;
        }
        if (Near(ToScreen(g.StartHandle), p, ModelGizmo.HandleHitRadius))
        {
            return GizmoHandle.WidthStart;
        }
        if (ToScreen(g.Height.A) is { } a && ToScreen(g.Height.B) is { } b)
        {
            var half = ModelGizmo.PillWidth(g.Height.Label, grip: true) / 2 + 4;
            var cx = (a.X + b.X) / 2;
            var cy = (a.Y + b.Y) / 2;
            if (Math.Abs(p.X - cx) <= half && Math.Abs(p.Y - cy) <= ModelGizmo.PillHeight / 2 + 4)
            {
                return GizmoHandle.Height;
            }
        }
        return GizmoHandle.None;
    }

    /// <summary>True when <paramref name="p"/> is on the sun or its time pill (both drag).</summary>
    private bool HitSun(Point p)
    {
        if (_sunPath is not { } s || ToScreen(s.Sun) is not { } q)
        {
            return false;
        }
        var dx = p.X - q.X;
        var dy = p.Y - q.Y;
        if (dx * dx + dy * dy <= SunPath.SunHitRadius * SunPath.SunHitRadius)
        {
            return true;
        }
        var (px, py) = SunPath.PillCentre((float)q.X, (float)q.Y);
        return Math.Abs(p.X - px) <= ModelGizmo.PillWidth(s.Label, grip: false) / 2 + 2 && Math.Abs(p.Y - py) <= ModelGizmo.PillHeight / 2 + 2;
    }

    /// <summary>
    /// The time whose sun lands nearest <paramref name="p"/> on screen, in <paramref name="minutes"/> steps.
    /// A small bias toward the current time keeps the drag on its side where the projected arc crosses itself.
    /// </summary>
    private double NearestSunTime(SunPath s, Point p, double minutes)
    {
        var best = s.Time;
        var bestScore = double.MaxValue;
        for (var t = SunPath.FirstHour; t <= SunPath.LastHour + 1e-9; t += 5 / 60.0)
        {
            if (ToScreen(s.At(t)) is not { } q)
            {
                continue;
            }
            var score = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y)) + 4 * Math.Abs(t - s.Time);
            if (score < bestScore)
            {
                (best, bestScore) = (t, score);
            }
        }
        return SunPath.Snap(best, minutes);
    }

    private void SetCursor(InputSystemCursorShape shape)
    {
        if (shape != _cursor)
        {
            _cursor = shape;
            ProtectedCursor = InputSystemCursor.Create(shape);
        }
    }

    private (Entity Entity, Hit Hit)? PickAt(Point p)
    {
        var scene = CurrentScene;
        var ray = RayAt(p);
        if (ActiveSection is { } s)
        {
            // What lies in front of the cut is not there: start the ray where it crosses the plane.
            var side = SectionCut.Side(s, ray.Origin.ToPlan());
            var rate = Vec2.Dot(ray.Dir.ToPlan(), s.Looking);
            if (side < 0)
            {
                if (rate <= 1e-9)
                {
                    return null;
                }
                ray = ray with { Origin = ray.Origin + ray.Dir * (-side / rate + 1e-4) };
            }
        }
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
        StopAnimation();
        var pt = e.GetCurrentPoint(this);
        _last = _pressPoint = pt.Position;
        CapturePointer(e.Pointer);
        e.Handled = true;
        if (_walking)
        {
            // The route a double-click set survives this press: Uno raises DoubleTapped before the second press arrives.
            _mode = Mode.Look;
            return;
        }
        if (pt.Properties.IsRightButtonPressed || pt.Properties.IsMiddleButtonPressed)
        {
            _mode = Mode.Pan;
            return;
        }

        if (_sunPath is { } sun && HitSun(pt.Position) && ToScreen(sun.Sun) is { } sunAt)
        {
            _mode = Mode.Sun;
            _sunHover = true;
            _sunGrab = new Point(sunAt.X - pt.Position.X, sunAt.Y - pt.Position.Y);
            Redraw();
            return;
        }

        if (_gizmo is { } gizmo && HitHandle(pt.Position) is var handle and not GizmoHandle.None)
        {
            BeginResize(gizmo, handle, pt.Position);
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
            case Mode.Look:
                if (Math.Abs(pt.X - _pressPoint.X) + Math.Abs(pt.Y - _pressPoint.Y) >= 4)
                {
                    // A real drag takes the view back from any route being walked.
                    _route = null;
                    Look(dx, dy);
                }
                return;
            case Mode.Orbit:
                _followLayout &= Math.Abs(pt.X - _pressPoint.X) + Math.Abs(pt.Y - _pressPoint.Y) < 4;
                SetPose(_pose with { Yaw = _pose.Yaw - dx * 0.008, Pitch = Math.Clamp(_pose.Pitch + dy * 0.006, -0.2, 1.48) });
                return;
            case Mode.Pan:
            {
                _followLayout = false;
                var right = new Vec3(Math.Cos(_pose.Yaw), 0, -Math.Sin(_pose.Yaw));
                var forward = new Vec3(-Math.Sin(_pose.Yaw), 0, -Math.Cos(_pose.Yaw));
                var k = Framing(_pose) / Math.Max(1, ActualHeight);
                SetPose(_pose with { Target = _pose.Target - right * (dx * k) + forward * (dy * k) });
                return;
            }
            case Mode.ResizeWidth when _gizmo is { } g:
            {
                if (FloorPoint(RayAt(pt), g.BaseY) is { } floor
                    && ModelGizmo.DragWidth(Vm.Committed, g.Target, _handle, floor + _resizeGrab, Step(e), (e.KeyModifiers & VirtualKeyModifiers.Menu) != 0 ? null : Vm.Snap) is { } doc)
                {
                    Vm.Preview(doc);
                }
                return;
            }
            case Mode.ResizeHeight when _gizmo is { } g:
            {
                // Project the pointer's travel onto the height line's direction on screen.
                var (vx, vy) = _heightPixelsPerMetre;
                var dx2 = pt.X - _pressPoint.X;
                var dy2 = pt.Y - _pressPoint.Y;
                var dh = (dx2 * vx + dy2 * vy) / Math.Max(1e-6, vx * vx + vy * vy);
                if (ModelGizmo.SetHeight(Vm.Committed, g.Target, _heightOriginal + dh, Step(e)) is { } doc)
                {
                    Vm.Preview(doc);
                }
                return;
            }
            case Mode.Sun when _sunPath is { } sun:
            {
                // Direct manipulation: the sun follows the pointer along its arc, with no easing.
                var minutes = (e.KeyModifiers & VirtualKeyModifiers.Shift) != 0 ? 15 : 5;
                var time = NearestSunTime(sun, new Point(pt.X + _sunGrab.X, pt.Y + _sunGrab.Y), minutes);
                if (Math.Abs(time - Vm.Document.ActiveScheme.Atmosphere.TimeOfDay) > 1e-6)
                {
                    var a = Vm.Committed.ActiveScheme.Atmosphere;
                    Vm.Preview(Edits.SetAtmosphere(Vm.Committed, a with { TimeOfDay = time }));
                }
                return;
            }
            case Mode.Sun:
                return;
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

        // Hover feedback: the sun first, then handles, then what a click would pick.
        var overSun = HitSun(pt);
        if (overSun != _sunHover)
        {
            _sunHover = overSun;
            Redraw();
        }
        if (overSun)
        {
            SetCursor(InputSystemCursorShape.Hand);
            return;
        }
        var overHandle = HitHandle(pt);
        if (overHandle != _handle)
        {
            _handle = overHandle;
            Redraw();
        }
        if (overHandle != GizmoHandle.None)
        {
            SetCursor(overHandle == GizmoHandle.Height ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.SizeWestEast);
            return;
        }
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
        SetCursor(hover is not null || Vm.Tool == Tool.Paint ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);
        if (hover != _hover)
        {
            _hover = hover;
            Redraw();
        }
    }

    private static double Step(PointerRoutedEventArgs e) => (e.KeyModifiers & VirtualKeyModifiers.Menu) != 0 ? 0.001 : 0.01;

    private void BeginResize(ModelGizmo g, GizmoHandle handle, Point at)
    {
        _handle = handle;
        if (handle == GizmoHandle.Height)
        {
            _mode = Mode.ResizeHeight;
            _heightOriginal = ModelGizmo.HeightOf(Vm.Committed, g.Target);
            var a = ToScreen(g.Height.A);
            var b = ToScreen(g.Height.A + Vec3.UnitY);
            _heightPixelsPerMetre = a is { } pa && b is { } pb ? (pb.X - pa.X, pb.Y - pa.Y) : (0, -100);
        }
        else
        {
            _mode = Mode.ResizeWidth;
            var handleAt = handle == GizmoHandle.WidthEnd ? g.EndHandle : g.StartHandle;
            var floor = FloorPoint(RayAt(at), g.BaseY) ?? handleAt.ToPlan();
            _resizeGrab = handleAt.ToPlan() - floor;
        }
        Redraw();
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
        if (_mode is Mode.ResizeWidth or Mode.ResizeHeight && _gizmo is { } g)
        {
            var doc = Vm.Document;
            if (commit && ModelGizmo.Changed(Vm.Committed, doc, g.Target))
            {
                Vm.Commit(doc, ModelGizmo.UndoLabel(doc, g.Target, _handle));
            }
            else
            {
                Vm.CancelPreview();
            }
            _handle = GizmoHandle.None;
        }
        if (_mode == Mode.Sun)
        {
            var moved = Math.Abs(Vm.Document.ActiveScheme.Atmosphere.TimeOfDay - Vm.Committed.ActiveScheme.Atmosphere.TimeOfDay) > 1e-6;
            if (commit && moved)
            {
                Vm.Commit(Vm.Document, "Set time of day");
            }
            else
            {
                Vm.CancelPreview();
            }
        }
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
        var redraw = _mode == Mode.Sun;
        _mode = Mode.None;
        _dragOriginal = null;
        _dragCurrent = null;
        if (redraw)
        {
            // The sun may have jumped back (Esc) from under the pointer: hover follows where it is now.
            _sunHover = false;
            Redraw();
            if (HitSun(_last))
            {
                _sunHover = true;
                Redraw();
            }
        }
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_walking)
        {
            WalkTo(e.GetPosition(this));
            return;
        }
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
        if (_walking)
        {
            return HandleWalkKey(key);
        }
        if (key == VirtualKey.G && ActualWidth > 10 && _vm is not null)
        {
            StartWalk();
            return true;
        }
        if (key == VirtualKey.Escape && _mode is Mode.MoveItem or Mode.ResizeWidth or Mode.ResizeHeight or Mode.Sun)
        {
            EndDrag(commit: false);
            return true;
        }
        return false;
    }
}
