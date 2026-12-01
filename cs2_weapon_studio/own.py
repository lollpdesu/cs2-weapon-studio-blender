"""Duplicated items: give the copy materials of its own before something on it changes. Replaced materials: remove them.

Blender's Duplicate copies the object and its mesh but shares the materials, so a change on the copy would show on the
original too. Linked duplicates (Alt D) share the mesh on purpose and stay as they are."""

import bpy

from . import weapon_layer

TAGS = ("cs2_source", "cs2_skin_compmat", "cs2_glove_paint", "cs2_stattrak", "cs2_nametag", "cs2_charm_vmat")


def _shared(mat, obj):
    """Is the material also on an object with another mesh?"""
    mine = sum(1 for s in obj.material_slots if s.material == mat)
    if mat.users - int(mat.use_fake_user) <= mine:
        return False
    return any(o.data is not obj.data and any(s.material == mat for s in o.material_slots)
               for o in bpy.data.objects if o != obj and o.type == 'MESH')


def make_own(obj):
    """Copy the materials `obj` shares with other items, with the node groups that hold its values. Returns how many."""
    if obj is None or obj.type != 'MESH':
        return 0
    copies, groups = {}, {}
    for slot in obj.material_slots:
        mat = slot.material
        if mat is None or mat.library is not None or not (
                any(mat.get(t) is not None for t in TAGS) or weapon_layer.find_wrapper_node(mat) is not None):
            continue
        if mat in copies:
            slot.material = copies[mat]
            continue
        if not _shared(mat, obj):
            continue
        new = mat.copy()
        for n in new.node_tree.nodes if new.node_tree is not None else ():
            # a skin's group holds the pattern placement; the sticker group is shared with the gap material
            g = getattr(n, "node_tree", None)
            if g is not None and (g.name.startswith("CS2 Skin |") or g.get(weapon_layer.WRAPPER_TAG)):
                if g not in groups:
                    groups[g] = g.copy()
                n.node_tree = groups[g]
        copies[mat] = new
        slot.material = new
    return len(copies)


def object_mode(context):
    """Leave edit, pose or paint mode: undo only covers added and swapped objects in object mode."""
    if context.object is not None and context.object.mode != 'OBJECT':
        bpy.ops.object.mode_set(mode='OBJECT')


def _ours(x):
    """Did the add-on make this node group or image? (Anything the user added to a material stays in the file.)"""
    return x.library is None and (x.name.startswith(("CS2 ", ".CS2 ")) or any(k.startswith("cs2_") for k in x.keys()))


def remove_unused(materials):
    """Delete replaced materials, with the add-on's node groups and images that nothing else uses."""
    trees, images = [], []

    def collect(tree):
        for n in tree.nodes:
            img, g = getattr(n, "image", None), getattr(n, "node_tree", None)
            if img is not None and img not in images:
                images.append(img)
            if g is not None and g not in trees:
                trees.append(g)
                collect(g)

    for m in dict.fromkeys(materials):
        if m is None or m.users or m.library is not None:
            continue
        if m.node_tree is not None:
            collect(m.node_tree)
        bpy.data.materials.remove(m)
    for g in trees:                  # a group before the groups inside it
        if not g.users and _ours(g):
            bpy.data.node_groups.remove(g)
    for img in images:
        if not img.users and _ours(img):
            bpy.data.images.remove(img)
