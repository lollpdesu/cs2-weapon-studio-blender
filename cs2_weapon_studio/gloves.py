"""Gloves (CS2 Weapon Studio only): the glove model with its armature and the glove finish.

A glove finish is one material (gloves/paints/<name>.vmat) for both hands. The game composites it into
textures with the csgo_customglove pass (four material layers, eight tints, pattern, wear); glove_comp runs
that pass here and the maps go into a Principled BSDF material (ambient occlusion wired like the weapons').
"""

import threading
import time

import bpy
import bmesh
import numpy as np
from bpy.app.handlers import persistent

from . import composite as cp
from . import cs2data as cd
from . import importer
from . import jobs
from . import meshdata as md
from . import skin
from . import textures as tx

ICON_DIR = "panorama/images/econ/default_generated/"


def glove_vmat(game, data, pid):
    """The glove finish's material file, or None. A few kits name a file that was renamed later: then the file
    carries the kit's own name."""
    name = (data.get("glove_paints") or {}).get(str(pid))
    kit = (data.get("paint_kits") or {}).get(str(pid))
    for cand in (name, kit[0] if kit else None):
        if cand and game.exists("gloves/paints/%s.vmat_c" % cand):
            return "gloves/paints/%s.vmat" % cand
    return None


def glove_finish(game, data, pid):
    """How the finish is built: {"vmat": path, "seedmat": path or ""} (classic glove shader; seedmat is the
    composite material that places the pattern and grunge by the item's pattern) or {"compmat": path} (the newer
    composite finishes, glove_compositor), or None."""
    kit = (data.get("paint_kits") or {}).get(str(pid)) or []
    names = [n for n in ((data.get("glove_paints") or {}).get(str(pid)), kit[0] if kit else None) if n]
    vmat = glove_vmat(game, data, pid)
    if vmat:
        names.insert(0, vmat.split("/")[-1][:-len(".vmat")])
        seedmat = next(("gloves/paints/%s.vcompmat" % n for n in names
                        if game.exists("gloves/paints/%s.vcompmat_c" % n)), "")
        return {"vmat": vmat, "seedmat": seedmat}
    if len(kit) > 1 and kit[1] and game.exists(kit[1] + ("" if kit[1].endswith("_c") else "_c")):
        return {"compmat": kit[1]}
    # a kit whose items_game entry still names its CS:GO material (Sport Gloves | Nocts, sporty_jaguar): the composite
    # material under the kit's name wraps a classic glove-shader material
    for cand in names:
        vmat = _wrapped_vmat(game, "gloves/paints/%s.vcompmat" % cand)
        if vmat:
            return {"vmat": vmat, "seedmat": "gloves/paints/%s.vcompmat" % cand}
    return None


# The two hands have materials of their own. The right one ("seed_offset") rolls its placement from the pattern + 1,
# and one of them ("left", not always the left hand) flips the pattern.
SEED_PARAMS = ("g_fGrungeTexCoordOffset", "g_fGrungeTexCoordRotation", "g_fPatternTexCoordOffset",
               "g_fPatternTexCoordRotation")


def seed_rolls(game, seedmat, seed, wear, target=None):
    """The pattern and grunge placement the classic finish's composite material rolls from the item's pattern."""
    if not seedmat:
        return {}
    try:
        P = cp.evaluate(game, seedmat, target or None, seed=int(seed), wear=float(wear)).passes.get("g_tColor", {})
    except Exception as e:
        print("CS2 gloves: %s not evaluated: %s" % (seedmat, e))
        return {}
    out = {k: P[k] for k in SEED_PARAMS if P.get(k) is not None}
    if target and P.get("g_bFlipFixup") is not None:
        out["g_bFlipFixup"] = float(P["g_bFlipFixup"])
    return out


