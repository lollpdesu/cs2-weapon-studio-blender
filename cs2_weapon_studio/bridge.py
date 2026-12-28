"""Link to the CS2 Weapon Studio desktop program.

The add-on listens on 127.0.0.1 only (never on the network). The program sends one JSON object per line and gets one
back. Every connection starts with "hello", so both sides can compare versions. Requests are carried out on Blender's
main thread through a timer; the network thread only waits for the result.
"""

import json
import queue
import socket
import threading

import bpy

PROTOCOL = 1
DEFAULT_PORT = 47615
MAX_LINE = 64 * 1024

_server = {"sock": None, "thread": None, "port": 0, "error": "", "seen": 0.0, "focus": False}
_jobs = queue.Queue()


def addon_version():
    """The version in blender_manifest.toml (Blender drops bl_info from extensions)."""
    import os
    import tomllib
    try:
        with open(os.path.join(os.path.dirname(__file__), "blender_manifest.toml"), "rb") as f:
            return str(tomllib.load(f).get("version", ""))
    except (OSError, ValueError):
        return ""


def _prefs():
    from . import browser
    return browser.prefs()


# ====================================================================== commands (main thread)

def program_file(path):
    """True if `path` is the program's executable (CS2WeaponStudio.exe, or its Linux build or AppImage)."""
    import os
    name = os.path.basename(path or "")
    return name.lower().startswith("cs2weaponstudio") and (name.lower().endswith((".exe", ".appimage")) or "." not in name) \
        and os.path.isfile(path)


def _hello(req):
    import time
    _server["seen"] = time.time()
    # the program says where it runs from: the Open CS2 Studio button starts it from there
    path = req.get("path")
    p = _prefs()
    if isinstance(path, str) and p is not None and program_file(path) and p.program_path != path:
        p.program_path = path
    focus, _server["focus"] = _server["focus"], False
    # and this Blender says where it is, so that the program can update the add-on while it is closed (inside a Flatpak
    # the path means nothing outside; the program looks for those itself)
    return {"ok": True, "protocol": PROTOCOL, "addon_version": addon_version(),
            "blender": "%d.%d.%d" % tuple(bpy.app.version), "focus": focus, "exe": "" if boxed() else bpy.app.binary_path}


def boxed():
    """True inside a Flatpak: from there no other program can be started."""
    import os
    return bool(os.environ.get("FLATPAK_ID")) or os.path.isfile("/.flatpak-info")


def program_open():
    """True while the program is running and connected (it checks the link every two seconds)."""
    import time
    return _server["sock"] is not None and time.time() - _server["seen"] < 6.0


def bring_to_front():
    """The program comes to the front at its next check of the link."""
    _server["focus"] = True


class _BadRequest(Exception):
    pass


