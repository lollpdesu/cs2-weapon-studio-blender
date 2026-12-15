"""Rain and frost on weapons, gloves and viewmodel arms, ported from the game's csgo_weapon and csgo_character pixel
shaders (g_flRainExposureToSkyWetness, g_flRainExposureLocalTimer, g_vFrostState with the engine textures
materials/dev/water_droplets and materials/dev/frost).

"CS2 Weather" sits in front of every Principled BSDF of the item's materials. It takes the material's base colour,
metallic, roughness, normal, specular level, sheen and ambient occlusion and gives them back as the shader leaves them,
so the material channels follow the game's formulas. The game keeps diffuse colour and specular colour (F0) apart;
the group turns the pair back into Principled inputs (metallic from a quadratic, base colour, specular level), which
returns the original inputs where there is no weather. "CS2 Weather UV" moves the material's texture coordinates under
raindrops like the shader does.

Every lookup of the droplet and frost textures is done in the game's UV space (the importer flips V) at the game's
scale: the frost scale per triangle from its texel density, as the shader measures it from screen derivatives. The
frost's albedo detail term compares the colour with its 64 pixel mip level; that level is computed once per material
(from the colour texture, or from a bake of the material's colour).

The game sets the frost state itself on maps with frost (the map only switches frost on). Frost here is the settled
state g_vFrostState = Frost * STATE. Left out are the parts that belong to the game's lighting (the frost's bluish
ambient and sun translucency) and the cloth sheen model, which Blender's sheen stands in for."""

import math

import bpy
from bpy.props import BoolProperty, FloatProperty

from .nodes_build import Builder

GROUP = "CS2 Weather"
UV_GROUP = "CS2 Weather UV"
NODE = "CS2 Weather"
UV_NODE = "CS2 Weather UV"
COARSE_NODE = "CS2 Weather Coarse"
COARSE_SOCKET = "CS2 Weather Coarse"     # group input that carries a material's level into shared groups
VERSION = 14
DROPLETS = "materials/dev/water_droplets.vtex"
FROST = "materials/dev/frost.vtex"
PROPS = ("cs2studio_wet", "cs2studio_frost", "cs2studio_drops", "cs2studio_rain_animate")
ATTRS = ("cs2_wx_frost", "cs2_wx_drop", "cs2_wx_density")
POINT_ATTRS = ("cs2_wx_ox", "cs2_wx_oz")     # rest model-space x, z in game units (the shaders' input_0)
INCH = 0.0254
FROST_WHITE = (0.8, 0.86, 0.92)
FROST_SHEEN = (0.48, 0.516, 0.552)
STATE = (0.85, 0.85, 0.85, 0.0)       # g_vFrostState = (Frost * x, Frost * y, Frost * z, w): Frost 1 matches the game
                                      # (fitted to its albedo, roughness and lit views of a frozen map: gloves
                                      # and an AK-47 | Blue Laminate)
ROT_C, ROT_S = 0.798635542392730712890625, 0.6018149852752685546875
COARSE_SIZE = 64
BAKE_SIZE = 1024
INPUTS = ("Base Color", "Metallic", "Roughness", "Normal", "Specular IOR Level", "Sheen Weight", "Sheen Tint")
IN_SOCKETS = (("Base Color", 'NodeSocketColor', (0.8, 0.8, 0.8, 1.0)), ("Metallic", 'NodeSocketFloat', 0.0),
              ("Roughness", 'NodeSocketFloat', 0.5), ("Normal", 'NodeSocketVector', None),
              ("Specular IOR Level", 'NodeSocketFloat', 0.5), ("Sheen Weight", 'NodeSocketFloat', 0.0),
              ("Sheen Tint", 'NodeSocketColor', (1.0, 1.0, 1.0, 1.0)), ("AO", 'NodeSocketFloat', 1.0),
              ("Character", 'NodeSocketFloat', 0.0), ("Cloth", 'NodeSocketFloat', 0.0),
              ("Coarse", 'NodeSocketFloat', -1.0), ("Bake", 'NodeSocketFloat', 0.0),
              ("No Frost", 'NodeSocketFloat', 0.0))
OUT_SOCKETS = (("Base Color", 'NodeSocketColor'), ("Metallic", 'NodeSocketFloat'), ("Roughness", 'NodeSocketFloat'),
               ("Normal", 'NodeSocketVector'), ("Specular IOR Level", 'NodeSocketFloat'),
               ("Sheen Weight", 'NodeSocketFloat'), ("Sheen Tint", 'NodeSocketColor'),
               ("Albedo", 'NodeSocketColor'))      # the game's albedo view (not wired, for checking)


# ---------------------------------------------------------------------- which objects

def _under_charm(obj):
    while obj is not None:
        if obj.get("cs2_charm"):
            return True
        obj = obj.parent
    return False


def source_of(obj):
    """The object whose weather settings an object uses: the weapon of its viewmodel, else its weapon or gloves."""
    from . import viewmodel, weapon_ui
    if obj is None:
        return None
    rig = viewmodel.rig_of(obj)
    if rig is not None:
        held = viewmodel.weapon_of(rig)
        if held is not None:
            return held
    return weapon_ui._weapon_of(obj)


def family(src):
    """Mesh objects that take src's weather: its own meshes (StatTrak, name tag) and the rest of its viewmodel."""
    from . import viewmodel, weapon_ui
    rig = viewmodel.rig_of(src)
    out = []
    for o in bpy.data.objects:
        if o.type != 'MESH' or _under_charm(o):
            continue
        if o == src or weapon_ui._weapon_of(o) == src or (rig is not None and viewmodel.rig_of(o) == rig):
            out.append(o)
    if src.type == 'MESH' and src not in out:
        out.append(src)
    return out


def _character(obj, src):
    """Gloves and arms use csgo_character, weapons and knives csgo_weapon."""
    from . import weapon_ui
    if obj.get("cs2_glove") or obj.get("cs2_viewmodel_rig") is not None:      # gloves, viewmodel arms and sleeves
        return True
    own = weapon_ui._weapon_of(obj)
    if own is not None:
        return bool(own.get("cs2_glove"))
    return obj != src


# ---------------------------------------------------------------------- node groups

def _images():
    from . import browser as br
    from . import cs2data as cd
    from . import textures as tx
    game = cd.Game.open(br.cs2_root(bpy.context))
    return tx.load_image(game, DROPLETS, "raw_a"), tx.load_image(game, FROST, "raw_a")


def _attr(b, name, kind='OBJECT'):
    n = b.node('ShaderNodeAttribute', attribute_type=kind, attribute_name=name)
    return n.outputs["Fac"]


def _time_driver(g):
    node = g.nodes.get("Time")
    fc = node.outputs[0].driver_add("default_value")
    drv = fc.driver
    drv.type = 'SCRIPTED'
    for v in list(drv.variables):
        drv.variables.remove(v)
    for name, path in (("fps", "render.fps"), ("base", "render.fps_base")):
        var = drv.variables.new()
        var.name = name
        var.type = 'SINGLE_PROP'
        var.targets[0].id_type = 'SCENE'
        var.targets[0].id = bpy.context.scene
        var.targets[0].data_path = path
    drv.expression = "frame * base / fps"


def _sockets(g, inputs, outputs):
    """Missing sockets only: an older version keeps its sockets, so the materials keep their links."""
    have = {(i.in_out, i.name) for i in g.interface.items_tree if i.item_type == 'SOCKET'}
    for name, kind, default in inputs:
        if ('INPUT', name) in have:
            continue
        s = g.interface.new_socket(name, in_out='INPUT', socket_type=kind)
        if default is None:
            s.hide_value = True
        else:
            s.default_value = default
    for name, kind in outputs:
        if ('OUTPUT', name) not in have:
            g.interface.new_socket(name, in_out='OUTPUT', socket_type=kind)