def _wrapped_vmat(game, compmat):
    """The classic glove material a glove composite material wraps, or None."""
    if not game.exists(compmat + "_c"):
        return None
    found = []

    def walk(v):
        if isinstance(v, dict):
            for x in v.values():
                walk(x)
        elif isinstance(v, (list, tuple)):
            for x in v:
                walk(x)
        elif isinstance(v, str):
            p = cp._path(v)
            if p.endswith((".vmat", ".vmat_c")):
                found.append(p[:-2] if p.endswith("_c") else p)

    walk(cp.read_kv3(game, compmat) or {})
    for vmat in found:
        if "g_vColorTint1" in (cp.material_params(game, vmat) or {}):
            return vmat
    return None


def _to_srgb(x):
    x = np.clip(x, 0.0, 1.0)
    return np.where(x <= 0.0031308, x * 12.92, 1.055 * np.power(x, 1.0 / 2.4) - 0.055)


def _set_pixels(img, rgba):
    """rgba: (h, w, 4) top row first."""
    img.pixels.foreach_set(np.ascontiguousarray(np.flipud(rgba), np.float32).ravel())
    img.update()


BAKE_SIZE = 1024      # default bake resolution
RESOLUTIONS = [("512", "512", "Bake gloves at 512 x 512"), ("1024", "1024", "Bake gloves at 1024 x 1024"),
               ("2048", "2048", "Bake gloves at 2048 x 2048 (about four times as slow as 1024)")]


BAND = 32             # rows computed at once (a band's arrays fit the processor's cache)


def prepare(game, finish, wear, seed=0, size=BAKE_SIZE, cache=None):
    """Read everything one hand's pass needs. Returns compute(cancelled) -> {"Albedo", "Normal", "Surface"} arrays and
    the sheen: pure number crunching, so it may run outside the main thread."""
    size, seed = int(size), int(seed)
    cache = {} if cache is None else cache
    if finish.get("compmat"):
        from . import glove2_comp
        prep = glove2_comp.params(game, finish["compmat"], finish["target"], seed, wear)

        def rows(r):
            return glove2_comp.composite(game, finish["compmat"], finish["target"], seed=seed, wear=wear, size=size,
                                         cache=cache, rows=r, prep=prep)
    else:
        from . import glove_comp
        vmat = finish["vmat"]
        prep = glove_comp.params(game, vmat, wear, seed_rolls(game, finish.get("seedmat"), seed, wear,
                                                              finish.get("target")))

        def rows(r):
            return glove_comp.composite(game, vmat, wear, size=size, cache=cache, rows=r, prep=prep)
    rows((0, 2))                       # reads the textures (only here: the threads find them in the cache)

    def band(r):
        m = rows(r)
        n = r[1] - r[0]
        one = np.ones((n, size, 1), np.float32)
        return (np.concatenate([_to_srgb(m["albedo"]).astype(np.float32), one], -1),
                np.concatenate([m["normal"] * 0.5 + 0.5, one], -1),
                np.stack([m["rough"], m["metal"], m["cloth"], m["ao"]], -1), m["sheen"])

    def compute(cancelled=lambda: False):
        parts = list(jobs.pool().map(lambda r: None if cancelled() else band(r),
                                     [(a, min(size, a + BAND)) for a in range(0, size, BAND)]))
        if any(p is None for p in parts):
            return None
        out = {k: np.concatenate([p[i] for p in parts]) for i, k in enumerate(("Albedo", "Normal", "Surface"))}
        return out, parts[0][3]
    return compute


def _new_images(arrays, label):
    """The baked maps as new packed images (new ones each time, so undo brings the previous ones back)."""
    out = {}
    for key, arr in arrays.items():
        h, w = arr.shape[:2]
        img = bpy.data.images.new("%s | %s" % (label, key), w, h, alpha=True)
        img.colorspace_settings.name = "sRGB" if key == "Albedo" else "Non-Color"
        img.alpha_mode = 'CHANNEL_PACKED'
        _set_pixels(img, arr)
        img.pack()
        tx.neutral_path(img, bpy.path.clean_name(img.name) + ".png")
        img["cs2_glove_map"] = key
        out[key] = img
    return out


def bake(game, finish, wear, label="Gloves", seed=0, size=BAKE_SIZE, cache=None):
    """Run the glove pass for one hand. Returns ({"Albedo", "Normal", "Surface"} images, sheen).
    finish: {"vmat": path} or {"compmat": path}, with "target": the hand's material on the glove model.
    cache: a dict that keeps the decoded textures for the other hand."""
    arrays, sheen = prepare(game, finish, wear, seed, size, cache)()
    return _new_images(arrays, label), sheen