def _item(req):
    """The item record an inspect link gives, from the program's fields (missing fields: the defaults)."""
    try:
        stattrak = bool(req.get("stattrak", False))
        kills = min(max(int(req.get("kills", 0)), 0), 999999) if stattrak else 0
        name = str(req.get("nametag", ""))[:20]
        item = {"defindex": int(req["defindex"]), "paintindex": int(req["paintindex"]),
                "paintwear": min(max(float(req.get("wear", 0.1)), 0.0), 1.0),
                "paintseed": min(max(int(req.get("seed", 0)), 0), 1000),
                "stickers": [], "keychains": [], "quality": 9 if stattrak else 4, "customname": name,
                "stattrak": stattrak, "kills": kills,
                "killeaterscoretype": 0 if stattrak else None, "killeatervalue": kills if stattrak else None,
                "bomb_code": min(max(int(req.get("bomb_code", 0)), 0), 7),
                "wires": min(max(int(req.get("wires", 0)), 0), 2),
                "trophy_text": [str(x)[:100].replace("\n", " ") for x in (req.get("trophy_text") or [])[:7]]}
        # a chicken: its life stage and, by itself, the clips it plays
        if isinstance(req.get("pet"), dict):
            from . import agent, pets
            clips = [(str(e.get("clip") or "")[:80], str(e.get("path") or "")) for e in (req["pet"].get("sequence") or [])[:200]]
            if not all(n and agent.safe_clip(p) and pets.is_clip(p) for n, p in clips):
                raise ValueError("clips")
            item["pet"] = {"stage": min(max(int(req["pet"].get("stage", 0)), 0), 3), "clips": clips, "hat": pets.hat_named(req["pet"].get("hat"))}
        # stickers: the game's slot index (from sticker_slots), the sticker kit id, its scrape and a custom placement
        # (offset and rotation as an inspect link has them; 0 is the slot's own place)
        for st in req.get("stickers") or []:
            item["stickers"].append({"slot": int(st["slot"]), "sticker_id": int(st["sticker_id"]),
                                     "wear": min(max(float(st.get("wear", 0.0)), 0.0), 1.0),
                                     "offset_x": float(st.get("offset_x", 0.0)), "offset_y": float(st.get("offset_y", 0.0)),
                                     "rotation": float(st.get("rotation", 0.0))})
        charm = req.get("charm")
        if charm:
            # offsets in inches (all 0: the weapon's own charm point); wrapped_sticker: the sticker in a sticker slab
            item["keychains"].append({"sticker_id": int(charm["id"]), "pattern": min(max(int(charm.get("pattern", 0)), 0), 100000),
                                      "offset_x": float(charm.get("offset_x", 0.0)), "offset_y": float(charm.get("offset_y", 0.0)),
                                      "offset_z": float(charm.get("offset_z", 0.0)),
                                      "wrapped_sticker": int(charm.get("wrapped_sticker", 0)),
                                      "answer": min(max(int(charm.get("answer", 0)), 0), 2)})
    except (KeyError, TypeError, ValueError):
        raise _BadRequest("The request is missing the item")
    return item


def _options(req):
    """(model, glove resolution, wet, frost, perfect world, uncapped) of a request."""
    try:
        model = str(req.get("model", "DEFAULT")).upper()
        glove_res = int(req.get("glove_res", 1024))
        return (model if model in ("DEFAULT", "LEGACY", "CS2") else "DEFAULT",
                glove_res if glove_res in (512, 1024, 2048) else 1024,
                min(max(float(req.get("wet", 0.0)), 0.0), 1.0), min(max(float(req.get("frost", 0.0)), 0.0), 2.0),
                bool(req.get("perfect_world", False)), bool(req.get("uncapped", False)))
    except (TypeError, ValueError):
        raise _BadRequest("The request has an unreadable option")


class _Weather:
    """The import reads wet and frost from New Imports: the program's values for this import only."""

    def __init__(self, context, wet, frost):
        self.ui = getattr(context.window_manager, "cs2studio_ui", None)
        self.values = (wet, frost)

    def __enter__(self):
        if self.ui is not None:
            self.saved = (self.ui.weather_wet, self.ui.weather_frost)
            self.ui.weather_wet, self.ui.weather_frost = self.values

    def __exit__(self, *exc):
        if self.ui is not None:
            self.ui.weather_wet, self.ui.weather_frost = self.saved


_MADE = ("objects", "collections", "actions", "armatures", "meshes", "curves", "cameras", "lights")


def _run_import(fn):
    """Run an import; problems become the reply's error, and what it had made until then goes away again."""
    from . import inspect_import
    had = {kind: {d.as_pointer() for d in getattr(bpy.data, kind)} for kind in _MADE}
    try:
        return fn()
    except _BadRequest as e:
        error = str(e)
    except inspect_import.ImportProblem as e:
        error = str(e)
    except Exception as e:
        import traceback
        traceback.print_exc()
        error = "Import failed: %s" % e
    try:
        _take_back(had)
    except Exception as e:                  # the reason of the failure is what counts
        print("CS2 Studio: could not tidy up after the import:", e)
    return {"ok": False, "error": error}


