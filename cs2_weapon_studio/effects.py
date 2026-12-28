"""Firing in first person: the flash at the muzzle, its smoke and sparks, the casing that flies out and the tracer, from the
game's own effect files (particles.py runs them).

One mesh per viewmodel holds all cards of the current frame; a frame handler writes it. Where the muzzle is at any frame is
read from the clip's keys, so a frame looks the same whether the timeline played up to it, jumped there or renders it alone.
What the game draws as a part of the world (casings, tracers) isn't enlarged by viewmodel_fov as the hands are. What it draws
only for its bloom is worked out as a soft layer of light, as for the molotov's fire. Everything needed is kept in the
project: it works without the game and the add-on's cache."""

import base64
import json
import math
import zlib

import bpy
import numpy as np
from bpy.app.handlers import persistent
from mathutils import Matrix, Quaternion, Vector

from . import particles as pt

QUADS = 320                 # cards at once
CASINGS = 6                 # in the air at once, of one kind
LONG = 2.5                  # seconds an effect is followed
WATTS = 0.35                # the light beside a flash
SEEN = 0.8                  # the part of a flash the weapon doesn't cover: only that glows in the game
LEVELS = ((5.56, 0.30217), (13.02, 0.151085), (26.85, 0.151085), (54.88, 0.395662))     # the game's bloom, see molotov.py
_STAGES = {}


# ---------------------------------------------------------------------- reading the game's files

def _read(game, path):
    """An effect file. The 16 bytes after its first 4 only name the version of the format, a new one every few updates of the
    game: the reader gets one it knows."""
    from . import cs2data as cd, meshdata as md
    from .sourceio.keyvalues3.enums import KV3Format
    raw = game.read(path + "_c")
    if raw is None:
        return None
    block = next(b for b in cd.resource_block_list(raw) if b[0] == "DATA")
    at = block[1] + 4
    return md._kv(raw[:at] + bytes(KV3Format.TestFormatA) + raw[at + 16:], block)


def _read_files(game, names):
    out, todo = {}, list(names)
    while todo:
        p = pt.path(todo.pop())
        if p in out or not p:
            continue
        kv = _read(game, p)
        if kv is None:
            continue
        out[p] = kv
        todo += [o.get("m_ChildRef") for o in kv.get("m_Children") or []]
    return out


def _slim(v):
    """Without what nothing here reads, so it stays small in the project."""
    if isinstance(v, dict):
        return {k: _slim(x) for k, x in v.items() if not (k.startswith(("m_flLOD", "m_nLOD", "m_nNoise", "m_flNoiseO", "m_flNoiseT", "m_bNoise", "m_flNotched", "m_tangents", "m_vDomain", "m_NamedValue", "m_previewState", "m_Notes"))
                                                          or k in ("m_nInputMode", "m_flSlopeIncoming", "m_bUseBoundsCenter", "m_nRandomMode", "m_nRandomSeed"))}
    if isinstance(v, (list, tuple)):
        return [_slim(x) for x in v]
    return round(v, 5) if isinstance(v, float) else v


def _attachments(model, wnames, used):
    """{name: (bone of the rig, its place on that bone)}: where flashes and casings come out, and the others the clips name."""
    from . import meshdata as md
    binds = model.bone_matrices()
    home = "weapon_offset" if "weapon_offset" in wnames else next(iter(wnames), "")
    out = {}
    for e in model._meshes.values():
        for a in model._mesh_parts(e)[0].get("m_attachments") or []:
            v = a.get("value") or {}
            name = v.get("m_name") or a.get("key")
            if not name or name in out or not ("muzzle" in name or "shell" in name or name in used):
                continue
            bone = (v.get("m_influenceNames") or [""])[0]
            local = md._matrix(v["m_vInfluenceOffsets"][0], v["m_vInfluenceRotations"][0])
            if bone not in wnames:
                local = np.linalg.inv(binds.get(home, np.eye(4))) @ binds.get(bone, np.eye(4)) @ local
                bone = home
            out[name] = (wnames[bone], [round(float(x), 6) for x in local.ravel()])
    return out


