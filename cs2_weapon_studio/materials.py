"""Blender materials for the imported models, built from the game's .vmat files.

csgo_weapon / csgo_vertexlitgeneric parameters used:
  g_tColor (base color; the weapon's substrate color texture is used instead when the game has one),
  g_tMetalness (R roughness, G metalness), g_tNormal (decoded to a regular normal map),
  g_vColorTint, F_TRANSLUCENT / F_ALPHA_TEST (alpha from g_tColor), F_SELF_ILLUM (+ brightness/tint/mask).
StatTrak display: F_STATTRAK picks digit cells of the digit atlas per display slot (see digits_group).
"""

import os

import bpy

from . import cs2data as cd
from . import textures as tx

UV0 = "TEXCOORD_0"


# ---------------------------------------------------------------------- helpers

def _new_material(name):
    mat = bpy.data.materials.new(name)
    try:
        mat.use_nodes = True
    except AttributeError:
        pass
    nt = mat.node_tree
    for n in list(nt.nodes):
        nt.nodes.remove(n)
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (600, 0)
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.location = (250, 0)
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat, nt, bsdf


def _image_node(nt, img, loc, uv=None, label=None, extension='REPEAT'):
    n = nt.nodes.new("ShaderNodeTexImage")
    n.image = img
    n.location = loc
    n.extension = extension
    if label:
        n.label = label
    if uv is not None:
        nt.links.new(uv, n.inputs["Vector"])
    return n


def _uv(nt, loc=(-1100, 0)):
    n = nt.nodes.new("ShaderNodeUVMap")
    n.uv_map = UV0
    n.location = loc
    return n


AO_MIX = "CS2 AO Mix"
AO_IMAGE = "Ambient Occlusion"


def add_ao(game, nt, ao_path, uv):
    """Darken the material by its ambient occlusion texture, right before the Material Output:
    AO (Non-Color) -> Mix Shader factor, black Diffuse BSDF where AO is 0, the material's shader where it is 1."""
    if not ao_path or "materials/default/" in ao_path:
        return None
    out = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial" and n.is_active_output), None)         or next((n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial"), None)
    prev = next((l.from_socket for l in nt.links if out is not None and l.to_node == out
                 and l.to_socket.name == "Surface"), None)
    if prev is None:
        return None
    try:
        img = tx.load_image(game, ao_path, "data")
    except Exception as e:
        print("CS2: ambient occlusion not loaded:", e)
        return None
    x, y = out.location.x, out.location.y
    tex = _image_node(nt, img, (x - 250, y + 420), uv, AO_IMAGE)
    black = nt.nodes.new("ShaderNodeBsdfDiffuse")
    black.location = (x - 250, y + 120)
    black.inputs["Color"].default_value = (0.0, 0.0, 0.0, 1.0)
    black.inputs["Roughness"].default_value = 1.0
    mix = nt.nodes.new("ShaderNodeMixShader")
    mix.name = mix.label = AO_MIX
    mix.location = (x, y)
    out.location.x += 220
    nt.links.new(tex.outputs["Color"], mix.inputs[0])
    nt.links.new(black.outputs["BSDF"], mix.inputs[1])
    nt.links.new(prev, mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs["Surface"])
    return mix


def _linear(c):
    """A tint as light: the materials store it as a colour picker shows it."""
    return tuple(x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c[:3])


def _weapon_reflection(vm, bsdf):
    """What isn't metal on a weapon reflects 2 % straight on (an IOR of 1.33), not the usual 4 %. Its stickers keep 4 %."""
    if vm["shader"].startswith("csgo_weapon") and "Specular IOR Level" in bsdf.inputs:
        bsdf.inputs["Specular IOR Level"].default_value = 0.25


def _set_blend(mat, mode):
    """Alpha blending that works in EEVEE (4.2+ and older) and Cycles."""
    for attr, val in (("surface_render_method", 'DITHERED' if mode == 'CLIP' else 'BLENDED'),
                      ("blend_method", 'CLIP' if mode == 'CLIP' else 'BLEND')):
        try:
            setattr(mat, attr, val)
        except (AttributeError, TypeError):
            pass


