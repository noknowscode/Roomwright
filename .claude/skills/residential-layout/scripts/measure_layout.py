#!/usr/bin/env python3
"""Measure a Roomwright house file against the residential-layout skill.

Usage:
    python3 -I measure_layout.py house.roomwright.json [--json]

Prints one line per check, marked ok, low or FLAG. FLAG lines are the skill's red
flags; low lines miss a recommended value. The script only measures geometry: it
can't judge zoning, light quality or resale. Standard library only. Exits 1
when any red flag is found.

Conventions read from Roomwright.Core: an item's rotation turns local +x to
(cos t, sin t) and its front (local +z) to (-sin t, cos t); rotation 0 faces +y.
Islands face their seating side, so their working side is the back.
"""

import heapq
import json
import math
import sys

IN = 0.0254
GRID = 0.1          # route grid, metres
BODY = 0.2          # half a person's width, kept clear of walls and furniture on routes

# Movable seats: aisle checks look past them. A banquette is built in, so it blocks an aisle like a cabinet.
SEATING = {"sofa", "armchair", "dining-chair", "counter-stool", "office-chair", "pouf"}
CHAIRS = {"dining-chair", "counter-stool"}
ISLANDS = {"island", "island-cooktop", "island-sink"}
TALL = {"fridge", "pantry", "oven-tower", "corner-pantry", "corner-oven-tower", "wardrobe", "bookcase", "pantry-shelves"}
APPLIANCES = {"fridge", "range", "dishwasher", "sink-counter", "farmhouse-sink", "kitchen-run", "island-sink",
              "island-cooktop", "oven-tower", "corner-oven-tower", "washer", "dryer"}
TABLES = {"dining-table"}
UP = {"pendant", "ceiling-light", "wall-cabinets", "range-hood", "otr-microwave", "tv", "wall-art", "mirror"}


def is_plain_counter(c):
    return c.startswith("counter-") and len(c) > 8 and c[8].isdigit()


def base_of(c):
    if is_plain_counter(c) or c in ("sink-counter", "farmhouse-sink", "dishwasher"):
        return "kitchen-run"
    if c in ("island-cooktop", "island-sink"):
        return "island"
    if c in ("corner-oven-tower", "corner-pantry"):
        return c[len("corner-"):]
    return c


def is_fitted(c):
    return base_of(c) in ("kitchen-run", "oven-tower", "pantry", "fridge", "range")


def is_worktop(c):
    """Pieces with a continuous worktop at counter height a landing area can use."""
    return base_of(c) == "kitchen-run"


# ---------------------------------------------------------------- geometry

def add(a, b):
    return (a[0] + b[0], a[1] + b[1])


def sub(a, b):
    return (a[0] - b[0], a[1] - b[1])


def mul(a, k):
    return (a[0] * k, a[1] * k)


def dot(a, b):
    return a[0] * b[0] + a[1] * b[1]


def cross(a, b):
    return a[0] * b[1] - a[1] * b[0]


def norm(a):
    return math.hypot(a[0], a[1])


def rect(c, right, front, w, d):
    hw, hd = mul(right, w / 2), mul(front, d / 2)
    return [add(add(c, mul(hw, -1)), mul(hd, -1)), add(add(c, hw), mul(hd, -1)),
            add(add(c, hw), hd), add(add(c, mul(hw, -1)), hd)]


def inside(p, poly):
    n, s = len(poly), None
    for i in range(n):
        a, b = poly[i], poly[(i + 1) % n]
        c = cross(sub(b, a), sub(p, a))
        if abs(c) < 1e-12:
            continue
        if s is None:
            s = c > 0
        elif s != (c > 0):
            return False
    return True


def seg_dist(p, a, b):
    ab = sub(b, a)
    t = 0.0 if dot(ab, ab) == 0 else max(0.0, min(1.0, dot(sub(p, a), ab) / dot(ab, ab)))
    return norm(sub(p, add(a, mul(ab, t))))


def segs_cross(a, b, c, d):
    d1, d2 = cross(sub(b, a), sub(c, a)), cross(sub(b, a), sub(d, a))
    d3, d4 = cross(sub(d, c), sub(a, c)), cross(sub(d, c), sub(b, c))
    return (d1 > 0) != (d2 > 0) and (d3 > 0) != (d4 > 0)


