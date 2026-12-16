---
name: residential-layout
description: "Design, critique and score home floor plans and furniture layouts as a residential designer would: NKBA kitchen planning (work triangle, aisles, landing areas, seating clearances), living and dining (focal point, conversation circle, glare), circulation and entry (intimacy gradient, routes along room edges), daylight and composition, and resale and cost. Measures Roomwright house files (.roomwright.json) with a script, then scores them on a weighted scorecard with red flags. Use when generating or reviewing kitchen layouts, remodel concepts, open-concept or wall-removal ideas, or furniture arrangements, or when asked whether a plan is livable, good for resale, or why a layout feels wrong. Do NOT use for the Roomwright app's own interface (see ui-craft and xaml-art-direction), structural engineering (a beam or bearing wall needs a licensed engineer), or code compliance sign-off."
---

# Residential Layout

A layout that passes clearance checks can still be a bad house. This skill adds the judgment a residential designer brings: where each room belongs, how people arrive and move, where they sit and what they look at, how the kitchen works, and what a buyer will pay for. Clearances are the minimum; the design work starts after them.

## Decision procedure

Follow these steps in order for every concept. Skipping straight to furniture is how a plan ends up legal and unlivable.

1. **Read the house before changing it.** List what is fixed (exterior walls, stair, plumbing stack and wet walls, bearing walls, windows and exterior doors). For each room, note its windows and which way they face. Walk the arrival sequence from the front door. Note the best light and the best view.
2. **Zone before you furnish.** Lay out an intimacy gradient: entry first, then the shared rooms, then the private ones. Put the shared rooms at the centre of the house's movement. Give the best light and view to the use people spend the longest in. Each concept must differ in its zoning or room types; rearranged furniture in the same zoning counts as the same concept.
3. **Place the kitchen as a working system.** Place the sink, the cooking surface and the refrigerator as work centres with their landing areas, then fill in the run. Keep the work triangle away from major routes.
4. **Furnish each sitting place around one focal point.** Sofa and chairs form a conversation circle. Routes pass along the edge of the group, never through it, and never between the seats and what they face.
5. **Measure.** Run `scripts/measure_layout.py` on the house file. Fix every red flag before you go on.
6. **Score.** Fill in the scorecard in `references/05-scorecard.md`. Report the raw and capped totals, every red flag, and the two weakest categories.
7. **Present honestly.** For each concept give the score, what it costs (structure, plumbing, gas, ducts), what it gives up, and who it suits. Don't present a concept that scores under 60 as a recommendation; say what would fix it.

## Red flags (always apply)

Any one of these caps a concept at 50 points until it is fixed. These hold even when no reference is opened.

- **Work aisle under 42″ (1.07 m)** between counter fronts, tall cabinets or appliances: NKBA 6. Use 48″ (1.22 m) when two people cook.
- **A major route through the work triangle**: NKBA 5. Major routes are entry to garden, entry to bedrooms, and to the dining table.
- **A kitchen appliance inside the living seating group**: a fridge, range, sink or dishwasher within 1.5 m of the sofa, lounge chairs or coffee table.
- **The front door opening straight into a seating group**: no entry zone, or the route from the door runs between the seats and their focal point.
- **Seating with traffic behind it under 36″ (0.91 m)** from the table or counter edge to the obstruction behind: NKBA 8. Use 44″ (1.12 m) where people walk past.
- **A cooking surface under an operable window**: NKBA 20.
- **A tall unit (fridge, pantry, oven tower) between two of the three work centres**: NKBA 4.
- **A smaller kitchen or a lost bedroom than today**, unless the brief asks for it.

## Rules that decide most layouts

- **The kitchen joins the family.** Buyers mostly want the kitchen open to dining and to the family room (NAHB). Partially open, with an island, a peninsula or a wide cased opening, is asked for more often than completely open. A closed galley is a niche choice. Don't propose one as a general remodel.
- **The room people stay in longest gets the best light and view.** Usually that is the kitchen-dining space or the living room.
- **Every seat faces something worth seeing.** Keep the TV off walls with large glazing and away from the line between a seat and a window.
- **Entry needs a transition.** Give the arrival a landing place for coats and keys, and a change of light, direction or ceiling, before the living space begins.
- **Move plumbing, gas and structure only for a large gain.** A major kitchen remodel recoups about half its cost at resale; a minor one recoups about all of it (Cost vs Value 2025, US). The layout gain must pay for the move in daily life.
- **Compose what the eye meets.** Centre the island on the room or a window, centre pendants over the island or table, put tall units at the ends of runs, and end key sightlines (from the front door, from the sofa) on a window, the garden or a calm wall. Keep fridge side panels and toilets out of those sightlines.

## Roomwright specifics

- House files are JSON (`*.roomwright.json`). Item rotation 0 faces +y, 90 faces −x, 180 faces −y and 270 faces +x; an item's front is the side it faces. Islands face their seating side, so the working side is the back.
- Roomwright's Study stage covers furniture clearances, routes, accessibility notes and room areas. This skill adds the design judgment and the NKBA numbers on top. Where the two disagree, the NKBA number in this skill wins: Study's island back clearance (1.0 m) is below NKBA 6 (1.07 m).
- A house file can describe a real home. Keep real addresses, owners' names and house files out of the repository.

## Measure

```bash
python3 -I .claude/skills/residential-layout/scripts/measure_layout.py path/to/house.roomwright.json
python3 -I .claude/skills/residential-layout/scripts/measure_layout.py path/to/house.roomwright.json --json
```

It reports work centres, triangle legs, tall units between centres, walking routes between every pair of doors (on a 10 cm grid) and whether they cross the triangle or the seating group, work aisles and walkways, landing areas, dishwasher distance and standing space, countertop frontage, cooking under windows, seating clearances at tables and islands, the sofa's focal point, glare and glazing behind seats, the coffee-table gap, seating spread, kitchen appliances in view of the seating group, and doors that open onto it. Each line is marked `ok`, `low` or `FLAG`, and the script exits 1 when any `FLAG` is found.

It measures geometry; it can't see zoning, light quality or resale, so steps 2, 6 and 7 stay with you. Landing areas around a corner are approximate, and it can't tell the front door from a garden door, so check what a `door` line names.

## References

- [references/01-kitchen-nkba.md](references/01-kitchen-nkba.md) - Read when placing or reviewing any kitchen: the NKBA guideline numbers in inches and metres.
- [references/02-living-and-dining.md](references/02-living-and-dining.md) - Read when arranging a living room, family room or dining area.
- [references/03-circulation-light-composition.md](references/03-circulation-light-composition.md) - Read when zoning a floor, planning entry and routes, removing or adding walls, or judging daylight and sightlines.
- [references/04-resale-and-cost.md](references/04-resale-and-cost.md) - Read when weighing a concept's value, cost or market appeal.
- [references/05-scorecard.md](references/05-scorecard.md) - Read when scoring or comparing concepts: categories, weights, anchors and the report format.
