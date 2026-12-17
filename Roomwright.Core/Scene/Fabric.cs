using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Scene;

/// <summary>
/// The building's fabric at the furniture's density: floor seams, skirting, windows with sashes and
/// stools, doors with linings, architraves and ironmongery, columns with plinths and capitals, and
/// stairs with nosings, strings and a balustrade. Every solid is a real part the tracer sees, except
/// ironmongery, which is preview-only like furniture details. Marks ride the solid they lie on.
/// </summary>
internal sealed class Fabric
{
    public const double SkirtingHeight = 0.08;
    public const double SkirtingThickness = 0.012;
    public const double ArchitraveWidth = 0.07;
    public const double ArchitraveProud = 0.018;
    public const double LiningThickness = 0.02;
    public const double StoolThickness = 0.025;
    private const double PlinthHeight = 0.1;
    private const double LeafThickness = 0.04;

    /// <summary>The longest step along an arch: wall strips and the boxes of its trim follow the curve this finely.</summary>
    public const double ArchStep = 0.03;

    private readonly List<Prim> _prims;
    private readonly PlanModel _plan;

    /// <summary>Solids stop at this height: a wall cut down for a cutaway takes its trim with it.</summary>
    public double Cap = double.MaxValue;

    public Fabric(List<Prim> prims, PlanModel plan)
    {
        _prims = prims;
        _plan = plan;
    }

    public int TrimMaterial { get; init; }
    public int FrameMaterial { get; init; }
    public int GlassMaterial { get; init; }

    private static Surface Solid(int material, int entity) => new() { Material = material, Kind = SurfaceKind.Solid, Uv = UvMode.Box, Entity = entity };

    public PrismPrim? Prism(Vec2[] polygon, double y0, double y1, Surface surface, bool detail = false)
    {
        if (y0 >= Cap - 1e-6)
        {
            return null;
        }
        var prism = SceneBuilder.AddPrism(_prims, polygon, y0, Math.Min(y1, Cap), surface);
        if (prism is not null && detail)
        {
            prism.PreviewOnly = true;
        }
        return prism;
    }

    private BoxPrim? Box(Vec3 center, Vec3 along, Vec3 up, Vec3 half, Surface surface)
    {
        if (center.Y - half.Y > Cap)
        {
            return null;
        }
        var box = new BoxPrim(center, along, up, half) { Surface = surface };
        _prims.Add(box);
        return box;
    }