def poly_dist(p, q):
    """Distance between two convex outlines; either may be a point or a segment."""
    if (len(q) >= 3 and any(inside(v, q) for v in p)) or (len(p) >= 3 and any(inside(v, p) for v in q)):
        return 0.0
    for i in range(len(p)):
        for j in range(len(q)):
            if segs_cross(p[i], p[(i + 1) % len(p)], q[j], q[(j + 1) % len(q)]):
                return 0.0
    best = math.inf
    for a, b in ((p, q), (q, p)):
        for v in a:
            for j in range(len(b)):
                best = min(best, seg_dist(v, b[j], b[(j + 1) % len(b)]))
    return best


def ray_poly(o, d, poly):
    """Distance along unit ray o + t d to its first crossing of poly's outline, or inf."""
    best = math.inf
    for i in range(len(poly)):
        a, b = poly[i], poly[(i + 1) % len(poly)]
        e = sub(b, a)
        den = cross(d, e)
        if abs(den) < 1e-12:
            continue
        w = sub(a, o)
        t, u = cross(w, e) / den, cross(w, d) / den
        if t > 1e-9 and -1e-9 <= u <= 1 + 1e-9:
            best = min(best, t)
    return best


def hull(points):
    pts = sorted(set(points))
    if len(pts) < 3:
        return pts
    lower, upper = [], []
    for p in pts:
        while len(lower) >= 2 and cross(sub(lower[-1], lower[-2]), sub(p, lower[-2])) <= 0:
            lower.pop()
        lower.append(p)
    for p in reversed(pts):
        while len(upper) >= 2 and cross(sub(upper[-1], upper[-2]), sub(p, upper[-2])) <= 0:
            upper.pop()
        upper.append(p)
    return lower[:-1] + upper[:-1]


def length_inside(path, poly):
    total = 0.0
    for a, b in zip(path, path[1:]):
        if inside(mul(add(a, b), 0.5), poly):
            total += norm(sub(b, a))
    return total


# ---------------------------------------------------------------- model

class Item:
    def __init__(self, j):
        self.id, self.cat = j["id"], j["catalogId"]
        self.c = (j["position"]["x"], j["position"]["y"])
        t = math.radians(j.get("rotation", 0))
        self.right, self.front = (math.cos(t), math.sin(t)), (-math.sin(t), math.cos(t))
        self.w, self.d = j["width"], j["depth"]
        self.h, self.el = j.get("height", 0.0), j.get("elevation", 0.0)
        self.poly = rect(self.c, self.right, self.front, self.w, self.d)

    def local(self, x, z):
        return add(add(self.c, mul(self.right, x)), mul(self.front, z))

    @property
    def on_floor(self):
        return self.cat not in UP and self.cat != "rug" and self.el < 0.3 and self.h > 0.05


class Wall:
    def __init__(self, j):
        self.id = j["id"]
        self.a, self.b = (j["a"]["x"], j["a"]["y"]), (j["b"]["x"], j["b"]["y"])
        self.len = norm(sub(self.b, self.a))
        self.u = mul(sub(self.b, self.a), 1 / self.len) if self.len else (1, 0)
        self.n = (-self.u[1], self.u[0])
        self.t = j.get("thickness", 0.12)

    def piece(self, s0, s1):
        a, b = add(self.a, mul(self.u, s0)), add(self.a, mul(self.u, s1))
        h = mul(self.n, self.t / 2)
        return [sub(a, h), sub(b, h), add(b, h), add(a, h)]

    def along(self, p):
        return dot(sub(p, self.a), self.u), dot(sub(p, self.a), self.n)


