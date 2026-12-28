"""Put a CS2 skin (paint kit + wear + pattern seed) on an imported weapon.

Every weapon material with a "composite_inputs" attribute is paintable (the sticker gap material is not).
For each one the paint kit's composite material is evaluated (composite.py) and a material is built:

    UV Map -> [CS2 Skin | <skin> group] -> [CS2 Weapon Surface] -> Material Output
                                           ^ Normal Map (weapon or paint normal)

The wear is a live input of the skin group. The seed changes texture coordinate transforms only, so
set_seed() updates them in place (skins whose seed also rolls other values are rebuilt).
"""

import os

import bpy

from . import composite as cp
from . import cs2data as cd
from . import materials as mats
from . import skin_nodes as sn
from . import textures as tx

SKIN_NODE = "CS2 Skin"
SURFACE_NODE = "CS2 Weapon Surface"
UV0 = "TEXCOORD_0"

_KIT_PATHS = {}


# ====================================================================== paint kits

def composite_path(game, kit_name, kit_path=""):
    """The .vcompmat of a paint kit (given by items_game, or found by the kit's name)."""
    if kit_path:
        p = kit_path if kit_path.endswith("_c") else kit_path + "_c"
        if game.exists(p):
            return kit_path
    key = (game.vpk_file, os.path.getmtime(game.vpk_file))
    names = _KIT_PATHS.get(key)
    if names is None:
        names = {}
        for k in cd.find_files(game, "weapons/paints/*.vcompmat_c"):
            base = k.rsplit("/", 1)[-1][:-len(".vcompmat_c")]
            if not base.startswith("_"):
                names.setdefault(base.lower(), k[:-2])
        _KIT_PATHS.clear()
        _KIT_PATHS[key] = names
    return names.get((kit_name or "").lower())


def paintable(game, vmat_path):
    if not vmat_path or "sticker_gaps" in vmat_path:
        return False
    p = cp.material_params(game, vmat_path)
    return bool(p and p["__attrs__"].get("composite_inputs"))


# ====================================================================== material

def _loader(game):
    def load(path, kind):
        try:
            return tx.load_image(game, path, kind)
        except Exception as e:
            print("CS2 skin: texture %s not loaded: %s" % (path, e))
            return None
    return load


def _linear_colors(params):
    out = []
    for i in range(4):
        v = params.get("g_vColor%d" % i)
        if not isinstance(v, list):
            v = [0.5, 0.5, 0.5, 1.0]
        out.append(tuple(sn.srgb_to_linear(c) for c in v[:3]))
    return out


def set_transforms(group, params):
    """Write the pattern / wear / grunge transform rows (from the seed) into a skin group."""
    xf = cp.transforms(params)
    for key in sn.XF_KEYS:
        for i in (0, 1):
            n = group.nodes.get(sn.xf_node_name(key, i))
            if n is not None:
                for j in range(3):
                    n.inputs[j].default_value = xf[key][i][j]


def _needs_rebuild(ev):
    """True if the seed rolled more than the texture placement (e.g. case hardening ramp values)."""
    for k in ev.rolled:
        name = k.split(".", 1)[-1]
        if not any(t in name for t in ("TexCoordOffset", "TexCoordRotation", "TexCoordScale")):
            return True
    return False


def _skin_group(game, ev, name, target_params):
    remap = (target_params or {}).get("g_vMetalnessRemapRange")
    remap = (remap[0], remap[1]) if isinstance(remap, list) else (0.0, 1.0)
    g = sn.build_skin_group(name, ev.color, ev.metal, _loader(game), _linear_colors(ev.color), remap)
    set_transforms(g, ev.color)
    return g


