"""Stickers on CS2 weapon models, layered inside the weapon's own material.

The weapon material gets one "CS2 Weapon Stickers" group between its shader and the Material Output:

    weapon shader -> [BSDF]  CS2 Weapon Stickers  [Shader] -> Material Output
    sticker mask  -> [Mask]
    normal map    -> [NormalMap]
    occlusion     -> [Occlusion]                    [Occlusion] -> the weapon's "CS2 AO Mix"

Inside, every sticker slot is its own sticker group ("Slot 1 | ...", "Slot 2 | ..."), chained so each
one is drawn over the result of the previous ones. The sticker UV comes from the weapon's second UV
map with the slot's position, and the weapon's sticker mask limits where stickers may appear.
"""

import bpy

from .materials import AO_MIX
from . import weapon_slots as ws

WRAPPER_TAG = "cs2_weapon_stickers"
WRAPPER_NAME = "CS2 Weapon Stickers"
MASK_NODE = "CS2 Sticker Mask"
MASK_UV_NODE = "CS2 Sticker Mask UV"
UV_NODE = "Sticker UV"
SEP_NODE = "Mask R"
CAVITY_SOCKET = "Cavity"
CAVITY_NODE = "CS2 Sticker Cavity"


def find_wrapper_node(mat):
    if mat is None or mat.node_tree is None:
        return None
    for n in mat.node_tree.nodes:
        if n.bl_idname == 'ShaderNodeGroup' and n.node_tree is not None and n.node_tree.get(WRAPPER_TAG):
            return n
    return None


STRENGTH_SOCKET = "Normal Strength"


def ensure_strength_socket(wg):
    """The wrapper's "Normal Strength" slider (0-1): how strongly the weapon's normal map shows
    through every sticker. Added to wrappers made by older versions too. Returns True if added."""
    if any(it.item_type == 'SOCKET' and it.in_out == 'INPUT' and it.name == STRENGTH_SOCKET
           for it in wg.interface.items_tree):
        return False
    s = wg.interface.new_socket(STRENGTH_SOCKET, in_out='INPUT', socket_type='NodeSocketFloat',
                                description="How strongly the weapon's normal map shows through the stickers. "
                                            "0 = flat, 1 = full strength")
    s.default_value = 1.0
    s.min_value = 0.0
    s.max_value = 1.0
    try:
        s.subtype = 'FACTOR'
    except (AttributeError, TypeError):
        pass
    return True


def ensure_cavity_socket(wg):
    """The way for the weapon's cavity to every sticker. Added to wrappers made by older versions too."""
    if any(it.item_type == 'SOCKET' and it.in_out == 'INPUT' and it.name == CAVITY_SOCKET for it in wg.interface.items_tree):
        return
    s = wg.interface.new_socket(CAVITY_SOCKET, in_out='INPUT', socket_type='NodeSocketFloat',
                                description="The weapon's grooves (0) and raised parts (1), green channel of its sticker mask: "
                                            "raised parts wear stickers off first. 0.5 = flat")
    s.default_value, s.min_value, s.max_value = 0.5, 0.0, 1.0


def _new_wrapper_group(mat):
    wg = bpy.data.node_groups.new("%s [%s]" % (WRAPPER_NAME, mat.name), 'ShaderNodeTree')
    wg[WRAPPER_TAG] = 1
    wg.interface.new_socket("Shader", in_out='OUTPUT', socket_type='NodeSocketShader')
    wg.interface.new_socket("BSDF", in_out='INPUT', socket_type='NodeSocketShader',
                            description="The weapon's own shader; the stickers are drawn over it")
    s = wg.interface.new_socket("Mask", in_out='INPUT', socket_type='NodeSocketColor',
                                description="Weapon sticker mask (red channel of *_sticker_mask_hd, or *_sticker_mask_legacy on legacy models). White = stickers allowed")
    s.default_value = (1.0, 1.0, 1.0, 1.0)
    s = wg.interface.new_socket("NormalMap", in_out='INPUT', socket_type='NodeSocketColor',
                                description="The weapon's normal map (Image Texture, Non-Color). Stickers follow its bumps")
    s.default_value = (0.5, 0.5, 1.0, 1.0)
    ensure_strength_socket(wg)
    gi = wg.nodes.new('NodeGroupInput')
    go = wg.nodes.new('NodeGroupOutput')
    uv = wg.nodes.new('ShaderNodeUVMap')
    uv.name = uv.label = UV_NODE
    sep = wg.nodes.new('ShaderNodeSeparateColor')
    sep.name = sep.label = SEP_NODE
    wg.links.new(gi.outputs["Mask"], sep.inputs["Color"])
    wg.links.new(gi.outputs["BSDF"], go.inputs["Shader"])
    return wg