class House:
    def __init__(self, j):
        self.items = [Item(i) for i in j.get("items", [])]
        self.walls = {w["id"]: Wall(w) for w in j.get("walls", [])}
        self.openings = j.get("openings", [])
        self.stairs = []
        for s in j.get("stairs", []) or []:
            t = math.radians(s.get("rotation", 0))
            right, front = (math.cos(t), math.sin(t)), (-math.sin(t), math.cos(t))
            c = (s["position"]["x"], s["position"]["y"])
            self.stairs.append((s.get("id", "stair"), rect(c, right, front, s["width"], s["length"])))
        self.wall_polys = []           # floor level: doors and passages cut the wall
        for w in self.walls.values():
            cuts = sorted((o["offset"] - o["width"] / 2, o["offset"] + o["width"] / 2)
                          for o in self.openings if o["wallId"] == w.id and o["kind"] in ("Door", "Passage"))
            s = 0.0
            for a, b in cuts:
                if a > s:
                    self.wall_polys.append((w, w.piece(s, a)))
                s = max(s, b)
            if s < w.len:
                self.wall_polys.append((w, w.piece(s, w.len)))
        self.windows = [o for o in self.openings if o["kind"] == "Window"]
        self.glass = self.windows + [o for o in self.openings if o["kind"] == "Door" and o.get("doorType") in ("Sliding", "French")]
        self.doors = [o for o in self.openings if o["kind"] in ("Door", "Passage")]

    def of(self, *cats):
        return [i for i in self.items if i.cat in cats or base_of(i.cat) in cats]

    def opening_centre(self, o):
        w = self.walls[o["wallId"]]
        return add(w.a, mul(w.u, o["offset"]))

    def window_at(self, p, slack=0.05, glass=False):
        """The window (or, with glass, a glazed door) whose span covers p, when p lies on its wall."""
        for o in (self.glass if glass else self.windows):
            w = self.walls[o["wallId"]]
            s, n = w.along(p)
            if abs(n) <= w.t / 2 + slack and o["offset"] - o["width"] / 2 - slack <= s <= o["offset"] + o["width"] / 2 + slack:
                return o
        return None

    def visible(self, p, q):
        """True when no stretch of wall stands between p and q (doors and passages are open)."""
        v = sub(q, p)
        n = max(2, int(norm(v) / 0.04))
        pts = [add(p, mul(v, k / n)) for k in range(1, n)]
        return not any(inside(x, poly) for _, poly in self.wall_polys for x in pts)

    def cast(self, o, d, skip=(), keep=lambda i: i.on_floor, maxd=8.0, walls=True):
        best, hit = maxd, None
        if walls:
            for w, poly in self.wall_polys:
                t = ray_poly(o, d, poly)
                if t < best:
                    best, hit = t, w
            for sid, poly in self.stairs:       # a stair opening has a rail or a wall along it
                t = ray_poly(o, d, poly)
                if t < best:
                    best, hit = t, sid
        for i in self.items:
            if i in skip or not keep(i):
                continue
            t = ray_poly(o, d, i.poly)
            if t < best:
                best, hit = t, i
        return best, hit


# ---------------------------------------------------------------- report

class Report:
    def __init__(self):
        self.lines = []

    def add(self, status, code, text, **data):
        self.lines.append({"status": status, "code": code, "text": text, **data})

    def text(self):
        out = []
        for ln in self.lines:
            out.append(f"{ln['status']:<4} {ln['code']:<10} {ln['text']}")
        flags = sum(1 for ln in self.lines if ln["status"] == "FLAG")
        lows = sum(1 for ln in self.lines if ln["status"] == "low")
        out.append(f"\n{flags} red flag(s), {lows} low value(s).")
        return "\n".join(out)


def m(x):
    return f"{x:.2f} m ({x / IN:.0f}\")"


def who(hit):
    if hit is None:
        return "nothing"
    if isinstance(hit, Wall):
        return f"wall {hit.id}"
    if isinstance(hit, str):
        return f"stair {hit}"
    return f"{hit.cat} {hit.id}"


# ---------------------------------------------------------------- kitchen

def work_centres(h):
    """Sink, cooking surface and fridge points at the centre front of each, with the owning item."""
    sinks, hobs, fridges = [], [], []
    for i in h.items:
        n = max(1, round(i.w / 0.6))
        bw = i.w / n
        if i.cat == "sink-counter":
            bay = (n - 1) // 2
            x = -i.w / 2 + (bay + 0.5) * bw
            sinks.append((i.local(x, i.d / 2), i, x, min(0.55, bw - 0.1)))
        elif i.cat == "farmhouse-sink":
            sinks.append((i.local(0, i.d / 2), i, 0.0, max(0.1, min(0.84, i.w - 0.06))))
        elif i.cat == "kitchen-run":
            bay = 1 if n >= 2 else 0
            x = -i.w / 2 + (bay + 0.5) * bw
            sinks.append((i.local(x, i.d / 2), i, x, min(0.55, bw - 0.1)))
            if n >= 3:
                hx = -i.w / 2 + (n - 0.5) * bw
                hobs.append((i.local(hx, i.d / 2), i, hx, min(0.58, bw - 0.04)))
        elif i.cat == "island-sink":
            sinks.append((i.local(0, -i.d / 2), i, 0.0, min(0.76, i.w - 0.3)))
        elif i.cat == "island-cooktop":
            hobs.append((i.local(0, -i.d / 2), i, 0.0, min(0.76, i.w - 0.24)))
        elif i.cat == "range":
            hobs.append((i.local(0, i.d / 2), i, 0.0, i.w))
        elif i.cat == "fridge":
            fridges.append((i.local(0, i.d / 2), i, 0.0, i.w))
    return sinks, hobs, fridges


