"""Decode CS2 textures once into PNG files in the add-on's cache folder and load them as Blender images.

Texture file names in the game carry a content hash (e.g. ak47_default_color_psd_5b66a23b.vtex), so a
cached PNG never goes stale: a CS2 update that changes a texture also changes its name.

Channel layouts of the csgo_weapon shader:
  g_tColor      RGB base color (alpha is a paint mask, not opacity)
  g_tMetalness  R roughness, G metalness
  g_tNormal     R/G = hemi-octahedral tangent-space normal, decoded here to a regular RGB normal map
"""

import hashlib
import os
import re
import struct
import tempfile
import uuid
import zlib

import bpy
import numpy as np

from . import cs2data as cd
from . import jobs

ADDON_ID = __package__


PATH_MAX = 255          # Windows paths end at 259 characters, and files are written as "<path>.tmp" first


def cache_dir(sub="textures"):
    """A folder of the add-on's own. With a very deep Blender folder one in the temp folder: the names must still fit."""
    try:
        path = bpy.utils.extension_path_user(ADDON_ID, path=sub, create=True)
    except Exception:
        path = os.path.join(bpy.utils.user_resource('CONFIG'), "cs2_weapon_studio", sub)
        os.makedirs(path, exist_ok=True)
    if len(os.path.abspath(path)) > PATH_MAX - 25:
        path = os.path.join(tempfile.gettempdir(), "cs2_weapon_studio", sub)
        os.makedirs(path, exist_ok=True)
    return path


def cache_path(folder, name, ext=".png"):
    """A file in the cache; a name that makes the path too long is replaced by its start and a hash."""
    room = PATH_MAX - len(os.path.abspath(folder)) - 1 - len(ext)
    if len(name) > room:
        name = name[:max(0, min(32, room - 11))] + "_" + hashlib.md5(name.encode()).hexdigest()[:10]
    return os.path.join(folder, name + ext)


def temp_file(prefix, ext=".png"):
    """A new file name in Blender's temp folder."""
    return os.path.join(bpy.app.tempdir, "cs2_%s_%s%s" % (prefix, uuid.uuid4().hex, ext))


def _deflate(data, level=3):
    """zlib.compress in several threads: independent pieces of one stream."""
    n = jobs.WORKERS
    if n < 2 or len(data) < 1 << 20:
        return zlib.compress(data, level)
    size = len(data) // n + 1
    view = memoryview(data)

    def piece(i):
        z = zlib.compressobj(level, zlib.DEFLATED, -15)
        part = view[i * size:(i + 1) * size]
        return z.compress(part) + z.flush(zlib.Z_FINISH if (i + 1) * size >= len(data) else zlib.Z_FULL_FLUSH)
    count = (len(data) + size - 1) // size
    return b"\x78\x5e" + b"".join(jobs.pool().map(piece, range(count))) + struct.pack(">I", zlib.adler32(data) & 0xFFFFFFFF)


def png_bytes(arr):
    """uint8 or uint16 array (h, w) / (h, w, 3) / (h, w, 4), top row first -> PNG file bytes."""
    deep = np.asarray(arr).dtype == np.uint16
    arr = np.ascontiguousarray(arr, np.dtype(">u2") if deep else np.uint8)
    if arr.ndim == 2:
        arr = arr[..., None]
    h, w, c = arr.shape
    ctype = {1: 0, 2: 4, 3: 2, 4: 6}[c]
    row_bytes = arr.reshape(h, -1).view(np.uint8)
    rows = np.empty((h, row_bytes.shape[1] + 1), np.uint8)
    rows[:, 0] = 0
    rows[:, 1:] = row_bytes

    def chunk(tag, body):
        return struct.pack(">I", len(body)) + tag + body + struct.pack(">I", zlib.crc32(tag + body) & 0xFFFFFFFF)

    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 16 if deep else 8, ctype, 0, 0, 0))
            + chunk(b"IDAT", _deflate(rows.tobytes())) + chunk(b"IEND", b""))


def write_png(arr, path):
    tmp = path + ".tmp"
    with open(tmp, "wb") as f:
        f.write(png_bytes(arr))
    os.replace(tmp, path)


def _vtex_c(path):
    return path if path.endswith("_c") else path + "_c"


def decode(game, vtex, mip=0):
    """(rgba uint8 array top row first, info) of a game texture; mip > 0 reads that stored mip level instead."""
    raw = game.read(_vtex_c(vtex))
    if raw is None:
        raise FileNotFoundError(vtex)
    if mip > 0:
        info = cd.texture_info(raw)
        return cd.read_texture(raw, max(1, max(info["width"], info["height"]) >> mip))
    return cd.read_texture(raw)