def _finish_of(mat):
    if mat.get("cs2_glove_compmat"):
        return {"compmat": mat["cs2_glove_compmat"], "target": mat.get("cs2_glove_target", "")}
    return {"vmat": mat["cs2_glove_paint"], "seedmat": mat.get("cs2_glove_seedmat", ""),
            "target": mat.get("cs2_glove_target", "")}


def build_material(game, finish, label, wear=0.1, seed=0, size=BAKE_SIZE, cache=None):
    """A Blender material for a glove finish, from the maps the game's glove pass bakes:
    Albedo, Normal, Surface (R roughness, G metalness, B cloth, A ambient occlusion)."""
    from . import materials as mats
    images, sheen = bake(game, finish, wear, label=label, seed=seed, size=size, cache=cache)
    mat = bpy.data.materials.new(label)
    try:
        mat.use_nodes = True
    except AttributeError:
        pass
    src = finish.get("vmat") or finish.get("compmat")
    mat["cs2_source"] = src
    mat["cs2_glove_paint"] = src
    if finish.get("compmat"):
        mat["cs2_glove_compmat"] = finish["compmat"]
    mat["cs2_glove_target"] = finish.get("target", "")
    if finish.get("seedmat"):
        mat["cs2_glove_seedmat"] = finish["seedmat"]
    mat["cs2_glove_wear"] = float(wear)
    mat["cs2_glove_seed"] = int(seed)
    mat["cs2_glove_res"] = int(size)
    mat["cs2_glove_pw"] = bool(getattr(game, "perfect_world", False))
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (700, 0)
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.location = (300, 0)
    uv = nt.nodes.new("ShaderNodeUVMap")
    uv.location = (-900, 0)

    def tex(key, y):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = images[key]
        n.name = n.label = "Glove " + key
        n.location = (-600, y)
        nt.links.new(uv.outputs["UV"], n.inputs["Vector"])
        return n
    alb = tex("Albedo", 300)
    nrm = tex("Normal", -300)
    srf = tex("Surface", 0)
    nt.links.new(alb.outputs["Color"], bsdf.inputs["Base Color"])
    # cloth sheen in the fabric's own colour (a white sheen washes the gloves out)
    if "Sheen Tint" in bsdf.inputs:
        nt.links.new(alb.outputs["Color"], bsdf.inputs["Sheen Tint"])
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    sep.location = (-300, 0)
    nt.links.new(srf.outputs["Color"], sep.inputs["Color"])
    nt.links.new(sep.outputs[0], bsdf.inputs["Roughness"])
    nt.links.new(sep.outputs[1], bsdf.inputs["Metallic"])
    sh = nt.nodes.new("ShaderNodeMath")
    sh.name = sh.label = "Glove Sheen"
    sh.operation = 'MULTIPLY'
    sh.location = (-100, -150)
    sh.inputs[1].default_value = float(sheen)
    nt.links.new(sep.outputs[2], sh.inputs[0])
    nt.links.new(sh.outputs[0], bsdf.inputs["Sheen Weight"])
    nm_ = nt.nodes.new("ShaderNodeNormalMap")
    nm_.location = (-100, -400)
    nt.links.new(nrm.outputs["Color"], nm_.inputs["Color"])
    nt.links.new(nm_.outputs["Normal"], bsdf.inputs["Normal"])
    nt.links.new(bsdf.outputs[0], out.inputs["Surface"])
    # ambient occlusion like the weapons: Surface alpha -> Mix Shader with a black Diffuse
    black = nt.nodes.new("ShaderNodeBsdfDiffuse")
    black.location = (300, 300)
    black.inputs["Color"].default_value = (0.0, 0.0, 0.0, 1.0)
    mix = nt.nodes.new("ShaderNodeMixShader")
    mix.name = mix.label = mats.AO_MIX
    mix.location = (500, 0)
    nt.links.new(srf.outputs["Alpha"], mix.inputs[0])
    nt.links.new(black.outputs["BSDF"], mix.inputs[1])
    nt.links.new(bsdf.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs["Surface"])
    return mat


