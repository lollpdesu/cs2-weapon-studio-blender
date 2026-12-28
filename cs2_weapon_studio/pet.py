"""Chickens, chicks and eggs in Blender: the model on a rig of its own with the game's animations, or in the hands of an
agent (first person, or a pose of the game's photo booth). What there is of them and how each is built is in pets.py."""

import base64
import json
import math
import zlib

import bpy
import numpy as np
from bpy.props import EnumProperty, IntProperty

from . import charm_mats as cm
from . import composite as cp
from . import firing
from . import importer
from . import materials as mats
from . import meshdata as md
from . import pets
from . import textures as tx
from . import vfx_expr
from . import viewmodel as vm
from . import vmclip as vc
from . import weather

COLOUR, FACE, OVER, SHIMMER = "Feathers", "Face", "Face Over Feathers", "Shimmer"
HELPERS = "Helpers"                 # a hidden bone collection


def _model(game, path):
    raw = game.read(path + "_c")
    if raw is None:
        raise RuntimeError("model not found: " + path)
    return md.Model(raw)


def _info(model):
    from . import cs2data as cd
    text = (model.info.get("m_modelInfo") or {}).get("m_keyValueText") or ""
    try:
        return cd.parse_kv3_text(text) if "chicken_metadata" in text else {}
    except Exception:
        return {}


def shape_of(game, key, stage, look, model=None):
    model = model or _model(game, pets.MODELS[pets.breed_of(key)])
    return pets.Shape(game, _info(model), stage, look)


# ---------------------------------------------------------------------- the look

def _params(game, path, shape):
    kv = cp.read_kv3(game, path) or {}
    p = cp.material_params(game, path) or {}
    p.update(vfx_expr.dynamic_params(kv, p, 0.0, shape.attributes))
    return p


def _colour_node(nt, name, loc):
    n = nt.nodes.new("ShaderNodeGroup")
    n.node_tree = cm.color_group()
    n.name = n.label = name
    n.location, n.width = loc, 200
    n.inputs["Adjust"].default_value = 1.0
    return n


def _math(nt, op, loc, *values):
    n = nt.nodes.new("ShaderNodeMath")
    n.operation, n.location = op, loc
    for i, v in enumerate(values):
        if isinstance(v, (int, float)):
            n.inputs[i].default_value = float(v)
        elif v is not None:
            nt.links.new(v, n.inputs[i])
    return n