def _game_lookup(b, g, name, label, img, x, y):
    """Sample a game texture at game UV (x, y): Blender's image rows run the other way."""
    col, alpha = b.image(name, label, b.comb(x, b.sub(1.0, y)))
    g.nodes[name].image = img
    return col, alpha


def _rain(b, g, drops_img, uv, char, time):
    """The shaders' rain inputs and droplet term. Returns a dict of sockets."""
    r = {}
    wet_raw = _attr(b, "cs2studio_wet")
    r["t"] = b.add(_attr(b, "cs2studio_drops"), b.mul(_attr(b, "cs2studio_rain_animate"), time))
    # _12497: csgo_weapon wetness * rain strength; csgo_character saturate(wetness) * 1.1 * rain strength
    r["w"] = b.mixf(wet_raw, b.mul(b.sat(wet_raw), 1.1), char)
    u, vb, _z = b.sep(uv)
    vg = b.sub(1.0, vb)
    ds = _attr(b, "cs2_wx_drop", 'GEOMETRY')
    dcol, mask = _game_lookup(b, g, "CS2 Weather Droplets " + str(len(g.nodes)), "Droplets", drops_img,
                              b.mul(u, ds), b.mul(vg, ds))
    dx, dy, dz = b.sep(dcol)
    r["nx"] = b.sub(b.mul(dx, 2.0), 1.0)
    r["ny"] = b.sub(1.0, b.mul(dy, 2.0))                    # the shader flips the droplet normal's y
    geo = b.node('ShaderNodeNewGeometry')
    r["phase"] = b.add(dz, b.mul(_attr(b, "cs2_wx_ox", 'GEOMETRY'), 0.01))
    cyc = b.fract(b.add(r["phase"], b.mul(r["t"], 0.1)))
    ngz = b.sep(b.vnorm(geo.outputs["Normal"]))[2]
    r["drop"] = b.mul(b.sat(b.mul(b.sub(b.mul(r["w"], 0.25), cyc), 5.0 / 1.001)), b.sat(b.mul(b.add(ngz, 0.75), 4.0)))
    r["mask"] = mask
    # the texture coordinate moves by n * -0.02 under each drop (game UV; Blender v runs the other way)
    off = b.mul(b.mul(r["drop"], mask), -0.02)
    r["uv"] = b.comb(b.add(u, b.mul(r["nx"], off)), b.sub(vb, b.mul(r["ny"], off)))
    return r


def uv_group():
    """CS2 Weather UV: a material's UV moved under the raindrops (the shader's _23261)."""
    g = bpy.data.node_groups.get(UV_GROUP)
    if g is not None and g.get("cs2_weather_version") == VERSION:
        return g
    drops_img, _frost = _images()
    if g is None:
        g = bpy.data.node_groups.new(UV_GROUP, 'ShaderNodeTree')
    g.nodes.clear()
    _sockets(g, (("UV", 'NodeSocketVector', None), ("Character", 'NodeSocketFloat', 0.0)), (("UV", 'NodeSocketVector'),))
    b = Builder(g)
    gi = b.node('NodeGroupInput', hide=False)
    go = b.node('NodeGroupOutput', hide=False)
    time = b.node('ShaderNodeValue', name="Time", label="Scene Time (s)")
    rain = _rain(b, g, drops_img, gi.outputs["UV"], gi.outputs["Character"], time.outputs[0])
    b.feed(go.inputs["UV"], rain["uv"])
    _time_driver(g)
    g["cs2_weather_version"] = VERSION
    return g