def add(context, game, rig, weapon, wnames, actions):
    """Everything the weapon's clips set off, hanging on the viewmodel's rig."""
    from . import cs2data as cd, firing, importer, materials as mats, molotov, textures as tx, viewmodel as vm
    key = weapon.get("cs2_weapon")
    names, points, shoots = set(), set(), False
    for act in actions:
        m = firing.moments_of(act)
        names |= {e[1] for e in m.get("effect") or []}
        points |= {e[3] for e in m.get("effect") or []}
        shoots |= m.get("shot") is not None
    data = firing.weapon_data(game, key) if shoots else {}

    def first(name, d):
        v = data.get(name, d)
        v = next(iter(v.values()), d) if isinstance(v, dict) else v[0] if isinstance(v, (list, tuple)) and v else v
        return pt._num(v, d)
    tracer = pt.path(data.get("m_szTracerParticle"))
    files = _read_files(game, sorted(names | {tracer}))
    # (the bomb's one is only a small lamp: nothing to draw)
    if fx_of(rig) is not None or not any(str(o.get("_class")) in ("C_OP_RenderSprites", "C_OP_RenderTrails", "C_OP_RenderRopes", "C_OP_RenderModels")
                                         for kv in files.values() for o in kv.get("m_Renderers") or []):
        return
    textures = set()
    for kv in files.values():
        for o in kv.get("m_Renderers") or []:
            textures |= {pt.path(t.get("m_hTexture")) for t in o.get("m_vecTexturesInput") or [] if pt._on(t, "m_bEnabled", True)}
    strips = {}
    for t in sorted(textures - {""}):
        try:
            strips[t] = [[tuple(round(float(x), 6) for x in f) for f in s] for s in molotov.read_strips(game, t)]
        except (TypeError, KeyError, ValueError, IndexError):
            strips[t] = []
    model = importer.load_model(game, key)
    info = {"attach": _attachments(model, wnames, points), "tracer": tracer if tracer in files else "", "every": max(1, int(first("m_nTracerFrequency", 1))),
            "bullets": min(12, max(1, int(first("m_nNumBullets", 1)))), "wide": first("m_flSpread", 0.0) / 1000.0, "silenced": key in ("usp_silencer", "m4a1_silencer"),
            "strips": strips, "files": {p: _slim(kv) for p, kv in files.items()}}

    title = "%s Firing Effects" % rig.name.replace(" Viewmodel Rig", "")
    coll = weapon.users_collection[0] if weapon.users_collection else context.scene.collection
    n = molotov.CELLS + 1
    me = bpy.data.meshes.new(title)
    faces = [(i * 4, i * 4 + 1, i * 4 + 2, i * 4 + 3) for i in range(QUADS)]
    for layer in range(2):
        z = QUADS * 4 + layer * n * n
        faces += [(z + y * n + x, z + y * n + x + 1, z + (y + 1) * n + x + 1, z + (y + 1) * n + x) for y in range(n - 1) for x in range(n - 1)]
    me.from_pydata([(0.0, 0.0, 0.0)] * (QUADS * 4 + 2 * n * n), [], faces)
    for uv in ("Now", "Next", "Second", "Third"):
        me.uv_layers.new(name=uv, do_init=False)
    me.attributes.new("Mix", 'FLOAT', 'POINT')
    me.attributes.new("Look", 'FLOAT_VECTOR', 'POINT')
    me.attributes.new("Flame", 'FLOAT_COLOR', 'POINT')
    me.materials.append(molotov._glow_material("Firing Glow"))
    looks, glows, dots = {}, set(), {}
    known = {}
    for p in files:
        for d in (known.get(p) or pt.File(p, info["files"], strips, known)).draws:
            if d.glow:
                glows.add(d.layers[0].texture)
            elif d.look() not in looks:
                looks[d.look()] = len(me.materials)
                me.materials.append(_material(game, d))
    for t in sorted(glows):
        a = molotov._dots(game, t, strips[t] or [[(0.0, 0.0, 1.0, 1.0)]], 2)
        dots[t] = [list(a.shape), base64.b64encode(zlib.compress(a.astype(np.float16).tobytes())).decode()]
    info["dots"] = dots
    me["cs2_effects"] = json.dumps(info, default=str, separators=(",", ":"))
    me.polygons.foreach_set("material_index", [0] * len(me.polygons))
    o = bpy.data.objects.new(title, me)
    lamp = bpy.data.lights.new(title + " Light", 'POINT')
    lamp.color, lamp.energy, lamp.shadow_soft_size = (1.0, 0.55, 0.2), 0.0, 0.03
    light = bpy.data.objects.new(title + " Light", lamp)
    parts = [o, light]
    for m in sorted({m for p in files for f in [known[p]] for m, _s in f.models}):
        raw = game.read(m + "_c")
        if raw is None:
            continue
        from . import meshdata as md
        mm = md.Model(raw)
        mesh = importer._build_mesh("Casing " + m.rsplit("/", 1)[-1].split(".")[0].replace("_casing", ""), mm.mesh(mm.mesh_names[0]))
        for p in mm.mesh(mm.mesh_names[0])["materials"]:
            mesh.materials.append(mats.build(game, p))
        for i in range(CASINGS):
            c = bpy.data.objects.new(mesh.name, mesh)
            c["cs2_casing"] = m
            c.scale = (0.0, 0.0, 0.0)
            parts.append(c)
    for q in parts:
        coll.objects.link(q)
        q.parent = rig
        q.matrix_parent_inverse = Matrix.Identity(4)
        q["cs2_viewmodel_rig"] = rig
        q.hide_select = True
    # the lamp lights the hands; the cards would do it a second time, and their squares would throw shadows
    o.visible_shadow = o.visible_diffuse = False
    rig["cs2_fx"], rig["cs2_fx_light"] = o, light
    cy = getattr(context.scene, "cycles", None)
    if cy is not None and cy.transparent_max_bounces < 80:
        cy.transparent_max_bounces = 80


