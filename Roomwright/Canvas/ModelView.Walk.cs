using Roomwright.Core.Analysis;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Windows.Foundation;
using Windows.System;

namespace Roomwright.Canvas;

/// <summary>
/// Walk mode: a first-person camera at 1.6 m. W A S D or the arrow keys move and turn at walking pace,
/// a drag looks around, the wheel steps, and a double-click walks the route to a spot. The study's floor
/// grid stops you at walls and furniture and lets you through doorways.
/// </summary>
public sealed partial class ModelView
{
    private const double WalkFov = 62;

    /// <summary>Turning speed on the arrow keys, in radians per second.</summary>
    private const double TurnRate = 1.6;

    private const double LookPerPixel = 0.005;

    /// <summary>A slight downward glance, the way people look ahead when they walk.</summary>
    private const double RestingPitch = -0.08;

    private const string WalkHint = "Walking at 1.6 m · W A S D or the arrow keys to move · drag to look around · double-click to walk there · G or Esc stops";

    private bool _walking;
    private Vec2 _walkAt;

    /// <summary>The way you face on the plan: (cos, sin) with plan Y pointing down the screen.</summary>
    private double _heading;

    private double _lookPitch;
    private readonly HashSet<VirtualKey> _held = [];
    private DispatcherTimer? _walkTimer;
    private long _walkTick;
    private IReadOnlyList<Vec2>? _route;
    private int _routeLeg;

    public bool Walking => _walking;

    public event Action? WalkingChanged;

    private static Vec2 FacingOf(double heading) => new(Math.Cos(heading), Math.Sin(heading));

    private CameraPose WalkPose()
    {
        var f = FacingOf(_heading);
        var eye = new Vec3(_walkAt.X, Walk.EyeHeight, _walkAt.Y);
        var forward = new Vec3(f.X * Math.Cos(_lookPitch), Math.Sin(_lookPitch), f.Y * Math.Cos(_lookPitch));
        return CameraPose.FromEyeTarget(eye, eye + forward, WalkFov);
    }

    public void ToggleWalk()
    {
        if (_walking)
        {
            EndWalk();
        }
        else
        {
            StartWalk();
        }
    }

    /// <summary>Steps into the plan: where the camera already stands at eye level, or else just inside the front door.</summary>
    public void StartWalk()
    {
        if (_vm is null || _walking)
        {
            return;
        }
        var study = Study.For(Vm.Document);
        if (study.Grid is not { } grid)
        {
            Vm.ShowToast("Draw a room to walk through it", null, null);
            return;
        }
        var eye = _pose.Eye;
        if (eye.Y < 2.2 && Walk.NearestStand(grid, eye.ToPlan(), 0.4) is { } here)
        {
            var look = (_pose.Target - eye).ToPlan();
            _walkAt = here;
            _heading = look.Length > 1e-6 ? Math.Atan2(look.Y, look.X) : 0;
        }
        else if (Walk.Start(study) is { } start)
        {
            _walkAt = start.At;
            _heading = Math.Atan2(start.Facing.Y, start.Facing.X);
        }
        else
        {
            Vm.ShowToast("There's nowhere to stand yet: draw a room with a door", null, null);
            return;
        }
        SectionView = false;
        _walking = true;
        _lookPitch = RestingPitch;
        _followLayout = false;
        _framed = true;
        _route = null;
        _held.Clear();
        WalkingChanged?.Invoke();
        Vm.Hint = WalkHint;
        AnimateTo(WalkPose());
        Focus(FocusState.Programmatic);
    }

    public void EndWalk()
    {
        if (!_walking)
        {
            return;
        }
        _walking = false;
        _route = null;
        _held.Clear();
        _walkTimer?.Stop();
        WalkingChanged?.Invoke();
        Vm.ResetHint();
        Redraw();
    }

