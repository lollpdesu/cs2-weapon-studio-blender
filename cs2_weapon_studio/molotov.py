"""The molotov's cloth and its fire.

The cloth: the game moves it as one bone (molotov_rag_jiggle) that hangs on the bottle, turned by two points of its cloth
physics: the cloth's end and one that keeps it from twisting. Lengths, limits and gravity are the model's.

The fire (first person): the game's effect weapon_molotov_held with its blue part weapon_molotov_fp_fire_blue. Up to 67
flames, each a small moving picture that faces the camera, lives for less than a second, starts blue, turns orange, rises
and grows. The effect starts when the pin is pulled and burns until the bottle is thrown. Numbers and curves are its own.
The game draws it as a part of the world: behind the hands and the bottle, and not enlarged by viewmodel_fov as they are.
It draws the flames a second time for its bloom alone; here that glow is worked out from the flames and drawn as a soft
layer, so it is there in every engine and without the compositor.

Both are worked out frame by frame while the timeline runs (utility.py calls them). The desktop program does the same
(RagSwing.cs, Fire.cs).
"""

import math
import struct

import bpy
import numpy as np
from mathutils import Matrix, Vector

BONE = "cs2_fire"                   # of the viewmodel rig: location X = seconds since the cloth was lit (-1: it isn't)
STEADY = 20.0                       # long after it was lit
RAG = "molotov_rag_jiggle"
STEP = 1.0 / 120.0

# ---------------------------------------------------------------------- the cloth

# inches on the bottle's model, Blender axes: where it hangs, its end and its side point from there, the fire's place
HUNG = Vector((0.0129, 0.0, 8.0129))
END = Vector((2.2812, 0.0, 4.0777)) - HUNG
SIDE = Vector((-2.7371, 0.009, 3.9235)) - HUNG
TIP = HUNG + Vector((2.222, 0.223, -3.817))
END_GRAVITY, SIDE_GRAVITY, END_STRAY, SIDE_STRAY, SIDE_PULL, DRAG = 720.0, 360.0, 4.0, 2.5935, 0.008, 3.5
APART = (END - SIDE).length


def _axes(end, side):
    x = (end - side).normalized()
    z = side.cross(end).normalized()
    return Matrix((x, z.cross(x), z)).transposed()


_REST = _axes(END, SIDE).transposed()


def _near(p, to, most):
    d = p - to
    return to + d * (most / d.length) if d.length > most else p


def _outside(end):
    """The bottle's round body, as the game's cloth sees it: the end stays outside."""
    p = HUNG + end
    k = min(max((7.0 - p.z) / 11.0, 0.0), 1.0)
    r = 0.7748 + (2.7195 - 0.7748) * k + 0.874
    d = math.hypot(p.x, p.y)
    if d >= r or p.z > 7.8:
        return end
    if d < 1e-4:
        return end + Vector((r, 0.0, 0.0))
    return Vector((p.x * r / d, p.y * r / d, p.z)) - HUNG


class Cloth:
    """Two points from where the cloth hangs, with the world's axes. state(): all that changes."""
    FASTEST, DELAY = 120.0, 0.02            # what it feels of the bottle's speed (inches a second), and how late

    def rest(self, at, turn):
        self.at, self.speed, self.left = at.copy(), Vector((0.0, 0.0, 0.0)), 0.0
        self.end = self.end_was = turn @ END
        self.side = self.side_was = turn @ SIDE
        back = turn.transposed()
        for _ in range(120):                    # it hangs already, however the bottle is held
            self._one(Vector((0.0, 0.0, 0.0)), turn, back)
        self.end_was, self.side_was = self.end, self.side

    def state(self):
        return self.end, self.end_was, self.side, self.side_was, self.at, self.speed, self.left

    def restore(self, s):
        self.end, self.end_was, self.side, self.side_was, self.at, self.speed, self.left = s

    def move(self, at, turn, seconds):
        v = (at - self.at) / max(seconds, 1e-3)
        self.at = at.copy()
        v = v * (self.FASTEST / (self.FASTEST + v.length))
        felt = self.speed + (v - self.speed) * (1.0 - math.exp(-seconds / self.DELAY))
        push = (self.speed - felt) / max(seconds, 1e-3)     # the cloth stays behind
        self.speed = felt
        self.left += seconds
        steps = int(self.left / STEP + 1e-4)
        self.left = max(0.0, self.left - steps * STEP)
        back = turn.transposed()
        for _ in range(steps):
            self._one(push, turn, back)

    def _one(self, push, turn, back):
        h = STEP * STEP
        keep = math.exp(-DRAG * STEP)
        end = back @ (self.end + (self.end - self.end_was) * keep + (push - Vector((0.0, 0.0, END_GRAVITY))) * h)
        side = back @ (self.side + (self.side - self.side_was) * keep + (push - Vector((0.0, 0.0, SIDE_GRAVITY))) * h)
        self.end_was, self.side_was = self.end, self.side
        side = side + (SIDE - side) * SIDE_PULL
        for _ in range(4):
            end = _outside(_near(end, END, END_STRAY))
            side = _near(side, SIDE, SIDE_STRAY)
            d = end - side
            off = (d.length - APART) / max(d.length, 1e-4)
            end = end - d * (off * 0.561)
            side = side + d * (off * 0.439)
            end = end * (END.length / max(end.length, 1e-4))
            side = side * (SIDE.length / max(side.length, 1e-4))
        self.end, self.side = turn @ end, turn @ side

    def turned(self, turn):
        """What the cloth does to the resting model (inches), before the bottle moves it."""
        back = turn.transposed()
        r = _axes(back @ self.end, back @ self.side) @ _REST
        return Matrix.Translation(HUNG) @ r.to_4x4() @ Matrix.Translation(-HUNG)


