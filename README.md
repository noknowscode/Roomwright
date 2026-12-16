# Roomwright

- **Owner:** Matthew Mattei (@noknowscode)
- **Status:** in progress
- **What it is:** An interior design and space-planning prototype that pairs CAD precision with a playful build mode: draw the shell, study it against what the home has to do, test layouts, furnish, compare finishes and lighting, then render a path-traced image. Uno Platform, desktop and WebAssembly.

Paths and commands in this README are relative to this folder. The full spec is in [SPEC.md](SPEC.md).

## Try it

Requires the .NET 10 SDK. The Uno.Sdk version is pinned in `global.json` (7.0.22).

```bash
dotnet run --project Roomwright -f net10.0-desktop
```

The app opens on a sample apartment, "Loft on Clark". Your project autosaves to this device; **Construct → Start over → Load the sample apartment** brings the sample back.

WebAssembly needs the `wasm-tools` workload once:

```bash
dotnet workload install wasm-tools
```

```bash
dotnet run --project Roomwright -f net10.0-browserwasm
```

Then open the URL it prints (http://localhost:5000).

## The workflow

The stepper at the top walks through five stages. Keys 1–5 jump between them. Construct and Study open on the plan; Furnish and Refine open on the 3D view, drawn like a crafted technical figure: a long lens that reads as isometric, a dot grid, paper solids shaded in four tones by how they face the light, ink on every real edge, and seams, joints and screws on the surfaces they belong to. The plan draws the same parts from above, with anything hung above the cut (wall cabinets, a hood, ceiling lights) dashed. Each stage adds one layer of reality: Construct is the paper plan, Furnish shows the model in white clay so the layout reads first, and on the way into Refine the finishes sweep across the model from the side the sun comes from, then the light follows. Each stage remembers the last view you chose for it, and both views refit to the window until you move the camera yourself (Fit or Overview hands framing back).

1. **Construct.** Draw walls corner to corner (W) or drag a room as a rectangle (R). While drawing, type a length and press Enter (`3.4`, `340cm`, `11'6"`). The units button in the status bar shows every length in metres, centimetres, millimetres, feet and inches or inches; it is saved with the project and typed lengths accept any unit. Walls snap to the grid, to 15° angles and to alignment guides; hold Alt to turn snapping off. Add doors (D), windows (N) and passages (P) by hovering a wall; a door's Type in the inspector makes it hinged, a French pair, a sliding barn-style panel or bifold, and R flips its side and hand. Rooms are detected from closed walls, with area and ceiling height shown live. Place columns (K) and straight stairs (T; R turns them); a stair's "Goes" switch in the inspector sends it down to a basement through a well with a guard round it. A stair whose end stands against a wall is entered from the side: the guard stays open beside the head step, and Study asks for clear floor there. **Tidy → Fix walls** joins wall ends that miss by up to 25 cm, trims ends that run past a corner and merges walls drawn over each other, in one undo step; its caption says what it would fix, and hovering it rings those spots on the plan. Mark walls load-bearing in the inspector. A rectangular room's width and depth are inspector fields: the wall moves, the rooms on both sides stretch, a load-bearing wall stays put, and furniture against the moving wall goes with it. Drag a section line across the plan (X) to cut the model.
2. **Study.** Set the brief on the left (people, bedrooms, dining seats, desks, storage run, step-free) and tick what each room is for. The plan draws a planner's markup over the shell: the route from the front door to every room, the clearance each piece needs in front of it, pinch points as red dimension strings, and 1500 mm turning circles. The layer bar (Routes, Clearances, Access, Areas) shows and hides each part. On the right, **Checks** lists what to fix and what to review, each with its figure; click one to find it on the plan. **Test fits** generates other furniture layouts for the same shell, scores them on issues, free floor and route length, previews one on hover and applies it with "Use this layout" (one undo step).
3. **Furnish.** Drag pieces from the library onto the plan or the 3D view. Kitchen & bath has plain counters in five widths (60, 90, 120, 180 and 240 cm) beside the sink & stove counter, a sink counter with no hob, an island with a cooktop or a sink, an oven tower (wall oven under a microwave), a pantry, and diagonal corner versions of both, whose faces cut the corner so the runs on both walls meet their ends. The common appliances sit beside them: a dishwasher that clicks into a run, a freestanding range, a hood, an over-the-range microwave, a washer and a dryer. Seating has counter stools that tuck under an island's overhang. Study flags a kitchen that has counters and no sink, or a sink and no cooktop (a range counts); counters that meet at a corner don't count as blocking each other's aisle. Pieces against a wall snap into the corner, against the end of the last piece and against the front of the run on the next wall, so counters click into an L; resizing stops at those joints and otherwise steps in 15 cm cabinet modules (3 in in imperial). The **Pieces** chip in the status bar turns neighbour snapping off. Selected pieces get an outline and a context bar: rotate (R), duplicate (Ctrl+D), delete (Del), nudge with the arrow keys (Shift for 10 cm steps). Drag the handles to resize: in the 3D view a selected piece, door or window shows its width in an accent pill and its height in a white one; drag a round width handle or the height pill (Alt for 1 mm steps, Esc cancels).
4. **Refine.** Sunlight comes in through your windows and lies on the floors. Over the model floats a sun-path diagram, the solar study architects draw: drag the brass sun along its arc (Shift for 15-minute steps, Esc cancels) and the patches move with the hours. The inspector opens on the scheme's **sample board**: every finish in use, keyed like a finish schedule (FL floors, WL walls, FB fabrics, WD woods…). Hover a sample to find it in the model, click it to paint with it. Pick a material and click a floor, wall or piece of furniture (Paint, B), or use the inspector. Set the time of day, the sky, the lamps and the exposure. Schemes keep their own finishes and light on the same layout: switch between A and B to compare them, or start a new one from the current scheme. **Style** in the scheme bar dresses the scheme in an interior style (Scandinavian, Japandi, Mid-century Modern, Coastal or Modern Farmhouse): floors and walls by room use, and every piece's wood, fabric, stone and metal, including pieces added later. Finishes you pick afterwards stay on top, and picking the style again clears them.
5. **Render.** Frame the shot in the 3D view (the guide shows the image edges) or pick a saved viewpoint. Choose an aspect and a quality, then Render (Ctrl+Enter). The progress bar shows the pass, elapsed time and time left over a live noisy preview. "Stop and keep passes" ends early and keeps what was traced. Results collect in a strip: compare two with a wipe, view the image before denoising, export a PNG, or remove one (with undo). Esc goes back to the camera.

The 3D view's camera bar has four ways to look:

- **Overview** and **Eye level** frame the model or stand in a room.
- **Walk** (G) puts you in the plan at 1.6 m. W A S D or the arrow keys move and turn at walking pace, a drag looks around, the wheel steps, and a double-click walks the route there. Walls and furniture stop you; doorways let you through. G or Esc stops.
- **Section** shows the section line's cut square-on: cut walls and the slab in solid black, everything beyond in the drawing's tones and ink, and level marks for the floor, sills, heads and ceiling. Orbit it for a cut-away view; **Whole model** goes back to the view you had before, as does removing or undoing the line. From the plan, View section opens a split view.

Undo and redo (Ctrl+Z, Ctrl+Y) cover every edit. The header shows the save status.

## What is real and what is simulated

| Part | Status |
|---|---|
| Plan geometry, room detection, snapping, measurements, undo, autosave | Real |
| Render | Real: a CPU path tracer with sun, sky through the windows and lamps, soft shadows, bounce light, glossy metals and glass, then a denoiser and ACES tone mapping |
| 3D view | A fast preview. Its ambient occlusion is simulated: analytic contact shadows and wall-base shading, not traced. The Render stage does the real lighting |
| Sunlight in Refine | Simulated: each window's opening is projected along the true sun direction and clipped to the floor of the room it opens into, mullions included. Furniture doesn't block it and it never lands on walls; the Render stage traces the real light |
| Study checks | Real measurements on a 5 cm floor grid: an exact distance transform for clear widths, routes through doorways, turning circles. The thresholds are simplified from published standards (ADA, NKBA, the UK space standard); they're a study aid, not a code review |
| Test fits | Real: a seeded search that rearranges the movable furniture in the shell you drew and keeps the layouts that score best. It doesn't move walls, fitted kitchens or plumbed fittings |
| Section and walk | Real: the section clips the preview mesh against the cut plane; walking uses the same floor grid as the checks |
| Sun-path diagram | Bearings and times are true to the sky model; the dome is drawn 1.4× taller than a hemisphere so the arc reads from the blueprint angle |
| Furniture and joinery | Simulated: parametric pieces built from boxes, cylinders and spheres the way the real thing is made, from 40 to several hundred parts (legs on glides, carcasses with fronts and a 3 mm reveal, pulls, piping, skirting, window sashes, panelled doors, balustrades). Seams, screws and small hardware are drawn by the 3D view and the plan only; renders show the solids |
| Materials | Simulated: procedural textures (planks, tiles, weaves, marble) generated in code |
| Sky | Simulated: an analytic sun and sky model in place of a captured HDR environment |

The app states the same in **Settings → About this prototype** and in the Render panel.

## Render times

Measured with the sample apartment on a 4-core machine (three tracer threads):

| Quality | Size (3:2) | Passes | Time |
|---|---|---|---|
| Draft | 640 × 427 | 12 | about 5 s |
| Standard | 960 × 640 | 32 | about 25 s |
| High | 1440 × 960 | 64 | about 3 min |

In the browser the tracer runs on one interpreted thread: a Draft takes about 10 minutes, so the browser starts at Draft. Each quality tile shows an estimate that recalibrates after every render.

## Project layout

```text
Roomwright/          Uno app: shell, canvases (plan, 3D preview, render result), panels, view models
Roomwright.Core/     pure .NET: model, plan analysis, catalog, scene building, path tracer, denoiser
Roomwright.Tests/    NUnit tests for Core, no UI head needed
```

`Roomwright.Core` always builds optimized (`<Optimize>true</Optimize>`): the path tracer runs about 6x slower without it. The app stays a normal Debug build, which Hot Reload and Studio need.

## Tests

```bash
dotnet test Roomwright.Tests
```

The analysis tests pin the floor grid, the distance transform, routes, turning circles, every check on small hand-built plans and on the sample, the test-fit generator's guarantees, parametric room edits, the section clip and walking. The render tests check determinism, daylight against night, lamp light, colour reaching the image, denoiser brightness and cancellation. The catalogue and fabric tests check every piece's part count at default, half and double size, that every seam and screw lies on its solid within 1.5 mm, that no solid is inside out, and that small hardware stays out of the tracer. `RenderTests.Benchmark` is explicit: run it by name to time each preset; set `ROOMWRIGHT_RENDER_OUT` to a folder to also write the images.

## Environment variables

| Variable | Effect |
|---|---|
| `ROOMWRIGHT_RENDER_THREADS` | Number of tracer threads (default: processor count minus one) |
| `ROOMWRIGHT_X11_BACKEND` | Forces an X11 rendering backend, e.g. `Software` |
| `ROOMWRIGHT_NO_STUDIO` | Debug builds skip the Studio connection (headless runs) |
| `ROOMWRIGHT_FRAME_LOG` | The 3D view prints its mean paint time and the faces and marks drawn every 30 frames |

On a headless X server (Xvfb), the GPU backends present a frame only after input, so render progress looks frozen in screenshots. Run with `ROOMWRIGHT_X11_BACKEND=Software` there.

## Known limitations

- Switching the system theme while the app runs leaves some panels on the old theme until the next launch. Light and dark both render correctly at startup.
- One storey only: a stair leads up through the ceiling or down through a well in the floor, and nothing models the floor above or below. No sloped ceilings.
- Test fits arrange furniture inside the walls you drew; they don't try other partitions, and they know only a piece's own companions (chairs at a table, nightstands at a bed), not which rooms should sit together.
- In the browser, generating test fits holds the page until it finishes; on desktop it runs in the background.
- The section line places a plane: the cut runs across the whole model, not only the length of the line.
- The 3D view's ambient occlusion darkens wall bases and the ground under furniture only; pieces don't shade each other.
- The 3D view sorts faces back to front (a painter's algorithm, with plane tests near walls), so at a few camera angles a small part can draw over one just in front of it. Renders are traced and always correct.
- The 3D camera keeps its framing when the window shrinks, so the model can be cropped until you press Fit.
- The 3D view resizes width and height only; depth and rotation are set in the plan or the inspector.
- On Linux without a session bus (no desktop portal), Export PNG saves to `Pictures/Roomwright` instead of opening a save dialog; the toast shows the path.