def substrate_color(game, color_tex):
    """The weapon's substrate color texture (base color under the paint), if the game has one
    next to the default color texture (or in its composite_inputs folder)."""
    if not color_tex:
        return None
    folder = color_tex.rsplit("/", 1)[0]
    if "/shared/" in folder or folder.startswith("materials/default"):
        return None
    if "_substrate_color" in color_tex:
        return color_tex
    # the part's own: a legacy AUG's scope must not take the rifle's
    part = color_tex.rsplit("/", 1)[-1].split("_default_color")[0].split("_color")[0]
    for k in cd.find_files(game, folder + "/*_substrate_color_*.vtex_c"):
        if k.rsplit("/", 1)[-1].split("_substrate_color")[0] == part:
            return k[:-2]
    return None


def read_vmat(game, path):
    raw = game.read(path if path.endswith("_c") else path + "_c")
    return cd.read_material(raw) if raw is not None else None


# ---------------------------------------------------------------------- generic (weapons, modules)

def build(game, vmat_path, name=None, prefer_substrate=True):
    """A new material for one .vmat of an imported model."""
    name = name or os.path.splitext(vmat_path.rsplit("/", 1)[-1])[0]
    mat, nt, bsdf = _new_material(name)
    mat["cs2_source"] = vmat_path
    vm = read_vmat(game, vmat_path)
    if vm is None:
        bsdf.inputs["Base Color"].default_value = (0.5, 0.5, 0.5, 1.0)
        return mat
    tex, ints, floats, vec = vm["textures"], vm["ints"], vm["floats"], vm["vectors"]
    _weapon_reflection(vm, bsdf)
    uv = _uv(nt).outputs["UV"]
    if "unlitgeneric" in vm["shader"] and ints.get("F_BLEND_MODE") == 2 and tex.get("g_tColor"):
        return _additive(game, mat, nt, bsdf, vmat_path, tex["g_tColor"], uv)
    translucent = bool(ints.get("F_TRANSLUCENT") or ints.get("F_ALPHA_TEST"))

    # csgo_simple_liquid (liquid charms) names its textures g_tColorA / g_tNormalA
    color_path = tex.get("g_tColor") or tex.get("g_tColorA")
    if prefer_substrate:
        color_path = substrate_color(game, color_path) or color_path
    color_node = None
    if color_path:
        img = tx.load_image(game, color_path, "rgba" if translucent else "color")
        color_node = _image_node(nt, img, (-700, 300), uv, "Color")
        color_out = color_node.outputs["Color"]
        tint = vec.get("g_vColorTint") or [1, 1, 1, 0]
        if any(abs(t - 1.0) > 1e-3 for t in tint[:3]):
            mix = nt.nodes.new("ShaderNodeMix")
            mix.data_type = 'RGBA'
            mix.blend_type = 'MULTIPLY'
            mix.location = (-300, 350)
            mix.inputs[0].default_value = 1.0
            nt.links.new(color_out, mix.inputs[6])
            mix.inputs[7].default_value = _linear(tint) + (1.0,)
            color_out = mix.outputs[2]
        nt.links.new(color_out, bsdf.inputs["Base Color"])
        if translucent:
            nt.links.new(color_node.outputs["Alpha"], bsdf.inputs["Alpha"])
            _set_blend(mat, 'CLIP' if ints.get("F_ALPHA_TEST") else 'BLEND')

    normal = tex.get("g_tNormal") or tex.get("g_tNormalA")
    if "csgo_character" in vm["shader"]:
        _character_surface(game, nt, bsdf, uv, tex, ints, floats, vec, normal,
                           color_out if color_node is not None else None)
    elif tex.get("g_tMetalness"):
        img = tx.load_image(game, tex["g_tMetalness"], "data")
        n = _image_node(nt, img, (-700, 0), uv, "Roughness / Metalness")
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (-350, 0)
        nt.links.new(n.outputs["Color"], sep.inputs["Color"])
        nt.links.new(sep.outputs[0], bsdf.inputs["Roughness"])
        nt.links.new(sep.outputs[1], bsdf.inputs["Metallic"])
    elif vm["shader"].startswith("csgo_simple.") and normal:
        # the casings' shader: one number for the metal, the roughness in the blue channel of the normal map
        bsdf.inputs["Metallic"].default_value = min(1.0, max(0.0, float(floats.get("g_flMetalness", 0.0))))
        n = _image_node(nt, tx.load_image(game, normal, "raw"), (-700, 0), uv, "Roughness (blue)")
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (-350, 0)
        nt.links.new(n.outputs["Color"], sep.inputs["Color"])
        nt.links.new(sep.outputs[2], bsdf.inputs["Roughness"])

    if normal and "materials/default/default_normal" not in normal:
        img = tx.load_image(game, normal, "normal")
        n = _image_node(nt, img, (-700, -300), uv, "Normal")
        nm = nt.nodes.new("ShaderNodeNormalMap")
        nm.uv_map = UV0
        nm.location = (-350, -300)
        nt.links.new(n.outputs["Color"], nm.inputs["Color"])
        nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])

    if ints.get("F_SELF_ILLUM") and color_node is not None:
        _self_illum(nt, bsdf, color_node.outputs["Color"], floats, vec)
    add_ao(game, nt, tex.get("g_tAmbientOcclusion"), uv)
    return mat


