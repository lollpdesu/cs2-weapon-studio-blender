"""Weapon charms (keychains) and sticker slabs, with their armature and a physics swing.

items_game keychain_definitions name each charm's model (pedestal_display_model, a .vmdl under
weapons/keychains/), an optional material override (keychain_material: community charms share one blank
model) and, for souvenir highlight charms, a "base" charm whose model they use.

Every charm model hangs from bone joint1 (the rivet) along -Z: joint1 -> joint2 (chain link) -> joint3 (the
charm). The game swings it with cloth physics; charm_swing.py works out the same three hinges when the weapon
moves on the timeline.

Placement: a console link stores the point the charm hangs from as offset_x/y/z, a point of the weapon model
in inches (Source axes). Without one it hangs at the weapon model's default charm area. The charm's mount lies
flat on the surface there and moves with that part of the weapon (see charm_places.py).

The sticker slab (kc_sticker_display_case) is a charm whose material has the weapon sticker feature: its
wrapped sticker goes into sticker slot 0 on its second UV map, centred and covering all of it.
"""

import json

import bpy
import numpy as np
from bpy.app.handlers import persistent
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

from . import anim
from . import charm_mats
from . import charm_places
from . import charm_swing
from . import importer
from . import materials as mats
from . import meshdata as md

SLAB_MODEL = "weapons/keychains/sticker_display_case/kc_sticker_display_case.vmdl"
CHAIN = ("joint1", "joint2", "joint3")


# ---------------------------------------------------------------------- model

def _merged_mesh(model):
    """All embedded meshes of a charm model as one mesh dict (bone indices into one shared name list)."""
    parts = [importer._unused_vertices_removed(model.mesh(n)) for n in model.mesh_names]
    names, materials = [], []
    out = {k: [] for k in ("positions", "normals", "uv0", "uv1", "bone_idx", "bone_w", "triangles", "tri_material")}
    have = {k: all(p.get(k) is not None for p in parts) for k in ("normals", "uv0", "uv1", "bone_idx")}
    base = 0
    for p in parts:
        n = len(p["positions"])
        out["positions"].append(p["positions"])
        for k in ("normals", "uv0", "uv1"):
            if have[k]:
                out[k].append(p[k])
        if have["bone_idx"]:
            local = []
            for bn in p.get("bone_names") or []:
                if bn not in names:
                    names.append(bn)
                local.append(names.index(bn))
            local = np.asarray(local or [0], np.int64)
            out["bone_idx"].append(local[np.clip(p["bone_idx"], 0, len(local) - 1)])
            out["bone_w"].append(p["bone_w"])
        remap = []
        for mp in p["materials"]:
            if mp not in materials:
                materials.append(mp)
            remap.append(materials.index(mp))
        out["triangles"].append(p["triangles"] + base)
        out["tri_material"].append(np.asarray(remap, np.int32)[p["tri_material"]])
        base += n
    res = {k: (np.concatenate(v) if v else None) for k, v in out.items()}
    for k, ok in have.items():
        if not ok:
            res[k] = None
    if not have["bone_idx"]:
        res["bone_w"] = None
    res["materials"] = materials
    res["bone_names"] = names
    return res


def _model_path(p):
    p = p.replace("\\", "/")
    return p if p.endswith("_c") else p + "_c"


def pattern_seed(pattern):
    """The charm's pattern (0-100000) as the 0..1 value its materials read ($KeychainSeed)."""
    return min(max(int(pattern), 0), 100000) / 100000.0


def takes_answer(arm):
    """The 8 Ball: it says A, B or MID."""
    return "8ball" in str(arm.get("cs2_charm", "")).lower()


def _shake_of(arm):
    """The state of the 8 Ball as its material reads it: the answer comes from 1 to 3 seconds after a shake."""
    shown = min(max(float(arm.get("cs2_charm_shown", 1.0)), 0.0), 1.0)
    return (1.0 + 2.0 * shown, min(max(int(arm.get("cs2_charm_answer", 0)), 0), 2) + 0.5, 0.0, 0.0)


