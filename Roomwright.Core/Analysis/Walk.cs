using Roomwright.Core.Geometry;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Analysis;

/// <summary>
/// Walking through the plan at eye height: where a person can stand, a step that slides along what it
/// meets, and the route to a spot. Uses the study's floor grid, so walls, furniture, columns and stairs
/// all stop you, and doorways let you through.
/// </summary>
public static class Walk
{
    public const double EyeHeight = 1.6;

    /// <summary>Walking pace, in metres per second.</summary>
    public const double Speed = 1.2;

    /// <summary>The body's half-width: a spot needs this much clear floor around it.</summary>
    public const double BodyClearance = 0.25;

    public static bool CanStand(FloorGrid grid, Vec2 p) => CanStand(grid, grid.IndexOf(p));

    private static bool CanStand(FloorGrid grid, int i) =>
        i >= 0 && grid.Passable(i) && grid.Clear[i] >= BodyClearance - 1e-6;

    /// <summary>
    /// Moves by <paramref name="step"/> in sub-steps of half a cell, so nothing thin is stepped through.
    /// A blocked sub-step slides along the obstruction on one axis, or stops. From a spot that is already
    /// too tight (a doorway's jamb), any move that gains clearance is allowed, so you can always get out.
    /// </summary>
    public static Vec2 Step(FloorGrid grid, Vec2 from, Vec2 step)
    {
        var length = step.Length;
        if (length < 1e-9)
        {
            return from;
        }
        var count = Math.Max(1, (int)Math.Ceiling(length / (grid.Size / 2)));
        var d = step / count;
        var p = from;
        for (var k = 0; k < count; k++)
        {
            if (Allowed(grid, p, p + d))
            {
                p += d;
            }
            else if (Allowed(grid, p, new Vec2(p.X + d.X, p.Y)))
            {
                p = new Vec2(p.X + d.X, p.Y);
            }
            else if (Allowed(grid, p, new Vec2(p.X, p.Y + d.Y)))
            {
                p = new Vec2(p.X, p.Y + d.Y);
            }
            else
            {
                break;
            }
        }
        return p;
    }

    private static bool Allowed(FloorGrid grid, Vec2 from, Vec2 to)
    {
        var j = grid.IndexOf(to);
        if (CanStand(grid, j))
        {
            return true;
        }
        var i = grid.IndexOf(from);
        return i >= 0 && j >= 0 && !CanStand(grid, i) && grid.Passable(j) && grid.Clear[j] >= grid.Clear[i];
    }