def ensure_wrapper(mat, uv_name, wg=None):
    """The weapon material's "CS2 Weapon Stickers" node, inserted before the Material Output if new. wg: the group to
    use (a weapon's materials share one), else a new one."""
    nt = mat.node_tree
    node = find_wrapper_node(mat)
    if node is not None and wg is not None and node.node_tree != wg:
        node.node_tree = wg
    if node is None:
        wg = wg or _new_wrapper_group(mat)
        out = next((n for n in nt.nodes if n.bl_idname == 'ShaderNodeOutputMaterial' and n.is_active_output), None)
        if out is None:
            out = next((n for n in nt.nodes if n.bl_idname == 'ShaderNodeOutputMaterial'), None)
        if out is None:
            out = nt.nodes.new('ShaderNodeOutputMaterial')
        # stickers go under the ambient occlusion so the weapon's AO darkens them too
        ao = nt.nodes.get(AO_MIX)
        if ao is not None and any(l.from_node == ao and l.to_node == out for l in nt.links):
            target, shift = ao.inputs[2], (ao, out)
        else:
            target, shift = out.inputs["Surface"], (out,)
        prev = next((l.from_socket for l in nt.links if l.to_socket == target), None)
        node = nt.nodes.new('ShaderNodeGroup')
        node.node_tree = wg
        node.name = node.label = WRAPPER_NAME
        node.width = 200
        node.location = (shift[0].location.x, shift[0].location.y)
        for n in shift:
            n.location.x += 280
        if prev is not None:
            nt.links.new(prev, node.inputs["BSDF"])
        nt.links.new(node.outputs["Shader"], target)
    node.node_tree.nodes[UV_NODE].uv_map = uv_name
    connect_normal(mat, node)
    connect_occlusion(mat, node)
    return node


GAP_SOURCE = "sticker_gaps"


def _is_gap(mat):
    return mat is not None and GAP_SOURCE in (mat.get("cs2_source") or mat.name)


def setup_gap_materials(weapon_obj, wg=None):
    """The weapon's sticker gap material (geometry over the seams between parts, e.g. the AK-47's handguard) is
    invisible except where stickers run across it: Transparent BSDF -> the weapon's "CS2 Weapon Stickers" group
    (shared with the main material, so every sticker shows there too) -> Material Output. With wg None (no
    stickers yet) only the transparent shader. Returns the number of gap materials set up."""
    done = 0
    for ms in weapon_obj.material_slots:
        mat = ms.material
        if not _is_gap(mat):
            continue
        try:
            mat.use_nodes = True
        except AttributeError:
            pass
        nt = mat.node_tree
        node = find_wrapper_node(mat)
        if node is not None and node.node_tree == wg:
            continue
        if wg is None and node is None and any(n.bl_idname == 'ShaderNodeBsdfTransparent' for n in nt.nodes):
            continue
        nt.nodes.clear()
        tr = nt.nodes.new('ShaderNodeBsdfTransparent')
        tr.location = (-300, 0)
        out = nt.nodes.new('ShaderNodeOutputMaterial')
        out.location = (300, 0)
        if wg is not None:
            node = nt.nodes.new('ShaderNodeGroup')
            node.node_tree = wg
            node.name = node.label = WRAPPER_NAME
            node.width = 200
            node.location = (0, 0)
            nt.links.new(tr.outputs["BSDF"], node.inputs["BSDF"])
            nt.links.new(node.outputs["Shader"], out.inputs["Surface"])
        else:
            nt.links.new(tr.outputs["BSDF"], out.inputs["Surface"])
        done += 1
    return done


