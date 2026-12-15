"""Weapon charms (keychains) and sticker slabs, with their armature and a physics swing.

items_game keychain_definitions name each charm's model (pedestal_display_model, a .vmdl under
weapons/keychains/), an optional material override (keychain_material: community charms share one blank
model) and, for souvenir highlight charms, a "base" charm whose model they use.

Every charm model hangs from bone joint1 (the ring) along -Z: joint1 -> joint2 (chain link) -> joint3 (the
charm). The game swings it with cloth physics (a FeModel in the PHYS block); here a small verlet chain does
the same (see the physics section), so the charm swings when the weapon moves on the timeline.

Placement: a console link stores the point the charm hangs from as offset_x/y/z, a point of the weapon model
in inches (Source axes). Without one the weapon's "keychain" attachment is used. The charm keeps the weapon's
axes, so its face looks out of the weapon's side.

The sticker slab (kc_sticker_display_case) is a charm whose material has the weapon sticker feature: its
wrapped sticker goes into sticker slot 0 on its second UV map, centred and covering all of it.
"""

import math

import bpy
import numpy as np
from bpy.app.handlers import persistent
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

from . import anim
from . import charm_mats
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
                charm_mats.update_pattern(game, slot.material, pattern_seed(pattern))


def charm_point(model, legacy, offset=None):
    """The point (Blender, metres, weapon space) the charm hangs from."""
    if offset is not None and any(abs(v) > 1e-6 for v in offset):
        return Vector(importer.to_blender(np.asarray(offset, np.float64)).tolist())
    _name, att = importer._attachment(model, "keychain", legacy)
    if att is None:
        return Vector((0.0, 0.0, 0.0))
    return Vector(importer.to_blender(att[:3, 3]).tolist())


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


