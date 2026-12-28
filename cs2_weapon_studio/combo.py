"""Viewmodel mode of the browser: a first-person combo put together step by step (view, agent, gloves, weapon with
stickers and charm, clip) and imported at once.

Nothing is created while the combo is put together. The weapon becomes the same item record an inspect link gives
(defindex, paint, wear, pattern, stickers by game slot), so the normal import builds it."""

import bpy
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, IntVectorProperty, \
    FloatVectorProperty, StringProperty
from bpy.types import Operator, PropertyGroup

from . import browser as br
from . import cs2data as cd
from . import sequence as sq
from . import weapon_list as wl

TILES = 5
FPS_CHOICES = (24, 25, 30, 50, 60, 120, 144, 240)
STEPS = [('VIEW', "View", "Console line: viewmodel_fov, offsets, hand", 'CONSOLE', 0),
         ('AGENT', "Agent", "Whose arms, sleeves and skin", 'USER', 1),
         ('GLOVES', "Gloves", "Glove skin, an inspect link, or the agent's own gloves", 'VIEW_PAN', 2),
         ('WEAPON', "Weapon", "Weapon or knife: a skin card with stickers and charm, or an inspect link", 'TOOL_SETTINGS', 3),
         ('CLIP', "Animation", "The first-person clip it plays", 'PLAY', 4)]


def _redraw(self=None, context=None):
    from . import studio_browser as sb
    sb._redraw()


def _page_reset(self, context):
    context.window_manager.cs2studio_ui.page = 0
    _redraw()


def _clamp_glove(self, context):
    if self.glove_source == 'CARD':
        from . import inspect_import
        inspect_import.clamp_to_cap(self, "glove_wear", context, self.glove_key, self.glove_paint,
                                    self.glove_float_unlocked)


def _clamp_weapon(self, context):
    if self.weapon_source == 'CARD':
        from . import inspect_import
        inspect_import.clamp_to_cap(self, "weapon_wear", context, self.weapon_key, self.weapon_paint,
                                    self.weapon_float_unlocked)


def _first_clip(context, c):
    from . import viewmodel
    names = clip_names(context)
    return c.clip if c.clip in names else next((n for n in viewmodel.PREFERRED_ACTIONS if n in names),
                                               names[0] if names else "")


def _seq_toggle(self, context):
    if self.seq_on and not len(self.seq):
        first = _first_clip(context, self)
        if first:
            self.seq.add().clip = first
            self.seq_index = 0
    _redraw()


class CS2STUDIO_ComboSeqEntry(PropertyGroup):
    """A clip of the sequence put together before the import; the import copies it to the rig's sequence."""
    clip: StringProperty(name="Clip", default="")
    repeat: IntProperty(name="Repeat", default=1, min=1, max=50, description="How many times the clip plays in a row")
    speed: FloatProperty(name="Speed", default=1.0, min=0.1, max=4.0, step=10, precision=2,
                         description="Playback speed (2 = twice as fast)")
    blend: FloatProperty(name="Blend In", default=sq.DEFAULT_BLEND, min=0.0, max=2.0, step=5, precision=2,
                         unit='TIME_ABSOLUTE',
                         description="Seconds this clip fades in over the previous one (the game uses 0 to 0.3 s)")
    hold: FloatProperty(name="Hold", default=0.0, min=0.0, max=60.0, step=10, precision=2, unit='TIME_ABSOLUTE',
                        description="Seconds the clip stays on its last frame before the next one")
    cut_start: IntProperty(name="Cut Start", default=0, min=0, description="Frames cut off the start of the clip")
    cut_end: IntProperty(name="Cut End", default=0, min=0, description="Frames cut off the end of the clip")


