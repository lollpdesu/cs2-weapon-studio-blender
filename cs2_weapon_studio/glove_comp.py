"""Bake a CS2 glove finish into textures, as the game does: a translation of the csgo_customglove compositing
pass (decompiled with Source 2 Viewer) to numpy.

The game runs the pass once per output (g_nOutputMode): 0 albedo, 1 normal (+ roughness), 2 metalness / cloth,
3 ambient occlusion, 4 roughness. Here one call computes all of them at the layer mask's resolution:

    albedo     linear RGB
    normal     unit tangent-space vectors (x, y, z), y as Blender's normal maps expect
    rough, metal, cloth, ao   0..1

Material values come from the finish's .vmat; values it leaves out use the shader's defaults, and values the
shader computes (texture transforms, black point compensation, albedo levels, effective wear) are evaluated
from the expressions in glove_params.
"""

import numpy as np

from . import composite as cp
from . import glove_params
from . import textures as tx
from . import vfx_expr

LUM = np.array([0.2125000059604645, 0.7153999805450439, 0.07209999859333038], np.float32)
BLUR_TAPS = ((0.0, 0.0, 0.31972789764404296875), (-1.0, -1.0, 0.051020406186580657958984375),
             (-1.0, 0.0, 0.119047619402408599853515625), (-1.0, 1.0, 0.051020406186580657958984375),
             (0.0, -1.0, 0.119047619402408599853515625), (0.0, 1.0, 0.119047619402408599853515625),
             (1.0, -1.0, 0.051020406186580657958984375), (1.0, 0.0, 0.119047619402408599853515625),
             (1.0, 1.0, 0.051020406186580657958984375))
CORNERS = ((-1.0, -1.0), (-1.0, 1.0), (1.0, 1.0), (1.0, -1.0))
TEXEL = 0.0009765625          # 1 / 1024


# ---------------------------------------------------------------------- parameters

def params(game, vmat, wear, overrides=None):
    """{name: 4-tuple} of every shader parameter for this finish at item float `wear`. overrides: values the
    finish's composite material rolls from the item's pattern."""
    mat = cp.material_params(game, vmat) or {}
    var = {}
    for name, (default, _expr) in glove_params.PARAMS.items():
        if default is not None:
            var[name] = tuple(default)
    for k, v in mat.items():
        if k.startswith("__") or isinstance(v, str):
            continue
        var[k] = tuple(v) if isinstance(v, (list, tuple)) else (float(v),) * 4
    for k, v in (overrides or {}).items():
        var[k] = tuple((list(v) + [0.0] * 4)[:4]) if isinstance(v, (list, tuple)) else (float(v),) * 4
    # the item's float drives the wear; the shader raises it to g_fWearExponent
    var["g_fWearProgress"] = (float(wear),) * 4
    out = dict(var)
    for name, (_default, expr) in glove_params.PARAMS.items():
        if expr and name not in ("g_bPattern", "g_nOutputMode"):
            try:
                out[name] = tuple(vfx_expr.evaluate(bytes.fromhex(expr), var, {}))
            except Exception as e:
                print("CS2 gloves: expression for %s not evaluated: %s" % (name, e))
    out["g_bPattern"] = (float(bool(mat.get("F_PATTERN"))),) * 4
    return out, mat


# ---------------------------------------------------------------------- sampling

def _load(game, path, cache):
    """Texture as float32 (h, w, 4), 0..1, top row first."""
    if path not in cache:
        arr, _info = tx.decode(game, path)
        a = arr.astype(np.float32)
        if a.ndim == 2:
            a = a[..., None]
        if a.shape[2] < 4:
            a = np.concatenate([a, np.ones(a.shape[:2] + (4 - a.shape[2],), np.float32) * 255.0], -1)
        cache[path] = a / 255.0
    return cache[path]