def _gap(weapon, point, back, radius, most):
    """How far the mount floats in front of the gun (metres), or 0. Some of the game's hang points lie off the surface,
    the Desert Eagle's by 5.5 mm. Measured straight in (charms hang on the gun's +X side) over the mount's disc: its
    middle touches, and no part of it sinks in by more than a millimetre."""
    me = weapon.data
    bvh = BVHTree.FromPolygons([v.co for v in me.vertices], [tuple(p.vertices) for p in me.polygons])
    far = []
    for i in range(-2, 3):
        for j in range(-2, 3):
            if i * i + j * j <= 4:
                hit = bvh.ray_cast(point + Vector((0.02, i * radius / 2, j * radius / 2)), Vector((-1.0, 0.0, 0.0)), 0.05)[0]
                far.append(point.x - hit.x if hit is not None else 1.0)
    far.sort()
    gap = min(far[len(far) // 2], far[0] + 0.001) - back
    return gap if 0.0003 < gap <= most else 0.0


def settle(weapon, arm, back, radius, most=SNAP_DEFAULT):
    """Put the charm's mount on the gun's surface."""
    point = arm.location.copy()
    arm.location.x -= _gap(weapon, point, back, radius, most)
    arm["cs2_charm_mount"] = (back, radius, most)
    arm["cs2_charm_point"], arm["cs2_charm_at"] = tuple(point), tuple(arm.location)


def resettle(weapon, arm, shift):
    """The gun's mesh was swapped and its hang point moved by `shift`: the charm follows, onto the new surface. One
    that was moved by hand only follows."""
    mount, at = arm.get("cs2_charm_mount"), arm.get("cs2_charm_at")
    if mount is None or at is None or (arm.location - Vector(at)).length > 1e-5:
        arm.location += shift
        return
    arm.location = Vector(arm["cs2_charm_point"]) + shift
    settle(weapon, arm, *mount)


def takes_charm(weapon):
    """Guns hang charms, knives and gloves don't."""
    from . import weapon_slots
    return weapon is not None and weapon.get("cs2_weapon") in weapon_slots.WEAPONS


def import_charm(context, game, weapon, charm, offset=None, pattern=0, sticker=None, physics=True, location=None):
    """Hang a charm on `weapon` (the weapon mesh object), or with weapon None place it on its own at `location`.
    charm: an index entry [name, model, material override, image]. sticker: a sticker index entry for a sticker
    slab, or None. Returns the charm's armature object."""
    name, model_path, override = charm[0], charm[1], charm[2]
    raw = game.read(_model_path(model_path))
    if raw is None:
        raise RuntimeError("charm model not found: %s" % model_path)
    model = md.Model(raw)
    m = _merged_mesh(model)
    if weapon is None:
        point = Vector(location or context.scene.cursor.location)
    elif not takes_charm(weapon):
        raise RuntimeError("charms only hang on guns")
    else:
        wmodel = md.Model(game.read(importer.cd.weapon_model_path(game, importer.ws.folder(weapon["cs2_weapon"]))))
        point = charm_point(wmodel, bool(weapon.get("cs2_legacy_model")), offset)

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
    arm.matrix_basis = Matrix.Translation(point)
    if weapon is not None:
        custom = offset is not None and any(abs(v) > 1e-6 for v in offset)
        settle(weapon, arm, *_mount(m), SNAP_CUSTOM if custom else SNAP_DEFAULT)

    reset_pose(arm)
    arm["cs2_charm"] = model_path
    arm["cs2_perfect_world"] = bool(getattr(game, "perfect_world", False))
    arm["cs2_charm_name"] = name
    arm["cs2_charm_pattern"] = int(pattern)
    obj["cs2_charm_mesh"] = 1

    if sticker is not None:
        _slab_sticker(context, obj, sticker)
    if physics:
        add_physics(context, arm, obj)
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
# The game swings charms with position-based cloth (FeModel): joint1 is pinned, the rest hangs on rods.
# Same idea here, as a small verlet chain stepped on every frame change: the head of joint2 is pinned to the
# charm's armature (which follows the weapon); the head of joint3 and the charm's centre of mass are free
# points on rods of their rest length, pulled by gravity. joint2 and joint3 turn to follow the rods.

SUBSTEPS = 6
SLOSH_RATE, SLOSH_DAMPING, SLOSH_GAIN = 1.8, 0.12, 1.4       # swings per second, share of the critical damping, push
SLOSH_MOST = 0.45             # the surface breaks up beyond this
ITERATIONS = 4
_STATE = {}          # armature name -> dict(ptr, frame, points, previous points, per-frame cache)


def reset_pose(arm):
    """The charm's bones at rest, and no swing carried over: a new charm often gets the name of one deleted before,
    and its saved swing (points where that weapon was) would bend the new charm's bones."""
    _STATE.pop(arm.name, None)
    for pb in arm.pose.bones:
        pb.matrix_basis = Matrix.Identity(4)


def add_physics(context, arm, mesh_obj):
    """Turn on the swing for a charm armature: store the charm's centre of mass in joint3's space."""
    bones = arm.data.bones
    if not all(b in bones for b in CHAIN):
        return False
    vg = mesh_obj.vertex_groups.get("joint3")
    pts = []
    if vg is not None:
        for v in mesh_obj.data.vertices:
            if any(g.group == vg.index and g.weight > 0.5 for g in v.groups):
                pts.append(v.co.copy())
    b3 = bones["joint3"]
    if pts:
        c = sum(pts, Vector()) / len(pts)              # mesh space = armature space (child, identity)
    else:
        c = b3.matrix_local @ Vector((0.0, b3.length, 0.0))
    tip = b3.matrix_local.inverted() @ c
    if tip.length < 1e-5:
        tip = Vector((0.0, 0.005, 0.0))
    arm["cs2_charm_tip"] = list(tip)
    arm.cs2studio_charm.physics = True
    for n in ("joint2", "joint3"):
        arm.pose.bones[n].rotation_mode = 'QUATERNION'
    return True


def _rest_points(arm_mw, arm):
    """World positions of joint2's head (pinned), joint3's head and the centre of mass at rest."""
    b2, b3 = arm.data.bones["joint2"], arm.data.bones["joint3"]
    p2 = arm_mw @ b2.matrix_local.translation
    p3 = arm_mw @ b3.matrix_local.translation
    p4 = arm_mw @ (b3.matrix_local @ Vector(arm["cs2_charm_tip"]))
    return p2, p3, p4


def _step(st, pin, lengths, gravity, damping, dt):
    p3, p4 = st["p"]
    q3, q4 = st["q"]
    g = Vector((0.0, 0.0, -9.81 * gravity)) * (dt * dt)
    keep = 1.0 - damping
    n3 = p3 + (p3 - q3) * keep + g
    n4 = p4 + (p4 - q4) * keep + g
    l23, l34 = lengths
    for _ in range(ITERATIONS):
        d = n3 - pin                                   # rod pinned at joint2's head
        if d.length > 1e-9:
            n3 = pin + d.normalized() * l23
        d = n4 - n3                                    # rod joint3 -> centre of mass (equal masses)
        if d.length > 1e-9:
            corr = d.normalized() * ((d.length - l34) * 0.5)
            n3 = n3 + corr
            n4 = n4 - corr
    d = n3 - pin
    if d.length > 1e-9:
        n3 = pin + d.normalized() * l23
    st["q"] = (p3, p4)
    st["p"] = (n3, n4)


def _swing(rest, head, d0, d1):
    """`rest` (armature space) turned about `head` by the shortest rotation from direction d0 to d1."""
    if d0.length < 1e-9 or d1.length < 1e-9:
        return rest
    q = d0.rotation_difference(d1)
    return Matrix.Translation(head) @ q.to_matrix().to_4x4() @ Matrix.Translation(-head) @ rest


def _pose(arm, arm_mw, p3, p4):
    """Turn joint2 / joint3 (swing only, their twist stays) so their rods point at the simulated points."""
    inv = arm_mw.inverted()
    b1, b2, b3 = (arm.data.bones[n] for n in CHAIN)
    pb1, pb2, pb3 = (arm.pose.bones[n] for n in CHAIN)
    tip = Vector(arm["cs2_charm_tip"])
    # joint1 as currently posed (armature space); joint2 / joint3 rest relative to their parents
    rest2 = pb1.matrix @ (b1.matrix_local.inverted() @ b2.matrix_local)
    head2 = rest2.translation
    rest3_in2 = b2.matrix_local.inverted() @ b3.matrix_local
    m2 = _swing(rest2, head2, (rest2 @ rest3_in2).translation - head2, (inv @ p3) - head2)
    pb2.matrix_basis = rest2.inverted() @ m2
    rest3 = m2 @ rest3_in2
    head3 = rest3.translation
    m3 = _swing(rest3, head3, (rest3 @ tip) - head3, (inv @ p4) - head3)
    pb3.matrix_basis = rest3.inverted() @ m3


def _reset(arm, arm_mw, gravity=1.0, fps=24.0):
    """Start state: the charm already hanging still under gravity (settled from its model pose)."""
    pin, p3, p4 = _rest_points(arm_mw, arm)
    st = {"ptr": arm.as_pointer(), "frame": None, "p": (p3.copy(), p4.copy()), "q": (p3.copy(), p4.copy()),
          "cache": {}, "rel": {}}
    lengths = ((p3 - pin).length, (p4 - p3).length)
    if gravity > 0.0:
        for _ in range(400):
            _step(st, pin, lengths, gravity, 0.08, 1.0 / (fps * SUBSTEPS))
        st["q"] = tuple(v.copy() for v in st["p"])
    return st


def _between(arm, arm_mw, st, frame, part):
    """A moment between two frames, as motion blur asks for: the rods' ends seen from the weapon, blended towards the
    next frame (or carried on from the last one while the next isn't simulated yet)."""
    a, b, c = (st["rel"].get(f) for f in (frame, frame + 1, frame - 1))
    if a is None:
        return
    if b is not None:
        r = [x.lerp(y, part) for x, y in zip(a, b)]
    elif c is not None:
        r = [x + (x - y) * part for x, y in zip(a, c)]
    else:
        r = a
    pin = _rest_points(arm_mw, arm)[0]
    _pose(arm, arm_mw, pin + r[0], pin + r[1])


def update(scene, depsgraph=None):
    """Step every charm with physics to the scene's current frame."""
    frame = scene.frame_current
    part = scene.frame_subframe
    fps = scene.render.fps / max(scene.render.fps_base, 1e-6)
    for arm in [o for o in scene.objects if o.type == 'ARMATURE' and o.get("cs2_charm_tip") is not None]:
        props = arm.cs2studio_charm
        if not props.physics:
            if _STATE.pop(arm.name, None) is not None:
                for n in ("joint2", "joint3"):
                    pb = arm.pose.bones.get(n)
                    if pb is not None:
                        pb.matrix_basis = Matrix.Identity(4)
            continue
        ev = arm.evaluated_get(depsgraph) if depsgraph is not None else arm
        arm_mw = ev.matrix_world.copy()
        st = _STATE.get(arm.name)
        if st is not None and st.get("ptr") != arm.as_pointer():
            st = None                                  # saved for another armature that had this name
        if part > 1e-4:
            if st is not None:
                _between(arm, arm_mw, st, frame, part)
            continue
        if st is None or frame <= scene.frame_start:
            st = _STATE[arm.name] = _reset(arm, arm_mw, props.gravity, fps)
        if st["frame"] == frame:
            pass
        elif st["frame"] is not None and frame == st["frame"] + 1:
            pin, r3, r4 = _rest_points(arm_mw, arm)
            lengths = ((r3 - pin).length, (r4 - r3).length)
            damping = min(max(props.damping, 0.0), 1.0) / SUBSTEPS
            for _ in range(SUBSTEPS):
                _step(st, pin, lengths, props.gravity, damping, 1.0 / (fps * SUBSTEPS))
        elif frame in st["cache"]:
            st["p"], st["q"] = st["cache"][frame]
        else:
            # jumped to a frame that wasn't simulated: start from rest here
            fresh = _reset(arm, arm_mw, props.gravity, fps)
            st["p"], st["q"] = fresh["p"], fresh["q"]
        st["frame"] = frame
        st["cache"][frame] = (tuple(v.copy() for v in st["p"]), tuple(v.copy() for v in st["q"]))
        pin = _rest_points(arm_mw, arm)[0]
        st["rel"][frame] = (st["p"][0] - pin, st["p"][1] - pin)
        _pose(arm, arm_mw, *st["p"])
        _slosh(arm, st, frame, fps, props.gravity)


def _felt_up(st, frame, fps, gravity):
    """The "up" the charm's contents feel: world up against the charm's acceleration (centre of mass, from
    the last simulated frames; two frames averaged so single-frame jolts don't flicker)."""
    tips = [st["cache"].get(frame - k) for k in range(4)]
    accs = []
    for k in range(2):
        a, b, c = tips[k], tips[k + 1], tips[k + 2]
        if a is None or b is None or c is None:
            continue
        accs.append((a[0][1] - b[0][1] * 2.0 + c[0][1]) * (fps * fps))
    acc = sum(accs, Vector()) / len(accs) if accs else Vector()
    up = Vector((0.0, 0.0, 9.81 * max(gravity, 0.01))) + acc
    return up.normalized() if up.length > 1e-6 else Vector((0.0, 0.0, 1.0))


def _slosh(arm, st, frame, fps, gravity):
    """Liquid charms: tilt and agitate the liquid by the charm's motion."""
    mats_ = [s.material for ch in arm.children if ch.type == 'MESH' for s in ch.material_slots
             if s.material is not None and (s.material.get("cs2_expr_g_flTestAgitation") is not None
                                            or s.material.get("cs2_expr_g_vTestGravityDir") is not None)]
    if not mats_:
        return
    # the liquid is a pendulum of its own: pushed by the motion it swings past and back, and calms down slowly
    push = _felt_up(st, frame, fps, gravity)
    gain = SLOSH_GAIN * arm.cs2studio_charm.slosh
    target = Vector((push.x * gain, push.y * gain, push.z))
    states = st.setdefault("up", {})
    up, speed = states.get(frame - 1) or (target, Vector())
    w, dt = 2.0 * math.pi * SLOSH_RATE, 1.0 / (fps * SUBSTEPS)
    for _ in range(SUBSTEPS):
        speed = speed + ((target - up) * (w * w) - speed * (2.0 * SLOSH_DAMPING * w)) * dt
        up = up + speed * dt
    states[frame] = (up, speed)
    lean = Vector((up.x, up.y, max(up.z, 0.0)))
    side = min(math.hypot(lean.x, lean.y) / max(lean.length, 1e-6), 0.77)         # 50 degrees at most from one jolt
    flat = Vector((lean.x, lean.y, 0.0)).normalized() * side
    lean = Vector((flat.x, flat.y, math.sqrt(1.0 - side * side)))
    swing = min(math.hypot(Vector((up.x, up.y)).length, Vector((speed.x, speed.y)).length / w), SLOSH_MOST)
    stirred = (swing, 0.0, math.sqrt(1.0 - swing * swing))
    seed01 = pattern_seed(arm.get("cs2_charm_pattern", 0))
    for m in mats_:
        charm_mats.set_slosh(m, lean, seed01, stirred)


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


class CS2STUDIO_CharmProps(bpy.types.PropertyGroup):
    pattern: bpy.props.IntProperty(name="Pattern", min=0, max=100000, get=_pattern_get, set=_pattern_set,
                                   description="The charm's pattern (0-100000). On many charms it changes the "
                                               "colours, on some the glitter, print or liquid")
    physics: bpy.props.BoolProperty(name="Physics", default=False,
                                    description="Let the charm swing when the weapon moves (simulated on every frame "
                                                "from the scene's start frame)")
    damping: bpy.props.FloatProperty(name="Damping", default=0.15, min=0.0, max=1.0,
                                     description="How quickly the swing calms down")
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