def _take_back(had):
    """Remove what wasn't there before. Materials and pictures stay without a user: Blender drops them when it saves."""
    for kind in _MADE:
        all_ = getattr(bpy.data, kind)
        for d in [d for d in all_ if d.as_pointer() not in had[kind]]:
            if kind in ("objects", "collections", "actions") or d.users == 0:
                all_.remove(d)


def _save_textures(req, reply, before):
    """The program's texture folder: the textures of what was just imported, as files (see saved.py). A problem with the
    folder never spoils the import: the textures are in the .blend then."""
    import os
    want = req.get("textures")
    if not reply.get("ok") or not isinstance(want, dict):
        return reply
    from . import saved
    root = str(want.get("folder") or "")
    try:
        if not os.path.isabs(root):
            raise OSError("no folder")
        new = [o for o in bpy.data.objects if o not in before]
        folder, n = saved.save(root, saved.images_of(new), bool(want.get("in_blend", True)), str(want.get("item") or "")[:200])
        reply["textures"] = {"folder": folder, "files": n, "error": ""}
    except Exception as e:
        print("CS2 Studio: textures not saved to the folder:", e)
        reply["textures"] = {"folder": root, "files": 0, "error": str(e)}
    return reply


CELL = (1.4, 0.5)            # a place on the wall: how wide and how high, in metres
_BATCH = {"id": None, "place": None, "done": 0, "columns": 1, "rows": 1, "collection": "", "roots": []}


def _lay_out(req, reply, objects, collections):
    """One of several items that are imported together: it goes to the next place of a wall that starts at the 3D cursor,
    in reading order as seen from the right (Numpad 3), the side the stickers are on. All of them share a collection."""
    import math
    from mathutils import Vector
    want = req.get("batch")
    if not reply.get("ok") or not isinstance(want, dict):
        return reply
    scene, b = bpy.context.scene, _BATCH
    if b["id"] != str(want.get("id")):
        try:
            count = min(max(int(want.get("count", 1)), 1), 10000)
        except (TypeError, ValueError):
            count = 1
        # about as wide as a screen
        columns = max(1, math.ceil(math.sqrt(count * CELL[1] / CELL[0] * 16 / 9)))
        coll = bpy.data.collections.new("CS2 Inventory")
        scene.collection.children.link(coll)
        b.update(id=str(want.get("id")), place=scene.cursor.location.copy(), done=0, columns=columns,
                 rows=math.ceil(count / columns), collection=coll.name, roots=[])
    new = [o for o in bpy.data.objects if o not in objects]
    coll = bpy.data.collections.get(b["collection"])
    if coll is not None and coll.name in scene.collection.children:
        inner = [c for c in bpy.data.collections if c not in collections and c != coll]
        for c in inner:
            for parent in [scene.collection] + [p for p in bpy.data.collections if p not in inner and p != coll]:
                if c.name in parent.children:
                    parent.children.unlink(c)
                    if c.name not in coll.children:
                        coll.children.link(c)
    bpy.context.view_layer.update()
    corners = [o.matrix_world @ Vector(c) for o in new if o.type == 'MESH' for c in o.bound_box]
    if corners:
        lo, hi = Vector(map(min, zip(*corners))), Vector(map(max, zip(*corners)))
        row, column = divmod(b["done"], b["columns"])
        at = b["place"] + Vector((0.0, (column + 0.5) * CELL[0], (b["rows"] - row - 0.5) * CELL[1]))
        roots = [o for o in new if o.parent is None]
        for o in roots:
            o.location += at - (lo + hi) / 2
        b["roots"] += [o.name for o in roots]
        b["done"] += 1
    # everything so far is selected: Numpad . shows the whole wall
    for name in b["roots"]:
        o = bpy.context.view_layer.objects.get(name)
        if o is not None:
            o.select_set(True)
    reply["batch"] = {"done": b["done"]}
    return reply


def _no_game(context):
    from . import browser as br
    if not br.cs2_root(context):
        return {"ok": False, "error": "The add-on can't find Counter-Strike 2. Set its folder in the add-on preferences"}
    return None