def build_material(game, vmat_path, compmat_path, seed, wear, label):
    """A new material showing the skin on one weapon material. Returns it."""
    ev = cp.evaluate(game, compmat_path, vmat_path, seed, wear)
    target = cp.material_params(game, vmat_path) or {}
    mat = bpy.data.materials.new(label)
    try:
        mat.use_nodes = True
    except AttributeError:
        pass
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (700, 0)

    g = _skin_group(game, ev, "CS2 Skin | %s" % label, target)
    node = nt.nodes.new("ShaderNodeGroup")
    node.node_tree = g
    node.name = node.label = SKIN_NODE
    node.width = 220
    node.location = (-150, 0)
    node.inputs["Wear"].default_value = float(wear)
    for i, c in enumerate(_linear_colors(ev.color)):
        node.inputs["Color %d" % i].default_value = tuple(c) + (1.0,)

    uv = nt.nodes.new("ShaderNodeUVMap")
    uv.uv_map = UV0
    uv.location = (-400, 0)
    nt.links.new(uv.outputs["UV"], node.inputs["UV"])

    surf = nt.nodes.new("ShaderNodeGroup")
    surf.node_tree = sn.surface_group()
    surf.name = surf.label = SURFACE_NODE
    surf.width = 200
    surf.location = (350, 0)
    for s in ("Color", "Roughness", "Metallic", "Pearlescence"):
        nt.links.new(node.outputs[s], surf.inputs[s])
    scale = ev.target.get("g_flPearlescentScale", target.get("g_flPearlescentScale", 0.0))
    surf.inputs["Pearlescent Scale"].default_value = float(scale if not isinstance(scale, list) else scale[0])
    _effects(game, nt, ev, target, uv, surf)

    normal = ev.target.get("g_tNormal") or target.get("g_tNormal")
    if isinstance(normal, str) and normal and "materials/default/default_normal" not in normal:
        try:
            img = tx.load_image(game, normal, "normal")
        except Exception as e:
            print("CS2 skin: normal map not loaded:", e)
            img = None
        if img is not None:
            tn = nt.nodes.new("ShaderNodeTexImage")
            tn.image = img
            tn.label = "Normal"
            tn.location = (-150, -420)
            nt.links.new(uv.outputs["UV"], tn.inputs["Vector"])
            nmap = nt.nodes.new("ShaderNodeNormalMap")
            nmap.uv_map = UV0
            nmap.location = (100, -420)
            nt.links.new(tn.outputs["Color"], nmap.inputs["Color"])
            nt.links.new(nmap.outputs["Normal"], surf.inputs["Normal"])
    if not surf.inputs["Normal"].is_linked:
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        geo.location = (100, -420)
        nt.links.new(geo.outputs["Normal"], surf.inputs["Normal"])
    nt.links.new(surf.outputs["BSDF"], out.inputs["Surface"])
    # the weapon's AO, or the skin's own when it overrides it (g_bOverrideAmbientOcclusion)
    ao = ev.target.get("g_tAmbientOcclusion") or target.get("g_tAmbientOcclusion")
    mats.add_ao(game, nt, ao if isinstance(ao, str) else None, uv.outputs["UV"])

    mat["cs2_source"] = vmat_path
    mat["cs2_skin_compmat"] = compmat_path
    mat["cs2_skin_style"] = int(ev.color.get("F_PAINT_STYLE", 0) or 0)
    return mat


def _num(d, name, default=0.0):
    v = d.get(name, default)
    if isinstance(v, list):
        v = v[0] if v else default
    try:
        return float(v)
    except (TypeError, ValueError):
        return default


def _effects(game, nt, ev, target, uv, surf):
    """Glitter and iridescence of newer skins: the composite material switches them on for the weapon material
    (F_GLITTER / F_IRIDESCENCE) and copies their settings onto it."""
    t = dict(target)
    t.update(ev.target)
    glitter = bool(_num(t, "F_GLITTER")) and _num(t, "g_fGlitterIntensity") != 0.0
    irid = bool(_num(t, "F_IRIDESCENCE")) and _num(t, "g_flIridescentStrength") != 0.0
    if irid:
        surf.inputs["Iridescent Strength"].default_value = _num(t, "g_flIridescentStrength")
        surf.inputs["Iridescent Scale"].default_value = _num(t, "g_flIridescentScale", 1.0)
        surf.inputs["Iridescent Hue Shift"].default_value = _num(t, "g_flIridescentHueShift")
    if not glitter:
        return
    path = t.get("g_tGlitterNormal")
    img = None
    if isinstance(path, str) and path:
        try:
            img = tx.load_image(game, path, "raw_a")
        except Exception as e:
            print("CS2 skin: glitter texture not loaded:", e)
    if img is None:
        return
    # values the skin doesn't set fall back to csgo_weapon's own defaults (spread 0, balance 0.25, scale 10)
    surf.inputs["Glitter Intensity"].default_value = _num(t, "g_fGlitterIntensity")
    surf.inputs["Glitter Rainbow Spread"].default_value = _num(t, "g_fGlitterRainbowSpread", 0.0)
    surf.inputs["Glitter Rainbow Balance"].default_value = _num(t, "g_fGlitterRainbowBalance", 0.25)
    # the flakes tile over the weapon's UVs: 1.75 x glitter scale x the weapon's UV scale
    tile = 1.75 * _num(t, "g_fGlitterScale", 10.0) * _num(t, "g_flUvScale1", 1.0)
    sc = nt.nodes.new("ShaderNodeVectorMath")
    sc.operation = 'MULTIPLY_ADD'
    sc.location = (-150, -700)
    sc.inputs[1].default_value, sc.inputs[2].default_value = (tile, tile, 0.0), (0.0, 1.0 - tile, 0.0)      # the game counts rows from the top
    nt.links.new(uv.outputs["UV"], sc.inputs[0])
    tn = nt.nodes.new("ShaderNodeTexImage")
    tn.image = img
    tn.label = "Glitter Normal"
    tn.interpolation = 'Closest'
    tn.location = (100, -700)
    nt.links.new(sc.outputs[0], tn.inputs["Vector"])
    nt.links.new(tn.outputs["Color"], surf.inputs["Glitter Normal"])
    nt.links.new(tn.outputs["Alpha"], surf.inputs["Glitter Alpha"])