# ---------------------------------------------------------------------- baking again after an edit

_PENDING = {}        # object name -> bake even if nothing seems to have changed
_JOB = {"now": None}
_TEXTURES = {"key": None, "cache": {}, "used": 0.0}      # the last gloves' decoded textures, kept for a short while


def _wanted(obj):
    return (float(obj.get("cs2_skin_wear", 0.1)), int(obj.get("cs2_skin_seed", 0)),
            int(obj.get("cs2_glove_res", BAKE_SIZE)), bool(obj.get("cs2_perfect_world", False)))


def _outdated(obj, force=False):
    """The glove materials of `obj` that show another wear, pattern, resolution or version than the object says."""
    wear, seed, size, pw = _wanted(obj)
    out = []
    for slot in obj.material_slots:
        m = slot.material
        if m is None or m in out or not m.get("cs2_glove_paint") or m.node_tree is None:
            continue
        seeded = m.get("cs2_glove_compmat") or m.get("cs2_glove_seedmat")
        if force or abs(float(m.get("cs2_glove_wear", -1.0)) - wear) > 1e-6 \
                or (seeded and int(m.get("cs2_glove_seed", 0)) != seed) \
                or int(m.get("cs2_glove_res", BAKE_SIZE)) != size or bool(m.get("cs2_glove_pw", pw)) != pw:
            out.append(m)
    return out


def _apply(m, arrays, sheen, state):
    """Show freshly baked maps on material `m`. The previous images go if nothing else uses them."""
    wear, seed, size, pw = state
    for key, img in _new_images(arrays, m.name).items():
        node = m.node_tree.nodes.get("Glove " + key)
        if node is None:
            bpy.data.images.remove(img)
            continue
        old, node.image = node.image, img
        if old is not None and old.users == 0:
            bpy.data.images.remove(old)
    sh = m.node_tree.nodes.get("Glove Sheen")
    if sh is not None:
        sh.inputs[1].default_value = float(sheen)
    m["cs2_glove_wear"], m["cs2_glove_seed"], m["cs2_glove_res"], m["cs2_glove_pw"] = wear, seed, size, pw


def _cache_for(obj):
    """Decoded textures survive between the bakes of the same gloves (a dragged slider bakes many times)."""
    key = (obj.get("cs2_glove"), obj.get("cs2_paintindex"), bool(obj.get("cs2_perfect_world", False)))
    if _TEXTURES["key"] != key:
        _TEXTURES.update(key=key, cache={})
    _TEXTURES["used"] = time.time()
    return _TEXTURES["cache"]


def _free_textures():
    if _JOB["now"] is None and time.time() - _TEXTURES["used"] > 20.0:
        _TEXTURES.update(key=None, cache={})
        return None
    return 5.0


def bake_now(obj, force=False):
    """Bring the gloves' materials up to date (waits until it is done)."""
    from . import browser as br
    from . import own
    own.make_own(obj)
    state = _wanted(obj)
    game = cd.Game.open(br.cs2_root(bpy.context), perfect_world=state[3])
    cache = {}
    for m in _outdated(obj, force):
        arrays, sheen = prepare(game, _finish_of(m), state[0], state[1], state[2], cache)()
        _apply(m, arrays, sheen, state)


class _Job:
    """One background bake: the maps of both hands, computed in threads and shown by a timer."""

    def __init__(self, obj, game, mats):
        self.name, self.state = obj.name, _wanted(obj)
        wear, seed, size, _pw = self.state
        cache = _cache_for(obj)
        self.work = [(m.name, prepare(game, _finish_of(m), wear, seed, size, cache)) for m in mats]
        self.results, self.cancel, self.error, self.done = [], False, None, False
        threading.Thread(target=self._run, daemon=True, name="cs2studio-gloves").start()

    def _run(self):
        try:
            for name, compute in self.work:
                r = compute(lambda: self.cancel)
                if r is None or self.cancel:
                    break
                self.results.append((name, r))
        except Exception as e:
            self.error = e
        self.done = True


