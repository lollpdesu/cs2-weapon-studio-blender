"""Textures that are gone: load them again from the game files.

Two things can happen. Something outside the add-on deletes images a sticker still uses (its image nodes are then empty
and the sticker is pink): every sticker keeps the path of its game material, so its images can be read again. Or the
.blend links to the user's texture folder (saved.py) and the files there were deleted or moved: those images know which
texture of the game they are. Only what is missing is filled: an image the user put into a node stays, and so do all
values.
"""

import bpy
from bpy.app.handlers import persistent
from bpy.types import Operator

from . import cs2data as cd
from . import textures as tx
from . import weapon_layer as wl

_LOST = {"key": None, "count": 0, "files": 0}       # for the panels: counted again when images or node groups come or go


def _empty(node):
    """An image node without an image, or with one whose pixels are neither in the .blend nor on the disk."""
    if node.image is None:
        return True
    img = node.image
    return img.source == 'FILE' and img.library is None and img.packed_file is None and not img.has_data and img.size[0] == 0


def _blank(tree):
    return tree is not None and any(n.bl_idname == 'ShaderNodeTexImage' and n.image is None for n in tree.nodes)


def _placed():
    """The sticker groups on weapons and sticker slabs."""
    return [g for g in bpy.data.node_groups if g.get("cs2_sticker_material") and g.get("cs2_nested_sticker") and g.library is None]


def _materials():
    """The materials that are a sticker themselves (planes, the CS2 Studio Sticker panel)."""
    return [m for m in bpy.data.materials if m.get("cs2_sticker_material") and m.library is None and m.cs2studio_sticker.group is not None]


def lost():
    """How many stickers have empty image nodes. Cheap to ask on every redraw."""
    key = (len(bpy.data.images), len(bpy.data.node_groups), len(bpy.data.materials))
    if _LOST["key"] != key:
        _LOST.update(key=key, count=sum(map(_blank, _placed())) + sum(_blank(m.cs2studio_sticker.group) for m in _materials()),
                     files=sum(map(tx.missing, bpy.data.images)))
    return _LOST["count"]


def lost_files():
    """How many textures are linked to files that aren't there any more. As cheap as lost()."""
    lost()
    return _LOST["files"]


def _weapons():
    """(object, material, the material's sticker node) of everything that carries stickers."""
    for obj in bpy.data.objects:
        if obj.type != 'MESH' or obj.library is not None:
            continue
        for slot in obj.material_slots:
            m = slot.material
            node = wl.find_wrapper_node(m) if m is not None and m.library is None else None
            if node is not None:
                yield obj, m, node


def _perfect_world():
    """{sticker group name: True} for the stickers that show their Perfect World version."""
    out = {}
    for obj, _m, node in _weapons():
        for n in node.node_tree.nodes:
            if n.get("cs2_slot") and n.node_tree is not None:
                out[n.node_tree.name] = out.get(n.node_tree.name, False) or bool(obj.get("cs2_perfect_world"))
    for g in _placed():
        if g.get("cs2_perfect_world") is not None:
            out[g.name] = bool(g["cs2_perfect_world"])
    return out


def repair_files(context):
    """Load the textures again whose files are gone. Returns (textures repaired, [problem, ...])."""
    from . import browser as br
    done, problems = 0, []
    for img in [i for i in bpy.data.images if tx.missing(i)]:
        try:
            with cd.force_perfect_world("_pw_" in str(img.get("cs2_texture", ""))):
                ok = tx.restore(img, cd.Game.open(br.cs2_root(context)))
        except Exception as e:
            problems.append("%s: %s" % (img.name, e))
            continue
        done += ok
        if not ok:
            problems.append("%s: not in the game files" % img.name)
    _LOST["key"] = None
    return done, problems