# ====================================================================== weapon object

def wear_range(game, compmat_path, kit_range=(0.0, 1.0)):
    """The skin's float cap: the paint kit's wear_remap range (items_game), narrowed by the composite
    material's own bounds on g_flWearAmount where it has them (newer skins)."""
    lo, hi = float(kit_range[0]), float(kit_range[1])
    try:
        cm = cp.CompositeMaterial.load(game, compmat_path)
        v = cm.containers["econ_instance"].vars.get("g_flWearAmount") if "econ_instance" in cm.containers else None
        if v is not None and v.bounds:
            lo, hi = max(lo, min(v.mins[0], v.maxs[0])), min(hi, max(v.mins[0], v.maxs[0]))
    except Exception as e:
        print("CS2 skin: wear range not read:", e)
    if lo > hi:
        lo, hi = hi, lo
    return lo, hi


def apply_skin(game, obj, compmat_path, seed, wear, skin_name="", kit_range=(0.0, 1.0), clamp=True):
    """Replace the paintable materials of weapon object `obj` with skin materials (the ones the finish leaves out with
    their own look). Returns the replaced ones. clamp: keep the wear inside the skin's float cap."""
    finish = cp.CompositeMaterial.load(game, compmat_path)
    lo, hi = wear_range(game, compmat_path, kit_range)
    asked = float(wear)
    if clamp:
        wear = min(max(asked, lo), hi)
    replaced = []
    for slot in obj.material_slots:
        old = slot.material
        src = old.get("cs2_source") if old is not None else None
        if not paintable(game, src):
            continue
        if finish.matches(cp.material_params(game, src)):
            label = "%s | %s" % (obj.name.split(" | ")[0], skin_name) if skin_name else obj.name
            slot.material = build_material(game, src, compmat_path, seed, wear, label)
        else:
            slot.material = mats.build(game, src, prefer_substrate=False)
        replaced.append(old)
    obj["cs2_skin_compmat"] = compmat_path
    obj["cs2_skin_name"] = skin_name
    obj["cs2_skin_seed"] = int(seed)
    obj["cs2_skin_wear"] = float(wear)
    obj["cs2_wear_min"] = lo
    obj["cs2_wear_max"] = hi
    remember_wear(obj, asked)
    from . import glitter
    glitter.refresh(obj)
    return replaced


def remember_wear(obj, asked):
    """The wear that was asked for, when the finish's float cap moved it: the next finish (replace.py) gets it again."""
    if abs(asked - float(obj["cs2_skin_wear"])) > 1e-6:
        obj["cs2_wear_wanted"] = asked
    elif obj.get("cs2_wear_wanted") is not None:
        del obj["cs2_wear_wanted"]


def skin_materials(obj):
    for slot in obj.material_slots:
        m = slot.material
        if m is not None and m.get("cs2_skin_compmat") and m.node_tree is not None:
            node = m.node_tree.nodes.get(SKIN_NODE)
            if node is not None and node.node_tree is not None:
                yield m, node


def set_wear(obj, wear):
    for _m, node in skin_materials(obj):
        node.inputs["Wear"].default_value = float(wear)


def set_seed(game, obj, seed, rebuild=False):
    """Re-roll the seed-dependent values of every skin material of `obj`. rebuild: build the skin groups anew
    (e.g. with the textures of the other file layer, Perfect World on / off)."""
    for m, node in skin_materials(obj):
        ev = cp.evaluate(game, m["cs2_skin_compmat"], m["cs2_source"], seed, node.inputs["Wear"].default_value)
        if rebuild or _needs_rebuild(ev):
            old = node.node_tree
            target = cp.material_params(game, m["cs2_source"]) or {}
            node.node_tree = _skin_group(game, ev, old.name, target)
            if old.users == 0:
                bpy.data.node_groups.remove(old)
        else:
            set_transforms(node.node_tree, ev.color)
