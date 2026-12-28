"""How a charm swings, after the cloth in its model (the FeModel in the PHYS block).

Every charm of the game is built the same way: three rigid plates on three hinges with limits. The first hinge is the
long axis of bone joint1, the rivet: the whole charm swings sideways around it. At joint2 and joint3 it only tips away
from the gun and back. So its pose is three angles, one for each bone, and the constraints hold exactly.

It is worked out in the space of the mount (the charm's armature), where the mount never moves: nothing can jump,
however fast the gun is turned. The gun's movement reaches the charm as a force, smoothed and limited. Steps of a 120th
of a second, positions by Verlet; the angles of a step are those that bring the moved nodes closest to where they would
fly freely, by their masses. The balls around the body stay outside of the gun.

Axes are the armature's, in inches: X away from the gun, -Y along it to the front, Z up.
"""

import math

import numpy as np

STEP = 1.0 / 120.0
ASLEEP = 6.0            # seconds: after so long without a movement a charm hangs still
DRAG, LIQUID_DRAG = 0.8, 1.2            # what the air takes each second; the files have none
HINGE_DRAG = 0.5                        # what the hinges take
# the fastest the gun seems to move for the charm (inches a second), how long a change of speed and of direction takes to
# reach it, and the strongest push (gravity is 360)
FELT_SPEED, FELT_DELAY, TURN_DELAY, FELT_PUSH = 17.0, 0.04, 0.05, 460.0
GIVE, ROD_GIVE = 0.6, 0.008              # how much a hinge and a rod give way (see _limited; inches)
CELL = 0.08                             # of the map of the gun's surface
NOTHING = -1e9
FIRM_FROM, FIRM_FULL = 0.03, 0.1        # how deep a ball has to sink in before it takes the whole charm along (see _outside)
# where something on the gun sticks out next to the charm, its ring leans out over it: at most so far, until no ball sinks in
# deeper than this, with the body tipped out as far as the gun's soft push tips it. Only where its own joints can't bring the
# charm out: not at all up to the first of these depths, fully from the second on
LEAN_MOST, LEAN_LEAVES, LEAN_TIP, LEAN_FROM, LEAN_FULL = 0.6, 0.06, 0.1, 0.05, 0.12


# ---------------------------------------------------------------------- the chain in a charm's model

def _axes(v):
    """A point or direction in the game's axes (X along, Y out of the gun, Z up) in the armature's."""
    return np.asarray(v, float)[..., [1, 0, 2]] * (1.0, -1.0, 1.0)


def _turn(axis, angle):
    """The rotation matrix about a unit axis."""
    x, y, z = axis
    c, s = math.cos(angle), math.sin(angle)
    k = 1.0 - c
    return np.array(((x * x * k + c, x * y * k - z * s, x * z * k + y * s),
                     (y * x * k + z * s, y * y * k + c, y * z * k - x * s),
                     (z * x * k - y * s, z * y * k + x * s, z * z * k + c)))


def _angle(axis, a, b):
    """From a to b around axis."""
    a, b = a - axis * (a @ axis), b - axis * (b @ axis)
    return math.atan2(np.cross(a, b) @ axis, a @ b)


def _wrap(a):
    return (a + math.pi) % (2.0 * math.pi) - math.pi


def _range(nodes, hinge, moving, limits, rods):
    """How far a hinge opens from the resting pose: its limits, and the rods that keep two nodes apart."""
    at, axis = hinge
    lo, hi = -math.pi, math.pi
    for (a, b, centre, extent) in limits:
        now = _angle(axis, a - at, b - at)
        off = _wrap(now - centre)
        lo, hi = max(lo, -extent - off), min(hi, extent - off)
    lo, hi = min(lo, 0.0), max(hi, 0.0)

    def free(angle):
        r = _turn(axis, angle)
        for i, j, least, most in rods:
            p = [at + r @ (nodes[n] - at) if n in moving else nodes[n] for n in (i, j)]
            d = float(np.linalg.norm(p[0] - p[1]))
            if d < least - ROD_GIVE or d > most + ROD_GIVE:
                return False
        return True
    if rods:
        for sign in (-1.0, 1.0):
            end, a = (hi if sign > 0 else -lo), 0.0
            while a < end and free(sign * min(a + 0.01, end)):
                a = min(a + 0.01, end)
            lo, hi = (lo, a) if sign > 0 else (-a, hi)
    return lo, hi


