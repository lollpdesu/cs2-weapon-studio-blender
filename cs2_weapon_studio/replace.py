"""Another finish on a weapon or on gloves that are already in the scene.

Everything else on the item stays: place and animation, wear, pattern, stickers, charm, StatTrak and name tag. A finish
that belongs to the other model (CS2 / legacy) brings that model along; stickers, charm, StatTrak and name tag move to
the same places on it."""

import re

import bpy

from . import browser as br
from . import cs2data as cd
from . import importer
from . import inspect_import as ii
from . import materials as mats
from . import weapon_layer as wly


def fits(obj, key):
    """Can a finish of card `key` (a weapon, or "glove:<item>") go on `obj`?"""
    if obj is None or obj.type != 'MESH' or obj.library is not None or obj.data.library is not None \
            or obj.override_library is not None:
        return False
    return obj.get("cs2_glove") == key[6:] if key.startswith("glove:") else obj.get("cs2_weapon") == key


def replace(context, obj, pid, wear, seed, model='DEFAULT'):
    """Put finish `pid` (0: the default look) on `obj`. wear and seed are for an item that had no finish; model: see
    inspect_import.uses_legacy. Returns the message for the status bar."""
    from . import own
    own.object_mode(context)
    data = br.load_index(context)
    game = cd.Game.open(br.cs2_root(context))
    if obj.data.users > 1:              # a linked duplicate keeps the finish it has
        obj.data = obj.data.copy()
    own.make_own(obj)
    # the wear the user set, if a finish with a narrower float cap moved it
    wear = obj.get("cs2_wear_wanted", obj.get("cs2_skin_wear", wear))
    seed = obj.get("cs2_skin_seed", seed)
    was = int(obj.get("cs2_paintindex", 0))
    if obj.get("cs2_glove"):
        _gloves(game, data, obj, pid, float(wear), int(seed))
    else:
        _weapon(context, game, data, obj, pid, float(wear), int(seed), model)
    obj["cs2_paintindex"] = pid
    obj["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))
    retitle(data, obj, was)
    return ", ".join(ii.summary(obj, obj.name))


# ---------------------------------------------------------------------- weapons

def _weapon(context, game, data, weapon, pid, wear, seed, model):
    from . import own, skin
    key = weapon["cs2_weapon"]
    kit = (data.get("paint_kits") or {}).get(str(pid)) or ["", ""]
    path = skin.composite_path(game, kit[0], kit[1]) if pid else None
    if pid and path is None:
        raise ii.ImportProblem("The files of this finish aren't in this CS2 install")
    old = [s.material for s in weapon.material_slots if s.material is not None]
    if pid and not any(skin.paintable(game, m.get("cs2_source")) for m in old):
        raise ii.ImportProblem("%s has no paintable material" % weapon.name)
    # the stickers' group (the materials share it), to be put on the new materials
    nodes = [n for n in map(wly.find_wrapper_node, old) if n is not None]
    nodes.sort(key=lambda n: -sum(1 for x in n.node_tree.nodes if x.get("cs2_slot")))
    wg = nodes[0].node_tree if nodes else None
    strength = next((n.inputs[wly.STRENGTH_SOCKET].default_value for n in nodes
                     if wly.STRENGTH_SOCKET in n.inputs), 1.0)
    _change_model(context, game, weapon, key, ii.uses_legacy(data, key, pid, model), path is not None, wg)
    if pid:
        rng = (kit[2], kit[3]) if len(kit) >= 4 else (0.0, 1.0)
        name = (data.get("paint_names") or {}).get(str(pid), "")
        old += skin.apply_skin(game, weapon, path, seed, wear, name, rng, clamp=not weapon.cs2studio_float_unlocked)
    else:
        for slot in weapon.material_slots:
            m = slot.material
            if m is not None and m.get("cs2_skin_compmat"):
                slot.material = mats.build(game, m["cs2_source"], prefer_substrate=False)
        for k in ("cs2_skin_compmat", "cs2_skin_name", "cs2_wear_min", "cs2_wear_max"):
            if weapon.get(k) is not None:
                del weapon[k]
    if wg is not None:
        uv = wg.nodes[wly.UV_NODE].uv_map
        for m in wly.sticker_materials(weapon, game):
            wly.ensure_wrapper(m, uv, wg).inputs[wly.STRENGTH_SOCKET].default_value = strength
            wly.connect_mask(context, weapon, m, key, bool(weapon.get("cs2_legacy_model")))
    wly.setup_gap_materials(weapon, wg)
    own.remove_unused(old)


def _change_model(context, game, weapon, key, legacy, painted, wg):
    """Swap the weapon's mesh for the one of the other model, if it isn't that already."""
    from . import charms
    from . import studio_browser as sb
    from . import weapon_ui
    was = bool(weapon.get("cs2_legacy_model"))
    if legacy == was:
        return
    model = importer.load_model(game, key)
    mesh_name, legacy = importer.body(model, key, legacy)
    if legacy == was:
        return
    m = importer.read_body(model, key, mesh_name)
    old, name = weapon.data, weapon.data.name
    weapon.data = importer.body_mesh(game, name, m, painted, prefer_substrate=False)
    importer.activate_largest(weapon, m)
    weapon["cs2_legacy_model"] = legacy
    arm = importer.armature_of(weapon)
    if arm is not None:
        weapon.vertex_groups.clear()
        importer.weights(weapon, arm, m)
    if old.users == 0:
        bpy.data.meshes.remove(old)
        weapon.data.name = name

    bones = model.attachment_bones()
    for kind, base in (('STATTRAK', "stattrak"), ('NAMETAG', "nametag")):
        mod = weapon_ui._module(weapon, kind)
        (_n, a), (att, b) = importer._attachment(model, base, was), importer._attachment(model, base, legacy)
        if mod is not None and a is not None and b is not None:
            part = mod.id_data
            place = importer.attachment_matrix(b) @ importer.attachment_matrix(a).inverted() @ part.matrix_basis
            importer._to_bone(part, arm, bones.get(att), b)
            part.matrix_basis = place
    for charm in sb.weapon_charms(weapon):
        charms.resettle(weapon, charm, model, was, legacy)
        charms._STATE.pop(charm.name, None)
        context.view_layer.update()
        charms.hang_still(charm, context.scene)
    if wg is not None:
        _move_stickers(context, wg, key, was, legacy)


def _move_stickers(context, wg, key, was, legacy):
    """Stickers keep their tile: from its place on one model to its place on the other, with their own offset."""
    live = {x: br.model_slots(context, key, x) for x in (was, legacy)}
    every = {x: {s["index"]: s for s in br.weapon_slots(context, key) if s["legacy"] == x} for x in (was, legacy)}
    for n in wg.nodes:
        layer = int(n.get("cs2_slot") or 0)
        if not layer:
            continue
        if layer > 100:                 # a retired slot of the game
            a, b = (every[x].get((layer - 100) % 10) for x in (was, legacy))
        else:
            i = (layer - 1) % 10
            a, b = (live[x][i] if i < len(live[x]) else None for x in (was, legacy))
        if a is None or b is None or not a["scale"]:
            continue
        ratio = b["scale"] / a["scale"]
        for sock, k in (("Slot X", "x"), ("Slot Y", "y")):
            n.inputs[sock].default_value = b[k] + (n.inputs[sock].default_value - a[k]) / ratio
        n.inputs["Slot Scale"].default_value *= ratio
        n.inputs["Rotation"].default_value += b["rotation"] - a["rotation"]


# ---------------------------------------------------------------------- gloves

def _gloves(game, data, obj, pid, wear, seed):
    from . import gloves, own, skin
    from . import meshdata as md
    path = data["gloves"][str(obj["cs2_glove"])][2]
    m = gloves._glove_mesh(md.Model(game.read(path if path.endswith("_c") else path + "_c")))
    finish = gloves.glove_finish(game, data, pid) if pid else None
    if pid and finish is None:
        raise ii.ImportProblem("The files of this finish aren't in this CS2 install")
    gloves.forget(obj)
    # (an agent's gloves can show a piece of bare arm: that keeps its skin)
    slots = [s for s in obj.material_slots if s.material is None or "/bare_arms/" not in str(s.material.get("cs2_source", ""))]
    old = [s.material for s in slots if s.material is not None]
    lo, hi = gloves.wear_range(data, pid)
    asked = wear
    if not obj.cs2studio_float_unlocked:
        wear = min(max(wear, lo), hi)
    label = ii.glove_title(data, obj["cs2_glove"], pid)
    new = gloves.finish_materials(game, m["materials"], finish, label, wear, seed,
                                  int(obj.get("cs2_glove_res", gloves.BAKE_SIZE)))
    for i, mat in enumerate(new):
        if i < len(slots):
            slots[i].material = mat
        else:
            obj.data.materials.append(mat)
    obj["cs2_skin_wear"], obj["cs2_skin_seed"] = wear, seed
    obj["cs2_wear_min"], obj["cs2_wear_max"] = lo, hi
    skin.remember_wear(obj, asked)
    obj["cs2_glove_seeded"] = gloves.seeded(finish)
    own.remove_unused(old)


# ---------------------------------------------------------------------- names

def _plain(name):
    return re.sub(r"\.\d{3,}$", "", name)


def _titles(data, obj, pid):
    """Every name the add-on gives an item with this finish (with and without its prefixes)."""
    if obj.get("cs2_glove"):
        names = {ii.glove_title(data, obj["cs2_glove"], pid)}
    else:
        names = {ii.title(data, obj["cs2_weapon"], pid, *p) for p in ((False, False), (True, False), (False, True))}
    return names | {n.replace("★ ", "") for n in names}


def retitle(data, obj, was):
    """Name the item, its armature and its collection after what it is now, where they still have the name the add-on
    gave them (finish `was`)."""
    from . import weapon_ui
    old, pid = _titles(data, obj, was), int(obj.get("cs2_paintindex", 0))
    if obj.get("cs2_glove"):
        new = ii.glove_title(data, obj["cs2_glove"], pid)
    else:
        souvenir = any("Souvenir " in x.name for x in [obj] + list(obj.users_collection))
        new = ii.title(data, obj["cs2_weapon"], pid, weapon_ui._module(obj, 'STATTRAK') is not None, souvenir)
    arm = importer.armature_of(obj)
    for x, end in [(obj, ""), (arm, " Armature"), (arm.data if arm is not None else None, " Armature"),
                   (obj.data if obj.get("cs2_glove") else None, "")] + [(c, "") for c in obj.users_collection[:1]]:
        if x is not None and x.library is None and _plain(x.name) in {n + end for n in old} \
                and _plain(x.name) != new + end:
            x.name = new + end
