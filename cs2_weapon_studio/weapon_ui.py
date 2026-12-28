"""Weapons panel: spawn a weapon from the game, import a whole item from a console (inspect) link, and edit
the selected weapon's skin (wear, pattern seed), StatTrak kills and name tag."""

import bpy
import bpy.utils.previews
from bpy.props import BoolProperty, EnumProperty, FloatProperty, IntProperty, PointerProperty, StringProperty
from bpy.types import Operator, Panel, PropertyGroup

from . import anim
from . import browser as br
from . import cs2data as cd
from . import weapon_list as wl

from .gloves import RESOLUTIONS as GLOVE_RES

PANEL_CATEGORY = br.PANEL_CATEGORY


def open_game(context=None, perfect_world=None):
    return cd.Game.open(br.cs2_root(context), perfect_world=perfect_world)


# ====================================================================== weapon icons

_PREVIEWS = {"coll": None, "loaded": False}
_ITEMS = {}          # keeps the enum item strings alive (Blender requires it for dynamic enums)


def load_icons(context):
    """Inventory icons of every weapon (panorama images from the game), cached as PNG files."""
    if _PREVIEWS["loaded"]:
        return
    from . import textures as tx
    if _PREVIEWS["coll"] is None:
        _PREVIEWS["coll"] = bpy.utils.previews.new()
    coll = _PREVIEWS["coll"]
    game = open_game(context)
    for key in wl.WEAPONS:
        if key in coll:
            continue
        try:
            path = tx.icon_file(game, wl.icon_path(key))
        except Exception as e:
            print("CS2 weapons: no icon for", key, e)
            path = None
        if path:
            coll.load(key, path, 'IMAGE')
    _PREVIEWS["loaded"] = True
    _ITEMS.clear()


def _icon_id(key):
    coll = _PREVIEWS["coll"]
    if coll is not None and key in coll:
        return coll[key].icon_id
    return 0


def _weapon_items(self, context):
    cat = getattr(self, "category", "RIFLES") or "RIFLES"
    items = _ITEMS.get(cat)
    if items is None:
        items = [(k, wl.display(k), wl.display(k), _icon_id(k), i) for i, k in enumerate(wl.in_category(cat))]
        if _PREVIEWS["loaded"]:
            _ITEMS[cat] = items
    return items


def _category_update(self, context):
    keys = wl.in_category(self.category)
    if keys:
        self.weapon = keys[0]


# ====================================================================== spawn