def _material(game, d):
    """The nodes for one way of drawing: up to three pictures laid over each other, coloured, shining or lit."""
    from . import materials as mats, textures as tx, cs2data as cd
    look = d.look()
    key = "%08x" % (zlib.crc32(repr(look).encode()) & 0xffffffff)
    old = next((m for m in bpy.data.materials if m.get("cs2_effect") == key and m.library is None), None)
    if old is not None:
        return old
    mat, nt, bsdf = mats._new_material("Firing " + d.layers[0].texture.rsplit("/", 1)[-1].split(".")[0].replace("_", " ").title())
    mat["cs2_effect"] = key
    out = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial")
    nt.nodes.remove(bsdf)
    link = nt.links.new
    at = [-1900.0]

    def node(kind, y=0.0, **props):
        n = nt.nodes.new(kind)
        n.location = (at[0], y)
        at[0] += 60.0
        for k, v in props.items():
            setattr(n, k, v)
        return n

    def put(v, sock):
        if hasattr(v, "node"):
            link(v, sock)
        elif isinstance(v, tuple) and len(v) == 3 and sock.type == 'RGBA':
            sock.default_value = v + (1.0,)
        else:
            sock.default_value = v

    def num(op, a, b=None):
        n = node("ShaderNodeMath", -350.0, operation=op)
        put(a, n.inputs[0])
        if b is not None:
            put(b, n.inputs[1])
        return n.outputs[0]

    def vec(op, a, b=None, scale=None):
        n = node("ShaderNodeVectorMath", 250.0, operation=op)
        put(a, n.inputs[0])
        if b is not None:
            put(b, n.inputs[1])
        if scale is not None:
            put(scale, n.inputs["Scale"])
        return n.outputs["Value"] if op == 'DOT_PRODUCT' else n.outputs[0]

    def mixed(f, a, b, color):
        n = node("ShaderNodeMix", 250.0 if color else -350.0, data_type='RGBA' if color else 'FLOAT')
        put(f, n.inputs[0])
        put(a, n.inputs[6 if color else 2])
        put(b, n.inputs[7 if color else 3])
        return n.outputs[2 if color else 0]
    luma = (0.299, 0.587, 0.114)
    flame, look_ = node("ShaderNodeAttribute", 700.0, attribute_name="Flame"), node("ShaderNodeAttribute", 900.0, attribute_name="Look")
    part = node("ShaderNodeSeparateXYZ", 900.0)
    link(look_.outputs["Vector"], part.inputs[0])
    blend = node("ShaderNodeAttribute", 550.0, attribute_name="Mix")

    def picture(i, uv):
        l = d.layers[i]
        raw = game.read(l.texture + "_c")
        size = cd.texture_info(raw) if raw is not None else {"width": 1, "height": 1}
        img = tx.load_image(game, l.texture, "rgba", 1 if max(size["width"], size["height"]) > 2048 else 0)
        m = node("ShaderNodeUVMap", 100.0, uv_map=uv)
        n = mats._image_node(nt, img, (at[0], 0.0), m.outputs["UV"], uv, 'EXTEND' if l.clamp or l.sheet else 'REPEAT')
        at[0] += 260.0
        return n.outputs["Color"], n.outputs["Alpha"]

    def channels(c, a, t, ta, k):
        # which of its channels a picture gives; the others stay as they were
        if k == 1:
            return t, a
        if k == 2:
            return c, ta
        if k == 3:
            return t, num('MULTIPLY', a, ta)
        if k in (4, 5):
            return (t if k == 4 else c), vec('DOT_PRODUCT', t, luma)
        return t, ta
    c0, a0 = picture(0, "Now")
    if len(d.layers[0].frames[0]) > 1:
        c1, a1 = picture(0, "Next")
        c0, a0 = mixed(blend.outputs["Fac"], c0, c1, True), mixed(blend.outputs["Fac"], a0, a1, False)
    c, a = channels((1.0, 1.0, 1.0), 1.0, c0, a0, d.layers[0].mix)
    for i in range(1, len(d.layers)):
        t, ta = channels(c, a, *picture(i, "Second" if i == 1 else "Third"), d.layers[i].mix)
        how = d.layers[i].mode
        if how in (0, 1):
            rc, ra = vec('MULTIPLY', c, t), num('MULTIPLY', a, ta)
            if how == 1:
                rc, ra = vec('SCALE', rc, scale=2.0), num('MULTIPLY', ra, 2.0)
        elif how == 2:
            rc, ra = t, ta
        elif how == 5:
            rc, ra = vec('SCALE', vec('ADD', c, t), scale=0.5), num('MULTIPLY', num('ADD', a, ta), 0.5)
        else:
            op = 'ADD' if how == 3 else 'SUBTRACT'
            rc, ra = vec('MAXIMUM', vec(op, c, t), (0.0, 0.0, 0.0)), num('MAXIMUM', num(op, a, ta), 0.0)
        k = part.outputs[i]
        c, a = mixed(k, c, rc, True), num('MINIMUM', mixed(k, a, ra, False), 1.0)
    if d.ramp:
        # its own brightness picks the colour
        g = node("ShaderNodeGamma", 450.0)
        link(vec('SCALE', c, scale=a), g.inputs[0])
        g.inputs[1].default_value = 1.0 / 2.2
        r = node("ShaderNodeValToRGB", 450.0)
        el = r.color_ramp.elements
        while len(el) > 1:
            el.remove(el[-1])
        for i, (pos, col) in enumerate(d.ramp):
            e = el[0] if i == 0 else el.new(min(1.0, max(0.0, pos)))
            e.position, e.color = min(1.0, max(0.0, pos)), col + (1.0,)
        link(vec('DOT_PRODUCT', g.outputs[0], luma), r.inputs[0])
        c = vec('MULTIPLY', c, r.outputs[0])
    c = vec('SCALE', vec('MULTIPLY', c, flame.outputs["Color"]), scale=part.outputs[0])
    a = num('MULTIPLY', a, flame.outputs["Alpha"])
    if d.smoke:
        # smoke takes the light of the scene from both sides
        front, back = node("ShaderNodeBsdfDiffuse", 300.0), node("ShaderNodeBsdfTranslucent", 150.0)
        both, clear = node("ShaderNodeMixShader", 250.0), node("ShaderNodeBsdfTransparent", 0.0)
        for s in (front, back):
            put(c, s.inputs["Color"])
        link(front.outputs[0], both.inputs[1])
        link(back.outputs[0], both.inputs[2])
        last = node("ShaderNodeMixShader", 200.0)
        put(a, last.inputs[0])
        link(clear.outputs[0], last.inputs[1])
        link(both.outputs[0], last.inputs[2])
    else:
        shine, clear = node("ShaderNodeEmission", 300.0), node("ShaderNodeBsdfTransparent", 0.0)
        put(c, shine.inputs["Color"])
        if d.blend != "BLEND_ADD":
            put(a, shine.inputs["Strength"])
        hides = {"ADD": 0.0, "HALF_BLEND_ADD": 0.5}.get(d.blend, 1.0)
        if hides:
            put(num('SUBTRACT', 1.0, num('MULTIPLY', a, hides)), clear.inputs["Color"])
        last = node("ShaderNodeAddShader", 200.0)
        link(shine.outputs[0], last.inputs[0])
        link(clear.outputs[0], last.inputs[1])
    out.location = (at[0] + 200.0, 200.0)
    link(last.outputs[0], out.inputs["Surface"])
    mats._set_blend(mat, 'BLEND')
    return mat