def _character_surface(game, nt, bsdf, uv, tex, ints, floats, vec, normal, albedo):
    """Agents' arms, sleeves and gloves (csgo_character), packed as the game's shader reads them:
    g_tMetalness G = metalness, B = cloth; the normal map's blue channel = roughness. With F_CLOTH_SHADING the cloth
    part has no regular specular: a sheen lobe in its place, coloured g_flSheenTintColor * sqrt(albedo) *
    g_flSheenScale (Blender's sheen is the same kind of microfiber lobe)."""
    def math(op, loc, a=None, b=None):
        m = nt.nodes.new("ShaderNodeMath")
        m.operation = op
        m.location = loc
        for i, v in enumerate((a, b)):
            if isinstance(v, (int, float)):
                m.inputs[i].default_value = float(v)
            elif v is not None:
                nt.links.new(v, m.inputs[i])
        return m.outputs[0]

    rough = None
    if normal:
        img = tx.load_image(game, normal, "data")
        n = _image_node(nt, img, (-700, -600), uv, "Roughness")
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (-350, -600)
        nt.links.new(n.outputs["Color"], sep.inputs["Color"])
        rough = sep.outputs[2]
        nt.links.new(rough, bsdf.inputs["Roughness"])
    if ints.get("F_ANISOTROPIC_GLOSS") and tex.get("g_tAnisoGloss"):
        # skin, hair and shiny cloth: their roughness has its own texture, along (R) and across (G)
        n = _image_node(nt, tx.load_image(game, tex["g_tAnisoGloss"], "data"), (-700, -900), uv, "Gloss")
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (-350, -900)
        nt.links.new(n.outputs["Color"], sep.inputs["Color"])
        rough = math('MULTIPLY', (-60, -900), math('ADD', (-200, -900), sep.outputs[0], sep.outputs[1]), 0.5)
        nt.links.new(rough, bsdf.inputs["Roughness"])
    if not tex.get("g_tMetalness"):
        return
    img = tx.load_image(game, tex["g_tMetalness"], "data")
    n = _image_node(nt, img, (-700, 0), uv, "Metalness / Cloth")
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    sep.location = (-350, 0)
    nt.links.new(n.outputs["Color"], sep.inputs["Color"])
    metal = sep.outputs[1]
    nt.links.new(metal, bsdf.inputs["Metallic"])
    if not ints.get("F_CLOTH_SHADING"):
        return
    # cloth = B * (1 - metalness)
    cloth = math('MULTIPLY', (-180, -60), sep.outputs[2], math('SUBTRACT', (-260, -120), 1.0, metal))
    nt.links.new(cloth, bsdf.inputs["Sheen Weight"])
    # the cloth part loses its regular specular (0.5 = the usual 4% reflectance)
    nt.links.new(_mul_add(nt, cloth, -0.5, 0.5, (-100, -140)), bsdf.inputs["Specular IOR Level"])
    if rough is not None:
        nt.links.new(rough, bsdf.inputs["Sheen Roughness"])
    tint = _linear(vec.get("g_flSheenTintColor") or [1.0, 1.0, 1.0])
    scale = float(floats.get("g_flSheenScale", 1.0))
    color = [min(max(t * scale, 0.0), 4.0) for t in tint] + [1.0]
    if albedo is None:
        bsdf.inputs["Sheen Tint"].default_value = [min(c * 0.5, 1.0) for c in color[:3]] + [1.0]
        return
    gamma = nt.nodes.new("ShaderNodeGamma")         # sqrt(albedo)
    gamma.location = (-300, 160)
    gamma.inputs["Gamma"].default_value = 0.5
    nt.links.new(albedo, gamma.inputs["Color"])
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = 'RGBA'
    mix.blend_type = 'MULTIPLY'
    mix.clamp_result = True
    mix.location = (-150, 160)
    mix.inputs[0].default_value = 1.0
    nt.links.new(gamma.outputs[0], mix.inputs[6])
    mix.inputs[7].default_value = color
    nt.links.new(mix.outputs[2], bsdf.inputs["Sheen Tint"])


