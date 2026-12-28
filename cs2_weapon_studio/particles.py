"""The game's particle effects (.vpcf) as far as firing a weapon uses them: what makes the particles, what gives them their
start, what moves them, and the cards, streaks and bands they are drawn as. Plain numbers, nothing of Blender's scene;
effects.py puts them into it. The desktop program has the same rules (EffectFile.cs, Effects.cs).

Everything is in inches on the game's axes: X forward, Y left, Z up."""

import math
import random

from mathutils import Euler, Quaternion, Vector

POINTS = 8
ONE, ZERO = Vector((1.0, 1.0, 1.0)), Vector((0.0, 0.0, 0.0))
UP, AHEAD = Vector((0.0, 0.0, 1.0)), Vector((1.0, 0.0, 0.0))


# ---------------------------------------------------------------------- small helpers

def _num(v, d=0.0):
    if isinstance(v, dict):
        v = v.get("m_flLiteralValue", d)
    try:
        return float(v)
    except (TypeError, ValueError):
        return d


def _f(o, key, d=0.0):
    return _num(o[key], d) if o.get(key) is not None else d


def _on(o, key, d=False):
    v = o.get(key)
    return d if v is None else str(v).lower() in ("true", "1")


def _v(o, key, d=ZERO):
    v = o.get(key)
    return Vector([_num(x) for x in v[:3]]) if isinstance(v, (list, tuple)) and len(v) >= 3 else d.copy()


def _part(x, a, b):
    if a == b:
        return 1.0 if x >= b else 0.0
    return min(1.0, max(0.0, (x - a) / (b - a)))


def _smooth(x):
    return x * x * (3.0 - 2.0 * x)


def _bend(x, b):
    return 0.0 if b <= 0.0 else 1.0 if b >= 1.0 else x / ((1.0 - x) * (1.0 / b - 2.0) + 1.0)


def _lin(c):
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def linear(c):
    return Vector([_lin(min(max(float(x), 0.0), 255.0) / 255.0) for x in c[:3]])


def _lerp(a, b, k):
    return a + (b - a) * k


def _times(a, b):
    return Vector((a[0] * b[0], a[1] * b[1], a[2] * b[2]))


def chance(seed, what, grain=0):
    """The same number for the same particle every time, another for the next one."""
    h = (seed * 73856093 ^ what * 19349663 ^ grain * 83492791) & 0xffffffff
    h = ((h ^ h >> 16) * 0x7feb352d) & 0xffffffff
    h = ((h ^ h >> 15) * 0x846ca68b) & 0xffffffff
    return ((h ^ h >> 16) & 0xffffff) / 16777216.0


def _swirl(p, t, seed):
    """A smooth field that whirls without gathering anywhere: the noise that drives smoke."""
    s, sin, cos = seed % 97, math.sin, math.cos
    return Vector((
        sin(p.y * 1.7 + s + t * 2) * cos(p.z * 1.3 - s) + 0.5 * sin(p.z * 3.1 + s * 2 - t * 3),
        sin(p.z * 1.9 - s + t * 2.3) * cos(p.x * 1.5 + s) + 0.5 * sin(p.x * 2.9 + s * 3 + t * 3),
        sin(p.x * 1.6 + s - t * 1.7) * cos(p.y * 1.8 + s) + 0.5 * sin(p.y * 3.3 - s + t * 2.6)))


def turned(pitch, yaw, roll):
    """The game's angles in degrees as a turn."""
    r = math.radians
    return Euler((r(roll), r(pitch), r(yaw)), 'XYZ').to_quaternion()


# ---------------------------------------------------------------------- one particle

_FIELDS = {1: "life", 3: "radius", 4: "roll", 5: "roll_speed", 7: "alpha", 8: "age", 9: "seq", 10: "trail", 11: "id", 12: "yaw", 13: "seq2", 16: "alpha2",
           18: "s1", 20: "pitch", 26: "s2", 27: "s3", 34: "force", 38: "picture", 39: "x1", 40: "x2"}
_VECTORS = {0: "at", 6: "color", 17: "spare", 21: "normal"}


class Grain:
    __slots__ = ("at", "speed", "color", "normal", "spare", "life", "age", "radius", "roll", "roll_speed", "alpha", "alpha2", "trail", "yaw", "pitch",
                 "picture", "s1", "s2", "s3", "force", "x1", "x2", "id", "seq", "seq2", "push", "first")

    def __init__(self):
        self.at, self.speed, self.color, self.normal, self.spare = ZERO.copy(), ZERO.copy(), ONE.copy(), AHEAD.copy(), ZERO.copy()
        self.life, self.age, self.radius, self.alpha, self.alpha2, self.trail = 1.0, 0.0, 5.0, 1.0, 1.0, 0.1
        self.roll = self.roll_speed = self.yaw = self.pitch = self.picture = self.s1 = self.s3 = self.x1 = self.x2 = 0.0
        self.s2 = self.force = 1.0
        self.id = self.seq = self.seq2 = 0
        self.push = ZERO.copy()
        self.first = None

    @property
    def part(self):
        return self.age / self.life if self.life > 0.0 else 1.0

    def get(self, field):
        n = _FIELDS.get(field)
        return float(getattr(self, n)) if n else 0.0

    def set(self, field, v):
        n = _FIELDS.get(field)
        if n is None or n in ("age", "id"):
            return
        setattr(self, n, min(1.0, max(0.0, v)) if n in ("alpha", "alpha2") else int(v) if n in ("seq", "seq2") else v)


# the value of a particle nobody asks for: numbers of a whole effect
NOBODY = Grain()


# ---------------------------------------------------------------------- numbers and vectors of a file

def _curve(p, x):
    if x <= p[0][0]:
        return p[0][1]
    for (x0, y0, s0), (x1, y1, s1) in zip(p, p[1:]):
        if x < x1:
            w = x1 - x0
            t = (x - x0) / w
            t2, t3 = t * t, t * t * t
            return (2 * t3 - 3 * t2 + 1) * y0 + (t3 - 2 * t2 + t) * w * s0 + (3 * t2 - 2 * t3) * y1 + (t3 - t2) * w * s1
    return p[-1][1]


def _biased(x, by, power):
    x = min(1.0, max(0.0, x))
    if power:
        e = 1.0 - min(by, 1.0) if by >= 0.0 else 20.0 - min(1.0, max(0.0, by + 1.0)) * 19.0
        return 1.0 if e <= 0.0 else x ** min(e, 20.0)
    return _bend(x, min(1.0, max(0.0, (by + 1.0) * 0.5)))