def hang(weapon, arm, mesh):
    """Without an armature the cloth turns with an empty, by the same weights (of the mesh as it was read)."""
    idx, w, names = mesh.get("bone_idx"), mesh.get("bone_w"), mesh.get("bone_names") or []
    if arm is not None or idx is None or w is None or RAG not in names:
        return
    share = np.where(idx == names.index(RAG), w, 0.0).sum(1)
    if not share.any() or len(share) != len(weapon.data.vertices):
        return
    g = weapon.vertex_groups.new(name=RAG)
    for v in np.unique(share[share > 0]):
        g.add(np.nonzero(share == v)[0].tolist(), float(v), 'REPLACE')
    e = bpy.data.objects.new(weapon.name + " Cloth", None)
    e.empty_display_type, e.empty_display_size = 'PLAIN_AXES', 0.01
    (weapon.users_collection[0] if weapon.users_collection else bpy.context.scene.collection).objects.link(e)
    e.hide_render = True
    e["cs2_molotov_part"] = weapon.name
    e.parent = weapon
    e.matrix_parent_inverse = Matrix.Identity(4)
    m = weapon.modifiers.new("CS2 Cloth", 'HOOK')
    m.object, m.vertex_group = e, RAG
    m.matrix_inverse = Matrix.Identity(4)
    m.falloff_type = 'NONE'


def pose_cloth(weapon, arm, turned):
    """turned: the cloth's turn on the resting model, in metres; None: as the model has it."""
    turned = turned or Matrix.Identity(4)
    pb = arm.pose.bones.get(RAG) if arm is not None else None
    if pb is not None:
        rest = pb.bone.matrix_local
        pb.matrix_basis = rest.inverted() @ turned @ rest
        return
    m = weapon.modifiers.get("CS2 Cloth")
    if m is not None and m.object is not None:
        m.object.matrix_basis = turned


# ---------------------------------------------------------------------- the fire's numbers

FLAMES, BLUES = 32, 35
QUADS = FLAMES + BLUES
_FIRE = "materials/particle/fire_small_sim/fire_small_sim_a.vtex"
_BLUE = "materials/particle/fire_gas/fire_gas_batch_b.vtex"

# the effect's curves: x, y and the slope there
_WILD = ((0.0518, 0.0, 0.2633), (1.0951, 0.2747, 0.5133), (2.0, 1.0, 0.8015))
_BIG = ((0.5, 0.8969, -0.5242), (1.0549, 0.606, 0.7182), (1.3398, 1.5, 0.3268), (1.5, 0.7514, -4.6731))
_FALLS = ((0.0, 1.0, -1.9588), (0.4033, 0.2101, -1.0), (1.0, 0.0, -0.352))
_PICTURES = ((0.0, 0.0, 1.9952), (0.243, 0.4848, 1.4079), (0.5797, 0.8161, 0.6806), (1.0, 1.0, -0.0135))
_BLUE_LIFE = ((2.0, 0.5, 0.0861), (3.8761, 0.6616, 0.1667), (5.0, 1.0, 0.3011))


def _curve(p, x):
    x = np.asarray(x, np.float64)
    px, py, ps = np.array(p).T
    i = np.clip(np.searchsorted(px, x, side='right'), 1, len(px) - 1)
    w = px[i] - px[i - 1]
    t = np.clip((x - px[i - 1]) / w, 0.0, 1.0)
    t2, t3 = t * t, t * t * t
    return ((2 * t3 - 3 * t2 + 1) * py[i - 1] + (t3 - 2 * t2 + t) * w * ps[i - 1]
            + (3 * t2 - 2 * t3) * py[i] + (t3 - t2) * w * ps[i])


def _part(x, a, b):
    return np.clip((x - a) / np.maximum(b - a, 1e-6), 0.0, 1.0)


def _bias(x, b):
    return x / ((1.0 / b - 2.0) * (1.0 - x) + 1.0)


def _linear(c):
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


# one row per flame: place 0-2, speed 3-5, colour 6-9, age, life, radius, roll, hold to, hold end, picture, mirrored, blue
_AGE, _LIFE, _RADIUS, _ROLL, _TO, _UNTIL, _SEQ, _MIRROR, _IS_BLUE = range(10, 19)