    /// <summary>
    /// A band along an arch, concentric with it from <paramref name="r0"/> to <paramref name="r1"/> outside its soffit
    /// (negative is inside), between two angles: short boxes joined end to end. <paramref name="place"/> maps the arch's
    /// frame (x across the opening, y up) into the world; <paramref name="across"/> is the band's third axis and
    /// <paramref name="half"/> its half-thickness along it. Returns each box with the angles it spans.
    /// </summary>
    private List<(BoxPrim Box, double From, double To)> ArcBand(ArchShape arch, double from, double to, double r0, double r1, Func<double, double, Vec3> place, double half, Surface surface)
    {
        var rm = (r0 + r1) / 2;
        var n = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) * (arch.Radius + Math.Max(r0, r1)) / ArchStep));
        var step = (to - from) / n;
        var boxes = new List<(BoxPrim?, double, double)>();
        for (var i = 0; i < n; i++)
        {
            var fa = from + step * i;
            var fb = fa + step;
            var (xa, ya) = arch.At(fa, rm);
            var (xb, yb) = arch.At(fb, rm);
            var pa = place(xa, ya);
            var pb = place(xb, yb);
            var fm = (fa + fb) / 2;
            var (xm, ym) = arch.At(fm, rm);
            var radial = place(xm + Math.Cos(fm), ym + Math.Sin(fm)) - place(xm, ym);
            // Long enough that neighbours meet on the outer edge too.
            var halfLength = (pb - pa).Length / 2 + Math.Abs(r1 - r0) / 2 * Math.Tan(Math.Abs(step) / 2);
            boxes.Add((Box((pa + pb) * 0.5, pb - pa, radial, new Vec3(halfLength, Math.Abs(r1 - r0) / 2, half), surface), fa, fb));
        }
        var result = new List<(BoxPrim, double, double)>();
        for (var i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].Item1 is not { } box)
            {
                continue;
            }
            box.JoinStart = i > 0 && boxes[i - 1].Item1 is not null;
            box.JoinEnd = i < boxes.Count - 1 && boxes[i + 1].Item1 is not null;
            result.Add((box, boxes[i].Item2, boxes[i].Item3));
        }
        return result;
    }

    /// <summary>A line on a solid's surface, clipped to the cap so a cut wall's trim keeps no floating marks.</summary>
    private void Line(Prim? host, Vec3 a, Vec3 b, MarkKind kind = MarkKind.Faint)
    {
        if (host is null)
        {
            return;
        }
        if (a.Y > Cap && b.Y > Cap)
        {
            return;
        }
        if (a.Y > Cap || b.Y > Cap)
        {
            var t = (Cap - a.Y) / (b.Y - a.Y);
            var c = Vec3.Lerp(a, b, t);
            (a, b) = a.Y > Cap ? (c, b) : (a, c);
        }
        host.AddMark(new SurfaceMark(a, b, kind));
    }

    private void Dot(Prim? host, Vec3 p)
    {
        if (host is not null && p.Y <= Cap)
        {
            host.AddMark(new SurfaceMark(p, p, MarkKind.Dot));
        }
    }

    /// <summary>Four lines round a rectangle on a face, given by a map from face coordinates to the world.</summary>
    private void Rect(Prim? host, Func<double, double, Vec3> at, double u0, double u1, double v0, double v1, MarkKind kind = MarkKind.Faint)
    {
        if (u1 - u0 < 0.002 || v1 - v0 < 0.002)
        {
            return;
        }
        Line(host, at(u0, v0), at(u1, v0), kind);
        Line(host, at(u1, v0), at(u1, v1), kind);
        Line(host, at(u1, v1), at(u0, v1), kind);
        Line(host, at(u0, v1), at(u0, v0), kind);
    }

    // ---------------------------------------------------------------- floors

    /// <summary>The floor finish's seams (boards, blocks, grout, strips) on a room's floor, clipped to the room.</summary>
    public void FloorSeams(FlatPolyPrim floor, MaterialDef material)
    {
        foreach (var (p, q, strong) in Textures.SeamsIn(material, floor.Polygon))
        {
            // A seam stops at a stairwell's edge and carries on past it.
            var spans = new List<(double From, double To)> { (0, 1) };
            foreach (var hole in floor.Holes)
            {
                foreach (var (h0, h1) in Polygon.Inside(hole, p, q))
                {
                    spans = spans.SelectMany(sp => h1 <= sp.From || h0 >= sp.To ? [sp] : new[] { (sp.From, h0), (h1, sp.To) }.Where(x => x.Item2 - x.Item1 > 1e-6)).ToList();
                }
            }
            foreach (var (t0, t1) in spans)
            {
                var a = Vec2.Lerp(p, q, t0);
                var b = Vec2.Lerp(p, q, t1);
                floor.AddMark(new SurfaceMark(new Vec3(a.X, floor.Y, a.Y), new Vec3(b.X, floor.Y, b.Y), strong ? MarkKind.Line : MarkKind.Faint));
            }
        }
    }

    // ---------------------------------------------------------------- skirting

    /// <summary>
    /// Skirting round a room: a board on every wall face, mitred at the corners, stopped at doorways
    /// (with their architraves), low windows, stair strings, columns and the <paramref name="standing"/>
    /// footprints of pieces pushed back into it, as a fitter cuts it round a run of cabinets.
    /// </summary>
    public void Skirting(RoomShape room, Func<Wall, int> wallEntity, IReadOnlyList<Vec2[]> standing)
    {
        var poly = Polygon.ToCounterClockwise(room.Polygon);
        var n = poly.Length;
        if (n < 3)
        {
            return;
        }
        var walls = new Wall?[n];
        var dirs = new Vec2[n];
        var normals = new Vec2[n];
        for (var i = 0; i < n; i++)
        {
            var p = poly[i];
            var q = poly[(i + 1) % n];
            dirs[i] = (q - p).Normalized();
            normals[i] = dirs[i].Perp();
            walls[i] = WallAlong(p, q);
        }
        // The face of each edge's wall, and the skirting's front, as offsets from the centreline.
        double Face(int i) => walls[i] is { } w ? w.Thickness / 2 : 0;
        Vec2 Corner(int i, double extra)
        {
            // Where edge i−1's offset line meets edge i's.
            var j = (i + n - 1) % n;
            var a = poly[i] + normals[j] * (Face(j) + extra);
            var b = poly[i] + normals[i] * (Face(i) + extra);
            if (Math.Abs(Vec2.Cross(dirs[j], dirs[i])) < 1e-6 || !Segment.LineIntersect(a, dirs[j], b, dirs[i], out var x))
            {
                return b;
            }
            return x;
        }

        var obstacles = _plan.Project.Stairs.Select(s => s.Footprint())
            .Concat(_plan.Project.Columns.Select(c => (c with { Width = c.Width + 0.04, Depth = c.Depth + 0.04 }).Footprint()))
            .Concat(standing)
            .ToList();

        for (var i = 0; i < n; i++)
        {
            if (walls[i] is not { } w)
            {
                continue;
            }
            var p = poly[i];
            var e = dirs[i];
            var nn = normals[i];
            var back0 = Corner(i, 0);
            var back1 = Corner((i + 1) % n, 0);
            var front0 = Corner(i, SkirtingThickness);
            var front1 = Corner((i + 1) % n, SkirtingThickness);
            double Along(Vec2 x) => Vec2.Dot(x - p, e);
            var sb0 = Along(back0);
            var sb1 = Along(back1);
            var sf0 = Along(front0);
            var sf1 = Along(front1);
            var face = Face(i);

            // Breaks along the edge, in metres from its start.
            var breaks = new List<(double, double)>();
            foreach (var os in _plan.Openings.Where(o => o.Wall.Id == w.Id && o.Opening.Sill < SkirtingHeight + 0.01))
            {
                var o = os.Opening;
                var margin = o.Kind == OpeningKind.Window ? 0 : ArchitraveWidth;
                var a = Along(w.PointAt(o.Offset - o.Width / 2 - margin));
                var b = Along(w.PointAt(o.Offset + o.Width / 2 + margin));
                breaks.Add((Math.Min(a, b), Math.Max(a, b)));
            }
            var lineFrom = p + nn * (face + SkirtingThickness / 2) + e * sf0;
            var lineTo = p + nn * (face + SkirtingThickness / 2) + e * sf1;
            foreach (var fp in obstacles)
            {
                foreach (var (t0, t1) in Polygon.Inside(fp, lineFrom, lineTo))
                {
                    breaks.Add((sf0 + (sf1 - sf0) * t0, sf0 + (sf1 - sf0) * t1));
                }
            }

            var pieces = Subtract(Math.Min(sb0, sf0), Math.Max(sb1, sf1), breaks);
            foreach (var (u0, u1) in pieces)
            {
                var s0b = Math.Max(u0, sb0);
                var s1b = Math.Min(u1, sb1);
                var s0f = Math.Max(u0, sf0);
                var s1f = Math.Min(u1, sf1);
                if (s1f - s0f < 0.02 || s1b - s0b < 0.02)
                {
                    continue;
                }
                Vec2 B(double s) => p + e * s + nn * face;
                Vec2 F(double s) => p + e * s + nn * (face + SkirtingThickness);
                var board = Prism([B(s0b), B(s1b), F(s1f), F(s0f)], 0, SkirtingHeight, Solid(TrimMaterial, wallEntity(w)));
                // The moulding: a bead line along the front, under the rounded top.
                var y = SkirtingHeight - 0.014;
                var f0 = F(s0f);
                var f1 = F(s1f);
                Line(board, new Vec3(f0.X, y, f0.Y), new Vec3(f1.X, y, f1.Y));
            }
        }
    }

    /// <summary>The wall whose centreline carries the room edge p→q, if any.</summary>
    private Wall? WallAlong(Vec2 p, Vec2 q)
    {
        foreach (var w in _plan.Project.Walls)
        {
            if (w.Length < 1e-6)
            {
                continue;
            }
            if (Segment.Distance(w.A, w.B, p) < 1e-3 && Segment.Distance(w.A, w.B, q) < 1e-3)
            {
                return w;
            }
        }
        return null;
    }

    private static List<(double, double)> Subtract(double from, double to, List<(double A, double B)> breaks)
    {
        var pieces = new List<(double, double)> { (from, to) };
        foreach (var (a, b) in breaks)
        {
            var next = new List<(double, double)>();
            foreach (var (u0, u1) in pieces)
            {
                if (b <= u0 || a >= u1)
                {
                    next.Add((u0, u1));
                    continue;
                }
                if (a > u0)
                {
                    next.Add((u0, a));
                }
                if (b < u1)
                {
                    next.Add((b, u1));
                }
            }
            pieces = next;
        }
        return pieces;
    }

    // ---------------------------------------------------------------- openings

    /// <summary>Wall axes for an opening: a along the wall from its start, n along its normal, y up.</summary>
    private readonly record struct Axes(Wall W)
    {
        public Vec2 P(double a, double n) => W.A + W.Direction * a + W.Normal * n;
        public Vec3 At(double a, double n, double y)
        {
            var p = P(a, n);
            return new Vec3(p.X, y, p.Y);
        }
        public Vec2[] Rect(double a0, double a1, double n0, double n1) =>
            [P(a0, Math.Min(n0, n1)), P(a1, Math.Min(n0, n1)), P(a1, Math.Max(n0, n1)), P(a0, Math.Max(n0, n1))];
    }

    /// <summary>The sides (+1 along the normal, −1 against it) of a wall that face a room.</summary>
    private IEnumerable<int> RoomSides(Wall w, double a)
    {
        var probe = w.Thickness / 2 + 0.2;
        var mid = w.PointAt(a);
        if (_plan.RoomAt(mid + w.Normal * probe) is not null)
        {
            yield return 1;
        }
        if (_plan.RoomAt(mid - w.Normal * probe) is not null)
        {
            yield return -1;
        }
    }

    /// <summary>A window: frame, one or two sashes with glazing beads and handles, a stool and apron inside, a sill outside.</summary>
    public void Window(OpeningShape os, double s0, double s1, int entity)
    {
        var o = os.Opening;
        var w = os.Wall;
        var ax = new Axes(w);
        var t = w.Thickness;
        var sill = o.Sill;
        var top = Math.Min(w.Height, o.Sill + o.Height);
        const double ft = 0.05;
        var fd = Math.Min(0.07, t * 0.8) / 2;
        var frame = Solid(FrameMaterial, entity);
        var rooms = RoomSides(w, (s0 + s1) / 2).ToList();

        // The frame, butt-jointed: head and sill members run through, jambs between.
        var head = Prism(ax.Rect(s0, s1, -fd, fd), top - ft, top, frame);
        var bottom = Prism(ax.Rect(s0, s1, -fd, fd), sill, sill + ft, frame);
        Prism(ax.Rect(s0, s0 + ft, -fd, fd), sill + ft, top - ft, frame);
        Prism(ax.Rect(s1 - ft, s1, -fd, fd), sill + ft, top - ft, frame);
        foreach (var side in rooms)
        {
            // Drainage slots on the sill member and the head's weather bar, seen from inside.
            var nf = side * fd;
            for (var k = 1; k <= 2; k++)
            {
                var a = s0 + (s1 - s0) * k / 3;
                Line(bottom, ax.At(a - 0.02, nf, sill + ft * 0.5), ax.At(a + 0.02, nf, sill + ft * 0.5), MarkKind.Line);
            }
            Line(head, ax.At(s0, nf, top - ft * 0.35), ax.At(s1, nf, top - ft * 0.35));
        }

        var i0 = s0 + ft;
        var i1 = s1 - ft;
        var y0 = sill + ft;
        var y1 = top - ft;
        var sashes = new List<(double A0, double A1, bool HandleAtEnd)>();
        if (i1 - i0 > 1.1)
        {
            var m = (s0 + s1) / 2;
            var mullion = Prism(ax.Rect(m - 0.025, m + 0.025, -fd, fd), y0, y1, frame);
            foreach (var side in rooms)
            {
                Line(mullion, ax.At(m, side * fd, y0), ax.At(m, side * fd, y1));
            }
            sashes.Add((i0, m - 0.025, true));
            sashes.Add((m + 0.025, i1, false));
        }
        else
        {
            sashes.Add((i0, i1, true));
        }

        const double sw = 0.045;
        const double bw = 0.06;
        var sd = Math.Min(0.026, fd * 0.75);
        var glass = new Surface { Material = GlassMaterial, Kind = SurfaceKind.Glass, Uv = UvMode.Box, Entity = entity };
        foreach (var (a0, a1, handleAtEnd) in sashes)
        {
            if (a1 - a0 < 2 * sw + 0.05 || y1 - y0 < sw + bw + 0.05)
            {
                continue;
            }
            var rail1 = Prism(ax.Rect(a0, a1, -sd, sd), y1 - sw, y1, frame);
            var rail0 = Prism(ax.Rect(a0, a1, -sd, sd), y0, y0 + bw, frame);
            var stileL = Prism(ax.Rect(a0, a0 + sw, -sd, sd), y0 + bw, y1 - sw, frame);
            var stileR = Prism(ax.Rect(a1 - sw, a1, -sd, sd), y0 + bw, y1 - sw, frame);
            Prism(ax.Rect(a0 + sw, a1 - sw, -0.004, 0.004), y0 + bw, y1 - sw, glass);
            foreach (var side in rooms)
            {
                // Glazing beads: a line round the glass on each member's face, meeting at the joints.
                var nf = side * sd;
                const double bead = 0.009;
                var ga0 = a0 + sw - bead;
                var ga1 = a1 - sw + bead;
                var gy0 = y0 + bw - bead;
                var gy1 = y1 - sw + bead;
                Line(rail1, ax.At(ga0, nf, gy1), ax.At(ga1, nf, gy1));
                Line(rail1, ax.At(ga0, nf, gy1), ax.At(ga0, nf, y1 - sw));
                Line(rail1, ax.At(ga1, nf, gy1), ax.At(ga1, nf, y1 - sw));
                Line(rail0, ax.At(ga0, nf, gy0), ax.At(ga1, nf, gy0));
                Line(rail0, ax.At(ga0, nf, gy0), ax.At(ga0, nf, y0 + bw));
                Line(rail0, ax.At(ga1, nf, gy0), ax.At(ga1, nf, y0 + bw));
                Line(stileL, ax.At(ga0, nf, y0 + bw), ax.At(ga0, nf, y1 - sw));
                Line(stileR, ax.At(ga1, nf, y0 + bw), ax.At(ga1, nf, y1 - sw));

                // The handle on the opening stile: a plate with two screws and a lever hanging down.
                var hc = handleAtEnd ? a1 - sw / 2 : a0 + sw / 2;
                var hy = (y0 + y1) / 2;
                var n0 = side * sd;
                var plate = Prism(ax.Rect(hc - 0.012, hc + 0.012, n0, n0 + side * 0.007), hy - 0.035, hy + 0.035, frame, detail: true);
                Dot(plate, ax.At(hc, n0 + side * 0.007, hy + 0.025));
                Dot(plate, ax.At(hc, n0 + side * 0.007, hy - 0.025));
                Prism(ax.Rect(hc - 0.006, hc + 0.006, n0 + side * 0.007, n0 + side * 0.03), hy - 0.006, hy + 0.006, frame, detail: true);
                Prism(ax.Rect(hc - 0.006, hc + 0.006, n0 + side * 0.022, n0 + side * 0.034), hy - 0.1, hy + 0.006, frame, detail: true);
            }
        }

        // Stool inside (or both sides of an interior window), sill outside.
        var outside = new[] { 1, -1 }.Where(s => !rooms.Contains(s));
        if (sill > StoolThickness + 0.01)
        {
            foreach (var side in rooms)
            {
                var face = side * t / 2;
                // Within the reveal only: horns would sink into the wall beside the opening.
                var stool = Prism(ax.Rect(s0, s1, 0, face + side * 0.025), sill - StoolThickness, sill, Solid(TrimMaterial, entity));
                var yb = sill - 0.006;
                Line(stool, ax.At(s0, face + side * 0.025, yb), ax.At(s1, face + side * 0.025, yb));
                if (sill - StoolThickness - 0.08 > SkirtingHeight + 0.1)
                {
                    var apron = Prism(ax.Rect(s0, s1, face, face + side * 0.012), sill - StoolThickness - 0.08, sill - StoolThickness, Solid(TrimMaterial, entity));
                    var yr = sill - StoolThickness - 0.08 + 0.016;
                    Line(apron, ax.At(s0, face + side * 0.012, yr), ax.At(s1, face + side * 0.012, yr));
                }
            }
            foreach (var side in outside)
            {
                var face = side * t / 2;
                var cill = Prism(ax.Rect(s0, s1, 0, face + side * 0.04), sill - StoolThickness, sill, frame);
                // A drip groove along the nose.
                Line(cill, ax.At(s0, face + side * 0.04, sill - StoolThickness * 0.4), ax.At(s1, face + side * 0.04, sill - StoolThickness * 0.4));
            }
        }
    }

    /// <summary>
    /// A door or a cased opening: a lining through the wall with stops, architraves on plinth blocks on
    /// each room face, a threshold, and for a door a panelled leaf standing open with hinges and levers.
    /// </summary>
    public void Doorway(OpeningShape os, double s0, double s1, int entity)
    {
        var o = os.Opening;
        var w = os.Wall;
        var ax = new Axes(w);
        var hn = w.Thickness / 2;
        var bottom = o.Sill;
        var top = Math.Min(w.Height, o.Sill + o.Height);
        var trim = Solid(TrimMaterial, entity);
        var isDoor = o.Kind == OpeningKind.Door;
        var swing = o.SwingToNormalSide ? 1 : -1;
        // An arched head: the jambs stop at the springing and the head's trim follows the curve.
        var arch = ArchShape.Of(o);
        var start = o.Offset - o.Width / 2;
        var spring = arch is null ? top : Math.Min(top, arch.Spring);
        var (arcFrom, arcTo) = arch is null ? (0.0, 0.0) : (Math.PI - arch.StartAngle, arch.StartAngle);
        Func<double, double, Vec3> OnWall(double n) => (x, y) => ax.At(start + x, n, y);

        // The lining, flush with both faces.
        Prism(ax.Rect(s0, s0 + LiningThickness, -hn, hn), bottom, spring, trim);
        Prism(ax.Rect(s1 - LiningThickness, s1, -hn, hn), bottom, spring, trim);
        if (arch is null)
        {
            Prism(ax.Rect(s0, s1, -hn, hn), top - LiningThickness, top, trim);
        }
        else
        {
            ArcBand(arch, arcFrom, arcTo, -LiningThickness, 0, OnWall(0), hn, trim);
        }
        if (isDoor && o.DoorType is DoorType.Hinged or DoorType.French)
        {
            // Stops the leaf closes against, set back by the leaf's thickness from the swing face.
            var stop0 = swing * (hn - LeafThickness);
            var stop1 = swing * (hn - LeafThickness - 0.035);
            const double sp = 0.012;
            var stopTop = arch is null ? top - LiningThickness : spring;
            Prism(ax.Rect(s0 + LiningThickness, s0 + LiningThickness + sp, stop0, stop1), bottom, stopTop, trim);
            Prism(ax.Rect(s1 - LiningThickness - sp, s1 - LiningThickness, stop0, stop1), bottom, stopTop, trim);
            if (arch is null)
            {
                Prism(ax.Rect(s0 + LiningThickness, s1 - LiningThickness, stop0, stop1), top - LiningThickness - sp, top - LiningThickness, trim);
            }
            else
            {
                ArcBand(arch, arcFrom, arcTo, -LiningThickness - sp, -LiningThickness, OnWall((stop0 + stop1) / 2), Math.Abs(stop1 - stop0) / 2, trim);
            }
        }
        if (isDoor && o.DoorType != DoorType.Sliding)
        {
            // The threshold, with a screw at each end.
            var sill = Prism(ax.Rect(s0 + LiningThickness, s1 - LiningThickness, -hn, hn), bottom, bottom + 0.012, Solid(Materials.IndexOf("oak"), entity));
            Line(sill, ax.At(s0 + LiningThickness, 0, bottom + 0.012), ax.At(s1 - LiningThickness, 0, bottom + 0.012));
            Dot(sill, ax.At(s0 + 0.08, hn * 0.5, bottom + 0.012));
            Dot(sill, ax.At(s1 - 0.08, hn * 0.5, bottom + 0.012));
        }

        var sides = RoomSides(w, (s0 + s1) / 2).ToList();
        if (sides.Count == 0)
        {
            sides = [1, -1];
        }
        if (arch is not null && sides.Count == 1)
        {
            // The wall over an arch steps down in strips: a plain band on the face with no room covers them too.
            var other = -sides[0];
            ArcBand(arch, arcFrom, arcTo, -0.006, ArchitraveWidth - 0.006, OnWall(other * (hn + ArchitraveProud / 2)), ArchitraveProud / 2, trim);
        }
        foreach (var side in sides)
        {
            var nf = side * hn;
            var nb = side * (hn + ArchitraveProud);
            const double reveal = 0.006;
            var la0 = s0 - ArchitraveWidth + reveal;
            var la1 = s0 + reveal;
            var ra0 = s1 - reveal;
            var ra1 = s1 + ArchitraveWidth - reveal;
            var headY = top + reveal;
            // Under an arch the legs run up to the springing, past it far enough to meet a segmental arch's sloped end.
            var legTop = arch is null ? Math.Min(headY, w.Height) : Math.Min(spring + ArchitraveWidth * Math.Sin(arch.StartAngle), w.Height);
            var plinthTop = bottom + PlinthHeight;
            var left = Prism(ax.Rect(la0, la1, nf, nb), plinthTop, legTop, trim);
            var right = Prism(ax.Rect(ra0, ra1, nf, nb), plinthTop, legTop, trim);
            Reeds(left, la0, la1, plinthTop, legTop);
            Reeds(right, ra0, ra1, plinthTop, legTop);
            if (arch is not null)
            {
                // The head follows the curve, with its two reeds running round it.
                var face = OnWall(nb);
                foreach (var (box, fa, fb) in ArcBand(arch, arcFrom, arcTo, -reveal, ArchitraveWidth - reveal, OnWall((nf + nb) / 2), Math.Abs(nb - nf) / 2, trim))
                {
                    foreach (var f in new[] { 1 / 3.0, 2 / 3.0 })
                    {
                        var off = -reveal + ArchitraveWidth * f;
                        var (xa, ya) = arch.At(fa, off);
                        var (xb, yb) = arch.At(fb, off);
                        Line(box, face(xa, ya), face(xb, yb));
                    }
                }
            }
            var headTop = Math.Min(headY + ArchitraveWidth, w.Height);
            if (arch is null && headTop - headY > 0.02)
            {
                var headPiece = Prism(ax.Rect(la0, ra1, nf, nb), headY, headTop, trim);
                foreach (var f in new[] { 1 / 3.0, 2 / 3.0 })
                {
                    var y = headY + (headTop - headY) * f;
                    Line(headPiece, ax.At(la0, nb, y), ax.At(ra1, nb, y));
                }
            }
            // Plinth blocks the skirting stops against.
            var np = side * (hn + ArchitraveProud + 0.006);
            foreach (var (b0, b1) in new[] { (la0 - 0.003, la1 + 0.003), (ra0 - 0.003, ra1 + 0.003) })
            {
                var block = Prism(ax.Rect(b0, b1, nf, np), bottom, plinthTop, trim);
                Rect(block, (a, y) => ax.At(a, np, y), b0 + 0.008, b1 - 0.008, bottom + 0.012, plinthTop - 0.012);
            }

            void Reeds(PrismPrim? leg, double a0, double a1, double yb, double yt)
            {
                foreach (var f in new[] { 1 / 3.0, 2 / 3.0 })
                {
                    var a = a0 + (a1 - a0) * f;
                    Line(leg, ax.At(a, nb, yb), ax.At(a, nb, yt));
                }
            }
        }

        if (!isDoor)
        {
            return;
        }
        var clear = s1 - s0 - 2 * LiningThickness;
        switch (o.DoorType)
        {
            case DoorType.French:
                Leaf(ax, os, s0 + LiningThickness, 1, clear / 2, bottom, top, entity, glazed: true, arch, start);
                Leaf(ax, os, s1 - LiningThickness, -1, clear / 2, bottom, top, entity, glazed: true, arch, start);
                break;
            case DoorType.Sliding:
                SlidingPanel(ax, os, bottom, top, entity);
                break;
            case DoorType.Bifold:
                // Folding leaves stop at the springing; the arch over them stays open.
                Bifold(ax, os, s0, s1, bottom, spring, entity);
                break;
            default:
                Leaf(ax, os, o.HingeAtEnd ? s1 - LiningThickness : s0 + LiningThickness, o.HingeAtEnd ? -1 : 1, clear, bottom, top, entity, glazed: false, arch, start);
                break;
        }
    }

    /// <summary>
    /// A leaf standing open at 90° on its swing side, hung at <paramref name="hinge"/> and closing toward
    /// <paramref name="dir"/>: two panels each face, or for a French leaf glass in a frame with glazing
    /// bars; three hinges and a lever each side.
    /// </summary>
    private void Leaf(Axes ax, OpeningShape os, double hinge, int dir, double leafWidth, double bottom, double top, int entity, bool glazed, ArchShape? arch = null, double start = 0)
    {
        var o = os.Opening;
        var hn = os.Wall.Thickness / 2;
        var side = o.SwingToNormalSide ? 1 : -1;
        var a0 = dir < 0 ? hinge - LeafThickness : hinge;
        var a1 = dir < 0 ? hinge : hinge + LeafThickness;
        var n0 = side * hn;
        var n1 = side * (hn + leafWidth);
        var y0 = bottom + 0.012;
        var y1 = top - LiningThickness - 0.003;
        // Coordinates along the leaf: 0 at the hinge, leafWidth at the free edge.
        double N(double d) => n0 + side * d;
        var trim = Solid(TrimMaterial, entity);
        var rail = glazed ? 0.09 : 0.11;

        // Under an arch the leaf's top follows a circle just inside the lining: the leaf is square up to its lowest
        // point less a rail, then strips rise under an arched top rail that stands a little proud of both faces.
        var gap = LiningThickness + 0.003;
        var radius = arch is null ? 0 : arch.Radius - gap;
        double Across(double d) => hinge - start + dir * d;
        double TopAt(double d)
        {
            var dx = Across(d) - arch!.CenterX;
            var h = radius * radius - dx * dx;
            return Math.Min(y1, h <= 0 ? arch.CenterY : arch.CenterY + Math.Sqrt(h));
        }
        var hingeTop = arch is null ? y1 : TopAt(0);
        var yRect = arch is null ? y1 : Math.Min(TopAt(0), TopAt(leafWidth)) - rail;
        if (arch is not null)
        {
            double AngleOf(double d) => Math.Acos(Math.Clamp((Across(d) - arch.CenterX) / radius, -1, 1));
            var (f0, f1) = (AngleOf(0), AngleOf(leafWidth));
            var mid = (a0 + a1) / 2;
            Vec3 Place(double x, double y) => ax.At(mid, N((x - (hinge - start)) * dir), y);
            ArcBand(arch, f0, f1, -gap - rail, -gap, Place, LeafThickness / 2 + 0.002, trim);
            var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(f1 - f0) * radius / ArchStep));
            for (var i = 0; i < steps; i++)
            {
                var da = (arch.CenterX + radius * Math.Cos(f0 + (f1 - f0) * i / steps) - (hinge - start)) * dir;
                var db = (arch.CenterX + radius * Math.Cos(f0 + (f1 - f0) * (i + 1) / steps) - (hinge - start)) * dir;
                var stripTop = Math.Min(TopAt(da), TopAt(db)) - 0.002;
                if (stripTop > yRect + 0.002 && Math.Abs(db - da) > 1e-4)
                {
                    Prism(ax.Rect(a0, a1, N(Math.Clamp(Math.Min(da, db), 0, leafWidth)), N(Math.Clamp(Math.Max(da, db), 0, leafWidth))), yRect, stripTop, trim);
                }
            }
        }
        Prim? leaf;
        if (glazed)
        {
            leaf = GlazedLeaf();
        }
        else
        {
            leaf = Prism(ax.Rect(a0, a1, n0, n1), y0, yRect, trim);
            if (leaf is null)
            {
                return;
            }
            var midRail = y0 + Math.Clamp(0.95 - (y0 - bottom), (yRect - y0) * 0.35, (yRect - y0) * 0.6);
            const double stile = 0.11;
            // Under an arched top rail the upper panel stops square below it.
            var panelTop = arch is null ? y1 - stile : yRect - 0.06;
            foreach (var a in new[] { a0, a1 })
            {
                Vec3 At(double d, double y) => ax.At(a, N(d), y);
                foreach (var (py0, py1) in new[] { (y0 + 0.2, midRail - 0.06), (midRail + 0.06, panelTop) })
                {
                    Rect(leaf, At, stile, leafWidth - stile, py0, py1, MarkKind.Line);
                    Rect(leaf, At, stile + 0.014, leafWidth - stile - 0.014, py0 + 0.014, py1 - 0.014);
                }
            }
        }
        if (leaf is null)
        {
            return;
        }

        // The lock's forend on the free edge, with its latch and two screws.
        var edge = N(leafWidth);
        var am = (a0 + a1) / 2;
        var ly = Math.Min(1.0 + bottom, yRect - 0.3);
        Rect(leaf, (u, y) => ax.At(u, edge, y), am - 0.011, am + 0.011, ly - 0.12, ly + 0.12, MarkKind.Line);
        Dot(leaf, ax.At(am, edge, ly + 0.1));
        Dot(leaf, ax.At(am, edge, ly - 0.1));
        Line(leaf, ax.At(am, edge, ly + 0.035), ax.At(am, edge, ly + 0.065), MarkKind.Line);

        // Hardware is preview-only, like the furniture's.
        var metal = Solid(FrameMaterial, entity);
        foreach (var hy in new[] { y0 + 0.2, (y0 + hingeTop) / 2 + 0.1, hingeTop - 0.25 })
        {
            // Knuckles on the hinge line, in the corner the leaf makes with the lining.
            var c = ax.P(hinge - dir * 0.006, n0 + side * 0.006);
            Prism(Polygon.Circle(c, 0.007, 8), hy, hy + 0.1, metal, detail: true);
        }
        var hd = leafWidth - (glazed ? 0.045 : 0.065);
        foreach (var (face, outward) in new[] { (a0, -1.0), (a1, 1.0) })
        {
            var rose = Prism(ax.Rect(face, face + outward * 0.008, N(hd - 0.026), N(hd + 0.026)), ly - 0.026, ly + 0.026, metal, detail: true);
            Dot(rose, ax.At(face + outward * 0.008, N(hd), ly + 0.018));
            Dot(rose, ax.At(face + outward * 0.008, N(hd), ly - 0.018));
            Prism(ax.Rect(face + outward * 0.008, face + outward * 0.05, N(hd - 0.008), N(hd + 0.008)), ly - 0.008, ly + 0.008, metal, detail: true);
            Prism(ax.Rect(face + outward * 0.04, face + outward * 0.058, N(hd - 0.125), N(hd + 0.008)), ly - 0.009, ly + 0.009, metal, detail: true);
            var escutcheon = Prism(ax.Rect(face, face + outward * 0.005, N(hd - 0.014), N(hd + 0.014)), ly - 0.11, ly - 0.06, metal, detail: true);
            Line(escutcheon, ax.At(face + outward * 0.005, N(hd), ly - 0.095), ax.At(face + outward * 0.005, N(hd), ly - 0.075), MarkKind.Line);
        }

        // A French leaf: stiles, rails and glazing bars round the glass, beads on both faces, a moulded bottom rail.
        Prim? GlazedLeaf()
        {
            const double gs = 0.09;
            const double bottomRail = 0.22;
            const double bar = 0.022;
            const double bead = 0.009;
            var am = (a0 + a1) / 2;
            Vec2[] Band(double d0, double d1, double t = LeafThickness / 2) => ax.Rect(am - t, am + t, N(d0), N(d1));
            var hingeStile = Prism(Band(0, gs), y0, yRect, trim);
            var freeStile = Prism(Band(leafWidth - gs, leafWidth), y0, yRect, trim);
            if (freeStile is null)
            {
                return null;
            }
            var gy0 = y0 + bottomRail;
            var gy1 = yRect - gs;
            var railB = Prism(Band(gs, leafWidth - gs), y0, gy0, trim);
            var railT = Prism(Band(gs, leafWidth - gs), gy1, yRect, trim);
            var glass = new Surface { Material = GlassMaterial, Kind = SurfaceKind.Glass, Uv = UvMode.Box, Entity = entity };
            Prism(ax.Rect(am - 0.004, am + 0.004, N(gs), N(leafWidth - gs)), gy0, gy1, glass);

            // Lites: rows about 40 cm tall, split down the middle when the glass is wide enough.
            var rows = Math.Max(2, (int)Math.Round((gy1 - gy0) / 0.4));
            var split = leafWidth - 2 * gs > 0.36;
            var cuts = Enumerable.Range(1, rows - 1).Select(r => gy0 + (gy1 - gy0) * r / rows).ToList();
            foreach (var y in cuts)
            {
                Prism(Band(gs, leafWidth - gs, 0.012), y - bar / 2, y + bar / 2, trim);
            }
            if (split)
            {
                var edges = new[] { gy0 }.Concat(cuts.Select(y => y + bar / 2)).ToList();
                var ends = cuts.Select(y => y - bar / 2).Append(gy1).ToList();
                for (var k = 0; k < edges.Count; k++)
                {
                    Prism(Band(leafWidth / 2 - bar / 2, leafWidth / 2 + bar / 2, 0.012), edges[k], ends[k], trim);
                }
            }
            foreach (var a in new[] { a0, a1 })
            {
                Vec3 At(double d, double y) => ax.At(a, N(d), y);
                Line(railT, At(gs - bead, gy1 + bead), At(leafWidth - gs + bead, gy1 + bead));
                Line(railB, At(gs - bead, gy0 - bead), At(leafWidth - gs + bead, gy0 - bead));
                Line(hingeStile, At(gs - bead, gy0 - bead), At(gs - bead, gy1 + bead));
                Line(freeStile, At(leafWidth - gs + bead, gy0 - bead), At(leafWidth - gs + bead, gy1 + bead));
                Rect(railB, At, gs + 0.035, leafWidth - gs - 0.035, y0 + 0.045, gy0 - 0.045, MarkKind.Line);
            }
            return freeStile;
        }
    }

    /// <summary>
    /// A sliding panel on the wall face: a planked board hung from a flat-bar track by two strap hangers,
    /// with end stops, a pull on its leading edge and a stay roller on the floor.
    /// </summary>
    private void SlidingPanel(Axes ax, OpeningShape os, double bottom, double top, int entity)
    {
        var o = os.Opening;
        var w = os.Wall;
        var hn = w.Thickness / 2;
        var side = o.SwingToNormalSide ? 1 : -1;
        var (p0, p1) = DoorGeometry.ParkRange(o);
        var c0 = o.Offset - o.Width / 2 - DoorGeometry.SlideOverlap;
        var c1 = o.Offset + o.Width / 2 + DoorGeometry.SlideOverlap;
        var t0 = Math.Min(p0, c0) - 0.04;
        var t1 = Math.Max(p1, c1) + 0.04;
        double Off(double d) => side * (hn + d);
        var f0 = DoorGeometry.SlideStandoff;
        var f1 = f0 + DoorGeometry.SlideThickness;
        var trim = Solid(TrimMaterial, entity);
        var metal = Solid(FrameMaterial, entity);

        // The track: a flat bar on spacers above the architrave head.
        var railY = Math.Max(top + 0.02, Math.Min(top + 0.09, w.Height - 0.13));
        var railTop = railY + 0.04;
        var rail = Prism(ax.Rect(t0, t1, Off(0.012), Off(0.018)), railY, railTop, metal);
        for (var a = t0 + 0.08; a < t1 - 0.04; a += 0.4)
        {
            Prism(ax.Rect(a - 0.012, a + 0.012, Off(0), Off(0.012)), railY + 0.008, railTop - 0.008, metal);
            Dot(rail, ax.At(a, Off(0.018), railY + 0.02));
        }
        foreach (var a in new[] { t0, t1 - 0.025 })
        {
            Prism(ax.Rect(a, a + 0.025, Off(0.008), Off(0.026)), railTop, railTop + 0.03, metal, detail: true);
        }

        // The panel, parked: a frame of boards round vertical planks on its room face.
        var py0 = bottom + 0.012;
        var py1 = railY - 0.012;
        var panel = Prism(ax.Rect(p0, p1, Off(f0), Off(f1)), py0, py1, trim);
        if (panel is not null)
        {
            Vec3 Face(double a, double y) => ax.At(a, Off(f1), y);
            const double frame = 0.1;
            Rect(panel, Face, p0 + frame, p1 - frame, py0 + frame, py1 - frame, MarkKind.Line);
            var planks = Math.Max(2, (int)Math.Round((p1 - p0 - 2 * frame) / 0.14));
            for (var k = 1; k < planks; k++)
            {
                var a = p0 + frame + (p1 - p0 - 2 * frame) * k / planks;
                Line(panel, Face(a, py0 + frame), Face(a, py1 - frame));
            }
            // A diagonal brace across the planks, from the low corner under the hangers' far side.
            var lo = o.HingeAtEnd ? p1 - frame : p0 + frame;
            var hi = o.HingeAtEnd ? p0 + frame : p1 - frame;
            Line(panel, Face(lo, py0 + frame), Face(hi, py1 - frame), MarkKind.Line);
        }

        // Strap hangers: a plate down the panel face, over the track to a wheel on the bar.
        foreach (var a in new[] { p0 + 0.14, p1 - 0.14 })
        {
            var strap = Prism(ax.Rect(a - 0.02, a + 0.02, Off(f1), Off(f1 + 0.006)), py1 - 0.22, railTop + 0.06, metal, detail: true);
            Dot(strap, ax.At(a, Off(f1 + 0.006), py1 - 0.18));
            Dot(strap, ax.At(a, Off(f1 + 0.006), py1 - 0.08));
            Prism(ax.Rect(a - 0.02, a + 0.02, Off(0.008), Off(f1 + 0.006)), railTop + 0.045, railTop + 0.06, metal, detail: true);
            var wheel = Prism(ax.Rect(a - 0.04, a + 0.04, Off(0.008), Off(0.022)), railTop + 0.002, railTop + 0.045, metal, detail: true);
            Dot(wheel, ax.At(a, Off(0.022), railTop + 0.024));
        }

        // The pull, on the edge that leads when the panel closes.
        var pull = o.HingeAtEnd ? p0 + 0.07 : p1 - 0.07;
        var hy0 = bottom + 0.85;
        var hy1 = bottom + 1.25;
        Prism(ax.Rect(pull - 0.009, pull + 0.009, Off(f1 + 0.028), Off(f1 + 0.042)), hy0, hy1, metal, detail: true);
        foreach (var y in new[] { hy0 + 0.02, hy1 - 0.035 })
        {
            Prism(ax.Rect(pull - 0.009, pull + 0.009, Off(f1), Off(f1 + 0.028)), y, y + 0.015, metal, detail: true);
        }

        // A stay roller on the floor just past the jamb the panel parks beyond, outside its face.
        var g = o.HingeAtEnd ? c1 - DoorGeometry.SlideOverlap / 2 : c0 + DoorGeometry.SlideOverlap / 2;
        var plate = Prism(ax.Rect(g - 0.03, g + 0.03, Off(f1 + 0.003), Off(f1 + 0.036)), bottom, bottom + 0.006, metal, detail: true);
        Dot(plate, ax.At(g - 0.02, Off(f1 + 0.026), bottom + 0.006));
        Dot(plate, ax.At(g + 0.02, Off(f1 + 0.026), bottom + 0.006));
        Prism(Polygon.Circle(ax.P(g, Off(f1 + 0.013)), 0.01, 10), bottom + 0.006, bottom + 0.05, metal, detail: true);
    }

    /// <summary>
    /// Bifold panels folded open in the opening, hung from a track in the lining head: panelled faces,
    /// knuckles at the pivots and folds, a knob on the leading panel.
    /// </summary>
    private void Bifold(Axes ax, OpeningShape os, double s0, double s1, double bottom, double top, int entity)
    {
        var o = os.Opening;
        var w = os.Wall;
        var hn = w.Thickness / 2;
        var side = o.SwingToNormalSide ? 1 : -1;
        var plane = side * Math.Max(0, hn - 0.03);
        var trim = Solid(TrimMaterial, entity);
        var metal = Solid(FrameMaterial, entity);
        var head = top - LiningThickness;
        var trackY = head - 0.035;
        var track = Prism(ax.Rect(s0 + LiningThickness, s1 - LiningThickness, plane - 0.016, plane + 0.016), trackY, head, metal);
        Line(track, ax.At(s0 + LiningThickness, plane - 0.016, trackY + 0.01), ax.At(s1 - LiningThickness, plane - 0.016, trackY + 0.01));
        Line(track, ax.At(s0 + LiningThickness, plane + 0.016, trackY + 0.01), ax.At(s1 - LiningThickness, plane + 0.016, trackY + 0.01));

        var y0 = bottom + 0.012;
        var y1 = trackY - 0.006;
        var mid = y0 + Math.Clamp(0.95 - (y0 - bottom), (y1 - y0) * 0.35, (y1 - y0) * 0.6);
        var leaves = DoorGeometry.Of(w, o).Leaves;
        for (var i = 0; i < leaves.Count; i++)
        {
            var q = leaves[i];
            var panel = Prism(q, y0, y1, trim);
            if (panel is null)
            {
                continue;
            }
            foreach (var (a, b) in new[] { (q[0], q[1]), (q[3], q[2]) })
            {
                var len = (b - a).Length;
                Vec3 At(double u, double y)
                {
                    var p = Vec2.Lerp(a, b, u / len);
                    return new Vec3(p.X, y, p.Y);
                }
                const double stile = 0.07;
                foreach (var (r0, r1) in new[] { (y0 + 0.18, mid - 0.05), (mid + 0.05, y1 - 0.1) })
                {
                    Rect(panel, At, stile, len - stile, r0, r1, MarkKind.Line);
                    Rect(panel, At, stile + 0.012, len - stile - 0.012, r0 + 0.012, r1 - 0.012);
                }
            }
        }

        // Knuckles: a pivot at each jamb end, hinges where each pair folds.
        for (var i = 0; i + 1 < leaves.Count; i += 2)
        {
            var pivot = (leaves[i][0] + leaves[i][3]) * 0.5;
            var fold = (leaves[i][1] + leaves[i][2]) * 0.5;
            foreach (var c in new[] { pivot, fold })
            {
                foreach (var hy in new[] { y0 + 0.2, (y0 + y1) / 2, y1 - 0.25 })
                {
                    Prism(Polygon.Circle(c, 0.007, 8), hy, hy + 0.08, metal, detail: true);
                }
            }
            // A knob near the leading panel's free edge, on both faces.
            var lead = leaves[i + 1];
            var e = (lead[1] + lead[2]) * 0.5;
            var k = (lead[0] + lead[3]) * 0.5;
            var across = (lead[2] - lead[1]).Normalized();
            var at = Vec2.Lerp(k, e, 0.82);
            foreach (var sign in new[] { -1.0, 1.0 })
            {
                var c = at + across * (sign * (DoorGeometry.FoldThickness / 2 + 0.012));
                Prism(Polygon.Circle(c, 0.012, 10), bottom + 0.98, bottom + 1.02, metal, detail: true);
            }
        }
    }

    // ---------------------------------------------------------------- structure

    /// <summary>A column on a plinth, with an astragal and a capital under the ceiling.</summary>
    public void Column(Column col, double ceiling, int material, int entity)
    {
        var surface = Solid(material, entity);
        Vec2[] Grown(double g) => (col with { Width = col.Width + 2 * g, Depth = col.Depth + 2 * g }).Footprint();
        var plinth = Prism(Grown(0.02), 0, 0.12, Solid(TrimMaterial, entity));
        var shaftTop = Math.Max(0.4, ceiling - 0.16);
        var shaft = Prism(col.Footprint(), 0.12, shaftTop, surface);
        var astragal = Prism(Grown(0.01), shaftTop, shaftTop + 0.03, surface);
        var capital = Prism(Grown(0.03), shaftTop + 0.03, ceiling, surface);
        Belt(plinth, Grown(0.02), 0.1);
        Belt(shaft, col.Footprint(), 0.16);
        Belt(astragal, Grown(0.01), shaftTop + 0.015);
        Belt(capital, Grown(0.03), shaftTop + 0.07);
        Belt(capital, Grown(0.03), ceiling - 0.03);

        void Belt(Prim? host, Vec2[] fp, double y)
        {
            for (var i = 0; i < fp.Length; i++)
            {
                var a = fp[i];
                var b = fp[(i + 1) % fp.Length];
                Line(host, new Vec3(a.X, y, a.Y), new Vec3(b.X, y, b.Y));
            }
        }
    }

    /// <summary>
    /// A straight flight: painted risers, tread boards with nosings and grip grooves, a closed string
    /// against each wall, and on each open side newels, two balusters a tread and a sloped handrail.
    /// A stair going down runs through a well in the floor: the same flight turned end for end and sunk
    /// by its rise, closed strings both sides, a lining round the well and a guard round its open edges.
    /// </summary>
    public void Stair(Stair st, double ceiling, int treadMaterial, int entity)
    {
        if (!st.GoesDown)
        {
            Flight(st, 0, ceiling, treadMaterial, entity, enclosed: false);
            return;
        }
        // Climbing from the floor below back to the head, the flight's ceiling is this floor.
        Flight(st with { Rotation = st.Rotation + 180 }, -st.Rise, st.Rise, treadMaterial, entity, enclosed: true);
        WellLining(st, entity);
        WellGuard(st, treadMaterial, entity);
    }

    /// <summary>How far a down stair's well lining stands outside its footprint.</summary>
    public const double WellLiningThickness = 0.03;

    /// <summary>The hole a down stair cuts in the floor and the ground: its footprint grown by the lining.</summary>
    public static Vec2[] WellOf(Stair st)
    {
        var hw = st.Width / 2 + WellLiningThickness;
        var hl = st.Length / 2 + WellLiningThickness;
        return [st.LocalToPlan(new Vec2(-hw, -hl)), st.LocalToPlan(new Vec2(hw, -hl)), st.LocalToPlan(new Vec2(hw, hl)), st.LocalToPlan(new Vec2(-hw, hl))];
    }

    /// <summary>
    /// The flight itself, standing on <paramref name="baseY"/>. <paramref name="ceiling"/> is measured
    /// from there; an enclosed flight takes closed strings on both sides.
    /// </summary>
    private void Flight(Stair st, double baseY, double ceiling, int treadMaterial, int entity, bool enclosed)
    {
        var hw = st.Width / 2;
        var hl = st.Length / 2;
        var riser = st.RiserHeight;
        var going = st.Going;
        var treads = st.Treads;
        const double board = 0.025;
        const double nose = 0.025;
        const double stringT = 0.03;
        Vec3 W(double x, double y, double h)
        {
            var p = st.LocalToPlan(new Vec2(x, y));
            return new Vec3(p.X, baseY + h, p.Y);
        }
        Vec2[] Rect(double x0, double x1, double y0, double y1) =>
            [st.LocalToPlan(new Vec2(x0, y0)), st.LocalToPlan(new Vec2(x1, y0)), st.LocalToPlan(new Vec2(x1, y1)), st.LocalToPlan(new Vec2(x0, y1))];

        PrismPrim? Raised(Vec2[] polygon, double y0, double y1, Surface surface) => Prism(polygon, baseY + y0, baseY + y1, surface);

        // A side is closed when a wall runs along it, or the flight runs down a well.
        var walled = new Dictionary<int, bool> { [-1] = enclosed || _plan.WallAlongside(st, -1), [1] = enclosed || _plan.WallAlongside(st, 1) };
        var x0 = -hw + (walled[-1] ? stringT : 0);
        var x1 = hw - (walled[1] ? stringT : 0);
        var trim = Solid(TrimMaterial, entity);
        var tread = Solid(treadMaterial, entity);
        double Top(int k) => Math.Min((k + 1) * riser, ceiling - 0.002);

        for (var k = 0; k < treads; k++)
        {
            var yk = -hl + k * going;
            var h = Top(k);
            var block = Raised(Rect(x0, x1, yk, yk + going), 0, h - board, trim);
            // Matchboarding on the spandrel, three boards to a going. The blocks read as one panel, so the
            // joints fall between their seams and never on a block's edge.
            foreach (var xs in new[] { x0, x1 })
            {
                foreach (var f in new[] { 1.0 / 6, 0.5, 5.0 / 6 })
                {
                    Line(block, W(xs, yk + going * f, 0), W(xs, yk + going * f, h - board));
                }
            }
            var plank = Raised(Rect(x0, x1, yk - nose, yk + going), h - board, h, tread);
            foreach (var g in new[] { 0.03, 0.045 })
            {
                Line(plank, W(x0, yk - nose + g, h), W(x1, yk - nose + g, h));
            }
            // The nosing's rounded arris, and the joint where the riser meets the tread above it.
            Line(plank, W(x0, yk - nose, h - 0.008), W(x1, yk - nose, h - 0.008));
        }

        // The pitch line through the nosings, and the slope along it.
        double Pitch(double y) => riser * (1 + (y + hl) / going);
        var up = st.Travel;
        var along = new Vec3(up.X * going, riser, up.Y * going).Normalized();
        var cos = going / Math.Sqrt(going * going + riser * riser);
        var sin = riser / Math.Sqrt(going * going + riser * riser);
        var lastY = -hl + (treads - 1) * going;

        foreach (var s in new[] { -1, 1 })
        {
            if (walled[s])
            {
                // A closed string: a board along the wall, its top edge 60 mm over the nosings.
                const double depth = 0.26;
                var xc = s * (hw - stringT / 2);
                var lift = 0.06 - depth / 2 / cos;
                // Its centre line runs at Pitch + lift. It starts where the end's lower corner meets the
                // floor and ends at the top tread's back, or where its upper corner meets the ceiling.
                var yStart = ((cos * depth / 2 - lift) / riser - 1) * going - hl;
                var yEnd = Math.Min(hl, ((ceiling - 0.01 - lift - cos * depth / 2) / riser - 1) * going - hl);
                if (yEnd - yStart < 0.3)
                {
                    continue;
                }
                var len = (yEnd - yStart) / cos;
                var ym = (yStart + yEnd) / 2;
                var c = W(xc, ym, Pitch(ym) + lift);
                var str = Box(c, along, Vec3.UnitY, new Vec3(len / 2, depth / 2, stringT / 2), trim);
                // A bead along its top edge, on the stair's side. The ends are square to the slope, so the
                // top edge runs from a little downhill of the centre line's ends.
                var inner = s * (hw - stringT);
                var shift = sin * depth / 2;
                var b0 = yStart - shift + 0.03;
                var b1 = yEnd - shift - 0.03;
                Line(str, W(inner, b0, Pitch(b0) + 0.06 - 0.015 / cos), W(inner, b1, Pitch(b1) + 0.06 - 0.015 / cos));
                continue;
            }

            // An open side: newels on the first and last treads, balusters, and the handrail.
            const double post = 0.09;
            const double railH = 0.9;
            const double railW = 0.055;
            const double railD = 0.065;
            const double baluster = 0.028;
            var xr = s * (hw - post / 2);
            var yb = -hl + post / 2 + 0.01;
            var yt = lastY + going - post / 2 - 0.01;
            // The floor above isn't modelled: under a low ceiling the balustrade stops short of it,
            // its top newel standing in the middle of a tread.
            var yCeiling = ((ceiling - 0.16 - railH) / riser - 1) * going - hl;
            var kt = treads - 1;
            if (yt > yCeiling)
            {
                kt = Math.Clamp((int)Math.Floor((yCeiling + hl) / going), 0, treads - 1);
                yt = -hl + (kt + 0.5) * going;
            }
            if (yt - yb < going * 1.5)
            {
                continue;
            }
            foreach (var (y, k) in new[] { (yb, 0), (yt, kt) })
            {
                var foot = Top(k);
                var tip = Math.Min(Pitch(y) + railH + 0.12, ceiling - 0.05);
                var newel = Raised(Rect(xr - post / 2, xr + post / 2, y - post / 2, y + post / 2), foot, tip - 0.04, trim);
                Raised(Rect(xr - post / 2 - 0.012, xr + post / 2 + 0.012, y - post / 2 - 0.012, y + post / 2 + 0.012), tip - 0.04, tip - 0.015, trim);
                Raised(Rect(xr - post / 2 + 0.012, xr + post / 2 - 0.012, y - post / 2 + 0.012, y + post / 2 - 0.012), tip - 0.015, tip, trim);
                // A chamfer stop line round the post under the cap, and one above its foot.
                foreach (var hy in new[] { tip - 0.1, foot + 0.12 })
                {
                    var c0 = W(xr - post / 2, y - post / 2, hy);
                    var c1 = W(xr + post / 2, y - post / 2, hy);
                    var c2 = W(xr + post / 2, y + post / 2, hy);
                    var c3 = W(xr - post / 2, y + post / 2, hy);
                    Line(newel, c0, c1);
                    Line(newel, c1, c2);
                    Line(newel, c2, c3);
                    Line(newel, c3, c0);
                }
            }

            // Balusters: two a tread, from the tread to the rail's underside.
            var railUnder = railH - railD / 2 / cos * 2;
            for (var k = 0; k < treads; k++)
            {
                var yk = -hl + k * going;
                foreach (var f in new[] { 0.25, 0.75 })
                {
                    var y = yk + going * f;
                    if (y - baluster / 2 < yb + post / 2 + 0.02 || y + baluster / 2 > yt - post / 2 - 0.02)
                    {
                        continue;
                    }
                    Raised(Rect(xr - baluster / 2, xr + baluster / 2, y - baluster / 2, y + baluster / 2), Top(k), Pitch(y) + railUnder + 0.004, trim);
                }
            }

            // The rail, sloped, between the newels' faces.
            var r0 = yb + post / 2;
            var r1 = yt - post / 2;
            if (r1 - r0 > 0.2)
            {
                var ym = (r0 + r1) / 2;
                var centre = W(xr, ym, Pitch(ym) + railH - railD / 2 / cos);
                var rail = Box(centre, along, Vec3.UnitY, new Vec3((r1 - r0) / cos / 2, railD / 2, railW / 2), Solid(treadMaterial, entity));
                // Two arris lines along its top, which runs from a little downhill of the newels' faces.
                var shift = sin * railD / 2;
                foreach (var dx in new[] { -railW / 2 + 0.008, railW / 2 - 0.008 })
                {
                    Line(rail, W(xr + dx, r0 - shift, Pitch(r0 - shift) + railH), W(xr + dx, r1 - shift, Pitch(r1 - shift) + railH));
                }
            }
        }
    }

    /// <summary>
    /// Boards lining a down stair's well from this floor to the one below. Their tops trim the hole's
    /// edge; the sides run past the ends so the corners close.
    /// </summary>
    private void WellLining(Stair st, int entity)
    {
        var hw = st.Width / 2;
        var hl = st.Length / 2;
        const double t = WellLiningThickness;
        var trim = Solid(TrimMaterial, entity);
        Vec2[] Rect(double x0, double x1, double y0, double y1) =>
            [st.LocalToPlan(new Vec2(x0, y0)), st.LocalToPlan(new Vec2(x1, y0)), st.LocalToPlan(new Vec2(x1, y1)), st.LocalToPlan(new Vec2(x0, y1))];
        Prism(Rect(-hw - t, -hw, -hl - t, hl + t), -st.Rise, 0, trim);
        Prism(Rect(hw, hw + t, -hl - t, hl + t), -st.Rise, 0, trim);
        Prism(Rect(-hw, hw, -hl - t, -hl), -st.Rise, 0, trim);
        Prism(Rect(-hw, hw, hl, hl + t), -st.Rise, 0, trim);
    }

    /// <summary>
    /// A guard at floor level round a down stair's well: along each side without a wall and across the
    /// far end, leaving the head open. When a wall closes the head, each guarded side also stays open
    /// beside the head step, where the stair is entered. Posts at the corners and no more than 1.2 m apart;
    /// in each bay a top rail at 1.0 m in the tread finish, a bottom rail, and balusters with gaps under 100 mm.
    /// </summary>
    private void WellGuard(Stair st, int treadMaterial, int entity)
    {
        var hw = st.Width / 2;
        var hl = st.Length / 2;
        const double post = 0.07;
        const double height = 1.0;
        const double railD = 0.05;
        const double railW = 0.06;
        const double baseRail = 0.1;
        const double baluster = 0.025;
        const double pitch = 0.11;
        var trim = Solid(TrimMaterial, entity);
        var rail = Solid(treadMaterial, entity);
        Vec3 W(Vec2 local, double h)
        {
            var p = st.LocalToPlan(local);
            return new Vec3(p.X, h, p.Y);
        }
        Vec2[] Quad(Vec2 c0, Vec2 c1, Vec2 c2, Vec2 c3) => [st.LocalToPlan(c0), st.LocalToPlan(c1), st.LocalToPlan(c2), st.LocalToPlan(c3)];
        Vec2[] Square(Vec2 c, double half) =>
            Quad(c + new Vec2(-half, -half), c + new Vec2(half, -half), c + new Vec2(half, half), c + new Vec2(-half, half));

        // The guard's line runs over the well's edge, its inner face flush with the lining's.
        var xg = hw + post / 2;
        var yg = hl + post / 2;
        var y0 = _plan.WallAcrossEnd(st) ? -hl + st.SideEntry : -hl + post / 2;
        var runs = new List<(Vec2 A, Vec2 B)>();
        foreach (var s in new[] { -1, 1 })
        {
            if (!_plan.WallAlongside(st, s))
            {
                runs.Add((new Vec2(s * xg, y0), new Vec2(s * xg, yg)));
            }
        }
        runs.Add((new Vec2(-xg, yg), new Vec2(xg, yg)));

        var posts = new List<Vec2>();
        foreach (var (a, b) in runs)
        {
            var len = (b - a).Length;
            var dir = (b - a) / len;
            var across = new Vec2(-dir.Y, dir.X);
            Vec2[] Bar(double u0, double u1, double half) =>
                Quad(a + dir * u0 - across * half, a + dir * u1 - across * half, a + dir * u1 + across * half, a + dir * u0 + across * half);
            var bays = Math.Max(1, (int)Math.Ceiling(len / 1.2));
            for (var i = 0; i <= bays; i++)
            {
                var p = a + dir * (len * i / bays);
                if (posts.All(q => (q - p).Length > 0.01))
                {
                    posts.Add(p);
                }
            }
            for (var i = 0; i < bays; i++)
            {
                var u0 = len * i / bays + post / 2;
                var u1 = len * (i + 1) / bays - post / 2;
                var top = Prism(Bar(u0, u1, railW / 2), height - railD, height, rail);
                foreach (var d in new[] { -railW / 2 + 0.01, railW / 2 - 0.01 })
                {
                    Line(top, W(a + dir * u0 + across * d, height), W(a + dir * u1 + across * d, height));
                }
                Prism(Bar(u0, u1, 0.02), baseRail - 0.04, baseRail, trim);
                var count = Math.Max(1, (int)Math.Ceiling((u1 - u0) / pitch) - 1);
                for (var k = 1; k <= count; k++)
                {
                    Prism(Square(a + dir * (u0 + (u1 - u0) * k / (count + 1)), baluster / 2), baseRail, height - railD, trim);
                }
            }
        }

        foreach (var p in posts)
        {
            var newel = Prism(Square(p, post / 2), 0, height + 0.04, trim);
            Prism(Square(p, post / 2 + 0.01), height + 0.04, height + 0.06, trim);
            // Stop lines round the post above the top rail and above the bottom one.
            const double h = post / 2;
            foreach (var y in new[] { height + 0.02, baseRail + 0.03 })
            {
                Line(newel, W(p + new Vec2(-h, -h), y), W(p + new Vec2(h, -h), y));
                Line(newel, W(p + new Vec2(h, -h), y), W(p + new Vec2(h, h), y));
                Line(newel, W(p + new Vec2(h, h), y), W(p + new Vec2(-h, h), y));
                Line(newel, W(p + new Vec2(-h, h), y), W(p + new Vec2(-h, -h), y));
            }
        }
    }
}