def _convert(arr, kind):
    if kind == "normal":
        # hemi-octahedral encoding (HemiOctIsoRoughness_RG_B); the result is green-up like Blender's
        r = arr[..., 0].astype(np.float32) / 255.0
        g = arr[..., 1].astype(np.float32) / 255.0
        n = np.stack([r + g - 1.0, r - g, np.zeros_like(r)], -1)
        n[..., 2] = 1.0 - np.abs(n[..., 0]) - np.abs(n[..., 1])
        n /= np.maximum(np.linalg.norm(n, axis=-1, keepdims=True), 1e-6)
        return np.round((n * 0.5 + 0.5) * 255.0).astype(np.uint8)
    if kind == "position":
        # float position map (0..1 per axis on the weapon's bounds) -> 16-bit PNG
        return np.round(np.clip(arr[..., :3].astype(np.float32), 0.0, 1.0) * 65535.0).astype(np.uint16)
    if kind in ("rgba", "raw_a", "srgb_a"):
        return arr
    return arr[..., :3]                           # color / data: alpha is not opacity


def cached_file(game, vtex, kind, mip=0):
    """Path of the cached PNG for a game texture, decoding it if needed (mip > 0: that stored mip level)."""
    base = _vtex_c(vtex).rsplit("/", 1)[-1][:-len(".vtex_c")]
    # the Perfect World layer has textures with the same names as the normal ones: cache them apart
    if game.layer_of(_vtex_c(vtex)):
        base += "_pw"
    path = cache_path(cache_dir(), "%s_%s%s" % (base, kind, "_mip%d" % mip if mip else ""))
    if not os.path.isfile(path):
        arr, _info = decode(game, vtex, mip)
        write_png(_convert(arr, kind), path)
    return path


SRGB_KINDS = ("color", "rgba", "srgb", "srgb_a")
SAME_KIND = {"srgb": "color", "raw": "data", "srgb_a": "rgba"}      # the same pixels, kept once


def pack_on():
    """The "Pack Textures" preference."""
    addon = bpy.context.preferences.addons.get(ADDON_ID)
    return bool(getattr(addon.preferences, "pack_textures", True)) if addon is not None else True


SAVED = "cs2_saved"         # on an image that is linked to a file in the user's texture folder (saved.py): its path


def _made_path(img):
    """The add-on's own cached file of this image, or None. It is there as long as the cache is."""
    if img.get("cs2_texture"):
        return os.path.join(cache_dir(), img["cs2_texture"])
    if img.get("cs2_source"):
        safe = "".join(c if c.isalnum() or c in "-_." else "_" for c in img["cs2_source"])
        return cache_path(os.path.join(cache_dir("cache"), "textures"), safe)
    return None


def can_restore(img):
    """Can the image be made again if its file is deleted?"""
    path = _made_path(img)
    return path is not None and (os.path.isfile(path) or bool(img.get("cs2_vtex")))


def missing(img):
    """Is this an image of the add-on's that neither the .blend nor the disk has any more?"""
    return img.library is None and img.source == 'FILE' and img.packed_file is None and _tagged(img) \
        and not os.path.isfile(bpy.path.abspath(img.filepath_raw))


def _tagged(img):
    return bool(img.get("cs2_texture") or img.get("cs2_source"))


def restore(img, game=None):
    """Load a missing image again: from the add-on's cache, else from the game. Returns True if it is there again."""
    path = _made_path(img)
    if path is None:
        return False
    if not os.path.isfile(path):
        if not img.get("cs2_vtex") or game is None:
            return False
        m = re.search(r"_(raw_a|rgba|color|data|normal|position)(?:_mip(\d+))?\.png$", img["cs2_texture"])
        if m is None:
            return False
        path = cached_file(game, img["cs2_vtex"], m.group(1), int(m.group(2) or 0))
    space, alpha = img.colorspace_settings.name, img.alpha_mode
    img.filepath_raw = path
    img.reload()
    img.colorspace_settings.name, img.alpha_mode = space, alpha
    if SAVED in img:
        del img[SAVED]
    if pack_on():
        img.pack()
        neutral_path(img)
    return True


def pack(img):
    """Keep the image inside the .blend, without a path that names the user's folders."""
    if img.get(SAVED) and img.packed_file is None:
        if not missing(img):
            return                              # linked to the user's texture folder on purpose
        if restore(img):
            return
    if img.packed_file is None:
        try:
            img.pack()
        except RuntimeError as e:
            print("CS2 Studio: could not pack %s: %s" % (img.name, e))
            return
    neutral_path(img)