def _mul_add(nt, value, mul, add, loc):
    m = nt.nodes.new("ShaderNodeMath")
    m.operation = 'MULTIPLY_ADD'
    m.location = loc
    nt.links.new(value, m.inputs[0])
    m.inputs[1].default_value = mul
    m.inputs[2].default_value = add
    return m.outputs[0]


def _additive(game, mat, nt, bsdf, vmat_path, color_path, uv):
    """An unlit material the game adds to what is behind it: the Zeus' charge meter. Its texture has a column per
    charge and a row per segment (alpha: lit or not); the material's expressions pick the column, here a full charge."""
    from . import composite as cp
    from . import vfx_expr
    params = cp.material_params(game, vmat_path) or {}
    full = {vfx_expr.name_hash(n): (1.0, 0.0, 0.0, 0.0) for n in ("$ent_ammo", "$taser_charge")}
    params.update(vfx_expr.dynamic_params(cp.read_kv3(game, vmat_path) or {}, params, 0.0, full))
    off, tint = params.get("g_vTexCoordOffset") or [0.0, 0.0], params.get("g_vColorTint") or [1.0, 1.0, 1.0]
    out = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial")
    nt.nodes.remove(bsdf)
    move = nt.nodes.new("ShaderNodeVectorMath")
    move.operation = 'ADD'
    move.location = (-900, 300)
    move.inputs[1].default_value = (off[0], -off[1], 0.0)
    nt.links.new(uv, move.inputs[0])
    col = _image_node(nt, tx.load_image(game, color_path, "rgba"), (-700, 300), move.outputs[0], "Color", 'EXTEND')
    col.interpolation = 'Closest'
    em = nt.nodes.new("ShaderNodeEmission")
    em.location = (0, 200)
    tinted = nt.nodes.new("ShaderNodeVectorMath")
    tinted.operation = 'MULTIPLY'
    tinted.location = (-300, 300)
    tinted.inputs[1].default_value = _linear(tint)
    clear = nt.nodes.new("ShaderNodeBsdfTransparent")
    clear.location = (0, 0)
    add = nt.nodes.new("ShaderNodeAddShader")
    add.location = (300, 100)
    nt.links.new(col.outputs["Color"], tinted.inputs[0])
    nt.links.new(tinted.outputs[0], em.inputs["Color"])
    nt.links.new(col.outputs["Alpha"], em.inputs["Strength"])
    nt.links.new(em.outputs[0], add.inputs[0])
    nt.links.new(clear.outputs[0], add.inputs[1])
    nt.links.new(add.outputs[0], out.inputs["Surface"])
    _set_blend(mat, 'BLEND')
    return mat


