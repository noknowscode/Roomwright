using System.Runtime.CompilerServices;
using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Analysis;

/// <summary>How much an issue matters: something to fix, something to review, or a note.</summary>
public enum Severity { Fix, Review, Note }

public enum CheckGroup { Brief, Circulation, Access, Clearance, Structure }

/// <summary>
/// One finding. <see cref="Figure"/> carries the measurement ("680 mm · needs 1000"); <see cref="At"/> is
/// where to look on the plan; <see cref="Related"/> names the walls, openings, items, columns or stairs involved.
/// </summary>
public sealed record Issue(string Key, Severity Severity, CheckGroup Group, string Title, string Figure, Vec2 At, IReadOnlyList<string> Related)
{
    public string Spoken => Figure.Length == 0 ? Title : $"{Title}: {Figure}";
}

/// <summary>The design checks: the brief, circulation, access, clearances and structure, ordered by severity.</summary>
public static class Checks
{
    private static readonly ConditionalWeakTable<Project, IReadOnlyList<Issue>> Cache = new();

    public static IReadOnlyList<Issue> For(Project project) => Cache.GetValue(project, p => Run(Study.For(p)));

    private static IReadOnlyList<Issue> Run(Study s)
    {
        var issues = new List<Issue>();
        if (s.Plan.Rooms.Count == 0)
        {
            return issues;
        }
        Brief(s, issues);
        Circulation(s, issues);
        Access(s, issues);
        Clearance(s, issues);
        Structure(s, issues);
        return issues
            .OrderBy(i => i.Severity)
            .ThenBy(i => i.Group)
            .ToList();
    }

    // ── Brief ───────────────────────────────────────────────────────────────