def material(game, path, shape, name=None):
    """A material of theirs with what the character shader does to its colours (F_ENABLE_ADJUSTMENTS): hue, saturation,
    contrast and brightness where the tint mask is, a face drawn over it, and a shimmer by the angle (F_IRIDESCENCE)."""
    p = _params(game, path, shape)
    mat = mats.build(game, path, name)
    nt = mat.node_tree
    bsdf = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeBsdfPrincipled"), None)
    if str((cp.read_kv3(game, path) or {}).get("m_shaderName") or "").startswith("csgo_environment"):
        _plain(game, nt, bsdf, p)           # the bag of feed, the armor helmet: a material of a map
        return mat
    _tiled(nt, p)
    if bsdf is None or not p.get("F_ENABLE_ADJUSTMENTS"):
        return mat
    uv = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap").outputs["UV"]
    col = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeTexImage" and n.label == "Color"), None)
    if col is None:
        return mat

    def mask(img_path, label, loc):
        img = cm._image(nt, game, img_path, "raw", loc, label, uv)
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (loc[0] + 280, loc[1])
        nt.links.new(img.outputs["Color"], sep.inputs["Color"])
        return sep
    uses = [link.to_socket for link in col.outputs["Color"].links]
    x, y = col.location
    col.location = (x - 900, y)
    feathers = _colour_node(nt, COLOUR, (x - 480, y + 60))
    nt.links.new(col.outputs["Color"], feathers.inputs["Color"])
    where = None
    if p.get("F_TINT_MASK") and isinstance(p.get("g_tTintMask"), str):
        where = mask(p["g_tTintMask"], "Tint Mask", (x - 900, y - 290)).outputs[0]
        nt.links.new(where, feathers.inputs["Tint Mask"])
    out = feathers.outputs["Color"]
    if isinstance(p.get("g_tDetail"), str) and "default_detail" not in p["g_tDetail"]:
        place = nt.nodes.new("ShaderNodeVectorMath")
        place.operation = 'MULTIPLY_ADD'
        place.name = place.label = "Face Place"
        place.location = (x - 1100, y + 420)
        nt.links.new(uv, place.inputs[0])
        img = cm._image(nt, game, p["g_tDetail"], "color", (x - 900, y + 420), "Face Texture", place.outputs[0])
        face = _colour_node(nt, FACE, (x - 480, y + 480))
        nt.links.new(img.outputs["Color"], face.inputs["Color"])
        over = nt.nodes.new("ShaderNodeMix")
        over.data_type, over.blend_type = 'RGBA', 'MULTIPLY'
        over.name = over.label = OVER
        over.location = (x - 160, y + 200)
        nt.links.new(out, over.inputs[6])
        nt.links.new(face.outputs["Color"], over.inputs[7])
        only = int(p.get("g_nMaskDetailTextureByTintMask") or 0)
        if where is not None and only in (1, 2):
            much = _math(nt, 'MULTIPLY', (x - 340, y + 330), where if only == 1 else _math(nt, 'SUBTRACT', (x - 500, y + 330), 1.0, where).outputs[0], 1.0)
            much.name = much.label = "Face Amount"
            nt.links.new(much.outputs[0], over.inputs[0])
        out = over.outputs[2]
    for s in uses:
        nt.links.new(out, s)
    if p.get("F_IRIDESCENCE") and isinstance(p.get("g_tIridescentThickness_Mask"), str):
        # what is reflected takes the hue of a thin layer
        thin = mask(p["g_tIridescentThickness_Mask"], "Shimmer (thickness, mask)", (x - 900, -1250))
        lay = nt.nodes.new("ShaderNodeLayerWeight")
        lay.inputs["Blend"].default_value = 0.5
        lay.location = (x - 620, -1100)
        if bsdf.inputs["Normal"].is_linked:
            nt.links.new(bsdf.inputs["Normal"].links[0].from_socket, lay.inputs["Normal"])
        turn = _math(nt, 'MULTIPLY', (x - 440, -1100), lay.outputs["Facing"], 1.0)
        turn.name = turn.label = "Shimmer Change"
        hue = _math(nt, 'ADD', (x - 100, -1100), _math(nt, 'ADD', (x - 270, -1100), turn.outputs[0], thin.outputs[0]).outputs[0], 0.0)
        hue.name = hue.label = "Shimmer Hue"
        rgb = nt.nodes.new("ShaderNodeCombineColor")
        rgb.mode = 'HSV'
        rgb.location = (x + 220, -1100)
        rgb.inputs[1].default_value = rgb.inputs[2].default_value = 1.0
        nt.links.new(_math(nt, 'FRACT', (x + 60, -1100), hue.outputs[0]).outputs[0], rgb.inputs[0])
        much = _math(nt, 'MULTIPLY', (x + 60, -1280), thin.outputs[1], 1.0)
        much.name = much.label = SHIMMER
        mix = nt.nodes.new("ShaderNodeMix")
        mix.data_type, mix.clamp_factor = 'RGBA', False
        mix.location = (x + 400, -1100)
        nt.links.new(much.outputs[0], mix.inputs[0])
        mix.inputs[6].default_value = (1.0, 1.0, 1.0, 1.0)
        nt.links.new(rgb.outputs[0], mix.inputs[7])
        nt.links.new(mix.outputs[2], bsdf.inputs["Specular Tint"])
    if p.get("F_ALPHA_TEST") and bsdf.inputs["Alpha"].is_linked:
        cut = _math(nt, 'GREATER_THAN', (x + 100, y - 200), bsdf.inputs["Alpha"].links[0].from_socket, float(p.get("g_flAlphaTestReference") or 0.5))
        there = cut.outputs[0]
        if p.get("F_DO_NOT_CAST_SHADOWS"):
            ray = nt.nodes.new("ShaderNodeLightPath")
            ray.location = (x + 100, y - 400)
            seen = _math(nt, 'SUBTRACT', (x + 280, y - 400), 1.0, ray.outputs["Is Shadow Ray"])
            there = _math(nt, 'MULTIPLY', (x + 440, y - 250), there, seen.outputs[0]).outputs[0]
        nt.links.new(there, bsdf.inputs["Alpha"])
        mat["cs2_layers"] = True
    if p.get("F_DONT_FLIP_BACKFACE_NORMALS"):
        # the fur is lit like the body below it, also where one looks at the back of a tuft (Blender turns the normal there)
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        geo.location = (-560, -300)
        seen = nt.nodes.new("ShaderNodeVectorMath")
        seen.operation, seen.location = 'DOT_PRODUCT', (-720, -480)
        nt.links.new(geo.outputs["Normal"], seen.inputs[0])
        nt.links.new(geo.outputs["Incoming"], seen.inputs[1])
        away = _math(nt, 'MULTIPLY', (-560, -560), geo.outputs["Backfacing"], _math(nt, 'LESS_THAN', (-560, -480), seen.outputs["Value"], 0.0).outputs[0])
        side = _math(nt, 'MULTIPLY_ADD', (-380, -400), away.outputs[0], -2.0, 1.0)
        back = nt.nodes.new("ShaderNodeVectorMath")
        back.operation, back.location = 'SCALE', (-200, -300)
        nt.links.new(geo.outputs["Normal"], back.inputs[0])
        nt.links.new(side.outputs[0], back.inputs["Scale"])
        nt.links.new(back.outputs[0], bsdf.inputs["Normal"])
    mat["cs2_pet_vmat"] = path
    _apply(mat, p)
    return mat