def _import_skin(req):
    """Import a weapon, knife or gloves with a finish and the program's options (missing fields: the defaults)."""
    from . import inspect_import, studio_browser
    context = bpy.context
    problem = _no_game(context)
    if problem:
        return problem
    before, collections = set(bpy.data.objects), set(bpy.data.collections)

    def run():
        item = _item(req)
        model, glove_res, wet, frost, perfect_world, uncapped = _options(req)
        bird = req.get("pet") if item.get("pet") else None
        with _Weather(context, wet, frost), context.temp_override(**studio_browser._view3d_override(context)):
            if bird:
                _frame_rate(bpy.context, bird)
            obj, msg, warn = inspect_import.import_item(bpy.context, item, stickers=bool(item["stickers"]),
                                                        armature=bool(req.get("armature", False)),
                                                        charms=bool(item["keychains"]),
                                                        model=model, glove_res=glove_res, perfect_world=perfect_world,
                                                        uncapped=uncapped, small_glitter=req.get("small_glitter") is True)
            entries = _plays(bpy.context, bird, obj) if bird else []
        return {"ok": True, "message": msg + (", %d animations in a row" % len(entries) if len(entries) > 1 else ""), "object": obj.name if obj is not None else "", "warning": bool(warn),
                "sequence": len(entries)}
    return _lay_out(req, _save_textures(req, _run_import(run), before), before, collections)


def _frame_rate(context, req):
    """The clips are keyed at the scene's frame rate: the chosen one."""
    try:
        context.scene.render.fps, context.scene.render.fps_base = max(1, min(int(float(req.get("fps", 30))), 240)), 1.0
    except (TypeError, ValueError, OverflowError):
        raise _BadRequest("The frame rate is unreadable")


def _plays(context, req, rig):
    """A chicken by itself plays what was arranged for it."""
    from . import sequence, viewmodel
    if rig is None or rig.type != 'ARMATURE':
        return []
    rig.cs2studio_sound_on = req.get("sounds") is not False
    entries = _sequence(req, {a.get("cs2_clip_name") for a in viewmodel.clip_actions(rig)}) if req.get("arranged") else []
    if entries:
        sequence.restore(context, rig, {"on": True, "index": 0, "tweak": None, "influence": 1.0, "entries": entries})
    return entries


def _weapon_key(context, defindex):
    from . import inspect_import
    from . import weapon_list as wl
    data = inspect_import._index(context)
    return wl.key_for_classname((data.get("weapons") or {}).get(str(defindex)))


def _clips(req):
    """The first-person clips of a weapon or knife, as the viewmodel's actions are called, and the one played first."""
    from . import browser as br
    from . import cs2data as cd
    from . import viewmodel, vmclip as vc
    from . import weapon_list as wl
    context = bpy.context
    problem = _no_game(context)
    if problem:
        return problem
    try:
        key = _weapon_key(context, int(req["defindex"]))
    except (KeyError, TypeError, ValueError):
        return {"ok": False, "error": "The request is missing the item"}
    if key is None or key not in wl.WEAPONS:
        return {"ok": True, "clips": [], "default": ""}
    game = cd.Game.open(br.cs2_root(context))
    names = vc.nice_names(vc.weapon_clips(game, vc.skeleton_name(wl.folder(key))))
    first = next((n for n in viewmodel.PREFERRED_ACTIONS if n in names), names[0] if names else "")
    return {"ok": True, "clips": names, "default": first}


def _sequence(req, have):
    """The request's sequence as the rig's sequencer takes it: the clips this weapon has, every value in its limits."""
    limits = {"repeat": (int, 1, 50, 1), "speed": (float, 0.1, 4.0, 1.0), "blend": (float, 0.0, 2.0, 0.1),
              "hold": (float, 0.0, 60.0, 0.0), "cut_start": (int, 0, 100000, 0), "cut_end": (int, 0, 100000, 0)}
    out = []
    for e in (req.get("sequence") or [])[:200]:
        if not isinstance(e, dict) or e.get("clip") not in have:
            continue
        d = {"clip": e["clip"]}
        for k, (kind, lo, hi, default) in limits.items():
            try:
                d[k] = min(max(kind(e.get(k, default)), lo), hi)
            except (TypeError, ValueError, OverflowError):
                raise _BadRequest("The sequence is unreadable")
        out.append(d)
    return out


