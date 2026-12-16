using System.Collections.Immutable;
using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;

namespace Roomwright.Core.Plan;

public enum SnapKind
{
    None,
    Grid,
    Endpoint,
    Midpoint,
    OnWall,
    Guide,
    Angle,
    Intersection,
    WallFace,
}

/// <summary>
/// Which snaps are on. <see cref="Guides"/> lines a wall being drawn up with existing points; <see cref="Pieces"/>
/// lines a piece up with its neighbours and butts pieces end to end along a wall.
/// </summary>
public sealed record SnapSettings(bool Grid = true, bool Walls = true, bool Angles = true, bool Guides = true, bool Pieces = true);

/// <summary>A dashed alignment guide to draw, from the point it aligns with to the snapped point.</summary>
public readonly record struct GuideLine(Vec2 From, Vec2 To);

public sealed record SnapResult(Vec2 Point, SnapKind Kind, ImmutableArray<GuideLine> Guides, string? WallId = null, double? AngleDegrees = null)
{
    public static SnapResult Free(Vec2 p) => new(p, SnapKind.None, []);
}

/// <summary>Result of snapping a dragged item: where it lands, and which wall face (if any) it sits against.</summary>
public sealed record ItemSnap(Item Item, ImmutableArray<GuideLine> Guides, WallFace? Face, bool OverlapsWall);

/// <summary>A clearance callout from an item edge to the nearest wall face.</summary>
public readonly record struct Clearance(Vec2 From, Vec2 To, double Distance);

/// <summary>
/// Snapping rules for the plan. Priorities, highest first: wall ends, an angle ray meeting a wall or a
/// guide, wall midpoints and wall lines, angle + length on the grid, alignment guides, the grid.
/// Tolerances are in metres and come from the canvas (a fixed number of screen pixels at the current zoom).
/// </summary>
public static class Snapper
{
    public static SnapResult SnapPoint(
        Vec2 cursor,
        Vec2? anchor,
        IReadOnlyList<Wall> walls,
        IReadOnlyList<Vec2> extraPoints,
        SnapSettings settings,
        double tolerance,
        double gridStep,
        bool constrain45 = false)
    {
        var points = new List<Vec2>(walls.Count * 2 + extraPoints.Count);
        foreach (var w in walls)
        {
            points.Add(w.A);
            points.Add(w.B);
        }
        points.AddRange(extraPoints);

        double? AngleTo(Vec2 p) => anchor is { } a && a.DistanceTo(p) > 1e-6
            ? NormalizeDegrees(Math.Atan2(p.Y - a.Y, p.X - a.X) * 180 / Math.PI)
            : null;

        // 1. Wall ends and chain points.
        if (settings.Walls && !constrain45)
        {
            var best = Nearest(points, cursor, tolerance, anchor);
            if (best is { } e)
            {
                return new SnapResult(e, SnapKind.Endpoint, [], null, AngleTo(e));
            }
        }

        // 2. Angle ray from the anchor.
        Vec2? rayDir = null;
        double? rayAngle = null;
        if (anchor is { } an)
        {
            var v = cursor - an;
            var len = v.Length;
            if (len > 1e-6)
            {
                var ang = Math.Atan2(v.Y, v.X) * 180 / Math.PI;
                var step = constrain45 ? 45 : 15;
                var snapped = Math.Round(ang / step) * step;
                var angleTolerance = Math.Max(2.5, Math.Atan2(tolerance, len) * 180 / Math.PI);
                if (constrain45 || (settings.Angles && Math.Abs(ang - snapped) <= angleTolerance))
                {
                    var rad = snapped * Math.PI / 180;
                    rayDir = new Vec2(Math.Cos(rad), Math.Sin(rad));
                    rayAngle = NormalizeDegrees(snapped);
                }
            }
        }

        // 3. Walls: the angle ray meeting a wall, a midpoint, or the wall line itself.
        Wall? nearWall = null;
        if (settings.Walls)
        {
            var bestDistance = tolerance;
            foreach (var w in walls)
            {
                var d = Segment.Distance(w.A, w.B, cursor);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    nearWall = w;
                }
            }
            if (nearWall is not null)
            {
                if (rayDir is { } rd && anchor is { } a2 &&
                    Segment.LineIntersect(a2, rd, nearWall.A, nearWall.B - nearWall.A, out var hit) &&
                    hit.DistanceTo(cursor) < tolerance * 1.5 &&
                    Segment.Distance(nearWall.A, nearWall.B, hit) < 1e-6)
                {
                    return new SnapResult(hit, SnapKind.OnWall, [], nearWall.Id, rayAngle);
                }
                var mid = Vec2.Lerp(nearWall.A, nearWall.B, 0.5);
                if (!constrain45 && mid.DistanceTo(cursor) < tolerance)
                {
                    return new SnapResult(mid, SnapKind.Midpoint, [], nearWall.Id, AngleTo(mid));
                }
            }
        }