MIP_NODE = "CS2 Sticker Base Normal"
MIP_LEVEL = 3


def _mip_image(img, kind="normal"):
    """Mip 3 of the game texture behind `img` (an image the add-on loaded), or None. The weapon shader
    reads the weapon's normal map under a sticker at max(sticker mip, 3): close up, that is mip 3."""
    vtex = img.get("cs2_vtex")
    if not vtex:
        return None
    try:
        from . import browser as br, cs2data as cd, textures as tx
        game = cd.Game.open(br.cs2_root(bpy.context))
        raw = game.read(vtex if vtex.endswith("_c") else vtex + "_c")
        if raw is not None and cd.texture_info(raw)["mips"] == 1:
            return img                      # the file has no smaller level: the game reads the full one too
        return tx.load_image(game, vtex, kind, MIP_LEVEL)
    except Exception as e:
        print("CS2 sticker: no mip %d of %s: %s" % (MIP_LEVEL, vtex, e))
        return None


def connect_normal(mat, wrapper_node):
    """Feed the weapon's own normal map into the stickers' NormalMap input, so stickers follow the weapon's
    bumps. Like the game, the stickers get mip 3 of it (a 1/8 size image, smooth sampling); the weapon keeps
    the full one. Without the game file behind it (older files), the full normal map. Imported weapons store
    it decoded to a regular (OpenGL) normal map."""
    sock = wrapper_node.inputs.get("NormalMap")
    if sock is None or sock.is_linked:
        return False
    nt = mat.node_tree
    img = next((n for n in nt.nodes if n.bl_idname == 'ShaderNodeTexImage' and n.label == "Normal"
                and n.image is not None), None)
    if img is None:
        return False
    mip = _mip_image(img.image)
    if mip is None:
        nt.links.new(img.outputs["Color"], sock)
        return True
    tn = nt.nodes.get(MIP_NODE) or nt.nodes.new('ShaderNodeTexImage')
    tn.name = MIP_NODE
    tn.label = "Sticker Base Normal (mip %d)" % MIP_LEVEL
    tn.image = mip
    tn.interpolation = 'Linear'
    tn.location = (img.location.x, img.location.y - 280)
    src = next((l.from_socket for l in nt.links if l.to_socket == img.inputs["Vector"]), None)
    if src is not None:
        nt.links.new(src, tn.inputs["Vector"])
    nt.links.new(tn.outputs["Color"], sock)
    # mip 3 is the game's blur, at the game's full strength (0.1 stood in for it before)
    if STRENGTH_SOCKET in wrapper_node.inputs:
        wrapper_node.inputs[STRENGTH_SOCKET].default_value = 1.0
    return True


AO_SOCKET, SOFT_SOCKET = "Occlusion", "Soft Occlusion"
SOFT_AO_NODE = "CS2 Sticker Soft AO"


def ensure_ao_sockets(wg):
    """The wrapper's way through for the weapon's occlusion. Added to wrappers made by older versions too."""
    there = {(it.in_out, it.name) for it in wg.interface.items_tree if it.item_type == 'SOCKET'}
    for name, tip in ((AO_SOCKET, "The weapon's ambient occlusion"),
                      (SOFT_SOCKET, "The weapon's ambient occlusion at mip 3, which the game shades stickers with")):
        if ('INPUT', name) not in there:
            s = wg.interface.new_socket(name, in_out='INPUT', socket_type='NodeSocketFloat', description=tip)
            s.default_value, s.min_value, s.max_value = 1.0, 0.0, 1.0
    if ('OUTPUT', AO_SOCKET) not in there:
        wg.interface.new_socket(AO_SOCKET, in_out='OUTPUT', socket_type='NodeSocketFloat',
                                description="The occlusion with the stickers: goes into the weapon's CS2 AO Mix")