def _body(req, ctx, game, item, model, path, rig, weapon, before, there):
    """The agent around a viewmodel, with a weapon and gloves of their own: what everybody else sees. Returns what to
    add to the message."""
    from . import agent as ag
    from . import firstperson, inspect_import, viewmodel
    body = req.get("body")
    if not isinstance(body, dict):
        return ""
    files, which = body.get("files") or {}, {}
    if not isinstance(files, dict) or not isinstance(body.get("clips"), dict) or firstperson.REST not in files \
            or len(files) > 60 or not all(isinstance(p, str) and ag.safe_clip(p) for p in files.values()):
        raise _BadRequest("The agent's animations are unreadable")
    for first, w in list(body["clips"].items())[:200]:
        if isinstance(w, list) and len(w) == 2 and w[0] in files:
            which[str(first)] = (w[0], int(bool(w[1])))
    view = set(bpy.data.objects) - before
    _m, _r, _w, _f, pw, uncapped = _options(req.get("weapon") or {})
    held, _msg, _warn = inspect_import.import_item(ctx, item, stickers=bool(item["stickers"]), armature=True,
                                                   charms=bool(item["keychains"]), model=model, perfect_world=pw, uncapped=uncapped)
    title = rig.name.replace(" Viewmodel Rig", "")
    # the pose in between first: it is what they do when nothing else goes on
    clips = [(firstperson.REST, files[firstperson.REST])] + [(n, p) for n, p in files.items() if n != firstperson.REST]
    scene = ctx.scene
    keep = (scene.frame_start, scene.frame_end, scene.frame_current)            # the viewmodel's
    whole = ag.import_agent(ctx, game, path, title + " Agent", clips, weapon=held, glove=viewmodel.glove_of(rig), keep_glove=True)
    scene.frame_start, scene.frame_end = keep[:2]
    scene.frame_set(keep[2])
    firstperson.join(ctx, rig, whole, which, title, view, set(bpy.data.objects) - before - view, set(bpy.data.collections) - there)
    for o in ctx.selected_objects:
        o.select_set(False)
    weapon.select_set(True)
    ctx.view_layer.objects.active = weapon
    return ", with the agent around it"