class CS2STUDIO_Combo(PropertyGroup):
    active: BoolProperty(name="Viewmodel Mode", default=False, update=_page_reset,
                         description="Put a first-person combo together step by step (view, agent, gloves, weapon, "
                                     "animation) and import it at once")
    step: EnumProperty(name="Step", items=STEPS, update=_page_reset)
    agent_group: StringProperty(default="", update=_page_reset)

    glove_source: EnumProperty(name="Gloves", items=[
        ('OWN', "Agent's Own", "The gloves the agent wears", 'USER', 0),
        ('CARD', "Skin", "A glove skin picked from the cards", 'VIEW_PAN', 1),
        ('LINK', "Inspect Link", "Gloves from a CS2 console link", 'LINKED', 2)])
    glove_key: StringProperty(default="")
    glove_paint: IntProperty(default=0)
    glove_wear: FloatProperty(name="Wear", default=0.15, min=0.0, max=1.0, precision=4, step=1, subtype='FACTOR',
                              update=_clamp_glove)
    glove_seed: IntProperty(name="Pattern", default=0, min=0, max=1000)
    glove_float_unlocked: BoolProperty(name="Unlock Float Cap", default=False, update=_clamp_glove, description="Import at the wear set here, also outside the skin's float cap. The item keeps its cap unlocked")
    glove_link: StringProperty(name="Glove Link", description="CS2 console (inspect) link of gloves")

    weapon_source: EnumProperty(name="Weapon", items=[
        ('CARD', "Skin", "A weapon or knife skin picked from the cards, with your stickers and charm", 'TOOL_SETTINGS', 0),
        ('LINK', "Inspect Link", "A weapon or knife from a CS2 console link, with its stickers and charm", 'LINKED', 1)])
    weapon_key: StringProperty(default="")
    weapon_paint: IntProperty(default=0)
    weapon_wear: FloatProperty(name="Wear", default=0.03, min=0.0, max=1.0, precision=4, step=1, subtype='FACTOR',
                               update=_clamp_weapon)
    weapon_seed: IntProperty(name="Pattern", default=0, min=0, max=1000)
    weapon_float_unlocked: BoolProperty(name="Unlock Float Cap", default=False, update=_clamp_weapon, description="Import at the wear set here, also outside the skin's float cap. The item keeps its cap unlocked")
    stattrak: BoolProperty(name="StatTrak™", default=False)
    kills: IntProperty(name="Kills", default=0, min=0, max=999999)
    nametag: BoolProperty(name="Name Tag", default=False)
    nametag_text: StringProperty(name="Name", maxlen=20)
    model: EnumProperty(name="Model", default='DEFAULT', items=[
        ('DEFAULT', "Original", "The model the game uses for this finish"),
        ('LEGACY', "Legacy", "Always the legacy (CS:GO) model"), ('CS2', "CS2", "Always the CS2 model")])
    weapon_link: StringProperty(name="Weapon Link", description="CS2 console (inspect) link of a weapon or knife")

    stickers: IntVectorProperty(size=TILES, default=(0,) * TILES)
    scrapes: FloatVectorProperty(name="Scrape", size=TILES, default=(0.0,) * TILES, min=0.0, max=1.0)
    tile: StringProperty(default="1", description="Sticker slot 1-5 or CHARM: the next sticker or charm clicked goes here")
    charm: StringProperty(default="")
    charm_pattern: IntProperty(name="Charm Pattern", default=0, min=0, max=100000)
    slab_sticker: IntProperty(default=0)

    clip: StringProperty(default="", description="The clip the viewmodel plays after the import")
    seq_on: BoolProperty(name="Sequence", default=False, update=_seq_toggle,
                         description="Play a list of clips one after another. Clicking a clip adds it to the list")
    seq: CollectionProperty(type=CS2STUDIO_ComboSeqEntry)
    seq_index: IntProperty(default=0)
    fps: EnumProperty(name="FPS", default='30', items=[
        (str(f), str(f), "Key the clips at %d frames per second (the scene's frame rate is set to it)%s" % (
            f, "; the game's clips are made at 30" if f == 30 else ""), i) for i, f in enumerate(FPS_CHOICES)])


def state(context):
    return context.window_manager.cs2studio_combo


def on(context):
    from . import viewmodel
    wm = getattr(context, "window_manager", None)
    return viewmodel.BUILD_HERE and wm is not None and hasattr(wm, "cs2studio_combo") and wm.cs2studio_combo.active


# ---------------------------------------------------------------------- what the combo holds

def _decode(link):
    from . import inspect_link
    try:
        return inspect_link.decode(link) if link.strip() else None
    except inspect_link.LinkError:
        return None


def link_kind(context, link):
    """'GLOVES', 'WEAPON' or None (no / unreadable link), and the decoded item."""
    item = _decode(link)
    if item is None:
        return None, None
    data = br.load_index(context)
    if str(item["defindex"]) in (data.get("gloves") or {}):
        return 'GLOVES', item
    key = wl.key_for_classname((data.get("weapons") or {}).get(str(item["defindex"])))
    return ('WEAPON', item) if key else (None, item)


def weapon_key(context):
    """The combo's weapon key (from the card or the link), or None."""
    c = state(context)
    if c.weapon_source == 'LINK':
        kind, item = link_kind(context, c.weapon_link)
        if kind != 'WEAPON':
            return None
        return wl.key_for_classname((br.load_index(context).get("weapons") or {}).get(str(item["defindex"])))
    return c.weapon_key if c.weapon_key in wl.WEAPONS else None


def _legacy(context, key, pid, model):
    from . import inspect_import
    return inspect_import.uses_legacy(br.load_index(context), key, pid, model)


def tile_count(context):
    """Sticker slots of the combo's weapon (0 for knives and without a weapon)."""
    from . import weapon_slots
    c = state(context)
    key = c.weapon_key
    if c.weapon_source != 'CARD' or key not in weapon_slots.WEAPONS:
        return 0
    try:
        return min(TILES, len(br.model_slots(context, key, _legacy(context, key, c.weapon_paint, c.model))))
    except Exception:
        return 0


def takes_charm(context):
    from . import weapon_slots
    c = state(context)
    return c.weapon_source == 'CARD' and weapon_slots.takes_charm(c.weapon_key)


def _catalog_entry(context, key, pid):
    from . import studio_browser as sb
    return next((s for s in sb._catalog(context)["skins"] if s["key"] == key and s["pid"] == pid), None)