class Amount:
    """A number in an effect file: fixed, random, a curve over the age, or taken from a control point."""
    made = 0

    def __init__(self, v, d=0.0):
        Amount.made += 1
        self.id, self.kind, self.value = Amount.made, "", _num(v, d)
        self.curve, self.span, self.times = None, None, 1.0
        if not isinstance(v, dict):
            return
        kind = str(v.get("m_nType", ""))[8:]
        if kind in ("RANDOM_UNIFORM", "RANDOM_BIASED"):
            self.kind = "random"
            self.low, self.high, self.flip = _f(v, "m_flRandomMin"), _f(v, "m_flRandomMax"), _on(v, "m_bHasRandomSignFlip")
            self.bias = (_f(v, "m_flBiasParameter"), str(v.get("m_nBiasType")).endswith("EXPONENTIAL")) if kind.endswith("BIASED") else None
        elif kind == "CONTROL_POINT_COMPONENT":
            self.kind, self.point, self.axis = "point", min(POINTS - 1, max(0, int(_f(v, "m_nControlPoint")))), min(2, max(0, int(_f(v, "m_nVectorComponent"))))
        elif kind == "PARTICLE_FLOAT":
            self.kind, self.field = "field", int(_f(v, "m_nScalarAttribute", 3))
        else:
            self.kind = {"PARTICLE_AGE": "age", "PARTICLE_AGE_NORMALIZED": "part", "COLLECTION_AGE": "effect", "PARTICLE_NUMBER": "id", "PARTICLE_SPEED": "speed"}.get(kind, "")
        if not self.kind:
            return
        how = str(v.get("m_nMapType", ""))
        if how.endswith("_MULT"):
            self.times = _f(v, "m_flMultFactor", 1.0)
        elif how.endswith("_CURVE"):
            self.curve = [(_f(p, "x"), _f(p, "y"), _f(p, "m_flSlopeOutgoing")) for p in (v.get("m_Curve") or {}).get("m_spline") or []] or None
        elif "_REMAP" in how:
            self.span = (_f(v, "m_flInput0"), _f(v, "m_flInput1", 1.0), _f(v, "m_flOutput0"), _f(v, "m_flOutput1", 1.0))
            self.shape = (_f(v, "m_flBiasParameter"), str(v.get("m_nBiasType")).endswith("EXPONENTIAL")) if how.endswith("BIASED") else None

    def at(self, s, g=NOBODY):
        k = self.kind
        if not k:
            return self.value
        if k == "random":
            x = chance(s.seed, self.id, g.id)
            if self.bias:
                x = _biased(x, *self.bias)
            x = self.low + (self.high - self.low) * x
            if self.flip and chance(s.seed, self.id + 7919, g.id) < 0.5:
                x = -x
        elif k == "point":
            x = s.points[self.point][self.axis]
        elif k == "field":
            x = g.get(self.field)
        else:
            x = g.age if k == "age" else g.part if k == "part" else s.age if k == "effect" else float(g.id) if k == "id" else g.speed.length
        if self.curve:
            return _curve(self.curve, x)
        if self.span is None:
            return x * self.times
        a, b, y0, y1 = self.span
        x = _part(x, a, b)
        if self.shape:
            x = _biased(x, *self.shape)
        return y0 + (y1 - y0) * x


def _amount(o, key, d=0.0):
    return Amount(o.get(key) if o.get(key) is not None else d, d)


class Triple:
    """A vector in an effect file."""

    def __init__(self, v, d=ZERO):
        self.kind, self.a, self.b = "", d.copy(), None
        if isinstance(v, (list, tuple)):
            if len(v) >= 3:
                self.a = Vector([_num(x) for x in v[:3]])
            return
        if not isinstance(v, dict):
            return
        kind = str(v.get("m_nType", ""))[10:]
        if kind == "LITERAL_COLOR":
            self.a = linear(v.get("m_LiteralColor") or (255, 255, 255))
        elif kind == "FLOAT_COMPONENTS":
            self.kind, self.parts = "parts", [_amount(v, "m_FloatComponent" + c) for c in "XYZ"]
        elif kind == "FLOAT_INTERP_CLAMPED":
            self.kind, self.by, self.span = "between", _amount(v, "m_FloatInterp"), (_f(v, "m_flInterpInput0"), _f(v, "m_flInterpInput1", 1.0))
            self.a, self.b = _v(v, "m_vInterpOutput0"), _v(v, "m_vInterpOutput1", ONE)
        elif kind == "PARTICLE_VECTOR":
            self.kind, self.field, self.a = "field", int(_f(v, "m_nVectorAttribute", 6)), _v(v, "m_vVectorAttributeScale", ONE)
        elif kind == "RANDOM_UNIFORM":
            self.kind, self.a, self.b = "random", _v(v, "m_vRandomMin"), _v(v, "m_vRandomMax")
        else:
            self.a = _v(v, "m_vLiteralValue", d)

    def at(self, s, g=NOBODY):
        k = self.kind
        if not k:
            return self.a
        if k == "parts":
            return Vector([p.at(s, g) for p in self.parts])
        if k == "between":
            return self.a.lerp(self.b, _part(self.by.at(s, g), *self.span))
        if k == "field":
            n = _VECTORS.get(self.field)
            return _times(getattr(g, n), self.a) if n else ZERO
        return s.between(self.a, self.b)


def _triple(o, key, d=ZERO):
    return Triple(o.get(key), d)


# ---------------------------------------------------------------------- how it is drawn

_CHANNELS = {"RGB": 1, "A": 2, "RGB_A": 3, "RGBA_RGBALPHA": 4, "A_RGBALPHA": 5}
_LAYS = {"MOD2X": 1, "REPLACE": 2, "ADD": 3, "SUBTRACT": 4, "AVERAGE": 5}


class Layer:
    """One of the pictures on a card, laid over the ones before it."""

    def __init__(self, t, strips):
        c = t.get("m_TextureControls") or {}
        self.texture = path(t.get("m_hTexture"))
        self.blend, self.clamp = _amount(t, "m_flTextureBlend", 1.0), _on(c, "m_bClampUVs")
        self.su, self.sv = _amount(c, "m_flFinalTextureScaleU", 1.0), _amount(c, "m_flFinalTextureScaleV", 1.0)
        self.ou, self.ov = _amount(c, "m_flFinalTextureOffsetU"), _amount(c, "m_flFinalTextureOffsetV")
        self.mix = _CHANNELS.get(str(t.get("m_nTextureChannels", ""))[31:], 0)
        self.mode = _LAYS.get(str(t.get("m_nTextureBlendMode", ""))[25:], 0)
        self.frames = strips.get(self.texture) or [[(0.0, 0.0, 1.0, 1.0)]]
        self.sheet = bool(strips.get(self.texture))

    def place(self, s, g):
        """(scale u, scale v, offset u, offset v): where a corner of the card lies in the picture. Without a sheet the
        scale works from the middle."""
        u, v, a, b = self.su.at(s, g) or 1.0, self.sv.at(s, g) or 1.0, self.ou.at(s, g), self.ov.at(s, g)
        if self.sheet:
            return 1.0 / u, 1.0 / v, a, b
        a, b = a + 0.5, b + 0.5
        return 1.0 / u, 1.0 / v, a - math.floor(a) - 0.5 / u, b - math.floor(b) - 0.5 / v


