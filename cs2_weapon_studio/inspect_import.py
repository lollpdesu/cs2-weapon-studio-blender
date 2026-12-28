"""Import a whole item from a CS2 console (inspect) link: the weapon model the skin uses (CS2 or legacy),
the skin with the link's wear and pattern seed, the StatTrak module with the kill count, the name tag
and every sticker."""

import time

from . import browser as br
from . import cs2data as cd
from . import weapon_list as wl
from . import weapon_slots as ws


SOUVENIR = 12            # the item quality "tournament"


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
    return title(data, key, item["paintindex"], item.get("stattrak"), item.get("quality") == SOUVENIR)


def title(data, key, pid, stattrak=False, souvenir=False):
    """What the game calls a weapon with finish `pid` (0: none)."""
    name = wl.display(key)
    skin = (data.get("paint_names") or {}).get(str(pid))
    if skin and pid:
        name += " | " + skin
    if stattrak:
        name = "StatTrak™ " + name
    elif souvenir:
        name = "Souvenir " + name
    return "★ " + name if wl.is_knife(key) else name


def glove_title(data, did, pid):
    skin = (data.get("paint_names") or {}).get(str(pid)) if pid else None
    return "★ " + data["gloves"][str(did)][1] + (" | " + skin if skin else "")


def uses_legacy(data, key, pid, model='DEFAULT'):
    """Does finish `pid` show on the weapon's legacy model? model 'LEGACY' / 'CS2' decide it themselves."""
    if wl.one_model(key):
        return False
    if model in ('LEGACY', 'CS2'):
        return model == 'LEGACY'
    return pid in set(data.get("legacy_paints") or [])


def _import_gloves(context, item, data, t, glove_res, uncapped=False):
    """Gloves of a link or of the browser: model, armature and the finish baked at the item's float."""
    from . import gloves
    pid = int(item["paintindex"] or 0)
    game = cd.Game.open(br.cs2_root(context))
    name = glove_title(data, item["defindex"], pid)
    if pid and gloves.glove_finish(game, data, pid) is None:
        raise ImportProblem("The finish of these gloves (paint kit %d) isn't in this CS2 install" % pid)
    wear = item.get("paintwear")
    obj = gloves.import_glove(context, game, data, item["defindex"], pid, 0.1 if wear is None else float(wear),
                              name=name, seed=int(item.get("paintseed") or 0), size=int(glove_res),
                              clamp=not uncapped)
    return obj, ", ".join(summary(obj, name)) + " (%.1f s)" % (time.time() - t), False


_CAPS = {}


def card_cap(context, key, pid):
    """(lo, hi): the float cap an import of skin card (key, pid) keeps the wear in, or None for no cap."""
    if not key:
        return None
    k = (key, int(pid or 0))
    if k not in _CAPS:
        data = _index(context)
        if key.startswith("glove:"):
            from . import gloves
            cap = gloves.wear_range(data, pid)
        else:
            kit = (data.get("paint_kits") or {}).get(str(pid)) if pid else None
            cap = None
            if kit is not None:
                from . import skin
                kit_range = (kit[2], kit[3]) if len(kit) >= 4 else (0.0, 1.0)
                try:
                    game = cd.Game.open(br.cs2_root(context))
                    path = skin.composite_path(game, kit[0], kit[1])
                    cap = skin.wear_range(game, path, kit_range) if path else tuple(kit_range)
                except Exception as e:
                    print("CS2: float cap not read:", e)
                    cap = tuple(kit_range)
        _CAPS[k] = cap
    return _CAPS[k]


def clamp_to_cap(owner, prop, context, key, pid, unlocked):
    """Keep a wear slider inside the card's float cap while the cap is locked."""
    if unlocked:
        return
    cap = card_cap(context, key, pid)
    if cap is None:
        return
    v = getattr(owner, prop)
    if v < cap[0] - 1e-7 or v > cap[1] + 1e-7:
        setattr(owner, prop, min(max(v, cap[0]), cap[1]))


def summary(obj, name):
    """What the status bar says about a weapon or gloves: name, wear, pattern."""
    parts = [name + (" (Perfect World)" if obj.get("cs2_perfect_world") else "")]
    if obj.get("cs2_skin_compmat") or obj.get("cs2_glove"):
        parts.append("wear %.4f" % float(obj.get("cs2_skin_wear", 0.0)))
        if not obj.get("cs2_glove") or obj.get("cs2_glove_seeded"):
            parts.append("pattern %d" % int(obj.get("cs2_skin_seed", 0)))
    return parts