def describe(context):
    """[(step, text, icon)] of the combo for the summary."""
    from . import viewmodel
    c = state(context)
    ui = context.window_manager.cs2studio_ui_items
    data = br.load_index(context)
    rows = [('VIEW', "FOV %g  X %g  Y %g  Z %g%s" % (ui.vm_fov, ui.vm_x, ui.vm_y, ui.vm_z,
                                                     "  left hand" if ui.vm_left else ""), 'CONSOLE')]
    agent = (data.get("agents") or {}).get(ui.agent)
    rows.append(('AGENT', agent[0] if agent else "Default CT", 'USER'))
    if c.glove_source == 'CARD' and c.glove_key:
        e = _catalog_entry(context, c.glove_key, c.glove_paint)
        rows.append(('GLOVES', "%s | %s  (%.3f, pattern %d)" % (e["weapon"], e["name"], c.glove_wear, c.glove_seed)
                     if e else "?", 'VIEW_PAN'))
    elif c.glove_source == 'LINK':
        kind, item = link_kind(context, c.glove_link)
        rows.append(('GLOVES', _link_text(context, item) if kind == 'GLOVES' else "no glove link", 'LINKED'))
    else:
        rows.append(('GLOVES', "Agent's own gloves", 'VIEW_PAN'))
    if c.weapon_source == 'LINK':
        kind, item = link_kind(context, c.weapon_link)
        rows.append(('WEAPON', _link_text(context, item) if kind == 'WEAPON' else "no weapon link", 'LINKED'))
    elif c.weapon_key:
        e = _catalog_entry(context, c.weapon_key, c.weapon_paint)
        n = sum(1 for i in range(tile_count(context)) if c.stickers[i])
        extra = ([("%d sticker%s" % (n, "" if n == 1 else "s"))] if n else []) + (["charm"] if c.charm else [])
        rows.append(('WEAPON', "%s | %s  (%.3f, pattern %d)%s" % (
            e["weapon"], e["name"], c.weapon_wear, c.weapon_seed, ", " + ", ".join(extra) if extra else "")
            if e else "?", 'TOOL_SETTINGS'))
    else:
        rows.append(('WEAPON', "pick a weapon or knife", 'ERROR'))
    if c.seq_on and len(c.seq):
        names = [e.clip for e in c.seq]
        text = ", ".join(names[:3]) + (" +%d" % (len(names) - 3) if len(names) > 3 else "")
        rows.append(('CLIP', "Sequence: %s at %s FPS" % (text, c.fps), 'NLA'))
    else:
        rows.append(('CLIP', "%s at %s FPS" % (c.clip or viewmodel.PREFERRED_ACTIONS[0], c.fps), 'PLAY'))
    return rows


def _link_text(context, item):
    from . import inspect_import
    data = br.load_index(context)
    return "%s  (%.3f, pattern %d)" % (inspect_import.describe(item, data) or "item %d" % item["defindex"],
                                       float(item.get("paintwear") or 0.0), int(item.get("paintseed") or 0))


_CLIPS = {"key": None, "names": []}


def clip_names(context):
    """Clip names of the combo's weapon, as the actions will be called."""
    from . import vmclip as vc
    key = weapon_key(context)
    if key is None:
        return []
    if _CLIPS["key"] != key:
        try:
            game = cd.Game.open(br.cs2_root(context))
            paths = vc.weapon_clips(game, vc.skeleton_name(wl.folder(key)))
            _CLIPS.update(key=key, names=vc.nice_names(paths))
        except Exception:
            _CLIPS.update(key=key, names=[])
    return _CLIPS["names"]


# ---------------------------------------------------------------------- cards on the left side

def entries(context, words, rarity, sort):
    """The cards of the current step: agents, glove skins or weapon skins."""
    from . import search as sx
    from . import studio_browser as sb
    c = state(context)
    ui = context.window_manager.cs2studio_ui
    cat = sb._catalog(context)
    if c.step == 'AGENT':
        out = [a for a in cat["agents"] if (not c.agent_group or a["group"] == c.agent_group)
               and sx.matches(a["hay"], words)]
        out.sort(key=lambda a: (-a["rank"], a["name"].lower()) if sort == 'RARITY' else
                 (a["team"] != "ct", a["group"].startswith("Default"), a["group"], a["name"].lower()))
        return out
    if c.step not in ('GLOVES', 'WEAPON'):
        return []
    gloves = c.step == 'GLOVES'
    out = []
    for s in cat["skins"]:
        if s["key"].startswith(("trophy:", "coin:", "pet:")) or s["key"].startswith("glove:") != gloves:
            continue
        if ui.weapon and wl.shelf(s["key"]) != ui.weapon:
            continue
        if not ui.weapon and not gloves and ui.category not in ('ALL', 'GLOVES') and s["cat"] != ui.category:
            continue
        if rarity and s["rarity"] not in rarity:
            continue
        if sx.matches(s["hay"], words):
            out.append(s)
    if sort == 'RARITY':
        out.sort(key=lambda s: (-s["rank"], s["weapon"], s["name"]))
    elif sort == 'NAME':
        out.sort(key=lambda s: (s["name"] != "Vanilla", s["name"].lower(), s["weapon"]))
    else:
        out.sort(key=lambda s: (s["weapon"], s["name"] != "Vanilla", s["name"].lower()))
    return out