def _shown(f):
    left = f[:, _LIFE] - f[:, _AGE]
    blue = f[:, _IS_BLUE] > 0.5
    return np.where(blue, _part(f[:, _AGE], 0.0, 0.1) * _part(left, 0.0, 0.15 * f[:, _LIFE]), _part(left, 0.0, 0.25))


class Fire:
    """The flames, inches with the world's axes. state(): all that changes (its arrays are never written to again)."""

    def __init__(self):
        self.out()

    def out(self):
        self.f = np.zeros((0, 19))
        self.lit, self.due, self.blue_due, self.glow, self.tick = -1.0, 0.0, 0.0, 0.0, 0
        self.tip = np.zeros(3)

    def state(self):
        return self.f, self.lit, self.due, self.blue_due, self.glow, self.tick, self.tip

    def restore(self, s):
        self.f, self.lit, self.due, self.blue_due, self.glow, self.tick, self.tip = s

    def move(self, tip, lit, seconds, start):
        """On by the time that passed. lit: seconds since it was lit, below 0: it doesn't burn. start: begins here (a jump
        on the timeline), as if it had been burning."""
        tip = np.array(tip, np.float64)
        # a clip blends out of the fire into one without
        if lit < 0.0 or (self.lit > 3.0 and lit < STEADY - 0.5 and not start):
            self.out()
            return
        if not start and 0.0 <= self.lit < 3.0 and lit > self.lit + max(0.25, seconds * 3.0):
            lit = self.lit + seconds                        # it goes on burning into the next clip
        if start or self.lit < 0.0 or lit < self.lit - 0.02:
            tick = self.tick if not start else 0
            self.out()
            self.tip, self.tick = tip, tick
            t = max(0.0, lit - 1.2)
            while t < lit:
                self._one(tip, t, 1.0 / 60.0)
                t += 1.0 / 60.0
            seconds, start = 0.0, True
        self.lit = lit
        n = max(1, int(math.ceil(seconds * 60.0 - 1e-4))) if seconds > 0.0 else 0
        was = self.tip
        for i in range(n):
            self._one(was + (tip - was) * ((i + 1) / n), lit, seconds / n)
        glow = min(float((self.f[:, 9] * _shown(self.f)).sum()) / 7.0, 1.6)
        self.glow = glow if start else self.glow + (glow - self.glow) * (1.0 - math.exp(-seconds * 14.0))

    def _one(self, tip, lit, h):
        moved = tip - self.tip
        self.tip = tip
        self.tick += 1
        rng = np.random.default_rng((7355608, self.tick))
        f = self.f.copy()
        f[:, _AGE] += h
        f = f[f[:, _AGE] < f[:, _LIFE]]
        blue = f[:, _IS_BLUE] > 0.5
        falls = float(_curve(_FALLS, lit))
        f[:, 5] += np.where(blue, 65.0, 45.0 - 50.0 * falls) * h
        f[:, 3:6] *= 0.9 ** (30.0 * h)
        # the first half of its life a flame goes along with the cloth, then it stays behind
        hold = 1.0 - _part(f[:, _AGE] / f[:, _LIFE], f[:, _TO], f[:, _UNTIL])
        f[:, 0:3] += f[:, 3:6] * h + moved[None] * hold[:, None]
        flames, blues = int((~blue).sum()), int(blue.sum())
        new = []
        if 0.4 <= lit < 1.65:                               # the big flames only while it catches fire
            self.due += 100.0 * h + (4.0 if lit - h < 0.4 else 0.0)
            want = int(self.due)
            self.due -= want
            new += [self._new(rng, tip, lit, False) for _ in range(max(0, min(want, FLAMES - flames)))]
        if lit >= 1.4:
            self.blue_due += 45.0 * h
            want = int(self.blue_due)
            self.blue_due -= want
            new += [self._new(rng, tip, lit, True) for _ in range(max(0, min(want, BLUES - blues)))]
        self.f = np.vstack([f] + new) if new else f

    @staticmethod
    def _new(rng, tip, lit, blue):
        u = rng.uniform
        d = rng.normal(size=3)
        d /= max(np.linalg.norm(d), 1e-6)
        r = np.zeros((1, 19))
        k = u()
        r[0, _TO], r[0, _UNTIL], r[0, _MIRROR], r[0, _IS_BLUE] = u(0.5, 0.6), u(0.8, 1.0), float(u() < 0.5), float(blue)
        r[0, _SEQ] = u()
        if blue:
            r[0, _RADIUS] = u(2.0, 5.0)
            r[0, _LIFE] = _curve(_BLUE_LIFE, r[0, _RADIUS])
            r[0, _ROLL] = u(-35.0, 35.0)
            r[0, 0:3] = tip + d * (0.25 * u() ** (1.0 / 3.0))
            r[0, 6:9] = (np.array((255, 143, 82)) * (1 - k) + np.array((111, 86, 72)) * k) / 255.0
            r[0, 9] = u(0.2902, 0.3686)
            return r
        r[0, _RADIUS] = u(1.0, 2.0) * float(_curve(_BIG, lit))
        r[0, _LIFE] = u(0.25, 0.75)
        r[0, _ROLL] = u(-30.0, 30.0)
        r[0, 0:3] = tip + np.array((0.0, 0.0, u(-1.0, 1.0)))
        r[0, 3:6] = d * u(4.0, 15.0) + np.array((u(-6.0, 6.0), u(-6.0, 6.0), u(-24.0, 32.0))) * float(_curve(_WILD, lit))
        r[0, 6:9] = (np.array((253, 235, 158)) * (1 - k) + np.array((158, 115, 92)) * k) / 255.0
        r[0, 9] = u(0.2745, 0.4706)
        return r

    def corners(self, right, up, strips):
        """(places n*4*3, pictures n*4*2 and the next ones, blend n, colours n*4, blue n, picture's number n): the flames
        facing the camera."""
        f = self.f
        x = f[:, _AGE] / f[:, _LIFE]
        far = np.linalg.norm(f[:, 0:3] - self.tip[None], axis=1)
        blue = f[:, _IS_BLUE] > 0.5
        size = np.where(blue, 0.35 + 0.85 * _bias(x, 0.3),
                        np.where(x < 0.5, 0.25 + 3.5 * x, 2.0 + _bias(np.clip(x * 2.0 - 1.0, 0.0, 1.0), 0.35)))
        near = _part(far, 3.0, 15.0)
        radius = f[:, _RADIUS] * size + 10.0 * near
        t = np.clip((x - 0.5) / -0.15, 0.0, 1.0)[:, None]
        t = t * t * (3.0 - 2.0 * t)
        color = np.empty((len(f), 4))
        color[:, :3] = _linear(f[:, 6:9] * (1.0 - t) + np.array((63, 60, 252)) / 255.0 * t)
        color[:, 3] = f[:, 9] * _shown(f) * (1.0 - near)
        at = np.minimum(1.0, _curve(_PICTURES, x) + 0.25 * _part(far, 5.0, 30.0))
        now, nxt, mix = np.empty((len(f), 4)), np.empty((len(f), 4)), np.empty(len(f))
        shown = np.zeros(len(f), np.int32)                  # the picture's number over both textures
        for i in range(len(f)):
            s = strips[1 if blue[i] else 0]
            q = min(int(f[i, _SEQ] * len(s)), len(s) - 1)
            shown[i] = sum(len(v) for v in s[:q]) + (sum(len(v) for v in strips[0]) if blue[i] else 0)
            s = s[q]
            p = at[i] * (len(s) - 1)
            a = int(p)
            now[i], nxt[i], mix[i] = s[a], s[min(a + 1, len(s) - 1)], p - a
            shown[i] += min(int(p + 0.5), len(s) - 1)
        roll = np.radians(f[:, _ROLL])
        c, n = np.cos(roll)[:, None], np.sin(roll)[:, None]
        r = (right[None] * c + up[None] * n) * radius[:, None]
        v = (up[None] * c - right[None] * n) * radius[:, None]
        cx, cy = np.array((0.0, 1.0, 1.0, 0.0)), np.array((1.0, 1.0, 0.0, 0.0))         # y down, as in the pictures
        places = f[:, None, 0:3] + r[:, None] * (cx * 2 - 1)[None, :, None] + v[:, None] * (1 - cy * 2)[None, :, None]
        u = np.where(f[:, _MIRROR, None] > 0.5, 1.0 - cx[None], cx[None])

        def uv(q):
            return np.stack((q[:, 0:1] + (q[:, 2:3] - q[:, 0:1]) * u, 1.0 - (q[:, 1:2] + (q[:, 3:4] - q[:, 1:2]) * cy[None])), -1)
        return places, uv(now), uv(nxt), mix, color, blue, shown


