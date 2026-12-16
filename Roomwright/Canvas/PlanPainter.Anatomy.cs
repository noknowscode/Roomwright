using System.Runtime.CompilerServices;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>
/// The plan in the anatomy look, matching the 3D view: furniture parts top-down in paper with graphite ink,
/// lower parts in lighter ink, the seams that lie on each top, floor seams from the material's own pattern,
/// and the joinery of stairs, columns, windows and doors at the scale a drawing set shows it.
/// </summary>
public sealed partial class PlanPainter
{
    /// <summary>Floor seams per room shape (rebuilt with the plan) and floor material.</summary>
    private readonly ConditionalWeakTable<RoomShape, StrongBox<(string Material, List<(Vec2 A, Vec2 B, bool Strong)> Lines)>> _seams = new();

    /// <summary>Marks fade out between 40 and 20 pixels per metre, as in the 3D view.</summary>
    private static double MarkFade(PlanCamera cam) => SmoothStep(20, 40, cam.Scale);

    private static double SmoothStep(double e0, double e1, double x)
    {
        var u = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return u * u * (3 - 2 * u);
    }

    /// <summary>Graphite: the theme's ink, a touch softer on the dark ground.</summary>
    private static SKColor Graphite(CanvasTheme t) => t.IsDark ? CanvasTheme.Mix(t.OnSurface, t.Background, 0.1) : t.OnSurface;

    /// <summary>The paper of a top seen from above, as the 3D view's top tone.</summary>
    private static SKColor TopPaper(CanvasTheme t) =>
        t.IsDark ? CanvasTheme.Mix(t.Background, SKColors.White, 0.09) : CanvasTheme.Mix(t.Background, SKColors.White, 0.6);

    // ── Floors ─────────────────────────────────────────────────────────────

    private void DrawFloorSeams(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t)
    {
        var fade = MarkFade(cam);
        if (fade <= 0)
        {
            return;
        }
        var ink = Graphite(t);
        var faint = CanvasTheme.WithAlpha(ink, 0.16 * fade);
        var strong = CanvasTheme.WithAlpha(ink, 0.34 * fade);
        foreach (var room in f.Plan.Rooms)
        {
            var id = Edits.FinishOf(f.Document, Scheme.RoomFloorKey(room.Info.Id), Materials.DefaultFloor);
            if (!Materials.Exists(id))
            {
                continue;
            }
            var box = _seams.GetValue(room, _ => new StrongBox<(string, List<(Vec2, Vec2, bool)>)>(default));
            if (box.Value.Material != id)
            {
                box.Value = (id, Textures.SeamsIn(Materials.Get(id), room.Polygon));
            }
            foreach (var (a, b, isStrong) in box.Value.Lines)
            {
                Line(c, cam.ToScreen(a), cam.ToScreen(b), isStrong ? strong : faint, 0.6f);
            }
        }
    }

    // ── Furniture ──────────────────────────────────────────────────────────