    private static void Brief(Study s, List<Issue> issues)
    {
        var p = s.Project;
        var b = p.Brief;
        var items = p.Items;
        var rooms = s.Plan.Rooms;
        Vec2 LabelOf(RoomUses use) => rooms.FirstOrDefault(r => r.Info.Uses.HasFlag(use))?.LabelPoint ?? rooms[0].LabelPoint;

        var beds = items.Where(i => i.CatalogId == "bed").ToList();
        var sleeps = beds.Sum(bed => bed.Width >= Standards.DoubleBedWidth ? 2 : 1);
        if (sleeps < b.Occupants)
        {
            issues.Add(new("brief:sleeps", Severity.Fix, CheckGroup.Brief, "Not enough beds",
                $"sleeps {sleeps} · brief: {b.Occupants}", beds.FirstOrDefault()?.Position ?? LabelOf(RoomUses.Sleeping), beds.Select(x => x.Id).ToList()));
        }

        var bedrooms = rooms.Where(r => r.Info.Uses.HasFlag(RoomUses.Sleeping)).ToList();
        if (bedrooms.Count < b.Bedrooms)
        {
            issues.Add(new("brief:bedrooms", Severity.Fix, CheckGroup.Brief, "Not enough bedrooms",
                $"{bedrooms.Count} of {b.Bedrooms}", rooms[0].LabelPoint, []));
        }
        foreach (var room in bedrooms)
        {
            var inRoom = beds.Where(bed => Polygon.Contains(room.Polygon, bed.Position)).ToList();
            if (inRoom.Count == 0)
            {
                issues.Add(new($"brief:bed:{room.Info.Id}", Severity.Review, CheckGroup.Brief, $"{room.Info.Name} has no bed", "", room.LabelPoint, [room.Info.Id]));
                continue;
            }
            var isDouble = inRoom.Any(bed => bed.Width >= Standards.DoubleBedWidth) || inRoom.Count > 1;
            var (needArea, needWidth) = isDouble
                ? (Standards.DoubleBedroomArea, Standards.DoubleBedroomWidth)
                : (Standards.SingleBedroomArea, Standards.SingleBedroomWidth);
            var width = s.Rooms.FirstOrDefault(r => r.Room.Info.Id == room.Info.Id)?.MinWidth ?? 0;
            if (room.FloorArea < needArea - 0.05 || width < needWidth - Standards.Tolerance)
            {
                issues.Add(new($"brief:size:{room.Info.Id}", Severity.Review, CheckGroup.Brief,
                    $"{room.Info.Name} is small for a {(isDouble ? "double" : "single")}",
                    $"{Area(s, room.FloorArea)}, {M(s, width)} wide · needs {Area(s, needArea)}, {M(s, needWidth)}", room.LabelPoint, [room.Info.Id]));
            }
        }

        if (b.DiningSeats > 0)
        {
            // A dining chair or a counter stool seats one; a banquette one per 60 cm.
            var seats = items.Sum(i => i.CatalogId switch
            {
                "dining-chair" or "counter-stool" => 1,
                "banquette" => Furniture.BanquetteSeats(i.Width),
                _ => 0,
            });
            if (seats < b.DiningSeats)
            {
                issues.Add(new("brief:dining", Severity.Fix, CheckGroup.Brief, "Not enough dining seats",
                    $"{seats} of {b.DiningSeats}", items.FirstOrDefault(i => i.CatalogId == "dining-table")?.Position ?? LabelOf(RoomUses.Dining), []));
            }
        }
        if (b.Desks > 0)
        {
            var desks = items.Count(i => i.CatalogId == "desk");
            if (desks < b.Desks)
            {
                issues.Add(new("brief:desks", Severity.Fix, CheckGroup.Brief, "No room to work",
                    $"{desks} of {b.Desks} {Plural(b.Desks, "desk")}", LabelOf(RoomUses.Work), []));
            }
        }
        var storage = items.Where(i => i.CatalogId is "wardrobe" or "bookcase" or "sideboard").Sum(i => i.Width);
        if (b.Storage > 0 && storage < b.Storage - Standards.Tolerance)
        {
            issues.Add(new("brief:storage", Severity.Review, CheckGroup.Brief, "Short on storage",
                $"{M(s, storage)} of {M(s, b.Storage)} of wardrobe and shelving", LabelOf(RoomUses.Sleeping), []));
        }
        if (rooms.Any(r => r.Info.Uses.HasFlag(RoomUses.Living)))
        {
            var seats = items.Sum(i => i.CatalogId switch
            {
                "sofa" => Math.Max(1, (int)Math.Floor(i.Width / Standards.SeatWidth)),
                "armchair" => 1,
                _ => 0,
            });
            if (seats < b.Occupants)
            {
                issues.Add(new("brief:lounge", Severity.Review, CheckGroup.Brief, "Not everyone can sit down to relax",
                    $"{seats} lounge {Plural(seats, "seat")} · {b.Occupants} people", LabelOf(RoomUses.Living), []));
            }
        }

        var baths = rooms.Where(r => r.Info.Uses.HasFlag(RoomUses.Bathing)).ToList();
        if (baths.Count == 0)
        {
            issues.Add(new("brief:bath", Severity.Fix, CheckGroup.Brief, "No bathroom", "set a room's use to Bathing", rooms[0].LabelPoint, []));
        }
        foreach (var room in baths)
        {
            bool Has(params string[] ids) => items.Any(i => ids.Contains(i.CatalogId) && Polygon.Contains(room.Polygon, i.Position));
            if (!Has("wc")) issues.Add(new($"brief:wc:{room.Info.Id}", Severity.Fix, CheckGroup.Brief, $"{room.Info.Name} has no WC", "", room.LabelPoint, [room.Info.Id]));
            if (!Has("vanity")) issues.Add(new($"brief:basin:{room.Info.Id}", Severity.Fix, CheckGroup.Brief, $"{room.Info.Name} has no basin", "", room.LabelPoint, [room.Info.Id]));
            if (!Has("bathtub", "shower")) issues.Add(new($"brief:wash:{room.Info.Id}", Severity.Fix, CheckGroup.Brief, $"{room.Info.Name} has no bath or shower", "", room.LabelPoint, [room.Info.Id]));
        }
        foreach (var room in rooms.Where(r => r.Info.Uses.HasFlag(RoomUses.Kitchen)))
        {
            bool Has(Func<string, bool> match) => items.Any(i => match(i.CatalogId) && Polygon.Contains(room.Polygon, i.Position));
            static bool Sink(string id) => id is "kitchen-run" or "sink-counter" or "farmhouse-sink" or "island-sink";
            static bool Cooktop(string id) => id is "kitchen-run" or "island-cooktop" or "range";
            if (!Has(Sink))
            {
                var title = Has(Furniture.IsPlainCounter) ? $"{room.Info.Name} has no sink" : $"{room.Info.Name} has no counter or sink";
                issues.Add(new($"brief:counter:{room.Info.Id}", Severity.Fix, CheckGroup.Brief, title, "", room.LabelPoint, [room.Info.Id]));
            }
            if (Has(Sink) && !Has(Cooktop))
            {
                issues.Add(new($"brief:cooktop:{room.Info.Id}", Severity.Review, CheckGroup.Brief, $"{room.Info.Name} has no cooktop", "", room.LabelPoint, [room.Info.Id]));
            }
            if (!Has(id => id == "fridge")) issues.Add(new($"brief:fridge:{room.Info.Id}", Severity.Review, CheckGroup.Brief, $"{room.Info.Name} has no fridge", "", room.LabelPoint, [room.Info.Id]));
        }
        foreach (var room in rooms.Where(r => r.Info.Uses == RoomUses.None))
        {
            issues.Add(new($"brief:use:{room.Info.Id}", Severity.Note, CheckGroup.Brief, $"{room.Info.Name} has no use", "set one in the brief", room.LabelPoint, [room.Info.Id]));
        }
    }

