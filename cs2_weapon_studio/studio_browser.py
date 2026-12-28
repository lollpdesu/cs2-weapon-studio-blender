"""CS2 Studio Browser: skins, stickers and charms with the game's own previews, in a workspace of its own.

"Open CS2 Studio" switches to the "CS2 Studio" workspace (appended once from cs2_studio_workspace.blend, then a
normal workspace of the file): an ordinary 3D view between two columns of Text Editor areas. Each shows an empty
text whose tag names its part (how they are recognised); their sidebars hold the browser panels, so every part
scrolls on its own. Nothing of Blender's own UI is changed.

    left column      SKINS_BAR (top)   search, import options, rarity filter, pages
                     SKINS_RAIL        weapon categories, inspect link
                     SKINS_GRID        skin cards
    right column     ITEMS_BAR (top)   Stickers | Charms, the selected weapon (wear, pattern, sticker slots,
                                       charm), filters, pages
                     ITEMS_RAIL        sticker collections / charm groups
                     ITEMS_GRID        sticker / charm cards

Skins come from the game's generated inventory icons (panorama/images/econ/default_generated/
weapon_<weapon>_<paint kit>_light_png), so every weapon / finish pair the game has an icon for is listed.
"""

import os
import time

import bpy
from bpy.props import BoolProperty, EnumProperty, FloatProperty, IntProperty, PointerProperty, StringProperty
from bpy.types import Operator, Panel, PropertyGroup

from . import browser as br
from .gloves import RESOLUTIONS as GLOVE_RES
from . import cs2data as cd
from . import search as sx
from . import weapon_list as wl
from . import weapon_slots as wstk

ICON_DIR = cd.ICON_FOLDER + "/"
BASE_ICON = "panorama/images/econ/weapons/base_weapons/%s_png.vtex_c"
STICKER_ICON = "panorama/images/econ/stickers/%s_png.vtex_c"
WEARS = (("FN", 0.03), ("MW", 0.10), ("FT", 0.25), ("WW", 0.41), ("BS", 0.70))
RARITIES = (  # (items_game rarity, CS2 name, colour if items_game has none)
    ("common", "Consumer", "#b0c3d9"), ("uncommon", "Industrial", "#5e98d9"), ("rare", "Mil-Spec", "#4b69ff"),
    ("mythical", "Restricted", "#8847ff"), ("legendary", "Classified", "#d32ce6"), ("ancient", "Covert", "#eb4b4b"),
    ("immortal", "Contraband", "#e4ae39"), ("unusual", "Rare Special", "#ffd700"))
RARITY_ORDER = {r[0]: i + 1 for i, r in enumerate(RARITIES)}
FINISHES = (("PAPER", "Paper", 'STRIP_COLOR_09'), ("GLITTER", "Glitter", 'STRIP_COLOR_07'),
            ("EMBROIDERED", "Embroidered", 'STRIP_COLOR_08'), ("FOIL", "Foil", 'STRIP_COLOR_05'),
            ("HOLO", "Holo", 'STRIP_COLOR_06'), ("LENTICULAR", "Lenticular", 'STRIP_COLOR_04'),
            ("GOLD", "Gold", 'STRIP_COLOR_03'))
FINISH_ICON = {f[0]: f[2] for f in FINISHES}
CATEGORY_ICON = {"PISTOLS": 'MOD_WIREFRAME', "SMGS": 'SHADERFX', "RIFLES": 'ORIENTATION_GIMBAL',
                 "HEAVY": 'PIVOT_BOUNDBOX', "KNIVES": 'BRUSH_DATA', "MISC": 'MESH_CAPSULE'}

_CATALOG = {"key": None, "skins": [], "charms": [], "stickers": []}
_FILTER = {}         # side -> {"key", "items"}
_ICONS = {"coll": None, "queue": [], "queued": set(), "failed": set()}



CATEGORY = "CS2 Studio"
WS_TAG = "cs2_studio"
WS_VERSION = 7                    # layout version of the template; an older tagged workspace is renamed "(old)"
WS_NAME = "CS2 Studio"
TEMPLATE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "cs2_studio_workspace.blend")
TEXT_TAG = "cs2_studio_browser"
# each browser area shows an empty text whose tag names its part (texts come with the workspace template)
ROLES = ("SKINS_BAR", "SKINS_RAIL", "SKINS_GRID", "ITEMS_BAR", "ITEMS_RAIL", "ITEMS_GRID")
ROLE_TEXT = {r: ".CS2 Studio " + r.replace("_", " ").title() for r in ROLES}
AREA_ORDER = ("ITEMS_GRID", "SKINS_GRID", "SKINS_BAR", "SKINS_RAIL", "ITEMS_BAR", "ITEMS_RAIL")   # in the template


def role_of(area):
    """SKINS_BAR / SKINS_RAIL / SKINS_GRID / ITEMS_BAR / ITEMS_RAIL / ITEMS_GRID, or "" for other areas."""
    if area is None or area.type != 'TEXT_EDITOR':
        return ""
    txt = area.spaces.active.text
    role = txt.get(TEXT_TAG) if txt is not None else None
    return role if role in ROLES else ""


def is_browser_area(area):
    return bool(role_of(area))


def browser_areas(screen):
    return [a for a in screen.areas if is_browser_area(a)] if screen is not None else []


def roles(context):
    role = role_of(getattr(context, "area", None))
    return {role} if role else set()


def side_of(context):
    return "SKINS" if role_of(getattr(context, "area", None)).startswith("SKINS") else "ITEMS"


def state(context, side=None):
    wm = context.window_manager
    return wm.cs2studio_ui if (side or side_of(context)) == "SKINS" else wm.cs2studio_ui_items


def _redraw():
    for win in bpy.context.window_manager.windows:
        for area in browser_areas(win.screen):
            area.tag_redraw()


def selected_weapon(context):
    from . import weapon_ui
    return weapon_ui._weapon_of(context.active_object)
# ====================================================================== catalog

_PHASES = (("blackpearl", "Black Pearl"), ("sapphire", "Sapphire"), ("ruby", "Ruby"), ("emerald", "Emerald"))


def _finish_label(name, kit):
    """Doppler-style finishes share one name; their paint kit name tells the phase / gem apart."""
    import re
    k = kit.lower()
    m = re.search(r"phase_?(\d)", k)
    if m:
        return "%s (Phase %s)" % (name, m.group(1))
    # the gems belong to the Doppler finishes ("Emerald" is also a plain finish of the CZ75-Auto, Dual Berettas, SCAR-20)
    if "doppler" in name.lower():
        for key, label in _PHASES:
            if key in k:
                return "%s (%s)" % (name, label)
    return name


def _released(game):
    """(paint kit, weapon class) of every finish that exists as an item: each is in a collection or a drop list as
    "[paint kit]weapon_class". The game also has inventory pictures of finishes on weapons that never got them
    (AWP | Full Stop, Glock-18 | Case Hardened ...)."""
    import re
    raw = game.read("scripts/items/items_game.txt") or b""
    return {(m.group(1).decode().lower(), m.group(2).decode().lower())
            for m in re.finditer(rb'"\[([A-Za-z0-9_\-]+)\](weapon_[a-z0-9_]+)"', raw)}


def _catalog(context):
    """Skins (weapon x finish, from the game's icons, plus each weapon's vanilla look) and charms."""
    data = br.load_index(context)
    root = br.cs2_root(context)
    key = (id(data), root)
    if _CATALOG["key"] == key:
        return _CATALOG
    game = cd.Game.open(root)
    icons = [n[:-len("_light_png")].lower() for n in
             cd.list_names(game.vpk_file).get("vtex_c", {}).get(cd.ICON_FOLDER, []) if n.endswith("_light_png")]
    kits = data.get("paint_kits") or {}
    by_name = {}
    for pid, kit in kits.items():
        if kit and kit[0]:
            by_name.setdefault(kit[0].lower(), int(pid))
    names = data.get("paint_names") or {}
    released = _released(game)
    classes = sorted(((info[2].lower(), k) for k, info in wl.WEAPONS.items()), key=lambda c: -len(c[0]))
    skins = []
    for k, info in wl.WEAPONS.items():
        # knives are the gold Rare Special tier, with or without a finish (not the default CT / T knives)
        r = "unusual" if wl.is_knife(k) and k not in ("knife", "knife_t") else ""
        only = wl.is_utility(k)             # a grenade is just a grenade
        skins.append({"key": k, "pid": 0, "name": info[0] if only else "Vanilla",
                      "weapon": ("Grenade" if info[1].startswith("grenade/") else "Sticker" if k == wl.BACKING else "Equipment") if only else info[0], "cat": info[3],
                      "icon": BASE_ICON % info[2], "rarity": r, "rank": RARITY_ORDER.get(r, 0)})
    for base in icons:
        path = ICON_DIR + base + "_light_png.vtex_c"
        for cls_name, k in classes:
            if not base.startswith(cls_name + "_"):
                continue
            pid = by_name.get(base[len(cls_name) + 1:])
            if pid is None:
                continue
            info = wl.WEAPONS[k]
            kit_name = base[len(cls_name) + 1:]
            # guns only: knife finishes come from the knife lists, which name them differently
            if not wl.is_knife(k) and (kit_name, cls_name) not in released:
                break
            r = "unusual" if wl.is_knife(k) else cd.skin_rarity(data, info[2], pid)
            skins.append({"key": k, "pid": pid, "name": _finish_label(names.get(str(pid), kit_name), kit_name),
                          "weapon": info[0], "cat": info[3], "icon": path, "rarity": r,
                          "rank": RARITY_ORDER.get(r, 0)})
            break
    # gloves: icons are <glove class>_<paint kit>_light_png (e.g. sporty_gloves_sporty_military)
    from . import gloves as glove_mod
    gloves = data.get("gloves") or {}
    for did, (gcls, gname, _model) in gloves.items():
        prefix = gcls.lower() + "_"
        for base in icons:
            if not base.startswith(prefix):
                continue
            path, kit_name = ICON_DIR + base + "_light_png.vtex_c", base[len(prefix):]
            pid = by_name.get(kit_name)
            if pid is None or glove_mod.glove_finish(game, data, pid) is None:
                continue
            r = "unusual"         # gloves are ★ Extraordinary in game: the gold Rare Special tier
            skins.append({"key": "glove:" + did, "pid": pid, "name": names.get(str(pid), kit_name),
                          "weapon": gname, "cat": "GLOVES", "icon": path, "rarity": r,
                          "rank": RARITY_ORDER.get(r, 0)})
    from . import coin_list, pets, trophy_list
    titles = dict(pets.BREEDS)
    for n, (did, t) in enumerate((data.get("pets") or {}).items()):
        shelf, grows = pets.shelf_of(t["key"]), pets.grows(t["key"])
        title = titles[shelf.split("/")[1]]
        skins.append({"key": t["key"], "pid": 0, "name": t["label"] if grows else t["name"], "weapon": t["name"].split(" (")[0] if grows else t["label"], "cat": "MISC",
                      "icon": pets.icon_of(t["key"]), "rarity": "", "rank": 0, "order": n, "shelf": shelf,
                      "find": "%s chicken hen pullet animal bird pet %s" % (title, "young" if grows else "baby chick egg")})
    for n, (did, t) in enumerate(trophy_list.ordered(data.get("trophies") or {})):
        skins.append({"key": trophy_list.key_of(did), "pid": 0, "name": t["label"], "weapon": t["place"], "cat": "MISC",
                      "icon": trophy_list.icon_of(t), "rarity": "", "rank": 0, "order": 500 + n, "shelf": wl.TROPHIES, "part": trophy_list.part_of(t),
                      "find": "trophy major %s %s" % (t["about"], " ".join(t["lines"]))})
    for did, t in (data.get("coins") or {}).items():
        skins.append({"key": coin_list.key_of(did), "pid": 0, "name": t["label"], "weapon": t["top"], "cat": "MISC",
                      "icon": t["icon"], "rarity": "", "rank": 0, "order": 1000 + t["order"], "shelf": t["shelf"],
                      "part": coin_list.part_of(t), "find": "%s %s %s coin" % (t["name"], t["group_name"], dict(coin_list.SHELVES)[t["shelf"]])})
    # knife finishes exist twice: the old CS:GO paint kit (e.g. 44 aq_oiled, no CS2 material) and the knife's own
    # kit (1482 aq_oiled_knife), both with an icon. Keep one card per weapon and finish: the one with a material.
    best = {}
    for s in skins:
        k = (s["key"], s["name"])
        kit = kits.get(str(s["pid"])) or ["", ""]
        score = (bool(len(kit) > 1 and kit[1]), s["pid"])
        if k not in best or score > best[k][0]:
            best[k] = (score, s)
    skins = [v[1] for v in best.values()]
    for s in skins:
        s["hay"] = sx.hay("%s %s %s" % (s["weapon"], s["name"], s.get("find") or sx.ALIASES.get(s["key"], "")))
    # stickers are also found by their collection's name
    labels = dict(data.get("collections") or [])
    rank = data.get("sticker_rank") or {}
    stickers = [{"sid": s[0], "name": s[1], "icon": STICKER_ICON % s[2], "type": s[4], "group": s[3],
                 "rank": rank.get(str(s[0]), 0), "hay": sx.hay("%s %s %s" % (s[1], s[2], labels.get(s[3], "")))}
                for s in data.get("stickers") or []]
    charms, seen = [], set()
    for kid, kc in sorted((data.get("keychains") or {}).items(), key=lambda kv: int(kv[0])):
        model = kc[1]
        if (model, kc[2], kc[3]) in seen:
            continue                    # every highlight of an event is the same charm: list it once
        seen.add((model, kc[2], kc[3]))
        group = "Sticker Slab" if "sticker_display_case" in model else (
            "Souvenir" if "highlight" in (kc[0] or "").lower() or "2025" in model or "2026" in model else
            "Weapon Charms" if "/weapon_1/" in model else "Dr. Boom" if "/drboom/" in model else
            "Missing Link Community" if "community" in (kc[3] or "") else "Missing Link")
        charms.append({"kid": kid, "name": kc[0], "group": group, "icon": "panorama/images/%s_png.vtex_c" % kc[3],
                       "rank": kc[4] if len(kc) > 4 else 0, "hay": sx.hay("%s %s" % (kc[0], group))})
    agents = []
    for did, a in (data.get("agents") or {}).items():
        name, _model, image, team, rank = a
        group = name.split("|", 1)[1].strip() if "|" in name else ("Default CT" if team == "ct" else "Default T")
        agents.append({"did": did, "name": name.split("|", 1)[0].strip(), "group": group, "team": team,
                       "icon": "panorama/images/%s_png.vtex_c" % image, "rank": rank,
                       "hay": sx.hay("%s %s" % (name, "ct counter-terrorist" if team == "ct" else "t terrorist"))})
    _CATALOG.update(key=key, skins=skins, charms=charms, stickers=stickers, agents=agents)
    _FILTER.clear()
    return _CATALOG


