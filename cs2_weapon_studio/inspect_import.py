"""Import a whole item from a CS2 console (inspect) link: the weapon model the skin uses (CS2 or legacy),
the skin with the link's wear and pattern seed, the StatTrak module with the kill count, the name tag
and every sticker."""

import time

import bpy

from . import browser as br
from . import cs2data as cd
from . import inspect_link
from . import weapon_list as wl
from . import weapon_slots as ws


class ImportProblem(Exception):
    """Something about the link that the user should hear about (not a bug)."""


def _index(context):
    try:
        return br.load_index(context)
    except Exception as e:
        raise ImportProblem("Could not read the CS2 item list: %s" % e)


def describe(item, data):
    """'★ StatTrak™ Karambit | Doppler' style name for a decoded item, or None for unknown items."""
    key = wl.key_for_classname((data.get("weapons") or {}).get(str(item["defindex"])))
    if key is None:
        return None
    name = wl.display(key)
    skin = (data.get("paint_names") or {}).get(str(item["paintindex"]))
    if skin and item["paintindex"]:
        name += " | " + skin
    if item.get("stattrak"):
        name = "StatTrak™ " + name
    if wl.is_knife(key):
        name = "★ " + name
    return name


def _import_gloves(context, item, data, t, glove_res):
    """Gloves of a link or of the browser: model, armature and the finish baked at the item's float."""
    from . import gloves
    pid = int(item["paintindex"] or 0)
    game = cd.Game.open(br.cs2_root(context))
    info = data["gloves"][str(item["defindex"])]
    skin_name = (data.get("paint_names") or {}).get(str(pid), "")
    title = "★ " + info[1] + (" | " + skin_name if skin_name else "")
    if pid and gloves.glove_finish(game, data, pid) is None:
        raise ImportProblem("The finish of these gloves (paint kit %d) isn't in this CS2 install" % pid)
    obj = gloves.import_glove(context, game, data, item["defindex"], pid, float(item["paintwear"] or 0.1),
                              name=title, seed=int(item.get("paintseed") or 0), size=int(glove_res))
    parts = [title + (" (Perfect World)" if obj.get("cs2_perfect_world") else ""),
             "wear %.4f" % float(obj.get("cs2_skin_wear", 0.0))]
    if obj.get("cs2_glove_seeded"):
        parts.append("pattern %d" % int(obj.get("cs2_skin_seed", 0)))
    return obj, ", ".join(parts) + " (%.1f s)" % (time.time() - t), False


def import_item(context, item, stickers=True, armature=False, charms=True, model='DEFAULT', perfect_world=None,
                glove_res=1024):
    """Import an item (see _import_item). perfect_world: True / False for the whole item (skin, stickers, charm),
    None: the browser's toggle. glove_res: the bake resolution of gloves."""
    if perfect_world is None:
        perfect_world = cd.perfect_world_on()
    with cd.force_perfect_world(perfect_world):
        return _import_item(context, item, stickers, armature, charms, model, glove_res)


def _import_item(context, item, stickers, armature, charms, model, glove_res):
    """Create everything a decoded console link describes. Returns (weapon object, message, warning?).
    model: 'DEFAULT' (the model the game uses for the finish), 'LEGACY' or 'CS2' (forced; knives have one)."""
    from . import importer, skin
    t = time.time()
    data = _index(context)
    if str(item["defindex"]) in (data.get("gloves") or {}):
        return _import_gloves(context, item, data, t, glove_res)
    classname = (data.get("weapons") or {}).get(str(item["defindex"]))
    key = wl.key_for_classname(classname)
    if key is None:
        raise ImportProblem("The link is for %s, which can't be imported yet (gloves aren't supported)"
                            % (classname or "item %d" % item["defindex"]))
    knife = wl.is_knife(key)
    pid = int(item["paintindex"] or 0)
    legacy = pid in set(data.get("legacy_paints") or []) and not knife
    if model in ('LEGACY', 'CS2') and not knife:
        legacy = model == 'LEGACY'
    kit = (data.get("paint_kits") or {}).get(str(pid))
    if pid and kit is None:
        raise ImportProblem("Paint kit %d is not in this CS2 install's item list (update CS2, then reload the "
                            "sticker list)" % pid)

    game = cd.Game.open(br.cs2_root(context))
    p = br.prefs(context)
    weapon = importer.import_weapon(
        context, game, key, legacy=legacy,
        stattrak=bool(item.get("stattrak")), kills=int(item.get("kills") or 0),
        nametag=bool(item.get("customname")), text=item.get("customname") or "",
        prefer_substrate=bool(getattr(p, "prefer_substrate", True)), armature=armature)
    title = describe(item, data) or wl.display(key)
    weapon.name = title
    if weapon.parent is not None and weapon.parent.type == 'ARMATURE':
        weapon.parent.name = weapon.parent.data.name = title + " Armature"
    if weapon.users_collection:
        weapon.users_collection[0].name = title

    notes = []
    skin_name = (data.get("paint_names") or {}).get(str(pid), "")
    if pid:
        path = skin.composite_path(game, kit[0], kit[1])
        if path is None:
            notes.append("skin files not found")
        else:
            kit_range = (kit[2], kit[3]) if len(kit) >= 4 else (0.0, 1.0)
            n = skin.apply_skin(game, weapon, path, int(item["paintseed"]), float(item["paintwear"]), skin_name,
                                kit_range)
            if n == 0:
                notes.append("no paintable material")
    weapon["cs2_paintindex"] = pid
    # later pattern changes read the same files (cs2data.Game.open(..., perfect_world=...))
    weapon["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))

    placed, missing = 0, []
    if stickers and item["stickers"] and not knife and key in ws.WEAPONS:
        placed, missing = br.place_link_stickers(context, weapon, key, legacy, item)
    hung = 0
    if charms and item.get("keychains"):
        hung = place_link_charms(context, game, weapon, item, data, missing)
    for o in context.selected_objects:
        o.select_set(False)
    weapon.select_set(True)
    context.view_layer.objects.active = weapon

    parts = [title + (" (Perfect World)" if weapon["cs2_perfect_world"] else ""),
             "wear %.4f" % item["paintwear"], "pattern %d" % item["paintseed"]]
    if placed:
        parts.append("%d sticker%s" % (placed, "" if placed == 1 else "s"))
    if hung:
        parts.append("charm")
    if missing:
        notes.append("skipped " + ", ".join(missing))
    msg = ", ".join(parts) + (" (%s)" % "; ".join(notes) if notes else "") + " (%.1f s)" % (time.time() - t)
    return weapon, msg, bool(notes)


def place_link_charms(context, game, weapon, item, data, missing):
    """Hang the link's charms (with the sticker of a sticker slab) on the weapon. Returns the number hung."""
    from . import charms
    keychains = data.get("keychains") or {}
    hung = 0
    for kc in item["keychains"]:
        charm = keychains.get(str(kc["sticker_id"]))
        if charm is None:
            missing.append("charm %d" % kc["sticker_id"])
            continue
        sticker = None
        if kc.get("wrapped_sticker"):
            sticker = br.sticker_by_id(int(kc["wrapped_sticker"]))
            if sticker is None:
                missing.append("slab sticker %d" % kc["wrapped_sticker"])
        charms.import_charm(context, game, weapon, charm,
                            offset=(kc.get("offset_x", 0.0), kc.get("offset_y", 0.0), kc.get("offset_z", 0.0)),
                            pattern=int(kc.get("pattern") or 0), sticker=sticker)
        hung += 1
    return hung