def read_chain(model):
    """The chain of a charm model (meshdata.Model) as plain numbers, or None when it has no cloth of this kind."""
    from . import meshdata as md
    block = next((b for b in model.blocks if b[0] == "PHYS"), None)
    fe = (md._kv(model.data, block) or {}).get("m_pFeModel") if block is not None else None
    if not fe:
        return None
    names = [str(n) for n in fe.get("m_CtrlName") or []]
    static = int(fe.get("m_nStaticNodes") or 0)
    rest = _axes([p[:3] for p in fe["m_InitPose"]])
    inv = list(fe.get("m_NodeInvMasses") or [])
    gravity = [float(n.get("flGravity", 360.0)) for n in fe.get("m_NodeIntegrator") or []]
    quads = [[int(n) for n in q["nNode"]] for q in fe.get("m_Quads") or []]
    if len(quads) != 3 or len(inv) < len(names) or not all(n in names for n in ("joint1", "joint2", "joint3")):
        return None
    # the first plate hangs on two nodes that never move, each next one on two nodes of the one before
    pins = [[n for n in quads[0] if n < static], sorted(set(quads[0]) & set(quads[1]) - set(range(static))),
            sorted(set(quads[1]) & set(quads[2]))]
    if any(len(p) != 2 for p in pins):
        return None
    hinges = []
    for p in pins:
        axis = rest[p[1]] - rest[p[0]]
        hinges.append((rest[p[0]], axis / np.linalg.norm(axis)))

    body = []
    maps = [m for m in fe.get("m_VertexMaps") or [] if float(m.get("flVolumetricSolveStrength") or 0.0) > 0.0]
    if maps:
        m, values = maps[0], list(fe.get("m_VertexMapValues") or [])
        driven = int(fe.get("m_nFirstPositionDrivenNode", len(names)))
        base, off = int(m["nVertexBase"]), int(m["nMapOffset"])
        body = [base + i for i in range(int(m["nVertexCount"]))
                if static <= base + i < driven and off + i < len(values) and values[off + i] > 127]
    links = [list(pins[1]), list(pins[2]), sorted((set(quads[2]) | set(body)) - set(pins[2]))]

    limits = [[], [], []]
    for h in fe.get("m_HingeLimits") or []:
        n, w4, w5 = [int(x) for x in h["nNode"]], float(h["flWeight4"]), float(h["flWeight5"])
        k = next((i for i, p in enumerate(pins) if set(p) == set(n[:2])), None)
        if k is None:
            continue
        a, b = rest[n[2]] * (1 - w4) + rest[n[4]] * w4, rest[n[3]] * (1 - w5) + rest[n[5]] * w5
        centre, axis = float(h["flAngleCenter"]), rest[n[1]] - rest[n[0]]
        # the angle counts around the file's axis: the other way round where ours points against it. Our own axes keep the
        # hand of the game's, so it has the same sign.
        if axis @ hinges[k][1] < 0:
            centre = -centre
        limits[k].append((a, b, centre, float(h["flAngleExtents"])))
    # a rod from one plate to the next limits the hinge between them (hinge nodes belong to both of their plates)
    plates = {n: {-1} for n in range(static)}
    for k, p in enumerate(pins):
        for n in p:
            plates[n] = {k - 1, k}
    plates.update({n: {2} for n in links[2]})
    rods = [[], [], []]
    for r in fe.get("m_Rods") or []:
        i, j = (int(x) for x in r["nNode"])
        pairs = [(abs(a - b), max(a, b)) for a in plates.get(i, ()) for b in plates.get(j, ())]
        if pairs and min(pairs)[0] == 1:
            rods[min(pairs)[1]].append((i, j, float(r["flMinDist"]), float(r["flMaxDist"])))
    ranges = [_range(rest, hinges[k], set().union(*links[k:]), limits[k], rods[k]) for k in range(3)]

    radii, friction = list(fe.get("m_NodeCollisionRadii") or []), list(fe.get("m_DynNodeFriction") or [])
    # a ball whose mask is 0 touches nothing. Most charms have one behind them, half an inch deep in the gun: it is only
    # there for its weight
    masks = list(fe.get("m_TreeCollisionMasks") or [])
    if masks:
        radii = [r if i < len(masks) and masks[i] else 0.0 for i, r in enumerate(radii)]
    nodes, balls = [], []
    for k, l in enumerate(links):
        for n in l:
            if n - static < len(radii) and radii[n - static] > 0 and n in body:
                balls.append([len(nodes), float(radii[n - static]),
                              float(friction[n - static]) if n - static < len(friction) else 0.0])
            nodes.append([*(round(float(c), 6) for c in rest[n]), round(1.0 / max(float(inv[n]), 1e-6), 4), k])
    chain = {"hinges": [[*(round(float(c), 6) for c in at), *(round(float(c), 6) for c in axis),
                         round(lo, 5), round(hi, 5)] for (at, axis), (lo, hi) in zip(hinges, ranges)],
             "nodes": nodes, "balls": balls, "gravity": gravity[links[2][0]] if links[2][0] < len(gravity) else 360.0}
    end = "$cloth_node_liquid_node_b"
    if "liquid_surface" in names and end in names:
        a, b = names.index("liquid_surface"), names.index(end)
        chain["liquid"] = [*(round(float(c), 6) for c in rest[a]), round(float(np.linalg.norm(rest[b] - rest[a])), 5),
                           gravity[b] if b < len(gravity) else 180.0]
    return chain