def renew(context, game, rig, weapon, wnames, actions):
    """After another clip came: its effects may be in files that weren't read yet."""
    o = fx_of(rig)
    if o is not None:
        from . import firing
        have = json.loads(o.data["cs2_effects"])["files"]
        if all(e[1] in have for a in actions for e in firing.moments_of(a).get("effect") or []):
            changed(rig, context.scene)
            return
        light = rig.get("cs2_fx_light")
        for old in [c for c in rig.children if c.get("cs2_casing")] + [light if isinstance(light, bpy.types.Object) else None, o]:
            if old is None:
                continue
            data = old.data
            bpy.data.objects.remove(old)
            if data is not None and data.users == 0:
                (bpy.data.meshes if isinstance(data, bpy.types.Mesh) else bpy.data.lights).remove(data)
        for k in ("cs2_fx", "cs2_fx_light"):
            if k in rig:
                del rig[k]
        _STAGES.pop(rig.name, None)
    add(context, game, rig, weapon, wnames, actions)
    if fx_of(rig) is not None:
        changed(rig, context.scene)


def fx_of(rig):
    o = rig.get("cs2_fx") if rig is not None else None
    return o if isinstance(o, bpy.types.Object) and o.name in bpy.data.objects and o.data is not None and o.data.get("cs2_effects") else None


# ---------------------------------------------------------------------- where the weapon is at any frame

