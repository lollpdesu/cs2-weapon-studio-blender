"""Import a weapon, its StatTrak module and its name tag straight from the CS2 game files.

Weapon models (weapons/models/<weapon>/weapon_*.vmdl_c) embed "body_hd" (CS2) and "body_legacy". Their
attachments "stattrak" / "stattrak_legacy" and "nametag" / "nametag_legacy" (relative to the
weapon_offset bone) place weapons/models/shared/stattrak/stattrak_module.vmdl and
weapons/models/shared/nametag/nametag_module.vmdl, the same way the game does.

Orientation and size match Source2Viewer's glTF export (metres, barrel along -Y) like the sticker
add-on's Console Link import, so both add-ons' models line up.
"""

import bpy
import numpy as np
from mathutils import Matrix

from . import cs2data as cd
from . import materials as mats
from . import meshdata as md
from . import nametag_text as ntext
from . import weapon_list as ws

INCH = 0.0254
STATTRAK_MODEL = "weapons/models/shared/stattrak/stattrak_module.vmdl_c"
STATTRAK_MODEL_KNIFE = "weapons/models/shared/stattrak/stattrak_module_knife.vmdl_c"
NAMETAG_MODEL = "weapons/models/shared/nametag/nametag_module.vmdl_c"

# Source axes (X forward, Y left, Z up) -> Blender (barrel along -Y), without the inch scale
_AXES = np.array([[0.0, 1.0, 0.0], [-1.0, 0.0, 0.0], [0.0, 0.0, 1.0]])


def to_blender(v):
    return (np.asarray(v, np.float64) @ _AXES.T) * INCH


def attachment_matrix(m):
    """Model-space attachment matrix (inches, Source axes) -> Blender object matrix (metres)."""
    out = np.eye(4)
    out[:3, :3] = _AXES @ m[:3, :3] @ _AXES.T
    out[:3, 3] = _AXES @ m[:3, 3] * INCH
    return Matrix(out.tolist())


def _build_mesh(name, m):
    pos = to_blender(m["positions"])
    tris = m["triangles"]
    me = bpy.data.meshes.new(name)
    me.vertices.add(len(pos))
    me.vertices.foreach_set("co", pos.astype(np.float32).ravel())
    me.loops.add(tris.size)
    me.loops.foreach_set("vertex_index", tris.astype(np.int32).ravel())
    me.polygons.add(len(tris))
    me.polygons.foreach_set("loop_start", np.arange(0, tris.size, 3, dtype=np.int32))
    me.polygons.foreach_set("loop_total", np.full(len(tris), 3, np.int32))
    me.polygons.foreach_set("material_index", m["tri_material"].astype(np.int32))
    for i in (0, 1):
        uv = m.get("uv%d" % i)
        if uv is not None:
            layer = me.uv_layers.new(name="TEXCOORD_%d" % i)
            layer.data.foreach_set("uv", uv[tris.ravel()].astype(np.float32).ravel())
    me.update(calc_edges=True)
    me.validate(clean_customdata=False)
    me.polygons.foreach_set("use_smooth", np.ones(len(me.polygons), bool))
    if m.get("normals") is not None and len(me.vertices) == len(pos):
        try:
            me.normals_split_custom_set_from_vertices(to_blender(m["normals"] / INCH).astype(np.float32))
        except Exception:
            pass    # fall back to Blender's own smooth normals
    return me


def _unused_vertices_removed(m):
    """Keep only the vertices the triangles use (meshes split over several buffers)."""
    used = np.unique(m["triangles"])
    if len(used) == len(m["positions"]):
        return m
    remap = np.full(len(m["positions"]), -1, np.int64)
    remap[used] = np.arange(len(used))
    out = dict(m)
    for k in ("positions", "normals", "uv0", "uv1", "bone_idx", "bone_w"):
        if m.get(k) is not None:
            out[k] = m[k][used]
    out["triangles"] = remap[m["triangles"]]
    return out


def _attachment(model, base, legacy):
    """(attachment name, model-space matrix) of e.g. "stattrak" or its legacy variant, or (None, None)."""
    att = model.attachments()
    if legacy and base + "_legacy" in att:
        return base + "_legacy", att[base + "_legacy"]
    return (base, att[base]) if base in att else (None, None)


# ---------------------------------------------------------------------- armature

BONE_LENGTH = 0.02      # metres; Source bones have no length, this only sets their size in the viewport


