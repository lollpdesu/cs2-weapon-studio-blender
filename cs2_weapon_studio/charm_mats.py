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
tints the glass with g_vLiquidColor (hue shifted). Glass (F_OPAQUE_REFRACT) shows the environment through one
refraction, tinted once, as light of its own and as the diffuse colour. Here the front is a tinted refraction and
the back lets the ray through, so what is behind the charm shows as well. Bubbles are four layers of cells in screen
space that rise against the liquid's gravity; they bend the refraction and grow with the agitation.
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
LIQUID_GROUP = "CS2 Charm Glass 3"    # (charms of older versions keep "CS2 Charm Liquid" / "CS2 Charm Glass 2")
LIQUID_VERSION = 1
BODY_SHARE = 0.45     # how much of the liquid shows as a lit body (the game lights it like a solid) besides the light through it
COLOR_NODE = "Charm Color"
LIQUID_NODE = "Charm Liquid"
OUTER_NODE = "Glass Surface"
HIGHLIGHT_NODE, CLEAR_NODE = "Liquid Highlight", "Clear Glass"        # frost covers both on the molotov (weather.py)
# The molotov's bottle. The game draws it as a solid body (no F_OPAQUE_REFRACT); here it is real glass with the liquid in
# it, traced like the Butane Buddy's. All of the light goes through, and glass and wine bend it as they do.
BOTTLE = {"F_OPAQUE_REFRACT": 1, "g_flCubeRefractTransparency": 1.0, "g_flCubeRefractLiquidTransparency": 1.0,
          "g_flLiquidRefraction": 1.0 / 1.36, "g_flGlassRefraction": 1.0 / 1.5}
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


# the 8 Ball's material reads the seconds since its last shake, and the moment of it, which says which answer it gives
_SHAKE_ATTRIBUTE = "$ent_weapon_shake"
STILL = (99.0, 0.5, 0.0, 0.0)               # not shaken for long: the answer is there (MID, as in the game)


def params(game, vmat_path, seed01, shake=STILL):
    """(shader name, {param: value}) with the pattern's dynamic values applied. shake: see STILL."""
    kv = cp.read_kv3(game, vmat_path) or {}
    p = cp.material_params(game, vmat_path) or {}
    attrs = {_SLOSH_ATTRIBUTE: (0.0, 0.0, 1.0, 0.0), _SHAKE_ATTRIBUTE: shake}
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


def _screen_plane(g, F, W, U):
    """(x, y): the offset from the liquid's centre in inches as seen on the screen, y along the liquid's gravity."""
    def view(v):
        n = g.nodes.new("ShaderNodeVectorTransform")
        n.vector_type, n.convert_from, n.convert_to = 'VECTOR', 'WORLD', 'CAMERA'
        F.feed(n.inputs["Vector"], v)
        return F.sep(F.wrap(n.outputs["Vector"], 'v'))
    ox, oy, _oz = view(F.div(W, INCH))
    gx, gy, _gz = view(F.mul(U, -1.0))
    a, b, _c = F.sep(F.normalize(F.vec3(gx, gy, 0.0)))
    return F.sub(F.mul(ox, b), F.mul(oy, a)), F.add(F.mul(ox, a), F.mul(oy, b))


def _wobble(F, px, py, tilt, nz, fres, a5, I):
    """The liquid surface's wobble (inches), as csgo_simple_liquid computes it: a sum of exp(sin) waves over the screen
    plane, times finer ripples, growing with the agitation. Returns the level offset incl. the agitation sag."""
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


BUBBLE_CONTRAST = 4.0
_BUBBLES = (  # (offset, sign and share of the two wave terms, cell scale, drift, rate, frequency) of the four layers
    ((0.2, 0.356), (-1.0, 1.0), 0.6, 0.1, 0.25, 1.74), ((-0.2, -0.56), (1.0, -1.0), 0.55, -0.1, 0.3, 2.74),
    ((0.35, 0.6), (-0.5, -0.5), 0.5, 0.13, 0.35, 4.74), ((-0.42, -0.76), (0.5, 0.5), 0.45, -0.14, 0.4, 5.34))


