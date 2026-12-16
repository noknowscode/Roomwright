using Roomwright.Core.Geometry;
using Roomwright.Core.Model;

namespace Roomwright.Core.Plan;

/// <summary>
/// What a door draws on the plan and keeps clear on the floor, in plan coordinates.
/// <see cref="Leaves"/>: the leaves or panels in their open position, as quads.
/// <see cref="Lines"/>: thin strokes: swing arcs, a sliding track.
/// <see cref="Ghosts"/>: dashed outlines: a sliding panel's closed position.
/// <see cref="Clear"/>: convex zones the door needs free to open.
/// </summary>
public sealed record DoorPlan(IReadOnlyList<Vec2[]> Leaves, IReadOnlyList<Vec2[]> Lines, IReadOnlyList<Vec2[]> Ghosts, IReadOnlyList<Vec2[]> Clear)
{
    public static readonly DoorPlan Empty = new([], [], [], []);
}

/// <summary>
/// One place for a door's geometry, read by the plan, the 3D overlay and leaves, Study and test fits.
/// Along-wall positions are metres from the wall's start; across is along the wall's normal from its centre line.
/// </summary>
public static class DoorGeometry
{
    /// <summary>The frame each jamb takes from the opening: a leaf hangs this far in from the wall cut.</summary>
    public const double Jamb = 0.04;

    /// <summary>A leaf's thickness in plan.</summary>
    public const double LeafThickness = 0.04;

    /// <summary>A sliding panel overlaps the opening this much each side, and stands this far off the wall face.</summary>
    public const double SlideOverlap = 0.05;
    public const double SlideStandoff = 0.03;
    public const double SlideThickness = 0.035;

    /// <summary>Bifold panels are drawn folded to this angle from the closed plane, in plan and in 3D.</summary>
    public const double FoldDegrees = 60;
    public const double FoldThickness = 0.025;

    /// <summary>The clear width between the jambs.</summary>
    public static double ClearWidth(Opening o) => Math.Max(0.1, o.Width - 2 * Jamb);

    /// <summary>Bifold panels: one pair up to a metre clear, else a pair folding to each jamb.</summary>
    public static int FoldPanels(Opening o) => ClearWidth(o) <= 1.0 ? 2 : 4;

    /// <summary>Whether the hinge/park toggle changes anything for this door.</summary>
    public static bool HasHand(Opening o) => o.DoorType switch
    {
        DoorType.French => false,
        DoorType.Bifold => FoldPanels(o) == 2,
        _ => true,
    };

    /// <summary>The span a sliding panel covers when open: past the near jamb, or the far one with <see cref="Opening.HingeAtEnd"/>.</summary>
    public static (double From, double To) ParkRange(Opening o)
    {
        var s0 = o.Offset - o.Width / 2;
        var s1 = o.Offset + o.Width / 2;
        var panel = o.Width + 2 * SlideOverlap;
        return o.HingeAtEnd ? (s1, s1 + panel) : (s0 - panel, s0);
    }

    public static DoorPlan Of(Wall w, Opening o)
    {
        if (o.Kind != OpeningKind.Door)
        {
            return DoorPlan.Empty;
        }
        var d = w.Direction;
        var n = w.Normal;
        var half = w.Thickness / 2;
        var side = o.SwingToNormalSide ? 1 : -1;
        var s0 = o.Offset - o.Width / 2;
        var s1 = o.Offset + o.Width / 2;
        Vec2 At(double along, double across) => w.A + d * along + n * across;

        var leaves = new List<Vec2[]>();
        var lines = new List<Vec2[]>();
        var ghosts = new List<Vec2[]>();
        var clear = new List<Vec2[]>();

        switch (o.DoorType)
        {
            case DoorType.French:
            {
                var leaf = ClearWidth(o) / 2;
                Swing(s0 + Jamb, 1, leaf);
                Swing(s1 - Jamb, -1, leaf);
                break;
            }
            case DoorType.Sliding:
            {
                var (p0, p1) = ParkRange(o);
                var c0 = s0 - SlideOverlap;
                var c1 = s1 + SlideOverlap;
                var a0 = side * (half + SlideStandoff);
                var a1 = side * (half + SlideStandoff + SlideThickness);
                leaves.Add([At(p0, a0), At(p1, a0), At(p1, a1), At(p0, a1)]);
                ghosts.Add([At(c0, a0), At(c1, a0), At(c1, a1), At(c0, a1)]);
                var t0 = Math.Min(p0, c0);
                var t1 = Math.Max(p1, c1);
                lines.Add([At(t0, (a0 + a1) / 2), At(t1, (a0 + a1) / 2)]);
                // The panel's lane along the face: nothing may stand against the wall where it runs.
                clear.Add([At(t0, side * (half + 0.005)), At(t1, side * (half + 0.005)), At(t1, side * (half + 0.1)), At(t0, side * (half + 0.1))]);
                break;
            }
            case DoorType.Bifold:
            {
                var panels = FoldPanels(o);
                var p = ClearWidth(o) / panels;
                var plane = side * Math.Max(0, half - 0.03);
                var theta = FoldDegrees * Math.PI / 180;
                if (panels == 2)
                {
                    Fold(o.HingeAtEnd ? s1 - Jamb : s0 + Jamb, o.HingeAtEnd ? -1 : 1);
                }
                else
                {
                    Fold(s0 + Jamb, 1);
                    Fold(s1 - Jamb, -1);
                }
                clear.Add([At(s0 + Jamb, side * half), At(s1 - Jamb, side * half), At(s1 - Jamb, plane + side * p), At(s0 + Jamb, plane + side * p)]);

                void Fold(double jamb, int into)
                {
                    var h = At(jamb, plane);
                    var k = h + (d * (into * Math.Cos(theta)) + n * (side * Math.Sin(theta))) * p;
                    var e = h + d * (into * 2 * p * Math.Cos(theta));
                    leaves.Add(Panel(h, k));
                    leaves.Add(Panel(k, e));
                }
                break;
            }
            default:
            {
                var hingeAtEnd = o.HingeAtEnd;
                Swing(hingeAtEnd ? s1 - Jamb : s0 + Jamb, hingeAtEnd ? -1 : 1, ClearWidth(o));
                break;
            }
        }
        return new DoorPlan(leaves, lines, ghosts, clear);

        // A hinged leaf open at 90°: its quad, the arc its free edge sweeps, and the quarter disc it needs clear.
        void Swing(double hingeAlong, int closes, double leaf)
        {
            var hinge = At(hingeAlong, side * half);
            var open = n * side;
            var shut = d * closes;
            var end = hinge + open * leaf;
            leaves.Add([hinge, end, end + shut * LeafThickness, hinge + shut * LeafThickness]);
            var arc = new Vec2[25];
            for (var k = 0; k <= 24; k++)
            {
                var a = Math.PI / 2 * k / 24;
                arc[k] = hinge + (open * Math.Cos(a) + shut * Math.Sin(a)) * leaf;
            }
            lines.Add(arc);
            var disc = new List<Vec2> { hinge };
            for (var k = 0; k <= 8; k++)
            {
                var a = Math.PI / 2 * k / 8;
                disc.Add(hinge + (shut * Math.Cos(a) + open * Math.Sin(a)) * leaf);
            }
            clear.Add(disc.ToArray());
        }

        static Vec2[] Panel(Vec2 a, Vec2 b)
        {
            var across = (b - a).Normalized().Perp() * (FoldThickness / 2);
            return [a - across, b - across, b + across, a + across];
        }
    }
}