class CS2STUDIO_OT_spawn_weapon(Operator):
    bl_idname = "cs2studio.spawn_weapon"
    bl_label = "Spawn Weapon"
    bl_description = "Import a CS2 weapon model from the game files"
    bl_options = {'REGISTER', 'UNDO'}

    category: EnumProperty(name="Category", items=wl.CATEGORIES, default="RIFLES", update=_category_update)
    weapon: EnumProperty(name="Weapon", items=_weapon_items)
    model: EnumProperty(
        name="Model",
        items=[('CS2', "CS2", "The current CS2 model"),
               ('LEGACY', "Legacy", "The legacy model (used by legacy finishes)")],
        default='CS2',
    )
    stattrak: BoolProperty(name="StatTrak", default=False, description="Add the StatTrak module")
    kills: IntProperty(name="Kills", default=0, min=0, max=999999,
                       description="The number shown on the StatTrak display")
    nametag: BoolProperty(name="Name Tag", default=False, description="Add a name tag")
    nametag_text: StringProperty(name="Name", default="", maxlen=20, description="The name tag's text")
    armature: BoolProperty(name="Armature", default=False,
                           description="Also import the weapon's armature: the mesh is weighted to its bones "
                                       "(bolt, magazine, trigger ...) and the StatTrak / name tag follow their bone")

    @classmethod
    def poll(cls, context):
        return context.mode == 'OBJECT'

    def invoke(self, context, event):
        if cd.vpk_path_for(br.cs2_root(context)) is None:
            self.report({'ERROR'}, "Counter-Strike 2 not found. Set its folder in the add-on preferences.")
            return {'CANCELLED'}
        try:
            load_icons(context)
        except Exception as e:
            self.report({'ERROR'}, "Could not read the CS2 game files: %s" % e)
            return {'CANCELLED'}
        if self.weapon not in wl.in_category(self.category):
            _category_update(self, context)
        try:
            return context.window_manager.invoke_props_dialog(self, width=360, title="Spawn Weapon",
                                                              confirm_text="OK")
        except TypeError:     # Blender < 4.1
            return context.window_manager.invoke_props_dialog(self, width=360)

    def draw(self, context):
        layout = self.layout
        layout.prop(self, "category")
        layout.template_icon_view(self, "weapon", show_labels=True, scale=6.0, scale_popup=5.0)
        if self.weapon in wl.WEAPONS:
            layout.label(text=wl.display(self.weapon))
        if not (self.weapon in wl.WEAPONS and wl.one_model(self.weapon)):
            layout.row().prop(self, "model", expand=True)
        row = layout.row(align=True)
        row.prop(self, "stattrak")
        sub = row.row(align=True)
        sub.enabled = self.stattrak
        sub.prop(self, "kills", text="")
        row = layout.row(align=True)
        row.prop(self, "nametag")
        sub = row.row(align=True)
        sub.enabled = self.nametag
        sub.prop(self, "nametag_text", text="")
        layout.prop(self, "armature", toggle=True, icon='ARMATURE_DATA')

    def execute(self, context):
        from . import importer
        if self.weapon not in wl.WEAPONS:
            self.report({'ERROR'}, "Pick a weapon")
            return {'CANCELLED'}
        p = br.prefs(context)
        try:
            importer.import_weapon(
                context, open_game(context), self.weapon, legacy=(self.model == 'LEGACY'),
                stattrak=self.stattrak, kills=self.kills,
                nametag=self.nametag, text=self.nametag_text,
                prefer_substrate=bool(getattr(p, "prefer_substrate", True)),
                armature=self.armature)
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Import failed: %s" % e)
            return {'CANCELLED'}
        return {'FINISHED'}


# ====================================================================== inspect link

class CS2STUDIO_OT_import_link(Operator):
    bl_idname = "cs2studio.import_link"
    bl_label = "Import Inspect Link"
    bl_description = ("Import the item of a CS2 console (inspect) link: the right model, the skin with its wear and "
                      "pattern, StatTrak, name tag and stickers")
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        return context.mode == 'OBJECT'

    def execute(self, context):
        from . import inspect_import, inspect_link
        st = context.window_manager.cs2studio_weapons
        try:
            item = inspect_link.decode(st.link)
        except inspect_link.LinkError as e:
            self.report({'WARNING'}, str(e))
            return {'CANCELLED'}
        from . import viewmodel
        held = viewmodel.rig_of(context.active_object) if st.link_viewmodel else None
        try:
            obj, msg, warn = inspect_import.import_item(context, item, stickers=st.link_stickers,
                                                        armature=st.link_armature or st.link_viewmodel,
                                                        charms=st.link_charms, model=st.link_model,
                                                        perfect_world=st.link_perfect_world,
                                                        glove_res=int(st.link_glove_res))
            if st.link_viewmodel and obj is not None:
                if obj.get("cs2_weapon"):
                    viewmodel.build_for(context, obj)
                    msg += ", in first person"
                elif obj.get("cs2_glove"):
                    # gloves: the viewmodel picks them up (and the selected one wears them now)
                    context.window_manager.cs2studio_ui_items.viewmodel_glove = obj
                    if held is not None:
                        from . import browser
                        from . import cs2data as cd
                        viewmodel.rebuild(context, cd.Game.open(browser.cs2_root(context)), held, glove=obj)
                        msg += ", worn by the viewmodel"
        except inspect_import.ImportProblem as e:
            self.report({'WARNING'}, str(e))
            return {'CANCELLED'}
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Import failed: %s" % e)
            return {'CANCELLED'}
        # stickers clicked in the browser next go onto this weapon
        context.window_manager.cs2studio_browser.target = 'WEAPON'
        self.report({'WARNING'} if warn else {'INFO'}, msg)
        return {'FINISHED'}