def connect_occlusion(mat, wrapper_node):
    """Lead the weapon's occlusion through the stickers, as the game does: softer under a sticker, with a thin shadow
    along its edge. Without the game file behind it (older files) the weapon's own stays on everything."""
    nt = mat.node_tree
    mix = nt.nodes.get(AO_MIX)
    if mix is None or not mix.inputs[0].links:
        return False
    src = mix.inputs[0].links[0].from_socket
    if src.node == wrapper_node:
        return True
    if src.node.bl_idname != 'ShaderNodeTexImage' or src.node.image is None:
        return False
    soft = _mip_image(src.node.image, "data")
    if soft is None:
        return False
    ensure_ao_sockets(wrapper_node.node_tree)
    relink(wrapper_node.node_tree)
    tn = nt.nodes.get(SOFT_AO_NODE) or nt.nodes.new('ShaderNodeTexImage')
    tn.name = SOFT_AO_NODE
    tn.label = "Sticker Soft AO (mip %d)" % MIP_LEVEL
    tn.image = soft
    tn.interpolation = 'Linear'
    tn.location = (src.node.location.x, src.node.location.y + 280)
    if src.node.inputs["Vector"].links:
        nt.links.new(src.node.inputs["Vector"].links[0].from_socket, tn.inputs["Vector"])
    nt.links.new(src, wrapper_node.inputs[AO_SOCKET])
    nt.links.new(tn.outputs["Color"], wrapper_node.inputs[SOFT_SOCKET])
    nt.links.new(wrapper_node.outputs[AO_SOCKET], mix.inputs[0])
    return True


def relink(wg):
    """Chain the slot groups in slot order and connect the shared inputs."""
    ensure_strength_socket(wg)
    ensure_ao_sockets(wg)
    ensure_cavity_socket(wg)
    gi = next(n for n in wg.nodes if n.bl_idname == 'NodeGroupInput')
    go = next(n for n in wg.nodes if n.bl_idname == 'NodeGroupOutput')
    uv, sep = wg.nodes[UV_NODE], wg.nodes[SEP_NODE]
    slots = sorted((n for n in wg.nodes if n.get("cs2_slot")), key=lambda n: n["cs2_slot"])
    gi.location = (-600, 0)
    uv.location = (-600, -260)
    sep.location = (-600, -380)
    prev, shade = gi.outputs["BSDF"], gi.outputs[AO_SOCKET]
    for i, n in enumerate(slots):
        wg.links.new(prev, n.inputs["Base Shader"])
        wg.links.new(uv.outputs["UV"], n.inputs["Sticker UV"])
        wg.links.new(gi.outputs["NormalMap"], n.inputs["Base Normal"])
        if "Base Normal Strength" in n.inputs:
            wg.links.new(gi.outputs[STRENGTH_SOCKET], n.inputs["Base Normal Strength"])
        wg.links.new(sep.outputs[0], n.inputs["Weapon Sticker Mask"])
        if "Weapon Cavity" in n.inputs:
            wg.links.new(gi.outputs[CAVITY_SOCKET], n.inputs["Weapon Cavity"])
        if AO_SOCKET in n.outputs and SOFT_SOCKET in n.inputs:
            wg.links.new(shade, n.inputs[AO_SOCKET])
            wg.links.new(gi.outputs[SOFT_SOCKET], n.inputs[SOFT_SOCKET])
            shade = n.outputs[AO_SOCKET]
        n.location = (-300 + i * 320, 200)
        prev = n.outputs["BSDF"]
    wg.links.new(prev, go.inputs["Shader"])
    wg.links.new(shade, go.inputs[AO_SOCKET])
    go.location = (-300 + len(slots) * 320, 0)


def set_slot(wrapper_node, slot, sticker_group, label):
    """Put `sticker_group` into `slot`, replacing a sticker that was there."""
    wg = wrapper_node.node_tree
    for n in list(wg.nodes):
        if n.get("cs2_slot") == slot:
            old = n.node_tree
            wg.nodes.remove(n)
            if old is not None and old.users == 0:
                bpy.data.node_groups.remove(old)
    n = wg.nodes.new('ShaderNodeGroup')
    n.node_tree = sticker_group
    n["cs2_slot"] = slot
    n.name = "Slot %d" % slot
    n.label = label
    n.width = 260
    relink(wg)
    return n