def build_flame(game, vmat_path, name="Lighter Flame"):
    """A flame the game adds to what is behind it (csgo_vertexlitgeneric, additive)."""
    mat, nt, bsdf = _new_material(name)
    mat["cs2_source"] = vmat_path
    vm = read_vmat(game, vmat_path) or {"textures": {}, "floats": {}, "vectors": {}}
    out = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial")
    nt.nodes.remove(bsdf)
    color = vm["textures"].get("g_tColor")
    if not color:
        return mat
    col = _image_node(nt, tx.load_image(game, color, "rgba"), (-700, 300), _uv(nt).outputs["UV"], "Color", 'EXTEND')
    # the game's strength: 2 ^ brightness * opacity
    strength = 2.0 ** float(vm["floats"].get("g_flSelfIllumBrightness", 7.0)) * float(vm["floats"].get("g_flOpacityScale", 0.025))
    glow = nt.nodes.new("ShaderNodeMath")
    glow.operation = 'MULTIPLY'
    glow.name = glow.label = "Flame Strength"
    glow.location = (-300, 100)
    glow.inputs[1].default_value = strength
    nt.links.new(col.outputs["Alpha"], glow.inputs[0])
    em = nt.nodes.new("ShaderNodeEmission")
    em.location = (0, 200)
    tinted = nt.nodes.new("ShaderNodeVectorMath")
    tinted.operation = 'MULTIPLY'
    tinted.location = (-300, 300)
    tinted.inputs[1].default_value = _linear(vm["vectors"].get("g_vSelfIllumTint") or [1.0, 1.0, 1.0])
    nt.links.new(col.outputs["Color"], tinted.inputs[0])
    nt.links.new(tinted.outputs[0], em.inputs["Color"])
    nt.links.new(glow.outputs[0], em.inputs["Strength"])
    clear = nt.nodes.new("ShaderNodeBsdfTransparent")
    clear.location = (0, 0)
    add = nt.nodes.new("ShaderNodeAddShader")
    add.location = (300, 100)
    nt.links.new(em.outputs[0], add.inputs[0])
    nt.links.new(clear.outputs[0], add.inputs[1])
    nt.links.new(add.outputs[0], out.inputs["Surface"])
    _set_blend(mat, 'BLEND')
    return mat


def _self_illum(nt, bsdf, color_out, floats, vec):
    tint = vec.get("g_vSelfIllumTint") or [1, 1, 1, 0]
    mask = (vec.get("TextureSelfIllumMask") or [1, 1, 1, 0])[0]
    strength = 2.0 ** float(floats.get("g_flSelfIllumBrightness", 1.0)) * float(floats.get("g_flSelfIllumScale", 1.0)) * mask
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = 'RGBA'
    mix.blend_type = 'MULTIPLY'
    mix.location = (-50, -500)
    mix.inputs[0].default_value = 1.0
    nt.links.new(color_out, mix.inputs[6])
    mix.inputs[7].default_value = _linear(tint) + (1.0,)
    key = "Emission Color" if "Emission Color" in bsdf.inputs else "Emission"
    nt.links.new(mix.outputs[2], bsdf.inputs[key])
    bsdf.inputs["Emission Strength"].default_value = strength


# ---------------------------------------------------------------------- StatTrak display

DIGIT_CELL = 0.0625          # the digit atlas is a 16 x 8 grid of 32 px cells (512 px)
DIGIT_SLOTS = 6
GROUP_NAME = "CS2 StatTrak Digits"