def baking(obj):
    """Are these gloves being baked (or about to be)?"""
    return obj.name in _PENDING or (_JOB["now"] is not None and _JOB["now"].name == obj.name)


def request_bake(obj_name, force=False):
    """Bake again shortly (a dragged slider sends many values: only the last one is baked)."""
    _PENDING[obj_name] = _PENDING.get(obj_name, False) or force
    job = _JOB["now"]
    if job is not None and job.name == obj_name:
        job.cancel = True
    if bpy.app.timers.is_registered(_run_bakes):
        bpy.app.timers.unregister(_run_bakes)
    bpy.app.timers.register(_run_bakes, first_interval=0.5)


def _redraw():
    from . import studio_browser
    for win in bpy.context.window_manager.windows:
        for area in win.screen.areas:
            if area.type == 'VIEW_3D':
                area.tag_redraw()
    studio_browser._redraw()


def _run_bakes():
    """Timer: start the next pending bake (one at a time)."""
    from . import browser as br
    from . import own
    if _JOB["now"] is not None or bpy.app.is_job_running('RENDER'):
        return 0.2
    while _PENDING:
        name = next(iter(_PENDING))
        force = _PENDING.pop(name)
        obj = bpy.data.objects.get(name)
        if obj is None:
            continue
        try:
            if bpy.app.background:
                bake_now(obj, force)
                continue
            own.make_own(obj)
            mats = _outdated(obj, force)
            if not mats:
                continue
            game = cd.Game.open(br.cs2_root(bpy.context), perfect_world=_wanted(obj)[3])
            _JOB["now"] = _Job(obj, game, mats)
            bpy.app.timers.register(_poll, first_interval=0.1)
            return None
        except Exception as e:
            print("CS2 gloves: bake failed:", e)
    _redraw()
    return None


def _poll():
    """Timer: show a finished background bake."""
    job = _JOB["now"]
    if job is None:
        return None
    if not job.done or bpy.app.is_job_running('RENDER'):
        return 0.05
    _JOB["now"] = None
    _TEXTURES["used"] = time.time()
    if not bpy.app.timers.is_registered(_free_textures):
        bpy.app.timers.register(_free_textures, first_interval=5.0)
    if job.error is not None:
        print("CS2 gloves: bake failed:", job.error)
    if not job.cancel:
        for name, (arrays, sheen) in job.results:
            m = bpy.data.materials.get(name)
            if m is not None and m.get("cs2_glove_paint") and m.node_tree is not None:
                _apply(m, arrays, sheen, job.state)
    if _PENDING and not bpy.app.timers.is_registered(_run_bakes):
        bpy.app.timers.register(_run_bakes, first_interval=0.05)
    _redraw()
    return None


@persistent
def _after_undo(_scene=None, _depsgraph=None):
    """Undo and redo restore the settings and the images of the last step: a step whose bake came later needs it."""
    for obj in bpy.data.objects:
        if obj.get("cs2_glove") and _outdated(obj):
            request_bake(obj.name)


@persistent
def _on_load(_dummy=None):
    _PENDING.clear()
    if _JOB["now"] is not None:
        _JOB["now"].cancel = True
        _JOB["now"] = None
    _TEXTURES.update(key=None, cache={})


def register():
    bpy.app.handlers.undo_post.append(_after_undo)
    bpy.app.handlers.redo_post.append(_after_undo)
    bpy.app.handlers.load_post.append(_on_load)


def unregister():
    for lst, fn in ((bpy.app.handlers.undo_post, _after_undo), (bpy.app.handlers.redo_post, _after_undo),
                    (bpy.app.handlers.load_post, _on_load)):
        while fn in lst:
            lst.remove(fn)
    for fn in (_run_bakes, _poll, _free_textures):
        if bpy.app.timers.is_registered(fn):
            bpy.app.timers.unregister(fn)
    _on_load()


# ---------------------------------------------------------------------- model