def apply_mask(mat, wrapper_node, image, uv_name, weapon_label):
    """Connect the weapon's sticker mask image (first UV map) to the wrapper's Mask input."""
    nt = mat.node_tree
    tex = nt.nodes.get(MASK_NODE)
    if tex is None:
        if wrapper_node.inputs["Mask"].is_linked:
            return False  # the user wired their own mask: leave it
        tex = nt.nodes.new('ShaderNodeTexImage')
        tex.name = MASK_NODE
        tex.location = (wrapper_node.location.x - 320, wrapper_node.location.y - 220)
    tex.label = "Sticker Mask (%s)" % weapon_label
    tex.image = image
    uvn = nt.nodes.get(MASK_UV_NODE)
    if uvn is None:
        uvn = nt.nodes.new('ShaderNodeUVMap')
        uvn.name = MASK_UV_NODE
        uvn.label = "Weapon UV"
        uvn.location = (tex.location.x - 200, tex.location.y)
    uvn.uv_map = uv_name
    nt.links.new(uvn.outputs["UV"], tex.inputs["Vector"])
    nt.links.new(tex.outputs["Color"], wrapper_node.inputs["Mask"])
    if CAVITY_SOCKET in wrapper_node.inputs and image.get("cs2_cavity"):
        sep = nt.nodes.get(CAVITY_NODE)
        if sep is None:
            sep = nt.nodes.new('ShaderNodeSeparateColor')
            sep.name = sep.label = CAVITY_NODE
            sep.hide = True
            sep.location = (tex.location.x + 160, tex.location.y - 300)
        nt.links.new(tex.outputs["Color"], sep.inputs["Color"])
        nt.links.new(sep.outputs[1], wrapper_node.inputs[CAVITY_SOCKET])
    return True


def _metal_bias(context, mat):
    """How fast the matte colour goes towards metal on this weapon (its material's value)."""
    from . import browser as br
    from . import composite as cp
    from . import cs2data as cd
    src = mat.get("cs2_source")
    params = cp.material_params(cd.Game.open(br.cs2_root(context)), src) if src else None
    return float((params or {}).get("g_flMetalnessTransitionBias", 2.0))


def sticker_materials(weapon_obj, game=None):
    """The materials of an imported weapon the game puts stickers on, the one with most faces first (some legacy
    models have two). Other objects: the active material."""
    if not weapon_obj.get("cs2_weapon"):
        return [weapon_obj.active_material]
    import numpy as np
    from . import composite as cp
    polys = weapon_obj.data.polygons
    index = np.empty(len(polys), np.int32)
    polys.foreach_get("material_index", index)
    counts = np.bincount(index, minlength=len(weapon_obj.material_slots))
    found = []
    for i, ms in enumerate(weapon_obj.material_slots):
        mat = ms.material
        if mat is None or _is_gap(mat) or any(mat == m for _n, m in found):
            continue
        src = mat.get("cs2_source")
        takes = find_wrapper_node(mat) is not None and not src
        if src and game is not None:
            takes = bool((cp.material_params(game, src) or {}).get("F_STICKERS"))
        if takes:
            found.append((int(counts[i]), mat))
    found.sort(key=lambda f: -f[0])
    return [m for _n, m in found] or [weapon_obj.active_material]