class Draw:
    """How the particles of a system are drawn: cards, streaks along their way, or a band through all of them."""

    def __init__(self, o, strips):
        self.shape = str(o.get("_class"))[11:].lower()                  # sprites, trails, ropes
        self.blend = str(o.get("m_nOutputBlendMode") or "")[27:] or "ALPHA"
        self.glow = _on(o, "m_bOnlyRenderInEffectsBloomPass")           # only for the bloom
        self.flat = str(o.get("m_nOrientationType")).endswith("PARTICLE_NORMAL")
        self.over, self.self_ = _amount(o, "m_flOverbrightFactor", 1.0), _amount(o, "m_flAddSelfAmount")
        self.lit, self.own = _amount(o, "m_flDiffuseAmount", 1.0), _amount(o, "m_flSelfIllumAmount")
        self.radius, self.alpha, self.color = _amount(o, "m_flRadiusScale", 1.0), _amount(o, "m_flAlphaScale", 1.0), _triple(o, "m_vecColorScale", ONE)
        self.head_wide, self.tail_wide = _amount(o, "m_flRadiusHeadTaper", 1.0), _amount(o, "m_flRadiusTaper", 1.0)
        self.head_alpha, self.tail_alpha = _amount(o, "m_flHeadAlphaScale", 1.0), _amount(o, "m_flTailAlphaScale", 1.0)
        self.head_color, self.tail_color = _triple(o, "m_vecHeadColorScale", ONE), _triple(o, "m_vecTailColorScale", ONE)
        self.rate = _f(o, "m_flAnimationRate", 0.1)
        self.timing = {"ANIMATION_TYPE_FIT_LIFETIME": 1, "ANIMATION_TYPE_MANUAL_FRAMES": 2}.get(str(o.get("m_nAnimationType")), 0)
        self.min_length, self.max_length, self.length = _f(o, "m_flMinLength"), _f(o, "m_flMaxLength", 2000.0), _f(o, "m_flLengthScale", 1.0)
        self.length_fade, self.ratio = _f(o, "m_flLengthFadeInTime"), _f(o, "m_flConstrainRadiusToLengthRatio", 1.0)
        self.min_size, self.max_size = _f(o, "m_flMinSize"), _f(o, "m_flMaxSize", 5000.0)
        self.fade0, self.fade1 = _f(o, "m_flStartFadeDot", 1.0), _f(o, "m_flEndFadeDot", 2.0)
        self.world_size, self.scroll, self.offset = _amount(o, "m_flTextureVWorldSize", 10.0), _amount(o, "m_flTextureVScrollRate"), _amount(o, "m_flTextureVOffset")
        self.layers, self.ramp = [], []
        for t in o.get("m_vecTexturesInput") or []:
            if not _on(t, "m_bEnabled", True):
                continue
            kind = str(t.get("m_nTextureType"))
            if kind == "SPRITECARD_TEXTURE_1D_COLOR_LOOKUP":
                self.ramp = [(_f(q, "m_flPosition"), tuple(linear(q["m_Color"]))) for q in (t.get("m_Gradient") or {}).get("m_Stops") or [] if len(q.get("m_Color") or ()) >= 3][:6]
            # pictures that push others around: too fine to see in the moment a flash lasts
            elif kind not in ("SPRITECARD_TEXTURE_ANIMMOTIONVEC", "SPRITECARD_TEXTURE_UVDISTORTION") and len(self.layers) < 3 and path(t.get("m_hTexture")):
                self.layers.append(Layer(t, strips))
        # smoke is lit by what is around it, everything else shines
        self.smoke = self.blend in ("ALPHA", "LIGHTEN") and self.own.at(None) == 0.0 if not self.own.kind else False

    def look(self):
        """What its material depends on."""
        return (self.blend, self.smoke, tuple((l.texture, l.mix, l.mode, l.clamp, l.sheet) for l in self.layers), tuple((round(a, 4), tuple(round(x, 4) for x in c)) for a, c in self.ramp))


def path(p):
    return str(p or "").split(":", 1)[-1].strip('"')


def _put(how, v, now, first):
    if how == "PARTICLE_SET_SCALE_INITIAL_VALUE":
        return first * v
    if how == "PARTICLE_SET_ADD_TO_INITIAL_VALUE":
        return first + v
    if how == "PARTICLE_SET_SCALE_CURRENT_VALUE":
        return now * v
    if how == "PARTICLE_SET_ADD_TO_CURRENT_VALUE":
        return now + v
    return v


def _putv(how, v, now):
    return _times(now, v) if "SCALE" in how else now + v if "ADD" in how else v.copy()


# ---------------------------------------------------------------------- an effect

_AXIS = {"PARTICLE_CP_AXIS_Y": (0, 1, 0), "PARTICLE_CP_AXIS_Z": (0, 0, 1), "PARTICLE_CP_AXIS_NEGATIVE_X": (-1, 0, 0), "PARTICLE_CP_AXIS_NEGATIVE_Y": (0, -1, 0),
         "PARTICLE_CP_AXIS_NEGATIVE_Z": (0, 0, -1)}
# the weapon stands as good as still; there is no wind, no ground, and nothing reads these values
_NOTHING = {"C_INIT_InheritVelocity", "C_INIT_PositionPlaceOnGround", "C_OP_ExternalWindForce", "C_OP_WorldTraceConstraint", "C_OP_RemapSpeed", "C_OP_SetControlPointOrientation",
            "C_OP_PointVectorAtNextParticle", "C_OP_RenderStandardLight", "C_OP_RenderOmni2Light"}


class File:
    """An effect with everything it starts. files: {path: its data}, strips: {texture: the places of its pictures}."""

    def __init__(self, name, files, strips, known=None):
        d = files[name]
        known = {} if known is None else known
        known[name] = self
        self.name = name
        self.own = {"INHERITABLE_BOOL_TRUE": True, "INHERITABLE_BOOL_FALSE": False}.get(str(d.get("m_nViewModelEffect")))
        self.most, self.group, self.at_start = min(256, int(_f(d, "m_nMaxParticles", 1000))), int(_f(d, "m_nGroupID")), int(_f(d, "m_nInitialParticles"))
        self.radius, self.life = _f(d, "m_flConstantRadius", 5.0), _f(d, "m_flConstantLifespan", 1.0)
        c = d.get("m_ConstantColor") or ()
        self.color = linear(c) if len(c) >= 3 else ONE
        self.alpha = _num(c[3], 255.0) / 255.0 if len(c) >= 4 and _num(c[3]) > 0 else 1.0
        self.before, self.emit, self.start, self.move, self.draws, self.models, self.children, self.choices, self.unknown = [], [], [], [], [], [], [], [], []
        self.stop = None
        self.setups = {str(o.get("m_name")): [(int(_f(q, "m_iControlPoint")), str(q.get("m_attachmentName") or "") if "POINT" in str(q.get("m_iAttachType")) else "", _v(q, "m_vecOffset"))
                                              for q in o.get("m_drivers") or []] for o in d.get("m_controlPointConfigurations") or []}
        self.light = next((_f(o, "m_flIntensity", 1.0) for o in d.get("m_Renderers") or [] if o.get("_class") == "C_OP_RenderStandardLight"), 0.0)
        for o in d.get("m_PreEmissionOperators") or []:
            self._add(o, self.before)
        for o in d.get("m_Emitters") or []:
            self._add(o, self.emit)
        for o in d.get("m_Initializers") or []:
            self._add(o, self.start)
        # forces first, then what moves the particles by them
        for key in ("m_ForceGenerators", "m_Operators", "m_Constraints"):
            for o in d.get(key) or []:
                self._add(o, self.move)
        for o in d.get("m_Renderers") or []:
            kind = str(o.get("_class"))
            if kind == "C_OP_RenderModels":
                m = next((path(q.get("m_model")) for q in o.get("m_ModelList") or [] if q.get("m_model")), "")
                if m:
                    self.models.append((m, _amount(o, "m_flRadiusScale", 1.0)))
            elif kind in ("C_OP_RenderSprites", "C_OP_RenderTrails", "C_OP_RenderRopes"):
                draw = Draw(o, strips)
                if draw.layers:
                    self.draws.append(draw)
            elif kind not in _NOTHING:
                self.unknown.append(kind)
        for o in d.get("m_Children") or []:
            c = path(o.get("m_ChildRef"))
            if c in files and not _on(o, "m_bDisableChild") and not _on(o, "m_bEndCap"):
                self.children.append((known.get(c) or File(c, files, strips, known), _f(o, "m_flDelay")))

    def all(self):
        yield self
        for c, _d in self.children:
            yield from c.all()

    def _add(self, o, into):
        kind = str(o.get("_class"))
        if kind in _NOTHING:
            return
        make = _BLOCKS.get(kind)
        if make is None:
            self.unknown.append(kind)
            return
        fn = make(self, o, str(o.get("m_nSetMethod") or ""))
        if fn is not None:
            into.append(fn)