class CS2STUDIO_State(PropertyGroup):
    link: StringProperty(name="Inspect Link",
                         description="Paste a console link from CS2 ('csgo_econ_action_preview 00…' with a long hex "
                                     "code). Read offline; old S…A…D… links contain no item data")
    link_stickers: BoolProperty(name="Stickers", default=True, description="Also put the link's stickers on the weapon")
    link_armature: BoolProperty(name="Armature", default=False,
                                description="Also import the weapon's armature (the mesh weighted to its bones)")
    link_viewmodel: BoolProperty(name="Viewmodel", default=False,
                                 description="Weapons: held in first person by the agent picked under Agents, with "
                                             "every first-person clip. Gloves: worn by the viewmodels")
    link_model: EnumProperty(name="Model", default='DEFAULT', items=[('DEFAULT', "Original", "The model the game uses for this finish (legacy finishes: the legacy model)"),
                 ('LEGACY', "Legacy", "Always the legacy (CS:GO) model"),
                 ('CS2', "CS2", "Always the CS2 model")])
    link_perfect_world: BoolProperty(name="Perfect World", default=False,
                                     description="Import the link's item in its Perfect World (China) version: the "
                                                 "skin or gloves, the stickers and the charm")
    link_glove_res: EnumProperty(name="Glove Resolution", default="1024", items=GLOVE_RES)
    link_charms: BoolProperty(name="Charm", default=True,
                              description="Also hang the link's charm (or sticker slab) on the weapon, with physics")


# ====================================================================== charms

_CHARM_ITEMS = []


def _charm_items(self, context):
    if not _CHARM_ITEMS:
        try:
            data = br.load_index(context)
        except Exception:
            data = None
        kcs = (data or {}).get("keychains") or {}
        seen = set()
        for kid, kc in sorted(kcs.items(), key=lambda kv: int(kv[0])):
            # souvenir highlight charms share their base charm's model: list the model once
            key = (kc[1], kc[2])
            if key in seen:
                continue
            seen.add(key)
            _CHARM_ITEMS.append((kid, kc[0], kc[1].rsplit("/", 1)[-1]))
        _CHARM_ITEMS.sort(key=lambda c: c[1].lower())
    return _CHARM_ITEMS or [("NONE", "No charms found", "")]


class CS2STUDIO_OT_add_charm(Operator):
    bl_idname = "cs2studio.add_charm"
    bl_label = "Add Charm"
    bl_description = ("Hang a charm on the selected weapon, with its armature and physics. A sticker slab shows the "
                      "sticker selected in the Sticker Browser")
    bl_options = {'REGISTER', 'UNDO'}
    bl_property = "charm"

    charm: EnumProperty(name="Charm", items=_charm_items)

    @classmethod
    def poll(cls, context):
        from . import charms
        return context.mode == 'OBJECT' and charms.takes_charm(_weapon_of(context.active_object))

    def invoke(self, context, event):
        context.window_manager.invoke_search_popup(self)
        return {'RUNNING_MODAL'}

    def execute(self, context):
        from . import charms
        weapon = _weapon_of(context.active_object)
        data = br.load_index(context)
        charm = ((data or {}).get("keychains") or {}).get(self.charm)
        if weapon is None or charm is None:
            return {'CANCELLED'}
        sticker = None
        if charm[1].endswith("kc_sticker_display_case.vmdl"):
            sticker = br.sticker_by_id(context.window_manager.cs2studio_browser.selected)
        try:
            arm = charms.import_charm(context, open_game(context), weapon, charm, sticker=sticker)
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "Charm import failed: %s" % e)
            return {'CANCELLED'}
        for o in context.selected_objects:
            o.select_set(False)
        arm.select_set(True)
        context.view_layer.objects.active = arm
        return {'FINISHED'}


# ====================================================================== selected weapon: skin, StatTrak, name tag

def _skin_wear_get(self):
    return float(self.get("cs2_skin_wear", 0.0))


def _skin_wear_set(self, value):
    """The wear can't leave the skin's float cap (e.g. 0.06 - 0.80 for Ultraviolet, 0 - 0.08 for Doppler)."""
    from . import anim, own, skin
    value = min(max(float(value), 0.0), 1.0)
    if not self.cs2studio_float_unlocked:
        value = min(max(value, float(self.get("cs2_wear_min", 0.0))), float(self.get("cs2_wear_max", 1.0)))
    if self.get("cs2_glove") and anim.evaluating(self):
        return                              # gloves are baked: no keyframes
    self["cs2_skin_wear"] = value
    if not self.get("cs2_glove") and anim.postponed(self, "wear", "cs2studio_wear", value):
        return
    skin.remember_wear(self, value)
    if self.get("cs2_glove"):
        # gloves bake their maps again: once the value stops changing
        from . import gloves
        gloves.request_bake(self.name)
        return
    _show_wear(self, value)