def _tiled(nt, p):
    """Textures that repeat on the model (g_vTexCoordScale), around the middle of the texture; the game counts its rows from the top."""
    (sx, sy), (ox, oy) = list(p.get("g_vTexCoordScale") or [1.0, 1.0])[:2], list(p.get("g_vTexCoordOffset") or [0.0, 0.0])[:2]
    if (sx, sy, ox, oy) == (1.0, 1.0, 0.0, 0.0):
        return
    uv = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap").outputs["UV"]
    uses = [link.to_socket for link in uv.links]
    place = nt.nodes.new("ShaderNodeVectorMath")
    place.operation, place.location = 'MULTIPLY_ADD', (-900, 100)
    place.name = place.label = "Tiling"
    place.inputs[1].default_value, place.inputs[2].default_value = (sx, sy, 0.0), (0.5 - 0.5 * sx + ox, 0.5 - 0.5 * sy - oy, 0.0)
    nt.links.new(uv, place.inputs[0])
    for s in uses:
        nt.links.new(place.outputs[0], s)


def _plain(game, nt, bsdf, p):
    uv = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap").outputs["UV"]
    if isinstance(p.get("g_tColor1"), str):
        nt.links.new(cm._image(nt, game, p["g_tColor1"], "color", (-700, 300), "Color", uv).outputs["Color"], bsdf.inputs["Base Color"])
    if isinstance(p.get("g_tNormal1"), str):
        img = cm._image(nt, game, p["g_tNormal1"], "normal", (-700, -300), "Normal", uv)
        nm = nt.nodes.new("ShaderNodeNormalMap")
        nm.uv_map, nm.location = mats.UV0, (-350, -300)
        nt.links.new(img.outputs["Color"], nm.inputs["Color"])
        nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (-350, -60)
        nt.links.new(cm._image(nt, game, p["g_tNormal1"], "raw", (-700, 0), "Roughness (blue)", uv).outputs["Color"], sep.inputs["Color"])
        nt.links.new(sep.outputs[2], bsdf.inputs["Roughness"])
    if isinstance(p.get("g_tHeight1"), str):
        # one texture for the height, the ambient occlusion (green) and the metal (alpha)
        more = cm._image(nt, game, p["g_tHeight1"], "raw_a", (-700, -600), "Occlusion (green), Metal (alpha)", uv)
        nt.links.new(more.outputs["Alpha"], bsdf.inputs["Metallic"])
        mix = mats.add_ao(game, nt, p["g_tHeight1"], uv)
        if mix is not None:
            sep = nt.nodes.new("ShaderNodeSeparateColor")
            sep.location = (mix.location.x - 200, mix.location.y + 420)
            nt.links.new(mix.inputs[0].links[0].from_socket, sep.inputs["Color"])
            nt.links.new(sep.outputs[1], mix.inputs[0])


