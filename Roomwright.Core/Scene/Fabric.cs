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
        var poly = floor.Polygon;
        var (minX, minY, maxX, maxY) = Polygon.Bounds(poly);
        foreach (var (a, b, strong) in Textures.Seams(material, minX, minY, maxX, maxY))
        {
            foreach (var (t0, t1) in Polygon.Inside(poly, a, b))
            {
                var p = Vec2.Lerp(a, b, t0);
                var q = Vec2.Lerp(a, b, t1);
                if (p.DistanceTo(q) > 0.01)
                {
                    floor.AddMark(new SurfaceMark(new Vec3(p.X, floor.Y, p.Y), new Vec3(q.X, floor.Y, q.Y), strong ? MarkKind.Line : MarkKind.Faint));
                }
            }
        }
    }

    // ---------------------------------------------------------------- skirting

    /// <summary>
    /// Skirting round a room: a board on every wall face, mitred at the corners, stopped at doorways
    /// (with their architraves), low windows, stair strings and columns.
    /// </summary>
    public void Skirting(RoomShape room, Func<Wall, int> wallEntity)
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

        // The lining, flush with both faces.
        Prism(ax.Rect(s0, s0 + LiningThickness, -hn, hn), bottom, top, trim);
        Prism(ax.Rect(s1 - LiningThickness, s1, -hn, hn), bottom, top, trim);
        Prism(ax.Rect(s0, s1, -hn, hn), top - LiningThickness, top, trim);
        if (isDoor)
        {
            // Stops the leaf closes against, set back by the leaf's thickness from the swing face.
            var stop0 = swing * (hn - LeafThickness);
            var stop1 = swing * (hn - LeafThickness - 0.035);
            const double sp = 0.012;
            Prism(ax.Rect(s0 + LiningThickness, s0 + LiningThickness + sp, stop0, stop1), bottom, top - LiningThickness, trim);
            Prism(ax.Rect(s1 - LiningThickness - sp, s1 - LiningThickness, stop0, stop1), bottom, top - LiningThickness, trim);
            Prism(ax.Rect(s0 + LiningThickness, s1 - LiningThickness, stop0, stop1), top - LiningThickness - sp, top - LiningThickness, trim);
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
            var legTop = Math.Min(headY, w.Height);
            var plinthTop = bottom + PlinthHeight;
            var left = Prism(ax.Rect(la0, la1, nf, nb), plinthTop, legTop, trim);
            var right = Prism(ax.Rect(ra0, ra1, nf, nb), plinthTop, legTop, trim);
            Reeds(left, la0, la1, plinthTop, legTop);
            Reeds(right, ra0, ra1, plinthTop, legTop);
            var headTop = Math.Min(headY + ArchitraveWidth, w.Height);
            if (headTop - headY > 0.02)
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

        if (isDoor)
        {
            Leaf(ax, os, s0, s1, bottom, top, entity);
        }
    }

    /// <summary>The leaf standing open at 90° on its swing side: two panels each face, three hinges, a lever each side.</summary>
    private void Leaf(Axes ax, OpeningShape os, double s0, double s1, double bottom, double top, int entity)
    {
        var o = os.Opening;
        var hn = os.Wall.Thickness / 2;
        var side = o.SwingToNormalSide ? 1 : -1;
        var leafWidth = s1 - s0 - 2 * LiningThickness;
        var hinge = o.HingeAtEnd ? s1 - LiningThickness : s0 + LiningThickness;
        var a0 = o.HingeAtEnd ? hinge - LeafThickness : hinge;
        var a1 = o.HingeAtEnd ? hinge : hinge + LeafThickness;
        var n0 = side * hn;
        var n1 = side * (hn + leafWidth);
        var y0 = bottom + 0.012;
        var y1 = top - LiningThickness - 0.003;
        var leaf = Prism(ax.Rect(a0, a1, n0, n1), y0, y1, Solid(TrimMaterial, entity));
        if (leaf is null)
        {
            return;
        }

        // Panel grooves on both faces; the free edge is at n1. Coordinates along the leaf: 0 at the hinge.
        double N(double d) => n0 + side * d;
        var midRail = y0 + Math.Clamp(0.95 - (y0 - bottom), (y1 - y0) * 0.35, (y1 - y0) * 0.6);
        const double stile = 0.11;
        foreach (var a in new[] { a0, a1 })
        {
            Vec3 At(double d, double y) => ax.At(a, N(d), y);
            foreach (var (py0, py1) in new[] { (y0 + 0.2, midRail - 0.06), (midRail + 0.06, y1 - stile) })
            {
                Rect(leaf, At, stile, leafWidth - stile, py0, py1, MarkKind.Line);
                Rect(leaf, At, stile + 0.014, leafWidth - stile - 0.014, py0 + 0.014, py1 - 0.014);
            }
        }
        // The lock's forend on the free edge, with its latch and two screws.
        var edge = N(leafWidth);
        var am = (a0 + a1) / 2;
        var ly = Math.Min(1.0 + bottom, y1 - 0.3);
        Rect(leaf, (u, y) => ax.At(u, edge, y), am - 0.011, am + 0.011, ly - 0.12, ly + 0.12, MarkKind.Line);
        Dot(leaf, ax.At(am, edge, ly + 0.1));
        Dot(leaf, ax.At(am, edge, ly - 0.1));
        Line(leaf, ax.At(am, edge, ly + 0.035), ax.At(am, edge, ly + 0.065), MarkKind.Line);

        // Hardware is preview-only, like the furniture's.
        var metal = Solid(FrameMaterial, entity);
        var dir = o.HingeAtEnd ? -1 : 1;
        foreach (var hy in new[] { y0 + 0.2, (y0 + y1) / 2 + 0.1, y1 - 0.25 })
        {
            // Knuckles on the hinge line, in the corner the leaf makes with the lining.
            var c = ax.P(hinge - dir * 0.006, n0 + side * 0.006);
            Prism(Polygon.Circle(c, 0.007, 8), hy, hy + 0.1, metal, detail: true);
        }
        var hd = leafWidth - 0.065;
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
    /// </summary>
    public void Stair(Stair st, double ceiling, int treadMaterial, int entity)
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
            return new Vec3(p.X, h, p.Y);
        }
        Vec2[] Rect(double x0, double x1, double y0, double y1) =>
            [st.LocalToPlan(new Vec2(x0, y0)), st.LocalToPlan(new Vec2(x1, y0)), st.LocalToPlan(new Vec2(x1, y1)), st.LocalToPlan(new Vec2(x0, y1))];

        // A side is closed when a wall runs along it.
        bool Walled(int s) =>
            new[] { -hl * 0.5, 0, hl * 0.5 }.Count(y =>
            {
                var probe = st.LocalToPlan(new Vec2(s * (hw + 0.06), y));
                return _plan.Footprints.Values.Any(fp => Polygon.Contains(fp, probe));
            }) >= 2;
        var walled = new Dictionary<int, bool> { [-1] = Walled(-1), [1] = Walled(1) };
        var x0 = -hw + (walled[-1] ? stringT : 0);
        var x1 = hw - (walled[1] ? stringT : 0);
        var trim = Solid(TrimMaterial, entity);
        var tread = Solid(treadMaterial, entity);
        double Top(int k) => Math.Min((k + 1) * riser, ceiling - 0.002);

        for (var k = 0; k < treads; k++)
        {
            var yk = -hl + k * going;
            var h = Top(k);
            var block = Prism(Rect(x0, x1, yk, yk + going), 0, h - board, trim);
            // Matchboarding on the spandrel, three boards to a going. The blocks read as one panel, so the
            // joints fall between their seams and never on a block's edge.
            foreach (var xs in new[] { x0, x1 })
            {
                foreach (var f in new[] { 1.0 / 6, 0.5, 5.0 / 6 })
                {
                    Line(block, W(xs, yk + going * f, 0), W(xs, yk + going * f, h - board));
                }
            }
            var plank = Prism(Rect(x0, x1, yk - nose, yk + going), h - board, h, tread);
            foreach (var g in new[] { 0.03, 0.045 })
            {
                Line(plank, W(x0, yk - nose + g, h), W(x1, yk - nose + g, h));
            }
            // The nosing's rounded arris, and the joint where the riser meets the tread above it.
            Line(plank, W(x0, yk - nose, h - 0.008), W(x1, yk - nose, h - 0.008));
        }

        // The pitch line through the nosings, and the slope along it.
        double Pitch(double y) => riser * (1 + (y + hl) / going);
        var up = st.Up;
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
                var newel = Prism(Rect(xr - post / 2, xr + post / 2, y - post / 2, y + post / 2), foot, tip - 0.04, trim);
                Prism(Rect(xr - post / 2 - 0.012, xr + post / 2 + 0.012, y - post / 2 - 0.012, y + post / 2 + 0.012), tip - 0.04, tip - 0.015, trim);
                Prism(Rect(xr - post / 2 + 0.012, xr + post / 2 - 0.012, y - post / 2 + 0.012, y + post / 2 - 0.012), tip - 0.015, tip, trim);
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
                    Prism(Rect(xr - baluster / 2, xr + baluster / 2, y - baluster / 2, y + baluster / 2), Top(k), Pitch(y) + railUnder + 0.004, trim);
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
}
