using Roomwright.Core.Geometry;

namespace Roomwright.Core.Catalog;

/// <summary>A face of an axis-aligned box, in item-local axes (front is +Z).</summary>
public enum Face { Top, Front, Back, Left, Right }

/// <summary>
/// Builds a furniture model part by part. Solids come first; the marks after a solid (seams, grooves,
/// stitching, screws) are drawn on its surface, so every mark helper works on the last solid added.
/// Marks lie exactly on a face and every line ends on an edge or on another line, as the drawing's
/// craft asks: belts wrap all four sides, panels are closed rectangles, grain runs edge to edge.
/// </summary>
public sealed class Rig
{
    public List<Part> Parts { get; } = [];
    private Part _last;
    // True after a solid too small to build was skipped: its marks are dropped with it.
    private bool _skip;

    public static implicit operator List<Part>(Rig r) => r.Parts;

    public Part Last => _last;

    // ── Solids ─────────────────────────────────────────────────────────────

    /// <summary>A box from its extents, which must be in order. A box thinner than 0.1 mm on any axis (a piece
    /// shrunk past what its parts allow) is skipped, with the marks that follow it.</summary>
    public Rig Box(double x0, double x1, double y0, double y1, double z0, double z1, string slot, PartFlags flags = PartFlags.None, Vec3? tint = null) =>
        Add(new Part(PartKind.Box, new Vec3(x0, y0, z0), new Vec3(x1, y1, z1), slot, Flags: flags, Tint: tint));

    /// <summary>A right-triangle prism: the box from its extents with the plan corner <paramref name="drop"/> cut away
    /// (see <see cref="PartKind.Wedge"/>). Marks go on its full faces only: the top and the two sides it keeps whole.</summary>
    public Rig Wedge(double x0, double x1, double y0, double y1, double z0, double z1, int drop, string slot) =>
        Add(new Part(PartKind.Wedge, new Vec3(x0, y0, z0), new Vec3(x1, y1, z1), slot, Sides: drop));

    private Rig Add(Part part)
    {
        var size = part.Max - part.Min;
        _skip = size.X < 1e-4 || size.Y < 1e-4 || size.Z < 1e-4;
        if (!_skip)
        {
            _last = part;
            Parts.Add(part);
        }
        return this;
    }

    /// <summary>
    /// A moulding along a path in the X/Y plane: on each leg a bar <paramref name="width"/> wide and from
    /// <paramref name="z0"/> to <paramref name="z1"/> deep, tilted to follow it (<see cref="Part.Roll"/>) and lengthened
    /// to meet its neighbours at a mitre, the way an arch's trim is joined. A closed path mitres its last leg into its first.
    /// </summary>
    public Rig Bead(IReadOnlyList<Vec2> path, bool closed, double width, double z0, double z1, string slot)
    {
        var n = path.Count;
        var legs = closed ? n : n - 1;
        Vec2? Leg(int i) => closed || (i >= 0 && i < legs) ? path[((i + 1) % n + n) % n] - path[(i % n + n) % n] : null;
        double Mitre(Vec2 a, Vec2? b)
        {
            if (b is not { } other || other.Length < 1e-9)
            {
                return 0;
            }
            var turn = Math.Acos(Math.Clamp(Vec2.Dot(a, other) / (a.Length * other.Length), -1, 1));
            return width / 2 * Math.Tan(Math.Min(turn, 2.0) / 2);
        }
        for (var i = 0; i < legs; i++)
        {
            var d = Leg(i)!.Value;
            var len = d.Length;
            if (len < 1e-6)
            {
                continue;
            }
            var dir = d * (1 / len);
            var (e0, e1) = (Mitre(d, Leg(i - 1)), Mitre(d, Leg(i + 1)));
            var c = (path[i] + path[(i + 1) % n]) * 0.5 + dir * ((e1 - e0) / 2);
            var half = len / 2 + (e0 + e1) / 2;
            Add(new Part(PartKind.Box, new Vec3(c.X - half, c.Y - width / 2, z0), new Vec3(c.X + half, c.Y + width / 2, z1), slot, Roll: Math.Atan2(dir.Y, dir.X)));
        }
        return this;
    }

