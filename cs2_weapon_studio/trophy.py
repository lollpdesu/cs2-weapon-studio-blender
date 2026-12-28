"""The Major trophies, coins, medals and pins in Blender: model, materials and the printed text.

csgo_complex / csgo_simple / csgo_vertexlitgeneric as the trophies use them:
  colour     g_tColor x g_vColorTint (sRGB), darkened by g_tAmbientOcclusion (the engraving lives there)
  metalness  g_tMetalness (green), with F_METALNESS_TEXTURE alone the colour's alpha, or g_flMetalness
  F_TINT_MASK   the tint is only where g_tTintMask says;  F_DETAIL_TEXTURE   a brushed pattern over the colour
  roughness  the normal map's blue channel, the normal from its red and green
  F_SELF_ILLUM   light of its own: mix(tint, colour x tint, g_flSelfIllumAlbedoFactor) x brightness x scale x mask
  F_TRANSLUCENT / F_ALPHA_TEST   alpha from the colour's alpha;  F_ADDITIVE_BLEND   adds its light to what is behind
csgo_glass (the crystal globes): the game bends its reflection cube; here the glass is traced for real, tinted by
  g_tGlassTintColor, as rough as its normal map says.
csgo_weapon_sticker (the hologram on one badge) and csgo_effects (the candle on the cupcake) in short.
The bars of a Premier medal are there or not by the material's own expressions (see bars()).

The CS2 trophies print their text over the colour of their "_text" material (trophy_cs2_*.vcompmat: a Panorama panel of
2048 px). text_image() draws that panel from its layout in the game's own font, Stratum2 Regular with the digits of
Stratum2 Regular Monodigit, with 1 px between letters."""

import os
import struct

import bpy
import numpy as np

from . import cs2data as cd
from . import importer
from . import materials as mats
from . import meshdata as md
from . import textures as tx
from . import trophy_list as tl

UV0 = mats.UV0
TEXT_NODE = "Trophy Text"
GLITTER_NODE = "Glitter Amount"     # how much of the glitter is there (second value: what the frost of weather.py leaves of it)
COVER_NODE = "Clear Cover"      # what shines through a thin glass cover (the frost of weather.py closes it)
LIFT = 0.004                    # inches: a see-through layer lies this far above the surface it shares its place with
TEXT_RES = 2048
# (font size, margin above, margin below) of each label of the two layouts, and the text colour
CHAMPIONS = ([(80, 16, 0), (100, 0, 16), (40, 0, 0), (40, 10, 0), (40, 10, 0), (40, 10, 0), (40, 10, 0)], "#f5dd2a")
FINALISTS = ([(80, 20, 0), (100, 10, 16), (60, 0, 16), (50, 10, 20), (40, 10, 0)], "#ffffff")
CHAMPION_FIELDS = ("Event", "Team", "Player 1", "Player 2", "Player 3", "Player 4", "Player 5")
FINALIST_FIELDS = ("Event", "1st", "2nd", "3rd - 4th", "5th - 8th")


# ---------------------------------------------------------------------- materials

def _linear(c):
    return tuple(x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c)


def _own(path):
    return bool(path) and "materials/default/" not in path


class _Nodes:
    def __init__(self, nt):
        self.nt = nt

    def new(self, kind, loc, **props):
        n = self.nt.nodes.new(kind)
        n.location = loc
        for k, v in props.items():
            setattr(n, k, v)
        return n

    def link(self, a, b):
        self.nt.links.new(a, b)

    def image(self, img, loc, uv, label):
        n = self.new("ShaderNodeTexImage", loc, image=img, label=label)
        self.link(uv, n.inputs["Vector"])
        return n

    def channel(self, img, loc, uv, label, i):
        sep = self.new("ShaderNodeSeparateColor", (loc[0] + 350, loc[1]))
        self.link(self.image(img, loc, uv, label).outputs["Color"], sep.inputs["Color"])
        return sep.outputs[i]

    def multiply(self, a, b, loc):
        n = self.new("ShaderNodeMix", loc, data_type='RGBA', blend_type='MULTIPLY')
        n.inputs[0].default_value = 1.0
        for sock, v in ((n.inputs[6], a), (n.inputs[7], b)):
            if isinstance(v, tuple):
                sock.default_value = v[:3] + (1.0,)
            else:
                self.link(v, sock)
        return n.outputs[2]


def bars(t):
    """The attributes the game gives a Premier medal's materials: as many bars as it has, in its colour or as gold."""
    from . import coin_list, vfx_expr
    colour = min(max(t.get("colour", 0), 1), len(coin_list.COLOURS))
    out = {"$PremierSeasonGold": (1.0 if colour == len(coin_list.COLOURS) else 0.0, 0.0, 0.0, 0.0)}
    for i in range(t.get("bars", 0)):
        out["$PremierSeasonBand%dColor" % (i + 1)] = coin_list.COLOURS[colour - 1][1] + (1.0,)
    return {vfx_expr.name_hash(k): v for k, v in out.items()}