def group():
    """The shared CS2 Weather group (built once per file, again when VERSION changes)."""
    g = bpy.data.node_groups.get(GROUP)
    if g is not None and g.get("cs2_weather_version") == VERSION:
        return g
    drops_img, frost_img = _images()
    if g is None:
        g = bpy.data.node_groups.new(GROUP, 'ShaderNodeTree')
    g.nodes.clear()
    _sockets(g, IN_SOCKETS, OUT_SOCKETS)
    b = Builder(g)
    gi = b.node('NodeGroupInput', hide=False)
    go = b.node('NodeGroupOutput', hide=False)
    gi.location, go.location = (-2400, 0), (1600, 0)
    tc = b.node('ShaderNodeTexCoord')
    geo = b.node('ShaderNodeNewGeometry')
    time = b.node('ShaderNodeValue', name="Time", label="Scene Time (s)")
    I = gi.outputs
    albedo, metal, rough, lev = I["Base Color"], I["Metallic"], I["Roughness"], I["Specular IOR Level"]
    ao, char, bake = I["AO"], I["Character"], I["Bake"]
    cloth = b.mul(I["Cloth"], char)
    live = b.sub(1.0, bake)
    ngeo = b.vnorm(geo.outputs["Normal"])
    ngz = b.sep(ngeo)[2]
    n_in = I["Normal"]
    nmap = b.vnorm(b.vmix(ngeo, n_in, b.gt(b.vlen(n_in), 0.5)))   # an unlinked Normal arrives as (0, 0, 0)
    view = geo.outputs["Incoming"]
    tan = b.normal_map((1.0, 0.0, 0.0))                          # Blender's tangent frame; the game's bitangent
    bit = b.normal_map((0.0, 1.0, 0.0))                          # is the opposite of Blender's (V is flipped)

    # ---- rain
    rain = _rain(b, g, drops_img, tc.outputs["UV"], char, time.outputs[0])
    w = b.mul(rain["w"], live)
    wsat = b.sat(w)
    wet_on = b.gt(w, 0.0)
    drop, mask, nx, ny = b.mul(rain["drop"], live), rain["mask"], rain["nx"], rain["ny"]
    porous = b.mixf(b.sat(b.mul(b.sub(rough, 0.75), 4.0)), 1.0, cloth)          # _21270 / _14970
    dark = b.mul(b.mul(b.sat(b.add(b.mul(drop, mask), b.mul(wsat, 0.5))), b.add(b.mul(porous, 0.75), 0.25)), wsat)
    gam = b.node('ShaderNodeGamma')
    b.feed(gam.inputs[0], albedo)
    b.feed(gam.inputs[1], 1.6)
    albedo_w = b.vmix(albedo, b.vscale(gam.outputs[0], 0.6), dark)
    diffuse0 = b.vscale(albedo, b.sub(1.0, metal))
    gam_d = b.node('ShaderNodeGamma')
    b.feed(gam_d.inputs[0], diffuse0)
    b.feed(gam_d.inputs[1], 1.6)
    diffuse_w = b.vmix(b.vscale(albedo_w, b.sub(1.0, metal)),                   # csgo_weapon: wet albedo
                       b.vmix(diffuse0, b.vscale(gam_d.outputs[0], 0.6), dark), char)   # csgo_character: diffuse
    fd = b.mul(lev, 0.08)                                                       # dielectric F0 (IOR 1.5)
    f0_weapon = b.vmix(fd, albedo_w, metal)
    f0_char = b.vscale(b.vmix(fd, albedo, metal), b.mixf(1.0, 0.15, b.mul(porous, w)))
    f0_w = b.vmix(f0_weapon, f0_char, char)
    sd_un = b.mul(drop, b.sub(1.0, porous))
    sd = b.mul(sd_un, mask)
    wave = b.mul(b.mul(b.add(b.mul(b.math('COSINE', b.mul(b.add(rain["phase"], b.mul(rain["t"], 0.2)), 2.0 * math.pi)),
                                   0.5), 0.5), wsat), 0.2)
    rough_w = b.mixf(rough, b.mixf(0.1, 0.5, cloth), b.mul(ao, b.sat(b.add(b.add(b.mul(sd, 4.0), wave), b.mul(w, 0.4)))))
    cloth_w = b.mul(cloth, b.sub(1.0, dark))                                    # _17117
    n1 = b.vnorm(b.vadd(ngeo, b.vscale(b.vsub(nmap, ngeo), b.add(1.0, b.mul(dark, 1.5)))))
    nz = b.math('SQRT', b.sub(1.0, b.sat(b.add(b.mul(nx, nx), b.mul(ny, ny)))))
    ndrop = b.vnorm(b.vadd(b.vadd(b.vscale(tan, nx), b.vscale(bit, b.mul(ny, -1.0))), b.vscale(ngeo, nz)))
    nw = b.vnorm(b.vmix(n1, ndrop, sd_un))

    # ---- frost: g_vFrostState = Frost * STATE (x, y, z), w
    f = b.mul(b.mul(_attr(b, "cs2studio_frost"), b.sub(1.0, b.mul(char, wet_on))), live)   # characters: dry only
    f = b.mul(f, b.sub(1.0, I["No Frost"]))                     # skin: the game gives it no frost state
    fx, fy, fz = b.mul(f, STATE[0]), b.mul(f, STATE[1]), b.mul(f, STATE[2])
    fw = STATE[3]
    enabled = b.max(b.gt(fx, 0.0), b.gt(fz, 0.0))
    u_d, vb_d, _z = b.sep(rain["uv"])
    ug, vg = u_d, b.sub(1.0, vb_d)                                              # game UV (moved under drops)
    dens = _attr(b, "cs2_wx_density", 'GEOMETRY')                                # _12353
    scale = _attr(b, "cs2_wx_frost", 'GEOMETRY')                                 # _12407
    ccol, _ca = _game_lookup(b, g, "CS2 Weather Frost Coarse", "Frost", frost_img,
                             b.add(b.mul(b.mul(ug, scale), 0.125), 0.37), b.add(b.mul(b.mul(vg, scale), 0.125), 0.37))
    fc_b = b.sep(ccol)[2]                                                       # _19245
    p2 = b.sat(b.max(b.mul(b.sub(rough_w, 0.75), 4.0), cloth_w))                # _19347
    p2c = b.sub(1.0, p2)
    noise = b.sat(b.add(b.mul(fc_b, 0.7), b.mul(b.sub(1.0, metal), 0.3)))       # _6204
    grow = b.lt(fx, fy)
    g9730 = b.sat(b.mul(b.sub(b.sat(b.sub(1.0, b.div(fx, b.max(fy, 1e-4)))), b.mul(noise, 0.6)), 2.5))
    g10372 = b.mul(fy, b.sub(1.0, g9730))
    fill_g = b.mul(b.sub(1.0, b.sat(b.mul(b.sub(b.sub(1.0, b.sat(b.div(fz, b.max(b.sub(fy, fx), 0.001)))),
                                                b.mul(b.sat(b.add(noise, b.mul(p2, 0.4))), 0.6)), 2.5))),
                   b.sub(fy, g10372))
    fill = b.mixf(fz, fill_g, grow)
    thick = b.mixf(fw, b.sat(b.mul(g9730, 3.0)), grow)
    melt = b.mixf(fx, g10372, grow)
    prog = b.sat(b.sub(1.0, b.div(melt, b.max(fy, 1e-4))))                      # _17489
    fr = b.sat(b.div(fill, b.max(b.sub(fy, melt), 0.001)))                      # _8688
    # main frost lookup: parallax of 0.01 game units, rotated 37 degrees
    vdn = b.max(b.vdot(view, ngeo), 0.25)
    par = b.mul(dens, -0.01)
    pu = b.add(ug, b.mul(b.div(b.vdot(view, tan), vdn), par))
    pv = b.add(vg, b.mul(b.div(b.mul(b.vdot(view, bit), -1.0), vdn), par))
    qu, qv = b.mul(pu, scale), b.mul(pv, scale)
    fcol, fa = _game_lookup(b, g, "CS2 Weather Frost", "Frost", frost_img,
                            b.sub(b.mul(qu, ROT_C), b.mul(qv, ROT_S)), b.add(b.mul(qu, ROT_S), b.mul(qv, ROT_C)))
    fr_x, fr_y, fb = b.sep(fcol)
    fnx, fny = b.sub(b.mul(fr_x, 2.0), 1.0), b.sub(b.mul(fr_y, 2.0), 1.0)
    rx = b.add(b.mul(fnx, ROT_C), b.mul(fny, ROT_S))                            # _12795
    ry = b.sub(b.mul(fny, ROT_C), b.mul(fnx, ROT_S))
    curv = b.sat(b.vlen(b.vsub(nmap, ngeo)))                                    # _22007
    e = b.sat(b.add(b.mul(b.mul(b.mixf(1.0, curv, 0.4), b.pow(ao, 16.0)), b.mixf(1.0, b.sat(ngz), 0.2)), 0.2))
    objz = _attr(b, "cs2_wx_oz", 'GEOMETRY')                    # rest model space: the feet are at 0
    e = b.mixf(e, 1.0, b.mul(char, b.sub(1.0, b.smoothstep(0.0, 24.0, objz))))  # csgo_character: snow on the legs
    ao2 = b.mul(b.mul(ao, ao), b.sub(1.0, curv))                                 # _23701
    smooth_b = b.sat(b.add(b.mixf(e, b.mul(e, fb), 0.6), b.mul(b.sub(fc_b, 0.5), 0.3)))
    porous_b = b.sat(b.mul(b.mul(e, b.mixf(1.0, fc_b, 0.2)), b.mixf(0.7, 1.0, ao2)))
    base = b.sub(b.mixf(smooth_b, porous_b, p2), 1.0)                            # _12211
    lag = b.add(base, b.mul(melt, 0.46))                                         # _18331
    full = b.add(base, b.mul(fy, 0.46))                                          # _23574
    s7308 = b.sat(b.mul(lag, b.mixf(8.0, 2.5, p2)))
    white0 = b.mixf(s7308, b.max(s7308, b.sat(b.mul(full, 2.5))), p2)          # _12274
    lag_w = b.sat(b.mul(lag, 2.5))                                               # _19452
    ice = b.mul(b.gt(fill, 0.0), b.sat(b.sub(b.sat(b.mul(full, 4.0)), b.sat(b.mul(lag, 4.0)))))   # _16589
    # _6721: albedo detail against its 64 pixel mip level (Coarse; -1 when there is none)
    coarse = I["Coarse"]
    lf = b.lum(albedo)
    contrast = b.sat(b.mul(b.div(b.abs(b.sub(coarse, lf)), b.max(coarse, 0.001)), 2.0))
    contrast = b.mixf(0.25, contrast, b.gt(coarse, -0.5))
    k = b.add(b.mul(b.mixf(b.mixf(0.8, 1.0, metal), 1.0, cloth_w), 0.5), b.mul(contrast, 1.8))
    w14198 = b.mul(white0, k)
    fade = b.smoothstep(0.0, 0.1, prog)                                          # _25171
    cov = b.mul(b.mul(b.mul(b.mul(b.max(ice, b.mul(w14198, thick)), fr), k), fade), enabled)   # _17785
    ice_dark = b.mixf(1.0, b.mixf(0.8, 0.55, p2), cov)                           # _8083
    rough_i = b.mixf(rough_w, 0.08, b.mul(cov, b.sub(1.0, b.mul(p2, 0.6))))
    t19765 = b.mul(b.mul(b.mul(b.sat(b.mul(b.add(b.sub(fb, 1.0), fr), 6.0)), cov), p2c), fade)
    fn_ice = b.vnorm(b.comb(b.mul(rx, 2.5), b.mul(ry, 2.5), 1.0))
    fi_x, fi_y, fi_z = b.sep(fn_ice)
    n_ice_w = b.vnorm(b.vadd(b.vadd(b.vscale(tan, fi_x), b.vscale(bit, b.mul(fi_y, -1.0))), b.vscale(ngeo, fi_z)))
    n8752 = b.vnorm(b.vmix(b.vnorm(b.vmix(nw, ngeo, b.mul(b.mul(cov, 0.5), p2c))), n_ice_w, t19765))
    rough_i2 = b.mixf(rough_i, 0.05, t19765)
    glint = b.mixf(b.mixf(0.02, 0.0, p2), 1.0, b.max(b.mul(lag_w, lag_w),
                   b.mixf(b.sat(b.mul(b.math('SQRT', b.add(b.mul(rx, rx), b.mul(ry, ry))), 3.0)), fa, p2)))
    facing = b.add(0.75, b.pow(b.sub(1.0, b.sat(b.vdot(nmap, view))), 3.0))
    aged = b.mixf(1.0, b.sat(b.sub(b.add(b.mul(fa, 0.5), 0.5), prog)), p2)
    white = b.mul(white0, glint)
    white = b.mul(white, b.mixf(0.3, b.mul(2.7, b.mixf(0.5, 1.0, ao2)), p2))
    white = b.mul(b.mul(b.mul(white, facing), aged), k)
    white = b.mul(b.sat(b.mul(white, b.mixf(1.0, 0.35, b.mul(thick, p2c)))), enabled)       # _13876
    # the frost's thickness as a bump (game units), then the crystal normal on it (_24600, _17117)
    bump = b.node('ShaderNodeBump')
    b.feed(bump.inputs["Strength"], 1.0)
    b.feed(bump.inputs["Distance"], INCH)
    b.feed(bump.inputs["Height"], b.mul(white, b.mixf(0.01, 0.05, p2)))
    b.feed(bump.inputs["Normal"], nmap)
    fn2 = b.vnorm(b.comb(rx, ry, 1.0))
    f2x, f2y, f2z = b.sep(fn2)
    n_bump = bump.outputs["Normal"]
    n_crys = b.vnorm(b.vadd(b.vadd(b.vscale(tan, f2x), b.vscale(bit, b.mul(f2y, -1.0))), b.vscale(n_bump, f2z)))
    n17117 = b.vnorm(b.vmix(n_bump, n_crys, b.mul(w14198, b.sub(1.0, b.mul(p2, 0.9)))))
    # _17892: the ice / wet normal where there is one, else the white frost's
    n_frost = b.vmix(n17117, n8752, b.max(b.gt(cov, 0.0), wet_on))
    normal = b.vnorm(b.vmix(nw, n_frost, enabled))
    rough_f = b.mixf(rough_i2, b.mixf(0.4, 0.12, thick), b.mul(b.mul(w14198, b.mixf(0.5, 1.0, lag_w)), enabled))
    diffuse_f = b.vmix(b.vscale(diffuse_w, ice_dark), FROST_WHITE, white)
    f0_f = b.vmix(f0_w, 0.02, b.mul(white, 0.6))
    cloth_f = b.mul(cloth_w, b.sub(1.0, b.mul(b.mul(white, 0.5), p2c)))       # _19555
    # sheen: Blender's sheen stands in for the cloth model; it follows the cloth amount and colour
    sheen_w = b.mul(b.mul(I["Sheen Weight"], b.sub(1.0, b.mul(dark, char))), b.sub(1.0, b.mul(b.mul(white, 0.5), p2c)))
    sheen_t = b.vscale(I["Sheen Tint"], b.mixf(1.0, b.mixf(1.0, 0.15, b.mul(porous, w)), char))
    sheen_t = b.vmix(b.vmix(sheen_t, 0.02, b.mul(white, 0.6)), FROST_SHEEN, b.mul(b.mul(white, p2), cloth_f))

    # ---- diffuse colour + F0 -> Principled metallic, base colour and specular level
    fd_f = b.mixf(b.mul(fd, b.mixf(1.0, b.mixf(1.0, 0.15, b.mul(porous, w)), char)), 0.02, b.mul(white, 0.6))
    dl, fl = b.lum(diffuse_f), b.lum(f0_f)
    fb_ = b.max(b.min(fd_f, fl), 1e-5)
    qb = b.sub(b.add(dl, fl), b.mul(fb_, 2.0))
    qc = b.sub(fb_, fl)
    disc = b.math('SQRT', b.max(b.sub(b.mul(qb, qb), b.mul(b.mul(fb_, 4.0), qc)), 0.0))
    r1 = b.div(b.add(b.mul(qb, -1.0), disc), b.mul(fb_, 2.0))
    r2 = b.div(b.sub(b.mul(qb, -1.0), disc), b.mul(fb_, 2.0))
    # the root nearest the material's own metallic (it is that metallic where there is no weather)
    x = b.sat(b.mixf(r2, r1, b.lt(b.abs(b.sub(r1, metal)), b.abs(b.sub(r2, metal)))))
    # (1 - x) * base = diffuse and x * base + (1 - x) * Fb = F0  ->  base = diffuse + F0 - (1 - x) * Fb
    base_c = b.vmax(b.vsub(b.vadd(diffuse_f, f0_f), b.vscale((1.0, 1.0, 1.0), b.mul(b.sub(1.0, x), fb_))), 0.0)
    base_c = b.vmix(base_c, albedo, bake)
    x = b.mul(x, live)

    b.feed(go.inputs["Base Color"], base_c)
    b.feed(go.inputs["Metallic"], x)
    b.feed(go.inputs["Roughness"], rough_f)
    b.feed(go.inputs["Normal"], normal)
    b.feed(go.inputs["Specular IOR Level"], b.div(fb_, 0.08))
    b.feed(go.inputs["Sheen Weight"], sheen_w)
    b.feed(go.inputs["Sheen Tint"], sheen_t)
    b.feed(go.inputs["Albedo"], b.vmix(b.vscale(albedo_w, ice_dark), FROST_WHITE, white))
    _time_driver(g)
    g["cs2_weather_version"] = VERSION
    return g