def without_weights(chain):
    """A chain an older version stored, without the ball that touches nothing (see read_chain): in every charm of the game
    it is the one ball that doesn't stick to the gun while the others do."""
    if any(b[2] > 0 for b in chain["balls"]):
        chain["balls"] = [b for b in chain["balls"] if b[2] > 0]
    return chain


def plain_chain(heads, middle):
    """A chain for a charm whose game file can't be read: hinges at the heads of its three bones (inches, armature axes), and
    its weight in the middle of the charm."""
    middle = heads[2] - (0.0, 0.0, max(float(np.linalg.norm(np.asarray(middle) - heads[2])), 0.3))     # it hangs straight
    nodes = [[*(heads[1] + (0.0, s, 0.0)), 500.0, 0] for s in (-0.4, 0.4)]
    nodes += [[*(heads[2] + (0.0, s, 0.0)), 90.0, 1] for s in (-0.4, 0.4)]
    nodes += [[*(middle + d), 100.0, 2] for d in ((0.2, 0, 0), (-0.2, 0, 0), (0, 0.4, 0), (0, -0.4, 0), (0, 0, 0.4), (0, 0, -0.4))]
    ends = ((1.0, 0.0, 0.0, -0.5, 0.5), (0.0, 1.0, 0.0, -0.6, 0.1), (0.0, 1.0, 0.0, -0.6, 0.6))
    return {"hinges": [[*(float(c) for c in h), *e] for h, e in zip(heads, ends)],
            "nodes": [[float(c) for c in n[:4]] + [n[4]] for n in nodes], "balls": [], "gravity": 360.0}


# ---------------------------------------------------------------------- the gun under it