def _import_viewmodel(req):
    """A first-person viewmodel at once, as Viewmodel Mode builds it: the weapon (with stickers and charm) in the arms
    of an agent, with gloves (a skin, or the agent's own), the view (FOV and offsets), a camera and the clip."""
    from . import browser as br
    from . import cs2data as cd
    from . import inspect_import, studio_browser, viewmodel
    context = bpy.context
    problem = _no_game(context)
    if problem:
        return problem
    before, there = set(bpy.data.objects), set(bpy.data.collections)

    def run():
        item = _item(req.get("weapon") or {})
        model, _res, wet, frost, perfect_world, uncapped = _options(req.get("weapon") or {})
        glove_req = req.get("gloves")
        glove_item = None
        if glove_req:
            glove_item = _item(glove_req)
        view = req.get("view") or {}
        try:
            fov, x, y, z = (float(view.get(k, d)) for k, d in zip(("fov", "x", "y", "z"), viewmodel.DEFAULT_VIEW))
            limits = [viewmodel.LIMITS[k] for k in viewmodel.VIEW_PROPS]
            fov, x, y, z = (min(max(v, lo), hi) for v, (lo, hi) in zip((fov, x, y, z), limits))
            fps = int(req.get("fps", 30))
        except (TypeError, ValueError):
            raise _BadRequest("The view settings are unreadable")
        data = br.load_index(context)
        path = viewmodel.agent_path(context, data, str(req.get("agent") or "") or None)
        if path is None:
            raise inspect_import.ImportProblem("No agents in the item list: refresh it in the add-on")
        game = cd.Game.open(br.cs2_root(context))
        with _Weather(context, wet, frost), context.temp_override(**studio_browser._view3d_override(context)):
            ctx = bpy.context
            glove = None
            if glove_item is not None:
                _g_model, glove_res, _w, _f, glove_pw, glove_uncapped = _options(glove_req)
                glove, _m, _w = inspect_import.import_item(ctx, glove_item, glove_res=glove_res, perfect_world=glove_pw,
                                                           uncapped=glove_uncapped)
            bird = (data.get("pets") or {}).get(str(item["defindex"]))
            if bird is None:
                weapon, msg, _w = inspect_import.import_item(ctx, item, stickers=bool(item["stickers"]), armature=True,
                                                             charms=bool(item["keychains"]), model=model,
                                                             perfect_world=perfect_world, uncapped=uncapped)
            # the clips are keyed at the scene's frame rate: the chosen one
            ctx.scene.render.fps, ctx.scene.render.fps_base = max(1, min(fps, 240)), 1.0
            if bird is None:
                rig = viewmodel.import_viewmodel(ctx, game, weapon, path, glove=glove, camera=bool(view.get("camera", True)),
                                                 view=(fov, x, y, z), left=bool(view.get("left", False)))
                if (req.get("weapon") or {}).get("small_glitter") is False:
                    from . import glitter
                    glitter.set_small(weapon, False)
            else:
                from . import pet
                rig = pet.import_viewmodel(ctx, game, bird["key"], bird["name"], (item.get("pet") or {}).get("stage", 3), item["paintseed"], path, glove=glove,
                                           camera=bool(view.get("camera", True)), view=(fov, x, y, z), left=bool(view.get("left", False)), hat=(item.get("pet") or {}).get("hat", ""))
                weapon, msg = None, bird["name"]
            # as they are switched in the program
            rig.cs2studio_sound_on, rig.cs2studio_fx_on = req.get("sounds") is not False, req.get("effects") is not False
            acts = viewmodel.clip_actions(rig)
            clip = str(req.get("clip") or "")
            act = next((a for a in acts if a.get("cs2_clip_name") == clip), None)
            if act is not None:
                viewmodel.set_action(ctx, rig, act)
            entries = _sequence(req, {a.get("cs2_clip_name") for a in acts})
            if entries:
                from . import sequence
                sequence.restore(ctx, rig, {"on": True, "index": 0, "tweak": None, "influence": 1.0, "entries": entries})
            cam = viewmodel.camera_of(rig)
            if cam is not None:
                ctx.scene.camera = cam
            around = _body(req, ctx, game, item, model, path, rig, weapon, before, there) if cam is not None and bird is None else ""
        note = around + (", sequence of %d clips" % len(entries) if len(entries) > 1 else "")
        return {"ok": True, "message": msg + ", in first person" + note, "object": rig.name if rig is not None else "",
                "sequence": len(entries)}
    return _save_textures(req, _run_import(run), before)