    // ── Circulation ─────────────────────────────────────────────────────────

    private static void Circulation(Study s, List<Issue> issues)
    {
        if (s.Entry is null)
        {
            issues.Add(new("route:entry", Severity.Fix, CheckGroup.Circulation, "No way in", "add a door to an outside wall", s.Plan.Rooms[0].LabelPoint, []));
            return;
        }
        // Rooms behind the same pinch are one finding.
        foreach (var group in s.Rooms.Where(r => !r.Reachable).GroupBy(r => r.WalkPinch is { } p ? Key(p.At) : "closed"))
        {
            var names = Names(group.Select(r => r.Room.Info.Name));
            var first = group.First();
            if (first.WalkPinch is { } pinch && pinch.Width > 0.05)
            {
                issues.Add(new($"route:walk:{group.Key}", Severity.Fix, CheckGroup.Circulation, $"Can't walk to {names}",
                    $"{Mm(s, pinch.Width)} at the narrowest · needs {Mm(s, pinch.Needs)}", pinch.At, group.Select(r => r.Room.Info.Id).ToList()));
            }
            else
            {
                issues.Add(new($"route:closed:{first.Room.Info.Id}", Severity.Fix, CheckGroup.Circulation, $"{names} {(group.Count() > 1 ? "are" : "is")} closed off",
                    "no way through from the entrance", first.Room.LabelPoint, group.Select(r => r.Room.Info.Id).ToList()));
            }
        }
        foreach (var d in s.Doors.Where(d => d.InSwing.Count > 0))
        {
            var what = d.InSwing[0];
            issues.Add(new($"door:swing:{d.Shape.Opening.Id}", Severity.Fix, CheckGroup.Circulation, $"{DoorName(s, d)} hits the {what.Name.ToLowerInvariant()}",
                Sweep(s, d.Shape.Opening), d.Shape.Center, [d.Shape.Opening.Id, what.Id]));
        }
        foreach (var d in s.Doors.Where(d => d.Shape.Opening is { Kind: OpeningKind.Door, DoorType: DoorType.Sliding }))
        {
            var o = d.Shape.Opening;
            var wall = d.Shape.Wall;
            var (p0, p1) = DoorGeometry.ParkRange(o);
            if (p0 < -0.01 || p1 > wall.Length + 0.01)
            {
                var missing = p0 < 0 ? -p0 : p1 - wall.Length;
                issues.Add(new($"door:park:{o.Id}", Severity.Fix, CheckGroup.Circulation, $"{DoorName(s, d)} slides past the end of its wall",
                    $"its panel needs {Mm(s, missing)} more wall · flip the side it parks on", d.Shape.Center, [o.Id]));
            }
            else if (s.Project.Openings.FirstOrDefault(x => x.Id != o.Id && x.WallId == o.WallId
                && x.Offset - x.Width / 2 < p1 - 0.01 && x.Offset + x.Width / 2 > p0 + 0.01) is { } over)
            {
                issues.Add(new($"door:park:{o.Id}", Severity.Review, CheckGroup.Circulation, $"{DoorName(s, d)} slides over the {over.DisplayName.ToLowerInvariant()}",
                    "its panel parks across it · flip the side it parks on", d.Shape.Center, [o.Id, over.Id]));
            }
        }
        foreach (var (a, b) in s.Overlaps)
        {
            var title = b.Kind == ObstacleKind.Item ? $"{a.Name} and {b.Name.ToLowerInvariant()} overlap" : $"{a.Name} runs into a {b.Name}";
            issues.Add(new($"overlap:{a.Id}:{b.Id}", Severity.Fix, CheckGroup.Clearance, title, "", Polygon.Average(a.Shape), [a.Id, b.Id]));
        }
    }

