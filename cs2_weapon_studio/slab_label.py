"""The sticker slab's label: frame in the sticker's rarity colour and the printed text.

The game draws the label at runtime. kc_sticker_display_case's colour texture holds an empty label box at
the top left (texture pixels 12-498 x 15-112 of 1024) with the barcode and the CS tab; its tint mask covers the
box frame and the tab, which the game tints with the sticker's rarity colour (items_game sticker_kits
item_rarity -> rarities -> colors, e.g. mythical #8847ff). The text is a Panorama panel of 1024 px
(panorama/layout/composite/cs2_sticker_display_text.vxml), printed over the texture by
compmatdata/kc_sticker_display_case.vcompmat:
    COUNTER-STRIKE 2                    MINT GRADED STICKER
    <sticker name>
                                                 <sticker id, 10 digits>
It is set in Noto Sans (the game's own font file), with whole pixels per letter. A line shrinks until it fits its row:
20 px becomes 17, 30 px becomes 25 or, with a long name, less. A shadow of the same colour thickens the letters.
"""

import math
import os
import struct

import bpy
import numpy as np

from . import textures as tx

BOX_PX = (12, 15, 498, 112)                                 # the label box in texture pixels, top-left origin
BOX = tuple(v / 1024 for v in BOX_PX)
SCALE = 4                                                   # label image pixels per texture pixel
WIDTH, HEIGHT = (BOX_PX[2] - BOX_PX[0]) * SCALE, (BOX_PX[3] - BOX_PX[1]) * SCALE
ASCENT, DESCENT = 2189 / 2048, 600 / 2048                   # of Noto Sans, per em
# (text getter, left, top, width and height of the row, font size, right-aligned, how much light the letters take away,
#  blur in label image pixels and edge power that thicken them). The last three were measured on the game's texture.
LINES = (
    (lambda name, sid: "COUNTER-STRIKE 2", 25, 23, 465, 25, 20, False, 0.749, (8, 6), 5.0),
    (lambda name, sid: "MINT GRADED STICKER", 25, 23, 465, 25, 20, True, 0.749, (8, 6), 5.0),
    (lambda name, sid: name, 25, 48, 470, 35, 30, False, 0.831, (8, 6), 4.0),
    (lambda name, sid: "%010d" % int(sid), 25, 85, 465, 25, 20, True, 0.48, (4, 4), 2.5),
)
MIN_SIZE = 8
RARITY_FALLBACK = "#b0c3d9"


def hex_to_linear(h):
    h = (h or RARITY_FALLBACK).lstrip("#")
    c = [int(h[i:i + 2], 16) / 255.0 for i in (0, 2, 4)]
    return tuple(x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c)


def _advances(path):
    """{character code: advance per em} of a TrueType font file."""
    with open(path, "rb") as f:
        raw = f.read()
    u16 = lambda p: struct.unpack_from(">H", raw, p)[0]
    table = {raw[p:p + 4]: struct.unpack_from(">I", raw, p + 8)[0] for p in range(12, 12 + 16 * u16(4), 16)}
    em, n = u16(table[b"head"] + 18), u16(table[b"hhea"] + 34)
    cmap = table[b"cmap"]
    subs = [cmap + struct.unpack_from(">I", raw, cmap + 8 + 8 * i)[0] for i in range(u16(cmap + 2))]
    sub = next(p for p in subs if u16(p) == 4)              # characters U+0000 - U+FFFF
    segs = u16(sub + 6)                                     # (twice their number: the size of each array)
    out = {}
    for p in range(sub + 14, sub + 14 + segs, 2):
        last, first, delta, offset = u16(p), u16(p + 2 + segs), u16(p + 2 + 2 * segs), u16(p + 2 + 3 * segs)
        for c in range(first, min(last, 0xFFFE) + 1):
            g = c if offset == 0 else u16(p + 2 + 3 * segs + offset + 2 * (c - first))
            if g or offset == 0:
                g = (g + delta) & 0xFFFF
            if g:
                out[c] = u16(table[b"hmtx"] + 4 * min(g, n - 1)) / em
    return out