def draw_card(context, col, e):
    from . import studio_browser as sb
    c = state(context)
    if c.step == 'AGENT':
        col.label(text=e["group"])
        col.operator(sb.CS2STUDIO_OT_browser_agent.bl_idname, text=e["name"],
                     depress=(context.window_manager.cs2studio_ui_items.agent == e["did"])).agent = e["did"]
        return
    gloves = c.step == 'GLOVES'
    if not context.window_manager.cs2studio_ui.weapon:
        col.label(text=e["weapon"])
    icon = {"icon_value": sb.rarity_icon(context, e["rarity"])} if e["rarity"] else {"icon": 'BLANK1'}
    picked = (c.glove_key, c.glove_paint) if gloves else (c.weapon_key, c.weapon_paint)
    op = col.operator(CS2STUDIO_OT_combo_pick.bl_idname, text=e["name"],
                      depress=(e["key"], e["pid"]) == picked, **icon)
    op.weapon, op.paint = e["key"], e["pid"]


class CS2STUDIO_OT_combo_pick(Operator):
    bl_idname = "cs2studio.combo_pick"
    bl_label = "Pick"
    bl_options = {'INTERNAL'}
    bl_description = "Use this skin in the combo"

    weapon: StringProperty()
    paint: IntProperty()

    def execute(self, context):
        c = state(context)
        if self.weapon.startswith("glove:"):
            c.glove_key, c.glove_paint, c.glove_source = self.weapon, self.paint, 'CARD'
            _clamp_glove(c, context)
        else:
            changed = self.weapon != c.weapon_key
            if changed:
                # other weapon, other slots and clips: start the stickers, charm and clips again
                c.stickers = (0,) * TILES
                c.scrapes = (0.0,) * TILES
                c.charm, c.slab_sticker, c.tile = "", 0, "1"
                c.clip = ""
                c.seq.clear()
                c.seq_index = 0
            c.weapon_key, c.weapon_paint, c.weapon_source = self.weapon, self.paint, 'CARD'
            if changed and c.seq_on:
                first = _first_clip(context, c)
                if first:
                    c.seq.add().clip = first
            _clamp_weapon(c, context)
        _redraw()
        return {'FINISHED'}


# ---------------------------------------------------------------------- stickers and charm (right side)

def take_sticker(context, sid):
    """A sticker clicked on the right side: into the active tile (or the sticker slab)."""
    c = state(context)
    if c.tile == "CHARM":
        c.slab_sticker = sid
    elif c.tile.isdigit() and 1 <= int(c.tile) <= tile_count(context):
        s = list(c.stickers)
        s[int(c.tile) - 1] = sid
        c.stickers = s
        # the next click fills the next empty slot
        nxt = next((i + 1 for i in range(tile_count(context)) if not s[i]), None)
        if nxt is not None:
            c.tile = str(nxt)
    else:
        return False
    _redraw()
    return True


def take_charm(context, kid):
    if not takes_charm(context):
        return False
    c = state(context)
    c.charm = kid
    c.tile = "CHARM"
    _redraw()
    return True


class CS2STUDIO_OT_combo_tile(Operator):
    bl_idname = "cs2studio.combo_tile"
    bl_label = "Slot"
    bl_options = {'INTERNAL'}
    bl_description = "Pick this slot: the next sticker (or charm) clicked goes here"

    tile: StringProperty()

    def execute(self, context):
        c = state(context)
        c.tile = self.tile
        context.window_manager.cs2studio_ui_items.section = 'CHARMS' if self.tile == "CHARM" else 'STICKERS'
        return {'FINISHED'}


class CS2STUDIO_OT_combo_clear(Operator):
    bl_idname = "cs2studio.combo_clear"
    bl_label = "Remove"
    bl_options = {'INTERNAL'}
    bl_description = "Empty the active slot of the combo"

    def execute(self, context):
        c = state(context)
        if c.tile == "CHARM":
            c.charm, c.slab_sticker = "", 0
        elif c.tile.isdigit():
            s = list(c.stickers)
            s[int(c.tile) - 1] = 0
            c.stickers = s
        _redraw()
        return {'FINISHED'}


def draw_tiles(layout, context):
    """The combo weapon's sticker slots and charm, like the slots of a weapon in the scene."""
    from . import studio_browser as sb
    c = state(context)
    n = tile_count(context)
    if n == 0 and not takes_charm(context):
        return
    box = layout.box()
    box.label(text="Stickers & Charm of the combo", icon='USER')
    grid = box.grid_flow(row_major=True, columns=n + 1, even_columns=True, align=True)
    stickers = _sticker_map(context)
    for i in range(n):
        s = stickers.get(c.stickers[i])
        iid = sb.icon_id(sb.STICKER_ICON % s[2]) if s else 0
        _tile(grid, iid, "Sticker %d" % (i + 1), str(i + 1), c.tile == str(i + 1))
    kc = (br.load_index(context).get("keychains") or {}).get(c.charm)
    _tile(grid, sb.icon_id("panorama/images/%s_png.vtex_c" % kc[3]) if kc else 0, "Charm", "CHARM", c.tile == "CHARM")
    row = box.row(align=True)
    if c.tile == "CHARM":
        if kc is not None:
            row.prop(c, "charm_pattern")
            if kc[1].endswith(sb.SLAB_SUFFIX):
                s = stickers.get(c.slab_sticker)
                row.label(text=s[1] if s else "pick the slab's sticker", icon='IMAGE_DATA')
            row.operator(CS2STUDIO_OT_combo_clear.bl_idname, text="", icon='TRASH')
    elif c.tile.isdigit() and int(c.tile) <= n and c.stickers[int(c.tile) - 1]:
        row.prop(c, "scrapes", index=int(c.tile) - 1, text="Scrape", slider=True)
        row.operator(CS2STUDIO_OT_combo_clear.bl_idname, text="", icon='TRASH')