_PW = {"key": None, "icons": set()}


_OWN_FILES = {}       # finish -> does it have files of its own in the Perfect World layer


def pw_icons(context):
    """Skin icons the Perfect World layer replaces: the weapon / finish pairs that have a Perfect World version."""
    root = br.cs2_root(context)
    lv_file = cd.lv_path_for(root)
    key = (root, lv_file, os.path.getmtime(lv_file) if lv_file else 0)
    if _PW["key"] != key:
        names = cd.list_names(lv_file).get("vtex_c", {}).get(cd.ICON_FOLDER, []) if lv_file else []
        icons = {(ICON_DIR + n + ".vtex_c").lower() for n in names if n.endswith("_light_png")}
        _PW.update(key=key, icons=icons)
    return _PW["icons"]


def weapon_has_pw(context, weapon):
    """Does the weapon's skin have a Perfect World version?"""
    key = weapon.get("cs2_weapon")
    pid = str(weapon.get("cs2_paintindex", 0))
    kit = (br.load_index(context).get("paint_kits") or {}).get(pid)
    cls_name = weapon.get("cs2_glove_class") if weapon.get("cs2_glove") else (
        wl.WEAPONS[key][2] if key in wl.WEAPONS else None)
    if not cls_name or not kit:
        return False
    return (ICON_DIR + "%s_%s_light_png.vtex_c" % (cls_name, kit[0])).lower() in pw_icons(context) or finish_has_pw(context, weapon, pid)


def finish_has_pw(context, weapon, pid):
    """A few finishes only have other files there, their picture was never made anew. Many shared textures are only
    packed again, so a finish counts by its own material and textures."""
    from . import composite, gloves
    root = br.cs2_root(context)
    if cd.lv_path_for(root) is None:
        return False
    game = cd.Game.open(root, perfect_world=True)
    path = weapon.get("cs2_skin_compmat") or ("glove " + pid if weapon.get("cs2_glove") else "")
    key = (path, id(game))
    if key not in _OWN_FILES:
        finish = gloves.glove_finish(game, br.load_index(context), pid) if path.startswith("glove ") else None
        todo, seen, own = [p for p in ((finish.get("vmat"), finish.get("compmat")) if isinstance(finish, dict) else (finish,) if finish else (path,)) if p], set(), False
        while todo and not own:
            p = todo.pop()
            if p in seen or not p.endswith((".vmat", ".vtex", ".vcompmat")):
                continue
            seen.add(p)
            if p.endswith(".vtex"):
                own = ("/assets/paintkits/" in p or "/glove_bloodhound/" in p) and game.layer_of(p + "_c") == "pw"
                continue
            own = p.endswith(".vmat") and game.layer_of(p + "_c") == "pw"
            raw = game.read(p + "_c") if p.endswith(".vmat") else None
            todo += list(cd.read_material(raw)["textures"].values()) if raw else _named_files(composite.read_kv3(game, p))
        if len(_OWN_FILES) > 500:
            _OWN_FILES.clear()
        _OWN_FILES[key] = own
    return _OWN_FILES[key]


def _named_files(data):
    """Every file path in the values of a resource."""
    if isinstance(data, dict):
        return [p for v in data.values() for p in _named_files(v)]
    if isinstance(data, (list, tuple)):
        return [p for v in data for p in _named_files(v)]
    p = data.replace("resource_name:", "").strip('"').replace("\\", "/").lower() if isinstance(data, str) else ""
    return [p] if p.endswith((".vmat", ".vtex", ".vcompmat")) else []


def items(context, side=None):
    """The filtered, sorted entries of one side of the browser."""
    side = side or side_of(context)
    ui = state(context, side)
    data = br.load_index(context)
    words = sx.words(ui.search)
    from . import combo
    combo_on = side == "SKINS" and combo.on(context)
    if combo_on:
        c = combo.state(context)
        fkey = ("combo", id(data), c.step, c.agent_group, ui.category, ui.weapon, tuple(sorted(ui.rarity)),
                tuple(words), ui.sort)
    elif side == "SKINS":
        fkey = (id(data), ui.category, ui.weapon, tuple(sorted(ui.rarity)), tuple(words), ui.sort)
    else:
        fkey = (id(data), ui.section, ui.group, tuple(sorted(ui.finish)), tuple(words), ui.sort)
    cached = _FILTER.get(side)
    if cached is not None and cached["key"] == fkey:
        return cached["items"]
    cat = _catalog(context)
    out = []
    if combo_on:
        out = combo.entries(context, words, set(ui.rarity), ui.sort)
    elif side == "SKINS":
        for s in cat["skins"]:
            if ui.weapon.startswith(wl.SET):
                if s["cat"] != "MISC" or wl.SET + wl.set_of(s.get("shelf") or wl.shelf(s["key"])) != ui.weapon:
                    continue
            elif ui.weapon and ui.weapon not in (s.get("shelf") or wl.shelf(s["key"]), s.get("part")):
                continue
            if not ui.weapon and ui.category != 'ALL' and s["cat"] != ui.category:
                continue
            if ui.rarity and s["rarity"] not in ui.rarity:
                continue
            if not sx.matches(s["hay"], words):
                continue
            out.append(s)
        # trophies and coins stay together after everything else, in an order of their own
        if ui.sort == 'RARITY':
            out.sort(key=lambda s: (-s["rank"], s.get("order", -1), s["weapon"], s["name"]))
        elif ui.sort == 'NAME':
            out.sort(key=lambda s: ("order" in s, s["name"] != "Vanilla", s["name"].lower(), s["weapon"]))
        else:
            out.sort(key=lambda s: (s.get("order", -1), s["weapon"], s["name"] != "Vanilla", s["name"].lower()))
    elif ui.section == 'STICKERS':
        for s in cat["stickers"]:
            if ui.group and s["group"] != ui.group:
                continue
            if ui.finish and s["type"] not in ui.finish:
                continue
            if sx.matches(s["hay"], words):
                out.append(s)
        if ui.sort == 'NAME':
            out.sort(key=lambda s: s["name"].lower())
        elif ui.sort == 'RARITY':
            out.sort(key=lambda s: -s["rank"])           # (stable: newest first within a rarity)
    elif ui.section == 'AGENTS':
        for a in cat["agents"]:
            if ui.group and a["group"] != ui.group:
                continue
            if sx.matches(a["hay"], words):
                out.append(a)
        if ui.sort == 'RARITY':
            out.sort(key=lambda a: (-a["rank"], a["name"].lower()))
        elif ui.sort == 'NAME':
            out.sort(key=lambda a: a["name"].lower())
        else:
            out.sort(key=lambda a: (a["team"] != "ct", a["group"].startswith("Default"), a["group"], a["name"].lower()))
    else:
        for c in cat["charms"]:
            if ui.group and c["group"] != ui.group:
                continue
            if sx.matches(c["hay"], words):
                out.append(c)
        out.sort(key=lambda c: c["name"].lower() if ui.sort == 'NAME' else int(c["kid"]))
        if ui.sort == 'RARITY':
            out.sort(key=lambda c: -c["rank"])
    _FILTER[side] = {"key": fkey, "items": out}
    return out


# ====================================================================== previews (decoded in the background)

def _icons():
    if _ICONS["coll"] is None:
        from bpy.utils import previews
        _ICONS["coll"] = previews.new()
    return _ICONS["coll"]


def icon_id(vtex):
    """The preview's icon id, or 0 while it is still being decoded (it is queued then)."""
    pc = _icons()
    pv = pc.get(vtex)
    if pv is not None:
        return pv.icon_id
    if vtex not in _ICONS["queued"] and vtex not in _ICONS["failed"]:
        _ICONS["queued"].add(vtex)
        _ICONS["queue"].append(vtex)
        if not bpy.app.timers.is_registered(_load_icons):
            bpy.app.timers.register(_load_icons, first_interval=0.01)
    return 0


_SWATCHES = {"coll": None}


def rarity_icon(context, rarity):
    """A small square in the rarity's own colour (Blender's colour icons can't tell all of them apart)."""
    if not rarity:
        return 0
    if _SWATCHES["coll"] is None:
        from bpy.utils import previews
        _SWATCHES["coll"] = previews.new()
    pc = _SWATCHES["coll"]
    if rarity not in pc:
        import numpy as np
        h = (br.load_index(context).get("rarity_hex") or {}).get(rarity) or next(
            (r[2] for r in RARITIES if r[0] == rarity), "#b0c3d9")
        rgb = [int(h.lstrip("#")[i:i + 2], 16) / 255.0 for i in (0, 2, 4)]
        n = 32
        y, x = np.mgrid[0:n, 0:n] + 0.5
        # a rounded square with a soft edge
        dx, dy = np.abs(x - n / 2) - 8.0, np.abs(y - n / 2) - 8.0
        d = np.hypot(np.maximum(dx, 0), np.maximum(dy, 0)) + np.minimum(np.maximum(dx, dy), 0) - 4.0
        a = np.clip(0.5 - d, 0.0, 1.0)
        px = np.concatenate([np.array(rgb, np.float32) * a[..., None], a[..., None]], -1).astype(np.float32)
        pv = pc.new(rarity)
        pv.icon_size = (n, n)
        pv.icon_pixels_float.foreach_set(px.ravel())
    return pc[rarity].icon_id