def _import_agent(req):
    """A whole agent, third person: their model with patches, gloves (a skin, or their own), something in the hands
    (or nothing) and the clips the program chose."""
    from . import agent as ag
    from . import browser as br
    from . import cs2data as cd
    from . import inspect_import, studio_browser, viewmodel
    context = bpy.context
    problem = _no_game(context)
    if problem:
        return problem
    before = set(bpy.data.objects)

    def run():
        weapon_req, glove_req = req.get("weapon"), req.get("gloves")
        item = _item(weapon_req) if weapon_req else None
        glove_item = _item(glove_req) if glove_req else None
        clips = []
        for e in (req.get("sequence") or [])[:200]:
            name, path = str((e or {}).get("clip") or ""), str((e or {}).get("path") or "")
            if not name or not ag.safe_clip(path):
                raise _BadRequest("The animations are unreadable")
            clips.append((name, path))
        # everything that fits, to pick from in Blender later
        library = [c for c in ag.unpack(req.get("library")) if ag.safe_clip(c[2])]
        patches = [str(p or "") for p in (req.get("patches") or [])[:3]]
        if not all(ag.safe_patch(p) for p in patches):
            raise _BadRequest("The patches are unreadable")
        try:
            fps = int(req.get("fps", 30))
        except (TypeError, ValueError):
            raise _BadRequest("The frame rate is unreadable")
        data = br.load_index(context)
        path = viewmodel.agent_path(context, data, str(req.get("agent") or "") or None)
        if path is None:
            raise inspect_import.ImportProblem("No agents in the item list: refresh it in the add-on")
        title = str(req.get("title") or "")[:60] or "Agent"
        wet = frost = 0.0
        if item is not None:
            model, _res, wet, frost, perfect_world, uncapped = _options(weapon_req)
        with _Weather(context, wet, frost), context.temp_override(**studio_browser._view3d_override(context)):
            ctx = bpy.context
            glove = weapon = None
            if glove_item is not None:
                _g_model, glove_res, _w, _f, glove_pw, glove_uncapped = _options(glove_req)
                glove, _m, _w = inspect_import.import_item(ctx, glove_item, glove_res=glove_res, perfect_world=glove_pw, uncapped=glove_uncapped)
            bird = (data.get("pets") or {}).get(str(item["defindex"])) if item is not None else None
            if bird is not None:
                bird = dict(bird, stage=(item.get("pet") or {}).get("stage", 3), look=item["paintseed"], hat=(item.get("pet") or {}).get("hat", ""))
            elif item is not None:
                weapon, _msg, _w = inspect_import.import_item(ctx, item, stickers=bool(item["stickers"]), armature=True, charms=bool(item["keychains"]),
                                                              model=model, perfect_world=perfect_world, uncapped=uncapped, small_glitter=weapon_req.get("small_glitter") is True)
            ctx.scene.render.fps, ctx.scene.render.fps_base = max(1, min(fps, 240)), 1.0
            pw = req.get("perfect_world") is True
            with cd.force_perfect_world(pw):
                rig = ag.import_agent(ctx, cd.Game.open(br.cs2_root(context), perfect_world=pw), path, title, clips, weapon=weapon, glove=glove, patches=patches, library=library,
                                      kit=req.get("kit"), wires=req.get("wires"), bird=bird)
            rig.cs2studio_sound_on, rig.cs2studio_fx_on = req.get("sounds") is not False, req.get("effects") is not False
            entries = _sequence(req, {a.get("cs2_clip_name") for a in viewmodel.clip_actions(rig)}) if req.get("arranged") else []
            if entries:
                from . import sequence
                sequence.restore(ctx, rig, {"on": True, "index": 0, "tweak": None, "influence": 1.0, "entries": entries})
        note = ", %d animations in a row" % len(entries) if len(entries) > 1 else ""
        return {"ok": True, "message": "Imported " + title + note, "object": rig.name, "sequence": len(entries)}
    return _save_textures(req, _run_import(run), before)


def _sticker_slots(req):
    """The sticker slots the weapon has with this finish and model, in the add-on's order (Slot 1 = best place)."""
    from . import browser as br
    from . import inspect_import
    from . import weapon_list as wl
    from . import weapon_slots as ws
    try:
        defindex, pid = int(req["defindex"]), int(req.get("paintindex", 0))
        model = str(req.get("model", "DEFAULT")).upper()
    except (KeyError, TypeError, ValueError):
        return {"ok": False, "error": "The request is missing the item"}
    context = bpy.context
    data = inspect_import._index(context)
    key = wl.key_for_classname((data.get("weapons") or {}).get(str(defindex)))
    if key is None or key not in ws.WEAPONS:
        return {"ok": True, "legacy": False, "slots": []}
    legacy = inspect_import.uses_legacy(data, key, pid, model if model in ("DEFAULT", "LEGACY", "CS2") else "DEFAULT")
    slots = [{"number": n, "index": e["index"], "identifier": e.get("identifier", "")}
             for n, e in enumerate(br.model_slots(context, key, legacy), 1)]
    return {"ok": True, "legacy": bool(legacy), "slots": slots}


COMMANDS = {"hello": _hello, "import_skin": _import_skin, "sticker_slots": _sticker_slots, "clips": _clips,
            "import_viewmodel": _import_viewmodel, "import_agent": _import_agent}


