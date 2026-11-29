"""Node recreation of CS2's skin compositor (csgo_customweapon) and of the paint part of csgo_weapon.

The game composites two textures per skin and then renders the weapon with them:

  colour pass     -> albedo (linear)
  roughness pass  -> R roughness, G metalness, B pearlescence mask, A pearlescent scale

Here both passes are evaluated per pixel by one node group per skin ("CS2 Skin | ..."), reading the same
game textures with the same texture coordinate transforms. Uniform values are folded into the nodes when
the group is built; the wear and the four paint colours stay live group inputs, and the seed-dependent
transform rows sit in named Combine XYZ nodes that skin.py updates when the seed changes.

UV conventions: Source 2 texture coordinates have V pointing down. The group input "UV" is Blender's UV
(V up); every transform works on (u, 1 - v) and flips back right before the texture lookup.

Paint styles (F_PAINT_STYLE): 0 Solid, 1 Hydrographic, 2 Spraypaint, 3 Anodized, 4 Anodized Multicolored,
5 Anodized Airbrushed, 6 Custom Paint Job, 7 Patina, 8 Gunsmith. Case hardening is done for Patina skins.
Not done (yet): overlays, spraypaint halftone, patina age, trilinear case hardening.
"""

import math

import bpy

from . import nodemath as nm

STYLE_NAMES = ["Solid", "Hydrographic", "Spraypaint", "Anodized", "Anodized Multicolored", "Anodized Airbrushed",
               "Custom Paint Job", "Patina", "Gunsmith"]
XF_KEYS = ("pattern", "wear", "grunge", "overlay", "halftone_a", "halftone_b", "halftone_c")
SRGB_PATTERN_STYLES = {6, 7, 8}


def _levels(v):
    return (-v[0], -1.4427 * math.log(max(0.0001, 1.0 - v[1])), 2.0 - v[2])


PAINT_LEVELS = _levels((-0.045, 0.6, 1.0))
ALBEDO_LEVELS = _levels((-0.045, 0.4, 1.15))         # g_vAlbedoLevels (overlay blend modes)
COLOR_BOOST = 64.0 - 1.0
METALLIC_PAINT_LEVELS = _levels((-0.08, 0.6, 1.0))


def srgb_to_linear(c):
    c = float(c)
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def xf_node_name(key, row):
    return "XF %s %d" % (key, row)


def _memo(fn):
    """Build a shared piece of the graph once per compositor (keyed by the call's arguments)."""
    def wrapper(self, *args):
        key = (fn.__name__,) + args
        if key not in self._memo:
            self._memo[key] = fn(self, *args)
        return self._memo[key]
    wrapper.__name__ = fn.__name__
    return wrapper


# ====================================================================== parameters

# csgo_customweapon's own defaults for parameters a paint material doesn't set (from the shader's variable
# table). Missing values must fall back to these, not to 0 (e.g. most legacy paints leave the durability out).
SHADER_DEFAULTS = {
    "g_vCaseHardening": [0.0, 1.0, 0.0, 0.0],
    "g_bPearlescenceMaskUsesPatternUVs": 1, "g_bRoughnessUsesPatternUVs": 1, "g_nColorAdjustmentMode": 1,
    "g_flPaintRoughness": 0.6, "g_vPaintRoughness": [0.6, 0.6, 0.6, 0.6], "g_vSprayBlend": [1.0, 1.0, 0.0, 0.0],
    "g_flCaseHardeningGeometricInfluence": 1.0, "g_flCaseHardeningPatternInfluence": 0.5,
    "g_flColorBrightness": 1.0, "g_flPatternTexCoordScale": 1.0, "g_flWearTexCoordScale": 1.0,
    "g_flGrungeTexCoordScale": 1.0, "g_flUvScale1": 1.0, "g_flWeaponLength1": 36.0,
    "g_vColor0": [0.5, 0.5, 0.5, 0.0], "g_vColor1": [0.59, 0.59, 0.59, 0.0], "g_vColor2": [0.38, 0.38, 0.38, 0.0],
    "g_vColor3": [0.42, 0.42, 0.42, 0.0], "g_bHalftoneInCavity": 1, "g_fHalftoneCavityCutoff": 1.0,
    "g_vHalftonePatternLevels": [0.0, 0.5, 1.0, 0.0], "g_vHalftoneThresholds": [0.0, 1.0, 0.0, 0.0],
}


class Params:
    def __init__(self, d):
        self.d = d or {}

    def f(self, name, default=0.0):
        v = self.d.get(name, SHADER_DEFAULTS.get(name, default))
        if isinstance(v, list):
            v = v[0] if v else default
        try:
            return float(v)
        except (TypeError, ValueError):
            return float(default)

    def i(self, name, default=0):
        return int(round(self.f(name, default)))

    def v4(self, name, default=(0.0, 0.0, 0.0, 0.0)):
        v = self.d.get(name, SHADER_DEFAULTS.get(name))
        if isinstance(v, list):
            return tuple(float(x) for x in (list(v) + [0, 0, 0, 0])[:4])
        if isinstance(v, (int, float)):
            return (float(v), 0.0, 0.0, 0.0)
        return tuple(default)

    def tex(self, name):
        v = self.d.get(name)
        return v if isinstance(v, str) and v else None


# ====================================================================== the compositor