    /// <summary>The standable spot nearest <paramref name="p"/> within <paramref name="within"/> metres, for a click on a piece or close to a wall.</summary>
    public static Vec2? NearestStand(FloorGrid grid, Vec2 p, double within = 1.0)
    {
        if (CanStand(grid, p))
        {
            return p;
        }
        var reach = (int)Math.Ceiling(within / grid.Size);
        var centre = grid.IndexOf(p);
        if (centre < 0)
        {
            return null;
        }
        int cx = centre % grid.Width, cy = centre / grid.Width;
        Vec2? best = null;
        var bestDistance = double.MaxValue;
        for (var y = Math.Max(0, cy - reach); y <= Math.Min(grid.Height - 1, cy + reach); y++)
        {
            for (var x = Math.Max(0, cx - reach); x <= Math.Min(grid.Width - 1, cx + reach); x++)
            {
                var i = y * grid.Width + x;
                if (!CanStand(grid, i))
                {
                    continue;
                }
                var c = grid.Center(i);
                var distance = c.DistanceTo(p);
                if (distance <= within && distance < bestDistance)
                {
                    best = c;
                    bestDistance = distance;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// The shortest walk from <paramref name="from"/> to <paramref name="to"/> over standable floor (A*
    /// over the grid's eight neighbours), pulled taut into straight runs. Starts at <paramref name="from"/>
    /// and ends at <paramref name="to"/>; null when there is no way through.
    /// </summary>
    public static IReadOnlyList<Vec2>? Route(FloorGrid grid, Vec2 from, Vec2 to)
    {
        var start = grid.IndexOf(from);
        var goal = grid.IndexOf(to);
        if (start < 0 || !CanStand(grid, goal))
        {
            return null;
        }
        if (start == goal)
        {
            return [from, to];
        }

        var cost = new double[grid.Count];
        Array.Fill(cost, double.MaxValue);
        var came = new int[grid.Count];
        Array.Fill(came, -1);
        var open = new PriorityQueue<int, double>();
        int gx = goal % grid.Width, gy = goal / grid.Width;
        double Heuristic(int i)
        {
            var dx = Math.Abs(i % grid.Width - gx);
            var dy = Math.Abs(i / grid.Width - gy);
            return Math.Max(dx, dy) + (Math.Sqrt(2) - 1) * Math.Min(dx, dy);
        }
        cost[start] = 0;
        open.Enqueue(start, Heuristic(start));
        Span<int> next = stackalloc int[8];
        Span<double> step = stackalloc double[8];
        var found = false;
        while (open.TryDequeue(out var i, out var priority))
        {
            if (i == goal)
            {
                found = true;
                break;
            }
            if (priority > cost[i] + Heuristic(i) + 1e-9)
            {
                continue;
            }
            var n = grid.Neighbours(i, next, step);
            for (var k = 0; k < n; k++)
            {
                var j = next[k];
                // The start may be a tight spot; every cell after it must fit a body.
                if (!CanStand(grid, j))
                {
                    continue;
                }
                var c = cost[i] + step[k];
                if (c < cost[j])
                {
                    cost[j] = c;
                    came[j] = i;
                    open.Enqueue(j, c + Heuristic(j));
                }
            }
        }
        if (!found)
        {
            return null;
        }

        var cells = new List<Vec2>();
        for (var i = goal; i != start; i = came[i])
        {
            cells.Add(grid.Center(i));
        }
        cells.Reverse();
        cells[^1] = to;

        // Pull the path taut: from each corner, run straight to the farthest point in clear sight.
        var route = new List<Vec2> { from };
        var anchor = from;
        var index = 0;
        while (index < cells.Count)
        {
            var far = index;
            for (var k = cells.Count - 1; k > index; k--)
            {
                if (Clear(grid, anchor, cells[k]))
                {
                    far = k;
                    break;
                }
            }
            anchor = cells[far];
            route.Add(anchor);
            index = far + 1;
        }
        return route;
    }

    /// <summary>True when the straight line between two points stays on standable floor.</summary>
    public static bool Clear(FloorGrid grid, Vec2 a, Vec2 b)
    {
        var count = Math.Max(1, (int)Math.Ceiling(a.DistanceTo(b) / (grid.Size / 2)));
        for (var k = 1; k <= count; k++)
        {
            if (!CanStand(grid, Vec2.Lerp(a, b, (double)k / count)))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The length of a route, in metres.</summary>
    public static double Length(IReadOnlyList<Vec2> route)
    {
        var total = 0.0;
        for (var i = 1; i < route.Count; i++)
        {
            total += route[i - 1].DistanceTo(route[i]);
        }
        return total;
    }

    /// <summary>
    /// Where a walk starts: just inside the entrance, facing into the home, or at the most open spot of
    /// the largest room when there is no entrance. Null when the plan has no floor to stand on.
    /// </summary>
    public static (Vec2 At, Vec2 Facing)? Start(Study study)
    {
        if (study.Grid is not { } grid)
        {
            return null;
        }
        if (study.Entry is { } entry)
        {
            var wall = entry.Shape.Wall;
            foreach (var side in new[] { wall.Normal, -wall.Normal })
            {
                var inside = entry.Shape.Center + side * 0.7;
                if (study.Plan.RoomAt(inside) is { } room && InsideTheDoor(study, grid, entry.Shape.Center, side, room) is { } at)
                {
                    return (at, side);
                }
            }
        }
        var largest = study.Rooms.Where(r => r.Heart is not null).OrderByDescending(r => r.Room.Area).FirstOrDefault();
        if (largest?.Heart is { } heart)
        {
            var facing = (largest.Room.LabelPoint - heart).Length > 0.2 ? (largest.Room.LabelPoint - heart).Normalized() : new Vec2(0, -1);
            return (heart, facing);
        }
        return null;
    }

    /// <summary>
    /// Where to stand just inside a door: about 0.7 m in, shifted along the wall when something stands in the way,
    /// so the first step forward goes somewhere. Each spot scores its clear run ahead, less what it strays from 0.7 m in.
    /// </summary>
    private static Vec2? InsideTheDoor(Study study, FloorGrid grid, Vec2 door, Vec2 inward, RoomShape room)
    {
        var across = inward.Perp();
        Vec2? best = null;
        var bestScore = double.NegativeInfinity;
        for (var depth = 0.4; depth <= 1.4 + 1e-9; depth += 0.1)
        {
            for (var shift = -0.8; shift <= 0.8 + 1e-9; shift += 0.1)
            {
                var p = door + inward * depth + across * shift;
                if (!CanStand(grid, p) || study.Plan.RoomAt(p)?.Info.Id != room.Info.Id)
                {
                    continue;
                }
                var score = ClearRun(grid, p, inward, 2.0) - 0.8 * (Math.Abs(shift) + Math.Abs(depth - 0.7));
                if (score > bestScore)
                {
                    bestScore = score;
                    best = p;
                }
            }
        }
        return best;
    }

    /// <summary>How far you can walk straight on from <paramref name="from"/> along a unit direction, up to <paramref name="limit"/>.</summary>
    public static double ClearRun(FloorGrid grid, Vec2 from, Vec2 direction, double limit)
    {
        var step = Standards.Cell / 2;
        var run = 0.0;
        while (run < limit && CanStand(grid, from + direction * (run + step)))
        {
            run += step;
        }
        return Math.Min(run, limit);
    }
}
