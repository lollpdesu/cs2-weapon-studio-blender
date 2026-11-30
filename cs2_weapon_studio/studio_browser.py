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
from . import weapon_list as wl

ICON_DIR = "panorama/images/econ/default_generated/"
BASE_ICON = "panorama/images/econ/weapons/base_weapons/%s_png.vtex_c"
STICKER_ICON = "panorama/images/econ/stickers/%s_png.vtex_c"
WEARS = (("FN", 0.03), ("MW", 0.10), ("FT", 0.25), ("WW", 0.41), ("BS", 0.70))
RARITIES = (  # (items_game rarity, CS2 name, colour icon)
    ("common", "Consumer", 'STRIP_COLOR_09'), ("uncommon", "Industrial", 'STRIP_COLOR_05'),
    ("rare", "Mil-Spec", 'STRIP_COLOR_05'), ("mythical", "Restricted", 'STRIP_COLOR_06'),
    ("legendary", "Classified", 'STRIP_COLOR_07'), ("ancient", "Covert", 'STRIP_COLOR_01'),
    ("immortal", "Contraband", 'STRIP_COLOR_03'), ("unusual", "Rare Special", 'STRIP_COLOR_03'))
RARITY_ORDER = {r[0]: i + 1 for i, r in enumerate(RARITIES)}
RARITY_ICON = {r[0]: r[2] for r in RARITIES}
FINISHES = (("PAPER", "Paper", 'STRIP_COLOR_09'), ("GLITTER", "Glitter", 'STRIP_COLOR_07'),
            ("EMBROIDERED", "Embroidered", 'STRIP_COLOR_08'), ("FOIL", "Foil", 'STRIP_COLOR_05'),
            ("HOLO", "Holo", 'STRIP_COLOR_06'), ("LENTICULAR", "Lenticular", 'STRIP_COLOR_04'),
            ("GOLD", "Gold", 'STRIP_COLOR_03'))
FINISH_ICON = {f[0]: f[2] for f in FINISHES}
CATEGORY_ICON = {"PISTOLS": 'MOD_WIREFRAME', "SMGS": 'SHADERFX', "RIFLES": 'ORIENTATION_GIMBAL',
                 "HEAVY": 'PIVOT_BOUNDBOX', "KNIVES": 'BRUSH_DATA'}

_CATALOG = {"key": None, "skins": [], "charms": []}
_FILTER = {}         # side -> {"key", "items"}
_ICONS = {"coll": None, "queue": [], "queued": set(), "failed": set()}



CATEGORY = "CS2 Studio"
WS_TAG = "cs2_studio"
WS_VERSION = 5                    # layout version of the template; an older tagged workspace is renamed "(old)"
WS_NAME = "CS2 Studio"
TEMPLATE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "cs2_studio_workspace.blend")
TEXT_TAG = "cs2_studio_browser"
# each browser area shows an empty text whose tag names its part (texts come with the workspace template)
ROLES = ("SKINS_BAR", "SKINS_RAIL", "SKINS_GRID", "ITEMS_BAR", "ITEMS_RAIL", "ITEMS_GRID")
ROLE_TEXT = {r: ".CS2 Studio " + r.replace("_", " ").title() for r in ROLES}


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
    for key, label in _PHASES:
        if key in k:
            return "%s (%s)" % (name, label)
    return name