_STICKER_MAP = {"of": None, "map": {}}


def _sticker_map(context):
    """{sticker id: entry}, built once per item list."""
    lst = br.load_index(context).get("stickers") or []
    if _STICKER_MAP["of"] is not lst:
        _STICKER_MAP.update(of=lst, map={s[0]: s for s in lst})
    return _STICKER_MAP["map"]


def _tile(layout, iid, label, tile, active):
    col = layout.box().column(align=True)
    if iid:
        col.template_icon(icon_value=iid, scale=2.6)
    else:
        sub = col.row()
        sub.alignment = 'CENTER'
        sub.scale_y = 2.6
        sub.label(text="", icon='ADD')
    col.operator(CS2STUDIO_OT_combo_tile.bl_idname, text=label, depress=active).tile = tile


# ---------------------------------------------------------------------- the left bar

def draw_bar(layout, context):
    from . import studio_browser as sb
    from . import viewmodel
    c = state(context)
    ui = context.window_manager.cs2studio_ui_items
    layout.row(align=True).prop(c, "step", expand=True)

    # summary: each line jumps to its step
    box = layout.box()
    col = box.column(align=True)
    for step, text, icon in describe(context):
        row = col.row(align=True)
        split = row.split(factor=0.2, align=True)
        split.prop_enum(c, "step", step)
        split.label(text=text, icon=icon)

    box = layout.box()
    if c.step == 'VIEW':
        row = box.row(align=True)
        row.prop(ui, "vm_command", text="", icon='CONSOLE', placeholder="paste viewmodel console commands")
        row.operator(CS2STUDIO_OT_combo_console.bl_idname)
        viewmodel.draw_view(box, ui, "vm_", "vm_left")
        row = box.row(align=True)
        row.operator(CS2STUDIO_OT_combo_defaults.bl_idname, icon='LOOP_BACK')
        row.prop(ui, "viewmodel_camera", toggle=True, icon='VIEW_CAMERA')
        from . import weather
        weather.draw_import(box, context.window_manager.cs2studio_ui)
    elif c.step == 'AGENT':
        data = br.load_index(context)
        agent = (data.get("agents") or {}).get(ui.agent)
        box.label(text=agent[0] if agent else "Default CT (pick a card below)", icon='USER')
    elif c.step == 'GLOVES':
        box.row(align=True).prop(c, "glove_source", expand=True)
        if c.glove_source == 'CARD':
            e = _catalog_entry(context, c.glove_key, c.glove_paint) if c.glove_key else None
            box.label(text="%s | %s" % (e["weapon"], e["name"]) if e else "Pick gloves below", icon='VIEW_PAN')
            sb._wear_row(box, c, "glove_wear", c.glove_wear, CS2STUDIO_OT_combo_wear.bl_idname, c, "glove_seed",
                         lock=c, lock_prop="glove_float_unlocked")
            row = box.row(align=True)
            row.label(text="Resolution")
            row.prop(context.window_manager.cs2studio_ui, "glove_res", expand=True)
        elif c.glove_source == 'LINK':
            box.prop(c, "glove_link", text="", icon='LINKED')
            kind, item = link_kind(context, c.glove_link)
            if c.glove_link.strip():
                box.label(text=_link_text(context, item) if kind == 'GLOVES' else "Not a glove link",
                          icon='CHECKMARK' if kind == 'GLOVES' else 'ERROR')
    elif c.step == 'WEAPON':
        box.row(align=True).prop(c, "weapon_source", expand=True)
        if c.weapon_source == 'CARD':
            e = _catalog_entry(context, c.weapon_key, c.weapon_paint) if c.weapon_key else None
            box.label(text="%s | %s" % (e["weapon"], e["name"]) if e else "Pick a weapon or knife below",
                      icon='TOOL_SETTINGS')
            sb._wear_row(box, c, "weapon_wear", c.weapon_wear, CS2STUDIO_OT_combo_wear.bl_idname, c, "weapon_seed",
                         lock=c, lock_prop="weapon_float_unlocked")
            row = box.row(align=True)
            row.prop(c, "stattrak", toggle=True)
            sub = row.row(align=True)
            sub.enabled = c.stattrak
            sub.prop(c, "kills", text="")
            row.prop(c, "nametag", toggle=True)
            sub = row.row(align=True)
            sub.enabled = c.nametag
            sub.prop(c, "nametag_text", text="")
            if c.weapon_key in wl.WEAPONS and not wl.one_model(c.weapon_key):
                box.row(align=True).prop(c, "model", expand=True)
            if tile_count(context) or takes_charm(context):
                box.label(text="Stickers and charm: the slots on the right", icon='FORWARD')
        else:
            box.prop(c, "weapon_link", text="", icon='LINKED')
            kind, item = link_kind(context, c.weapon_link)
            if c.weapon_link.strip():
                box.label(text=_link_text(context, item) if kind == 'WEAPON' else "Not a weapon or knife link",
                          icon='CHECKMARK' if kind == 'WEAPON' else 'ERROR')
    elif c.step == 'CLIP':
        names = clip_names(context)
        if not names:
            box.label(text="Pick the weapon first", icon='INFO')
        box.prop(c, "seq_on", toggle=True, icon='NLA')
        grid = box.grid_flow(row_major=True, columns=3, even_columns=True, align=True)
        if c.seq_on:
            current = c.seq[c.seq_index].clip if 0 <= c.seq_index < len(c.seq) else ""
        else:
            current = c.clip or next((n for n in viewmodel.PREFERRED_ACTIONS if n in names), names[0] if names else "")
        for n in names:
            grid.operator(CS2STUDIO_OT_combo_clip.bl_idname, text=n, depress=(n == current)).clip = n
        if c.seq_on:
            _draw_seq(box, c)
        col = box.column(align=True)
        row = col.row(align=True)
        row.label(text="FPS")
        row.prop(c, "fps", expand=True)
        col.label(text="The FPS can't be changed after the import", icon='ERROR')

    row = layout.row()
    row.scale_y = 1.6
    row.enabled = weapon_key(context) is not None
    row.operator(CS2STUDIO_OT_combo_import.bl_idname, icon='IMPORT')
    if c.step == 'CLIP':
        _draw_selected(layout, context)
    if c.step in ('GLOVES', 'WEAPON', 'AGENT'):
        entries_ = sb._entries(layout, context, "SKINS")
        if entries_ is not None:
            sb._pager(layout, context.window_manager.cs2studio_ui, len(entries_), "SKINS")