# ---------------------------------------------------------------------- materials

def _trees(mat):
    """The material's tree and every group tree under it (once each), without the weather groups."""
    out, todo = [], [mat.node_tree] if mat and mat.node_tree else []
    while todo:
        t = todo.pop()
        if t in out or t.name in (GROUP, UV_GROUP):
            continue
        out.append(t)
        todo.extend(n.node_tree for n in t.nodes if n.bl_idname == 'ShaderNodeGroup' and n.node_tree is not None)
    return out


def _is(node, name):
    return node.bl_idname == 'ShaderNodeGroup' and node.node_tree is not None and node.node_tree.name == name


def _fed(bsdf):
    links = bsdf.inputs["Roughness"].links
    return bool(links) and _is(links[0].from_node, GROUP)


def _route(tree, bsdf, node, name):
    """bsdf input `name` through the weather node (its old source goes into the node)."""
    inp = bsdf.inputs[name]
    if inp.links and inp.links[0].from_node == node:
        return
    if inp.links:
        tree.links.new(inp.links[0].from_socket, node.inputs[name])
    elif name != "Normal":
        node.inputs[name].default_value = inp.default_value
    tree.links.new(node.outputs[name], inp)


def _cloth_source(node):
    """The cloth mask under the material's sheen weight (glove Surface B, the arms' cloth channel)."""
    links = node.inputs["Sheen Weight"].links
    if not links:
        return None
    src = links[0].from_node
    if src.bl_idname == 'ShaderNodeMath' and src.operation == 'MULTIPLY':
        for s in src.inputs[:2]:
            if s.links:
                return s.links[0].from_socket
    return links[0].from_socket


