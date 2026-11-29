"""Charm materials: csgo_weapon with the charm features, and csgo_simple_liquid (liquid inside a glass charm).

csgo_weapon, as charms use it (decompiled from the game's Vulkan shader):
  colour    = g_tColor, multiplied by g_vColorTint where the tint mask (g_tTintMask R) is set
  detail    = g_tDetail on its own UVs (g_vDetailTexCoordScale / Offset / Rotation), multiplied in (or mixed in
              with F_DETAIL_TEXTURE 1) by g_fDetailBlendFactor, optionally limited to the tint mask
  adjust    = (F_ENABLE_ADJUSTMENTS) contrast around 0.5, brightness, hue rotation that keeps saturation,
              saturation; limited to the tint mask; texture roughness gets its own contrast / brightness
  roughness = g_tMetalness R, metalness = g_tMetalness G remapped by g_vMetalnessRemapRange, effect mask = B
  effects   = pearlescence / glitter / iridescence through the "CS2 Weapon Surface" group (as for skins)
Many values come from the pattern: material expressions read $KeychainSeed (pattern / 100000), see
vfx_expr. Changing the pattern only re-evaluates them and sets the node values (apply_values).

csgo_simple_liquid draws a liquid level inside the glass without any liquid geometry: per pixel, the height
above the liquid centre (g_flLiquidCenterOffset on the charm's bone) is compared with a level that depends on
how the charm is tilted (g_vLiquidLevel{Upwards,Sidewards,Downwards}MinMidMax mixed by the bone's up axis
against world up). Front, back (seen from above) and water line are combined into the liquid amount, which
tints the glass with g_vLiquidColor (hue shifted). Bubbles and the animated wobble are left out.
"""

import math

import bpy
from mathutils import Matrix

from . import composite as cp
from . import materials as mats
from . import nodemath as nm
from . import nodes_build as nb
from . import skin
from . import skin_nodes as sn
from . import textures as tx
from . import vfx_expr

UV0 = "TEXCOORD_0"
COLOR_GROUP = "CS2 Charm Color"
COLOR_VERSION = 1
LIQUID_GROUP = "CS2 Charm Liquid"
LIQUID_VERSION = 3
COLOR_NODE = "Charm Color"
LIQUID_NODE = "Charm Liquid"
INCH = 0.0254
# a vector render attribute the lighter charm reads for its slosh (its .z is 1 when hanging still)
_SLOSH_ATTRIBUTE = 0x4B002DCA


def _isdefault(path, what):
    return not isinstance(path, str) or not path or ("materials/default/" + what) in path


def _f(p, name, default=0.0):
    v = p.get(name, default)
    if isinstance(v, (list, tuple)):
        v = v[0] if v else default
    try:
        return float(v)
    except (TypeError, ValueError):
        return default


def _v(p, name, default=(0.0, 0.0, 0.0, 0.0)):
    v = p.get(name)
    if not isinstance(v, (list, tuple)):
        return tuple(default)
    v = [float(c) for c in v] + [0.0] * 4
    return tuple(v[:4])


def _lin(c):
    """sRGB-encoded colour parameter -> linear (the shader's SrgbGammaToLinear)."""
    return tuple(x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c)


def params(game, vmat_path, seed01):
    """(shader name, {param: value}) with the pattern's dynamic values applied."""
    kv = cp.read_kv3(game, vmat_path) or {}
    p = cp.material_params(game, vmat_path) or {}
    attrs = {_SLOSH_ATTRIBUTE: (0.0, 0.0, 1.0, 0.0)}
    p.update(vfx_expr.dynamic_params(kv, p, seed01, attrs))
    return str(kv.get("m_shaderName") or ""), p


# ---------------------------------------------------------------------- node groups

def _hue_rotate(F, c, degrees):
    """Rotate colour c about the grey axis by `degrees`, keeping its saturation (csgo_weapon's hue shift)."""
    x, y, z = F.sep(c)
    mx = F.max3(c)
    mn = F.min(x, F.min(y, z))
    sat = F.div(F.sub(mx, mn), mx)
    r = F.mul(degrees, math.pi / 180.0)
    ch, sh = F.cos(r), F.sin(r)
    a = 0.57735002040863037
    cross = F.vec3(F.mul(F.sub(z, y), a), F.mul(F.sub(x, z), a), F.mul(F.sub(y, x), a))
    k = F.mul((a, a, a), F.mul(F.add(F.add(x, y), z), a))
    rot = F.add(F.add(F.mul(c, ch), F.mul(cross, sh)), F.mul(k, F.sub(1.0, ch)))
    return F.mix(F.lum(c), rot, F.pow(sat, 0.125))


def _new_group(name, version):
    g = bpy.data.node_groups.get(name)
    if g is not None and g.get("cs2_version") == version:
        return g, False
    if g is None:
        g = bpy.data.node_groups.new(name, 'ShaderNodeTree')
    g.nodes.clear()
    g.interface.clear()
    g["cs2_version"] = version
    return g, True