    // ── Access ──────────────────────────────────────────────────────────────

    private static void Access(Study s, List<Issue> issues)
    {
        if (s.Entry is null)
        {
            return;
        }
        var severity = s.Project.Brief.StepFree ? Severity.Fix : Severity.Note;
        foreach (var group in s.Rooms.Where(r => r.Reachable && !r.Accessible && r.AccessPinch is not null).GroupBy(r => Key(r.AccessPinch!.At)))
        {
            var pinch = group.First().AccessPinch!;
            var what = pinch.DoorId is not null ? "door" : "clear";
            issues.Add(new($"access:route:{group.Key}", severity, CheckGroup.Access, $"No wheelchair route to {Names(group.Select(r => r.Room.Info.Name))}",
                $"{Mm(s, pinch.Width)} {what} · needs {Mm(s, pinch.Needs)}", pinch.At, group.Select(r => r.Room.Info.Id).ToList()));
        }
        foreach (var r in s.Rooms.Where(r => r.Reachable && (r.Room.Info.Uses & (RoomUses.Sleeping | RoomUses.Bathing | RoomUses.Kitchen)) != 0))
        {
            if (r.Heart is { } heart && r.TurningDiameter < Standards.TurningDiameter - Standards.Tolerance)
            {
                issues.Add(new($"access:turn:{r.Room.Info.Id}", severity, CheckGroup.Access, $"No turning circle in {r.Room.Info.Name}",
                    $"Ø{Mm(s, r.TurningDiameter, unit: false)} at most · needs Ø{Mm(s, Standards.TurningDiameter, unit: false)}", heart, [r.Room.Info.Id]));
            }
        }
    }

    // ── Clearances ──────────────────────────────────────────────────────────