# Every building block: (file, its settings, how it sets a value) -> a function of the running effect. Starters take
# (s, g), all others (s, h).

def _strength(o):
    a0, a1, b0, b1 = _f(o, "m_flOpStartFadeInTime"), _f(o, "m_flOpEndFadeInTime"), _f(o, "m_flOpStartFadeOutTime"), _f(o, "m_flOpEndFadeOutTime")
    by = _amount(o, "m_flOpStrength", 1.0)
    if not by.kind and by.value >= 1.0 and max(a0, a1, b0, b1) <= 0.0:
        return lambda s, g: 1.0
    return lambda s, g: by.at(s, g) * (_part(s.age, a0, a1) if max(a0, a1) > 0.0 else 1.0) * (1.0 - _part(s.age, b0, b1) if max(b0, b1) > 0.0 else 1.0)


def _burst(f, o, how):
    count, at = _amount(o, "m_nParticlesToEmit", 100.0), _amount(o, "m_flStartTime")

    def go(s, h):
        t = at.at(s)
        if s.age - h < t - 1e-6 <= s.age or s.fresh and t <= s.age:
            s.add(int(round(count.at(s))))
    return go


def _stream(f, o, how):
    rate, lasts, since, by = _amount(o, "m_flEmitRate", 100.0), _amount(o, "m_flEmissionDuration"), _amount(o, "m_flStartTime"), _amount(o, "m_flOpStrength", 1.0)

    def go(s, h):
        a, l = since.at(s), lasts.at(s)
        if s.age < a or l > 0.0 and s.age > a + l:
            return
        s.due += rate.at(s) * by.at(s) * h
        n = int(s.due)
        s.due -= n
        s.add(n)
    return go


def _init_float(f, o, how):
    v, by, field, one = _amount(o, "m_InputValue"), _amount(o, "m_flOpStrength", 1.0), int(_f(o, "m_nOutputField", 3)), str(o["_class"]).endswith("Collection")

    def go(s, g):
        now, k = g.get(field), by.at(s, g)
        x = _put(how, v.at(s, NOBODY if one else g), now, now)
        g.set(field, x if k >= 1.0 else now + (x - now) * k)
    return go


def _init_vec(f, o, how):
    v, field = _triple(o, "m_InputValue"), int(_f(o, "m_nOutputField", 6))
    name = _VECTORS.get(field)

    def go(s, g):
        if field == 2:
            g.speed = ZERO.copy()               # where it was before: it stands still
        elif name:
            setattr(g, name, _putv(how, v.at(s, g), getattr(g, name)))
    return go


def _color(f, o, how):
    a, b = _v(o, "m_ColorMin", Vector((255.0,) * 3)), _v(o, "m_ColorMax", Vector((255.0,) * 3))

    def go(s, g):
        g.color = linear(a.lerp(b, s.r.random()))
    return go


def _sequence(f, o, how):
    a, b, each, name = int(_f(o, "m_nSequenceMin")), int(_f(o, "m_nSequenceMax")), _on(o, "m_bShuffle"), "seq2" if "Second" in o["_class"] else "seq"

    def go(s, g):
        setattr(g, name, a + (g.id + s.seed) % (b - a + 1) if each else s.r.randint(min(a, b), b))
    return go


def _sphere(f, o, how):
    r0, r1, s0, s1 = _amount(o, "m_fRadiusMin"), _amount(o, "m_fRadiusMax"), _amount(o, "m_fSpeedMin"), _amount(o, "m_fSpeedMax")
    bias, v0, v1, only = _triple(o, "m_vecDistanceBias", ONE), _triple(o, "m_LocalCoordinateSystemSpeedMin"), _triple(o, "m_LocalCoordinateSystemSpeedMax"), _v(o, "m_vecDistanceBiasAbs")
    local, cp = _on(o, "m_bLocalCoords"), int(_f(o.get("m_TransformInput") or {}, "m_nControlPoint"))

    def go(s, g):
        way = s.direction()
        a, b = r0.at(s, g), r1.at(s, g)
        p = _times(way, bias.at(s, g))
        p = Vector([abs(x) if k else x for x, k in zip(p, only)])
        if p.length > 1e-5:
            p.normalize()
        p *= a + (b - a) * s.r.random() ** (1.0 / 3.0)
        turn = s.turn(cp)
        g.at = s.points[cp] + (turn @ p if local else p)
        g.speed = turn @ s.between(v0.at(s, g), v1.at(s, g)) + way * s.r.uniform(s0.at(s, g), s1.at(s, g))
    return go


def _box(f, o, how):
    a, b = _v(o, "m_vecMin"), _v(o, "m_vecMax")

    def go(s, g):
        g.at = s.points[0] + s.between(a, b)
    return go


def _ring(f, o, how):
    n, r, s0, s1 = _amount(o, "m_flParticlesPerOrbit", -1.0), _amount(o, "m_flInitialRadius"), _amount(o, "m_flInitialSpeedMin"), _amount(o, "m_flInitialSpeedMax")
    angles, even = [_amount(o, k) for k in ("m_flPitch", "m_flYaw", "m_flRoll")], _on(o, "m_bEvenDistribution")

    def go(s, g):
        c = n.at(s)
        a = (g.id + 1) * math.tau / max(1.0, len(s.grains) + 1 if c < 0 else c) if even else s.r.random() * math.tau
        way = s.turn(0) @ (turned(*[x.at(s, g) for x in angles]) @ Vector((math.cos(a), math.sin(a), 0.0)))
        g.at = s.points[0] + way * r.at(s, g)
        g.speed = way * s.r.uniform(s0.at(s, g), s1.at(s, g))
    return go


def _shift(f, o, how):
    a, b, local = _triple(o, "m_OffsetMin"), _triple(o, "m_OffsetMax"), _on(o, "m_bLocalCoords")

    def go(s, g):
        p = s.between(a.at(s, g), b.at(s, g))
        g.at = g.at + (s.turn(0) @ p if local else p)
    return go


def _speed(f, o, how):
    a, b, s0, s1 = _triple(o, "m_LocalCoordinateSystemSpeedMin"), _triple(o, "m_LocalCoordinateSystemSpeedMax"), _amount(o, "m_fSpeedMin"), _amount(o, "m_fSpeedMax")

    def go(s, g):
        g.speed = g.speed + s.turn(0) @ s.between(a.at(s, g), b.at(s, g)) + s.direction() * s.r.uniform(s0.at(s, g), s1.at(s, g))
    return go


def _speed_noise(f, o, how):
    a, b = _triple(o, "m_vecOutputMin"), _triple(o, "m_vecOutputMax", ONE)

    def go(s, g):
        x, y = a.at(s, g), b.at(s, g)
        g.speed = g.speed + s.turn(0) @ ((s.between(x, y) + s.between(x, y)) * 0.5)
    return go


def _speed_normal(f, o, how):
    a, b = _f(o, "m_fSpeedMin"), _f(o, "m_fSpeedMax")

    def go(s, g):
        g.speed = g.speed + g.normal * s.r.uniform(a, b)
    return go


def _outward(f, o, how):
    def go(s, g):
        d = g.at - s.points[0]
        g.normal = d.normalized() if d.length > 1e-5 else AHEAD.copy()
    return go


