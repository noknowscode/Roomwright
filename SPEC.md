# Roomwright — Spec

An interior design workbench: construct rooms with CAD precision, furnish them with the directness of a build-mode game, explore finishes and daylight, then render the result with a physically based path tracer. One window, one workflow: **Construct → Furnish → Refine → Render**.

Subject, audience, job: a homeowner or junior interior designer laying out one apartment. The surface's single job is to turn a plan into a believable picture without losing the plan's precision.

## Architecture Brief

### Targets and SDK

| Item | Value |
|---|---|
| Uno.Sdk | 7.0.22 (`global.json`), latest stable on NuGet 2026-12-08, same as `samples-staging/reticle-lab` |
| TFMs | `net10.0-desktop` (primary: Windows, macOS, Linux X11), `net10.0-browserwasm` (secondary) |
| UnoFeatures | `Material; Toolkit; Mvvm; Skia; SkiaRenderer` |
| Theme | Material via `MaterialToolkitTheme`, palette in `Styles/ColorPaletteOverride.xaml`, fonts via `FontOverrideDictionary` |

### Presentation pattern

Decision: MVVM (`CommunityToolkit.Mvvm`), one page.
Reason: the editor is a single-page tool whose state is an immutable document plus imperative tool state driven by pointer gestures at frame rate. The scaffolding rule reserves MVVM for exactly this shape; MVUX feeds add nothing for synchronous, gesture-driven state.
Tradeoff: no FeedView states for free. The only async surfaces (load/save, rendering) carry explicit status properties instead.

Decision: no Navigation Extensions, no DI host.
Reason: one route. Stages are modes of the same page, and the canvases must keep their camera, selection and caches across stage changes.
Tradeoff: if a second page appears (project gallery), adopt Navigation Extensions then rather than retrofit a manual frame.

### Layering

```text
Roomwright.Core/                 pure .NET class library, no Uno or Skia types; always built with Optimize=true
│  ├─ Geometry/     Vec2, Vec3, polygon math
│  ├─ Model/        Project, Wall, Opening, Item, RoomInfo, Scheme, Atmosphere, Viewpoint (immutable records)
│  ├─ Plan/         wall-graph normalization (splits, merges), room detection, wall footprints, snapping engine
│  ├─ Editing/      History (snapshot undo/redo with labels)
│  ├─ Catalog/      furniture definitions (parametric part builders), material library (procedural textures)
│  ├─ Scene/        Project + Scheme → render primitives (prisms, spheres, flat polygons, lights, window portals), BVH, cutaway
│  ├─ Rendering/    camera, path tracer, denoiser, tone mapping, RenderJob (threads, progress, cancel)
│  └─ Persistence/  JSON (System.Text.Json source generation, trim-safe on WASM)
Roomwright/                      Uno single project, references Roomwright.Core
├─ Presentation/  EditorViewModel, RenderViewModel, inspector field models
├─ Canvas/        PlanView (2D), ModelView (3D preview), RenderView (result + compare wipe), thumbnails, CanvasTheme
├─ Views/         panels built in code: inspector, library, render panel, stage stepper
├─ Services/      ProjectStore (autosave to LocalFolder), ImageExport
└─ Styles/        ColorPaletteOverride, fonts override, MotionTokens, app styles
Roomwright.Tests/ NUnit, references Roomwright.Core; runs without launching the app
```

### State model

- `Project` is an immutable record. Every edit produces a new `Project`; the history stores snapshots (structural sharing through `ImmutableArray`), so undo/redo is exact and cheap.
- Gestures write a **preview** document (not in history) on every pointer move and **commit** once on release with a label ("Move Sofa"). Undo never sees half a drag.
- Derived geometry (normalized wall graph, room polygons, wall footprints, scene primitives, preview mesh) is computed from a `Project` instance and cached by reference (`ConditionalWeakTable`).
- Rooms are detected, not drawn: closed wall loops become rooms through planar face enumeration. `RoomInfo` (name, identity) persists across edits by matching a stored interior anchor point.
- Finishes live in a **Scheme** (finish map + atmosphere). The layout is shared; schemes A/B/C differ only in finishes and light, which is what "compare alternatives while preserving the layout" means here.

### Data flow

```text
Pointer / keys ─► Tool (PlanInteraction / ViewInteraction) ─► EditorViewModel.Preview(doc) ─► canvases invalidate
                                                       └────► EditorViewModel.Commit(doc, label) ─► History ─► ProjectStore (debounced autosave)
Property panel field ─► EditorViewModel.Commit(doc with value, label)
Render button ─► RenderViewModel ─► RenderJob ─► Cutaway.SceneFor(Project, pose) ─► PathTracer passes on tracer threads ─► Denoiser ─► ToneMap ─► RenderView
```

### Rendering

- **Plan (2D)**: `SKCanvasElement`, vector drawing of poché walls, door swings, window glazing lines, room labels, furniture symbols generated from the same 3D part definitions, dimensions and guides.
- **3D preview**: `SKCanvasElement`, CPU projection with painter's sort over subdivided faces, flat Lambert shading, hairline edges, contact shadows, cutaway walls. No GPU 3D API is needed, so it runs identically on every Skia head.
- **Final render**: CPU path tracer in Core. Primitives: convex prisms (walls, furniture), spheres, flat polygons (floors, ceilings). BVH, next-event estimation to the sun, to lamps and to exterior window/door openings used as sky portals; soft shadows from the sun's angular radius; Fresnel-weighted glossy coats and metals for reflections; procedural albedo textures; edge-aware à-trous denoiser on albedo-demodulated radiance; ACES tone mapping. Desktop traces on dedicated threads (processor count minus one, below-normal priority) that claim rows of each pass; WASM runs single-threaded in yielded chunks.
- **Presets** (long edge, passes, bounces): Draft 640 px, 12, 3; Standard 960 px, 32, 4; High 1440 px, 64, 5. The image follows the chosen aspect (3:2, 16:9, 4:5, 1:1); the 3D view draws the matching frame guide and the render uses exactly that framing.

### Platform constraints and fallbacks

| Capability | Desktop | WASM | Where |
|---|---|---|---|
| `SKCanvasElement` | yes | yes (SkiaRenderer) | `Canvas/` |
| Parallel path tracing | dedicated tracer threads | sequential, yields every ~30 ms; about 40x slower, Draft by default | `Roomwright.Core/Rendering/RenderJob` checks `OperatingSystem.IsBrowser()` |
| Autosave | `ApplicationData.LocalFolder` file | same API (IndexedDB-backed) | `Services/ProjectStore` |
| PNG export | `FileSavePicker`; Linux without a session bus saves to `Pictures/Roomwright` | `FileSavePicker` (browser download) | `Services/ImageExport` |
| Window size | opens at 1440×900 | the tab's size | `App.OnLaunched` |

### Errors and logging

- Load failure (corrupt JSON): keep the file, start from the sample, show a toast "Couldn't open the saved project — started from the sample. Your file is kept as roomwright.project.bak.json".
- Save failure: status chip turns to "Not saved — Retry"; the document stays in memory.
- Render cancel keeps the completed passes and denoises them; cancel before the first pass says nothing was traced. A failure shows the message and Retry.
- Logs: failures only (unhandled exceptions, render and export failures) to stderr; no document contents.

### Testing and validation

- Unit tests (Core): polygon math, wall splitting at T-junctions and crossings, room detection (rectangle, L-shape, two rooms sharing a wall, dangling wall), room identity across edits, opening reassignment on split, snapping priorities, history (preview vs commit, undo/redo, redo cleared by new commit), JSON round-trip, scene builder (portals only for exterior openings), path tracer sanity (lit room brighter than unlit; deterministic with fixed seed; geometry preserved: a red sofa pixel is red).
- Runtime: Xvfb + screenshots of each stage at 1440×900 and 1024×768, keyboard and pointer driven through `xdotool`.
- App MCP is not available in this cloud session; the visual-tree comparison runs in a session rooted in the project (Unresolved).

### Capability inventory

| Capability | Status | Choice |
|---|---|---|
| Connected wall drawing, exact lengths, ceiling heights | implemented | plan tools + typed length + property panel |
| Doors and windows | implemented | wall-attached openings, drag along wall |
| Snapping, alignment guides, live measurements | implemented | Core snapping engine, Skia overlay |
| Synchronized 2D and 3D | implemented | one document, split view |
| Furniture library, drag-and-drop, rotate, duplicate, resize | implemented | 28 parametric items |
| Materials and finishes | implemented | procedural textures (simulated, not scanned PBR) |
| Lighting and daylight | implemented | time of day, sky, lamps, exposure |
| Compare alternatives | implemented | schemes A/B/C + render wipe compare |
| High-fidelity render | implemented | CPU path tracer (real, not simulated) |
| Product-accurate furniture models | substituted | procedural box assemblies, labelled as placeholders |
| Measured materials (BRDF scans, textures) | substituted | procedural albedo + roughness |
| Physical sky model | substituted | analytic gradient sky with sun glow |
| Multi-storey, stairs, sloped ceilings | omitted | single storey, flat ceilings |
| Cloud sync, collaboration | omitted | local autosave only |

## Design Brief

### Direction: "the drawing set"