# ---------------------------------------------------------------------- the fire in the scene

def read_strips(game, vtex):
    """The frames of every sequence of a texture with moving pictures: [[(left, top, right, bottom), ...], ...]."""
    from . import cs2data as cd
    d = game.read(vtex + "_c")
    off, size = cd.resource_blocks(d)["DATA"]
    h = d[off:off + size]
    extra, count = struct.unpack_from("<II", h, 32)
    out = []
    for i in range(count):
        at = 32 + extra + i * 12
        kind, rel, _n = struct.unpack_from("<III", h, at)
        if kind != 2:
            continue
        base = at + 4 + rel
        _v, n = struct.unpack_from("<II", h, base)
        for k in range(n):
            b = base + 8 + k * 32
            first, frames = struct.unpack_from("<II", h, b + 8)
            seq = []
            for q in range(frames):
                p = b + 8 + first + q * 12
                _t, img, _c = struct.unpack_from("<fII", h, p)
                seq.append(struct.unpack_from("<8f", h, p + 4 + img)[4:8])
            if seq:
                out.append(seq)
    return out


_STRIPS = {}


def _strips():
    """The pictures' places, kept on the fire's materials so a scene works without the game."""
    out = []
    for name in ("Molotov Fire", "Molotov Fire Blue"):
        if name not in _STRIPS:
            mat = next((m for m in bpy.data.materials if m.get("cs2_fire") == name and m.get("cs2_strips")), None)
            if mat is None:
                return None
            flat, _STRIPS[name] = [float(v) for v in mat["cs2_strips"]], []
            at = 0
            for n in mat["cs2_strip_lengths"]:
                _STRIPS[name].append(np.array(flat[at:at + n * 4]).reshape(-1, 4))
                at += n * 4
        out.append(_STRIPS[name])
    return out