def _draw_seq(layout, c):
    """The sequence put together before the import: list, buttons and the selected entry's settings."""
    row = layout.row()
    row.template_list("CS2STUDIO_UL_sequence", "combo", c, "seq", c, "seq_index", rows=4)
    col = row.column(align=True)
    col.operator(CS2STUDIO_OT_combo_seq_remove.bl_idname, text="", icon='REMOVE')
    col.separator()
    col.operator(CS2STUDIO_OT_combo_seq_move.bl_idname, text="", icon='TRIA_UP').direction = 'UP'
    col.operator(CS2STUDIO_OT_combo_seq_move.bl_idname, text="", icon='TRIA_DOWN').direction = 'DOWN'
    if 0 <= c.seq_index < len(c.seq):
        sq.draw_entry(layout.column(align=True), c.seq[c.seq_index], c.seq_index > 0)


def _draw_selected(layout, context):
    """Clip and sequence of the selected viewmodel."""
    from . import sequence, viewmodel
    rig = viewmodel.rig_of(context.active_object)
    if rig is None:
        return
    held = viewmodel.weapon_of(rig)
    if rig.get("cs2_whole"):
        from . import agent
        agent.draw(layout, context, rig)
        return
    box = layout.box()
    box.label(text="Viewmodel: %s" % (held.name if held is not None else rig.name), icon='OUTLINER_OB_ARMATURE')
    from . import weather
    weather.draw(box, rig)
    sequence.draw_clip(box, rig)


def draw_rail(layout, context):
    from . import studio_browser as sb
    c = state(context)
    ui = context.window_manager.cs2studio_ui
    col = layout.column(align=True)
    col.scale_y = 1.15
    if c.step == 'AGENT':
        agents = sb._catalog(context)["agents"]
        _rail(col, "All Agents", not c.agent_group, "")
        for g in sorted({a["group"] for a in agents}, key=lambda g: (g.startswith("Default"), g)):
            _rail(col, g, c.agent_group == g, g)
    elif c.step == 'GLOVES':
        sb._rail_button(col, "All Gloves", not ui.weapon, "weapon", "", "SKINS", 'VIEW_PAN')
        gl = br.load_index(context).get("gloves") or {}
        for did, info in sorted(gl.items(), key=lambda kv: kv[1][1]):
            sb._rail_button(col, info[1], ui.weapon == "glove:" + did, "weapon", "glove:" + did, "SKINS")
    elif c.step == 'WEAPON':
        sb._rail_button(col, "All Weapons", ui.category in ('ALL', 'GLOVES') and not ui.weapon, "category", "ALL",
                        "SKINS", 'ASSET_MANAGER')
        for ident, name, _d in wl.CATEGORIES:
            sb._rail_button(col, name, ui.category == ident and not ui.weapon, "category", ident, "SKINS",
                            sb.CATEGORY_ICON.get(ident, 'DOT'))
            if ui.category == ident:
                for k, title in wl.shelves(ident):
                    row = col.row(align=True)
                    row.separator(factor=2.0)
                    sb._rail_button(row, title, ui.weapon == k, "weapon", k, "SKINS")


def _rail(col, text, depress, group):
    col.operator(CS2STUDIO_OT_combo_group.bl_idname, text=text, depress=depress).group = group


class CS2STUDIO_OT_combo_group(Operator):
    bl_idname = "cs2studio.combo_group"
    bl_label = "Faction"
    bl_options = {'INTERNAL'}
    bl_description = "Show this faction's agents"

    group: StringProperty()

    def execute(self, context):
        state(context).agent_group = self.group
        return {'FINISHED'}