def neighbours(h, item, side):
    """Worktop length continuing from one end of item (side -1 left, +1 right) along its run."""
    total, cur, seen, corner = 0.0, item, {item}, False
    while True:
        end = cur.local(side * cur.w / 2, 0)
        nxt = None
        for j in h.items:
            if j in seen or not is_fitted(j.cat):
                continue
            if abs(dot(j.front, cur.front)) > 0.99 and dot(j.front, cur.front) > 0:
                far = j.local(-side * j.w / 2, 0)
                if norm(sub(far, end)) < 0.06:
                    nxt = j
                    break
        if nxt is None:
            # A perpendicular worktop meeting this end counts beyond the corner (approximate).
            for j in h.items:
                if j in seen or not is_worktop(j.cat) or abs(dot(j.front, cur.front)) > 0.1:
                    continue
                if poly_dist(j.poly, [cur.local(side * cur.w / 2, z) for z in (-cur.d / 2, cur.d / 2)]) < 0.06:
                    total += max(0.0, j.w - cur.d)
                    corner = True
                    break
            return total, corner
        if not is_worktop(nxt.cat):
            return total, corner
        total += nxt.w
        seen.add(nxt)
        cur = nxt


def landing(h, centre, need_a, need_b, label, code, r, behind=None):
    p, item, x, width = centre
    own_l = x - width / 2 + item.w / 2
    own_r = item.w / 2 - (x + width / 2)
    if item.cat in ISLANDS:
        left, right, corner = own_l, own_r, False
    else:
        nl, cl = neighbours(h, item, -1)
        nr, cr = neighbours(h, item, +1)
        left, right, corner = own_l + nl, own_r + nr, cl or cr
    big, small = max(left, right), min(left, right)
    ok = big >= need_a - 0.005 and small >= need_b - 0.005
    note = " (a corner counted approximately)" if corner else ""
    r.add("ok" if ok else "low", code,
          f"{label} landing {m(left)} left, {m(right)} right; needs {need_a / IN:.0f}\" and {need_b / IN:.0f}\"{note}",
          left=round(left, 3), right=round(right, 3))
    if behind is not None:
        r.add("ok" if behind >= 9 * IN - 0.005 else "low", code,
              f"{label} on an island: {m(behind)} of counter behind it; needs 9\"", behind=round(behind, 3))


