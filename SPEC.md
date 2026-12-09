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
