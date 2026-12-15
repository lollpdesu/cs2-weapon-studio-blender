"""Bake one of CS2's newer glove finishes (gloves/paints/**/<kit>.vcompmat, glove_compositor) into textures:
a numpy translation of the csgo_customglove pass with S_BACKWARDS_COMPATIBILITY, S_ANISOTROPIC_GLOSS and S_TINT_ID
(decompiled with Source 2 Viewer).

The composite material rolls the placement from the item's pattern seed (layer UV offsets, pattern offset, damage
and grime placement) and runs the pass five times (g_nOutputMode 0-4). One call here computes everything:

    albedo (linear RGB), normal (tangent space, Blender's y), rough (x, y: anisotropic), metal, cloth, ao

Four material layers (g_tLayerId R/G/B, the rest is layer 4), each a surface over a substrate with its own
properties, colour adjust matrices, damage height, grime and burnishing; an eight colour tint ID (g_tTintId R,
smoothed over 3x3 texels) tints the surface and substrate; a pattern (optionally embossed puffy paint) lies on
top. Wear lowers the surface into the substrate along the damage height (g_vDamageMinMax), burnishes and dirties.
"""


import numpy as np

from . import composite as cp
from . import cs2data as cd
from . import glove2_params
from . import textures as tx
from . import vfx_expr
from .glove_comp import (LUM, hemi_decode, lum, mix, normalize, sample, sample_point, sat, smoothstep,
                         srgb_to_lin)

NEIGHBOURS = ((-1, -1), (0, -1), (1, -1), (-1, 0), (0, 0), (1, 0), (-1, 1), (0, 1), (1, 1))
LUM_BT601 = np.array([0.30000001192092896, 0.5899999737739563, 0.10999999940395355], np.float32)
# textures the GPU reads as sRGB (colour): their RGB is linearised, alpha stays as stored
SRGB = ("g_tSurface", "g_tSubstrate", "g_tGrime", "g_tPattern")


# ---------------------------------------------------------------------- parameters

def params(game, compmat, target_vmat, seed, wear, seed_alt=None):
    """{name: value} for the pass: every shader default, then the compositor template, the finish's own material,
    the wear and the rolled placement (as the composite material copies them), then the derived values."""
    ev = cp.evaluate(game, compmat, target_vmat, seed=seed, wear=wear, seed_alt=seed_alt)
    values = getattr(ev, "values", {})
    P = {}
    for name, (default, _e) in glove2_params.PARAMS.items():
        if default is not None:
            P[name] = tuple(default)
    for src in (ev.passes.get("g_tColor", {}), values.get("paint", {})):
        for k, v in src.items():
            if not k.startswith("__") and v is not None:
                P[k] = v if isinstance(v, str) else tuple(v) if isinstance(v, (list, tuple)) else (float(v),) * 4
    P["g_fWearProgress"] = (float(wear),) * 4
    for k, v in values.get("instance_params", {}).items():
        if v is not None and not isinstance(v, str):
            P[k] = tuple(v) if isinstance(v, (list, tuple)) else (float(v),) * 4
    # the pass decides by the hand ("left" attribute of the target material)
    P["g_bFlipFixup"] = (_num(ev.passes.get("g_tColor", {}).get("g_bFlipFixup") or 0.0),) * 4

    def texture_average(path):
        raw = game.read(path if path.endswith("_c") else path + "_c")
        return cd.texture_info(raw)["reflectivity"][:3] if raw else (1.0, 1.0, 1.0)
    base = dict(P)
    for name, (_default, expr) in glove2_params.PARAMS.items():
        if not expr or name.startswith("F_") or name in ("g_nOutputMode", "g_bPattern", "g_bPatternPaintLayer",
                                                            "g_bPatternPaintEmboss"):
            continue
        try:
            P[name] = vfx_expr.evaluate(bytes.fromhex(expr), base, {}, texture_average,
                                        matrix=name.startswith("g_m"))
        except Exception as e:
            print("CS2 gloves: expression for %s not evaluated: %s" % (name, e))
    # these read the shader's feature switches (F_PATTERN, F_PATTERN_PAINT, F_PUFFY_PAINT)
    for flag, feature in (("g_bPattern", "F_PATTERN"), ("g_bPatternPaintLayer", "F_PATTERN_PAINT"),
                          ("g_bPatternPaintEmboss", "F_PUFFY_PAINT")):
        P[flag] = (float(bool(_num(P.get(feature, 0)))),) * 4
    return P