def _read(game, path, t):
    """A material's values, with those its expressions give for this item."""
    vm = mats.read_vmat(game, path)
    if vm is not None and t.get("shelf") == "premier":
        from . import composite as cp
        from . import vfx_expr
        for k, v in vfx_expr.dynamic_params(cp.read_kv3(game, path) or {}, cp.material_params(game, path) or {}, 0.0, bars(t)).items():
            vm["vectors" if isinstance(v, list) else "floats"][k] = v
    return vm


def _hidden(vm):
    """The game never shows it: a black backing in the same place as the front, turned inwards, or a bar the medal lacks."""
    return vm is not None and ("black_unlit" in vm["shader"] or bool(vm["ints"].get("F_ALPHA_TEST"))
                               and float(vm["floats"].get("g_flAlphaTestReference", 0.5)) >= 1.0)


def _added(N, out, surface, mat):
    """The light of a surface is added to what is behind it."""
    clear, add = N.new("ShaderNodeBsdfTransparent", (250, -250)), N.new("ShaderNodeAddShader", (700, 50))
    out.location.x = max(out.location.x, 900)
    N.link(clear.outputs[0], add.inputs[0])
    N.link(surface, add.inputs[1])
    N.link(add.outputs[0], out.inputs["Surface"])
    mats._set_blend(mat, 'BLEND')


def _cover(game, N, bsdf, out, uv, tex, mat):
    """A thin glass cover (csgo_glass without F_OPAQUE_CUBEMAP_REFRACTION): it reflects, dust lies on it, and the rest of
    what lies under it shines through in its colour, deeper where the way through is longer."""
    def math(op, loc, a, b=None):
        n = N.new("ShaderNodeMath", loc, operation=op)
        for sock, v in zip(n.inputs, (a, b)):
            if isinstance(v, (int, float)):
                sock.default_value = v
            elif v is not None:
                N.link(v, sock)
        return n.outputs[0]
    geo = N.new("ShaderNodeNewGeometry", (-1500, -900))
    side = N.new("ShaderNodeVectorMath", (-1300, -900), operation='DOT_PRODUCT')
    N.link(geo.outputs["Normal"], side.inputs[0])
    N.link(geo.outputs["Incoming"], side.inputs[1])
    facing = math('ABSOLUTE', (-1100, -900), side.outputs["Value"])
    edge = math('POWER', (-700, -900), math('SUBTRACT', (-900, -900), 1.0, facing), 5.0)
    left = math('MULTIPLY', (-500, -900), math('SUBTRACT', (-600, -1000), 1.0, edge), 0.96)
    bsdf.inputs["Base Color"].default_value = (0.0, 0.0, 0.0, 1.0)
    bsdf.inputs["IOR"].default_value = 1.5
    if _own(tex.get("g_tGlassDust")):
        dust = N.image(tx.load_image(game, tex["g_tGlassDust"], "rgba"), (-900, 400), uv, "Glass Dust")
        lit = N.new("ShaderNodeVectorMath", (-550, 400), operation='SCALE')
        N.link(dust.outputs["Color"], lit.inputs[0])
        N.link(dust.outputs["Alpha"], lit.inputs["Scale"])
        N.link(lit.outputs[0], bsdf.inputs["Base Color"])
        left = math('MULTIPLY', (-300, -900), left, math('SUBTRACT', (-450, 200), 1.0, dust.outputs["Alpha"]))
    through = N.new("ShaderNodeVectorMath", (0, -900), operation='SCALE')
    through.inputs[0].default_value = (1.0, 1.0, 1.0)
    N.link(left, through.inputs["Scale"])
    if _own(tex.get("g_tGlassTintColor")):
        tint = N.image(tx.load_image(game, tex["g_tGlassTintColor"], "color"), (-900, 750), uv, "Glass Tint")
        way = math('SUBTRACT', (-900, -1200), 1.0, math('MULTIPLY', (-1100, -1200), facing, facing))
        deep = math('INVERSE_SQRT', (-500, -1200), math('SUBTRACT', (-600, -1200), 1.0, math('MULTIPLY', (-750, -1200), way, 0.4444444)))
        gamma = N.new("ShaderNodeGamma", (-300, 750))
        N.link(tint.outputs["Color"], gamma.inputs["Color"])
        N.link(deep, gamma.inputs["Gamma"])
        N.link(gamma.outputs[0], through.inputs[0])
    clear, add = N.new("ShaderNodeBsdfTransparent", (300, -700)), N.new("ShaderNodeAddShader", (700, 50))
    clear.name = clear.label = COVER_NODE
    out.location.x = max(out.location.x, 900)
    N.link(through.outputs[0], clear.inputs["Color"])
    N.link(clear.outputs[0], add.inputs[0])
    N.link(bsdf.outputs[0], add.inputs[1])
    N.link(add.outputs[0], out.inputs["Surface"])
    mats._set_blend(mat, 'BLEND')


