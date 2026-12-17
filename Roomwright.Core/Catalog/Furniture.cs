using Roomwright.Core.Geometry;

namespace Roomwright.Core.Catalog;

public enum PartKind
{
    Box,
    Cylinder,
    Sphere,
    /// <summary>A light-emitting sphere sampled by the renderer (a bulb or globe).</summary>
    Bulb,
    /// <summary>A line from <see cref="Part.Min"/> to <see cref="Part.Max"/> drawn on the surface of the solid part
    /// just before it: a seam, a groove, a door gap, piping. Preview only: the path tracer never sees it.</summary>
    Line,
    /// <summary>A dot at <see cref="Part.Center"/> on the surface of the solid part just before it: a screw head,
    /// a rivet, a button. Preview only.</summary>
    Dot,
    /// <summary>A box cut in half on the plan along one diagonal: a right-triangle prism. <see cref="Part.Sides"/> names
    /// the plan corner it drops, in <see cref="Part.PlanCorners"/> order (0 back-left, 1 back-right, 2 front-right,
    /// 3 front-left). It fills the corner behind a diagonal cabinet.</summary>
    Wedge,
}

[Flags]
public enum PartFlags
{
    None = 0,
    /// <summary>Glows when lamps are on and does not cast shadows (lamp shades, diffusers).</summary>
    Shade = 1,
    /// <summary>A bulb the camera can see directly (opal globes).</summary>
    Visible = 2,
    /// <summary>A small solid only the preview draws (glides, hinges, screws, beads): the path tracer skips it.</summary>
    Detail = 4,
    /// <summary>A <see cref="PartKind.Line"/> drawn in the faint ink (stitching, grain, joints between boards).</summary>
    Faint = 8,
}

/// <summary>
/// One solid of a furniture model, in item-local metres: X across the width, Y up from the item's
/// elevation, Z across the depth with the front at +Z. Cylinders fill the X/Z extent of the box.
/// <see cref="Tint"/>, when set, replaces the slot material's colour (book spines). <see cref="Turn"/>
/// turns a box about its centre on the plan, in radians (the arms of a five-star chair base). <see cref="Roll"/>
/// tilts a box about its centre in its own X/Y plane, in radians from +X toward +Y, before it is turned: a leg of
/// an arched moulding (<see cref="Rig.Bead"/>).
/// </summary>
public readonly record struct Part(PartKind Kind, Vec3 Min, Vec3 Max, string Slot, int Sides = 12, PartFlags Flags = PartFlags.None, Vec3? Tint = null, double Turn = 0, double Roll = 0)
{
    public Vec3 Center => (Min + Max) * 0.5;
    public double Radius => (Max.X - Min.X) / 2;
    public bool IsMark => Kind is PartKind.Line or PartKind.Dot;

    /// <summary>The box's plan corners in item-local X/Z (three for a wedge), turned by <see cref="Turn"/>. A tilted box
    /// (<see cref="Roll"/>) covers its tilted width on the plan.</summary>
    public Vec2[] PlanCorners()
    {
        var (x0, x1) = (Min.X, Max.X);
        if (Roll != 0 && Kind == PartKind.Box)
        {
            var (sin, cos) = Math.SinCos(Roll);
            var half = (Math.Abs(cos) * (Max.X - Min.X) + Math.Abs(sin) * (Max.Y - Min.Y)) / 2;
            (x0, x1) = (Center.X - half, Center.X + half);
        }
        Vec2[] c = [new(x0, Min.Z), new(x1, Min.Z), new(x1, Max.Z), new(x0, Max.Z)];
        if (Kind == PartKind.Wedge)
        {
            var drop = Sides & 3;
            c = [c[(drop + 1) % 4], c[(drop + 2) % 4], c[(drop + 3) % 4]];
        }
        if (Turn != 0)
        {
            var o = new Vec2(Center.X, Center.Z);
            var (sin, cos) = Math.SinCos(Turn);
            for (var i = 0; i < c.Length; i++)
            {
                var d = c[i] - o;
                c[i] = o + new Vec2(d.X * cos - d.Y * sin, d.X * sin + d.Y * cos);
            }
        }
        return c;
    }
}

public enum Placement
{
    Floor,
    /// <summary>Sits on top of a table, counter or nightstand when dropped onto one.</summary>
    Surface,
    /// <summary>Hangs on a wall at an elevation (art, mirrors, wall cabinets, screens).</summary>
    Wall,
    /// <summary>Hangs from the ceiling of the room it is in.</summary>
    Ceiling,
}

public sealed record SlotDef(string Name, string Label, string DefaultMaterial, bool Editable = true);

public sealed record FurnitureDef(
    string Id,
    string Name,
    string Category,
    double Width,
    double Depth,
    double Height,
    bool HugsWall,
    Placement Placement,
    double DefaultElevation,
    bool IsSurface,
    double LightPower,
    IReadOnlyList<SlotDef> Slots,
    Func<double, double, double, List<Part>> Build)
{
    public bool IsLight => LightPower > 0;
}

/// <summary>
/// The furniture library. Every piece is built the way the real thing is made, at the density of a
/// crafted technical drawing: legs on glides, carcasses with fronts and a 3 mm reveal, pulls on posts,
/// piping, buttons, board seams and screws. Marks (<see cref="PartKind.Line"/>, <see cref="PartKind.Dot"/>)
/// follow the solid they lie on; <see cref="PartFlags.Detail"/> solids are drawn by the preview only.
/// </summary>
public static class Furniture
{
    public static readonly IReadOnlyList<string> Categories = ["Seating", "Tables", "Storage", "Beds", "Lighting", "Kitchen & bath", "Décor"];

    /// <summary>Half the reveal between two fronts: 3 mm in all.</summary>
    private const double Gap = 0.0015;

    private static readonly (int X, int Z)[] Corners4 = [(-1, -1), (1, -1), (1, 1), (-1, 1)];

    private static (double, double) Order(double a, double b) => a < b ? (a, b) : (b, a);

    private static IEnumerable<double> Steps(double from, double to, int count)
    {
        for (var i = 1; i < count; i++)
        {
            yield return from + (to - from) * i / count;
        }
    }

    // ── Shared parts ────────────────────────────────────────────────────────

    /// <summary>A square leg standing on a glide, with a faint line where its foot is chamfered.</summary>
    private static Rig Leg(Rig r, double cx, double cz, double s, double y1, string slot)
    {
        var glide = Math.Min(0.008, y1 * 0.1);
        r.Detail(cx - s * 0.4, cx + s * 0.4, 0, glide, cz - s * 0.4, cz + s * 0.4, slot);
        return r.Box(cx - s / 2, cx + s / 2, glide, y1, cz - s / 2, cz + s / 2, slot)
            .Belt(glide + Math.Min(0.02, (y1 - glide) * 0.15), faint: true);
    }

    private static void Legs(Rig r, double w, double d, double inset, double s, double y1, string slot)
    {
        var x = w / 2 - inset - s / 2;
        var z = d / 2 - inset - s / 2;
        foreach (var (sx, sz) in Corners4)
        {
            Leg(r, sx * x, sz * z, s, y1, slot);
        }
    }

    /// <summary>A bar pull: two posts and a bar standing 26 mm proud of a face at <paramref name="zf"/>,
    /// facing +Z when <paramref name="dir"/> is 1 and -Z when it is -1. The bar is real; the posts are detail.</summary>
    private static void Pull(Rig r, double cx, double cy, double zf, int dir, double len, bool vertical, string slot)
    {
        const double bar = 0.01, stand = 0.026, post = 0.008, over = 0.012;
        var (za, zb) = Order(zf, zf + dir * (stand - bar));
        var (zc, zd) = Order(zf + dir * (stand - bar), zf + dir * stand);
        if (vertical)
        {
            r.Detail(cx - post / 2, cx + post / 2, cy - len / 2, cy - len / 2 + post, za, zb, slot);
            r.Detail(cx - post / 2, cx + post / 2, cy + len / 2 - post, cy + len / 2, za, zb, slot);
            r.Box(cx - bar / 2, cx + bar / 2, cy - len / 2 - over, cy + len / 2 + over, zc, zd, slot);
        }
        else
        {
            r.Detail(cx - len / 2, cx - len / 2 + post, cy - post / 2, cy + post / 2, za, zb, slot);
            r.Detail(cx + len / 2 - post, cx + len / 2, cy - post / 2, cy + post / 2, za, zb, slot);
            r.Box(cx - len / 2 - over, cx + len / 2 + over, cy - bar / 2, cy + bar / 2, zc, zd, slot);
        }
    }

    private enum Hinge { Left, Right, Drawer, Fixed }

    /// <summary>
    /// A door or drawer front between <paramref name="zIn"/> (the carcass face) and <paramref name="zOut"/>,
    /// inset by half the reveal on every side, with a shaker groove (two panels on a tall door) and a pull.
    /// A door hinged on the left has its pull on the right.
    /// </summary>
    private static void Front(Rig r, double x0, double x1, double y0, double y1, double zIn, double zOut, string slot, string pullSlot, Hinge kind, double? pullY = null)
    {
        (x0, x1, y0, y1) = (x0 + Gap, x1 - Gap, y0 + Gap, y1 - Gap);
        var (fw, fh) = (x1 - x0, y1 - y0);
        if (fw < 0.03 || fh < 0.03)
        {
            return;
        }
        var dir = zOut > zIn ? 1 : -1;
        var face = dir > 0 ? Face.Front : Face.Back;
        var (za, zb) = Order(zIn, zOut);
        var inset = Math.Min(0.05, 0.16 * Math.Min(fw, fh));
        r.Box(x0, x1, y0, y1, za, zb, slot);
        // The groove, and inside it the faint edge of the panel's bevel.
        const double bevel = 0.006;
        if (fh > 1.2)
        {
            var rail = y0 + fh * 0.32;
            r.Rect(face, x0 + inset, x1 - inset, y0 + inset, rail - inset / 2)
                .Rect(face, x0 + inset + bevel, x1 - inset - bevel, y0 + inset + bevel, rail - inset / 2 - bevel, faint: true)
                .Rect(face, x0 + inset, x1 - inset, rail + inset / 2, y1 - inset)
                .Rect(face, x0 + inset + bevel, x1 - inset - bevel, rail + inset / 2 + bevel, y1 - inset - bevel, faint: true);
        }
        else
        {
            r.Panel(face, inset).Panel(face, inset + bevel, faint: true);
        }
        switch (kind)
        {
            case Hinge.Drawer:
                Pull(r, (x0 + x1) / 2, fh < 0.24 ? (y0 + y1) / 2 : y1 - 0.06, zOut, dir, Math.Min(0.16, fw * 0.4), false, pullSlot);
                break;
            case Hinge.Left or Hinge.Right:
                var px = kind == Hinge.Left ? x1 - Math.Max(0.03, inset * 0.6) : x0 + Math.Max(0.03, inset * 0.6);
                var len = Math.Min(0.16, fh * 0.3);
                var py = Math.Clamp(pullY ?? y1 - 0.12, y0 + len / 2 + 0.02, y1 - len / 2 - 0.02);
                Pull(r, px, py, zOut, dir, len, true, pullSlot);
                break;
        }
    }