def _material(game, vtex, name):
    from . import materials as mats, textures as tx
    old = next((m for m in bpy.data.materials if m.get("cs2_fire") == name and m.library is None), None)
    if old is not None:
        return old
    strips = read_strips(game, vtex)
    dots = _dots(game, vtex, strips)
    mat, nt, bsdf = mats._new_material(name)
    mat["cs2_fire"] = name
    mat["cs2_strips"] = [float(v) for s in strips for f in s for v in f]
    mat["cs2_strip_lengths"] = [len(s) for s in strips]
    mat["cs2_dots"] = [round(float(v), 5) for v in dots.ravel()]
    _STRIPS.pop(name, None)
    _STRIPS.pop("dots", None)
    out = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial")
    nt.nodes.remove(bsdf)
    link = nt.links.new
    img = tx.load_image(game, vtex, "rgba")

    def node(kind, loc, **props):
        n = nt.nodes.new(kind)
        n.location = loc
        for k, v in props.items():
            setattr(n, k, v)
        return n

    def math_(op, a, b, loc):
        n = node("ShaderNodeMath", loc, operation=op)
        for i, v in enumerate((a, b)):
            if v is None:
                continue
            if isinstance(v, (int, float)):
                n.inputs[i].default_value = v
            else:
                link(v, n.inputs[i])
        return n.outputs[0]

    pics = []
    for i, uv in enumerate(("Now", "Next")):
        m = node("ShaderNodeUVMap", (-1500, 300 - 300 * i), uv_map=uv)
        pics.append(mats._image_node(nt, img, (-1300, 300 - 300 * i), m.outputs["UV"], uv, 'EXTEND'))
    blend = node("ShaderNodeAttribute", (-1300, -300), attribute_name="Mix")
    flame = node("ShaderNodeAttribute", (-1300, -500), attribute_name="Flame")
    pic = node("ShaderNodeMix", (-1000, 300), data_type='RGBA')
    link(blend.outputs["Fac"], pic.inputs[0])
    link(pics[0].outputs["Color"], pic.inputs[6])
    link(pics[1].outputs["Color"], pic.inputs[7])
    solid = node("ShaderNodeMix", (-1000, 50))
    link(blend.outputs["Fac"], solid.inputs[0])
    link(pics[0].outputs["Alpha"], solid.inputs[2])
    link(pics[1].outputs["Alpha"], solid.inputs[3])
    cover = math_('MULTIPLY', solid.outputs[0], flame.outputs["Alpha"], (-800, 50))
    tint = node("ShaderNodeVectorMath", (-800, 300), operation='MULTIPLY')
    link(pic.outputs[2], tint.inputs[0])
    link(flame.outputs["Color"], tint.inputs[1])
    # the effect's own numbers: 2.75 times as bright, and added to itself three times. Many flames on top of each other get
    # far brighter than white
    lit = node("ShaderNodeVectorMath", (-600, 300), operation='SCALE')
    link(tint.outputs[0], lit.inputs[0])
    link(math_('MULTIPLY', cover, 2.75 * 4.0, (-600, 50)), lit.inputs["Scale"])
    glow = node("ShaderNodeEmission", (1150, 250))
    glow.name = glow.label = "Fire Strength"
    glow.inputs["Strength"].default_value = STRENGTH
    link(lit.outputs[0], glow.inputs["Color"])
    clear = node("ShaderNodeBsdfTransparent", (1150, 50))
    link(math_('SUBTRACT', 1.0, cover, (950, 0)), clear.inputs["Color"])
    add = node("ShaderNodeAddShader", (1350, 200))
    link(glow.outputs[0], add.inputs[0])
    link(clear.outputs[0], add.inputs[1])
    out.location = (1550, 200)
    link(add.outputs[0], out.inputs["Surface"])
    mats._set_blend(mat, 'BLEND')
    return mat