def digits_group():
    """Node group: display UV + Kills -> atlas UV.

    The display's UV U is slot + offset: slot 1..6 from the most to the least significant digit, offset
    = the slot's default atlas cell ((slot - 1) * 1/16). V sits in the atlas' top row (shifted by -1 in
    the file). Atlas row 0: cell 0 a dimmed 0 (leading zeros), cells 1..10 the digits 0..9."""
    ng = bpy.data.node_groups.get(GROUP_NAME)
    if ng is not None and ng.get("cs2_version") == 1:
        return ng
    if ng is None:
        ng = bpy.data.node_groups.new(GROUP_NAME, "ShaderNodeTree")
    ng.nodes.clear()
    try:
        ng.interface.clear()
        ng.interface.new_socket("UV", in_out='INPUT', socket_type='NodeSocketVector')
        s = ng.interface.new_socket("Kills", in_out='INPUT', socket_type='NodeSocketFloat')
        s.min_value, s.max_value = 0.0, 999999.0
        ng.interface.new_socket("Vector", in_out='OUTPUT', socket_type='NodeSocketVector')
    except AttributeError:   # Blender < 4.0
        ng.inputs.new('NodeSocketVector', "UV")
        ng.inputs.new('NodeSocketFloat', "Kills")
        ng.outputs.new('NodeSocketVector', "Vector")
    ng["cs2_version"] = 1
    N, L = ng.nodes, ng.links
    gin = N.new("NodeGroupInput")
    gin.location = (-1400, 0)
    gout = N.new("NodeGroupOutput")
    gout.location = (900, 0)

    def math(op, a, b=None, loc=(0, 0)):
        n = N.new("ShaderNodeMath")
        n.operation = op
        n.location = loc
        for i, v in enumerate((a, b)):
            if v is None:
                continue
            if isinstance(v, (int, float)):
                n.inputs[i].default_value = float(v)
            else:
                L.new(v, n.inputs[i])
        return n.outputs[0]

    sep = N.new("ShaderNodeSeparateXYZ")
    sep.location = (-1200, 100)
    L.new(gin.outputs["UV"], sep.inputs[0])
    u, v = sep.outputs[0], sep.outputs[1]
    kills = math('FLOOR', math('MAXIMUM', gin.outputs["Kills"], 0.0, (-1200, -250)), None, (-1000, -250))

    slot = math('FLOOR', u, None, (-1000, 150))                                          # 1..6
    offset = math('MULTIPLY', math('SUBTRACT', slot, 1.0, (-800, 250)), DIGIT_CELL, (-600, 250))
    frac = math('SUBTRACT', math('SUBTRACT', u, slot, (-800, 150)), offset, (-400, 200))  # 0..1 cell
    place = math('POWER', 10.0, math('SUBTRACT', float(DIGIT_SLOTS), slot, (-800, 0)), (-600, 0))
    q = math('FLOOR', math('DIVIDE', kills, place, (-400, -50)), None, (-200, -50))
    digit = math('FLOORED_MODULO', q, 10.0, (0, -50))
    leading = math('MULTIPLY', math('LESS_THAN', q, 1.0, (0, -200)),
                   math('LESS_THAN', slot, DIGIT_SLOTS - 0.5, (0, -350)), (200, -250))
    cell = math('MULTIPLY', math('ADD', digit, 1.0, (200, -50)),
                math('SUBTRACT', 1.0, leading, (400, -250)), (400, -50))
    new_u = math('ADD', frac, math('MULTIPLY', cell, DIGIT_CELL, (550, -50)), (700, 100))
    new_v = math('ADD', math('SUBTRACT', v, math('CEIL', v, None, (-200, 400)), (0, 400)), 1.0, (200, 400))
    comb = N.new("ShaderNodeCombineXYZ")
    comb.location = (800, 200)
    L.new(new_u, comb.inputs[0])
    L.new(new_v, comb.inputs[1])
    L.new(comb.outputs[0], gout.inputs[0])
    return ng