    private static void Clearance(Study s, List<Issue> issues)
    {
        var reported = new HashSet<string>();
        foreach (var byItem in s.Zones.GroupBy(z => z.Item.Id))
        {
            var zones = byItem.ToList();
            // A single bed needs one free side, not both.
            var optionalOk = zones.Any(z => z.Optional && !z.Short);
            foreach (var z in zones.Where(z => z.Short && !(z.Optional && optionalOk)))
            {
                var pair = z.BlockedBy is { Kind: ObstacleKind.Item } other
                    ? string.Join("|", new[] { z.Item.Id, other.Id }.Order())
                    : $"{z.Item.Id}:{z.Side}";
                if (!reported.Add(pair))
                {
                    continue;
                }
                var name = Furniture.Find(z.Item.CatalogId)?.Name ?? "Piece";
                var severity = z.Available < z.Required * Standards.FailShare ? Severity.Fix : Severity.Review;
                var mid = Vec2.Lerp(z.FaceA, z.FaceB, 0.5) + z.Normal * (z.Available / 2);
                var by = z.BlockedBy is { } blocker ? $" to the {blocker.Name.ToLowerInvariant()}" : "";
                issues.Add(new($"clear:{pair}", severity, CheckGroup.Clearance, $"{name}: tight {z.Purpose}",
                    $"{Mm(s, z.Available)}{by} · needs {Mm(s, z.Required)}", mid, z.BlockedBy is { } bb ? [z.Item.Id, bb.Id] : [z.Item.Id]));
            }
        }
    }

    // ── Structure ───────────────────────────────────────────────────────────

    private static void Structure(Study s, List<Issue> issues)
    {
        foreach (var st in s.Project.Stairs)
        {
            void Add(string key, string title, string figure, Severity sev = Severity.Review) =>
                issues.Add(new($"stair:{key}:{st.Id}", sev, CheckGroup.Structure, title, figure, st.Position, [st.Id]));
            if (st.RiserHeight < Standards.RiserMin - 1e-3 || st.RiserHeight > Standards.RiserMax + 1e-3)
            {
                Add("riser", "Stair risers are uncomfortable", $"{Mm(s, st.RiserHeight)} · {Mm(s, Standards.RiserMin, unit: false)}–{Mm(s, Standards.RiserMax)}");
            }
            if (st.Going < Standards.GoingMin - 1e-3 || st.Going > Standards.GoingMax + 1e-3)
            {
                Add("going", "Stair treads are the wrong depth", $"{Mm(s, st.Going)} going · {Mm(s, Standards.GoingMin, unit: false)}–{Mm(s, Standards.GoingMax)}");
            }
            var pace = 2 * st.RiserHeight + st.Going;
            if (pace < Standards.PaceMin - 1e-3 || pace > Standards.PaceMax + 1e-3)
            {
                Add("pace", "Stair breaks the walking pace", $"2R+G {Mm(s, pace)} · {Mm(s, Standards.PaceMin, unit: false)}–{Mm(s, Standards.PaceMax)}");
            }
            if (st.Width < Standards.StairMinWidth - 1e-3)
            {
                Add("width", "Stair is narrow", $"{Mm(s, st.Width)} · needs {Mm(s, Standards.StairMinWidth)}");
            }
            // Something to step onto at the end on this floor: the foot going up, the head going down. Straight on, or
            // from either side beside the end step, as an older stair set against a wall is entered.
            var hw = st.Width / 2;
            var end = -st.Length / 2;
            var beside = end + st.SideEntry;
            Vec2[] Box(double x0, double x1, double y0, double y1) =>
                [st.LocalToPlan(new Vec2(x0, y0)), st.LocalToPlan(new Vec2(x1, y0)), st.LocalToPlan(new Vec2(x1, y1)), st.LocalToPlan(new Vec2(x0, y1))];
            Obstacle? Blocking(Vec2[] area) => s.Walls.Concat(s.Obstacles).FirstOrDefault(o => o.Id != st.Id && Polygon.ConvexOverlap(area, o.Shape));
            var blocker = Blocking(Box(-hw + 0.01, hw - 0.01, end - Standards.StairLanding, end - 0.005));
            if (blocker is not null
                && Blocking(Box(hw + 0.005, hw + Standards.StairLanding, end + 0.01, beside - 0.01)) is not null
                && Blocking(Box(-hw - Standards.StairLanding, -hw - 0.005, end + 0.01, beside - 0.01)) is not null)
            {
                Add("landing", $"No landing at the {(st.GoesDown ? "head" : "foot")} of the stair", $"the {blocker.Name.ToLowerInvariant()} is in the way · needs {Mm(s, Standards.StairLanding)}", Severity.Fix);
            }
        }
        foreach (var room in s.Plan.Rooms)
        {
            if (room.Info.CeilingHeight < Standards.MinCeiling - 1e-3)
            {
                issues.Add(new($"ceiling:{room.Info.Id}", Severity.Review, CheckGroup.Structure, $"{room.Info.Name} has a low ceiling",
                    $"{M(s, room.Info.CeilingHeight)} · needs {M(s, Standards.MinCeiling)}", room.LabelPoint, [room.Info.Id]));
            }
            if (room.Info.Uses.HasFlag(RoomUses.Sleeping) &&
                !s.Plan.Openings.Any(o => o.Opening.Kind == OpeningKind.Window && o.IsExterior && WindowServes(o, room)))
            {
                issues.Add(new($"window:{room.Info.Id}", Severity.Review, CheckGroup.Structure, $"{room.Info.Name} has no window",
                    "needs daylight and a way out", room.LabelPoint, [room.Info.Id]));
            }
        }

        static bool WindowServes(Plan.OpeningShape o, Plan.RoomShape room)
        {
            var probe = o.Wall.Thickness / 2 + 0.06;
            return Polygon.Contains(room.Polygon, o.Center + o.Wall.Normal * probe) || Polygon.Contains(room.Polygon, o.Center - o.Wall.Normal * probe);
        }
    }