        // 4. Guides: x or y aligned with an existing point.
        Vec2? gx = null, gy = null;
        if (settings.Guides)
        {
            var guidePoints = anchor is { } a3 ? points.Append(a3) : points;
            double bx = tolerance, by = tolerance;
            foreach (var p in guidePoints)
            {
                if (p.DistanceTo(cursor) < 1e-9)
                {
                    continue;
                }
                var dx = Math.Abs(p.X - cursor.X);
                var dy = Math.Abs(p.Y - cursor.Y);
                if (dx < bx)
                {
                    bx = dx;
                    gx = p;
                }
                if (dy < by)
                {
                    by = dy;
                    gy = p;
                }
            }
        }

        if (rayDir is { } dir && anchor is { } origin)
        {
            var along = Vec2.Dot(cursor - origin, dir);
            var proj = origin + dir * along;
            // The ray crossing a guide.
            if (gx is { } px && Math.Abs(dir.X) > 1e-6)
            {
                var q = origin + dir * ((px.X - origin.X) / dir.X);
                if (q.DistanceTo(proj) < tolerance && Vec2.Dot(q - origin, dir) > 0)
                {
                    return new SnapResult(q, SnapKind.Intersection, [new GuideLine(px, q)], null, rayAngle);
                }
            }
            if (gy is { } py && Math.Abs(dir.Y) > 1e-6)
            {
                var q = origin + dir * ((py.Y - origin.Y) / dir.Y);
                if (q.DistanceTo(proj) < tolerance && Vec2.Dot(q - origin, dir) > 0)
                {
                    return new SnapResult(q, SnapKind.Intersection, [new GuideLine(py, q)], null, rayAngle);
                }
            }
            if (nearWall is not null)
            {
                return new SnapResult(Segment.ClosestPoint(nearWall.A, nearWall.B, cursor), SnapKind.OnWall, [], nearWall.Id, AngleTo(cursor));
            }
            if (settings.Grid && gridStep > 0)
            {
                along = Math.Round(along / gridStep) * gridStep;
            }
            return new SnapResult(origin + dir * along, SnapKind.Angle, [], null, rayAngle);
        }

        if (nearWall is not null)
        {
            var onWall = Segment.ClosestPoint(nearWall.A, nearWall.B, cursor);
            return new SnapResult(onWall, SnapKind.OnWall, [], nearWall.Id, AngleTo(onWall));
        }

        if (gx is not null || gy is not null)
        {
            var x = gx?.X ?? (settings.Grid ? RoundTo(cursor.X, gridStep) : cursor.X);
            var y = gy?.Y ?? (settings.Grid ? RoundTo(cursor.Y, gridStep) : cursor.Y);
            var p = new Vec2(x, y);
            var guides = ImmutableArray.CreateBuilder<GuideLine>();
            if (gx is { } g1)
            {
                guides.Add(new GuideLine(g1, p));
            }
            if (gy is { } g2)
            {
                guides.Add(new GuideLine(g2, p));
            }
            return new SnapResult(p, SnapKind.Guide, guides.ToImmutable(), null, AngleTo(p));
        }