def kitchen(h, r, routes):
    sinks, hobs, fridges = work_centres(h)
    if not (sinks or hobs or fridges):
        r.add("ok", "kitchen", "no kitchen pieces found")
        return None
    r.add("ok", "centres", f"{len(sinks)} sink(s), {len(hobs)} cooking surface(s), {len(fridges)} fridge(s)")
    tri = None
    if sinks and hobs and fridges:
        best = min(((s, c, f) for s in sinks for c in hobs for f in fridges),
                   key=lambda t: norm(sub(t[0][0], t[1][0])) + norm(sub(t[1][0], t[2][0])) + norm(sub(t[2][0], t[0][0])))
        s, c, f = best
        legs = {"sink-cook": (s, c), "cook-fridge": (c, f), "fridge-sink": (f, s)}
        total = 0.0
        for name, (a, b) in legs.items():
            d = norm(sub(a[0], b[0]))
            total += d
            r.add("ok" if 1.2 <= d <= 2.75 else "low", "NKBA 3", f"triangle leg {name} {m(d)}; aim for 1.2–2.7 m (4–9 ft)", leg=name, value=round(d, 3))
        r.add("ok" if total <= 7.92 else "low", "NKBA 3", f"triangle total {m(total)}; at most 7.9 m (26 ft)", value=round(total, 3))
        for name, (a, b) in legs.items():
            for isl in h.of(*ISLANDS):
                if isl in (a[1], b[1]):
                    continue
                seg = sub(b[0], a[0])
                n = max(2, int(norm(seg) / 0.02))
                cut = sum(norm(seg) / n for k in range(n) if inside(add(a[0], mul(seg, (k + 0.5) / n)), isl.poly))
                if cut > 0.305:
                    r.add("low", "NKBA 3", f"triangle leg {name} crosses {who(isl)} by {m(cut)}; at most 12\"")
        tri = [s[0], c[0], f[0]]
        # NKBA 4: a tall unit between two work centres, points taken 10 cm into each piece.
        for name, (a, b) in legs.items():
            pa = sub(a[0], mul(a[1].front if a[1].cat not in ISLANDS else mul(a[1].front, -1), 0.1))
            pb = sub(b[0], mul(b[1].front if b[1].cat not in ISLANDS else mul(b[1].front, -1), 0.1))
            for t in h.items:
                if t.cat not in TALL or t in (a[1], b[1]):
                    continue
                seg = sub(pb, pa)
                n = max(2, int(norm(seg) / 0.02))
                if any(inside(add(pa, mul(seg, (k + 0.5) / n)), t.poly) for k in range(n)):
                    r.add("FLAG", "NKBA 4", f"{who(t)} stands between the {name} work centres")
        # NKBA 5: routes between doors through the triangle.
        crossed = False
        for (oa, ob), path in routes.items():
            if path and length_inside(path, tri) > 0.3:
                crossed = True
                r.add("FLAG", "NKBA 5", f"the route {oa} → {ob} runs {m(length_inside(path, tri))} through the work triangle")
        if not crossed:
            r.add("ok", "NKBA 5", "no route between doors crosses the work triangle")
    else:
        r.add("low", "NKBA 3", "no complete work triangle (a sink, a cooking surface and a fridge are needed)")

    # NKBA 6: work aisles in front of fitted pieces and behind islands.
    stools = h.of("counter-stool")
    seen = set()
    for i in h.items:
        sides = []
        if is_fitted(i.cat) or i.cat == "dishwasher":
            sides.append(("front", i.front, 42))
        elif i.cat in ISLANDS:
            sides.append(("work side", mul(i.front, -1), 42))
            if not any(poly_dist(s.poly, i.poly) < 0.6 for s in stools):
                sides.append(("free side", i.front, 36))
        for label, d, need in sides:
            best, hit = math.inf, None
            for f in (0.2, 0.5, 0.8):
                o = add(i.local((f - 0.5) * i.w, 0), mul(d, i.d / 2 + 0.01))
                if any(inside(o, j.poly) for j in h.items if j is not i and j.on_floor) or any(inside(o, p) for _, p in h.wall_polys):
                    continue
                t, who_hit = h.cast(o, d, skip=(i,), keep=lambda j: j.on_floor and j.cat not in SEATING, maxd=2.0)
                if t < best:
                    best, hit = t + 0.01, who_hit
            if hit is None or (id(hit), id(i)) in seen:
                continue
            seen.add((id(i), id(hit)))
            if need == 36:
                r.add("FLAG" if best < 36 * IN - 0.005 else "ok", "NKBA 7", f"walkway at {who(i)} {label} to {who(hit)}: {m(best)}; at least 36\"", value=round(best, 3))
                continue
            status = "FLAG" if best < 42 * IN - 0.005 else "ok"
            extra = "" if best >= 48 * IN - 0.005 or status == "FLAG" else " (one cook; 48\" for two)"
            r.add(status, "NKBA 6", f"aisle at {who(i)} {label} to {who(hit)}: {m(best)}; at least 42\"{extra}", value=round(best, 3))

    # Landing areas.
    for s in sinks:
        landing(h, s, 24 * IN, 18 * IN, f"sink in {who(s[1])}", "NKBA 11", r)
    for c in hobs:
        behind = None
        if c[1].cat == "island-cooktop":
            i = c[1]
            hd = i.d / 2
            over = max(0.0, min(i.d - 0.62, 0.3))
            zs = hd - over
            z0, z1 = -hd + 0.04, zs
            depth = min(0.52, z1 - z0 - 0.04)
            behind = hd - ((z0 + z1) / 2 + depth / 2)
        landing(h, c, 15 * IN, 12 * IN, f"cooking surface in {who(c[1])}", "NKBA 17", r, behind)
    for f in fridges:
        i = f[1]
        nl, _ = neighbours(h, i, -1)
        nr, _ = neighbours(h, i, +1)
        t, hit = math.inf, None
        for x in (-0.3, 0.0, 0.3):
            tt, hh = h.cast(i.local(x * i.w, i.d / 2 + 0.01), i.front, skip=(i,), keep=lambda j: j.on_floor and (is_worktop(j.cat) or j.cat in ISLANDS), maxd=1.22, walls=False)
            if hh is not None and tt < t:
                t, hit = tt + 0.01, hh
        across = hit is not None
        ok = max(nl, nr) >= 15 * IN - 0.005 or across
        where = f"{m(nl)} left, {m(nr)} right" + (f", {who(hit)} across at {m(t)}" if across else "")
        r.add("ok" if ok else "low", "NKBA 16", f"fridge {i.id} landing {where}; 15\" beside or across within 48\"")

    # NKBA 13: dishwasher within 36" of the sink.
    dws = h.of("dishwasher")
    if sinks:
        if not dws:
            r.add("low", "NKBA 13", "no dishwasher found")
        for dw in dws:
            d = min(max(0.0, seg_dist(s[0], *nearest_edge(dw.poly, s[0])) - s[3] / 2) for s in sinks)
            r.add("ok" if d <= 36 * IN + 0.005 else "low", "NKBA 13", f"dishwasher {dw.id} edge {m(d)} from the sink edge; within 36\"", value=round(d, 3))
            # One finding per dishwasher: a run split into several pieces is still one run at a right angle.
            tightest = None
            for j in h.items:
                if j is dw or not (is_fitted(j.cat) or j.cat in ISLANDS) or abs(dot(j.front, dw.front)) > 0.1 or poly_dist(dw.poly, j.poly) > 0.7:
                    continue
                face = j.local(0, j.d / 2)
                ahead = [dot(sub(v, face), j.front) for v in dw.poly]
                if max(ahead) <= 0.01:
                    continue
                stand = max(0.0, min(a for a in ahead if a > -0.01))
                key = (round(stand, 3), poly_dist(dw.poly, j.poly))
                if tightest is None or key < tightest[0]:
                    tightest = (key, stand, j)
            if tightest is not None:
                _, stand, j = tightest
                r.add("ok" if stand >= 21 * IN - 0.005 else "low", "NKBA 13", f"dishwasher {dw.id} door is {m(stand)} from the face of {who(j)} at a right angle; 21\" of standing space", value=round(stand, 3))

    # NKBA 20: no cooking surface under a window.
    for c in hobs:
        i = c[1]
        if i.cat in ISLANDS:
            continue
        back = i.local(c[2], -i.d / 2 - 0.08)
        o = h.window_at(back, slack=0.12)
        if o is not None:
            r.add("FLAG", "NKBA 20", f"the cooking surface in {who(i)} sits under window {o['id']}")

    # NKBA 25: countertop frontage, less sink and cooktop widths.
    total = 0.0
    for i in h.items:
        if is_worktop(i.cat) or i.cat in ISLANDS:
            total += i.w
    total -= sum(s[3] for s in sinks) + sum(c[3] for c in hobs if c[1].cat != "range")
    r.add("ok" if total >= 158 * IN - 0.005 else "low", "NKBA 25", f"countertop frontage {m(total)} less sinks and hobs; at least 158\" (4.01 m)", value=round(total, 3))
    return tri