def _num(v):
    if isinstance(v, (list, tuple)):
        return float(v[0]) if not isinstance(v[0], (list, tuple)) else 0.0
    try:
        return float(v)
    except (TypeError, ValueError):
        return 0.0


# ---------------------------------------------------------------------- the pass

def composite(game, compmat, target_vmat, seed=0, wear=0.1, size=1024, seed_alt=None, cache=None, rows=None, prep=None):
    """rows, prep, cache: as for glove_comp.composite."""
    P = prep or params(game, compmat, target_vmat, seed, wear, seed_alt)
    f = lambda n: _num(P.get(n, 0.0))
    vec = lambda n, k=4: np.array((list(P.get(n, (0.0,) * 4)) + [0.0] * 4)[:k], np.float32)
    cache = {} if cache is None else cache        # decoded textures, shared by both hands

    def tex(name):
        path = P.get(name)
        if not isinstance(path, str) or not path:
            return None
        if path not in cache:
            arr, _info = tx.decode(game, path)
            a = arr.astype(np.float32) / 255.0
            if a.ndim == 2:
                a = a[..., None]
            if a.shape[2] < 4:
                a = np.concatenate([a, np.ones(a.shape[:2] + (4 - a.shape[2],), np.float32)], -1)
            if name.rstrip("1234").startswith(SRGB) and "Properties" not in name and "Normal" not in name:
                a = a.copy()
                a[..., :3] = srgb_to_lin(a[..., :3])
            cache[path] = a
        return cache[path]

    def samp(name, uu, vv, default=(0.0, 0.0, 0.0, 0.0)):
        t = tex(name)
        if t is None:
            return np.broadcast_to(np.array(default, np.float32), uu.shape + (4,)).copy()
        return sample(t, uu, vv)

    H = W = int(size)
    r0, r1 = rows or (0, H)
    last = min(H, r1 + 2) if r1 < H else H                          # more rows for the derivatives
    Hb = last - r0
    u = ((np.arange(W, dtype=np.float32) + 0.5) / W)[None, :].repeat(Hb, 0)
    v = ((np.arange(r0, last, dtype=np.float32) + 0.5) / H)[:, None].repeat(W, 1)
    texel = 1.0 / W
    k5625 = 0.00048828125 / texel
    wearp = f("g_fWearProgress")

    # layer weights
    lid = samp("g_tLayerId", u, v)
    s3 = lid[..., 0] + lid[..., 1] + lid[..., 2]
    w4 = np.maximum(0.0, 1.0 - s3)
    den = np.maximum(s3 + w4, 1e-8)
    Wl = [lid[..., 0] / den, lid[..., 1] / den, lid[..., 2] / den, w4 / den]
    on = [w > 0.0 for w in Wl]

    def wsum(fmt, comp=None):
        """sum over layers of param * weight (the shader accumulates layers with weight > 0)."""
        out = 0.0
        for i in range(4):
            val = P.get(fmt % (i + 1), (0.0,) * 4)
            x = float(val[comp]) if comp is not None else _num(val)
            out = out + x * Wl[i]
        return out

    def wlast(fmt, as_bool=False):
        """value of the last layer with weight > 0 (times its weight): how the shader carries a few values."""
        out = np.zeros((Hb, W), np.float32)
        for i in range(4):
            x = _num(P.get(fmt % (i + 1), 0.0))
            out = np.where(on[i], (float(x != 0.0) if as_bool else x * Wl[i]), out)
        return out

    def wtex(fmt, uvs):
        acc = 0.0
        for i in range(4):
            acc = acc + samp(fmt % (i + 1), *uvs[i]) * Wl[i][..., None]
        return acc

    def wmat(fmt):
        return [np.array(P.get(fmt % (i + 1), np.eye(4).tolist()), np.float32) for i in range(4)]

    def apply_mats(mats, rgb):
        """Sum over layers of weight * (matrix rows . (rgb, 1)) (the shader blends the matrices by weight)."""
        c4 = np.concatenate([rgb, np.ones(rgb.shape[:2] + (1,), np.float32)], -1)
        out = 0.0
        for i in range(4):
            out = out + np.einsum("hwk,jk->hwj", c4, mats[i])[..., :3] * Wl[i][..., None]
        return out

    # texture coordinates (vertex stage)
    uvs = []
    for i in range(4):
        sc, off = vec("g_vUvScale%d" % (i + 1)), vec("g_vUvOffset%d" % (i + 1))
        uvs.append((u * sc[0] + off[0], v * sc[1] + off[1]))
    dx0, dx1 = vec("g_vDamageTexCoordXform0"), vec("g_vDamageTexCoordXform1")
    gx0, gx1 = vec("g_vGrimeTexCoordXform0"), vec("g_vGrimeTexCoordXform1")
    du_, dv_ = u * dx0[0] + v * dx0[1] + dx0[3], u * dx1[0] + v * dx1[1] + dx1[3]
    gu_, gv_ = u * gx0[0] + v * gx0[1] + gx0[3], u * gx1[0] + v * gx1[1] + gx1[3]
    uf = -u if f("g_bFlipFixup") != 0.0 else u
    px0, px1 = vec("g_vPatternTexCoordXform0"), vec("g_vPatternTexCoordXform1")
    pu0, pv0 = uf * px0[0] + v * px0[1] + px0[3], uf * px1[0] + v * px1[1] + px1[3]
    pscale = vec("g_vPatternTexCoordScale")
    pdist = (f("g_fPatternNormalDistortion") * pscale[0], f("g_fPatternNormalDistortion") * pscale[1])

    # tint ID: eight bins, each smoothed over the 3x3 neighbourhood as the shader does
    tid = tex("g_tTintId")
    tw = [np.zeros((Hb, W), np.float32) for _ in range(8)]
    if tid is not None:
        th, tw_ = tid.shape[:2]
        idx = []
        for ox, oy in NEIGHBOURS:
            r = sample_point(tid, u + ox / tw_, v + oy / th)[..., 0]
            idx.append(np.ceil(r * 7.0).astype(np.int64))
        for k in range(8):
            ind = [(i == k).astype(np.float32) for i in idx]
            c = ind[4]
            vert = (c == ind[1]) & (c == ind[7])
            horz = (c == ind[3]) & (c == ind[5])
            blend = 0.03125 * (ind[0] + ind[2] + ind[6] + ind[8]) + 0.09375 * (ind[2] + ind[3] + ind[5] + ind[7]) + 0.5 * c
            tw[k] = np.where(vert | horz, c, blend)
    patcov = sum(float(_num(P.get("g_bId%dPattern" % (k + 1), 0)) != 0.0) * tw[k] for k in range(8))

    # normals of the layers' surface and substrate (x in alpha, y in green; R / B hold the roughness)
    SN = wtex("g_tSurfaceNormal%d", uvs)
    SubN = wtex("g_tSubstrateNormal%d", uvs)
    nS = hemi_decode(SN[..., 3], SN[..., 1])
    nSub = hemi_decode(SubN[..., 3], SubN[..., 1])

    # pattern
    pu, pv = pu0 - pdist[0] * nS[..., 0], pv0 - pdist[1] * nS[..., 1]
    pat = samp("g_tPattern", pu, pv)
    pprops = samp("g_tPatternProperties", pu, pv)
    psub = samp("g_tPattern", pu0 - pdist[0] * nSub[..., 0], pv0 - pdist[1] * nSub[..., 1])
    T = f("g_fPatternTranslucencyThreshold")
    pa = pat[..., 3].copy()
    emboss_on = f("g_bPatternPaintEmboss") != 0.0
    if emboss_on:
        pat[..., 3] = smoothstep(T, T + 0.039999999105930328369140625, pa)
        h9716 = sat(pa * (1.0 + T) - T)
    else:
        h9716 = pa

    # tint colours
    acc_rgb = np.zeros((Hb, W, 3), np.float32)
    acc_a = np.zeros((Hb, W), np.float32)
    for k in range(8):
        c = vec("g_vId%dColor" % (k + 1))
        acc_rgb += (c[:3] * c[3])[None, None, :] * tw[k][..., None]
        acc_a += c[3] * tw[k]
    has = acc_a > 0.0
    tint = np.where(has[..., None], acc_rgb / np.maximum(acc_a, 1e-8)[..., None], 1.0)
    tint_a = acc_a

    pattern_on = f("g_bPattern") != 0.0
    paint_layer = f("g_bPatternPaintLayer") != 0.0
    branch_a = pattern_on and not paint_layer
    respects = f("g_fPatternPaintRespectsTintMask") != 0.0

    # layer values
    grime_rgb = wtex("g_tGrime%d", [(gu_ * f("g_fGrimeUvScale%d" % (i + 1)), gv_ * f("g_fGrimeUvScale%d" % (i + 1)))
                                     for i in range(4)])[..., :3]
    grime_a = wsum("g_fGrimeTranslucency%d")
    dmg_tex = wtex("g_tDamage%d", [(du_ * f("g_fDamageUvScale%d" % (i + 1)), dv_ * f("g_fDamageUvScale%d" % (i + 1)))
                                   for i in range(4)])[..., 0]
    SubP = wtex("g_tSubstrateProperties%d", uvs)
    Sub = wtex("g_tSubstrate%d", uvs)
    SurfP = wtex("g_tSurfaceProperties%d", uvs)
    Surf = wtex("g_tSurface%d", uvs)
    bevel_emboss = wsum("g_fDamageBevelEmboss%d")
    height_soft = wsum("g_fDamageHeightBlendSoftness%d")
    bevel_soft = wsum("g_fDamageBevelBlendSoftness%d")
    burn_grime = wsum("g_fBurnishingGrime%d")
    grime_rb = wsum("g_fGrimeRoughnessBrightness%d")
    burn_cloth = wsum("g_fBurnishingCloth%d")
    burn_metal = wsum("g_fBurnishingMetalness%d")
    to_sub = sum(float(_num(P.get("g_bDamageBevelBlendToSubstrate%d" % (i + 1), 0)) != 0.0) * Wl[i] for i in range(4))
    bevel_cloth = wsum("g_fDamageBevelCloth%d")
    bevel_metal = wsum("g_fDamageBevelMetalness%d")
    bevel_aniso = wsum("g_fDamageBevelAnisotropy%d")
    bevel_rb = wsum("g_fDamageBevelRoughnessBrightness%d")
    sub_grime_mm = (wsum("g_vSubstrateGrimeMinMax%d", 0), wsum("g_vSubstrateGrimeMinMax%d", 1))
    surf_grime_mm = (wsum("g_vSurfaceGrimeMinMax%d", 0), wsum("g_vSurfaceGrimeMinMax%d", 1))
    sub_burn_mm = (wsum("g_vSubstrateBurnishingMinMax%d", 0), wsum("g_vSubstrateBurnishingMinMax%d", 1))
    surf_burn_mm = (wsum("g_vSurfaceBurnishingMinMax%d", 0), wsum("g_vSurfaceBurnishingMinMax%d", 1))
    sub_ctrans = wsum("g_fSubstrateCompositeColorTranslucency%d")
    dmg_mm = (wsum("g_vDamageMinMax%d", 0), wsum("g_vDamageMinMax%d", 1))
    burn_ns = wlast("g_fBurnishingNormalScale%d")
    surf_burn_rb = wlast("g_fSurfaceBurnishingRoughnessBrightness%d")
    sub_burn_rb = wlast("g_fSubstrateBurnishingRoughnessBrightness%d")
    use_tint = wlast("g_bDamageBevelUseTintMask%d", as_bool=True) > 0.5

    # tinting
    if branch_a:
        cov = patcov * pat[..., 3]
        z = (tint_a == 0.0).astype(np.float32)
        sp = psub[..., 3]
        r196 = np.where(tint_a > 0.0, sat(pat[..., 3] / np.maximum(tint_a, 1e-8)), z)
        sub_t = mix(tint, psub[..., :3], (np.maximum(z, sp) * cov)[..., None])
        sub_a = np.maximum(tint_a, sp * cov)
        surf_t = mix(tint, pat[..., :3], (r196 * cov)[..., None])
        surf_a = np.maximum(tint_a, pat[..., 3] * cov)
        surf_mask = Surf[..., 3] if respects else np.maximum(Surf[..., 3], cov)
        sub_mask = Sub[..., 3] if respects else np.maximum(Sub[..., 3], cov)
    else:
        cov = np.zeros((Hb, W), np.float32)
        sub_t, sub_a, surf_t, surf_a = tint, tint_a, tint, tint_a
        surf_mask = Surf[..., 3] if respects else np.maximum(Surf[..., 3], 0.0)
        sub_mask = Sub[..., 3] if respects else np.maximum(Sub[..., 3], 0.0)

    def colorize(base, trgb, a, py):
        mx, mn = trgb.max(-1), trgb.min(-1)
        satur = np.where(mx == 0.0, 0.0, (mx - mn) / np.where(mx == 0.0, 1.0, mx))
        L = lum(trgb)
        Lb = np.maximum(base @ LUM_BT601, 0.001)
        d = normalize(trgb) - 0.577
        s = sat(normalize(d) * 2.0 + 1.0)
        sl = (s * LUM).sum(-1)
        mul = mix(1.0, np.minimum(np.maximum(1.0 + 4.0 * (L - 0.5), mix(0.03, 0.134, py) / Lb), mix(0.9, 0.98, py) / Lb), a)
        res = mix(base * mul[..., None], s * (L / np.maximum(sl, 1e-8))[..., None],
                  (sat(satur * np.power(np.abs(d @ np.array([0.577, 0.577, 0.577], np.float32)), 0.2)) * a)[..., None])
        return np.where((L > 0.0)[..., None], res, base)

    surf_adj, sub_adj, dmg_adj = wmat("g_mSurfaceColorAdjust%d"), wmat("g_mSubstrateColorAdjust%d"), wmat("g_mDamageColorAdjust%d")
    surf_burn_adj, sub_burn_adj = wmat("g_mSurfaceBurnishingColorAdjust%d"), wmat("g_mSubstrateBurnishingColorAdjust%d")
    c_surf = mix(Surf[..., :3], colorize(apply_mats(surf_adj, Surf[..., :3]), surf_t, surf_a, SurfP[..., 1]), surf_mask[..., None])
    a_sub = sub_a * sub_ctrans
    c_sub = mix(Sub[..., :3], colorize(apply_mats(sub_adj, Sub[..., :3]), sub_t, a_sub, SubP[..., 1]), sub_mask[..., None])
    c_dmg = colorize(apply_mats(dmg_adj, Surf[..., :3]), sub_t, a_sub, bevel_metal)
    c_bevel = mix(c_surf, c_dmg, np.where(use_tint, surf_mask, 1.0)[..., None])
    c_surf_burn = apply_mats(surf_burn_adj, Surf[..., :3])
    c_bevel_burn = apply_mats(surf_burn_adj, c_bevel)
    c_sub_burn = apply_mats(sub_burn_adj, Sub[..., :3])
    r_bevel = np.stack([SN[..., 0] * bevel_rb, SN[..., 2] * bevel_rb], -1)
    r_bevel[..., 1] = mix(r_bevel[..., 0], r_bevel[..., 1], bevel_aniso)

    base_col = c_surf
    height = SurfP[..., 3]
    metal_s = SurfP[..., 1]
    cloth_s = SurfP[..., 2] * (1.0 - SurfP[..., 1])
    n_surf_xy = nS[..., :2]
    rough_s = np.stack([SN[..., 0], SN[..., 2]], -1)
    if branch_a:
        prcb = vec("g_vPatternRoughnessContrastBrightness")
        rough_s = mix(rough_s, sat(((rough_s - 0.5) + prcb[1]) * prcb[0] + 0.5), (cov * surf_mask)[..., None])
    elif pattern_on and paint_layer:
        k = patcov * pat[..., 3] * (surf_mask if respects else 1.0)
        c10574 = mix(c_surf, pat[..., :3], k[..., None])
        if emboss_on:
            h98 = sat(h9716 - T) * k
            # puffy paint: a height field over the sheet, its slope bent into the normal
            Px = np.stack([np.full_like(u, texel), np.zeros_like(u), np.zeros_like(u)], -1)
            Py = np.stack([np.zeros_like(u), np.full_like(u, -texel), np.zeros_like(u)], -1)
            dh_x = np.zeros_like(h9716)
            dh_x[:, :-1] = h9716[:, 1:] - h9716[:, :-1]
            dh_y = np.zeros_like(h9716)
            dh_y[:-1] = h9716[1:] - h9716[:-1]
            Px[..., 2], Py[..., 2] = dh_x, dh_y
            slope = normalize(np.cross(Py, Px))
            nE = normalize(mix(np.array([0.0, 0.0, 1.0], np.float32), np.array([0.0, 0.0, 1.0], np.float32) + slope,
                               (f("g_fPatternEmboss") * k * k5625)[..., None]))
            n_surf_xy = nS[..., :2] + nE[..., :2]
            height = SurfP[..., 3] + (0.0 if f("g_fPatternEmboss") < 0.0 else h98)
            c_bevel = mix(c10574, pat[..., :3], k[..., None])
            height_soft = mix(height_soft, 0.0, h98)
            bevel_soft = mix(bevel_soft, 0.00999999977648258209228515625, h98)
            bevel_emboss = mix(bevel_emboss, max(0.0, f("g_fPatternEmboss")), h98)
        base_col = c10574
        metal_s = mix(SurfP[..., 1], pprops[..., 0], k)
        cloth_s = mix(SurfP[..., 2] * (1.0 - SurfP[..., 1]), f("g_fPatternCloth"), k)
        rough_s = mix(rough_s, pprops[..., 1:2], k[..., None])

    # wear: damage height, bevel, burnishing, grime
    op = samp("g_tObjectProperties", u, v, (1.0, 0.0, 0.0, 0.0))
    sub_h = SubP[..., 3]
    hdiff = height - sub_h
    hs = np.where(np.abs(height_soft) < 1e-8, 1e-8, height_soft)
    bs = np.where(np.abs(bevel_soft) < 1e-8, 1e-8, bevel_soft)
    d = ((((2.0 - ((wearp * (dmg_mm[1] - dmg_mm[0])) + dmg_mm[0])) - dmg_tex) - op[..., 1]) - height) + hdiff
    bevel = smoothstep(-hs, hs, (d * hdiff) / hs)
    hh = np.maximum(np.minimum(height, sat(d)), sub_h)
    t = d / bs
    e108 = smoothstep(1.0 + bs, 1.0 - bs, t)
    e224 = sat(t)
    burn = sat((wearp - 1.0) + op[..., 2]) * (hh + wearp)
    b100 = smoothstep(sub_burn_mm[0], sub_burn_mm[1], burn)
    b77 = sat(burn)
    ao = op[..., 0] * mix(mix(SubP[..., 0], SurfP[..., 0], bevel)
                          * sat(1.0 - (((sat((hh + 0.01) / hs) * (1.0 - sat((hh - 0.01) / hs))) * bevel) * height) * 0.75),
                          1.0, b100)
    c98 = mix(c_sub, c_sub_burn, b100[..., None])
    c129 = smoothstep(surf_burn_mm[0], surf_burn_mm[1], burn)[..., None]

    nt = samp("g_tNormal", u, v, (0.5, 0.5, 1.0, 1.0))
    gN = hemi_decode(nt[..., 0], nt[..., 1])
    ns = mix(1.0, burn_ns, b77)
    n230 = gN[..., :2] + mix(nSub[..., :2], n_surf_xy, bevel[..., None]) * ns[..., None]
    n237 = normalize(np.stack([n230[..., 0], n230[..., 1], gN[..., 2]], -1))
    tx_ = np.zeros_like(t)
    tx_[:, :-1] = t[:, 1:] - t[:, :-1]
    ty_ = np.zeros_like(t)
    ty_[:-1] = t[1:] - t[:-1]
    Dx = np.stack([np.full_like(u, texel), np.zeros_like(u), tx_], -1)
    Dy = np.stack([np.zeros_like(u), np.full_like(u, -texel), ty_], -1)
    bend = smoothstep(-bs, bs, t) * e108 * ns * bevel_emboss * k5625 * hdiff
    normal = normalize(mix(n237, n237 + normalize(np.cross(Dy, Dx)), bend[..., None]))

    rough = mix(np.stack([SubN[..., 0], SubN[..., 2]], -1), mix(rough_s, r_bevel, e108[..., None]), bevel[..., None]) \
        * mix(1.0, mix(sub_burn_rb, surf_burn_rb, e224), b77)[..., None]
    g112 = hh * ao * (wearp * 2.0)
    grime = mix(smoothstep(sub_grime_mm[0], sub_grime_mm[1], g112), smoothstep(surf_grime_mm[0], surf_grime_mm[1], g112),
                mix(bevel, 1.0 - e108, to_sub)) * (1.0 - np.minimum(rough[..., 0], rough[..., 1]))
    g134 = mix(grime, np.maximum(grime, burn_grime), b77) * grime_a
    rough2 = mix(rough, (rough[..., 0] * grime_rb)[..., None].repeat(2, -1), g134[..., None])
    metal = mix(mix(SubP[..., 1], mix(metal_s, bevel_metal, e108), bevel), burn_metal, b77) * (1.0 - g134)
    cloth = mix(mix(SubP[..., 2] * (1.0 - SubP[..., 1]), mix(cloth_s, bevel_cloth, e108), bevel), burn_cloth, b77) \
        * (1.0 - metal)
    albedo = mix(mix(c98, mix(mix(base_col, c_surf_burn, c129),
                              mix(mix(c_bevel, c_bevel_burn, c129), c98, (to_sub * (1.0 - e224))[..., None]),
                              e108[..., None]), bevel[..., None]),
                 grime_rgb, g134[..., None])
    s_ = slice(0, r1 - r0)
    return {"albedo": sat(albedo[s_]).astype(np.float32), "normal": normal[s_].astype(np.float32),
            "rough": sat(rough2[s_][..., 0]).astype(np.float32), "aniso": sat(rough2[s_][..., 1]).astype(np.float32),
            "metal": sat(metal[s_]).astype(np.float32), "cloth": sat(cloth[s_]).astype(np.float32),
            "ao": sat(ao[s_]).astype(np.float32), "sheen": f("g_flSheenScale") or 0.667}