def neutral_path(img, name=""):
    """Only the file's name as the path of a packed image (the original path names the user's folders)."""
    name = name or img.filepath_raw.replace("\\", "/").rsplit("/", 1)[-1] or img.name
    for x, prop in [(img, "filepath_raw")] + [(f, "filepath") for f in img.packed_files]:
        # Blender saves the whole text field: what is left of the longer old path is overwritten first
        setattr(x, prop, "//" + "_" * 1000)
        setattr(x, prop, "//" + name)


def load_image(game, vtex, kind="color", mip=0):
    """Blender image for a game texture.

    kind: color / srgb (sRGB, no alpha), rgba / srgb_a (sRGB + alpha), data / raw (Non-Color),
    raw_a (Non-Color + alpha), normal (hemi-octahedral decoded to a regular normal map),
    position (float position map as 16-bit Non-Color). mip > 0 loads that mip level of the game file
    (Valve's own, as the GPU samples it)."""
    kind = SAME_KIND.get(kind, kind)
    path = cached_file(game, vtex, kind, mip)
    name = os.path.basename(path)
    img = bpy.data.images.get(name)
    if img is None or img.get("cs2_texture") != name or img.library is not None:
        img = next((i for i in bpy.data.images if i.get("cs2_texture") == name and i.library is None), None)
    if img is None:
        img = bpy.data.images.load(path, check_existing=True)
        img["cs2_texture"] = name
        img["cs2_vtex"] = vtex
        try:
            img.colorspace_settings.name = "sRGB" if kind in SRGB_KINDS else "Non-Color"
        except TypeError:
            pass
        if kind in ("color", "data", "normal", "position"):
            img.alpha_mode = 'NONE'
        else:
            img.alpha_mode = 'CHANNEL_PACKED'      # alpha is data (durability, edge wear), never premultiplied
    if pack_on():
        pack(img)
    return img


@bpy.app.handlers.persistent
def pack_before_save(_dummy=None, _dummy2=None):
    """Textures that older versions linked to the add-on's folder go into the .blend when it is saved."""
    try:
        if not pack_on():
            return
        own = os.path.normcase(os.path.abspath(os.path.dirname(cache_dir()))) + os.sep
        for img in bpy.data.images:
            if img.library is not None or img.source != 'FILE' or not img.filepath_raw:
                continue
            path = os.path.normcase(os.path.abspath(bpy.path.abspath(img.filepath_raw)))
            if path.startswith(own) and (img.packed_file is not None or os.path.isfile(path)):
                pack(img)
            elif any(os.path.normcase(f.filepath).startswith(own) for f in img.packed_files):
                neutral_path(img)
    except Exception as e:
        print("CS2 Studio: textures not packed:", e)


def icon_file(game, vtex):
    """Cached PNG of a panorama image (stored in the game as an embedded PNG or as a regular texture)."""
    # the file name (shortened, Windows paths are limited to 260 characters) plus a hash of the full game
    # path: e.g. every tournament has its own .../navi_holo sticker
    if vtex.startswith("previews/"):
        # "previews/<name>|<the game's picture>": trophies (the game has one picture for all of them since 2015)
        name, vtex = vtex.split("|", 1)
        own = os.path.join(os.path.dirname(os.path.abspath(__file__)), *name.split("/")) + ".webp"
        if os.path.isfile(own):
            return own
    full = _vtex_c(vtex)
    if "/base_weapons/" in full:
        # grenades, the bomb and the healthshot: the game only has pictures of their CS:GO models
        own = os.path.join(os.path.dirname(os.path.abspath(__file__)), "previews", full.rsplit("/", 1)[-1][:-len("_png.vtex_c")] + ".png")
        if os.path.isfile(own):
            return own
    base = full.rsplit("/", 1)[-1][:-len(".vtex_c")][:48]
    key = full + ("|pw" if game.layer_of(full) else "")      # Perfect World icons share the normal paths
    path = cache_path(cache_dir("icons"), "%s_%s" % (base, hashlib.md5(key.encode()).hexdigest()[:10]))
    if not os.path.isfile(path):
        raw = game.read(_vtex_c(vtex))
        if raw is None:
            return None
        emb = cd.embedded_image(raw)
        if emb is not None and emb[0] == ".png":
            with open(path + ".tmp", "wb") as f:
                f.write(emb[1])
            os.replace(path + ".tmp", path)
        else:
            arr, _info = cd.read_texture(raw)
            write_png(arr, path)
    return path