def _catalog(context):
    """Skins (weapon x finish, from the game's icons, plus each weapon's vanilla look) and charms."""
    data = br.load_index(context)
    root = br.cs2_root(context)
    key = (id(data), root)
    if _CATALOG["key"] == key:
        return _CATALOG
    game = cd.Game.open(root)
    kits = data.get("paint_kits") or {}
    by_name = {}
    for pid, kit in kits.items():
        if kit and kit[0]:
            by_name.setdefault(kit[0].lower(), int(pid))
    names = data.get("paint_names") or {}
    rarity = data.get("paint_rarity") or {}
    classes = sorted(((info[2].lower(), k) for k, info in wl.WEAPONS.items()), key=lambda c: -len(c[0]))
    skins = []
    for k, info in wl.WEAPONS.items():
        # knives are the gold Rare Special tier, with or without a finish (not the default CT / T knives)
        r = "unusual" if wl.is_knife(k) and k not in ("knife", "knife_t") else ""
        skins.append({"key": k, "pid": 0, "name": "Vanilla", "weapon": info[0], "cat": info[3],
                      "icon": BASE_ICON % info[2], "rarity": r, "rank": RARITY_ORDER.get(r, 0)})
    for path, _d in game.vpk.glob(ICON_DIR + "*_light_png.vtex_c"):
        base = path[len(ICON_DIR):-len("_light_png.vtex_c")].lower()
        for cls_name, k in classes:
            if not base.startswith(cls_name + "_"):
                continue
            pid = by_name.get(base[len(cls_name) + 1:])
            if pid is None:
                continue
            info = wl.WEAPONS[k]
            kit_name = base[len(cls_name) + 1:]
            r = "unusual" if wl.is_knife(k) else rarity.get(str(pid), "")
            skins.append({"key": k, "pid": pid, "name": _finish_label(names.get(str(pid), kit_name), kit_name),
                          "weapon": info[0], "cat": info[3], "icon": path, "rarity": r,
                          "rank": RARITY_ORDER.get(r, 0)})
            break
    # gloves: icons are <glove class>_<paint kit>_light_png (e.g. sporty_gloves_sporty_military)
    from . import gloves as glove_mod
    gloves = data.get("gloves") or {}
    for did, (gcls, gname, _model) in gloves.items():
        prefix = ICON_DIR + gcls.lower() + "_"
        for path, _d in game.vpk.glob(prefix + "*_light_png.vtex_c"):
            kit_name = path[len(prefix):-len("_light_png.vtex_c")].lower()
            pid = by_name.get(kit_name)
            if pid is None or glove_mod.glove_finish(game, data, pid) is None:
                continue
            r = "unusual"         # gloves are ★ Extraordinary in game: the gold Rare Special tier
            skins.append({"key": "glove:" + did, "pid": pid, "name": names.get(str(pid), kit_name),
                          "weapon": gname, "cat": "GLOVES", "icon": path, "rarity": r,
                          "rank": RARITY_ORDER.get(r, 0)})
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
    charms = []
    for kid, kc in (data.get("keychains") or {}).items():
        model = kc[1]
        group = "Sticker Slab" if "sticker_display_case" in model else (
            "Souvenir" if "highlight" in (kc[0] or "").lower() or "2025" in model or "2026" in model else
            "Weapon Charms" if "/weapon_1/" in model else "Dr. Boom" if "/drboom/" in model else
            "Missing Link Community" if "community" in (kc[3] or "") else "Missing Link")
        charms.append({"kid": kid, "name": kc[0], "group": group, "icon": "panorama/images/%s_png.vtex_c" % kc[3]})
    _CATALOG.update(key=key, skins=skins, charms=charms)
    _FILTER.clear()
    return _CATALOG


_PW = {"key": None, "icons": set()}


def pw_icons(context):
    """Skin icons the Perfect World layer replaces: the weapon / finish pairs that have a Perfect World version."""
    root = br.cs2_root(context)
    lv_file = cd.lv_path_for(root)
    key = (root, lv_file, os.path.getmtime(lv_file) if lv_file else 0)
    if _PW["key"] != key:
        icons = set()
        if lv_file:
            game = cd.Game.open(root, perfect_world=True)
            if hasattr(game, "lv"):
                icons = {p.lower() for p, _d in game.lv.glob(ICON_DIR + "*_light_png.vtex_c")}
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
    return (ICON_DIR + "%s_%s_light_png.vtex_c" % (cls_name, kit[0])).lower() in pw_icons(context)


def _matches(text, words):
    t = text.lower()
    return all(w in t for w in words)