def sample(tex, u, v):
    """Bilinear, wrapping (the shader's trilinear wrap sampler without mips)."""
    h, w = tex.shape[:2]
    flat = tex.reshape(-1, tex.shape[2])
    x = u * w - 0.5
    y = v * h - 0.5
    x0 = np.floor(x)
    y0 = np.floor(y)
    fx = (x - x0)[..., None]
    fy = (y - y0)[..., None]
    x0 = x0.astype(np.int32) % w
    y0 = y0.astype(np.int32) % h
    x1 = x0 + 1
    x1[x1 == w] = 0
    y1 = y0 + 1
    y1[y1 == h] = 0
    y0 *= w
    y1 *= w
    top = flat.take(y0 + x0, 0) * (1 - fx) + flat.take(y0 + x1, 0) * fx
    bot = flat.take(y1 + x0, 0) * (1 - fx) + flat.take(y1 + x1, 0) * fx
    return top * (1 - fy) + bot * fy


def sample_point(tex, u, v):
    h, w = tex.shape[:2]
    return tex[np.floor(v * h).astype(np.int64) % h, np.floor(u * w).astype(np.int64) % w]


def _blurred(tex, cache, key):
    """A softened copy for the shader's mip-biased pattern read (one 3x3 box pass)."""
    if key not in cache:
        acc = np.zeros_like(tex)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                acc += np.roll(np.roll(tex, dy, 0), dx, 1)
        cache[key] = acc / 9.0
    return cache[key]


# ---------------------------------------------------------------------- helpers (GLSL)

def sat(x):
    return np.clip(x, 0.0, 1.0)


def mix(a, b, t):
    return a + (b - a) * t


def smoothstep(e0, e1, x):
    t = sat((x - e0) / np.where(np.abs(e1 - e0) < 1e-12, 1e-12, e1 - e0))
    return t * t * (3.0 - 2.0 * t)


def lum(c):
    return c @ LUM


def normalize(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-20)


def srgb_to_lin(c):
    c = np.asarray(c, np.float32)
    return np.where(c <= 0.04045, c * 0.077399380505084991455078125,
                    np.power(np.maximum(c * 0.947867333889007568359375 + 0.052132703363895416259765625, 0.0), 2.4))


def hemi_decode(r, g):
    x = (r + g) - 1.00392162799835205078125
    y = r - g
    return normalize(np.stack([x, y, (1.0 - np.abs(x)) - np.abs(y)], -1))