class CS2STUDIO_OT_combo_wear(Operator):
    bl_idname = "cs2studio.combo_wear"
    bl_label = "Wear"
    bl_options = {'INTERNAL'}
    bl_description = "Set the wear to this exterior"

    value: FloatProperty()

    def execute(self, context):
        c = state(context)
        if c.step == 'GLOVES':
            c.glove_wear = self.value
        else:
            c.weapon_wear = self.value
        return {'FINISHED'}


class CS2STUDIO_OT_combo_clip(Operator):
    bl_idname = "cs2studio.combo_clip"
    bl_label = "Clip"
    bl_options = {'INTERNAL'}
    bl_description = "Play this clip after the import. With Sequence on, add it after the selected clip of the list"

    clip: StringProperty()

    def execute(self, context):
        c = state(context)
        if c.seq_on:
            c.seq.add().clip = self.clip
            at = min(c.seq_index + 1, len(c.seq) - 1)
            c.seq.move(len(c.seq) - 1, at)
            c.seq_index = at
        else:
            c.clip = self.clip
        return {'FINISHED'}


class CS2STUDIO_OT_combo_seq_remove(Operator):
    bl_idname = "cs2studio.combo_seq_remove"
    bl_label = "Remove Clip"
    bl_options = {'INTERNAL'}
    bl_description = "Remove the selected clip from the sequence"

    @classmethod
    def poll(cls, context):
        return len(state(context).seq) > 0

    def execute(self, context):
        c = state(context)
        c.seq.remove(min(c.seq_index, len(c.seq) - 1))
        c.seq_index = max(0, min(c.seq_index, len(c.seq) - 1))
        return {'FINISHED'}


class CS2STUDIO_OT_combo_seq_move(Operator):
    bl_idname = "cs2studio.combo_seq_move"
    bl_label = "Move Clip"
    bl_options = {'INTERNAL'}
    bl_description = "Move the selected clip up or down the sequence"

    direction: EnumProperty(items=[('UP', "Up", ""), ('DOWN', "Down", "")])

    def execute(self, context):
        c = state(context)
        i = c.seq_index
        j = i - 1 if self.direction == 'UP' else i + 1
        if 0 <= i < len(c.seq) and 0 <= j < len(c.seq):
            c.seq.move(i, j)
            c.seq_index = j
        return {'FINISHED'}


class CS2STUDIO_OT_combo_defaults(Operator):
    bl_idname = "cs2studio.combo_defaults"
    bl_label = "CS2 Defaults"
    bl_options = {'INTERNAL'}
    bl_description = "viewmodel_fov 68, viewmodel_offset_x 2.5, viewmodel_offset_y 0, viewmodel_offset_z -1.5, right hand"

    def execute(self, context):
        from . import viewmodel
        ui = context.window_manager.cs2studio_ui_items
        for prop, v in zip(viewmodel.VIEW_PROPS.values(), viewmodel.DEFAULT_VIEW):
            setattr(ui, prop.replace("cs2studio_", ""), v)
        ui.vm_left = False
        ui.vm_command = ""
        return {'FINISHED'}


class CS2STUDIO_OT_combo_console(Operator):
    bl_idname = "cs2studio.combo_console"
    bl_label = "Apply"
    bl_options = {'INTERNAL'}
    bl_description = "Read viewmodel_fov, viewmodel_offset and hand commands from the console line"

    def execute(self, context):
        from . import viewmodel
        ui = context.window_manager.cs2studio_ui_items
        values, clamped, unknown = viewmodel.parse_console(ui.vm_command)
        if not values:
            self.report({'WARNING'}, "No viewmodel_fov, viewmodel_offset or hand commands found")
            return {'CANCELLED'}
        for cmd, v in values.items():
            if cmd == "hand":
                ui.vm_left = (not ui.vm_left) if v == "switch" else v == "left"
            else:
                setattr(ui, viewmodel.VIEW_PROPS[cmd].replace("cs2studio_", ""), v)
        if clamped:
            self.report({'WARNING'}, "Kept in the game's limits: " + ", ".join(clamped))
        return {'FINISHED'}


# ---------------------------------------------------------------------- import

def _weapon_item(context):
    """(item record, charm entry, slab sticker entry) of a combo weapon built from a card."""
    from . import studio_browser as sb
    c = state(context)
    data = br.load_index(context)
    key = c.weapon_key
    did = sb._defindex(data, key)
    if did is None:
        raise RuntimeError("%s is not in the CS2 item list" % wl.display(key))
    stickers = []
    n = tile_count(context)
    if n:
        slots = br.model_slots(context, key, _legacy(context, key, c.weapon_paint, c.model))
        for i in range(n):
            if c.stickers[i]:
                stickers.append({"slot": slots[i]["index"], "sticker_id": c.stickers[i], "wear": c.scrapes[i],
                                 "rotation": 0.0, "offset_x": 0.0, "offset_y": 0.0, "scale": 0.0})
    item = {"defindex": did, "paintindex": c.weapon_paint, "paintwear": c.weapon_wear, "paintseed": c.weapon_seed,
            "stickers": stickers, "keychains": [], "quality": 9 if c.stattrak else 4,
            "killeaterscoretype": 0 if c.stattrak else None, "killeatervalue": c.kills if c.stattrak else None,
            "customname": c.nametag_text if c.nametag else "", "stattrak": c.stattrak,
            "kills": c.kills if c.stattrak else 0}
    kc = (data.get("keychains") or {}).get(c.charm) if takes_charm(context) else None
    slab = br.sticker_by_id(c.slab_sticker) if kc is not None and c.slab_sticker else None
    return item, kc, slab