def _scale(f, o, how):
    k, by, cp = _f(o, "m_flScale", 1.0), int(_f(o, "m_nScaleControlPointNumber", -1)), int(_f(o, "m_nControlPointNumber"))
    r, p, v = _on(o, "m_bScaleRadius", True), _on(o, "m_bScalePosition", True), _on(o, "m_bScaleVelocity", True)

    def go(s, g):
        x = k * ((s.points[by].x or 1.0) if by >= 0 else 1.0)
        if r:
            g.radius *= x
        if p:
            g.at = s.points[cp] + (g.at - s.points[cp]) * x
        if v:
            g.speed = g.speed * x
    return go


def _spread(f, o, how):
    from_, to, a, b = int(_f(o, "m_nFieldInput", 8)), int(_f(o, "m_nFieldOutput")), _f(o, "m_flInputMin"), _f(o, "m_flInputMax", 1.0)
    x, y, local = _v(o, "m_vecOutputMin"), _v(o, "m_vecOutputMax", ONE), _on(o, "m_bLocalCoords", True)

    def go(s, g):
        v = x.lerp(y, _part(g.get(from_), a, b))
        if to == 0:
            g.at, g.speed = s.points[0] + (s.turn(0) @ v if local else v), ZERO.copy()
        elif to in _VECTORS:
            setattr(g, _VECTORS[to], v)
    return go


def _noise(f, o, how):
    field, a, b = int(_f(o, "m_nFieldOutput", 3)), _f(o, "m_flOutputMin"), _f(o, "m_flOutputMax", 1.0)
    return lambda s, g: g.set(field, (s.r.uniform(a, b) + s.r.uniform(a, b)) * 0.5)


def _older(f, o, how):
    a, b = _f(o, "m_flAgeMin"), _f(o, "m_flAgeMax")

    def go(s, g):
        g.age += s.r.uniform(a, b) * g.life
    return go


def _warp(f, o, how):
    a, b = _v(o, "m_vecWarpMin", ONE), _v(o, "m_vecWarpMax", ONE)

    def go(s, g):
        g.at = s.points[0] + _times(g.at - s.points[0], s.between(a, b))
    return go


def _align(f, o, how):
    axis = Vector(_AXIS.get(str(o.get("m_nControlPointAxis")), (1, 0, 0)))

    def go(s, g):
        g.normal = s.turn(0) @ axis
    return go


def _between(f, o, how):
    a, b, to = _amount(o, "m_flSpeedMin", 1.0), _amount(o, "m_flSpeedMax", 1.0), int(_f(o, "m_nEndControlPointNumber", 1))

    def go(s, g):
        way = s.points[to] - g.at
        far, speed = max(way.length, 1e-3), max(1.0, s.r.uniform(a.at(s, g), b.at(s, g)))
        g.speed, g.life = way * (speed / far), far / speed
    return go


def _by_distance(f, o, how):
    a, b, x, y = _amount(o, "m_flInputMin"), _amount(o, "m_flInputMax", 128.0), _amount(o, "m_flOutputMin"), _amount(o, "m_flOutputMax", 1.0)
    cp, field = int(_f(o, "m_nStartCP")), int(_f(o, "m_nFieldOutput", 3))

    def go(s, g):
        k, now = _part((g.at - s.points[cp]).length, a.at(s, g), b.at(s, g)), g.get(field)
        g.set(field, _put(how, _lerp(x.at(s, g), y.at(s, g), k), now, now))
    return go


def _in_line(f, o, how):
    n, far, to = _amount(o, "m_flNumToAssign", 100.0), _amount(o, "m_fMaxDistance"), int(_f(o.get("m_PathParams") or {}, "m_nEndControlPointNumber"))

    def go(s, g):
        c = n.at(s)
        g.at = s.points[0].lerp(s.points[to], min(1.0, g.id / (c - 1.0)) if c > 1.0 else 0.0) + s.direction() * (far.at(s, g) * s.r.random())
        g.speed = ZERO.copy()
    return go


def _from_parent(f, o, how):
    keep = _f(o, "m_flVelocityScale")

    def go(s, g):
        p = s.parent.grains if s.parent is not None else ()
        if p:
            q = p[g.id % len(p)]
            g.at, g.speed = q.at.copy(), q.speed * keep
    return go


# -- what moves them

def _movement(f, o, how):
    pull, drag = _v(o, "m_Gravity"), min(1.0, max(0.0, _f(o, "m_fDrag")))

    def go(s, h):
        keep, down = (1.0 - drag) ** (30.0 * h), s.world(pull)
        for g in s.grains:
            g.speed = (g.speed + (down + g.push) * h) * keep
            g.push = ZERO.copy()
            g.at = g.at + g.speed * h
    return go


def _decay(f, o, how):
    k = _strength(o)

    def go(s, h):
        for g in s.grains:
            if g.age >= g.life and k(s, g) > 0.0:
                g.life = -1.0
    return go


def _fade_out(f, o, how):
    a, b, part, soft = _f(o, "m_flFadeOutTimeMin", 0.25), _f(o, "m_flFadeOutTimeMax", 0.25), _on(o, "m_bProportional", True), _on(o, "m_bEaseInAndOut", True)

    def go(s, h):
        for g in s.grains:
            last = a + (b - a) * chance(s.seed + 31, 1, g.id)
            k = min(1.0, max(0.0, (1.0 - g.part if part else g.life - g.age) / last)) if last > 0.0 else 1.0
            g.alpha = g.first.alpha * (_smooth(k) if soft else k)
    return go


def _fade_in(f, o, how):
    a, b, part = _f(o, "m_flFadeInTimeMin", 0.25), _f(o, "m_flFadeInTimeMax", 0.25), _on(o, "m_bProportional", True)

    def go(s, h):
        for g in s.grains:
            first, x = a + (b - a) * chance(s.seed + 17, 1, g.id), g.part if part else g.age
            if x < first:
                g.alpha = g.first.alpha * _smooth(x / first)
    return go


def _fade_tracer(f, o, how):
    i0, i1, o0, o1 = _f(o, "m_flStartFadeInTime"), _f(o, "m_flEndFadeInTime", 0.5), _f(o, "m_flStartFadeOutTime", 0.5), _f(o, "m_flEndFadeOutTime", 1.0)
    a, b = _f(o, "m_flStartAlpha", 1.0), _f(o, "m_flEndAlpha")

    def go(s, h):
        for g in s.grains:
            x = g.part
            k = a if x < i0 else a + (1.0 - a) * _smooth(_part(x, i0, i1)) if x < i1 else 1.0 if x < o0 else 1.0 + (b - 1.0) * _smooth(_part(x, o0, o1))
            g.alpha = g.first.alpha * k
            if x >= 1.0:
                g.life = -1.0
    return go


def _grow(f, o, how):
    t0, t1, a, b, bend, soft = _f(o, "m_flStartTime"), _f(o, "m_flEndTime", 1.0), _f(o, "m_flStartScale", 1.0), _f(o, "m_flEndScale", 1.0), _f(o, "m_flBias", 0.5), _on(o, "m_bEaseInAndOut")

    def go(s, h):
        for g in s.grains:
            if g.part < t0 or t1 < 1.0 and g.part > t1:
                continue
            k = _part(g.part, t0, t1)
            g.radius = g.first.radius * (a + (b - a) * (_smooth(k) if soft else _bend(k, bend)))
    return go


def _ramp(f, o, how):
    rate, a, b, field, k = _f(o, "m_Rate"), _f(o, "m_flStartTime"), _f(o, "m_flEndTime", 1.0), int(_f(o, "m_nField", 3)), _strength(o)

    def go(s, h):
        for g in s.grains:
            if a <= g.part < b:
                g.set(field, g.get(field) + rate * h * k(s, g))
    return go