def _glove_mesh(model):
    """The first-person mesh without the bare forearms (only the glove materials)."""
    name = "viewmodel" if "viewmodel" in model.mesh_names else model.mesh_names[0]
    m = model.mesh(name)
    keep = [i for i, p in enumerate(m["materials"]) if "/bare_arms/" not in p]
    remap = {old: new for new, old in enumerate(keep)}
    sel = np.isin(m["tri_material"], keep)
    out = dict(m)
    out["triangles"] = m["triangles"][sel]
    out["tri_material"] = np.array([remap[t] for t in m["tri_material"][sel]], np.int32)
    out["materials"] = [m["materials"][i] for i in keep]
    return out


def wear_range(data, pid):
    """The finish's float cap (gloves: 0.06 - 0.80)."""
    kit = (data.get("paint_kits") or {}).get(str(pid)) or []
    return (float(kit[2]), float(kit[3])) if len(kit) > 3 else (0.06, 0.80)


def seeded(finish):
    """Does the pattern change the finish?"""
    return bool(finish and (finish.get("compmat") or finish.get("seedmat")))


def finish_materials(game, paths, finish, label, wear, seed, size):
    """Materials with the finish (None: the default look) for a glove model's own materials `paths`."""
    if not finish:
        from . import materials as mats
        return [mats.build(game, p) for p in paths]
    cache, out = {}, []
    for p in paths:
        hand = "Left" if "_left." in p else "Right" if "_right." in p else ""
        out.append(build_material(game, dict(finish, target=p), (label + " " + hand).strip(), wear, seed, size, cache))
    return out


def forget(obj):
    """Drop a bake that waits or runs for these gloves."""
    _PENDING.pop(obj.name, None)
    if _JOB["now"] is not None and _JOB["now"].name == obj.name:
        _JOB["now"].cancel = True


def import_glove(context, game, data, did, pid, wear=0.1, name="", seed=0, size=BAKE_SIZE, clamp=True):
    """The gloves of item `did` with finish `pid` (0: the default look) in a new collection at the 3D cursor,
    weighted to their armature. Returns the glove mesh object."""
    info = (data.get("gloves") or {}).get(str(did))
    if info is None:
        raise RuntimeError("glove item %s is not in the item list" % did)
    cls_name, display, model_path = info
    raw = game.read(model_path if model_path.endswith("_c") else model_path + "_c")
    if raw is None:
        raise RuntimeError("glove model not found: %s" % model_path)
    model = md.Model(raw)
    m = _glove_mesh(model)
    title = name or display
    lo, hi = wear_range(data, pid)
    asked = float(wear)
    wear = min(max(asked, lo), hi) if clamp else min(max(asked, 0.0), 1.0)
    coll = importer.new_collection(context, title)
    me = importer._build_mesh(title, m)
    finish = glove_finish(game, data, pid) if pid else None
    for mat in finish_materials(game, m["materials"], finish, title, wear, seed, size):
        me.materials.append(mat)
    obj = bpy.data.objects.new(title, me)
    coll.objects.link(obj)
    arm = importer._build_armature(context, coll, model, title + " Armature")
    arm.location = context.scene.cursor.location
    obj.parent = arm
    importer._skin(obj, arm, m)
    # the bare-arm vertices stay unused: drop them (after skinning, which uses the model's vertex order)
    bm = bmesh.new()
    bm.from_mesh(me)
    loose = [v for v in bm.verts if not v.link_faces]
    bmesh.ops.delete(bm, geom=loose, context='VERTS')
    bm.to_mesh(me)
    bm.free()
    obj["cs2_glove"] = str(did)
    obj["cs2_glove_class"] = cls_name
    obj["cs2_paintindex"] = int(pid or 0)
    obj["cs2_skin_wear"] = float(wear)
    obj["cs2_skin_seed"] = int(seed)
    obj["cs2_glove_seeded"] = seeded(finish)
    obj["cs2_glove_res"] = int(size)
    obj["cs2_wear_min"], obj["cs2_wear_max"] = lo, hi
    skin.remember_wear(obj, asked)
    obj["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))
    for o in context.selected_objects:
        o.select_set(False)
    obj.select_set(True)
    context.view_layer.objects.active = obj
    return obj