class _Hand:
    """Bones of the rig at any frame, from the keys of the clip or the sequence it plays (without the tweak layer)."""

    def __init__(self, rig, bones):
        from . import sequence, viewmodel as vm
        ad = rig.animation_data
        act = None
        if ad is not None:
            act = sequence._sequence_action(rig)[1] if rig.cs2studio_seq_on else ad.action
        self.keys = {}
        need = set()
        self.chain = {}
        for b in bones:
            bone, line = rig.data.bones.get(b), []
            while bone is not None:
                line.append((bone.name, (bone.parent.matrix_local.inverted() @ bone.matrix_local) if bone.parent else bone.matrix_local.copy()))
                bone = bone.parent
            self.chain[b] = line[::-1]
            need |= {n for n, _m in line}
        for (path, i), kv in (sequence._channels(act) if act is not None else {}).items():
            if path.startswith('pose.bones["'):
                name, prop = path[12:].rsplit('"].', 1)
                if name in need:
                    self.keys.setdefault((name, prop), {})[i] = kv
        self.done = {}

    def _value(self, name, prop, default, frame):
        k = self.keys.get((name, prop))
        return default if k is None else tuple(float(np.interp(frame, *k[i])) if i in k else default[i] for i in range(len(default)))

    def at(self, bone, frame):
        """The bone in the rig's space (Blender's axes, metres)."""
        k = (bone, round(frame, 3))
        m = self.done.get(k)
        if m is None:
            m = Matrix.Identity(4)
            for name, rest in self.chain[bone]:
                q = Quaternion(self._value(name, "rotation_quaternion", (1.0, 0.0, 0.0, 0.0), frame))
                s = [x if abs(x) > 1e-4 else 1.0 for x in self._value(name, "scale", (1.0, 1.0, 1.0), frame)]
                m = m @ rest @ Matrix.LocRotScale(self._value(name, "location", (0.0, 0.0, 0.0), frame), q.normalized(), s)
            if len(self.done) > 4000:
                self.done.clear()
            self.done[k] = m
        return m


class _Stage:
    def __init__(self, rig, o):
        self.ptr, self.mesh = rig.as_pointer(), o.data.name
        self.info = json.loads(o.data["cs2_effects"])
        known = {}
        pt.Amount.made = 0              # the numbers left to chance go by the order in the files: the same after every start
        self.files = {p: known.get(p) or pt.File(p, self.info["files"], self.info["strips"], known) for p in self.info["files"]}
        self.slots = {}
        for i, m in enumerate(o.data.materials):
            if m is not None and m.get("cs2_effect"):
                self.slots[m["cs2_effect"]] = i
        self.dots = {t: np.frombuffer(zlib.decompress(base64.b64decode(b)), np.float16).reshape(shape).astype(np.float32) for t, (shape, b) in self.info["dots"].items()}
        self.starts = {t: np.cumsum([0] + [len(s) for s in self.info["strips"].get(t) or [[0]]]) for t in self.dots}
        self.plan(rig, bpy.context.scene)

    @staticmethod
    def seed(rig, frame, what):
        # the same shot looks the same every time; another variation is another draw of everything the game leaves to chance
        return zlib.crc32(("%.1f %s %d" % (frame, what, rig.cs2studio_fx_seed)).encode()) & 0xffffff

    def plan(self, rig, scene):
        """The effects on the timeline: (frame, file, its points, seed, speed)."""
        from . import firing
        info = self.info
        self.fps = scene.render.fps / scene.render.fps_base
        self.hand = _Hand(rig, {b for b, _m in info["attach"].values()})
        self.runs, self.cues, self.drawn = {}, [], None
        for frame, (t, name, setup, point, tags), speed in firing.happens(rig, self.fps, "effect"):
            f = self.files.get(pt.path(name))
            if f is None or (info["silenced"] if "unsilenced" in tags else "silenced" in tags and not info["silenced"]):
                continue
            points = f.setups.get(setup)
            if not points or not any(p == 0 and at for p, at, _o in points):
                points = [(0, point or "muzzle_flash", pt.ZERO)]
            self.cues.append((frame, f, points, self.seed(rig, frame, name), speed))
        tracer = self.files.get(info["tracer"])
        shots = firing.happens(rig, self.fps, "shot") if tracer is not None else []
        muzzle = "muzzle_flash2" if info["silenced"] and "muzzle_flash2" in info["attach"] else "muzzle_flash"
        for i, (frame, _t, speed) in enumerate(shots):
            for b in range(info["bullets"] if i % info["every"] == 0 else 0):
                seed = self.seed(rig, frame, b)
                a = pt.chance(seed, 3) * math.tau
                wide = pt.chance(seed, 5) * info["wide"] if info["bullets"] > 1 else 0.0
                far = 180.0 if "taser" in info["tracer"] else 3000.0
                self.cues.append((frame, tracer, [(0, muzzle, pt.ZERO), (1, None, Vector((1.0, math.cos(a) * wide, math.sin(a) * wide)) * far)], seed, speed))
        self.cues.sort(key=lambda c: c[0])

    def points(self, rig, run, setup, frame, view):
        out, turn = [pt.ZERO.copy() for _ in range(pt.POINTS)], Quaternion()
        for p, at, offset in setup:
            if not 0 <= p < pt.POINTS:
                continue
            if at is None:                                      # from the eye to where the crosshair points
                out[p] = view.eye(run.own) + offset
                continue
            a = self.info["attach"].get(at) or self.info["attach"].get("muzzle_flash") if at else None
            if a is None:
                out[p] = offset.copy()
                continue
            m = view.source(self.hand.at(a[0], frame)) @ Matrix(np.array(a[1]).reshape(4, 4).tolist())
            place, rot = m.translation, m.to_quaternion()
            if not run.own:
                place = view.seen(place)
            out[p] = place + rot @ offset
            if p == 0:
                turn = rot
        return out, turn

    def at(self, rig, frame, view):
        """What is in the air at a frame."""
        alive = []
        for i, (since, f, setup, seed, speed) in enumerate(self.cues):
            if since > frame + 1e-3:
                break
            if frame - since > LONG * self.fps / max(speed, 0.05):
                self.runs.pop(i, None)
                continue
            have = self.runs.get(i)
            if have is None or have[1] > frame + 1e-3:
                run = pt.Run(f, seed)
                run.place(*self.points(rig, run, setup, since, view), view.level)
                run.step(1.0 / 480.0)
                have = self.runs[i] = [run, since]
            run, now = have
            while now < frame - 1e-3 and not run.over:
                nxt = min(frame, math.floor(now + 1e-3) + 1.0)
                left = (nxt - now) / self.fps * speed
                run.place(*self.points(rig, run, setup, nxt, view), view.level)
                while left > 1e-5:
                    run.step(min(left, 1.0 / 60.0))
                    left -= 1.0 / 60.0
                now = nxt
            have[1] = frame
            if not run.over:
                alive.append(run)
        return alive