    /// <summary>
    /// Fronts in equal bays across a carcass face, one letter per bay: <c>L</c>/<c>R</c> a door hinged
    /// left or right, <c>P</c> a pair of doors, <c>X</c> one drawer, <c>D</c> two drawers, <c>T</c> three
    /// graduated drawers, <c>K</c> a drawer over a door, <c>Q</c> a drawer over a pair, <c>S</c> a sink
    /// front: a fixed panel over a pair.
    /// </summary>
    private static void Bays(Rig r, double x0, double x1, double y0, double y1, double zIn, double zOut, string slot, string pullSlot, string layout, double? doorPullY = null)
    {
        var bw = (x1 - x0) / layout.Length;
        var top = Math.Min(0.16, (y1 - y0) * 0.3);
        for (var i = 0; i < layout.Length; i++)
        {
            var a = x0 + i * bw;
            var b = a + bw;
            var m = (a + b) / 2;
            switch (layout[i])
            {
                case 'L':
                    Front(r, a, b, y0, y1, zIn, zOut, slot, pullSlot, Hinge.Left, doorPullY);
                    break;
                case 'R':
                    Front(r, a, b, y0, y1, zIn, zOut, slot, pullSlot, Hinge.Right, doorPullY);
                    break;
                case 'P':
                    Front(r, a, m, y0, y1, zIn, zOut, slot, pullSlot, Hinge.Left, doorPullY);
                    Front(r, m, b, y0, y1, zIn, zOut, slot, pullSlot, Hinge.Right, doorPullY);
                    break;
                case 'X':
                    Front(r, a, b, y0, y1, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    break;
                case 'D':
                    Front(r, a, b, y0, (y0 + y1) / 2, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    Front(r, a, b, (y0 + y1) / 2, y1, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    break;
                case 'T':
                {
                    var h = y1 - y0;
                    var s1 = y0 + h * 0.4;
                    var s2 = s1 + h * 0.35;
                    Front(r, a, b, y0, s1, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    Front(r, a, b, s1, s2, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    Front(r, a, b, s2, y1, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    break;
                }
                case 'K':
                    Front(r, a, b, y1 - top, y1, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    Front(r, a, b, y0, y1 - top, zIn, zOut, slot, pullSlot, Hinge.Left, doorPullY);
                    break;
                case 'Q':
                    Front(r, a, b, y1 - top, y1, zIn, zOut, slot, pullSlot, Hinge.Drawer);
                    Front(r, a, m, y0, y1 - top, zIn, zOut, slot, pullSlot, Hinge.Left, doorPullY);
                    Front(r, m, b, y0, y1 - top, zIn, zOut, slot, pullSlot, Hinge.Right, doorPullY);
                    break;
                case 'S':
                    Front(r, a, b, y1 - top, y1, zIn, zOut, slot, pullSlot, Hinge.Fixed);
                    Front(r, a, m, y0, y1 - top, zIn, zOut, slot, pullSlot, Hinge.Left, doorPullY);
                    Front(r, m, b, y0, y1 - top, zIn, zOut, slot, pullSlot, Hinge.Right, doorPullY);
                    break;
            }
        }
    }

    /// <summary>A cabinet carcass: its back panel shows as a line on each side and a rebated panel on the back.</summary>
    private static void Carcass(Rig r, double x0, double x1, double y0, double y1, double z0, double z1, string slot)
    {
        r.Box(x0, x1, y0, y1, z0, z1, slot)
            .Along(Face.Left, [z0 + 0.012], faint: true)
            .Along(Face.Right, [z0 + 0.012], faint: true)
            .Panel(Face.Back, 0.018, faint: true);
    }

    /// <summary>A top with an arris line round its edge and, when it is made of boards, a seam between them.</summary>
    private static void Top(Rig r, double x0, double x1, double y0, double y1, double z0, double z1, string slot, bool boards)
    {
        r.Box(x0, x1, y0, y1, z0, z1, slot).Belt(y1 - (y1 - y0) * 0.35, faint: true);
        if (boards)
        {
            r.Across(Face.Top, Steps(z0, z1, Math.Max(1, (int)Math.Round((z1 - z0) / 0.14))), faint: true);
        }
    }

    // ── Seating ─────────────────────────────────────────────────────────────

    private static List<Part> Sofa(double w, double d, double h, int seats)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var legH = Math.Min(0.1, h * 0.12);
        var (baseTop, seatTop, armTop) = (h * 0.32, h * 0.54, h * 0.76);
        var arm = Math.Min(0.16, w * 0.18);
        var back = Math.Min(0.18, d * 0.2);
        var cushion = Math.Min(0.16, d * 0.18);

        // Legs on glides; a long sofa gets a centre pair.
        Legs(r, w, d, 0.05, 0.04, legH, "legs");
        if (w > 1.6)
        {
            Leg(r, 0, -hd + 0.07, 0.04, legH, "legs");
            Leg(r, 0, hd - 0.07, 0.04, legH, "legs");
        }

        // The upholstered frame: a base with a welt at its foot, the back, and two arms with pads.
        r.Box(-hw, hw, legH, baseTop, -hd, hd, "fabric").Belt(legH + 0.012);
        r.Box(-hw + arm, hw - arm, baseTop, h, -hd, -hd + back, "fabric").Belt(h - 0.015);
        foreach (var (a, b) in new[] { (-hw, -hw + arm), (hw - arm, hw) })
        {
            r.Box(a, b, baseTop, armTop - 0.05, -hd, hd, "fabric").Panel(Face.Front, 0.022);
            r.Box(a, b, armTop - 0.05, armTop, -hd, hd, "fabric").Belt(armTop - 0.025).Panel(Face.Top, 0.02, faint: true);
        }

        // The deck, then a seat and a back cushion per seat: piping, top-stitching, a channel and two buttons.
        var deck = baseTop + (seatTop - baseTop) * 0.25;
        r.Box(-hw + arm, hw - arm, baseTop, deck, -hd + back, hd, "fabric");
        var inner = w - 2 * arm;
        var cw = inner / seats;
        for (var i = 0; i < seats; i++)
        {
            var x0 = -inner / 2 + i * cw + 0.006;
            var x1 = x0 + cw - 0.012;
            var cx = (x0 + x1) / 2;
            r.Box(x0, x1, deck, seatTop, -hd + back, hd - 0.01, "fabric")
                .Belt((deck + seatTop) / 2)
                .Panel(Face.Top, 0.035, faint: true);
            var bt = h - 0.05;
            r.Box(x0, x1, seatTop, bt, -hd + back, -hd + back + cushion, "fabric")
                .Across(Face.Front, [seatTop + (bt - seatTop) * 0.55], faint: true)
                .Dot(r.On(Face.Front, cx - cw * 0.2, seatTop + (bt - seatTop) * 0.55))
                .Dot(r.On(Face.Front, cx + cw * 0.2, seatTop + (bt - seatTop) * 0.55));
        }

        // Throw cushions at the ends of a long sofa, turned a little, with piping round their edge.
        if (w > 1.2)
        {
            var ph = Math.Min(0.38, (h - seatTop) * 0.9);
            var pz = -hd + back + cushion + 0.13;
            foreach (var s in new[] { -1, 1 })
            {
                var angle = s * 0.3;
                var (sin, cos) = Math.SinCos(angle);
                var pcx = s * (inner / 2 - 0.24);
                r.Arm(pcx - cos * 0.2, pz - sin * 0.2, angle, 0.4, 0.13, seatTop, seatTop + ph, "fabric")
                    .GirthZ(pz);
            }
        }
        return r;
    }

    /// <summary>The width a banquette gives each diner: 60 cm, as for a sofa's seat.</summary>
    public const double BenchSeatWidth = 0.6;

    /// <summary>How many people sit at a banquette of width <paramref name="width"/>: one per 60 cm, at least one.</summary>
    public static int BanquetteSeats(double width) => Math.Max(1, (int)Math.Floor(width / BenchSeatWidth + 1e-6));

    /// <summary>
    /// A built-in banquette, back to the wall: a plinth set back under a base panelled on its front and ends, a seat cushion per diner
    /// with piping and top-stitching, a panelled back against the wall, and a back cushion per diner on it.
    /// </summary>
    private static List<Part> Banquette(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var toe = Math.Min(0.08, h * 0.09);
        var seatTop = Math.Min(0.47, h * 0.55);
        var cushion = Math.Min(0.08, seatTop * 0.17);
        var baseTop = seatTop - cushion;
        var back = Math.Min(0.06, d * 0.12);
        var lean = Math.Min(0.09, d * 0.17);
        var seats = BanquetteSeats(w);
        var sw = w / seats;

        // The plinth and its floor seal, then the base with a raised panel per diner and a lip under the cushion.
        r.Box(-hw, hw, 0, toe, -hd, hd - 0.05, "body");
        r.Box(-hw, hw, 0, 0.006, hd - 0.05, hd - 0.045, "body", PartFlags.Detail);
        r.Box(-hw, hw, toe, baseTop, -hd, hd, "body").Belt(baseTop - 0.02, faint: true)
            .Panel(Face.Left, 0.05).Panel(Face.Right, 0.05);
        for (var i = 0; i < seats; i++)
        {
            var x0 = -hw + i * sw;
            r.Rect(Face.Front, x0 + 0.05, x0 + sw - 0.05, toe + 0.05, baseTop - 0.06)
                .Rect(Face.Front, x0 + 0.065, x0 + sw - 0.065, toe + 0.065, baseTop - 0.075, faint: true);
        }

        // The back against the wall: a capping rail along its top, and a panel per diner above the cushions.
        r.Box(-hw, hw, baseTop, h - 0.03, -hd, -hd + back, "body");
        r.Box(-hw, hw, h - 0.03, h, -hd, -hd + back + 0.015, "body").Belt(h - 0.015, faint: true);

        // A seat and a back cushion per diner: piping round the seat, a channel and two buttons on the back.
        var backTop = Math.Min(h - 0.1, seatTop + 0.42);
        for (var i = 0; i < seats; i++)
        {
            var x0 = -hw + i * sw + 0.004;
            var x1 = x0 + sw - 0.008;
            var cx = (x0 + x1) / 2;
            r.Box(x0, x1, baseTop, seatTop, -hd + back, hd - 0.01, "fabric")
                .Belt((baseTop + seatTop) / 2)
                .Panel(Face.Top, 0.035, faint: true);
            r.Box(x0, x1, seatTop, backTop, -hd + back, -hd + back + lean, "fabric")
                .Belt(backTop - 0.02, faint: true)
                .Across(Face.Front, [seatTop + (backTop - seatTop) * 0.55], faint: true)
                .Dot(r.On(Face.Front, cx - sw * 0.2, seatTop + (backTop - seatTop) * 0.55))
                .Dot(r.On(Face.Front, cx + sw * 0.2, seatTop + (backTop - seatTop) * 0.55));
            r.Box(x0, x1, backTop, h - 0.03, -hd + back - 0.002, -hd + back + 0.002, "body", PartFlags.Detail)
                .Panel(Face.Front, 0.035, faint: true);
        }
        return r;
    }

    private static List<Part> DiningChair(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        const double s = 0.03;
        var (seatY, seatTop) = (h * 0.525, h * 0.585);
        var apron = Math.Min(0.07, seatY * 0.17);
        var stretcher = h * 0.14;
        var x = hw - 0.015 - s / 2;
        var zf = hd - 0.015 - s / 2;
        var zb = -hd + 0.015 + s / 2;

        // Front legs end under the seat, pegged to the aprons; back legs run on up as the back posts.
        foreach (var sx in new[] { -1, 1 })
        {
            var side = sx > 0 ? Face.Right : Face.Left;
            Leg(r, sx * x, zf, s, seatY, "frame")
                .Dot(r.On(Face.Front, sx * x, seatY - apron / 2))
                .Dot(r.On(side, zf, seatY - apron / 2))
                .Dot(r.On(side, zf, stretcher + 0.01));
            Leg(r, sx * x, zb, s, h, "frame")
                .Dot(r.On(side, zb, seatY - apron / 2))
                .Dot(r.On(side, zb, stretcher + 0.01))
                .Dot(r.On(Face.Back, sx * x, h - 0.045))
                .Dot(r.On(Face.Back, sx * x, seatTop + 0.072));
        }

        // Aprons set 5 mm back from the leg faces, side stretchers and a middle one between them.
        var o = 0.015 + 0.005;
        r.Box(-x + s / 2, x - s / 2, seatY - apron, seatY, hd - o - 0.02, hd - o, "frame");
        r.Box(-x + s / 2, x - s / 2, seatY - apron, seatY, -hd + o, -hd + o + 0.02, "frame");
        r.Box(hw - o - 0.02, hw - o, seatY - apron, seatY, zb + s / 2, zf - s / 2, "frame");
        r.Box(-hw + o, -hw + o + 0.02, seatY - apron, seatY, zb + s / 2, zf - s / 2, "frame");
        foreach (var sx in new[] { -1, 1 })
        {
            r.Box(sx * x - 0.009, sx * x + 0.009, stretcher, stretcher + 0.02, zb + s / 2, zf - s / 2, "frame");
        }
        r.Box(-x + 0.009, x - 0.009, stretcher, stretcher + 0.02, -0.009, 0.009, "frame");

        // The upholstered seat, in front of the back posts.
        r.Box(-hw, hw, seatY, seatTop, zb + s / 2, hd, "seat")
            .Belt((seatY + seatTop) / 2)
            .Panel(Face.Top, 0.03, faint: true);

        // The back: a carved top rail, a lower rail and the slats between them.
        var bx = x - s / 2;
        r.Box(-bx, bx, h - 0.075, h - 0.015, zb - 0.01, zb + 0.01, "frame").Panel(Face.Front, 0.012);
        r.Box(-bx, bx, seatTop + 0.06, seatTop + 0.085, zb - 0.01, zb + 0.01, "frame");
        var slats = Math.Max(3, (int)Math.Round(2 * bx / 0.075));
        for (var i = 0; i < slats; i++)
        {
            var c = -bx + (i + 0.5) * 2 * bx / slats;
            r.Box(c - 0.011, c + 0.011, seatTop + 0.085, h - 0.075, zb - 0.006, zb + 0.006, "frame");
        }
        return r;
    }

    private static List<Part> TaskChair(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var reach = Math.Min(hw, hd) - 0.03;
        var seatY = h * 0.43;

        // Five-star base: ridged arms from the hub, a puck caster under each tip.
        for (var i = 0; i < 5; i++)
        {
            var a = -Math.PI / 2 + i * 2 * Math.PI / 5;
            var (sin, cos) = Math.SinCos(a);
            r.Arm(cos * 0.055, sin * 0.055, a, reach - 0.055, 0.045, 0.07, 0.1, "frame");
            r.Across(Face.Top, [r.Last.Center.Z], faint: true);
            var (tx, tz) = (cos * (reach - 0.025), sin * (reach - 0.025));
            r.Detail(tx - 0.012, tx + 0.012, 0.045, 0.07, tz - 0.012, tz + 0.012, "frame");
            r.Cyl(tx, tz, 0.024, 0, 0.045, "frame", 12).Ring(0.0225, faint: true).TopCenter();
        }
        r.Cyl(0, 0, 0.06, 0.06, 0.11, "frame", 12).Ring(0.085, faint: true);

        // Gas lift in its telescoping shroud, the tilt mechanism and its lever.
        r.Cyl(0, 0, 0.034, 0.11, 0.28, "frame", 10).Ring(0.16, faint: true).Ring(0.21, faint: true);
        r.Cyl(0, 0, 0.025, 0.28, seatY - 0.06, "frame", 10);
        r.Box(-0.1, 0.1, seatY - 0.06, seatY, -0.12, 0.1, "frame").Panel(Face.Right, 0.01, faint: true);
        r.Detail(0.1, 0.17, seatY - 0.042, seatY - 0.03, 0.04, 0.054, "frame");
        r.Cyl(0.175, 0.047, 0.012, seatY - 0.05, seatY - 0.022, "frame", 8).TopCenter();

        // Seat pan, the spine and the back.
        r.Box(-w * 0.4, w * 0.4, seatY, seatY + 0.08, -d * 0.38, d * 0.42, "seat")
            .Belt(seatY + 0.04)
            .Panel(Face.Top, 0.04, faint: true);
        r.Box(-0.03, 0.03, seatY - 0.05, seatY - 0.02, -d * 0.44, -0.12, "frame");
        r.Box(-0.03, 0.03, seatY - 0.05, h * 0.66, -d * 0.44, -d * 0.4, "frame").Corners(Face.Back, 0.012);
        r.Box(-w * 0.36, w * 0.36, h * 0.56, h, -d * 0.4, -d * 0.33, "seat")
            .Panel(Face.Front, 0.03)
            .Across(Face.Front, [h * 0.7], faint: true);

        // Arm rests: a bracket under the seat, a post and a pad.
        if (w >= 0.5)
        {
            foreach (var s in new[] { -1, 1 })
            {
                var (p0, p1) = Order(s * w * 0.4, s * (w * 0.4 + 0.025));
                var (b0, b1) = Order(s * w * 0.25, s * (w * 0.4 + 0.025));
                r.Box(b0, b1, seatY - 0.04, seatY - 0.02, -0.06, -0.01, "frame").Dot(r.On(Face.Top, s * w * 0.3, -0.035));
                r.Box(p0, p1, seatY - 0.02, seatY + 0.2, -0.06, -0.01, "frame").Across(s > 0 ? Face.Right : Face.Left, [seatY + 0.12], faint: true);
                r.Box(p0 - 0.012, p1 + 0.012, seatY + 0.2, seatY + 0.23, -0.14, 0.12, "seat").Panel(Face.Top, 0.01, faint: true);
            }
        }
        return r;
    }

    private static List<Part> Pouf(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        r.Oval(0, 0, hw * 0.92, hd * 0.92, 0, 0.012, "fabric", 20, PartFlags.Detail);
        // Piping top and bottom, channel stitching down the side, radial stitching to a covered button.
        r.Oval(0, 0, hw, hd, 0.012, h, "fabric", 20)
            .Ring(0.04)
            .Ring(h - 0.03)
            .Knurl(2, faint: true)
            .Spokes(2, 0.12)
            .TopRing(0.12)
            .TopCenter();
        return r;
    }

    // ── Tables ──────────────────────────────────────────────────────────────

    private static List<Part> Table(double w, double d, double h, double t, double s, double inset, bool boards, bool shelf = false, bool drawer = false)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var x = hw - inset - s / 2;
        var z = hd - inset - s / 2;
        var apron = Math.Min(0.09, (h - t) * 0.18);
        var ay = h - t - apron / 2;

        // Legs on glides, pegged where the aprons meet them.
        foreach (var (sx, sz) in Corners4)
        {
            Leg(r, sx * x, sz * z, s, h - t, "legs")
                .Dot(r.On(sz > 0 ? Face.Front : Face.Back, sx * x, ay))
                .Dot(r.On(sx > 0 ? Face.Right : Face.Left, sz * z, ay));
        }

        // Aprons 5 mm back from the leg faces. A desk's front apron holds a drawer.
        const double a = 0.02, set = 0.005;
        var (ax, az) = (x + s / 2 - set, z + s / 2 - set);
        if (drawer)
        {
            var dw = Math.Min(0.5, (x - s / 2) * 1.2);
            r.Box(-x + s / 2, -dw / 2, h - t - apron, h - t, az - a, az, "legs");
            r.Box(dw / 2, x - s / 2, h - t - apron, h - t, az - a, az, "legs");
            Front(r, -dw / 2, dw / 2, h - t - apron, h - t, az - a, az, "top", "legs", Hinge.Drawer);
        }
        else
        {
            r.Box(-x + s / 2, x - s / 2, h - t - apron, h - t, az - a, az, "legs");
        }
        r.Box(-x + s / 2, x - s / 2, h - t - apron, h - t, -az, -az + a, "legs");
        r.Box(ax - a, ax, h - t - apron, h - t, -z + s / 2, z - s / 2, "legs");
        r.Box(-ax, -ax + a, h - t - apron, h - t, -z + s / 2, z - s / 2, "legs");

        if (shelf)
        {
            var sy = Math.Max(0.06, h * 0.2);
            r.Box(-x + s / 2, x - s / 2, sy, sy + 0.02, -z + s / 2, z - s / 2, "top")
                .Across(Face.Top, Steps(-z + s / 2, z - s / 2, Math.Max(1, (int)Math.Round((2 * z - s) / 0.14))), faint: true);
        }

        // The top: an arris round its edge and the seams between its boards, framed by breadboard ends.
        r.Box(-hw, hw, h - t, h, -hd, hd, "top").Belt(h - t * 0.35, faint: true);
        if (boards)
        {
            var end = Math.Min(0.07, w * 0.08);
            r.Along(Face.Top, [-hw + end, hw - end]);
            foreach (var zz in Steps(-hd, hd, Math.Max(1, (int)Math.Round(d / 0.14))))
            {
                r.Line(new Vec3(-hw + end, h, zz), new Vec3(hw - end, h, zz), faint: true);
            }
        }
        return r;
    }

    private static List<Part> SideTable(double w, double d, double h)
    {
        var r = new Rig();
        var rad = Math.Min(w, d) / 2;
        // A turned pedestal on a weighted disc: glides, screws, collars and a fluted column.
        for (var i = 0; i < 3; i++)
        {
            var a = i * 2 * Math.PI / 3 + 0.5;
            r.Cyl(Math.Cos(a) * rad * 0.52, Math.Sin(a) * rad * 0.52, 0.012, 0, 0.006, "legs", 8, PartFlags.Detail);
        }
        r.Cyl(0, 0, rad * 0.68, 0.006, 0.026, "legs", 16).Ring(0.016, faint: true).TopRing(0.55, faint: true).TopDots(3, 0.78);
        r.Cyl(0, 0, 0.032, 0.026, 0.05, "legs", 12).Ring(0.038, faint: true);
        r.Cyl(0, 0, 0.022, 0.05, h - 0.055, "legs", 10).Knurl(2, faint: true);
        r.Cyl(0, 0, 0.032, h - 0.055, h - 0.03, "legs", 12).Ring(h - 0.042, faint: true);
        r.Cyl(0, 0, rad, h - 0.03, h, "top", 24).Ring(h - 0.012, faint: true).TopRing(0.94, faint: true);
        return r;
    }

    // ── Storage ─────────────────────────────────────────────────────────────

    /// <summary>A case piece on a steel base: legs on glides, a rail frame, a carcass, a top and its fronts.</summary>
    private static List<Part> Credenza(double w, double d, double h, double legH, string layout, bool boards)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        const double s = 0.03, top = 0.022;
        Legs(r, w, d, 0.04, s, legH, "legs");
        var (lx, lz) = (hw - 0.04 - s / 2, hd - 0.04 - s / 2);
        r.Box(-lx + s / 2, lx - s / 2, legH - 0.025, legH, lz - 0.01, lz + 0.01, "legs");
        r.Box(-lx + s / 2, lx - s / 2, legH - 0.025, legH, -lz - 0.01, -lz + 0.01, "legs");
        r.Box(lx - 0.01, lx + 0.01, legH - 0.025, legH, -lz + s / 2, lz - s / 2, "legs");
        r.Box(-lx - 0.01, -lx + 0.01, legH - 0.025, legH, -lz + s / 2, lz - s / 2, "legs");
        Carcass(r, -hw, hw, legH, h - top, -hd, hd - 0.02, "body");
        Top(r, -hw, hw, h - top, h, -hd, hd, "body", boards);
        Bays(r, -hw, hw, legH, h - top, hd - 0.02, hd, "body", "legs", layout);
        return r;
    }

    private static List<Part> Wardrobe(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var plinth = Math.Min(0.06, h * 0.03);
        const double cornice = 0.04;
        var drawers = Math.Min(0.25, h * 0.12);
        r.Box(-hw + 0.02, hw - 0.02, 0, plinth, -hd + 0.02, hd - 0.06, "legs");
        Carcass(r, -hw, hw, plinth, h - cornice, -hd, hd - 0.02, "body");
        r.Box(-hw, hw, h - cornice, h, -hd, hd, "body").Belt(h - cornice * 0.5, faint: true);
        var pair = w > 0.5;
        Bays(r, -hw, hw, plinth, plinth + drawers, hd - 0.02, hd, "body", "legs", pair ? "XX" : "X");
        Bays(r, -hw, hw, plinth + drawers, h - cornice, hd - 0.02, hd, "body", "legs", pair ? "P" : "L", doorPullY: Math.Min(1.05, h * 0.5));
        return r;
    }

    private static List<Part> Bookcase(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        const double t = 0.025, plinth = 0.08;
        var shelves = Math.Max(2, (int)Math.Round((h - 0.1) / 0.38));
        var pitch = (h - plinth - t) / shelves;

        // Sides, carrying the shelf pins on their inner faces.
        r.Box(-hw, -hw + t, 0, h, -hd, hd, "frame").Along(Face.Left, [-hd + 0.012], faint: true);
        for (var s = 1; s < shelves; s++)
        {
            var y = plinth + s * pitch - t / 2 - 0.006;
            r.Dot(r.On(Face.Right, -hd + 0.05, y)).Dot(r.On(Face.Right, hd - 0.05, y));
        }
        r.Box(hw - t, hw, 0, h, -hd, hd, "frame").Along(Face.Right, [-hd + 0.012], faint: true);
        for (var s = 1; s < shelves; s++)
        {
            var y = plinth + s * pitch - t / 2 - 0.006;
            r.Dot(r.On(Face.Left, -hd + 0.05, y)).Dot(r.On(Face.Left, hd - 0.05, y));
        }
        r.Box(-hw + t, hw - t, h - t, h, -hd, hd, "frame").Across(Face.Front, [h - t / 2], faint: true);
        r.Box(-hw + t, hw - t, 0, plinth, -hd, hd - 0.012, "frame");
        r.Box(-hw + t, hw - t, plinth, h - t, -hd, -hd + 0.012, "frame").Across(Face.Front, Steps(plinth, h - t, 4), faint: true);

        // Shelves, with banding on their front edges, and the books on them.
        var seed = 0;
        for (var s = 0; s < shelves; s++)
        {
            var y = plinth + s * pitch;
            if (s > 0)
            {
                r.Box(-hw + t, hw - t, y - t / 2, y + t / 2, -hd + 0.012, hd, "frame").Across(Face.Front, [y], faint: true);
            }
            var x = -hw + t + 0.01;
            var end = hw - t - 0.01 - (s % 2 == 0 ? w * 0.25 : 0);
            while (x < end - 0.02)
            {
                var bw = 0.018 + 0.03 * Textures.Hash(seed, 3);
                var bh = Math.Min(pitch - 0.05, 0.17 + 0.12 * Textures.Hash(seed, 9));
                var bd = d * (0.62 + 0.2 * Textures.Hash(seed, 5));
                var y0 = y + (s > 0 ? t / 2 : 0);
                var front = -hd + 0.015 + bd;
                r.Box(x, Math.Min(end, x + bw), y0, y0 + bh, -hd + 0.015, front, "books", tint: BookTint(seed))
                    .Across(Face.Front, [y0 + bh * 0.12, y0 + bh * 0.86], faint: true);
                x += bw + 0.002;
                seed++;
            }
        }
        return r;
    }

    private static Vec3 BookTint(int i)
    {
        string[] palette = ["#7E3B2C", "#2F4A5E", "#C9B28A", "#3E5B45", "#B9774A", "#E3DACB", "#3A3633", "#8B7B5E", "#5D6E7E", "#A8432F"];
        return Vec3.FromSrgbHex(palette[i % palette.Length]);
    }

    // ── Beds ────────────────────────────────────────────────────────────────

    private static List<Part> Bed(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var railTop = Math.Min(0.32, h * 0.3);
        var legH = Math.Min(0.12, railTop * 0.4);
        var (matTop, duvetTop) = (railTop + 0.23, railTop + 0.26);
        Legs(r, w, d, 0.03, 0.05, legH, "frame");

        // Side and foot rails with a groove along them.
        r.Box(-hw, -hw + 0.04, legH, railTop, -hd + 0.07, hd - 0.04, "frame").Across(Face.Left, [(legH + railTop) / 2], faint: true);
        r.Box(hw - 0.04, hw, legH, railTop, -hd + 0.07, hd - 0.04, "frame").Across(Face.Right, [(legH + railTop) / 2], faint: true);
        r.Box(-hw, hw, legH, railTop, hd - 0.04, hd, "frame").Across(Face.Front, [(legH + railTop) / 2], faint: true);

        // An upholstered headboard: channel tufting and a row of buttons.
        var channels = Math.Max(2, (int)Math.Round(w / 0.2));
        r.Box(-hw, hw, legH, h, -hd, -hd + 0.07, "headboard")
            .Along(Face.Front, Steps(-hw, hw, channels), faint: true)
            .Belt(h - 0.02);
        foreach (var x in Steps(-hw, hw, channels))
        {
            r.Dot(r.On(Face.Front, x, (railTop + h) / 2 + 0.1));
        }

        // Mattress with its welts, duvet quilted in a grid with a turned-down fold, pillows and a throw.
        r.Box(-hw + 0.04, hw - 0.04, railTop, matTop, -hd + 0.09, hd - 0.04, "bedding")
            .Belt(railTop + 0.02)
            .Belt(matTop - 0.02);
        var (dz0, dz1) = (-hd + 0.62, hd - 0.01);
        r.Box(-hw + 0.01, hw - 0.01, matTop - 0.15, duvetTop, dz0, dz1, "bedding")
            .Belt(matTop - 0.13, faint: true)
            .Across(Face.Top, Steps(dz0 + 0.24, dz1, Math.Max(2, (int)Math.Round((dz1 - dz0 - 0.24) / 0.3))), faint: true)
            .Along(Face.Top, Steps(-hw + 0.01, hw - 0.01, Math.Max(2, (int)Math.Round(w / 0.3))), faint: true);
        r.Box(-hw + 0.01, hw - 0.01, duvetTop, duvetTop + 0.02, dz0, dz0 + 0.24, "bedding").Belt(duvetTop + 0.01, faint: true);
        var pillows = w > 1.1 ? 2 : 1;
        var pw = (w - 0.2) / pillows;
        for (var i = 0; i < pillows; i++)
        {
            var x0 = -hw + 0.1 + i * pw + 0.015;
            r.Box(x0, x0 + pw - 0.03, matTop, matTop + 0.13, -hd + 0.12, -hd + 0.5, "bedding").Belt(matTop + 0.065);
        }
        r.Box(-0.18, 0.18, matTop, matTop + 0.12, -hd + 0.5, -hd + 0.6, "bedding").Belt(matTop + 0.06).Dot(r.On(Face.Front, 0, matTop + 0.06));
        r.Box(-hw + 0.02, hw - 0.02, duvetTop, duvetTop + 0.015, hd - 0.46, hd - 0.02, "bedding")
            .Across(Face.Top, [hd - 0.42, hd - 0.38, hd - 0.1, hd - 0.06], faint: true);
        return r;
    }

    // ── Lighting ────────────────────────────────────────────────────────────

    private static List<Part> FloorLamp(double w, double d, double h)
    {
        var r = new Rig();
        var rad = Math.Min(w, d) / 2;
        var shade = Math.Min(0.36, h * 0.22);
        // A weighted base on a felt pad, a knurled foot collar, a two-part stem with its clamp, the socket.
        r.Cyl(0, 0, rad * 0.68, 0, 0.004, "metal", 16, PartFlags.Detail);
        r.Cyl(0, 0, rad * 0.72, 0.004, 0.03, "metal", 16).Ring(0.017, faint: true).TopRing(0.82, faint: true);
        r.Cyl(0, 0, 0.022, 0.03, 0.07, "metal", 10).Knurl().Ring(0.05);
        r.Cyl(0, 0, 0.011, 0.07, h * 0.5, "metal", 8);
        r.Cyl(0, 0, 0.016, h * 0.5, h * 0.5 + 0.04, "metal", 10).Knurl().Ring(h * 0.5 + 0.02);
        r.Cyl(0, 0, 0.009, h * 0.5 + 0.04, h - shade + 0.06, "metal", 8);
        r.Cyl(0, 0, 0.02, h - shade + 0.06, h - shade + 0.14, "metal", 10).Ring(h - shade + 0.1, faint: true);
        // The cord leaves the base to the back, through an inline switch.
        r.Detail(-0.003, 0.003, 0, 0.006, -rad, -rad * 0.72, "metal");
        r.Detail(-0.012, 0.012, 0, 0.016, -rad * 0.95, -rad * 0.8, "metal");
        // A drum shade with hems at both edges and seams round it.
        r.Cyl(0, 0, rad, h - shade, h, "shade", 16, PartFlags.Shade)
            .Ring(h - 0.008)
            .Ring(h - shade + 0.008)
            .Knurl(2, faint: true);
        r.Bulb(0, h - shade * 0.55, 0, 0.05);
        return r;
    }

    private static List<Part> TableLamp(double w, double d, double h)
    {
        var r = new Rig();
        var rad = Math.Min(w, d) / 2;
        // A turned ceramic base in stacked rounds, a socket and a drum shade.
        r.Cyl(0, 0, rad * 0.46, 0, 0.004, "base", 14, PartFlags.Detail);
        r.Cyl(0, 0, rad * 0.44, 0.004, 0.02, "base", 14).Ring(0.012, faint: true);
        r.Cyl(0, 0, rad * 0.5, 0.02, h * 0.3, "base", 14).Ring(h * 0.1, faint: true).Ring(h * 0.22, faint: true).Knurl(2, faint: true);
        r.Cyl(0, 0, rad * 0.36, h * 0.3, h * 0.38, "base", 14).Ring(h * 0.34, faint: true);
        r.Cyl(0, 0, rad * 0.2, h * 0.38, h * 0.45, "base", 12).TopRing(0.6, faint: true);
        r.Cyl(0, 0, 0.016, h * 0.45, h * 0.56, "base", 10).Ring(h * 0.5).Knurl();
        r.Cyl(0, 0, rad, h * 0.45, h, "shade", 16, PartFlags.Shade)
            .Ring(h - 0.006)
            .Ring(h * 0.45 + 0.006)
            .Knurl(2, faint: true);
        r.Bulb(0, h * 0.66, 0, 0.035);
        return r;
    }

    private static List<Part> Pendant(double w, double d, double h)
    {
        var r = new Rig();
        var rad = Math.Min(w, d) / 2;
        // Canopy against the ceiling, cord grip, cord, a socket cap with its collar, and the opal globe.
        r.Cyl(0, 0, 0.06, h - 0.025, h, "metal", 12).Ring(h - 0.008).Ring(h - 0.018, faint: true).Knurl(2, faint: true);
        r.Cyl(0, 0, 0.009, h - 0.06, h - 0.025, "metal", 8).Ring(h - 0.04).Knurl();
        r.Cyl(0, 0, 0.004, rad * 2 + 0.05, h - 0.06, "metal", 4);
        r.Cyl(0, 0, 0.028, rad * 2 - 0.01, rad * 2 + 0.05, "metal", 12).Ring(rad * 2 + 0.03).Ring(rad * 2 + 0.01, faint: true).Knurl(2, faint: true).TopRing(0.4);
        r.Bulb(0, rad, 0, rad, visible: true);
        return r;
    }

    private static List<Part> CeilingLight(double w, double d, double h)
    {
        var r = new Rig();
        var rad = Math.Min(w, d) / 2;
        // The diffuser with its moulded rings, a bezel and the backplate against the ceiling.
        r.Cyl(0, 0, rad * 0.92, 0, h * 0.5, "shade", 20, PartFlags.Shade).Ring(h * 0.18, faint: true).Ring(h * 0.34, faint: true);
        r.Cyl(0, 0, rad * 0.95, h * 0.5, h * 0.6, "body", 20).Knurl(2, faint: true);
        r.Cyl(0, 0, rad, h * 0.6, h, "body", 20).Ring(h * 0.6 + 0.006).Ring(h - 0.006, faint: true);
        r.Bulb(0, h * 0.3, 0, rad * 0.36);
        return r;
    }

    // ── Kitchen & bath ──────────────────────────────────────────────────────

    /// <summary>A deck tap at (<paramref name="x"/>, <paramref name="z"/>) on a surface at <paramref name="y"/>,
    /// its spout reaching <paramref name="reach"/> toward +X when <paramref name="alongX"/>, else along Z (toward -Z when negative).</summary>
    private static void Tap(Rig r, double x, double z, double y, double rise, double reach, bool alongX, string slot)
    {
        r.Cyl(x, z, 0.024, y, y + 0.022, slot, 12).Ring(y + 0.011, faint: true);
        r.Cyl(x, z, 0.014, y + 0.022, y + rise, slot, 10);
        r.Cyl(x, z, 0.018, y + rise * 0.55, y + rise * 0.55 + 0.02, slot, 10, PartFlags.Detail).Knurl(2);
        if (alongX)
        {
            r.Box(x, x + reach, y + rise - 0.025, y + rise, z - 0.012, z + 0.012, slot);
            r.Cyl(x + reach - 0.013, z, 0.013, y + rise - 0.045, y + rise - 0.025, slot, 8, PartFlags.Detail).Ring(y + rise - 0.035);
            r.Detail(x - 0.006, x + 0.006, y + rise * 0.7, y + rise * 0.7 + 0.012, z + 0.014, z + 0.09, slot);
        }
        else
        {
            r.Box(x - 0.012, x + 0.012, y + rise - 0.025, y + rise, Math.Min(z, z + reach), Math.Max(z, z + reach), slot);
            r.Cyl(x, z + reach - Math.CopySign(0.013, reach), 0.013, y + rise - 0.045, y + rise - 0.025, slot, 8, PartFlags.Detail).Ring(y + rise - 0.035);
            r.Detail(x + 0.014, x + 0.09, y + rise * 0.7, y + rise * 0.7 + 0.012, z - 0.006, z + 0.006, slot);
        }
    }

    /// <summary>
    /// A run of base cabinets: plinth set back under the fronts with its floor seal, carcass, fronts in
    /// <paramref name="layout"/>, worktop and upstand.
    /// </summary>
    private static Rig BaseRun(double w, double d, double h, string layout)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var toe = Math.Min(0.1, h * 0.11);
        const double top = 0.04;
        r.Box(-hw, hw, 0, toe, -hd, hd - 0.08, "cabinets");
        r.Box(-hw, hw, 0, 0.008, hd - 0.08, hd - 0.074, "metal");
        Carcass(r, -hw, hw, toe, h - top, -hd, hd - 0.04, "cabinets");
        Bays(r, -hw, hw, toe, h - top, hd - 0.04, hd - 0.02, "cabinets", "metal", layout);
        r.Box(-hw, hw, h - top, h, -hd, hd, "counter").Belt(h - 0.012, faint: true);
        r.Box(-hw, hw, h, h + 0.08, -hd, -hd + 0.015, "counter").Across(Face.Front, [h + 0.078], faint: true);
        return r;
    }

    /// <summary>An inset sink centred at <paramref name="xs"/> on a worktop at <paramref name="h"/>: rim, bowl, strainer, and the tap behind it.</summary>
    private static void Sink(Rig r, double xs, double sw, double hd, double h, string slot)
    {
        var (zs0, zs1) = (-hd + 0.12, hd - 0.08);
        r.Box(xs - sw / 2, xs + sw / 2, h, h + 0.005, zs0, zs1, slot).Panel(Face.Top, 0.035).Panel(Face.Top, 0.045, faint: true);
        r.Cyl(xs, (zs0 + zs1) / 2, 0.035, h + 0.005, h + 0.007, slot, 12, PartFlags.Detail).TopRing(0.5).TopCenter();
        Tap(r, xs, -hd + 0.07, h, 0.3, 0.2, false, slot);
    }

    private static readonly (double X, double Z, double R)[] Burners = [(-0.25, -0.12, 0.06), (0.25, -0.12, 0.045), (-0.25, 0.08, 0.045), (0.25, 0.08, 0.05)];

    /// <summary>
    /// A hob on a worktop at <paramref name="y"/>: a plate, four burners and a row of knobs along the edge the cook
    /// stands at, +Z when <paramref name="dir"/> is 1 and -Z when it is -1. Laid out for a 50 cm deep plate.
    /// </summary>
    private static void Hob(Rig r, double xc, double zc, double width, double depth, double y, int dir, string slot)
    {
        var k = depth / 0.5;
        r.Box(xc - width / 2, xc + width / 2, y, y + 0.006, zc - depth / 2, zc + depth / 2, slot).Panel(Face.Top, 0.012, faint: true);
        foreach (var (bx, bz, br) in Burners)
        {
            r.Cyl(xc + bx * width, zc + dir * bz * k, br * Math.Min(1, k), y + 0.006, y + 0.016, slot, 12, PartFlags.Detail).TopRing(0.6).TopCenter();
        }
        for (var i = 0; i < 4; i++)
        {
            r.Cyl(xc + (i - 1.5) * width * 0.18, zc + dir * 0.205 * k, 0.015, y + 0.006, y + 0.022, slot, 10, PartFlags.Detail).Spokes(10, 0, faint: false);
        }
    }

    private static List<Part> KitchenRun(double w, double d, double h)
    {
        var (hw, hd) = (w / 2, d / 2);
        var n = Math.Max(1, (int)Math.Round(w / 0.6));
        var bw = w / n;
        var sinkBay = n >= 2 ? 1 : 0;
        var hobBay = n >= 3 ? n - 1 : -1;
        var r = BaseRun(w, d, h, new string(Enumerable.Range(0, n).Select(i => i == sinkBay ? 'S' : i == hobBay || i == 0 ? 'T' : 'K').ToArray()));
        Sink(r, -hw + (sinkBay + 0.5) * bw, Math.Min(0.55, bw - 0.1), hd, h, "metal");
        // A hob over the drawers of the last bay.
        if (hobBay >= 0)
        {
            Hob(r, -hw + (hobBay + 0.5) * bw, (-hd + 0.06 + hd - 0.04) / 2, Math.Min(0.58, bw - 0.04), 0.5, h, 1, "metal");
        }
        return r;
    }

    /// <summary>
    /// A plain base counter, with no sink and no hob. Bays are about 60 cm: a drawer stack at the start, a drawer over
    /// a door (or over a pair in a wide bay) between, and two pan drawers at the end of a run of three or more.
    /// </summary>
    private static List<Part> Counter(double w, double d, double h)
    {
        var n = Math.Max(1, (int)Math.Floor(w / 0.6 + 0.25));
        var wide = w / n > 0.75;
        return BaseRun(w, d, h, new string(Enumerable.Range(0, n).Select(i =>
            n >= 2 && i == 0 ? 'T'
            : n >= 3 && i == n - 1 ? 'D'
            : wide ? 'Q' : 'K').ToArray()));
    }

    /// <summary>A sink counter: base cabinets with the sink over a sink front in the middle bay (the first of two), and no hob.</summary>
    private static List<Part> SinkCounter(double w, double d, double h)
    {
        var n = Math.Max(1, (int)Math.Round(w / 0.6));
        var bw = w / n;
        var sinkBay = (n - 1) / 2;
        var r = BaseRun(w, d, h, new string(Enumerable.Range(0, n).Select(i => i == sinkBay ? 'S' : i == 0 ? 'T' : 'K').ToArray()));
        Sink(r, -w / 2 + (sinkBay + 0.5) * bw, Math.Min(0.55, bw - 0.1), d / 2, h, "metal");
        return r;
    }

    /// <summary>The width of a farmhouse sink's bowl in a sink base <paramref name="w"/> wide: 84 cm in a 90 cm base, 3 cm of worktop either side.</summary>
    public static double FarmhouseBowlWidth(double w) => Math.Max(0.1, Math.Min(0.84, w - 0.06));

    /// <summary>
    /// An apron-front (farmhouse) sink base: a hollow fireclay bowl sitting on the cabinet with its apron proud of the
    /// doors below, the worktop cut round it on three sides, a bridge tap on the deck behind it and a strainer in the bowl.
    /// </summary>
    private static List<Part> FarmhouseSink(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var toe = Math.Min(0.1, h * 0.11);
        const double top = 0.04;
        var apron = Math.Min(0.25, (h - toe) * 0.35);
        var below = h - apron;
        var bw = FarmhouseBowlWidth(w) / 2;
        var deck = Math.Min(0.1, d * 0.18);
        var (zb, zf) = (-hd + deck, hd - 0.005);

        // Plinth and floor seal, then the sink base: its carcass and doors under the apron.
        r.Box(-hw, hw, 0, toe, -hd, hd - 0.08, "cabinets");
        r.Box(-hw, hw, 0, 0.008, hd - 0.08, hd - 0.074, "metal");
        Carcass(r, -hw, hw, toe, below, -hd, hd - 0.04, "cabinets");
        Bays(r, -hw, hw, toe, below, hd - 0.04, hd - 0.02, "cabinets", "metal", w > 0.5 ? "P" : "L");

        // The stiles beside the bowl and the rail behind it carry the worktop, which runs round the bowl on three sides.
        if (hw - bw > 0.002)
        {
            foreach (var (x0, x1) in new[] { (-hw, -bw), (bw, hw) })
            {
                r.Box(x0, x1, below, h - top, -hd, hd - 0.02, "cabinets");
                r.Box(x0, x1, h - top, h, -hd, hd, "counter").Belt(h - 0.012, faint: true);
            }
        }
        r.Box(-bw, bw, below, h - top, -hd, zb, "cabinets");
        r.Box(-bw, bw, h - top, h, -hd, zb, "counter").Belt(h - 0.012, faint: true);
        r.Box(-hw, hw, h, h + 0.08, -hd, -hd + 0.015, "counter").Across(Face.Front, [h + 0.078], faint: true);

        // The bowl: fireclay walls round a thick floor, their rim a little under the worktop. The apron carries the
        // rolled lip and the line where it sits on the cabinet; the floor shows its rounded inside corner and the strainer.
        var (wall, rim) = (Math.Min(0.03, bw * 0.15), h - 0.003);
        var floor = below + Math.Min(0.04, apron * 0.2);
        r.Box(-bw, bw, below, rim, zf - wall, zf, "bowl").Across(Face.Front, [h - 0.025, below + 0.012], faint: true);
        r.Box(-bw, bw, below, rim, zb, zb + wall, "bowl");
        r.Box(-bw, -bw + wall, below, rim, zb + wall, zf - wall, "bowl");
        r.Box(bw - wall, bw, below, rim, zb + wall, zf - wall, "bowl");
        r.Box(-bw + wall, bw - wall, below, floor, zb + wall, zf - wall, "bowl").Panel(Face.Top, Math.Min(0.03, bw * 0.15), faint: true);
        var zc = (zb + zf) / 2;
        r.Cyl(0, zc, Math.Min(0.045, bw * 0.25), floor, floor + 0.003, "metal", 12, PartFlags.Detail).TopRing(0.5).TopCenter();
        var zt = -hd + 0.015 + (deck - 0.015) / 2;
        BridgeTap(r, 0, zt, h, Math.Min(0.1, bw * 0.45), (zc - zt) * 0.75, "metal");
        return r;
    }

    /// <summary>
    /// A bridge tap on a worktop at <paramref name="y"/>: two valves with cross handles, the bridge between them, and a
    /// spout rising from the middle of the bridge and reaching <paramref name="reach"/> toward +Z.
    /// </summary>
    private static void BridgeTap(Rig r, double x, double z, double y, double spread, double reach, string slot)
    {
        var (bridge, rise) = (y + 0.09, y + 0.3);
        foreach (var vx in new[] { x - spread, x + spread })
        {
            r.Cyl(vx, z, 0.022, y, y + 0.016, slot, 12).Ring(y + 0.008, faint: true);
            r.Cyl(vx, z, 0.014, y + 0.016, y + 0.12, slot, 10);
            r.Cyl(vx, z, 0.017, y + 0.12, y + 0.135, slot, 10, PartFlags.Detail).Knurl(2);
            r.Box(vx - 0.035, vx + 0.035, y + 0.135, y + 0.145, z - 0.006, z + 0.006, slot);
            r.Box(vx - 0.006, vx + 0.006, y + 0.135, y + 0.145, z - 0.035, z - 0.006, slot);
            r.Box(vx - 0.006, vx + 0.006, y + 0.135, y + 0.145, z + 0.006, z + 0.035, slot);
            r.Cyl(vx, z, 0.009, y + 0.145, y + 0.152, slot, 8, PartFlags.Detail).TopCenter();
        }
        r.Box(x - spread, x + spread, bridge - 0.011, bridge + 0.011, z - 0.011, z + 0.011, slot);
        r.Cyl(x, z, 0.018, bridge + 0.011, bridge + 0.03, slot, 10, PartFlags.Detail).Ring(bridge + 0.02);
        r.Cyl(x, z, 0.013, bridge + 0.03, rise, slot, 10);
        r.Box(x - 0.011, x + 0.011, rise - 0.022, rise, z, z + reach, slot);
        r.Cyl(x, z + reach - 0.012, 0.012, rise - 0.05, rise - 0.022, slot, 8, PartFlags.Detail).Ring(rise - 0.036);
    }

    /// <summary>
    /// Open pantry shelving fixed to the wall: two side panels and a centre upright on a kick board, a hanging rail
    /// screwed to the wall under the top, shelves about 36 cm apart on pins, and stock on them: storage jars, tins and
    /// boxes, with a basket on the bottom shelf of each bay.
    /// </summary>
    private static List<Part> PantryShelves(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        const double t = 0.025;
        var kick = Math.Min(0.08, h * 0.04);
        var shelves = Math.Max(2, (int)Math.Round((h - kick) / 0.36));
        var pitch = (h - kick - t) / shelves;
        var bays = w > 0.9 ? 2 : 1;
        var inner = (w - (bays + 1) * t) / bays;
        double BayStart(int b) => -hw + t + b * (inner + t);

        // Side panels and the centre upright, with the shelf pins on the faces each bay sees.
        for (var b = 0; b <= bays; b++)
        {
            var x0 = -hw + b * (inner + t);
            r.Box(x0, x0 + t, 0, h, -hd, hd, "shelves");
            for (var s = 1; s < shelves; s++)
            {
                var y = kick + s * pitch - t / 2 - 0.006;
                if (b > 0)
                {
                    r.Dot(r.On(Face.Left, -hd + 0.05, y)).Dot(r.On(Face.Left, hd - 0.05, y));
                }
                if (b < bays)
                {
                    r.Dot(r.On(Face.Right, -hd + 0.05, y)).Dot(r.On(Face.Right, hd - 0.05, y));
                }
            }
        }

        var seed = 17;
        for (var b = 0; b < bays; b++)
        {
            var (x0, x1) = (BayStart(b), BayStart(b) + inner);
            r.Box(x0, x1, 0, kick, -hd, hd - 0.012, "shelves");
            r.Box(x0, x1, h - t, h, -hd, hd, "shelves").Across(Face.Front, [h - t / 2], faint: true);
            r.Box(x0, x1, h - t - 0.09, h - t, -hd, -hd + 0.015, "shelves")
                .Dot(r.On(Face.Front, x0 + 0.05, h - t - 0.045))
                .Dot(r.On(Face.Front, x1 - 0.05, h - t - 0.045));

            for (var s = 0; s < shelves; s++)
            {
                var y = kick + s * pitch + (s > 0 ? t / 2 : 0);
                if (s > 0)
                {
                    r.Box(x0, x1, y - t, y, -hd, hd, "shelves").Across(Face.Front, [y - t / 2], faint: true);
                }
                var room = pitch - t - 0.04;
                if (s == 0)
                {
                    Basket(r, x0 + 0.03, x1 - 0.03, y, Math.Min(0.26, room), -hd + 0.02, hd - 0.03);
                    continue;
                }
                Stock(r, x0 + 0.015, x1 - 0.015, y, room, -hd + 0.015, hd - 0.02, ref seed);
            }
        }
        return r;
    }

    /// <summary>A woven basket: a rim band, the weave as faint lines round it and a hand hole in its front.</summary>
    private static void Basket(Rig r, double x0, double x1, double y, double bh, double z0, double z1)
    {
        if (x1 - x0 < 0.05 || z1 - z0 < 0.05 || bh < 0.05)
        {
            return;
        }
        r.Box(x0, x1, y, y + bh - 0.02, z0, z1, "basket")
            .Across(Face.Front, Steps(y, y + bh - 0.02, 5), faint: true)
            .Across(Face.Left, Steps(y, y + bh - 0.02, 5), faint: true);
        r.Box(x0 - 0.004, x1 + 0.004, y + bh - 0.02, y + bh, z0 - 0.004, z1 + 0.004, "basket")
            .Belt(y + bh - 0.01, faint: true)
            .Rect(Face.Front, (x0 + x1) / 2 - 0.05, (x0 + x1) / 2 + 0.05, y + bh - 0.016, y + bh - 0.004);
    }

    /// <summary>
    /// A shelf's stock from <paramref name="x0"/> to <paramref name="x1"/>: storage jars with lids, tins with a
    /// lid seam, and boxes with a label, in a run that leaves gaps the way a stocked shelf does.
    /// </summary>
    private static void Stock(Rig r, double x0, double x1, double y, double room, double z0, double z1, ref int seed)
    {
        var depth = z1 - z0;
        var x = x0;
        while (x < x1 - 0.06)
        {
            var kind = (int)(Textures.Hash(seed, 1) * 3);
            var gap = 0.01 + 0.03 * Textures.Hash(seed, 7);
            switch (kind)
            {
                case 0:
                {
                    // A storage jar and its wooden lid.
                    var jr = Math.Min(0.055, Math.Min(depth / 2 - 0.005, (x1 - x) / 2));
                    var jh = Math.Min(room - 0.03, 0.16 + 0.08 * Textures.Hash(seed, 3));
                    if (jr < 0.02 || jh < 0.05)
                    {
                        return;
                    }
                    var cz = z1 - jr - 0.01;
                    r.Cyl(x + jr, cz, jr, y, y + jh, "canisters", 12).Ring(y + jh * 0.6, faint: true);
                    r.Cyl(x + jr, cz, jr * 1.02, y + jh, y + jh + 0.025, "shelves", 12).TopCenter();
                    x += 2 * jr + gap;
                    break;
                }
                case 1:
                {
                    // A tin with the rolled seam of its lid.
                    var tr = Math.Min(0.04, Math.Min(depth / 2 - 0.005, (x1 - x) / 2));
                    var th = Math.Min(room - 0.01, 0.1 + 0.05 * Textures.Hash(seed, 3));
                    if (tr < 0.015 || th < 0.04)
                    {
                        return;
                    }
                    var cz = z1 - tr - 0.01;
                    r.Cyl(x + tr, cz, tr, y, y + th, "tins", 12).Ring(y + th - 0.006);
                    x += 2 * tr + gap;
                    break;
                }
                default:
                {
                    // A box standing on its end, spine out, with a label panel.
                    var bw = Math.Min(x1 - x, 0.06 + 0.05 * Textures.Hash(seed, 5));
                    var bh = Math.Min(room - 0.01, 0.18 + 0.1 * Textures.Hash(seed, 9));
                    var bd = depth * (0.7 + 0.25 * Textures.Hash(seed, 11));
                    if (bw < 0.03 || bh < 0.05)
                    {
                        return;
                    }
                    r.Box(x, x + bw, y, y + bh, z1 - bd, z1, "stock", tint: BookTint(seed))
                        .Rect(Face.Front, x + bw * 0.15, x + bw * 0.85, y + bh * 0.45, y + bh * 0.75, faint: true);
                    x += bw + gap;
                    break;
                }
            }
            seed++;
        }
    }

    private static List<Part> WallCabinets(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        const double cap = 0.04;
        var n = Math.Max(1, (int)Math.Round(w / 0.6));
        // A light rail under, the carcass, a crown cap over, and doors in pairs with pulls near their foot.
        r.Box(-hw, hw, 0, cap, -hd, hd, "cabinets").Belt(cap * 0.5, faint: true);
        Carcass(r, -hw, hw, cap, h - cap, -hd, hd - 0.02, "cabinets");
        r.Box(-hw, hw, h - cap, h, -hd, hd, "cabinets").Belt(h - cap * 0.5, faint: true);
        var layout = new string(Enumerable.Range(0, n).Select(i => i % 2 == 0 && i < n - 1 ? 'L' : i % 2 == 1 ? 'R' : 'L').ToArray());
        Bays(r, -hw, hw, cap, h - cap, hd - 0.02, hd, "cabinets", "metal", layout, doorPullY: cap + 0.1);
        return r;
    }

    /// <summary>
    /// A kitchen island: drawers and doors on the working side (-Z), panelled ends and seating side, and knee brackets
    /// under the overhang. With a cooktop the overhang shrinks to leave room under the hob, the middle bay becomes a
    /// cooktop base (a false front over a pair of doors), and the hob's knobs face the cook. With a sink the middle bay
    /// is a sink base, and the bowl sits toward the cook with its tap on the deck behind it, spout toward the cook.
    /// </summary>
    private static List<Part> Island(double w, double d, double h, bool cooktop, bool sink = false)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var toe = Math.Min(0.1, h * 0.11);
        const double top = 0.04;
        var over = cooktop ? Math.Clamp(d - 0.62, 0, 0.3) : Math.Min(0.3, d * 0.32);
        var zs = hd - over;
        var n = Math.Max(1, (int)Math.Round((w - 0.04) / 0.6));
        if ((cooktop || sink) && n % 2 == 0)
        {
            n--;
        }
        var layout = new string(Enumerable.Range(0, n).Select(i => (cooktop || sink) && i == n / 2 ? 'S' : i == 0 || i == n - 1 ? 'T' : 'P').ToArray());

        // Plinth, carcass with panelled ends and a panelled seating side, drawers facing the kitchen (-Z).
        r.Box(-hw + 0.04, hw - 0.04, 0, toe, -hd + 0.1, zs - 0.06, "cabinets");
        r.Box(-hw + 0.02, hw - 0.02, toe, h - top, -hd + 0.04, zs, "cabinets")
            .Panel(Face.Left, 0.06)
            .Panel(Face.Right, 0.06);
        var pw = (w - 0.04) / n;
        for (var i = 0; i < n; i++)
        {
            var a = -hw + 0.02 + i * pw;
            r.Rect(Face.Front, a + 0.05, a + pw - 0.05, toe + 0.05, h - top - 0.05);
        }
        Bays(r, -hw + 0.02, hw - 0.02, toe, h - top, -hd + 0.04, -hd + 0.02, "cabinets", "metal", layout);
        r.Box(-hw, hw, h - top, h, -hd, hd, "counter").Belt(h - 0.012, faint: true);

        // Steel knee brackets under an overhang deep enough to sit at, two screws each.
        if (over >= 0.15)
        {
            var brackets = Math.Max(2, (int)Math.Round(w / 0.8));
            for (var i = 0; i < brackets; i++)
            {
                var x = -hw + 0.12 + i * (w - 0.24) / (brackets - 1);
                r.Box(x - 0.006, x + 0.006, h - top - 0.16, h - top, zs, zs + over * 0.75, "metal")
                    .Dot(r.On(Face.Right, zs + 0.03, h - top - 0.04))
                    .Dot(r.On(Face.Right, zs + 0.03, h - top - 0.12));
            }
        }
        if (cooktop)
        {
            var (z0, z1) = (-hd + 0.04, zs);
            Hob(r, 0, (z0 + z1) / 2, Math.Min(0.76, w - 0.24), Math.Min(0.52, z1 - z0 - 0.04), h, -1, "metal");
        }
        if (sink)
        {
            var deck = Math.Min(0.12, (zs + hd) * 0.25);
            var (z0, z1) = (-hd + Math.Min(0.06, d * 0.08), zs - deck);
            var sw = Math.Min(0.76, w - 0.3);
            r.Box(-sw / 2, sw / 2, h, h + 0.005, z0, z1, "metal").Panel(Face.Top, Math.Min(0.035, (z1 - z0) * 0.2)).Panel(Face.Top, Math.Min(0.045, (z1 - z0) * 0.28), faint: true);
            r.Cyl(0, (z0 + z1) / 2, Math.Min(0.035, (z1 - z0) * 0.2), h + 0.005, h + 0.007, "metal", 12, PartFlags.Detail).TopRing(0.5).TopCenter();
            Tap(r, 0, zs - deck * 0.55, h, 0.3, -Math.Min(0.2, (z1 - z0) * 0.6), false, "metal");
        }
        return r;
    }

    /// <summary>
    /// A counter stool for an island or a bar: an upholstered seat at counter height on four steel legs braced by a
    /// footrest ring, and, when the stool is tall enough, a low padded back on the back legs carried up as posts.
    /// </summary>
    private static List<Part> CounterStool(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var s = Math.Min(0.022, Math.Min(w, d) * 0.08);
        var back = h - 0.62 >= 0.12;
        var seatTop = back ? Math.Min(0.66, h - 0.14) : h;
        var seatY = seatTop - Math.Min(0.05, seatTop * 0.08);
        var apron = Math.Min(0.035, seatY * 0.06);
        var foot = seatY * 0.36;
        var t = s * 0.7;
        var x = hw - 0.012 - s / 2;
        var zf = hd - 0.012 - s / 2;
        var zb = -hd + 0.012 + s / 2;

        // Four steel legs, a weld where each rail meets them; the back pair runs on up as the back posts.
        foreach (var sx in new[] { -1, 1 })
        {
            var side = sx > 0 ? Face.Right : Face.Left;
            Leg(r, sx * x, zf, s, seatY, "frame")
                .Dot(r.On(side, zf, foot + t / 2))
                .Dot(r.On(side, zf, seatY - apron / 2))
                .Dot(r.On(Face.Front, sx * x, foot + t / 2));
            Leg(r, sx * x, zb, s, back ? h : seatY, "frame")
                .Dot(r.On(side, zb, foot + t / 2))
                .Dot(r.On(side, zb, seatY - apron / 2))
                .Dot(r.On(Face.Back, sx * x, foot + t / 2));
        }

        // The footrest ring at the height a heel finds, and steel aprons under the seat, butted to the legs.
        r.Box(-x + s / 2, x - s / 2, foot, foot + t, zf - t / 2, zf + t / 2, "frame").Belt(foot + t / 2, faint: true);
        r.Box(-x + s / 2, x - s / 2, foot, foot + t, zb - t / 2, zb + t / 2, "frame");
        r.Box(-x + s / 2, x - s / 2, seatY - apron, seatY, zf - t / 2, zf + t / 2, "frame");
        r.Box(-x + s / 2, x - s / 2, seatY - apron, seatY, zb - t / 2, zb + t / 2, "frame");
        foreach (var sx in new[] { -1, 1 })
        {
            r.Box(sx * x - t / 2, sx * x + t / 2, foot, foot + t, zb + s / 2, zf - s / 2, "frame");
            r.Box(sx * x - t / 2, sx * x + t / 2, seatY - apron, seatY, zb + s / 2, zf - s / 2, "frame");
        }

        // The upholstered seat, in front of the back posts, with a welt round its edge and four buttons.
        var sz0 = back ? zb + s / 2 : -hd;
        r.Box(-hw, hw, seatY, seatTop, sz0, hd, "seat")
            .Belt((seatY + seatTop) / 2)
            .Panel(Face.Top, Math.Min(0.03, hw * 0.15), faint: true);
        var (bu, bv) = (hw * 0.4, (hd - sz0) * 0.2);
        foreach (var (ux, uz) in Corners4)
        {
            r.Dot(r.On(Face.Top, ux * bu, (sz0 + hd) / 2 + uz * bv));
        }

        if (back)
        {
            // The low back: a padded band between the posts, and a rail under it.
            var bx = x - s / 2;
            r.Box(-bx, bx, h - 0.09, h - 0.012, zb - s * 0.55, zb + s * 0.55, "seat").Belt(h - 0.051, faint: true);
            r.Box(-bx, bx, seatTop + 0.035, seatTop + 0.05, zb - s * 0.3, zb + s * 0.3, "frame");
        }
        return r;
    }

    /// <summary>
    /// A tall oven housing: a pan drawer, a wall oven with its control strip and a windowed door, a microwave with a
    /// keypad, doors over them and a crown.
    /// </summary>
    private static List<Part> OvenTower(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var (toe, crown) = (Math.Min(0.1, h * 0.05), Math.Min(0.08, h * 0.04));
        var y1 = toe + h * 0.12;
        var y2 = y1 + h * 0.34;
        var y3 = y2 + h * 0.2;
        var y4 = h - crown;
        var (zIn, zOut) = (hd - 0.04, hd - 0.02);
        TallCarcass(r, w, d, h, toe, crown);
        Bays(r, -hw, hw, toe, y1, zIn, zOut, "cabinets", "metal", "X");
        Bays(r, -hw, hw, y3, y4, zIn, zOut, "cabinets", "metal", w > 0.5 ? "P" : "L", doorPullY: y3 + 0.1);

        // The appliances sit between the carcass sides, standing out to the face of the fronts.
        var ax = hw - Math.Min(0.03, w * 0.05);
        var aw = 2 * ax;

        // Wall oven: control strip with a display and two knobs, a door with its window and a bar handle.
        var strip = Math.Min(0.1, (y2 - y1) * 0.15);
        r.Box(-ax, ax, y2 - strip - Gap, y2 - Gap, zIn, zOut, "metal")
            .Rect(Face.Front, -aw * 0.14, aw * 0.14, y2 - strip * 0.75, y2 - strip * 0.3)
            .Dot(r.On(Face.Front, -aw * 0.34, y2 - strip * 0.52))
            .Dot(r.On(Face.Front, aw * 0.34, y2 - strip * 0.52));
        var (od0, od1) = (y1 + Gap, y2 - strip - Gap * 2);
        r.Box(-ax, ax, od0, od1, zIn, zOut, "metal")
            .Rect(Face.Front, -ax + aw * 0.12, ax - aw * 0.12, od0 + (od1 - od0) * 0.18, od1 - (od1 - od0) * 0.24)
            .Rect(Face.Front, -ax + aw * 0.12 + 0.01, ax - aw * 0.12 - 0.01, od0 + (od1 - od0) * 0.18 + 0.01, od1 - (od1 - od0) * 0.24 - 0.01, faint: true)
            .Across(Face.Front, [od0 + 0.02], faint: true);
        Pull(r, 0, od1 - (od1 - od0) * 0.1, zOut, 1, aw * 0.7, false, "metal");

        // Microwave: a door with its window on the left, a keypad of buttons and a start bar on the right.
        var (m0, m1) = (y2 + Gap, y3 - Gap);
        var mh = m1 - m0;
        var door = -ax + aw * 0.72;
        r.Box(-ax, ax, m0, m1, zIn, zOut, "metal")
            .Along(Face.Front, [door], faint: false)
            .Rect(Face.Front, -ax + aw * 0.08, door - aw * 0.08, m0 + mh * 0.16, m1 - mh * 0.16)
            .Rect(Face.Front, -ax + aw * 0.08 + 0.01, door - aw * 0.08 - 0.01, m0 + mh * 0.16 + 0.01, m1 - mh * 0.16 - 0.01, faint: true)
            .Rect(Face.Front, door + aw * 0.04, ax - aw * 0.04, m1 - mh * 0.24, m1 - mh * 0.1);
        var (kx0, kx1) = (door + aw * 0.07, ax - aw * 0.07);
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 3; col++)
            {
                r.Dot(r.On(Face.Front, kx0 + (kx1 - kx0) * col / 2, m1 - mh * (0.36 + row * 0.11)));
            }
        }
        r.Rect(Face.Front, door + aw * 0.04, ax - aw * 0.04, m0 + mh * 0.1, m0 + mh * 0.18);
        Pull(r, door - aw * 0.05, (m0 + m1) / 2, zOut, 1, mh * 0.5, true, "metal");
        return r;
    }