def build_stattrak_display(game, vmat_path, kills, name="StatTrak Display"):
    mat, nt, bsdf = _new_material(name)
    mat["cs2_source"] = vmat_path
    vm = read_vmat(game, vmat_path) or {"textures": {}, "ints": {}, "floats": {}, "vectors": {}}
    tex, ints, floats, vec = vm["textures"], vm["ints"], vm["floats"], vm["vectors"]
    _weapon_reflection(vm, bsdf)
    alpha_test = bool(ints.get("F_ALPHA_TEST"))          # knives: digits scratched into the blade
    uv = _uv(nt, (-1100, 200))
    grp = nt.nodes.new("ShaderNodeGroup")
    grp.node_tree = digits_group()
    grp.location = (-850, 200)
    grp.label = "StatTrak Digits"
    grp.name = "StatTrak Digits"
    nt.links.new(uv.outputs["UV"], grp.inputs["UV"])
    grp.inputs["Kills"].default_value = float(kills)
    atlas = tex.get("g_tColor")
    if atlas:
        img = tx.load_image(game, atlas, "rgba" if alpha_test else "color")
        n = _image_node(nt, img, (-550, 200), grp.outputs[0], "Digits", extension='EXTEND')
        nt.links.new(n.outputs["Color"], bsdf.inputs["Base Color"])
        if alpha_test:
            cut = nt.nodes.new("ShaderNodeMath")
            cut.operation = 'GREATER_THAN'
            cut.location = (-250, 50)
            cut.inputs[1].default_value = float(floats.get("g_flAlphaTestReference", 0.5))
            nt.links.new(n.outputs["Alpha"], cut.inputs[0])
            nt.links.new(cut.outputs[0], bsdf.inputs["Alpha"])
            _set_blend(mat, 'CLIP')
        if ints.get("F_SELF_ILLUM"):
            _self_illum(nt, bsdf, n.outputs["Color"], floats, vec)
    normal = tex.get("g_tNormal")
    if normal and "materials/default/default_normal" not in normal:
        img = tx.load_image(game, normal, "normal")
        n = _image_node(nt, img, (-550, -150), grp.outputs[0], "Digits Normal", extension='EXTEND')
        nm = nt.nodes.new("ShaderNodeNormalMap")
        nm.uv_map = UV0
        nm.location = (-250, -200)
        nt.links.new(n.outputs["Color"], nm.inputs["Color"])
        nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    bsdf.inputs["Roughness"].default_value = (vec.get("TextureRoughness1") or [0.157])[0]
    bsdf.inputs["Metallic"].default_value = (vec.get("TextureMetalness1") or [0.0])[0]
    mat["cs2_stattrak"] = True
    return mat


def set_kills(mat, kills):
    n = mat.node_tree.nodes.get("StatTrak Digits") if mat and mat.node_tree else None
    if n is not None:
        n.inputs["Kills"].default_value = float(kills)


# ---------------------------------------------------------------------- name tag

TEXT_NODE = "Name Tag Text"


def build_nametag(game, vmat_path, text_img, name="Name Tag"):
    """The name tag's own material with the text blended over its color texture."""
    from . import nametag_text as nt_text
    mat = build(game, vmat_path, name, prefer_substrate=False)
    nt = mat.node_tree
    bsdf = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeBsdfPrincipled")
    link = next((l for l in nt.links if l.to_node == bsdf and l.to_socket.name == "Base Color"), None)
    if link is None:
        return mat
    base_out = link.from_socket
    uv = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap").outputs["UV"]
    t = _image_node(nt, text_img, (-700, 650), uv, TEXT_NODE)
    t.name = TEXT_NODE
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = 'RGBA'
    mix.location = (-250, 500)
    nt.links.new(t.outputs["Color"], mix.inputs[0])
    nt.links.new(base_out, mix.inputs[6])
    c = [((v / 255.0) ** 2.2) for v in nt_text.COLOR]      # sRGB 241 -> linear
    mix.inputs[7].default_value = (c[0], c[1], c[2], 1.0)
    nt.links.new(mix.outputs[2], bsdf.inputs["Base Color"])
    mat["cs2_nametag"] = True
    return mat


def set_nametag_text(mat, text):
    """Redraw the text of a name tag material (a new mask image replaces the old one)."""
    from . import nametag_text as nt_text
    n = mat.node_tree.nodes.get(TEXT_NODE) if mat and mat.node_tree else None
    if n is None:
        return False
    old = n.image
    n.image = nt_text.mask_image(text, old.name if old is not None else "Name Tag Text")
    if old is not None and old.users == 0:
        bpy.data.images.remove(old)
    return True