def items(context, side=None):
    """The filtered, sorted entries of one side of the browser."""
    side = side or side_of(context)
    ui = state(context, side)
    data = br.load_index(context)
    words = [w for w in ui.search.lower().replace(",", " ").split() if w]
    if side == "SKINS":
        fkey = (id(data), ui.category, ui.weapon, tuple(sorted(ui.rarity)), tuple(words), ui.sort)
    else:
        fkey = (id(data), ui.section, ui.group, tuple(sorted(ui.finish)), tuple(words), ui.sort)
    cached = _FILTER.get(side)
    if cached is not None and cached["key"] == fkey:
        return cached["items"]
    cat = _catalog(context)
    out = []
    if side == "SKINS":
        for s in cat["skins"]:
            if ui.weapon and s["key"] != ui.weapon:
                continue
            if not ui.weapon and ui.category != 'ALL' and s["cat"] != ui.category:
                continue
            if ui.rarity and s["rarity"] not in ui.rarity:
                continue
            if words and not _matches(s["weapon"] + " " + s["name"], words):
                continue
            out.append(s)
        if ui.sort == 'RARITY':
            out.sort(key=lambda s: (-s["rank"], s["weapon"], s["name"]))
        elif ui.sort == 'NAME':
            out.sort(key=lambda s: (s["name"] != "Vanilla", s["name"].lower(), s["weapon"]))
        else:
            out.sort(key=lambda s: (s["weapon"], s["name"] != "Vanilla", s["name"].lower()))
    elif ui.section == 'STICKERS':
        for s in data.get("stickers") or []:
            if ui.group and s[3] != ui.group:
                continue
            if ui.finish and s[4] not in ui.finish:
                continue
            if words and not _matches(s[1] + " " + s[2].replace("/", " ").replace("_", " "), words):
                continue
            out.append({"sid": s[0], "name": s[1], "icon": STICKER_ICON % s[2], "type": s[4]})
        if ui.sort == 'NAME':
            out.sort(key=lambda s: s["name"].lower())
    else:
        for c in cat["charms"]:
            if ui.group and c["group"] != ui.group:
                continue
            if words and not _matches(c["name"], words):
                continue
            out.append(c)
        out.sort(key=lambda c: c["name"].lower() if ui.sort == 'NAME' else int(c["kid"]))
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
                         items=[(r[0], r[1], "Show %s finishes" % r[1], r[2], 1 << i) for i, r in enumerate(RARITIES)])
    page: IntProperty(default=0, min=0)
    per_page: IntProperty(name="Per Page", default=48, min=12, max=300, update=_reset_page)
    preview_scale: _scale_prop()
    wear: FloatProperty(name="Wear", default=0.03, min=0.0, max=1.0, precision=4, step=1, subtype='FACTOR',
                        description="Wear (float) for weapons imported from the cards below (kept inside each skin's float cap)")
    seed: IntProperty(name="Pattern", default=0, min=0, max=1000, description="Pattern seed for weapons imported from the cards below")
    stattrak: BoolProperty(name="StatTrak™", default=False, description="Add the StatTrak module")
    kills: IntProperty(name="Kills", default=0, min=0, max=999999)
    nametag: BoolProperty(name="Name Tag", default=False)
    nametag_text: StringProperty(name="Name", maxlen=20)
    glove_res: EnumProperty(name="Glove Resolution", default="1024", items=GLOVE_RES)
    armature: BoolProperty(name="Armature", default=False, description="Also import the weapon's armature")
    model: EnumProperty(name="Model", default='DEFAULT', items=[('DEFAULT', "Original", "The model the game uses for this finish (legacy finishes: the legacy model)"),
                 ('LEGACY', "Legacy", "Always the legacy (CS:GO) model"),
                 ('CS2', "CS2", "Always the CS2 model")])


class CS2STUDIO_BrowserItemsUI(PropertyGroup):
    """Right side: stickers and charms, and the placement section."""
    section: EnumProperty(name="Section", update=_reset_page, items=[
        ('STICKERS', "Stickers", "Stickers", 'IMAGE_DATA', 0), ('CHARMS', "Charms", "Charms and sticker slabs", 'LINKED', 1)])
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
        if o is not None:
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


def _retire_old_workspaces():
    """A CS2 Studio workspace from an older template stays in the file under another name, untagged."""
    for ws in bpy.data.workspaces:
        v = ws.get(WS_TAG)
        if v is not None and v != WS_VERSION:
            del ws[WS_TAG]
            ws.name = "CS2 Studio (old)"