def _apply(mat, p):
    """The values that follow from the number, on the nodes."""
    nodes = mat.node_tree.nodes

    def num(name, default):
        v = p.get(name, default)
        return float(v if isinstance(v, (int, float)) else v[0] if isinstance(v, (list, tuple)) and len(v) else default)
    for node, kind in ((nodes.get(COLOUR), ""), (nodes.get(FACE), "Detail")):
        if node is not None:
            for name, socket, default in (("HueShift", "Hue Shift", 0.0), ("Saturation", "Saturation", 1.0), ("Contrast", "Contrast", 1.0), ("Brightness", "Brightness", 1.0)):
                node.inputs[socket].default_value = num("g_f" + kind + name, default)
    place = nodes.get("Face Place")
    if place is not None:
        (sx, sy), (ox, oy) = list(p.get("g_vDetailTexCoordScale") or [1.0, 1.0])[:2], list(p.get("g_vDetailTexCoordOffset") or [0.0, 0.0])[:2]
        # around the middle of the texture; the game counts its rows from the top
        place.inputs[1].default_value, place.inputs[2].default_value = (sx, sy, 0.0), (0.5 - 0.5 * sx + ox, 0.5 - 0.5 * sy - oy, 0.0)
    much, over = nodes.get("Face Amount"), nodes.get(OVER)
    if much is not None:
        much.inputs[1].default_value = num("g_fDetailBlendFactor", 1.0)
    elif over is not None:
        over.inputs[0].default_value = num("g_fDetailBlendFactor", 1.0)
    for name, value in ((SHIMMER, "g_flIridescentStrength"), ("Shimmer Change", "g_flIridescentFresnelStrength"), ("Shimmer Hue", "g_flIridescentHueShift")):
        if nodes.get(name) is not None:
            nodes[name].inputs[1].default_value = num(value, 0.0)


# ---------------------------------------------------------------------- the body

def _meshes(game, model, key, shape, title):
    """[(mesh, {path in the mesh: material})] in the colours of this one."""
    names = model.mesh_names
    one = pets.FEED_MESHES.get(pets.look_of(key)) if pets.breed_of(key) == "feed" else None
    groups = [(str(g["m_name"]), [pets._path(m) for m in g["m_materials"]]) for g in model.info.get("m_materialGroups") or []]
    first = groups[0][1] if groups else []
    own = dict(groups).get(str(pets.look_of(key)), first)
    out = []
    for n in names if one not in names else [one]:
        m = model.mesh(n)
        found = {}
        for p in m["materials"]:
            path = own[first.index(p)] if p in first and first.index(p) < len(own) else p
            found[p] = material(game, path, shape)
        out.append((m, found))
    return out


def _tidy(rig):
    """Bones that only hold the mesh or are targets of the game's own inverse kinematics lie around the others: hidden."""
    names = [b for b in rig.data.bones if b.name.endswith(("_ENV", "_IKTARGET")) or b.name in ("attachWorld",) or b.name.startswith("eggShell")]
    if names:
        coll = rig.data.collections.new(HELPERS)
        for b in names:
            coll.assign(b)
        # a bone is seen as long as one of its collections is: the others keep to one of their own
        rest = rig.data.collections.new("Bones")
        for b in rig.data.bones:
            if b not in names:
                rest.assign(b)
        coll.is_visible = False


class _Bones:
    """The bones of a model, in the form of a clip skeleton."""

    def __init__(self, model):
        sk = model.info["m_modelSkeleton"]
        self.name = "model"
        self.bones = [str(n) for n in sk["m_boneName"]]
        self.parents = [int(p) for p in sk["m_nParent"]]
        self.ref_pos = np.array([list(p)[:3] for p in sk["m_bonePosParent"]], np.float64)
        self.ref_rot = np.array([list(q)[:4] for q in sk["m_boneRotParent"]], np.float64)
        self.ref_scale = np.ones(len(self.bones))


def _pack(library):
    return base64.b64encode(zlib.compress(json.dumps([list(c) for c in library], separators=(",", ":")).encode(), 9)).decode()


def _wears(key, hat):
    return hat if hat in dict(pets.HATS) and pets.wears(key) else ""