    /// <summary>A tall pantry: a lower and an upper door, pairs when the cabinet is wider than 60 cm, and a crown.</summary>
    private static List<Part> Pantry(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var (toe, crown) = (Math.Min(0.1, h * 0.05), Math.Min(0.08, h * 0.04));
        var split = toe + Math.Min(0.9, (h - toe - crown) * 0.42);
        var doors = w > 0.65 ? "P" : "L";
        TallCarcass(r, w, d, h, toe, crown);
        Bays(r, -hw, hw, toe, split, hd - 0.04, hd - 0.02, "cabinets", "metal", doors);
        Bays(r, -hw, hw, split, h - crown, hd - 0.04, hd - 0.02, "cabinets", "metal", doors, doorPullY: split + 0.14);
        return r;
    }

    /// <summary>
    /// A tall pantry behind full-height doors, a pair when wider than 60 cm, whose upper panels are beaded round one
    /// round arch across the whole front: an arched doorway in cabinetry. The meeting stile splits the arch at its
    /// crown. A door too short or too narrow for the arch keeps the plain shaker front.
    /// </summary>
    private static List<Part> ArchedPantry(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var (toe, crown) = (Math.Min(0.1, h * 0.05), Math.Min(0.08, h * 0.04));
        var (zIn, zOut) = (hd - 0.04, hd - 0.02);
        TallCarcass(r, w, d, h, toe, crown);
        var (y0, y1) = (toe + Gap, h - crown - Gap);
        var fh = y1 - y0;
        var pair = w > 0.65;
        var leaves = pair ? new[] { (-hw, 0.0, Hinge.Left), (0.0, hw, Hinge.Right) } : [(-hw, hw, Hinge.Left)];
        var inset = Math.Min(0.05, 0.16 * Math.Min((pair ? hw : w) - 2 * Gap, fh));
        var radius = hw - Gap - inset;                    // the arch springs from the panels' outer edges
        var rail = y0 + fh * 0.32;                         // the rail between the lower panel and the arched one
        var spring = y1 - inset - radius;
        if (fh <= 1.2 || radius < 0.1 || spring < rail + inset)
        {
            foreach (var (a, b, kind) in leaves)
            {
                Front(r, a, b, toe, h - crown, zIn, zOut, "cabinets", "metal", kind);
            }
            return r;
        }
        const double bevel = 0.006;
        var pullY = Math.Min(1.05, y0 + fh * 0.5);
        foreach (var (a, b, kind) in leaves)
        {
            var (x0, x1) = (a + Gap, b - Gap);
            r.Box(x0, x1, y0, y1, zIn, zOut, "cabinets");
            r.Rect(Face.Front, x0 + inset, x1 - inset, y0 + inset, rail - inset / 2)
                .Rect(Face.Front, x0 + inset + bevel, x1 - inset - bevel, y0 + inset + bevel, rail - inset / 2 - bevel, faint: true);
            // The arched panel: a bead applied round it, up both sides, over the arch and along the rail. A
            // moulding, so the arch stands in the light as well as in the drawing.
            var (u0, u1, v0) = (x0 + inset, x1 - inset, rail + inset / 2);
            double Rise(double u) => spring + Math.Sqrt(Math.Max(0, radius * radius - u * u));
            var (t0, t1) = (Math.Acos(Math.Clamp(u0 / radius, -1, 1)), Math.Acos(Math.Clamp(u1 / radius, -1, 1)));
            var n = Math.Max(4, (int)Math.Ceiling(Math.Abs(t0 - t1) * radius / 0.025));
            var path = new List<Vec2> { new(u0, v0), new(u0, Rise(u0)) };
            for (var i = 1; i < n; i++)
            {
                var t = t0 + (t1 - t0) * i / n;
                path.Add(new Vec2(radius * Math.Cos(t), spring + radius * Math.Sin(t)));
            }
            path.AddRange([new Vec2(u1, Rise(u1)), new Vec2(u1, v0)]);
            r.Bead(path, true, 0.016, zOut, zOut + 0.008, "cabinets");
            var px = kind == Hinge.Left ? x1 - Math.Max(0.03, inset * 0.6) : x0 + Math.Max(0.03, inset * 0.6);
            Pull(r, px, pullY, zOut, 1, Math.Min(0.16, fh * 0.3), true, "metal");
        }
        return r;
    }