class _View:
    """The ways between the game's axes in inches and the rig's own space. The rig is stretched for viewmodel_fov; what
    belongs to the world isn't."""

    def __init__(self, rig, cam, depsgraph):
        from . import importer
        world = lambda o: (o.evaluated_get(depsgraph) if depsgraph is not None else o).matrix_world
        r = world(rig).copy()
        plain = r.to_3x3()
        for i in range(3):
            plain.col[i].normalize()
        plain = Matrix.Translation(r.translation) @ plain.to_4x4()
        a = importer._AXES
        self.inch = importer.INCH
        self.axes = Matrix((a * importer.INCH).tolist()).to_4x4()               # the game's inches -> metres on Blender's axes
        self.back = self.axes.inverted()
        self.free = r.inverted() @ plain                                       # the world's own space -> the rig's
        self.bound = self.free.inverted()
        c = world(cam).copy() if cam is not None else r @ Matrix.Rotation(math.pi, 4, 'Z') @ Matrix.Rotation(math.pi / 2.0, 4, 'X')
        turn = Matrix(a.tolist()).inverted() @ plain.to_3x3().inverted()
        self.right, self.up = (turn @ c.col[0].to_3d()).normalized(), (turn @ c.col[1].to_3d()).normalized()
        self.eyes = [self.back @ (m @ c.translation) for m in (plain.inverted(), r.inverted())]
        down = (turn @ Vector((0.0, 0.0, 1.0))).normalized()
        self.level = pt.UP.rotation_difference(down) if (down - pt.UP).length > 1e-4 else None
        data = cam.data if cam is not None and cam.type == 'CAMERA' else None
        self.pixel = 2.0 * math.tan(data.angle_y / 2.0) / 1080.0 if data is not None and data.type != 'ORTHO' else 0.0014

    def eye(self, own):
        return self.eyes[1 if own else 0].copy()

    def source(self, m):
        """A bone of the rig on the game's axes (its X is Blender's Y of the bone)."""
        x, z = self.back.to_3x3() @ m.col[1].to_3d(), self.back.to_3x3() @ m.col[2].to_3d()
        x.normalize()
        z.normalize()
        y = z.cross(x)
        out = Matrix((x, y, z)).transposed().to_4x4()
        out.translation = self.back @ m.translation
        return out

    def seen(self, p):
        """Where a point of the stretched hands is seen, in the world's own space."""
        return self.back @ (self.bound @ (self.axes @ p))


# ---------------------------------------------------------------------- into the scene

def _stage_of(rig, o):
    st = _STAGES.get(rig.name)
    if st is None or st.ptr != rig.as_pointer() or st.mesh != o.data.name:
        st = _STAGES[rig.name] = _Stage(rig, o)
    return st