@anim.handles("wear")
def _show_wear(obj, value):
    from . import own, skin
    if obj.get("cs2_skin_compmat"):
        if abs(float(obj.get("cs2_skin_wear", -1.0)) - value) > 1e-7:
            obj["cs2_skin_wear"] = value
        own.make_own(obj)
        skin.set_wear(obj, value)


def _float_lock_update(self, context):
    """Locking again pulls the wear back inside the float cap."""
    if not self.cs2studio_float_unlocked and (self.get("cs2_skin_compmat") or self.get("cs2_glove")):
        _skin_wear_set(self, self.cs2studio_wear)


def _skin_seed_get(self):
    return int(self.get("cs2_skin_seed", 0))


def _skin_seed_set(self, value):
    from . import anim
    if self.get("cs2_glove") and anim.evaluating(self):
        return
    same = int(self.get("cs2_skin_seed", -1)) == int(value)
    self["cs2_skin_seed"] = int(value)
    if not self.get("cs2_glove") and (same and anim.evaluating(self)
                                      or anim.postponed(self, "pattern", "cs2studio_seed", int(value))):
        return
    if self.get("cs2_glove"):
        if self.get("cs2_glove_seeded"):
            from . import gloves
            gloves.request_bake(self.name)
        return
    try:
        _show_pattern(self, int(value))
    except Exception as e:
        print("CS2 skin: seed change failed:", e)


@anim.handles("pattern")
def _show_pattern(obj, value):
    from . import own, skin
    if obj.get("cs2_skin_compmat"):
        if int(obj.get("cs2_skin_seed", -1)) != value:
            obj["cs2_skin_seed"] = value
        own.make_own(obj)
        # the weapon's own files: Perfect World or not, as it was imported
        skin.set_seed(open_game(perfect_world=bool(obj.get("cs2_perfect_world", False))), obj, value)


def _scrape_node(weapon):
    """The sticker on the browser's active tile."""
    from . import studio_browser
    active = bpy.context.window_manager.cs2studio_ui_items.active
    return studio_browser.sticker_slots(weapon).get(int(active)) if active.isdigit() else None


def _scrape_get(self):
    node = _scrape_node(self)
    return float(node.inputs["Wear"].default_value) if node is not None else 0.0


def _scrape_set(self, value):
    from . import own
    own.make_own(self)
    node = _scrape_node(self)
    if node is not None:
        node.inputs["Wear"].default_value = float(value)


def _glove_res_get(self):
    res = str(self.get("cs2_glove_res", 1024))
    return next((i for i, r in enumerate(GLOVE_RES) if r[0] == res), 1)


def _glove_res_set(self, value):
    from . import gloves
    self["cs2_glove_res"] = int(GLOVE_RES[value][0])
    gloves.request_bake(self.name)


def _pw_get(self):
    return bool(self.get("cs2_perfect_world", False))


def _pw_set(self, value):
    """Switch the weapon's skin between its normal and its Perfect World files."""
    from . import own, skin
    value = bool(value)
    if value == bool(self.get("cs2_perfect_world", False)):
        return
    self["cs2_perfect_world"] = value
    if self.get("cs2_glove"):
        from . import gloves
        gloves.request_bake(self.name, force=True)
        return
    if not self.get("cs2_skin_compmat"):
        return
    own.make_own(self)
    try:
        skin.set_seed(open_game(perfect_world=value), self, int(self.get("cs2_skin_seed", 0)), rebuild=True)
    except Exception as e:
        print("CS2 skin: Perfect World switch failed:", e)


def _kills_get(self):
    return int(self.get("kills", 0))


def _kills_set(self, value):
    from . import anim
    self["kills"] = int(value)
    if not anim.postponed(self.id_data, "kills", "cs2studio_module.kills", int(value)):
        _show_kills(self.id_data, int(value))