class _Font:
    """The game's Noto Sans while the label is drawn (Blender's own font if it is missing). The file is closed again
    afterwards, so that an update of the game can replace it."""

    def __init__(self, game):
        self.path = os.path.join(os.path.dirname(game.vpk_file), "panorama", "fonts", "notosans-regular.ttf")
        self.id, self.table = 0, {}

    def __enter__(self):
        import blf
        try:
            self.table = _advances(self.path)
            fid = blf.load(self.path)
            self.id = fid if fid is not None and fid >= 0 else 0
        except Exception as e:
            print("CS2 slab: the game's font is not readable, using Blender's:", e)
        if self.id == 0:
            self.table = {}
        return self

    def __exit__(self, *_exc):
        import blf
        if self.id:
            blf.unload(self.path)

    def advance(self, ch, size):
        """Whole pixels, rounded the way FreeType does (first to 1/64)."""
        import blf
        em = self.table.get(ord(ch))
        if em is None:                                      # not in the font: the fallback font's width
            blf.size(self.id, 256)
            em = (blf.dimensions(self.id, "|" + ch + "|")[0] - blf.dimensions(self.id, "||")[0]) / 256
        return (int(em * size * 64 + 0.5) + 32) // 64


def _fitted(font, text, width, height, size):
    """The largest font size that fits the row."""
    while size > MIN_SIZE and (math.ceil(ASCENT * size) + math.ceil(DESCENT * size) > height
                               or sum(font.advance(c, size) for c in text) > width):
        size -= 1
    return size


def _line_coverage(font, text, left, baseline, size):
    """(HEIGHT, WIDTH) coverage of one line of text, top row first, drawn letter by letter."""
    import blf
    import imbuf
    ib = imbuf.new((WIDTH, HEIGHT))
    pen, places = left, []
    for ch in text:
        places.append(pen)
        pen += font.advance(ch, size)
    with blf.bind_imbuf(font.id, ib):
        blf.size(font.id, size * SCALE)
        blf.color(font.id, 1.0, 1.0, 1.0, 1.0)
        for ch, x in zip(text, places):
            if ch != " ":
                blf.position(font.id, (x - BOX_PX[0]) * SCALE, (BOX_PX[3] - baseline) * SCALE, 0)
                blf.draw_buffer(font.id, ch)
    tmp = tx.temp_file("slab")
    imbuf.write(ib, filepath=tmp)
    img = bpy.data.images.load(tmp, check_existing=False)
    try:
        arr = np.empty(WIDTH * HEIGHT * 4, np.float32)
        img.pixels.foreach_get(arr)
        return np.flipud(arr.reshape(HEIGHT, WIDTH, 4)[..., 3])
    finally:
        bpy.data.images.remove(img)
        try:
            os.remove(tmp)
        except OSError:
            pass