def import_combo(context):
    """Create the whole combo. Returns (rig, message)."""
    from . import charms, inspect_import, viewmodel
    c = state(context)
    ui = context.window_manager.cs2studio_ui_items
    res = int(context.window_manager.cs2studio_ui.glove_res)
    data = br.load_index(context)
    game = cd.Game.open(br.cs2_root(context))

    glove = None
    if c.glove_source == 'CARD' and c.glove_key:
        item = {"defindex": int(c.glove_key[6:]), "paintindex": c.glove_paint, "paintwear": c.glove_wear,
                "paintseed": c.glove_seed, "stickers": [], "keychains": []}
        glove, _m, _w = inspect_import.import_item(context, item, glove_res=res, uncapped=c.glove_float_unlocked)
    elif c.glove_source == 'LINK':
        kind, item = link_kind(context, c.glove_link)
        if kind != 'GLOVES':
            raise inspect_import.ImportProblem("The glove link is not a link of gloves")
        glove, _m, _w = inspect_import.import_item(context, item, glove_res=res, uncapped=c.glove_float_unlocked)

    if c.weapon_source == 'LINK':
        kind, item = link_kind(context, c.weapon_link)
        if kind != 'WEAPON':
            raise inspect_import.ImportProblem("The weapon link is not a link of a weapon or knife")
        weapon, msg, _w = inspect_import.import_item(context, item, stickers=True, armature=True, charms=True,
                                                     uncapped=c.weapon_float_unlocked)
    else:
        item, kc, slab = _weapon_item(context)
        weapon, msg, _w = inspect_import.import_item(context, item, stickers=True, armature=True, charms=False,
                                                     uncapped=c.weapon_float_unlocked,
                                                     model=c.model)
        if kc is not None:
            charms.import_charm(context, game, weapon, kc, pattern=c.charm_pattern, sticker=slab)

    path = viewmodel.agent_path(context, data)
    # the clips are keyed at the scene's frame rate: the chosen one
    context.scene.render.fps, context.scene.render.fps_base = int(c.fps), 1.0
    rig = viewmodel.import_viewmodel(context, game, weapon, path, glove=glove, camera=ui.viewmodel_camera,
                                     view=(ui.vm_fov, ui.vm_x, ui.vm_y, ui.vm_z), left=ui.vm_left)
    acts = viewmodel.clip_actions(rig)
    have = {a.get("cs2_clip_name") for a in acts}
    entries = [e for e in c.seq if e.clip in have] if c.seq_on else []
    first = entries[0].clip if entries else c.clip
    act = next((a for a in acts if a.get("cs2_clip_name") == first), None)
    if act is not None:
        viewmodel.set_action(context, rig, act)
    if entries:
        sq.restore(context, rig, {"on": True, "index": 0, "tweak": None, "influence": 1.0,
                                  "entries": [{k: getattr(e, k) for k in sq.ENTRY_KEYS} for e in entries]})
    cam = viewmodel.camera_of(rig)
    if cam is not None:
        context.scene.camera = cam
    return rig, msg + ", in first person"


class CS2STUDIO_OT_combo_import(Operator):
    bl_idname = "cs2studio.combo_import"
    bl_label = "Import Viewmodel"
    bl_options = {'REGISTER', 'UNDO'}
    bl_description = "Create the whole combo at once: agent arms, gloves, weapon with stickers and charm, clip and camera"

    @classmethod
    def poll(cls, context):
        return on(context) and weapon_key(context) is not None

    def execute(self, context):
        from . import inspect_import
        from . import studio_browser as sb
        try:
            with context.temp_override(**sb._view3d_override(context)):
                _rig, msg = import_combo(bpy.context)
        except inspect_import.ImportProblem as e:
            self.report({'WARNING'}, str(e))
            return {'CANCELLED'}
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Import failed: %s" % e)
            return {'CANCELLED'}
        self.report({'INFO'}, msg)
        return {'FINISHED'}


classes = (
    CS2STUDIO_ComboSeqEntry,
    CS2STUDIO_Combo,
    CS2STUDIO_OT_combo_pick,
    CS2STUDIO_OT_combo_tile,
    CS2STUDIO_OT_combo_clear,
    CS2STUDIO_OT_combo_group,
    CS2STUDIO_OT_combo_wear,
    CS2STUDIO_OT_combo_clip,
    CS2STUDIO_OT_combo_seq_remove,
    CS2STUDIO_OT_combo_seq_move,
    CS2STUDIO_OT_combo_console,
    CS2STUDIO_OT_combo_defaults,
    CS2STUDIO_OT_combo_import,
)


def register():
    for cls in classes:
        bpy.utils.register_class(cls)
    bpy.types.WindowManager.cs2studio_combo = bpy.props.PointerProperty(type=CS2STUDIO_Combo)


def unregister():
    del bpy.types.WindowManager.cs2studio_combo
    for cls in reversed(classes):
        bpy.utils.unregister_class(cls)