def _glow_material(name="Molotov Fire Glow"):
    """Adds the colours of the layer's corners to what is behind it."""
    from . import materials as mats
    old = next((m for m in bpy.data.materials if m.get("cs2_fire") == name and m.library is None), None)
    if old is not None:
        return old
    mat, nt, bsdf = mats._new_material(name)
    mat["cs2_fire"] = name
    nt.nodes.remove(bsdf)
    out = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial")
    at = nt.nodes.new("ShaderNodeAttribute")
    at.attribute_name, at.location = "Flame", (-400, 0)
    e = nt.nodes.new("ShaderNodeEmission")
    e.name = e.label = "Fire Strength"
    e.inputs["Strength"].default_value, e.location = STRENGTH, (-150, 80)
    c = nt.nodes.new("ShaderNodeBsdfTransparent")
    c.location = (-150, -80)
    add = nt.nodes.new("ShaderNodeAddShader")
    add.location = (80, 0)
    nt.links.new(at.outputs["Color"], e.inputs["Color"])
    nt.links.new(e.outputs[0], add.inputs[0])
    nt.links.new(c.outputs[0], add.inputs[1])
    nt.links.new(add.outputs[0], out.inputs["Surface"])
    mats._set_blend(mat, 'BLEND')
    return mat


STRENGTH, WATTS = 1.0, 0.3          # how bright the flames are, and the light beside them (the game has none)
BEHIND, BEFORE = 1.45, 0.3          # how far away the fire is drawn, and the glow over the hands: parts of its real distance

# the game's bloom (basepostprocess.vpost): widths in pixels of a picture 1080 high, and how much of each. Its finest
# level (5.56, 0.30217) is left out: it repeats the flames themselves
_LEVELS = ((13.02, 0.151085), (26.85, 0.151085), (54.88, 0.395662))
CELLS, DOTS = 56, 12                # the glow layer is CELLS x CELLS, a flame's picture DOTS x DOTS for it
SEEN = 0.55                         # the part of the fire that nothing covers: only that glows in the game
VEIL = 0.25                         # how much of the glow lies over the hands and the bottle


def _dots(game, vtex, strips, mip=0):
    """Every picture of a texture as DOTS x DOTS colours (linear, times opacity) and opacities."""
    from . import textures as tx
    a = tx.decode(game, vtex, mip)
    a = np.asarray(a[0] if isinstance(a, tuple) else a)
    h, w = a.shape[:2]
    out = []
    for seq in strips:
        for l, t, r, b in seq:
            q = a[int(round(t * h)):max(int(round(b * h)), int(round(t * h)) + DOTS), int(round(l * w)):max(int(round(r * w)), int(round(l * w)) + DOTS)].astype(np.float32) / 255.0
            q = np.concatenate((_linear(q[..., :3]) * q[..., 3:4], q[..., 3:4]), -1)
            y, x = np.linspace(0, q.shape[0], DOTS + 1).astype(int), np.linspace(0, q.shape[1], DOTS + 1).astype(int)
            q = np.add.reduceat(np.add.reduceat(q, y[:-1], 0), x[:-1], 1) / (np.diff(y)[:, None, None] * np.diff(x)[None, :, None])
            out.append(q)
    return np.array(out, np.float32)


def _all_dots():
    """The small pictures of both textures, from the materials."""
    if "dots" not in _STRIPS:
        parts = []
        for name in ("Molotov Fire", "Molotov Fire Blue"):
            mat = next((m for m in bpy.data.materials if m.get("cs2_fire") == name and m.get("cs2_dots")), None)
            if mat is None:
                return None
            parts.append(np.array(mat["cs2_dots"], np.float32).reshape(-1, DOTS, DOTS, 4))
        _STRIPS["dots"] = np.concatenate(parts)
    return _STRIPS["dots"]


def glow(places, color, shown, right, up, pixel):
    """The light the flames throw into the camera around them, as the game's bloom shows it: the layer's corners (inches,
    CELLS + 1 squared), their colours, linear. pixel: inches of a picture 1080 high at the fire."""
    dots = _all_dots()
    if dots is None or not len(places):
        return None
    v = dots[shown] * color[:, None, None, 3:4]
    v[..., :3] *= color[:, None, None, :3] * (6.0 * 3.0)            # the effect's second drawing: 6 times as bright, added twice
    return spread(places, v, right, up, pixel, SEEN)