def _diff(a, axis, n):
    """dFdx / dFdy over the composited texels (forward differences), always over 1/1024 of the sheet (n texels) so the
    worn edges look the same at every bake resolution."""
    k = max(1, n // 1024)
    a = np.moveaxis(a, axis, 0)
    d = np.zeros_like(a)
    d[:-k] = a[k:] - a[:-k]
    d[-k:] = d[-k - 1]
    if n < 1024:
        d *= n / 1024.0
    return np.moveaxis(d, 0, axis)


def ddx(a, n):
    return _diff(a, 1, n)


def ddy(a, n):
    return _diff(a, 0, n)


def _resaturate(base, direction_src, lum_of, amount):
    """The shader's saturation tool: positive amounts push `base` towards the hue of `direction_src` scaled
    to luminance `lum_of`, negative amounts desaturate towards grey."""
    if np.all(amount <= 0.0):
        return mix(base, np.repeat(lum_of[..., None], 3, -1), (-amount)[..., None])
    v = normalize(direction_src * lum(direction_src)[..., None]) - 0.577
    s = sat(normalize(v) * 2.0 + 1.0)
    sl = s * LUM
    strength = sat(amount * np.power(np.abs(v @ np.array([0.577, 0.577, 0.577], np.float32)), 0.2))
    target = s * (lum_of / np.maximum(sl.sum(-1), 1e-20))[..., None]
    pos = mix(base, target, strength[..., None])
    neg = mix(base, np.repeat(lum_of[..., None], 3, -1), (-amount)[..., None])
    return np.where((amount > 0.0)[..., None], pos, neg)


# ---------------------------------------------------------------------- the pass

def composite(game, vmat, wear=0.1, size=None, overrides=None, cache=None, rows=None, prep=None):
    """All outputs of the glove pass for one finish. Returns a dict of arrays (top row first).
    rows: only these rows (first, end) of the sheet; prep: params() computed before. The textures are read into
    `cache` on the first call, so further calls can run in threads."""
    P, mat = prep or params(game, vmat, wear, overrides)
    f = lambda n: float(P.get(n, (0.0,) * 4)[0])
    vec = lambda n, k=4: np.array(P.get(n, (0.0,) * 4)[:k], np.float32)
    T = {k: v for k, v in mat.items() if isinstance(v, str) and k.startswith("g_t")}
    cache = {} if cache is None else cache
    mask_tex = _load(game, T["g_tLayerMask"], cache)
    H = W = int(size or mask_tex.shape[0])
    r0, r1 = rows or (0, H)
    last = min(H, r1 + max(1, H // 1024) + 1) if r1 < H else H      # a few rows more for the derivatives
    Hb = last - r0
    u = ((np.arange(W, dtype=np.float32) + 0.5) / W)[None, :].repeat(Hb, 0)
    v = ((np.arange(r0, last, dtype=np.float32) + 0.5) / H)[:, None].repeat(W, 1)

    m = sample(mask_tex, u, v)
    a, b, c = m[..., 0], m[..., 1], m[..., 2]

    def L(fmt, comp=0):
        """Per-layer parameter blended by the layer mask: mix(mix(mix(p1, p2, R), p3, G), p4, B)."""
        vals = [float(P.get(fmt % i, (0.0,) * 4)[comp]) for i in range(1, 5)]
        return mix(mix(mix(vals[0], vals[1], a), vals[2], b), vals[3], c)

    def Ltex(name, uu, vv):
        s = [sample(_load(game, T["%s%d" % (name, i)], cache), uu, vv) for i in range(1, 5)]
        return mix(mix(mix(s[0], s[1], a[..., None]), s[2], b[..., None]), s[3], c[..., None])

    wearp = f("g_fWearProgress")
    flip = f("g_fFlipFixup")
    metal_d = L("g_fDetailMetalness%d")
    dmg_lo, dmg_hi = L("g_vDamageLevels%d", 0), L("g_vDamageLevels%d", 1)
    dmg_sat = L("g_fDamageSaturation%d")
    edge_w = L("g_fDamageNormalEdgeWidth%d")
    det_grunge = L("g_fDetailGrunge%d")
    grime_sat = L("g_fGrimeSaturation%d")
    uflip = u * flip

    surf = sample(_load(game, T["g_tSurface"], cache), u, v)
    sR, sG, sB, sA = surf[..., 0], surf[..., 1], surf[..., 2], surf[..., 3]
    curv = np.power(np.maximum(sR, 0.0), L("g_fCurvaturePower%d"))

    dscale = L("g_fDetailScale%d")
    du, dv = u * dscale, v * dscale
    dets = []
    for i in range(1, 5):
        d = sample(_load(game, T["g_tDetail%d" % i], cache), du, dv).copy()
        d[..., :2] = f("g_fDetailBlackPoint%d" % i) + d[..., :2] * f("g_fDetailBlackPointCompensation%d" % i)
        dets.append(d)
    det = mix(mix(mix(dets[0], dets[1], a[..., None]), dets[2], b[..., None]), dets[3], c[..., None])
    d_x = f("g_fDetailBlackPoint1") + det[..., 0] * f("g_fDetailBlackPointCompensation1")
    d_y = f("g_fDetailBlackPoint1") + det[..., 1] * f("g_fDetailBlackPointCompensation1")
    d_z = det[..., 2]
    px0, px1 = vec("g_vPatternTexCoordXform0"), vec("g_vPatternTexCoordXform1")
    pu = uflip * px0[0] + v * px0[1] + px0[3] + ((d_y * 2.0) - 1.0) * TEXEL * f("g_fPatternDetailInfluence")
    pv = uflip * px1[0] + v * px1[1] + px1[3] + ((d_y * 2.0) - 1.0) * TEXEL * f("g_fPatternDetailInfluence")
    t = 1.0 - det[..., 3]
    rough_d = sat((L("g_fDetailRoughnessContrast%d") * (t * t * 0.85 - 0.35) + 0.5) * L("g_fDetailRoughnessBrightness%d"))
    inv_dx = 1.0 - d_x
    gx0, gx1 = vec("g_vGrungeTexCoordXform0"), vec("g_vGrungeTexCoordXform1")
    gu = u * gx0[0] + v * gx0[1] + gx0[3]
    gv = u * gx1[0] + v * gx1[1] + gx1[3]
    grunge = Ltex("g_tGrunge", gu, gv)
    grgb = grunge[..., :3]
    glum = lum(grgb)
    noise = sample(_load(game, T["g_tNoise"], cache), u * 2.0, v * 2.0)
    nt = sample(_load(game, T["g_tNormal"], cache), u, v)
    nb = hemi_decode(nt[..., 0], nt[..., 1])
    dnt = Ltex("g_tDetailNormal", du, dv)
    nd = hemi_decode(dnt[..., 0], dnt[..., 1])
    dmn = Ltex("g_tDamageNormal", du, dv)

    # colour index: 8 bins of the mask's alpha, blurred over 9 point taps
    mask_a = mask_tex[..., 3]
    cw = np.zeros((8, Hb, W), np.float32)
    blur = f("g_fColorMaskBlur")
    for ox, oy, wgt in BLUR_TAPS:
        aa = sample_point(mask_tex[..., 3:4], u + ox * TEXEL * blur, v + oy * TEXEL * blur)[..., 0]
        idx = np.floor(aa * 8.0).astype(np.int64)
        for k in range(8):
            cw[k] += wgt * (idx == k)
    del mask_a

    tints = np.stack([vec("g_vColorTint%d" % k, 3) for k in range(1, 9)])
    pattern_on = f("g_bPattern") != 0.0
    mode = int(round(f("g_nPatternMode")))
    thick_p = f("g_fPaintThickness")
    if pattern_on:
        rep = int(round(f("g_nPatternReplaceIndex")))
        pw = np.ones((Hb, W), np.float32) if mode in (1, 3) else cw[min(max(rep, 0), 7)]
        ptex = _load(game, T["g_tPattern"], cache)
        pat = sample(ptex, pu, pv)
        pR, pG, pB = pat[..., 0], pat[..., 1], pat[..., 2]
        if mode < 2:
            s = pR + pG + pB
            if thick_p > 0.0:
                pb = sample(_blurred(ptex, cache, "pattern_blur"), pu, pv)
                sp = f("g_fPaintShadowPower")
                prod = (mix(np.power(1.0 - pb[..., 0], sp), 1.0, pR) * mix(np.power(1.0 - pb[..., 1], sp), 1.0, pG)
                        * mix(np.power(1.0 - pb[..., 2], sp), 1.0, pB))
                shadow = np.power(np.maximum(mix(1.0, prod, pw), 0.0), 0.2)
            else:
                shadow = np.ones((Hb, W), np.float32)
            paint = sat(s) * pw * sat(thick_p - d_z * wearp ** 4)
            paint2 = paint * min(1.0, thick_p)
            sA2 = sA - paint2 * f("g_fPaintDurability")
            dy2 = mix(d_y, 0.5, paint)
            nd2 = mix(nd, np.array([0.0, 0.0, 1.0], np.float32), paint2[..., None])
            thick = s * thick_p
            pal = [int(round(x)) for x in P.get("g_vPatternPaletteIndices", (1, 1, 1, 1))[:4]]
            tp = lambda i: tints[min(max(i, 1), 8) - 1]
            pcol = mix(mix(mix(tp(pal[0]), tp(pal[1]), pR[..., None]), tp(pal[2]), pG[..., None]), tp(pal[3]), pB[..., None])
            rough2 = rough_d * mix(1.0, f("g_fPatternRoughnessBrightness"), paint2)
        else:
            sA2, dy2, nd2 = sA, d_y, nd
            thick = np.ones((Hb, W), np.float32)
            shadow = np.ones((Hb, W), np.float32)
            pcol = pat[..., :3]
            rough2 = rough_d
        metal = mix(metal_d, f("g_fPatternMetalness"), pw)
    else:
        metal, sA2, dy2, nd2 = metal_d, sA, d_y, nd
        pw = thick = shadow = np.ones((Hb, W), np.float32)
        pcol = np.zeros((Hb, W, 3), np.float32)
        rough2 = rough_d

    tint_srgb = np.einsum("khw,kc->hwc", cw, tints)
    tint_lin = srgb_to_lin(tint_srgb)
    pcol_lin = srgb_to_lin(pcol)
    w1 = curv * sA2
    cboost = L("g_fCurvatureWearBoost%d") * curv
    wm = sat(w1 * grunge[..., 3] + cboost)
    dmg = smoothstep(dmg_lo, dmg_hi, wm * wearp)
    ndmg = 1.0 - dmg
    dmg2 = sat(dmg + sat(smoothstep(dmg_lo, dmg_hi, wm * (wearp * 4.0))) * ndmg * d_z)
    if pattern_on:
        albedo0 = mix(tint_lin, mix(pcol_lin, tint_lin, dmg2[..., None]), pw[..., None])
    else:
        albedo0 = tint_lin
    alum = lum(albedo0)

    q1 = dy2 * curv
    q2 = d_x * curv
    q3 = sR + sG + sB
    q1x, q1y, q2x, q2y, q3x, q3y = ddx(q1, W), ddy(q1, H), ddx(q2, W), ddy(q2, H), ddx(q3, W), ddy(q3, H)
    a18 = np.maximum(albedo0, albedo0 * (1.0 + curv * 0.5)[..., None])
    edge1 = (1.0 - np.abs(q1x)) * (1.0 - np.abs(q1y)) * sat(np.abs(q1x) + np.abs(q1y))
    edge2 = (1.0 - np.abs(q2x)) * (1.0 - np.abs(q2y)) * sat(np.abs(q2x) + np.abs(q2y))
    r19 = np.minimum(1.0, mix(dy2, d_x, dmg2) + mix(edge1, edge2, dmg) * (1.0 - sat(np.abs(q3x))) * (1.0 - sat(np.abs(q3y))))
    l92 = r19 * LUM.sum()
    n95 = normalize(np.maximum(a18, 0.001))
    a10 = sat(n95 * np.minimum(l92 / lum(n95), 3.0 * l92 * a18.max(-1))[..., None])
    bleach = mix(wearp * sB * L("g_fWearBleaching%d") * mix(d_z, 0.0, sat(thick - 1.0)), L("g_fDamageBleaching%d"), dmg)
    grime = _resaturate(grgb, grgb, glum, grime_sat)
    a23 = a10 * grgb * 2.0
    c16 = mix(mix(a10, a23, (det_grunge * (1.0 + wearp * det_grunge) * ndmg)[..., None]),
              grime * (1.0 + L("g_fGrimeBrightness%d"))[..., None] * r19[..., None], bleach[..., None])
    c10 = _resaturate(c16, albedo0, lum(c16), dmg_sat)
    c69 = mix(c16, c10 * (1.0 + L("g_fDamageBrightness%d"))[..., None], dmg[..., None])
    gfac = smoothstep(0.45, 0.75, (1.0 - sR * sG * sG) * wearp) * (1.0 - alum * 0.5) * L("g_fGrungeMax%d")
    c12 = mix(c69, grgb * c69, gfac[..., None])

    # subtle hue variation over the noise texture
    half = lum(c12) * 0.5
    r_, g_, b_ = c12[..., 0], c12[..., 1], c12[..., 2]
    red_dom = (r_ > g_) & (r_ > b_)
    green_dom = ~red_dom & (g_ > r_) & (g_ > b_)
    k1 = np.array([0.6, 1.0, 0.0], np.float32)
    k2 = np.array([0.2, 0.6, 1.0], np.float32)
    zxy = np.stack([b_, r_, g_], -1)
    zyx = np.stack([b_, g_, r_], -1)
    yzx = np.stack([g_, b_, r_], -1)
    v109 = np.where((red_dom | green_dom)[..., None], k1 + zxy, k1)
    v125 = np.where(red_dom[..., None], k2 + zyx, np.where(green_dom[..., None], k2 + yzx, k2))
    amt = np.power(np.maximum(1.0 - alum, 0.0), 3.5) * 0.3 + np.linalg.norm(c12 - half[..., None], axis=-1) * 0.15 + 0.05
    h1 = _resaturate(c12, v125, half, amt)
    h2 = _resaturate(c12, v109, half, amt)
    g8 = np.power(sG, 8.0)
    c17 = sat(mix(mix(h1, h2, sat(g8 * noise[..., 0])[..., None]), c12, sat(noise[..., 2] * (0.5 + g8 * 0.5))[..., None]))

    # worn edges: where the damage changes over four nearby grunge taps
    acc = np.zeros((Hb, W, 2), np.float32)
    sumabs = np.zeros((Hb, W), np.float32)
    for cx, cy in CORNERS:
        k = TEXEL * edge_w * (1.0 + thick)
        gw = Ltex("g_tGrunge", gu + cx * k, gv + cy * k)[..., 3]
        x = dmg - smoothstep(dmg_lo, dmg_hi, sat(gw * w1 + cboost) * wearp)
        acc[..., 0] -= cx * x
        acc[..., 1] -= cy * x
        sumabs += np.abs(x)
    edge = sumabs * 0.25
    off = acc * (edge_w * 0.25)[..., None]
    if pattern_on and mode < 2:
        tt = TEXEL * thick_p * (1.0 - edge)
        pacc = np.zeros((Hb, W, 2), np.float32)
        ptex = _load(game, T["g_tPattern"], cache)
        for cx, cy in CORNERS:
            ps = sample(ptex, pu + cx * tt * 2.0, pv + cy * tt * 2.0)
            r2, g2, b2 = ps[..., 0], ps[..., 1], ps[..., 2]
            amount = (thick - (r2 + g2 + b2) * thick_p) * (sat(ndmg) * pw)
            keep = 1.0 - np.minimum(np.minimum(r2, b2 - np.minimum(r2, g2)), g2 - r2)
            pacc[..., 0] -= cx * amount * keep * 0.5
            pacc[..., 1] -= cy * amount * keep * 0.5
        rx0, rx1 = vec("g_vPatternTexRotationXform0"), vec("g_vPatternTexRotationXform1")
        pnx = (pacc[..., 0] * rx0[0] + pacc[..., 1] * rx0[1]) * flip * -1.0      # u > 0 on the whole sheet
        pny = pacc[..., 0] * rx1[0] + pacc[..., 1] * rx1[1]
    else:
        pnx = pny = 0.0

    ndam = hemi_decode(dmn[..., 0], dmn[..., 1])
    n24 = mix(nd2, ndam, dmg[..., None])
    con = L("g_fDetailNormalContrast%d")
    gr0, gr1 = vec("g_vGrungeTexRotationXform0"), vec("g_vGrungeTexRotationXform1")
    offx = -(off[..., 0] * gr0[0] + off[..., 1] * gr0[1])
    offy = off[..., 0] * gr1[0] + off[..., 1] * gr1[1]
    nx = nb[..., 0] + n24[..., 0] * con - offx + pnx
    ny = nb[..., 1] + n24[..., 1] * con - offy + pny
    normal = normalize(np.stack([nx, ny, nb[..., 2]], -1))

    metal_f = mix(mix(metal, L("g_fDamageMetalness%d"), dmg), L("g_fDamageEdgeMetalness%d"), edge)
    cloth = mix(L("g_fDetailCloth%d"), L("g_fDamageCloth%d"), np.maximum(dmg2, edge)) * (1.0 - metal_f)
    rough = mix(mix(mix(np.minimum(1.0, rough2), (1.0 - glum) + L("g_fGrungeRoughnessBrightness%d"), bleach),
                    sat((L("g_fDamageRoughnessContrast%d") * (inv_dx * inv_dx * 0.85 - 0.35) + 0.5)
                        * L("g_fDamageRoughnessBrightness%d")), dmg),
                L("g_fDamageEdgeRoughness%d"), edge)

    lv_t, lv_m = vec("g_vTextileAlbedoLevels", 3), vec("g_vMetallicTextileAlbedoLevels", 3)
    levels = mix(lv_t, lv_m, metal_f[..., None])
    n79 = normalize(np.maximum(0.0003, c17))
    target = mix(np.minimum(levels[..., 0], lum(mix(a10, a23, det_grunge[..., None]))), levels[..., 2],
                 sat(np.power(np.maximum(c17.max(-1), 0.0), levels[..., 1])))
    albedo = mix(c17, n79 * target[..., None] / n79.max(-1, keepdims=True), wearp)
    ao = sG * np.power(np.maximum(n24[..., 2], 0.0), 0.2) * (1.0 - sumabs * 0.05) * mix(shadow, 1.0, dmg)
    s_ = slice(0, r1 - r0)
    return {"albedo": albedo[s_].astype(np.float32), "normal": normal[s_].astype(np.float32),
            "rough": sat(rough[s_]).astype(np.float32), "metal": sat(metal_f[s_]).astype(np.float32),
            "cloth": sat(cloth[s_]).astype(np.float32), "ao": sat(ao[s_]).astype(np.float32),
            "sheen": f("g_flSheenScale")}