    /// <summary>The body of a tall cabinet: plinth and floor seal, carcass, and a crown stepped out to the face of the fronts.</summary>
    private static void TallCarcass(Rig r, double w, double d, double h, double toe, double crown)
    {
        var (hw, hd) = (w / 2, d / 2);
        r.Box(-hw, hw, 0, toe, -hd, hd - 0.08, "cabinets");
        r.Box(-hw, hw, 0, 0.008, hd - 0.08, hd - 0.074, "metal");
        Carcass(r, -hw, hw, toe, h - crown, -hd, hd - 0.04, "cabinets");
        var y = h - crown;
        foreach (var (k0, k1, z) in new[] { (0.0, 0.35, hd - 0.03), (0.35, 0.7, hd - 0.015), (0.7, 1.0, hd) })
        {
            r.Box(-hw, hw, y + crown * k0, y + crown * k1, -hd, z, "cabinets").Belt(y + crown * (k0 + k1) / 2, faint: true);
        }
    }

    /// <summary>
    /// A diagonal corner unit, the way fitted kitchens build one: the room corner sits at the back-left, and the
    /// face runs on the diagonal between the front corners of the neighbours, which butt two returns
    /// <c>r</c> deep (a base cabinet's 62 cm): one on the right side, one on the front. <paramref name="body"/>
    /// builds the cabinet behind the face (oven tower, pantry) at the face's width and the depth that puts its
    /// back corners on the walls; wedges close the corners on either side and behind it.
    /// </summary>
    private static List<Part> Corner(double w, double d, double h, Func<double, double, double, List<Part>> body)
    {
        var ret = Math.Min(0.62, Math.Max(Math.Min(w, d) - 0.3, Math.Min(w, d) * 0.4));
        var a = new Vec2(w / 2, -d / 2 + ret);
        var b = new Vec2(-w / 2 + ret, d / 2);
        var f = (b - a).Length;
        var n = new Vec2((d - ret) / f, (w - ret) / f);
        var t = Math.Min(ret / n.X, ret / n.Y);
        var (a1, b1) = (a - n * t, b - n * t);
        var (toe, crown) = (Math.Min(0.1, h * 0.05), Math.Min(0.08, h * 0.04));
        var r = new Rig();

        // Behind the body, the corner itself: closed at the top so the unit reads as one cabinet from above.
        r.Wedge(-w / 2, a1.X, 0, h - crown, -d / 2, b1.Y, 2, "cabinets");
        // The right return: its end panel takes the neighbour's side; the box under it reaches the back wall.
        r.Box(a1.X, w / 2, 0, h, -d / 2, a1.Y, "cabinets");
        r.Wedge(a1.X, w / 2, 0, h, a1.Y, a.Y, 3, "cabinets")
            .Across(Face.Right, [toe, h - crown], faint: true)
            .Along(Face.Right, [a.Y - 0.02], faint: true);
        // The front return, the same on the other side.
        r.Box(-w / 2, b1.X, 0, h, b1.Y, d / 2, "cabinets");
        r.Wedge(b1.X, b.X, 0, h, b1.Y, d / 2, 1, "cabinets")
            .Across(Face.Front, [toe, h - crown], faint: true)
            .Along(Face.Front, [b.X - 0.02], faint: true);

        r.Parts.AddRange(Moved(body(f, t, h), Math.Atan2(-n.X, n.Y), (a + b) * 0.5 - n * (t / 2)));
        return r;
    }