def spread(places, v, right, up, pixel, seen, levels=_LEVELS):
    """The game's bloom of some cards (corners as above) with DOTS x DOTS lights each: (x, y, light) of a grid on the camera's
    plane. seen: the part of them that nothing covers. Cards whose lights have no opacity only add up."""
    flat = np.stack((places @ right, places @ up), -1)              # on the camera's plane
    lo, hi = flat.reshape(-1, 2).min(0), flat.reshape(-1, 2).max(0)
    side = float((hi - lo).max()) + 5.0 * _LEVELS[-1][0] * pixel
    corner = (lo + hi) / 2.0 - side / 2.0
    n = CELLS + 1
    cell = side / CELLS
    # every dot of every flame into the cells
    k = (np.arange(DOTS) + 0.5) / DOTS
    kx, ky = np.meshgrid(k, k)
    p00, p10, p01 = flat[:, 3], flat[:, 2], flat[:, 0]              # top left, top right, bottom left
    at = p00[:, None, None] + (p10 - p00)[:, None, None] * kx[None, ..., None] + (p01 - p00)[:, None, None] * ky[None, ..., None]
    area = np.linalg.norm(p10 - p00, axis=1) * np.linalg.norm(p01 - p00, axis=1) / DOTS ** 2 / cell ** 2
    v = v * area[:, None, None, None]
    g = (at - corner) / cell
    i = np.clip(np.floor(g).astype(int), 0, n - 2)
    fr = g - i
    sums = np.zeros((n * n, 4))
    for dx in (0, 1):
        for dy in (0, 1):
            w = (fr[..., 0] if dx else 1 - fr[..., 0]) * (fr[..., 1] if dy else 1 - fr[..., 1])
            idx = ((i[..., 1] + dy) * n + i[..., 0] + dx).ravel()
            for c in range(4):
                sums[:, c] += np.bincount(idx, (v[..., c] * w).ravel(), n * n)
    # flames in front cover some of the ones behind them
    dense = np.maximum(sums[:, 3:4], 1e-6)
    m = (sums[:, :3] * ((1.0 - np.exp(-dense)) / dense)).reshape(n, n, 3)
    x = np.arange(n) * cell
    out = np.zeros_like(m)
    for sigma, share in levels:
        s = math.hypot(sigma * pixel, 0.6 * cell)
        q = np.exp(-0.5 * ((x[:, None] - x[None]) / s) ** 2) * cell / (s * math.sqrt(2.0 * math.pi))
        out += share * (q @ (m.transpose(2, 0, 1) @ q.T)).transpose(1, 2, 0)
    # laid over the picture as the game does, then back into light
    out *= seen
    b = _linear(np.clip(out / (out + 0.187) * 1.035, 0.0, 1.0))
    edge = np.minimum(np.arange(n), np.arange(n)[::-1]) / (CELLS * 0.08)
    edge = np.clip(np.minimum.outer(edge, edge), 0.0, 1.0)
    b *= (edge * edge * (3.0 - 2.0 * edge))[..., None]
    gx, gy = np.meshgrid(corner[0] + x, corner[1] + x)
    return gx, gy, b


def add_fire(context, game, rig, weapon):
    """The flames and their light, hanging on the viewmodel's rig: so they are drawn with viewmodel_fov like the hands."""
    if fire_of(rig) is not None:
        return
    coll = weapon.users_collection[0] if weapon.users_collection else context.scene.collection
    me = bpy.data.meshes.new("Molotov Fire")
    n = CELLS + 1
    faces = [(i * 4, i * 4 + 1, i * 4 + 2, i * 4 + 3) for i in range(QUADS)]
    for layer in range(2):
        z = QUADS * 4 + layer * n * n
        faces += [(z + y * n + x, z + y * n + x + 1, z + (y + 1) * n + x + 1, z + (y + 1) * n + x) for y in range(CELLS) for x in range(CELLS)]
    me.from_pydata([(0.0, 0.0, 0.0)] * (QUADS * 4 + 2 * n * n), [], faces)
    for uv in ("Now", "Next"):
        me.uv_layers.new(name=uv, do_init=False)
    me.attributes.new("Mix", 'FLOAT', 'POINT')
    me.attributes.new("Flame", 'FLOAT_COLOR', 'POINT')
    me.materials.append(_material(game, _FIRE, "Molotov Fire"))
    me.materials.append(_material(game, _BLUE, "Molotov Fire Blue"))
    me.materials.append(_glow_material())
    me.polygons.foreach_set("material_index", [0] * FLAMES + [1] * BLUES + [2] * (2 * CELLS * CELLS))
    o = bpy.data.objects.new("Molotov Fire", me)
    lamp = bpy.data.lights.new("Molotov Fire Light", 'POINT')
    lamp.color, lamp.energy, lamp.shadow_soft_size = (1.0, 0.42, 0.11), 0.0, 0.04
    l = bpy.data.objects.new("Molotov Fire Light", lamp)
    for q in (o, l):
        coll.objects.link(q)
        q.parent = rig
        q.matrix_parent_inverse = Matrix.Identity(4)
        q["cs2_viewmodel_rig"] = rig
        q["cs2_molotov_part"] = weapon.name
    # the lamp lights the hands; the pictures would do it a second time, and their squares would throw shadows
    o.visible_shadow = False
    o.visible_diffuse = False
    o.hide_select = True
    rig["cs2_fire"] = o
    rig["cs2_fire_light"] = l
    # Cycles stops after 8 clear surfaces one behind the other and shows black; the flames are more
    cy = getattr(context.scene, "cycles", None)
    if cy is not None and cy.transparent_max_bounces < 80:
        cy.transparent_max_bounces = 80


def fire_of(rig):
    o = rig.get("cs2_fire") if rig is not None else None
    return o if isinstance(o, bpy.types.Object) and o.name in bpy.data.objects else None