    /// <summary>A small solid only the preview draws: glides, posts, hinges, beads.</summary>
    public Rig Detail(double x0, double x1, double y0, double y1, double z0, double z1, string slot) => Box(x0, x1, y0, y1, z0, z1, slot, PartFlags.Detail);

    /// <summary>A box of length <paramref name="length"/> and section <paramref name="w"/> wide, between heights <paramref name="y0"/> and <paramref name="y1"/>,
    /// whose near end sits at (<paramref name="x"/>, <paramref name="z"/>), pointing along <paramref name="angle"/> on the plan.</summary>
    public Rig Arm(double x, double z, double angle, double length, double w, double y0, double y1, string slot, PartFlags flags = PartFlags.None)
    {
        var (sin, cos) = Math.SinCos(angle);
        var cx = x + cos * length / 2;
        var cz = z + sin * length / 2;
        return Add(new Part(PartKind.Box, new Vec3(cx - length / 2, y0, cz - w / 2), new Vec3(cx + length / 2, y1, cz + w / 2), slot, Flags: flags, Turn: angle));
    }

    public Rig Cyl(double cx, double cz, double r, double y0, double y1, string slot, int sides = 16, PartFlags flags = PartFlags.None) =>
        Oval(cx, cz, r, r, y0, y1, slot, sides, flags);

    /// <summary>An upright cylinder with an oval section: <paramref name="rx"/> across, <paramref name="rz"/> deep.</summary>
    public Rig Oval(double cx, double cz, double rx, double rz, double y0, double y1, string slot, int sides = 16, PartFlags flags = PartFlags.None) =>
        Add(new Part(PartKind.Cylinder, new Vec3(cx - rx, y0, cz - rz), new Vec3(cx + rx, y1, cz + rz), slot, sides, flags));

    public Rig Sph(double cx, double cy, double cz, double r, string slot, PartFlags flags = PartFlags.None) =>
        Add(new Part(PartKind.Sphere, new Vec3(cx - r, cy - r, cz - r), new Vec3(cx + r, cy + r, cz + r), slot, Flags: flags));

    public Rig Bulb(double cx, double cy, double cz, double r, bool visible = false)
    {
        Parts.Add(new Part(PartKind.Bulb, new Vec3(cx - r, cy - r, cz - r), new Vec3(cx + r, cy + r, cz + r), "light", Flags: visible ? PartFlags.Visible : PartFlags.None));
        return this;
    }

    // ── Marks on the last solid ────────────────────────────────────────────

    public Rig Line(Vec3 a, Vec3 b, bool faint = false)
    {
        if (!_skip && Parts.Count > 0)
        {
            Parts.Add(new Part(PartKind.Line, Place(a), Place(b), _last.Slot, Flags: faint ? PartFlags.Faint : PartFlags.None));
        }
        return this;
    }

    public Rig Dot(Vec3 p)
    {
        if (!_skip && Parts.Count > 0)
        {
            var q = Place(p);
            Parts.Add(new Part(PartKind.Dot, q, q, _last.Slot));
        }
        return this;
    }

    /// <summary>A point given on the last solid as if it weren't turned, turned with it.</summary>
    private Vec3 Place(Vec3 p)
    {
        if (_last.Turn == 0 && _last.Roll == 0)
        {
            return p;
        }
        var c = _last.Center;
        if (_last.Roll != 0)
        {
            var (rs, rc) = Math.SinCos(_last.Roll);
            var (rx, ry) = (p.X - c.X, p.Y - c.Y);
            p = new Vec3(c.X + rx * rc - ry * rs, c.Y + rx * rs + ry * rc, p.Z);
        }
        var (sin, cos) = Math.SinCos(_last.Turn);
        var (dx, dz) = (p.X - c.X, p.Z - c.Z);
        return new Vec3(c.X + dx * cos - dz * sin, p.Y, c.Z + dx * sin + dz * cos);
    }

    /// <summary>A seam all round the last box at height <paramref name="y"/>: piping, a lid line, a band.</summary>
    public Rig Belt(double y, bool faint = false)
    {
        var (a, b) = (_last.Min, _last.Max);
        return Line(new(a.X, y, b.Z), new(b.X, y, b.Z), faint)
            .Line(new(b.X, y, b.Z), new(b.X, y, a.Z), faint)
            .Line(new(b.X, y, a.Z), new(a.X, y, a.Z), faint)
            .Line(new(a.X, y, a.Z), new(a.X, y, b.Z), faint);
    }

