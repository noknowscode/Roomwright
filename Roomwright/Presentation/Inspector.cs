using Roomwright.Core.Catalog;
using Roomwright.Core.Editing;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Core.Scene;

namespace Roomwright.Presentation;

public abstract record Field(string Label);

/// <summary>A length in metres, typed with units ("3.4", "340cm", "11' 2\"").</summary>
public sealed record LengthField(string Label, Func<double> Get, Action<double> Set, double Min = 0.05, double Max = 50) : Field(Label);

public sealed record NumberField(string Label, Func<double> Get, Action<double> Set, string Unit, string Format, double Min, double Max) : Field(Label);

public sealed record TextField(string Label, Func<string> Get, Action<string> Set) : Field(Label);

public sealed record ReadoutField(string Label, Func<string> Get) : Field(Label);

public sealed record ChoiceField(string Label, IReadOnlyList<string> Options, Func<int> Get, Action<int> Set) : Field(Label);

public sealed record ToggleField(string Label, Func<bool> Get, Action<bool> Set) : Field(Label);

/// <summary>A slider that previews while dragging and commits once it settles.</summary>
public sealed record SliderField(string Label, Func<double> Get, Action<double> Preview, Action<double> Set, double Min, double Max, double Step, Func<double, string> Format) : Field(Label);

public sealed record MaterialField(string Label, Func<string> Get, Action<string> Set, IReadOnlyList<MaterialGroup> Groups) : Field(Label);

public sealed record NoteField(string Text) : Field("");

/// <summary>The scheme's finishes as a sample board; hovering a sample finds it in the model, a click paints with it.</summary>
public sealed record SampleBoardField(Func<IReadOnlyList<Sample>> Get) : Field("");

public sealed record ActionsField(IReadOnlyList<InspectorAction> Actions) : Field("");

/// <summary>What a room is for, as a set of chips; <see cref="Detail"/> is a short figure beside the name.</summary>
public sealed record UsesField(string Label, Func<string> Detail, Func<RoomUses> Get, Action<RoomUses> Set) : Field(Label);

public sealed record InspectorAction(string Label, string Glyph, Action Run, bool Destructive = false);

public sealed record InspectorSection(string Title, IReadOnlyList<Field> Fields);

/// <summary>What the property panel shows. <see cref="Key"/> changes only when the layout must be rebuilt.</summary>
public sealed record InspectorContent(string Key, string Title, string Subtitle, IReadOnlyList<InspectorSection> Sections);

/// <summary>Builds the contextual property panel from the selection and stage (progressive disclosure: only what applies).</summary>
public static class Inspector
{
    public static InspectorContent Build(EditorViewModel vm)
    {
        var doc = vm.Document;
        return vm.Selection switch
        {
            { Kind: EntityKind.Item } s when doc.FindItem(s.Id) is { } item => ForItem(vm, item),
            { Kind: EntityKind.Wall } s when doc.FindWall(s.Id) is { } wall => ForWall(vm, wall),
            { Kind: EntityKind.Opening } s when doc.FindOpening(s.Id) is { } o => ForOpening(vm, o),
            { Kind: EntityKind.Room } s when doc.FindRoom(s.Id) is { } room => ForRoom(vm, room),
            { Kind: EntityKind.Column } s when doc.FindColumn(s.Id) is { } column => ForColumn(vm, column),
            { Kind: EntityKind.Stair } s when doc.FindStair(s.Id) is { } stair => ForStair(vm, stair),
            _ => vm.Stage switch
            {
                Stage.Refine => ForScheme(vm),
                Stage.Furnish => ForFurnish(vm),
                _ => ForProject(vm),
            },
        };
    }

    private static Project Doc(EditorViewModel vm) => vm.Committed;