def lit_now(rig, depsgraph):
    r = rig.evaluated_get(depsgraph) if depsgraph is not None else rig
    pb = r.pose.bones.get(BONE)
    return float(pb.location[0]) if pb is not None else -1.0


def _layers(rig, far):
    """How far away the flames and the veil in front of them are drawn, as shares of the cloth's distance. In first person
    behind the hands and the bottle; on a whole agent, which may be seen from anywhere, right behind the cloth."""
    if not rig.get("cs2_whole") or far < 1.0:
        return BEHIND, BEFORE
    return 1.0 + 1.5 / far, 1.0 - 1.5 / far


def show_fire(rig, fire, to_rig, eye, right, up, pixel, strength):
    """Writes the flames and their glow into the mesh. to_rig: from inches of the world into the rig's own space, eye: the
    camera's place, pixel: inches of a picture 1080 high, for every inch of distance."""
    o = fire_of(rig)
    strips = _strips() if o is not None else None
    if strips is None:
        return
    me = o.data
    right, up, eye = np.array(right), np.array(up), np.array(eye)
    n = CELLS + 1
    count = QUADS * 4 + 2 * n * n
    if len(me.vertices) != count:                           # made by an earlier test version
        return
    m = np.array(to_rig)
    ahead = np.cross(up, right)
    BEHIND, BEFORE = _layers(rig, float(np.linalg.norm(fire.tip - eye)))

    def place(p, share):
        return (eye + (p - eye) * share) @ m[:3, :3].T + m[:3, 3]
    co = np.empty((count, 3), np.float32)
    co[:] = place(fire.tip, BEHIND)                         # the unused ones: no size
    color = np.zeros((count, 4), np.float32)
    now, nxt, mix = np.zeros((QUADS, 4, 2), np.float32), np.zeros((QUADS, 4, 2), np.float32), np.zeros(count, np.float32)
    if len(fire.f) and strength > 0.0:
        places, a, b, w, c, blue, shown = fire.corners(right, up, strips)
        slot = np.where(blue, FLAMES + np.cumsum(blue) - 1, np.cumsum(~blue) - 1)
        first = slot[:, None] * 4 + np.arange(4)[None]
        co[first] = place(places, BEHIND)
        now[slot], nxt[slot], mix[first], color[first] = a, b, w[:, None], c[:, None]
        far = float((fire.tip - eye) @ ahead)
        g = glow(places, c, shown, right, up, pixel * abs(far)) if abs(far) > 1e-3 else None
        if g is not None:
            gx, gy, light = g
            p = gx[..., None] * right + gy[..., None] * up + ahead * float(fire.tip @ ahead)
            for layer, (share, part) in enumerate(((BEHIND * 0.99, 1.0 - VEIL), (BEFORE, VEIL))):
                z = QUADS * 4 + layer * n * n
                co[z:z + n * n] = place(p.reshape(-1, 3), share)
                color[z:z + n * n, :3] = light.reshape(-1, 3) * part
                color[z:z + n * n, 3] = 1.0
    me.vertices.foreach_set("co", co.ravel())
    uv = np.zeros((len(me.loops), 2), np.float32)
    for name, v in (("Now", now), ("Next", nxt)):
        uv[:QUADS * 4] = v.reshape(-1, 2)
        me.attributes[name].data.foreach_set("vector", uv.ravel())
    me.attributes["Mix"].data.foreach_set("value", mix)
    me.attributes["Flame"].data.foreach_set("color", color.ravel())
    me.update()
    for mat in me.materials:
        e = mat.node_tree.nodes.get("Fire Strength") if mat is not None else None
        if e is not None and abs(e.inputs["Strength"].default_value - STRENGTH * strength) > 1e-5:
            e.inputs["Strength"].default_value = STRENGTH * strength
    l = rig.get("cs2_fire_light")
    if isinstance(l, bpy.types.Object) and l.type == 'LIGHT':
        l.location = place(fire.tip + np.array((0.0, 0.0, 1.5)), 1.0)
        l.data.energy = WATTS * fire.glow * strength


def key_clip(rig, act, path, frames, step, fps):
    """When the cloth burns in a clip, as keys of the helper bone: lit when the pin is pulled, until the bottle is thrown."""
    if BONE not in rig.pose.bones:
        return
    file = path.rsplit("/", 1)[-1]
    i = np.arange(frames)
    lit = i / fps if file.startswith("pullpin") else np.full(frames, STEADY if file.startswith("throwcharge") else -1.0)
    fc = act.fcurve_ensure_for_datablock(rig, 'pose.bones["%s"].location' % BONE, index=0, group_name=BONE)
    fc.keyframe_points.add(frames)
    co = np.empty(frames * 2, np.float32)
    co[0::2], co[1::2] = 1.0 + i * step, lit
    fc.keyframe_points.foreach_set("co", co)
    fc.keyframe_points.foreach_set("interpolation", np.full(frames, 1, np.int32))
    fc.update()