def _insert(tree, bsdf, g):
    node = tree.nodes.new('ShaderNodeGroup')
    node.node_tree = g
    node.name = node.label = NODE
    node.location = (bsdf.location.x - 220, bsdf.location.y - 80)
    node.hide = True
    return node


def _skin(mat):
    """Skin (csgo_character with F_SUBSURFACE_SCATTERING, the bare arms): the game leaves it without frost."""
    if mat is None:
        return False
    if "cs2_wx_skin" not in mat:
        skin = False
        path = mat.get("cs2_source")
        if path:
            try:
                from . import browser as br
                from . import cs2data as cd
                from .materials import read_vmat
                vm = read_vmat(cd.Game.open(br.cs2_root(bpy.context)), path)
                skin = bool(vm and "character" in vm["shader"] and vm["ints"].get("F_SUBSURFACE_SCATTERING"))
            except Exception as e:
                print("CS2 weather: material not read:", e)
        mat["cs2_wx_skin"] = skin
    return bool(mat["cs2_wx_skin"])


def _set(sock, value):
    """Write a socket value only when it changes: Blender takes every write as a shader edit, and a viewport in
    Rendered mode starts over on each one."""
    if abs(sock.default_value - value) > 1e-6:
        sock.default_value = value


def _link(tree, a, b):
    """Link a -> b unless that link is there already (a new link is a shader edit too)."""
    if not (b.links and b.links[0].from_socket == a):
        tree.links.new(a, b)


def _wire(tree, bsdf, node, character, skin=False):
    """Every input of the node in place (also for nodes of older versions)."""
    for name in INPUTS:
        _route(tree, bsdf, node, name)
    _set(node.inputs["Character"], 1.0 if character else 0.0)
    _set(node.inputs["No Frost"], 1.0 if skin else 0.0)
    _link_ao(tree, node)
    if character and not node.inputs["Cloth"].links:
        src = _cloth_source(node)
        if src is not None:
            tree.links.new(src, node.inputs["Cloth"])


def _link_ao(tree, node):
    """The material's ambient occlusion (what feeds its AO mix: the AO texture of weapons and arms, the Surface
    alpha of baked gloves) into the weather group."""
    from .materials import AO_IMAGE, AO_MIX
    if node.inputs["AO"].links:
        return
    mix = tree.nodes.get(AO_MIX)
    src = mix.inputs[0].links[0].from_socket if mix is not None and mix.inputs[0].links else None
    if src is None:
        ao = next((n for n in tree.nodes if n.bl_idname == 'ShaderNodeTexImage' and n.label == AO_IMAGE), None)
        src = ao.outputs["Color"] if ao is not None else None
    if src is not None:
        tree.links.new(src, node.inputs["AO"])


def _distort(tree, ug, character):
    """Route the tree's UV0 into CS2 Weather UV, so its textures move under the raindrops."""
    def through(sock):
        targets = [l.to_socket for l in sock.links if not _is(l.to_node, UV_GROUP)]
        if not targets:
            return
        node = next((l.to_node for l in sock.links if _is(l.to_node, UV_GROUP)), None)
        if node is None:
            node = tree.nodes.new('ShaderNodeGroup')
            node.node_tree = ug
            node.name = node.label = UV_NODE
            node.hide = True
            node.location = (sock.node.location.x + 150, sock.node.location.y - 40)
            tree.links.new(sock, node.inputs["UV"])
        _set(node.inputs["Character"], 1.0 if character else 0.0)
        for t in targets:
            tree.links.new(node.outputs["UV"], t)
    for n in list(tree.nodes):
        if n.bl_idname == 'ShaderNodeUVMap' and n.uv_map in ("", "TEXCOORD_0"):
            through(n.outputs["UV"])
        elif n.bl_idname == 'ShaderNodeTexCoord' and n.outputs["UV"].links:
            through(n.outputs["UV"])
    loose = [n for n in tree.nodes if n.bl_idname == 'ShaderNodeTexImage' and not n.inputs["Vector"].links
             and n.projection == 'FLAT' and n.name != COARSE_NODE]
    if loose:
        uv = tree.nodes.new('ShaderNodeUVMap')
        uv.location = (loose[0].location.x - 400, loose[0].location.y)
        for n in loose:
            tree.links.new(uv.outputs["UV"], n.inputs["Vector"])
        through(uv.outputs["UV"])


def _texel_attrs(obj):
    """Per triangle, as the shaders measure it: frost scale 2^round(log2(0.25 / sqrt(uv area / area))), droplet scale
    7.5 on sparsely mapped faces (uv area / area < 0.002) else 2.5, and the density for the frost's parallax. Areas
    in game units from the mesh itself (no object or viewmodel scale)."""
    me = obj.data
    if all(a in me.attributes for a in ATTRS + POINT_ATTRS) and me.get("cs2_wx_faces") == len(me.polygons):
        return
    import numpy as np
    n = len(me.polygons)
    frost = np.ones(n, np.float32)
    drop = np.full(n, 2.5, np.float32)
    dens = np.full(n, 0.25, np.float32)
    if me.uv_layers and n:
        me.calc_loop_triangles()
        t = len(me.loop_triangles)
        loops = np.empty(t * 3, np.int32)
        me.loop_triangles.foreach_get("loops", loops)
        verts = np.empty(t * 3, np.int32)
        me.loop_triangles.foreach_get("vertices", verts)
        poly = np.empty(t, np.int32)
        me.loop_triangles.foreach_get("polygon_index", poly)
        uvl = me.uv_layers.get("TEXCOORD_0") or me.uv_layers.active
        uv = np.empty(len(me.loops) * 2, np.float32)
        uvl.data.foreach_get("uv", uv)
        uv = uv.reshape(-1, 2)[loops].reshape(t, 3, 2).astype(np.float64)
        co = np.empty(len(me.vertices) * 3, np.float32)
        me.vertices.foreach_get("co", co)
        co = (co.reshape(-1, 3).astype(np.float64) / INCH)[verts].reshape(t, 3, 3)
        d1, d2 = uv[:, 1] - uv[:, 0], uv[:, 2] - uv[:, 0]
        uv_area = np.abs(d1[:, 0] * d2[:, 1] - d1[:, 1] * d2[:, 0])
        w_area = np.linalg.norm(np.cross(co[:, 1] - co[:, 0], co[:, 2] - co[:, 0]), axis=1)
        ratio = uv_area / np.maximum(w_area, 1e-8)
        per_unit = np.maximum(np.sqrt(ratio), 1e-6)
        frost[poly] = np.exp2(np.round(np.log2(0.25 / per_unit)))
        drop[poly] = np.where(ratio < 0.002, 7.5, 2.5)
        dens[poly] = per_unit
    for name, values in zip(ATTRS, (frost, drop, dens)):
        a = me.attributes.get(name)
        if a is not None and (a.domain != 'FACE' or a.data_type != 'FLOAT'):
            me.attributes.remove(a)
            a = None
        if a is None:
            a = me.attributes.new(name, 'FLOAT', 'FACE')
        a.data.foreach_set("value", values)
    co = np.empty(len(me.vertices) * 3, np.float32)
    me.vertices.foreach_get("co", co)
    co = co.reshape(-1, 3) / INCH
    for name, values in zip(POINT_ATTRS, (-co[:, 1], co[:, 2])):     # game x = -Blender y
        a = me.attributes.get(name)
        if a is not None and (a.domain != 'POINT' or a.data_type != 'FLOAT'):
            me.attributes.remove(a)
            a = None
        if a is None:
            a = me.attributes.new(name, 'FLOAT', 'POINT')
        a.data.foreach_set("value", values.astype(np.float32))
    me["cs2_wx_faces"] = len(me.polygons)
    for k in ("cs2_frost_scale", "cs2_drop_scale"):
        if k in obj:
            del obj[k]