def _bone_matrix(m):
    """Model-space bone matrix (inches, Source axes) -> Blender armature-space matrix.
    The Blender bone points along the Source bone's X axis (its forward), Z stays Z."""
    y = _AXES @ m[:3, 0]
    z = _AXES @ m[:3, 2]
    x = np.cross(y, z)
    out = np.eye(4)
    out[:3, 0], out[:3, 1], out[:3, 2] = x, y, z
    out[:3, 3] = _AXES @ m[:3, 3] * INCH
    return Matrix(out.tolist())


def _build_armature(context, coll, model, name, skip=()):
    """An armature with the bones of the model's skeleton in their bind pose, without those named in skip."""
    sk = model.info.get("m_modelSkeleton") or {}
    names = sk.get("m_boneName") or []
    parents = sk.get("m_nParent") or []
    mats = model.bone_matrices()
    data = bpy.data.armatures.new(name)
    try:
        data.display_type = 'STICK'
    except TypeError:
        pass
    arm = bpy.data.objects.new(name, data)
    arm.show_in_front = True
    coll.objects.link(arm)

    prev_active = context.view_layer.objects.active
    prev_mode = context.object.mode if context.object else 'OBJECT'
    if prev_mode != 'OBJECT':
        bpy.ops.object.mode_set(mode='OBJECT')
    context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode='EDIT')
    try:
        ebs = data.edit_bones
        for n in names:
            if n in skip:
                continue
            eb = ebs.new(n)
            eb.tail = (0.0, BONE_LENGTH, 0.0)
            eb.matrix = _bone_matrix(mats[n])
            eb.length = BONE_LENGTH
        for i, n in enumerate(names):
            p = parents[i] if i < len(parents) else -1
            if 0 <= p < len(names) and n in ebs and names[p] in ebs:
                ebs[n].parent = ebs[names[p]]
                ebs[n].use_connect = False
    finally:
        bpy.ops.object.mode_set(mode='OBJECT')
        context.view_layer.objects.active = prev_active
    return arm


def _skin(obj, arm, m):
    """Vertex groups from the mesh's bone indices / weights and an Armature modifier."""
    weights(obj, arm, m)
    mod = obj.modifiers.new("Armature", 'ARMATURE')
    mod.object = arm


def weights(obj, arm, m):
    """Vertex groups from the mesh's bone indices / weights."""
    idx, w, names = m.get("bone_idx"), m.get("bone_w"), m.get("bone_names") or []
    if idx is None or not names:
        # no skinning data: the whole mesh follows the first bone
        idx = np.zeros((len(m["positions"]), 4), np.int32)
        w = np.zeros((len(m["positions"]), 4), np.float32)
        w[:, 0] = 1.0
        names = names or [arm.data.bones[0].name]
    groups = {}
    for c in range(idx.shape[1]):
        wc = w[:, c]
        for b in np.unique(idx[wc > 0, c]):
            if b >= len(names) or names[b] not in arm.data.bones:
                continue
            sel = (idx[:, c] == b) & (wc > 0)
            g = groups.get(names[b])
            if g is None:
                g = groups[names[b]] = obj.vertex_groups.new(name=names[b])
            for weight in np.unique(wc[sel]):
                verts = np.nonzero(sel & (wc == weight))[0].tolist()
                g.add(verts, float(weight), 'ADD')


def armature_of(weapon):
    """The armature the weapon was imported with (it deforms the mesh and is its parent), or None."""
    arm = weapon.parent
    if arm is None or arm.type != 'ARMATURE':
        return None
    return arm if any(mod.type == 'ARMATURE' and mod.object == arm for mod in weapon.modifiers) else None


def _to_bone(obj, arm, bone_name, att):
    """Parent a StatTrak / name tag to the bone its attachment hangs on, keeping its place."""
    if arm is None or not bone_name or bone_name not in arm.data.bones:
        return
    bone = arm.data.bones[bone_name]
    obj.parent = arm
    obj.parent_type = 'BONE'
    obj.parent_bone = bone_name
    # a bone child sits at the bone's tail: undo the bone's rest matrix so the attachment matrix applies
    obj.matrix_parent_inverse = (bone.matrix_local @ Matrix.Translation((0.0, bone.length, 0.0))).inverted()
    obj.matrix_basis = attachment_matrix(att)


def load_model(game, key):
    """The weapon's model file, read."""
    path = cd.weapon_model_path(game, ws.folder(key))
    if not path:
        raise RuntimeError("no model found for the %s" % ws.display(key))
    return md.Model(game.read(path))