def _toward(f, o, how):
    field, v, a, b = int(_f(o, "m_nFieldOutput", 3)), _amount(o, "m_flOutput", 1.0), _f(o, "m_flStartTime"), _f(o, "m_flEndTime", 1.0)

    def go(s, h):
        for g in s.grains:
            g.set(field, _lerp(g.first.get(field), v.at(s, g), _part(g.part, a, b)))
    return go


def _set_float(f, o, how):
    v, field = _amount(o, "m_InputValue"), int(_f(o, "m_nOutputField", 3))

    def go(s, h):
        for g in s.grains:
            g.set(field, _put(how, v.at(s, g), g.get(field), g.first.get(field)))
    return go


def _remap(f, o, how):
    from_, to, a, b, x, y = int(_f(o, "m_nFieldInput", 8)), int(_f(o, "m_nFieldOutput", 3)), _f(o, "m_flInputMin"), _f(o, "m_flInputMax", 1.0), _f(o, "m_flOutputMin"), _f(o, "m_flOutputMax", 1.0)

    def go(s, h):
        for g in s.grains:
            g.set(to, _lerp(x, y, _part(g.get(from_), a, b)))
    return go


def _color_fade(f, o, how):
    to, a, b, soft = linear(o.get("m_ColorFade") or (255, 255, 255)), _f(o, "m_flFadeStartTime"), _f(o, "m_flFadeEndTime", 1.0), _on(o, "m_bEaseInOut", True)

    def go(s, h):
        for g in s.grains:
            k = _part(g.part, a, b)
            g.color = g.first.color.lerp(to, _smooth(k) if soft else k)
    return go


def _lock(f, o, how):
    a, b, range_, turn, k = _f(o, "m_flStartTime_min", 1.0), _f(o, "m_flEndTime_min", 1.0), _f(o, "m_flRange"), _on(o, "m_bLockRot"), _strength(o)
    cp = int(_f(o.get("m_TransformInput") or {}, "m_nControlPoint"))

    def go(s, h):
        now, was = s.points[cp], s.were[cp]
        by = s.rotation @ s.was_rotation.inverted() if turn and cp == 0 else None
        if by is None and (now - was).length < 1e-7:
            return
        for g in s.grains:
            w = (1.0 if a >= 1.0 else 1.0 - _part(g.part, a, max(a, b))) * k(s, g)
            if range_ > 0.0:
                w *= 1.0 - min(1.0, (g.at - now).length / range_)
            if w <= 0.0:
                continue
            d = g.at - was
            g.at = g.at.lerp(now + (by @ d if by is not None else d), w)
            if by is not None:
                g.speed = g.speed.lerp(by @ g.speed, w)
    return go


def _dampen(f, o, how):
    cp, range_, scale, k = int(_f(o, "m_nControlPointNumber")), _f(o, "m_flRange", 100.0), _f(o, "m_flScale", 1.0), _strength(o)

    def go(s, h):
        for g in s.grains:
            d = (g.at - s.points[cp]).length
            if d < range_:
                g.speed = g.speed * min(1.0, max(0.001, 1.0 - (1.0 - d / range_) * scale * k(s, g))) ** (30.0 * h)
    return go


def _not_faster(f, o, how):
    most = _amount(o, "m_flMaxVelocity")

    def go(s, h):
        for g in s.grains:
            l, m = g.speed.length, most.at(s, g)
            if m > 0.0 and l > m:
                g.speed = g.speed * (m / l)
    return go


def _curl(f, o, how):
    size, often, k = _triple(o, "m_vecNoiseScale", ONE), _triple(o, "m_vecNoiseFreq", ONE), _strength(o)

    def go(s, h):
        for g in s.grains:
            g.push = g.push + _times(_swirl(_times(g.at * 0.05, often.at(s, g)), s.age, s.seed), size.at(s, g)) * k(s, g)
    return go


def _turbulence(f, o, how):
    a, b, x, y, k = _v(o, "m_vecNoiseAmount0", ONE), _v(o, "m_vecNoiseAmount1", ONE * 0.5), _f(o, "m_flNoiseCoordScale0", 1.0), _f(o, "m_flNoiseCoordScale1"), _strength(o)

    def go(s, h):
        for g in s.grains:
            p = g.at * 0.1
            g.push = g.push + (_times(_swirl(p * x, s.age, s.seed), a) + _times(_swirl(p * y, s.age, s.seed + 5), b)) * k(s, g)
    return go


def _force(f, o, how):
    force, by, local, k = _triple(o, "m_vForce"), _amount(o, "m_flForceScale", 1.0), _f(o, "m_nCP", -1.0) == 0.0, _strength(o)

    def go(s, h):
        for g in s.grains:
            v = force.at(s, g) * (by.at(s, g) * k(s, g))
            g.push = g.push + (s.turn(0) @ v if local else v)
    return go


def _local_force(f, o, how):
    force, k = _triple(o, "m_vecAccel"), _strength(o)

    def go(s, h):
        for g in s.grains:
            g.push = g.push + (s.turn(0) @ force.at(s, g)) * k(s, g)
    return go


def _tumble(f, o, how):
    a, b, x, y = _v(o, "m_vecRotAxisMin", UP), _v(o, "m_vecRotAxisMax", UP), _f(o, "m_flRotRateMin", 180.0), _f(o, "m_flRotRateMax", 180.0)

    def go(s, h):
        for g in s.grains:
            c = chance(s.seed + 53, 1, g.id)
            axis = a.lerp(b, c)
            g.normal = Quaternion(axis.normalized() if axis.length > 1e-3 else UP, math.radians(x + (y - x) * c) * h) @ g.normal
    return go


def _spin(f, o, how):
    rate = _f(o, "m_nSpinRateDegrees")

    def go(s, h):
        for g in s.grains:
            g.roll += (rate or g.roll_speed) * h
    return go


def _cull(f, o, how):
    share, since = _f(o, "m_flCullPerc", 0.5), _f(o, "m_flCullStart")

    def go(s, h):
        for g in s.grains:
            if g.part >= since and chance(s.seed + 71, 1, g.id) < share:
                g.life = -1.0
    return go


def _far_scale(f, o, how):
    a, b, x, y, field = _f(o, "m_flInputMin"), _f(o, "m_flInputMax", 128.0), _f(o, "m_flOutputMin"), _f(o, "m_flOutputMax", 1.0), int(_f(o, "m_nFieldOutput", 3))

    def go(s, h):
        for g in s.grains:
            g.set(field, _put(how, _lerp(x, y, _part((g.at - s.points[0]).length, a, b)), g.get(field), g.first.get(field)))
    return go


def _set_vec(f, o, how):
    v, name = _triple(o, "m_InputValue"), {6: "color", 17: "spare"}.get(int(_f(o, "m_nOutputField", 6)))

    def go(s, h):
        for g in s.grains if name else ():
            setattr(g, name, _putv(how, v.at(s, g), getattr(g, name)))
    return go


def _set_point(f, o, how):
    v, cp = _triple(o, "m_vecCP1Pos"), int(_f(o, "m_nCP1"))

    def go(s, h):
        s.points[cp] = v.at(s).copy()
    if 0 < cp < POINTS:
        f.before.append(go)


def _point_distance(f, o, how):
    a, b, to, axis = int(_f(o, "m_nStartCP")), int(_f(o, "m_nEndCP", 1)), int(_f(o, "m_nOutputCP", 2)), min(2, max(0, int(_f(o, "m_nOutputCPField"))))
    i0, i1, x, y = _f(o, "m_flInputMin"), _f(o, "m_flInputMax", 128.0), _f(o, "m_flOutputMin"), _f(o, "m_flOutputMax", 1.0)

    def go(s, h):
        s.points[to][axis] = _lerp(x, y, _part((s.points[a] - s.points[b]).length, i0, i1))
    if 0 < to < POINTS:
        f.before.append(go)