    /// <summary>Parts turned on the plan by <paramref name="angle"/> about the origin, then moved by <paramref name="offset"/>.</summary>
    private static IEnumerable<Part> Moved(List<Part> parts, double angle, Vec2 offset)
    {
        var (sin, cos) = Math.SinCos(angle);
        Vec3 Place(Vec3 p) => new(p.X * cos - p.Z * sin + offset.X, p.Y, p.X * sin + p.Z * cos + offset.Y);
        foreach (var p in parts)
        {
            if (p.IsMark)
            {
                yield return p with { Min = Place(p.Min), Max = Place(p.Max) };
                continue;
            }
            var c = p.Center;
            var shift = Place(c) - c;
            yield return p with { Min = p.Min + shift, Max = p.Max + shift, Turn = p.Turn + angle };
        }
    }

    private static List<Part> Fridge(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var split = h * 0.62;
        const double kick = 0.1, door = 0.04;
        foreach (var (sx, sz) in Corners4)
        {
            r.Cyl(sx * (hw - 0.05), sz * (hd - 0.08), 0.015, 0, 0.02, "body", 8, PartFlags.Detail);
        }
        // A kick grille of closed slots, the cabinet, a fridge door with its dispenser, a freezer drawer.
        r.Box(-hw + 0.01, hw - 0.01, 0.02, kick, -hd + 0.02, hd - door - 0.01, "body");
        var slots = Math.Max(3, (int)Math.Round((w - 0.12) / 0.06));
        for (var i = 0; i < slots; i++)
        {
            var x0 = -hw + 0.06 + i * (w - 0.12) / slots;
            r.Rect(Face.Front, x0 + 0.008, x0 + (w - 0.12) / slots - 0.008, 0.04, kick - 0.02);
        }
        r.Box(-hw, hw, kick, h, -hd, hd - door, "body").Along(Face.Left, [-hd + 0.03], faint: true).Along(Face.Right, [-hd + 0.03], faint: true);
        // The dispenser recess, its paddle and a display with two buttons, in proportion to the door.
        var (dh, dx, dw) = (h - split, -hw + w * 0.13, w * 0.27);
        double Y(double f) => split + dh * f;
        r.Box(-hw + Gap, hw - Gap, split + Gap, h - Gap, hd - door, hd, "body")
            .Panel(Face.Front, 0.012, faint: true)
            .Rect(Face.Front, dx, dx + dw, Y(0.455), Y(0.853))
            .Rect(Face.Front, dx + dw * 0.15, dx + dw * 0.85, Y(0.512), Y(0.711), faint: true)
            .Rect(Face.Front, dx + dw * 0.15, dx + dw * 0.85, Y(0.754), Y(0.811))
            .Dot(r.On(Face.Front, dx + dw * 0.3, Y(0.782)))
            .Dot(r.On(Face.Front, dx + dw * 0.7, Y(0.782)));
        Pull(r, hw - 0.06, split + 0.3, hd, 1, Math.Min(0.4, (h - split) * 0.5), true, "body");
        r.Box(-hw + Gap, hw - Gap, kick + Gap, split - Gap, hd - door, hd, "body").Panel(Face.Front, 0.012, faint: true);
        Pull(r, 0, split - 0.07, hd, 1, w * 0.5, false, "body");
        return r;
    }

    // ── Appliances ──────────────────────────────────────────────────────────

    /// <summary>Four levelling feet in from the corners, between <paramref name="zBack"/> and <paramref name="zFront"/>, each with its lock ring.</summary>
    private static void Feet(Rig r, double w, double y1, double zBack, double zFront, string slot)
    {
        var s = Math.Min(0.015, w * 0.03);
        foreach (var (sx, sz) in Corners4)
        {
            r.Cyl(sx * (w / 2 - s * 3), sz < 0 ? zBack + s * 2 : zFront - s * 2, s, 0, y1, slot, 8, PartFlags.Detail).Ring(y1 * 0.5, faint: true);
        }
    }

    /// <summary>Closed slots in a row across the last box's front between heights <paramref name="v0"/> and <paramref name="v1"/>.</summary>
    private static void Slots(Rig r, double u0, double u1, double v0, double v1, double pitch)
    {
        var n = Math.Max(3, (int)Math.Round((u1 - u0) / pitch));
        var p = (u1 - u0) / n;
        for (var i = 0; i < n; i++)
        {
            r.Rect(Face.Front, u0 + i * p + p * 0.22, u0 + (i + 1) * p - p * 0.22, v0, v1);
        }
    }