Borrowed world: an architect's drawing set and a designer's sample board. Rules taken from it: **dimension strings** (thin lines with 45° tick marks and set-in figures) and the **title block** (the ruled box in a sheet's corner naming project, sheet and scale). The category splits between playful consumer planners (bright, rounded, toy-like) and dark, dense pro CAD; Roomwright reads as neither: warm paper, graphite ink, one ink-blue accent, technical lettering for every number.

Signature: **the dimension string**. It is the stage stepper (Construct |—|—| Render as one ruled string with ticks), every live measurement, the clearance callouts when placing furniture, the scale bar, and the render progress bar (a dimension line filling tick by tick). At 24 px it reads as a tick-marked line; at full bleed it is the measurement overlay on the plan.

### Palette → Material roles (the only colours the app defines)

| Name | Light | Dark | Role |
|---|---|---|---|
| Vellum (canvas) | `#F2F0EB` | `#151719` | Background |
| Sheet (panels) | `#FAF9F6` | `#1C1F22` | Surface |
| Tracing (wells) | `#E8E5DE` | `#262A2E` | SurfaceVariant |
| Graphite (ink) | `#1D2023` | `#E6E3DD` | OnSurface / OnBackground |
| Pencil (quiet ink) | `#5D6166` | `#A3A7AC` | OnSurfaceVariant |
| Drafting ink (accent) | `#2E4BB8` | `#9DB0FF` | Primary |
| Ink wash | `#DCE2F7` | `#26345F` | PrimaryContainer |
| Brass (light, sun) | `#8A6A2C` | `#E1C17E` | Tertiary |
| Redline (conflicts) | `#B3361F` | `#FFB4A3` | Error |
| Rule lines | `#CBC6BC` / `#DEDAD2` | `#41464B` / `#2F3337` | Outline / OutlineVariant |

Secondary rides a neutral warm grey (`#5E5A52`) for chips. Canvas drawing reads these roles at draw time (`CanvasTheme`) and redraws on theme change. Material albedos are data, not UI colour.

Status cues never rely on colour alone: conflicts add a dashed outline and a label ("Overlaps wall"); save state has icon + text; selection has handles + outline weight.

### Type

| Role | Face | Use |
|---|---|---|
| UI | Schibsted Grotesk Regular / Medium / SemiBold | all controls (Material `FontOverrideDictionary`) |
| Technical lettering | Azeret Mono Regular / Medium | every number: dimensions, coordinates, progress, sizes |
| Display (one moment) | Instrument Serif Regular | the render stage title and the empty-canvas invitation |

Closed ramp: Display 40, Title 16/22 SemiBold, Label 13/18 Medium, Body 13/20 Regular, Caption 11/14 Regular, Mono 12/16. Fonts reused from `samples-staging/horizontal-calendar` and `samples-staging/meridian` (OFL; licences copied alongside), files renamed with underscores.

### Layout archetype: the drafting table

```text
Wide (≥ 1080)
┌─────────────────────────────────────────────────────────────────────────────────────┐
│ ▣ Roomwright  Loft on Clark ▾  ✓ Saved    |—1 Construct—|—2 Furnish—|—3 Refine—|—4 Render—|   ↶ ↷  [2D|Split|3D] │
├────┬──────────────┬──────────────────────────────────────────────┬───────────────┤
│ ▸  │ LIBRARY      │                                              │ PROPERTIES    │
│ ▭  │ search       │              CANVAS  (anchor, uncontained,   │ contextual    │
│ ◰  │ ▢ ▢ ▢        │               full-bleed, ≥ 60% of area)     │ to selection  │
│ ⌂  │ ▢ ▢ ▢        │        [contextual toolbar at selection]     │ or stage      │
│ ⊞  │              │                       [ toast ]              │               │
├────┴──────────────┴──────────────────────────────────────────────┴───────────────┤
│ X 3.420  Z 1.100 m │ ▣Grid ▣Walls ▣Angles ▣Guides │ hint text …    │ TITLE BLOCK: A-101 · 1:50 · Scheme A │
└─────────────────────────────────────────────────────────────────────────────────────┘
Narrow (< 1080): library collapses to a toggle; < 800: properties become a toggled overlay sheet.
```

- The canvas is the anchor: no card, no border, it sits on Vellum edge to edge between the rails.
- Panels are Sheet surfaces separated by hairline rules, not cards.
- One filled primary action per stage (Render stage: "Render").

### Tokens

- Spacing / radius: Uno.Themes `Space*` / `Radius*` (Radius100 for controls, Radius200 for tiles). Dense tool: 4/8/12/16 rhythm.
- Motion: `Styles/MotionTokens.xaml` from `xaml-design-polish` (EaseSmooth, EaseInOut, EaseHover, EaseExit; 150/200/280 ms).
- Depth: panels flat; floating toolbar and toasts get the house ring + contact + ambient stack.

## Interaction Brief

### Flows

1. **First launch** → sample project "Loft on Clark" opens in Construct, 2D, fitted to view. A one-line hint names the next action.
2. **Construct**: Wall tool (W) → click start → click corners (live length + angle; type digits for an exact length, Enter) → click the start point to close (room appears with name and area) or Enter/double-click to end the chain, Esc cancels the current segment only. Room tool (R) drags a rectangle of four walls. Door (D) / Window (N) hover a wall to preview, click to place; drag along the wall afterwards. Select a wall to edit length, thickness, height; select a room to name it and set its ceiling height.
3. **Furnish**: library tile → drag onto plan or 3D (ghost follows, snaps flush to walls and rotates to face the room, aligns with neighbours, shows clearances) or click a tile then click to place (Shift keeps placing). Selected item: contextual toolbar (Rotate 90°, Duplicate, Delete), corner handles resize parametrically, rotation handle with 15° snap, arrows nudge 1 cm (Shift 10 cm).
4. **Refine**: pick a scheme (A/B/C, duplicate, rename). Paint tool (P) + material tile → click a floor, a room's walls or an item's surface; or set finishes from the property panel. Atmosphere: time of day, sky (clear/overcast), north, lamps on/off and warmth, exposure. Switching schemes keeps the camera.
5. **Render**: compose the shot in the 3D view (viewpoints: Overview, Eye level, saved), choose quality (Draft / Standard / High), Render. Passes stream in with a dimension-string progress, elapsed time and estimate; Cancel keeps the last pass. Results collect in a strip; pick two to compare with a wipe; Export PNG.

### Input

| Input | Action |
|---|---|
| V / W / R / D / N / P | Select / Wall / Room / Door / Window / Paint |
| 1–4 | Stage |
| Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z | Undo / Redo |
| Ctrl+D, Delete, R (item) | Duplicate, delete, rotate 90° |
| Arrows | Nudge selection |
| Space-drag, middle-drag, right-drag | Pan (2D) / pan (3D) |
| Wheel | Zoom about cursor; in 3D, dolly |
| Left-drag on empty 3D space | Orbit |
| F | Frame all |
| Esc | Cancel gesture → clear selection → back to Select tool |
| Shift while drawing | Constrain to 45° |
| Alt while dragging | Disable snapping |

### States

- Empty project: canvas invitation in display type ("Draw a room to begin") with two buttons: Room template, Draw walls.
- Furnish with no rooms: library usable; hint "Furniture snaps to walls once you've built a room".
- Save: Saved (check + "Saved"), Saving ("Saving…"), Unsaved (dot + "Unsaved changes"), Failed (warning + "Not saved — Retry").
- Render: Idle (estimate for the chosen quality), Preparing scene, Tracing (pass n of N, %, elapsed, remaining), Denoising, Done (time), Cancelled (passes kept), Failed (message + Retry).
- Placement feedback: valid (ink ghost), snapped to wall (wall highlighted + tick), conflict (redline dashed + label), dropped (settle scale 1.03 → 1 over 200 ms).

### Motion

- Camera transitions (preset changes, frame all, stage switches that change view): 520 ms, EaseInOut, interpolating target, distance, yaw, pitch. Reduced motion: jump.
- Panel content swaps: fade + 8 px rise, 200 ms EaseSmooth. Toasts: rise 12 px, 280 ms in, 150 ms out on EaseExit.
- Press: scale 0.98, 150 ms. Snap catch: tick mark flashes (opacity 1 → 0.4, 150 ms).
- Animations only run while active (no held `CompositionTarget.Rendering`). In-app "Reduce motion" toggle, because `AnimationsEnabled` is hard-coded on Skia desktop.

### Accessibility

- Every toolbar button has `AutomationProperties.Name` and a tooltip with its shortcut.
- Canvas is focusable; all canvas actions have keyboard paths (tools, nudge, rotate, delete, undo).
- Contrast: Graphite on Vellum 14.9:1; Drafting ink on Sheet 7.4:1; Pencil on Sheet 5.9:1.

### Runtime verification

1. Build desktop + wasm, 0 warnings in app code; `dotnet test`.
2. Launch under Xvfb at 1440×900: screenshot each stage with the sample project.
3. Drive: draw a wall chain with a typed length, undo/redo, place a sofa by drag, rotate, switch scheme, render Draft to completion, compare.
4. 1024×768 screenshot for the narrow band.

## Spec Graph Brief

```text
Shell: MainPage (single route, no Navigation Extensions)
├─ TopBar          ← EditorViewModel {ProjectName, SaveState, Stage, ViewMode, CanUndo, CanRedo}
│  ├─ StageString  ⇒ EditorViewModel.Stage (custom DimensionStepper)
│  └─ Undo/Redo    ⇒ History
├─ ToolRail        ← Stage → available tools   ⇒ EditorViewModel.Tool
├─ LibraryPanel    ← Stage → Catalog | Openings & templates | Materials
├─ Workspace
│  ├─ PlanCanvas   ← Document, Selection, Tool, SnapSettings   ⇒ Preview / Commit
│  ├─ ViewCanvas   ← Document, Scheme, Camera                  ⇒ Preview / Commit, Camera
│  ├─ RenderCanvas ← RenderViewModel {Image, CompareImage, Wipe}
│  ├─ ContextToolbar ← Selection screen bounds
│  └─ ToastHost    ← EditorViewModel.Toasts
├─ PropertiesPanel ← Selection | Stage defaults
└─ StatusBar       ← Cursor, SnapSettings (⇒), Hint, TitleBlock
```

```text
App.xaml @App
├─ ColorPaletteOverride   (only colours)
├─ MaterialFontsOverride  Schibsted Grotesk / Azeret Mono / Instrument Serif
├─ MotionTokens           EaseSmooth · EaseInOut · EaseHover · EaseExit · 150/200/280 ms
└─ AppStyles              rail buttons, panel headers, mono text, tiles (BasedOn Material)
```

| Check | Result | Note |
|---|---|---|
| Registration / regions | n/a | single page |
| Sources | PASS | every bound node exists on EditorViewModel / RenderViewModel |
| Single writer | PASS | Document written only through Preview/Commit; Stage, Tool, ViewMode only by their commands |
| FeedView states | n/a | no feeds; render and save states are explicit enums with UI for each |
| Color cue | PASS | conflict, save and selection states carry a second cue |
| Motion | PASS | each animation names duration, easing, reduced-motion fallback |
| Type assets | PASS (pending runtime) | underscore filenames; verify family names at runtime |
| Capabilities | PASS | substituted/omitted rows repeated below |

## Implementation Plan

1. Scaffold (done), fonts, palette, tokens; build desktop + wasm; Xvfb screenshot harness.
2. Core: geometry, model, wall graph + rooms, snapping, history, persistence, sample project. Tests.
3. Shell XAML + EditorViewModel; plan canvas with Construct tools.
4. Catalog + Furnish tools; thumbnails; property panels.
5. 3D preview canvas; split view; camera transitions; 3D drag.
6. Materials, schemes, atmosphere; Paint tool.
7. Path tracer + denoiser + render composer, progress, compare, export.
8. Polish pass (states, motion, hints), README, screenshots.

## Quality Gates

| Phase | Gate (skill) | Done when |
|---|---|---|
| Every step | Build + tests | 0 warnings in app code, tests green |
| Core rules | Unit tests | wall graph, rooms, history, snapping, serialization, renderer sanity covered |
| UI steps | `uno-verify` (Xvfb substitute here) | each stage screenshotted and driven |
| Render / save surfaces | `uno-component-states` | idle/progress/done/cancel/error visible |
| Feature-complete | `uno-break-it`, `gold-standard-pass`, `uno-audit` | run in a rooted Windows session; not run here (see Unresolved) |
| "Done" claim | `uno-completeness-audit` | not claimed in this session; README status stays "in progress" |

## Risks

- Keyboard delivery on Uno Skia: key events go nowhere while no element has focus. Resolved: the page hands focus back to the canvas in use after a press clears it and when a view collapses.
- Painter's sort artifacts in the 3D preview — mitigated by face subdivision; the final render is exact.
- Path tracer speed on WASM (interpreter) — Draft quality is the default there.
- Material `TextBox` is 56 px tall; property fields use a compact derived style.

## Unresolved Questions

- Placed under `projects/` as a prototype; move to `samples-staging/` if it should become a public sample.
- Substituted: furniture models are procedural placeholders, materials are procedural, the sky is analytic. Acceptable for the prototype?
- Omitted: multi-storey, stairs, sloped ceilings, cloud sync.
- App MCP visual-tree verification, `uno-break-it`, `gold-standard-pass` and `uno-audit` need a session rooted in the project on Windows.
- WASM rendering is single-threaded and interpreted (Draft about 10 min, scene preparation about 40 s); WASM threading or AOT would speed it up but changes the build.
- Live theme switching: panels built in code resolve their brushes once, so a system theme change while the app runs leaves them on the old theme until relaunch. Both themes are correct at startup.
- Headless verification: under Xvfb the GPU backends present frames only after input; runs use `ROOMWRIGHT_X11_BACKEND=Software`. Live render progress has not been watched on a Windows desktop yet.

---

# Addendum: the blueprint model view (Furnish, Refine)

Request: make the building stages read as "ambient occlusion meets CAD blueprint". The reference shows these elements:

- A parallel-projected model on a dot-grid ground.
- Matte walls with soft contact darkening, light top faces and white edge highlights, and no dark outlines.
- The selected object as translucent blue with crisp front edges, dashed hidden edges and dashed door swings.
- A blue width dimension with a filled pill and a grey height dimension with a white pill.
- White circular handles, filled blue while active.

## Architecture Brief

- **Scope**: the 3D view (`ModelView` + `ModelPainter`) only. Core, the plan canvas and the Render stage keep their behaviour. Construct keeps the current shaded look.
- **Style switch**: `ModelFrame.Style` (`Shaded` | `Blueprint`), set by the page from the stage. The painter branches per face: there is one painter and one mesh.
- **Lens**:
  - Blueprint stages use a long lens (2° vertical field) far from the target. That is an isometric-looking parallel projection, made with the existing pinhole `Camera`.
  - Decision: long lens instead of an orthographic camera mode.
  - Reason: picking rays, cutaway, painter's sort and the render camera keep working unchanged, and the switch to Render becomes a dolly zoom.
  - Tradeoff: about 3% foreshortening across a 10 m model, so lines are nearly parallel, not exactly.
- **Lens-aware camera maths** live in `ModelView`:
  - Zoom, pan and fit work on the framing height (`2·d·tan(fov/2)`), so they behave the same at 2° and 45°.
  - `AnimateTo` interpolates the framing height and the field of view, and derives the distance.
- **Ambient occlusion**:
  - Decision: analytic contact AO drawn per frame. It has three parts: floor bands along wall bases, a height falloff on vertical faces near the floor, and a two-layer blurred footprint under furniture.
  - Reason: every drag and preview builds a new scene and the browser has one thread. A ray-cast bake would need per-face caching to stay interactive.
  - Tradeoff: there is no occlusion from arbitrary geometry (inside shelves, under overhangs) beyond the footprint shadow.
- **Gizmo**:
  - `ModelGizmo` computes world-space dimension lines and handles for the selected item or opening from the current (preview) document and camera eye. The painter projects and draws them; the view projects the same points to hit-test handles.
  - Gestures are width (items and openings) and height (items and openings). They use `Preview` while dragging, then a single `Commit` with an undo label, and Esc cancels.
- **Default view per stage**: `EditorViewModel` remembers the view mode per stage. The defaults are Construct → Plan, Furnish/Refine/Render → 3D. This is view state only, not saved.
- **Validation**:
  - Unit tests are unchanged (Core untouched).
  - Xvfb screenshots cover Furnish and Refine in light and dark, a selected item and door, a handle drag with undo, the Esc cancel, the Render dolly zoom and 1024 × 768.
  - A WASM smoke run checks the browser.

## Design Brief

- **Ground**: the theme `Background`, with a dot lattice on the ground plane. The pitch is chosen from 0.25, 0.5, 1 and 2 m so dots sit at least 14 px apart. Dots fade out radially from the model. They are coloured `Outline` (light) or `OutlineVariant` (dark).
- **Massing**:
  - Furnish draws a clay model: albedo is 80% of a neutral clay toward the material, so layout reads before finish.
  - Refine shows full materials: colour arrives where finishes are chosen.
  - Both use soft light: Furnish has a camera-relative studio key at the upper left; Refine keeps the scheme's sun and lamps with a lifted ambient.
- **Edges**:
  - No dark outlines.
  - Upward faces get a white highlight on their real edges (1.1 px, 85%).
  - Vertical faces get a faint same-hue edge (14%) so furniture parts still separate.
  - Wall tops are a near-white `Surface` tone.
- **AO**: black at 0–20% alpha with an exponential-ish falloff. Wall-base bands are 0.35 m; the vertical-face falloff is 0.6 m; the footprint is tight (blur 3) plus wide (blur 14). Dark theme raises the alphas.
- **Selection** (blueprint):
  - Faces are drawn in `PrimaryContainer` at 62% alpha.
  - Front edges are solid `Primary` (1.5 px). Hidden edges are dashed `Primary` at 55% (4 on, 3 off).
  - Doors also get a dashed swing arc and leaf on the floor.
  - Hover: front edges in `Primary` at 55%.
  - Ghost: `PrimaryContainer` fill with `Primary` edges. A conflict uses `Error` with dashed edges.
- **Dimensions**:
  - Width: a `Primary` line with 45° ticks (the app's dimension-string signature) and extension lines at 40%. The pill is filled `Primary` with an `OnPrimary` mono label ("1.35 m").
  - Height: a vertical line in `OnSurfaceVariant` with ticks. The pill is `Surface` with an `Outline` stroke and a ⬍ grip, labelled in `OnSurface`.
  - Pills are 20 px tall, fully rounded, with mono 11 px type.
- **Handles**: 6 px radius white circles with a 1.5 px `Primary` stroke. Hovered or active handles are filled `Primary`. The hit target is 12 px.

## Interaction Brief

- **Flows**:
  - Entering Furnish or Refine shows 3D (unless the user chose otherwise for that stage) and animates to the long lens.
  - Entering Render animates back to a 45° lens.
  - On a lens change, a camera that follows the layout lands on the new lens's overview; a view the user moved keeps its framing.
  - Overview frames everything with the stage's lens. Eye level is always perspective.
- **Input**:
  - Dragging a width handle resizes along the item's width, or the opening's along the wall. The opposite side stays put, steps are 1 cm (Alt: 1 mm), and a live dimension is shown.
  - Dragging the height pill vertically changes height.
  - A click on a handle never starts an orbit.
  - Esc during a gesture restores the original.
  - Undo labels are "Resize …", "Set opening width" and "Set opening height".
- **Cursors**: the hand over the selection, size cursors over handles, otherwise the arrow.
- **States**:
  - No selection: no gizmo.
  - A wall or room selected: edges highlighted, no handles.
  - Item while moving: dimensions follow.
  - A wall-mounted item uses the same gizmo at its elevation.
- **Motion**: the lens change takes the camera duration (520 ms EaseInOut). Reduced motion jumps.
- **Accessibility**:
  - Every gizmo value is also an inspector field, so keyboard and screen-reader users keep the same control.
  - Selection is carried by fill, edge weight and handles, never by colour alone.
- **Runtime verification**: see Validation above.

## Implementation Plan

1. Done. Lens and stage view defaults, a dot-grid ground, the clay/studio massing, contact AO and the edge treatment.
2. Done. Blueprint selection, hover and ghost, with door swings.
3. Done. `ModelGizmo` dimensions, pills, handles and gestures, plus cursors.
4. Done. Verified on Linux desktop (Xvfb, 1440×900 and 1024×768, light and dark) and WebAssembly (Chromium): look, selection, width and height drags, Esc, undo, door gizmo. README and this spec updated.

Found while verifying:

- Committing a gesture's previewed document kept the same reference, so `DocumentChanged` didn't fire and the inspector showed stale values. `AfterHistoryChange` now always notifies.
- The sphere-based overview fit cropped tall, narrow 3D columns. The blueprint lens now fits and centres the projected box exactly (margin 1.16); the shaded fit is unchanged.

## Unresolved Questions

- Should Construct's 3D view use the blueprint look too? It is left shaded because the request named Furnish and Refine.
- Should the clay massing in Furnish be optional (a toggle), or should materials show in Furnish as well?
- Should the 2D plan adopt the dot-grid ground?
- Ray-cast AO (inside shelves, under overhangs) is a possible later step if the analytic AO reads too simple.
- A pose framed at one window size is kept when the window shrinks, so the model can be cropped until Fit. Should a resize refit while the user hasn't moved the camera?
- The 3D gizmo resizes width and height only. Should depth and rotation get 3D handles too?

---

# Addendum: from paper to light (creative direction)

Scope: the whole app's character. Earlier addenda stand; this one decides what Roomwright is *about* and spends boldness in one place.

## Where it stands

An honest read of the build before this pass:

- **The first screen undersells it.** On launch, Construct shows the sample flat at a fraction of the canvas, off-centre, with room labels running into walls. The plan fits on the first size the view gets, before the shell has finished laying out its panes, and never again.
- **Four stages read as four tabs.** The stepper changes panels; nothing says the project is *maturing*. Construct, Furnish and Refine differ mostly in which form sits in the side panes.
- **Light, the most emotional variable in a room, is a slider.** Time of day is a form field in the inspector. The 3D view shades by the sun, but you can't see where the sun lands, which is the question a person furnishing a real room asks first.
- **The "sample board" half of the borrowed world never shipped.** Refine is a wall of swatches (what's possible) with no view of what this scheme *is*. Comparing scheme A with B means flipping the model back and forth.
- **What works and stays:** the drawing-set palette and type, the dimension string, the blueprint 3D look with its pills and handles, the honest "simulated" labelling, undo everywhere.

## Point of view

**Roomwright takes a home from paper to light.** Each stage adds one layer of reality, and the canvas shows it:

| Stage | Material | What the canvas is |
|---|---|---|
| Construct | Paper | Graphite on vellum: the plan |
| Furnish | Clay | A white massing model on the drafting table |
| Refine | Light | The model in its finishes, with the day's sun coming through *your* windows |
| Render | Photograph | The traced image |

The dimension string stays the system's typographic signature (structure). The experiential signature, the moment people remember, is **light**.

## Signature: the sun through your windows

In Refine, sunlight enters through the exterior windows and lies on the floors as warm patches, with the mullions crossing them. Over the model floats a **sun-path diagram**, the solar study architects draw: a ground ring with the compass points and an arc of the day's sun with hour ticks. Drag the brass sun along the arc and the patches sweep across the floors as the hours pass. It answers a real design question (where is the light at 9:00? at 17:00?) by direct manipulation, using a drawing convention from the subject's own world.

Test against the brief: intrinsic (it's the product's own data: your windows, your north, your time of day), legible at 24 px (a dot on an arc), composed at full size (light pools across a whole flat), and it replaces a form field with the thing itself.

## Architecture Brief

- **Module structure:** everything lives in the existing canvas layer. `ModelPainter` gains a sunlight pass and a sun-path overlay; `ModelView` gains a sun gesture beside the gizmo gestures. Core gains one pure function, `SunSky.DirectionAt(time, north)`, which the constructor uses so the sky and the diagram can't drift apart.
- **State model:** time of day stays where it is (`Scheme.Atmosphere.TimeOfDay`). Dragging previews through `Vm.Preview` and commits one undo step ("Set time of day"), the same path as the gizmo. No new state in the view model.
- **Frame data:** `ModelFrame` gains `Sunlight` (draw patches), `SunPath` (time, hover/active) and `Reveal` (0..1 progress of the clay↔light sweep). Frames stay immutable records.
- **Camera framing:** both views follow the layout (refit on resize) until the user pans, zooms or orbits; Fit, Overview or a stage fly-in hands control back. Decision: one rule for both views. Reason: it fixes the launch framing and the narrow-window crop with the same mechanism. Tradeoff: a resize after a deliberate camera move keeps that move, which is the point.
- **Sample board:** an inspector section built from the scheme's finishes and existing material thumbnails; no new services. Core gains one pure function, `SampleBoard.For(project)`, which lists the finishes in use with their codes and where they are used, and a test pins its order and naming. Hovering a sample sets `HighlightMaterialId` on the view model; the 3D mesh tags each face with its material, so the painter can pick the faces out.
- **Platform constraints:** CPU Skia drawing on every head; the sunlight pass is a few projected quads per window, clipped to room polygons, so it costs nothing measurable.
- **Validation:** a unit test pins `DirectionAt` to the sky model; the rest is verified at runtime on desktop (light, dark, 1024×768) and WebAssembly.

## Design Brief

- **Visual direction:** paper, clay, light, photograph. Boldness is spent on light; everything around it stays quiet.
- **Colour:** no new colours. Light uses the palette's Brass (`Tertiary`) for the sun and its pill, and the sky model's own sun colour for the patches (warm and low at dawn and dusk, near-white at noon), blended with Screen so it brightens what it lands on.
- **Sunlight patches:** opacity 0.5 × the sun's height factor (fades over the first and last hour of daylight); edge blur from 0.8 to 4 px with zoom; clipped to the room floor; mullion bars and 5 cm frames left dark. None when the sky is overcast or the sun is down.
- **Sun-path diagram:** ground ring at 1.12 × the plan's half-diagonal (it clears the corners), dashed `Outline` at 1 px, with tick marks at N, E, S and W and an "N" in mono 10. Day arc in `Tertiary` at 1.2 px, alpha 0.85, over a 4 px paper halo (alpha 0.6) so it reads where it crosses the model; the hour of twilight either side is dashed. Hour ticks 4 px, labels at 6, 9, 12, 15, 18 in mono 10 with a 3 px paper halo; a label the time pill would cover is left out (the pill is the more exact reading). Sun: a 7 px brass disc with a 1.5 px `Surface` ring, hollow when below the horizon; hover and drag grow it to 8.5 px and drop a dashed plumb line to its bearing on the ground. Time pill: the gizmo's pill (20 px, mono 11), paper with a brass outline at rest, filled brass while dragging.
- **The dome is drawn 1.4 × tall.** Decision: exaggerate altitude. Reason: from the blueprint's isometric angle, a true hemisphere's day arc is seen nearly edge-on when the camera faces north (its plane tilts 32° from vertical, the camera looks down 35°), and it collapses into a line across the model; at 1.4 it reads as an arch. Tradeoff: bearings are true, altitudes are not; the light itself uses the true sun.
- **Framing:** while the camera follows the layout, the Refine overview takes in the ring and the whole arc, so entering Refine pulls the camera back (about 18% on the sample) and leaving it moves in again.
- **Sample board:** a finish schedule, the way a drawing set keys finishes to the plan. Each finish gets a code by family (FL floors, WL walls, FB fabrics, WD woods, ST stone, MT metals, CR ceramics), numbered by area. The largest floor and wall sit first as large samples (92 px, 4 + 2 of 6 columns), the other floors and walls three to a row (58 px), then everything else as 40 px chips with the code under them in mono. Secondary samples keep one size and a short last row stays left-aligned: on a board, a bigger sample reads as a more important finish. Large samples carry the code as a paper tag. One line under the board says what the hovered sample is and where it is used ("FL-01 Natural oak — Floors · Living & kitchen, Bedroom"), in mono code, then name, then place.
- **Typography:** unchanged ramp. Times and hours are mono, like every number.

## Interaction Brief

- **Flows:**
  - Furnish → Refine: the clay model takes its finishes in a wave from the sun's side, then the light patches fade in.
  - Refine: drag the sun; patches, shading and the inspector's time all follow.
  - Refine → Furnish: the wave runs back to clay.
- **Input:** hovering the sun shows a hand cursor and grows the disc. Dragging the sun picks the nearest point on the projected arc, in 5-minute steps (Shift: 15 minutes). Release commits; Esc cancels. A click on the model still selects; orbit still works anywhere off the sun.
- **Empty states:**
  - No exterior windows: the diagram shows, and the hint says "Add windows to let the sun in."
  - Sun down: no patches; the pill reads the time and "after sunset".
- **Loading:** none; every frame is synchronous.
- **Errors:** none new. Time is clamped to 05:00–21:00, and the inspector's time slider now covers the same range.
- **Motion:**
  - Clay ↔ light sweep: 480 ms on `EaseHover` (it is a colour change; `EaseInOut` packed the wave into the middle fifth of the time, so it read as a snap). Each face turns over about 35% of the travel, smoothstepped; the axis runs along the sun's bearing, so the finishes arrive from the side the light comes from and leave toward it.
  - Code-driven animations start their clock at the first frame: a stage change holds the UI thread while its panels rebuild, and the sweep and camera move used to be over before they were drawn.
  - Patches fade in over the last 40% of the sweep.
  - Reduced motion: a uniform 200 ms crossfade with no wave. The sun drag is direct manipulation and has no easing.
- **Feedback:** the time pill updates live and turns brass while dragging. The undo toast names the change.
- **Sample board:** hover or keyboard focus on a sample finds it in the model: floors and walls in that finish take a `PrimaryContainer` wash, furniture in it a 1.2 px `Primary` outline. Click starts painting with it; the sample paints a 2 px `Primary` ring while it is the paint material. An empty project shows "Draw a room to start the board: its floor and walls come first." The board rebuilds only when the set of finishes changes, so hovering never re-lays it out.
- **Accessibility:** the inspector's time-of-day slider stays as the keyboard path; the 3D view's automation name is unchanged; nothing is carried by colour alone (the sun is a shape on a ticked arc).
- **Runtime checks:**
  - Launch framing at 1440×900 and 1024×768.
  - Patches at 09:30, 16:15 and 19:30 in the sample.
  - Sun drag with preview, commit, undo and Esc.
  - The sweep both ways.
  - Dark theme.
  - WebAssembly.

## Implementation Plan

1. Cameras follow the layout until moved (plan and 3D). Commit. *(Done.)*
2. `SunSky.DirectionAt` with a test, and the sunlight pass. Commit. *(Done.)*
3. Sun-path diagram and the sun gesture. Commit. *(Done.)*
4. The clay ↔ light sweep. Commit. *(Done.)*
5. The sample board. Commit. *(Done.)*
6. Verify, update the README and this addendum, push. *(Done.)*

## Unresolved Questions

- Should the compass ring's N be draggable to set north, the way the sun sets time?
- Should finished renders be presented as prints (a caption strip with viewpoint, time, scheme, passes), the photograph stage's own artifact?
- Should Construct's plan open with a plotter-style draw-in on first launch, or does that delay work?
- Light patches land on floors only; should low sun also paint the far walls?

# Addendum: Study (space planning)

The brief for this pass: turn Roomwright from a drawing-and-decorating tool into a place to *study* a home before committing to it. Define the shell and its fixed constraints, state what the home has to do, test layouts against both, and see the result in plan, section, 3D and at eye level.

## Where it stands

- **The shell is walls, openings and rooms.** There are no columns, stairs or fixed elements, and nothing says which walls carry load.
- **Rooms have names, not uses.** The app can't tell a bedroom from a study, so it can't say whether a room works.
- **Nothing is checked.** You can put an island 68 cm from the kitchen run, block a door swing with a wardrobe or leave the bath without a WC; the drawing looks the same either way. The sample has both of the first and the last.
- **One layout at a time.** Schemes compare finishes on the same layout; there's no way to try two arrangements and compare them.
- **Views stop at plan and 3D.** No section, and "Eye level" is a fixed pose you can't move through.

## Point of view

**Study is where the drawing starts answering back.** Architects test a brief against a shell with *test fits*: alternative layouts sketched over the base plan, each checked for circulation, clearances and access. Roomwright makes that loop direct: the shell is the base drawing, the brief is a short list of numbers, and every layout, yours or a generated one, is drawn with the space it needs and checked as you move it.

The stages become **Construct → Study → Furnish → Refine → Render**: paper, then the analysis on top of it, then clay, light and the photograph.

## Signature: the space between things

Space planning is about the space *around* objects, which no drawing shows until you draw it. Study draws it the way a planner does on trace:

- **Clearance envelopes:** the dashed zone each piece needs in front of it (a wardrobe's 900 mm, a kitchen aisle's 1000 mm), with its depth written on it.
- **The circulation route:** a dashed line with arrowheads from the entrance to every room, kept to the middle of the free floor.
- **Pinch points as dimension strings:** where the route narrows below its target, the clear width is drawn as the app's own dimension string, ticks and figure, in the error colour ("680").
- **Turning circles:** the 1500 mm circle drawn where it fits in each room, or a hatched one where the largest circle falls short, with its diameter.

It reuses the system's typographic signature (the dimension string) for the analysis itself, it's legible at 24 px (a dashed box with a number), and it's composed at full size (a whole plan annotated like a planner's markup).

## Architecture Brief

- **Module structure:**
  - Core gains `Roomwright.Core.Analysis`: pure functions over a `Project`, with no UI dependencies, each covered by tests.
    - `FloorGrid`: the plan rasterised at 5 cm into outside, wall, obstruction and free cells, with door cells marked.
    - `Clearance`: an exact Euclidean distance transform over the free cells, so every cell knows how far it is from the nearest obstruction.
    - `Circulation`: routes from the entrance to each room, bottleneck widths and pinch points, for walking and wheelchair widths.
    - `Checks`: the issue list.
    - `TestFit`: the layout generator.
    - `Standards`: every threshold with its name and source.
  - The app gains a Study stage (panels and plan overlays), column, stair and section tools, and a walk mode in the 3D view.
- **Data model** (format version 2; version 1 files load unchanged):
  - `Project.Columns`: `Column(Id, Position, Width, Depth, Rotation, Round)`.
  - `Project.Stairs`: `Stair(Id, Start, Rotation, Width, Length, Risers)`. Straight flights going up from `Start` along the rotation.
  - `Project.Brief`: occupants, bedrooms, dining seats, desks, storage and a step-free target.
  - `Project.Section`: the section line, or none.
  - `Wall.Structural`: a load-bearing wall. It is drawn in poché, and room dimension edits move the other side.
  - `Item.Fixed`: a built-in piece (plumbed fittings, a fitted kitchen). Test fits leave it in place.
  - `RoomInfo.Uses`: flags for living, kitchen, dining, sleeping, bathing, work, storage and hall. Old files infer them from the room name.
  - Catalog entries gain a `Clearance(Front, Sides, Back)` and a list of companions allowed inside it (chairs at a table, nightstands beside a bed). The catalog gains a WC and a shower.
  - Decision: columns, stairs and the brief are first-class records. Reason: analysis, drawing and the renderer all need them, and the existing immutable snapshot model takes new arrays for free (undo, autosave, preview). Tradeoff: the file format moves to version 2, so an older build refuses a newer file rather than dropping its columns silently.
- **State model:**
  - The brief, room uses, columns, stairs and section are document state: edits preview and commit through `Vm.Preview`/`Vm.Commit` like every other edit.
  - Analysis is derived: `Analysis.For(project)` is cached per immutable project, the way `PlanModel.For` is, so the plan, the checks list and the 3D view share one computation per document version.
  - Generated test fits live in the view model until one is applied. Applying is one undo step ("Apply test fit B").
  - Overlay toggles are view state.
- **Navigation:** five stages, keys 1–5. Study opens on the plan; Split and 3D still work there. Other stages show a checks count in the status bar that jumps to Study.
- **Services:** none new. The generator and the analysis run synchronously on the UI thread, at about 20 ms for the sample; past that budget they would move to a background task with cancellation.
- **Parametric behaviour:**
  - A rectangular room's width and depth are inspector fields. Editing one moves a wall and stretches the rooms on both sides; a structural wall stays put and the opposite wall moves instead.
  - Furniture hugging a wall that moves goes with it (within 5 cm of its face at the start of the edit), and so do openings, which already ride their wall. The same rule applies when a wall is dragged on the plan.
- **Section:**
  - A vertical cut plane defined by a line on the plan and a look direction. The 3D mesh is clipped against it face by face (Sutherland–Hodgman), so the painter's algorithm is unchanged.
  - Cut walls, columns and the floor slab get solid caps computed from their footprints, with openings left open.
  - The "Section" view is the same scene seen square-on through the blueprint lens, with level dimensions drawn as dimension strings.
- **Walk:**
  - A first-person camera at 1.6 m: drag to look, WASD or the arrow keys to move, and double-click to walk to a spot.
  - Movement is refused into cells with less than 0.25 m clearance, using the same `FloorGrid`.
- **Platform constraints:** CPU only, the same on desktop and WebAssembly. A 20 × 15 m plan is 120,000 cells; the distance transform is linear in cells.
- **Validation:**
  - Unit tests pin the grid, distance transform, routes, turning circles, every check on small hand-built plans, the sample's known issues, format v1 loading, and the generator's guarantees (no overlaps, no blocked doors, deterministic for a seed).
  - Runtime checks on desktop (light, dark, 1024×768) and WebAssembly.

## Design Brief

- **Visual direction:** the analysis is drawn as a planner's markup on the base plan, using drawing conventions only: dashed envelopes, arrowed routes, dimension strings and hatching. No new colours.
- **Colour roles:**
  - The route and envelopes that pass use `Primary` (ink blue).
  - Pinch points, conflicts and failed circles use `Error`, always with a second cue: a 45° hatch at 6 px pitch, and a figure where there is a measurement.
  - Warnings use `Tertiary` (brass) with a dashed outline.
  - Turning circles that fit use `Primary` at 1 px, dashed 4/3, with "Ø1500" in mono 10.
- **Shell drawing conventions:**
  - **Columns:** solid poché.
  - **Structural walls:** solid poché; non-structural walls keep the current fill.
  - **Stairs:** treads at their going, a walking line with an arrow and "UP", and the 45° break line at the plan's cut height, past which the treads are dashed.
- **Study layout:**
  - Left pane: **The brief**. The numbers that define what the home must do, then each room with its use chips.
  - Canvas: the plan, with a layer bar at the top (Routes · Clearances · Access · Areas), in the same chrome as Refine's scheme bar.
  - Right pane: **Checks** first: a one-line verdict ("4 to fix · 3 to review"), then issues grouped by category, each with its figure in mono ("680 mm clear, needs 900"). Below that, **Test fits**: a Generate button, then option cards with a small plan, three figures (issues, free floor, longest route) and "Use this layout".
- **Areas layer:** each room label gains net floor, free floor and the turning-circle verdict in mono; unreachable floor (dead space) gets a light hatch.
- **Section drawing:**
  - Cut walls and the slab in poché, everything beyond in the blueprint shading.
  - Level dimensions at the side: floor ±0, ceiling height, and window sill and head heights.
- **Typography:** unchanged ramp. Every measurement is mono, in millimetres for clearances and in metres for areas and lengths, as elsewhere.
- **Responsive:** at 1024 wide, the right pane stays 300 px and the layer bar wraps its labels to icons with tooltips.

## Interaction Brief

- **Flows:**
  - Construct: draw the shell; place columns (K) and stairs (T); mark walls structural in the inspector.
  - Study:
    - Set the brief and room uses; the checks update live.
    - Click an issue: the plan pans to it and pulses its markup once.
    - Generate test fits, hover a card to preview it on the plan, and press "Use this layout" to commit it.
  - Furnish: fine-tune; envelopes appear around the piece being dragged, and the conflicts it would cause show before release.
- **Input:**
  - Keys 1–5 switch stages. In Construct, K places a column, T a stair and X draws a section line; in the 3D view, G toggles walk mode. Esc leaves any of them.
  - Stairs place like items: click to place, R to rotate, and drag the end handle to set the length.
- **Empty states:**
  - No rooms: "Draw a room in Construct to study it."
  - No uses set: the brief lists the rooms with "Set a use" chips.
  - No issues: "Nothing to fix. Routes reach every room at 900 mm."
- **Loading:** analysis is synchronous. The generator shows "Testing layouts…" on the button when it runs past 150 ms.
- **Errors:** none new. Numeric fields clamp (occupants 1–12, risers 3–24) and say so in the field's description.
- **Motion:**
  - Locating an issue moves the camera over 520 ms (`CameraMs`, `EaseInOut`), then pulses the markup once (opacity 1→0.4→1 over 600 ms).
  - Hovering a test-fit card cross-fades the plan's furniture over 150 ms (`EaseHover`).
  - Walk moves at 1.2 m/s.
  - Reduced motion: cuts instead of moves, no pulse.
- **Feedback:**
  - Checks never block an edit.
  - A Furnish drag shows the dragged piece's envelope, and the issues it would add, live.
  - The status bar count changes as you edit.
- **Accessibility:**
  - Every overlay has a text equivalent in the checks list.
  - Issues are buttons with full names ("Kitchen aisle: 680 mm clear, needs 1000").
  - Pass and fail are never carried by colour alone (hatch, figure and dash pattern).
  - Walk mode has a keyboard path.
- **Runtime checks:**
  - Sample checks: kitchen aisle, missing WC, door swings.
  - Locate an issue.
  - Generate and apply a test fit; undo it.
  - Edit a room width with furniture following.
  - Place a column and a stair.
  - Section through the bedroom.
  - Walk from the entrance to the bedroom.
  - Dark theme, 1024×768 and WebAssembly.

## Standards (simplified)

Thresholds are rules of thumb drawn from published standards, named in the app as a study aid and not as a code review.

| Rule | Value | Source |
|---|---|---|
| Walking route clear width | 600 mm min | Common planning practice |
| Accessible route clear width | 900 mm | ADA 2010 §403.5.1 (915 mm), rounded |
| Door clear width (accessible) | 800 mm | ADA 2010 §404.2.3 (815 mm), rounded |
| Turning circle | Ø1500 mm | ADA 2010 §304.3.1 (1525 mm), rounded |
| Kitchen work aisle | 1000 mm | NKBA guideline (1070 mm for one cook) |
| Bed access | 600 mm sides and foot | Common planning practice |
| Wardrobe / fridge front | 900 mm | Door swing and standing room |
| Dining chair pull-out | 900 mm from table edge | Common planning practice |
| WC front | 600 mm | NKBA (535 mm min, 760 mm recommended) |
| Single bedroom | 7.5 m², 2.15 m wide | UK Nationally Described Space Standard (2015) |
| Double bedroom | 11.5 m², 2.75 m wide | UK Nationally Described Space Standard (2015) |
| Stair riser / going | 150–190 / 250–300 mm, 2R+G 600–650 mm | Blondel's rule; common residential codes |
| Stair width | 860 mm min | Common residential codes |

## Implementation Plan

1. Model: columns, stairs, structural walls, room uses, brief, section line, clearances and the new catalog pieces; format v2 with a v1 load test. Commit.
2. Analysis: grid, distance transform, circulation, turning circles and areas, with tests. Then the checks, with tests on small plans and on the sample. Commit each.
3. The Study stage: five stages, the brief, the checks list with locate, and the plan overlays. Commit.
4. Construct: column and stair tools, their drawing in plan and 3D, and the renderer. Commit.
5. Test fits: generator with tests, then the cards, preview and apply. Commit.
6. Parametric rooms: width and depth fields, with furniture following its wall on edits and drags. Commit.
7. Section cut and section view, then walk mode. Commit each.
8. Verify, update the README and this addendum, push.

## As built

What shipped differs from the briefs above in these places:

- **Stages and panes:**
  - The Checks and Test fits pages share the right pane behind a segmented switch, so each gets the full height.
  - At 1024 wide the layer bar keeps its text labels: four short words fit, and icons would need tooltips to read.
  - The layers are filter chips with a leading check, since any mix can be on; so are the status bar's snaps. Below the widest breakpoint (1080) the layer bar drops its SHOW caption, as the scheme bar drops its own, so the four chips fit at 1024.
  - The floating bars (camera, scheme, layers, selection) and the toast are one Toolkit card shape, 50 px tall, so bars that meet line up.
- **Page wiring:**
  - What shows is bound in MainPage.xaml with `x:Bind` to view-model state: the stage panel swaps, the scheme and layer bars, the camera-bar buttons, the render result and strip, the toast and the empty state (`EditorViewModel` and `RenderViewModel` `Is*`, `Shows*` and `Has*` properties).
  - The code-behind keeps what the bindings can't do: entrances, focus hand-offs once a view collapses, the scheme bar's fit, and the context bar, which rides on a selection rectangle only the plan canvas knows.
  - The empty state now also hides while a drawing tool is picked, as its rule already said.
- **Shell drawing:** partitions are drawn lighter than structural walls in Construct and Study only. Furnish and Refine keep one wall fill, so the clay model reads first.
- **Test fits:**
  - Generation runs on a background task on desktop, with "Testing layouts…" on the button. The browser has one thread, so there it holds the page until it finishes.
  - Hovering a card swaps the plan's furniture at once. The 150 ms cross-fade is deferred.
  - Fitted kitchen runs and plumbed fittings are `Item.Fixed` in the sample and stay put.
  - Pieces know their own companions (chairs at a table, nightstands at a bed) but not functional relations between rooms or zones.
- **Parametric rooms:** a width or depth edit moves the whole straight wall line, so every room along it stretches.
- **Section:**
  - The line only places the cut plane. The cut runs across the whole model, and the arrows show which side is kept.
  - The view is fitted in pixels, with room for the level marks on the side away from the cut.
  - View section from the plan opens Split, so the line and the cut sit side by side.
  - Cut furniture is capped in its own colour, and only walls, columns and stairs get poché.
  - The Render stage doesn't show the section.
- **Walk:**
  - Adds the wheel to step and the left and right arrows to turn. A drag uses grab semantics: drag right and the view swings left, as if turning the world by hand.
  - The walk starts about 0.7 m inside the front door. When furniture stands in the way, the start moves along the wall to the spot with the longest clear run ahead.
  - Distance follows real time, so slow frames don't slow the walk.
- **Runtime checks:**
  - Desktop at 1024×768, all passed: the sample checks, locating an issue, a test fit applied and undone, a room width edit with furniture following and undone, and a column and a stair placed and undone.
  - Desktop walk and theme, all passed: walking from the front door with W and the arrow keys, a double-click route through the bath door, and Esc. The dark theme passed on the Study plan and the section.
  - The section through the bedroom passed when the section shipped.
  - WebAssembly, all passed: Study, drawing a section and viewing it, and walking with W.
  - Not run: wheel stepping. The headless X server doesn't deliver xdotool wheel events to Uno, in walk or orbit alike.
  - Fixed on the way: at 1024 wide, the furniture inspector clipped "Delete". The first action now reads "Rotate"; the Rotation field above it shows the angle.

## Unresolved Questions

- Test fits arrange furniture inside the shell you drew; they don't move partition walls. Should a later pass generate partition options (for example, one bedroom against two)?
- Generated options are kept only until you leave Study. Should options be saved with the project, like schemes?
- The project is a single storey: a stair leads up through the ceiling, and nothing models the floor above. Is multi-storey in scope?
- Spatial scanning (LiDAR room capture) isn't part of Roomwright; the shell is drawn. Should a scan import be on the roadmap?
- The section is one cut. Should a project keep several named sections (A–A, B–B) and show them in the Render stage?
- Furniture against a wall that moves goes with it, and can run into its neighbours along the wall (the checks flag the overlap). Should the neighbours shuffle along too?
- Walk mode stands at a fixed 1.6 m. Should it offer a seated or wheelchair eye height (about 1.2 m) for accessibility studies?

# Addendum: interior styles

The brief for this pass: let a scheme start from a named interior style (Scandinavian, Japandi, Mid-century Modern, Coastal, Modern Farmhouse), picked from a short menu, the way a designer opens a mood board before choosing single finishes.

## Where it stands

- **A scheme is a list of single finishes.** Every floor, wall and furniture slot is picked one at a time, and anything not picked shows the catalogue default.
- **New furniture ignores the scheme.** A sofa dropped into the "Terrazzo & ink" scheme arrives in natural linen and walnut.
- **The catalogue can't make some styles.** It has no pale wood for furniture, no jute, no blue fabric or paint, no rustic or limed floor and no painted boarding.

## Point of view

**A style is a palette with rules.** It says which material each kind of surface takes: the floor of a living room, the walls of a bedroom, the tiles of a bath, the wood of every leg and frame, the upholstery of each kind of seat. A scheme that follows a style dresses everything, including furniture added later. Finishes you pick by hand still win, so a style is a starting point and never a lock.

## Architecture Brief

- **Module structure:** `Roomwright.Core.Catalog.InteriorStyles` holds the catalogue and the resolution rules: pure functions with tests, no UI.
- **Data model:**
  - `Scheme` gains `Style`, the id of its style, or none. It is an optional init property: files without it load with no style, and the format version stays 2.
  - `InteriorStyle` record:
    - Floors: `Floor` and `WetFloor`.
    - Walls: `Walls`, `BedroomWalls` and `WetWalls`.
    - Openings: `Frame` and `Door`.
    - `Remap`: catalogue default material → style material, for every furniture slot.
    - `Pieces`: `catalogId:slot` → material. These come ahead of `Remap`, for pieces that break the rule, such as a black island in a white farmhouse kitchen.
    - `Dot`: the two materials the menu's dot shows.
- **Resolution:**
  - Every finish lookup reads in this order: the scheme's own finish, then the scheme's style, then the catalogue default.
  - Room keys read the room's uses: bathing → `WetFloor` and `WetWalls`, sleeping without living → `BedroomWalls`, otherwise `Floor` and `Walls`.
  - Item keys read `Pieces`, then `Remap` of the slot's default.
  - The lookups that change: `Edits.FinishOf`, `SceneBuilder`, the plan painter's item tint and the paint no-op check. Each one calls `InteriorStyles.Resolve`.
- **Editing:**
  - `Edits.ApplyStyle(project, styleId)` sets the active scheme's style, clears its own finishes and renames the scheme to the style. It is one undoable commit and leaves the light alone.
  - Duplicating a scheme copies its style.
- **New materials** (procedural, existing patterns):
  - Floors: limed oak and rustic oak.
  - Wood: pale ash and reclaimed pine.
  - Walls: fog, sea mist and beadboard.
  - Fabric: pebble wool, jute, chambray and mustard wool.
- **Testing:**
  - Unit tests:
    - Resolution order.
    - Room-use rules.
    - Pieces ahead of `Remap`.
    - Every material a style names exists.
    - Apply and undo.
    - A style-following scheme dresses a newly added piece.
    - JSON round-trip with and without a style.
  - Runtime: Xvfb screenshots of the menu and each style in Refine, at 1440 and 1024 wide.

## Design Brief

- **The five styles:**

| Style | Floors (main / wet) | Walls (main / bedroom / wet) | Wood | Fabric | Stone and metal | Accent |
|---|---|---|---|---|---|---|
| Scandinavian | Pale ash / Carrara tile | Chalk white / Fog / Subway tile | Pale ash; lacquer white | Pebble wool sofa, bouclé, charcoal | Marble; matte black | Fog |
| Japandi | Natural oak / Travertine | Limewash throughout | Oak with black ash for walnut; lacquer to oak | Linen, charcoal armchair, jute rug and pouf | Travertine; matte black | Black ash |
| Mid-century Modern | Oak herringbone / Terrazzo | Warm white / Clay / Subway tile | Walnut throughout | Mustard sofa, cognac leather, rust pouf | Marble; brass | Mustard wool |
| Coastal | Limed oak / Carrara tile | Chalk white / Sea mist / Subway tile | Pale ash; lacquer white | Linen, chambray armchair and pouf, jute rug | Marble; brushed steel | Chambray |
| Modern Farmhouse | Rustic oak / Slate tile | Warm white / Beadboard / Subway tile | Reclaimed pine; black ash island | Linen, cognac armchair, indigo rug | Soapstone; matte black | Matte black |

- **Placement:**
  - The menu opens from a **Style** button in the scheme bar (Refine and Render), after the scheme tabs and the new-scheme button, behind a hairline divider.
  - The button shows the style's dot and name, or "Style" when the scheme has none, then a chevron.
- **The menu:**
  - Rows match the reference: a 12 px dot, the name, and a check on the current style. Rows are 36 px tall, with the selected row on `SurfaceVariant`.
  - A caption under a hairline says what picking does.
  - The flyout uses the app's flyout presenter with compact padding.
- **The dot:**
  - A circle split on the diagonal between the style's main floor and its accent, with a hairline `OutlineVariant` ring so pale styles read on `Surface`.
  - Its colours are material data, the same swatches the sample board shows, not theme colours.
- **Theme:** the menu and button use role brushes only. The dots keep their material colours in both themes.

## Interaction Brief

- **Flow:** Refine → Style → pick a style:
  - The active scheme takes the style and its name.
  - The model, plan and sample board redraw.
  - A toast reads "Japandi on this scheme" with Undo.
- **Picking the current style:**
  - If the scheme has finishes of its own, they are cleared back to the style and the toast says so.
  - Otherwise nothing happens and the menu closes.
- **Comparing:** + makes a new scheme from the current one, then a different style goes on it. The tabs then read "Scandinavian | Japandi".
- **Afterwards:** painting or picking a single finish layers on top of the style. New furniture takes the style's materials.
- **States:**
  - Empty: there is always a scheme. With no style, the button reads "Style" and no row is checked.
  - Loading and errors don't apply: everything is local and synchronous.
- **Motion:** the flyout's own open and close. The model changes in a single redraw; finishes don't cross-fade.
- **Accessibility:**
  - Each row is a button named "Japandi", or "Japandi, current style", with the style's one-line description as its tooltip.
  - Tab and Enter work, and Esc closes the menu.
  - The check mark carries the selection as well as the fill.
- **Runtime verification:**
  1. Open the menu in Refine.
  2. Apply each style and screenshot it.
  3. Undo.
  4. Make a new scheme and pick another style.
  5. Add a sofa in Furnish and check it takes the style.
  6. Repeat the menu at 1024×768.

## Implementation Plan

1. Core: materials, `Scheme.Style`, the catalogue, resolution, `ApplyStyle`, tests. Commit.
2. App: the lookups use the resolver, then the Style button and menu. Commit.
3. Verify at 1440 and 1024, update the README and this addendum, commit and push.

## As built

- **The dot is an explicit pair.** Each style names its dot's two materials (`Dot`), chosen so the five read apart at 12 px: floor and accent for Scandinavian, Japandi and Coastal, walnut and mustard for Mid-century Modern, beadboard and matte black for Modern Farmhouse.
- **The Style button shows its dot and "Style", never the style's name.** The active tab already carries the name, and "Mid-century Modern" twice pushed the bar under the camera bar.
- **Names that fit a tile.** Library tiles cut labels at about eight characters, so the new floor is "Limed oak" (`limed-planks`) and the boarding is "Beadboard". "White beadboard" read "White", the same as the subway tile.
- **The scheme bar fits its room.** The tabs sit in a strip that scrolls sideways and keeps the active tab in view, so + and Style stay visible. The bar stops 8 px short of the camera bar, and when that leaves under 300 px, as at 1024 wide, it drops below the camera bar and takes the full width. A tab's name trims at 140 px.
- **The inspector follows a restyle.** Its scheme panel rebuilds when the scheme's name or style changes, so the header reads "Coastal" straight after applying Coastal.
- **Verified** at 1440×900 and 1024×768 on Xvfb: the menu, all five styles, Apply then Undo (the scheme's name and finishes come back), three schemes beside the camera bar. A piece added after the style is covered by a scene test rather than a screenshot.

## Unresolved Questions

- Styles change materials only. Should a style also swap furniture forms (tapered legs for Mid-century, a slipcovered sofa for Coastal) once the catalogue has variants?
- Should a style set the lamps' warmth and the scheme's time of day as well, so its light matches its palette?
- Applying a style renames the scheme to the style's name. Is that right for a scheme you named yourself?

# Addendum: anatomy redraw

The brief for this pass: redraw every piece of geometry, wall, floor, opening, column, stair and piece of furniture, in the anatomy look (the isometric drawing craft of crafted technical figures): paper solids in four tones, ink lines that end on something, and many small, true parts. Scope chosen: the full version. Every catalogue piece is rebuilt at anatomy density, the architecture is detailed, the plan follows the model, and the path tracer keeps its pace.

## Where it stands

- **Parts are few and plain.** A sofa is 14 boxes, a wardrobe 7, a door leaf one slab. Nothing has a seam, a gap, a screw or a foot.
- **The 3D look has no ink.** The blueprint look draws light tops with white edges, faint side edges, ambient occlusion near the floor, and a blue wash over the selection with its hidden edges dashed.
- **Measured baseline** (sample project, Furnish and Refine, Xvfb software backend, 1440×900): about 2,000 faces drawn, 5 ms paint per frame.

## Point of view

**The room is a machine on a bench.** Every piece reads as a made object: a sofa is a frame on glides with cushions, piping and buttons; a cabinet has a plinth, a carcass, doors with a gap, hinges and pulls; a window has a frame, sashes, beads, a stool and a handle. The detail comes from real parts, so it is rich at 1× and still rewarding at 4×, and every line ends on an edge.

## Architecture Brief

- **Module structure:**
  - `Roomwright.Core.Catalog.Furniture`: every builder rewritten, with a small set of part helpers (bevelled slab, plinth, glide, pull, hinge, screw, seam).
  - `Roomwright.Core.Scene.SceneBuilder`: walls with skirting, openings and structure rebuilt from detailed helpers; floors carry seam lines from their material's pattern.
  - `Roomwright.Canvas.ModelMesh` and `ModelPainter`: the anatomy look.
  - `Roomwright.Canvas.PlanPainter`: furniture parts and floor seams in the same ink.
- **Data model:**
  - `PartKind` gains `Line` and `Dot`: marks drawn on the surface of the solid part just before them in the list (a seam, a door gap, a groove, a screw). `Line` runs from `Min` to `Max`; `Dot` sits at `Center`.
  - `PartFlags.Detail` marks small solids (glides, screws, hinges, beads) that only the preview draws.
  - `Prim` gains `Marks`: world-space segments and dots on its surface, and `PreviewOnly`.
  - Nothing persisted changes: parts are rebuilt from the catalogue on load.
- **Decision:** marks ride their host surface and are drawn with it.
  - **Reason:** density costs nothing in the tracer, and a mark drawn right after its face's fill is hidden by exactly what hides the face, with no extra depth sorting.
  - **Tradeoff:** a seam doesn't show in a path-traced render. Gaps that matter in a render (door reveals, drawer gaps) stay real geometry.
- **Decision:** silhouettes and creases come from neighbour normals.
  - Each mesh face keeps, per edge, the normal of the face across it on the same solid, and whether that edge is smooth (a facet of a cylinder or a sphere).
  - Per frame: a neighbour facing away, or none, makes a silhouette (strong ink); a neighbour facing the camera makes a crease (faint ink); a smooth edge draws only as a silhouette.
  - **Reason:** this is the kit's rule (outline, crease), computed in 3D, so it holds at every camera angle and under the section cut.
  - **Tradeoff:** a few bytes per face, and clipped faces (section) fall back to outlining every edge.
- **Decision:** four tones by facing.
  - Sides bucket into four tones by how they face a light direction on the plan, and tops are lightest.
  - In clay the light is camera-relative, as in the kit (−sin A, cos A for azimuth A), so the model reads the same from every side.
  - Once finished, the light is the sun's azimuth, so tones follow the time of day.
  - **Reason:** the kit's shading, with the one change Refine's subject (daylight) needs.
  - **Tradeoff:** flat tones replace the continuous lamp shading in the preview. The path tracer keeps the real light.
- **Decision:** the tracer skips `PreviewOnly` prims, and its BVH stays as built. Measure render time on the sample before and after, and tune the BVH split only if the measurement says so.
- **Performance budget** (same machine as the baseline): at most 15,000 faces and 25 ms paint per frame in Furnish. Faces under a quarter pixel are skipped with their marks.
- **Platform constraints:** Skia painter's algorithm only, with no GPU 3D API. Every head draws the same way.
- **Testing:**
  - Unit tests:
    - Every catalogue piece builds 40 or more parts at its default size and at its minimum and maximum sizes.
    - Every `Line` and `Dot` lies on the solid it follows, within 1.5 mm.
    - No part has negative size.
    - Prisms carry their marks.
    - The tracer's scene excludes `PreviewOnly` prims.
    - A render of the sample still converges, with a time measured against the baseline.
  - Runtime: Xvfb captures in Furnish, Refine and Construct, light and dark, at 1× and 4× crops over a sofa, a kitchen run, a window, a door and a stair. Frame log within budget.

## Design Brief

- **Tones** (anatomy tokens, derived from the canvas theme so both themes work):
  - Paper is the canvas background.
  - Top: light theme, paper mixed 60% toward white; dark theme, paper lifted 5%.
  - Four shades from paper: light theme 3%, 6%, 9% and 12% darker; dark theme 2%, 4%, 6% and 8% darker.
  - Clay faces use these exactly.
  - Finished faces multiply the material's colour by the tone's ratio: top 1.00, then 0.94, 0.88, 0.82 and 0.76, a little wider than paper so colour keeps its volume.
- **Ink:**
  - The theme's `OnSurface` (graphite in light, near-white in dark).
  - Silhouette ("hi") 0.9 px at 0.85 alpha.
  - Crease ("faint") 0.6 px at 0.28 alpha.
  - Marks ("lo") 0.6 px at 0.45 alpha.
  - Screws and rivets are dots of 0.5–0.9 px radius at 0.6 alpha.
  - Finished faces take the same ink at 0.8× alpha, so colour stays the subject.
- **Halo:** the soft shadow under every floor-standing piece stays, tuned to the kit's halo (light 0.32, dark 0.9 opacity, offset 3 px down). Wall-hung pieces get a halo on the wall.
- **The one lit accent:** the selection. Its faces lift toward white (dark theme: toward `OnSurface`), and its silhouette is drawn in `Primary` at 1.4 px. Hover is the same silhouette at 0.6 alpha. No hidden edges are drawn: the kit has no wireframes.
- **Unchanged:** ground, sweep and light. The dot grid stays as the "faint" floor grid; the clay-to-finish sweep, sun patches, sun-path diagram, gizmo, pills and section poché are unchanged.
- **Density** (examples; every piece follows the same vocabulary):
  - Sofa: plinth rail, 4 glides with feet, frame, seat deck, cushions with piping marks and 2 buttons each, back cushions, arm boxes with caps, stitch lines. 40+ parts.
  - Cabinets (sideboard, TV console, kitchen run, vanity, wardrobe, nightstand): plinth or legs with feet, carcass sides, top with an overhang, doors or drawers as separate fronts with a 3 mm gap, hinges, pulls (2 posts + a bar), a back panel, screws on the hinge plates.
  - Tables: top with a bevel, apron rails, legs with feet, corner blocks, screws.
  - Lighting: base disc, stem collars, knurl lines, shade rings.
- **Architecture:**
  - Walls: skirting on every room face (8 cm × 1.5 cm) and a top cap seam.
  - Floors: plank seams with staggered butt joints, tile grout grids, herringbone zig-zags and terrazzo expansion joints, from the floor material's pattern. Marks only.
  - Windows: frame, two sashes with glazing beads, a mullion, a handle, a stool and an apron.
  - Doors: architrave, leaf with four panel grooves, a lever handle on a rosette both sides, three hinges, a threshold.
  - Columns: plinth, shaft, capital band.
  - Stairs: treads with nosings, risers, two stringers, a handrail on newel posts with balusters on the open side.
- **Plan view:** furniture parts drawn top-down in paper with graphite ink, sorted by height, lower parts in lighter ink. Top-face marks (cushion seams, drawer lines) show on the tops they lie on. Floor seams in faint ink. Walls keep their poché.

## Interaction Brief

- **Flows:** unchanged. Every stage, tool and gesture works as before. The look changes and the parts multiply.
- **Picking:** unchanged: any part of a piece picks the piece. A mark picks nothing.
- **Selection feedback:** the lit accent replaces the blue wash. A ghost while placing keeps its wash (`Primary`, or `Error` on a conflict), because it isn't a real object yet.
- **States:** an empty project draws only the dot grid. A section cut clips faces and their marks the same way.
- **Motion:** the clay-to-finish sweep crosses the inks as well as the fills. No new motion.
- **Accessibility:**
  - Silhouette ink keeps at least 3:1 against both tones of every face in both themes.
  - Reduced motion: unchanged.
- **Runtime verification:**
  1. Furnish, Refine and Construct at 1440, light and dark.
  2. 4× crops of a sofa, a kitchen run, a window, a door and a stair.
  3. Select a piece, then place a ghost.
  4. Cut a section.
  5. Frame log within budget.
  6. Render the sample and compare the time with the baseline.

## Implementation Plan

1. Core: `Line`, `Dot`, `Detail`, prim marks, the scene builder carrying them, `PreviewOnly` skipped by the tracer, tests. Commit.
2. Painter: mesh edge neighbours, marks on faces, tones, ink, the lit selection, the halo. Verify on today's parts. Commit.
3. Furniture: the helpers, then each category rebuilt (seating, tables, storage, beds, lighting, kitchen and bath, décor), with density tests. Commit per two categories.
4. Architecture: skirting, floors, windows, doors, columns, stairs. Commit.
5. Plan view to match. Commit.
6. Tracer: measure, tune if needed. Commit.
7. Verify both themes and the budget, update this addendum's As built and the README, push.

## As built

- **Furniture is built with a small `Rig`.** Each piece adds solids and the marks that lie on them in one place, so a mark always follows its solid: it turns with a turned box (`Part.Turn`) and is dropped with the solid when a piece is shrunk past what it allows. Pieces run from 40 to several hundred parts. Hardware (hinges, screws, glides) is `Detail`: preview only.
- **The room's joinery lives in `Fabric`** (`Roomwright.Core.Scene`), beside the scene builder:
  - Skirting is mitred and breaks at doorways, stairs and columns.
  - Windows have frames, sashes, glazing beads, a handle, a cill and a stool. The stool has no horns, so it ends flush with the reveal.
  - Doors have linings, stops, a threshold, architraves on plinth blocks and a panelled leaf with its hardware.
  - Columns have a plinth, an astragal and a capital.
  - Stairs have nosed treads. A walled side gets a closed string. An open side gets newels, two balusters a tread and a sloped rail; the string and the rail are `BoxPrim`s, since a sloped part isn't a plan prism. The spandrel under an open flight is matchboarded, with boards set off the joints between its stacked blocks.
- **Floor seams follow the texture's pattern.** `Textures.Seams` traces the joints the procedural texture draws, in the same units, for the 3D marks and the plan, and `Textures.SeamsIn` clips them to a room. A terrazzo's divider strips are brass in the texture, so they show in a render too.
- **The plan and the model agree on a stair's sides.** `PlanModel.WallAlongside` decides whether a stair side has a wall beside it, and both the 3D fabric and the plan call it.
- **The preview mesh hides what the eye can't see.**
  - Contact culling: a side pressed flat against another prism, a top pressed under another prism's bottom, and a bottom resting on a top are dropped.
  - Flush joints: the joints between flush stacked blocks aren't stroked. Before this, every joint was stroked twice and read as a dashed line.
  - Long boxes are tiled every 25 cm along their length (`BoxCell`), so a nosing or a rail sorts against its neighbours piece by piece.
- **Faces near walls sort by plane separation.** The painter's centroid order fails for thin parts against big wall tiles. A face lying just in front of a wall tile that faces the eye (within 15 cm) paints after it; a face just behind one (within 40 cm, such as a frame set back in its opening) paints before it. Hosts were only found for the section cut before this pass; they now apply in every view.
- **Finished faces pick their ink by contrast.** A finished face takes the paper or the graphite ink by its colour's luminance, blended across mid tones: dark ink on linen and white walls, light ink on black leather, in both themes. Without it, light ink vanished on cream fabrics in the dark theme.
- **The plan keeps its drawing-set conventions and adds the joinery.** Furniture is drawn top-down in paper with graphite ink, sorted by height, lower parts in lighter ink, with top marks on the parts they lie on; a part with a finish keeps its tint. Floor seams are faint ink, clipped to the room. Stairs show grip grooves, the closed string or the balustrade (rail, baluster dots where the model sets them, newels). Columns show a plinth ring and a dotted capital. Windows show stools, jambs and a mullion; doors show a 40 mm leaf and architraves. Marks fade out between 40 and 20 px per metre.
- **The tracer keeps its pace.**
  - Traced prims grew from 363 to 667 on the sample, and from 340 to 616 on a scene with a stair and a column. The BVH (binned SAH) handles that with 10–18% more node visits.
  - The closest-hit walk now tests each box once: a pushed node carries its entry distance, so a pop is a comparison. That takes about 7% off a trace, with bit-identical pixels.
  - Net, renders sit within run-to-run noise of the pre-anatomy build (320 × 200, six passes, single thread, best of three; noise about ±10%). A Draft of the sample takes 5 s in the app.
- **The preview stays inside its budget.** Frame log at 1×, Furnish, orbiting: about 2,500–2,900 faces and 2,000–2,500 marks a frame, 6.5–9.4 ms paint once settled (24.6 ms over the first 30 frames, which include the stage transition). Budget: 15,000 faces and 25 ms.
- **Verified** on Xvfb at 1× and 2× (crops up to 12×), light and dark: Construct, Furnish and Refine in 3D and plan, the library thumbnails, the stair, door, window and column at close range, a selection, a placing ghost behind the balustrade, a section cut, and a Draft render.

## Unresolved Questions

- Should the Render stage's camera preview (`Shaded` look) also take the anatomy ink, or stay a soft lit model as a lead-in to the path tracer? Built as assumed: it takes the same tones and ink, so every preview reads as one drawing.
- Marks don't reach the path tracer. Floor seams already come from the texture's pattern, so the boards show in a render, but cushion seams, panel grooves and screws don't. Should the larger ones (panel grooves, door gaps on built-ins) become geometry?
- Ink weight at small zoom: built as assumed, marks fade out between 40 and 20 pixels per metre. Is that the right range on a phone?

# Addendum: door types, stairs down, units, counters and snapping

Five requests from one session, built in this order with one commit each:

1. Doors come in types: sliding, French and collapsing (read as bifold/folding).
2. A stair can go down, toward a basement, as well as up.
3. Lengths show in the unit the user picks: m, cm, mm, feet and inches, or inches.
4. Kitchen counters come in preset sizes, plain ones without a sink or a hob.
5. Snapping: pieces join each other.

## Where it stands

- **Doors:** every door is one panelled leaf on hinges. `SwingToNormalSide` and `HingeAtEnd` pick its side and hand. Five places repeat the swing geometry: the plan, the 3D overlay, the 3D leaf, the Study swing and the TestFit throat.
- **Stairs:** a stair always rises from the floor it stands on. Floors are one polygon per room. The ground is an infinite plane just under the floors.
- **Units:** the model is in metres and `Units` formats every length, about 40 callers. Some callers append " m" themselves; checks, the cursor readout, the title block and the test-fit figures format their own text. Typed entry already accepts m, cm, mm, ft and in.
- **Counters:** the one "Kitchen counter" always has a sink, plus a hob from three bays up. Pieces resize in 1 cm steps.
- **Snapping:**
  - Grid, Walls, Angles and Guides chips.
  - A wall-hugging piece snaps flush to a wall face but skips every neighbour snap, so two counters on one wall never butt together and a run never meets the run on the next wall.

## Architecture Brief

- **Door types (Core):**
  - `enum DoorType { Hinged, French, Sliding, Bifold }`. `Opening` gains `DoorType DoorType = DoorType.Hinged` as its last positional parameter. Files without it load as hinged; the format stays 2.
  - `Roomwright.Core.Plan.DoorGeometry.Of(wall, opening)` is the one place a door's plan geometry lives:
    - `Leaves`: the open-position quads.
    - `Arcs`: the swing arcs.
    - `Ghosts`: dashed outlines, such as a sliding panel's closed position.
    - `Clear`: convex keep-clear zones.
  - The plan painter, the 3D selection overlay, `Study` (`DoorStudy.Sweeps` replaces `Swing`) and `TestFit` (clear zones become walkways) all read it. `Fabric` builds the 3D leaves from the same constants (`PanelCount`, `FoldAngle`, park range).
  - The four types:
    - **Hinged:** as today.
    - **French:** two leaves, each half the clear width, hinged at both jambs, glazed. `HingeAtEnd` does nothing.
    - **Sliding:** a surface (barn-style) panel on a top track. `SwingToNormalSide` picks the face it runs on; `HingeAtEnd` parks it past the far jamb. Its clear zone is a 10 cm strip over the park and the opening. Checks add "Sliding door runs past the wall end" and "Sliding door parks over the window/door".
    - **Bifold:** 2 panels up to 1.0 m clear, else 4 (a pair at each jamb). Panels are drawn folded at 60°. Its clear zone is the clear width deep by one panel.
  - **Decision:** additive enum field with a default.
    - Reason: every saved project keeps loading, and windows and passages ignore it, as they already ignore swing and hinge.
    - Tradeoff: one field that means nothing on two of the three opening kinds.
- **Stairs down (Core):**
  - `enum StairDirection { Up, Down }`; `Stair` gains `StairDirection Direction = StairDirection.Up`.
  - The stair's local frame is unchanged: local −y is the end on this floor, and travel runs toward +y.
  - `Rise` stays floor to floor; for a down stair it is the depth to the floor below. Landing, riser, going and width checks are the same; the landing check names the head of a down stair.
  - `Fabric.Stair` builds a down flight as the same flight mirrored end for end and lowered by `Rise`. A stairwell lining goes round the hole below the floor, both sides take closed strings, and a floor-level guard runs along each side not against a wall and across the far end (posts, rails at 1.0 m and a bottom rail, balusters under 10 cm apart).
  - Holes: `FlatPolyPrim` and `GroundPrim` gain `Holes`. The scene builder cuts each down stair's footprint from the floor of the room it stands in and from the ground, so the path tracer sees down the well.
  - The preview painter paints floors first (layer 0), so it needs no hole. Any face lying wholly below the floor is clipped to the projected wells, so nothing under the floor shows except through a stairwell.
  - **Decision:** mirror and lower the existing flight.
    - Reason: one flight builder, already tuned and dense, serves both directions.
    - Tradeoff: the basement itself isn't modelled; the well ends at its lining.
- **Units (Core + app):**
  - `enum UnitSystem { Metres, Centimetres, Millimetres, FeetInches, Inches }`; `Project.Units` (init, default `Metres`). It changes through `Commit`, so it saves with the project and undoes like any setting.
  - `Units` gains explicit overloads that take a `UnitSystem`, and an ambient `Units.Display` the editor sets from the committed document. Core analysis (`Checks`) formats with `project.Units` explicitly and never reads the ambient value.
  - The formatters:
    - `Dimension`: a bare drawing label.
    - `Length`: a label with its unit.
    - `Field`: entry precision with its unit.
    - `Fine`: risers, clearances and sweeps (mm in m and mm, cm in cm, inches in imperial).
    - `Area`: m² in metric, ft² in imperial.
    - `Spoken`: for automation names.
  - Imperial rounds to the nearest ¼ inch, in `11'-2½"` form; the bundled fonts carry ¼ ½ ¾ but not eighths.
  - `TryParseLength` takes the unit system:
    - A bare number reads in that unit. Feet and inches reads bare numbers as feet; metres keeps today's rule that 100 or more reads as cm.
    - It also accepts `11'-2"`, `2 1/2"` and ¼ ½ ¾.
  - The inspector commits a length only when its text changed, so a rounded display never rewrites the model.
  - **Decision:** units per project.
    - Reason: the drawing opens in the units it was drawn in, as in SketchUp or Revit.
    - Tradeoff: a new project starts in metres.
  - **Decision:** an ambient display unit for the app layer.
    - Reason: about 40 call sites in painters and views would otherwise thread one value through.
    - Tradeoff: static state, so tests use the explicit overloads only.
- **Counters (Core catalog):**
  - New `Counter` builder: plinth, carcass, fronts in bays (a drawer over a door in narrow bays, drawer stacks and pairs in wider ones), worktop and upstand. No sink, no hob.
  - Library presets `counter-60`, `-90`, `-120`, `-180`, `-240` (60–240 cm wide, 62 cm deep, 92 cm high), all named "Counter". The tile caption shows the size in the current units.
  - The old piece is renamed "Sink & stove" (its id stays `kitchen-run`), short enough for one line in a library tile.
- **Snapping (Core):**
  - `SnapSettings` gains `Pieces` (default on). It takes over neighbour alignment from `Guides`, which keeps wall-drawing guides.
  - `Snapper.SnapItem` for a wall-hugging piece slides along its face and snaps each end to the nearest stop within tolerance. Stops are the face's ends, the ends of other pieces against the same face, and the front of a piece against the next face (the inside corner of an L). A guide marks the joint.
  - `Snapper.SnapSize` snaps a resize to the nearest stop, else to the cabinet module for kitchen pieces (15 cm, or 3 in in imperial), else to 1 cm as today.
- **Testing:**
  - Unit tests:
    - Door geometry per type: leaf counts, clear zones, sweeps in Study, the sliding park checks, JSON round trip with and without a type.
    - The stair direction round trip, the frame and the floor holes in the scene.
    - Units format and parse per system, including round trips and ¼-inch rounding.
    - Counter presets exist and build with no sink or hob parts.
    - Snap joints: butt, corner and L-corner, and resize to a stop and to a module.
  - Runtime: Xvfb screenshots of each feature in plan and 3D at 1440, a 1024 check, and a Draft render of a down stair.

## Design Brief

- **Door symbols in plan:**
  - Hinged: as today.
  - French: two 40 mm leaves and two arcs that meet at the centre.
  - Sliding: the panel parked on its face in paper fill, its closed position dashed, and the track as a hairline.
  - Bifold: the folded panels as a zigzag of thin leaves.
  - Every type keeps the same ink, paper and stroke weights as the hinged leaf.
- **Doors in 3D:**
  - French leaves: stiles and rails with glass in lites (two columns when a leaf is 55 cm or wider, five rows) and a lever on each meeting stile.
  - Sliding: a planked panel with a flush pull, hung on two straps and wheels from a black-metal track above the head architrave, with a floor guide.
  - Bifold: panels with two raised fields each, pivots and a head track.
  - Door finish on the panels, frame finish on hardware and glazing bars.
- **Stairs down:** in plan, every tread drawn in full (all below the cut plane), a "DN" arrow from the head, and the guard drawn as a double line along the open edges and the far end. In 3D, treads seen down the well, a lining in the trim finish, and the guard in trim with a rail in the tread finish.
- **Units:**
  - A status bar button after the snap chips shows the current unit as `m`, `cm`, `mm`, `ft-in` or `in`.
  - It opens a menu like the style menu: one row per unit with its name, a sample ("3.42 m", "342 cm", "3420 mm", `11'-2½"`, `134¾"`) and a check on the current one.
  - Labels in the plan stay unitless in metric, as a drawing set does.
- **Counters:** the same anatomy density as the kitchen run: carcass reveal lines, 3 mm front reveals, bar pulls, a worktop belt line and an upstand.
- **Snapping:** joints show as the existing dashed guide, across the joint. No new colours.

## Interaction Brief

- **Doors:**
  - Select a door; the inspector's "Door" section shows a Type choice (Hinged, French pair, Sliding, Bifold) and the toggles that apply to that type:
    - Hinged: "Opens to the other side", "Hinge at the far jamb".
    - French: "Opens to the other side".
    - Sliding: "Runs on the other face", "Parks past the far jamb".
    - Bifold: "Folds to the other side", plus "Folds to the far jamb" with two panels.
  - R and the context bar's flip button cycle only the states that change something.
  - A type change is one undoable commit ("Make it a sliding door"). New doors are hinged.
- **Stairs:** the stair inspector gains "Goes" (Up, Down), one undoable commit. The Construct stair tool places an up stair as today. Checks and test fits treat a down stair's footprint as solid.
- **Units:**
  - Picking a unit commits "Show lengths in feet and inches" and every label, field, readout, check and toast redraws at once.
  - Typing follows the unit: in feet and inches, "11" means 11 feet and `32"` means 32 inches; any explicit unit always wins.
  - Field errors quote the limits and examples in the current unit.
- **Counters:** drop from the library like any piece; they hug walls. Resize snaps to modules and stops; Alt keeps free 1 mm steps, as it does today.
- **Snapping:**
  - The "Pieces" chip toggles neighbour snapping; Alt while dragging skips every snap, as today.
  - A counter dragged along a wall clicks into the corner, against the last counter, and against the front of the run on the next wall.
- **Accessibility:** the unit button and menu rows have names ("Units: feet and inches"); automation names for sizes use spoken units ("60 by 62 centimetres").
- **Runtime verification:**
  - Each door type selected in plan and 3D.
  - A down stair in plan, 3D and a Draft render.
  - The unit menu, plus plan, inspector and checks in ft-in and cm.
  - Three counters snapped into an L.
  - App log free of errors; autosave restored.

## Implementation Plan

1. Door types: Core geometry, model, Study, TestFit, checks, tests. Then plan, 3D, inspector, sample. Verify, commit, push.
2. Stairs down: model, fabric, holes, painter clip, plan, inspector, checks, tests. Verify, commit, push.
3. Units: Core formatters and parser with tests, project field, ambient display, every call site, the status bar menu, inspector commit guard. Verify, commit, push.
4. Counters: builder, presets, rename, tests. Commit with step 5.
5. Snapping: run stops, resize stops and modules, the Pieces chip, tests. Verify counters and snapping together, commit, push.

## As built

**Door types.** `Opening.DoorType` (Hinged, French, Sliding, Bifold) is a last positional parameter with a Hinged default, so older files load unchanged. `DoorGeometry.Of(wall, opening)` returns the leaves, lines, ghosts and clear zones; the plan, the 3D swing overlay, Study's door sweeps and test-fit walkways all read it.

- Plan: open leaves as paper boards, swing arcs and the sliding track as thin lines, a sliding panel's closed position dashed.
- 3D: French leaves are glazed (stiles, rails, glazing bars and beads, a moulded bottom rail). A sliding panel is a planked board with a brace, hung from a flat-bar track on spacers by two strap hangers, with end stops, a pull on its leading edge and a stay roller; its doorway has no stops and no threshold. Bifold panels stand folded at 60° in the opening, hung from a track in the lining head, with knuckles at the pivots and folds and a knob on the leading panel.
- Checks: the swing figure names what each type sweeps. A sliding panel that runs past its wall's end is a fix; one that parks over another opening is a review.
- Inspector: a "Door" section with a Type picker and the toggles that type uses. A French pair and a four-panel bifold have no hand, so R and the inspector only change their side.
- The sample loft keeps its hinged doors, so existing checks and test fits read the same.

**Display units.** `Project.Units` (Metres, Centimetres, Millimetres, FeetInches, Inches) is an `init` property with a Metres default, so older files load in metres; the model itself stays in metres. Changing it is one undo step ("Show lengths in feet and inches").

- `Units` formats every length from the project's units: `Dimension` (plan strings), `Length` (with the unit), `Field` (inspector), `Fine` (clearances, at 1 cm or ¼"), `Area` (m² or ft²) and `Spoken`. Feet and inches round to the nearest ¼" and carry (`11'-1¾"`, `0'-6"`). `Units.Display` is the ambient copy for UI readouts; it is set wherever the document changes. Checks take the unit from the study's project, so their text is testable without UI state.
- Typed lengths accept any unit whatever the display: `3.4 m`, `340 cm`, `11'-2"`, `11' 2 1/2"`, `134"`, `11 ft`. A bare number reads in the project's units (feet in feet-and-inches, and in metres a value of 100 or more reads as centimetres, as before).
- An inspector field only commits when its text changed, so tabbing through a rounded imperial value never rewrites the model.
- The status bar has a units button after the cursor readout. Its menu shows each system with a 3.4 m sample and a check on the current one. Below 1080 px the "SNAP" caption gives way so the title block keeps its area, as the layer bar's "SHOW" caption does.
- Furniture tiles show sizes in inches in feet-and-inches mode: catalogs size furniture in inches, and two feet-and-inches values overflow a 110 px tile.
- The scale bar steps in 2', 3', 5', 10', 20' and 50' in imperial.

**Stairs down.** `Stair.Direction` (Up, Down) is a last positional parameter with an Up default, so older files load as up stairs. Travel runs along local +y from the end on this floor, so `Start`, `End` and `Travel` (renamed from `Bottom`, `Top` and `Up`) mean the same for both directions; `Rise` is floor to floor either way. Changing direction is one undo step ("Make the stair go down").

- 3D: `Fabric.Stair` builds a down flight as the up flight turned end for end and sunk by `Rise`, with its ceiling at this floor, so treads, strings and nosings are the same code. Closed strings run on both sides. A 30 mm trim lining boxes the well from this floor to the one below, and `Fabric.WellOf` (the footprint grown by the lining) is the hole cut from the room floors it reaches and from the ground. The guard stands on the well's edge along each side without a wall and across the far end: 70 mm posts at the corners and at most 1.2 m apart, and in each bay a top rail at 1.0 m in the tread finish, a bottom rail at 100 mm and balusters with gaps under 100 mm.
- Path tracer: `FlatPolyPrim.Holes` and `GroundPrim.Holes` let rays through the well, where the lining stops them.
- Preview: faces wholly below the floor draw first, clipped to the wells' openings on screen; floors draw over them with their holes cut out. Floor seams stop at the well. A board under 30 mm thick only counts as a rug at floor level, so tread boards below it keep their sides.
- Plan: a down stair lies wholly below the 1.2 m cut, so every tread is solid and there is no break line. The walking line runs from a dot and "DN" at the head to the arrow at the far end. Closed strings line both sides, and the guard is a banded double line along the open sides and the far end.
- Inspector: "Goes" (Up, Down) as a segmented switch at the head of the Flight section; the subtitle says "up" or "down". The stair tool still places an up stair.
- Checks: the landing check tests the end on this floor and calls it the head of a down stair. Study, walk mode and test fits keep treating the footprint as solid; the guard's 70 mm outside it is not counted.

**Overview cutaway.** A wall between two rooms always turns one side away from an outside camera, so the old rule dropped every partition to the 25 cm curb and the rooms merged into one floor. Now only outside walls facing away drop to the curb (`Cutaway.CurbHeight`); a partition that hides a room stops at 1.2 m (`Cutaway.PartitionHeight`), the height the plan is cut at, so each room keeps its outline and the furniture behind it stays in view. Wall-mounted items are hidden only where they rise above their wall's cut, so a mirror on a cut partition goes and a low print stays. The preview and renders share the rule; Eye level and Walk still cut nothing.

**Counters.** `counter-60`, `-90`, `-120`, `-180` and `-240` are plain counters built by `Furniture.Counter`. Bays are about 60 cm: a drawer stack at the start of a run of two or more, two pan drawers at the end of a run of three or more, and between them a drawer over a door (or over a pair where a bay is wider than 75 cm).

- The sink run is named "Sink & stove". "Counter with sink and hob" wrapped onto two lines in a 110 px tile and pushed the size off it. Tile names are now held to one line.
- Plain counters share the sink run's 1.0 m work aisle and its style finishes (`InteriorStyles.ForSlot` and `Clearances.For` map them to `kitchen-run`).
- A kitchen with plain counters but no sink run is told "has no sink"; with neither, "has no counter or sink".
- Both builders gained a plinth floor seal. It is a real part, and it brings the 60 cm counter to the 40-part floor.

**Snapping.** `SnapSettings.Pieces` (the "Pieces" chip, on by default) owns neighbour alignment, and `Guides` keeps to wall drawing.

- A wall-hugging piece slides along its face to the nearest joint within tolerance: the face's centre, either end of the face, or the end of any piece in its strip. The strip is the band the piece stands in, so a run on the next wall that fills the corner counts, and its front is where an L turns.
- A joint that would push the piece into a neighbour is skipped. Pieces that don't overlap in height (wall cabinets over a counter) don't stop each other.
- A dashed guide marks the joint. Alt skips every snap, as before.
- Resize, from a plan corner or the 3D width handle: the moving end stops at a joint within tolerance (`Snapper.SnapWidth`), else the width rounds to `Snapper.ModuleFor` (15 cm for counters, the sink run, wall cabinets and the island, 3 in in imperial; 1 cm for everything else). Alt keeps 1 mm steps. Depth still rounds to 1 cm.
- Verified in the app on an empty 5 × 4 m kitchen:
  - A 2.40 placed 2.5 cm off the corner landed at the face (0.075).
  - A 0.90 placed 7 cm past it butted at 2.475.
  - A 1.20 on the west wall started at the 2.40's front (0.699).
  - Resizing the 0.90 toward the east wall stopped at the wall (2.45) and away from it rounded to 1.35.

**Skirting behind pieces.** A wall-hugging piece stands 4 mm off the wall, inside the 12 mm skirting, so the board's bead line was painted across pieces in front of it (the sample's fridge showed it too). The skirting now stops wherever a piece that rises past it stands in it, as a fitter cuts it round a run of cabinets. Rugs and wall-hung pieces don't stop it, and a hidden piece doesn't either.

## Unresolved Questions

- "Collapsing doors" is built as bifold (folding) doors. If you meant something else, such as pocket doors that slide into the wall, that is a further type.
- Sliding is built as a surface (barn-style) panel. Should pocket and two-panel patio sliders be types too?
- Should a new project start in the last unit used, rather than metres?
- Should the Overview have a walls control (up, cutaway, down) for when the automatic cut isn't the view you want?
- A down stair's well shows only through its opening, and nothing models the floor below. Should a section view through the well show the flight in elevation?
- Should the stair tool offer Up and Down while placing, rather than only in the inspector?
- Counter presets are metric modules (60–240 cm). Should imperial projects get 12–96 inch presets instead?
- Should there be a sink-only counter and a hob-only counter beside the plain counters and the sink & stove?
- Searching "counter" finds the plain counters but not "Sink & stove". Should search also match a few keywords per piece?
- Snapping now covers pieces along walls. Should doors and windows also snap to room corners and line up with each other?
- Should freestanding pieces (an island, a peninsula) butt end to end as wall pieces do? Today they only line up their edges and centres.

# Addendum: Fix walls

## Where it stands

- Every wall edit goes through `WallGraph.Normalize`. It merges ends closer than 3 mm, splits walls where an end lands on another wall or where two walls cross, and drops zero-length and exact duplicate walls. Exact collinear overlaps are already split and deduplicated there.
- Nothing joins ends that miss by more than 3 mm. A wall drawn with snapping off, or by a cursor just outside the snap radius, can stop a few centimetres short of a corner or another wall, or run a few centimetres past it. A room then fails to close, or a stub sticks out past the corner.
- Two walls drawn side by side with less than their thickness between them overlap in plan and in 3D, and Normalize keeps both.

## Architecture Brief

- **`Roomwright.Core.Plan.WallFix` (new, pure):**
  - `Fix(Project) → WallFixResult(Project Project, IReadOnlyList<WallFixMark> Marks)`. `WallFixMark(WallFixKind Kind, Vec2 At)`, with `WallFixKind { Gap, Overshoot, Overlap }`. The result carries counts and a one-line summary.
  - `Reach = 0.25 m`: the farthest a wall end moves. It is larger than any wall thickness the app offers (5–60 cm walls are rare above 30 cm) and smaller than the narrowest passage a gap could stand for.
  - Passes, each followed by `Normalize`, each repeated until it finds nothing (capped):
    1. **Overlaps:** two walls within 3° of parallel whose centrelines are closer than half their thicknesses added, and whose spans overlap along the keeper by more than 2 cm. The keeper is the structural wall, then the longer one. The other wall's ends move square onto the keeper's centreline. Wall ends joined to them move too, so corners stay joined. Normalize then splits and deduplicates the collinear overlap, and openings on the merged wall go to the keeper.
    2. **Overshoots:** a wall piece no longer than `Reach` with one loose end whose other end is a junction of three or more walls, one of which carries straight on from it (within 3°). It is the stub left past a corner or past a crossed wall, and is removed. A stub that holds an opening is kept.
    3. **Gaps:** a loose end is a wall end no other wall touches. For each loose end, the candidates are:
       - another loose end within `Reach` on a wall at least 10° off its own: both ends move to where the two centrelines cross, when that point is within `Reach` of both. Near-collinear ends meet at their midpoint; parallel ends set apart are left alone.
       - a joined corner within `Reach`: the end moves onto it.
       - another wall's body straight ahead within `Reach`: the end extends along its own wall onto that centreline. A hit within 15 cm of that wall's end defers to the corner or loose-end candidates, so no sliver wall is made.
       The cheapest move over all loose ends wins (the summed distance the ends move). It is applied, and the search runs again, so the nearest gaps close first.
    4. Overshoots once more, then a final `Normalize`.
  - Moving a wall end keeps its openings where they are in the plan: their offset is re-measured from the new A end.
  - Furniture, columns and stairs stay put. The largest move is 25 cm.
  - **Decision:** a separate pass on demand, not tighter normalization on every edit.
    - Reason: 25 cm is far too wide to apply silently while someone draws; the user asks for it, sees what moved and can undo it.
    - Tradeoff: the plan can stay untidy until someone presses the button.
- **App:**
  - `EditorViewModel.WallFixPreview`: the result of `WallFix.Fix(Committed)`, cached against the committed walls, so the button knows whether there is anything to fix and what.
  - `FixWallsCommand` commits the fixed project as one undo step ("Fix walls"), shows a toast with the summary and Undo, and flashes the marks on the plan.
  - `WallFixMarks` (VM): the marks shown on the plan, set while the button is hovered or focused and for 1.6 s after a fix.

## Design Brief

- **Button:** a tile in the Construct library under a new "Tidy" section after Structure, in the same tile style as the tools: a wrench-style glyph, "Fix walls" and a caption that says what it would do ("2 gaps and 1 overlap to fix") or "Every wall end is joined" when there is nothing to do.
- **Marks:** on the plan, a ring at each spot: 14 px radius, 2 px stroke with a soft 6 px halo, in the primary ink. A gap's ring sits where the ends met; an overshoot's at the junction it was trimmed back to; an overlap's at the middle of the shared span. A small mono label beside each ring says "gap", "overshoot" or "overlap".
- Marks use the theme's primary ink, which reads on both paper tones.

## Interaction Brief

- **Flow:** Construct → hover "Fix walls" → rings show where it will act → click → the plan changes in one step, the rings pulse once and fade over 1.6 s, and the toast says "Fixed walls: closed 2 gaps, trimmed 1 overshoot · Undo".
- **Empty state:** the caption says "Every wall end is joined", and a click says so in a toast. It is never a dead click.
- **Undo:** Ctrl+Z restores the walls as drawn, in one step.
- **Keyboard:** the tile is a button in the tab order; focusing it shows the rings as hovering does. No new shortcut.
- **Reduced motion:** the rings show and then disappear with no pulse or fade.
- **Accessibility:** the tile's automation name includes the caption ("Fix walls, 2 gaps and 1 overlap to fix").
- **Runtime verification:**
  - Draw a room with snapping off so one corner misses by about 10 cm. Add a wall that stops short of another, one that overshoots a corner, and one drawn 3 cm beside another.
  - Check the caption counts, the rings on hover, the fix, the toast, the rooms closing (room count and areas) and Undo.

## Implementation Plan

1. Core `WallFix` with tests:
   - Corner gap and T gap.
   - Corner overshoot and crossing overshoot.
   - Parallel overlap.
   - A clean plan is unchanged.
   - A 40 cm gap is left alone.
   - Openings keep their plan position.
   - A freestanding wall far from everything is untouched.
   - A room closes after the fix.
2. View model command, preview and marks; the library tile; plan rings.
3. Verify in the app, document, commit, push.

## As built

**Fix walls.** `WallFix.Fix(project)` returns the fixed project with a mark for each change (gap, overshoot, overlap) and the two phrases the app shows ("2 gaps and 1 overlap to fix", "closed 2 gaps and merged 1 overlap"). With nothing to fix it returns the input project unchanged.

- Passes, as specified: overlaps merge onto the keeper's centreline; stubs past a junction are trimmed; loose ends join, cheapest first; stubs are trimmed again. Each step runs `Normalize`, so splits, duplicates and openings follow the existing rules. Moved ends re-measure their openings, so doors and windows stay put on the plan.
- 14 tests cover:
  - A corner gap, a T gap and a collinear gap.
  - A corner overshoot and a crossing overshoot.
  - A parallel overlap, and parallel walls with their faces touching (left apart).
  - A 40 cm gap and a freestanding wall (both left alone).
  - An end near a corner, and opening positions.
  - A combined case, and the sample apartment (clean).
- Library: a "Tidy" section after Structure with a Fix walls tile. Its caption is the pending phrase and its automation name includes it.
  - Hover or keyboard focus rings the spots on the plan: a primary ring with a soft halo and a mono pill naming the fix.
  - A click commits "Fix walls" as one step and toasts "Fixed walls: …" with Undo. The rings pulse once, hold, and fade by 1.6 s (with reduced motion they hold, then go). Hover and focus events from the click wait for the flash to finish.
  - The view model caches the preview against the committed walls and openings and recomputes it only when they change. The command always fixes the committed project afresh.
- Change from the Design Brief: the tile stays enabled when there is nothing to fix. Disabled tiles drop to 38% opacity, which made "Every wall end is joined" hard to read. A click then answers with a toast instead of being dead.
- Verified in the app on a copy of the loft with each fault drawn in: a corner gap, a partition 11 cm short of a wall, a 14 cm overshoot and a wall 3 cm inside another. The caption, hover rings, fix, toast, room detection (1 room → 3), Undo, Redo and 3D all checked out, and the app log shows no exceptions.

## Unresolved Questions

- Is 25 cm the right reach? A wall end left on purpose closer than that to another wall gets joined; undo puts it back.
- Should Fix walls also merge a straight run split into several walls into one wall, so it selects as one?
- Should two parallel wall ends that are set apart (a jog in a wall) be joined by a short wall?

# Addendum: four kitchen pieces

## Where it stands

- The kitchen part of the catalogue has the sink run ("Sink & stove"), plain counters, wall cabinets, an island and a fridge.
- That is not enough to draw a common North American kitchen: a sink with no hob beside it, a cooktop in the island, a wall oven with a microwave above it, and a tall pantry. Trying to draw a real kitchen from photos showed the gap.

## Architecture Brief

- Four library pieces in `Furniture.All`, category "Kitchen & bath":

  | Id | Name | Default size (m) | Built from |
  |---|---|---|---|
  | `sink-counter` | Sink counter | 1.2 × 0.62 × 0.92 | the base run, a sink front in the middle bay, sink and tap |
  | `island-cooktop` | Island with cooktop | 1.8 × 0.95 × 0.92 | the island, a cooktop base under a hob, knobs on the working side |
  | `oven-tower` | Oven tower | 0.76 × 0.62 × 2.13 | plinth, pan drawer, wall oven, microwave with keypad, doors over, crown |
  | `pantry` | Pantry | 0.6 × 0.62 × 2.13 | plinth, a lower and an upper door (pairs when wide), crown |

- The base run, the sink and the hob become shared helpers, so the sink run and the new pieces draw them the same way. The sink run and plain counters keep exactly the parts they have today.
- `Furniture.BaseOf(id)` names the piece another one is a variant of: plain counters and the sink counter → `kitchen-run`, the cooktop island → `island`. Clearances and style piece overrides read it in place of today's plain-counter special cases.
- Clearances: the oven tower needs 1.0 m for its door, the pantry 0.9 m for its doors.
- Checks, for a Kitchen room:
  - **Fix**, "has no sink", when it has neither the sink run nor a sink counter.
  - **Review**, "has no cooktop", when it has a sink counter but neither the sink run nor a cooktop island. A kitchen with no sink at all already has its Fix, so it isn't asked twice.
- Corner fix in the clearance study: a fitted kitchen piece (`Furniture.IsFitted`: the run and its variants, the tall cabinets, the fridge) no longer counts another fitted piece butted against its face as standing in its aisle. Before, every L-shaped kitchen read "0 in to the counter" at its corner. A counter facing the run across the aisle still counts.
- Snapping: the oven tower and the pantry resize on the 15 cm cabinet module, like every variant of the run and the island.
- Persistence is unchanged: pieces are stored by catalogue id.
- Tests: the anatomy suite covers part density and marks for free. New tests cover sizes, flags, where the sink and hob sit, the checks, clearances, style mapping and the resize module.

## Design Brief

- Same anatomy language as the rest of the kitchen: plinth with its floor seal, carcass with the back line, shaker fronts with a bevel line, bar pulls on posts.
- The cooktop sits on a cooktop base: a fixed false front over a pair of doors, the same front a sink base has.
- Appliances (oven, microwave, hob, sink and tap) take the `metal` slot, steel by default. The oven and the microwave show their windows as panels; the microwave has a dotted keypad, the oven a control strip with a display and knobs.
- Tall pieces end in a three-step crown kept inside their depth, so they line up with wall cabinets and don't poke through a wall.

## Interaction Brief

- The pieces show in the Furnish library under Kitchen & bath and place, rotate, resize and snap like any other piece.
- A kitchen drawn with a sink counter and a cooktop island passes the kitchen checks; a kitchen with only a sink counter is asked for a cooktop.
- No new controls, states or motion.
- Runtime verification: place each piece in 2D and 3D, check the kitchen checks list, and draw a real kitchen with them.

## Implementation Plan

1. Shared base-run, sink and hob helpers; the four builders and definitions.
2. `BaseOf`, clearances, checks, resize module.
3. Tests; full suite and a zero-warning build.
4. Draw a kitchen in the app, check plan and 3D, commit and push.

## As built

- `sink-counter`, `island-cooktop`, `oven-tower` and `pantry` as specified. Parts per piece at default size: 127, 207, 113 and 48; every one clears the 40-part floor at half and double size.
- `BaseRun`, `Sink` and `Hob` are shared. The sink run, the five plain counters and the island build exactly the parts they built before: their part lists were compared before and after at four sizes and are identical.
- The cooktop island keeps the island's layout with an odd number of bays, so a cooktop base sits under the hob. Its overhang shrinks to `depth − 62 cm` (0 to 30 cm), and its knee brackets only appear on an overhang of 15 cm or more.
- The cooktop check only asks a kitchen that has a sink counter: one with no sink at all already gets the Fix.
- Corner fix: a zone ignores another fitted piece that lies within 3 cm of its face.
- Tests: 7 new (225 in all), including an L-shaped run that no longer blocks itself and a galley counter 50 cm away that still does. The corner test fails without the fix.
- Verified in the app with a kitchen drawn from photos: an L of sink counter and counters, uppers, an oven tower set at 45° across the corner, fridge, pantry, cooktop island and a dining table. Plan and 3D look right, and the app log shows no exceptions.

## Unresolved Questions

- No rounded or angled island ends yet: the parts are boxes and cylinders.
- A dishwasher and a blind corner cabinet are still missing; a run of plain counters stands in for them.
- No mirrored sink counter: the sink sits in the middle bay, or in the first of two.

# Addendum: diagonal corner units and side-entry stairs

## Where it stands

- An oven tower set at 45° across a corner overlapped its neighbours: a rectangle turned in a corner leaves 62–70 cm deep counters standing 19–27 cm in front of its face.
- Real kitchens use a diagonal corner unit: a five-sided cabinet whose short returns line up with the runs on both walls and whose face cuts the corner.
- A stair going down whose head stands against a wall had no way in. The landing check wanted clear floor straight on, and the well's guard ran the full length of each open side.

## Architecture Brief

- **`PartKind.Wedge`**, appended after `Dot`: a box halved on the plan along one diagonal, a right-triangle prism. `Part.Sides & 3` names the plan corner it drops. `Part.PlanCorners()` returns three corners for a wedge, and every consumer that already reads `PlanCorners` (scene prisms, plan outlines, the anatomy plan, the clearance distance test) treats it like a box.
- **`Furniture.Corner(w, d, h, body)`** wraps any front-facing builder into a corner unit:
  - The room corner is local back-left. Each return is `ret = min(0.62, max(min(w, d) − 0.3, 0.4·min(w, d)))` deep, so a 62 cm run on either wall meets the ends of its face.
  - The face runs from `(w/2, −d/2 + ret)` to `(−w/2 + ret, d/2)`. The body is built at the face's width and as deep as the returns allow, then turned to face the room and moved there (`Moved`: marks are rotated, solids keep their box and take a `Turn`).
  - Two boxes and three wedges fill the space behind the body, so the footprint reads as one pentagon.
- Two pieces: `corner-oven-tower` (the oven tower's body) and `corner-pantry` (the pantry's), both 1.16 × 1.16 × 2.13 m. `BaseOf` maps them to `oven-tower` and `pantry`, so clearances, style overrides, snapping and `IsFitted` follow their base pieces.
- `corner-pantry-arched` ("Corner pantry, arched") is the corner pantry behind full-height doors, a pair when wider than 60 cm. A bead moulding runs round each door's upper panel, up both sides, over one round arch across the whole front and along the rail. The arch springs from the outer panel edges, rises to just under the crown, and the meeting stile splits it at its crown. A door under 1.2 m tall or an arch under 10 cm of radius keeps the plain shaker fronts. `BaseOf` maps it to `pantry`.
- **`Part.Roll`**, an optional angle after `Turn` (default 0): a box tilted about its centre in its own X/Y plane, from +X toward +Y, before `Turn` applies. `PlanCorners` covers its tilted width, mark placement follows the tilt, and `SceneBuilder` builds it as an oriented `BoxPrim`, so a curve on a face reaches the path tracer without stair steps. A tilted leg that starts where the one before it ends is joined to it (`JoinStart`/`JoinEnd`), so no end face or ink crosses the moulding.
- **`Rig.Bead(path, closed, width, z0, z1, slot)`**: a moulding along a path in the X/Y plane, one tilted box per leg, each lengthened by `width/2 · tan(turn/2)` at both ends to meet its neighbours at a mitre, the way the wall arches' bands are joined. Parts are not persisted, so house files are unchanged.
- **Side-entry stairs**:
  - `Stair.SideEntry` = `min(Width, Length)`: how far along the stair, from its end on this floor, a side entry stays open.
  - `PlanModel.WallAcrossEnd(stair)`: two of three probes just past that end land in a wall.
  - The landing check accepts clear floor straight on, or beside the end step on either side, `SideEntry` long.
  - When a wall closes a down stair's head, the well guard (3D and plan) starts `SideEntry` along each open side.
- Persistence is unchanged: pieces are stored by catalogue id, and stairs gain only computed members.
- Tests: corner geometry (face corners, footprint, turned parts, wedges), base-piece mapping, side landings and the open guard.

## Design Brief

- Same anatomy language as the base pieces: the turned body keeps its plinth, fronts, crown and appliances; the returns carry a faint toe line and crown line, and a shadow line where they meet the face.
- On the plan the unit reads as a pentagon with the turned body's outline inside it; the down stair's guard stops short of the head, leaving a visible gap in its double line.

## Interaction Brief

- Both corner units sit in the Furnish library under Kitchen & bath. They place, rotate and resize like any piece; against two walls they snap into the corner, and counters snap against their ends.
- No new controls. A stair set with its head against a wall gets no landing Fix while one side beside the head is clear.
- Runtime verification: the kitchen from the photos, with the corner oven tower between the end counter and the fridge, in plan and 3D; the down stair with its head on the west wall, in plan and 3D.

## Implementation Plan

1. `Wedge` kind, `PlanCorners`, scene, plan and test consumers.
2. `Corner` builder, the two pieces, `BaseOf`; tests.
3. Side landing in the check; `SideEntry`, `WallAcrossEnd`, the guard opening; tests.
4. Verify in the app, document, commit.

## As built

- Parts at default size: corner oven tower 122, corner pantry 81. Every part lies inside the footprint (0.0 mm outside at 1.16 × 1.16 and 1.4 × 1.0).
- In the kitchen from the photos, the end counter and the fridge meet the ends of the oven tower's face with no overlap, in plan and 3D.
- The stair with its head on the west wall clears the landing check through the dining side, and its guard opens there.
- Tests: 4 new (229 in all). The guard test fails without the opening.

## Unresolved Questions

- The clearance zone of a corner unit lies in front of its square footprint, not in front of its diagonal face.
- When the unit is not square (w ≠ d), a thin sliver behind the body stays open.
- An up stair entered from the side keeps its balustrade along the first tread.

# Addendum: common appliances

## Where it stands

- The kitchen library had counters, islands, an oven tower and a fridge, and nothing for the other appliances a remodel plans around: a dishwasher, a freestanding range, a hood, an over-the-range microwave, a washer and a dryer.
- In the 3D view, small parts standing off to one side of a wide face (the range's knobs on its control rail, the dishwasher's buttons) could sort behind that face and vanish. A carcass face set just behind a door could also paint over the door, hiding its window.

## Architecture Brief

- Six catalogue pieces under Kitchen & bath, all hugging the wall:

  | Id | Size (W × D × H) | Placement | Slots |
  |---|---|---|---|
  | `dishwasher` | 0.60 × 0.62 × 0.92 | Floor, surface | Finish (steel), Worktop (marble) |
  | `range` | 0.76 × 0.66 × 1.12 | Floor | Finish (steel), Grates & knobs (black metal) |
  | `range-hood` | 0.76 × 0.50 × 0.84 | Wall, 1.60 m | Finish (steel) |
  | `otr-microwave` | 0.76 × 0.40 × 0.42 | Wall, 1.42 m | Finish (steel) |
  | `washer`, `dryer` | 0.69 × 0.78 × 0.99 | Floor | Cabinet (white enamel), Door & dial (chrome) |

- The dishwasher is a variant of the run: `BaseOf("dishwasher")` is `kitchen-run`, so it shares the run's clearance, style overrides, fitted status and 15 cm module.
- The range is fitted. It satisfies the cooktop check and has a 1.0 m oven-door clearance; the washer and dryer have 0.9 m loading clearances.
- A new `enamel-white` material in the Metal group. Appliances avoid `white-lacquer`, which some styles remap to wood.
- `Rig.Circle(face, cu, cv, r, n)`: a closed ring of line marks on a face, for burner rings, dials, bezels and portholes. Cylinders stay vertical, so a washer's door is a square bezel carrying round rings.
- **Plan:** a piece whose elevation reaches the plan's cut height (1.2 m) draws dashed, like ceiling fixtures. This covers the hood, the microwave and wall cabinets.
- **3D depth order:**
  - `ModelMesh.FindPartHosts` links each face of a piece to the faces of the same piece it stands wholly in front of, within 8 cm. Pairs where each stands in front of the other are skipped: a concave corner, where neither can hide the other.
  - `MeshFace.HostLevel` is the longest chain of hosts behind a face, and the mesh lists faces by it.
  - The painter clamps a face's sort depth to just under its host's own sort depth for that frame, so a button stays after its panel even when the panel moved for the door behind it.
  - Section cuts reuse faces, so the linker first drops part hosts left from an earlier run.
- Tests: placement, footprints, the range's burners, cooktop height, knobs and backguard, the dishwasher as a run variant, clearances, the cooktop check, washer against dryer, and `Circle` closure.

## Design Brief

- Same anatomy language as the cabinets: feet or a toe recess, side seams, closed vent slots, buttons and knobs as real boxes with a pointer line and a bezel ring.
- **Range:** a storage drawer with a pull, then an oven door with a window, inner glass, a door seal, a badge and a bar pull. Above them, a control rail with five knobs, a cooktop with four burners of three sizes under two cast grates, and a backguard with a clock and vents.
- **Hood:** a canopy with lamps, a control strip and buttons, then a two-part chimney with vents and a wall bracket.
- **Microwave:** filter plates with louvres, a vent strip, a door with a window and a vertical pull, and a keypad.
- **Washer and dryer:** a kick belt, a service hatch, a dial with ticks and a display. The washer has a detergent drawer and hose ports; the dryer has a lint slot, an exhaust duct and a label plate. Each door is a chrome bezel with a rim, glass and an inner ring, on two hinges with a handle.
- Steel, black metal, white enamel and chrome; style changes leave them as they are.

## Interaction Brief

- The appliances sit in the Furnish library under Kitchen & bath. They place, rotate, resize and snap like the counters. The dishwasher clicks into a run in 15 cm steps.
- A range beside a sink counter clears the "no cooktop" check.
- No new controls.
- Runtime verification: an appliance test room, at 2× density in Light and Dark, close up in Walk mode, and on the plan. The Loft sample was checked for regressions from the depth-order change in Overview and close up.

## Implementation Plan

1. `Circle` mark, `enamel-white`, the six builders and definitions, `BaseOf` and `IsFitted`, clearances and the cooktop check; tests.
2. Plan: dashed pieces above the cut.
3. 3D: part hosts and host-first ordering in the mesh, host-relative sort depth in the painter.
4. Verify in the app, document, commit.

## As built

- Parts at default size (solids + marks): dishwasher 118, range 411, hood 53, microwave 127, washer 253, dryer 271.
- All five range knobs, the dishwasher's six buttons and the whole oven window draw at eye level. The same view on the previous build hid knobs 1 and 4 and the window's top third.
- Linking costs about 20–40 ms per mesh build in a Debug build for 3,000–5,500 faces, beside 40–80 ms for the existing wall hosts. Meshes rebuild only when the scene changes.
- Tests: 7 new (236 in all).

## Unresolved Questions

- Washer and dryer doors are square bezels with round rings, since cylinders are vertical only.
- The hood's default 0.84 m height ends below a 2.8 m ceiling; a taller chimney is a resize away.
- The preset eye-level camera in the Loft sample stands inside the living-room plant, whose leaf fills the view. This predates the appliances: the previous build shows the same frame.

# Addendum: island seating and a sink island

## Where it stands

- An island can carry a cooktop but not a sink, so a kitchen with the sink in the island can't be drawn.
- There is no counter-height seat. A dining chair at an island sits 25 cm too low, and Study reports it as overlapping the island.
- Planning five kitchen layouts for a real house hit both gaps.

## Architecture Brief

- Two library pieces in `Furniture.All`:

  | Id | Name | Category | Default size (m) | Built from |
  |---|---|---|---|---|
  | `counter-stool` | Counter stool | Seating | 0.42 × 0.42 × 0.86 | four steel legs, a footrest ring, aprons, an upholstered seat at 66 cm, a low padded back on the back posts |
  | `island-sink` | Island with sink | Kitchen & bath | 1.8 × 0.95 × 0.92 | the island, a sink base in the middle bay, the bowl toward the cook (-Z), the tap on the deck behind it with its spout toward the cook |

- `Island(w, d, h, cooktop, sink)` gains the sink flag. `Tap` takes a negative reach for a spout toward -Z.
- `BaseOf("island-sink")` is `island`, so it is spaced, finished and resized like the island.
- The island's clearance lists `counter-stool` as a companion: stools tucked under the overhang are not overlaps, as chairs at a table are not.
- Checks: a sink island counts as the kitchen's sink. "No cooktop" fires for any kitchen with a sink and no cooktop (sink run, cooktop island or range).
- Stools count toward the brief's dining seats, one each, as dining chairs do: a household that eats at the island or a peninsula sits on them. (First built so that only chairs counted; changed when a remodel put its dining at a counter-height peninsula.)
- A stool is a companion of the dining table, as a chair is: at a counter-height table the stools stand in its pull-out, so Study raises no "tight chair pull-out" for them.

## Design Brief

- The stool follows the dining chair's anatomy: square steel legs on glides, welds where the rails meet them, a belted seat with a welt panel and four buttons. Black metal frame, cognac leather seat.
- The sink island reuses the counter sink's rim, strainer and tap parts, mirrored to face the working side.

## Interaction Brief

- Both pieces sit in the Furnish library and place, rotate, resize and snap like their neighbours. No new controls.
- Runtime verification: a kitchen with a sink island and stools on the plan and in the 3D view.

## Implementation Plan

1. Builders, definitions, `BaseOf`, the companion and the checks; tests.
2. Verify in the app, document, commit.

## As built

- Parts at default size (solids + marks): counter stool 67, island with sink 192.
- Tests: 3 new (240 in all).

## Unresolved Questions

- A peninsula with seating still needs an island piece placed against a run; plain counters have no overhang.

# Addendum: arches, banquette, farmhouse sink and pantry shelves

## Where it stands

- Every door and passage has a square head. An archway or an arched door can't be drawn.
- A breakfast nook's bench has to be drawn as two sideboards. Study counts no seats on it and reports the table and the benches as blocking each other.
- The only sink base is an inset steel sink. An apron-front fireclay sink can't be drawn.
- A walk-in pantry has to be drawn with closed cabinets. There are no open shelves for food.
- A kitchen remodel for a real house needed all four.

## Architecture Brief

- **Arches.** `enum OpeningHead { Square, Segmental, Round }`. `Opening` gains `OpeningHead Head = OpeningHead.Square` as its last positional parameter. Files without it load square; the format stays 2.
  - `Height` stays the height to the top of the head, so an arch's crown is where a square head was.
  - Round: the rise is half the width (a semicircle). Segmental: the rise is a sixth of the width (a 3-4-5 arc, springing at 53°). The rise never takes the springing below 10 cm above the sill.
  - Doors and passages take a head; windows stay square.
  - `ArchShape.Of(opening)` in `Plan` returns the circle (centre, radius, springing, crown, start angle) or null for a square head. `SoffitAt(x)` gives the head's height across the opening. Everything that draws the head reads it.
  - 3D: the wall over an arch is cut into strips that follow the curve. An arched lining, stops and architraves made of short boxes cover the steps. A hinged or French leaf takes an arched top rail; a sliding panel still covers the full height; bifold leaves stop at the springing.
  - `BoxPrim` gains `JoinStart` and `JoinEnd`: a box that chains on at an end draws no end face and no ink across the joint, so a band of boxes reads as one curve.
  - The preview mesh learns that a wall slice's side can be covered from a height up to its top. The side is drawn only below the cover, and the edge beside it is drawn only there. This also removes the line that ran from a door's head to the ceiling.
- **Banquette.** `banquette`, Seating, 1.5 × 0.55 × 0.9, back to the wall.
  - Study and Checks count one dining seat per 60 cm of its width (`Furniture.BanquetteSeats`, the same 60 cm as a sofa seat).
  - The dining table's clearance lists it as a companion, so a table pushed against it isn't an overlap.
- **Farmhouse sink.** `farmhouse-sink`, Kitchen & bath, 0.9 × 0.62 × 0.92. `BaseOf` maps it to `kitchen-run`, so it fits, snaps, resizes and needs a work aisle like the sink counter. The brief's "no sink" check counts it.
- **Pantry shelves.** `pantry-shelves`, Storage, 1.2 × 0.4 × 2.3. Its clearance is 60 cm of reach, like a bookcase.
- The residential-layout skill's `measure_layout.py` learns all three: the farmhouse sink is a sink centre, the banquette is built-in seating, and the shelves are a tall unit.

## Design Brief

- The arch keeps the doorway's trim: a 2 cm lining, 7 cm reeded architraves on plinth blocks, now following the curve. The plan draws the head above an arched opening as two dashed lines across it, the usual mark for something overhead.
- Banquette: a plinth, a panelled base, a seat cushion with a channel per seat, a panelled back and a back cushion. Painted body, wool cushions.
- Farmhouse sink: a fireclay bowl whose apron stands proud of the doors below it, a bridge tap on the worktop behind, a strainer in the bowl, and the worktop cut round the bowl.
- Pantry shelves: two side panels and a centre upright, shelves about 36 cm apart, and stock on them: jars, tins, boxes and a basket on the bottom shelf.

## Interaction Brief

- The inspector's Size and position section gains a Head picker (Square, Segmental arch, Round arch) for doors and passages. Undo labels: "Make the head square", "Make it a segmental arch", "Make it a round arch".
- The three pieces sit in the Furnish library and place, rotate, resize and snap like their neighbours.
- Runtime verification: an arched passage and an arched door in the plan, the 3D view and a render; a nook with a banquette and no seat warning; a farmhouse sink in a run; shelves in a pantry.

## Implementation Plan

1. Arches: model, `ArchShape`, wall strips, arched trim and leaf, joined boxes, mesh covers, plan mark, inspector picker; tests.
2. Banquette with seat counting and the table companion; tests.
3. Farmhouse sink and pantry shelves; tests.
4. The skill's measure script.
5. Verify in the app, document, commit.

## As built

- The seat count lives in the catalogue (`Furniture.BanquetteSeats`, one per `BenchSeatWidth` of 60 cm), because the builder draws one cushion channel per seat and Study reads the same number.
- `measure_layout.py` keeps the banquette out of its movable seats: it is fixed, so an aisle past it is measured like an aisle past a cabinet.
- The wall strips over an arch mark their underside as hidden (`PrismPrim.UndersideHidden`). The preview skips the underside and the short steps between strips, which lie within millimetres of the lining and could sort in front of it as hatching near the crown.
- Shelving runs along walls like a fitted kitchen (`Furniture.RunsAlongWalls`), so two runs of pantry shelves meeting at a corner don't block each other's reach.
- A dining table's side with a banquette along at least half of it, its seat within 10 cm, has no chair pull-out zone: diners slide in along the bench.
- The farmhouse bowl is hollow: four walls and a floor, with the worktop in three pieces round it. Under the bowl is a sink base with a pair of doors.
- Parts at default size (solids + marks): banquette 73, farmhouse sink 151, pantry shelves 647. The shelves are the heaviest piece in the catalogue, so their jars and tins carry one ring each.
- Tests: 17 new (257 in all).

## Unresolved Questions

- A corner banquette is two straight ones meeting at the corner; there's no L-shaped piece.
- Windows stay square-headed.
- Sunlight through an exterior arched door is still cast as a rectangle in the 3D preview.
- In the 3D preview, seen straight on and zoomed in, a few short ink marks can show on an arch's soffit, where the far architrave and the lining sort against each other. The render is clean.