def _load_workspace():
    """Append the template workspace. Its sidebars are stored as wide as Blender allows, so each fills its area
    (Blender narrows a sidebar to its area). bpy.ops.workspace.append_activate would reset them to the default
    width; appending through bpy.data.libraries keeps them. The role texts come along (loaded by name)."""
    have = {t.name for t in bpy.data.texts if t.get(TEXT_TAG) in ROLES}
    with bpy.data.libraries.load(TEMPLATE, link=False) as (src, dst):
        dst.workspaces = [WS_NAME]
        dst.texts = [n for n in ROLE_TEXT.values() if n in src.texts and n not in have]
    ws = dst.workspaces[0] if dst.workspaces else None
    if ws is not None:
        ws[WS_TAG] = WS_VERSION
    return ws


def _show_tab(win_ptr, tries):
    """Open the CS2 Studio tab in the browser sidebars (they also hold the Text Editor's own tab)."""
    win = next((w for w in bpy.context.window_manager.windows if w.as_pointer() == win_ptr), None)
    if win is None:
        return None
    pending = False
    for a in browser_areas(win.screen):
        for r in a.regions:
            if r.type == 'UI' and r.active_panel_category != CATEGORY:
                try:
                    r.active_panel_category = CATEGORY
                except (TypeError, ValueError, AttributeError):
                    pending = True
                a.tag_redraw()
    if pending and tries < 10:
        bpy.app.timers.register(lambda: _show_tab(win_ptr, tries + 1), first_interval=0.2)
    return None


class CS2STUDIO_OT_open_studio(Operator):
    bl_idname = "cs2studio.open_studio"
    bl_label = "Open CS2 Studio"
    bl_description = ("Switch to the CS2 Studio workspace: skins on the left, the 3D view in the middle, stickers "
                      "and charms on the right")

    def execute(self, context):
        try:
            br.load_index(context)
        except Exception as e:
            self.report({'ERROR'}, "Could not read the CS2 item list: %s" % e)
            return {'CANCELLED'}
        ws = studio_workspace()
        if ws is None:
            _retire_old_workspaces()
            if not os.path.isfile(TEMPLATE):
                self.report({'ERROR'}, "The workspace template is missing: %s" % TEMPLATE)
                return {'CANCELLED'}
            ws = _load_workspace()
            if ws is None:
                self.report({'ERROR'}, "Could not add the CS2 Studio workspace")
                return {'CANCELLED'}
        context.window.workspace = ws
        win_ptr = context.window.as_pointer()
        bpy.app.timers.register(lambda: _show_tab(win_ptr, 0), first_interval=0.2)
        if selected_weapon(context) is not None:
            context.window_manager.cs2studio_browser.target = 'WEAPON'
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
        op = grid.operator(CS2STUDIO_OT_browser_filter.bl_idname, text=label, icon=icon,
                           depress=(ident in cur) if ident else not cur)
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


class CS2STUDIO_OT_browser_skin(Operator):
    bl_idname = "cs2studio.browser_skin"
    bl_label = "Import Skin"
    bl_options = {'REGISTER', 'UNDO'}

    weapon: StringProperty()
    paint: IntProperty()

    @classmethod
    def description(cls, context, props):
        if props.weapon.startswith("glove:"):
            return "Import these gloves with their armature (wear from New Imports)"
        return "Import the %s with this finish (wear, pattern, StatTrak and name tag from the options above)" % (
            wl.display(props.weapon) if props.weapon in wl.WEAPONS else "weapon")

    def execute(self, context):
        from . import inspect_import
        ui = context.window_manager.cs2studio_ui
        data = br.load_index(context)
        did = int(self.weapon[6:]) if self.weapon.startswith("glove:") else _defindex(data, self.weapon)
        if did is None:
            self.report({'WARNING'}, "This weapon is not in the CS2 item list")
            return {'CANCELLED'}
        item = {"defindex": did, "paintindex": self.paint, "paintwear": ui.wear, "paintseed": ui.seed,
                "stickers": [], "keychains": [], "quality": 9 if ui.stattrak else 4,
                "killeaterscoretype": 0 if ui.stattrak else None, "killeatervalue": ui.kills if ui.stattrak else None,
                "customname": ui.nametag_text if ui.nametag else "", "stattrak": ui.stattrak,
                "kills": ui.kills if ui.stattrak else 0}
        try:
            with context.temp_override(**_view3d_override(context)):
                _obj, msg, warn = inspect_import.import_item(bpy.context, item, stickers=False, armature=ui.armature,
                                                             charms=False, model=ui.model,
                                                             glove_res=int(ui.glove_res))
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
        if context.window_manager.cs2studio_ui_items.active == "CHARM":
            return "Put this sticker in the selected weapon's sticker slab"
        return "Put this sticker into the selected weapon's active sticker slot"

    def execute(self, context):
        st = context.window_manager.cs2studio_browser
        ui = context.window_manager.cs2studio_ui_items
        st.selected = self.sticker
        if ui.active == "CHARM":
            return self._slab(context, ui)
        # the browser puts stickers on the selected weapon
        st.target = 'WEAPON'
        st.wear = 0.0              # new stickers come unscraped: the Scrape slider under the slots changes it
        weapon = selected_weapon(context)
        if weapon is None or weapon.get("cs2_weapon") not in wl.WEAPONS:
            self.report({'WARNING'}, "Select a weapon in the scene first")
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
        slab = kc[1].endswith(SLAB_SUFFIX)
        sticker = br.sticker_by_id(context.window_manager.cs2studio_browser.selected) if slab else None
        try:
            weapon = _hang(context, kc, sticker, ui.charm_pattern)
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
            node = sticker_slots(weapon).get(int(ui.active))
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
        row.label(text="Skins", icon='ASSET_MANAGER')
    else:
        sub = row.row(align=True)
        sub.prop(ui, "section", expand=True)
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

