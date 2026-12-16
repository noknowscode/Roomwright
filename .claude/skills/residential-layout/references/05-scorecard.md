# Scorecard

Score every concept, and today's layout, with the same card. Today's score is the baseline: a concept that scores below today is not worth building.

## Weights

| Category | Weight | What it judges |
|---|---|---|
| Kitchen works | 25 | NKBA clearances, triangle, landing areas, storage, how the cook stands |
| Living and dining | 20 | A seating group with a focal point, a usable dining spot, room sizes |
| Circulation and entry | 15 | The arrival sequence, routes past groups, stairs, doors |
| Light, views and composition | 15 | Who gets the best light, what each seat and the front door see, alignment |
| Resale and cost | 25 | Room count and sizes, buyer features, how much plumbing and structure move |

Score each category 0 to 5 against the anchors below. Category points = weight × score ÷ 5. The total is out of 100.

**Red flags cap the total at 50.** The list is in SKILL.md. A concept with a red flag can still be shown, with the flag named, but it can't be recommended.

Score each category on its merits even when a red flag caps the total, and report both the raw total and the capped one. Concepts often share a flag (a tight aisle, say), and the raw total is what still tells them apart: a 41″ aisle and a 28″ aisle are both flags, and they are not the same problem.

## Anchors

Use whole or half points. Write one line of evidence for each score: a number from `measure_layout.py`, a pattern from the references, or a sentence about what the plan shows.

### Kitchen works (25)

- **5:** Every NKBA guideline the script checks is ok. Triangle legs 1.2–2.7 m, total under 7.9 m, no route through it. The cook faces the room or a window. Storage and countertop meet NKBA 25 and 27.
- **4:** One or two values marked low, none flagged. The cook may face a wall.
- **3:** Works for one cook. Landing areas short on one side, or the dishwasher far from the sink, or the triangle long.
- **2:** Something the cook will notice daily: a tight aisle, a missing landing area, a leg crossing an island.
- **1:** Several of the above.
- **0:** Several red flags, or a kitchen one cook can't work in.

### Living and dining (20)

- **5:** A seating group of 2.4–3.0 m across, on one focal point (TV, fireplace, view), with routes along its edge; a dining table with 0.9–1.1 m all round, near the kitchen; both rooms sized from their furniture (see 02).
- **4:** Both work, one is tight or its focal point is weak.
- **3:** One works well, the other is a compromise (a table squeezed in, a sofa against glass, a TV facing a window).
- **2:** The seating group has no clear focal point, or a route cuts through it, or the dining spot is in a passage.
- **1:** One of the two is missing.
- **0:** No usable seating group or dining spot.

### Circulation and entry (15)

- **5:** The front door opens onto an entry with a transition, a place to put things and a chosen first view. Main routes, including front door to garden door, pass by groups and are 0.91 m or wider. Short passages, no dead ends.
- **4:** One route is long or passes close to a group.
- **3:** The entry works but the first view is poor (the kitchen's working side, a fridge panel), or one route passes through a group.
- **2:** Routes cross the kitchen or the seating group, or a door swings into a work area.
- **1:** Several routes conflict.
- **0:** The front door opens straight into a seating group and routes also cross the work triangle.

### Light, views and composition (15)

- **5:** The longest-use rooms get the best light and glass on two sides. Every seat faces something worth seeing. Long sightlines end on a window, the garden or a chosen wall. The island and pendants are centred on something; tall units bookend the runs.
- **4:** One of those is missing.
- **3:** Light goes to a room used less, or the TV sits against glass, or an island floats off every axis.
- **2:** Several of those.
- **1:** The main room is dark or faces a blank wall.
- **0:** The main rooms get almost no daylight.

### Resale and cost (25)

- **5:** Same room count, every main room usable at its size. Adds at least one listed buyer feature (pantry, table space, island). Plumbing and gas stay; no structural work.
- **4:** As above with one fixture moved, or one feature missing.
- **3:** The kitchen or living area shrinks noticeably, or several fixtures move, or a load-bearing change.
- **2:** A main room becomes awkward to furnish, or the layout is one buyers would remove (a closed galley).
- **1:** Several of the above.
- **0:** A lost bedroom or bathroom, and a smaller kitchen with nothing gained.

## Report format

```markdown
## <Concept name> — <capped total>/100 (raw <raw total>)

| Category | Score | Points | Evidence |
|---|---|---|---|
| Kitchen works | 3.5/5 | 17.5 | Aisle 1.12 m ok; triangle 6.4 m; sink landing 0.45 m low on the left |
| Living and dining | … | … | … |
| Circulation and entry | … | … | … |
| Light, views and composition | … | … | … |
| Resale and cost | … | … | … |

Red flags: <none | list>
Weakest: <two categories, one line each on why>
Fix that would help most: <one line>
```

End with a ranking table of every concept with today first, showing the raw and capped totals, and say which concept, if any, beats today and by how much.