def _load_icons():
    from . import textures as tx
    q = _ICONS["queue"]
    if not q:
        return None
    try:
        game = cd.Game.open(br.cs2_root(bpy.context))
    except Exception:
        q.clear()
        return None
    t0 = time.time()
    while q and time.time() - t0 < 0.06:
        vtex = q.pop(0)
        _ICONS["queued"].discard(vtex)
        try:
            path = tx.icon_file(game, vtex)
            if path:
                _icons().load(vtex, path, 'IMAGE')
            else:
                _ICONS["failed"].add(vtex)
        except Exception as e:
            print("CS2 browser: preview failed for %s: %s" % (vtex, e))
            _ICONS["failed"].add(vtex)
    _redraw()
    return 0.01 if q else None


# ====================================================================== state

def _reset_page(self, context):
    self.page = 0


def _section_update(self, context):
    self.page = 0
    self.group = ""          # sticker collections, charm groups and agent factions are different lists


def _scale_prop():
    return FloatProperty(name="Size", default=6.0, min=3.0, max=14.0, description="Size of the previews")


def _sort_prop():
    return EnumProperty(name="Sort", update=_reset_page, items=[
        ('DEFAULT', "Default", "Weapon, then finish name (stickers: newest first)"),
        ('NAME', "Name", "By name"), ('RARITY', "Rarity", "Rarest first")])


class CS2STUDIO_BrowserUI(PropertyGroup):
    """Left side: weapons and skins."""
    category: StringProperty(default="ALL", update=_reset_page)
    weapon: StringProperty(default="", update=_reset_page)
    search: StringProperty(name="Search", update=_reset_page, options={'TEXTEDIT_UPDATE'},
                           description="Search weapons and finishes; every word has to match")
    sort: _sort_prop()
    rarity: EnumProperty(name="Rarity", options={'ENUM_FLAG'}, update=_reset_page,
                         items=[(r[0], r[1], "Show %s finishes" % r[1], 1 << i) for i, r in enumerate(RARITIES)])
    page: IntProperty(default=0, min=0)
    per_page: IntProperty(name="Per Page", default=48, min=12, max=300, update=_reset_page)
    preview_scale: _scale_prop()
    wear: FloatProperty(name="Wear", default=0.03, min=0.0, max=1.0, precision=4, step=1, subtype='FACTOR',
                        update=lambda self, context: _clamp_new_imports(self, context),
                        description="Wear (float) for weapons imported from the cards below (kept inside each skin's float cap)")
    seed: IntProperty(name="Pattern", default=0, min=0, max=1000, description="Pattern seed for weapons imported from the cards below")
    stattrak: BoolProperty(name="StatTrak™", default=False, description="Add the StatTrak module")
    kills: IntProperty(name="Kills", default=0, min=0, max=999999)
    nametag: BoolProperty(name="Name Tag", default=False)
    nametag_text: StringProperty(name="Name", maxlen=20)
    glove_res: EnumProperty(name="Glove Resolution", default="1024", items=GLOVE_RES)
    armature: BoolProperty(name="Armature", default=False, description="Also import the weapon's armature")
    float_unlocked: BoolProperty(name="Unlock Float Cap", default=False,
                                 update=lambda self, context: _clamp_new_imports(self, context),
                                 description="Import at the wear set here, also outside the skin's float cap. The item keeps its cap unlocked")
    weather_wet: FloatProperty(name="Wet", default=0.0, min=0.0, max=1.0, subtype='FACTOR',
                               description="Rain on new imports. Change it later on the item")
    weather_frost: FloatProperty(name="Frost", default=0.0, min=0.0, max=2.0, soft_max=1.0,
                                 description="Frost on new imports (1 is the game's frozen map). Change it later on "
                                             "the item")
    pick_weapon: StringProperty(default="", description="The skin card picked for the Import button")
    pick_paint: IntProperty(default=-1)
    viewmodel: BoolProperty(name="Viewmodel", default=False,
                            description="Import weapons in first person: held by the agent picked under Agents, "
                                        "with every first-person clip of the weapon as an action")
    replace: BoolProperty(name="Replace", default=False,
                          description="A finish clicked below goes on the selected weapon if it is of that type (it "
                                      "keeps its wear, pattern, stickers, charm, StatTrak and name tag), otherwise "
                                      "the weapon is imported")
    model: EnumProperty(name="Model", default='DEFAULT', items=[('DEFAULT', "Original", "The model the game uses for this finish (legacy finishes: the legacy model)"),
                 ('LEGACY', "Legacy", "Always the legacy (CS:GO) model"),
                 ('CS2', "CS2", "Always the CS2 model")])


class CS2STUDIO_BrowserItemsUI(PropertyGroup):
    """Right side: stickers and charms, and the placement section."""
    section: EnumProperty(name="Section", update=_section_update, items=[
        ('STICKERS', "Stickers", "Stickers", 'IMAGE_DATA', 0), ('CHARMS', "Charms", "Charms and sticker slabs", 'LINKED', 1),
        ('AGENTS', "Agents", "Agents: their arms, sleeves and skin hold the weapon in first person", 'USER', 2)])
    agent: StringProperty(default="", description="The agent (item id) for viewmodels")
    viewmodel_glove: PointerProperty(
        name="Gloves", type=bpy.types.Object, poll=lambda _self, o: bool(o.get("cs2_glove")) and not o.get("cs2_agent_part"),
        description="Gloves (imported here) the viewmodel arms wear; empty: the agent's own gloves")
    viewmodel_camera: BoolProperty(name="Camera", default=True,
                                   description="Add a camera placed like the game's first-person view")
    vm_command: StringProperty(name="Console",
                               description="CS2 console commands, e.g. viewmodel_fov 68; viewmodel_offset_x 2.5; "
                                           "viewmodel_offset_y 2; viewmodel_offset_z -2")
    group: StringProperty(default="", update=_reset_page)
    search: StringProperty(name="Search", update=_reset_page, options={'TEXTEDIT_UPDATE'},
                           description="Search by name; every word has to match")
    sort: _sort_prop()
    finish: EnumProperty(name="Finish", options={'ENUM_FLAG'}, update=_reset_page,
                         items=[(f[0], f[1], "Show %s stickers" % f[1], f[2], 1 << i) for i, f in enumerate(FINISHES)])
    page: IntProperty(default=0, min=0)
    per_page: IntProperty(name="Per Page", default=24, min=6, max=300, update=_reset_page)
    preview_scale: _scale_prop()
    charm_pattern: IntProperty(name="Pattern", default=0, min=0, max=100000,
                               description="Charm pattern (0-100000): on many charms it changes the colours")
    active: StringProperty(default="1", description="The placement slot: 1-5 or CHARM")


def _add_view_settings():
    """FOV and offsets for new viewmodels (the same limits as on a viewmodel)."""
    from . import viewmodel
    for name, prop in viewmodel.view_props().items():
        CS2STUDIO_BrowserItemsUI.__annotations__[name.replace("cs2studio_", "")] = prop
    CS2STUDIO_BrowserItemsUI.__annotations__["vm_left"] = BoolProperty(
        name="Left Hand", default=False, description="New viewmodels left-handed (cl_prefer_lefthanded 1)")


_add_view_settings()


# ====================================================================== weapon stickers / charms (placement)

def sticker_slots(weapon):
    """{layer number: slot node} of the stickers layered into the weapon's materials. Layers 1..N are the game's
    slots; an inspect link with custom placement can stack more stickers on a slot (layers 11, 21, ... for slot 1)
    and use retired slots (100 + game index)."""
    from . import weapon_layer
    out = {}
    for ms in weapon.material_slots:
        mat = ms.material
        node = weapon_layer.find_wrapper_node(mat)
        if node is None:
            continue
        for n in node.node_tree.nodes:
            if n.get("cs2_slot") and n.node_tree is not None:
                out[int(n["cs2_slot"])] = n
    return out


def weapon_charms(weapon):
    return [ch for ch in weapon.children if ch.type == 'ARMATURE' and ch.get("cs2_charm")]


def _charm_icon(context, arm):
    name = arm.get("cs2_charm_name", "")
    for c in _catalog(context)["charms"]:
        if c["name"] == name:
            return icon_id(c["icon"])
    return 0


def remove_charm(arm):
    from . import charms
    charms._STATE.pop(arm.name, None)
    objs = [arm] + list(arm.children_recursive)
    for key in ("cs2_liquid_center", "cs2_liquid_level"):
        o = bpy.data.objects.get(arm.get(key, "") or "")
        if o is not None and o not in objs:
            objs.append(o)
    for o in objs:
        data = o.data
        bpy.data.objects.remove(o)
        if data is not None and data.users == 0:
            if isinstance(data, bpy.types.Mesh):
                bpy.data.meshes.remove(data)
            elif isinstance(data, bpy.types.Armature):
                bpy.data.armatures.remove(data)


# ====================================================================== operators

def _view3d_override(context, active=None):
    """A context with a 3D view (the browser panels live in Text Editor sidebars): this screen's first."""
    wins = [context.window] + [w for w in context.window_manager.windows if w != context.window]
    for win in wins:
        if win is None:
            continue
        for area in win.screen.areas:
            if area.type == 'VIEW_3D':
                region = next((r for r in area.regions if r.type == 'WINDOW'), None)
                ov = {"window": win, "area": area, "region": region}
                if active is not None:
                    ov.update(active_object=active, object=active)
                return ov
    return {}


def studio_workspace():
    return next((ws for ws in bpy.data.workspaces if ws.get(WS_TAG) == WS_VERSION), None)


def _delete_workspace(ws):
    """Delete this workspace. A window in the override would make the operator take the one that window shows."""
    with bpy.context.temp_override(workspace=ws):
        if bpy.context.workspace == ws:
            ws.id_properties_clear()        # (Blender prints an error for a workspace with custom properties)
            bpy.ops.workspace.delete()


def _drop_old_workspaces(win):
    """Remove the CS2 Studio workspaces of older versions (one that another window shows only loses its tag)."""
    for ws in list(bpy.data.workspaces):
        if ws.get(WS_TAG) in (None, WS_VERSION):
            continue
        if any(w != win and w.workspace == ws for w in bpy.context.window_manager.windows):
            del ws[WS_TAG]
            ws.name = "CS2 Studio (old)"
        else:
            _delete_workspace(ws)


def _template(win):
    """The workspace template, laid out for this window's size and UI scale (see workspace_fit)."""
    from . import workspace_fit
    try:
        areas = win.screen.areas
        return workspace_fit.fitted(
            TEMPLATE, os.path.join(br._cache_dir(), "workspace.blend"), max(a.x + a.width for a in areas) + 2,
            max(a.y + a.height for a in areas) - min(a.y for a in areas), bpy.context.preferences.system.ui_scale)
    except Exception as e:
        print("CS2 Studio: workspace not fitted to the window:", e)
        return TEMPLATE


def _load_workspace(win):
    """Append the template workspace. bpy.ops.workspace.append_activate would reset the sidebars to the default width;
    appending through bpy.data.libraries keeps them. The role texts come along (loaded by name)."""
    path = _template(win)
    libs = set(bpy.data.libraries)
    have = {t.name for t in bpy.data.texts if t.get(TEXT_TAG) in ROLES}
    with bpy.data.libraries.load(path, link=False) as (src, dst):
        dst.workspaces = [WS_NAME]
        dst.texts = [n for n in ROLE_TEXT.values() if n in src.texts and n not in have]
    ws = dst.workspaces[0] if dst.workspaces else None
    if ws is not None:
        ws[WS_TAG] = WS_VERSION
        areas = [a for a in ws.screens[0].areas if a.type == 'TEXT_EDITOR']
        for a, role in zip(areas, AREA_ORDER):
            if role_of(a) != role:
                a.spaces.active.text = next((t for t in bpy.data.texts if t.get(TEXT_TAG) == role), None)
    for lib in [l for l in bpy.data.libraries if l not in libs]:       # nothing stays linked to it
        bpy.data.libraries.remove(lib)
    return ws