def put_on(context, game, rig, hat):
    """A hat or glasses on the chicken of this rig ("": nothing any more). The game hangs the model on a place of the head's bone, so
    it goes wherever the head goes."""
    key, stage = rig["cs2_pet"], int(rig["cs2_pet_stage"])
    hat = _wears(key, hat)
    for o in [o for o in rig.children if o.get("cs2_pet_hat")]:
        me, used = o.data, [m for m in o.data.materials if m is not None]
        bpy.data.objects.remove(o)
        if me.users == 0:
            bpy.data.meshes.remove(me)
        for m in used:
            if m.users == 0:
                bpy.data.materials.remove(m)
    rig["cs2_pet_hat"] = hat
    raw = game.read(pets.hat_model(hat) + "_c") if hat else None
    at = _model(game, pets.MODELS[pets.breed_of(key)]).attachments().get(pets.hat_place(hat)) if raw is not None else None
    if at is None:
        return None
    model = md.Model(raw)
    m = dict(model.mesh(model.mesh_names[0]))
    turn, size = np.asarray(at)[:3, :3], pets.HAT_SIZES[stage]
    m["positions"] = np.asarray(m["positions"]) * size @ turn.T + np.asarray(at)[:3, 3]
    if m.get("normals") is not None:
        m["normals"] = np.asarray(m["normals"]) @ turn.T
    name = dict(pets.HATS)[hat]
    me = importer._build_mesh(name, m)
    shape = pets.Shape(game, {}, pets.EGG, 0)
    for p in m["materials"]:
        me.materials.append(material(game, p, shape))
    obj = bpy.data.objects.new(name, me)
    body = next((o for o in rig.children if o.get("cs2_pet_body")), rig)
    for coll in body.users_collection:
        coll.objects.link(obj)
    obj.parent = rig
    group = obj.vertex_groups.new(name=json.loads(rig.get("cs2_pet_bones") or "{}").get("head", "head"))
    group.add(range(len(me.vertices)), 1.0, 'REPLACE')
    obj.modifiers.new("Armature", 'ARMATURE').object = rig
    obj["cs2_viewmodel_rig"], obj["cs2_pet_hat"] = rig, hat
    src = weather.source_of(obj) or rig
    if src.get("cs2_wx_ready"):         # wet or frozen like the bird
        weather.apply(src, parts=[obj])
    return obj


def _show(rig, **values):
    """Settings that say what the rig is already: nothing is done again."""
    was, _busy[0] = _busy[0], True
    try:
        for name, value in values.items():
            setattr(rig, name, value)
    finally:
        _busy[0] = was


def _mark(rig, key, stage, look):
    rig["cs2_pet"], rig["cs2_pet_stage"], rig["cs2_pet_look"] = key, stage, look
    _show(rig, cs2studio_pet_look=look, cs2studio_pet_age='YOUNG' if stage == pets.PULLET else 'GROWN')


def _dress(context, game, rig, hat):
    """The hat it comes with, and the setting that shows it."""
    if _wears(rig["cs2_pet"], hat):
        _show(rig, cs2studio_pet_hat=hat)
        put_on(context, game, rig, hat)


def import_pet(context, game, key, name, stage=None, look=None, clips=None, hat=""):
    """One of them by itself at the 3D cursor, in a collection of its own. clips: [(name, path)] from pets.alone, the first one
    plays (None: the one it starts with). hat: what it wears (pets.HATS). Returns (the object to select, its body)."""
    stage = pets.stage_of(key) if stage is None else stage
    look = pets.own_look(key) if look is None else int(look)
    model = _model(game, pets.MODELS[pets.breed_of(key)])
    shape = shape_of(game, key, stage, look, model)
    coll = importer.new_collection(context, name)
    if not pets.moves(key):
        m, found = _meshes(game, model, key, shape, name)[0]
        obj = bpy.data.objects.new(name, importer._build_mesh(name, m))
        for p in m["materials"]:
            obj.data.materials.append(found[p])
        coll.objects.link(obj)
        obj.location = context.scene.cursor.location
        obj["cs2_trophy"] = key             # a thing to look at, like a coin
        _select(context, obj)
        return obj, obj
    rig = importer._build_armature(context, coll, model, name + " Rig")
    rig.location = context.scene.cursor.location
    rig["cs2_viewmodel"], rig["cs2_whole"], rig["cs2_agent"] = "pet", True, ""
    _mark(rig, key, stage, look)
    hatch = pets.breed_of(key) == "hatch"
    if not hatch:                       # small ones are small all over (in its egg the chick is, not the shell)
        rig.scale = (shape.size,) * 3
    body = None
    for m, found in _meshes(game, model, key, shape, name):
        body = vm._mesh_object(context, coll, rig, game, name, m, materials=found)
        _part(body, rig)
    if hatch:
        shell = _model(game, pets.SHELL)
        names = vm._add_weapon_bones(context, rig, _Bones(shell))
        own = pets.Shape(game, _info(shell), pets.EGG, look)
        for n in shell.mesh_names:
            m = shell.mesh(n)
            o = vm._mesh_object(context, coll, rig, game, name + " Shell", m, materials={p: material(game, p, own) for p in m["materials"]})
            for g in o.vertex_groups:
                if names.get(g.name, g.name) != g.name:
                    g.name = names[g.name]
            _part(o, rig)
    _dress(context, game, rig, hat)
    _tidy(rig)
    library = pets.alone(game, key, stage)
    rig["cs2_agent_clips"] = _pack(library)
    if not clips:
        clips = [(n, p) for _g, n, p in library[:1]]
    acts = import_clips(context, game, rig, clips)
    if acts:
        vm.set_action(context, rig, acts[0])
    _select(context, rig)
    return rig, body