    private void DrawItem(SKCanvas c, PlanCamera cam, CanvasTheme t, Item item, FurnitureDef def, Scheme? scheme, Mark mark, bool ghost, bool conflict)
    {
        var parts = PartCache.For(def, item.Width, item.Depth, item.Height);
        // Hung above the plan's cut (ceiling lights, wall cabinets, a hood): drawn dashed over what stands beneath.
        var overhead = def.Placement == Placement.Ceiling || item.Elevation >= PlanCutHeight;
        var ink = Graphite(t);
        var fade = MarkFade(cam);

        // Each solid with the marks that follow it in the list: they lie on its surface.
        var solids = new List<(Part Part, int First, int Count)>();
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part.IsMark)
            {
                if (solids.Count > 0 && solids[^1].First + solids[^1].Count == i)
                {
                    solids[^1] = solids[^1] with { Count = solids[^1].Count + 1 };
                }
                continue;
            }
            if (part.Kind == PartKind.Bulb && !part.Flags.HasFlag(PartFlags.Visible))
            {
                continue;
            }
            solids.Add((part, i + 1, 0));
        }
        var top = Math.Max(0.05, solids.Count == 0 ? item.Height : solids.Max(s => s.Part.Max.Y));
        var footprintArea = Math.Max(1e-4, item.Width * item.Depth);

        // Low to high, so each top covers what lies beneath it.
        foreach (var (part, first, count) in solids.OrderBy(s => s.Part.Max.Y))
        {
            if ((overhead || ghost) && part.Flags.HasFlag(PartFlags.Detail))
            {
                continue;
            }
            using var path = PartOutline(part, item, cam);
            if (path is null)
            {
                continue;
            }
            if (overhead)
            {
                // Above the cut: the larger parts only, dashed.
                var size = (part.Max.X - part.Min.X) * (part.Max.Z - part.Min.Z);
                if (size < 0.05 * footprintArea)
                {
                    continue;
                }
                _stroke.PathEffect = _dash;
                Stroke(c, path, CanvasTheme.WithAlpha(ink, 0.55), 0.9f);
                _stroke.PathEffect = null;
                continue;
            }
            if (ghost)
            {
                Fill(c, path, CanvasTheme.WithAlpha(conflict ? t.Error : t.Primary, 0.16));
                if (conflict)
                {
                    _stroke.PathEffect = _dash;
                }
                Stroke(c, path, conflict ? t.Error : t.Primary, 1.1f);
                _stroke.PathEffect = null;
                continue;
            }

            var paper = TopPaper(t);
            var slot = def.Slots.FirstOrDefault(s => s.Name == part.Slot);
            var tinted = part.Tint is not null || scheme is not null && slot is not null;
            SKColor fill = paper;
            if (tinted)
            {
                var mat = slot is null ? "shade" : scheme is not null && slot.Editable ? InteriorStyles.ResolveSlot(scheme, item, slot) : slot.DefaultMaterial;
                var tint = part.Tint is { } tv ? new SKColor(ToByte(tv.X), ToByte(tv.Y), ToByte(tv.Z)) : CanvasTheme.MaterialColor(Materials.Exists(mat) ? mat : "warm-white");
                fill = CanvasTheme.Mix(paper, tint, def.Id == "rug" ? 0.75 : t.IsDark ? 0.45 : 0.55);
            }
            Fill(c, path, fill);
            // Lower parts in lighter ink: a glide under a sofa reads fainter than its arm caps.
            var height = Math.Clamp(part.Max.Y / top, 0, 1);
            Stroke(c, path, CanvasTheme.WithAlpha(ink, 0.32 + 0.5 * height), part.Flags.HasFlag(PartFlags.Detail) ? 0.6f : 0.85f);

            // The marks that lie on this top: cushion seams, drawer gaps, screws seen from above.
            if (fade <= 0 || count == 0)
            {
                continue;
            }
            var lineInk = CanvasTheme.WithAlpha(ink, 0.45 * fade);
            var faintInk = CanvasTheme.WithAlpha(ink, 0.22 * fade);
            var surface = part.Kind is PartKind.Box or PartKind.Wedge or PartKind.Cylinder ? part.Max.Y : double.NaN;
            for (var k = first; k < first + count; k++)
            {
                var m = parts[k];
                if (m.Kind == PartKind.Dot)
                {
                    if (Math.Abs(m.Center.Y - surface) < 0.002)
                    {
                        _fill.Color = CanvasTheme.WithAlpha(ink, 0.6 * fade);
                        c.DrawCircle(cam.ToScreen(item.LocalToPlan(new Vec2(m.Center.X, m.Center.Z))), (float)Math.Clamp(0.0035 * cam.Scale, 0.55, 1.4), _fill);
                    }
                    continue;
                }
                if (Math.Abs(m.Min.Y - surface) < 0.002 && Math.Abs(m.Max.Y - surface) < 0.002)
                {
                    var a = cam.ToScreen(item.LocalToPlan(new Vec2(m.Min.X, m.Min.Z)));
                    var b = cam.ToScreen(item.LocalToPlan(new Vec2(m.Max.X, m.Max.Z)));
                    Line(c, a, b, m.Flags.HasFlag(PartFlags.Faint) ? faintInk : lineInk, 0.6f);
                }
            }
        }

        if (mark != Mark.None || ghost)
        {
            var outline = Scratch(item.Footprint(), cam);
            if (ghost && conflict)
            {
                _stroke.PathEffect = _dash;
            }
            Stroke(c, outline, ghost ? (conflict ? t.Error : t.Primary) : CanvasTheme.WithAlpha(t.Primary, mark == Mark.Selected ? 1 : 0.55), mark == Mark.Selected || ghost ? 1.75f : 1.5f);
            _stroke.PathEffect = null;
        }
    }

    // ── Stairs ─────────────────────────────────────────────────────────────

    /// <summary>The two grip grooves behind each nosing below the cut, as the 3D treads carry them.</summary>
    private void DrawStairGrooves(SKCanvas c, PlanCamera cam, CanvasTheme t, Stair stair, double breakY)
    {
        var fade = MarkFade(cam);
        if (fade <= 0)
        {
            return;
        }
        var hw = stair.Width / 2;
        var y0 = -stair.Length / 2;
        var groove = CanvasTheme.WithAlpha(Graphite(t), 0.2 * fade);
        for (var k = 0; k < stair.Treads; k++)
        {
            var nose = y0 + k * stair.Going;
            if (nose + 0.045 > breakY)
            {
                break;
            }
            foreach (var g in new[] { 0.03, 0.045 })
            {
                Line(c, cam.ToScreen(stair.LocalToPlan(new Vec2(-hw, nose + g))), cam.ToScreen(stair.LocalToPlan(new Vec2(hw, nose + g))), groove, 0.6f);
            }
        }
    }

    /// <summary>
    /// A stair's sides as the 3D view builds them: a closed string along a walled side; on an open side, the
    /// handrail over its balusters between two newels. Drawn over the treads, which run under them.
    /// </summary>
    private void DrawStairSides(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, Stair stair)
    {
        if (stair.GoesDown)
        {
            DrawWellSides(c, f, cam, t, stair);
            return;
        }
        var fade = MarkFade(cam);
        var ink = Graphite(t);
        var hw = stair.Width / 2;
        var y0 = -stair.Length / 2;
        SKPoint P(double x, double y) => cam.ToScreen(stair.LocalToPlan(new Vec2(x, y)));
        foreach (var s in new[] { -1, 1 })
        {
            if (f.Plan.WallAlongside(stair, s))
            {
                // The closed string: a 30 mm board against the wall, its inner face in ink.
                Line(c, P(s * (hw - 0.03), y0), P(s * (hw - 0.03), -y0), CanvasTheme.WithAlpha(ink, 0.7), 0.85f);
                continue;
            }
            const double post = 0.09;
            const double railW = 0.055;
            var xr = s * (hw - post / 2);
            var r0 = y0 + post;
            var r1 = -y0 - post;
            using (var rail = PolyPath(new[]
                {
                    stair.LocalToPlan(new Vec2(xr - railW / 2, r0)), stair.LocalToPlan(new Vec2(xr + railW / 2, r0)),
                    stair.LocalToPlan(new Vec2(xr + railW / 2, r1)), stair.LocalToPlan(new Vec2(xr - railW / 2, r1)),
                }, cam))
            {
                Fill(c, rail, TopPaper(t));
                Stroke(c, rail, CanvasTheme.WithAlpha(ink, 0.8), 0.85f);
            }
            // The balusters sit under the rail, two a tread as the model sets them: dots on its centre line.
            if (fade > 0)
            {
                _fill.Color = CanvasTheme.WithAlpha(ink, 0.45 * fade);
                for (var k = 0; k < stair.Treads; k++)
                {
                    foreach (var q in new[] { 0.25, 0.75 })
                    {
                        var y = y0 + (k + q) * stair.Going;
                        if (y > r0 + 0.02 && y < r1 - 0.02)
                        {
                            c.DrawCircle(P(xr, y), (float)Math.Clamp(0.005 * cam.Scale, 0.55, 1.4), _fill);
                        }
                    }
                }
            }
            // Newels at the foot and the head.
            foreach (var yc in new[] { y0 + post / 2, -y0 - post / 2 })
            {
                using var newel = PolyPath(new[]
                {
                    stair.LocalToPlan(new Vec2(xr - post / 2, yc - post / 2)), stair.LocalToPlan(new Vec2(xr + post / 2, yc - post / 2)),
                    stair.LocalToPlan(new Vec2(xr + post / 2, yc + post / 2)), stair.LocalToPlan(new Vec2(xr - post / 2, yc + post / 2)),
                }, cam);
                Fill(c, newel, TopPaper(t));
                Stroke(c, newel, CanvasTheme.WithAlpha(ink, 0.9), 0.9f);
            }
        }
    }

    /// <summary>
    /// A down stair's well as the 3D view builds it: a closed string inside each side, and the guard at
    /// floor level along each side without a wall and across the far end, its rail a double line. A head
    /// closed by a wall leaves the sides open beside the head step.
    /// </summary>
    private void DrawWellSides(SKCanvas c, PlanFrame f, PlanCamera cam, CanvasTheme t, Stair stair)
    {
        var ink = Graphite(t);
        var hw = stair.Width / 2;
        var hl = stair.Length / 2;
        const double post = 0.07;
        SKPoint P(double x, double y) => cam.ToScreen(stair.LocalToPlan(new Vec2(x, y)));
        Vec2[] Rect(double x0, double x1, double y0, double y1) =>
            [stair.LocalToPlan(new Vec2(x0, y0)), stair.LocalToPlan(new Vec2(x1, y0)), stair.LocalToPlan(new Vec2(x1, y1)), stair.LocalToPlan(new Vec2(x0, y1))];

        foreach (var s in new[] { -1, 1 })
        {
            Line(c, P(s * (hw - 0.03), -hl), P(s * (hw - 0.03), hl), CanvasTheme.WithAlpha(ink, 0.7), 0.85f);
        }

        var parts = new List<Vec2[]> { Rect(-hw - post, hw + post, hl, hl + post) };
        var y0 = f.Plan.WallAcrossEnd(stair) ? -hl + stair.SideEntry - post / 2 : -hl;
        foreach (var s in new[] { -1, 1 })
        {
            if (!f.Plan.WallAlongside(stair, s))
            {
                parts.Add(Rect(s < 0 ? -hw - post : hw, s < 0 ? -hw : hw + post, y0, hl + post));
            }
        }
        var guard = PolyPath(parts[0], cam);
        foreach (var part in parts.Skip(1))
        {
            using var next = PolyPath(part, cam);
            if (guard.Op(next, SKPathOp.Union) is { } joined)
            {
                guard.Dispose();
                guard = joined;
            }
        }
        Fill(c, guard, TopPaper(t));
        Stroke(c, guard, CanvasTheme.WithAlpha(ink, 0.8), 0.85f);
        guard.Dispose();
    }

    // ── Columns ────────────────────────────────────────────────────────────

    /// <summary>The plinth below the cut (a ring round the poché) and the capital above it (dashed).</summary>
    private void DrawColumnJoinery(SKCanvas c, PlanCamera cam, CanvasTheme t, Column column)
    {
        var ink = Graphite(t);
        Vec2[] Grown(double g) => (column with { Width = column.Width + 2 * g, Depth = column.Depth + 2 * g }).Footprint();
        var plinth = Scratch(Grown(0.02), cam);
        Fill(c, plinth, TopPaper(t));
        Stroke(c, plinth, CanvasTheme.WithAlpha(ink, 0.7), 0.85f);
        _stroke.PathEffect = _dot;
        Stroke(c, Scratch(Grown(0.03), cam), CanvasTheme.WithAlpha(ink, 0.45), 0.8f);
        _stroke.PathEffect = null;
    }

    // ── Openings ───────────────────────────────────────────────────────────

    /// <summary>
    /// A window as the 3D view builds it: frame jambs, a mullion on wide ones, the glass between beads, and the
    /// stool proud of each room face. Sizes follow Fabric so the plan and the model agree.
    /// </summary>
    private void DrawWindowJoinery(SKCanvas c, PlanCamera cam, CanvasTheme t, OpeningShape os, double s0, double s1, PlanFrame? f)
    {
        var w = os.Wall;
        var d = w.Direction;
        var n = w.Normal;
        var half = w.Thickness / 2;
        var ink = Graphite(t);
        const double ft = 0.05;
        var fd = Math.Min(0.07, w.Thickness * 0.8) / 2;
        Vec2 At(double along, double across) => w.A + d * along + n * across;
        void Box(double a0, double a1, double n0, double n1, double alpha)
        {
            using var path = PolyPath(new[] { At(a0, n0), At(a1, n0), At(a1, n1), At(a0, n1) }, cam);
            Fill(c, path, TopPaper(t));
            Stroke(c, path, CanvasTheme.WithAlpha(ink, alpha), 0.8f);
        }

        // The stool on each side a room is on, from the wall's centre to 25 mm past its face.
        var mid = (s0 + s1) / 2;
        foreach (var side in new[] { -1, 1 })
        {
            if (f?.Plan.RoomAt(At(mid, side * (half + 0.2))) is null)
            {
                continue;
            }
            Box(s0, s1, side > 0 ? 0 : -(half + 0.025), side > 0 ? half + 0.025 : 0, 0.75);
        }
        Box(s0, s0 + ft, -fd, fd, 0.85);
        Box(s1 - ft, s1, -fd, fd, 0.85);
        var inner0 = s0 + ft;
        var inner1 = s1 - ft;
        if (inner1 - inner0 > 1.1)
        {
            Box(mid - 0.025, mid + 0.025, -fd, fd, 0.85);
        }
        // Glass between its beads: the pane and a faint bead line either side of it.
        Line(c, cam.ToScreen(At(inner0, 0)), cam.ToScreen(At(inner1, 0)), CanvasTheme.WithAlpha(ink, 0.8), 0.85f);
        var fade = MarkFade(cam);
        if (fade > 0)
        {
            foreach (var g in new[] { -0.012, 0.012 })
            {
                Line(c, cam.ToScreen(At(inner0, g)), cam.ToScreen(At(inner1, g)), CanvasTheme.WithAlpha(ink, 0.25 * fade), 0.6f);
            }
        }
    }

    /// <summary>A door's leaves or panels as boards, and its architraves either side of the opening on each room face.</summary>
    private void DrawDoorJoinery(SKCanvas c, PlanCamera cam, CanvasTheme t, OpeningShape os, double s0, double s1, DoorPlan door, PlanFrame? f)
    {
        var w = os.Wall;
        var d = w.Direction;
        var n = w.Normal;
        var half = w.Thickness / 2;
        var ink = Graphite(t);
        Vec2 At(double along, double across) => w.A + d * along + n * across;

        foreach (var quad in door.Leaves)
        {
            using var leaf = PolyPath(quad, cam);
            Fill(c, leaf, TopPaper(t));
            Stroke(c, leaf, CanvasTheme.WithAlpha(ink, 0.9), 0.9f);
        }

        const double width = 0.07;
        const double proud = 0.018;
        foreach (var side in new[] { -1, 1 })
        {
            var anyRoom = f?.Plan.RoomAt(At((s0 + s1) / 2, 0.3)) is not null || f?.Plan.RoomAt(At((s0 + s1) / 2, -0.3)) is not null;
            if (f is not null && anyRoom && f.Plan.RoomAt(At((s0 + s1) / 2, side * (half + 0.3))) is null)
            {
                continue;
            }
            foreach (var (a0, a1) in new[] { (s0 - width, s0), (s1, s1 + width) })
            {
                var face = side * half;
                using var arch = PolyPath(new[] { At(a0, face), At(a1, face), At(a1, face + side * proud), At(a0, face + side * proud) }, cam);
                Fill(c, arch, TopPaper(t));
                Stroke(c, arch, CanvasTheme.WithAlpha(ink, 0.75), 0.8f);
            }
        }
    }
}