    /// <summary>
    /// A built-in dishwasher under a run's worktop: feet behind a kick plate of closed vent slots, the tub, a door with
    /// a bar handle, hinges and a badge, a control strip with a display, six buttons and a status light, and the
    /// worktop and upstand over it, so a run with a dishwasher in it reads as one.
    /// </summary>
    private static List<Part> Dishwasher(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var toe = Math.Min(0.1, h * 0.11);
        const double top = 0.04;
        var (x0, x1) = (-hw + Math.Min(0.004, w * 0.01), hw - Math.Min(0.004, w * 0.01));
        var (zIn, zOut) = (hd - 0.045, hd - 0.02);

        // Feet on a base frame, and the kick plate set back like a plinth, with its vent slots.
        Feet(r, w, toe * 0.4, -hd + 0.04, hd - 0.09, "body");
        r.Box(x0, x1, toe * 0.4, toe, -hd + 0.04, hd - 0.09, "body");
        r.Box(x0, x1, Math.Min(0.004, toe * 0.1), toe, hd - 0.09, hd - 0.08, "body");
        Slots(r, x0 + w * 0.08, x1 - w * 0.08, toe * 0.3, toe * 0.75, 0.05);

        // The tub, its side seam where the back panel meets it.
        r.Box(x0, x1, toe, h - top - 0.004, -hd + 0.03, zIn, "body")
            .Along(Face.Left, [-hd + d * 0.1], faint: true)
            .Along(Face.Right, [-hd + d * 0.1], faint: true);

        // The control strip: a display, a status light, then six buttons.
        var yTop = h - top - 0.004;
        var strip = Math.Min(0.09, (yTop - toe) * 0.12);
        var ys = yTop - strip;
        r.Box(x0 + Gap, x1 - Gap, ys, yTop, zIn, zOut, "body")
            .Rect(Face.Front, -w * 0.3, -w * 0.08, ys + strip * 0.3, yTop - strip * 0.3)
            .Rect(Face.Front, -w * 0.3 + strip * 0.06, -w * 0.08 - strip * 0.06, ys + strip * 0.36, yTop - strip * 0.36, faint: true)
            .Dot(r.On(Face.Front, -w * 0.38, ys + strip / 2));
        var bs = Math.Min(0.009, strip * 0.12);
        for (var i = 0; i < 6; i++)
        {
            var bx = w * (0.04 + i * 0.065);
            r.Detail(bx - bs, bx + bs, ys + strip / 2 - bs * 0.6, ys + strip / 2 + bs * 0.6, zOut, zOut + 0.003, "body");
        }

        // The door: a faint pressed panel, a badge near its foot, a bar handle, and the hinges at its foot.
        var (d0, d1) = (toe + Gap, ys - Gap);
        var dh = d1 - d0;
        r.Box(x0 + Gap, x1 - Gap, d0, d1, zIn, zOut, "body")
            .Panel(Face.Front, Math.Min(0.02, w * 0.035), faint: true)
            .Rect(Face.Front, -w * 0.07, w * 0.07, d0 + dh * 0.05, d0 + dh * 0.08);
        Pull(r, 0, d1 - dh * 0.07, zOut, 1, w * 0.62, false, "body");
        foreach (var sx in new[] { -1, 1 })
        {
            var hx = sx * (hw - w * 0.05);
            r.Detail(hx - w * 0.015, hx + w * 0.015, d0, d0 + dh * 0.05, zIn - 0.02, zIn, "body");
        }

        // The run's worktop and upstand, continued over the dishwasher.
        r.Box(-hw, hw, h - top, h, -hd, hd, "counter").Belt(h - 0.012, faint: true);
        r.Box(-hw, hw, h, h + 0.08, -hd, -hd + 0.015, "counter").Across(Face.Front, [h + 0.078], faint: true);
        return r;
    }

    /// <summary>
    /// A freestanding gas range with its cooktop at a counter's height: feet, a storage drawer, an oven door with its
    /// window and bar handle, a control rail of five knobs in their bezels, four burners under two cast-iron grates,
    /// and a backguard with a clock and a row of closed vent slots.
    /// </summary>
    private static List<Part> Range(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var ct = h * 0.82;
        var kick = ct * 0.07;
        var rail = ct * 0.11;
        var (zf, zo) = (hd - 0.055, hd - 0.03);

        // Feet, the toe recess, and the body with its side seams.
        Feet(r, w, kick * 0.4, -hd + 0.04, zf - 0.04, "body");
        r.Box(-hw + 0.01, hw - 0.01, kick * 0.4, kick, -hd + 0.03, zf - 0.03, "body");
        r.Box(-hw, hw, kick, ct, -hd, zf, "body")
            .Along(Face.Left, [-hd + d * 0.08, zf - d * 0.04], faint: true)
            .Along(Face.Right, [-hd + d * 0.08, zf - d * 0.04], faint: true);

        // A storage drawer, then the oven door: window, its inner glass, the door seal and a badge.
        var y1 = kick + (ct - kick - rail) * 0.2;
        var y2 = ct - rail;
        var fx = hw - Math.Min(0.006, w * 0.01);
        r.Box(-fx, fx, kick + Gap, y1 - Gap, zf, zo, "body").Panel(Face.Front, Math.Min(0.015, (y1 - kick) * 0.15), faint: true);
        Pull(r, 0, (kick + y1) / 2, zo, 1, w * 0.5, false, "body");
        var (o0, o1) = (y1 + Gap, y2 - Gap);
        var oh = o1 - o0;
        r.Box(-fx, fx, o0, o1, zf, zo, "body")
            .Rect(Face.Front, -w * 0.32, w * 0.32, o0 + oh * 0.2, o1 - oh * 0.28)
            .Rect(Face.Front, -w * 0.32 + oh * 0.02, w * 0.32 - oh * 0.02, o0 + oh * 0.22, o1 - oh * 0.3, faint: true)
            .Across(Face.Front, [o0 + oh * 0.04], faint: true)
            .Rect(Face.Front, -w * 0.06, w * 0.06, o0 + oh * 0.08, o0 + oh * 0.11);
        Pull(r, 0, o1 - oh * 0.1, zo, 1, w * 0.78, false, "body");

        // The control rail: five bezels, then the knobs standing in them, each with a pointer.
        var ky = y2 + rail * 0.55;
        var ks = Math.Min(0.02, rail * 0.25);
        r.Box(-hw, hw, y2, ct, zf, zo, "body").Across(Face.Front, [y2 + rail * 0.1], faint: true);
        for (var i = 0; i < 5; i++)
        {
            r.Circle(Face.Front, (i - 2) * w * 0.17, ky, ks * 1.35, 16, faint: true);
        }
        for (var i = 0; i < 5; i++)
        {
            var kx = (i - 2) * w * 0.17;
            r.Box(kx - ks, kx + ks, ky - ks, ky + ks, zo, zo + 0.02, "grates")
                .Circle(Face.Front, kx, ky, ks * 0.85, 16)
                .Line(r.On(Face.Front, kx, ky), r.On(Face.Front, kx, ky + ks * 0.75));
        }

        // The cooktop over the rail, four burners, and two grates: a frame and a cross over each pair of burners.
        var zb = -hd + Math.Min(0.07, d * 0.1);
        var cy = ct + 0.01;
        r.Box(-hw, hw, ct, cy, zb, zo, "body").Panel(Face.Top, Math.Min(0.015, w * 0.02), faint: true);
        var zc = (zb + zo) / 2;
        var dz = (zo - zb) * 0.25;
        foreach (var (bx, bz, br) in new[] { (-1, 1, 0.055), (1, 1, 0.045), (-1, -1, 0.045), (1, -1, 0.06) })
        {
            var (x, z, rr) = (bx * w * 0.25, zc + bz * dz, br * Math.Min(1, w / 0.76));
            r.Cyl(x, z, rr, cy, cy + 0.008, "grates", 16).TopRing(0.72, faint: true);
            r.Cyl(x, z, rr * 0.55, cy + 0.008, cy + 0.013, "grates", 12, PartFlags.Detail).TopCenter();
        }
        var t = Math.Min(0.012, w * 0.016);
        var (gz0, gz1) = (zb + (zo - zb) * 0.05, zo - (zo - zb) * 0.07);
        var gh = cy + 0.026;
        foreach (var sx in new[] { -1, 1 })
        {
            var (gx0, gx1) = sx < 0 ? (-hw + w * 0.03, -w * 0.008) : (w * 0.008, hw - w * 0.03);
            r.Box(gx0, gx1, cy, gh, gz1 - t, gz1, "grates");
            r.Box(gx0, gx1, cy, gh, gz0, gz0 + t, "grates");
            r.Box(gx0, gx0 + t, cy, gh, gz0 + t, gz1 - t, "grates");
            r.Box(gx1 - t, gx1, cy, gh, gz0 + t, gz1 - t, "grates");
            r.Box(gx0 + t, gx1 - t, cy + 0.016, gh, zc - t / 2, zc + t / 2, "grates", PartFlags.Detail);
            r.Box(sx * w * 0.25 - t / 2, sx * w * 0.25 + t / 2, cy + 0.016, gh, gz0 + t, gz1 - t, "grates", PartFlags.Detail);
        }

        // The backguard: a cap seam round it, a clock with a button each side, and vent slots along its foot.
        var bg = h - cy;
        r.Box(-hw, hw, cy, h, -hd, zb, "body")
            .Belt(h - bg * 0.12, faint: true)
            .Rect(Face.Front, -w * 0.11, w * 0.11, cy + bg * 0.42, cy + bg * 0.72)
            .Rect(Face.Front, -w * 0.11 + bg * 0.04, w * 0.11 - bg * 0.04, cy + bg * 0.47, cy + bg * 0.67, faint: true)
            .Dot(r.On(Face.Front, -w * 0.16, cy + bg * 0.57))
            .Dot(r.On(Face.Front, w * 0.16, cy + bg * 0.57));
        Slots(r, -hw + w * 0.08, hw - w * 0.08, cy + bg * 0.12, cy + bg * 0.24, 0.04);
        return r;
    }

    /// <summary>
    /// A wall chimney hood: two lamps under a slab canopy with a seam round it, a control strip of buttons with a power
    /// light, and a chimney in two telescoping sections, the upper one vented by closed slots, up to a ceiling bracket.
    /// </summary>
    private static List<Part> RangeHood(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var ch = Math.Min(0.09, h * 0.12);
        var lamp = Math.Min(0.006, ch * 0.08);
        foreach (var sx in new[] { -1, 1 })
        {
            r.Cyl(sx * w * 0.25, hd * 0.3, Math.Min(0.03, w * 0.04), 0, lamp, "body", 12, PartFlags.Detail);
        }
        var ct = (lamp + ch) / 2;
        var cs = (ch - lamp) * 0.22;
        r.Box(-hw, hw, lamp, ch, -hd, hd - 0.003, "body")
            .Belt(ch - (ch - lamp) * 0.25, faint: true)
            .Panel(Face.Top, Math.Min(0.02, w * 0.03), faint: true)
            .Rect(Face.Front, w * 0.08, w * 0.42, ct - cs * 1.4, ct + cs * 0.6)
            .Dot(r.On(Face.Front, w * 0.38, ct - cs * 0.4));
        for (var i = 0; i < 4; i++)
        {
            var bx = w * (0.12 + i * 0.06);
            r.Detail(bx - w * 0.018, bx + w * 0.018, ct - cs, ct + cs * 0.2, hd - 0.003, hd, "body");
        }

        // The chimney: the lower section with its lip, the upper sliding inside it, the bracket at the ceiling.
        var (cw, cd) = (Math.Min(0.32, w * 0.42), Math.Min(0.26, d * 0.52));
        var mid = ch + (h - ch) * 0.48;
        var cap = Math.Min(0.012, h * 0.015);
        r.Box(-cw / 2, cw / 2, ch, mid, -hd, -hd + cd, "body").Belt(mid - Math.Min(0.01, (mid - ch) * 0.05), faint: true);
        var (iw, id) = (cw / 2 - Math.Min(0.004, cw * 0.02), cd - Math.Min(0.004, cd * 0.02));
        r.Box(-iw, iw, mid, h - cap, -hd, -hd + id, "body");
        Slots(r, -iw * 0.7, iw * 0.7, h - cap - (h - mid) * 0.3, h - cap - (h - mid) * 0.1, 0.035);
        r.Box(-cw / 2, cw / 2, h - cap, h, -hd, -hd + cd, "body")
            .Dot(r.On(Face.Front, -cw * 0.38, h - cap / 2))
            .Dot(r.On(Face.Front, cw * 0.38, h - cap / 2));
        return r;
    }