def _gun_kills_get(self):
    mod = _module(self, 'STATTRAK')
    return mod.kills if mod is not None else int(self.get("cs2_kills", 0))


def _gun_kills_set(self, value):
    if not anim.postponed(self, "gun kills", "cs2studio_kills", int(value)):
        _show_gun_kills(self, int(value))


@anim.handles("gun kills")
def _show_gun_kills(obj, value):
    mod = _module(obj, 'STATTRAK')
    if mod is not None and mod.kills != value:
        mod["kills"] = value
        _show_kills(mod.id_data, value)


def _gun_charm_get(self):
    charm = next(iter(_charms(self)), None)
    return int(charm.get("cs2_charm_pattern", 0)) if charm is not None else 0


def _gun_charm_set(self, value):
    if not anim.postponed(self, "gun charm", "cs2studio_charm_pattern", int(value)):
        _show_gun_charm(self, int(value))


@anim.handles("gun charm")
def _show_gun_charm(obj, value):
    from . import charms
    charm = next(iter(_charms(obj)), None)
    if charm is not None and int(charm.get("cs2_charm_pattern", -1)) != value:
        charms.set_pattern(bpy.context, charm, value)


def kills_field(weapon, mod):
    """(owner, property) of the kill count's field. Its keyframes belong to the gun, where the timeline shows them;
    1.2.0 put them on the StatTrak module."""
    old = mod.id_data
    return (mod, "kills") if anim.animated(old, "cs2studio_module.kills") else (weapon, "cs2studio_kills")


def charm_field(weapon, charm):
    """(owner, property) of the charm pattern's field: on the gun for its first charm, see kills_field."""
    if charm == next(iter(_charms(weapon)), None) and not anim.animated(charm, "cs2studio_charm.pattern"):
        return weapon, "cs2studio_charm_pattern"
    return charm.cs2studio_charm, "pattern"


@anim.handles("kills")
def _show_kills(obj, value):
    from . import materials as mats
    from . import own
    mod = obj.cs2studio_module
    if int(mod.get("kills", 0)) != value:
        mod["kills"] = value
    own.make_own(obj)
    for slot in obj.material_slots:
        if slot.material is not None and slot.material.get("cs2_stattrak"):
            mats.set_kills(slot.material, value)


def _text_update(self, context):
    from . import materials as mats
    from . import own
    obj = self.id_data
    own.make_own(obj)
    for slot in obj.material_slots:
        if slot.material is not None and slot.material.get("cs2_nametag"):
            mats.set_nametag_text(slot.material, self.text)


class CS2STUDIO_ModuleProps(PropertyGroup):
    kind: EnumProperty(items=[('NONE', "None", ""), ('STATTRAK', "StatTrak", ""), ('NAMETAG', "Name Tag", "")],
                       default='NONE')
    kills: IntProperty(name="Kills", min=0, max=999999, get=_kills_get, set=_kills_set,
                       description="The number shown on the StatTrak display")
    text: StringProperty(name="Name Tag", maxlen=20, update=_text_update, description="The name tag's text")


def _weapon_of(obj):
    """The weapon object for the active object: itself, the parent of a StatTrak/name tag module, or the
    weapon mesh of an imported armature (with an armature the modules hang on its bones)."""
    while obj is not None:
        if obj.get("cs2_weapon") or obj.get("cs2_glove") or obj.get("cs2_trophy"):
            return obj
        held = obj.get("cs2_viewmodel_weapon")          # a viewmodel rig: the weapon it holds
        if isinstance(held, bpy.types.Object) and held.name in bpy.data.objects:
            return held
        if obj.type == 'ARMATURE':
            for ch in obj.children:
                if ch.get("cs2_weapon") or ch.get("cs2_glove"):
                    return ch
        obj = obj.parent
    return None


def _module(weapon, kind):
    owners = [weapon]
    if weapon.parent is not None and weapon.parent.type == 'ARMATURE':
        owners.append(weapon.parent)
    for owner in owners:
        for ch in owner.children:
            mod = getattr(ch, "cs2studio_module", None)
            if mod is not None and mod.kind == kind:
                return mod
    return None


