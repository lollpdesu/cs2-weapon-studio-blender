"""The sticker slab's label: frame in the sticker's rarity colour and the printed text.

The game draws the label at runtime. kc_sticker_display_case's colour texture holds an empty label box at
the top left (texture pixels 12-498 x 15-112 of 1024) with the barcode and the CS tab; its tint mask covers the
box frame and the tab, which the game tints with the sticker's rarity colour (items_game sticker_kits
item_rarity -> rarities -> colors, e.g. mythical #8847ff). The text, as in the game:
    COUNTER-STRIKE 2                    MINT GRADED STICKER
    <sticker name>
                                                 <sticker id, 10 digits>
"""

import os
import uuid

import bpy
import numpy as np

from . import nametag_text as ntext
from . import textures as tx

BOX = (12 / 1024, 15 / 1024, 498 / 1024, 112 / 1024)        # x0, y0, x1, y1 (top-left origin)
WIDTH = 2048
HEIGHT = int(round(WIDTH * (BOX[3] - BOX[1]) / (BOX[2] - BOX[0])))
# (text getter, x as a fraction of the box, baseline from the top, cap height, sRGB grey, right-aligned)
LINES = (
    (lambda name, sid: "COUNTER-STRIKE 2", 0.032, 0.30, 0.137, 0.42, False),
    (lambda name, sid: "MINT GRADED STICKER", 0.968, 0.30, 0.137, 0.42, True),
    (lambda name, sid: name, 0.032, 0.585, 0.182, 0.13, False),
    (lambda name, sid: "%010d" % int(sid), 0.968, 0.95, 0.13, 0.62, True),
)
MAX_W = 0.936                   # a line never runs past the box margins: long names get smaller
CAP = 0.716                     # Arial's cap height per em
RARITY_FALLBACK = "#b0c3d9"


def hex_to_linear(h):
    h = (h or RARITY_FALLBACK).lstrip("#")
    c = [int(h[i:i + 2], 16) / 255.0 for i in (0, 2, 4)]
    return tuple(x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c)


def _line_alpha(text, x, baseline, cap, right):
    """(HEIGHT, WIDTH) coverage of one line of text, top row first."""
    import blf
    import imbuf
    fid, squeeze = ntext._font()
    px = int(round(cap * HEIGHT / CAP))
    canvas_w = int(np.ceil(WIDTH / squeeze)) + 8
    ib = imbuf.new((canvas_w, HEIGHT))

    def draw(font_id):
        with blf.bind_imbuf(font_id, ib):
            blf.size(font_id, px)
            w, _h = blf.dimensions(font_id, text)
            room = MAX_W * WIDTH / squeeze
            if w > room:
                blf.size(font_id, px * room / w)
                w, _h = blf.dimensions(font_id, text)
            left = x * WIDTH / squeeze - (w if right else 0.0)
            blf.color(font_id, 1.0, 1.0, 1.0, 1.0)
            blf.position(font_id, max(0.0, left), HEIGHT - baseline * HEIGHT, 0)
            blf.draw_buffer(font_id, text)
    try:
        draw(fid)
    except ValueError:
        draw(0)
    tmp = os.path.join(tx.cache_dir("tmp"), "slab_%s.png" % uuid.uuid4().hex)
    imbuf.write(ib, filepath=tmp)
    img = bpy.data.images.load(tmp, check_existing=False)
    try:
        cw, ch = img.size
        arr = np.empty(cw * ch * 4, np.float32)
        img.pixels.foreach_get(arr)
        alpha = np.flipud(arr.reshape(ch, cw, 4)[..., 3])
    finally:
        bpy.data.images.remove(img)
        try:
            os.remove(tmp)
        except OSError:
            pass
    # narrow like the name tag font: output column j averages canvas columns around j / squeeze
    cols = np.clip((np.arange(WIDTH) / squeeze).astype(int), 0, cw - 1)
    return alpha[:, cols]


def label_image(name, sid):
    """A packed RGBA image of the label text (sRGB, transparent elsewhere), laid over the label box."""
    rgb = np.zeros((HEIGHT, WIDTH, 3), np.float32)
    alpha = np.zeros((HEIGHT, WIDTH), np.float32)
    for get, x, baseline, cap, grey, right in LINES:
        text = get(name, sid)
        if not text:
            continue
        a = _line_alpha(text, x, baseline, cap, right)
        rgb = rgb * (1.0 - a[..., None]) + grey * a[..., None]
        alpha = alpha + a * (1.0 - alpha)
    out = np.concatenate([np.round(np.clip(rgb, 0, 1) * 255), np.round(np.clip(alpha, 0, 1) * 255)[..., None]], -1)
    path = os.path.join(tx.cache_dir("tmp"), "slab_label_%s.png" % uuid.uuid4().hex)
    tx.write_png(out.astype(np.uint8), path)
    try:
        img = bpy.data.images.load(path, check_existing=False)
        img.name = "Sticker Slab Label | %s" % name
        img.alpha_mode = 'STRAIGHT'
        img.pack()
        img.filepath = "//%s.png" % bpy.path.clean_name(img.name)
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
    img = label_image(sticker[1], sticker[0])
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