FUR_LAYERS = 64


def _part(obj, rig):
    # the fur of a chick is many layers of cut out tufts: Cycles stops at 8 and draws black behind them
    if any(m is not None and m.get("cs2_layers") for m in obj.data.materials):
        for scene in bpy.data.scenes:
            if hasattr(scene, "cycles") and scene.cycles.transparent_max_bounces < FUR_LAYERS:
                scene.cycles.transparent_max_bounces = FUR_LAYERS
    obj["cs2_viewmodel_rig"], obj["cs2_pet_body"] = rig, True


def _select(context, obj):
    for o in context.selected_objects:
        o.select_set(False)
    obj.select_set(True)
    context.view_layer.objects.active = obj


# ---------------------------------------------------------------------- clips

def _still(clip):
    """A clip of one picture lasts a second."""
    if clip.frames == 1:
        clip.pos, clip.rot, clip.scale = (np.repeat(a, 2, 0) for a in (clip.pos, clip.rot, clip.scale))
        clip.frames, clip.duration = 2, 1.0
    return clip


def _fit(a, n, turn=False):
    """As many pictures as asked for, spread over the same time."""
    if len(a) == n:
        return a
    at = np.linspace(0, len(a) - 1, n)
    i = np.floor(at).astype(int)
    j = np.minimum(i + 1, len(a) - 1)
    k = (at - i).reshape((-1,) + (1,) * (a.ndim - 1))
    b = a[j]
    if turn:
        b = np.where(np.sum(a[i] * b, -1, keepdims=True) < 0, -b, b)
    out = a[i] + (b - a[i]) * k
    return vm_unit(out) if turn else out


def vm_unit(q):
    return q / np.maximum(np.linalg.norm(q, axis=-1, keepdims=True), 1e-12)


def _targets(sk, pos, rot, scale, names):
    space = vm._model_space(vm._locals(pos, rot, np.ones_like(scale)), sk.parents)
    return {names.get(n, n): (vm._to_armature(space[:, i]), scale[:, i]) for i, n in enumerate(sk.bones)}


def _more(path):
    return dict(p.split("=", 1) for p in path.split("|") if "=" in p)


def import_clips(context, game, rig, clips):
    """Clips [(name, path)] of one by itself as actions on its rig."""
    key, stage = rig["cs2_pet"], int(rig["cs2_pet_stage"])
    shape = shape_of(game, key, stage, int(rig["cs2_pet_look"]))
    sk = vc.read_skeleton(game, pets.skeleton_of(key))
    rest, order = vm._rest(rig), vm._bone_order(rig)
    scene_fps = context.scene.render.fps / context.scene.render.fps_base
    title = rig.name.replace(" Rig", "")
    out = []
    for name, path in dict(clips).items():
        clip = _still(vc.read_clip(game, path.split("|")[0]))
        if clip.pos.shape[1] != len(sk.bones):
            raise ValueError("the clip %s is made for something else" % name)
        pets.pose(sk.bones, sk.parents, clip.pos, clip.rot, clip.scale, shape)
        more, shell = _more(path), None
        if "shell" in more:
            i = sk.bones.index("root_motion")
            clip.pos[:, i] *= shape.size
            clip.scale[:, i] *= shape.size
            end = more["shell"].endswith("+end")
            shell = pets.old_animations(game.read(pets.SHELL + "_c"), (more["shell"].replace("+end", ""),))[0]
            shell = [np.repeat(a[-1:], clip.frames, 0) if end else _fit(a, clip.frames, a.shape[-1] == 4 and a.ndim == 3) for a in shell[2:5]] + [shell[1]]
        targets = _targets(sk, clip.pos, clip.rot, clip.scale, {})
        if shell is not None:
            bones = _Bones(_model(game, pets.SHELL))
            at = [shell[3].index(n) for n in bones.bones]
            targets.update(_targets(bones, shell[0][:, at], shell[1][:, at], shell[2][:, at], {n: "weapon_" + n if "weapon_" + n in rig.data.bones else n for n in bones.bones}))
        step = scene_fps / clip.fps
        act = vm._write_action(rig, "%s %s" % (title, name), {n: t for n, t in targets.items() if n in rest}, clip.frames, step, rest, order)
        if "say" in more:
            clip.cues.append((0.0, "sound", more["say"]))
        _moments(game, act, clip, path, scene_fps)
        act["cs2_clip"], act["cs2_clip_name"], act["cs2_viewmodel_rig"] = path, name, rig
        out.append(act)
    return out