def set_pattern(context, arm, pattern):
    """Re-evaluate the pattern-dependent material values of a charm (hue, brightness, liquid level, ...)."""
    from . import browser as br
    from . import cs2data as cd
    from . import own
    arm["cs2_charm_pattern"] = int(pattern)
    game = cd.Game.open(br.cs2_root(context), perfect_world=arm.get("cs2_perfect_world"))
    for ch in arm.children:
        if ch.type != 'MESH':
            continue
        own.make_own(ch)
        for slot in ch.material_slots:
            if slot.material is not None and slot.material.get("cs2_charm_vmat"):
                charm_mats.update_pattern(game, slot.material, pattern_seed(pattern), _shake_of(arm))


def _moved(offset):
    return offset is not None and any(abs(v) > 1e-6 for v in offset)


SNAP_DEFAULT, SNAP_CUSTOM = 0.012, 0.004      # the furthest a mount is moved in: at the game's point, at a link's own


def _mount(m):
    """(how far the mount reaches behind the charm's origin, its radius), from the part that hangs on joint1."""
    names = m.get("bone_names") or []
    if "joint1" in names and m.get("bone_idx") is not None:
        on = (m["bone_w"] * (m["bone_idx"] == names.index("joint1"))).sum(1) > 0.5
        if on.any():
            p = importer.to_blender(m["positions"][on])
            return float(-p[:, 0].min()), float(np.abs(p[:, 1:]).max())
    return 0.0008, 0.003