def import_item(context, item, stickers=True, armature=False, charms=True, model='DEFAULT', perfect_world=None,
                glove_res=1024, uncapped=None, small_glitter=False):
    """Import an item (see _import_item). perfect_world: True / False for the whole item (skin, stickers, charm),
    None: the browser's toggle. glove_res: the bake resolution of gloves. uncapped: the wear may leave the float cap
    (None: the lock of New Imports); the item keeps its cap unlocked. small_glitter: flakes as in first person."""
    from . import own
    own.object_mode(context)
    if perfect_world is None:
        perfect_world = cd.perfect_world_on()
    if uncapped is None:
        ui = getattr(context.window_manager, "cs2studio_ui", None)
        uncapped = bool(ui is not None and ui.float_unlocked)
    with cd.force_perfect_world(perfect_world):
        result = _import_item(context, item, stickers, armature, charms, model, glove_res, uncapped)
    if uncapped and result[0] is not None:
        result[0].cs2studio_float_unlocked = True
    if small_glitter and result[0] is not None and result[0].get("cs2_weapon"):
        from . import glitter
        glitter.set_small(result[0], True)
    from . import weather
    weather.apply_import(context, result[0])
    return result


def _import_item(context, item, stickers, armature, charms, model, glove_res, uncapped=False):
    """Create everything a decoded console link describes. Returns (weapon object, message, warning?).
    model: 'DEFAULT' (the model the game uses for the finish), 'LEGACY' or 'CS2' (forced; knives have one)."""
    from . import importer, own, skin
    t = time.time()
    data = _index(context)
    if str(item["defindex"]) in (data.get("gloves") or {}):
        return _import_gloves(context, item, data, t, glove_res, uncapped)
    did = str(item["defindex"])
    won = (data.get("trophies") or {}).get(did) or (data.get("coins") or {}).get(did)
    if won is not None:
        from . import trophy
        obj = trophy.import_trophy(context, cd.Game.open(br.cs2_root(context)), item["defindex"], won, item.get("trophy_text"))
        return obj, "%s (%.1f s)" % (summary(obj, obj.name)[0], time.time() - t), False
    bird = (data.get("pets") or {}).get(did)
    if bird is not None:
        from . import pet
        want = item.get("pet") or {}
        # (a link has no number of its own for them)
        look = item.get("paintseed") if want else None
        obj, _body = pet.import_pet(context, cd.Game.open(br.cs2_root(context)), bird["key"], bird["name"], want.get("stage"), look, want.get("clips"), want.get("hat", ""))
        return obj, "%s (%.1f s)" % (bird["name"], time.time() - t), False
    classname = (data.get("weapons") or {}).get(str(item["defindex"]))
    key = wl.key_for_classname(classname)
    if key is None:
        raise ImportProblem("The link is for %s, which can't be imported" % (classname or "item %d" % item["defindex"]))
    pid = int(item["paintindex"] or 0)
    if wl.is_utility(key):          # whatever New Imports is set to
        item = dict(item, stattrak=False, quality=4, customname=item.get("customname") if key == "c4" else "")
    legacy = uses_legacy(data, key, pid, model)
    kit = (data.get("paint_kits") or {}).get(str(pid))
    if pid and kit is None:
        raise ImportProblem("Paint kit %d is not in this CS2 install's item list (update CS2, then reload the "
                            "sticker list)" % pid)

    game = cd.Game.open(br.cs2_root(context))
    path = skin.composite_path(game, kit[0], kit[1]) if pid else None
    # without a skin: the weapon's own default finish, as the game shows it
    weapon = importer.import_weapon(
        context, game, key, legacy=legacy,
        stattrak=bool(item.get("stattrak")), kills=int(item.get("kills") or 0),
        nametag=bool(item.get("customname")), text=item.get("customname") or "",
        prefer_substrate=False, armature=armature, painted=path is not None)
    name = describe(item, data) or wl.display(key)
    weapon.name = name
    if weapon.parent is not None and weapon.parent.type == 'ARMATURE':
        weapon.parent.name = weapon.parent.data.name = name + " Armature"
    if weapon.users_collection:
        weapon.users_collection[0].name = name

    notes = []
    skin_name = (data.get("paint_names") or {}).get(str(pid), "")
    if pid and path is None:
        notes.append("skin files not found")
    elif pid:
        kit_range = (kit[2], kit[3]) if len(kit) >= 4 else (0.0, 1.0)
        old = skin.apply_skin(game, weapon, path, int(item["paintseed"]), float(item["paintwear"]), skin_name, kit_range,
                              clamp=not uncapped)
        own.remove_unused(old)
        if not old:
            notes.append("no paintable material")
    weapon["cs2_paintindex"] = pid
    if key == "c4":
        from . import utility
        utility.set_code(weapon, int(item.get("bomb_code") or 0))
    if weapon.get("cs2_weapon") == "multimeter":
        from . import defusing
        weapon.cs2studio_wires = defusing.PAIRS[int(item.get("wires") or 0)]
    # later pattern changes read the same files (cs2data.Game.open(..., perfect_world=...))
    weapon["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))

    placed, missing = 0, []
    if stickers and item["stickers"] and key in ws.WEAPONS:
        placed, missing = br.place_link_stickers(context, weapon, key, legacy, item)
    hung = 0
    if charms and item.get("keychains"):
        hung = place_link_charms(context, game, weapon, item, data, missing)
    for o in context.selected_objects:
        o.select_set(False)
    weapon.select_set(True)
    context.view_layer.objects.active = weapon

    parts = summary(weapon, name)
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
                            pattern=int(kc.get("pattern") or 0), sticker=sticker, answer=int(kc.get("answer") or 0))
        hung += 1
    return hung