def _charms(weapon):
    return [ch for ch in weapon.children if ch.type == 'ARMATURE' and ch.get("cs2_charm")]


MODULES = {'STATTRAK': "StatTrak™", 'NAMETAG': "Name Tag"}


class CS2STUDIO_OT_toggle_module(Operator):
    bl_idname = "cs2studio.toggle_module"
    bl_label = "StatTrak / Name Tag"
    bl_options = {'REGISTER', 'UNDO', 'INTERNAL'}

    kind: EnumProperty(items=[(k, v, "") for k, v in MODULES.items()])

    @classmethod
    def description(cls, context, props):
        what = "StatTrak module" if props.kind == 'STATTRAK' else "name tag"
        weapon = _weapon_of(context.active_object)
        if weapon is not None and _module(weapon, props.kind) is not None:
            return "Take the %s off the selected weapon" % what
        return "Put a %s on the selected weapon" % what

    def execute(self, context):
        from . import importer, own, replace
        weapon = _weapon_of(context.active_object)
        if weapon is None or weapon.get("cs2_weapon") not in wl.WEAPONS or weapon.library is not None:
            return {'CANCELLED'}
        ui = context.window_manager.cs2studio_ui
        own.object_mode(context)
        mod = _module(weapon, self.kind)
        try:
            if mod is None:
                # the number and the text it had before, else the ones of New Imports
                obj = importer.add_module(open_game(context), weapon, self.kind,
                                          int(weapon.get("cs2_kills", ui.kills)),
                                          weapon.get("cs2_nametag_text", ui.nametag_text))
                if obj is None:
                    return {'CANCELLED'}
            else:
                obj, me = mod.id_data, mod.id_data.data
                if self.kind == 'STATTRAK':
                    weapon["cs2_kills"] = mod.kills
                else:
                    weapon["cs2_nametag_text"] = mod.text
                if context.active_object == obj:
                    weapon.select_set(True)
                    context.view_layer.objects.active = weapon
                used = [m for m in me.materials if m is not None]
                bpy.data.objects.remove(obj)
                if not me.users:
                    bpy.data.meshes.remove(me)
                own.remove_unused(used)
            replace.retitle(br.load_index(context), weapon, int(weapon.get("cs2_paintindex", 0)))
        except Exception as e:
            import traceback
            traceback.print_exc()
            self.report({'ERROR'}, "%s failed: %s" % (MODULES[self.kind], e))
            return {'CANCELLED'}
        return {'FINISHED'}


def module_fields(row, weapon, ui):
    """[StatTrak] kills  [Name Tag] text: the buttons add or remove the parts of the selected weapon. Without a weapon
    (or a part) the fields show what New Imports would give it."""
    for kind, prop, fallback in (('STATTRAK', "kills", "kills"), ('NAMETAG', "text", "nametag_text")):
        mod = _module(weapon, kind) if weapon is not None else None
        sub = row.row(align=True)
        btn = sub.row(align=True)
        btn.enabled = weapon is not None
        btn.operator(CS2STUDIO_OT_toggle_module.bl_idname, text=MODULES[kind], depress=mod is not None).kind = kind
        field = sub.row(align=True)
        field.enabled = mod is not None
        owner, name = (mod, prop) if mod is not None else (ui, fallback)
        if mod is not None and kind == 'STATTRAK':
            owner, name = kills_field(weapon, mod)
        field.prop(owner, name, text="")