# ---------------------------------------------------------------------- the albedo's 64 pixel mip level

def _srgb_to_linear(c):
    import numpy as np
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def _box(lum):
    """A luminance image box-filtered down to COARSE_SIZE x COARSE_SIZE (what the GPU's mip chain holds)."""
    import numpy as np
    h, w = lum.shape
    ys = np.linspace(0, h, COARSE_SIZE + 1).astype(int)
    xs = np.linspace(0, w, COARSE_SIZE + 1).astype(int)
    rows = np.add.reduceat(lum, ys[:-1], axis=0) / np.diff(ys)[:, None]
    return np.add.reduceat(rows, xs[:-1], axis=1) / np.diff(xs)[None, :]


def _coarse_image(name, lum):
    import numpy as np
    small = _box(lum).astype(np.float32)
    img = bpy.data.images.get(name)
    if img is None or tuple(img.size) != (COARSE_SIZE, COARSE_SIZE):
        if img is not None:
            bpy.data.images.remove(img)
        img = bpy.data.images.new(name, COARSE_SIZE, COARSE_SIZE, float_buffer=True)
    px = np.repeat(small[..., None], 4, axis=2)
    px[..., 3] = 1.0
    img.pixels.foreach_set(px.ravel())
    try:
        img.colorspace_settings.name = "Non-Color"
    except TypeError:
        pass
    try:
        img.pack()                      # generated pixels are only saved packed
    except Exception as e:
        print("CS2 weather: coarse image not packed:", e)
    return img


def _lum_of(img):
    import numpy as np
    w, h = img.size
    px = np.empty(w * h * 4, np.float32)
    img.pixels.foreach_get(px)
    rgb = px.reshape(h, w, 4)[..., :3].astype(np.float64)
    if not img.is_float and img.colorspace_settings.name.lower().startswith("srgb"):
        rgb = _srgb_to_linear(rgb)
    return rgb @ np.array((0.2125, 0.7154, 0.0721))


def _albedo_image(node):
    links = node.inputs["Base Color"].links
    src = links[0].from_node if links else None
    return src.image if src is not None and src.bl_idname == 'ShaderNodeTexImage' and src.image is not None else None


def _texture_coarse(mat):
    """The level of a material whose own tree has a weather node fed by a colour texture (gloves, arms, weapons
    without a skin), made from that texture. None for skins, whose colour comes out of node groups."""
    for node in mat.node_tree.nodes:
        img = _albedo_image(node) if _is(node, GROUP) else None
        if img is None:
            continue
        name = "CS2 Coarse " + img.name
        # baked gloves keep their image name when wear or pattern bake them again
        sig = "%s %dx%d %s %s %s" % (img.name, img.size[0], img.size[1], mat.get("cs2_glove_wear", ""),
                                     mat.get("cs2_glove_seed", ""), mat.get("cs2_glove_res", ""))
        have = bpy.data.images.get(name)
        if have is None or have.get("cs2_coarse_of") != sig:
            have = _coarse_image(name, _lum_of(img))
            have["cs2_coarse_of"] = sig
        return have
    return None


def _holds_weather(tree, memo):
    """Whether a group has a weather node, in itself or in a group inside it."""
    if tree.name in memo:
        return memo[tree.name]
    memo[tree.name] = False
    hit = False
    for n in tree.nodes:
        if n.bl_idname != 'ShaderNodeGroup' or n.node_tree is None:
            continue
        if n.node_tree.name == GROUP or (n.node_tree.name != UV_GROUP and _holds_weather(n.node_tree, memo)):
            hit = True
            break
    memo[tree.name] = hit
    return hit


def _coarse_input(g):
    """The group's level input, as its Group Input node gives it. Instances without a link read -1: no level."""
    if not any(i.item_type == 'SOCKET' and i.in_out == 'INPUT' and i.name == COARSE_SOCKET
               for i in g.interface.items_tree):
        s = g.interface.new_socket(COARSE_SOCKET, in_out='INPUT', socket_type='NodeSocketFloat')
        s.default_value = -1.0
        s.hide_value = True
    gi = next((n for n in g.nodes if n.bl_idname == 'NodeGroupInput'), None)
    if gi is None:
        gi = g.nodes.new('NodeGroupInput')
    return gi.outputs[COARSE_SOCKET]


def _plumb(tree, src, done, memo):
    """src (a material's level) into every weather node of tree, and through the level input into every group under
    it that holds one. A group that several materials share (the skins' CS2 Weapon Surface, a weapon's sticker
    groups) so reads the level of the material it is drawn in."""
    for n in list(tree.nodes):
        if n.bl_idname != 'ShaderNodeGroup' or n.node_tree is None:
            continue
        if n.node_tree.name == GROUP:
            _link(tree, src, n.inputs["Coarse"])
        elif n.node_tree.name != UV_GROUP and _holds_weather(n.node_tree, memo):
            g = n.node_tree
            inner = _coarse_input(g)
            sock = n.inputs.get(COARSE_SOCKET)
            if sock is not None:
                _link(tree, src, sock)
            if g.name not in done:
                done.add(g.name)
                old = g.nodes.get(COARSE_NODE)          # 2.1.0 kept one level inside the shared group
                if old is not None:
                    g.nodes.remove(old)
                _plumb(g, inner, done, memo)


def _feed_coarse(mat, img):
    """The material's level in an image node of its own tree, linked to every weather node the material draws."""
    tree = mat.node_tree
    c = tree.nodes.get(COARSE_NODE)
    if c is None:
        c = tree.nodes.new('ShaderNodeTexImage')
        c.name = c.label = COARSE_NODE
        c.interpolation = 'Linear'
        c.hide = True
        out = next((n for n in tree.nodes if n.bl_idname == 'ShaderNodeOutputMaterial'), None)
        c.location = (out.location.x - 300, out.location.y - 300) if out is not None else (0.0, -400.0)
    if c.image != img:
        c.image = img
    _plumb(tree, c.outputs["Color"], set(), {})


def _reaches_weather(mat):
    return any(_is(n, GROUP) for t in _trees(mat) for n in t.nodes)


def _skin_signature(obj):
    return "%s|%s|%s|%s" % (obj.get("cs2_skin_compmat", ""), obj.get("cs2_skin_wear", ""), obj.get("cs2_skin_seed", ""),
                            len(obj.material_slots))