    /// <summary>
    /// An over-the-range microwave: grease filters with their louvres and two lamps underneath, the cabinet with its
    /// side seams, a top vent of closed slots, a door with its window and bar handle, and a keypad panel with a
    /// display, twelve keys and a start bar.
    /// </summary>
    private static List<Part> OtrMicrowave(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var under = Math.Min(0.012, h * 0.03);
        var (zIn, zOut) = (hd - 0.055, hd - 0.03);
        foreach (var sx in new[] { -1, 1 })
        {
            var (fx0, fx1) = sx < 0 ? (-w * 0.44, -w * 0.06) : (w * 0.06, w * 0.44);
            r.Box(fx0, fx1, Math.Min(0.002, under * 0.2), under, -hd + d * 0.3, hd - d * 0.2, "body")
                .Along(Face.Front, Steps(fx0, fx1, 8), faint: true);
            r.Cyl(sx * w * 0.47, 0, Math.Min(0.02, w * 0.025), 0, under, "body", 12, PartFlags.Detail);
        }
        r.Box(-hw, hw, under, h, -hd, zIn, "body")
            .Panel(Face.Top, Math.Min(0.02, w * 0.03), faint: true)
            .Along(Face.Left, [-hd + d * 0.1], faint: true)
            .Along(Face.Right, [-hd + d * 0.1], faint: true);

        // The vent strip along the top of the face.
        var yv = h - h * 0.14;
        r.Box(-hw, hw, yv, h, zIn, zOut, "body");
        Slots(r, -hw + w * 0.04, hw - w * 0.04, yv + (h - yv) * 0.3, h - (h - yv) * 0.3, 0.04);

        // The door and its window, its handle, then the keypad panel.
        var xd = -hw + w * 0.74;
        var (y0, y1) = (under + Gap, yv - Gap);
        var dh = y1 - y0;
        r.Box(-hw + Gap, xd - Gap, y0, y1, zIn, zOut, "body")
            .Rect(Face.Front, -hw + w * 0.06, xd - w * 0.1, y0 + dh * 0.14, y1 - dh * 0.14)
            .Rect(Face.Front, -hw + w * 0.06 + dh * 0.03, xd - w * 0.1 - dh * 0.03, y0 + dh * 0.17, y1 - dh * 0.17, faint: true);
        Pull(r, xd - w * 0.055, (y0 + y1) / 2, zOut, 1, dh * 0.7, true, "body");
        r.Box(xd + Gap, hw - Gap, y0, y1, zIn, zOut, "body")
            .Rect(Face.Front, xd + w * 0.03, hw - w * 0.03, y1 - dh * 0.2, y1 - dh * 0.07)
            .Rect(Face.Front, xd + w * 0.03, hw - w * 0.03, y0 + dh * 0.06, y0 + dh * 0.16);
        var (kx0, kx1) = (xd + w * 0.06, hw - w * 0.06);
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 3; col++)
            {
                r.Dot(r.On(Face.Front, kx0 + (kx1 - kx0) * col / 2, y1 - dh * (0.3 + row * 0.11)));
            }
        }
        return r;
    }

    /// <summary>
    /// A front-loading washer or dryer: feet, the cabinet with a kick seam round it and a service hatch, a lid, a
    /// control panel with a programme dial in its ring of marks, a display and four buttons, and a porthole door drawn
    /// on its bezel, with hinges and a handle. The washer has a detergent drawer and hose ports at the back; the dryer a
    /// lint-filter slot in the lid, a label plate and an exhaust duct at the back.
    /// </summary>
    private static List<Part> FrontLoader(double w, double d, double h, bool washer)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var (feet, kick, top, panel) = (h * 0.02, h * 0.12, h * 0.02, h * 0.15);
        var zb = hd - d * 0.07;
        var zp = zb + d * 0.015;
        var zd = hd - d * 0.03;
        Feet(r, w, feet, -hd + d * 0.05, zb - d * 0.05, "body");

        // The cabinet: kick seam, back-panel seams, the service hatch with its latch, and the ports at the back.
        r.Box(-hw, hw, feet, h - top, -hd, zb, "body")
            .Belt(kick, faint: true)
            .Along(Face.Left, [-hd + d * 0.05], faint: true)
            .Along(Face.Right, [-hd + d * 0.05], faint: true)
            .Rect(Face.Front, hw - w * 0.24, hw - w * 0.06, feet + (kick - feet) * 0.2, kick - (kick - feet) * 0.2)
            .Dot(r.On(Face.Front, hw - w * 0.15, (feet + kick) / 2));
        if (washer)
        {
            r.Circle(Face.Back, -w * 0.32, h * 0.88, w * 0.02, 12)
                .Circle(Face.Back, -w * 0.22, h * 0.88, w * 0.02, 12)
                .Circle(Face.Back, w * 0.3, h * 0.2, w * 0.03, 12);
        }
        else
        {
            r.Circle(Face.Back, 0, h * 0.16, w * 0.075, 24)
                .Circle(Face.Back, 0, h * 0.16, w * 0.06, 24, faint: true);
        }

        // The lid, with its screws at the back (and the dryer's lint slot at the front).
        r.Box(-hw, hw, h - top, h, -hd, zp, "body")
            .Panel(Face.Top, w * 0.04, faint: true)
            .Dot(r.On(Face.Top, -hw + w * 0.06, -hd + d * 0.04))
            .Dot(r.On(Face.Top, hw - w * 0.06, -hd + d * 0.04));
        if (!washer)
        {
            r.Rect(Face.Top, -w * 0.2, w * 0.2, zp - d * 0.12, zp - d * 0.07);
        }

        // The control panel: the dial's ring of programme marks, a display and four buttons.
        var (p0, p1) = (h - top - panel, h - top - Gap);
        var (cx, cy) = (-w * 0.04, (p0 + p1) / 2);
        var kr = panel * 0.24;
        r.Box(-hw + Gap, hw - Gap, p0, p1, zb, zp, "body")
            .Rect(Face.Front, w * 0.1, w * 0.3, p0 + panel * 0.35, p1 - panel * 0.3)
            .Rect(Face.Front, w * 0.1 + panel * 0.04, w * 0.3 - panel * 0.04, p0 + panel * 0.39, p1 - panel * 0.34, faint: true);
        for (var k = 0; k < 10; k++)
        {
            var a = Math.PI * 1.25 - k * Math.PI * 1.5 / 9;
            r.Dot(r.On(Face.Front, cx + Math.Cos(a) * panel * 0.4, cy + Math.Sin(a) * panel * 0.4));
        }
        if (!washer)
        {
            // The label plate: its three rule lines run side to side inside it.
            var (lx0, lx1) = (-hw + w * 0.06, -hw + w * 0.3);
            r.Rect(Face.Front, lx0, lx1, p0 + panel * 0.25, p1 - panel * 0.25);
            foreach (var f in new[] { 0.4, 0.5, 0.6 })
            {
                r.Line(r.On(Face.Front, lx0, p0 + panel * f), r.On(Face.Front, lx1, p0 + panel * f), faint: true);
            }
        }
        r.Box(cx - kr, cx + kr, cy - kr, cy + kr, zp, zp + d * 0.03, "metal")
            .Circle(Face.Front, cx, cy, kr * 0.9, 16)
            .Circle(Face.Front, cx, cy, kr * 0.55, 16, faint: true)
            .Line(r.On(Face.Front, cx, cy + kr * 0.55), r.On(Face.Front, cx, cy + kr * 0.9));
        for (var i = 0; i < 4; i++)
        {
            var (bx, by) = (w * (0.36 + i % 2 * 0.07), cy + (i < 2 ? 1 : -1) * panel * 0.15);
            r.Detail(bx - panel * 0.06, bx + panel * 0.06, by - panel * 0.05, by + panel * 0.05, zp, zp + 0.003, "body");
        }
        if (washer)
        {
            var (dx0, dx1) = (-hw + w * 0.04, -hw + w * 0.32);
            r.Box(dx0, dx1, p0 + panel * 0.15, p1 - panel * 0.15, zp, zp + d * 0.01, "body")
                .Rect(Face.Front, dx0 + w * 0.06, dx1 - w * 0.06, p1 - panel * 0.38, p1 - panel * 0.26);
        }

        // The door: its bezel, the porthole rim, the glass's edge and the inner drum ring; hinges left, handle right.
        var (a0, a1) = (kick + h * 0.03, p0 - h * 0.03);
        var ds = Math.Min(w * 0.78, a1 - a0);
        var dc = (a0 + a1) / 2;
        r.Box(-ds / 2, ds / 2, dc - ds / 2, dc + ds / 2, zb, zd, "metal")
            .Circle(Face.Front, 0, dc, ds * 0.46, 32)
            .Circle(Face.Front, 0, dc, ds * 0.37, 32)
            .Circle(Face.Front, 0, dc, ds * 0.3, 32, faint: true);
        foreach (var f in new[] { -0.3, 0.3 })
        {
            r.Detail(-ds / 2 - w * 0.03, -ds / 2, dc + ds * f - ds * 0.06, dc + ds * f + ds * 0.06, zb, zb + (zd - zb) * 0.6, "metal");
        }
        r.Box(ds / 2 - w * 0.05, ds / 2 - w * 0.012, dc - ds * 0.12, dc + ds * 0.12, zd, hd, "metal");
        return r;
    }

    private static List<Part> Bathtub(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var rim = Math.Min(0.07, d * 0.1);
        var end = Math.Min(0.1, w * 0.07);
        var floor = Math.Min(0.12, h * 0.22);
        const double apron = 0.03;
        var zf = hd - apron;

        // Plinth, the front panel, the basin floor and its walls with rolled rims.
        r.Box(-hw + 0.02, hw - 0.02, 0, floor * 0.5, -hd, zf - 0.03, "body");
        r.Box(-hw, hw, 0, h - 0.02, zf, hd, "body").Panel(Face.Front, 0.05);
        r.Box(-hw, hw, floor * 0.5, floor, -hd, zf, "body");
        r.Cyl(-hw + end + 0.12, 0, 0.035, floor, floor + 0.004, "metal", 12, PartFlags.Detail).TopRing(0.55).TopCenter();
        r.Box(-hw, hw, floor, h, -hd, -hd + rim, "body").Across(Face.Top, [-hd + rim / 2], faint: true);
        r.Box(-hw, hw, floor, h - 0.02, zf - rim, zf, "body");
        r.Box(-hw, hw, h - 0.02, h, zf - rim, hd, "body").Across(Face.Top, [zf - rim / 2], faint: true);
        r.Box(-hw, -hw + end, floor, h, -hd + rim, zf - rim, "body").Along(Face.Top, [-hw + end / 2], faint: true);
        r.Detail(-hw + end, -hw + end + 0.006, h - 0.17, h - 0.11, -0.03, 0.03, "metal");
        r.Rect(Face.Right, -0.02, 0.02, h - 0.16, h - 0.12).Dot(r.On(Face.Right, 0, h - 0.14));
        r.Box(hw - end, hw, floor, h, -hd + rim, zf - rim, "body").Along(Face.Top, [hw - end / 2], faint: true);

        // A deck mixer on the tap end: two handles either side of the spout.
        Tap(r, -hw + end / 2, 0, h, 0.2, 0.17, true, "metal");
        foreach (var z in new[] { -0.07, 0.07 })
        {
            r.Cyl(-hw + end / 2, z, 0.018, h, h + 0.05, "metal", 8).TopRing(0.5, faint: true).TopCenter();
        }
        return r;
    }

    private static List<Part> Vanity(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        const double top = 0.03;
        var y0 = Math.Min(0.22, h * 0.26);
        // A wall-hung carcass with a drawer over its doors, a stone top, a vessel basin and its tap.
        Carcass(r, -hw, hw, y0, h - top, -hd, hd - 0.02, "cabinets");
        Bays(r, -hw, hw, y0, h - top, hd - 0.02, hd, "cabinets", "metal", w > 0.7 ? "Q" : "K");
        r.Box(-hw, hw, h - top, h, -hd, hd, "counter").Belt(h - 0.012, faint: true);
        var (rx, rz) = (Math.Min(0.22, w * 0.3), Math.Min(0.17, d * 0.34));
        r.Oval(0, 0.02, rx, rz, h, h + 0.12, "basin", 20).Ring(h + 0.02, faint: true).TopRing(0.86).TopCenter();
        Tap(r, 0, -hd + 0.06, h, 0.26, 0.15, false, "metal");
        return r;
    }

    private static List<Part> Wc(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var tank = Math.Min(0.17, d * 0.25);
        var br = Math.Min(hw, 0.19);
        var rz = Math.Min(br * 1.15, d * 0.3);
        var bz = hd - rz - 0.005;
        var pw = Math.Min(0.11, hw * 0.6);
        var (bowl0, bowl1) = (h * 0.35, h * 0.5);

        // Pedestal with its bolt caps, the bowl, seat and lid on two hinges.
        r.Box(-pw, pw, 0, bowl0, -hd + tank, bz, "body").Belt(0.012, faint: true);
        foreach (var s in new[] { -1, 1 })
        {
            r.Cyl(s * (pw + 0.016), bz - 0.06, 0.014, 0, 0.024, "body", 10, PartFlags.Detail).TopCenter();
        }
        r.Box(-br * 0.68, br * 0.68, bowl0, bowl1, -hd + tank, bz, "body");
        r.Oval(0, bz, br, rz, bowl0, bowl1, "body", 20).Ring(bowl0 + 0.03, faint: true);
        r.Oval(0, bz, br, rz, bowl1, bowl1 + 0.018, "body", 20);
        r.Oval(0, bz + 0.004, br - 0.006, rz - 0.006, bowl1 + 0.018, bowl1 + 0.03, "body", 20).TopRing(0.88, faint: true);
        foreach (var s in new[] { -1, 1 })
        {
            r.Detail(s * 0.06 - 0.015, s * 0.06 + 0.015, bowl1, bowl1 + 0.035, -hd + tank, -hd + tank + 0.03, "metal");
        }

        // Cistern, its lid, and a dual-flush plate on its face.
        r.Box(-hw, hw, h * 0.45, h - 0.025, -hd, -hd + tank, "body");
        r.Box(-hw, hw, h - 0.025, h, -hd, -hd + tank, "body").Belt(h - 0.012, faint: true);
        r.Box(-0.08, 0.08, h - 0.17, h - 0.07, -hd + tank, -hd + tank + 0.008, "metal")
            .Panel(Face.Front, 0.008)
            .Along(Face.Front, [0]);
        return r;
    }

    private static List<Part> Shower(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        const double tray = 0.05, f = 0.02;
        var post = w * 0.1;

        // Tray with its falls, a slotted drain.
        r.Box(-hw, hw, 0, tray, -hd, hd, "tray").Panel(Face.Top, 0.03, faint: true);
        r.Detail(-0.06, 0.06, tray, tray + 0.003, -0.06, 0.06, "metal");
        r.Along(Face.Top, Steps(-0.06, 0.06, 6));

        // A fixed glass screen in a frame: wall channel, floor seal, top rail, post, and a stabiliser bar.
        r.Box(-hw, -hw + f, tray, h - 0.03, hd - f, hd, "metal").Dot(r.On(Face.Front, -hw + f / 2, h * 0.2)).Dot(r.On(Face.Front, -hw + f / 2, h * 0.54)).Dot(r.On(Face.Front, -hw + f / 2, h - 0.2));
        r.Box(-hw + f, post - f, tray, tray + 0.012, hd - 0.016, hd, "metal");
        r.Box(-hw + f, post - f, tray + 0.012, h - 0.03, hd - 0.012, hd - 0.004, "glass");
        r.Box(post - f, post, tray, h - 0.03, hd - f, hd, "metal");
        r.Box(-hw, post, h - 0.03, h, hd - f, hd, "metal").Across(Face.Front, [h - 0.015], faint: true);
        r.Box(post - 0.015, post - 0.005, h - 0.025, h - 0.015, -hd + 0.006, hd - f, "metal");
        r.Detail(post - 0.025, post + 0.005, h - 0.04, h, -hd, -hd + 0.006, "metal");

        // A riser rail with brackets and a slider, an overhead arm and head, the mixer plate and lever.
        var (rail0, rail1) = (h * 0.44, h - 0.25);
        r.Detail(-0.015, 0.015, rail0 - 0.02, rail0 + 0.02, -hd, -hd + 0.05, "metal");
        r.Detail(-0.015, 0.015, rail1 - 0.02, rail1 + 0.02, -hd, -hd + 0.05, "metal");
        r.Cyl(0, -hd + 0.05, 0.012, rail0, rail1, "metal", 8);
        r.Cyl(0, -hd + 0.05, 0.02, h * 0.6, h * 0.6 + 0.05, "metal", 10, PartFlags.Detail).Ring(h * 0.6 + 0.025);
        r.Box(-0.01, 0.01, h - 0.08, h - 0.06, -hd, -hd + 0.3, "metal");
        r.Cyl(0, -hd + 0.3, 0.1, h - 0.11, h - 0.08, "metal", 16).Ring(h - 0.095, faint: true).TopRing(0.3, faint: true).TopCenter();
        var valve = h * 0.53;
        r.Box(-0.08, 0.08, valve - 0.08, valve + 0.08, -hd, -hd + 0.01, "metal").Panel(Face.Front, 0.012, faint: true).Dot(r.On(Face.Front, 0, valve));
        r.Detail(-0.008, 0.008, valve - 0.006, valve + 0.006, -hd + 0.01, -hd + 0.1, "metal");
        return r;
    }

    // ── Décor ───────────────────────────────────────────────────────────────

    private static List<Part> Rug(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var b = Math.Min(0.08, Math.Min(w, d) * 0.06);
        // Two border lines, the field, a lozenge, and fringe running from each end into the border.
        r.Box(-hw, hw, 0, h, -hd, hd, "fabric")
            .Panel(Face.Top, b)
            .Panel(Face.Top, b * 1.5)
            .Panel(Face.Top, b * 3, faint: true);
        var (mx, mz) = (Math.Max(0, hw - b * 5), Math.Max(0, hd - b * 5));
        if (mx > 0 && mz > 0)
        {
            r.Line(new(-mx, h, 0), new(0, h, -mz), true).Line(new(0, h, -mz), new(mx, h, 0), true)
                .Line(new(mx, h, 0), new(0, h, mz), true).Line(new(0, h, mz), new(-mx, h, 0), true);
        }
        var tufts = Math.Max(4, (int)Math.Round(d / 0.05));
        foreach (var z in Steps(-hd + b, hd - b, tufts))
        {
            r.Line(new(-hw, h, z), new(-hw + b, h, z), true).Line(new(hw - b, h, z), new(hw, h, z), true);
        }
        return r;
    }

    private static List<Part> Plant(double w, double d, double h)
    {
        var r = new Rig();
        var rad = Math.Min(w, d) / 2;
        var pot = Math.Min(0.4, h * 0.28);
        // A ribbed planter on a foot ring, its rolled rim, soil with pebbles, a trunk with leaf scars.
        r.Cyl(0, 0, rad * 0.5, 0, 0.02, "pot", 14).Ring(0.01, faint: true);
        r.Cyl(0, 0, rad * 0.62, 0.02, pot - 0.03, "pot", 14).Ring(pot * 0.3, faint: true).Ring(pot * 0.7, faint: true).Knurl(2, faint: true);
        r.Cyl(0, 0, rad * 0.66, pot - 0.03, pot, "pot", 14).Ring(pot - 0.015).TopRing(0.86);
        r.Cyl(0, 0, rad * 0.57, pot, pot + 0.004, "wood", 14, PartFlags.Detail).TopDots(7, 0.6).TopDots(5, 0.3);
        var trunk = h * 0.9;
        r.Cyl(0, 0, 0.015, pot, trunk, "wood", 6).Ring(pot + (trunk - pot) * 0.4, faint: true).Ring(pot + (trunk - pot) * 0.65, faint: true);

        // Fiddle leaves spiralling up the trunk: each a blade with its midrib and veins.
        var leaves = 14;
        for (var i = 0; i < leaves; i++)
        {
            var a = i * 2.39996;
            var y = pot + 0.12 + (h - pot - 0.14) * (0.15 + 0.85 * i / (leaves - 1.0));
            var len = Math.Min(rad - 0.02, 0.16 + 0.1 * Textures.Hash(i, 4)) - 0.02;
            var wid = len * 0.55;
            r.Arm(Math.Cos(a) * 0.02, Math.Sin(a) * 0.02, a, len, wid, Math.Min(y, h - 0.01), Math.Min(y, h - 0.01) + 0.008, "foliage");
            var (u0, u1, v0, v1) = r.Extent(Face.Top);
            var vc = (v0 + v1) / 2;
            r.Line(r.On(Face.Top, u0, vc), r.On(Face.Top, u1, vc));
            foreach (var t in new[] { 0.3, 0.6 })
            {
                var u = u0 + (u1 - u0) * t;
                r.Line(r.On(Face.Top, u, vc), r.On(Face.Top, u + (u1 - u0) * 0.15, v1), true)
                    .Line(r.On(Face.Top, u, vc), r.On(Face.Top, u + (u1 - u0) * 0.15, v0), true);
            }
        }
        return r;
    }

    private static List<Part> Screen(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        // Layers back to front, in proportion to the depth: wall plate, bracket arms, the body, the front.
        var (plate, arms, body) = (-hd + d * 0.16, -hd + d * 0.28, hd - d * 0.24);
        r.Detail(-0.15, 0.15, h * 0.3, h * 0.7, -hd, plate, "screen");
        foreach (var x in new[] { -0.1, 0.1 })
        {
            r.Detail(x - 0.012, x + 0.012, h * 0.26, h * 0.74, plate, arms, "screen");
        }
        // The body's back carries the VESA bolts, a port panel and two rows of vent slots.
        r.Box(-hw + 0.02, hw - 0.02, 0.02, h - 0.02, arms, body, "screen")
            .Corners(Face.Back, Math.Min(0.1, Math.Min(w, h) * 0.2))
            .Rect(Face.Back, hw - 0.24, hw - 0.06, 0.08, 0.16);
        foreach (var x in Steps(-hw + 0.06, hw - 0.3, 6))
        {
            r.Rect(Face.Back, x - 0.035, x + 0.035, h - 0.12, h - 0.1)
                .Rect(Face.Back, x - 0.035, x + 0.035, 0.05, 0.065);
        }
        // The front: bezel, logo and standby LED.
        r.Box(-hw, hw, 0, h, body, hd, "screen")
            .Panel(Face.Front, Math.Min(0.012, Math.Min(w, h) * 0.05))
            .Dot(r.On(Face.Front, 0, 0.006))
            .Dot(r.On(Face.Front, hw - 0.04, 0.006));
        return r;
    }

    /// <summary>A frame of four butt-jointed rails with a stepped bead along each, pinned at the corners,
    /// on a backing board with a hanging cleat and the framer's label.</summary>
    private static void Frame(Rig r, double w, double d, double h, double fw, string slot, double caps = 0)
    {
        var (hw, hd0) = (w / 2, d / 2);
        var hd = hd0 - caps;
        var (lw, ly) = (Math.Min(0.08, hw * 0.4), h * 0.2);
        r.Box(-hw, hw, 0, h, -hd0, hd - 0.016, slot)
            .Rect(Face.Back, -lw, lw, ly, ly + lw * 0.9);
        foreach (var k in new[] { 0.25, 0.45, 0.65 })
        {
            // Rules that stand for the label's printed lines.
            r.Line(r.On(Face.Back, -lw * 0.8, ly + lw * 0.9 * k), r.On(Face.Back, lw * (k < 0.5 ? 0.8 : 0.3), ly + lw * 0.9 * k), true);
        }
        r.Detail(-0.06, 0.06, h * 0.75, h * 0.75 + 0.012, -hd0, -hd0 + 0.004, slot);
        r.Box(-hw, hw, h - fw, h, hd - 0.016, hd, slot).Across(Face.Front, [h - fw / 3, h - fw * 2 / 3]).Dot(r.On(Face.Front, -hw + fw / 2, h - fw / 6)).Dot(r.On(Face.Front, hw - fw / 2, h - fw / 6));
        r.Box(-hw, hw, 0, fw, hd - 0.016, hd, slot).Across(Face.Front, [fw / 3, fw * 2 / 3]).Dot(r.On(Face.Front, -hw + fw / 2, fw / 6)).Dot(r.On(Face.Front, hw - fw / 2, fw / 6));
        r.Box(-hw, -hw + fw, fw, h - fw, hd - 0.016, hd, slot).Along(Face.Front, [-hw + fw / 3, -hw + fw * 2 / 3]);
        r.Box(hw - fw, hw, fw, h - fw, hd - 0.016, hd, slot).Along(Face.Front, [hw - fw / 3, hw - fw * 2 / 3]);
    }

    private static List<Part> WallArt(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var fw = Math.Min(0.03, Math.Min(w, h) * 0.06);
        var mount = Math.Min(0.07, Math.Min(w, h) * 0.12);
        Frame(r, w, d, h, fw, "frame");
        // The mount and the print in its window, recessed behind the rails.
        r.Box(-hw + fw, hw - fw, fw, h - fw, hd - 0.016, hd - 0.01, "mount")
            .Panel(Face.Front, mount)
            .Panel(Face.Front, mount + 0.004, faint: true);
        // Pencilled under the window: the edition on the left, the signature on the right.
        var cy = fw + mount * 0.5;
        r.Line(r.On(Face.Front, -hw + fw + mount, cy), r.On(Face.Front, -hw + fw + mount + Math.Min(0.05, w * 0.06), cy), true)
            .Line(r.On(Face.Front, hw - fw - mount - Math.Min(0.09, w * 0.1), cy), r.On(Face.Front, hw - fw - mount, cy), true);
        r.Box(-hw + fw + mount + 0.004, hw - fw - mount - 0.004, fw + mount + 0.004, h - fw - mount - 0.004, hd - 0.01, hd - 0.009, "art");
        foreach (var (sx, sy) in new[] { (-1, 0.0), (1, 0.0), (-1, 1.0), (1, 1.0) })
        {
            r.Detail(sx * (hw - 0.06) - 0.01, sx * (hw - 0.06) + 0.01, sy == 0 ? 0.04 : h - 0.06, sy == 0 ? 0.06 : h - 0.04, -hd, -hd + 0.003, "frame");
        }
        return r;
    }

    private static List<Part> Mirror(double w, double d, double h)
    {
        var r = new Rig();
        var (hw, hd) = (w / 2, d / 2);
        var fw = Math.Min(0.03, Math.Min(w, h) * 0.06);
        const double caps = 0.003;
        Frame(r, w, d, h, fw, "frame", caps);
        // Cast corner caps over the rail joints, each fixed with a pin.
        foreach (var (sx, sy) in Corners4)
        {
            var (cx, cy) = (sx * (hw - fw / 2), sy < 0 ? fw / 2 : h - fw / 2);
            r.Detail(cx - fw * 0.6, cx + fw * 0.6, cy - fw * 0.6, cy + fw * 0.6, hd - caps, hd, "frame").Dot(r.On(Face.Front, cx, cy));
        }
        // Bevelled glass held by four rosette screws.
        r.Box(-hw + fw, hw - fw, fw, h - fw, hd - 0.016, hd - 0.004, "mirror")
            .Panel(Face.Front, Math.Min(0.025, Math.Min(w, h) * 0.05), faint: true)
            .Corners(Face.Front, Math.Min(0.05, Math.Min(w, h) * 0.1));
        foreach (var (sx, sy) in new[] { (-1, 0.0), (1, 0.0) })
        {
            r.Detail(sx * (hw - 0.06) - 0.01, sx * (hw - 0.06) + 0.01, 0.04, 0.06, -hd, -hd + 0.003, "frame");
        }
        return r;
    }

    private static List<Part> Vase(double w, double d, double h)
    {
        var r = new Rig();
        var rad = Math.Min(w, d) / 2;
        // A thrown profile in stacked rounds: foot, belly, shoulder, neck and lip, with glaze bands.
        r.Cyl(0, 0, rad * 0.6, 0, h * 0.04, "body", 16).Ring(h * 0.02, faint: true);
        r.Cyl(0, 0, rad * 0.84, h * 0.04, h * 0.3, "body", 16).Ring(h * 0.17, faint: true);
        r.Cyl(0, 0, rad * 0.92, h * 0.3, h * 0.52, "body", 16).Ring(h * 0.41);
        r.Cyl(0, 0, rad * 0.78, h * 0.52, h * 0.64, "body", 16).Knurl(2, faint: true);
        r.Cyl(0, 0, rad * 0.4, h * 0.64, h * 0.9, "body", 12).Ring(h * 0.77, faint: true);
        r.Cyl(0, 0, rad * 0.48, h * 0.9, h, "body", 12).Ring(h * 0.95, faint: true).TopRing(0.7);
        return r;
    }

    /// <summary>Plain counter widths in centimetres, each a library piece <c>counter-{cm}</c>. Declared before <see cref="All"/>, which reads it.</summary>
    public static readonly IReadOnlyList<int> CounterPresets = [60, 90, 120, 180, 240];

    /// <summary>A plain counter: worktop and cabinets, no sink and no hob.</summary>
    public static bool IsPlainCounter(string catalogId) =>
        catalogId.StartsWith("counter-", StringComparison.Ordinal) && catalogId.Length > 8 && char.IsAsciiDigit(catalogId[8]);

    /// <summary>
    /// The piece this one is a variant of, which it is spaced and finished like: plain counters, the sink counter, the
    /// farmhouse sink and the dishwasher (under its stretch of worktop) are variants of the sink run, the cooktop and sink islands of the island,
    /// the corner units of the tall cabinets. Any other piece is its own.
    /// </summary>
    public static string BaseOf(string catalogId) =>
        IsPlainCounter(catalogId) || catalogId is "sink-counter" or "farmhouse-sink" or "dishwasher" ? "kitchen-run"
        : catalogId is "island-cooktop" or "island-sink" ? "island"
        : catalogId is "corner-oven-tower" or "corner-pantry" ? catalogId["corner-".Length..]
        : catalogId is "corner-pantry-arched" ? "pantry"
        : catalogId;

    /// <summary>A piece fitted against the walls of a kitchen: the base run and its variants, tall cabinets, the fridge and the range.</summary>
    public static bool IsFitted(string catalogId) => BaseOf(catalogId) is "kitchen-run" or "oven-tower" or "pantry" or "fridge" or "range";

    /// <summary>A piece that runs along the walls and turns a corner as one run: the fitted kitchen pieces and pantry shelving.</summary>
    public static bool RunsAlongWalls(string catalogId) => IsFitted(catalogId) || catalogId == "pantry-shelves";

    public static readonly IReadOnlyList<FurnitureDef> All =
    [
        new("sofa", "Sofa", "Seating", 2.2, 0.92, 0.82, true, Placement.Floor, 0, false, 0,
            [new("fabric", "Upholstery", "linen"), new("legs", "Legs", "walnut")],
            (w, d, h) => Sofa(w, d, h, w > 1.9 ? 3 : w > 1.2 ? 2 : 1)),
        new("armchair", "Lounge chair", "Seating", 0.86, 0.86, 0.78, false, Placement.Floor, 0, false, 0,
            [new("fabric", "Upholstery", "boucle"), new("legs", "Legs", "oak")],
            (w, d, h) => Sofa(w, d, h, 1)),
        new("dining-chair", "Dining chair", "Seating", 0.46, 0.52, 0.82, false, Placement.Floor, 0, false, 0,
            [new("frame", "Frame", "oak"), new("seat", "Seat", "wool-charcoal")],
            DiningChair),
        new("counter-stool", "Counter stool", "Seating", 0.42, 0.42, 0.86, false, Placement.Floor, 0, false, 0,
            [new("frame", "Frame", "black-metal"), new("seat", "Seat", "leather-cognac")],
            CounterStool),
        new("office-chair", "Task chair", "Seating", 0.62, 0.62, 0.98, false, Placement.Floor, 0, false, 0,
            [new("seat", "Upholstery", "wool-charcoal"), new("frame", "Frame", "black-metal")],
            TaskChair),
        new("banquette", "Banquette", "Seating", 1.5, 0.55, 0.9, true, Placement.Floor, 0, false, 0,
            [new("body", "Body", "sage-lacquer"), new("fabric", "Cushions", "wool-charcoal")],
            Banquette),
        new("pouf", "Pouf", "Seating", 0.55, 0.55, 0.42, false, Placement.Floor, 0, false, 0,
            [new("fabric", "Upholstery", "velvet-rust")],
            Pouf),

        new("coffee-table", "Coffee table", "Tables", 1.2, 0.62, 0.4, false, Placement.Floor, 0, true, 0,
            [new("top", "Top", "oak"), new("legs", "Legs", "oak")],
            (w, d, h) => Table(w, d, h, 0.045, 0.05, 0.05, boards: true, shelf: true)),
        new("side-table", "Side table", "Tables", 0.46, 0.46, 0.55, false, Placement.Floor, 0, true, 0,
            [new("top", "Top", "marble"), new("legs", "Base", "brass")],
            SideTable),
        new("dining-table", "Dining table", "Tables", 1.8, 0.9, 0.75, false, Placement.Floor, 0, true, 0,
            [new("top", "Top", "oak"), new("legs", "Legs", "oak")],
            (w, d, h) => Table(w, d, h, 0.04, 0.07, 0.08, boards: true)),
        new("desk", "Desk", "Tables", 1.4, 0.7, 0.75, true, Placement.Floor, 0, true, 0,
            [new("top", "Top", "oak"), new("legs", "Legs", "black-metal")],
            (w, d, h) =>
            {
                var p = Table(w, d, h, 0.03, 0.035, 0.03, boards: false, drawer: true);
                var r = new Rig();
                r.Cyl(w / 2 - 0.12, -d / 2 + 0.08, 0.03, h, h + 0.003, "legs", 12, PartFlags.Detail).TopRing(0.6);
                p.AddRange(r.Parts);
                return p;
            }),

        new("tv-console", "Media console", "Storage", 1.8, 0.42, 0.5, true, Placement.Floor, 0, true, 0,
            [new("body", "Body", "walnut"), new("legs", "Base", "black-metal")],
            (w, d, h) => Credenza(w, d, h, Math.Min(0.12, h * 0.24), "LDR", boards: true)),
        new("sideboard", "Sideboard", "Storage", 1.6, 0.45, 0.8, true, Placement.Floor, 0, true, 0,
            [new("body", "Body", "walnut"), new("legs", "Base", "black-metal")],
            (w, d, h) => Credenza(w, d, h, Math.Min(0.14, h * 0.18), w > 1.2 ? "LTTR" : "LT", boards: true)),
        new("bookcase", "Bookcase", "Storage", 1.0, 0.35, 2.0, true, Placement.Floor, 0, false, 0,
            [new("frame", "Frame", "oak"), new("books", "Books", "paper", false)],
            Bookcase),
        new("pantry-shelves", "Pantry shelves", "Storage", 1.2, 0.4, 2.3, true, Placement.Floor, 0, false, 0,
            [new("shelves", "Shelves", "oak"), new("canisters", "Jars", "ceramic-white"), new("tins", "Tins", "steel"),
             new("basket", "Baskets", "jute"), new("stock", "Boxes", "paper", false)],
            PantryShelves),
        new("wardrobe", "Wardrobe", "Storage", 1.2, 0.6, 2.2, true, Placement.Floor, 0, false, 0,
            [new("body", "Body", "white-lacquer"), new("legs", "Plinth", "black-ash")],
            Wardrobe),
        new("nightstand", "Nightstand", "Storage", 0.5, 0.4, 0.55, true, Placement.Floor, 0, true, 0,
            [new("body", "Body", "oak"), new("legs", "Legs", "black-metal")],
            (w, d, h) => Credenza(w, d, h, Math.Min(0.14, h * 0.25), "D", boards: false)),

        new("bed", "Bed", "Beds", 1.6, 2.1, 1.05, true, Placement.Floor, 0, false, 0,
            [new("frame", "Frame", "oak"), new("headboard", "Headboard", "linen"), new("bedding", "Bedding", "boucle")],
            Bed),

        new("floor-lamp", "Floor lamp", "Lighting", 0.42, 0.42, 1.62, false, Placement.Floor, 0, false, 1.0,
            [new("metal", "Stand", "brass"), new("shade", "Shade", "shade", false)],
            FloorLamp),
        new("table-lamp", "Table lamp", "Lighting", 0.3, 0.3, 0.5, false, Placement.Surface, 0, false, 0.55,
            [new("base", "Base", "ceramic-white"), new("shade", "Shade", "shade", false)],
            TableLamp),
        new("pendant", "Pendant globe", "Lighting", 0.36, 0.36, 0.55, false, Placement.Ceiling, 0, false, 0.9,
            [new("metal", "Cord & canopy", "brass")],
            Pendant),
        new("ceiling-light", "Ceiling light", "Lighting", 0.5, 0.5, 0.1, false, Placement.Ceiling, 0, false, 1.2,
            [new("body", "Body", "white-lacquer")],
            CeilingLight),

        new("kitchen-run", "Sink & stove", "Kitchen & bath", 2.4, 0.62, 0.92, true, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("metal", "Sink & tap", "steel")],
            KitchenRun),
        new("sink-counter", "Sink counter", "Kitchen & bath", 1.2, 0.62, 0.92, true, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("metal", "Sink & tap", "steel")],
            SinkCounter),
        new("farmhouse-sink", "Farmhouse sink", "Kitchen & bath", 0.9, 0.62, 0.92, true, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("bowl", "Sink", "ceramic-white"), new("metal", "Tap", "steel")],
            FarmhouseSink),
        .. CounterPresets.Select(cm => new FurnitureDef($"counter-{cm}", "Counter", "Kitchen & bath", cm / 100.0, 0.62, 0.92, true, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("metal", "Handles", "black-metal")],
            Counter)),
        new("wall-cabinets", "Wall cabinets", "Kitchen & bath", 2.4, 0.35, 0.72, true, Placement.Wall, 1.45, false, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("metal", "Handles", "black-metal")],
            WallCabinets),
        new("island", "Kitchen island", "Kitchen & bath", 1.8, 0.95, 0.92, false, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("metal", "Handles", "black-metal")],
            (w, d, h) => Island(w, d, h, cooktop: false)),
        new("island-cooktop", "Island with cooktop", "Kitchen & bath", 1.8, 0.95, 0.92, false, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("metal", "Hob & handles", "black-metal")],
            (w, d, h) => Island(w, d, h, cooktop: true)),
        new("island-sink", "Island with sink", "Kitchen & bath", 1.8, 0.95, 0.92, false, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("counter", "Worktop", "marble"), new("metal", "Sink & tap", "steel")],
            (w, d, h) => Island(w, d, h, cooktop: false, sink: true)),
        new("fridge", "Refrigerator", "Kitchen & bath", 0.75, 0.7, 1.85, true, Placement.Floor, 0, false, 0,
            [new("body", "Finish", "steel")],
            Fridge),
        new("oven-tower", "Oven tower", "Kitchen & bath", 0.76, 0.62, 2.13, true, Placement.Floor, 0, false, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("metal", "Ovens & handles", "steel")],
            OvenTower),
        new("pantry", "Pantry", "Kitchen & bath", 0.6, 0.62, 2.13, true, Placement.Floor, 0, false, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("metal", "Handles", "black-metal")],
            Pantry),
        new("corner-oven-tower", "Corner oven tower", "Kitchen & bath", 1.16, 1.16, 2.13, true, Placement.Floor, 0, false, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("metal", "Ovens & handles", "steel")],
            (w, d, h) => Corner(w, d, h, OvenTower)),
        new("corner-pantry", "Corner pantry", "Kitchen & bath", 1.16, 1.16, 2.13, true, Placement.Floor, 0, false, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("metal", "Handles", "black-metal")],
            (w, d, h) => Corner(w, d, h, Pantry)),
        new("corner-pantry-arched", "Corner pantry, arched", "Kitchen & bath", 1.16, 1.16, 2.13, true, Placement.Floor, 0, false, 0,
            [new("cabinets", "Cabinets", "sage-lacquer"), new("metal", "Handles", "black-metal")],
            (w, d, h) => Corner(w, d, h, ArchedPantry)),
        new("dishwasher", "Dishwasher", "Kitchen & bath", 0.6, 0.62, 0.92, true, Placement.Floor, 0, true, 0,
            [new("body", "Finish", "steel"), new("counter", "Worktop", "marble")],
            Dishwasher),
        new("range", "Range", "Kitchen & bath", 0.76, 0.66, 1.12, true, Placement.Floor, 0, false, 0,
            [new("body", "Finish", "steel"), new("grates", "Grates & knobs", "black-metal")],
            Range),
        new("range-hood", "Range hood", "Kitchen & bath", 0.76, 0.5, 0.84, true, Placement.Wall, 1.6, false, 0,
            [new("body", "Finish", "steel")],
            RangeHood),
        new("otr-microwave", "Over-range microwave", "Kitchen & bath", 0.76, 0.4, 0.42, true, Placement.Wall, 1.42, false, 0,
            [new("body", "Finish", "steel")],
            OtrMicrowave),
        new("washer", "Washer", "Kitchen & bath", 0.69, 0.78, 0.99, true, Placement.Floor, 0, false, 0,
            [new("body", "Cabinet", "enamel-white"), new("metal", "Door & dial", "chrome")],
            (w, d, h) => FrontLoader(w, d, h, washer: true)),
        new("dryer", "Dryer", "Kitchen & bath", 0.69, 0.78, 0.99, true, Placement.Floor, 0, false, 0,
            [new("body", "Cabinet", "enamel-white"), new("metal", "Door & dial", "chrome")],
            (w, d, h) => FrontLoader(w, d, h, washer: false)),
        new("bathtub", "Bathtub", "Kitchen & bath", 1.7, 0.75, 0.56, true, Placement.Floor, 0, false, 0,
            [new("body", "Tub", "ceramic-white"), new("metal", "Tap", "chrome")],
            Bathtub),
        new("vanity", "Vanity", "Kitchen & bath", 1.0, 0.5, 0.86, true, Placement.Floor, 0, true, 0,
            [new("cabinets", "Cabinet", "oak"), new("counter", "Top", "travertine"), new("basin", "Basin", "ceramic-white"), new("metal", "Tap", "chrome")],
            Vanity),
        new("wc", "WC", "Kitchen & bath", 0.38, 0.7, 0.8, true, Placement.Floor, 0, false, 0,
            [new("body", "Ceramic", "ceramic-white"), new("metal", "Flush plate", "chrome")],
            Wc),
        new("shower", "Shower", "Kitchen & bath", 0.9, 0.9, 2.05, true, Placement.Floor, 0, false, 0,
            [new("tray", "Tray", "ceramic-white"), new("metal", "Frame & head", "chrome"), new("glass", "Screen", "glass", false)],
            Shower),

        new("rug", "Rug", "Décor", 2.4, 1.7, 0.012, false, Placement.Floor, 0, false, 0,
            [new("fabric", "Weave", "rug-ivory")],
            Rug),
        new("plant", "Fiddle-leaf plant", "Décor", 0.55, 0.55, 1.45, false, Placement.Floor, 0, false, 0,
            [new("pot", "Planter", "ceramic-clay"), new("foliage", "Foliage", "foliage", false), new("wood", "Stem", "walnut", false)],
            Plant),
        new("tv", "Screen", "Décor", 1.4, 0.05, 0.82, true, Placement.Wall, 0.95, false, 0,
            [new("screen", "Screen", "screen", false)],
            Screen),
        new("wall-art", "Framed print", "Décor", 0.9, 0.04, 0.66, true, Placement.Wall, 1.25, false, 0,
            [new("frame", "Frame", "black-ash"), new("art", "Print", "art", false), new("mount", "Mount", "warm-white", false)],
            WallArt),
        new("mirror", "Mirror", "Décor", 0.62, 0.035, 1.6, true, Placement.Wall, 0.3, false, 0,
            [new("frame", "Frame", "brass"), new("mirror", "Glass", "mirror", false)],
            Mirror),
        new("vase", "Vase", "Décor", 0.2, 0.2, 0.36, false, Placement.Surface, 0, false, 0,
            [new("body", "Glaze", "ceramic-clay")],
            Vase),
    ];

    private static readonly Dictionary<string, FurnitureDef> ById = All.ToDictionary(f => f.Id);

    public static FurnitureDef? Find(string id) => ById.TryGetValue(id, out var f) ? f : null;

    public static FurnitureDef Get(string id) => ById[id];
}