def repair(context):
    """Fill every empty image node of the stickers. Returns (stickers repaired, [problem, ...])."""
    from . import SLOTS, assign_group_images, assign_slot, default_image
    from .materials import AO_IMAGE
    from . import browser as br
    read, done, problems = {}, 0, []

    def images(path, pw):
        if (path, pw) not in read:
            with cd.force_perfect_world(pw):
                read[(path, pw)] = br.load_sticker(context, (0, path, path, "", ""))[1]
        return read[(path, pw)]

    pw = _perfect_world()
    for g in _placed():
        if not any(n.bl_idname == 'ShaderNodeTexImage' and _empty(n) for n in g.nodes):
            continue
        try:
            found = images(g["cs2_sticker_material"], pw.get(g.name, False))
        except Exception as e:
            problems.append("%s: %s" % (g.name, e))
            continue
        kept = {n.name: n.image for n in g.nodes if n.bl_idname == 'ShaderNodeTexImage' and not _empty(n)}
        assign_group_images(g, found)
        for name, img in kept.items():
            g.nodes[name].image = img
        g["cs2_images"] = found
        done += 1

    for m in _materials():
        s = m.cs2studio_sticker
        gone = {n.name for n in s.group.nodes if n.bl_idname == 'ShaderNodeTexImage' and _empty(n)}
        if not gone:
            continue
        try:
            found = images(m["cs2_sticker_material"], False)
        except Exception as e:
            problems.append("%s: %s" % (m.name, e))
            continue
        for slot in SLOTS:
            if gone.intersection(slot.nodes):
                if slot.prop in found:
                    setattr(s, slot.prop, found[slot.prop])       # its update fills the nodes
                else:
                    assign_slot(m, slot.prop)
        done += 1

    # what the weapon's material gives the stickers: where they may be, and the bumps under them
    for obj, m, node in _weapons():
        nt, legacy = m.node_tree, bool(obj.get("cs2_legacy_model"))
        try:
            with cd.force_perfect_world(bool(obj.get("cs2_perfect_world"))):
                mask = nt.nodes.get(wl.MASK_NODE)
                if mask is not None and _empty(mask):
                    wl.connect_mask(context, obj, m, obj.get("cs2_weapon", ""), legacy)
                bumps = nt.nodes.get(wl.MIP_NODE)
                if bumps is not None and _empty(bumps):
                    full = next((n.image for n in nt.nodes if n.bl_idname == 'ShaderNodeTexImage' and n.label == "Normal"
                                 and not _empty(n)), None)
                    bumps.image = (wl._mip_image(full) if full is not None else None) or default_image("normal_std")
                soft = nt.nodes.get(wl.SOFT_AO_NODE)
                if soft is not None and _empty(soft):
                    full = next((n.image for n in nt.nodes if n.bl_idname == 'ShaderNodeTexImage' and n.label == AO_IMAGE
                                 and not _empty(n)), None)
                    soft.image = (wl._mip_image(full, "data") if full is not None else None) or default_image("white")
        except Exception as e:
            problems.append("%s: %s" % (obj.name, e))
    _LOST["key"] = None
    return done, problems


class CS2STUDIO_OT_repair_stickers(Operator):
    bl_idname = "cs2studio.repair_stickers"
    bl_label = "Repair Textures"
    bl_description = ("Load the missing textures and sticker images in this file again from the game files. "
                      "Placement, wear and everything else stays")
    bl_options = {'REGISTER', 'UNDO'}

    def execute(self, context):
        from . import browser as br
        if not br.cs2_root(context):
            self.report({'ERROR'}, "Counter-Strike 2 not found: set its folder in the add-on preferences")
            return {'CANCELLED'}
        if context.window is not None:
            context.window.cursor_set('WAIT')
        try:
            files, problems = repair_files(context)
            done, more = repair(context)
            problems += more
        finally:
            if context.window is not None:
                context.window.cursor_set('DEFAULT')
        for p in problems:
            print("CS2 texture repair:", p)
        fixed = _counts(done, files)
        text = "Repaired " + fixed if fixed else "No texture is missing"
        if problems:
            text = "%s%d could not be repaired (see the system console)" % (text + ", " if fixed else "", len(problems))
        self.report({'WARNING'} if problems else {'INFO'}, text)
        return {'FINISHED'} if fixed else {'CANCELLED'}


def _counts(stickers, files):
    return " and ".join("%d %s%s" % (n, what, "" if n == 1 else "s") for n, what in ((stickers, "sticker"), (files, "texture")) if n)


def draw(layout, always=True, narrow=False):
    """The button; with missing textures also how many. always: also when none is. narrow: one below the other, for
    the sidebar."""
    n, files = lost(), lost_files()
    if not n and not files:
        if always:
            layout.operator(CS2STUDIO_OT_repair_stickers.bl_idname, icon='FILE_REFRESH')
        return
    row = layout.box().column(align=True) if narrow else layout.row(align=True)     # as high as the button alone
    sub = row.row()
    sub.alert = True
    sub.label(text="%d texture%s missing" % (files, " is" if files == 1 else "s are") if files else
              "%d sticker%s lost %s images" % (n, "" if n == 1 else "s", "its" if n == 1 else "their"), icon='ERROR')
    row.operator(CS2STUDIO_OT_repair_stickers.bl_idname, icon='FILE_REFRESH')


@persistent
def _again(*_args):
    _LOST["key"] = None


def _handlers():
    h = bpy.app.handlers
    return h.load_post, h.undo_post, h.redo_post


def register():
    bpy.utils.register_class(CS2STUDIO_OT_repair_stickers)
    for lst in _handlers():
        if _again not in lst:
            lst.append(_again)


def unregister():
    for lst in _handlers():
        while _again in lst:
            lst.remove(_again)
    bpy.utils.unregister_class(CS2STUDIO_OT_repair_stickers)