def _gap(weapon, mount, back, radius, most):
    """How far the mount floats in front of the gun (metres), or 0: some hang points lie off the surface. Measured
    straight in over the mount's disc: its middle touches, and no part of it sinks in by more than a millimetre."""
    me = weapon.data
    bvh = BVHTree.FromPolygons([v.co for v in me.vertices], [tuple(p.vertices) for p in me.polygons])
    out = mount.to_3x3().col[0].normalized()
    far = []
    for i in range(-2, 3):
        for j in range(-2, 3):
            if i * i + j * j <= 4:
                hit = bvh.ray_cast(mount @ Vector((0.02, i * radius / 2, j * radius / 2)), -out, 0.05)
                far.append(hit[3] - 0.02 if hit[0] is not None else 1.0)
    far.sort()
    gap = min(far[len(far) // 2], far[0] + 0.001) - back
    return gap if 0.0003 < gap <= most else 0.0


def settle(weapon, arm, place, back, radius, most=SNAP_DEFAULT):
    """Hang the charm at a place (charm_places.Place): its mount flat on the gun's surface, moving with that part."""
    mount = charm_places.matrix(place)
    mount.translation -= mount.to_3x3().col[0] * _gap(weapon, mount, back, radius, most)
    size = arm.matrix_basis.to_scale()
    arm.matrix_basis = mount @ Matrix.Diagonal(size.to_4d())
    arm["cs2_charm_mount"] = (back, radius, most)
    arm["cs2_charm_point"], arm["cs2_charm_at"] = importer.to_blender(place.point).tolist(), tuple(arm.location)
    _ride(weapon, arm, place.bone)


BONE_CONSTRAINT = "CS2 Charm Place"


def _ride(weapon, arm, bone):
    """The charm moves with the part of the weapon it hangs on (the slide, the magazine)."""
    con = arm.constraints.get(BONE_CONSTRAINT)
    if con is not None:
        arm.constraints.remove(con)
    rig = importer.armature_of(weapon)
    if rig is None or bone not in rig.data.bones:
        return
    con = arm.constraints.new('ARMATURE')
    con.name = BONE_CONSTRAINT
    con.show_expanded = False
    target = con.targets.new()
    target.target, target.subtarget = rig, bone


def resettle(weapon, arm, model, was, legacy):
    """The gun's mesh was swapped for its other model (read from `model`): the charm moves to the same place on that one.
    One that was moved by hand only follows."""
    a, b = (importer._attachment(model, "keychain", x)[1] for x in (was, legacy))
    shift = b[:3, 3] - a[:3, 3] if a is not None and b is not None else np.zeros(3)
    mount, at = arm.get("cs2_charm_mount"), arm.get("cs2_charm_at")
    if mount is None or at is None or (arm.location - Vector(at)).length > 1e-5:
        arm.location += Vector(importer.to_blender(shift).tolist())
        return
    if mount[2] < SNAP_DEFAULT - 1e-6:          # its link moved it
        place = charm_places.nearest(model, legacy, charm_places.to_game(arm["cs2_charm_point"]) + shift)
    else:
        place = charm_places.default(model, legacy)
    settle(weapon, arm, place, *mount)


def takes_charm(weapon):
    """Guns hang charms, knives and gloves don't."""
    from . import weapon_slots
    return weapon is not None and weapon_slots.takes_charm(weapon.get("cs2_weapon"))


def import_charm(context, game, weapon, charm, offset=None, pattern=0, sticker=None, physics=True, location=None, answer=0):
    """Hang a charm on `weapon` (the weapon mesh object), or with weapon None place it on its own at `location`.
    charm: an index entry [name, model, material override, image]. sticker: a sticker index entry for a sticker
    slab, or None. Returns the charm's armature object."""
    name, model_path, override = charm[0], charm[1], charm[2]
    raw = game.read(_model_path(model_path))
    if raw is None:
        raise RuntimeError("charm model not found: %s" % model_path)
    model = md.Model(raw)
    m = _merged_mesh(model)
    if weapon is not None:
        if not takes_charm(weapon):
            raise RuntimeError("charms only hang on guns")
        gun, legacy = importer.load_model(game, weapon["cs2_weapon"]), bool(weapon.get("cs2_legacy_model"))
        place = charm_places.nearest(gun, legacy, offset) if _moved(offset) else charm_places.default(gun, legacy)

    coll = weapon.users_collection[0] if weapon is not None and weapon.users_collection else context.collection
    me = importer._build_mesh(name, m)
    obj = bpy.data.objects.new(name, me)
    coll.objects.link(obj)

    arm = importer._build_armature(context, coll, model, name + " Armature")
    obj.parent = arm
    importer._skin(obj, arm, m)
    seed01 = pattern_seed(pattern)
    for p in m["materials"]:
        # community charms put their artwork on the shared blank model's single material
        use = override if (override and len(m["materials"]) == 1) else p
        mat = None
        try:
            mat = charm_mats.build(game, use, seed01, arm=arm)
        except Exception as e:
            import traceback
            traceback.print_exc()
            print("CS2 charm: material %s built plainly: %s" % (use, e))
        me.materials.append(mat or mats.build(game, use, prefer_substrate=False))

    # hang it from the weapon: parented to the weapon object (which follows the weapon's armature, if any)
    if weapon is not None:
        arm.parent = weapon
        arm.matrix_parent_inverse = Matrix.Identity(4)
        settle(weapon, arm, place, *_mount(m), SNAP_CUSTOM if _moved(offset) else SNAP_DEFAULT)
    else:
        arm.matrix_basis = Matrix.Translation(Vector(location or context.scene.cursor.location))

    reset_pose(arm)
    arm["cs2_charm"] = model_path
    arm["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))
    arm["cs2_charm_name"] = name
    arm["cs2_charm_pattern"] = int(pattern)
    obj["cs2_charm_mesh"] = 1
    if answer and takes_answer(arm):
        arm["cs2_charm_answer"] = int(answer)
        set_pattern(context, arm, pattern)

    if sticker is not None:
        _slab_sticker(context, obj, sticker)
    if physics:
        add_physics(arm, obj, model)
        context.view_layer.update()
        hang_still(arm, context.scene)
    if weapon is not None:
        from . import glitter
        glitter.refresh(weapon)
    return arm


# ---------------------------------------------------------------------- sticker slab

def _slab_sticker(context, obj, sticker):
    """Put the wrapped sticker into the slab: sticker slot 0 of its sticker material, on the second UV map."""
    from . import browser as br
    from . import weapon_layer
    idx = next((i for i, s in enumerate(obj.material_slots)
                if s.material is not None and s.material.get("cs2_source", "").endswith("kc_sticker_display_case.vmat")),
               None)
    if idx is None:
        return False
    obj.active_material_index = idx
    mat = obj.material_slots[idx].material
    try:
        from . import composite as cp
        from . import cs2data as cd
        from . import slab_label
        game = cd.Game.open(br.cs2_root(context))
        tint = (cp.material_params(game, mat["cs2_source"]) or {}).get("g_tTintMask")
        if isinstance(tint, str):
            mat["cs2_tint_mask"] = tint
        rarity = ((br.load_index(context) or {}).get("sticker_rarity") or {}).get(str(sticker[0]))
        slab_label.apply(game, mat, sticker, rarity)
    except Exception as e:
        import traceback
        traceback.print_exc()
        print("CS2 slab: label not drawn:", e)
    uv_name = obj.data.uv_layers[1].name if len(obj.data.uv_layers) > 1 else obj.data.uv_layers[0].name
    slot = {"x": 0.0, "y": 0.0, "scale": 1.0, "rotation": 0.0}
    weapon_layer.place_sticker(context, obj, None, 1, slot, uv_name, sticker, context.window_manager.cs2studio_browser,
                               wear=0.0, legacy=False, slot_label="Slab")
    obj["cs2_slab_sticker"] = int(sticker[0])
    return True


# ---------------------------------------------------------------------- physics
#
# charm_swing.py works out the three angles of a charm's hinges from the cloth in its model. The charm remembers that
# cloth as numbers ("cs2_charm_chain"), so a scene swings the same without the game. Every frame of the timeline moves
# the swing on from the one before.

DAMPING = 0.15               # the setting that swings like the game
_STATE = {}                  # armature name -> _Moving


class _Moving:
    """What is kept of a swinging charm between two frames."""

    def __init__(self, arm):
        self.ptr, self.frame = arm.as_pointer(), None
        self.swing = charm_swing.Swing(_chain(arm))
        self.cache, self.poses = {}, {}         # frame -> everything that changes, frame -> the three angles
        self.under = None                       # which gun the charm rests on
        self.still = None                       # (for which place, the swing hanging still there)
        self.shown = None                       # (the three angles the bones show, how the bones were turned for them)
        self.dry = None                         # the pattern for which no material has a liquid
        self.level = None                       # what the liquid's surface shows


def _chain(arm):
    """The charm's cloth. A charm hung with an older version gets it from the game, or without the game a plain one."""
    text = arm.get("cs2_charm_chain")
    if text:
        return charm_swing.without_weights(json.loads(text))
    chain = None
    try:
        from . import browser as br
        from . import cs2data as cd
        raw = cd.Game.open(br.cs2_root(bpy.context)).read(_model_path(arm["cs2_charm"]))
        chain = charm_swing.read_chain(md.Model(raw)) if raw is not None else None
    except Exception as e:
        print("CS2 charm: cloth not read:", e)
    if chain is None:
        bones = arm.data.bones
        tip = bones["joint3"].matrix_local @ Vector(arm.get("cs2_charm_tip") or (0.0, 0.02, 0.0))
        chain = charm_swing.plain_chain([np.array(bones[n].matrix_local.translation) / importer.INCH for n in CHAIN],
                                        np.array(tip) / importer.INCH)
    if arm.library is None:
        arm["cs2_charm_chain"] = json.dumps(chain)
    return chain


def _swings(obj):
    return obj.type == 'ARMATURE' and (obj.get("cs2_charm_chain") or obj.get("cs2_charm_tip")) is not None \
        and all(n in obj.pose.bones for n in CHAIN)


def reset_pose(arm):
    """The charm's bones at rest, and no swing carried over: a new charm often gets the name of one deleted before."""
    _STATE.pop(arm.name, None)
    for pb in arm.pose.bones:
        pb.matrix_basis = Matrix.Identity(4)


def add_physics(arm, mesh_obj, model):
    """Turn on the swing for a charm armature."""
    bones = arm.data.bones
    if not all(b in bones for b in CHAIN):
        return False
    # the charm's middle in joint3's space (older versions of the add-on swing by it)
    group = mesh_obj.vertex_groups.get("joint3")
    pts = [v.co for v in mesh_obj.data.vertices
           if group is not None and any(g.group == group.index and g.weight > 0.5 for g in v.groups)]
    tip = bones["joint3"].matrix_local.inverted() @ (sum(pts, Vector()) / len(pts)) if pts else Vector((0.0, 0.02, 0.0))
    arm["cs2_charm_tip"] = list(tip)
    chain = charm_swing.read_chain(model)
    if chain is not None:
        arm["cs2_charm_chain"] = json.dumps(chain)
    arm.cs2studio_charm.physics = True
    return True


def _rest_on_gun(arm, st):
    """Give the swing the side of the gun the charm hangs on, when that changed."""
    weapon = arm.parent
    if weapon is None or weapon.type != 'MESH' or not weapon.get("cs2_weapon"):
        weapon = None
    mount = arm.matrix_parent_inverse @ arm.matrix_basis
    key = weapon and (weapon.data.name, len(weapon.data.vertices), tuple(round(x, 6) for row in mount for x in row))
    if key == st.under:
        return
    st.under = key
    if weapon is None or abs(mount.determinant()) < 1e-12:
        st.swing.rest_on(None, None)
        return
    me = weapon.data
    me.calc_loop_triangles()
    points, tris = np.empty(len(me.vertices) * 3, np.float32), np.empty(len(me.loop_triangles) * 3, np.int32)
    me.vertices.foreach_get("co", points)
    me.loop_triangles.foreach_get("vertices", tris)
    back = np.array(mount.inverted())
    points = (points.reshape(-1, 3) @ back[:3, :3].T + back[:3, 3]) / importer.INCH
    st.swing.rest_on(points, tris.reshape(-1, 3))


def _world(matrix):
    """An object's place in the world, in inches."""
    m = np.array(matrix)
    m[:3, 3] /= importer.INCH
    return m


def _pose(arm, swing, turns):
    """Turn joint1, joint2 and joint3 about their hinges."""
    before = Matrix.Identity(4)
    for name, (at, axis, _lo, _hi), (r, o, _a) in zip(CHAIN, swing.hinges, swing.frames(turns)):
        now = Matrix(np.vstack((np.column_stack((r, (o - r @ at) * importer.INCH)), (0.0, 0.0, 0.0, 1.0))).tolist())
        pb = arm.pose.bones[name]
        if pb.rotation_mode != 'QUATERNION':
            pb.rotation_mode = 'QUATERNION'
        rest = pb.bone.matrix_local
        pb.matrix_basis = rest.inverted() @ before.inverted() @ now @ rest
        before = now


def _hang(arm, world, st, gravity):
    """The swing hanging still where the charm is now."""
    _rest_on_gun(arm, st)
    key = (st.under, gravity, tuple(np.round(world[2, :3], 5)), tuple(np.round(world[:3, :3].ravel(), 3)))
    if st.still is not None and st.still[0] == key:
        st.swing.restore(st.still[1])
        st.swing.place(world)
    else:
        st.swing.settle(world, gravity)
        st.still = (key, st.swing.state())


def _moving(arm):
    st = _STATE.get(arm.name)
    if st is None or st.ptr != arm.as_pointer():        # or saved for another armature that had this name
        st = _STATE[arm.name] = _Moving(arm)
    return st


def hang_still(arm, scene):
    """Show a charm hanging still, as it starts."""
    if not _swings(arm) or not arm.cs2studio_charm.physics:
        return
    st = _moving(arm)
    _hang(arm, _world(arm.matrix_world), st, arm.cs2studio_charm.gravity)
    _show(arm, st, scene.frame_current)


def _show(arm, st, frame):
    st.frame = frame
    st.cache[frame] = st.swing.state()
    turns = st.poses[frame] = st.swing.pose()
    # bones that are set make Blender work out the charm again, so one that hangs still is left alone (many weapons in a scene)
    if st.shown is None or st.shown[0] != turns or st.shown[1] != _turned(arm):
        _pose(arm, st.swing, turns)
        st.shown, st.level = (turns, _turned(arm)), None
    _slosh(arm, st)


def _turned(arm):
    return [tuple(arm.pose.bones[n].rotation_quaternion) for n in CHAIN]


def _between(arm, st, frame, part):
    """A moment between two frames, as motion blur asks for: blended towards the next frame, or carried on from the last
    one while the next isn't simulated yet."""
    a, b, c = (st.poses.get(f) for f in (frame, frame + 1, frame - 1))
    if a is None:
        return
    if b is not None:
        a = tuple(x + (y - x) * part for x, y in zip(a, b))
    elif c is not None:
        a = tuple(x + (x - y) * part for x, y in zip(a, c))
    _pose(arm, st.swing, a)
    st.shown = None


def update(scene, depsgraph=None):
    """Swing every charm with physics on to the scene's current frame."""
    frame, part = scene.frame_current, scene.frame_subframe
    fps = scene.render.fps / max(scene.render.fps_base, 1e-6)
    for arm in [o for o in scene.objects if _swings(o)]:
        props = arm.cs2studio_charm
        if not props.physics:
            if _STATE.pop(arm.name, None) is not None:
                for n in CHAIN:
                    arm.pose.bones[n].matrix_basis = Matrix.Identity(4)
            continue
        st = _moving(arm)
        if part > 1e-4:
            _between(arm, st, frame, part)
            continue
        ev = arm.evaluated_get(depsgraph) if depsgraph is not None else arm
        world = _world(ev.matrix_world)
        if frame <= scene.frame_start or st.frame is None:
            st.cache.clear()
            st.poses.clear()
            _hang(arm, world, st, props.gravity)
        elif frame == st.frame + 1:
            st.swing.move(world, 1.0 / fps, props.gravity, max(props.damping, 0.0) / DAMPING)
        elif frame in st.cache:
            st.swing.restore(st.cache[frame])
        else:                                           # jumped to a frame that wasn't simulated: it starts here
            _hang(arm, world, st, props.gravity)
        _show(arm, st, frame)


def _slosh(arm, st):
    """Charms with a liquid: its surface is level where the charm hangs still, and swings past and back like a pendulum."""
    swing, pattern = st.swing, arm.get("cs2_charm_pattern", 0)
    if swing.world is None or st.dry == pattern:
        return
    level = (pattern, arm.cs2studio_charm.slosh, tuple(np.round(swing.surface_up(), 6)), tuple(np.round(swing.world[:3, :3].ravel(), 6)))
    if level == st.level:
        return
    mats_ = [s.material for ch in arm.children if ch.type == 'MESH' for s in ch.material_slots
             if s.material is not None and (s.material.get("cs2_expr_g_flTestAgitation") is not None
                                            or s.material.get("cs2_expr_g_vTestGravityDir") is not None)]
    if not mats_:
        st.dry = pattern
        return
    st.level = level
    axes = swing.world[:3, :3] / np.maximum(np.linalg.norm(swing.world[:3, :3], axis=0), 1e-9)
    up = Vector((axes @ swing.surface_up()).tolist())
    level = Vector((0.0, 0.0, 1.0))
    up = level + (up - level) * arm.cs2studio_charm.slosh
    up = up.normalized() if up.length > 1e-6 else level
    for m in mats_:
        charm_mats.set_slosh(m, up, pattern_seed(arm.get("cs2_charm_pattern", 0)))


def reset_all():
    _STATE.clear()


@persistent
def _on_frame(scene, depsgraph=None):
    try:
        update(scene, depsgraph)
    except Exception as e:      # never break playback
        print("CS2 charm physics:", e)


@persistent
def _on_load(_dummy=None):
    reset_all()


def _pattern_get(self):
    return int(self.id_data.get("cs2_charm_pattern", 0))


def _pattern_set(self, value):
    from . import anim
    arm = self.id_data
    same = int(arm.get("cs2_charm_pattern", -1)) == int(value)
    arm["cs2_charm_pattern"] = int(value)
    if same and anim.evaluating(arm) or anim.postponed(arm, "charm pattern", "cs2studio_charm.pattern", int(value)):
        return
    try:
        _show_pattern(arm, int(value))
    except Exception as e:
        print("CS2 charm: pattern change failed:", e)


@anim.handles("charm pattern")
def _show_pattern(arm, value):
    set_pattern(bpy.context, arm, value)


def _answer_value(name, default, kind, path):
    """(get, set) of a value of the 8 Ball that can have keyframes, like the pattern."""
    def get(self):
        return type(default)(self.id_data.get(name, default))

    def put(self, value):
        arm = self.id_data
        if arm.get(name, default) == value:
            return
        arm[name] = value
        if not anim.postponed(arm, kind, "cs2studio_charm." + path, value):
            _show_answer(arm, value)
    return {"get": get, "set": put}


@anim.handles("charm answer")
def _show_answer(arm, _value):
    try:
        set_pattern(bpy.context, arm, int(arm.get("cs2_charm_pattern", 0)))
    except Exception as e:
        print("CS2 charm: the answer can't be shown:", e)


class CS2STUDIO_CharmProps(bpy.types.PropertyGroup):
    answer: bpy.props.EnumProperty(name="Answer", items=(("A", "A", "Go A", 2), ("B", "B", "Go B", 1), ("MID", "MID", "Go mid", 0)),
                                   description="What the 8 Ball says. In the game it changes when you shake it",
                                   **_answer_value("cs2_charm_answer", 0, "charm answer", "answer"))
    answer_shown: bpy.props.FloatProperty(name="Answer Shown", min=0.0, max=1.0, subtype='FACTOR',
                                          description="How far the answer has come up in the window. In the game it is gone after "
                                                      "a shake and comes back from the first to the third second. Set keyframes for that",
                                          **_answer_value("cs2_charm_shown", 1.0, "charm answer", "answer_shown"))
    pattern: bpy.props.IntProperty(name="Pattern", min=0, max=100000, get=_pattern_get, set=_pattern_set,
                                   description="The charm's pattern (0-100000). On many charms it changes the "
                                               "colours, on some the glitter, print or liquid")
    physics: bpy.props.BoolProperty(name="Physics", default=False,
                                    description="Let the charm swing when the weapon moves (simulated on every frame "
                                                "from the scene's start frame)")
    damping: bpy.props.FloatProperty(name="Damping", default=0.15, min=0.0, max=1.0,
                                     description="How quickly the swing calms down. 0.15 looks like the game")
    gravity: bpy.props.FloatProperty(name="Gravity", default=1.0, min=0.0, max=5.0,
                                     description="Strength of gravity on the charm")
    slosh: bpy.props.FloatProperty(name="Slosh", default=1.0, min=0.0, max=3.0,
                                   description="How strongly the liquid moves when the charm swings")


def register():
    bpy.utils.register_class(CS2STUDIO_CharmProps)
    bpy.types.Object.cs2studio_charm = bpy.props.PointerProperty(type=CS2STUDIO_CharmProps)
    if _on_frame not in bpy.app.handlers.frame_change_post:
        bpy.app.handlers.frame_change_post.append(_on_frame)
    if _on_load not in bpy.app.handlers.load_post:
        bpy.app.handlers.load_post.append(_on_load)


def unregister():
    for lst, fn in ((bpy.app.handlers.frame_change_post, _on_frame), (bpy.app.handlers.load_post, _on_load)):
        while fn in lst:
            lst.remove(fn)
    del bpy.types.Object.cs2studio_charm
    bpy.utils.unregister_class(CS2STUDIO_CharmProps)
    reset_all()