def _bubbles(F, px, py, I, depth, wobble):
    """The liquid's bubbles, as csgo_simple_liquid draws them. Returns (colour, amount, bend x, bend y): the colour and
    the lens offset are sums over the layers, the amount is the bubbles' cover."""
    rx, ry, _rz = F.sep(I("Normal Raw", 'v'))
    x = F.add(F.mul(px, I("Bubble Space")), F.mul(F.sub(rx, 0.5), 0.25))
    y = F.add(F.mul(py, I("Bubble Space")), F.mul(F.sub(ry, 0.5), 0.25))
    stir = F.add(F.pow(F.sat(I("Agitation")), 9.0), 0.25)
    size = F.div(F.mul(F.mul(I("Bubble Scale"), F.mix(I("Bubbles Minimum"), I("Bubbles Maximum"), stir)), 1.5),
                 F.add(F.mul(F.abs(depth), I("Bubble Depth Falloff")), 1.0))
    y = F.add(y, F.mul(F.mul(wobble, size), 0.4))
    s5 = F.add(F.mul(F.sin(y), 0.25), F.mul(F.sin(F.mul(y, 23.1984)), 0.02))
    s3 = F.add(F.mul(F.sin(F.mul(x, 1.294)), 0.25), F.mul(F.sin(F.mul(x, 18.1984)), 0.04))
    T = F.mul(F.mul(F.mul(I("Time"), 0.015), F.floor(F.mul(I("Wobble Speed"), 200.0))), I("Bubble Speed"))
    inv = F.div(1.0, F.max(size, 0.001))
    soft = F.mul(F.sub(1.0, I("Normal Blue")), 4.0)
    color, cover, bx, by = (0.0, 0.0, 0.0), 0.0, 0.0, 0.0
    for (dx, dy), (k5, k3), scale, drift, rate, freq in _BUBBLES:
        t = F.mul(T, rate)
        cx = F.mul(F.add(F.mul(F.add(x, F.add(F.mul(s5, k5), dx)), scale), F.mul(t, drift)), freq)
        cy = F.mul(F.add(F.mul(F.add(y, F.add(F.mul(s3, k3), dy)), scale), t), freq)
        cx, cy = (F.mul(F.sub(F.mul(F.fract(v), 2.0), 1.0), inv) for v in (cx, cy))
        far = F.sqrt(F.add(F.mul(cx, cx), F.mul(cy, cy)))
        alpha = F.sat(F.mul(soft, F.sub(1.0, far)))
        lens = F.mul(F.mul(far, far), alpha)
        color = F.add(color, F.mul(F.mix(I("Bubble Inner", 'v'), I("Bubble Outer", 'v'), F.mul(far, F.mul(far, far))), alpha))
        cover = F.add(cover, alpha)
        bx, by = F.add(bx, F.mul(cx, lens)), F.add(by, F.mul(cy, lens))
    return color, F.mul(cover, size), F.mul(bx, size), F.mul(by, size)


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
                    ("Wobble Wavelength", 6.0), ("Glass Transparency", 1.0), ("Liquid Transparency", 1.0),
                    ("Refraction Brightness", 1.0), ("Glass Refraction", 1.04), ("Liquid Refraction", 0.8),
                    ("Surface Refraction", 0.85), ("Bubble Scale", 0.3), ("Bubble Space", 1.5), ("Bubble Speed", 1.0),
                    ("Bubbles Minimum", 0.1), ("Bubbles Maximum", 0.4), ("Bubble Depth Falloff", 1.0),
                    ("Bubble Opacity", 1.0), ("Bubble Strength", 10.0),
                    ("Refraction Roughness", 1.0), ("Liquid Specular", 1.0), ("Surface Specular", 1.0)):
        S(g, name, 'INPUT', 'NodeSocketFloat', d)
    for name in ("Level Upwards", "Level Sidewards", "Level Downwards"):
        S(g, name, 'INPUT', 'NodeSocketVector', (0.0, 0.0, 0.0))
    S(g, "Liquid Color", 'INPUT', 'NodeSocketColor', (0.8, 0.1, 0.2, 1.0))
    S(g, "Glass", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    S(g, "Normal Raw", 'INPUT', 'NodeSocketColor', (0.5, 0.5, 1.0, 1.0))
    S(g, "Bubble Inner", 'INPUT', 'NodeSocketColor', (0.0, 0.0, 0.0, 1.0))
    S(g, "Bubble Outer", 'INPUT', 'NodeSocketColor', (1.0, 1.0, 1.0, 1.0))
    S(g, "Color", 'OUTPUT', 'NodeSocketColor')
    S(g, "Liquid", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Roughness", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Glass Tint", 'OUTPUT', 'NodeSocketColor')
    S(g, "Glass Body", 'OUTPUT', 'NodeSocketColor')
    S(g, "Glass Normal", 'OUTPUT', 'NodeSocketVector')
    S(g, "Glass Roughness", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Liquid Shine", 'OUTPUT', 'NodeSocketColor')
    S(g, "Liquid Roughness", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Liquid Normal", 'OUTPUT', 'NodeSocketVector')
    S(g, "Glass Amount", 'OUTPUT', 'NodeSocketFloat')
    S(g, "IOR", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Tint", 'OUTPUT', 'NodeSocketColor')
    S(g, "Thin", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Glass IOR", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Specular Level", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Clear Roughness", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Bend", 'OUTPUT', 'NodeSocketVector')
    S(g, "Body", 'OUTPUT', 'NodeSocketColor')
    S(g, "Body Amount", 'OUTPUT', 'NodeSocketFloat')
    S(g, "Shadow Tint", 'OUTPUT', 'NodeSocketColor')
    S(g, "Thickness", 'OUTPUT', 'NodeSocketFloat')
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
    px, py = _screen_plane(g, F, W, U)
    wobble = _wobble(F, px, py, t, nz, fres, a5, I)
    height = F.div(F.dot(W, U), INCH)
    b_color, b_amount, b_x, b_y = _bubbles(F, px, py, I, F.sub(F.add(F.add(level, tension), wobble), height), wobble)
    level2 = F.sub(F.add(F.add(level, wobble), F.mul(b_amount, 0.025)), F.mul(F.abs(vz), 0.05))
    sharp = F.mul(F.mul(I("Sharpness"), m), F.mix(1.0, 0.2, F.pow(I("Normal Blue"), 1.5)))
    _ux, _uy, uz = F.sep(U)
    meniscus = F.mul(F.mul(F.min(F.sat(F.sub(1.0, F.abs(uz))), 0.3), F.sub(fres, 0.2)), 1.5)
    d = F.sub(height, F.add(F.add(level2, tension), meniscus))
    f1 = F.mul(F.sub(1.0, fres), F.sub(1.0, fres))
    waterline = F.mul(F.mul(F.sub(1.0, F.sat(F.mul(F.mul(F.abs(F.sub(d, 0.05)), f1), sharp))), f1), I("Water Line"))
    front = F.sub(1.0, F.sat(F.mul(F.mul(d, sharp), 0.25)))
    mx, my, mz = F.sep(I("Offset Model", 'v'))
    radius = F.div(F.length(F.vec3(mx, my, F.mul(mz, I("Back Cylinder Or Sphere")))), INCH)
    back_off = F.mul(F.mul(F.mul(F.mul(1.5, I("Back Offset")), F.pow(F.sat(vz), 2.0)), F.sub(1.0, fres)), radius)
    beyond = F.sat(F.mul(F.mul(F.sub(d, back_off), sharp), 0.125))
    fade = F.sub(1.0, F.sat(F.mul(F.mul(F.sat(F.div(d, back_off)), I("Back Fade")), 0.5)))
    back = F.mul(F.sub(1.0, beyond), fade)
    cover = F.sat(F.add(F.add(waterline, front), back))
    liquid = F.sat(F.mul(cover, m))
    lc = F.mul(F.mul(I("Liquid Color", 'v'), I("Liquid Brightness")), F.sat(F.sub(1.0, waterline)))
    lc = _hue_rotate(F, lc, I("Hue Shift"))
    # the game mixes them in at their own small size; the glass here is really see-through and shows less of them
    b_mix = F.sat(F.mul(F.mul(b_amount, front), F.mul(I("Bubble Opacity"), BUBBLE_CONTRAST)))
    lc = F.mul(lc, F.mix((1.0, 1.0, 1.0), F.mul(b_color, 4.0), b_mix))
    col = F.mul(base, F.mix((1.0, 1.0, 1.0), lc, liquid))
    glow = F.div(F.mul(F.mul(F.mul(lc, I("Liquid Brightness")), F.pow(F.sub(1.0, fres), 3.0)), liquid),
                 F.add(1.0, F.max(F.sub(level2, height), 0.0)))
    col = F.add(col, F.mul(glow, I("Inner Glow")))
    col = F.mul(col, F.add(1.0, F.mul(F.mul(I("Brighten Empty Area"), m), F.sat(F.sub(1.0, cover)))))
    F.feed(gout.inputs["Color"], col)
    F.feed(gout.inputs["Liquid"], liquid)
    F.feed(gout.inputs["Roughness"], I("Normal Blue"))
    # glass: the tint counts once. The game adds the refracted light and uses it as the diffuse colour too: twice, and
    # the liquid is lit like a solid body
    see = F.mix(I("Glass Transparency"), I("Liquid Transparency"), cover)
    tint = F.mix(F.mul(col, F.mix(1.25, 0.75, fres)), (1.0, 1.0, 1.0), F.sat(F.sub(see, 1.0)))
    tint = F.mul(tint, I("Refraction Brightness"))
    F.feed(gout.inputs["Glass Tint"], F.mul(tint, 2.0))
    F.feed(gout.inputs["Glass Body"], F.mul(tint, F.mul(cover, 0.8)))
    F.feed(gout.inputs["Glass Amount"], F.mul(F.sat(F.mul(see, m)), I("Glass")))
    # inside the liquid the refraction leans outwards, and the bubbles bend it
    up = g.nodes.new("ShaderNodeVectorTransform")
    up.vector_type, up.convert_from, up.convert_to = 'VECTOR', 'CAMERA', 'WORLD'
    up.inputs["Vector"].default_value = (0.0, 1.0, 0.0)
    cam_up = F.wrap(up.outputs["Vector"], 'v')
    side = F._vmath('CROSS_PRODUCT', cam_up, F.mul(V, -1.0))
    push = F.mul(F.add(F.mul(cam_up, b_y), F.mul(side, b_x)), F.mul(I("Bubble Strength"), front))
    surface = F.sat(F.mul(F.sub(back, front), m))
    flat = F.mul(F.mul(F.mul(F.sat(F.sub(1.0, F.mul(F.sub(F.sat(d), F.sat(F.sub(d, back_off))), 0.5))), cover), surface),
                 F.add(F.mul(fade, 2.0 / 3.0), 0.25))
    bent = F.normalize(F.mix(F.normalize(F.add(F.normalize(F.mix(N, V, -0.3)), push)),
                             F.normalize(F.add(U, F.vec3(F.mul(wobble, 0.5), 0.0, 0.0))), flat))
    F.feed(gout.inputs["Glass Normal"], F.normalize(F.mix(N, bent, F.mul(cover, 0.75))))
    F.feed(gout.inputs["Glass Roughness"], F.mix(0.1, 1.0, F.sat(F.mul(I("Normal Blue"), I("Refraction Roughness")))))
    # the liquid's own reflection: tinted, rougher on its surface and at the water line
    above = F.sub(1.0, front)
    rim = F.mul(F.mul(F.sub(1.0, F.sat(F.mul(F.mul(F.abs(F.sub(d, 0.09)), f1), sharp))), f1), F.mul(I("Water Line"), 2.0))
    F.feed(gout.inputs["Liquid Roughness"], F.mix(F.mix(I("Normal Blue"), F.sat(I("Liquid Roughness")),
                                                       F.sat(F.mul(F.sub(above, beyond), 2.0))), 0.75, F.sat(rim)))
    share = F.mix(I("Liquid Specular"), F.mul(I("Surface Specular"), F.sat(F.mul(vz, 4.0))), above)
    shine = F.mul(F.mul(F.mul(liquid, share), F.sat(F.sub(1.0, waterline))), F.sub(1.0, glass))
    edge = F.pow(F.sat(F.sub(1.0, F.dot(V, bent))), 5.0)         # reflects 4 %, more at the edge, like any dielectric
    outside = F.sub(1.0, F.wrap(geo.outputs["Backfacing"]))
    F.feed(gout.inputs["Liquid Shine"], F.mul(F.mix(I("Color", 'v'), col, 0.5),
                                             F.mul(F.mul(shine, F.mix(0.04, 1.0, edge)), outside)))
    F.feed(gout.inputs["Liquid Normal"], bent)
    ratio = F.mix(F.mix(I("Glass Refraction"), I("Liquid Refraction"), cover), I("Surface Refraction"), surface)
    F.feed(gout.inputs["IOR"], F.max(F.div(1.0, ratio), 1.0))
    # -- seen through for real: the renderer traces the light through the front and the back of the shell, so the
    # liquid behind shows by itself. Above the liquid the shell is a thin wall, below it the light enters a body of
    # liquid and bends (the game's liquid refraction). A ray passes two surfaces, each tints it by the square root:
    # looking through the whole charm tints once, as in the game.
    cover_p = F.sat(F.add(waterline, front))
    liquid_p = F.sat(F.mul(cover_p, m))
    col_p = F.mul(base, F.mix((1.0, 1.0, 1.0), lc, liquid_p))
    col_p = F.mul(col_p, F.add(1.0, F.mul(F.mul(I("Brighten Empty Area"), m), F.sat(F.sub(1.0, cover_p)))))
    # the game's refraction factor: brighter in the middle, used as light and as colour (x 2), at most all of the light
    net = F.min(F.max(F.mul(F.mul(col_p, F.mix(1.25, 0.75, fres)), F.mul(I("Refraction Brightness"), 2.0)), 0.0), 1.0)
    inside = F.gt(liquid_p, 0.5)
    # the glass tints once over its two walls; the liquid at both of its sides, as a thick dyed body darkens the light
    F.feed(gout.inputs["Tint"], F.vec3(*(F.pow(ch, F.mix(0.5, 1.0, inside)) for ch in F.sep(net))))
    F.feed(gout.inputs["Shadow Tint"], net)
    F.feed(gout.inputs["Body"], F.mul(net, 0.4))                  # the game's 0.8 of the tint, without the x 2
    F.feed(gout.inputs["Body Amount"], F.mul(F.mul(liquid_p, BODY_SHARE), outside))
    F.feed(gout.inputs["Thin"], F.sub(1.0, inside))
    lior = F.max(F.div(1.0, I("Liquid Refraction")), 1.0001)
    F.feed(gout.inputs["Glass IOR"], F.mix(1.5, lior, inside))
    # the shell's outside reflects like glass (F0 0.04) also where the liquid behind it bends the light less
    f0 = F.pow(F.div(F.sub(lior, 1.0), F.add(lior, 1.0)), 2.0)
    F.feed(gout.inputs["Specular Level"], F.mix(0.5, F.min(F.div(0.02, f0), 1.0), F.mul(inside, outside)))
    F.feed(gout.inputs["Clear Roughness"], F.sat(F.mul(I("Normal Blue"), I("Refraction Roughness"))))
    F.feed(gout.inputs["Bend"], F.normalize(F.add(N, F.mul(push, m))))
    # EEVEE traces the front only and takes the rest of the body from a thickness
    F.feed(gout.inputs["Thickness"], F.mul(F.mul(F.length(I("Offset Model", 'v')), 2.0), inside))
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


def build(game, vmat_path, seed01, name=None, arm=None, empties=None):
    """A material for one charm .vmat (csgo_weapon or csgo_simple_liquid), or None for other shaders. empties: the
    centre and the level of a liquid that isn't in a charm (the molotov's bottle)."""
    shader, p = params(game, vmat_path, seed01)
    if not is_charm_shader(shader) or p.get("F_STICKERS"):
        return None
    if empties is not None:
        p = {**p, **BOTTLE}
    name = name or vmat_path.rsplit("/", 1)[-1].rsplit(".", 1)[0]
    if shader.startswith("csgo_simple_liquid"):
        mat = _build_liquid(game, p, name, arm, empties)
        store_slosh(game, mat, vmat_path)
    else:
        mat = _build_weapon(game, p, name)
    mat["cs2_source"] = vmat_path
    mat["cs2_charm_vmat"] = vmat_path
    apply_values(mat, p)
    return mat


def update_pattern(game, mat, seed01, shake=STILL):
    vmat = mat.get("cs2_charm_vmat")
    if vmat:
        apply_values(mat, params(game, vmat, seed01, shake)[1])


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
    # many charms use flakes that lie among the game's default textures, and a flat one makes the bumps themselves sparkle
    if p.get("F_GLITTER") and isinstance(p.get("g_tGlitterNormal"), str) and p["g_tGlitterNormal"]:
        sc = nt.nodes.new("ShaderNodeVectorMath")
        sc.operation = 'MULTIPLY_ADD'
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
        # scaled and turned about the texture's middle, as the game's shaders do it
        ox, oy = 0.5 + ox - 0.5 * (a + b), 0.5 + oy - 0.5 * (c + d)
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
        from . import glitter
        glitter.tiled(tiling, tiling.get(glitter.MADE_FOR, glitter.BIG) * _f(p, "g_fGlitterScale", 10.0) * _f(p, "g_flUvScale1", 1.0))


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


def set_slosh(mat, up, seed01, stirred=None):
    """Lean the liquid against the charm's acceleration. up: the charm's felt "up" (world up when hanging still,
    tilted while it swings), stirred: the same at the widest point of the swing. The material's own expressions turn
    them into the liquid's gravity and its agitation."""
    g = mat.node_tree.nodes.get(LIQUID_NODE) if mat.node_tree else None
    if g is None:
        return
    attrs = {vfx_expr.SEED_ATTRIBUTE: seed01, _SLOSH_ATTRIBUTE: (up[0], up[1], up[2], 0.0)}
    code = mat.get("cs2_expr_g_flTestAgitation")
    if code is not None:
        s = stirred or up
        g.inputs["Agitation"].default_value = vfx_expr.evaluate(
            bytes.fromhex(code), {}, {**attrs, _SLOSH_ATTRIBUTE: (s[0], s[1], s[2], 0.0)})[0]
    code = mat.get("cs2_expr_g_vTestGravityDir")
    if code is not None:
        grav = vfx_expr.evaluate(bytes.fromhex(code), {}, attrs)
        g.inputs["Up"].default_value = (-grav[0], -grav[1], -grav[2])


def _build_liquid(game, p, name, arm, empties=None):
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
            nt.links.new(raw.outputs["Color"], group.inputs["Normal Raw"])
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
    if arm is not None or empties is not None:
        center, level = empties or liquid_empties(arm, _v(p, "g_flLiquidCenterOffset")[:3])
        for obj, sock, y in ((level, "Offset World", -750), (center, "Offset Model", -900)):
            tc = nt.nodes.new("ShaderNodeTexCoord")
            tc.object = obj
            tc.location = (-520, y)
            nt.links.new(tc.outputs["Object"], group.inputs[sock])
        nt.links.new(_bone_up(nt, center, (-520, -1050)).outputs[0], group.inputs["Bone Up"])
    nt.links.new(_time_node(nt, (-520, -1200)).outputs[0], group.inputs["Time"])
    nt.links.new(group.outputs["Color"], bsdf.inputs["Base Color"])
    nt.links.new(group.outputs["Roughness"], bsdf.inputs["Roughness"])
    surface = bsdf.outputs["BSDF"]
    if p.get("F_OPAQUE_REFRACT"):
        surface = _glass(nt, group, bsdf, nmap)
        # EEVEE: raytraced refraction through the front, the body behind it from the thickness, light through the
        # shadow; its back faces would only hide what the refraction shows
        for attr, val in (("use_raytrace_refraction", True), ("use_screen_refraction", True),
                          ("use_backface_culling", True), ("use_transparent_shadow", True), ("thickness_mode", 'SPHERE')):
            if hasattr(mat, attr):
                setattr(mat, attr, val)
        if "Thickness" in out.inputs:
            nt.links.new(group.outputs["Thickness"], out.inputs["Thickness"])
    out.location.x = 1250
    nt.links.new(surface, out.inputs["Surface"])
    return mat


def _glass(nt, group, bsdf, nmap):
    """The see-through shell, traced for real: above the liquid a thin glass wall, below it a body of liquid that bends
    the light (Thin Wall per pixel), tinted with the game's colours, bubbles and water line. The liquid also shows a
    little as a lit body and with its own shine, as the game draws it. Shadows let the light through, tinted."""
    new = lambda kind, loc: (lambda n: (setattr(n, "location", loc), n)[1])(nt.nodes.new(kind))
    clear = new("ShaderNodeBsdfPrincipled", (450, -450))
    clear.name = clear.label = CLEAR_NODE
    for out_name, in_name in (("Tint", "Base Color"), ("Glass IOR", "IOR"), ("Thin", "Thin Wall"),
                              ("Clear Roughness", "Roughness"), ("Bend", "Normal")):
        nt.links.new(group.outputs[out_name], clear.inputs[in_name])
    clear.inputs["Transmission Weight"].default_value = 1.0
    # what the outside reflects has its own roughness, as in the game: dust and wear are matte on glass one still sees
    # clearly through. So the glass itself reflects on its inner side only, and a coat does it outside
    side = new("ShaderNodeNewGeometry", (-240, -700))
    front = new("ShaderNodeMath", (-60, -700))
    front.operation = 'SUBTRACT'
    front.inputs[0].default_value = 1.0
    nt.links.new(side.outputs["Backfacing"], front.inputs[1])
    outer = new("ShaderNodeMath", (120, -700))
    outer.name = outer.label = OUTER_NODE                       # second value: how much of it the frost leaves (weather.py)
    outer.operation = 'MULTIPLY'
    nt.links.new(front.outputs[0], outer.inputs[0])
    outer.inputs[1].default_value = 1.0
    nt.links.new(outer.outputs[0], clear.inputs["Coat Weight"])
    nt.links.new(group.outputs["Roughness"], clear.inputs["Coat Roughness"])
    clear.inputs["Coat IOR"].default_value = 1.5
    if nmap is not None:
        nt.links.new(nmap.outputs["Normal"], clear.inputs["Coat Normal"])
    inner = new("ShaderNodeMath", (280, -600))
    inner.operation = 'MULTIPLY'
    nt.links.new(group.outputs["Specular Level"], inner.inputs[0])
    nt.links.new(side.outputs["Backfacing"], inner.inputs[1])
    nt.links.new(inner.outputs[0], clear.inputs["Specular IOR Level"])
    body = new("ShaderNodeBsdfPrincipled", (450, -900))         # the liquid lit like a body
    nt.links.new(group.outputs["Body"], body.inputs["Base Color"])
    nt.links.new(group.outputs["Liquid Roughness"], body.inputs["Roughness"])
    if nmap is not None:
        nt.links.new(nmap.outputs["Normal"], body.inputs["Normal"])
    lit = new("ShaderNodeMixShader", (720, -600))
    nt.links.new(group.outputs["Body Amount"], lit.inputs[0])
    nt.links.new(clear.outputs[0], lit.inputs[1])
    nt.links.new(body.outputs[0], lit.inputs[2])
    shine = new("ShaderNodeBsdfGlossy" if hasattr(bpy.types, "ShaderNodeBsdfGlossy") else "ShaderNodeBsdfAnisotropic",
                (450, -1350))                                   # the liquid's own reflection
    shine.name = shine.label = HIGHLIGHT_NODE
    nt.links.new(group.outputs["Liquid Roughness"], shine.inputs["Roughness"])
    nt.links.new(group.outputs["Liquid Normal"], shine.inputs["Normal"])
    nt.links.new(group.outputs["Liquid Shine"], shine.inputs["Color"])
    both = new("ShaderNodeAddShader", (800, -700))
    nt.links.new(lit.outputs[0], both.inputs[0])
    nt.links.new(shine.outputs[0], both.inputs[1])
    mix = new("ShaderNodeMixShader", (880, 0))
    nt.links.new(group.outputs["Glass Amount"], mix.inputs[0])
    nt.links.new(bsdf.outputs["BSDF"], mix.inputs[1])
    nt.links.new(both.outputs[0], mix.inputs[2])
    # light gets through to what is inside and behind, tinted (refraction would leave a black shadow without caustics)
    path = new("ShaderNodeLightPath", (450, 900))
    part = new("ShaderNodeMath", (880, 400))
    part.operation = 'MULTIPLY'
    nt.links.new(path.outputs["Is Shadow Ray"], part.inputs[0])
    nt.links.new(group.outputs["Glass Amount"], part.inputs[1])
    through = new("ShaderNodeBsdfTransparent", (880, 200))
    nt.links.new(group.outputs["Shadow Tint"], through.inputs["Color"])
    end = new("ShaderNodeMixShader", (1060, 100))
    nt.links.new(part.outputs[0], end.inputs[0])
    nt.links.new(mix.outputs[0], end.inputs[1])
    nt.links.new(through.outputs[0], end.inputs[2])
    return end.outputs[0]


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
        "Glass Transparency": _f(p, "g_flCubeRefractTransparency", 1.0),
        "Liquid Transparency": _f(p, "g_flCubeRefractLiquidTransparency", 1.0),
        "Refraction Brightness": _f(p, "g_flCubeRefractBrightness", 1.0),
        "Glass Refraction": _f(p, "g_flGlassRefraction", 1.04), "Liquid Refraction": _f(p, "g_flLiquidRefraction", 0.8),
        "Surface Refraction": _f(p, "g_flLiquidSurfaceRefraction", 0.85),
        "Bubble Scale": _f(p, "g_flBubbleScale"), "Bubble Space": _f(p, "g_flBubbleSpaceScale", 1.0),
        "Bubble Speed": _f(p, "g_flBubbleSpeed", 1.0), "Bubbles Minimum": _f(p, "g_flBubblesMinimum"),
        "Bubbles Maximum": _f(p, "g_flBubblesMaximum", 1.0), "Bubble Depth Falloff": _f(p, "g_flBubbleDepthFalloff", 1.0),
        "Refraction Roughness": _f(p, "g_flRefractRoughnessMultiplier", 1.0),
        "Liquid Specular": _f(p, "g_flLiquidSpecularStrength", 1.0),
        "Surface Specular": _f(p, "g_flLiquidSurfaceSpecularStrength", 1.0),
        "Bubble Opacity": _f(p, "g_flBubbleOpacity", 1.0), "Bubble Strength": _f(p, "g_flBubbleStrength", 1.0),
    }
    for sock, key, d in (("Bubble Inner", "g_vBubbleColorInner", 0.0), ("Bubble Outer", "g_vBubbleColorOuter", 1.0)):
        if sock in g.inputs:
            g.inputs[sock].default_value = tuple(_lin(_v(p, key, (d, d, d, d))[:3])) + (1.0,)
    for k, v in vals.items():
        if k in g.inputs:                               # (charms made with an older version have fewer)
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