    /// <summary>A seam over the last box at depth <paramref name="z"/>: up one side, across the top and down the other.</summary>
    public Rig GirthZ(double z, bool faint = false)
    {
        var (a, b) = (_last.Min, _last.Max);
        return Line(new(a.X, a.Y, z), new(a.X, b.Y, z), faint)
            .Line(new(a.X, b.Y, z), new(b.X, b.Y, z), faint)
            .Line(new(b.X, b.Y, z), new(b.X, a.Y, z), faint);
    }

    /// <summary>A closed rectangle inset on a face of the last box: a groove, a panel, a recess.</summary>
    public Rig Panel(Face face, double inset, bool faint = false) => Panel(face, inset, inset, faint);

    public Rig Panel(Face face, double insetU, double insetV, bool faint = false)
    {
        var (u0, u1, v0, v1) = Extent(face);
        return Rect(face, u0 + insetU, u1 - insetU, v0 + insetV, v1 - insetV, faint);
    }

    /// <summary>A closed rectangle on a face of the last box, in that face's (u, v) coordinates.</summary>
    public Rig Rect(Face face, double u0, double u1, double v0, double v1, bool faint = false)
    {
        if (u1 - u0 < 1e-3 || v1 - v0 < 1e-3)
        {
            return this;
        }
        return Line(On(face, u0, v0), On(face, u1, v0), faint)
            .Line(On(face, u1, v0), On(face, u1, v1), faint)
            .Line(On(face, u1, v1), On(face, u0, v1), faint)
            .Line(On(face, u0, v1), On(face, u0, v0), faint);
    }

    /// <summary>Screws or rivets in the four corners of a face of the last box.</summary>
    public Rig Corners(Face face, double inset)
    {
        var (u0, u1, v0, v1) = Extent(face);
        if (u1 - u0 < 2 * inset || v1 - v0 < 2 * inset)
        {
            return this;
        }
        return Dot(On(face, u0 + inset, v0 + inset)).Dot(On(face, u1 - inset, v0 + inset))
            .Dot(On(face, u1 - inset, v1 - inset)).Dot(On(face, u0 + inset, v1 - inset));
    }

    /// <summary>
    /// A closed circle of <paramref name="n"/> segments on a face of the last box, centred at (<paramref name="cu"/>,
    /// <paramref name="cv"/>) in that face's coordinates: a porthole, a dial bezel, a duct. Each segment ends on the next.
    /// </summary>
    public Rig Circle(Face face, double cu, double cv, double r, int n = 24, bool faint = false)
    {
        if (r < 1e-3)
        {
            return this;
        }
        for (var i = 0; i < n; i++)
        {
            var (s0, c0) = Math.SinCos(i * 2 * Math.PI / n);
            var (s1, c1) = Math.SinCos((i + 1) * 2 * Math.PI / n);
            Line(On(face, cu + c0 * r, cv + s0 * r), On(face, cu + c1 * r, cv + s1 * r), faint);
        }
        return this;
    }

    /// <summary>Lines across a face of the last box at each <paramref name="v"/>, edge to edge (planks, slats, grain).</summary>
    public Rig Across(Face face, IEnumerable<double> v, bool faint = false)
    {
        var (u0, u1, _, _) = Extent(face);
        foreach (var x in v)
        {
            Line(On(face, u0, x), On(face, u1, x), faint);
        }
        return this;
    }

    /// <summary>Lines up a face of the last box at each <paramref name="u"/>, edge to edge.</summary>
    public Rig Along(Face face, IEnumerable<double> u, bool faint = false)
    {
        var (_, _, v0, v1) = Extent(face);
        foreach (var x in u)
        {
            Line(On(face, x, v0), On(face, x, v1), faint);
        }
        return this;
    }