    /// <summary>Keys while walking: movement keys are held (the timer reads them), G and Esc stop.</summary>
    private bool HandleWalkKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Escape:
            case VirtualKey.G:
                EndWalk();
                return true;
            case VirtualKey.W or VirtualKey.A or VirtualKey.S or VirtualKey.D
                or VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right:
                _held.Add(key);
                _route = null;
                RunWalkTimer();
                return true;
            default:
                return false;
        }
    }

    /// <summary>A key let go: the page forwards every key-up while walking.</summary>
    public void HandleKeyUp(VirtualKey key) => _held.Remove(key);

    private void RunWalkTimer()
    {
        if (_walkTimer is null)
        {
            _walkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            _walkTimer.Tick += (_, _) => WalkFrame();
        }
        if (!_walkTimer.IsEnabled)
        {
            StopAnimation();
            _walkTick = Environment.TickCount64;
            _walkTimer.Start();
        }
    }

    /// <summary>One frame of walking: held keys first, then any route being followed. Stops when there is nothing to do.</summary>
    private void WalkFrame()
    {
        var now = Environment.TickCount64;
        // Distance follows real time, so a slow frame walks as far; the cap only stops a jump after a stall.
        var dt = Math.Clamp((now - _walkTick) / 1000.0, 0, 0.25);
        _walkTick = now;
        if (!_walking || _vm is null || Study.For(Vm.Document).Grid is not { } grid)
        {
            _walkTimer?.Stop();
            return;
        }
        bool Held(VirtualKey a, VirtualKey b = VirtualKey.None) => _held.Contains(a) || (b != VirtualKey.None && _held.Contains(b));
        var ahead = (Held(VirtualKey.W, VirtualKey.Up) ? 1 : 0) - (Held(VirtualKey.S, VirtualKey.Down) ? 1 : 0);
        var side = (Held(VirtualKey.D) ? 1 : 0) - (Held(VirtualKey.A) ? 1 : 0);
        var turn = (Held(VirtualKey.Right) ? 1 : 0) - (Held(VirtualKey.Left) ? 1 : 0);

        if (ahead != 0 || side != 0 || turn != 0)
        {
            _heading += turn * TurnRate * dt;
            var f = FacingOf(_heading);
            var right = new Vec2(-f.Y, f.X);
            var move = f * ahead + right * side;
            if (move.Length > 1e-9)
            {
                _walkAt = Walk.Step(grid, _walkAt, move.Normalized() * (Walk.Speed * dt));
            }
            SetPose(WalkPose());
            return;
        }
        if (_route is { } route && _routeLeg < route.Count)
        {
            FollowRoute(route, Walk.Speed * dt, dt);
            SetPose(WalkPose());
            return;
        }
        _walkTimer?.Stop();
    }

    /// <summary>Walks up to <paramref name="distance"/> along the route, turning smoothly toward each leg.</summary>
    private void FollowRoute(IReadOnlyList<Vec2> route, double distance, double dt)
    {
        while (distance > 1e-9 && _routeLeg < route.Count)
        {
            var target = route[_routeLeg];
            var gap = _walkAt.DistanceTo(target);
            if (gap <= distance)
            {
                _walkAt = target;
                distance -= gap;
                _routeLeg++;
                continue;
            }
            var dir = (target - _walkAt) / gap;
            _walkAt += dir * distance;
            distance = 0;
            _heading = Approach(_heading, Math.Atan2(dir.Y, dir.X), 4.0 * dt);
        }
        _lookPitch += (RestingPitch - _lookPitch) * Math.Min(1, 6 * dt);
        if (_routeLeg >= route.Count)
        {
            _route = null;
        }
    }

    /// <summary>Turns an angle toward a target by at most <paramref name="step"/> radians, the short way round.</summary>
    private static double Approach(double from, double to, double step)
    {
        var d = Math.IEEERemainder(to - from, 2 * Math.PI);
        return from + Math.Clamp(d, -step, step);
    }

    /// <summary>Double-click while walking: walk the route to the floor under the pointer.</summary>
    private void WalkTo(Point p)
    {
        if (Study.For(Vm.Document).Grid is not { } grid)
        {
            return;
        }
        // What the pointer is on comes first, so a click on a wall stays this side of it; open floor
        // beyond the model falls back to the floor plane.
        Vec2? spot = PickAt(p) is { Hit: var hit } ? hit.Point.ToPlan() : FloorPoint(RayAt(p));
        if (spot is null || Walk.NearestStand(grid, spot.Value) is not { } goal || Walk.Route(grid, _walkAt, goal) is not { } route)
        {
            Vm.ShowToast("No way through to there", null, null);
            return;
        }
        if (Vm.ReduceMotion)
        {
            // A cut: arrive facing the way the last leg ran.
            var last = route.Count >= 2 ? route[^1] - route[^2] : FacingOf(_heading);
            _walkAt = goal;
            if (last.Length > 1e-6)
            {
                _heading = Math.Atan2(last.Y, last.X);
            }
            SetPose(WalkPose());
            return;
        }
        _route = route;
        _routeLeg = 1;
        _held.Clear();
        RunWalkTimer();
    }

    /// <summary>A wheel notch steps forward or back, as far as a step goes.</summary>
    private void WalkWheel(int delta)
    {
        if (Study.For(Vm.Document).Grid is not { } grid)
        {
            return;
        }
        _route = null;
        _walkAt = Walk.Step(grid, _walkAt, FacingOf(_heading) * (0.35 * delta / 120.0));
        SetPose(WalkPose());
    }

    private void Look(double dx, double dy)
    {
        // Grab the view: dragging right swings it left, as if turning the world by hand.
        _heading -= dx * LookPerPixel;
        _lookPitch = Math.Clamp(_lookPitch + dy * LookPerPixel, -1.2, 1.2);
        SetPose(WalkPose());
    }
}