def place_sticker(context, weapon_obj, key, slot, slot_data, uv_name, sticker, state, wear=None, legacy=None,
                  slot_label=None):
    """Layer `sticker` into slot `slot` (game slot number) of the weapon's sticker materials, placed with `slot_data`
    (a slot entry from cs2data.read_sticker_slots). Returns (material, slot node, mask found)."""
    from . import assign_group_images, set_sun_driver, NESTED_TAG
    from . import browser as br
    from . import cs2data as cd
    from . import lean
    from . import own

    own.make_own(weapon_obj)
    mats = sticker_materials(weapon_obj, cd.Game.open(br.cs2_root(context)) if weapon_obj.get("cs2_weapon") else None)
    mat = mats[0]
    if mat is None:
        mat = bpy.data.materials.new(weapon_obj.name)
        try:
            mat.use_nodes = True
        except AttributeError:
            pass
        if len(weapon_obj.material_slots) == 0:
            weapon_obj.data.materials.append(mat)
        else:
            weapon_obj.material_slots[weapon_obj.active_material_index].material = mat
    try:
        mat.use_nodes = True
    except AttributeError:
        pass

    _sid, display, mat_path, _coll, _typ = sticker
    vmat, images, _aspect = br.load_sticker(context, sticker)

    label = "%s | %s" % (slot_label or "Slot %d" % slot, display)
    g = lean.full_group("CS2 Sticker " + label)
    g[NESTED_TAG] = 1
    g["cs2_images"] = images
    g["cs2_sticker_material"] = mat_path
    g["cs2_perfect_world"] = cd.perfect_world_on()      # for repair.py
    sun = next((o for o in context.scene.objects if o.type == 'LIGHT' and o.data.type == 'SUN'), None)
    if sun is not None:
        g["cs2_sun"] = sun
    from_alpha = assign_group_images(g, images)

    wrapper = ensure_wrapper(mat, uv_name)
    for other in mats[1:]:
        ensure_wrapper(other, uv_name, wrapper.node_tree)
    if not _is_gap(mat):
        setup_gap_materials(weapon_obj, wrapper.node_tree)
    node = set_slot(wrapper, slot, g, label)
    br.apply_material_values(node, vmat, images, state.wear if wear is None else wear)
    x, y, scale, rot = slot_data["x"], slot_data["y"], slot_data["scale"], slot_data["rotation"]
    for name, val in (("Wear Mask From Sticker Alpha", from_alpha), ("Layer Over Base Shader", 1.0),
                      ("UV Placement", 1.0), ("Metalness Bias", _metal_bias(context, mat)), ("Slot X", x), ("Slot Y", y), ("Slot Scale", scale), ("Rotation", rot)):
        node.inputs[name].default_value = val
    if vmat["ints"].get("g_bGlitterSticker0"):
        node["cs2_glitter"] = 1
    g = lean.trim(g, node)
    set_sun_driver(g, sun)
    relink(wrapper.node_tree)
    from . import glitter
    glitter.refresh(glitter.weapon_of(weapon_obj))

    if legacy is None:
        legacy = getattr(state, "model", 'HD') == 'LEGACY'
    mask_found = [connect_mask(context, weapon_obj, m, key, legacy) for m in mats][0]
    return mat, node, mask_found


def connect_mask(context, weapon_obj, mat, key, legacy):
    """The weapon's sticker mask (for this material) on its "CS2 Weapon Stickers" node. Returns True if it has one."""
    from . import browser as br
    wrapper = find_wrapper_node(mat)
    img = br.load_weapon_mask(context, key, legacy, mat.get("cs2_source")) if wrapper is not None else None
    if img is None:
        return False
    uv0 = weapon_obj.data.uv_layers[0].name if len(weapon_obj.data.uv_layers) else ""
    label = ws.display(key) + (" Legacy" if legacy else "") if key in ws.WEAPONS else weapon_obj.name
    apply_mask(mat, wrapper, img, uv0, label)
    return True


def upgrade_wrappers():
    """Give "CS2 Weapon Stickers" groups from older versions the Normal Strength slider. Returns the count."""
    count = 0
    for wg in bpy.data.node_groups:
        if not wg.get(WRAPPER_TAG) or not ensure_strength_socket(wg):
            continue
        # keep the strength the stickers had (their own Base Normal Strength, 0.1 by default)
        value = next((n.inputs["Base Normal Strength"].default_value for n in wg.nodes
                      if n.get("cs2_slot") and "Base Normal Strength" in n.inputs), 0.1)
        try:
            relink(wg)
        except Exception as e:
            print("CS2 sticker: could not update %s: %s" % (wg.name, e))
        for mat in bpy.data.materials:
            if mat.node_tree is None:
                continue
            for n in mat.node_tree.nodes:
                if n.bl_idname == 'ShaderNodeGroup' and n.node_tree == wg and STRENGTH_SOCKET in n.inputs:
                    n.inputs[STRENGTH_SOCKET].default_value = value
        count += 1
    return count