def show(rig, scene, depsgraph=None):
    """The current frame's flashes, smoke, casings and tracers."""
    from . import molotov, viewmodel as vm
    o = fx_of(rig)
    if o is None:
        return
    st = _stage_of(rig, o)
    if abs(scene.render.fps / scene.render.fps_base - st.fps) > 1e-3:
        st.plan(rig, scene)
    frame = float(scene.frame_current)
    on = rig.cs2studio_fx_on
    busy = on and any(c[0] <= frame + 1e-3 and frame - c[0] <= LONG * st.fps / max(c[4], 0.05) for c in st.cues)
    if not busy and st.drawn == 0:
        return
    cam = vm.camera_of(rig) or scene.camera
    view = _View(rig, cam, depsgraph)
    alive = st.at(rig, frame, view) if busy else []
    quads, glows, casings, lit = [], [], [], 0.0
    lamp_at = None
    for root in alive:
        for r in root.all():
            f = r.file
            eye = view.eye(r.own)
            for d in f.draws:
                (glows if d.glow else quads).extend((r.own, q) for q in pt.cards(r, d, view.right, view.up, eye, rig.cs2studio_fx_strength))
            for m, size in f.models:
                casings += [(m, r, g, g.radius * size.at(r, g)) for g in r.grains if g.alpha > 0.01]
            if f.light and r.grains:
                lit += f.light * max(g.alpha for g in r.grains)
                lamp_at = r.points[0] + r.rotation @ Vector((3.0, 0.0, 1.0)), r.own
    _write(o.data, st, view, quads[:QUADS], glows, molotov)
    st.drawn = len(quads) + len(glows) + len(casings)
    # casings
    pool = {}
    for c in rig.children:
        if c.get("cs2_casing"):
            pool.setdefault(c["cs2_casing"], []).append(c)
    for m, r, g, size in casings[-CASINGS * 2:]:
        free = pool.get(m)
        if not free:
            continue
        x = g.normal.normalized() if g.normal.length > 1e-4 else pt.AHEAD
        y = (pt.UP if abs(x.z) < 0.9 else Vector((0.0, 1.0, 0.0))).cross(x).normalized()
        rot = Matrix((x, y, x.cross(y))).transposed().to_4x4() @ pt.turned(g.pitch, g.yaw, g.roll).to_matrix().to_4x4()
        mat = Matrix.Translation(g.at) @ rot @ Matrix.Scale(size, 4)
        mat = view.axes @ mat @ view.back
        free.pop().matrix_basis = mat if r.own else view.free @ mat
    for left in pool.values():
        for c in left:
            if c.scale.x != 0.0:
                c.scale = (0.0, 0.0, 0.0)
    light = rig.get("cs2_fx_light")
    if isinstance(light, bpy.types.Object) and light.type == 'LIGHT':
        power = WATTS * lit * 5.0 * rig.cs2studio_fx_strength
        if abs(light.data.energy - power) > 1e-6:
            light.data.energy = power
        if lamp_at is not None:
            p = view.axes @ lamp_at[0]
            light.location = p if lamp_at[1] else view.free @ p


def _write(me, st, view, quads, glows, molotov):
    n = molotov.CELLS + 1
    count = QUADS * 4 + 2 * n * n
    if len(me.vertices) != count:
        return
    spaces = {True: np.array(view.axes), False: np.array(view.free @ view.axes)}
    rest = np.array(view.axes @ (view.eye(True) + Vector((40.0, 0.0, 0.0))))
    co = np.empty((count, 3), np.float32)
    co[:] = rest                                        # the unused ones: no size
    color, mix, look = np.zeros((count, 4), np.float32), np.zeros(count, np.float32), np.zeros((count, 3), np.float32)
    uv = {k: np.zeros((len(me.loops), 2), np.float32) for k in ("Now", "Next", "Second", "Third")}
    slot = np.zeros(len(me.polygons), np.int32)
    for i, (own, q) in enumerate(quads):
        z, m = i * 4, spaces[own]
        co[z:z + 4] = np.array(q.co) @ m[:3, :3].T + m[:3, 3]
        color[z:z + 2], color[z + 2:z + 4], mix[z:z + 4], look[z:z + 4] = q.tail, q.head, q.mix, q.look
        for k, v in (("Now", q.now), ("Next", q.next), ("Second", q.second), ("Third", q.third)):
            if v is not None:
                uv[k][z:z + 4] = v
        slot[i] = st.slots.get("%08x" % (zlib.crc32(repr(q.draw.look()).encode()) & 0xffffffff), 0)
    if glows:
        # the light around the flash, worked out where nothing is stretched
        own = np.array(view.back @ view.bound @ view.axes)
        places, light = [], []
        for mine, q in glows:
            p = np.array(q.co)
            places.append(p @ own[:3, :3].T + own[:3, 3] if mine else p)
            t = q.draw.layers[0].texture
            a = st.dots[t][min(st.starts[t][min(q.shown[0], len(st.starts[t]) - 2)] + q.shown[1], len(st.dots[t]) - 1)]
            c = (np.array(q.head) + np.array(q.tail)) / 2.0
            v = a * c[3]
            v[..., :3] *= c[:3] * q.look[0]
            if q.draw.blend == "ADD":
                v[..., 3] = 0.0
            else:
                v[..., :3] *= 1.35          # the game shows the brightest of them, this is their mean
            light.append(v)
        places = np.array(places)
        eye, right, up = np.array(view.eye(False)), np.array(view.right), np.array(view.up)
        ahead = np.cross(up, right)
        mid = places.reshape(-1, 3).mean(0)
        far = float((mid - eye) @ ahead)
        g = molotov.spread(places, np.array(light), right, up, view.pixel * abs(far), SEEN, LEVELS) if far > 1e-3 else None
        if g is not None:
            gx, gy, b = g
            p = (gx[..., None] * right + gy[..., None] * up + ahead * float(mid @ ahead)).reshape(-1, 3)
            m = spaces[False]
            for layer, (share, part) in enumerate(((molotov.BEHIND, 1.0 - molotov.VEIL), (molotov.BEFORE, molotov.VEIL))):
                z = QUADS * 4 + layer * n * n
                co[z:z + n * n] = (eye + (p - eye) * share) @ m[:3, :3].T + m[:3, 3]
                color[z:z + n * n, :3], color[z:z + n * n, 3] = b.reshape(-1, 3) * part, 1.0
    me.vertices.foreach_set("co", co.ravel())
    for k, v in uv.items():
        me.attributes[k].data.foreach_set("vector", v.ravel())
    me.attributes["Mix"].data.foreach_set("value", mix)
    me.attributes["Look"].data.foreach_set("vector", look.ravel())
    me.attributes["Flame"].data.foreach_set("color", color.ravel())
    me.polygons.foreach_set("material_index", slot)
    me.update()