def _bake_coarse(obj, todo):
    """Bake the colour of materials made by nodes (skins), without their stickers (the game's level is the paint's
    own), and keep its 64 pixel level. todo: [material]. Returns {material: level image}. A bake that fails is
    not tried again until the skin changes."""
    global _QUIET
    from .materials import AO_MIX
    from .weapon_layer import find_wrapper_node
    out = {}
    if not todo:
        return out
    sig = _skin_signature(obj)
    wm = bpy.context.window_manager
    win = bpy.context.window or (wm.windows[0] if wm is not None and len(wm.windows) else None)
    scene = bpy.context.scene
    view_layer = bpy.context.view_layer
    keep = {"engine": scene.render.engine, "samples": scene.cycles.samples if hasattr(scene, "cycles") else None,
            "active": view_layer.objects.active, "selected": [o for o in view_layer.objects if o.select_get()],
            "wet": obj.cs2studio_wet, "frost": obj.cs2studio_frost}
    images, restore, seen = {}, [], set()
    try:
        _QUIET = True
        obj.cs2studio_wet = 0.0
        obj.cs2studio_frost = 0.0
        _QUIET = False
        scene.render.engine = 'CYCLES'
        scene.cycles.samples = 1
        for mat in todo:
            for tree in _trees(mat):
                for node in tree.nodes:
                    if _is(node, GROUP) and node.as_pointer() not in seen:
                        seen.add(node.as_pointer())
                        restore.append((node.inputs["Bake"], node.inputs["Bake"].default_value))
                        node.inputs["Bake"].default_value = 1.0
            wrap = find_wrapper_node(mat)
            if wrap is not None and not wrap.mute:
                wrap.mute = True
                restore.append(("mute", wrap))
        # Cycles bakes into the active image node of every material of the object
        for mat in {s.material for s in obj.material_slots if s.material is not None and s.material.node_tree}:
            mt = mat.node_tree
            mix = mt.nodes.get(AO_MIX)
            if mix is not None and mix.inputs[0].links:
                src = mix.inputs[0].links[0].from_socket
                mt.links.remove(mix.inputs[0].links[0])
                restore.append(("link", mt, src, mix.inputs[0], mix.inputs[0].default_value))
                mix.inputs[0].default_value = 1.0
            img = bpy.data.images.new("CS2 Bake " + mat.name, BAKE_SIZE, BAKE_SIZE, float_buffer=True)
            images[mat.name] = img
            restore.append(("active", mt, mt.nodes.active.name if mt.nodes.active is not None else None))
            tex = mt.nodes.new('ShaderNodeTexImage')
            tex.image = img
            mt.nodes.active = tex
            restore.append(("node", mt, tex))
        for o in view_layer.objects:
            o.select_set(o == obj)
        view_layer.objects.active = obj
        override = dict(active_object=obj, object=obj, selected_objects=[obj], selected_editable_objects=[obj])
        if win is not None:
            override.update(window=win, screen=win.screen)
        with bpy.context.temp_override(**override):
            bpy.ops.object.bake(type='DIFFUSE', pass_filter={'COLOR'}, margin=4, use_clear=True)
        for mat in todo:
            coarse = _coarse_image("CS2 Coarse " + mat.name, _lum_of(images[mat.name]))
            coarse["cs2_coarse_of"] = sig
            out[mat] = coarse
            if "cs2_wx_bake_failed" in mat:
                del mat["cs2_wx_bake_failed"]
    except Exception as e:
        print("CS2 weather: colour bake failed:", e)
        for mat in todo:
            mat["cs2_wx_bake_failed"] = sig
    finally:
        for r in reversed(restore):
            kind = r[0] if isinstance(r[0], str) else None
            try:
                if kind == "node":
                    r[1].nodes.remove(r[2])
                elif kind == "active":
                    prev = r[1].nodes.get(r[2]) if r[2] else None
                    if prev is not None:
                        r[1].nodes.active = prev
                elif kind == "link":
                    r[1].links.new(r[2], r[3])
                    r[3].default_value = r[4]
                elif kind == "mute":
                    r[1].mute = False
                else:
                    r[0].default_value = r[1]
            except Exception as e:
                print("CS2 weather: restore after the colour bake:", e)
        for img in images.values():
            bpy.data.images.remove(img)
        scene.render.engine = keep["engine"]
        if keep["samples"] is not None:
            scene.cycles.samples = keep["samples"]
        for o in view_layer.objects:
            o.select_set(o in keep["selected"])
        view_layer.objects.active = keep["active"]
        _QUIET = True
        obj.cs2studio_wet = keep["wet"]
        obj.cs2studio_frost = keep["frost"]
        _QUIET = False
    return out


def _coarse(obj, bake_now):
    """Every weather node of the object gets the 64 pixel level of its material's colour. The sticker gap material
    (transparent but where stickers cross it) takes the level of the weapon's own material and is never baked."""
    from .weapon_layer import _is_gap
    mats = []
    for slot in obj.material_slots:
        m = slot.material
        if m is not None and m.node_tree is not None and m not in mats and _reaches_weather(m):
            mats.append(m)
    sig = _skin_signature(obj)
    ready, todo = {}, []
    for m in mats:
        if _is_gap(m):
            continue
        img = _texture_coarse(m)
        if img is None:
            have = bpy.data.images.get("CS2 Coarse " + m.name)
            if have is not None and have.get("cs2_coarse_of") == sig:
                img = have
            elif m.get("cs2_wx_bake_failed") != sig:
                todo.append(m)
        if img is not None:
            ready[m] = img
    if todo and bake_now:
        ready.update(_bake_coarse(obj, todo))
    main = next(iter(ready.values()), None)
    for m in mats:
        img = main if _is_gap(m) else ready.get(m)
        if img is not None:
            _feed_coarse(m, img)


# ---------------------------------------------------------------------- putting it in place

def attach(obj, src=None, bake=True):
    """Put the weather groups in the object's materials (once), with the per-triangle scales and the colour's
    64 pixel level."""
    src = src or obj
    g = group()
    ug = uv_group()
    _texel_attrs(obj)
    character = _character(obj, src)
    wired = set()
    for slot in obj.material_slots:
        skin = character and _skin(slot.material)
        for tree in _trees(slot.material):
            if tree.as_pointer() in wired:          # a group two of the item's materials share: set up once
                continue
            wired.add(tree.as_pointer())
            for bsdf in [n for n in tree.nodes if n.bl_idname == 'ShaderNodeBsdfPrincipled']:
                node = bsdf.inputs["Roughness"].links[0].from_node if _fed(bsdf) else _insert(tree, bsdf, g)
                _wire(tree, bsdf, node, character, skin)
            _distort(tree, ug, character)
    if _frost_used(src):
        _coarse(obj, bake and not _busy())


def _busy():
    """Rendering, playing or not in Object Mode: no bake now (the next check does it)."""
    screen = getattr(bpy.context, "screen", None)
    return (bpy.app.is_job_running('RENDER') or (screen is not None and screen.is_animation_playing)
            or getattr(bpy.context, "mode", 'OBJECT') != 'OBJECT')


def _drive(part, src):
    """part's weather properties follow src's."""
    ad = part.animation_data or part.animation_data_create()
    for prop in PROPS:
        fc = ad.drivers.find(prop)
        if fc is not None and fc.driver.variables and fc.driver.variables[0].targets[0].id == src:
            if not fc.driver.is_valid:          # flagged while the add-on was off (reinstall, file opened first)
                fc.driver.is_valid = True
            continue
        if fc is not None:
            ad.drivers.remove(fc)
        fc = part.driver_add(prop)
        drv = fc.driver
        drv.type = 'AVERAGE'
        var = drv.variables.new()
        var.type = 'SINGLE_PROP'
        var.targets[0].id_type = 'OBJECT'
        var.targets[0].id = src
        var.targets[0].data_path = prop


def _animated(src, props):
    ad = src.animation_data
    act = ad.action if ad is not None else None
    if act is None:
        return False
    from .sequence import _fcurves
    return any(fc.data_path in props for fc in _fcurves(act))