def _moments(game, act, clip, path, scene_fps):
    try:
        firing.write_moments(game, act, clip, "", path.split("|")[0], scene_fps)
    except (ValueError, KeyError, OSError) as e:            # a clip without its sounds is still a clip
        print("CS2 clip events", path, e)


# ---------------------------------------------------------------------- in somebody's hands

def hold(context, game, rig, key, stage, look, title, hat=""):
    """The chicken on an agent's rig: its bones stand beside the agent's, as in the game."""
    model = _model(game, pets.MODELS[pets.breed_of(key)])
    shape = shape_of(game, key, stage, look, model)
    names = vm._add_weapon_bones(context, rig, _Bones(model), free=True)
    rig["cs2_pet_bones"] = json.dumps({a: b for a, b in names.items() if a != b})
    _mark(rig, key, stage, look)
    parts = []
    coll = rig.users_collection[0]
    for m, found in _meshes(game, model, key, shape, title):
        o = vm._mesh_object(context, coll, rig, game, title, m, materials=found)
        for g in o.vertex_groups:
            if names.get(g.name, g.name) != g.name:
                g.name = "\u0001" + names[g.name]           # (not onto a name that another group still has)
        for g in o.vertex_groups:
            g.name = g.name.lstrip("\u0001")
        _part(o, rig)
        parts.append(o)
    _dress(context, game, rig, hat)
    return parts


def held_targets(game, rig, path, clip):
    """{bone of the rig: movement} of the chicken beside the agent's clip, and its sounds are put on the clip."""
    key, stage = rig["cs2_pet"], int(rig["cs2_pet_stage"])
    shape = shape_of(game, key, stage, int(rig["cs2_pet_look"]))
    sk = vc.read_skeleton(game, pets.skeleton_of(key))
    own = _still(vc.read_clip(game, _more(path)["pet"]))
    n = max(clip.frames, own.frames)
    if clip.frames != n:
        clip.pos, clip.rot, clip.scale, clip.frames = _fit(clip.pos, n), _fit(clip.rot, n, True), _fit(clip.scale, n), n
    pos, rot, scale = _fit(own.pos, n).copy(), _fit(own.rot, n, True).copy(), _fit(own.scale, n).copy()
    pets.pose(sk.bones, sk.parents, pos, rot, scale, shape, body="root")
    clip.cues = list(clip.cues) + list(own.cues)
    names = json.loads(rig.get("cs2_pet_bones") or "{}")
    return {b: t for b, t in _targets(sk, pos, rot, scale, names).items() if b in rig.data.bones}


def import_viewmodel(context, game, key, name, stage, look, agent_path, glove=None, camera=True, view=None, left=False, hat=""):
    """The arms of an agent with a chicken, a chick or an egg on them (viewmodel.import_viewmodel for everything else)."""
    from . import agent as ag
    model = vm.agent_model(game, agent_path)
    title = "%s Viewmodel" % name
    coll = importer.new_collection(context, title)
    rig = importer._build_armature(context, coll, model, title + " Rig")
    rig.location = context.scene.cursor.location
    parts = hold(context, game, rig, key, stage, look, name, hat)
    vm.add_twists(rig, model)
    rig["cs2_viewmodel"], rig["cs2_agent"] = "pet", agent_path
    for prop, value in zip(vm.VIEW_PROPS.values(), view or vm.DEFAULT_VIEW):
        setattr(rig, prop, value)
    more, glove = vm.dress(context, coll, game, rig, model, title, glove)
    library = pets.held(game, key, stage, False)
    acts = ag.import_clips(context, game, rig, "", {}, [(n, p) for _g, n, p in library])
    if acts:
        vm.set_action(context, rig, acts[0])
        vm._hide_body(rig, acts, parts + more + ([glove] if glove is not None and glove.type == 'MESH' else []))
    cam = vm.add_camera(context, coll, rig, title) if camera else None
    if cam is not None:
        cam["cs2_viewmodel_rig"] = rig
        if context.scene.camera is None:
            context.scene.camera = cam
    rig.cs2studio_vm_left = left
    _select(context, rig)
    return rig