def surface_map(points, triangles, reach):
    """How far a gun reaches towards the charm, on a grid around the hang point: (heights, rows first; the grid's corner).
    points: the gun's vertices in the mount's space (inches); what lies far in front of the mount doesn't count (the
    magazine behind a grip, the other one of two pistols)."""
    n = int(math.ceil(2 * reach / CELL)) + 1
    grid = np.full(n * n, NOTHING)
    low = -reach
    p = np.stack((-points[:, 1], points[:, 2], points[:, 0]), 1)[triangles]       # along, up, out
    lo, hi = p.min(1), p.max(1)
    near = (hi[:, 0] > low) & (lo[:, 0] < reach) & (hi[:, 1] > low) & (lo[:, 1] < reach) & (hi[:, 2] < 2.25)
    p = p[near]
    if len(p):
        size = np.sqrt(((p - np.roll(p, 1, 1))[..., :2] ** 2).sum(2).max(1))
        # points on every triangle, closer together than the grid's cells
        fine = np.ceil(np.log2(np.clip(size / (CELL * 0.7), 1.0, 400.0))).astype(int)
        for k in np.unique(fine):
            t, m = p[fine == k], 2 ** int(k)
            i, j = np.meshgrid(np.arange(m + 1), np.arange(m + 1), indexing="ij")
            inside = i + j <= m
            u, v = i[inside] / m, j[inside] / m
            some = max(1, 400000 // len(u))
            for part in range(0, len(t), some):
                s = t[part:part + some]
                q = s[:, None, 0] * (1 - u - v)[None, :, None] + s[:, None, 1] * u[None, :, None] + s[:, None, 2] * v[None, :, None]
                q = q.reshape(-1, 3)
                x, y = ((q[:, 0] - low) / CELL).astype(int), ((q[:, 1] - low) / CELL).astype(int)
                ok = (q[:, 0] >= low) & (q[:, 1] >= low) & (x < n) & (y < n)
                np.maximum.at(grid, y[ok] * n + x[ok], q[ok, 2])
    h = grid.reshape(n, n)
    # steps in the gun's side become slopes, so a charm finds its place on them
    for k in range(2):
        pad = np.full((n + 2, n + 2), NOTHING)
        pad[1:-1, 1:-1] = h
        around = np.stack([pad[1 + a:n + 1 + a, 1 + b:n + 1 + b] for a in (-1, 0, 1) for b in (-1, 0, 1)])
        there = around > NOTHING / 2
        count = there.sum(0)
        mean = np.where(there, around, 0.0).sum(0) / np.maximum(count, 1)
        h = np.where(count > 0, np.where(h > NOTHING / 2, mean, around.max(0) - 0.3 * (k + 1)), NOTHING)
    return h, low


def ball_maps(surface, balls):
    """For each ball's size, how far out its middle has to stay over every cell: the surface grown by the ball."""
    h, low = surface
    n, out = len(h), {}
    for radius in {b[1] for b in balls}:
        r = int(math.ceil(radius / CELL))
        best = np.full((n, n), NOTHING)
        for a in range(-r, r + 1):
            for b in range(-r, r + 1):
                d = (a * a + b * b) * CELL * CELL
                if d > radius * radius * 0.82:
                    continue
                y0, y1, x0, x1 = max(0, -a), min(n, n - a), max(0, -b), min(n, n - b)
                s = h[y0 + a:y1 + a, x0 + b:x1 + b] + math.sqrt(radius * radius - d)
                best[y0:y1, x0:x1] = np.maximum(best[y0:y1, x0:x1], s)
        # where the gun ends there is nothing to rest on: the charm's own joints keep it from swinging far under it
        out[radius] = best.tolist()
    return out, low, n


# ---------------------------------------------------------------------- the swing

def _unit(v, other=(0.0, 0.0, 1.0)):
    l = math.sqrt(float(v @ v))
    return v / l if l > 1e-9 else np.array(other)


class Swing:
    """One charm. state() and restore() give and take everything that changes, for the frames of a scene."""

    def __init__(self, chain):
        self.hinges = self.own_hinges = [(np.array(h[:3]), np.array(h[3:6]), h[6], h[7]) for h in chain["hinges"]]
        rows = chain["nodes"]
        at = np.array([r[:3] for r in rows], float)
        link = [int(r[4]) for r in rows]
        self.mass = np.array([r[3] for r in rows], float)[:, None]
        self.first = [link.index(k) for k in range(3)] + [len(rows)]        # nodes are sorted by link
        self.off = [at[self.first[k]:self.first[k + 1]] - self.hinges[k][0] for k in range(3)]
        self.between = [self.hinges[1][0] - self.hinges[0][0], self.hinges[2][0] - self.hinges[1][0]]
        self.balls = [(int(b[0]), float(b[1]), float(b[2])) for b in chain["balls"]]
        self.gravity = float(chain["gravity"])
        self.liquid = chain.get("liquid")
        body = slice(self.first[2], None)
        self.middle = (at[body] * self.mass[body]).sum(0) / self.mass[body].sum()
        # what it takes to push the charm away from the gun at each ball, by the weight of the ball alone (more than 6 times
        # throws it when the gun moves fast)
        mass, reach = self.mass[body, 0], ((at - self.middle) ** 2)
        every, spin = float(mass.sum()), max(float((reach[body].sum(1) * mass).sum()) * 0.5, 1e-6)
        self.heavier = {i: min(6.0, 1.0 / (float(self.mass[i, 0]) * (1.0 / every + float(reach[i, 1] + reach[i, 2]) / spin)))
                        for i, _r, _f in self.balls}
        self.firm = 0.0
        self.surface = None
        self.turns = self.was = self.before = (0.0, 0.0, 0.0)
        self.up, self.push = np.array((0.0, 0.0, 1.0)), np.zeros(3)
        self.at, self.speed = np.zeros(3), np.zeros(3)
        self.left = self.still = 0.0
        self.end = self.end_was = self.end_before = np.zeros(3)
        self.world = None

    # -- the pose

    def frames(self, turns):
        """[(rotation, hinge point, hinge axis)] of the three plates."""
        out, r, o = [], None, None
        for k, (at, axis, _lo, _hi) in enumerate(self.hinges):
            if k == 0:
                a, o = axis, at
                r = _turn(a, turns[0])
            else:
                o = o + r @ self.between[k - 1]
                a = r @ axis
                r = _turn(a, turns[k]) @ r
            out.append((r, o, a))
        return out

    def _nodes(self, frames):
        return np.concatenate([self.off[k] @ frames[k][0].T + frames[k][1] for k in range(3)])

    def _system(self, p, frames):
        """How the nodes move with each angle, and the angles' masses."""
        js = []
        for k, (_r, o, a) in enumerate(frames):
            j = np.zeros_like(p)
            f = self.first[k]
            x, y, z = a
            j[f:] = (p[f:] - o) @ np.array(((0.0, z, -y), (-z, 0.0, x), (y, -x, 0.0)))        # a x (p - o)
            js.append(j)
        jm = [j * self.mass for j in js]
        m = [[0.0] * 3 for _ in range(3)]
        for a in range(3):
            for b in range(a, 3):
                m[a][b] = m[b][a] = float(np.vdot(jm[a], js[b]))
            m[a][a] += 1e-6
        return js, jm, m

    def _towards(self, turns, target):
        """The angles that bring the nodes closest to target, within the limits."""
        for _ in range(2):
            frames = self.frames(turns)
            p = self._nodes(frames)
            _js, jm, m = self._system(p, frames)
            miss = target - p
            turns = self._limited(turns, m, [float(np.vdot(j, miss)) for j in jm])
        return turns

    def _limited(self, turns, m, b, give=0.0):
        """turns moved by the solution of m * d = b; a hinge that would open too far stops, and the others take the rest.
        give: the share of the way beyond its end that a hinge still goes (what presses on it isn't stopped at once)."""
        fixed, new = {}, list(turns)
        for _ in range(3):
            free = [k for k in range(3) if k not in fixed]
            if free:
                d = _solve([[m[i][j] for j in free] for i in free],
                           [b[i] - sum(m[i][k] * v for k, v in fixed.items()) for i in free])
                for k, x in zip(free, d):
                    new[k] = turns[k] + x
            over = [k for k in free if not self.hinges[k][2] - 1e-9 <= new[k] <= self.hinges[k][3] + 1e-9]
            if not over:
                break
            for k in over:
                end = min(max(new[k], self.hinges[k][2]), self.hinges[k][3])
                new[k] = end + (new[k] - end) * give
                fixed[k] = new[k] - turns[k]
        return tuple(new)

    # -- the gun

    def rest_on(self, points, triangles, reach=None):
        """The charm rests on this gun (vertices in the mount's space, inches), or with None hangs freely."""
        self.surface, self.hinges = None, self.own_hinges
        if points is None or not self.balls or not len(triangles):
            return
        if reach is None:
            frames = self.frames((0.0, 0.0, 0.0))
            p = self._nodes(frames)
            reach = max(float(np.linalg.norm(p[i])) + r for i, r, _f in self.balls) + 0.4
        self.surface = ball_maps(surface_map(points, triangles, reach), self.balls)
        lean = self._lean()
        if lean:
            at, axis, lo, hi = self.own_hinges[1]
            self.hinges = [self.own_hinges[0], (at, axis, lo + lean, hi + lean), self.own_hinges[2]]

    def _lean(self):
        """How far the ring leans out (an angle of the second hinge) so that what sticks out of the gun there is clear of
        the charm. Its own limits are narrow: a long, stiff charm would hang inside of the gun. 0 on a flat side."""
        # as it hangs: its weight below the rivet
        _at, axis, lo, hi = self.own_hinges[0]
        roll = min(max(_angle(axis, self.middle - self.hinges[0][0], np.array((0.0, 0.0, -1.0))), lo), hi)
        rest = self._nodes(self.frames((roll, 0.0, 0.0)))
        more = self._nodes(self.frames((roll, 0.01, 0.0)))      # which way the ring tips the body out of the gun
        f = self.first[2]
        out = side = 1.0 if float((more[f:, 0] - rest[f:, 0]).sum()) > 0.0 else -1.0
        tipped = self._nodes(self.frames((roll, 0.0, 0.01)))
        way = 1.0 if float((tipped[f:, 0] - rest[f:, 0]).sum()) > 0.0 else -1.0
        _at, _axis, lo, hi = self.own_hinges[2]

        def deep(lean, tip=min(max(way * LEAN_TIP, lo), hi)):
            p = self._nodes(self.frames((roll, side * lean, tip)))
            return max(self._depth(p[i], radius) for i, radius, _f in self.balls) - LEAN_LEAVES
        _at, _axis, low, high = self.own_hinges[1]
        stuck = min(deep(side * (low + (high - low) * r / 4.0), lo + (hi - lo) * k / 8.0) for r in range(5) for k in range(9)) + LEAN_LEAVES
        if stuck <= LEAN_FROM:
            return 0.0                  # its own joints bring it out
        out *= min(1.0, (stuck - LEAN_FROM) / (LEAN_FULL - LEAN_FROM))
        was, lean = deep(0.0), 0.0
        if was <= 0.0:
            return 0.0
        while lean < LEAN_MOST - 1e-6:
            now = deep(lean + 0.05)
            if now <= 0.0:
                return out * (lean + 0.05 * was / (was - now))
            was, lean = now, lean + 0.05
        return out * LEAN_MOST

    def _depth(self, p, radius):
        maps, low, n = self.surface
        h = maps[radius]
        u, v = (-p[1] - low) / CELL - 0.5, (p[2] - low) / CELL - 0.5
        i, j = int(math.floor(u)), int(math.floor(v))
        if i < 0 or j < 0 or i >= n - 1 or j >= n - 1:
            return NOTHING
        a, b, c, d = h[j][i], h[j][i + 1], h[j + 1][i], h[j + 1][i + 1]
        low = max(a, b, c, d) - 0.6
        if low < NOTHING / 2:
            return NOTHING
        a, b, c, d = max(a, low), max(b, low), max(c, low), max(d, low)
        u, v = u - i, v - j
        return (a * (1 - u) + b * u) * (1 - v) + (c * (1 - u) + d * u) * v - p[0]

    def _outside(self, turns, before):
        """The balls stay outside of the gun. They leave it gently, so a step in its side doesn't throw them, and each one
        pushes with its own weight. One that sinks in deeper than FIRM_FROM takes the whole charm along, from FIRM_FULL on
        fully: a charm lying on a gun that is turned on its side would sink in."""
        hit = False
        self.firm = 0.0
        for _ in range(8):
            frames = self.frames(turns)
            p = self._nodes(frames)
            push = np.zeros_like(p)
            deep = [(i, d, friction) for i, d, friction in ((i, self._depth(p[i], r), f) for i, r, f in self.balls) if d > 0.0]
            touch = bool(deep)
            if touch:
                firm = [min(max((d - FIRM_FROM) / (FIRM_FULL - FIRM_FROM), 0.0), 1.0) for _i, d, _f in deep]
                self.firm, share = max(firm), max(sum(firm), 1.0)           # several that sink in share the work
            for (i, d, friction), hard in zip(deep, firm if touch else ()):
                push[i, 0] = min(d * 0.4, 0.02) * (1.0 + hard * max(0.0, self.heavier[i] / share - 1.0))
                # it sticks as far as it is pressed on
                y, z = p[i, 1] - before[i, 1], p[i, 2] - before[i, 2]
                far = math.hypot(y, z)
                if friction > 0.0 and far > 1e-7:
                    k = min(1.0, friction * d / far)
                    push[i, 1], push[i, 2] = -y * k, -z * k
            if not touch:
                break
            hit = True
            _js, jm, m = self._system(p, frames)
            turns = self._limited(turns, m, [float(np.vdot(j, push)) for j in jm], GIVE)
        return turns, hit

    # -- time

    def _advance(self, drag):
        keep = math.exp(-drag * STEP)
        now, old = self._nodes(self.frames(self.turns)), self._nodes(self.frames(self.before))
        target = now + (now - old) * keep + (self.push - self.up * self.gravity) * (STEP * STEP)
        guess = tuple(min(max(t + (t - b) * keep, h[2]), h[3]) for t, b, h in zip(self.turns, self.before, self.hinges))
        new = self._towards(guess, target)
        back = self.turns
        if self.surface is not None:
            new, hit = self._outside(new, now)
            if hit:
                # touching the gun takes the movement towards it, and a little of the slide
                frames = self.frames(new)
                p = self._nodes(frames)
                _js, jm, m = self._system(p, frames)
                f = self.first[2]
                lost = np.zeros_like(p)
                lost[f:] = (p[f:] - now[f:]) * (0.25 + 0.5 * self.firm, 0.004, 0.004)
                d = _solve(m, [float(np.vdot(j, lost)) for j in jm])
                back = tuple(b + x for b, x in zip(back, d))
        self.turns, self.before = new, back

    def _felt(self, world, seconds, scale):
        """What the charm feels of the gun's movement. world: the mount's matrix (4x4, inches of the world)."""
        axes = world[:3, :3] / scale
        at = world[:3, :3] @ self.middle + world[:3, 3]
        up = _unit(axes[2])
        self.up = self.up + (up - self.up) * (1.0 - math.exp(-seconds / TURN_DELAY))
        speed = (at - self.at) / scale / max(seconds, 1e-3)
        self.at = at
        speed = speed * (FELT_SPEED / (FELT_SPEED + math.sqrt(float(speed @ speed))))
        felt = self.speed + (speed - self.speed) * (1.0 - math.exp(-seconds / FELT_DELAY))
        push = (self.speed - felt) / max(seconds, 1e-3)
        self.speed = felt
        strong = math.sqrt(float(push @ push))
        if strong > FELT_PUSH:
            push = push * (FELT_PUSH / strong)
        self.push = push @ axes

    def _attach(self, turns):
        r, o, _a = self.frames(turns)[2]
        return o + r @ (np.array(self.liquid[:3]) - self.hinges[2][0])

    def settle(self, world, gravity=1.0):
        """Hangs still, where the mount is now."""
        scale = max(float(np.cbrt(abs(np.linalg.det(world[:3, :3])))), 1e-9)
        self.up, self.push = _unit(world[2, :3] / scale), np.zeros(3)
        self.at, self.speed = world[:3, :3] @ self.middle + world[:3, 3], np.zeros(3)
        self.world = world.copy()
        self.left, self.still, self.pulled = 0.0, 0.0, gravity
        g, self.gravity = self.gravity, self.gravity * max(gravity, 0.0)
        self.turns = tuple(min(max(t, h[2]), h[3]) for t, h in zip(self.turns, self.hinges))
        self.before = self.turns
        calm = 0
        for _ in range(360 if gravity > 0.0 else 0):
            t = self.turns
            self._advance(8.0)
            calm = calm + 1 if max(abs(a - b) for a, b in zip(t, self.turns)) < 2e-5 else 0
            if calm > 5:
                break
        self.gravity = g
        self.before = self.was = self.turns
        if calm > 5 or gravity <= 0.0:
            self.still = ASLEEP                 # it hangs still already: nothing to work out until the gun moves
        if self.liquid:
            self.end = self.end_was = self.end_before = self._attach(self.turns) - self.up * self.liquid[3]

    def place(self, world):
        """Hangs still as it does now, at another place (with the same turn)."""
        self.world = world.copy()
        self.at = world[:3, :3] @ self.middle + world[:3, 3]

    def move(self, world, seconds, gravity=1.0, drag=1.0):
        """On by the time that passed; world: the mount's matrix now (4x4, inches)."""
        if self.world is None:
            self.settle(world, gravity)
            return
        scale = max(float(np.cbrt(abs(np.linalg.det(world[:3, :3])))), 1e-9)
        calm = float(np.abs(world - self.world).max()) < 1e-5 and gravity == self.pulled
        self.pulled = gravity
        self.world = world.copy()
        self._felt(world, seconds, scale)
        self.still = self.still + seconds if calm and float(self.speed @ self.speed) < 0.01 else 0.0
        if self.still > ASLEEP:
            self.was = self.before = self.turns
            return
        g, self.gravity = self.gravity, self.gravity * max(gravity, 0.0)
        pull = (DRAG + HINGE_DRAG) * drag + max(0.0, self.still - 1.5) ** 2 * 6.0
        self.left += min(seconds, 0.25)
        steps = int(self.left / STEP + 1e-6)
        for _ in range(steps):
            self.was = self.turns
            self._advance(pull)
            if self.liquid:
                self._pour(gravity)
        self.left = max(0.0, self.left - steps * STEP)
        self.gravity = g

    def _pour(self, gravity):
        """The surface of the liquid is a pendulum in the charm, with its own weaker gravity."""
        at, length, pull = self._attach(self.turns), self.liquid[3], self.liquid[4] * max(gravity, 0.0)
        now = self.end_was = self.end
        n = now + (now - self.end_before) * math.exp(-LIQUID_DRAG * STEP) + (self.push * 0.5 - self.up * pull) * (STEP * STEP)
        self.end_before = now
        self.end = at + _unit(n - at, (0.0, 0.0, -1.0)) * length

    def pose(self):
        """The three angles now (between two steps)."""
        k = self.left / STEP
        return tuple(a + (b - a) * k for a, b in zip(self.was, self.turns))

    def surface_up(self):
        """Where "up" is for the liquid's surface, in the mount's space."""
        if not self.liquid:
            return self.up
        end = self.end_was + (self.end - self.end_was) * (self.left / STEP)
        return _unit(self._attach(self.pose()) - end)

    _STATE = ("turns", "was", "before", "up", "push", "at", "speed", "left", "still", "end", "end_was", "end_before", "world")

    def state(self):
        return tuple(getattr(self, n) for n in self._STATE)

    def restore(self, state):
        for n, v in zip(self._STATE, state):
            setattr(self, n, v)


def _solve(m, b):
    """m * x = b for up to three unknowns, m symmetric."""
    n = len(b)
    if n == 1:
        return [b[0] / m[0][0]]
    if n == 2:
        (a, c), (_d, e) = m
        det = a * e - c * c
        return [(b[0] * e - b[1] * c) / det, (a * b[1] - c * b[0]) / det]
    (a, c, e), (_f, g, h), (_i, _j, k) = m
    ca, cb, cc = g * k - h * h, e * h - c * k, c * h - e * g
    det = a * ca + c * cb + e * cc
    ce, cf, ci = a * k - e * e, c * e - a * h, a * g - c * c
    x, y, z = b
    return [(ca * x + cb * y + cc * z) / det, (cb * x + ce * y + cf * z) / det, (cc * x + cf * y + ci * z) / det]