class Compositor:
    """Builds the skin math into node tree `tree` (a node group with the standard interface)."""

    def __init__(self, tree, color_params, metal_params, load_image, gin):
        self.F = nm.NodeMath(tree)
        self.P = Params(color_params)
        self.M = Params(metal_params)
        self.load = load_image                    # (vtex path, kind) -> bpy image or None
        self.gin = gin
        F = self.F
        # the game composites into a 0..1 texture that the weapon then samples with wrapping, so every
        # lookup here works on the wrapped UV (some parts, e.g. the AK grip, have UVs beyond 1)
        self.uv = F.fract(F.wrap(gin.outputs["UV"], 'v'))
        self.W = F.wrap(gin.outputs["Wear"], 'f')
        self.C = [F.wrap(gin.outputs["Color %d" % i], 'v') for i in range(4)]
        self.style = self.P.i("F_PAINT_STYLE")
        self.sep = bool(self.P.i("F_SEPARATE_CHANNEL_INPUTS"))
        self.WS = self.P.f("g_fWearSoftness")
        self._tex = {}
        self._memo = {}
        u, v, _z = F.sep(self.uv)
        self.src = F.vec3(u, 1.0 - v, 1.0)        # Source convention (V down), z = 1 for the transform dot
        self.rows = {}
        for key in XF_KEYS:
            self.rows[key] = (self._row(key, 0), self._row(key, 1))

    # ------------------------------------------------------------------ helpers
    def _row(self, key, i):
        n = self.F.new('ShaderNodeCombineXYZ', hide=False)
        n.name = n.label = xf_node_name(key, i)
        return nm.Ex(self.F, n.outputs[0], 'v')

    def xf(self, key, src=None):
        """Source-space UV (as a vec3 with z = 1) through a transform -> (s, t) Source-space coordinates."""
        F = self.F
        src = self.src if src is None else src
        r0, r1 = self.rows[key]
        return F.dot(src, r0), F.dot(src, r1)

    def _addr(self, t, mode):
        F = self.F
        if mode == 0:
            return F.fract(t)
        if mode == 1:                                  # mirror
            return 1.0 - F.abs(F.sub(F.fract(F.mul(t, 0.5)) * 2.0, 1.0))
        if mode == 4:                                  # mirror once
            return F.min(F.abs(t), 1.0)
        return F.sat(t)                                # clamp / border

    def to_blender(self, s, t, hmode=None, vmode=None):
        F = self.F
        if hmode is not None:
            s = self._addr(s, hmode)
            t = self._addr(t, vmode)
        return F.vec3(s, 1.0 - t, 0.0)

    def sample(self, path, kind, vec, extension='EXTEND', label=None):
        """(rgb, alpha) of a texture at a Blender UV, or None if the texture is missing."""
        if not path:
            return None
        key = (path, kind, extension, vec.s.as_pointer() if isinstance(vec, nm.Ex) else vec)
        if key in self._tex:
            return self._tex[key]
        img = self.load(path, kind)
        if img is None:
            self._tex[key] = None
            return None
        F = self.F
        n = F.new('ShaderNodeTexImage', hide=False, interpolation='Linear', extension=extension)
        n.image = img
        n.label = label or path.rsplit("/", 1)[-1]
        F.feed(n.inputs["Vector"], vec)
        out = (nm.Ex(F, n.outputs["Color"], 'v'), nm.Ex(F, n.outputs["Alpha"], 'f'))
        self._tex[key] = out
        return out

    def weapon_tex(self, name, kind):
        return self.sample(self.P.tex(name), kind, self.uv, 'EXTEND', name)

    def pattern_at(self, s, t):
        P = self.P
        h, v = P.i("g_nPatternTextureHorizontalSampling"), P.i("g_nPatternTextureVerticalSampling")
        kind = self.pattern_kind()
        if h == 0 and v == 0:
            return self.sample(P.tex("g_tPattern"), kind, self.to_blender(s, t), 'REPEAT', "Pattern")
        return self.sample(P.tex("g_tPattern"), kind, self.to_blender(s, t, h, v), 'EXTEND', "Pattern")

    def pattern_kind(self):
        """Colour patterns read sRGB-decoded (matches the game's inventory renders); mask patterns raw."""
        if self.P.i("F_CASE_HARDENING"):
            return "raw_a"
        return "srgb_a" if self.style in SRGB_PATTERN_STYLES else "raw_a"

    @_memo
    def pattern(self):
        return self.pattern_at(*self.xf("pattern"))

    # ------------------------------------------------------------------ shared pieces
    @_memo
    def ao(self):
        return self.weapon_tex("g_tAmbientOcclusion", "srgb_a") or ((1.0, 1.0, 1.0), 0.0)

    @_memo
    def masks(self):
        r = self.weapon_tex("g_tMasks", "raw")
        if r is None:
            return (0.0, 0.0, 0.0)
        if self.P.d.get("__legacy_masks__") and self.style in (0, 1):
            # legacy (pre-packed CS:GO) masks on solid/hydrographic skins: green/blue force colour 2/3 only where
            # red is 0. Matches the game: the legacy Five-SeveN frame (green only) takes colour 2 on Kami, while
            # the legacy AK magazine (red + green) keeps the pattern on Blue Laminate.
            F = self.F
            mr, mg, mb = F.sep(r[0])
            return F.vec3(mr, mg * (1.0 - mr), mb * (1.0 - mr))
        return r[0]

    @_memo
    def wcol(self):
        r = self.weapon_tex("g_tColor", "srgb")
        return r[0] if r else (0.5, 0.5, 0.5)

    @_memo
    def wmet(self):
        r = self.sample(self.M.tex("g_tMetalness") or self.P.tex("g_tMetalness"), "raw", self.uv, 'EXTEND', "Weapon Rough/Metal")
        return self.F.sep(r[0]) if r else (0.5, 0.0, 0.0)

    @_memo
    def cav(self):
        x = self.F.sep(self.ao()[0])[0]
        return self.F.pow(x, 1.5) * 0.96 if self.sep else x

    @_memo
    def wear_x(self):
        s, t = self.xf("wear")
        r = self.sample(self.P.tex("g_tWear"), "raw", self.to_blender(s, t), 'REPEAT', "Wear")
        return self.F.sep(r[0])[0] if r else 0.0

    @_memo
    def grunge(self, raw=False):
        """(rgb, a) of the grunge texture; mixed towards white like the shader unless raw."""
        F = self.F
        s, t = self.xf("grunge")
        r = self.sample(self.P.tex("g_tGrunge"), "srgb_a", self.to_blender(s, t), 'REPEAT', "Grunge")
        if r is None:
            r = ((1.0, 1.0, 1.0), 1.0)
        if raw:
            return r
        k = F.pow(1.0 - self.cav(), 4.0) * 0.25 + self.W * 0.75
        return F.mix((1.0, 1.0, 1.0), r[0], k), F.mix(1.0, r[1], k)

    @_memo
    def wear_term(self, spray=False):
        F = self.F
        cav = self.cav()
        if not self.sep:
            return self.wear_x() * cav
        if spray:
            k = F.mix(F.smoothstep(0.0, 0.68, F.pow(cav, 1.1)), F.smoothstep(0.0, 0.51, F.pow(cav, 0.8)), F.pow(self.W, 0.3))
        else:
            k = F.mix(F.smoothstep(0.0, 0.72, F.pow(cav, 1.3)), F.smoothstep(0.0, 0.4, cav), F.pow(self.W, 1.2))
        return self.wear_x() * k

    def wmul(self):
        return self.W * 6.0 + 1.0

    def worn_ss(self, x, soft):
        F = self.F
        if self.sep:
            return F.smoothstep(F.sub(0.56, soft), F.add(0.74, soft), x)
        return F.smoothstep(F.sub(0.58, soft), F.add(0.68, soft), x)

    def bright_ss(self, x, soft):
        """Where the paint starts to wear (brightened edge band). Pre-packed (legacy) inputs take it from the
        start of the worn smoothstep itself."""
        F = self.F
        if self.sep:
            return F.smoothstep(F.sub(0.53, soft), F.add(0.72, soft), x)
        return F.smoothstep(0.0, 0.01, self.worn_ss(x, soft))

    def edge_band(self, a):
        F = self.F
        return F.smoothstep(0.5, 0.6, a) * F.smoothstep(1.0, 0.9, a)

    def bands(self, rgb, x, soft):
        """Hydrographic / spraypaint colour bands that wear away one after another."""
        F = self.F
        W = self.W
        t1 = 0.56 - W * 0.06
        t2 = 0.54 - W * 0.12
        t3 = 0.52 - W * 0.18
        r, g, b = F.sep(rgb)
        return (r * F.smoothstep(F.add(0.58, soft), F.sub(t1, soft), x),
                g * F.smoothstep(F.add(t1, soft), F.sub(t2, soft), x),
                b * F.smoothstep(F.add(t2, soft), F.sub(t3, soft), x))

    def levels(self, c, ref_lum, lvl):
        """The paint albedo range fit (normalised colour scaled into the allowed range), blended by wear."""
        F = self.F
        lx, ly, lz = lvl
        n = F.normalize(F.max(c, 0.0003))
        L = F.mix(F.min(lx, ref_lum), lz, F.sat(F.pow(F.max3(c), ly)))
        fit = F.mul(n, F.div(L, F.max3(n)))
        return F.mix(c, fit, self.W)

    def lvl_mix(self, metal):
        F = self.F
        return tuple(F.mix(a, b, metal) for a, b in zip(PAINT_LEVELS, METALLIC_PAINT_LEVELS))

    def mix_chain(self, base, pairs):
        out = base
        for val, t in pairs:
            out = self.F.mix(out, val, t)
        return out

    def paint_durability(self):
        """The shader uses 1 - g_vPaintDurability: the material value says how much each colour resists wear."""
        return tuple(1.0 - x for x in self.P.v4("g_vPaintDurability"))

    def durability(self, weights):
        d = self.paint_durability()
        pairs = [(d[1], weights[0]), (d[2], weights[1]), (d[3], weights[2])] + list(weights[3:])
        return self.mix_chain(d[0], pairs)

    # -- paint material inputs
    def paint_uvs(self, flag):
        if self.M.i(flag):
            return self.to_blender(*self.xf("pattern"))
        return self.uv

    def paint_rough_tex(self):
        if not self.M.i("F_ROUGHNESS_TEXTURE"):
            return None
        r = self.sample(self.M.tex("g_tPaintRoughness"), "raw", self.paint_uvs("g_bRoughnessUsesPatternUVs"),
                        'REPEAT', "Paint Roughness")
        return self.F.sep(r[0])[0] if r else None

    def paint_rough(self):
        t = self.paint_rough_tex()
        return t if t is not None else self.M.f("g_flPaintRoughness", 0.3)

    def paint_metal_tex(self):
        if not (self.M.i("F_METALNESS_TEXTURE") or self.P.i("F_METALNESS_TEXTURE")):
            return None
        r = self.sample(self.P.tex("g_tPaintMetalness") or self.M.tex("g_tPaintMetalness"), "raw",
                        self.paint_uvs("g_bMetalnessUsesPatternUVs"), 'REPEAT', "Paint Metalness")
        return self.F.sep(r[0])[0] if r else None

    def per_color(self, vec, weights):
        return self.mix_chain(vec[0], [(vec[1], weights[0]), (vec[2], weights[1]), (vec[3], weights[2])] + list(weights[3:]))

    def pearl(self, keep):
        """Pearlescence mask: `keep` (1 - worn) times the mask texture if the skin uses one."""
        if not self.M.i("F_PEARLESCENCE_MASK"):
            return keep
        pat = self.M.i("g_bPearlescenceMaskUsesPatternUVs")
        r = self.sample(self.M.tex("g_tPearlescenceMask"), "raw", self.paint_uvs("g_bPearlescenceMaskUsesPatternUVs"),
                        'REPEAT', "Pearlescence Mask")
        if r is None:
            return keep
        v = keep * self.F.sep(r[0])[0]
        return v if pat else v * v

    def per_color_rough(self, weights, tail=()):
        """Hydrographic/solid/spray roughness: per colour if the skin says so, else the paint roughness."""
        if self.M.i("F_ROUGHNESS_PER_COLOR") or self.M.i("g_bRoughnessPerColor"):
            r = self.M.v4("g_vPaintRoughness", (0.6, 0.6, 0.6, 0.6))
            out = self.per_color(r, weights)
            for val_i, t in tail:
                out = self.F.mix(out, r[val_i], t)
            return out
        return self.paint_rough()

    # ------------------------------------------------------------------ overlay (newer skins)
    def overlay_layer(self, m=None, p=None):
        """The overlay texture of extended skins, or None. Returns dict(rgb, raw (masked alpha),
        a (alpha x strength), mode, blend). m = masks (x, y, z), p = pattern rgb, for the mask modes."""
        F, P = self.F, self.P
        if not (P.i("F_OVERLAY_TEXTURE") and P.tex("g_tOverlay")):
            return None
        if P.i("g_bOverlayUsesPatternUVs") or P.i("g_bOverlayUsesUniqueUVs"):
            vec = self.to_blender(*self.xf("overlay" if P.i("g_bOverlayUsesUniqueUVs") else "pattern"))
        else:
            vec = self.uv
        o = self.sample(P.tex("g_tOverlay"), "srgb_a", vec, 'REPEAT', "Overlay")
        if o is None:
            return None
        mode = P.i("F_OVERLAY_MASK")
        a = o[1]
        if mode == 8:
            mk = self.sample(P.tex("g_tOverlayMask"), "srgb", self.uv, 'REPEAT', "Overlay Mask")
            if mk is not None:
                a = a * F.sep(mk[0])[0]
        elif m is not None and mode in (1, 2, 3, 4, 5, 7):
            mx, my, mz = m
            if p is None:                                 # solid: the weapon masks only
                f = {1: 1.0 - F.max(mx, F.max(my, mz)), 2: mx * (1.0 - F.max(my, mz)), 3: my * (1.0 - mz),
                     4: mz, 5: F.max(mx, F.max(my, mz)), 7: 1.0}[mode]
            else:                                         # hydrographic / spraypaint: pattern colours + masks
                px, py, pz = F.sep(p)
                yz = 1.0 - F.max(my, mz)
                f = {1: (1.0 - F.max(px, F.max(py, pz))) * yz, 2: px * (1.0 - F.max(py, pz)) * yz,
                     3: F.max(py * (1.0 - pz), my) * (1.0 - mz), 4: F.max(pz * (1.0 - my), mz),
                     5: F.max(px, F.max(py, F.max(pz, F.max(my, mz)))), 7: yz}[mode]
            a = a * f
        return {"rgb": F.mul(o[0], P.f("g_fOverlayBrightness", 1.0)), "raw": a,
                "a": a * P.f("g_fOverlayStrength", 1.0), "mode": mode, "blend": P.i("F_OVERLAY_BLEND_MODE")}

    def overlay_wear(self, ov, wt, soft):
        """(wear multiplier for the paint under the overlay, the overlay's own wear)."""
        F = self.F
        if ov is None:
            return 1.0, 0.0
        od = 1.0 - self.P.f("g_fOverlayDurability")      # the shader uses 1 - value, like the paint
        return F.mix(1.0, od, ov["raw"]), self.worn_ss(wt * self.wmul() * od, soft)

    def overlay_worn(self, ov, worn, ow):
        if ov is None or ov["mode"] != 0:
            return worn
        return self.F.max(0.0, self.F.mix(worn, self.F.min(worn, ow), ov["a"]))

    def overlay_alpha(self, ov, ow):
        if ov is None:
            return 0.0
        return ov["a"] * self.F.sat(1.0 - ow) if ov["blend"] == 4 else ov["a"]

    def overlay_material(self, ov, ow, ba):
        """How strongly the overlay replaces roughness / metalness / pearlescence."""
        if ov is None:
            return 0.0
        return (1.0 - ow) * ba * self.P.f("g_fOverlayMaterialStrength", 1.0)

    def _fit(self, t, refmax):
        F = self.F
        ax, ay, az = ALBEDO_LEVELS
        n = F.mul(F.normalize(F.max(t, 0.0003)), 1.06)
        a = F.div(F.mul(n, ax * 1.732), F.mul(F.length(n), F.lum(n)))
        b = F.mul(n, F.mix(ax, az, F.sat(F.pow(refmax, ay))))
        return F.max(a, b)

    def overlay_blend(self, base, ov, alpha):
        """Blend the overlay colour over `base` (modes Normal, Color, Multiply, Add, Layer)."""
        F = self.F
        if ov is None:
            return base
        o = ov["rgb"]
        mode = ov["blend"]
        ax, ay, az = ALBEDO_LEVELS
        if mode in (0, 4):
            res = o
        elif mode == 1:
            res = F.mix((ax, ax, ax), self._fit(F.mul(o, base), F.max3(base)),
                        F.pow(F.smoothstep(0.0003, ax, F.lum(F.sat(base))), 0.5))
        elif mode == 2:
            t = F.mul(base, o)
            res = F.mix((ax, ax, ax), self._fit(t, F.max3(t)), F.pow(F.smoothstep(0.0003, ax, F.lum(F.sat(t))), 0.5))
        elif mode == 3:
            t = F.add(base, o)
            l2 = F.lum(F.sat(F.mul(t, 2.0)))
            f = self._fit(t, F.max3(t) * 2.0)
            f = F.mix(f, F.min((az, az, az), F.add(f, l2 * 2.0)), 1.0 / COLOR_BOOST)
            res = F.mix((ax, ax, ax), f, F.pow(F.smoothstep(0.0003, ax, l2), 0.5))
        else:
            return base
        return F.mix(base, res, alpha)

    # ------------------------------------------------------------------ styles
    def build(self):
        fn = {0: self.solid, 1: self.hydrographic, 2: self.spraypaint, 3: self.anodized, 4: self.anodized_multi,
              5: self.anodized_airbrushed, 6: self.custom, 7: self.patina, 8: self.gunsmith}.get(self.style, self.custom)
        return fn()

    def _paint_pass(self, rough, metal, worn):
        """Common end of the roughness pass: mix towards the bare weapon where worn."""
        F = self.F
        wr, wm, _ = self.wmet()
        return F.mix(rough, wr, worn), F.mix(metal, wm, worn)

    def solid(self):
        F, W = self.F, self.W
        aoc, aw = self.ao()
        m = F.sep(self.masks())
        pd = self.durability([m[0], m[1], m[2]])
        soft = F.mul(self.WS, pd)
        ov = self.overlay_layer(m)
        dm, ow = self.overlay_wear(ov, self.wear_term(), soft)
        x = (aw + self.wear_term()) * self.wmul() * dm * pd
        worn = self.overlay_worn(ov, self.worn_ss(x, soft), ow)
        ba = self.overlay_alpha(ov, ow)
        k = self.overlay_material(ov, ow, ba)
        g, ga = self.grunge()
        mt = self.paint_metal_tex()
        pm = mt if mt is not None else self.per_color(self.P.v4("g_vPaintMetalness"), [m[0], m[1], m[2]])
        pr = self.per_color_rough([m[0], m[1], m[2]])
        pm = F.mix(pm, self.P.f("g_fOverlayMetalness"), k)
        pr = F.mix(pr, self.P.f("g_fOverlayRoughness"), k)
        rough, metal = self._paint_pass(F.min(1.0, pr + (1.0 - ga) * W * W * 0.5), pm, worn)
        pearl = F.mix(self.pearl(1.0 - worn), self.P.f("g_fOverlayPearlescentMask") - worn, k)
        C = list(self.C)
        if self.has_case_hardening():
            # the ramp is read with the pattern projected from the position map ("trilinear") or the plain
            # pattern; each paint colour is pulled towards the ramp colour by g_vCaseHardening
            if self.P.i("F_CASE_HARDENING_TRILINEAR"):
                proj, _w = self.projection()
                pat = proj[0] if proj else None
            else:
                pat = (self.pattern() or (None,))[0]
            ramp = self.case_hardening_ramp(pat) if pat is not None else None
            if ramp is not None:
                wts = self.P.v4("g_vCaseHardening")
                C = [F.mix(C[i], ramp[0], wts[i]) for i in range(4)]
        c = self.mix_chain(C[0], [(C[1], m[0]), (C[2], m[1]), (C[3], m[2])])
        c = self.overlay_blend(c, ov, ba)
        col = self.levels(F.mul(c, g), F.lum(c), self.lvl_mix(pm))
        return F.mix(col, self.wcol(), worn), rough, metal, pearl

    def hydrographic(self):
        F, W = self.F, self.W
        aoc, aw = self.ao()
        m = F.sep(self.masks())
        prgb, pa = self.pattern()
        p = F.sep(prgb)
        dh = F.max(F.sat(m[1] + m[2]), F.smoothstep(0.0, 0.5, pa))
        pd = self.durability([p[0], p[1], p[2], (self.paint_durability()[2], m[1]),
                              (self.paint_durability()[3], m[2])])
        eb = self.edge_band(pa)
        soft = F.mul(self.WS, pd)
        ov = self.overlay_layer(m, prgb)
        dm, ow = self.overlay_wear(ov, self.wear_term(), soft)
        x = ((aw + self.wear_term()) * self.wmul() + eb) * dh * dm * pd
        b = self.bands(prgb, x, soft)
        worn = self.overlay_worn(ov, self.worn_ss(x, soft), ow)
        ba = self.overlay_alpha(ov, ow)
        k = self.overlay_material(ov, ow, ba)
        g, ga = self.grunge()
        mt = self.paint_metal_tex()
        mv = self.P.v4("g_vPaintMetalness")
        pm = mt if mt is not None else self.mix_chain(self.per_color(mv, list(b)), [(mv[2], m[1]), (mv[3], m[2])])
        pr = self.per_color_rough(list(b), tail=((2, m[1]), (3, m[2])))
        pm = F.mix(pm, self.P.f("g_fOverlayMetalness"), k)
        pr = F.mix(pr, self.P.f("g_fOverlayRoughness"), k)
        rough, metal = self._paint_pass(F.min(1.0, pr + (1.0 - ga) * W * W * 0.5), pm, worn)
        pearl = F.mix(self.pearl(1.0 - worn) * (1.0 - F.max(m[1], m[2])),
                      self.P.f("g_fOverlayPearlescentMask") - worn, k)
        wc = self.wcol()
        c = self.mix_chain(self.C[0], [(self.C[1], b[0]), (self.C[2], b[1]), (self.C[3], b[2]),
                                       (self.C[2], m[1]), (self.C[3], m[2])])
        if self.sep:
            c = F.mix(c, wc, worn)
        c = self.overlay_blend(c, ov, ba)
        c = F.sat(F.mul(c, F.mix(self.P.f("g_flColorBrightness", 1.0), 1.0, self.bright_ss(x, soft) * (1.0 - eb))))
        col = self.levels(F.mul(c, g), F.lum(c), self.lvl_mix(pm))
        return F.mix(col, wc, worn), rough, metal, pearl

    # -- triplanar projection (spraypaint, anodized airbrushed)
    @_memo
    def projection(self):
        """Pattern projected from the weapon's position map, blended by its surface normal.
        With halftone (F_SPRAYPAINT_HALFTONE) the projected colours are turned into print dots: each channel is
        multiplied by the pattern's alpha seen through its own rotated transform (A/B/C) and thresholded."""
        F, P = self.F, self.P
        pos = self.sample(P.tex("g_tPosition"), "position", self.uv, 'EXTEND', "Position")
        if pos is None:
            return self.pattern(), None
        px, py, pz = F.sep(F.mul(pos[0], 2.0))
        halftone = bool(P.i("F_SPRAYPAINT_HALFTONE"))
        if halftone:
            pz = F.mul(pz, -1.0)
        surf = self.sample(P.tex("g_tSurface"), "raw", self.uv, 'EXTEND', "Surface")
        s = surf[0] if surf else (0.5, 0.5, 1.0)
        if P.i("g_bBiasSpray"):
            s = F.lin_to_srgb(s)
        n = F.normalize(F.sub(F.mul(s, 2.0), 1.0))
        _nx, ny, nz = F.sep(n)
        blend = P.v4("g_vSprayBlend")
        wy = F.mul(blend[0], F.pow(F.abs(ny), 7.0))
        wz = F.mul(blend[1], F.pow(F.abs(nz), 7.0))

        def tri(key):
            a = self.pattern_at(*self.xf(key, F.vec3(py, pz, 1.0)))
            b = self.pattern_at(*self.xf(key, F.vec3(px, pz, 1.0)))
            c = self.pattern_at(*self.xf(key, F.vec3(py, px, 1.0)))
            if a is None:
                return None
            return F.mix(F.mix(a[0], b[0], wy), c[0], wz), F.mix(F.mix(a[1], b[1], wy), c[1], wz)

        main = tri("pattern")
        if main is None:
            return None, None
        rgb, alpha = main
        if halftone:
            aoc, _aw = self.ao()
            _ax, ay, _az = F.sep(aoc)
            lv = _levels(P.v4("g_vHalftonePatternLevels"))     # shader expression, like the albedo levels
            th = P.v4("g_vHalftoneThresholds")
            cav = self.cav()
            if P.i("g_bHalftoneInCavity"):
                cav = F.min(cav, P.f("g_fHalftoneCavityCutoff", 1.0))
            lev = F.smoothstep(lv[0], lv[2], F.pow(F.max(cav * ay * 2.0, 0.0), lv[1]))
            inverted = th[0] > th[1]
            if bool(P.i("g_bHalftoneInCavity")) == inverted:
                rgb = F.mul(rgb, lev)
            else:
                rgb = F.mul(rgb, 1.0 - lev)
            dots = [tri(k) for k in ("halftone_a", "halftone_b", "halftone_c")]
            if all(d is not None for d in dots):
                rgb = F.smoothstep(th[0], th[1], F.mul(rgb, F.vec3(dots[0][1], dots[1][1], dots[2][1])))
        return (rgb, alpha), (wy, wz)

    def spraypaint(self):
        F, W = self.F, self.W
        aoc, aw = self.ao()
        proj, _w = self.projection()
        prgb, pa = proj if proj else ((0.0, 0.0, 0.0), 1.0)
        p = F.sep(prgb)
        m = F.sep(self.masks())
        allm = bool(self.P.i("F_USE_ALL_MASKS"))       # green/blue masks force colour 2/3, like hydrographic
        d = self.paint_durability()
        pd = self.durability([p[0], p[1], p[2]] + ([(d[2], m[1]), (d[3], m[2])] if allm else []))
        soft = F.mul(self.WS, pd)
        ov = self.overlay_layer(m, prgb)
        dm, ow = self.overlay_wear(ov, self.wear_term(True), soft)
        x = (aw + self.wear_term(True)) * self.wmul() * dm * pd
        b = self.bands(prgb, x, soft)
        worn = self.overlay_worn(ov, self.worn_ss(x, soft), ow)
        ba = self.overlay_alpha(ov, ow)
        k = self.overlay_material(ov, ow, ba)
        g, ga = self.grunge()
        mt = self.paint_metal_tex()
        pm = mt if mt is not None else self.per_color(self.P.v4("g_vPaintMetalness"), list(b))
        pr = self.per_color_rough(list(b), tail=((2, m[1]), (3, m[2])) if allm else ())
        pm = F.mix(pm, self.P.f("g_fOverlayMetalness"), k)
        pr = F.mix(pr, self.P.f("g_fOverlayRoughness"), k)
        rough, metal = self._paint_pass(F.min(1.0, pr + (1.0 - ga) * W * W * 0.5), pm, worn)
        pearl = self.pearl(1.0 - worn)
        if allm:
            pearl = pearl * (1.0 - F.max(m[1], m[2]))
        pearl = F.mix(pearl, self.P.f("g_fOverlayPearlescentMask") - worn, k)
        c = self.mix_chain(self.C[0], [(self.C[1], b[0]), (self.C[2], b[1]), (self.C[3], b[2])]
                           + ([(self.C[2], m[1]), (self.C[3], m[2])] if allm else []))
        c = self.overlay_blend(c, ov, ba)
        c = F.sat(F.mul(c, F.mix(self.P.f("g_flColorBrightness", 1.0), 1.0,
                                 self.bright_ss(x, soft) * (1.0 - self.edge_band(pa)))))
        col = self.levels(F.mul(c, g), F.lum(c), self.lvl_mix(pm))
        return F.mix(col, self.wcol(), worn), rough, metal, pearl

    # -- anodized family
    def _anodized_finish(self, c, band, worn, wc):
        F = self.F
        g, _ga = self.grunge()
        bf = F.mix(self.P.f("g_flColorBrightness", 1.0), 1.0, band)
        c = F.sat(F.mul(F.sat(F.mul(F.mix(c, (0.38, 0.37, 0.35), band), bf)), bf))
        g = F.mix(g, (1.0, 1.0, 1.0), band)
        col = self.levels(F.mul(c, g), F.lum(c), METALLIC_PAINT_LEVELS)
        return F.mix(col, wc, worn)

    def _anodized_rough(self, pr, band, worn):
        F = self.F
        g, _ga = self.grunge()
        wr, wm, _ = self.wmet()
        return F.mix(wr, F.min(1.0, F.mix(pr, 0.35, band) + (1.0 - F.lum(g)) * 0.2), F.max(0.0, 1.0 - worn))

    def anodized(self):
        F = self.F
        aoc, aw = self.ao()
        m = F.sep(self.masks())
        x = (aw + self.wear_term()) * self.wmul()
        worn = F.max(1.0 - m[0], self.worn_ss(x, self.WS))
        band = self.bright_ss(x, self.WS) * m[0]
        wr, wm, _ = self.wmet()
        rough = self._anodized_rough(self.paint_rough(), band, worn)
        metal = F.mix(m[0], wm, worn)
        pearl = self.pearl_single(1.0 - worn)
        wc = self.wcol()
        c = F.mix(wc, self.C[0], m[0])
        return self._anodized_finish(c, band, worn, wc), rough, metal, pearl

    def pearl_single(self, keep):
        """Anodized: mask texture times (1 - worn), not squared."""
        if not self.M.i("F_PEARLESCENCE_MASK"):
            return keep
        r = self.sample(self.M.tex("g_tPearlescenceMask"), "raw", self.uv, 'REPEAT', "Pearlescence Mask")
        return keep * self.F.sep(r[0])[0] if r else keep

    def anodized_multi(self):
        F = self.F
        aoc, aw = self.ao()
        m = F.sep(self.masks())
        prgb, pa = self.pattern()
        p = F.sep(prgb)
        d = self.paint_durability()
        pd = self.durability([p[0], p[1], p[2], (d[2], m[1]), (d[3], m[2])])
        eb = self.edge_band(pa)
        x = ((aw + self.wear_term()) * self.wmul() + eb) * pd
        soft = F.mul(self.WS, pd)
        worn = F.max(1.0 - m[0], self.worn_ss(x, soft))
        band = self.bright_ss(x, soft) * (1.0 - eb) * m[0]
        e = 1.0 - F.min(1.0, pa * 2.0)
        r0 = F.mix(e * e * 0.85 + 0.15, self.paint_rough(), F.ge(pa, 0.5))
        r1 = F.mix(r0, self.M.f("g_flPaintRoughness", 0.3), F.max(F.max(m[1], m[2]), worn))
        wr, wm, _ = self.wmet()
        rough = self._anodized_rough(r1, band, worn)
        metal = F.mix(m[0], wm, worn)
        pearl = self.pearl(1.0 - worn) * (1.0 - F.max(m[1], m[2]))
        wc = self.wcol()
        c = self.mix_chain(self.C[0], [(self.C[1], p[0] * m[0]), (self.C[2], p[1] * m[0]), (self.C[3], p[2] * m[0]),
                                       (self.C[2], m[1]), (self.C[3], m[2])])
        c = F.mix(wc, c, m[0])
        return self._anodized_finish(c, band, worn, wc), rough, metal, pearl

    def anodized_airbrushed(self):
        F = self.F
        aoc, aw = self.ao()
        m = F.sep(self.masks())
        proj, _w = self.projection()
        prgb, pa = proj if proj else ((0.0, 0.0, 0.0), 1.0)
        p = F.sep(prgb)
        d = self.paint_durability()
        pd = self.durability([p[0], p[1], p[2], (d[2], m[1]), (d[3], m[2])])
        x = (aw + self.wear_term()) * self.wmul() * pd
        soft = F.mul(self.WS, pd)
        worn = F.max(1.0 - m[0], self.worn_ss(x, soft))
        band = self.bright_ss(x, soft) * (1.0 - self.edge_band(pa)) * m[0]
        r1 = F.mix(self.paint_rough(), self.M.f("g_flPaintRoughness", 0.3), F.max(F.max(m[1], m[2]), worn))
        wr, wm, _ = self.wmet()
        rough = self._anodized_rough(r1, band, worn)
        metal = F.mix(m[0], wm, worn)
        pearl = self.pearl(1.0 - worn) * (1.0 - F.max(m[1], m[2]))
        wc = self.wcol()
        c = self.mix_chain(self.C[0], [(self.C[1], p[0]), (self.C[2], p[1]), (self.C[3], p[2]),
                                       (self.C[2], m[1]), (self.C[3], m[2])])
        c = F.mix(wc, c, m[0])
        return self._anodized_finish(c, band, worn, wc), rough, metal, pearl

    def custom(self):
        F, W = self.F, self.W
        aoc, aw = self.ao()
        prgb, pa = self.pattern() or ((0.5, 0.5, 0.5), 1.0)
        dur = F.max(0.0, F.smoothstep(0.0, 0.5, pa))
        soft = F.mul(self.WS, dur)
        ov = self.overlay_layer()
        dm, ow = self.overlay_wear(ov, self.wear_term(), soft)
        x = ((aw + self.wear_term()) * self.wmul() + self.edge_band(pa)) * dur * dm
        worn = self.overlay_worn(ov, self.worn_ss(x, soft), ow)
        ba = self.overlay_alpha(ov, ow)
        k = self.overlay_material(ov, ow, ba)
        g, ga = self.grunge()
        mt = self.paint_metal_tex()
        pm = mt if mt is not None else self.M.f("g_flPaintMetalness", 0.0)
        pm = F.mix(pm, self.P.f("g_fOverlayMetalness"), k)
        pr = F.mix(self.paint_rough(), self.P.f("g_fOverlayRoughness"), k)
        rough, metal = self._paint_pass(F.min(1.0, pr + (1.0 - ga) * W * W * 0.5), pm, worn)
        pearl = F.mix(self.pearl(1.0 - worn), self.P.f("g_fOverlayPearlescentMask") - worn, k)
        c = F.sat(F.mul(prgb, self.P.f("g_flColorBrightness", 1.0)))
        if ov is not None:
            c = self.overlay_blend(F.mix(c, self.wcol(), worn), ov, ba)
        col = self.levels(F.mul(c, g), F.lum(c), self.lvl_mix(pm))
        return F.mix(col, self.wcol(), worn), rough, metal, pearl

    # -- patina / gunsmith
    @_memo
    def _aged(self):
        """Shared patina/gunsmith terms: (edge rub e, cavity grime q, grunge rgb, grunge a)."""
        F, W = self.F, self.W
        aoc, aw = self.ao()
        ax, ay, _az = F.sep(aoc)
        cavp = F.pow(ax, 1.5)
        cav = cavp * 0.96
        wr = self.wear_x()
        gr, gra = self.grunge(True)
        grx, gry, grz = F.sep(gr)
        e = F.smoothstep(0.2, 0.6, (wr * ay) * (wr * F.smoothstep(0.2, 0.3, cav)) * W)
        q = F.smoothstep(W * 0.5, 0.0, F.sat(cavp * 11.52 * ay - W * F.sat(grx * gry * grz) * 2.0)) * W
        k = F.pow(1.0 - cav, 4.0) * 0.25 + W * 0.75
        lift = F.sat(e * 2.0)
        g = F.max(F.mix((1.0, 1.0, 1.0), gr, k), lift)
        ga = F.max(F.mix(1.0, gra, k), lift)
        return e, q, g, ga, aw, ay, cav

    def _aged_rough(self, pr, e, q, g, ga):
        F, W = self.F, self.W
        L = F.lum(g)
        r_ = (1.0 - ga) * W
        rr = F.sat(pr * F.mix(1.0, 0.9, e) + (1.0 - L) * W * 0.05 + q * 0.15 * W + r_ * 0.15)
        metal = F.mix(F.mix(1.0, F.pow((1.0 - q) * ga * L, 0.5), W), 1.0, e)
        return rr, r_, metal

    def _aged_color(self, pc, e, q, g, mx):
        F, W = self.F, self.W
        C = self.C
        tone = F.mix(F.mix(C[1], C[3], F.pow(W, 0.5)), F.mix(C[1], C[2], W), 1.0 - q)
        return F.mix(F.mul(tone, pc), F.mul(C[0], F.lum(pc)), e)

    @_memo
    def case_hardening_ramp(self, prgb=None):
        """Case hardening: colour ramp looked up by the pattern and the weapon's cavity/edges."""
        F, P = self.F, self.P
        if prgb is None:
            prgb, _pa = self.pattern()
        px, py, _pz = F.sep(prgb)
        aoc, _aw = self.ao()
        _ax, ay, _az = F.sep(aoc)
        cav = self.cav()
        nrm = self.sample(P.tex("g_tNormal"), "raw", self.uv, 'REPEAT', "Normal (raw)")
        gi = P.f("g_flCaseHardeningGeometricInfluence")
        pi = P.f("g_flCaseHardeningPatternInfluence")
        ro = P.f("g_flCaseHardeningRampOffset")
        if nrm is not None:
            nx, ny, _nz = F.sep(nrm[0])
            ex = F.smoothstep(0.85, 0.2, F.min(nx, 1.0 - nx))
            ey = F.smoothstep(0.85, 0.2, F.min(ny, 1.0 - ny))
            edge = F.min(ex, ey) * 2.0
        else:
            edge = 1.0
        gval = F.mix(0.5, F.pow(cav, 0.85), gi) * F.mix(1.0, ay * edge, gi)
        u = F.mix(gval * 2.0, gval + px, pi)
        v = F.add(F.max(py * pi, (1.0 - ay) * 0.2 * gi), ro)
        r = self.sample(P.tex("g_tCaseHardeningColorRamp"), "srgb_a", F.vec3(F.sat(u), 1.0 - F.sat(v), 0.0),
                        'EXTEND', "Case Hardening Ramp")
        return r

    def has_case_hardening(self):
        return bool(self.P.i("F_CASE_HARDENING") and self.P.tex("g_tCaseHardeningColorRamp"))

    def patina(self):
        F, W, P = self.F, self.W, self.P
        e, q, g, ga, aw, ay, cav = self._aged()
        m = F.sep(self.masks())
        mx = m[0]
        ch = self.case_hardening_ramp() if P.i("F_CASE_HARDENING") and P.tex("g_tCaseHardeningColorRamp") else None
        pr = self.paint_rough()
        if ch is not None:
            pr = pr * (1.0 - 0.25 * F.lum(ch[0]))
        rr, r_, metal_p = self._aged_rough(pr, e, q, g, ga)
        if ch is not None:
            metal_p = F.mix(ch[1] * F.mix(1.0, F.pow((1.0 - q) * ga * F.lum(g), 0.5), W), 1.0, e)
        wr, wm, _ = self.wmet()
        rough = F.mix(wr, F.mix(F.min(1.0, rr + r_ * W * 0.5), rr, mx), F.ge(0.996, aw) * mx)
        metal = F.mix(wm, metal_p, mx)
        pearl = self.pearl(1.0 - aw)
        prgb = ch[0] if ch is not None else (self.pattern() or ((0.5, 0.5, 0.5), 1.0))[0]
        pc = F.mix(prgb, F.mul(prgb, P.f("g_flColorBrightness", 1.0)), F.max(mx, float(P.i("g_nColorAdjustmentMode"))))
        c = F.mul(self._aged_color(pc, e, q, g, mx), g)
        lvl_metal = ch[1] if ch is not None else 1.0
        col = self.levels(c, F.lum(F.mul(pc, self.C[1])), self.lvl_mix(lvl_metal))
        return F.mix(col, self.wcol(), 1.0 - mx), rough, metal, pearl

    def gunsmith(self):
        F, W, P = self.F, self.W, self.P
        aoc, aw = self.ao()
        m = F.sep(self.masks())
        mx = m[0]
        nmx = 1.0 - mx
        prgb, pa = self.pattern() or ((0.5, 0.5, 0.5), 1.0)
        chm, ch_on = 1.0, False
        if self.has_case_hardening():
            ramp = self.case_hardening_ramp()
            if ramp is not None:
                # case hardened areas (mask green) take the ramp instead of the pattern; its alpha is metalness
                ch_on = True
                prgb = F.mix(prgb, ramp[0], m[1])
                pa = F.mix(pa, ramp[1], m[1])
                chm = F.mix(1.0, pa, m[1])
        dur = F.max(0.0, F.smoothstep(0.0, 0.5, pa))
        soft = F.mul(self.WS, dur)
        ov = self.overlay_layer()
        dm, ow = self.overlay_wear(ov, self.wear_term(), soft)
        x = ((F.min(aw, nmx) + self.wear_term()) * self.wmul() + self.edge_band(pa)) * dur * dm
        full = F.gt(mx, 0.99)
        worn = self.overlay_worn(ov, F.mix(F.smoothstep(F.sub(0.58, soft), F.add(0.68, soft), x), x, full), ow)
        ba = self.overlay_alpha(ov, ow)
        k = self.overlay_material(ov, ow, ba)
        e, q, g, ga, _aw, ay, cav = self._aged()
        mt = self.paint_metal_tex()
        pm = mt if mt is not None else self.M.f("g_flPaintMetalness", 0.0)
        rt = self.paint_rough_tex()
        if rt is None:
            gpr = self.M.f("g_flPaintRoughness", 0.3)
            edge = 1.0 - F.min(1.0, pa * 2.0)
            rt = F.mix(gpr, F.mix(edge * edge * 0.85 + 0.15, gpr, F.ge(pa, 0.5)), mx)
        if ch_on:
            rt = F.mix(rt, rt * (1.0 - 0.25 * F.lum(prgb)), m[1])
        rr, r_, metal_p = self._aged_rough(rt, e, q, g, ga)
        if ch_on:
            metal_p = F.mix(chm * F.mix(1.0, F.pow((1.0 - q) * ga * F.lum(g), 0.5), W), 1.0, e)
        wr, wm, _ = self.wmet()
        rough = F.mix(wr, F.mix(F.min(1.0, rr + r_ * W * 0.5), rr, mx), F.mix(F.max(0.0, 1.0 - worn), 1.0, full))
        metal = F.mix(F.mix(pm, wm, worn), metal_p, mx)
        rough = F.mix(rough, P.f("g_fOverlayRoughness"), k)
        metal = F.mix(metal, P.f("g_fOverlayMetalness"), k)
        pearl = self.pearl(1.0 - worn)
        if P.i("g_bPearlescentOnMetallicOnly"):
            pearl = pearl * mx
        pearl = F.mix(pearl, P.f("g_fOverlayPearlescentMask") - worn, k)
        pc = F.mix(prgb, F.mul(prgb, P.f("g_flColorBrightness", 1.0)), F.max(mx, float(P.i("g_nColorAdjustmentMode"))))
        if ov is None:
            c = F.mul(F.mix(pc, self._aged_color(pc, e, q, g, mx), mx), g)
        else:
            # metal parts: the aged tone under the overlay (faded by the overlay's own wear);
            # painted parts: the paint (with the bare weapon where worn) under the overlay
            metal_part = self.overlay_blend(self._aged_color(pc, e, q, g, mx), ov, (1.0 - ow) * ba)
            paint_part = self.overlay_blend(F.mix(F.sat(pc), self.wcol(), worn), ov, ba)
            c = F.mul(F.mix(paint_part, metal_part, mx), g)
        col = self.levels(c, F.lum(F.mix(pc, F.mul(pc, self.C[1]), mx)), self.lvl_mix(F.mix(pm, chm, mx)))
        return F.mix(col, self.wcol(), worn * nmx), rough, metal, pearl