def _in_use(src):
    return src.cs2studio_wet > 0.0 or src.cs2studio_frost > 0.0 or _animated(src, ("cs2studio_wet", "cs2studio_frost"))


def _frost_used(src):
    return src.cs2studio_frost > 0.0 or _animated(src, ("cs2studio_frost",))


def undrive(obj):
    """obj's weather properties stop following another object (gloves leaving a viewmodel)."""
    ad = obj.animation_data
    if ad is None:
        return
    for prop in PROPS:
        fc = ad.drivers.find(prop)
        if fc is not None:
            ad.drivers.remove(fc)


_WATCH = set()          # names of the materials and node trees the weather is in


def apply(src, bake=True, parts=None):
    """Weather on src and its family (or parts): the groups in their materials, their properties driven by src."""
    for part in (family(src) if parts is None else parts):
        attach(part, src, bake)
        if part != src:
            _drive(part, src)
        for slot in part.material_slots:
            for tree in _trees(slot.material):
                if not tree.is_embedded_data:       # a material's own tree is watched through the material
                    _WATCH.add(tree.name)
                for node in tree.nodes:
                    if _is(node, GROUP):
                        img = _albedo_image(node)
                        if img is not None:
                            _WATCH.add(img.name)         # glove bakes change their images' pixels
            if slot.material is not None:
                _WATCH.add(slot.material.name)
    src["cs2_wx_ready"] = VERSION


def set_values(src, wet=None, frost=None):
    global _QUIET
    _QUIET = True
    try:
        if wet is not None:
            src.cs2studio_wet = wet
        if frost is not None:
            src.cs2studio_frost = frost
    finally:
        _QUIET = False
    if _in_use(src):
        apply(src)


# ---------------------------------------------------------------------- keeping it in place

_QUIET = False
_PENDING = [False]


def _changed(self, context):
    if _QUIET:
        return
    src = source_of(self) or self
    if src != self:
        return
    if _in_use(src):
        try:
            if src.get("cs2_wx_ready") != VERSION:
                apply(src, bake=False)      # once; the materials read the values live afterwards
            if not _PENDING[0]:
                _PENDING[0] = True
                bpy.app.timers.register(heal, first_interval=0.5)    # the colour bake once the value settles
        except Exception as e:
            print("CS2 weather:", e)


def heal():
    """Skins, glove bakes, stickers and viewmodel rebuilds make new materials and arms: give them the weather again."""
    _PENDING[0] = False
    if bpy.data.node_groups.get(GROUP) is None:
        return None
    if _busy():
        return 1.0
    # one pass over the scene: every mesh to the item it belongs to
    items = {}
    for o in list(bpy.data.objects):
        if o.type != 'MESH' or _under_charm(o):
            continue
        try:
            src = source_of(o)
        except Exception:
            src = None
        if src is not None:
            items.setdefault(src.name, (src, []))[1].append(o)
    for src, parts in items.values():
        try:
            if _in_use(src):
                if src.type == 'MESH' and src not in parts:
                    parts.append(src)
                apply(src, parts=parts)
        except Exception as e:
            print("CS2 weather: %s: %s" % (src.name, e))
    return None


_SIGNATURE = [None]


@bpy.app.handlers.persistent
def _on_update(scene, depsgraph):
    if _PENDING[0] or bpy.data.node_groups.get(GROUP) is None:
        return
    sig = (len(bpy.data.objects), len(bpy.data.materials), len(bpy.data.node_groups))
    shading = any(isinstance(u.id, (bpy.types.Material, bpy.types.NodeTree, bpy.types.Image)) and u.id.name in _WATCH
                  and (u.is_updated_shading or isinstance(u.id, bpy.types.Image)) for u in depsgraph.updates)
    if sig == _SIGNATURE[0] and not shading:
        return
    _SIGNATURE[0] = sig
    _PENDING[0] = True
    bpy.app.timers.register(heal, first_interval=0.5)


@bpy.app.handlers.persistent
def _on_load(_dummy=None, _dummy2=None):
    bpy.app.timers.register(heal, first_interval=0.5)


# ---------------------------------------------------------------------- UI

def _slider(row, owner, prop, icon):
    row.label(text="", icon=icon)
    row.prop(owner, prop, slider=True)


def draw(layout, obj):
    src = source_of(obj)
    if src is None:
        return
    box = layout.box()
    col = box.column(align=True)
    row = col.row(align=True)
    _slider(row, src, "cs2studio_wet", 'MOD_FLUIDSIM')
    _slider(row, src, "cs2studio_frost", 'FREEZE')
    if src.cs2studio_wet > 0.0:
        row = col.row(align=True)
        row.prop(src, "cs2studio_drops")
        row.prop(src, "cs2studio_rain_animate", toggle=True, icon='PLAY')


def draw_row(layout, obj):
    """One row for the studio bar (its height stays the same with and without a selection)."""
    src = source_of(obj) if obj is not None else None
    row = layout.row(align=True)
    if src is None:
        row.enabled = False
        row.label(text="Wet", icon='MOD_FLUIDSIM')
        row.label(text="Frost", icon='FREEZE')
        return
    _slider(row, src, "cs2studio_wet", 'MOD_FLUIDSIM')
    _slider(row, src, "cs2studio_frost", 'FREEZE')
    sub = row.row(align=True)
    sub.enabled = src.cs2studio_wet > 0.0
    sub.prop(src, "cs2studio_drops")
    sub.prop(src, "cs2studio_rain_animate", text="", toggle=True, icon='PLAY')


def draw_import(layout, ui):
    row = layout.row(align=True)
    _slider(row, ui, "weather_wet", 'MOD_FLUIDSIM')
    _slider(row, ui, "weather_frost", 'FREEZE')


def apply_import(context, obj):
    """The New Imports wet and frost on a just imported item."""
    ui = getattr(context.window_manager, "cs2studio_ui", None)
    if ui is None or obj is None or (ui.weather_wet <= 0.0 and ui.weather_frost <= 0.0):
        return
    src = source_of(obj) or obj
    try:
        set_values(src, ui.weather_wet, ui.weather_frost)
    except Exception as e:
        print("CS2 weather:", e)


def register():
    T = bpy.types.Object
    T.cs2studio_wet = FloatProperty(
        name="Wet", default=0.0, min=0.0, max=1.0, subtype='FACTOR', update=_changed,
        description="Rain on the item: darker porous parts, glossy surfaces and running drops, as in the game")
    T.cs2studio_frost = FloatProperty(
        name="Frost", default=0.0, min=0.0, max=2.0, soft_max=1.0, update=_changed,
        description="White frost on the item. 1 is the game's frozen map, up to 2 adds more. Gloves and arms take "
                    "no frost while they are wet")
    T.cs2studio_drops = FloatProperty(
        name="Drops", default=0.0, min=0.0, soft_max=10.0, step=10, precision=2, unit='TIME_ABSOLUTE',
        update=_changed, description="Moves the raindrops along their 10 second cycle")
    T.cs2studio_rain_animate = BoolProperty(
        name="Animate", default=False, update=_changed,
        description="Run the raindrops with the timeline")
    bpy.app.handlers.depsgraph_update_post.append(_on_update)
    bpy.app.handlers.load_post.append(_on_load)
    bpy.app.timers.register(heal, first_interval=0.5)


def unregister():
    if _on_update in bpy.app.handlers.depsgraph_update_post:
        bpy.app.handlers.depsgraph_update_post.remove(_on_update)
    if _on_load in bpy.app.handlers.load_post:
        bpy.app.handlers.load_post.remove(_on_load)
    for p in PROPS:
        delattr(bpy.types.Object, p)