def _is_blank(area):
    """Blender doesn't draw a sidebar that is wider than its area; the text editor's own region then fills it."""
    ui = next((r for r in area.regions if r.type == 'UI'), None)
    main = next((r for r in area.regions if r.type == 'WINDOW'), None)
    return ui is not None and main is not None and area.spaces.active.show_region_ui and \
        ui.width + main.width > area.width + 16


def _refit(win):
    """Replace the window's CS2 Studio workspace by one laid out for its present size."""
    old = win.workspace
    ws = _load_workspace(win)
    if ws is None:
        return None
    for w in bpy.context.window_manager.windows:
        if w == win or w.workspace == old:
            w.workspace = ws
    _delete_workspace(old)
    win_ptr = win.as_pointer()
    bpy.app.timers.register(lambda: _show_tab(win_ptr, 0), first_interval=0.3)
    bpy.app.timers.register(_rename_workspace, first_interval=0.3)
    return ws


def _rename_workspace():
    """Once the workspace it replaces is gone, the new one gets its plain name."""
    ws = studio_workspace()
    if ws is not None and ws.name != WS_NAME and WS_NAME not in bpy.data.workspaces:
        ws.name = WS_NAME
    return None


_GUARD = {}            # window -> (how often its sidebars were found blank, the layout that was tried)


def _guard():
    """The window got narrower, the UI scale larger or the file comes from a bigger screen: the sidebars no longer
    fit. Opening them again is enough in most cases, otherwise the workspace is laid out anew."""
    try:
        for win in bpy.context.window_manager.windows:
            key = win.as_pointer()
            if win.workspace.get(WS_TAG) is None:
                _GUARD.pop(key, None)
                continue
            blank = [a for a in browser_areas(win.screen) if _is_blank(a)]
            if not blank:
                _GUARD.pop(key, None)
                continue
            n, tried = _GUARD.get(key, (0, None))
            size = (win.width, win.height, bpy.context.preferences.system.ui_scale)
            if n == 0:
                for a in blank:
                    a.spaces.active.show_region_ui = False
                    a.spaces.active.show_region_ui = True
            elif n >= 2 and tried != size and not len(getattr(win, "modal_operators", ())):
                tried = size
                _refit(win)
            _GUARD[key] = (n + 1, tried)
    except Exception as e:
        print("CS2 Studio: workspace check failed:", e)
    return 0.7


def _show_tab(win_ptr, tries, done=()):
    """Open the CS2 Studio tab in the browser sidebars (they also hold the Text Editor's own tab). A sidebar has no tabs
    before it is drawn, and a minimized window isn't: wait for it. Each sidebar is set once, then the tab is the user's."""
    win = next((w for w in bpy.context.window_manager.windows if w.as_pointer() == win_ptr), None)
    if win is None:
        return None
    done, waiting = set(done), False
    for a in browser_areas(win.screen):
        for r in a.regions:
            if r.type != 'UI' or r.as_pointer() in done:
                continue
            try:
                if r.active_panel_category != CATEGORY:
                    r.active_panel_category = CATEGORY
                done.add(r.as_pointer())
            except (TypeError, ValueError, AttributeError):
                waiting = True
            a.tag_redraw()
    if waiting:
        bpy.app.timers.register(lambda: _show_tab(win_ptr, tries + 1, done), first_interval=0.2 if tries < 10 else 1.0)
    return None


class CS2STUDIO_OT_open_studio(Operator):
    bl_idname = "cs2studio.open_studio"
    bl_label = "Open CS2 Studio"

    @classmethod
    def description(cls, context, props):
        if context.workspace == studio_workspace():
            return "Lay out the CS2 Studio workspace anew for this window"
        return ("Switch to the CS2 Studio workspace: skins on the left, the 3D view in the middle, stickers and charms "
                "on the right")

    def execute(self, context):
        try:
            br.load_index(context)
        except Exception as e:
            self.report({'ERROR'}, "Could not read the CS2 item list: %s" % e)
            return {'CANCELLED'}
        win = context.window
        ws = studio_workspace()
        if ws is not None and win.workspace == ws:
            ws = _refit(win)
        elif ws is None:
            if not os.path.isfile(TEMPLATE):
                self.report({'ERROR'}, "The workspace template is missing: %s" % TEMPLATE)
                return {'CANCELLED'}
            ws = _load_workspace(win)
        if ws is None:
            self.report({'ERROR'}, "Could not add the CS2 Studio workspace")
            return {'CANCELLED'}
        if win.workspace != ws:
            win.workspace = ws
        _drop_old_workspaces(win)
        win_ptr = win.as_pointer()
        bpy.app.timers.register(lambda: _show_tab(win_ptr, 0), first_interval=0.2)
        bpy.app.timers.register(_rename_workspace, first_interval=0.3)
        if selected_weapon(context) is not None:
            context.window_manager.cs2studio_browser.target = 'WEAPON'
        return {'FINISHED'}


def program_path(context):
    """The program's executable, or "" when it isn't known (the preference, filled in when the program connects)."""
    from . import bridge
    p = br.prefs(context)
    path = bpy.path.abspath(p.program_path) if p is not None and p.program_path else ""
    return path if bridge.program_file(path) else ""


class CS2STUDIO_OT_open_program(Operator):
    bl_idname = "cs2studio.open_program"
    bl_label = "Open CS2 Studio"
    bl_description = ("Start the CS2 Weapon Studio program (or bring it to the front). Without the program: the CS2 "
                      "Studio layout in Blender")

    def execute(self, context):
        import subprocess
        import sys
        from . import bridge
        if bridge.program_open():
            bridge.bring_to_front()
            self.report({'INFO'}, "CS2 Weapon Studio is open: it comes to the front")
            return {'FINISHED'}
        if bridge.boxed():
            self.report({'WARNING'}, "Blender from Flatpak can't start other programs: open CS2 Weapon Studio yourself, it "
                                     "connects by itself. Opened the Blender layout instead")
            return bpy.ops.cs2studio.open_studio()
        path = program_path(context)
        if not path:
            self.report({'WARNING'}, "The CS2 Weapon Studio program wasn't found: set its location in the add-on "
                                     "preferences (it is filled in when the program connects). Opened the Blender "
                                     "layout instead")
            return bpy.ops.cs2studio.open_studio()
        p = br.prefs(context)
        if p is not None and not p.program_link:
            p.program_link = True          # the program sends its items over the link
        try:
            if sys.platform == "win32":
                flags = subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP
                subprocess.Popen([path], cwd=os.path.dirname(path), close_fds=True, creationflags=flags)
            else:
                subprocess.Popen([path], cwd=os.path.dirname(path), close_fds=True, start_new_session=True)
        except OSError as e:
            self.report({'ERROR'}, "Could not start the program: %s" % e)
            return {'CANCELLED'}
        self.report({'INFO'}, "Starting CS2 Weapon Studio")
        return {'FINISHED'}


class CS2STUDIO_OT_browser_set(Operator):
    bl_idname = "cs2studio.browser_set"
    bl_label = "Show"
    bl_options = {'INTERNAL'}
    bl_description = "Show only these in the list"

    which: StringProperty()
    value: StringProperty()
    side: StringProperty(default="SKINS")

    def execute(self, context):
        ui = state(context, self.side)
        if self.which == "category":
            ui.category, ui.weapon = self.value, ""
        else:
            setattr(ui, self.which, self.value)
        ui.page = 0
        return {'FINISHED'}