def _hologram(game, N, bsdf, uv, tex, floats):
    """A sticker's material on the part: where its effect map covers, the rainbow's colour turns with the view."""
    base = N.image(tx.load_image(game, tex["g_tSticker0"], "color"), (-900, 400), uv, "Color").outputs["Color"]
    if _own(tex.get("g_tSfxMaskSticker0")) and tex.get("g_tHoloSpectrumSticker0"):
        sep = N.new("ShaderNodeSeparateColor", (-650, 750))
        N.link(N.image(tx.load_image(game, tex["g_tSfxMaskSticker0"], "data"), (-900, 750), uv, "Effect: cover, hue, row").outputs["Color"], sep.inputs["Color"])
        geo, dot = N.new("ShaderNodeNewGeometry", (-900, 1050)), N.new("ShaderNodeVectorMath", (-700, 1050), operation='DOT_PRODUCT')
        N.link(geo.outputs["Incoming"], dot.inputs[0])
        N.link(geo.outputs["True Normal"], dot.inputs[1])
        turn, row = N.new("ShaderNodeMath", (-480, 950), operation='ADD'), N.new("ShaderNodeMath", (-480, 750), operation='SUBTRACT')
        N.link(dot.outputs["Value"], turn.inputs[0])
        N.link(sep.outputs[1], turn.inputs[1])
        row.inputs[0].default_value = 1.0
        N.link(sep.outputs[2], row.inputs[1])
        at = N.new("ShaderNodeCombineXYZ", (-300, 850))
        N.link(turn.outputs[0], at.inputs[0])
        N.link(row.outputs[0], at.inputs[1])
        rainbow = N.image(tx.load_image(game, tex["g_tHoloSpectrumSticker0"], "color"), (-120, 850), at.outputs[0], "Rainbow")
        mix = N.new("ShaderNodeMix", (60, 550), data_type='RGBA', blend_type='MIX')
        N.link(sep.outputs[0], mix.inputs[0])
        N.link(base, mix.inputs[6])
        N.link(rainbow.outputs["Color"], mix.inputs[7])
        base = mix.outputs[2]
    N.link(base, bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = 1.0 if floats.get("g_bMetallicSticker0") else 0.0


def _glow(game, N, uv, tex, floats, vec, color):
    """(colour, strength) of what a material lights by itself."""
    tint = _linear((vec.get("g_vSelfIllumTint") or [1, 1, 1])[:3])
    lit = N.new("ShaderNodeMix", (-100, 750), data_type='RGBA', blend_type='MIX')
    lit.inputs[0].default_value = float(floats.get("g_flSelfIllumAlbedoFactor", 1.0))
    lit.inputs[6].default_value = tint + (1.0,)
    N.link(N.multiply(color, tint, (-350, 850)), lit.inputs[7])
    out = lit.outputs[2]
    if _own(tex.get("g_tSelfIllumMask")):
        mask = N.image(tx.load_image(game, tex["g_tSelfIllumMask"], "data"), (-900, 1050), uv, "Self Illum Mask")
        out = N.multiply(out, mask.outputs["Color"], (100, 850))
    return out, 2.0 ** float(floats.get("g_flSelfIllumBrightness", 1.0)) * float(floats.get("g_flSelfIllumScale", 1.0))


def _material(game, path, t, text=None, relief=None):
    """A new material for one .vmat of a trophy or coin. text: the picture laid over the colour (the CS2 trophies' text); with
    a relief it is the colour itself and the relief its normal map (the name on a CS2 map coin)."""
    vm = _read(game, path, t)
    if vm is not None and "csgo_character" in vm["shader"]:
        mat = mats.build(game, path)
        if mat is not None:
            mat["cs2_character"] = True         # rain and frost lie on it as on an agent (weather.py)
        return mat
    mat, nt, bsdf = mats._new_material(os.path.splitext(path.rsplit("/", 1)[-1])[0])
    mat["cs2_source"] = path
    N = _Nodes(nt)
    out = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial")
    if vm is None:
        return mat
    shader, tex, ints, floats, vec = vm["shader"], vm["textures"], vm["ints"], vm["floats"], vm["vectors"]
    uv = plain = mats._uv(nt, (-1500, 0)).outputs["UV"]
    often, begin = vec.get("g_vTexCoordScale") or [1, 1], vec.get("g_vTexCoordOffset") or [0, 0]
    if any(abs(x - 1.0) > 1e-4 for x in often[:2]) or any(abs(x) > 1e-4 for x in begin[:2]):
        # the textures repeat (glitter); the game counts V from the top
        tile = N.new("ShaderNodeMapping", (-1300, 0))
        tile.inputs["Scale"].default_value = (often[0], often[1], 1.0)
        tile.inputs["Location"].default_value = (begin[0], 1.0 - often[1] - begin[1], 0.0)
        N.link(uv, tile.inputs["Vector"])
        uv = tile.outputs[0]

    color = alpha = None
    if tex.get("g_tColor"):
        img = N.image(tx.load_image(game, tex["g_tColor"], "rgba"), (-900, 400), uv, "Color")
        color, alpha = img.outputs["Color"], img.outputs["Alpha"]
        if relief is not None:
            img.image, img.label = text, TEXT_NODE
        elif text is not None:
            words = N.image(text, (-900, 750), uv, TEXT_NODE)
            words.name = TEXT_NODE
            mix = N.new("ShaderNodeMix", (-600, 600), data_type='RGBA', blend_type='MIX')
            N.link(words.outputs["Alpha"], mix.inputs[0])
            N.link(color, mix.inputs[6])
            N.link(words.outputs["Color"], mix.inputs[7])
            color = mix.outputs[2]
        tint = vec.get("g_vColorTint") or [1, 1, 1, 0]
        if any(abs(t - 1.0) > 1e-3 for t in tint[:3]):
            tinted = N.multiply(color, _linear(tint[:3]), (-350, 450))
            if ints.get("F_TINT_MASK") and _own(tex.get("g_tTintMask")):
                part = N.new("ShaderNodeMix", (-150, 550), data_type='RGBA', blend_type='MIX')
                N.link(N.channel(tx.load_image(game, tex["g_tTintMask"], "data"), (-900, 1000), uv, "Tint Mask", 0), part.inputs[0])
                N.link(color, part.inputs[6])
                N.link(tinted, part.inputs[7])
                tinted = part.outputs[2]
            color = tinted
        if ints.get("F_DETAIL_TEXTURE") and _own(tex.get("g_tDetail")) and (vec.get("TextureDetailMask") or [1])[0] > 0:
            scale = vec.get("g_vDetailTexCoordScale") or [1, 1]
            size = N.new("ShaderNodeMapping", (-1100, 1300))
            size.inputs["Scale"].default_value = (scale[0], scale[1], 1.0)
            N.link(plain, size.inputs["Vector"])
            brushed = N.image(tx.load_image(game, tex["g_tDetail"], "color"), (-900, 1300), size.outputs[0], "Detail")
            twice, over = N.new("ShaderNodeVectorMath", (-600, 1300), operation='SCALE'), N.new("ShaderNodeMix", (0, 500), data_type='RGBA', blend_type='MULTIPLY')
            twice.inputs["Scale"].default_value = 1.9921569
            over.inputs[0].default_value = min(1.0, float(floats.get("g_flDetailBlendFactor", 1.0)))
            N.link(brushed.outputs["Color"], twice.inputs[0])
            N.link(color, over.inputs[6])
            N.link(twice.outputs[0], over.inputs[7])
            color = over.outputs[2]
    if color is not None and ("csgo_effects" in shader or ints.get("F_ADDITIVE_BLEND") and ints.get("F_SELF_ILLUM")):
        # nothing but its light is there
        em = N.new("ShaderNodeEmission", (450, 100))
        if "csgo_effects" in shader:
            strength = N.new("ShaderNodeMath", (200, 0), operation='MULTIPLY')
            strength.inputs[1].default_value = float(floats.get("g_flColorBoost", 1.0)) * float(floats.get("g_flOpacityScale", 1.0))
            N.link(alpha, strength.inputs[0])
            N.link(strength.outputs[0], em.inputs["Strength"])
            N.link(color, em.inputs["Color"])
        else:
            glow, em.inputs["Strength"].default_value = _glow(game, N, uv, tex, floats, vec, color)
            N.link(glow, em.inputs["Color"])
        nt.nodes.remove(bsdf)
        _added(N, out, em.outputs[0], mat)
        return mat

    normal = tex.get("g_tNormal") or tex.get("g_tNormalRoughnessSticker0")
    if relief is not None:
        nm = N.new("ShaderNodeNormalMap", (-350, -450), uv_map=UV0)
        N.link(N.image(relief, (-900, -500), uv, "Normal").outputs["Color"], nm.inputs["Color"])
        N.link(nm.outputs["Normal"], bsdf.inputs["Normal"])
        bsdf.inputs["Roughness"].default_value = (vec.get("TextureRoughness") or [0.08])[0]
    elif _own(normal):
        nm = N.new("ShaderNodeNormalMap", (-350, -450), uv_map=UV0)
        N.link(N.image(tx.load_image(game, normal, "normal"), (-900, -500), uv, "Normal").outputs["Color"], nm.inputs["Color"])
        N.link(nm.outputs["Normal"], bsdf.inputs["Normal"])
        N.link(N.channel(tx.load_image(game, normal, "raw"), (-900, -200), uv, "Roughness (blue)", 2), bsdf.inputs["Roughness"])

    if "csgo_glass" in shader and not ints.get("F_OPAQUE_CUBEMAP_REFRACTION"):
        _cover(game, N, bsdf, out, uv, tex, mat)
        return mat
    if "csgo_glass" in shader:
        tint = tex.get("g_tGlassTintColor")
        if _own(tint):
            N.link(N.image(tx.load_image(game, tint, "color"), (-900, 400), uv, "Glass Tint").outputs["Color"], bsdf.inputs["Base Color"])
        else:
            bsdf.inputs["Base Color"].default_value = _linear((vec.get("GlassTintColor") or [1, 1, 1])[:3]) + (1.0,)
        bsdf.inputs["Transmission Weight"].default_value = 1.0
        bsdf.inputs["IOR"].default_value = 1.5
        for attr in ("use_raytrace_refraction", "use_screen_refraction"):
            if hasattr(mat, attr):
                setattr(mat, attr, True)
        return mat

    if "csgo_weapon_sticker" in shader and tex.get("g_tSticker0"):
        _hologram(game, N, bsdf, uv, tex, dict(floats, **ints))
        mats.add_ao(game, nt, tex.get("g_tAmbientOcclusion"), uv)
        return mat
    if color is not None:
        N.link(color, bsdf.inputs["Base Color"])
    if relief is not None:
        bsdf.inputs["Metallic"].default_value = 1.0
    elif ints.get("F_METALNESS_TEXTURE") and not _own(tex.get("g_tMetalness")) and alpha is not None:
        N.link(alpha, bsdf.inputs["Metallic"])
    elif _own(tex.get("g_tMetalness")):
        N.link(N.channel(tx.load_image(game, tex["g_tMetalness"], "data"), (-900, 100), uv, "Metalness (green)", 1), bsdf.inputs["Metallic"])
    else:
        bsdf.inputs["Metallic"].default_value = min(1.0, max(0.0, float(floats.get("g_flMetalness", 0.0))))
    if ints.get("F_SELF_ILLUM") and color is not None:
        glow, strength = _glow(game, N, uv, tex, floats, vec, color)
        N.link(glow, bsdf.inputs["Emission Color"])
        bsdf.inputs["Emission Strength"].default_value = strength
    if alpha is not None and ints.get("F_ADDITIVE_BLEND"):
        # glitter: what it reflects is added where its alpha is
        dark, part = N.new("ShaderNodeEmission", (450, 200)), N.new("ShaderNodeMixShader", (580, 100))
        dark.inputs["Strength"].default_value = 0.0
        # only its front: from behind it would throw the light of the surface below back at it, again and again (Cycles)
        side, front = N.new("ShaderNodeNewGeometry", (-100, 900)), N.new("ShaderNodeMath", (100, 900), operation='SUBTRACT')
        here, amount = N.new("ShaderNodeMath", (250, 900), operation='MULTIPLY'), N.new("ShaderNodeMath", (400, 900), operation='MULTIPLY')
        front.inputs[0].default_value = amount.inputs[1].default_value = 1.0
        amount.name = amount.label = GLITTER_NODE
        N.link(side.outputs["Backfacing"], front.inputs[1])
        N.link(alpha, here.inputs[0])
        N.link(front.outputs[0], here.inputs[1])
        N.link(here.outputs[0], amount.inputs[0])
        N.link(amount.outputs[0], part.inputs[0])
        N.link(dark.outputs[0], part.inputs[1])
        N.link(bsdf.outputs[0], part.inputs[2])
        _added(N, out, part.outputs[0], mat)
        return mat
    if alpha is not None and ints.get("F_ALPHA_TEST"):
        cut = N.new("ShaderNodeMath", (-350, 250), operation='GREATER_THAN')
        cut.inputs[1].default_value = float(floats.get("g_flAlphaTestReference", 0.5))
        N.link(alpha, cut.inputs[0])
        N.link(cut.outputs[0], bsdf.inputs["Alpha"])
        mats._set_blend(mat, 'CLIP')
    elif alpha is not None and ints.get("F_TRANSLUCENT"):
        N.link(alpha, bsdf.inputs["Alpha"])
        mats._set_blend(mat, 'BLEND')
    mats.add_ao(game, nt, tex.get("g_tAmbientOcclusion"), uv)
    return mat


# ---------------------------------------------------------------------- the printed text

def _metrics(data):
    """(advances {char code: per em}, ascender, descender per em) of an OpenType / TrueType font."""
    def u16(p):
        return struct.unpack_from(">H", data, p)[0]

    def s16(p):
        return struct.unpack_from(">h", data, p)[0]
    table = {data[p:p + 4]: struct.unpack_from(">I", data, p + 8)[0] for p in range(12, 12 + 16 * u16(4), 16)}
    em, n = u16(table[b"head"] + 18), u16(table[b"hhea"] + 34)
    asc, desc = s16(table[b"hhea"] + 4) / em, -s16(table[b"hhea"] + 6) / em
    cmap = table[b"cmap"]
    subs = [cmap + struct.unpack_from(">I", data, cmap + 8 + 8 * i)[0] for i in range(u16(cmap + 2))]
    sub = next(p for p in subs if u16(p) == 4)
    segs = u16(sub + 6)
    adv = {}
    for p in range(sub + 14, sub + 14 + segs, 2):
        last, first, delta, offset = u16(p), u16(p + 2 + segs), u16(p + 2 + 2 * segs), u16(p + 2 + 3 * segs)
        for c in range(first, min(last, 0xFFFE) + 1):
            g = c if offset == 0 else u16(p + 2 + 3 * segs + offset + 2 * (c - first))
            if g or offset == 0:
                g = (g + delta) & 0xFFFF
            if g:
                adv[c] = u16(table[b"hmtx"] + 4 * min(g, n - 1)) / em
    return adv, asc, desc


def _fonts(game):
    """Paths of Stratum2 Regular and its monodigit companion, taken out of the game's stratum2.uifont once."""
    from . import uifont
    want = ("stratum2-regular.otf", "stratum2regular_monodigit.ttf")
    paths = [os.path.join(tx.cache_dir("fonts"), w) for w in want]
    if not all(os.path.isfile(p) for p in paths):
        src = os.path.join(os.path.dirname(game.vpk_file), "panorama", "fonts", "stratum2.uifont")
        files = {os.path.basename(k).lower(): v for k, v in uifont.fonts(src).items()}
        for w, p in zip(want, paths):
            with open(p + ".tmp", "wb") as f:
                f.write(files[w])
            os.replace(p + ".tmp", p)
    return paths


def _letters(game, labels, lines, res):
    """How much text covers each pixel of a panel (res x res, the bottom row first). labels: (font size, margin above, margin
    below) of each line."""
    import blf
    import imbuf
    main_path, digit_path = _fonts(game)
    with open(main_path, "rb") as f:
        main_adv, asc, desc = _metrics(f.read())
    with open(digit_path, "rb") as f:
        digit_adv = _metrics(f.read())[0]
    main_id, digit_id = blf.load(main_path), blf.load(digit_path)
    try:
        ib = imbuf.new((res, res))
        y = 0.0
        for (size, top, bottom), text in zip(labels, list(lines) + [""] * len(labels)):
            y += top
            baseline = y + asc * size
            y += (asc + desc) * size + bottom
            if not text:
                continue
            chars = []
            for ch in text:
                digit = ch.isdigit() and ord(ch) in digit_adv
                adv = (digit_adv if digit else main_adv).get(ord(ch), main_adv.get(ord(" "), 0.25))
                chars.append((ch, digit_id if digit else main_id, adv * size + 1.0))     # 1 px between letters
            x = (res - (sum(a for _c, _f, a in chars) - 1.0)) / 2.0
            for ch, fid, adv in chars:
                if ch != " ":
                    with blf.bind_imbuf(fid, ib):
                        blf.size(fid, size)
                        blf.color(fid, 1.0, 1.0, 1.0, 1.0)
                        blf.position(fid, x, res - baseline, 0)
                        blf.draw_buffer(fid, ch)
                x += adv
        tmp = tx.temp_file("trophy_text")
        imbuf.write(ib, filepath=tmp)
    finally:
        blf.unload(main_path)
        blf.unload(digit_path)
    try:
        src = bpy.data.images.load(tmp, check_existing=False)
        px = np.empty(res * res * 4, np.float32)
        src.pixels.foreach_get(px)
        bpy.data.images.remove(src)
    finally:
        try:
            os.remove(tmp)
        except OSError:
            pass
    return px.reshape(res, res, 4)[..., 3].copy()


def _image(name, px, alpha_mode='STRAIGHT', data=False):
    """A packed byte image of an array (height, width, 4)."""
    img = bpy.data.images.new(name, px.shape[1], px.shape[0], alpha=True, float_buffer=False, is_data=data)
    img.pixels.foreach_set(px.astype(np.float32).ravel())
    img.alpha_mode = alpha_mode
    img.pack()
    return img


def text_image(game, lines, champions=True, name=TEXT_NODE):
    """The text panel of a CS2 trophy: transparent, the letters in the layout's colour."""
    labels, colour = CHAMPIONS if champions else FINALISTS
    out = np.empty((TEXT_RES, TEXT_RES, 4), np.float32)
    out[..., :3] = [int(colour[i:i + 2], 16) / 255.0 for i in (1, 3, 5)]       # an sRGB byte image: the colour as written
    out[..., 3] = _letters(game, labels, lines, TEXT_RES)
    return _image(name, out)


def _blurred(a, sigma):
    n = int(np.ceil(sigma * 3))
    k = np.exp(-np.arange(-n, n + 1) ** 2 / (2.0 * sigma * sigma))
    k /= k.sum()
    for axis in (0, 1):
        wide = np.pad(a, [(n, n) if i == axis else (0, 0) for i in (0, 1)])
        a = sum(w * (wide[i:i + a.shape[0]] if axis == 0 else wide[:, i:i + a.shape[1]]) for i, w in enumerate(k))
    return a


def map_text(game, name):
    """(colour, relief) of the text on a CS2 map coin (cs2_maptoken.vcompmat with layout/composite/cs2_maptoken.vxml): white
    letters with a dark edge, 110 pixels tall on a panel of 1024, raised from the coin."""
    res = 1024
    letters = _letters(game, [(110, res * 0.01, 0), (110, 0, 0)], ["CS2 CONTRIBUTOR", name], res)
    edge, letters = _blurred(letters, 2), _blurred(letters, 1)
    cover = 1.0 - (1.0 - letters) * (1.0 - np.minimum(1.0, edge * 3.0))
    white = np.where(cover > 0.0, letters / np.maximum(cover, 1e-6), 1.0)
    colour = np.stack([white, white, white, cover], -1)
    side = np.pad(cover, 1, mode='edge')
    n = np.stack([(side[1:-1, :-2] - side[1:-1, 2:]) * 5.0, (side[:-2, 1:-1] - side[2:, 1:-1]) * 5.0, np.ones_like(cover)], -1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    relief = np.concatenate([n * 0.5 + 0.5, np.ones_like(cover)[..., None]], -1)
    return _image(name + " | Text", colour, 'CHANNEL_PACKED'), _image(name + " | Relief", relief, 'NONE', True)


def lines_of(obj):
    """The text on a trophy; empty for those that have it in their textures."""
    return str(obj.get("cs2_trophy_text", "")).split("\n") if obj.get("cs2_trophy_text") is not None else []


def _champions(obj):
    return bool(obj.get("cs2_trophy_won"))


def fields_of(obj):
    return CHAMPION_FIELDS if _champions(obj) else FINALIST_FIELDS


def set_lines(obj, lines):
    """Print another text on a trophy that has one."""
    from . import browser as br
    obj["cs2_trophy_text"] = "\n".join(lines)
    nodes = [n for m in obj.data.materials if m is not None and m.library is None and m.node_tree is not None
             for n in m.node_tree.nodes if n.name == TEXT_NODE and n.bl_idname == "ShaderNodeTexImage"]
    if not nodes:
        return
    old = {n.image for n in nodes if n.image is not None}
    img = text_image(cd.Game.open(br.cs2_root(bpy.context)), lines, _champions(obj), next((i.name for i in old), TEXT_NODE))
    for n in nodes:
        n.image = img
    for i in old:
        if i.users == 0:
            bpy.data.images.remove(i)


# ---------------------------------------------------------------------- import

def _lifted(game, m, t):
    """See-through layers often lie exactly on the surface below. Blender would show only one of the two: raise them a hair."""
    if m["normals"] is None:
        return
    P, at = np.asarray(m["positions"], np.float64), [np.unique(m["triangles"][m["tri_material"] == i]) for i in range(len(m["materials"]))]
    keys = [{tuple(p) for p in np.round(P[v], 3)} for v in at]
    up = np.zeros(len(P))
    for i, path in enumerate(m["materials"]):
        vm = _read(game, path, t)
        if vm is None or not len(at[i]):
            continue
        ints = vm["ints"]
        high = 2 if ints.get("F_ADDITIVE_BLEND") else 1 if ints.get("F_TRANSLUCENT") or "csgo_glass" in vm["shader"] and not ints.get("F_OPAQUE_CUBEMAP_REFRACTION") else 0
        others = set().union(*(k for j, k in enumerate(keys) if j != i))
        if high and sum(k in others for k in keys[i]) * 2 > len(keys[i]):
            own = np.setdiff1d(at[i], np.unique(m["triangles"][m["tri_material"] != i]))
            up[own] = high * LIFT
    if up.any():
        m["positions"] = (P + np.asarray(m["normals"], np.float64) * up[:, None]).astype(np.float32)


def _mesh(game, model, name, t):
    """Every mesh of the model as one, turned so that the front faces Blender's Front view."""
    parts = [importer._unused_vertices_removed(model.mesh(n)) for n in model.mesh_names]
    materials, out, base = [], {k: [] for k in ("positions", "normals", "uv0", "uv1", "triangles", "tri_material")}, 0
    have = {k: all(p.get(k) is not None for p in parts) for k in ("normals", "uv0", "uv1")}
    for p in parts:
        for mp in p["materials"]:
            if mp not in materials:
                materials.append(mp)
        out["positions"].append(p["positions"])
        for k in have:
            if have[k]:
                out[k].append(p[k])
        out["triangles"].append(p["triangles"] + base)
        out["tri_material"].append(np.array([materials.index(mp) for mp in p["materials"]], np.int32)[p["tri_material"]])
        base += len(p["positions"])
    m = {k: np.concatenate(v) if v else None for k, v in out.items()}
    m["materials"] = materials
    hidden = [i for i, p in enumerate(materials) if _hidden(_read(game, p, t))]
    if hidden:
        keep = ~np.isin(m["tri_material"], hidden)
        left = [i for i in range(len(materials)) if i not in hidden]
        place = np.full(len(materials), -1, np.int32)
        place[left] = np.arange(len(left))
        m["triangles"], m["tri_material"] = m["triangles"][keep], place[m["tri_material"][keep]]
        m["materials"] = materials = [materials[i] for i in left]
        m = importer._unused_vertices_removed(m)
    _lifted(game, m, t)
    # the game's front is +Y; the importer's axes would put it to the side
    turn = np.linalg.inv(importer._AXES) @ np.array([[-1.0, 0.0, 0.0], [0.0, -1.0, 0.0], [0.0, 0.0, 1.0]])
    for k in ("positions", "normals"):
        if m[k] is not None:
            m[k] = (np.asarray(m[k], np.float64) @ turn.T).astype(np.float32)
    return importer._build_mesh(name, m), materials


def import_trophy(context, game, did, trophy, lines=None):
    """A trophy or coin of the item list in a collection of its own at the 3D cursor. lines: another text than its own."""
    raw = game.read(trophy["model"] + "_c")
    if raw is None:
        raise RuntimeError("model not found: " + trophy["model"])
    name = trophy["name"]
    me, materials = _mesh(game, md.Model(raw), name, trophy)
    obj = bpy.data.objects.new(name, me)
    importer.new_collection(context, name).objects.link(obj)
    obj.location = context.scene.cursor.location
    won, text, relief = trophy.get("place") == tl.PLACES[0], None, None
    if trophy.get("map"):
        text, relief = map_text(game, trophy["map"])
    if trophy.get("lines"):
        n = len(trophy["lines"])
        lines = ([str(x) for x in lines] + [""] * n)[:n] if lines else trophy["lines"]
        obj["cs2_trophy_text"], obj["cs2_trophy_won"] = "\n".join(lines), won
        text = text_image(game, lines, won, name + " | Text")
    for p in materials:
        # the composite material prints on the materials called "_text"
        printed = p.rsplit("/", 1)[-1].endswith("_text.vmat")
        me.materials.append(_material(game, p, trophy, text if printed else None, relief if printed else None))
    obj["cs2_trophy"] = str(did)
    obj["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))
    for o in context.selected_objects:
        o.select_set(False)
    obj.select_set(True)
    context.view_layer.objects.active = obj
    return obj


# ---------------------------------------------------------------------- UI

def draw(layout, obj):
    """What is printed on a CS2 trophy, to change it."""
    fields = fields_of(obj) if obj.get("cs2_trophy_text") is not None else ()
    if not fields:
        return
    col = layout.column(align=True)
    for i, label in enumerate(fields):
        split = col.split(factor=0.3, align=True)
        split.label(text=label)
        split.prop(obj, "cs2studio_trophy_%d" % i, text="")


def _field(i):
    def get(self):
        lines = lines_of(self)
        return lines[i] if i < len(lines) else ""

    def put(self, value):
        lines = lines_of(self)
        value = value.replace("\n", " ").strip()
        if i < len(lines) and lines[i] != value:
            lines[i] = value
            set_lines(self, lines)
    return bpy.props.StringProperty(name=CHAMPION_FIELDS[i], maxlen=100, get=get, set=put, options=set(),
                                    description="A line of the text on the trophy")


def register():
    for i in range(len(CHAMPION_FIELDS)):
        setattr(bpy.types.Object, "cs2studio_trophy_%d" % i, _field(i))


def unregister():
    for i in range(len(CHAMPION_FIELDS)):
        delattr(bpy.types.Object, "cs2studio_trophy_%d" % i)