def color_group():
    g, fresh = _new_group(COLOR_GROUP, COLOR_VERSION)
    if not fresh:
        return g
    S = sn._socket
    S(g, "Color", 'INPUT', 'NodeSocketColor', (0.5, 0.5, 0.5, 1.0))
    S(g, "Tint", 'INPUT', 'NodeSocketColor', (1.0, 1.0, 1.0, 1.0))
    S(g, "Tint Mask", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 1.0)
    S(g, "Detail", 'INPUT', 'NodeSocketColor', (1.0, 1.0, 1.0, 1.0))
    S(g, "Detail Factor", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    S(g, "Detail By Tint Mask", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    S(g, "Detail Replaces", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    S(g, "Adjust", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    S(g, "Contrast", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 10.0)
    S(g, "Brightness", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 10.0)
    S(g, "Hue Shift", 'INPUT', 'NodeSocketFloat', 0.0, -720.0, 720.0)
    S(g, "Saturation", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 10.0)
    S(g, "Roughness", 'INPUT', 'NodeSocketFloat', 0.5, 0.0, 1.0)
    S(g, "Roughness Contrast", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 10.0)
    S(g, "Roughness Brightness", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 10.0)
    S(g, "Roughness By Tint Mask", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    S(g, "Color", 'OUTPUT', 'NodeSocketColor')
    S(g, "Roughness", 'OUTPUT', 'NodeSocketFloat')
    gin = g.nodes.new('NodeGroupInput')
    gout = g.nodes.new('NodeGroupOutput')
    F = nm.NodeMath(g)
    I = lambda name, k='f': F.wrap(gin.outputs[name], k)
    col, tm = I("Color", 'v'), I("Tint Mask")
    c0 = F.mix(col, F.mul(col, I("Tint", 'v')), tm)
    det = I("Detail", 'v')
    df = F.mul(I("Detail Factor"), F.mix(1.0, tm, I("Detail By Tint Mask")))
    c1 = F.mix(c0, F.mix(F.mul(c0, det), det, I("Detail Replaces")), df)
    c2 = F.sat(F.mul(F.mix((0.5, 0.5, 0.5), c1, I("Contrast")), I("Brightness")))
    c3 = _hue_rotate(F, c2, I("Hue Shift"))
    c4 = F.sat(F.mix(F.lum(c3), c3, I("Saturation")))
    out = F.mix(c1, F.mix(c1, c4, tm), I("Adjust"))
    r = I("Roughness")
    rt = F.mix(1.0, tm, I("Roughness By Tint Mask"))
    rc = F.mix(1.0, I("Roughness Contrast"), rt)
    rb = F.mix(1.0, I("Roughness Brightness"), rt)
    r2 = F.sat(F.mul(F.add(F.mul(F.sub(r, 0.5), rc), 0.5), rb))
    F.feed(gout.inputs["Color"], out)
    F.feed(gout.inputs["Roughness"], F.mix(r, r2, I("Adjust")))
    nb.auto_layout(g)
    return g


_WAVES = (   # (direction, time rate, weight, scaled by agitation) of the summed exp(sin) waves
    ((-1.24211, 1.142074), 0.034, 0.125, True), ((2.8211, 2.920740), 0.044, 1.0 / 3.0, False),
    ((-3.24211, -3.642074), 0.024, 1.0 / 9.0, True), ((3.74211, -3.642074), 0.029, 1.0 / 9.0, True))
_RIPPLES = (  # (direction, time rate, strength) of the finer ripples multiplied on top
    ((-8.74211, 13.642074), 0.104, 0.14), ((13.74211, 14.642074), -0.104, 0.13),
    ((-23.74211, -13.642074), 0.104, 0.10), ((31.74211, -20.642075), -0.104, 0.08))


def _wobble(F, W, U, tilt, nz, fres, a5, I):
    """The liquid surface's wobble (inches), as csgo_simple_liquid computes it: a sum of exp(sin) waves over
    the surface plane, times finer ripples, growing with the agitation. The game measures the plane in view
    space; here two world directions across `U` are used. Returns the level offset incl. the agitation sag."""
    e1 = F.normalize(F._vmath('CROSS_PRODUCT', U, (1.0, 0.0, 0.0)))
    e2 = F._vmath('CROSS_PRODUCT', U, e1)
    px, py = F.div(F.dot(W, e1), INCH), F.div(F.dot(W, e2), INCH)
    T = F.mul(F.mul(I("Time"), 3.0), F.floor(F.mul(I("Wobble Speed"), 200.0)))
    upright = F.mix(0.5, 1.0, F.abs(tilt))
    L = F.mul(F.mul(I("Wobble Wavelength"), upright), F.mix(0.2, 0.6, a5))

    def phase(k, rate):
        return F.add(F.mul(F.add(F.mul(px, k[0]), F.mul(py, k[1])), L), F.mul(T, rate))
    total = 0.0
    for k, rate, wgt, agit in _WAVES:
        w = F.mul(F._math('EXPONENT', F.sub(F.sin(phase(k, rate)), 1.0)), wgt)
        total = F.add(total, F.mul(w, a5) if agit else w)
    side = F.sub(1.0, nz)
    for k, rate, strength in _RIPPLES:
        total = F.mul(total, F._math('EXPONENT', F.mul(F.mul(F.sin(phase(k, rate)), side), strength)))
    amp = F.mul(F.mul(F.mul(F.mul(I("Wobble Scale"), F.mul(a5, a5)), upright), 15.0), F.sub(1.5, fres))
    return F.sub(F.mul(total, amp), F.mul(a5, 0.25))


def liquid_group():
    g, fresh = _new_group(LIQUID_GROUP, LIQUID_VERSION)
    if not fresh:
        return g
    S = sn._socket
    S(g, "Color", 'INPUT', 'NodeSocketColor', (1.0, 1.0, 1.0, 1.0))
    S(g, "Normal", 'INPUT', 'NodeSocketVector').hide_value = True
    S(g, "Normal Blue", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 1.0)
    S(g, "Mask", 'INPUT', 'NodeSocketFloat', 1.0, 0.0, 1.0)
    S(g, "Offset World", 'INPUT', 'NodeSocketVector').hide_value = True
    S(g, "Offset Model", 'INPUT', 'NodeSocketVector').hide_value = True
    S(g, "Bone Up", 'INPUT', 'NodeSocketVector', (0.0, 0.0, 1.0))
    S(g, "Up", 'INPUT', 'NodeSocketVector', (0.0, 0.0, 1.0))
    S(g, "Time", 'INPUT', 'NodeSocketFloat', 0.0)
    for name, d in (("Mask Minimum", 0.0), ("Mask Maximum", 1.0), ("Glass Thickness", 0.2), ("Level Height", 0.5),
                    ("Surface Tension", 0.05), ("Agitation", 0.0), ("Sharpness", 100.0), ("Water Line", 1.0),
                    ("Back Offset", 2.0), ("Back Cylinder Or Sphere", 1.0), ("Back Fade", 0.0),
                    ("Liquid Brightness", 2.0), ("Hue Shift", 0.0), ("Inner Glow", 0.0), ("Brighten Empty Area", 1.0),
                    ("Liquid Roughness", 0.2), ("Wobble Speed", 0.3), ("Wobble Scale", 0.02),
                    ("Wobble Wavelength", 6.0)):
        S(g, name, 'INPUT', 'NodeSocketFloat', d)
    for name in ("Level Upwards", "Level Sidewards", "Level Downwards"):
        S(g, name, 'INPUT', 'NodeSocketVector', (0.0, 0.0, 0.0))
    S(g, "Liquid Color", 'INPUT', 'NodeSocketColor', (0.8, 0.1, 0.2, 1.0))
    S(g, "Glass", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    S(g, "Liquid See-Through", 'INPUT', 'NodeSocketFloat', 0.6, 0.0, 1.0)
    S(g, "Color", 'OUTPUT', 'NodeSocketColor')
    S(g, "Liquid", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Roughness", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Transmission", 'OUTPUT', 'NodeSocketFloat')
    S(g, "IOR", 'OUTPUT', 'NodeSocketFloat')
    gin = g.nodes.new('NodeGroupInput')
    gout = g.nodes.new('NodeGroupOutput')
    geo = g.nodes.new('ShaderNodeNewGeometry')
    F = nm.NodeMath(g)
    I = lambda name, k='f': F.wrap(gin.outputs[name], k)
    V = F.wrap(geo.outputs["Incoming"], 'v')                       # towards the viewer
    N = F.normalize(I("Normal", 'v'))
    fres = F.sat(F.sub(1.0, F.dot(V, N)))
    m = F.sat(F.mul(F.sub(I("Mask"), I("Mask Minimum")), F.div(1.0, F.add(I("Mask Maximum"), 0.001))))
    glass = F.sat(F.mul(F.sub(fres, I("Glass Thickness")), 2.0))
    base = F.mul(I("Color", 'v'), F.mix(1.0, 0.2, F.mul(glass, m)))
    # "up" for the liquid: world up, leaning against the charm's acceleration when it swings (slosh)
    U = F.normalize(I("Up", 'v'))
    # liquid level (inches above the liquid centre) for the current tilt of the charm against that up
    t = F.dot(F.normalize(I("Bone Up", 'v')), U)
    lv = F.mix(F.mix(I("Level Downwards", 'v'), I("Level Sidewards", 'v'), F.sat(F.add(t, 1.0))),
               I("Level Upwards", 'v'), F.sat(t))
    lx, ly, lz = F.sep(lv)
    h = I("Level Height")
    level = F.mix(F.mix(lx, ly, F.sat(F.mul(h, 2.0))), lz, F.sat(F.mul(F.sub(h, 0.5), 2.0)))
    nz = F.abs(F.dot(N, U))
    tension = F.mul(F.add(F.mul(fres, F.mix(0.25, 1.0, nz)), F.mul(F.pow(fres, 5.0), 0.8)),
                    I("Surface Tension"))
    ag = I("Agitation")
    a5 = F.add(F.mul(ag, ag), 0.01)
    vz = F.dot(V, U)
    W = I("Offset World", 'v')
    level2 = F.sub(F.add(level, _wobble(F, W, U, t, nz, fres, a5, I)), F.mul(F.abs(vz), 0.05))
    sharp = F.mul(F.mul(I("Sharpness"), m), F.mix(1.0, 0.2, F.pow(I("Normal Blue"), 1.5)))
    height = F.div(F.dot(W, U), INCH)
    d = F.sub(height, F.add(level2, tension))
    f1 = F.mul(F.sub(1.0, fres), F.sub(1.0, fres))
    waterline = F.mul(F.mul(F.sub(1.0, F.sat(F.mul(F.mul(F.abs(F.sub(d, 0.05)), f1), sharp))), f1), I("Water Line"))
    front = F.sub(1.0, F.sat(F.mul(F.mul(d, sharp), 0.25)))
    mx, my, mz = F.sep(I("Offset Model", 'v'))
    radius = F.div(F.length(F.vec3(mx, my, F.mul(mz, I("Back Cylinder Or Sphere")))), INCH)
    back_off = F.mul(F.mul(F.mul(F.mul(1.5, I("Back Offset")), F.pow(F.sat(vz), 2.0)), F.sub(1.0, fres)), radius)
    back = F.mul(F.sub(1.0, F.sat(F.mul(F.mul(F.sub(d, back_off), sharp), 0.125))),
                 F.sub(1.0, F.sat(F.mul(F.mul(F.sat(F.div(d, back_off)), I("Back Fade")), 0.5))))
    cover = F.sat(F.add(F.add(waterline, front), back))
    liquid = F.sat(F.mul(cover, m))
    lc = F.mul(F.mul(I("Liquid Color", 'v'), I("Liquid Brightness")), F.sat(F.sub(1.0, waterline)))
    lc = _hue_rotate(F, lc, I("Hue Shift"))
    col = F.mul(base, F.mix((1.0, 1.0, 1.0), lc, liquid))
    glow = F.div(F.mul(F.mul(F.mul(lc, I("Liquid Brightness")), F.pow(F.sub(1.0, fres), 3.0)), liquid),
                 F.add(1.0, F.max(F.sub(level2, height), 0.0)))
    col = F.add(col, F.mul(glow, I("Inner Glow")))
    col = F.mul(col, F.add(1.0, F.mul(F.mul(I("Brighten Empty Area"), m), F.sat(F.sub(1.0, cover)))))
    F.feed(gout.inputs["Color"], col)
    F.feed(gout.inputs["Liquid"], liquid)
    F.feed(gout.inputs["Roughness"], F.mix(0.08, I("Liquid Roughness"), liquid))
    # glass charms (F_OPAQUE_REFRACT): the game fakes refraction; here the glass is really see-through, the
    # liquid partly (tinted by its colour), both only inside the liquid mask
    F.feed(gout.inputs["Transmission"], F.mul(F.mul(I("Glass"), m), F.mix(1.0, I("Liquid See-Through"), liquid)))
    F.feed(gout.inputs["IOR"], F.mix(1.45, 1.33, liquid))
    nb.auto_layout(g)
    return g


# ---------------------------------------------------------------------- material helpers

def _image(nt, game, path, kind, loc, label, vector=None, interpolation=None):
    try:
        img = tx.load_image(game, path, kind)
    except Exception as e:
        print("CS2 charm: texture not loaded:", path, e)
        return None
    n = nt.nodes.new("ShaderNodeTexImage")
    n.image = img
    n.label = label
    n.location = loc
    if interpolation:
        n.interpolation = interpolation
    if vector is not None:
        nt.links.new(vector, n.inputs["Vector"])
    return n


def _new_material(name):
    mat = bpy.data.materials.new(name)
    try:
        mat.use_nodes = True
    except AttributeError:
        pass
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (900, 0)
    uv = nt.nodes.new("ShaderNodeUVMap")
    uv.uv_map = UV0
    uv.location = (-1200, 0)
    return mat, nt, out, uv


def is_charm_shader(shader):
    return shader.startswith("csgo_weapon") or shader.startswith("csgo_simple_liquid")


def build(game, vmat_path, seed01, name=None, arm=None):
    """A material for one charm .vmat (csgo_weapon or csgo_simple_liquid), or None for other shaders."""
    shader, p = params(game, vmat_path, seed01)
    if not is_charm_shader(shader) or p.get("F_STICKERS"):
        return None
    name = name or vmat_path.rsplit("/", 1)[-1].rsplit(".", 1)[0]
    if shader.startswith("csgo_simple_liquid"):
        mat = _build_liquid(game, p, name, arm)
        store_slosh(game, mat, vmat_path)
    else:
        mat = _build_weapon(game, p, name)
    mat["cs2_source"] = vmat_path
    mat["cs2_charm_vmat"] = vmat_path
    apply_values(mat, p)
    return mat


def update_pattern(game, mat, seed01):
    vmat = mat.get("cs2_charm_vmat")
    if vmat:
        apply_values(mat, params(game, vmat, seed01)[1])


# ---------------------------------------------------------------------- csgo_weapon

def _build_weapon(game, p, name):
    mat, nt, out, uv = _new_material(name)
    uvo = uv.outputs["UV"]
    col = _image(nt, game, p.get("g_tColor"), "color", (-800, 400), "Color", uvo)
    group = nt.nodes.new("ShaderNodeGroup")
    group.node_tree = color_group()
    group.name = group.label = COLOR_NODE
    group.location = (-300, 300)
    group.width = 220
    if col is not None:
        nt.links.new(col.outputs["Color"], group.inputs["Color"])
    if p.get("F_TINT_MASK") and not _isdefault(p.get("g_tTintMask"), ""):
        tm = _image(nt, game, p["g_tTintMask"], "raw", (-800, 120), "Tint Mask", uvo)
        if tm is not None:
            sep = nt.nodes.new("ShaderNodeSeparateColor")
            sep.location = (-520, 120)
            nt.links.new(tm.outputs["Color"], sep.inputs["Color"])
            nt.links.new(sep.outputs[0], group.inputs["Tint Mask"])
    if not _isdefault(p.get("g_tDetail"), "default_detail"):
        # detail UVs: Source's V points down; the rows come from the pattern-dependent scale/offset/rotation
        rows = []
        for i, label in enumerate(("Detail U", "Detail V")):
            dot = nt.nodes.new("ShaderNodeVectorMath")
            dot.operation = 'DOT_PRODUCT'
            dot.name = dot.label = label + " Row"
            dot.location = (-1000, -150 - 120 * i)
            nt.links.new(uvo, dot.inputs[0])
            add = nt.nodes.new("ShaderNodeMath")
            add.operation = 'ADD'
            add.name = add.label = label
            add.location = (-820, -150 - 120 * i)
            nt.links.new(dot.outputs["Value"], add.inputs[0])
            rows.append(add)
        comb = nt.nodes.new("ShaderNodeCombineXYZ")
        comb.location = (-660, -200)
        nt.links.new(rows[0].outputs[0], comb.inputs[0])
        nt.links.new(rows[1].outputs[0], comb.inputs[1])
        det = _image(nt, game, p["g_tDetail"], "color", (-500, -200), "Detail", comb.outputs[0])
        if det is not None:
            nt.links.new(det.outputs["Color"], group.inputs["Detail"])
    surf = nt.nodes.new("ShaderNodeGroup")
    surf.node_tree = sn.surface_group()
    surf.name = surf.label = skin.SURFACE_NODE
    surf.location = (400, 0)
    surf.width = 200
    nt.links.new(group.outputs["Color"], surf.inputs["Color"])
    nt.links.new(group.outputs["Roughness"], surf.inputs["Roughness"])
    metal = _image(nt, game, p.get("g_tMetalness"), "raw", (-800, -500), "Roughness / Metalness / Mask", uvo)
    if metal is not None:
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (-520, -500)
        nt.links.new(metal.outputs["Color"], sep.inputs["Color"])
        nt.links.new(sep.outputs[0], group.inputs["Roughness"])
        remap = nt.nodes.new("ShaderNodeMath")
        remap.operation = 'MULTIPLY_ADD'
        remap.name = remap.label = "Metalness Remap"
        remap.location = (-300, -500)
        nt.links.new(sep.outputs[1], remap.inputs[0])
        nt.links.new(remap.outputs[0], surf.inputs["Metallic"])
        nt.links.new(sep.outputs[2], surf.inputs["Pearlescence"])
    normal = p.get("g_tNormal")
    if not _isdefault(normal, "default_normal"):
        tn = _image(nt, game, normal, "normal", (-800, -800), "Normal", uvo)
        if tn is not None:
            nm_ = nt.nodes.new("ShaderNodeNormalMap")
            nm_.uv_map = UV0
            nm_.location = (-520, -800)
            nt.links.new(tn.outputs["Color"], nm_.inputs["Color"])
            nt.links.new(nm_.outputs["Normal"], surf.inputs["Normal"])
    if not surf.inputs["Normal"].is_linked:
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        geo.location = (100, -800)
        nt.links.new(geo.outputs["Normal"], surf.inputs["Normal"])
    if p.get("F_GLITTER") and not _isdefault(p.get("g_tGlitterNormal"), ""):
        sc = nt.nodes.new("ShaderNodeVectorMath")
        sc.operation = 'SCALE'
        sc.name = sc.label = "Glitter Tiling"
        sc.location = (-150, -1050)
        nt.links.new(uvo, sc.inputs[0])
        gl = _image(nt, game, p["g_tGlitterNormal"], "raw_a", (100, -1050), "Glitter Normal", sc.outputs[0], 'Closest')
        if gl is not None:
            nt.links.new(gl.outputs["Color"], surf.inputs["Glitter Normal"])
            nt.links.new(gl.outputs["Alpha"], surf.inputs["Glitter Alpha"])
    nt.links.new(surf.outputs["BSDF"], out.inputs["Surface"])
    ao = p.get("g_tAmbientOcclusion")
    mats.add_ao(game, nt, ao if isinstance(ao, str) else None, uvo)
    return mat


def _apply_weapon(nt, p):
    g = nt.nodes.get(COLOR_NODE)
    if g is not None:
        tint = _lin(_v(p, "g_vColorTint", (1.0, 1.0, 1.0, 1.0))[:3])
        g.inputs["Tint"].default_value = (tint[0], tint[1], tint[2], 1.0)
        g.inputs["Detail Factor"].default_value = _f(p, "g_fDetailBlendFactor", 1.0)
        g.inputs["Detail By Tint Mask"].default_value = 1.0 if _f(p, "g_bMaskDetailTextureByTintMask") else 0.0
        g.inputs["Detail Replaces"].default_value = 1.0 if int(_f(p, "F_DETAIL_TEXTURE")) == 1 else 0.0
        g.inputs["Adjust"].default_value = 1.0 if _f(p, "F_ENABLE_ADJUSTMENTS") else 0.0
        g.inputs["Contrast"].default_value = _f(p, "g_fContrast", 1.0)
        g.inputs["Brightness"].default_value = _f(p, "g_fBrightness", 1.0)
        g.inputs["Hue Shift"].default_value = _f(p, "g_fHueShift", 0.0)
        g.inputs["Saturation"].default_value = _f(p, "g_fSaturation", 1.0)
        g.inputs["Roughness Contrast"].default_value = _f(p, "g_fTextureRoughnessContrast", 1.0)
        g.inputs["Roughness Brightness"].default_value = _f(p, "g_fTextureRoughnessBrightness", 1.0)
        g.inputs["Roughness By Tint Mask"].default_value = 1.0 if _f(p, "g_bMaskRoughnessAdjustmentsByTintMask") else 0.0
    u, v = nt.nodes.get("Detail U Row"), nt.nodes.get("Detail V Row")
    if u is not None and v is not None:
        sx, sy = _v(p, "g_vDetailTexCoordScale", (1.0, 1.0, 0.0, 0.0))[:2]
        ox, oy = _v(p, "g_vDetailTexCoordOffset")[:2]
        r = math.radians(_f(p, "g_flDetailTexCoordRotation"))
        a, b, c, d = sx * math.cos(r), -sx * math.sin(r), sy * math.sin(r), sy * math.cos(r)
        # (s, t) = M (u, 1 - v) + offset; Blender reads (s, 1 - t)
        u.inputs[1].default_value = (a, -b, 0.0)
        nt.nodes["Detail U"].inputs[1].default_value = b + ox
        v.inputs[1].default_value = (-c, d, 0.0)
        nt.nodes["Detail V"].inputs[1].default_value = 1.0 - d - oy
    remap = nt.nodes.get("Metalness Remap")
    if remap is not None:
        lo, hi = _v(p, "g_vMetalnessRemapRange", (0.0, 1.0, 0.0, 0.0))[:2]
        remap.inputs[1].default_value = hi - lo
        remap.inputs[2].default_value = lo
    surf = nt.nodes.get(skin.SURFACE_NODE)
    if surf is not None:
        surf.inputs["Pearlescent Scale"].default_value = _f(p, "g_flPearlescentScale")
        irid = bool(_f(p, "F_IRIDESCENCE"))
        surf.inputs["Iridescent Strength"].default_value = _f(p, "g_flIridescentStrength") if irid else 0.0
        surf.inputs["Iridescent Scale"].default_value = _f(p, "g_flIridescentScale", 1.0)
        surf.inputs["Iridescent Hue Shift"].default_value = _f(p, "g_flIridescentHueShift")
        glitter = bool(_f(p, "F_GLITTER")) and nt.nodes.get("Glitter Tiling") is not None
        surf.inputs["Glitter Intensity"].default_value = _f(p, "g_fGlitterIntensity") if glitter else 0.0
        surf.inputs["Glitter Rainbow Spread"].default_value = _f(p, "g_fGlitterRainbowSpread", 0.0)
        surf.inputs["Glitter Rainbow Balance"].default_value = _f(p, "g_fGlitterRainbowBalance", 0.25)
    tiling = nt.nodes.get("Glitter Tiling")
    if tiling is not None:
        tiling.inputs["Scale"].default_value = 1.75 * _f(p, "g_fGlitterScale", 10.0) * _f(p, "g_flUvScale1", 1.0)


# ---------------------------------------------------------------------- csgo_simple_liquid

def liquid_empties(arm, center_model):
    """Two empties for the liquid: "Liquid Centre" rides on joint3 at the liquid centre with the charm's own
    axes, "Liquid Level" sits on it but keeps the world's axes. Their texture coordinates give the liquid
    shader each pixel's offset from the centre in model and in world axes. Shared by a charm's materials."""
    key = "cs2_liquid_center"
    found = arm.get(key)
    if found and bpy.data.objects.get(found) is not None:
        return bpy.data.objects[found], bpy.data.objects[arm["cs2_liquid_level"]]
    from . import importer
    base = arm.name.replace(" Armature", "")
    coll = arm.users_collection[0] if arm.users_collection else bpy.context.scene.collection
    bone_name = "joint3" if "joint3" in arm.data.bones else arm.data.bones[-1].name
    bone = arm.data.bones[bone_name]
    c = importer.to_blender(center_model)
    e1 = bpy.data.objects.new(base + " Liquid Centre", None)
    e1.empty_display_type = 'SPHERE'
    e1.empty_display_size = 0.003
    coll.objects.link(e1)
    e1.parent = arm
    e1.parent_type = 'BONE'
    e1.parent_bone = bone_name
    e1.matrix_parent_inverse = (bone.matrix_local @ Matrix.Translation((0.0, bone.length, 0.0))).inverted()
    e1.matrix_basis = Matrix.Translation(tuple(c))
    e1.hide_render = True
    e2 = bpy.data.objects.new(base + " Liquid Level", None)
    e2.empty_display_type = 'PLAIN_AXES'
    e2.empty_display_size = 0.004
    coll.objects.link(e2)
    con = e2.constraints.new('COPY_LOCATION')
    con.target = e1
    e2.hide_render = True
    e1.hide_viewport = e2.hide_viewport = False
    arm[key] = e1.name
    arm["cs2_liquid_level"] = e2.name
    return e1, e2


def _quat_driver(sock, center, expression):
    """Drive a socket value from the liquid centre's world rotation (quaternion w, x, y, z)."""
    fc = sock.driver_add("default_value")
    drv = fc.driver
    drv.type = 'SCRIPTED'
    for ch in ("W", "X", "Y", "Z"):
        var = drv.variables.new()
        var.name = ch.lower()
        var.type = 'TRANSFORMS'
        t = var.targets[0]
        t.id = center
        t.transform_type = 'ROT_' + ch
        t.rotation_mode = 'QUATERNION'
        t.transform_space = 'WORLD_SPACE'
    drv.expression = expression


def _bone_up(nt, center, loc):
    """The charm's up axis (its Z, turned with joint3) in world space, live from the liquid centre."""
    comb = nt.nodes.new("ShaderNodeCombineXYZ")
    comb.name = comb.label = "Liquid Bone Up"
    comb.location = loc
    for i, expr in enumerate(("2*(x*z + w*y)", "2*(y*z - w*x)", "1 - 2*(x*x + y*y)")):
        _quat_driver(comb.inputs[i], center, expr)
    return comb


def _time_node(nt, loc):
    """Seconds from the scene's frame (drives the wobble)."""
    n = nt.nodes.new("ShaderNodeValue")
    n.name = n.label = "Liquid Time"
    n.location = loc
    fps = bpy.context.scene.render.fps / max(bpy.context.scene.render.fps_base, 1e-6)
    fc = n.outputs[0].driver_add("default_value")
    fc.driver.type = 'SCRIPTED'
    fc.driver.expression = "frame / %g" % fps
    return n


SLOSH_PARAMS = ("g_flTestAgitation", "g_vTestGravityDir")


def store_slosh(game, mat, vmat_path):
    """Keep the material's slosh expressions (agitation, gravity from the charm's motion) on the material, so
    the physics step can run them every frame without reading game files."""
    kv = cp.read_kv3(game, vmat_path) or {}
    for dp in kv.get("m_dynamicParams") or []:
        if dp.get("m_name") in SLOSH_PARAMS:
            mat["cs2_expr_" + dp["m_name"]] = bytes(dp.get("m_value") or b"").hex()


def set_slosh(mat, up, seed01):
    """Lean the liquid against the charm's acceleration. up: the charm's felt "up" (world up when hanging still,
    tilted while it swings). The material's own expressions turn it into agitation and the liquid's gravity."""
    g = mat.node_tree.nodes.get(LIQUID_NODE) if mat.node_tree else None
    if g is None:
        return
    attrs = {vfx_expr.SEED_ATTRIBUTE: seed01, _SLOSH_ATTRIBUTE: (up[0], up[1], up[2], 0.0)}
    code = mat.get("cs2_expr_g_flTestAgitation")
    if code is not None:
        g.inputs["Agitation"].default_value = vfx_expr.evaluate(bytes.fromhex(code), {}, attrs)[0]
    code = mat.get("cs2_expr_g_vTestGravityDir")
    if code is not None:
        grav = vfx_expr.evaluate(bytes.fromhex(code), {}, attrs)
        g.inputs["Up"].default_value = (-grav[0], -grav[1], -grav[2])


def _build_liquid(game, p, name, arm):
    mat, nt, out, uv = _new_material(name)
    uvo = uv.outputs["UV"]
    group = nt.nodes.new("ShaderNodeGroup")
    group.node_tree = liquid_group()
    group.name = group.label = LIQUID_NODE
    group.location = (0, 200)
    group.width = 240
    col = _image(nt, game, p.get("g_tColorA") or p.get("g_tColor"), "srgb_a", (-800, 400), "Color", uvo)
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.location = (450, 200)
    if col is not None:
        nt.links.new(col.outputs["Color"], group.inputs["Color"])
        nt.links.new(col.outputs["Alpha"], bsdf.inputs["Metallic"])
    normal = p.get("g_tNormalA") or p.get("g_tNormal")
    nmap = None
    if not _isdefault(normal, "default_normal"):
        tn = _image(nt, game, normal, "normal", (-800, 0), "Normal", uvo)
        raw = _image(nt, game, normal, "raw", (-800, -250), "Normal (raw)", uvo)
        if tn is not None:
            nmap = nt.nodes.new("ShaderNodeNormalMap")
            nmap.uv_map = UV0
            nmap.location = (-520, 0)
            nt.links.new(tn.outputs["Color"], nmap.inputs["Color"])
            nt.links.new(nmap.outputs["Normal"], group.inputs["Normal"])
            nt.links.new(nmap.outputs["Normal"], bsdf.inputs["Normal"])
        if raw is not None:
            sep = nt.nodes.new("ShaderNodeSeparateColor")
            sep.location = (-520, -250)
            nt.links.new(raw.outputs["Color"], sep.inputs["Color"])
            nt.links.new(sep.outputs[2], group.inputs["Normal Blue"])
    if nmap is None:
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        geo.location = (-520, 0)
        nt.links.new(geo.outputs["Normal"], group.inputs["Normal"])
    mask = _image(nt, game, p.get("g_tLiquidMask"), "raw", (-800, -500), "Liquid Mask", uvo)
    if mask is not None:
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        sep.location = (-520, -500)
        nt.links.new(mask.outputs["Color"], sep.inputs["Color"])
        nt.links.new(sep.outputs[0], group.inputs["Mask"])
    if arm is not None:
        center, level = liquid_empties(arm, _v(p, "g_flLiquidCenterOffset")[:3])
        for obj, sock, y in ((level, "Offset World", -750), (center, "Offset Model", -900)):
            tc = nt.nodes.new("ShaderNodeTexCoord")
            tc.object = obj
            tc.location = (-520, y)
            nt.links.new(tc.outputs["Object"], group.inputs[sock])
        nt.links.new(_bone_up(nt, center, (-520, -1050)).outputs[0], group.inputs["Bone Up"])
    nt.links.new(_time_node(nt, (-520, -1200)).outputs[0], group.inputs["Time"])
    nt.links.new(group.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(group.outputs["Roughness"], bsdf.inputs["Roughness"])
    trans = bsdf.inputs.get("Transmission Weight") or bsdf.inputs.get("Transmission")
    if trans is not None:
        nt.links.new(group.outputs["Transmission"], trans)
        nt.links.new(group.outputs["IOR"], bsdf.inputs["IOR"])
    if p.get("F_OPAQUE_REFRACT"):
        # EEVEE: refraction through the glass needs raytraced refraction on the material
        for attr, val in (("use_raytrace_refraction", True), ("use_screen_refraction", True)):
            if hasattr(mat, attr):
                setattr(mat, attr, val)
    # the glass: a clear coat over the whole charm
    if "Coat Weight" in bsdf.inputs:
        bsdf.inputs["Coat Weight"].default_value = 0.6
        bsdf.inputs["Coat Roughness"].default_value = 0.03
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat


def _apply_liquid(nt, p):
    g = nt.nodes.get(LIQUID_NODE)
    if g is None:
        return
    vals = {
        "Mask Minimum": _f(p, "g_flMaskMinimum"), "Mask Maximum": _f(p, "g_flMaskMaximum", 1.0),
        "Glass Thickness": _f(p, "g_flFresnelGlassThickness", 0.2), "Level Height": _f(p, "g_flLiquidLevelHeight", 0.5),
        "Surface Tension": _f(p, "g_flSurfaceTension"), "Agitation": _f(p, "g_flTestAgitation"),
        "Sharpness": _f(p, "g_flLiquidSharpness", 100.0), "Water Line": _f(p, "g_flWaterLineStrength", 1.0),
        "Back Offset": _f(p, "g_flLiquidBackOffset"), "Back Cylinder Or Sphere": _f(p, "g_flLiquidBackCylinderOrSphere", 1.0),
        "Back Fade": _f(p, "g_flLiquidBackFade"), "Liquid Brightness": _f(p, "g_flLiquidBrightness", 1.0),
        "Hue Shift": _f(p, "g_flLiquidColorHueShift"), "Inner Glow": _f(p, "g_flLiquidInnerGlow"),
        "Brighten Empty Area": _f(p, "g_flBrightenEmptyArea"), "Liquid Roughness": _f(p, "g_flLiquidRoughness", 0.2),
        "Wobble Speed": _f(p, "g_flLiquidWobbleSpeed", 0.3), "Wobble Scale": _f(p, "g_flLiquidWobbleScale", 0.02),
        "Wobble Wavelength": _f(p, "g_flLiquidWobbleWavelength", 6.0),
    }
    for k, v in vals.items():
        g.inputs[k].default_value = v
    for sock, key in (("Level Upwards", "g_vLiquidLevelUpwardsMinMidMax"), ("Level Sidewards", "g_vLiquidLevelSidewardsMinMidMax"),
                      ("Level Downwards", "g_vLiquidLevelDownwardsMinMidMax")):
        g.inputs[sock].default_value = _v(p, key)[:3]
    c = _lin(_v(p, "g_vLiquidColor", (0.8, 0.1, 0.2, 0.0))[:3])
    g.inputs["Liquid Color"].default_value = (c[0], c[1], c[2], 1.0)
    g.inputs["Glass"].default_value = 1.0 if p.get("F_OPAQUE_REFRACT") else 0.0
    grav = _v(p, "g_vTestGravityDir", (0.0, 0.0, -1.0, 0.0))
    up = (-grav[0], -grav[1], -grav[2])
    g.inputs["Up"].default_value = up if sum(c * c for c in up) > 1e-6 else (0.0, 0.0, 1.0)


def apply_values(mat, p):
    nt = mat.node_tree
    if nt.nodes.get(LIQUID_NODE) is not None:
        _apply_liquid(nt, p)
    else:
        _apply_weapon(nt, p)