def body(model, key, legacy):
    """(name of the embedded mesh, is it the legacy one). Knives and the Zeus have a single model."""
    if ws.one_model(key) or len(model.mesh_names) == 1:
        # (the bomb's display is a mesh of its own: read_body takes both)
        return model.mesh_names[0], False
    name = "body_legacy" if legacy else "body_hd"
    if name not in model.mesh_names:
        raise RuntimeError("the %s has no %s model" % (ws.display(key), "legacy" if legacy else "CS2"))
    return name, bool(legacy)


def _stray(m):
    """Triangles without area outside of the gun (the legacy M249 has one 20 cm above it)."""
    corners = m["positions"][m["triangles"]]
    flat = np.linalg.norm(np.cross(corners[:, 1] - corners[:, 0], corners[:, 2] - corners[:, 0]), axis=1) < 3e-6
    if not flat.any() or flat.all():
        return np.zeros(len(flat), bool)
    gun = corners[~flat].reshape(-1, 3)
    return flat & ((corners < gun.min(0) - 0.01) | (corners > gun.max(0) + 0.01)).any((1, 2))


def _look(model, m, name):
    """The mesh with the materials of another material group of the model."""
    groups = {g.get("m_name"): g.get("m_materials") or [] for g in model.info.get("m_materialGroups") or []}
    default, wanted = groups.get("default") or [], groups.get(name) or []
    swap = {a.replace("\\", "/"): b.replace("\\", "/") for a, b in zip(default, wanted)}
    return dict(m, materials=[swap.get(p, p) for p in m["materials"]])


def _with_back(m):
    """The backing of a loose sticker: its two sides lie in the same place in the game, which never turns it round, and both
    show the sticker. Here the back lies a hair behind the front: plain paper with the logo the right way round."""
    back = m["normals"][:, 1] < 0.0
    m = dict(m, positions=m["positions"].copy(), uv0=m["uv0"].copy(), uv1=m["uv1"].copy())
    m["positions"][back, 1] -= 0.02
    m["uv0"][back, 0] = 1.0 - m["uv0"][back, 0]
    m["uv1"][back] -= 8.0                           # far from where the sticker is
    return m


def read_body(model, key, mesh_name, armature=False):
    """The embedded mesh `mesh_name`, without the weapon's loose reload parts and stray triangles."""
    if key == 'c4':
        from .charms import _merged_mesh
        return _merged_mesh(model)
    m = model.mesh(mesh_name)
    if key == ws.BACKING:
        return _with_back(m)
    if key in ws.LOOKS:
        m = _look(model, m, ws.LOOKS[key])
    drop = _stray(m)
    bones = [i for i, n in enumerate(m["bone_names"]) if n in ws.loose_parts(key, armature)]
    if bones and m["bone_idx"] is not None:
        loose = (m["bone_w"] * np.isin(m["bone_idx"], bones)).sum(1) > 0.5
        drop |= loose[m["triangles"]].all(1)
    if not drop.any():
        return m
    used, tri_material = np.unique(m["tri_material"][~drop], return_inverse=True)
    return _unused_vertices_removed(dict(m, triangles=m["triangles"][~drop], tri_material=tri_material.reshape(-1),
                                         materials=[m["materials"][k] for k in used]))


def body_mesh(game, name, m, painted=False, prefer_substrate=True):
    """The weapon's mesh with its materials. painted: the ones a skin will cover stay empty."""
    from . import skin
    me = _build_mesh(name, m)
    for p in m["materials"]:
        if painted and skin.paintable(game, p):
            mat = bpy.data.materials.new(name)
            mat["cs2_source"] = p
            me.materials.append(mat)
        else:
            me.materials.append(mats.build(game, p, prefer_substrate=prefer_substrate))
    return me


def activate_largest(weapon, m):
    """Make the material with the most faces the active one."""
    if len(m["materials"]) > 1:
        counts = np.bincount(m["tri_material"], minlength=len(m["materials"]))
        weapon.active_material_index = int(np.argmax(counts))


def add_module(game, weapon, kind, kills=0, text="", model=None):
    """Put the StatTrak module ('STATTRAK') or the name tag ('NAMETAG') on the weapon, at the weapon's attachment and on
    its bone. Returns the object, or None if the weapon has no place for it."""
    key = weapon["cs2_weapon"]
    model = model or load_model(game, key)
    att_name, att = _attachment(model, "stattrak" if kind == 'STATTRAK' else "nametag",
                                bool(weapon.get("cs2_legacy_model")))
    if att is None:
        return None
    coll = weapon.users_collection[0] if weapon.users_collection else bpy.context.scene.collection
    if kind == 'STATTRAK':
        obj = _stattrak(game, coll, weapon, att, kills, ws.display(key), ws.is_knife(key))
    else:
        obj = _nametag(game, coll, weapon, att, text, ws.display(key))
    _to_bone(obj, armature_of(weapon), model.attachment_bones().get(att_name), att)
    return obj