def nearest_edge(poly, p):
    best, edge = math.inf, (poly[0], poly[1])
    for k in range(len(poly)):
        a, b = poly[k], poly[(k + 1) % len(poly)]
        d = seg_dist(p, a, b)
        if d < best:
            best, edge = d, (a, b)
    return edge


# ---------------------------------------------------------------- seating at tables and islands

def seating(h, r):
    surfaces = [i for i in h.items if i.cat in TABLES or i.cat in ISLANDS or is_worktop(i.cat)]
    for ch in h.of(*CHAIRS):
        a, table = h.cast(ch.c, ch.front, skip=(ch,), keep=lambda j: j in surfaces, maxd=0.7, walls=False)
        if table is None:
            continue
        b, hit = h.cast(ch.c, mul(ch.front, -1), skip=(ch, table), keep=lambda j: j.on_floor, maxd=3.0)
        if hit is None:
            continue
        gap = a + b
        if gap < 32 * IN - 0.005:
            status, note = "FLAG", "under 32\""
        elif gap < 36 * IN - 0.005:
            status, note = "low", "enough only with no traffic behind (36\" to edge past)"
        elif gap < 44 * IN - 0.005:
            status, note = "ok", "room to edge past; 44\" to walk past"
        else:
            status, note = "ok", "room to walk past"
        r.add(status, "NKBA 8", f"{ch.cat} {ch.id} at {who(table)}: {m(gap)} from the edge to {who(hit)}; {note}", value=round(gap, 3))


# ---------------------------------------------------------------- living

