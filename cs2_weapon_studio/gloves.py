"""Gloves (CS2 Weapon Studio only): the glove model with its armature and the glove finish.

A glove finish is one material (gloves/paints/<name>.vmat) for both hands. The game composites it into
textures with the csgo_customglove pass (four material layers, eight tints, pattern, wear); glove_comp runs
that pass here and the maps go into a Principled BSDF material (ambient occlusion wired like the weapons').
"""

import bpy
import bmesh
import numpy as np

from . import composite as cp
from . import cs2data as cd
from . import importer
from . import meshdata as md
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


def bake(game, finish, wear, images=None, label="Gloves", seed=0, size=BAKE_SIZE, cache=None):
    """Run the glove pass and write its maps into Blender images (new ones, or the given dict of images).
    finish: {"vmat": path} or {"compmat": path}, with "target": the hand's material on the glove model.
    cache: a dict that keeps the decoded textures for the other hand."""
    if finish.get("compmat"):
        from . import glove2_comp
        maps = glove2_comp.composite(game, finish["compmat"], finish["target"], seed=int(seed), wear=wear,
                                     size=int(size), cache=cache)
    else:
        from . import glove_comp
        vmat = finish["vmat"]
        maps = glove_comp.composite(game, vmat, wear, size=int(size),
                                    cache=cache,
                                    overrides=seed_rolls(game, finish.get("seedmat"), seed, wear,
                                                         finish.get("target")))
    h, w = maps["ao"].shape
    one = np.ones((h, w, 1), np.float32)
    data = {
        "Albedo": (np.concatenate([_to_srgb(maps["albedo"]), one], -1), "sRGB"),
        "Normal": (np.concatenate([maps["normal"] * 0.5 + 0.5, one], -1), "Non-Color"),
        "Surface": (np.stack([maps["rough"], maps["metal"], maps["cloth"], maps["ao"]], -1), "Non-Color"),
    }
    images = dict(images or {})
    for key, (arr, space) in data.items():
        img = images.get(key)
        if img is None or tuple(img.size) != (w, h):
            img = bpy.data.images.new("%s | %s" % (label, key), w, h, alpha=True)
            img.colorspace_settings.name = space
            img.alpha_mode = 'CHANNEL_PACKED'
            images[key] = img
        _set_pixels(img, arr)
        img.pack()
    return images, maps["sheen"]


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


_PENDING = {"names": {}, }


def request_bake(obj_name, force=False):
    """Bake again shortly (a dragged slider sends many values: only the last one is baked)."""
    _PENDING["names"][obj_name] = _PENDING["names"].get(obj_name, False) or force
    if bpy.app.timers.is_registered(_run_bakes):
        bpy.app.timers.unregister(_run_bakes)
    bpy.app.timers.register(_run_bakes, first_interval=0.6)


def _run_bakes():
    from . import browser as br
    names, _PENDING["names"] = _PENDING["names"], {}
    for name, force in names.items():
        obj = bpy.data.objects.get(name)
        if obj is None:
            continue
        try:
            game = cd.Game.open(br.cs2_root(bpy.context), perfect_world=bool(obj.get("cs2_perfect_world", False)))
            set_wear(obj, float(obj.get("cs2_skin_wear", 0.1)), game, force, int(obj.get("cs2_skin_seed", 0)))
        except Exception as e:
            print("CS2 gloves: bake failed:", e)
    return None


def set_wear(obj, wear, game, force=False, seed=0):
    """Bake the gloves' maps again for another wear or pattern (the pass takes a few seconds)."""
    cache = {}
    done = set()
    for slot in obj.material_slots:
        m = slot.material
        if m in done:
            continue
        done.add(m)
        if m is None or not m.get("cs2_glove_paint") or m.node_tree is None:
            continue
        seeded = m.get("cs2_glove_compmat") or m.get("cs2_glove_seedmat")
        same_seed = not seeded or int(m.get("cs2_glove_seed", 0)) == int(seed)
        size = int(obj.get("cs2_glove_res", BAKE_SIZE))
        same_size = int(m.get("cs2_glove_res", BAKE_SIZE)) == size
        if not force and same_seed and same_size and abs(float(m.get("cs2_glove_wear", -1.0)) - float(wear)) < 1e-6:
            continue
        images = {k: m.node_tree.nodes["Glove " + k].image for k in ("Albedo", "Normal", "Surface")
                  if ("Glove " + k) in m.node_tree.nodes}
        baked, _sheen = bake(game, _finish_of(m), wear, images, label=m.name, seed=seed, size=size,
                             cache=cache)
        for k, old in images.items():
            if baked[k] != old:                 # another resolution: new images
                m.node_tree.nodes["Glove " + k].image = baked[k]
                if old is not None and old.users == 0:
                    bpy.data.images.remove(old)
        m["cs2_glove_res"] = size
        m["cs2_glove_wear"] = float(wear)
        m["cs2_glove_seed"] = int(seed)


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


def import_glove(context, game, data, did, pid, wear=0.1, name="", seed=0, size=BAKE_SIZE):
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
    # the finish's float cap (gloves: 0.06 - 0.80)
    kit = (data.get("paint_kits") or {}).get(str(pid)) or []
    lo, hi = (float(kit[2]), float(kit[3])) if len(kit) > 3 else (0.06, 0.80)
    wear = min(max(float(wear), lo), hi)
    coll = bpy.data.collections.new(title)
    context.collection.children.link(coll)
    me = importer._build_mesh(title, m)
    finish = glove_finish(game, data, pid) if pid else None
    if finish:
        cache = {}
        for p in m["materials"]:
            hand = "Left" if "_left." in p else "Right" if "_right." in p else ""
            me.materials.append(build_material(game, dict(finish, target=p), (title + " " + hand).strip(), wear, seed,
                                               size, cache))
    else:
        from . import materials as mats
        for p in m["materials"]:
            me.materials.append(mats.build(game, p))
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
    obj["cs2_glove_seeded"] = bool(finish and (finish.get("compmat") or finish.get("seedmat")))
    obj["cs2_glove_res"] = int(size)
    obj["cs2_wear_min"], obj["cs2_wear_max"] = lo, hi
    obj["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))
    for o in context.selected_objects:
        o.select_set(False)
    obj.select_set(True)
    context.view_layer.objects.active = obj
    return obj