    /// <summary>
    /// Study's left pane: the numbers that say what the home must do, then what each room is for.
    /// Every change commits, and the checks follow.
    /// </summary>
    public static InspectorContent ForBrief(EditorViewModel vm)
    {
        Brief B() => Doc(vm).Brief;
        void Set(Func<Brief, Brief> change, string label) => vm.SetBrief(change, label);
        var household = new List<Field>
        {
            new NumberField("People", () => B().Occupants, v => Set(b => b with { Occupants = (int)Math.Round(v) }, "Set occupants"), "", "0", 1, 12),
            new NumberField("Bedrooms", () => B().Bedrooms, v => Set(b => b with { Bedrooms = (int)Math.Round(v) }, "Set bedrooms"), "", "0", 0, 8),
            new NumberField("Dining seats", () => B().DiningSeats, v => Set(b => b with { DiningSeats = (int)Math.Round(v) }, "Set dining seats"), "", "0", 0, 16),
            new NumberField("Desks", () => B().Desks, v => Set(b => b with { Desks = (int)Math.Round(v) }, "Set desks"), "", "0", 0, 6),
            new LengthField("Storage run", () => B().Storage, v => Set(b => b with { Storage = Math.Clamp(v, 0, 30) }, "Set storage"), 0, 30),
            new NoteField("Wardrobes, shelving and sideboards, measured along their fronts."),
            new ToggleField("Step-free throughout", () => B().StepFree, v => Set(b => b with { StepFree = v }, v ? "Require step-free access" : "Drop step-free access")),
            new NoteField("On: missing wheelchair routes and turning circles become things to fix."),
        };
        var plan = PlanModel.For(Doc(vm));
        var rooms = plan.Rooms
            .Select(r => (Field)new UsesField(
                r.Info.Name,
                () => PlanModel.For(Doc(vm)).FindRoom(r.Info.Id) is { } shape ? Units.Area(shape.FloorArea) : "",
                () => Doc(vm).FindRoom(r.Info.Id)?.Uses ?? RoomUses.None,
                v => vm.SetRoomUses(r.Info.Id, v)))
            .ToList();
        if (rooms.Count == 0)
        {
            rooms.Add(new NoteField("Draw a room in Construct to study it."));
        }
        var key = "brief:" + string.Join(",", plan.Rooms.Select(r => r.Info.Id + "=" + r.Info.Name));
        return new InspectorContent(key, "The brief", "What the home has to do. The checks follow every change.",
            [new InspectorSection("Household", household), new InspectorSection("Rooms", rooms)]);
    }