@persistent
def _on_frame(scene, depsgraph=None):
    if scene.frame_subframe > 1e-4:
        return
    for o in scene.objects:
        if o.type == 'ARMATURE' and o.get("cs2_fx") and o.library is None:
            try:
                show(o, scene, depsgraph)
            except Exception as e:          # never break playback
                print("CS2 effects:", e)


_TURNING = False


@persistent
def _on_change(scene, depsgraph=None):
    """The scene's camera was moved by hand: what a whole agent sets off turns to it. (A viewmodel hangs on its camera.)"""
    global _TURNING
    cam = scene.camera
    if _TURNING or cam is None or depsgraph is None:
        return
    if not any(u.is_updated_transform and getattr(u.id, "original", None) == cam for u in depsgraph.updates):
        return
    if getattr(getattr(bpy.context, "screen", None), "is_animation_playing", False):
        return                              # each new frame does it
    rigs = [o for o in scene.objects if o.type == 'ARMATURE' and o.get("cs2_whole") and (o.get("cs2_fx") or o.get("cs2_fire")) and o.library is None]
    if not rigs:
        return
    _TURNING = True
    try:
        from . import utility
        for o in rigs:
            if o.get("cs2_fx"):
                show(o, scene, depsgraph)
            else:
                utility.pour_now(o, scene, depsgraph)
    except Exception as e:                  # never break moving a camera
        print("CS2 effects:", e)
    finally:
        _TURNING = False


@persistent
def _on_load(_dummy=None):
    _STAGES.clear()


def changed(rig, scene):
    """The rig plays something else now."""
    o = fx_of(rig)
    if o is not None:
        _stage_of(rig, o).plan(rig, scene)
        show(rig, scene, bpy.context.evaluated_depsgraph_get())


# ---------------------------------------------------------------------- settings

def _setting(self, context):
    o = fx_of(self)
    if o is not None and self.library is None:
        _stage_of(self, o).drawn = None
        show(self, context.scene, context.evaluated_depsgraph_get())


def _another(self, context):
    o = fx_of(self)
    if o is not None and self.library is None:
        _stage_of(self, o).plan(self, context.scene)
        show(self, context.scene, context.evaluated_depsgraph_get())


def draw(layout, rig):
    if fx_of(rig) is None:
        return
    row = layout.row(align=True)
    row.prop(rig, "cs2studio_fx_on", toggle=True, icon='PARTICLES')
    sub = row.row(align=True)
    sub.active = rig.cs2studio_fx_on
    sub.prop(rig, "cs2studio_fx_strength", slider=True)
    sub.prop(rig, "cs2studio_fx_seed")


def register():
    bpy.types.Object.cs2studio_fx_on = bpy.props.BoolProperty(
        name="Effects", default=True, options=set(), update=_setting,
        description="Muzzle flash, smoke, sparks, casings and tracers when the weapon fires, as in the game")
    bpy.types.Object.cs2studio_fx_strength = bpy.props.FloatProperty(
        name="Brightness", default=1.0, min=0.0, soft_max=3.0, max=20.0, options=set(), update=_setting,
        description="How bright the muzzle flash is")
    bpy.types.Object.cs2studio_fx_seed = bpy.props.IntProperty(
        name="Variation", default=3, min=0, options=set(), update=_another,
        description="Every shot looks a little different, and some have no big flash, as in the game. Another number rolls "
                    "the dice again")
    for lst, fn in ((bpy.app.handlers.frame_change_post, _on_frame), (bpy.app.handlers.load_post, _on_load), (bpy.app.handlers.depsgraph_update_post, _on_change)):
        if fn not in lst:
            lst.append(fn)


def unregister():
    for lst, fn in ((bpy.app.handlers.frame_change_post, _on_frame), (bpy.app.handlers.load_post, _on_load), (bpy.app.handlers.depsgraph_update_post, _on_change)):
        while fn in lst:
            lst.remove(fn)
    _STAGES.clear()
    del bpy.types.Object.cs2studio_fx_seed
    del bpy.types.Object.cs2studio_fx_strength
    del bpy.types.Object.cs2studio_fx_on