def _wear_row(layout, owner, prop, current, op_id, seed_owner, seed_prop, lock=None):
    """Wear slider | FN MW FT WW BS | Pattern, in fixed shares of the row so the labels stay readable when the
    column is narrow."""
    split = layout.split(factor=0.42, align=True)
    row = split.row(align=True)
    row.prop(owner, prop, slider=True)
    if lock is not None:
        row.prop(lock, "cs2studio_float_unlocked", text="",
                 icon='UNLOCKED' if lock.cs2studio_float_unlocked else 'LOCKED')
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
        self._selected(context, layout.box())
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
        _wear_row(box, ui, "wear", ui.wear, CS2STUDIO_OT_browser_wear.bl_idname, ui, "seed")
        _filter_row(layout, ui, "rarity", RARITIES, "SKINS")
        entries = _entries(layout, context, "SKINS")
        if entries is not None:
            _pager(layout, ui, len(entries), "SKINS")

    def _selected(self, context, box):
        """The weapon selected in the scene: wear, pattern, StatTrak kills and name tag, changed live."""
        from . import weapon_ui
        weapon = selected_weapon(context)
        glove = weapon is not None and bool(weapon.get("cs2_glove"))
        has_skin = weapon is not None and (bool(weapon.get("cs2_skin_compmat")) or glove)
        st = weapon_ui._module(weapon, 'STATTRAK') if weapon is not None else None
        tag = weapon_ui._module(weapon, 'NAMETAG') if weapon is not None else None
        row = box.row(align=True)
        row.label(text=weapon.name if weapon is not None else "Selected Weapon", icon='OBJECT_DATA')
        if has_skin:
            sub = row.row(align=True)
            sub.enabled = weapon.cs2studio_perfect_world or weapon_has_pw(context, weapon)
            sub.prop(weapon, "cs2studio_perfect_world", toggle=True, icon='WORLD')
        if glove:
            sub = row.row(align=True)
            sub.ui_units_x = 4
            sub.prop(weapon, "cs2studio_glove_res", text="")
        if st is not None:
            row.prop(st, "kills", text="StatTrak™")
        if tag is not None:
            row.prop(tag, "text", text="")
        # always a second row, so the bar keeps its height
        if not has_skin:
            row = box.row(align=True)
            row.enabled = False
            row.label(text="no weapon selected" if weapon is None else "no skin")
            return
        if glove:
            # classic glove finishes have no pattern; the newer ones place their layers by it. Wear and pattern
            # bake the finish again after the value stops changing
            seeded = bool(weapon.get("cs2_glove_seeded"))
            _wear_row(box, weapon, "cs2studio_wear", weapon.cs2studio_wear, CS2STUDIO_OT_weapon_wear.bl_idname,
                      weapon if seeded else None, "cs2studio_seed" if seeded else None, lock=weapon)
            return
        _wear_row(box, weapon, "cs2studio_wear", weapon.cs2studio_wear, CS2STUDIO_OT_weapon_wear.bl_idname,
                  weapon, "cs2studio_seed", lock=weapon)