def pump():
    """Carry out waiting requests. Runs as a timer on the main thread (tests call it directly)."""
    while True:
        try:
            req, done = _jobs.get_nowait()
        except queue.Empty:
            break
        try:
            done["reply"] = COMMANDS[req["cmd"]](req)
        except Exception as e:
            done["reply"] = {"ok": False, "error": str(e)}
        done["event"].set()
    return 0.1 if _server["sock"] is not None else None


# ====================================================================== network (background thread)

def _run_on_main(req, timeout):
    done = {"event": threading.Event(), "reply": None}
    _jobs.put((req, done))
    if not done["event"].wait(timeout):
        return {"ok": False, "error": "Blender is busy, try again"}
    return done["reply"]


def _client(conn):
    try:
        _talk(conn)
    except OSError:
        pass            # the program closed the connection (it quit, or a status check ended): nothing to report


def _talk(conn):
    with conn:
        conn.settimeout(600)
        f = conn.makefile("rwb")
        greeted = False
        while True:
            line = f.readline(MAX_LINE + 1)
            if not line or len(line) > MAX_LINE:
                return
            try:
                req = json.loads(line.decode("utf-8"))
            except (UnicodeDecodeError, ValueError):
                return  # anything that isn't our JSON (for example a web page probing the port) ends the connection
            if not isinstance(req, dict) or req.get("cmd") not in COMMANDS:
                reply = {"ok": False, "error": "Unknown request"}
            elif not greeted and req["cmd"] != "hello":
                reply = {"ok": False, "error": "Say hello first"}
            elif req["cmd"] == "hello" and req.get("protocol") != PROTOCOL:
                reply = {"ok": False, "error": "The program and the add-on don't speak the same version of the link"}
            else:
                reply = _run_on_main(req, 5 if req["cmd"] == "hello" else 600)
                greeted = greeted or (req["cmd"] == "hello" and reply.get("ok"))
            f.write((json.dumps(reply) + "\n").encode("utf-8"))
            f.flush()


def _serve(sock):
    while True:
        try:
            conn, _addr = sock.accept()
        except OSError:
            return  # closed by stop()
        threading.Thread(target=_client, args=(conn,), daemon=True, name="cs2studio-link-client").start()


def start(port=None):
    """Start listening (does nothing if already running on that port). Returns "" or a problem."""
    port = int(port or DEFAULT_PORT)
    if _server["sock"] is not None:
        if _server["port"] == port:
            return ""
        stop()
    try:
        sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        sock.bind(("127.0.0.1", port))
        sock.listen(4)
    except OSError as e:
        _server["error"] = "Port %d is in use (%s)" % (port, e.strerror or e)
        print("CS2 Weapon Studio: program link not started:", _server["error"])
        return _server["error"]
    _server.update(sock=sock, port=port, error="")
    _server["thread"] = threading.Thread(target=_serve, args=(sock,), daemon=True, name="cs2studio-link")
    _server["thread"].start()
    if not bpy.app.timers.is_registered(pump):
        bpy.app.timers.register(pump, first_interval=0.1, persistent=True)
    return ""


def stop():
    sock = _server["sock"]
    _server.update(sock=None, thread=None, port=0)
    if sock is not None:
        try:
            sock.close()
        except OSError:
            pass
    if bpy.app.timers.is_registered(pump):
        bpy.app.timers.unregister(pump)


def apply_prefs(*_args):
    p = _prefs()
    if p is None or p.program_link:
        start(p.link_port if p is not None else DEFAULT_PORT)
    else:
        stop()


def status():
    if _server["sock"] is not None:
        return "Listening on 127.0.0.1:%d" % _server["port"]
    return _server["error"] or "Off"


def _start_later():
    apply_prefs()
    return None


def register():
    bpy.app.timers.register(_start_later, first_interval=0.5)


def unregister():
    if bpy.app.timers.is_registered(_start_later):
        bpy.app.timers.unregister(_start_later)
    stop()