class CS2STUDIO_OT_browser_page(Operator):
    bl_idname = "cs2studio.browser_page"
    bl_label = "Page"
    bl_options = {'INTERNAL'}

    delta: IntProperty(default=1)
    side: StringProperty(default="SKINS")

    def execute(self, context):
        ui = state(context, self.side)
        n = len(items(context, self.side))
        last = max(0, (n - 1) // ui.per_page)
        ui.page = min(max(ui.page + self.delta, 0), last)
        return {'FINISHED'}


class CS2STUDIO_OT_browser_wear(Operator):
    bl_idname = "cs2studio.browser_wear"
    bl_label = "Wear"
    bl_options = {'INTERNAL'}

    value: FloatProperty()

    @classmethod
    def description(cls, context, props):
        return "Wear %.2f for weapons imported from the cards below" % props.value

    def execute(self, context):
        context.window_manager.cs2studio_ui.wear = self.value
        return {'FINISHED'}


class CS2STUDIO_OT_browser_filter(Operator):
    bl_idname = "cs2studio.browser_filter"
    bl_label = "Filter"
    bl_options = {'INTERNAL'}

    prop: StringProperty()
    value: StringProperty()
    side: StringProperty(default="SKINS")

    @classmethod
    def description(cls, context, props):
        if not props.value:
            return "Show all"
        return "Show only these (click more to add them, click again to remove)"

    def execute(self, context):
        ui = state(context, self.side)
        cur = set(getattr(ui, self.prop))
        if not self.value:
            cur = set()
        elif self.value in cur:
            cur.discard(self.value)
        else:
            cur.add(self.value)
        setattr(ui, self.prop, cur)
        ui.page = 0
        return {'FINISHED'}


def _filter_row(layout, ui, prop, entries, side):
    """All | one toggle button per rarity / finish: a click adds or removes it, All clears the filter."""
    cur = set(getattr(ui, prop))
    # two rows of four, so the names stay readable in a narrow column
    buttons = [("", "All", 'NONE')] + list(entries)
    col = layout.column(align=True)
    grid = col.grid_flow(row_major=True, columns=(len(buttons) + 1) // 2, even_columns=True, align=True)
    for ident, label, icon in buttons:
        kw = {"icon": icon} if isinstance(icon, str) else {"icon_value": icon}
        op = grid.operator(CS2STUDIO_OT_browser_filter.bl_idname, text=label,
                           depress=(ident in cur) if ident else not cur, **kw)
        op.prop, op.value, op.side = prop, ident, side


class CS2STUDIO_OT_weapon_wear(Operator):
    bl_idname = "cs2studio.weapon_wear"
    bl_label = "Wear"
    bl_options = {'REGISTER', 'UNDO', 'INTERNAL'}

    value: FloatProperty()

    @classmethod
    def description(cls, context, props):
        return "Set the selected weapon's wear to %.2f (kept inside the skin's float cap while locked)" % props.value

    def execute(self, context):
        weapon = selected_weapon(context)
        if weapon is None or not (weapon.get("cs2_skin_compmat") or weapon.get("cs2_glove")):
            return {'CANCELLED'}
        weapon.cs2studio_wear = self.value
        return {'FINISHED'}


def _defindex(data, key):
    for did, cls_name in (data.get("weapons") or {}).items():
        if wl.key_for_classname(cls_name) == key:
            return int(did)
    return None


class CS2STUDIO_OT_browser_pick(Operator):
    bl_idname = "cs2studio.browser_pick"
    bl_label = "Pick Skin"
    bl_options = {'INTERNAL'}
    bl_description = "Pick this skin; the Import button above brings it in"

    weapon: StringProperty()
    paint: IntProperty()

    def execute(self, context):
        ui = context.window_manager.cs2studio_ui
        ui.pick_weapon, ui.pick_paint = self.weapon, self.paint
        _clamp_new_imports(ui, context)
        _redraw()
        return {'FINISHED'}


def _clamp_new_imports(ui, context):
    """New Imports: the wear stays inside the picked card's float cap while the cap is locked."""
    if ui.pick_weapon:
        from . import inspect_import
        inspect_import.clamp_to_cap(ui, "wear", context, ui.pick_weapon, ui.pick_paint, ui.float_unlocked)


def picked_skin(context):
    """The catalog entry of the picked skin card, or None."""
    ui = context.window_manager.cs2studio_ui
    if not ui.pick_weapon:
        return None
    try:
        skins = _catalog(context)["skins"]
    except Exception:
        return None
    return next((s for s in skins if s["key"] == ui.pick_weapon and s["pid"] == ui.pick_paint), None)


class CS2STUDIO_OT_browser_skin(Operator):
    bl_idname = "cs2studio.browser_skin"
    bl_label = "Import Skin"
    bl_options = {'REGISTER', 'UNDO'}

    weapon: StringProperty()
    paint: IntProperty()
    wear_in_viewmodel: BoolProperty(default=False, options={'SKIP_SAVE'})

    @classmethod
    def description(cls, context, props):
        from . import replace
        weapon = selected_weapon(context)
        if context.window_manager.cs2studio_ui.replace and replace.fits(weapon, props.weapon):
            return "Put this finish on %s" % weapon.name
        if props.wear_in_viewmodel:
            return "Import these gloves and put them on the selected viewmodel"
        if props.weapon.startswith("glove:"):
            return "Import these gloves with their armature (wear from New Imports)"
        if props.weapon.startswith(("trophy:", "coin:", "pet:")):
            return "Import this at the 3D cursor"
        return "Import the %s with this finish (wear, pattern, StatTrak and name tag from the options above)" % (
            wl.display(props.weapon) if props.weapon in wl.WEAPONS else "weapon")

    def execute(self, context):
        from . import inspect_import, replace, viewmodel
        ui = context.window_manager.cs2studio_ui
        data = br.load_index(context)
        weapon, warn = selected_weapon(context), False
        rig = viewmodel.rig_of(context.active_object) if self.wear_in_viewmodel else None
        if self.weapon.startswith("pet:"):
            did = next((int(k) for k, p in (data.get("pets") or {}).items() if p["key"] == self.weapon), None)
        else:
            did = int(self.weapon.split(":")[1]) if ":" in self.weapon else _defindex(data, self.weapon)
        if did is None:
            self.report({'WARNING'}, "This weapon is not in the CS2 item list")
            return {'CANCELLED'}
        item = {"defindex": did, "paintindex": self.paint, "paintwear": ui.wear, "paintseed": ui.seed,
                "stickers": [], "keychains": [], "quality": 9 if ui.stattrak else 4,
                "killeaterscoretype": 0 if ui.stattrak else None, "killeatervalue": ui.kills if ui.stattrak else None,
                "customname": ui.nametag_text if ui.nametag else "", "stattrak": ui.stattrak,
                "kills": ui.kills if ui.stattrak else 0}
        if self.weapon == wl.BACKING:
            item["stickers"] = [{"slot": 0, "sticker_id": wl.BACKING_STICKER, "wear": 0.0, "offset_x": 0.0, "offset_y": 0.0, "rotation": 0.0}]
        try:
            with context.temp_override(**_view3d_override(context)):
                if ui.replace and replace.fits(weapon, self.weapon):
                    msg = replace.replace(bpy.context, weapon, self.paint, ui.wear, ui.seed, ui.model)
                else:
                    vm = ui.viewmodel and ":" not in self.weapon
                    obj, msg, warn = inspect_import.import_item(bpy.context, item, stickers=bool(item["stickers"]),
                                                                armature=ui.armature or vm, charms=False,
                                                                model=ui.model, glove_res=int(ui.glove_res))
                    if vm and obj is not None and obj.get("cs2_weapon"):
                        viewmodel.build_for(bpy.context, obj)
                        msg += ", in first person"
                    if rig is not None and obj is not None and obj.get("cs2_glove"):
                        context.window_manager.cs2studio_ui_items.viewmodel_glove = obj
                        game = cd.Game.open(br.cs2_root(context))
                        viewmodel.rebuild(bpy.context, game, rig, glove=obj)
                        msg += ", worn by the viewmodel"
        except inspect_import.ImportProblem as e:
            self.report({'WARNING'}, str(e))
            return {'CANCELLED'}
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Import failed: %s" % e)
            return {'CANCELLED'}
        context.window_manager.cs2studio_browser.target = 'WEAPON'
        self.report({'WARNING'} if warn else {'INFO'}, msg)
        return {'FINISHED'}


SLAB_SUFFIX = "kc_sticker_display_case.vmdl"


def _is_slab(arm):
    return arm is not None and str(arm.get("cs2_charm", "")).endswith(SLAB_SUFFIX)


def _hang(context, kc, sticker, pattern):
    """Hang charm `kc` on the selected weapon in place of its charm (or put it at the 3D cursor without a weapon).
    sticker: the slab's sticker entry or None. Returns the weapon (or None)."""
    from . import charms
    weapon = selected_weapon(context)
    offset = None
    if weapon is not None and not charms.takes_charm(weapon):
        raise ValueError("Charms only hang on guns")
    if weapon is not None:
        for old in weapon_charms(weapon):
            offset = tuple(old.location) if offset is None else offset
            remove_charm(old)
    with context.temp_override(**_view3d_override(context)):
        arm = charms.import_charm(bpy.context, cd.Game.open(br.cs2_root(context)), weapon, kc,
                                  pattern=pattern, sticker=sticker, physics=weapon is not None,
                                  location=None if weapon is not None else context.scene.cursor.location)
    if offset is not None:
        arm.location = offset
    return weapon


class CS2STUDIO_OT_browser_sticker(Operator):
    bl_idname = "cs2studio.browser_sticker"
    bl_label = "Apply Sticker"
    bl_options = {'REGISTER', 'UNDO'}

    sticker: IntProperty()

    @classmethod
    def description(cls, context, props):
        from . import combo
        if combo.on(context):
            return "Put this sticker into the combo's active slot"
        if context.window_manager.cs2studio_ui_items.active == "CHARM":
            return "Put this sticker in the selected weapon's sticker slab"
        return "Put this sticker into the selected weapon's active sticker slot"

    def execute(self, context):
        st = context.window_manager.cs2studio_browser
        ui = context.window_manager.cs2studio_ui_items
        from . import combo
        if combo.on(context):
            st.selected = self.sticker
            if not combo.take_sticker(context, self.sticker):
                self.report({'WARNING'}, "Pick a gun in the Weapon step first (knives take no stickers)")
                return {'CANCELLED'}
            return {'FINISHED'}
        st.selected = self.sticker
        if ui.active == "CHARM":
            return self._slab(context, ui)
        # the browser puts stickers on the selected weapon
        st.target = 'WEAPON'
        st.wear = 0.0              # new stickers come unscraped: the Scrape slider under the slots changes it
        weapon = selected_weapon(context)
        if weapon is None or weapon.get("cs2_weapon") not in wstk.WEAPONS:
            self.report({'WARNING'}, "Select a gun in the scene first" if weapon is None else
                        "Stickers only go on guns")
            return {'CANCELLED'}
        node = sticker_slots(weapon).get(int(ui.active)) if ui.active.isdigit() else None
        if node is not None:
            return self._replace(context, weapon, int(ui.active), node)
        st.weapon = weapon["cs2_weapon"]
        st.model = 'LEGACY' if weapon.get("cs2_legacy_model") else 'HD'
        slot = ui.active if ui.active.isdigit() else "1"
        try:
            st.slot = slot
        except TypeError:
            self.report({'WARNING'}, "The %s has no sticker slot %s" % (wl.display(st.weapon), slot))
            return {'CANCELLED'}
        with context.temp_override(**_view3d_override(context, weapon)):
            result = bpy.ops.cs2studio.import_sticker(sticker_id=self.sticker)
        return result

    def _replace(self, context, weapon, layer, node):
        """The active tile already holds a sticker: swap it, keeping the layer's place, size, rotation and wear
        (so stickers from an inspect link with custom placement stay where they are)."""
        from . import weapon_layer
        st = context.window_manager.cs2studio_browser
        sticker = br.sticker_by_id(self.sticker)
        if sticker is None:
            return {'CANCELLED'}
        place = {"x": node.inputs["Slot X"].default_value, "y": node.inputs["Slot Y"].default_value,
                 "scale": node.inputs["Slot Scale"].default_value,
                 "rotation": node.inputs["Rotation"].default_value}
        wear = node.inputs["Wear"].default_value
        base = layer - 100 if layer > 100 else (layer - 1) % 10 + 1
        try:
            with context.temp_override(**_view3d_override(context, weapon)):
                weapon_layer.place_sticker(bpy.context, weapon, weapon["cs2_weapon"], layer, place,
                                           br.sticker_uv_name(st, weapon), sticker, st, wear=wear,
                                           legacy=bool(weapon.get("cs2_legacy_model")),
                                           slot_label="Slot %d" % base if layer < 100 else None)
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Sticker failed: %s" % e)
            return {'CANCELLED'}
        self.report({'INFO'}, "%s on %s" % (sticker[1], weapon.name))
        return {'FINISHED'}

    def _slab(self, context, ui):
        """The Charm tile is active: the sticker goes into the weapon's sticker slab (hung anew with it)."""
        weapon = selected_weapon(context)
        arm = next(iter(weapon_charms(weapon)), None) if weapon is not None else None
        if not _is_slab(arm):
            self.report({'WARNING'}, "Hang a sticker slab on the weapon first (Charms > Sticker Slab)")
            return {'CANCELLED'}
        keychains = br.load_index(context).get("keychains") or {}
        slabs = [kc for kc in keychains.values() if kc[1].endswith(SLAB_SUFFIX)]
        kc = next((kc for kc in slabs if kc[0] == arm.get("cs2_charm_name")), slabs[0] if slabs else None)
        sticker = br.sticker_by_id(self.sticker)
        if kc is None or sticker is None:
            return {'CANCELLED'}
        try:
            _hang(context, kc, sticker, int(arm.get("cs2_charm_pattern", 0)))
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Sticker slab failed: %s" % e)
            return {'CANCELLED'}
        self.report({'INFO'}, "%s in the sticker slab" % sticker[1])
        return {'FINISHED'}


class CS2STUDIO_OT_browser_charm(Operator):
    bl_idname = "cs2studio.browser_charm"
    bl_label = "Apply Charm"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = ("Hang this charm on the selected weapon, replacing its charm (or place it at the 3D cursor). "
                      "After a sticker slab, the sticker list opens: the sticker clicked there goes into the slab")

    charm: StringProperty()

    def execute(self, context):
        ui = context.window_manager.cs2studio_ui_items
        kc = (br.load_index(context).get("keychains") or {}).get(self.charm)
        if kc is None:
            return {'CANCELLED'}
        from . import combo
        if combo.on(context):
            if not combo.take_charm(context, self.charm):
                self.report({'WARNING'}, "Pick a gun in the Weapon step first (knives take no charm)")
                return {'CANCELLED'}
            if kc[1].endswith(SLAB_SUFFIX):
                ui.section = 'STICKERS'
            return {'FINISHED'}
        slab = kc[1].endswith(SLAB_SUFFIX)
        sticker = br.sticker_by_id(context.window_manager.cs2studio_browser.selected) if slab else None
        try:
            weapon = _hang(context, kc, sticker, ui.charm_pattern)
        except ValueError as e:
            self.report({'WARNING'}, str(e))
            return {'CANCELLED'}
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Charm import failed: %s" % e)
            return {'CANCELLED'}
        if weapon is not None:
            ui.active = "CHARM"
            if slab:
                ui.section = 'STICKERS'
        self.report({'INFO'}, "%s %s" % (kc[0], "hung on " + weapon.name if weapon is not None else "placed"))
        return {'FINISHED'}


def _viewmodel_call(op, context, fn):
    """Run a viewmodel change in the 3D view, reporting problems instead of raising."""
    try:
        with context.temp_override(**_view3d_override(context)):
            return fn(bpy.context)
    except Exception as e:
        import traceback
        traceback.print_exc()
        op.report({'ERROR'}, "Viewmodel failed: %s" % e)
        return None


class CS2STUDIO_OT_browser_agent(Operator):
    bl_idname = "cs2studio.browser_agent"
    bl_label = "Pick Agent"
    bl_options = {'INTERNAL'}
    bl_description = ("Pick this agent: Change Agent above puts it on the selected viewmodel, and new viewmodels "
                      "get it")

    agent: StringProperty()

    def execute(self, context):
        context.window_manager.cs2studio_ui_items.agent = self.agent
        _redraw()
        return {'FINISHED'}


class CS2STUDIO_OT_viewmodel_agent(Operator):
    bl_idname = "cs2studio.viewmodel_agent"
    bl_label = "Change Agent"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Give the selected viewmodel the agent picked below: their arms, sleeves and skin"

    def execute(self, context):
        from . import viewmodel
        rig = viewmodel.rig_of(context.active_object)
        if rig is None:
            return {'CANCELLED'}
        data = br.load_index(context)
        path = viewmodel.agent_path(context, data)
        game = cd.Game.open(br.cs2_root(context))
        if _viewmodel_call(self, context, lambda c: viewmodel.rebuild(c, game, rig, path)) is None:
            return {'CANCELLED'}
        return {'FINISHED'}


class CS2STUDIO_OT_viewmodel_add(Operator):
    bl_idname = "cs2studio.viewmodel_add"
    bl_label = "Add Arms"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = ("Put the selected weapon in first person: the picked agent's arms hold it, with every "
                      "first-person clip as an action (the weapon needs its armature)")

    @classmethod
    def poll(cls, context):
        from . import importer, viewmodel
        weapon = selected_weapon(context)
        return (weapon is not None and weapon.get("cs2_weapon") in wl.WEAPONS
                and importer.armature_of(weapon) is not None and viewmodel.rig_of(weapon) is None)

    def execute(self, context):
        from . import viewmodel
        weapon = selected_weapon(context)
        if _viewmodel_call(self, context, lambda c: viewmodel.build_for(c, weapon)) is None:
            return {'CANCELLED'}
        return {'FINISHED'}


class CS2STUDIO_OT_viewmodel_gloves(Operator):
    bl_idname = "cs2studio.viewmodel_gloves"
    bl_label = "Wear Gloves"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Put the gloves chosen here on the selected viewmodel (empty: the agent's own gloves)"

    def execute(self, context):
        from . import viewmodel
        rig = viewmodel.rig_of(context.active_object)
        if rig is None:
            return {'CANCELLED'}
        glove = context.window_manager.cs2studio_ui_items.viewmodel_glove
        game = cd.Game.open(br.cs2_root(context))
        if _viewmodel_call(self, context, lambda c: viewmodel.rebuild(c, game, rig, glove=glove)) is None:
            return {'CANCELLED'}
        return {'FINISHED'}


class CS2STUDIO_OT_viewmodel_console(Operator):
    bl_idname = "cs2studio.viewmodel_console"
    bl_label = "Apply"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = ("Use the viewmodel_fov, viewmodel_offset and hand (cl_prefer_lefthanded, switchhands) "
                      "commands of the console text: for the selected viewmodel and for new ones")

    def execute(self, context):
        from . import viewmodel
        values, clamped, unknown = viewmodel.apply_console(context, context.window_manager.cs2studio_ui_items.vm_command)
        if not values:
            self.report({'WARNING'}, "No viewmodel_fov, viewmodel_offset or hand commands found")
            return {'CANCELLED'}
        notes = []
        if clamped:
            notes.append("kept in the game's limits: " + ", ".join(clamped))
        if unknown:
            notes.append("not used: " + ", ".join(unknown))
        msg = "; ".join(("%s hand" % v) if k == "hand" else ("%s %g" % (k, v)) for k, v in values.items())
        self.report({'WARNING'} if notes else {'INFO'}, msg + ("  (" + "; ".join(notes) + ")" if notes else ""))
        return {'FINISHED'}


class CS2STUDIO_OT_viewmodel_remove(Operator):
    bl_idname = "cs2studio.viewmodel_remove"
    bl_label = "Remove Arms"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Delete the viewmodel's rig, arms, camera and clips; the weapon and gloves stay"

    def execute(self, context):
        from . import viewmodel
        rig = viewmodel.rig_of(context.active_object)
        if rig is None:
            return {'CANCELLED'}
        weapon = viewmodel.weapon_of(rig)
        viewmodel.remove(rig)
        if weapon is not None:
            context.view_layer.objects.active = weapon
            weapon.select_set(True)
        return {'FINISHED'}


class CS2STUDIO_OT_placement_slot(Operator):
    bl_idname = "cs2studio.placement_slot"
    bl_label = "Placement Slot"
    bl_options = {'INTERNAL'}
    bl_description = ("Pick this slot: the next sticker (or charm) clicked in the list below goes here, and its "
                      "scrape (or the charm's pattern) shows under the slots")

    slot: StringProperty()

    def execute(self, context):
        ui = context.window_manager.cs2studio_ui_items
        ui.active = self.slot
        if self.slot == "CHARM":
            ui.section = 'CHARMS'
        else:
            ui.section = 'STICKERS'
            context.window_manager.cs2studio_browser.target = 'WEAPON'
        return {'FINISHED'}


class CS2STUDIO_OT_placement_remove(Operator):
    bl_idname = "cs2studio.placement_remove"
    bl_label = "Remove"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Remove the sticker or charm in this slot from the weapon"

    def execute(self, context):
        from . import weapon_layer
        ui = context.window_manager.cs2studio_ui_items
        weapon = selected_weapon(context)
        if weapon is None:
            return {'CANCELLED'}
        if ui.active == "CHARM":
            for arm in weapon_charms(weapon):
                remove_charm(arm)
        else:
            from . import own
            own.make_own(weapon)
            node = sticker_slots(weapon).get(int(ui.active)) if ui.active.isdigit() else None
            if node is None:
                return {'CANCELLED'}
            wg = node.id_data
            group = node.node_tree
            wg.nodes.remove(node)
            if group is not None and group.users == 0:
                bpy.data.node_groups.remove(group)
            weapon_layer.relink(wg)
        return {'FINISHED'}


# ====================================================================== panels (sidebars of the browser areas)

def _top_bar(layout, context, side):
    ui = state(context, side)
    row = layout.row(align=False)
    if side == "SKINS":
        combo = context.window_manager.cs2studio_combo
        from . import viewmodel
        building = viewmodel.BUILD_HERE and combo.active
        row.label(text="Viewmodel" if building else "Skins", icon='USER' if building else 'ASSET_MANAGER')
        if viewmodel.BUILD_HERE:
            row.prop(combo, "active", toggle=True, icon='OUTLINER_OB_ARMATURE')
    else:
        sub = row.row(align=True)
        from . import viewmodel
        for part in ('STICKERS', 'CHARMS') + (('AGENTS',) if viewmodel.BUILD_HERE else ()):
            sub.prop_enum(ui, "section", part)
        row.prop(context.window_manager, "cs2studio_perfect_world", text="", toggle=True, icon='WORLD')
    sub = row.row(align=True)
    sub.prop(ui, "search", text="", icon='VIEWZOOM')
    sub = row.row(align=True)
    sub.ui_units_x = 5
    sub.prop(ui, "sort", text="", icon='SORTALPHA')
    sub = row.row(align=True)
    sub.ui_units_x = 6
    sub.prop(ui, "preview_scale", slider=True)
    row.operator("cs2studio.load_index", text="", icon='FILE_REFRESH').rebuild = True


def _pager(layout, ui, n, side):
    pages = max(1, (n + ui.per_page - 1) // ui.per_page)
    page = min(ui.page, pages - 1)
    row = layout.row(align=True)
    row.label(text="%d item%s" % (n, "" if n == 1 else "s"))
    sub = row.row(align=True)
    sub.alignment = 'RIGHT'
    op = sub.operator(CS2STUDIO_OT_browser_page.bl_idname, text="", icon='TRIA_LEFT')
    op.delta, op.side = -1, side
    sub.label(text="Page %d / %d" % (page + 1, pages))
    op = sub.operator(CS2STUDIO_OT_browser_page.bl_idname, text="", icon='TRIA_RIGHT')
    op.delta, op.side = 1, side
    return page


def _grid(context, layout, ui, entries, page, draw_card, width):
    scale = context.preferences.system.ui_scale
    cell_w = ui.preview_scale * 20 * scale + 22 * scale
    cols = max(1, int(width / cell_w))
    grid = layout.grid_flow(row_major=True, columns=cols, even_columns=True, even_rows=True, align=False)
    for e in entries[page * ui.per_page:(page + 1) * ui.per_page]:
        card = grid.box()
        col = card.column(align=True)
        iid = icon_id(e["icon"])
        if iid:
            col.template_icon(icon_value=iid, scale=ui.preview_scale)
        else:
            sub = col.column()
            sub.scale_y = ui.preview_scale * 0.5
            sub.label(text="", icon='TIME')
        draw_card(col, e)


def _rail_button(col, text, depress, which, value, side, icon='NONE'):
    op = col.operator(CS2STUDIO_OT_browser_set.bl_idname, text=text, icon=icon, depress=depress)
    op.which, op.value, op.side = which, value, side


class _BrowserPanel:
    bl_space_type = 'TEXT_EDITOR'
    bl_region_type = 'UI'
    bl_category = CATEGORY
    bl_options = {'HIDE_HEADER'}
    ROLE = None

    @classmethod
    def poll(cls, context):
        return cls.ROLE in roles(context)


def _entries(layout, context, side):
    try:
        return items(context, side)
    except Exception as e:
        layout.label(text="Could not read the item list: %s" % e, icon='ERROR')
        return None


# ---------------------------------------------------------------- skins: bar (top), rail (left), grid

def _wear_row(layout, owner, prop, current, op_id, seed_owner, seed_prop, lock=None,
              lock_prop="cs2studio_float_unlocked"):
    """Wear slider | FN MW FT WW BS | Pattern, in fixed shares of the row so the labels stay readable when the
    column is narrow."""
    split = layout.split(factor=0.42, align=True)
    row = split.row(align=True)
    row.prop(owner, prop, slider=True)
    if lock is not None:
        row.prop(lock, lock_prop, text="", icon='UNLOCKED' if getattr(lock, lock_prop) else 'LOCKED')
    if seed_owner is None:
        _wear_buttons(split.row(align=True), current, op_id)
        return
    split = split.split(factor=0.58, align=True)
    _wear_buttons(split.row(align=True), current, op_id)
    split.prop(seed_owner, seed_prop)


def _wear_buttons(row, current, op_id):
    sub = row.row(align=True)
    for short, val in WEARS:
        sub.operator(op_id, text=short, depress=abs(current - val) < 1e-4).value = val


class CS2STUDIO_PT_skins_bar(_BrowserPanel, Panel):
    bl_label = "Skins"
    ROLE = "SKINS_BAR"

    def draw(self, context):
        layout = self.layout
        ui = context.window_manager.cs2studio_ui
        _top_bar(layout, context, "SKINS")
        from . import combo
        if combo.on(context):
            combo.draw_bar(layout, context)
            if combo.state(context).step in ('GLOVES', 'WEAPON'):
                _filter_row(layout, ui, "rarity", [(r[0], r[1], rarity_icon(context, r[0])) for r in RARITIES],
                            "SKINS")
            return
        self._selected(context, layout.box())
        self._picked(context, layout.box())
        # settings for weapons imported from the cards
        box = layout.box()
        row = box.row(align=True)
        row.label(text="New Imports", icon='IMPORT')
        sub = row.row(align=True)
        sub.prop(ui, "stattrak", toggle=True)
        sub2 = sub.row(align=True)
        sub2.enabled = ui.stattrak
        sub2.prop(ui, "kills", text="")
        sub = row.row(align=True)
        sub.prop(ui, "nametag", toggle=True)
        sub2 = sub.row(align=True)
        sub2.enabled = ui.nametag
        sub2.prop(ui, "nametag_text", text="")
        row.prop(ui, "armature", text="", toggle=True, icon='OUTLINER_OB_ARMATURE')
        row = box.row(align=True)
        # gloves have one model each: the row offers their bake resolution instead
        glove = ui.category == 'GLOVES' or ui.weapon.startswith("glove:")
        row.label(text="Resolution" if glove else "Model")
        row.prop(ui, "glove_res" if glove else "model", expand=True)
        row.separator()
        row.prop(context.window_manager, "cs2studio_perfect_world", toggle=True, icon='WORLD')
        from . import viewmodel
        if not glove and viewmodel.BUILD_HERE:
            row.prop(ui, "viewmodel", toggle=True, icon='USER')
        _wear_row(box, ui, "wear", ui.wear, CS2STUDIO_OT_browser_wear.bl_idname, ui, "seed", lock=ui,
                  lock_prop="float_unlocked")
        from . import look, weather
        weather.draw_import(box, ui)
        look.draw(layout, context)
        _filter_row(layout, ui, "rarity", [(r[0], r[1], rarity_icon(context, r[0])) for r in RARITIES], "SKINS")
        entries = _entries(layout, context, "SKINS")
        if entries is not None:
            _pager(layout, ui, len(entries), "SKINS")

    def _picked(self, context, box):
        """The picked skin card and the button that imports it (or puts it on the selected weapon)."""
        from . import replace, viewmodel
        ui = context.window_manager.cs2studio_ui
        e = picked_skin(context)
        row = box.row(align=True)
        if e is None:
            row.enabled = False
            row.label(text="No skin picked", icon='RESTRICT_SELECT_OFF')
            row.operator(CS2STUDIO_OT_browser_skin.bl_idname, text="Import", icon='IMPORT')
            return
        icon = {"icon_value": rarity_icon(context, e["rarity"])} if e["rarity"] else {"icon": 'BLANK1'}
        row.label(text="%s | %s" % (e["weapon"], e["name"]), **icon)
        buttons = row.row(align=True)
        buttons.scale_x = 1.3
        weapon = selected_weapon(context)
        glove = e["key"].startswith("glove:")
        if ui.replace and replace.fits(weapon, e["key"]):
            text = "Apply to %s" % weapon.name
        else:
            text = "Import"
        op = buttons.operator(CS2STUDIO_OT_browser_skin.bl_idname, text=text, icon='IMPORT')
        op.weapon, op.paint = e["key"], e["pid"]
        if glove and viewmodel.rig_of(context.active_object) is not None:
            op = buttons.operator(CS2STUDIO_OT_browser_skin.bl_idname, text="Wear in Viewmodel", icon='VIEW_PAN')
            op.weapon, op.paint, op.wear_in_viewmodel = e["key"], e["pid"], True

    def _selected(self, context, box):
        """The weapon selected in the scene, changed live: name, StatTrak and name tag, wear and pattern. Always three
        rows, so the bar keeps its height."""
        from . import gloves, weapon_ui
        ui = context.window_manager.cs2studio_ui
        weapon = selected_weapon(context)
        glove = weapon is not None and bool(weapon.get("cs2_glove"))
        has_skin = weapon is not None and (bool(weapon.get("cs2_skin_compmat")) or glove)
        row = box.row(align=True)
        row.label(text=weapon.name if weapon is not None else "Selected Weapon", icon='OBJECT_DATA')
        if has_skin:
            sub = row.row(align=True)
            sub.ui_units_x = 6
            sub.enabled = weapon.cs2studio_perfect_world or weapon_has_pw(context, weapon)
            sub.prop(weapon, "cs2studio_perfect_world", toggle=True, icon='WORLD')
        sub = row.row(align=True)
        sub.ui_units_x = 4.5
        sub.prop(ui, "replace", toggle=True, icon='UV_SYNC_SELECT')
        row = box.row(align=True)
        if glove:
            row.label(text="Baking..." if gloves.baking(weapon) else "Resolution")
            row.prop(weapon, "cs2studio_glove_res", expand=True)
        else:
            weapon_ui.module_fields(row, weapon if weapon is None or weapon.get("cs2_weapon") else None, ui)
        from . import weather
        if not has_skin:
            row = box.row(align=True)
            from . import utility
            if weapon is not None and weapon.get("cs2_weapon") in ("c4", "molotov"):
                utility.draw(row, weapon)
            else:
                row.enabled = False
                row.label(text="no weapon selected" if weapon is None else "no skin")
        else:
            # classic glove finishes have no pattern; the newer ones place their layers by it. Wear and pattern bake
            # the finish again after the value stops changing
            seeded = not glove or bool(weapon.get("cs2_glove_seeded"))
            wear, seed = (("cs2studio_glove_wear", "cs2studio_glove_seed") if glove
                          else ("cs2studio_wear", "cs2studio_seed"))
            _wear_row(box, weapon, wear, weapon.cs2studio_wear, CS2STUDIO_OT_weapon_wear.bl_idname,
                      weapon if seeded else None, seed if seeded else None, lock=weapon)
        weather.draw_row(box, weapon)          # after the wear, as in New Imports


class CS2STUDIO_PT_skins_rail(_BrowserPanel, Panel):
    bl_label = "Weapons"
    ROLE = "SKINS_RAIL"

    def draw(self, context):
        layout = self.layout
        ui = context.window_manager.cs2studio_ui
        from . import combo
        if combo.on(context):
            combo.draw_rail(layout, context)
            return
        col = layout.column(align=True)
        col.scale_y = 1.15
        _rail_button(col, "All Weapons", ui.category == 'ALL' and not ui.weapon, "category", "ALL", "SKINS",
                     'ASSET_MANAGER')
        for ident, name, _d in wl.CATEGORIES:
            _rail_button(col, name, ui.category == ident and not ui.weapon, "category", ident, "SKINS",
                         CATEGORY_ICON.get(ident, 'DOT'))
            if ui.category == ident:
                data = br.load_index(context)
                from . import coin_list, pets, trophy_list
                trophies, coins, birds = data.get("trophies") or {}, data.get("coins") or {}, data.get("pets") or {}
                kept = [("%s/%s" % (pets.SHELF, k), title) for k, title in pets.BREEDS] * bool(birds) + [(wl.TROPHIES, "Tournament Trophies")] * bool(trophies) \
                    + list(coin_list.SHELVES) * bool(coins)

                def button(title, value, depth):
                    row = col.row(align=True)
                    row.separator(factor=2.0 * depth)
                    _rail_button(row, title, ui.weapon == value, "weapon", value, "SKINS")

                def entry(k, title, depth):
                    button(title, k, depth)
                    if ui.weapon.split("/")[0] == k and any(k == e for e, _t in kept):
                        for part, event in trophy_list.events(trophies) if k == wl.TROPHIES else coin_list.groups(coins, k):
                            button(event, part, depth + 1)
                entries = wl.shelves(ident, kept)
                # Misc has too many things for one list: they stand in groups that open
                for key, title in wl.SETS if ident == 'MISC' else ():
                    inside = [e for e in entries if wl.set_of(e[0]) == key]
                    if not inside:
                        continue
                    button(title, wl.SET + key, 1)
                    if ui.weapon == wl.SET + key or any(ui.weapon == k or ui.weapon.startswith(k + "/") for k, _t in inside):
                        for k, name_ in inside:
                            entry(k, name_, 2)
                for k, title in entries if ident != 'MISC' else ():
                    entry(k, title, 1)
        _rail_button(col, "Gloves", ui.category == 'GLOVES' and not ui.weapon, "category", "GLOVES", "SKINS",
                     'VIEW_PAN')
        if ui.category == 'GLOVES':
            gl = br.load_index(context).get("gloves") or {}
            for did, info in sorted(gl.items(), key=lambda kv: kv[1][1]):
                row = col.row(align=True)
                row.separator(factor=2.0)
                _rail_button(row, info[1], ui.weapon == "glove:" + did, "weapon", "glove:" + did, "SKINS")
        layout.separator(factor=2.0)
        box = layout.box()
        box.label(text="Inspect Link", icon='LINKED')
        st = context.window_manager.cs2studio_weapons
        box.prop(st, "link", text="")
        row = box.row(align=True)
        row.prop(st, "link_stickers", toggle=True)
        row.prop(st, "link_charms", toggle=True)
        row.prop(st, "link_armature", text="", toggle=True, icon='OUTLINER_OB_ARMATURE')
        from . import viewmodel
        if viewmodel.BUILD_HERE:
            row.prop(st, "link_viewmodel", text="", toggle=True, icon='USER')
        box.prop(st, "link_model", text="")
        box.prop(st, "link_perfect_world", toggle=True, icon='WORLD')
        col = box.column(align=True)
        col.label(text="Glove Resolution")
        col.row(align=True).prop(st, "link_glove_res", expand=True)
        row = box.row()
        row.enabled = bool(st.link.strip())
        row.operator("cs2studio.import_link", text="Import", icon='IMPORT')


class CS2STUDIO_PT_skins_grid(_BrowserPanel, Panel):
    bl_label = "Skin Cards"
    ROLE = "SKINS_GRID"

    def draw(self, context):
        layout = self.layout
        ui = context.window_manager.cs2studio_ui
        entries = _entries(layout, context, "SKINS")
        if entries is None:
            return
        pages = max(1, (len(entries) + ui.per_page - 1) // ui.per_page)
        page = min(ui.page, pages - 1)
        from . import coin_list
        # (a trophy's place, a medal's level, a coin's metal)
        show_weapon = not ui.weapon or ui.weapon.startswith(wl.SET) or ui.weapon.split("/")[0] in ("chickens", wl.TROPHIES, *(k for k, _t in coin_list.SHELVES))

        pw = pw_icons(context)
        from . import combo
        if combo.on(context):
            _grid(context, layout, ui, entries, page, lambda col, e: combo.draw_card(context, col, e),
                  context.region.width)
            _pager(layout, ui, len(entries), "SKINS")
            return

        def card(col, e):
            has_pw = e["icon"].lower() in pw
            if show_weapon or has_pw:
                row = col.row()
                row.label(text=e["weapon"] if show_weapon else "")
                if has_pw:
                    sub = row.row()
                    sub.alignment = 'RIGHT'
                    sub.label(text="", icon='WORLD')
            icon = {"icon_value": rarity_icon(context, e["rarity"])} if e["rarity"] else {"icon": 'BLANK1'}
            op = col.operator(CS2STUDIO_OT_browser_pick.bl_idname, text=e["name"],
                              depress=(e["key"] == ui.pick_weapon and e["pid"] == ui.pick_paint), **icon)
            op.weapon, op.paint = e["key"], e["pid"]
        _grid(context, layout, ui, entries, page, card, context.region.width)
        _pager(layout, ui, len(entries), "SKINS")


# ---------------------------------------------------------------- stickers & charms: bar, rail, grid

class CS2STUDIO_PT_items_bar(_BrowserPanel, Panel):
    bl_label = "Stickers & Charms"
    ROLE = "ITEMS_BAR"

    def draw(self, context):
        layout = self.layout
        ui = context.window_manager.cs2studio_ui_items
        st = context.window_manager.cs2studio_browser
        _top_bar(layout, context, "ITEMS")
        from . import combo
        from . import agent
        rig = agent.selected(context, viewmodels=True)
        if rig is not None and ui.section != 'AGENTS' and agent.draw_in_studio(layout, context, rig):
            return
        if ui.section == 'AGENTS':
            _viewmodel_box(layout, context)
        elif combo.on(context):
            combo.draw_tiles(layout, context)
        else:
            _slot_row(layout, context)
        if ui.section == 'STICKERS':
            from . import repair
            repair.draw(layout, always=not combo.on(context))
            _filter_row(layout, ui, "finish", FINISHES, "ITEMS")
        elif ui.section == 'CHARMS':
            layout.row(align=True).prop(ui, "charm_pattern")
        entries = _entries(layout, context, "ITEMS")
        if entries is not None:
            _pager(layout, ui, len(entries), "ITEMS")


class CS2STUDIO_PT_items_rail(_BrowserPanel, Panel):
    bl_label = "Groups"
    ROLE = "ITEMS_RAIL"

    def draw(self, context):
        ui = context.window_manager.cs2studio_ui_items
        col = self.layout.column(align=True)
        col.scale_y = 1.15
        if ui.section == 'STICKERS':
            groups = br.load_index(context).get("collections") or []
        elif ui.section == 'AGENTS':
            agents = _catalog(context)["agents"]
            groups = [(g, g) for g in sorted({a["group"] for a in agents}, key=lambda g: (g.startswith("Default"), g))]
        else:
            groups = [(g, g) for g in sorted({c["group"] for c in _catalog(context)["charms"]})]
        _rail_button(col, "All", not ui.group, "group", "", "ITEMS")
        for key, label in groups:
            _rail_button(col, label, ui.group == key, "group", key, "ITEMS")


class CS2STUDIO_PT_items_grid(_BrowserPanel, Panel):
    bl_label = "Item Cards"
    ROLE = "ITEMS_GRID"

    def draw(self, context):
        layout = self.layout
        ui = context.window_manager.cs2studio_ui_items
        entries = _entries(layout, context, "ITEMS")
        if entries is None:
            return
        pages = max(1, (len(entries) + ui.per_page - 1) // ui.per_page)
        page = min(ui.page, pages - 1)
        selected = context.window_manager.cs2studio_browser.selected

        def card(col, e):
            if ui.section == 'STICKERS':
                op = col.operator(CS2STUDIO_OT_browser_sticker.bl_idname, text=e["name"].split(" | ")[0],
                                  icon=FINISH_ICON.get(e["type"], 'BLANK1'), depress=(selected == e["sid"]))
                op.sticker = e["sid"]
            elif ui.section == 'AGENTS':
                col.label(text=e["group"])
                col.operator(CS2STUDIO_OT_browser_agent.bl_idname, text=e["name"],
                             depress=(ui.agent == e["did"])).agent = e["did"]
            else:
                col.operator(CS2STUDIO_OT_browser_charm.bl_idname, text=e["name"]).charm = e["kid"]
        _grid(context, layout, ui, entries, page, card, context.region.width)
        _pager(layout, ui, len(entries), "ITEMS")


def _tile(layout, iid, label, slot, active):
    """A placement slot tile: the item's thumbnail (or +) and a button that makes it the active slot."""
    c = layout.box().column(align=True)
    if iid:
        c.template_icon(icon_value=iid, scale=2.6)
    else:
        sub = c.row()
        sub.alignment = 'CENTER'
        sub.scale_y = 2.6          # as tall as a thumbnail, so all tiles line up
        sub.label(text="", icon='ADD')
    c.operator(CS2STUDIO_OT_placement_slot.bl_idname, text=label, depress=active).slot = slot


def _slot_row(layout, context):
    """The selected weapon's sticker slots (as many as the game gives it, plus stickers an inspect link stacked)
    and its charm. A sticker or charm clicked below goes into the active tile; under the tiles: the active
    sticker's scrape or the charm's pattern. A trophy has its text there."""
    weapon = selected_weapon(context)
    if weapon is not None and weapon.get("cs2_trophy_text") is not None:
        from . import trophy
        box = layout.box()
        box.label(text="Text on %s" % weapon.name, icon='FONT_DATA')
        trophy.draw(box, weapon)
        return
    if weapon is None or weapon.get("cs2_weapon") not in wl.WEAPONS:
        return
    ui = context.window_manager.cs2studio_ui_items
    try:
        count = len(br.model_slots(context, weapon["cs2_weapon"], bool(weapon.get("cs2_legacy_model"))))
    except Exception:
        count = 0
    charm = next(iter(weapon_charms(weapon)), None)
    if count == 0:
        return
    box = layout.box()
    box.label(text="Stickers & Charm on %s" % weapon.name, icon='OBJECT_DATA')
    stickers = sticker_slots(weapon)
    # the game's slots, then stickers an inspect link stacked onto a slot or put on a retired slot
    layers = [(n, "Sticker %d" % n) for n in range(1, count + 1)]
    layers += [(n, "Sticker %d+" % ((n - 1) % 10 + 1) if n < 100 else "Slot %d" % (n - 100))
               for n in sorted(stickers) if n > count]
    grid = box.grid_flow(row_major=True, columns=len(layers) + 1, even_columns=True, align=True)
    for n, label in layers:
        node = stickers.get(n)
        mat = node.node_tree.get("cs2_sticker_material") if node is not None else None
        iid = icon_id(STICKER_ICON % mat) if mat else 0
        _tile(grid, iid, label, str(n), ui.active == str(n))
    _tile(grid, _charm_icon(context, charm) if charm is not None else 0, "Charm", "CHARM", ui.active == "CHARM")
    row = box.row(align=True)
    if ui.active == "CHARM":
        if charm is not None:
            from . import charms, weapon_ui
            owner, name = weapon_ui.charm_field(weapon, charm)
            row.prop(owner, name, text="Charm Pattern")
            row.prop(charm.cs2studio_charm, "physics", toggle=True)
            if charm.get("cs2_liquid_center") and charm.cs2studio_charm.physics:
                row.prop(charm.cs2studio_charm, "slosh", slider=True)
            row.operator(CS2STUDIO_OT_placement_remove.bl_idname, text="", icon='TRASH')
            if charms.takes_answer(charm):
                row = box.row(align=True)
                row.prop(charm.cs2studio_charm, "answer", expand=True)
                row.prop(charm.cs2studio_charm, "answer_shown", slider=True)
    else:
        node = stickers.get(int(ui.active)) if ui.active.isdigit() else None
        if node is not None:
            row.prop(weapon, "cs2studio_scrape", slider=True)
            row.operator(CS2STUDIO_OT_placement_remove.bl_idname, text="", icon='TRASH')


def _viewmodel_box(layout, context):
    """The selected weapon's viewmodel: agent, gloves, clip and view; or the button that adds one."""
    from . import importer, viewmodel
    ui = context.window_manager.cs2studio_ui_items
    weapon = selected_weapon(context)
    rig = viewmodel.rig_of(context.active_object) or (viewmodel.rig_of(weapon) if weapon is not None else None)
    agents = br.load_index(context).get("agents") or {}
    picked = agents.get(ui.agent)
    if rig is not None and rig.get("cs2_whole"):
        from . import agent
        agent.draw(layout, context, rig)
        return
    box = layout.box()
    row = box.row(align=True)
    if rig is not None:
        held = viewmodel.weapon_of(rig)
        row.label(text="Viewmodel: %s" % (held.name if held is not None else rig.name), icon='OUTLINER_OB_ARMATURE')
        row.operator(CS2STUDIO_OT_viewmodel_remove.bl_idname, text="", icon='TRASH')
    else:
        row.label(text="Viewmodel", icon='OUTLINER_OB_ARMATURE')
        sub = row.row(align=True)
        if weapon is not None and weapon.get("cs2_weapon") in wl.WEAPONS and importer.armature_of(weapon) is None:
            sub.enabled = False
            sub.operator(CS2STUDIO_OT_viewmodel_add.bl_idname, text="Needs Armature", icon='ARMATURE_DATA')
        else:
            sub.operator(CS2STUDIO_OT_viewmodel_add.bl_idname, icon='ADD')

    # agent: what it wears now, and the card picked below
    split = box.split(factor=0.22, align=True)
    split.label(text="Agent")
    row = split.row(align=True)
    if rig is not None:
        current = next((a[0] for a in agents.values() if a[1] == rig.get("cs2_agent")), "")
        row.label(text=current or "?", icon='USER')
        sub = row.row(align=True)
        sub.enabled = picked is not None and picked[1] != rig.get("cs2_agent")
        sub.operator(CS2STUDIO_OT_viewmodel_agent.bl_idname,
                     text="Change to %s" % picked[0].split("|")[0].strip() if sub.enabled else "Change Agent",
                     icon='FILE_REFRESH')
    else:
        row.label(text=picked[0] if picked else "Default CT (pick a card below)", icon='USER')

    # gloves: imported gloves, or the agent's own
    split = box.split(factor=0.22, align=True)
    split.label(text="Gloves")
    row = split.row(align=True)
    row.prop(ui, "viewmodel_glove", text="", icon='VIEW_PAN', placeholder="Agent's own gloves")
    if rig is not None:
        chosen = ui.viewmodel_glove
        worn = viewmodel.glove_of(rig)
        sub = row.row(align=True)
        sub.enabled = chosen != worn
        sub.operator(CS2STUDIO_OT_viewmodel_gloves.bl_idname,
                     text="Wear" if chosen is not None else "Wear Agent's", icon='CHECKMARK')

    if rig is not None:
        from . import sequence
        sequence.draw_clip(box, rig)

    row = box.row(align=True)
    row.prop(ui, "vm_command", text="", icon='CONSOLE', placeholder="paste viewmodel console commands")
    row.operator(CS2STUDIO_OT_viewmodel_console.bl_idname)
    if rig is not None:
        viewmodel.draw_view(box, rig, "cs2studio_vm_", "cs2studio_vm_left")
    else:
        viewmodel.draw_view(box, ui, "vm_", "vm_left")
    box.prop(ui, "viewmodel_camera", toggle=True, icon='VIEW_CAMERA')


# ====================================================================== register

classes = (
    CS2STUDIO_BrowserUI,
    CS2STUDIO_BrowserItemsUI,
    CS2STUDIO_OT_open_studio,
    CS2STUDIO_OT_open_program,
    CS2STUDIO_OT_browser_set,
    CS2STUDIO_OT_browser_page,
    CS2STUDIO_OT_browser_wear,
    CS2STUDIO_OT_weapon_wear,
    CS2STUDIO_OT_browser_filter,
    CS2STUDIO_OT_browser_pick,
    CS2STUDIO_OT_browser_skin,
    CS2STUDIO_OT_browser_sticker,
    CS2STUDIO_OT_browser_charm,
    CS2STUDIO_OT_browser_agent,
    CS2STUDIO_OT_viewmodel_agent,
    CS2STUDIO_OT_viewmodel_add,
    CS2STUDIO_OT_viewmodel_gloves,
    CS2STUDIO_OT_viewmodel_console,
    CS2STUDIO_OT_viewmodel_remove,
    CS2STUDIO_OT_placement_slot,
    CS2STUDIO_OT_placement_remove,
    CS2STUDIO_PT_skins_bar,
    CS2STUDIO_PT_skins_rail,
    CS2STUDIO_PT_skins_grid,
    CS2STUDIO_PT_items_bar,
    CS2STUDIO_PT_items_rail,
    CS2STUDIO_PT_items_grid,
)


def _perfect_world_update(self, context):
    """Other files, other previews: drop the loaded previews so they are read again from the right layer."""
    if bpy.app.timers.is_registered(_load_icons):
        bpy.app.timers.unregister(_load_icons)
    if _ICONS["coll"] is not None:
        bpy.utils.previews.remove(_ICONS["coll"])
        _ICONS["coll"] = None
    _ICONS["queue"].clear()
    _ICONS["queued"].clear()
    _ICONS["failed"].clear()
    _redraw()


def register():
    for c in classes:
        bpy.utils.register_class(c)
    if not bpy.app.background:
        bpy.app.timers.register(_guard, first_interval=1.0, persistent=True)
    bpy.types.WindowManager.cs2studio_perfect_world = BoolProperty(
        name="Perfect World", default=False, update=_perfect_world_update,
        description="Use the Perfect World (China) versions of skins and stickers, as the game's csgo_lv files "
                    "have them (e.g. without skulls): for the previews here and for everything imported while on")
    bpy.types.WindowManager.cs2studio_ui = PointerProperty(type=CS2STUDIO_BrowserUI)
    bpy.types.WindowManager.cs2studio_ui_items = PointerProperty(type=CS2STUDIO_BrowserItemsUI)


def unregister():
    if bpy.app.timers.is_registered(_guard):
        bpy.app.timers.unregister(_guard)
    if bpy.app.timers.is_registered(_load_icons):
        bpy.app.timers.unregister(_load_icons)
    if _ICONS["coll"] is not None:
        bpy.utils.previews.remove(_ICONS["coll"])
        _ICONS["coll"] = None
    _ICONS["queue"].clear()
    _ICONS["queued"].clear()
    _ICONS["failed"].clear()
    if _SWATCHES["coll"] is not None:
        bpy.utils.previews.remove(_SWATCHES["coll"])
        _SWATCHES["coll"] = None
    del bpy.types.WindowManager.cs2studio_perfect_world
    del bpy.types.WindowManager.cs2studio_ui_items
    del bpy.types.WindowManager.cs2studio_ui
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