def import_weapon(context, game, key, legacy=False, stattrak=False, kills=0, nametag=False, text="",
                  prefer_substrate=True, armature=False, painted=False):
    """Create the weapon (and optionally its StatTrak module, name tag and armature) in a new
    collection at the 3D cursor. With an armature the weapon mesh is weighted to its bones and the
    StatTrak / name tag hang on the bone of their attachment. painted: a skin follows, its materials stay empty
    until then. Returns the weapon object."""
    name = ws.display(key)
    model = load_model(game, key)
    mesh_name, legacy = body(model, key, legacy)
    m = read_body(model, key, mesh_name, armature)

    coll = new_collection(context, name)
    weapon = bpy.data.objects.new(name, body_mesh(game, name, m, painted, prefer_substrate))
    coll.objects.link(weapon)
    activate_largest(weapon, m)
    # recognised by the CS2 Weapon Sticker add-on
    weapon["cs2_weapon"] = key
    weapon["cs2_legacy_model"] = legacy
    weapon["cs2_small_glitter"] = False
    from . import weapon_layer
    weapon_layer.setup_gap_materials(weapon)       # invisible until stickers run across it

    created = [weapon]
    if armature:
        arm = _build_armature(context, coll, model, name + " Armature", ws.loose_parts(key, True))
        arm.location = context.scene.cursor.location
        weapon.parent = arm
        _skin(weapon, arm, m)
        created.insert(0, arm)
    else:
        weapon.location = context.scene.cursor.location
    if ws.is_utility(key):
        from . import utility
        utility.finish(game, weapon, arm if armature else None, m)
        created += [o for o in coll.objects if weapon.name in (o.get("cs2_molotov_part"), o.get("cs2_wire_part"))]
    for wanted, kind in ((stattrak, 'STATTRAK'), (nametag, 'NAMETAG')):
        obj = add_module(game, weapon, kind, kills, text, model) if wanted else None
        if obj is not None:
            created.append(obj)

    for o in context.selected_objects:
        o.select_set(False)
    for o in created:
        o.select_set(True)
    context.view_layer.objects.active = weapon
    return weapon


def new_collection(context, name):
    """A new collection in the active one (in the scene's own one if that is hidden or left out of the view layer)."""
    coll = bpy.data.collections.new(name)
    lc = context.view_layer.active_layer_collection
    usable = lc is not None and not lc.exclude and lc.is_visible and lc.collection.library is None
    (lc.collection if usable else context.scene.collection).children.link(coll)
    return coll


def _module_object(coll, weapon, name, me, att):
    obj = bpy.data.objects.new(name, me)
    coll.objects.link(obj)
    obj.parent = weapon
    obj.matrix_parent_inverse = Matrix.Identity(4)
    obj.matrix_basis = attachment_matrix(att)
    return obj


def _stattrak(game, coll, weapon, att, kills, weapon_name, knife=False):
    """The StatTrak module. Knives use their own: six digit quads engraved on the blade."""
    model = md.Model(game.read(STATTRAK_MODEL_KNIFE if knife else STATTRAK_MODEL))
    m = _unused_vertices_removed(model.mesh())
    me = _build_mesh(weapon_name + " StatTrak", m)
    for p in m["materials"]:
        if "_display" in p.rsplit("/", 1)[-1]:
            me.materials.append(mats.build_stattrak_display(game, p, kills))
        else:
            me.materials.append(mats.build(game, p, "StatTrak Module", prefer_substrate=False))
    obj = _module_object(coll, weapon, weapon_name + " StatTrak", me, att)
    obj.cs2studio_module.kind = 'STATTRAK'
    obj.cs2studio_module["kills"] = int(kills)
    return obj


def _nametag(game, coll, weapon, att, text, weapon_name):
    model = md.Model(game.read(NAMETAG_MODEL))
    m = _unused_vertices_removed(model.mesh())
    me = _build_mesh(weapon_name + " Name Tag", m)
    img = ntext.mask_image(text, weapon_name + " Name Tag Text")
    for p in m["materials"]:
        me.materials.append(mats.build_nametag(game, p, img))
    obj = _module_object(coll, weapon, weapon_name + " Name Tag", me, att)
    obj.cs2studio_module.kind = 'NAMETAG'
    obj.cs2studio_module["text"] = text
    return obj