def living(h, r, routes):
    sofas = sorted(h.of("sofa"), key=lambda i: -i.w)
    if not sofas:
        r.add("ok", "living", "no sofa found; living checks skipped")
        return
    sofa = sofas[0]
    seats = [sofa] + [i for i in h.of("armchair", "pouf", "sofa") if i is not sofa and norm(sub(i.c, sofa.c)) < 3.5]
    tables = [i for i in h.of("coffee-table") if poly_dist(i.poly, sofa.poly) < 1.2]
    group = seats + tables
    zone = hull([v for i in group for v in i.poly])
    front = sofa.local(0, sofa.d / 2)

    # Focal point: a screen in a 20° cone, else what the sofa faces.
    tvs = []
    for tv in h.of("tv"):
        v = sub(tv.c, front)
        d = norm(v)
        if d > 0 and math.degrees(math.acos(max(-1, min(1, dot(v, sofa.front) / d)))) <= 20:
            tvs.append((d, tv))
    if tvs:
        d, tv = min(tvs, key=lambda t: t[0])
        diag = tv.w / 0.8716
        lo, hi = 1.5 * diag, 2.5 * diag
        r.add("ok" if lo - 0.05 <= d <= hi + 0.05 else "low", "focal",
              f"sofa {sofa.id} faces screen {tv.id} at {m(d)}; for a {diag / IN:.0f}\" screen aim for {lo:.1f}–{hi:.1f} m")
        zone = hull(zone + tv.poly)
        near = [o for o in h.glass if o["wallId"] == wall_of(h, tv) and abs(o["offset"] - h.walls[o["wallId"]].along(tv.c)[0]) < tv.w / 2 + o["width"] / 2 + 1.0]
        for o in near:
            r.add("low", "glare", f"glazing {o['id']} is within 1 m of screen {tv.id} on the same wall")
        t, hit = h.cast(sofa.c, mul(sofa.front, -1), skip=(sofa,), maxd=sofa.d / 2 + 1.5)
        if isinstance(hit, Wall) and h.window_at(add(sofa.c, mul(sofa.front, -t)), glass=True) is not None:
            r.add("low", "glare", f"glazing behind sofa {sofa.id} reflects in the screen")
    else:
        t, hit = h.cast(add(front, mul(sofa.front, 0.01)), sofa.front, skip=(sofa,), keep=lambda j: j.on_floor and j.h >= 0.6, maxd=8.0)
        target, status = who(hit), "low"
        if isinstance(hit, Wall):
            p = add(front, mul(sofa.front, t + 0.01))
            o = h.window_at(p, slack=0.15, glass=True)
            art = [a for a in h.of("wall-art", "mirror") if poly_dist([p], a.poly) < a.w / 2 + 0.3]
            if o:
                target, status = f"window {o['id']} (a view)", "ok"
            elif art:
                target, status = f"{who(art[0])} on wall {hit.id}", "ok"
            else:
                target = f"a blank stretch of wall {hit.id}"
        r.add(status, "focal", f"no screen in front of sofa {sofa.id}; it faces {target} at {m(t)}")

    # Seats backed onto glass.
    for s in seats:
        t, hit = h.cast(s.c, mul(s.front, -1), skip=(s,), maxd=s.d / 2 + 0.4)
        if isinstance(hit, Wall) and h.window_at(add(s.c, mul(s.front, -(t + 0.02))), slack=0.1, glass=True) is not None:
            r.add("low", "glass", f"{s.cat} {s.id} backs onto glazing")

    # Coffee table.
    for ct in tables:
        g = poly_dist(ct.poly, [sofa.local(x, sofa.d / 2) for x in (-sofa.w / 2, sofa.w / 2)])
        r.add("ok" if 0.35 - 0.005 <= g <= 0.46 else "low", "coffee", f"coffee table {ct.id} is {m(g)} from the sofa; aim for 14–18\"", value=round(g, 3))

    # Conversation spread.
    if len(seats) > 1:
        far = max(norm(sub(a.local(0, a.d / 2), b.local(0, b.d / 2))) for a in seats for b in seats if a is not b)
        r.add("ok" if far <= 3.05 else "low", "circle", f"seats span {m(far)} front to front; a conversation circle is 2.4–3.0 m (8–10 ft)", value=round(far, 3))
    else:
        r.add("low", "circle", f"sofa {sofa.id} has no other seats facing it")

    # Kitchen appliances near the group (red flag under 1.5 m).
    near = []
    for a in h.items:
        if a.cat in APPLIANCES:
            seen_from = [g for g in group if h.visible(a.c, g.c)]
            if seen_from:
                near.append((min(poly_dist(a.poly, g.poly) for g in seen_from), a))
    if near:
        d, a = min(near, key=lambda t: t[0])
        r.add("FLAG" if d < 1.5 else "ok", "appliance", f"nearest kitchen appliance in view of the seating group is {who(a)} at {m(d)}; keep it 1.5 m away", value=round(d, 3))
    else:
        r.add("ok", "appliance", "no kitchen appliance is in view of the seating group")

    # Routes and doors.
    crossing = False
    for (oa, ob), path in routes.items():
        if path and len(zone) >= 3 and length_inside(path, zone) > 0.3:
            crossing = True
            r.add("low", "route", f"the route {oa} → {ob} runs {m(length_inside(path, zone))} through the seating group")
    if not crossing:
        r.add("ok", "route", "no route between doors crosses the seating group")
    for o in h.doors:
        p = h.opening_centre(o)
        d = min((poly_dist([p], g.poly) for g in group if h.visible(p, g.c)), default=math.inf)
        if d < 1.0:
            r.add("low", "door", f"{o['kind'].lower()} {o['id']} opens {m(d)} from the seating group")