    // ── Wording ─────────────────────────────────────────────────────────────

    /// <summary>A door named for the room it serves: the smaller of the two it joins, or "Front door".</summary>
    public static string DoorName(Study s, DoorStudy d)
    {
        if (d.IsEntry)
        {
            return "Front door";
        }
        var o = d.Shape;
        var probe = o.Wall.Thickness / 2 + 0.1;
        var rooms = new[] { o.Center + o.Wall.Normal * probe, o.Center - o.Wall.Normal * probe }
            .Select(p => s.Plan.RoomAt(p))
            .Where(r => r is not null)
            .OrderBy(r => r!.Area)
            .ToList();
        var name = rooms.FirstOrDefault()?.Info.Name;
        var noun = o.Opening.Kind == OpeningKind.Door ? "door" : "opening";
        return name is null ? char.ToUpperInvariant(noun[0]) + noun[1..] : $"{name} {noun}";
    }

    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }

    private static string Key(Vec2 p) => FormattableString.Invariant($"{Math.Round(p.X, 1)},{Math.Round(p.Y, 1)}");

    private static string Plural(int n, string word) => n == 1 ? word : word + "s";

    /// <summary>What a door needs clear, in the words of its type.</summary>
    private static string Sweep(Study s, Opening o) => o.DoorType switch
    {
        DoorType.French => $"its leaves sweep {Mm(s, DoorGeometry.ClearWidth(o) / 2)}",
        DoorType.Sliding => $"its panel runs along {Mm(s, DoorGeometry.ParkRange(o).To - DoorGeometry.ParkRange(o).From)} of wall",
        DoorType.Bifold => $"its panels fold out {Mm(s, DoorGeometry.ClearWidth(o) / DoorGeometry.FoldPanels(o))}",
        _ => $"its leaf sweeps {Mm(s, DoorGeometry.ClearWidth(o))}",
    };

    /// <summary>Small sizes in the project's units, at the study's precision: 10 mm, 1 cm or ¼".</summary>
    private static string Mm(Study s, double metres, bool unit = true) => Units.Fine(metres, s.Project.Units, unit);

    private static string M(Study s, double metres) => Units.Length(metres, s.Project.Units);

    private static string Area(Study s, double m2) => Units.Area(m2, s.Project.Units);
}