class CS2STUDIO_PT_weapons(Panel):
    bl_space_type = 'VIEW_3D'
    bl_region_type = 'UI'
    bl_category = PANEL_CATEGORY
    bl_label = "CS2 Weapons"
    bl_idname = "CS2STUDIO_PT_weapons"
    bl_order = 0

    def draw(self, context):
        from . import charms
        layout = self.layout
        p = br.prefs(context)
        if not cd.vpk_path_for(p.cs2_path if p else ""):
            col = layout.column()
            col.label(text="Counter-Strike 2 not found", icon='ERROR')
            if p is not None:
                row = col.row(align=True)
                row.prop(p, "cs2_path", text="")
                row.operator(br.CS2STUDIO_OT_detect_cs2.bl_idname, text="", icon='VIEWZOOM')
            return
        row = layout.row(align=True)
        row.scale_y = 1.6
        here = context.workspace is not None and context.workspace.get("cs2_studio") is not None
        # the program first; the small button opens (or lays out anew) the CS2 Studio layout in Blender
        row.operator("cs2studio.open_program", icon='WINDOW', text="Open CS2 Studio")
        row.operator("cs2studio.open_studio", icon='FILE_REFRESH' if here else 'WORKSPACE', text="")
        from . import look, repair
        repair.draw(layout, always=False, narrow=True)
        look.draw(layout, context, narrow=True)
        from . import agent
        whole = agent.selected(context, viewmodels=True)
        if whole is not None:
            agent.draw(layout, context, whole)
        layout.operator(CS2STUDIO_OT_spawn_weapon.bl_idname, icon='IMPORT')
        st = context.window_manager.cs2studio_weapons
        box = layout.box()
        col = box.column(align=True)
        col.prop(st, "link", text="", icon='LINKED')
        row = col.row(align=True)
        row.prop(st, "link_stickers", toggle=True)
        row.prop(st, "link_charms", toggle=True)
        row.prop(st, "link_armature", toggle=True, icon='ARMATURE_DATA', text="")
        from . import viewmodel
        if viewmodel.BUILD_HERE:
            row.prop(st, "link_viewmodel", toggle=True, icon='USER', text="")
        col.prop(st, "link_model", text="")
        col.prop(st, "link_perfect_world", toggle=True, icon='WORLD')
        res = col.row(align=True)
        res.label(text="Gloves")
        res.prop(st, "link_glove_res", expand=True)
        sub = row.row(align=True)
        sub.enabled = bool(st.link.strip())
        sub.operator(CS2STUDIO_OT_import_link.bl_idname, text="Import", icon='IMPORT')

        weapon = _weapon_of(context.active_object)
        if weapon is None or whole is not None and weapon.get("cs2_glove"):       # (the agent's box has their gloves)
            return
        box = layout.box()
        box.label(text=weapon.name, icon='OBJECT_DATA')
        from . import weather
        col = box.column(align=True)
        if weapon.get("cs2_glove"):
            row = col.row(align=True)
            row.prop(weapon, "cs2studio_glove_wear", slider=True)
            row.prop(weapon, "cs2studio_float_unlocked", text="",
                     icon='UNLOCKED' if weapon.cs2studio_float_unlocked else 'LOCKED')
            if weapon.get("cs2_glove_seeded"):
                col.prop(weapon, "cs2studio_glove_seed")
            col.row(align=True).prop(weapon, "cs2studio_glove_res", expand=True)
            weather.draw(box, weapon)
            return
        if weapon.get("cs2_skin_compmat"):
            row = col.row(align=True)
            row.prop(weapon, "cs2studio_wear", slider=True)
            row.prop(weapon, "cs2studio_float_unlocked", text="",
                     icon='UNLOCKED' if weapon.cs2studio_float_unlocked else 'LOCKED')
            col.prop(weapon, "cs2studio_seed")
        from . import glitter, trophy, utility
        utility.draw(col, weapon)
        trophy.draw(col, weapon)
        glitter.draw(col, weapon)
        weather.draw(box, weapon)               # after the wear, as in the studio
        if weapon.get("cs2_weapon") in wl.WEAPONS:
            ui = context.window_manager.cs2studio_ui
            module_fields(box.column(align=True), weapon, ui)
        if charms.takes_charm(weapon):
            box.operator(CS2STUDIO_OT_add_charm.bl_idname, icon='LINKED')
        for arm in _charms(weapon):
            col = box.column(align=True)
            row = col.row(align=True)
            row.label(text=arm.get("cs2_charm_name", arm.name), icon='LINKED')
            row.prop(arm.cs2studio_charm, "physics", toggle=True)
            owner, name = charm_field(weapon, arm)
            col.prop(owner, name, text="Pattern")
            if charms.takes_answer(arm):
                col.row(align=True).prop(arm.cs2studio_charm, "answer", expand=True)
                col.prop(arm.cs2studio_charm, "answer_shown", slider=True)
            if arm.cs2studio_charm.physics:
                row = col.row(align=True)
                row.prop(arm.cs2studio_charm, "damping", slider=True)
                row.prop(arm.cs2studio_charm, "gravity")
                if arm.get("cs2_liquid_center"):
                    col.prop(arm.cs2studio_charm, "slosh", slider=True)