        if (settings.Grid && gridStep > 0)
        {
            var g = new Vec2(RoundTo(cursor.X, gridStep), RoundTo(cursor.Y, gridStep));
            return new SnapResult(g, SnapKind.Grid, [], null, AngleTo(g));
        }
        return new SnapResult(cursor, SnapKind.None, [], null, AngleTo(cursor));
    }

    /// <summary>Finds the wall under the cursor and the opening offset along it, snapped to the wall's centre and to 5 cm steps.</summary>
    public static (Wall Wall, double Offset)? SnapOpening(Vec2 cursor, IReadOnlyList<Wall> walls, double width, double tolerance, bool grid)
    {
        Wall? best = null;
        var bestDistance = tolerance;
        foreach (var w in walls)
        {
            var d = Segment.Distance(w.A, w.B, cursor);
            if (d < bestDistance && w.Length > width + 0.1)
            {
                best = w;
                bestDistance = d;
            }
        }
        if (best is null)
        {
            return null;
        }
        var offset = Segment.ClosestT(best.A, best.B, cursor) * best.Length;
        var center = best.Length / 2;
        if (Math.Abs(offset - center) < tolerance)
        {
            offset = center;
        }
        else if (grid)
        {
            offset = Math.Round(offset / 0.05) * 0.05;
        }
        var half = width / 2 + 0.05;
        offset = Math.Clamp(offset, half, Math.Max(half, best.Length - half));
        return (best, offset);
    }

    /// <summary>
    /// Snaps a dragged item. Wall-hugging items (sofas, beds, counters) turn their back to a nearby wall face,
    /// sit flush against it and slide along it to the nearest joint: the face's centre, either end of the face,
    /// or the end of a piece in the strip they stand in, which is how counters butt into a run and into the
    /// front of the run on the next wall. Other items align their centre and edges with neighbours.
    /// </summary>
    public static ItemSnap SnapItem(Item item, bool hugsWalls, PlanModel plan, IReadOnlyList<Item> others, SnapSettings settings, double tolerance)
    {
        var guides = ImmutableArray.CreateBuilder<GuideLine>();
        WallFace? face = null;
        var placed = item;

        if (settings.Walls && hugsWalls)
        {
            var reach = Math.Max(0.35, tolerance * 2);
            var bestScore = double.MaxValue;
            foreach (var f in plan.Faces)
            {
                if (f.RoomId is null)
                {
                    continue;
                }
                var dirF = (f.B - f.A).Normalized();
                var along = Vec2.Dot(item.Position - f.A, dirF);
                var length = f.A.DistanceTo(f.B);
                if (along < 0 || along > length)
                {
                    continue;
                }
                // Distance from the face to the item centre, measured on the room side.
                var dist = Vec2.Dot(item.Position - f.A, f.Normal);
                if (dist < -0.05)
                {
                    continue;
                }
                var gap = Math.Abs(dist - item.Depth / 2);
                if (gap < reach && gap < bestScore)
                {
                    bestScore = gap;
                    face = f;
                }
            }

            if (face is { } wf)
            {
                var dirF = (wf.B - wf.A).Normalized();
                var length = wf.A.DistanceTo(wf.B);
                var along = Math.Clamp(Vec2.Dot(item.Position - wf.A, dirF), item.Width / 2, Math.Max(item.Width / 2, length - item.Width / 2));
                var rotation = Math.Atan2(-wf.Normal.X, wf.Normal.Y) * 180 / Math.PI; // front (0,1) rotated onto the face normal
                var position = wf.A + dirF * along + wf.Normal * (item.Depth / 2 + 0.004);
                placed = item with { Position = position, Rotation = NormalizeDegrees(rotation) };
                if (Joint(placed, wf, others, settings, tolerance) is var (shift, jointX))
                {
                    guides.Add(new GuideLine(placed.LocalToPlan(new Vec2(jointX, -placed.Depth / 2 + 0.02)), placed.LocalToPlan(new Vec2(jointX, placed.Depth / 2 + 0.25))));
                    placed = placed with { Position = placed.LocalToPlan(new Vec2(shift, 0)) };
                }
            }
        }

        if (settings.Pieces && face is null)
        {
            var (minX, minY, maxX, maxY) = Polygon.Bounds(placed.Footprint());
            var xs = new[] { minX, (minX + maxX) / 2, maxX };
            var ys = new[] { minY, (minY + maxY) / 2, maxY };
            double bestDx = tolerance, bestDy = tolerance, shiftX = 0, shiftY = 0;
            GuideLine? guideX = null, guideY = null;
            foreach (var o in others)
            {
                if (o.Id == item.Id)
                {
                    continue;
                }
                var (oMinX, oMinY, oMaxX, oMaxY) = Polygon.Bounds(o.Footprint());
                var oxs = new[] { oMinX, (oMinX + oMaxX) / 2, oMaxX };
                var oys = new[] { oMinY, (oMinY + oMaxY) / 2, oMaxY };
                for (var i = 0; i < 3; i++)
                {
                    for (var j = 0; j < 3; j++)
                    {
                        if ((i == 1) != (j == 1))
                        {
                            continue; // centres align with centres, edges with edges
                        }
                        var dx = oxs[j] - xs[i];
                        if (Math.Abs(dx) < bestDx)
                        {
                            bestDx = Math.Abs(dx);
                            shiftX = dx;
                            guideX = new GuideLine(new Vec2(oxs[j], (oMinY + oMaxY) / 2), new Vec2(oxs[j], (minY + maxY) / 2));
                        }
                        var dy = oys[j] - ys[i];
                        if (Math.Abs(dy) < bestDy)
                        {
                            bestDy = Math.Abs(dy);
                            shiftY = dy;
                            guideY = new GuideLine(new Vec2((oMinX + oMaxX) / 2, oys[j]), new Vec2((minX + maxX) / 2, oys[j]));
                        }
                    }
                }
            }
            if (guideX is { } gxl)
            {
                placed = placed with { Position = placed.Position + new Vec2(shiftX, 0) };
                guides.Add(gxl with { To = gxl.To + new Vec2(0, shiftY) });
            }
            if (guideY is { } gyl)
            {
                placed = placed with { Position = placed.Position + new Vec2(0, shiftY) };
                guides.Add(gyl with { To = gyl.To + new Vec2(shiftX, 0) });
            }
        }

        if (face is null && guides.Count == 0 && settings.Grid)
        {
            placed = placed with { Position = new Vec2(RoundTo(placed.Position.X, 0.05), RoundTo(placed.Position.Y, 0.05)) };
        }

        return new ItemSnap(placed, guides.ToImmutable(), face, OverlapsWalls(placed, plan));
    }

    /// <summary>
    /// The slide along its wall that brings a piece to the nearest joint within <paramref name="tolerance"/>, and
    /// where the joint lies (both in the piece's own x). A slide that would push it into a neighbour is skipped.
    /// </summary>
    private static (double Shift, double JointX)? Joint(Item placed, WallFace face, IReadOnlyList<Item> others, SnapSettings settings, double tolerance)
    {
        var hw = placed.Width / 2;
        var (left, right, blocks) = Limits(placed, face, others, settings.Pieces);
        var candidates = new List<(double Shift, double JointX)>();
        if (settings.Walls)
        {
            var centre = placed.PlanToLocal(Vec2.Lerp(face.A, face.B, 0.5)).X;
            candidates.Add((centre, centre));
        }
        candidates.AddRange(left.Select(x => (x + hw, x)));
        candidates.AddRange(right.Select(x => (x - hw, x)));
        (double Shift, double JointX)? best = null;
        foreach (var c in candidates)
        {
            var (x0, x1) = (c.Shift - hw, c.Shift + hw);
            if (Math.Abs(c.Shift) <= tolerance && (best is null || Math.Abs(c.Shift) < Math.Abs(best.Value.Shift) - 1e-9)
                && !blocks.Any(b => Math.Min(x1, b.X1) - Math.Max(x0, b.X0) > 0.005))
            {
                best = c;
            }
        }
        return best;
    }

    /// <summary>
    /// What bounds a piece along its back, in its own x: the ends of the wall face it backs onto, and the ends of
    /// every other piece that stands in its strip (overlapping it in depth and in height). Left limits stop its
    /// left end, right limits its right end, and blocks are the spans it must not slide into.
    /// </summary>
    private static (List<double> Left, List<double> Right, List<(double X0, double X1)> Blocks) Limits(Item placed, WallFace? face, IReadOnlyList<Item> others, bool pieces)
    {
        var hd = placed.Depth / 2;
        var left = new List<double>();
        var right = new List<double>();
        var blocks = new List<(double X0, double X1)>();
        if (face is { } f)
        {
            var (a, b) = (placed.PlanToLocal(f.A).X, placed.PlanToLocal(f.B).X);
            left.Add(Math.Min(a, b));
            right.Add(Math.Max(a, b));
        }
        if (!pieces)
        {
            return (left, right, blocks);
        }
        foreach (var o in others)
        {
            if (o.Id == placed.Id || o.Elevation >= placed.Elevation + placed.Height - 1e-3 || placed.Elevation >= o.Elevation + o.Height - 1e-3)
            {
                continue;
            }
            var (x0, y0, x1, y1) = Polygon.Bounds([.. o.Footprint().Select(placed.PlanToLocal)]);
            if (y1 <= -hd + 0.01 || y0 >= hd - 0.01)
            {
                continue;
            }
            left.Add(x1);
            right.Add(x0);
            blocks.Add((x0, x1));
        }
        return (left, right, blocks);
    }

    /// <summary>The wall face a piece backs onto: one looking the way the piece faces, with the piece's back within 3 cm of it.</summary>
    private static WallFace? BackFace(Item item, PlanModel plan)
    {
        var front = new Vec2(0, 1).Rotate(item.RotationRadians);
        foreach (var f in plan.Faces)
        {
            if (f.RoomId is null || Vec2.Dot(f.Normal, front) < 0.995)
            {
                continue;
            }
            var along = Vec2.Dot(item.Position - f.A, (f.B - f.A).Normalized());
            var back = Vec2.Dot(item.Position - f.A, f.Normal) - item.Depth / 2;
            if (along >= 0 && along <= f.A.DistanceTo(f.B) && Math.Abs(back) < 0.03)
            {
                return f;
            }
        }
        return null;
    }

    /// <summary>
    /// The width a piece takes when one end is dragged to <paramref name="width"/> from the other: the nearest joint
    /// within <paramref name="tolerance"/> (an end of the wall it backs onto, or a neighbour in its strip) when
    /// pieces snap, else a whole number of <paramref name="module"/>. Returns the joint as a guide when it found one.
    /// </summary>
    public static (double Width, GuideLine? Joint) SnapWidth(Item item, bool movingRight, double width, PlanModel plan, IReadOnlyList<Item> others, SnapSettings settings, double module, double tolerance)
    {
        var fixedX = movingRight ? -item.Width / 2 : item.Width / 2;
        var sign = movingRight ? 1 : -1;
        var end = fixedX + sign * width;
        if (settings.Pieces)
        {
            var (left, right, _) = Limits(item, BackFace(item, plan), others, pieces: true);
            double? best = null;
            foreach (var x in movingRight ? right : left)
            {
                if (sign * (x - fixedX) >= 0.1 && Math.Abs(x - end) <= tolerance && (best is null || Math.Abs(x - end) < Math.Abs(best.Value - end)))
                {
                    best = x;
                }
            }
            if (best is { } joint)
            {
                var guide = new GuideLine(item.LocalToPlan(new Vec2(joint, -item.Depth / 2 + 0.02)), item.LocalToPlan(new Vec2(joint, item.Depth / 2 + 0.25)));
                return (Math.Abs(joint - fixedX), guide);
            }
        }
        return (RoundTo(width, module), null);
    }

    /// <summary>The step a resize rounds to: the 15 cm cabinet module (3 in in imperial) for kitchen cabinetry, else 1 cm.</summary>
    public static double ModuleFor(string catalogId, UnitSystem units) =>
        Furniture.BaseOf(catalogId) is "kitchen-run" or "wall-cabinets" or "island" or "oven-tower" or "pantry"
            ? units is UnitSystem.FeetInches or UnitSystem.Inches ? 3 * 0.0254 : 0.15
            : 0.01;

    public static bool OverlapsWalls(Item item, PlanModel plan)
    {
        var fp = item.Footprint();
        foreach (var quad in plan.Footprints.Values)
        {
            if (Polygon.IsConvex(quad) && Polygon.ConvexOverlap(fp, quad, 0.01))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Distances from each side of the item to the first wall face in that direction (item-local axes).</summary>
    public static List<Clearance> Clearances(Item item, PlanModel plan, double maxDistance = 6)
    {
        var result = new List<Clearance>();
        var hw = item.Width / 2;
        var hd = item.Depth / 2;
        var sides = new (Vec2 Local, Vec2 Dir)[]
        {
            (new Vec2(hw, 0), new Vec2(1, 0)),
            (new Vec2(-hw, 0), new Vec2(-1, 0)),
            (new Vec2(0, hd), new Vec2(0, 1)),
            (new Vec2(0, -hd), new Vec2(0, -1)),
        };
        foreach (var (local, ldir) in sides)
        {
            var from = item.LocalToPlan(local);
            var dir = ldir.Rotate(item.RotationRadians);
            var best = maxDistance;
            foreach (var f in plan.Faces)
            {
                if (Vec2.Dot(f.Normal, dir) > -0.2)
                {
                    continue; // only faces looking back at the item
                }
                var t = Segment.RayDistance(from, dir, f.A, f.B);
                if (t < best)
                {
                    best = t;
                }
            }
            if (best < maxDistance && best > 0.005)
            {
                result.Add(new Clearance(from, from + dir * best, best));
            }
        }
        return result;
    }

    private static Vec2? Nearest(IEnumerable<Vec2> points, Vec2 cursor, double tolerance, Vec2? exclude)
    {
        Vec2? best = null;
        var bestDistance = tolerance;
        foreach (var p in points)
        {
            if (exclude is { } ex && ex.DistanceTo(p) < 1e-9)
            {
                continue;
            }
            var d = p.DistanceTo(cursor);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = p;
            }
        }
        return best;
    }

    public static double RoundTo(double v, double step) => step > 0 ? Math.Round(v / step) * step : v;

    public static double NormalizeDegrees(double d)
    {
        d %= 360;
        if (d < 0)
        {
            d += 360;
        }
        return Math.Abs(d - 360) < 1e-9 ? 0 : d;
    }
}
