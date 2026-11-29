"""Draw the name tag text the way the game's composite material does it.

weapons/models/shared/nametag/nametag_default.vcompmat: DRAW_TEXT of the tag's label onto the 512 px
color texture at position (0.04, 0.038), color (241, 241, 241), font "Arial Narrow". Here the text is
drawn into a separate mask image (2048 px, same UV layout) that the material blends over the color
texture, so the text can be changed later without touching the game texture.
"""

import os

import bpy
import numpy as np

from . import textures as tx

SIZE = 2048
POS = (0.04, 0.038)                 # from the composite material (UV, top-left origin)
COLOR = (241, 241, 241)
FONT_EM = 0.09                      # font size as a fraction of the texture (cap height ~ the plate's top half)
MAX_WIDTH = 0.92                    # the plate ends here; longer text is narrowed to fit

_FONTS = {}


def _font_files():
    """Arial Narrow if installed, else Arial narrowed to Arial Narrow's width, else Blender's font."""
    dirs = []
    win = os.environ.get("WINDIR", r"C:\Windows")
    dirs.append(os.path.join(win, "Fonts"))
    local = os.environ.get("LOCALAPPDATA")
    if local:
        dirs.append(os.path.join(local, "Microsoft", "Windows", "Fonts"))
    dirs += ["/Library/Fonts", "/System/Library/Fonts/Supplemental", os.path.expanduser("~/Library/Fonts"),
             "/usr/share/fonts/truetype/msttcorefonts", "/usr/share/fonts/truetype/liberation"]
    narrow = ("ARIALN.TTF", "arialn.ttf", "Arial Narrow.ttf", "LiberationSansNarrow-Regular.ttf")
    regular = ("arial.ttf", "ARIAL.TTF", "Arial.ttf", "LiberationSans-Regular.ttf")
    for names, squeeze in ((narrow, 1.0), (regular, 0.82)):
        for d in dirs:
            for n in names:
                p = os.path.join(d, n)
                if os.path.isfile(p):
                    return p, squeeze
    return None, 0.82


def _font():
    """(blf font id, horizontal squeeze). The font is loaded on every call: Blender unloads fonts
    loaded by add-ons when another .blend file is opened, so a remembered id goes stale
    (blf.load returns the existing id while the font is still loaded)."""
    import blf
    if "path" not in _FONTS:
        _FONTS["path"], _FONTS["squeeze"] = _font_files()
    path = _FONTS["path"]
    fid = blf.load(path) if path else -1
    if fid is None or fid < 0:
        fid = 0                                   # Blender's own font
    return fid, _FONTS["squeeze"]


def text_mask(text):
    """(SIZE, SIZE) float32 coverage of the text, top row first."""
    import blf
    import imbuf
    mask = np.zeros((SIZE, SIZE), np.float32)
    text = (text or "").strip()
    if not text:
        return mask
    fid, squeeze = _font()
    px = int(round(FONT_EM * SIZE))
    blf.size(fid, px)
    w, _h = blf.dimensions(fid, text)
    # find the scale that keeps the text inside the plate
    target = MAX_WIDTH * SIZE - POS[0] * SIZE
    squeeze = min(squeeze, target / max(1.0, w))
    canvas_w = int(np.ceil(SIZE / squeeze)) + 8
    ib = imbuf.new((canvas_w, SIZE))
    ascent = px * 0.905                    # Arial ascent: the text box's top sits at POS

    def draw(font_id):
        with blf.bind_imbuf(font_id, ib):
            blf.size(font_id, px)
            blf.color(font_id, 1.0, 1.0, 1.0, 1.0)
            blf.position(font_id, POS[0] * SIZE / squeeze, SIZE - POS[1] * SIZE - ascent, 0)
            blf.draw_buffer(font_id, text)

    try:
        draw(fid)
    except ValueError:                     # font unloaded meanwhile: use Blender's own font
        draw(0)
    import uuid
    tmp = os.path.join(tx.cache_dir("tmp"), "text_%s.png" % uuid.uuid4().hex)
    imbuf.write(ib, filepath=tmp)
    img = bpy.data.images.load(tmp, check_existing=False)
    try:
        cw, ch = img.size
        if cw == 0 or ch == 0:
            raise RuntimeError("could not draw the name tag text")
        px_arr = np.empty(cw * ch * 4, np.float32)
        img.pixels.foreach_get(px_arr)
        alpha = np.flipud(px_arr.reshape(ch, cw, 4)[..., 3])
    finally:
        bpy.data.images.remove(img)
        try:
            os.remove(tmp)
        except OSError:
            pass
    # narrow horizontally: output column j averages canvas columns [j / squeeze, (j + 1) / squeeze)
    cs = np.zeros((ch, cw + 1), np.float32)
    np.cumsum(alpha, axis=1, out=cs[:, 1:])

    def integral(x):
        i = np.clip(np.floor(x).astype(int), 0, cw - 1)
        return cs[:, i] + (np.clip(x, 0, cw) - i) * alpha[:, i]

    edges = np.arange(SIZE + 1, dtype=np.float64) / squeeze
    out = (integral(edges[1:]) - integral(edges[:-1])) * squeeze
    return np.clip(out, 0.0, 1.0)


def mask_image(text, name="CS2 Name Tag Text"):
    """A new Blender image holding the text mask, packed into the .blend file.
    (Packing a generated image would drop its pixels, so the mask goes through a PNG file.)"""
    import uuid
    m = np.round(text_mask(text) * 255.0).astype(np.uint8)
    path = os.path.join(tx.cache_dir("tmp"), "nametag_%s.png" % uuid.uuid4().hex)
    tx.write_png(m, path)
    try:
        img = bpy.data.images.load(path, check_existing=False)
        img.name = name
        try:
            img.colorspace_settings.name = "Non-Color"
        except TypeError:
            pass
        img.pack()
        img.filepath = "//%s.png" % bpy.path.clean_name(name)
        img["cs2_nametag_text"] = text
    finally:
        try:
            os.remove(path)
        except OSError:
            pass
    return img