def _blur(a, n, axis):
    """Mean over n pixels along an axis."""
    pad = [(n // 2 + 1, n - n // 2 - 1) if i == axis else (0, 0) for i in (0, 1)]
    c = np.cumsum(np.pad(a, pad), axis, dtype=np.float64)
    return (np.take(c, range(n, c.shape[axis]), axis) - np.take(c, range(c.shape[axis] - n), axis)) / n


def label_image(game, name, sid):
    """A packed RGBA image of the label text (black, the alpha darkens the label), laid over the label box."""
    alpha = np.zeros((HEIGHT, WIDTH), np.float64)
    with _Font(game) as font:
        for get, left, top, width, height, size, right, strength, blur, power in LINES:
            text = get(name, sid)
            if not text:
                continue
            size = _fitted(font, text, width, height, size)
            if right:
                left += width - sum(font.advance(c, size) for c in text)
            a = _line_coverage(font, text, left, top + int(ASCENT * size + 0.5), size)
            a = np.clip(_blur(_blur(a, blur[0], 1), blur[1], 0), 0.0, 1.0)
            alpha = np.maximum(alpha, strength * (1.0 - (1.0 - a) ** power))
    out = np.zeros((HEIGHT, WIDTH, 4), np.uint8)
    out[..., 3] = np.round(alpha * 255)
    path = tx.temp_file("slab_label")
    tx.write_png(out, path)
    try:
        img = bpy.data.images.load(path, check_existing=False)
        img.name = "Sticker Slab Label | %s" % name
        img.alpha_mode = 'STRAIGHT'
        img.pack()
        tx.neutral_path(img, bpy.path.clean_name(img.name) + ".png")
    finally:
        try:
            os.remove(path)
        except OSError:
            pass
    return img


def apply(game, mat, sticker, rarity_hex):
    """Tint the slab's label frame with the rarity colour and print the label text over its base colour."""
    nt = mat.node_tree
    bsdf = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeBsdfPrincipled"), None)
    if bsdf is None:
        return False
    link = next((l for l in nt.links if l.to_socket == bsdf.inputs["Base Color"]), None)
    prev = link.from_socket if link is not None else None
    uv = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap"), None)
    x, y = bsdf.location.x - 260, bsdf.location.y + 300
    col = prev
    tint_path = (mat.get("cs2_tint_mask") or "")
    if tint_path and prev is not None:
        try:
            timg = tx.load_image(game, tint_path, "raw")
        except Exception as e:
            print("CS2 slab: tint mask not loaded:", e)
            timg = None
        if timg is not None:
            tn = nt.nodes.new("ShaderNodeTexImage")
            tn.image = timg
            tn.label = "Tint Mask"
            tn.location = (x - 500, y + 250)
            if uv is not None:
                nt.links.new(uv.outputs["UV"], tn.inputs["Vector"])
            mul = nt.nodes.new("ShaderNodeMix")
            mul.data_type = 'RGBA'
            mul.blend_type = 'MULTIPLY'
            mul.name = mul.label = "Rarity Tint"
            mul.location = (x - 250, y + 150)
            nt.links.new(tn.outputs["Color"], mul.inputs[0])
            nt.links.new(prev, mul.inputs[6])
            c = hex_to_linear(rarity_hex)
            mul.inputs[7].default_value = (c[0], c[1], c[2], 1.0)
            col = mul.outputs[2]
    img = label_image(game, sticker[1], sticker[0])
    m = nt.nodes.new("ShaderNodeMapping")
    m.vector_type = 'POINT'
    m.location = (x - 500, y - 100)
    # UV (V up) -> label image coordinates: x0..x1 -> 0..1, top of the box (1 - y0) -> 1
    sx = 1.0 / (BOX[2] - BOX[0])
    sy = 1.0 / (BOX[3] - BOX[1])
    m.inputs["Scale"].default_value = (sx, sy, 1.0)
    m.inputs["Location"].default_value = (-BOX[0] * sx, -(1.0 - BOX[3]) * sy, 0.0)
    if uv is not None:
        nt.links.new(uv.outputs["UV"], m.inputs["Vector"])
    tn = nt.nodes.new("ShaderNodeTexImage")
    tn.image = img
    tn.label = "Label Text"
    tn.extension = 'CLIP'
    tn.location = (x - 250, y - 100)
    nt.links.new(m.outputs["Vector"], tn.inputs["Vector"])
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = 'RGBA'
    mix.name = mix.label = "Label Text Over"
    mix.location = (x, y)
    nt.links.new(tn.outputs["Alpha"], mix.inputs[0])
    if col is not None:
        nt.links.new(col, mix.inputs[6])
    nt.links.new(tn.outputs["Color"], mix.inputs[7])
    nt.links.new(mix.outputs[2], bsdf.inputs["Base Color"])
    return True