# ====================================================================== register

classes = (
    CS2STUDIO_OT_spawn_weapon,
    CS2STUDIO_OT_import_link,
    CS2STUDIO_OT_add_charm,
    CS2STUDIO_OT_toggle_module,
    CS2STUDIO_State,
    CS2STUDIO_ModuleProps,
    CS2STUDIO_PT_weapons,
)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.WindowManager.cs2studio_weapons = PointerProperty(type=CS2STUDIO_State)
    bpy.types.Object.cs2studio_module = PointerProperty(type=CS2STUDIO_ModuleProps)
    bpy.types.Object.cs2studio_wear = FloatProperty(
        name="Wear", min=0.0, max=1.0, precision=4, step=1, get=_skin_wear_get, set=_skin_wear_set,
        description="The skin's wear (float): 0 = Factory New, 1 = fully worn")
    bpy.types.Object.cs2studio_float_unlocked = BoolProperty(
        name="Unlock Float Cap", default=False, update=_float_lock_update,
        description="Allow any wear from 0 to 1, also outside the skin's float cap")
    bpy.types.Object.cs2studio_kills = IntProperty(
        name="StatTrak Kills", min=0, max=999999, get=_gun_kills_get, set=_gun_kills_set,
        description="The number shown on the StatTrak display")
    bpy.types.Object.cs2studio_charm_pattern = IntProperty(
        name="Charm Pattern", min=0, max=100000, get=_gun_charm_get, set=_gun_charm_set,
        description="The charm's pattern (0-100000). On many charms it changes the colours, on some the glitter, "
                    "print or liquid")
    # gloves bake these: no keyframes
    bpy.types.Object.cs2studio_glove_wear = FloatProperty(
        name="Wear", min=0.0, max=1.0, precision=4, step=1, get=_skin_wear_get, set=_skin_wear_set, options=set(),
        description="The finish's wear (float): 0 = Factory New, 1 = fully worn")
    bpy.types.Object.cs2studio_glove_seed = IntProperty(
        name="Pattern", min=0, max=1000, get=_skin_seed_get, set=_skin_seed_set, options=set(),
        description="The finish's pattern seed (paint seed), 0-1000")
    bpy.types.Object.cs2studio_perfect_world = BoolProperty(
        options=set(), name="Perfect World", get=_pw_get, set=_pw_set,
        description="Show this weapon's skin in its Perfect World (China) version (only skins that have one)")
    bpy.types.Object.cs2studio_scrape = FloatProperty(
        name="Scrape", min=0.0, max=1.0, subtype='FACTOR', get=_scrape_get, set=_scrape_set,
        description="How scraped the sticker on the active tile is")
    bpy.types.Object.cs2studio_glove_res = EnumProperty(
        options=set(), name="Glove Resolution", items=GLOVE_RES, get=_glove_res_get, set=_glove_res_set)
    bpy.types.Object.cs2studio_seed = IntProperty(
        name="Pattern", min=0, max=1000, get=_skin_seed_get, set=_skin_seed_set,
        description="The skin's pattern seed (paint seed), 0-1000")


def unregister():
    del bpy.types.Object.cs2studio_seed
    del bpy.types.Object.cs2studio_glove_seed
    del bpy.types.Object.cs2studio_charm_pattern
    del bpy.types.Object.cs2studio_kills
    del bpy.types.Object.cs2studio_glove_wear
    del bpy.types.Object.cs2studio_glove_res
    del bpy.types.Object.cs2studio_scrape
    del bpy.types.Object.cs2studio_perfect_world
    del bpy.types.Object.cs2studio_float_unlocked
    del bpy.types.Object.cs2studio_wear
    del bpy.types.Object.cs2studio_module
    del bpy.types.WindowManager.cs2studio_weapons
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
    if _PREVIEWS["coll"] is not None:
        bpy.utils.previews.remove(_PREVIEWS["coll"])
        _PREVIEWS["coll"] = None
    _PREVIEWS["loaded"] = False
    _ITEMS.clear()
    _CHARM_ITEMS.clear()