    private static InspectorContent ForProject(EditorViewModel vm)
    {
        var fields = new List<Field>
        {
            new TextField("Name", () => Doc(vm).Name, v => vm.Commit(Doc(vm) with { Name = string.IsNullOrWhiteSpace(v) ? "Untitled project" : v.Trim() }, "Rename project")),
            new LengthField("New wall height", () => Doc(vm).DefaultWallHeight, v => vm.Commit(Doc(vm) with { DefaultWallHeight = Math.Clamp(v, 1.8, 6) }, "Set wall height"), 1.8, 6),
            new LengthField("New wall thickness", () => Doc(vm).DefaultWallThickness, v => vm.Commit(Doc(vm) with { DefaultWallThickness = Math.Clamp(v, 0.05, 0.6) }, "Set wall thickness"), 0.05, 0.6),
        };
        var summary = new List<Field>
        {
            new ReadoutField("Rooms", () => vm.Plan.Rooms.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new ReadoutField("Floor area", () => Units.Area(vm.Plan.Rooms.Sum(r => r.FloorArea))),
            new ReadoutField("Walls", () => Doc(vm).Walls.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new NoteField("Select a wall to type its exact length. Lengths accept m, cm, mm, ft and in."),
        };
        var sections = new List<InspectorSection> { new("Project", fields), new("Summary", summary) };
        if (Doc(vm).Section is { } line)
        {
            sections.Add(new("Section A–A",
            [
                new ReadoutField("Cut length", () => Doc(vm).Section is { } s ? Units.Length(s.A.DistanceTo(s.B)) : "—"),
                new NoteField("The section looks to the right of the way it was drawn. Flip turns it round; X draws a new one."),
                new ActionsField(
                [
                    new InspectorAction("View section", "\uE8C6", vm.RequestSection),
                    new InspectorAction("Flip", "\uE8AB", () =>
                    {
                        if (Doc(vm).Section is { } s)
                        {
                            vm.Commit(Doc(vm) with { Section = s with { Flip = !s.Flip } }, "Flip section");
                        }
                    }),
                    new InspectorAction("Remove", "\uE74D", () => vm.Commit(Doc(vm) with { Section = null }, "Remove section"), true),
                ]),
            ]));
        }
        return new InspectorContent($"project:{Doc(vm).Section is not null}", "Project", "Construct", sections);
    }

    private static InspectorContent ForFurnish(EditorViewModel vm) =>
        new("furnish", "Furnishing", $"{Doc(vm).Items.Length} pieces placed",
        [
            new("Tips",
            [
                new NoteField("Drag a piece from the library onto the plan or the 3D view. Sofas, beds and storage turn their backs to the nearest wall."),
                new NoteField("Select a piece to resize it with its handles, turn it with the round handle in the plan, or change its finishes. Hold Alt to place freely."),
            ]),
        ]);

    private static InspectorContent ForWall(EditorViewModel vm, Wall wall)
    {
        var id = wall.Id;
        Wall W() => Doc(vm).FindWall(id) ?? wall;
        var faces = vm.Plan.Faces.Where(f => f.WallId == id).ToList();
        var rooms = faces.Where(f => f.RoomId is not null).Select(f => Doc(vm).FindRoom(f.RoomId!)?.Name).Where(n => n is not null).Distinct().ToList();
        var fields = new List<Field>
        {
            new LengthField("Length", () => W().Length, v => vm.Commit(Edits.SetWallLength(Doc(vm), id, v), "Set wall length"), 0.05, 60),
            new LengthField("Thickness", () => W().Thickness, v => vm.Commit(Edits.SetWall(Doc(vm), id, thickness: v), "Set wall thickness"), 0.05, 0.6),
            new LengthField("Height", () => W().Height, v => vm.Commit(Edits.SetWall(Doc(vm), id, height: v), "Set wall height"), 1.8, 6),
            new ReadoutField("Angle", () => Units.Angle(Math.Round(Snapper.NormalizeDegrees(Math.Atan2(-(W().B.Y - W().A.Y), W().B.X - W().A.X) * 180 / Math.PI), 1))),
            new ToggleField("Load-bearing", () => W().Structural, v => vm.Commit(Doc(vm).ReplaceWall(W() with { Structural = v }), v ? "Mark wall load-bearing" : "Mark wall as a partition")),
            new NoteField("Load-bearing walls are drawn solid and stay put when a room is resized."),
            new ActionsField([new InspectorAction("Delete wall", "", () => vm.DeleteSelectionCommand.Execute(null), true)]),
        };
        var subtitle = rooms.Count == 0 ? "Free-standing" : rooms.Count == 1 && faces.Any(f => f.RoomId is null) ? $"Exterior · {rooms[0]}" : string.Join(" · ", rooms);
        return new InspectorContent("wall:" + id, "Wall", subtitle, [new("Dimensions", fields)]);
    }

    private static InspectorContent ForColumn(EditorViewModel vm, Column column)
    {
        var id = column.Id;
        Column C() => Doc(vm).FindColumn(id) ?? column;
        void Set(Func<Column, Column> change, string label) => vm.Commit(Doc(vm).ReplaceColumn(change(C())), label);
        var fields = new List<Field>
        {
            new ToggleField("Round", () => C().Round, v => Set(c => c with { Round = v, Depth = v ? c.Width : c.Depth }, v ? "Make column round" : "Make column square")),
            new LengthField(column.Round ? "Diameter" : "Width", () => C().Width, v => Set(c => c with { Width = Math.Clamp(v, 0.1, 2), Depth = c.Round ? Math.Clamp(v, 0.1, 2) : c.Depth }, "Resize column"), 0.1, 2),
        };
        if (!column.Round)
        {
            fields.Add(new LengthField("Depth", () => C().Depth, v => Set(c => c with { Depth = Math.Clamp(v, 0.1, 2) }, "Resize column"), 0.1, 2));
            fields.Add(new NumberField("Rotation", () => C().Rotation, v => Set(c => c with { Rotation = Snapper.NormalizeDegrees(v) }, "Rotate column"), "°", "0.#", -360, 360));
        }
        fields.Add(new NoteField("Full height and fixed: routes go around it and test fits leave it where it is."));
        fields.Add(new ActionsField([new InspectorAction("Delete column", "\uE74D", () => vm.DeleteSelectionCommand.Execute(null), true)]));
        // The key carries the shape, so switching round and square rebuilds the fields.
        return new InspectorContent($"column:{id}:{column.Round}", column.Round ? "Round column" : "Column", "Structure", [new("Size", fields)]);
    }

    private static InspectorContent ForStair(EditorViewModel vm, Stair stair)
    {
        var id = stair.Id;
        Stair S() => Doc(vm).FindStair(id) ?? stair;
        void Set(Func<Stair, Stair> change, string label) => vm.Commit(Doc(vm).ReplaceStair(change(S())), label);
        static string Mm(double metres) => Units.Fine(metres, step: 0.001);
        var flight = new List<Field>
        {
            new ChoiceField("Goes", ["Up", "Down"], () => S().GoesDown ? 1 : 0,
                i => Set(s => s with { Direction = i == 1 ? StairDirection.Down : StairDirection.Up }, i == 1 ? "Make the stair go down" : "Make the stair go up")),
            new LengthField("Width", () => S().Width, v => Set(s => s with { Width = Math.Clamp(v, 0.6, 2.4) }, "Set stair width"), 0.6, 2.4),
            new LengthField("Length", () => S().Length, v => Set(s => Edits.StretchStair(s, v), "Set stair length"), 0.5, 12),
            new LengthField("Floor to floor", () => S().Rise, v => Set(s => s with { Rise = Math.Clamp(v, 0.5, 6) }, "Set stair rise"), 0.5, 6),
            new NumberField("Risers", () => S().Risers, v => Set(s => s with { Risers = (int)Math.Round(Math.Clamp(v, 3, 24)) }, "Set stair risers"), "", "0", 3, 24),
            new NumberField("Rotation", () => S().Rotation, v => Set(s => s with { Rotation = Snapper.NormalizeDegrees(v) }, "Rotate stair"), "°", "0.#", -360, 360),
        };
        var steps = new List<Field>
        {
            new ReadoutField("Riser", () => Mm(S().RiserHeight)),
            new ReadoutField("Going", () => Mm(S().Going)),
            new ReadoutField("2R + G", () => Mm(2 * S().RiserHeight + S().Going)),
            new NoteField("Comfortable: risers 150–190 mm, goings 250–300 mm, and 2R + G between 600 and 650 mm. Study flags a flight outside them."),
            new ActionsField([new InspectorAction("Delete stair", "\uE74D", () => vm.DeleteSelectionCommand.Execute(null), true)]),
        };
        return new InspectorContent($"stair:{id}:{stair.Direction}", "Stair", $"Straight flight {(stair.GoesDown ? "down" : "up")} · {stair.Treads} treads", [new("Flight", flight), new("Steps", steps)]);
    }

    private static InspectorContent ForOpening(EditorViewModel vm, Opening opening)
    {
        var id = opening.Id;
        Opening O() => Doc(vm).FindOpening(id) ?? opening;
        void Set(Func<Opening, Opening> change, string label) => vm.Commit(Doc(vm).ReplaceOpening(change(O())), label);
        var fields = new List<Field>
        {
            new LengthField("Width", () => O().Width, v => Set(o => o with { Width = Math.Clamp(v, 0.4, 4) }, "Set opening width"), 0.4, 4),
            new LengthField("Height", () => O().Height, v => Set(o => o with { Height = Math.Clamp(v, 0.3, 3) }, "Set opening height"), 0.3, 3),
        };
        if (opening.Kind == OpeningKind.Window)
        {
            fields.Add(new LengthField("Sill", () => O().Sill, v => Set(o => o with { Sill = Math.Clamp(v, 0, 2) }, "Set sill height"), 0.01, 2));
        }
        else
        {
            fields.Add(new ChoiceField("Head", ["Square", "Segmental arch", "Round arch"], () => Array.IndexOf(Heads, O().Head),
                i => Set(x => x with { Head = Heads[i] }, HeadLabels[i])));
        }
        fields.Add(new LengthField("From wall start", () => O().Offset - O().Width / 2, v => Set(o => o with { Offset = v + o.Width / 2 }, "Move opening"), 0.01, 50));
        var sections = new List<InspectorSection> { new("Size and position", fields) };
        if (opening.Kind == OpeningKind.Door)
        {
            sections.Add(new("Door", DoorFields()));
        }
        if (vm.Stage == Stage.Refine)
        {
            sections.Add(new("Finishes",
            [
                new MaterialField("Frames", () => Edits.FinishOf(Doc(vm), Scheme.FrameKey, Materials.DefaultFrame), v => vm.Commit(Edits.SetFinish(Doc(vm), Scheme.FrameKey, v), "Set frame finish"), [MaterialGroup.Metal, MaterialGroup.Wood]),
                new MaterialField("Doors", () => Edits.FinishOf(Doc(vm), Scheme.DoorKey, Materials.DefaultDoor), v => vm.Commit(Edits.SetFinish(Doc(vm), Scheme.DoorKey, v), "Set door finish"), [MaterialGroup.Wood, MaterialGroup.Metal]),
            ]));
        }
        sections.Add(new("", [new ActionsField([new InspectorAction($"Delete {opening.DisplayName.ToLowerInvariant()}", "", () => vm.DeleteSelectionCommand.Execute(null), true)])]));
        var wall = Doc(vm).FindWall(opening.WallId);
        // The door's type and hand decide which fields show, and the head the panel's title, so a change of any rebuilds the panel.
        var shape = (opening.Kind == OpeningKind.Door ? $":{opening.DoorType}:{DoorGeometry.HasHand(opening)}" : "") + $":{opening.Head}";
        return new InspectorContent($"opening:{id}:{vm.Stage}{shape}", opening.DisplayName, wall is null ? "" : $"In a {Units.Length(wall.Length)} wall", sections);

        List<Field> DoorFields()
        {
            var o = O();
            var fields = new List<Field>
            {
                new ChoiceField("Type", ["Hinged", "French pair", "Sliding", "Bifold"], () => Array.IndexOf(DoorTypes, O().DoorType),
                    i => Set(x => x with { DoorType = DoorTypes[i] }, DoorTypeLabels[i])),
            };
            var (flip, hand) = o.DoorType switch
            {
                DoorType.French => ("Opens to the other side", null),
                DoorType.Sliding => ("Runs on the other face", "Parks past the far jamb"),
                DoorType.Bifold => ("Folds to the other side", "Folds to the far jamb"),
                _ => ("Opens to the other side", (string?)"Hinge at the far jamb"),
            };
            fields.Add(new ToggleField(flip, () => O().SwingToNormalSide, v => Set(x => x with { SwingToNormalSide = v }, "Flip door side")));
            if (hand is not null && DoorGeometry.HasHand(o))
            {
                fields.Add(new ToggleField(hand, () => O().HingeAtEnd, v => Set(x => x with { HingeAtEnd = v }, "Flip door hand")));
            }
            return fields;
        }
    }

    private static readonly DoorType[] DoorTypes = [DoorType.Hinged, DoorType.French, DoorType.Sliding, DoorType.Bifold];
    private static readonly OpeningHead[] Heads = [OpeningHead.Square, OpeningHead.Segmental, OpeningHead.Round];
    private static readonly string[] HeadLabels = ["Make the head square", "Make it a segmental arch", "Make it a round arch"];
    private static readonly string[] DoorTypeLabels = ["Make it a hinged door", "Make it French doors", "Make it a sliding door", "Make it a bifold door"];

    private static InspectorContent ForRoom(EditorViewModel vm, RoomInfo room)
    {
        var id = room.Id;
        RoomInfo R() => Doc(vm).FindRoom(id) ?? room;
        RoomShape? Shape() => PlanModel.For(Doc(vm)).FindRoom(id);
        var fields = new List<Field>
        {
            new TextField("Name", () => R().Name, v => vm.Commit(Doc(vm).ReplaceRoom(R() with { Name = string.IsNullOrWhiteSpace(v) ? R().Name : v.Trim() }), "Rename room")),
            new LengthField("Ceiling height", () => R().CeilingHeight, v => vm.Commit(Doc(vm).ReplaceRoom(R() with { CeilingHeight = Math.Clamp(v, 2, 6) }), "Set ceiling height"), 2, 6),
            new ReadoutField("Floor area", () => Shape() is { } s ? Units.Area(s.FloorArea) : "—"),
            new ReadoutField("Perimeter", () => Shape() is { } s ? Units.Length(Polygon.Perimeter(s.Polygon)) : "—"),
        };
        var sections = new List<InspectorSection> { new("Room", fields) };

        // A rectangular room is parametric: its clear width and depth move one of its walls.
        var size = Parametric.MeasureRoom(Doc(vm), id);
        if (size is not null && vm.Stage is Stage.Construct or Stage.Study or Stage.Furnish)
        {
            double Measure(RoomAxis axis) => Parametric.MeasureRoom(Doc(vm), id) is { } s ? axis == RoomAxis.Width ? s.Width : s.Depth : 0;
            var shape = new List<Field>();
            foreach (var axis in new[] { RoomAxis.Width, RoomAxis.Depth })
            {
                var label = axis == RoomAxis.Width ? "Width" : "Depth";
                if ((axis == RoomAxis.Width ? size.WidthLock : size.DepthLock) is { } why)
                {
                    shape.Add(new ReadoutField(label, () => Units.Length(Measure(axis))));
                    shape.Add(new NoteField($"{why}: the {label.ToLowerInvariant()} stays as built."));
                }
                else
                {
                    shape.Add(new LengthField(label, () => Measure(axis), v => vm.ResizeRoom(id, axis, v), Parametric.MinRoomSize, 30));
                }
            }
            shape.Add(new NoteField("Clear sizes, wall face to wall face. The east or south wall moves, or the opposite one when it is structural; rooms along that wall stretch, and furniture against it goes with it."));
            sections.Add(new("Size", shape));
        }
        if (vm.Stage is Stage.Construct or Stage.Study)
        {
            sections.Add(new("Used for", [new UsesField("", () => "", () => R().Uses, v => vm.SetRoomUses(id, v))]));
        }
        if (vm.Stage is Stage.Refine or Stage.Furnish)
        {
            sections.Add(new("Finishes",
            [
                new MaterialField("Floor", () => Edits.FinishOf(Doc(vm), Scheme.RoomFloorKey(id), Materials.DefaultFloor), v => vm.Commit(Edits.SetFinish(Doc(vm), Scheme.RoomFloorKey(id), v), "Set floor finish"), [MaterialGroup.Flooring, MaterialGroup.Stone]),
                new MaterialField("Walls", () => Edits.FinishOf(Doc(vm), Scheme.RoomWallsKey(id), Materials.DefaultWalls), v => vm.Commit(Edits.SetFinish(Doc(vm), Scheme.RoomWallsKey(id), v), "Set wall finish"), [MaterialGroup.Walls]),
            ]));
        }
        sections.Add(new("", [new ActionsField([new InspectorAction("Delete room", "", () => vm.DeleteSelectionCommand.Execute(null), true)])]));
        return new InspectorContent($"room:{id}:{vm.Stage}:{size?.WidthLock is null}:{size?.DepthLock is null}:{size is null}", room.Name, "Room", sections);
    }

    private static InspectorContent ForItem(EditorViewModel vm, Item item)
    {
        var id = item.Id;
        var def = Furniture.Get(item.CatalogId);
        Item I() => Doc(vm).FindItem(id) ?? item;
        void Set(Func<Item, Item> change, string label) => vm.Commit(Doc(vm).ReplaceItem(change(I())), label);
        var size = new List<Field>
        {
            new LengthField("Width", () => I().Width, v => Set(i => i with { Width = Math.Clamp(v, 0.1, 8) }, $"Resize {def.Name}"), 0.1, 8),
            new LengthField("Depth", () => I().Depth, v => Set(i => i with { Depth = Math.Clamp(v, 0.02, 8) }, $"Resize {def.Name}"), 0.02, 8),
            new LengthField("Height", () => I().Height, v => Set(i => i with { Height = Math.Clamp(v, 0.005, 4) }, $"Resize {def.Name}"), 0.005, 4),
            new NumberField("Rotation", () => I().Rotation, v => Set(i => i with { Rotation = Snapper.NormalizeDegrees(v) }, $"Rotate {def.Name}"), "°", "0.#", -360, 360),
        };
        if (def.Placement is Placement.Wall or Placement.Surface)
        {
            size.Add(new LengthField(def.Placement == Placement.Wall ? "Mounted at" : "Sits at", () => I().Elevation, v => Set(i => i with { Elevation = Math.Clamp(v, 0, 3) }, $"Raise {def.Name}"), 0, 3));
        }
        var sections = new List<InspectorSection> { new("Size", size) };
        var finishes = def.Slots.Where(s => s.Editable).Select(s => (Field)new MaterialField(
            s.Label,
            () => Edits.FinishOf(Doc(vm), Scheme.ItemSlotKey(id, s.Name), s.DefaultMaterial),
            v => vm.Commit(Edits.SetFinish(Doc(vm), Scheme.ItemSlotKey(id, s.Name), v), $"Set {s.Label.ToLowerInvariant()}"),
            GroupsFor(s.DefaultMaterial))).ToList();
        if (finishes.Count > 0)
        {
            sections.Add(new($"Finishes · {Doc(vm).ActiveScheme.Name}", finishes));
        }
        if (def.IsLight)
        {
            sections.Add(new("Light", [new NoteField("Lamps follow the scheme's lighting: switch them on, warm them up or dim them in Refine.")]));
        }
        sections.Add(new("",
        [
            new ActionsField(
            [
                new InspectorAction("Rotate", "", () => vm.RotateSelectionCommand.Execute(null)),
                new InspectorAction("Duplicate", "", () => vm.DuplicateSelectionCommand.Execute(null)),
                new InspectorAction("Delete", "", () => vm.DeleteSelectionCommand.Execute(null), true),
            ]),
        ]));
        return new InspectorContent($"item:{id}:{Doc(vm).ActiveSchemeId}", def.Name, def.Category, sections);
    }

    private static IReadOnlyList<MaterialGroup> GroupsFor(string defaultMaterial) => Materials.Get(defaultMaterial).Group switch
    {
        MaterialGroup.Fabric => [MaterialGroup.Fabric],
        MaterialGroup.Wood or MaterialGroup.Metal => [MaterialGroup.Wood, MaterialGroup.Metal, MaterialGroup.Ceramic],
        MaterialGroup.Stone or MaterialGroup.Ceramic => [MaterialGroup.Stone, MaterialGroup.Ceramic, MaterialGroup.Wood],
        MaterialGroup.Flooring => [MaterialGroup.Flooring, MaterialGroup.Fabric],
        var g => [g],
    };

    private static InspectorContent ForScheme(EditorViewModel vm)
    {
        Atmosphere A() => Doc(vm).ActiveScheme.Atmosphere;
        void Preview(Func<Atmosphere, Atmosphere> change) => vm.Preview(Edits.SetAtmosphere(Doc(vm), change(A())));
        void Set(Func<Atmosphere, Atmosphere> change, string label) => vm.Commit(Edits.SetAtmosphere(Doc(vm), change(A())), label);

        var schemes = Doc(vm).Schemes;
        var scheme = new List<Field>
        {
            new ChoiceField("Active scheme", schemes.Select(s => s.Name).ToList(), () => Doc(vm).Schemes.IndexOf(Doc(vm).ActiveScheme), i => vm.ActivateScheme(Doc(vm).Schemes[i].Id)),
            new TextField("Name", () => Doc(vm).ActiveScheme.Name, v => vm.Commit(Doc(vm).WithScheme(Doc(vm).ActiveScheme with { Name = string.IsNullOrWhiteSpace(v) ? Doc(vm).ActiveScheme.Name : v.Trim() }), "Rename scheme")),
            new ActionsField(
            [
                new InspectorAction("New from this", "", () => vm.DuplicateSchemeCommand.Execute(null)),
                new InspectorAction("Delete", "", () =>
                {
                    var name = Doc(vm).ActiveScheme.Name;
                    vm.Commit(Edits.DeleteScheme(Doc(vm), Doc(vm).ActiveSchemeId), "Delete scheme");
                    vm.ShowToast($"Deleted {name}", "Undo", () => vm.UndoCommand.Execute(null));
                }, true),
            ]),
            new NoteField("Schemes share the layout. Each keeps its own finishes and light, so you can compare options side by side."),
        };
        var light = new List<Field>
        {
            new SliderField("Time of day", () => A().TimeOfDay, v => Preview(a => a with { TimeOfDay = v }), v => Set(a => a with { TimeOfDay = v }, "Set time of day"), 5, 21, 0.25,
                v => { var m = (int)Math.Round(v * 60); return $"{m / 60:00}:{m % 60:00}"; }),
            new ChoiceField("Sky", ["Clear", "Overcast"], () => (int)A().Sky, i => Set(a => a with { Sky = (SkyKind)i }, "Set sky")),
            new SliderField("North", () => A().NorthDegrees, v => Preview(a => a with { NorthDegrees = v }), v => Set(a => a with { NorthDegrees = v }, "Turn north"), 0, 359, 1, v => $"{v:0}°"),
        };
        var lamps = new List<Field>
        {
            new ToggleField("Lamps on", () => A().LampsOn, v => Set(a => a with { LampsOn = v }, v ? "Lamps on" : "Lamps off")),
            new SliderField("Warmth", () => A().LampWarmth, v => Preview(a => a with { LampWarmth = v }), v => Set(a => a with { LampWarmth = v }, "Set lamp warmth"), 0, 1, 0.05,
                v => $"{Math.Round((4000 - v * 1300) / 10) * 10:0} K"),
            new SliderField("Brightness", () => A().LampIntensity, v => Preview(a => a with { LampIntensity = v }), v => Set(a => a with { LampIntensity = v }, "Set lamp brightness"), 0.1, 2.5, 0.05, v => $"{v * 100:0}%"),
            new SliderField("Exposure", () => A().ExposureBias, v => Preview(a => a with { ExposureBias = v }), v => Set(a => a with { ExposureBias = v }, "Set exposure"), -2, 2, 0.1, v => $"{v:+0.0;−0.0;0.0} EV"),
        };
        var openings = new List<Field>
        {
            new MaterialField("Window frames", () => Edits.FinishOf(Doc(vm), Scheme.FrameKey, Materials.DefaultFrame), v => vm.Commit(Edits.SetFinish(Doc(vm), Scheme.FrameKey, v), "Set frame finish"), [MaterialGroup.Metal, MaterialGroup.Wood]),
            new MaterialField("Doors", () => Edits.FinishOf(Doc(vm), Scheme.DoorKey, Materials.DefaultDoor), v => vm.Commit(Edits.SetFinish(Doc(vm), Scheme.DoorKey, v), "Set door finish"), [MaterialGroup.Wood, MaterialGroup.Metal]),
        };
        var board = new List<Field> { new SampleBoardField(() => SampleBoard.For(Doc(vm))) };
        // The name and style are in the key: a rename or a style rebuilds the header and the scheme picker.
        var active = Doc(vm).ActiveScheme;
        return new InspectorContent($"scheme:{active.Id}:{schemes.Length}:{active.Name}:{active.Style}", active.Name, "Finish scheme",
            [new("Sample board", board), new("Scheme", scheme), new("Daylight", light), new("Lamps and exposure", lamps), new("Doors and windows", openings)]);
    }
}