def _choose(f, o, how):
    f.choices.append((int(_f(o, "m_nChildGroupID", 1)), _amount(o, "m_flNumberOfChildren", 1.0)))


def _stop(f, o, how):
    f.stop = _amount(o, "m_flDuration", 1.0)


def _with_parent(f, o, how):
    if int(_f(o, "m_nFieldOutput", 3)) != 0:
        return None

    def go(s, h):
        p = s.parent.grains if s.parent is not None else ()
        for i, g in enumerate(s.grains if p else ()):
            g.at = p[min(i, len(p) - 1)].at.copy()
    return go


_BLOCKS = {
    "C_OP_InstantaneousEmitter": _burst, "C_OP_ContinuousEmitter": _stream,
    "C_INIT_InitFloat": _init_float, "C_INIT_InitFloatCollection": _init_float, "C_INIT_InitVec": _init_vec, "C_INIT_RandomColor": _color,
    "C_INIT_RandomSequence": _sequence, "C_INIT_RandomSecondSequence": _sequence, "C_INIT_CreateWithinSphereTransform": _sphere, "C_INIT_CreateWithinBox": _box,
    "C_INIT_RingWave": _ring, "C_INIT_PositionOffset": _shift, "C_INIT_VelocityRandom": _speed, "C_INIT_InitialVelocityNoise": _speed_noise,
    "C_INIT_VelocityFromNormal": _speed_normal, "C_INIT_RemapInitialDirectionToTransformToVector": _outward, "C_INIT_GlobalScale": _scale,
    "C_INIT_RemapScalarToVector": _spread, "C_INIT_CreationNoise": _noise, "C_INIT_AgeNoise": _older, "C_INIT_PositionWarp": _warp, "C_INIT_PositionWarpScalar": _warp,
    "C_INIT_NormalAlignToCP": _align, "C_INIT_MoveBetweenPoints": _between, "C_INIT_DistanceToCPInit": _by_distance, "C_INIT_CreateSequentialPathV2": _in_line,
    "C_INIT_CreateFromParentParticles": _from_parent,
    "C_OP_BasicMovement": _movement, "C_OP_Decay": _decay, "C_OP_FadeOut": _fade_out, "C_OP_FadeIn": _fade_in, "C_OP_FadeAndKillForTracers": _fade_tracer,
    "C_OP_InterpolateRadius": _grow, "C_OP_RampScalarLinearSimple": _ramp, "C_OP_LerpScalar": _toward, "C_OP_SetFloat": _set_float, "C_OP_RemapScalar": _remap,
    "C_OP_ColorInterpolate": _color_fade, "C_OP_PositionLock": _lock, "C_OP_DampenToCP": _dampen, "C_OP_MaxVelocity": _not_faster, "C_OP_CurlNoiseForce": _curl,
    "C_OP_TurbulenceForce": _turbulence, "C_OP_PerParticleForce": _force, "C_OP_LocalAccelerationForce": _local_force, "C_OP_RotateVector": _tumble,
    "C_OP_SpinUpdate": _spin, "C_OP_Spin": _spin, "C_OP_Cull": _cull, "C_OP_DistanceToTransform": _far_scale, "C_OP_SetVec": _set_vec,
    "C_OP_SetSingleControlPointPosition": _set_point, "C_OP_DistanceBetweenCPsToCP": _point_distance, "C_OP_ChooseRandomChildrenInGroup": _choose,
    "C_OP_StopAfterCPDuration": _stop, "C_OP_InheritFromParentParticlesV2": _with_parent,
}


# ---------------------------------------------------------------------- an effect that runs

class Run:
    def __init__(self, file, seed, own=False, parent=None):
        self.file, self.seed, self.parent, self.own = file, seed & 0xffffff, parent, own if file.own is None else file.own
        self.r = random.Random(seed)
        self.grains, self.made, self.age, self.due, self.fresh = [], 0, 0.0, 0.0, True
        self.points, self.were = [ZERO.copy() for _ in range(POINTS)], [ZERO.copy() for _ in range(POINTS)]
        self.rotation = self.was_rotation = Quaternion()
        self.level = None               # turns the world's axes into these ones (a camera that looks up or down)
        on = [True] * len(file.children)
        for group, count in file.choices:
            some = [i for i, (c, _d) in enumerate(file.children) if c.group == group]
            for i in self.r.sample(some, max(0, len(some) - int(round(count.at(self))))):
                on[i] = False
        self.children = [(Run(c, seed * 31 + i + 1, self.own, self), delay) for i, (c, delay) in enumerate(file.children) if on[i]]

    def between(self, a, b):
        u = self.r.uniform
        return Vector((u(a[0], b[0]), u(a[1], b[1]), u(a[2], b[2])))

    def direction(self):
        while True:
            d = self.between(-ONE, ONE)
            if 1e-2 < d.length <= 1.0:
                return d.normalized()

    def turn(self, point):
        return self.rotation if point == 0 else Quaternion()

    def world(self, v):
        return self.level @ v if self.level is not None else v

    def add(self, n):
        f = self.file
        for _ in range(min(n, f.most - len(self.grains))):
            g = Grain()
            g.life, g.radius, g.color, g.alpha = f.life, f.radius, f.color.copy(), f.alpha
            g.id, g.at = self.made, self.points[0].copy()
            self.made += 1
            for start in f.start:
                start(self, g)
            first = g.first = Grain.__new__(Grain)
            for n_ in Grain.__slots__:
                if n_ != "first":
                    setattr(first, n_, getattr(g, n_))
            self.grains.append(g)

    def place(self, points, rotation, level=None):
        """Gives the effect and its children their points; before the first step also as where they were."""
        self.points = [p.copy() for p in points]
        self.rotation, self.level = rotation, level
        if self.fresh:
            self.were, self.was_rotation = [p.copy() for p in points], rotation
        for c, _d in self.children:
            c.place(points, rotation, level)

    def step(self, h):
        f = self.file
        self.age += h
        for b in f.before:
            b(self, h)
        if self.fresh and f.at_start:
            self.add(f.at_start)
        for g in self.grains:
            g.age += h
        for e in f.emit:
            e(self, h)
        for m in f.move:
            m(self, h)
        if any(g.life < 0.0 for g in self.grains):
            self.grains = [g for g in self.grains if g.life >= 0.0]
        for c, delay in self.children:
            if f.before:                    # what this effect gave its points holds for its children as well
                c.points[1:] = [p.copy() for p in self.points[1:]]
            if self.age >= delay:
                c.step(h)
        self.were, self.was_rotation, self.fresh = [p.copy() for p in self.points], self.rotation, False

    @property
    def over(self):
        """Nothing of it is left to see."""
        return (self.age > 0.5 and not self.grains and all(c.over and self.age > d for c, d in self.children) or self.age > 6.0
                or self.file.stop is not None and self.age > self.file.stop.at(self))

    def all(self):
        yield self
        for c, _d in self.children:
            yield from c.all()


# ---------------------------------------------------------------------- the cards

class Quad:
    """A card: its corners (left bottom, right bottom, right top, left top), where they lie in the pictures, its colours at
    the head and the tail."""
    __slots__ = ("co", "now", "next", "second", "third", "mix", "head", "tail", "draw", "look", "shown", "along")