def wall_of(h, item):
    best, wid = math.inf, None
    for w in h.walls.values():
        s, n = w.along(item.c)
        if -0.05 <= s <= w.len + 0.05 and abs(n) < best:
            best, wid = abs(n), w.id
    return wid


# ---------------------------------------------------------------- routes

def routes(h):
    """Shortest walking route between every pair of doors and passages, on a 10 cm grid."""
    xs = [p[0] for _, poly in h.wall_polys for p in poly]
    ys = [p[1] for _, poly in h.wall_polys for p in poly]
    if not xs:
        return {}
    x0, y0 = min(xs) - 0.5, min(ys) - 0.5
    nx, ny = int((max(xs) + 0.5 - x0) / GRID) + 1, int((max(ys) + 0.5 - y0) / GRID) + 1
    blocked = bytearray(nx * ny)
    obstacles = [poly for _, poly in h.wall_polys] + [i.poly for i in h.items if i.on_floor] + [p for _, p in h.stairs]
    for poly in obstacles:
        px, py = [p[0] for p in poly], [p[1] for p in poly]
        for gx in range(max(0, int((min(px) - BODY - x0) / GRID)), min(nx, int((max(px) + BODY - x0) / GRID) + 2)):
            for gy in range(max(0, int((min(py) - BODY - y0) / GRID)), min(ny, int((max(py) + BODY - y0) / GRID) + 2)):
                c = (x0 + gx * GRID, y0 + gy * GRID)
                if inside(c, poly) or min(seg_dist(c, poly[k], poly[(k + 1) % len(poly)]) for k in range(len(poly))) < BODY:
                    blocked[gy * nx + gx] = 1
    cell = lambda p: (int(round((p[0] - x0) / GRID)), int(round((p[1] - y0) / GRID)))
    starts = {}
    for o in h.doors:
        gx, gy = cell(h.opening_centre(o))
        if 0 <= gx < nx and 0 <= gy < ny:
            blocked[gy * nx + gx] = 0
            starts[o["id"]] = gy * nx + gx
    steps = [(dx, dy, math.hypot(dx, dy)) for dx in (-1, 0, 1) for dy in (-1, 0, 1) if dx or dy]
    out = {}
    ids = sorted(starts)
    for k, a in enumerate(ids):
        dist, prev = {starts[a]: 0.0}, {}
        heap = [(0.0, starts[a])]
        while heap:
            d, u = heapq.heappop(heap)
            if d > dist.get(u, math.inf):
                continue
            ux, uy = u % nx, u // nx
            for dx, dy, c in steps:
                vx, vy = ux + dx, uy + dy
                if not (0 <= vx < nx and 0 <= vy < ny):
                    continue
                v = vy * nx + vx
                if blocked[v] or (dx and dy and (blocked[uy * nx + vx] or blocked[vy * nx + ux])):
                    continue
                nd = d + c
                if nd < dist.get(v, math.inf):
                    dist[v], prev[v] = nd, u
                    heapq.heappush(heap, (nd, v))
        for b in ids[k + 1:]:
            t = starts[b]
            if t not in dist:
                out[(a, b)] = None
                continue
            path, u = [], t
            while u != starts[a]:
                path.append((x0 + (u % nx) * GRID, y0 + (u // nx) * GRID))
                u = prev[u]
            path.append((x0 + (u % nx) * GRID, y0 + (u // nx) * GRID))
            out[(a, b)] = path[::-1]
    return out


def main(argv):
    if len(argv) < 2:
        print(__doc__.strip())
        return 2
    with open(argv[1], encoding="utf-8") as f:
        h = House(json.load(f))
    r = Report()
    paths = routes(h)
    blocked = [k for k, v in paths.items() if v is None]
    for a, b in blocked:
        r.add("low", "route", f"no walking route from {a} to {b} (furniture or a narrow gap blocks it)")
    kitchen(h, r, paths)
    seating(h, r)
    living(h, r, paths)
    if "--json" in argv:
        print(json.dumps(r.lines, indent=2))
    else:
        print(r.text())
    return 1 if any(ln["status"] == "FLAG" for ln in r.lines) else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