class CS2STUDIO_PT_skins_rail(_BrowserPanel, Panel):
    bl_label = "Weapons"
    ROLE = "SKINS_RAIL"

    def draw(self, context):
        layout = self.layout
        ui = context.window_manager.cs2studio_ui
        col = layout.column(align=True)
        col.scale_y = 1.15
        _rail_button(col, "All Weapons", ui.category == 'ALL' and not ui.weapon, "category", "ALL", "SKINS",
                     'ASSET_MANAGER')
        for ident, name, _d in wl.CATEGORIES:
            _rail_button(col, name, ui.category == ident and not ui.weapon, "category", ident, "SKINS",
                         CATEGORY_ICON.get(ident, 'DOT'))
            if ui.category == ident:
                for k in wl.in_category(ident):
                    row = col.row(align=True)
                    row.separator(factor=2.0)
                    _rail_button(row, wl.display(k), ui.weapon == k, "weapon", k, "SKINS")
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
        show_weapon = not ui.weapon

        pw = pw_icons(context)

        def card(col, e):
            has_pw = e["icon"].lower() in pw
            if show_weapon or has_pw:
                row = col.row()
                row.label(text=e["weapon"] if show_weapon else "")
                if has_pw:
                    sub = row.row()
                    sub.alignment = 'RIGHT'
                    sub.label(text="", icon='WORLD')
            op = col.operator(CS2STUDIO_OT_browser_skin.bl_idname, text=e["name"],
                              icon=RARITY_ICON.get(e["rarity"], 'BLANK1'))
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
        _slot_row(layout, context)
        if ui.section == 'STICKERS':
            _filter_row(layout, ui, "finish", FINISHES, "ITEMS")
        else:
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
    sticker's scrape or the charm's pattern."""
    weapon = selected_weapon(context)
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
            row.prop(charm.cs2studio_charm, "pattern", text="Charm Pattern")
            row.prop(charm.cs2studio_charm, "physics", toggle=True)
            row.operator(CS2STUDIO_OT_placement_remove.bl_idname, text="", icon='TRASH')
    else:
        node = stickers.get(int(ui.active)) if ui.active.isdigit() else None
        if node is not None:
            row.prop(node.inputs["Wear"], "default_value", text="Scrape", slider=True)
            row.operator(CS2STUDIO_OT_placement_remove.bl_idname, text="", icon='TRASH')


# ====================================================================== register

classes = (
    CS2STUDIO_BrowserUI,
    CS2STUDIO_BrowserItemsUI,
    CS2STUDIO_OT_open_studio,
    CS2STUDIO_OT_browser_set,
    CS2STUDIO_OT_browser_page,
    CS2STUDIO_OT_browser_wear,
    CS2STUDIO_OT_weapon_wear,
    CS2STUDIO_OT_browser_filter,
    CS2STUDIO_OT_browser_skin,
    CS2STUDIO_OT_browser_sticker,
    CS2STUDIO_OT_browser_charm,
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
    bpy.types.WindowManager.cs2studio_perfect_world = BoolProperty(
        name="Perfect World", default=False, update=_perfect_world_update,
        description="Use the Perfect World (China) versions of skins and stickers, as the game's csgo_lv files "
                    "have them (e.g. without skulls): for the previews here and for everything imported while on")
    bpy.types.WindowManager.cs2studio_ui = PointerProperty(type=CS2STUDIO_BrowserUI)
    bpy.types.WindowManager.cs2studio_ui_items = PointerProperty(type=CS2STUDIO_BrowserItemsUI)


def unregister():
    if bpy.app.timers.is_registered(_load_icons):
        bpy.app.timers.unregister(_load_icons)
    if _ICONS["coll"] is not None:
        bpy.utils.previews.remove(_ICONS["coll"])
        _ICONS["coll"] = None
    _ICONS["queue"].clear()
    _ICONS["queued"].clear()
    _ICONS["failed"].clear()
    del bpy.types.WindowManager.cs2studio_perfect_world
    del bpy.types.WindowManager.cs2studio_ui_items
    del bpy.types.WindowManager.cs2studio_ui
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