def _uvs(place, tile, along=None):
    u, v, a, b = place
    l, t, r, d = tile
    out = []
    for x, y in ((0.0, 1.0), (1.0, 1.0), (1.0, 0.0), (0.0, 0.0)):
        if along is not None:
            y = along[1] if y else along[0]
        out.append((l + (r - l) * (x * u + a), 1.0 - (t + (d - t) * (y * v + b))))      # Blender counts from the bottom
    return out


def _layer_uvs(r, d, g, n, along=None):
    if n >= len(d.layers):
        return None
    l = d.layers[n]
    f = l.frames[g.seq2 % len(l.frames)]
    return _uvs(l.place(r, g), f[int(min(1.0, max(0.0, g.picture)) * (len(f) - 1))], along)


def cards(r, d, right, up, eye, bright):
    """The cards of one way of drawing of a running effect, as seen from eye. bright: what makes it shine more."""
    if not r.grains:
        return
    first = r.grains[0]
    factor = d.over.at(r, first) * (1.0 + d.self_.at(r, first))
    if d.smoke:
        factor *= d.lit.at(r, first)
    else:
        factor *= (d.own.at(r, first) + 0.8 * d.lit.at(r, first)) * bright
    look = (factor,) + tuple(min(1.0, max(0.0, l.blend.at(r, first))) for l in d.layers[1:3]) + (0.0,) * (3 - len(d.layers))
    if d.shape == "ropes":
        yield from _rope(r, d, eye, look)
        return
    forward = up.cross(right)
    base = d.layers[0]
    for g in r.grains:
        alpha, radius = g.alpha * g.alpha2 * d.alpha.at(r, g), g.radius * d.radius.at(r, g)
        if alpha <= 0.002 or radius <= 0.0:
            continue
        color = _times(g.color, d.color.at(r, g))
        # sizes on the screen: a part of its width, seen through the world's lens
        far = max(0.1, abs((g.at - eye).dot(forward))) * 2.0
        half = min(max(radius, d.min_size * far), max(d.min_size, d.max_size) * far)
        q = Quad()
        q.head = q.tail = (color[0], color[1], color[2], alpha)
        parts = 1
        if d.shape == "sprites":
            x, y = right, up
            if d.flat and g.normal.length > 1e-3:
                n = g.normal.normalized()
                x = (UP if abs(n.z) < 0.95 else Vector((0.0, 1.0, 0.0))).cross(n).normalized()
                y = n.cross(x)
            a = math.radians(g.roll)
            sin, cos = math.sin(a), math.cos(a)
            u, v = (x * cos + y * sin) * half, (y * cos - x * sin) * half
            q.co = (g.at - u - v, g.at + u - v, g.at + u + v, g.at - u + v)
        else:
            speed = g.speed.length
            if speed < 1e-3:
                continue
            length = d.length * g.trail * speed * (min(1.0, g.age / d.length_fade) if d.length_fade > 0.0 else 1.0)
            length = max(d.min_length, min(d.max_length, length))
            half = min(half, d.ratio * length)
            back = g.speed * (-1.0 / speed)
            side = back.cross(eye - g.at)
            if side.length < 1e-5:
                continue
            side.normalize()
            wide, thin, end = side * half * d.head_wide.at(r, g), side * half * d.tail_wide.at(r, g), g.at + back * length
            q.co = (end - thin, end + thin, g.at + wide, g.at - wide)
            # a strip that gets wider: in one piece its two triangles would pull the picture to one side
            if max(wide.length, thin.length) > 1.25 * min(wide.length, thin.length):
                parts = 5
            hc, tc = _times(color, d.head_color.at(r, g)), _times(color, d.tail_color.at(r, g))
            q.head = (hc[0], hc[1], hc[2], min(1.0, max(0.0, alpha * d.head_alpha.at(r, g))))
            q.tail = (tc[0], tc[1], tc[2], min(1.0, max(0.0, alpha * d.tail_alpha.at(r, g))))
        k = g.seq % len(base.frames)
        strip = base.frames[k]
        n = len(strip)
        t = 0.0 if n < 2 else g.part * d.rate * (n - 1) if d.timing == 1 else min(1.0, max(0.0, g.picture)) * (n - 1) if d.timing == 2 else g.age * d.rate * n
        i, j = int(t), int(t) + 1
        i, j = (i % n, j % n) if d.timing == 0 else (min(i, n - 1), min(j, n - 1))
        place = base.place(r, g)
        q.now, q.next, q.mix = _uvs(place, strip[i]), _uvs(place, strip[j]), t - math.floor(t)
        q.second, q.third = _layer_uvs(r, d, g, 1), _layer_uvs(r, d, g, 2)
        q.draw, q.look, q.shown, q.along = d, look, (k, i), False
        if parts == 1:
            yield q
        else:
            for m in range(parts):
                yield _slice(q, m / parts, (m + 1) / parts)


def _slice(q, a, b):
    """The piece of a card between two heights (0: its tail, 1: its head)."""
    def mix(x, y, t):
        return tuple(i + (j - i) * t for i, j in zip(x, y))

    def corners(c):
        return (mix(c[0], c[3], a), mix(c[1], c[2], a), mix(c[1], c[2], b), mix(c[0], c[3], b)) if c else c
    o = Quad()
    o.co = (q.co[0].lerp(q.co[3], a), q.co[1].lerp(q.co[2], a), q.co[1].lerp(q.co[2], b), q.co[0].lerp(q.co[3], b))
    o.now, o.next, o.second, o.third = (corners(c) for c in (q.now, q.next, q.second, q.third))
    o.tail, o.head = mix(q.tail, q.head, a), mix(q.tail, q.head, b)
    o.mix, o.draw, o.look, o.shown, o.along = q.mix, q.draw, q.look, q.shown, q.along
    return o


def _rope(r, d, eye, look):
    """One band through all particles. Along the line of sight it goes away, as the game has it."""
    gs = r.grains
    world, v = max(0.1, d.world_size.at(r, gs[0])), d.offset.at(r, gs[0]) + d.scroll.at(r, gs[0]) * r.age

    def end(g, way):
        see = g.at - eye
        far = max(0.1, see.length)
        shown = 1.0 - min(1.0, max(0.0, (abs(see.dot(way)) / far - d.fade0) / max(1e-5, d.fade1 - d.fade0))) if d.fade0 < 1.0 else 1.0
        half = min(max(g.radius * d.radius.at(r, g), d.min_size * far * 2.0), max(d.min_size, d.max_size) * far * 2.0)
        side = way.cross(see)
        c = _times(g.color, d.color.at(r, g))
        return side.normalized() * half if side.length > 1e-5 else ZERO, (c[0], c[1], c[2], min(1.0, max(0.0, g.alpha * g.alpha2 * d.alpha.at(r, g) * shown)))
    for g, h in zip(gs, gs[1:]):
        way = h.at - g.at
        l = way.length
        if l < 1e-4:
            continue
        way /= l
        nxt = v + l / world
        (sg, cg), (sh, ch) = end(g, way), end(h, way)
        if cg[3] > 0.002 or ch[3] > 0.002:
            q = Quad()
            q.co = (h.at - sh, h.at + sh, g.at + sg, g.at - sg)
            q.head, q.tail = cg, ch
            q.now = q.next = _uvs(d.layers[0].place(r, g), d.layers[0].frames[0][0], (v, nxt))
            q.second, q.third = _layer_uvs(r, d, g, 1, (v, nxt)), _layer_uvs(r, d, g, 2, (v, nxt))
            q.mix, q.draw, q.look, q.shown, q.along = 0.0, d, look, (0, 0), True
            yield q
        v = nxt