# ====================================================================== groups

def _socket(g, name, in_out, stype, default=None, lo=None, hi=None):
    s = g.interface.new_socket(name, in_out=in_out, socket_type=stype)
    if default is not None and hasattr(s, "default_value"):
        s.default_value = default
    if lo is not None and hasattr(s, "min_value"):
        s.min_value = lo
    if hi is not None and hasattr(s, "max_value"):
        s.max_value = hi
    return s


def build_skin_group(name, color_params, metal_params, load_image, colors, metal_remap=(0.0, 1.0)):
    """A node group holding one skin's compositor. Returns the group."""
    g = bpy.data.node_groups.new(name, 'ShaderNodeTree')
    _socket(g, "UV", 'INPUT', 'NodeSocketVector').hide_value = True
    s = _socket(g, "Wear", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    try:
        s.subtype = 'FACTOR'
    except (TypeError, AttributeError):
        pass
    for i in range(4):
        _socket(g, "Color %d" % i, 'INPUT', 'NodeSocketColor', tuple(colors[i]) + (1.0,))
    _socket(g, "Color", 'OUTPUT', 'NodeSocketColor')
    _socket(g, "Roughness", 'OUTPUT', 'NodeSocketFloat')
    _socket(g, "Metallic", 'OUTPUT', 'NodeSocketFloat')
    _socket(g, "Pearlescence", 'OUTPUT', 'NodeSocketFloat')
    gin = g.nodes.new('NodeGroupInput')
    gout = g.nodes.new('NodeGroupOutput')
    comp = Compositor(g, color_params, metal_params, load_image, gin)
    col, rough, metal, pearl = comp.build()
    F = comp.F
    metal = F.mix(metal_remap[0], metal_remap[1], metal)
    for sock_name, val in (("Color", col), ("Roughness", F.sat(rough)), ("Metallic", F.sat(metal)),
                           ("Pearlescence", F.sat(pearl))):
        F.feed(gout.inputs[sock_name], val)
    g["cs2_skin_style"] = comp.style
    from .nodes_build import auto_layout
    auto_layout(g)
    return g


SURFACE_GROUP = "CS2 Weapon Surface"
SURFACE_VERSION = 3


def _cross(F, a, b):
    n = F.new('ShaderNodeVectorMath', operation='CROSS_PRODUCT')
    F.feed(n.inputs[0], a)
    F.feed(n.inputs[1], b)
    return nm.Ex(F, n.outputs[0], 'v')


def _reflect(F, i, n):
    """GLSL reflect(I, N) = I - 2 dot(N, I) N."""
    return F.sub(i, F.mul(n, F.dot(n, i) * 2.0))


def _hue_wheel(F, h):
    """csgo_weapon's iridescence colour: h in [0, 6) around the hue wheel."""
    sector = F.floor(h)
    f = h - sector
    g = 1.0 - f
    table = [(1.0, f, 0.0), (g, 1.0, 0.0), (0.0, 1.0, f), (0.0, g, 1.0), (f, 0.0, 1.0), (1.0, 0.0, g)]
    out = F.vec3(*table[5])
    for i in range(4, -1, -1):      # pick the sector's colour (sector < i + 1)
        out = F.mix(F.vec3(*table[i]), out, F.ge(sector, i + 0.5))
    return out


def surface_group():
    """csgo_weapon's paint shading on top of a Principled BSDF:
    pearlescence (hue rotation that grows towards grazing angles), glitter (sparkling normal flakes with a
    rainbow tint) and iridescence (view-dependent hue in the reflection), all limited by the skin's SFX mask
    (the "Pearlescence" channel of the roughness pass)."""
    g = bpy.data.node_groups.get(SURFACE_GROUP)
    if g is not None and g.get("cs2_version") == SURFACE_VERSION:
        return g
    if g is None:
        g = bpy.data.node_groups.new(SURFACE_GROUP, 'ShaderNodeTree')
    g.nodes.clear()
    g.interface.clear()
    g["cs2_version"] = SURFACE_VERSION
    _socket(g, "Color", 'INPUT', 'NodeSocketColor', (0.5, 0.5, 0.5, 1.0))
    _socket(g, "Roughness", 'INPUT', 'NodeSocketFloat', 0.5, 0.0, 1.0)
    _socket(g, "Metallic", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    _socket(g, "Pearlescence", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    _socket(g, "Pearlescent Scale", 'INPUT', 'NodeSocketFloat', 0.0, -6.0, 6.0)
    _socket(g, "Normal", 'INPUT', 'NodeSocketVector').hide_value = True
    _socket(g, "Glitter Normal", 'INPUT', 'NodeSocketColor', (0.502, 0.502, 0.0, 0.0))
    _socket(g, "Glitter Alpha", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    _socket(g, "Glitter Intensity", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 10.0)
    _socket(g, "Glitter Rainbow Spread", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    _socket(g, "Glitter Rainbow Balance", 'INPUT', 'NodeSocketFloat', 0.25, -1.0, 1.0)
    _socket(g, "Iridescent Strength", 'INPUT', 'NodeSocketFloat', 0.0, 0.0, 1.0)
    _socket(g, "Iridescent Scale", 'INPUT', 'NodeSocketFloat', 1.0, -10.0, 10.0)
    _socket(g, "Iridescent Hue Shift", 'INPUT', 'NodeSocketFloat', 0.0, -1.0, 1.0)
    s = _socket(g, "Light Direction", 'INPUT', 'NodeSocketVector', (0.3, 0.3, 0.9))
    _socket(g, "BSDF", 'OUTPUT', 'NodeSocketShader')
    gin = g.nodes.new('NodeGroupInput')
    gout = g.nodes.new('NodeGroupOutput')
    F = nm.NodeMath(g)
    I = lambda name, k='f': F.wrap(gin.outputs[name], k)
    c = I("Color", 'v')
    N = F.normalize(I("Normal", 'v'))
    rough, metal = I("Roughness"), I("Metallic")
    mask = I("Pearlescence")
    geo = F.new('ShaderNodeNewGeometry')
    V = F.wrap(geo.outputs["Incoming"], 'v')                 # towards the viewer
    Ng = F.wrap(geo.outputs["Normal"], 'v')                  # without the normal map

    # -- pearlescence
    scale = I("Pearlescent Scale")
    ang = scale * (1.0 - F.dot(V, N)) * mask
    ca, sa = F.cos(ang), F.sin(ang)
    k = 1.0 / math.sqrt(3.0)
    kv = (k, k, k)
    rot = F.mul(c, ca) + F.mul(_cross(F, kv, c), sa) + F.mul(F.mul(kv, F.dot(kv, c)), 1.0 - ca)
    mx = F.max3(c)
    x, y, z = F.sep(c)
    sat = F.div(mx - F.min(x, F.min(y, z)), F.max(mx, 1e-6))
    c = F.mix(c, F.mix(F.lum(c), rot, F.pow(sat, 0.125)), F.gt(F.abs(scale), 0.0))

    # -- glitter
    gi = I("Glitter Intensity")
    gmask = mask * F.min(1.0, gi)
    gr, gg, _gb = F.sep(I("Glitter Normal", 'v'))
    ex = gr + gg - 1.00392162799835
    ey = gr - gg
    gn = F.normalize(F.vec3(ex, ey, 1.0 - F.abs(ex) - F.abs(ey)))
    gnx, gny, gnz = F.sep(gn)
    n4x, n4y, n4z = gnx * gnz, gny * gnz, gnz * gnz
    tan = F.new('ShaderNodeTangent', direction_type='UV_MAP')
    tan.uv_map = "TEXCOORD_0"
    T = F.normalize(F.wrap(tan.outputs["Tangent"], 'v'))
    B = _cross(F, N, T)
    Nfl = F.normalize(F.add(F.add(F.mul(T, n4x), F.mul(B, F.mul(n4y, -1.0))), F.mul(N, n4z + 1.0)))
    spread, balance = I("Glitter Rainbow Spread"), I("Glitter Rainbow Balance")
    r = F.sin(F.mul(_reflect(F, V, Nfl), F.mix(12.0, 5.6, spread)))
    th = F.mix(0.99, 0.8, spread)
    inv = 1.0 / (1.0 - th)
    a = F.mul(F.max(F.sub(r, th), 0.0), inv)
    b = F.mul(F.max(F.sub(F.mul(r, -1.0), th), 0.0), inv)
    ax, ay, az = F.sep(a)
    a_yzx = F.vec3(ay, az, ax)
    p = 4.0 - 3.5 * F.max(0.0, spread)
    spark = F.add(F.add(F.pow(F.lum(F.sat(F.mul(r, -1.0))), 4.0),
                        F.lum(F.sat(F.sub(0.15, r))) * F.max(0.0, balance)),
                  F.mul(F.add(a, F.pow(F.add(a_yzx, F.mul(b, F.max(0.0, balance * -1.0))), p)),
                        4.0 * F.max(0.0, 1.0 - balance)))
    galpha = I("Glitter Alpha")
    tint = F.mul(F.normalize(F.max(c, 0.0003)), 1.06)
    sparkle = F.mul(F.add(F.mul(spark, 0.05), F.mul(F.mul(spark, tint), 0.95)),
                    galpha * F.max(F.dot(V, N), 0.0) * gi * mask)
    k5 = gmask * galpha * F.abs(1.0 - n4z)
    rough = rough * (1.0 - k5 * 0.25)
    c = F.mul(c, F.mix(1.0 + k5 * 2.5, 1.0, F.smoothstep(0.0, 0.8, F.lum(c))))
    metal = F.max(metal, k5 * 0.5 * gmask)

    # -- iridescence (tints the reflection colour: what a metal shows as its base colour)
    f0 = F.mix((0.02, 0.02, 0.02), c, metal)
    L = F.normalize(I("Light Direction", 'v'))
    h = F.fract((F.dot(V, Ng) + F.dot(V, L)) * I("Iridescent Scale") + I("Iridescent Hue Shift")) * 6.0
    hc = _hue_wheel(F, h)
    lf = F.lum(f0)
    nh = F.normalize(F.max(hc, 0.001))
    iri = F.sat(F.mix(f0, F.mul(nh, F.min(F.div(lf, F.lum(nh)), 3.0 * lf * F.max3(hc))),
                      I("Iridescent Strength") * mask))
    c = F.mix(c, iri, metal)

    bsdf = g.nodes.new('ShaderNodeBsdfPrincipled')
    F.feed(bsdf.inputs["Base Color"], c)
    F.feed(bsdf.inputs["Roughness"], F.sat(rough))
    F.feed(bsdf.inputs["Metallic"], F.sat(metal))
    g.links.new(gin.outputs["Normal"], bsdf.inputs["Normal"])
    em_key = "Emission Color" if "Emission Color" in bsdf.inputs else "Emission"
    F.feed(bsdf.inputs[em_key], sparkle)
    bsdf.inputs["Emission Strength"].default_value = 1.0
    g.links.new(bsdf.outputs["BSDF"], gout.inputs["BSDF"])
    from .nodes_build import auto_layout
    auto_layout(g)
    return g