# ---------------------------------------------------------------------- changing it later

_busy = [False]


def renew(context, rig):
    """Another number or age: the materials take their new values, and the clips are written again."""
    from . import agent as ag, browser as br, cs2data as cd, sequence
    key = rig["cs2_pet"]
    stage = pets.stage_of(key, rig.cs2studio_pet_age == 'YOUNG')
    look = int(rig.cs2studio_pet_look)
    hat = _wears(key, rig.cs2studio_pet_hat)
    same = (stage, look) == (int(rig["cs2_pet_stage"]), int(rig["cs2_pet_look"]))
    if same and hat == (rig.get("cs2_pet_hat") or ""):
        return
    game = cd.Game.open(br.cs2_root(context))
    if same:
        put_on(context, game, rig, hat)
        return
    older = stage != int(rig["cs2_pet_stage"])
    rig["cs2_pet_stage"], rig["cs2_pet_look"] = stage, look
    if older and hat:                       # a hat is made for the age
        put_on(context, game, rig, hat)
    shape = shape_of(game, key, stage, look)
    for o in rig.children:
        for slot in o.material_slots if o.get("cs2_pet_body") else ():
            if slot.material is not None and slot.material.get("cs2_pet_vmat"):
                _apply(slot.material, _params(game, slot.material["cs2_pet_vmat"], shape))
    alone = not rig.get("cs2_agent")
    if alone and pets.breed_of(key) != "hatch":
        rig.scale = (shape.size,) * 3
    library = pets.alone(game, key, stage) if alone else pets.held(game, key, stage, bool(rig.get("cs2_whole")))
    if rig.get("cs2_agent_clips"):
        rig["cs2_agent_clips"] = _pack(library)
    where = {n: p for _g, n, p in library}
    ad = rig.animation_data
    now = ad.action.get("cs2_clip_name") if ad is not None and ad.action is not None else None
    frame = context.scene.frame_current
    old = vm.clip_actions(rig)
    names = [a["cs2_clip_name"] for a in old]
    if older:                               # what this age doesn't do is left out
        names = [n for n in names if n in where] or ([library[0][1]] if library else [])
    for a in old:
        bpy.data.actions.remove(a)
    clips = [(n, where[n]) for n in names if n in where]
    acts = import_clips(context, game, rig, clips) if alone else ag.import_clips(context, game, rig, "", {}, clips)
    if rig.cs2studio_seq_on:
        sequence.build(rig, context.scene)
    elif now is not None and acts:
        vm.set_action(context, rig, next((a for a in acts if a["cs2_clip_name"] == now), acts[0]))
        context.scene.frame_set(frame)


def _changed(self, context):
    if _busy[0] or not self.get("cs2_pet"):
        return
    _busy[0] = True
    try:
        renew(context, self)
    except (OSError, ValueError, KeyError, RuntimeError) as e:
        print("CS2 chicken:", e)
    finally:
        _busy[0] = False


def draw(layout, rig):
    """Its age and its number, in the box of the rig."""
    key = rig.get("cs2_pet") or ""
    if not pets.moves(key):
        return
    col = layout.column(align=True)
    if pets.grows(key):
        col.row(align=True).prop(rig, "cs2studio_pet_age", expand=True)
    col.prop(rig, "cs2studio_pet_look")
    if pets.wears(key):
        split = layout.split(factor=0.35, align=True)
        split.label(text="Hat")
        split.prop(rig, "cs2studio_pet_hat", text="")


def register():
    T = bpy.types.Object
    T.cs2studio_pet_look = IntProperty(name="Look", min=0, max=1000, update=_changed,
                                       description="The game makes each of them a little different: how it is built and the shade of its colours follow from this number")
    T.cs2studio_pet_hat = EnumProperty(name="Hat", update=_changed, description="The hats and glasses from the game's photo booth",
                                       items=[('NONE', "None", "")] + [(k, n, "") for k, n in pets.HATS])
    T.cs2studio_pet_age = EnumProperty(name="Age", update=_changed, items=[
        ('GROWN', "Hen", "A grown-up chicken"), ('YOUNG', "Pullet", "A young one: smaller and slimmer, with longer legs and next to no comb")])


def unregister():
    del bpy.types.Object.cs2studio_pet_look, bpy.types.Object.cs2studio_pet_age, bpy.types.Object.cs2studio_pet_hat
