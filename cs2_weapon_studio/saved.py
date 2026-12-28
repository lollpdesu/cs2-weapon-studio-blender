"""The textures of an import as files in a folder of the user's, one folder for each day (2026-12-22).

The desktop program sends the folder with an item. Either the .blend keeps the textures as well and the files are copies,
or the .blend only links to the files and stays small. Images that can't be made again from the game (the text of a name
tag, a slab's label, baked gloves, the add-on's small helper images) stay in the .blend in both cases.

Each day's folder has a list of what the add-on wrote (cs2-textures.json) and of the projects that link to it: the
program shows it when it asks whether to keep the textures, and only ever deletes what is on it.
"""

import datetime
import json
import os

import bpy
from bpy.app.handlers import persistent

from . import textures as tx

LIST = "cs2-textures.json"


def _trees(tree, seen):
    if tree is None or tree in seen:
        return
    seen.append(tree)
    for n in tree.nodes:
        _trees(getattr(n, "node_tree", None), seen)


def images_of(objects):
    """Every image in the materials of `objects`, also those a sticker only keeps for later (cs2_images)."""
    trees, out = [], []
    for obj in objects:
        for slot in getattr(obj, "material_slots", ()):
            if slot.material is not None:
                _trees(slot.material.node_tree, trees)
    for t in trees:
        for n in t.nodes:
            img = getattr(n, "image", None)
            if img is not None and img not in out:
                out.append(img)
        for img in (t.get("cs2_images") or {}).values():
            if isinstance(img, bpy.types.Image) and img not in out:
                out.append(img)
    return out


def _bytes(img):
    """The image as a file has it, or None."""
    if img.packed_file is not None:
        return bytes(img.packed_file.data)
    path = bpy.path.abspath(img.filepath_raw)
    if img.source == 'FILE' and os.path.isfile(path):
        with open(path, "rb") as f:
            return f.read()
    return None


def _ending(data):
    return ".png" if data[:4] == b"\x89PNG" else ".exr" if data[:4] == b"\x76\x2f\x31\x01" else ".jpg" if data[:2] == b"\xff\xd8" else ""


def _helper(img):
    """Small images the add-on makes for the shaders: no textures."""
    return img.name.startswith(("CS2_Default_", "CS2 Coarse ")) or img.source == 'VIEWER' or img.type != 'IMAGE'


def _write(folder, name, data):
    """The file's name in the folder. A file with the same content is used again."""
    base, end = name, _ending(data)
    for n in range(1, 1000):
        path = tx.cache_path(folder, base if n == 1 else "%s_%d" % (base, n), end)
        if not os.path.exists(path):
            tmp = path + ".tmp"
            with open(tmp, "wb") as f:
                f.write(data)
            os.replace(tmp, path)
            return os.path.basename(path)
        if os.path.getsize(path) == len(data):
            with open(path, "rb") as f:
                if f.read() == data:
                    return os.path.basename(path)
    raise OSError("too many files called %s" % name)


def _link(img, path):
    """The .blend shows the file instead of keeping the image."""
    space, alpha = img.colorspace_settings.name, img.alpha_mode
    img.filepath_raw = path
    if img.packed_file is not None:
        img.unpack(method='REMOVE')
    img.filepath_raw = path             # unpacking may have changed it
    img.source = 'FILE'
    if img.colorspace_settings.name != space:
        img.colorspace_settings.name = space
    if img.alpha_mode != alpha:
        img.alpha_mode = alpha
    img[tx.SAVED] = path


def read_list(folder):
    try:
        with open(os.path.join(folder, LIST), encoding="utf-8") as f:
            d = json.load(f)
        if isinstance(d, dict):
            return {"version": 1, "files": dict(d.get("files") or {}), "items": list(d.get("items") or []), "projects": list(d.get("projects") or [])}
    except (OSError, ValueError, TypeError):
        pass
    return {"version": 1, "files": {}, "items": [], "projects": []}


def write_list(folder, d):
    path = os.path.join(folder, LIST)
    with open(path + ".tmp", "w", encoding="utf-8") as f:
        json.dump(d, f, indent=1, ensure_ascii=False)
    os.replace(path + ".tmp", path)


def save(root, images, in_blend, item="", day=None):
    """Write `images` into today's folder in `root`. in_blend: the .blend keeps them too. Returns (folder, files)."""
    root = os.path.abspath(root)
    if not os.path.isdir(root):
        raise OSError("the folder %s isn't there" % root)
    folder = os.path.join(root, (day or datetime.date.today()).isoformat())
    os.makedirs(folder, exist_ok=True)
    listed, count = read_list(folder), 0
    try:
        for img in images:
            if img.library is not None or _helper(img):
                continue
            data = _bytes(img)
            if data is None or not _ending(data):
                continue
            name = str(img.get("cs2_texture") or img.get("cs2_source") or img.name)
            name = name[:-4] if name.lower().endswith((".png", ".exr", ".jpg")) else name
            file = _write(folder, bpy.path.clean_name(name), data)
            listed["files"][file] = len(data)
            count += 1
            if not in_blend and tx.can_restore(img):
                _link(img, os.path.join(folder, file))
            elif in_blend and img.packed_file is None:
                if tx.SAVED in img:             # linked by an earlier import: now it is wanted in the .blend
                    del img[tx.SAVED]
                tx.pack(img)
    finally:
        if item and item not in listed["items"]:
            listed["items"].append(item)
        write_list(folder, listed)
    return folder, count


@persistent
def _note_project(_dummy=None, _dummy2=None):
    """After saving: the folders this .blend links to know its name."""
    try:
        blend = bpy.data.filepath
        # Save As may have turned the paths into ones relative to the .blend
        folders = {os.path.dirname(os.path.normpath(bpy.path.abspath(img.filepath_raw))) for img in bpy.data.images
                   if img.library is None and img.get(tx.SAVED) and img.packed_file is None}
        for folder in folders if blend else ():
            if not os.path.isfile(os.path.join(folder, LIST)):
                continue
            listed = read_list(folder)
            if blend not in listed["projects"]:
                listed["projects"].append(blend)
                write_list(folder, listed)
    except Exception as e:                  # never disturb the saving
        print("CS2 Studio: project not noted in the texture folder:", e)


@persistent
def _find_again(_dummy=None):
    """After opening: Blender keeps paths relative to the .blend, so moving the .blend loses the folder. It is still
    where it was: the images remember that place."""
    for img in bpy.data.images:
        place = img.get(tx.SAVED) if img.library is None and img.packed_file is None else None
        if place and not os.path.isfile(bpy.path.abspath(img.filepath_raw)) and os.path.isfile(place):
            img.filepath_raw = place
            img.reload()


def register():
    if _find_again not in bpy.app.handlers.load_post:
        bpy.app.handlers.load_post.insert(0, _find_again)       # before anything looks for missing textures
    if _note_project not in bpy.app.handlers.save_post:
        bpy.app.handlers.save_post.append(_note_project)


def unregister():
    while _note_project in bpy.app.handlers.save_post:
        bpy.app.handlers.save_post.remove(_note_project)
    while _find_again in bpy.app.handlers.load_post:
        bpy.app.handlers.load_post.remove(_find_again)