    /// <summary>A point on a face of the last box, in that face's (u, v) coordinates (see <see cref="Extent"/>).</summary>
    public Vec3 On(Face face, double u, double v)
    {
        var (a, b) = (_last.Min, _last.Max);
        return face switch
        {
            Face.Top => new Vec3(u, b.Y, v),
            Face.Front => new Vec3(u, v, b.Z),
            Face.Back => new Vec3(u, v, a.Z),
            Face.Left => new Vec3(a.X, v, u),
            _ => new Vec3(b.X, v, u),
        };
    }

    /// <summary>A face's (u, v) extent: Top is (x, z), Front and Back are (x, y), Left and Right are (z, y).</summary>
    public (double U0, double U1, double V0, double V1) Extent(Face face)
    {
        var (a, b) = (_last.Min, _last.Max);
        return face switch
        {
            Face.Top => (a.X, b.X, a.Z, b.Z),
            Face.Front or Face.Back => (a.X, b.X, a.Y, b.Y),
            _ => (a.Z, b.Z, a.Y, b.Y),
        };
    }

    // ── Marks on the last cylinder ─────────────────────────────────────────

    private (double Cx, double Cz, double Rx, double Rz, int N) Round()
    {
        var (a, b) = (_last.Min, _last.Max);
        return ((a.X + b.X) / 2, (a.Z + b.Z) / 2, (b.X - a.X) / 2, (b.Z - a.Z) / 2, _last.Sides);
    }

    /// <summary>The cylinder's facet corner <paramref name="i"/> at height <paramref name="y"/>, scaled by <paramref name="k"/> toward the axis.</summary>
    private Vec3 Corner(int i, double y, double k = 1)
    {
        var (cx, cz, rx, rz, n) = Round();
        var t = (i + 0.5) * 2 * Math.PI / n;
        return new Vec3(cx + Math.Cos(t) * rx * k, y, cz + Math.Sin(t) * rz * k);
    }

    /// <summary>A ring round the last cylinder's side at height <paramref name="y"/>: bands, hems, seams.</summary>
    public Rig Ring(double y, bool faint = false)
    {
        var n = _last.Sides;
        for (var i = 0; i < n; i++)
        {
            Line(Corner(i, y), Corner(i + 1, y), faint);
        }
        return this;
    }

    /// <summary>A ring on the last cylinder's top at a fraction <paramref name="k"/> of its radius.</summary>
    public Rig TopRing(double k, bool faint = false)
    {
        var n = _last.Sides;
        var y = _last.Max.Y;
        for (var i = 0; i < n; i++)
        {
            Line(Corner(i, y, k), Corner(i + 1, y, k), faint);
        }
        return this;
    }

    /// <summary>Lines up the middle of every <paramref name="every"/>th facet of the last cylinder: knurling, flutes, ribs.</summary>
    public Rig Knurl(int every = 1, bool faint = false)
    {
        var n = _last.Sides;
        var (y0, y1) = (_last.Min.Y, _last.Max.Y);
        for (var i = 0; i < n; i += every)
        {
            var a0 = (Corner(i, y0) + Corner(i + 1, y0)) * 0.5;
            var a1 = (Corner(i, y1) + Corner(i + 1, y1)) * 0.5;
            Line(a0, a1, faint);
        }
        return this;
    }

    /// <summary>Spokes on the last cylinder's top, from a fraction <paramref name="k0"/> of its radius to the rim's corners.</summary>
    public Rig Spokes(int every, double k0, bool faint = true)
    {
        var n = _last.Sides;
        var y = _last.Max.Y;
        for (var i = 0; i < n; i += every)
        {
            Line(Corner(i, y, k0), Corner(i, y), faint);
        }
        return this;
    }

    /// <summary>Dots in a ring on the last cylinder's top: screws, buttons, perforations.</summary>
    public Rig TopDots(int count, double k)
    {
        var (cx, cz, rx, rz, _) = Round();
        var y = _last.Max.Y;
        for (var i = 0; i < count; i++)
        {
            var t = i * 2 * Math.PI / count + 0.3;
            Dot(new Vec3(cx + Math.Cos(t) * rx * k, y, cz + Math.Sin(t) * rz * k));
        }
        return this;
    }

    public Rig TopCenter() => Dot(new Vec3(Round().Cx, _last.Max.Y, Round().Cz));
}
