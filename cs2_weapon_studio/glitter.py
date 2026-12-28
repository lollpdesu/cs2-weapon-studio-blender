"""The size of the glitter flakes on skins, stickers and charms.

csgo_weapon repeats its flakes 2.5 times where it draws the first-person view (the view with a field of view of its own) and
1.75 times everywhere else: when an item is inspected, on the ground, in other players' hands. The size belongs to the
weapon, "cs2_small_glitter", for everything on it; each node remembers the number it is made for. Loose stickers
(csgo_weapon_sticker) always have 2.5; coins, pins, agents and gloves use other shaders without these flakes."""

import bpy
from bpy.props import EnumProperty

BIG, SMALL = 1.75, 2.5
MADE_FOR = "cs2_flakes"
STICKER, TILING = "Glitter Scale", "Glitter Normal"


def _nodes(obj):
    """(node, number it was made for) of the glitter in an object's materials: a sticker's node or the one that tiles a
    skin's flakes."""
    from . import weapon_layer
    for slot in obj.material_slots:
        m = slot.material
        if m is None or m.node_tree is None:
            continue
        for n in m.node_tree.nodes:
            if n.bl_idname == 'ShaderNodeTexImage' and n.label == TILING and n.inputs["Vector"].is_linked:
                tile = n.inputs["Vector"].links[0].from_node
                if tile.bl_idname in ('ShaderNodeVectorMath', 'ShaderNodeMapping'):
                    yield tile, tile.get(MADE_FOR, BIG)
        wrapper = weapon_layer.find_wrapper_node(m)
        if wrapper is not None:
            for n in wrapper.node_tree.nodes:
                if n.get("cs2_slot") is not None and STICKER in n.inputs and _glitters(n):
                    yield n, n.get(MADE_FOR, SMALL)


def _glitters(node):
    """Does the sticker have glitter? (The switch itself is left out of a trimmed sticker.)"""
    return bool(node.get("cs2_glitter"))


def _family(weapon):
    """The weapon and what hangs on it."""
    yield weapon
    for o in weapon.children_recursive:
        if o.type == 'MESH' and o.get("cs2_charm_mesh"):
            yield o


def has(weapon):
    return any(True for o in _family(weapon) for _n in _nodes(o))


def tiled(node, tile):
    """Tile a skin's flakes; the game counts a texture's rows from the top."""
    if node.bl_idname == 'ShaderNodeVectorMath' and node.operation == 'MULTIPLY_ADD':
        node.inputs[1].default_value, node.inputs[2].default_value = (tile, tile, 0.0), (0.0, 1.0 - tile, 0.0)
    elif node.bl_idname == 'ShaderNodeVectorMath':
        node.inputs["Scale"].default_value = tile         # (made by an older version)


def refresh(weapon):
    """Give everything on the weapon its size. Weapons of older projects stay as they are until someone chooses."""
    if weapon is None or weapon.get("cs2_small_glitter") is None:
        return
    want, seen = SMALL if weapon["cs2_small_glitter"] else BIG, set()
    for o in _family(weapon):
        for n, now in list(_nodes(o)):
            if n in seen or abs(now - want) < 1e-6:
                continue
            seen.add(n)
            if n.bl_idname == 'ShaderNodeGroup':
                n.inputs[STICKER].default_value *= want / now
            else:
                tiled(n, (n.inputs[1].default_value[0] if n.operation == 'MULTIPLY_ADD' else n.inputs["Scale"].default_value) * want / now)
            n[MADE_FOR] = want


def set_small(weapon, small):
    weapon["cs2_small_glitter"] = bool(small)
    refresh(weapon)


def weapon_of(obj):
    """The weapon a charm's mesh or armature hangs on, or the object itself."""
    while obj is not None and not obj.get("cs2_weapon"):
        obj = obj.parent
    return obj


# ---------------------------------------------------------------------- UI

def draw(layout, weapon):
    if not has(weapon):
        return
    split = layout.split(factor=0.35, align=True)
    split.label(text="Glitter")
    split.row(align=True).prop(weapon, "cs2studio_glitter", expand=True)


def _get(self):
    return 1 if self.get("cs2_small_glitter") else 0


def _set(self, value):
    from . import own
    for o in _family(self):
        own.make_own(o)
    set_small(self, value == 1)


def register():
    bpy.types.Object.cs2studio_glitter = EnumProperty(
        name="Glitter", get=_get, set=_set, options=set(),
        items=(('BIG', "Big", "Flakes as when you inspect the item in the game", 0), ('SMALL', "Small", "Flakes as in first person", 1)),
        description="The size of the glitter flakes on the skin, its stickers and its charm")


def unregister():
    del bpy.types.Object.cs2studio_glitter
