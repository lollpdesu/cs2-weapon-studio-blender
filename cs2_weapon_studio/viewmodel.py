"""First-person viewmodel: an agent's arms and sleeves, gloves and an imported weapon on one rig that carries every
first-person clip of that weapon as an action, plus a camera placed like the game's first-person view.

The rig is the agent model's skeleton with the weapon's animated bones added under "wpn". Clips use their own
skeleton (bones in another hierarchy), so they are posed in model space and matched to the rig by bone name; rig
bones a clip leaves out follow their parent. The weapon's and the gloves' own armatures copy the rig's bones of the
same name, so their meshes, modules, stickers and glove bakes keep working as after a normal import."""

import math

import bpy
import numpy as np
from mathutils import Matrix

from . import cs2data as cd
from . import firing
from . import importer
from . import meshdata as md
from . import vmclip as vc
from . import weapon_list as ws

INCH = importer.INCH
_A = importer._AXES

# CS2's default first-person view (viewmodel_presetpos 1): viewmodel_fov 68 (horizontal, for a 4:3 screen),
# viewmodel_offset x 2.5 y 0 z -1.5
DEFAULT_VIEW = (68.0, 2.5, 0.0, -1.5)

ARMS_MESH = "firstperson_default_gloves_arms"
SLEEVES_MESH = "firstperson_sleeves"
# Viewmodels are put together in the program; Blender only shows what one changes on them afterwards. True brings the
# controls for building them (Viewmodel Mode, the Agents section, "Viewmodel" next to inspect links) back.
BUILD_HERE = False
PREFERRED_ACTIONS = ("Inspect 1", "Idle", "Draw")


# ---------------------------------------------------------------------- matrices

def _quat_mats(q):
    """(..., 4) x y z w -> (..., 3, 3)."""
    x, y, z, w = q[..., 0], q[..., 1], q[..., 2], q[..., 3]
    m = np.empty(q.shape[:-1] + (3, 3))
    m[..., 0, 0] = 1 - 2 * (y * y + z * z)
    m[..., 0, 1] = 2 * (x * y - z * w)
    m[..., 0, 2] = 2 * (x * z + y * w)
    m[..., 1, 0] = 2 * (x * y + z * w)
    m[..., 1, 1] = 1 - 2 * (x * x + z * z)
    m[..., 1, 2] = 2 * (y * z - x * w)
    m[..., 2, 0] = 2 * (x * z - y * w)
    m[..., 2, 1] = 2 * (y * z + x * w)
    m[..., 2, 2] = 1 - 2 * (x * x + y * y)
    return m


def _locals(pos, rot, scale):
    """Parent-space transforms (F, B, 4, 4) from a pose."""
    out = np.zeros(pos.shape[:-1] + (4, 4))
    out[..., :3, :3] = _quat_mats(rot) * scale[..., None, None]
    out[..., :3, 3] = pos
    out[..., 3, 3] = 1.0
    return out


def _model_space(local, parents):
    """(F, B, 4, 4) parent space -> model space; parents come before their children."""
    out = np.empty_like(local)
    for b, p in enumerate(parents):
        out[:, b] = out[:, p] @ local[:, b] if 0 <= p < b else local[:, b]
    return out


def _to_armature(m):
    """Model-space matrices (..., 4, 4) in inches and Source axes -> Blender armature space with the bone
    convention of importer._bone_matrix (the bone's Y is the Source bone's X)."""
    y = m[..., :3, 0] @ _A.T
    z = m[..., :3, 2] @ _A.T
    y = y / np.linalg.norm(y, axis=-1, keepdims=True)
    z = z / np.linalg.norm(z, axis=-1, keepdims=True)
    x = np.cross(y, z)
    out = np.zeros(m.shape)
    out[..., :3, 0], out[..., :3, 1], out[..., :3, 2] = x, y, z
    out[..., :3, 3] = (m[..., :3, 3] @ _A.T) * INCH
    out[..., 3, 3] = 1.0
    return out


def _mat_quats(r):
    """(N, 3, 3) rotation -> (N, 4) w x y z, sign kept continuous."""
    n = len(r)
    q = np.empty((n, 4))
    for i in range(n):
        q[i] = Matrix(r[i].tolist()).to_quaternion()[:]
    for i in range(1, n):
        if np.dot(q[i], q[i - 1]) < 0:
            q[i] = -q[i]
    return q


# ---------------------------------------------------------------------- reading

def agent_model(game, path):
    raw = game.read(path if path.endswith("_c") else path + "_c")
    if raw is None:
        raise RuntimeError("agent model not found: %s" % path)
    return md.Model(raw)


def _skin_tone(paths):
    """The skin material among a mesh's materials (the bare forearm)."""
    return next((p for p in paths if "/bare_arms/" in p), None)


def weapon_skeleton(game, key):
    return vc.read_skeleton(game, vc.WEAPON_SKELETONS + vc.skeleton_name(ws.folder(key)) + ".vnmskel")


# ---------------------------------------------------------------------- rig

def _add_weapon_bones(context, rig, wsk, helper=None, free=False):
    """Bones of the weapon skeleton under the rig's "wpn" bone, at the weapon's reference pose. Returns
    {weapon bone name: rig bone name}. free: they stand beside the others instead. helper: one more bone, for what the clips say beside the movement
    (the bomb's display and lamp, the molotov's fire)."""
    from . import utility
    data = rig.data
    wpn = data.bones.get("wpn") if not free else None
    # the rig's wpn rest back in Source model space, so the weapon chain composes in Source space
    wpn_src = _from_armature(np.array(wpn.matrix_local)) if wpn is not None else np.eye(4)
    local = _locals(wsk.ref_pos[None], wsk.ref_rot[None], wsk.ref_scale[None])
    model = _model_space(local, wsk.parents)[0]
    names = {}
    prev = context.view_layer.objects.active
    context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='EDIT')
    try:
        ebs = data.edit_bones
        for i, n in enumerate(wsk.bones):
            name = n if n not in ebs else "weapon_" + n
            eb = ebs.new(name)
            eb.tail = (0.0, importer.BONE_LENGTH, 0.0)
            eb.matrix = Matrix(_to_armature((wpn_src @ model[i])[None])[0].tolist())
            eb.length = importer.BONE_LENGTH
            names[n] = name
        for i, n in enumerate(wsk.bones):
            p = wsk.parents[i]
            parent = names[wsk.bones[p]] if p >= 0 else ("wpn" if wpn is not None else None)
            if parent:
                ebs[names[n]].parent = ebs[parent]
                ebs[names[n]].use_connect = False
        if helper:
            eb = ebs.new(helper)
            eb.tail = (0.0, importer.BONE_LENGTH, 0.0)
            eb.use_deform = False
    finally:
        bpy.ops.object.mode_set(mode='OBJECT')
        context.view_layer.objects.active = prev
    if helper:
        data.bones[helper].hide = True
    return names


def _from_armature(b):
    """Inverse of _to_armature for one matrix: Blender bone matrix -> Source model-space matrix."""
    m = np.eye(4)
    x_src = _A.T @ b[:3, 1]           # the bone's Y is the Source X
    z_src = _A.T @ b[:3, 2]
    y_src = np.cross(z_src, x_src)
    m[:3, 0], m[:3, 1], m[:3, 2] = x_src, y_src, z_src
    m[:3, 3] = (_A.T @ b[:3, 3]) / INCH
    return m


def _rest(rig):
    """{bone: (armature-space rest, parent name or None)} in hierarchy order."""
    out = {}
    for b in rig.data.bones:
        out[b.name] = (np.array(b.matrix_local), b.parent.name if b.parent else None)
    return out


def _bone_order(rig):
    order = []

    def walk(b):
        order.append(b.name)
        for c in b.children:
            walk(c)
    for b in rig.data.bones:
        if b.parent is None:
            walk(b)
    return order


# ---------------------------------------------------------------------- clips -> actions

def _clip_targets(clip, vsk, wsk, wnames):
    """{rig bone: ((F, 4, 4) armature-space pose without scale, (F,) the bone's own scale)} for the bones the clip
    moves. Scale stays out of the poses (a part hidden at scale 0 would have no orientation); Blender passes each
    bone's scale on to its children as the game does."""
    if clip.pos.shape[1] != len(vsk.bones):
        raise ValueError("clip %s does not match the viewmodel skeleton" % clip.name)
    vm = _model_space(_locals(clip.pos, clip.rot, np.ones_like(clip.scale)), vsk.parents)
    out = {n: (_to_armature(vm[:, i]), clip.scale[:, i]) for i, n in enumerate(vsk.bones)}
    sec = next((s for s in clip.secondary if wsk is not None and s.skeleton.endswith(wsk.name.rsplit("/", 1)[-1])),
               None)
    if sec is not None and "wpn" in vsk.bones and sec.pos.shape[1] == len(wsk.bones):
        wpn = vm[:, vsk.bones.index("wpn")]
        frames = min(len(wpn), sec.frames)
        wm = _model_space(_locals(sec.pos, sec.rot, np.ones_like(sec.scale)), wsk.parents)[:frames]
        for i, n in enumerate(wsk.bones):
            out[wnames[n]] = (_to_armature(wpn[:frames] @ wm[:, i]), sec.scale[:frames, i])
    return out


def _write_action(rig, name, targets, frames, step, rest, order):
    """An action with location / rotation / scale keys for every bone in targets."""
    act = bpy.data.actions.new(name)
    act.use_fake_user = True
    (rig.animation_data or rig.animation_data_create()).action = act      # keys can only be added to an assigned action
    poses = {}
    eye = np.broadcast_to(np.eye(4), (frames, 4, 4))
    x = 1.0 + np.arange(frames) * step
    for bone in order:
        mat_rest, parent = rest[bone]
        parent_pose = poses.get(parent) if parent else None
        parent_rest = rest[parent][0] if parent else np.eye(4)
        local_rest = np.linalg.inv(parent_rest) @ mat_rest
        target = targets.get(bone)
        if target is None:
            poses[bone] = (parent_pose if parent_pose is not None else eye) @ local_rest
            continue
        t, s = target

        def fit(a):
            return a[:frames] if len(a) >= frames else np.concatenate([a, np.repeat(a[-1:], frames - len(a), 0)])
        t, s = fit(t), fit(s)
        poses[bone] = t
        rel = t if parent_pose is None else np.linalg.inv(parent_pose) @ t
        basis = np.linalg.inv(local_rest) @ rel
        loc = basis[:, :3, 3]
        rot = _mat_quats(basis[:, :3, :3])
        scale = np.repeat(s[:, None], 3, axis=1)
        path = 'pose.bones["%s"].' % bone
        for prop, arr in (("location", loc), ("rotation_quaternion", rot), ("scale", scale)):
            for i in range(arr.shape[1]):
                fc = act.fcurve_ensure_for_datablock(rig, path + prop, index=i, group_name=bone)
                fc.keyframe_points.add(frames)
                co = np.empty(frames * 2, np.float32)
                co[0::2] = x
                co[1::2] = arr[:, i]
                fc.keyframe_points.foreach_set("co", co)
                fc.keyframe_points.foreach_set("interpolation", np.full(frames, 1, np.int32))   # LINEAR (2 is BEZIER)
                fc.update()
    act.use_frame_range = True
    act.frame_start, act.frame_end = 1.0, max(2.0, x[-1])
    return act


def import_clips(context, game, rig, key, wnames):
    """Every first-person clip of the weapon as an action on the rig. Returns [(action, clip)]."""
    vsk = vc.read_skeleton(game, vc.VIEWMODEL_SKELETON)
    wsk = weapon_skeleton(game, key)
    paths = vc.weapon_clips(game, vc.skeleton_name(ws.folder(key)))
    rest = _rest(rig)
    order = _bone_order(rig)
    scene_fps = context.scene.render.fps / context.scene.render.fps_base
    out = []
    for path, nice in zip(paths, vc.nice_names(paths)):
        try:
            clip = vc.read_clip(game, path)
            targets = _clip_targets(clip, vsk, wsk, wnames)
        except (ValueError, FileNotFoundError):
            continue
        frames = clip.frames
        step = scene_fps / clip.fps
        act = _write_action(rig, "%s %s" % (ws.display(key), nice), targets, frames, step, rest, order)
        if key == "c4":
            from . import utility
            utility.key_clip(game, rig, act, path, frames, step)
        elif key == "molotov":
            from . import molotov
            molotov.key_clip(rig, act, path, frames, step, clip.fps)
        try:
            firing.write_moments(game, act, clip, key, path, scene_fps)
        except (ValueError, KeyError, OSError) as e:        # a clip without its sounds is still a clip
            print("CS2 clip events", path, e)
        act["cs2_clip"] = path
        act["cs2_clip_name"] = nice
        out.append((act, clip))
    return out


def set_action(context, rig, act):
    """Show one clip: the rig plays it and the scene's frame range fits it."""
    ad = rig.animation_data or rig.animation_data_create()
    for pb in rig.pose.bones:          # bones this clip does not move stand at rest, not where the last clip left them
        pb.location = (0.0, 0.0, 0.0)
        pb.rotation_quaternion = (1.0, 0.0, 0.0, 0.0)
        pb.scale = (1.0, 1.0, 1.0)
    ad.action = act
    ad.action_blend_type = 'REPLACE'
    ad.action_influence = 1.0
    slots = getattr(act, "slots", None)
    if slots and getattr(ad, "action_slot", None) is None and len(slots):
        ad.action_slot = slots[0]
    scene = context.scene
    scene.frame_start = int(act.frame_start)
    scene.frame_end = int(math.ceil(act.frame_end))
    firing.changed(rig, scene)
    scene.frame_set(scene.frame_start)


# ---------------------------------------------------------------------- following the rig

def follow(arm, rig, names=None):
    """Bones of another armature copy the rig's bones (world space): those in names {bone: rig bone}, or with
    names None every bone the rig has by the same name."""
    for pb in arm.pose.bones:
        target = pb.name if names is None else names.get(pb.name)
        if target is None or target not in rig.data.bones:
            continue
        c = pb.constraints.get("CS2 Viewmodel") or pb.constraints.new('COPY_TRANSFORMS')
        c.name = "CS2 Viewmodel"
        c.target = rig
        c.subtarget = target


# ---------------------------------------------------------------------- twist bones

def _murmur2(data, seed=0x31415926):
    """Source 2's bone name hash (MurmurHash2 of the lower-case name)."""
    m, h, n = 0x5BD1E995, (seed ^ len(data)) & 0xFFFFFFFF, len(data)
    i = 0
    while n >= 4:
        k = int.from_bytes(data[i:i + 4], "little")
        k = (k * m) & 0xFFFFFFFF
        k ^= k >> 24
        k = (k * m) & 0xFFFFFFFF
        h = ((h * m) & 0xFFFFFFFF) ^ k
        i += 4
        n -= 4
    if n == 3:
        h ^= data[i + 2] << 16
    if n >= 2:
        h ^= data[i + 1] << 8
    if n >= 1:
        h = ((h ^ data[i]) * m) & 0xFFFFFFFF
    h ^= h >> 13
    h = (h * m) & 0xFFFFFFFF
    return h ^ (h >> 15)


def _walk(v):
    if isinstance(v, dict):
        yield v
        for x in v.values():
            yield from _walk(x)
    elif isinstance(v, list):
        for x in v:
            yield from _walk(x)


def twist_constraints(model):
    """[(twist bone, bone it follows, weight)] from the model's tilt-twist constraints (around the bone's length)."""
    text = (model.info.get("m_modelInfo") or {}).get("m_keyValueText") or ""
    if "CTiltTwistConstraint" not in text:
        return []
    try:
        kv = cd.parse_kv3_text(text)
    except Exception:
        return []
    names = {_murmur2(n.lower().encode()): n for n in (model.info.get("m_modelSkeleton") or {}).get("m_boneName") or []}
    out = []
    for c in _walk(kv):
        if c.get("_class") != "CTiltTwistConstraint" or c.get("m_nSlaveAxis", 0) != 0:
            continue
        targets = c.get("m_targets") or []
        if not targets:
            continue
        target = names.get(int(targets[0].get("m_nBoneHash", 0)))
        for s in c.get("m_slaves") or []:
            slave = names.get(int(s.get("m_nBoneHash", 0)))
            if slave and target:
                out.append((slave, target, float(s.get("m_flWeight", 1.0))))
    return out


def add_twists(rig, model):
    """Twist bones turn with a share of the bone they follow, like the game's tilt-twist constraints. The share
    comes from the other bone's twist around its length (swing-twist), through a simple driver expression."""
    count = 0
    for slave, target, weight in twist_constraints(model):
        pb = rig.pose.bones.get(slave)
        if pb is None or target not in rig.pose.bones:
            continue
        if pb.parent is not None and pb.parent.name == target:
            continue        # twist against the bone it hangs on: its reference (the shoulder) is never posed here
        pb.rotation_mode = 'YXZ'
        pb.driver_remove("rotation_euler", 1)
        fc = pb.driver_add("rotation_euler", 1)
        drv = fc.driver
        drv.type = 'SCRIPTED'
        var = drv.variables.new()
        var.name = "twist"
        var.type = 'TRANSFORMS'
        t = var.targets[0]
        t.id = rig
        t.bone_target = target
        t.transform_type = 'ROT_Y'
        t.rotation_mode = 'SWING_TWIST_Y'
        t.transform_space = 'LOCAL_SPACE'
        drv.expression = "twist * %.4f" % weight
        count += 1
    return count


# ---------------------------------------------------------------------- meshes

def _mesh_object(context, coll, rig, game, name, m, materials=None):
    me = importer._build_mesh(name, m)
    for p in m["materials"]:
        mat = (materials or {}).get(p)
        if mat is None:
            from . import materials as mats
            mat = mats.build(game, p)
        me.materials.append(mat)
    obj = bpy.data.objects.new(name, me)
    coll.objects.link(obj)
    obj.parent = rig
    importer._skin(obj, rig, m)
    return obj


def _part(m, keep):
    """The triangles of a mesh whose material passes keep(path), with unused vertices dropped."""
    idx = [i for i, p in enumerate(m["materials"]) if keep(p)]
    if not idx:
        return None
    sel = np.isin(m["tri_material"], idx)
    remap = {old: new for new, old in enumerate(idx)}
    out = dict(m)
    out["triangles"] = m["triangles"][sel]
    out["tri_material"] = np.array([remap[t] for t in m["tri_material"][sel]], np.int32)
    out["materials"] = [m["materials"][i] for i in idx]
    return importer._unused_vertices_removed(out)


def _glove_forearms(context, coll, game, glove, skin_tone, title):
    """The glove model's bare forearms with the agent's skin, deformed like the gloves."""
    garm = glove.parent if glove.parent and glove.parent.type == 'ARMATURE' else None
    from . import browser
    info = (browser.load_index(context).get("gloves") or {}).get(str(glove.get("cs2_glove")))
    model_path = info[2] if info else None
    if not model_path or garm is None:
        return None
    raw = game.read(model_path if model_path.endswith("_c") else model_path + "_c")
    if raw is None:
        return None
    model = md.Model(raw)
    name = "viewmodel" if "viewmodel" in model.mesh_names else model.mesh_names[0]
    m = _part(model.mesh(name), lambda p: "/bare_arms/" in p)
    if m is None:
        return None
    from . import materials as mats
    skin = mats.build(game, skin_tone) if skin_tone else None
    obj = _mesh_object(context, coll, garm, game, title + " Forearms", m,
                       {p: skin for p in m["materials"]} if skin else None)
    return obj


# ---------------------------------------------------------------------- camera

# the game's limits for the console values (read from client.dll: the convars' min / max)
LIMITS = {"viewmodel_fov": (60.0, 68.0), "viewmodel_offset_x": (-2.0, 2.5),
          "viewmodel_offset_y": (-2.0, 2.0), "viewmodel_offset_z": (-2.0, 2.0)}
HAND_COMMANDS = {"switchhandsleft": "left", "switchhandsright": "right", "switchhands": "switch"}
VIEW_PROPS = {"viewmodel_fov": "cs2studio_vm_fov", "viewmodel_offset_x": "cs2studio_vm_x",
              "viewmodel_offset_y": "cs2studio_vm_y", "viewmodel_offset_z": "cs2studio_vm_z"}


def parse_console(text):
    """The viewmodel values in CS2 console text such as 'viewmodel_fov 68; viewmodel_offset_x 2.5' (also with
    quotes, one command per line, or a whole autoexec). Returns ({command: value kept in the game's limits},
    [commands whose value was outside them], [viewmodel commands this doesn't know])."""
    import re
    values, clamped, unknown = {}, [], []
    for part in re.split(r"[;\n\r]+", text or ""):
        words = part.replace('"', " ").replace("'", " ").split()
        if not words:
            continue
        name = words[0].lower()
        if name in HAND_COMMANDS:
            values["hand"] = HAND_COMMANDS[name]
            continue
        if name == "cl_prefer_lefthanded" and len(words) > 1:
            values["hand"] = "left" if words[1] not in ("0", "false") else "right"
            continue
        if name not in LIMITS:
            if name.startswith("viewmodel_"):
                unknown.append(name)
            continue
        if len(words) < 2:
            continue
        try:
            v = float(words[1])
        except ValueError:
            continue
        lo, hi = LIMITS[name]
        if not lo <= v <= hi:
            clamped.append(name)
        values[name] = min(max(v, lo), hi)
    return values, clamped, unknown


def console_text(fov, x, y, z):
    """The same view as a line for the CS2 console."""
    return "viewmodel_fov %g; viewmodel_offset_x %g; viewmodel_offset_y %g; viewmodel_offset_z %g" % (fov, x, y, z)


def _eye_to_camera():
    """The camera's matrix in the viewmodel's eye space (Source X forward, Y left, Z up -> a Blender camera looking
    down its -Z with +Y up)."""
    return Matrix.Rotation(math.pi, 4, 'Z') @ Matrix.Rotation(math.pi / 2.0, 4, 'X')


WORLD_FOV = 90.0          # the game's world FOV: default_fov 90, cheat-locked (horizontal, 4:3)


def _vertical(fov):
    """A horizontal 4:3 FOV as a vertical angle, which holds for every screen shape."""
    return 2.0 * math.atan(math.tan(math.radians(fov) / 2.0) * 3.0 / 4.0)


def stretch(fov):
    """How much wider and taller the viewmodel is drawn in the camera's view so that a camera at the world's FOV
    shows it as the game draws it at viewmodel_fov (depth unchanged: the same projection)."""
    return math.tan(math.radians(WORLD_FOV) / 2.0) / math.tan(math.radians(fov) / 2.0)


def _space_of(rig):
    """The empty between camera and rig that holds the viewmodel's stretch and hand, or None."""
    p = rig.parent
    return p if p is not None and p.type == 'EMPTY' and p.get("cs2_viewmodel_space") else None


def apply_view(rig):
    """Place the viewmodel like the game: the camera sees the world at FOV 90, the viewmodel hangs under it (moving
    or flying the camera takes it along) and is drawn as at viewmodel_fov. The offsets move it in front of the
    camera (x right, y forward, z up, inches); left-handed mirrors it left to right in the view."""
    fov, x, y, z = view_of(rig)
    left = rig.cs2studio_vm_left
    cam = camera_of(rig)
    if cam is None:
        rig.scale.x = -abs(rig.scale.x) if left else abs(rig.scale.x)
        return
    space = _space_of(rig)
    if space is None:
        # files from earlier test builds: camera under the rig, or the rig straight under the camera
        if cam.parent == rig:
            mw = cam.matrix_world.copy()
            cam.parent = None
            cam.matrix_world = mw
            cam.scale = (1.0, 1.0, 1.0)
        space = _new_space(cam, rig)
    cam.data.sensor_fit = 'VERTICAL'
    cam.data.angle_y = _vertical(WORLD_FOV)
    k = stretch(fov)
    # the stretch is along the camera's own axes: X right, Y up, Z back (depth stays)
    space.scale = (-k if left else k, k, 1.0)
    # the camera seen from the eye, moved the other way of the offset (Source axes: X forward, Y left, Z up)
    cam_in_eye = Matrix.Translation(importer.to_blender([-y, x, -z])) @ _eye_to_camera()
    rig.matrix_parent_inverse = Matrix.Identity(4)
    rig.matrix_basis = cam_in_eye.inverted()


def _new_space(cam, rig):
    space = bpy.data.objects.new(rig.name.replace(" Rig", "") + " Space", None)
    space.empty_display_type = 'PLAIN_AXES'
    space.empty_display_size = 0.02
    space["cs2_viewmodel_space"] = 1
    space["cs2_viewmodel_rig"] = rig
    for coll in rig.users_collection:
        coll.objects.link(space)
    space.parent = cam
    space.matrix_parent_inverse = Matrix.Identity(4)
    space.matrix_basis = Matrix.Identity(4)
    rig.parent = space
    return space


def _hand_update(self, context):
    rig = rig_of(self)
    if rig is not None:
        apply_view(rig)


def camera_of(rig):
    """The viewmodel's camera: above the rig (older test files: the rig's child)."""
    if rig is None:
        return None
    p = rig.parent
    while p is not None:
        if p.type == 'CAMERA':
            return p
        p = p.parent
    return next((o for o in rig.children if o.type == 'CAMERA'), None)


def view_of(rig):
    return tuple(getattr(rig, p) for p in VIEW_PROPS.values())


def _view_update(self, context):
    rig = rig_of(self)
    if rig is not None:
        apply_view(rig)


def add_camera(context, coll, rig, title, cam_obj=None):
    """A camera where the viewmodel's eye is (or cam_obj, a camera to keep), with the viewmodel hanging under it."""
    if cam_obj is None:
        cam = bpy.data.cameras.new(title + " Camera")
        cam.clip_start = 0.01
        cam.clip_end = 1000.0
        cam_obj = bpy.data.objects.new(title + " Camera", cam)
        coll.objects.link(cam_obj)
        right, forward, up = view_of(rig)[1:]
        # (the rig's matrix_world isn't evaluated yet: it stands at its location, unturned)
        cam_obj.matrix_world = Matrix.Translation(rig.location) @ Matrix.Translation(
            importer.to_blender([-forward, right, -up])) @ _eye_to_camera()
    cam_obj["cs2_viewmodel_rig"] = rig
    _new_space(cam_obj, rig)
    apply_view(rig)
    return cam_obj


# ---------------------------------------------------------------------- the weapon rides on the rig

def _carry(warm, rig, wnames, wsk):
    """The weapon's armature object hangs on the rig's weapon bone, so everything parented to the weapon (its charm,
    with physics) moves with the viewmodel. Its bones copy the rig's (the animated parts). The object's own place
    is kept to give back on removal."""
    root = wnames.get(next((n for n, p in zip(wsk.bones, wsk.parents) if p < 0), ""), None)
    if root is None or root not in rig.data.bones:
        return
    # (matrix_world may not be evaluated yet; the armature has no parent here, so its own transform is its place)
    home = warm.matrix_basis if warm.parent is None else warm.matrix_world
    warm["cs2_viewmodel_home"] = [v for row in home for v in row]
    own = warm.data.bones.get(next((n for n, p in zip(wsk.bones, wsk.parents) if p < 0), ""))
    bone = rig.data.bones[root]
    warm.parent = rig
    warm.parent_type = 'BONE'
    warm.parent_bone = root
    # a bone child starts at the bone's tail; the weapon's root bone then lands on the rig's
    warm.matrix_parent_inverse = Matrix.Translation((0.0, bone.length, 0.0)).inverted()
    warm.matrix_basis = own.matrix_local.inverted() if own is not None else Matrix.Identity(4)


def _drop(warm):
    """Undo _carry: the weapon stands where it stood before."""
    home = warm.get("cs2_viewmodel_home")
    warm.parent = None
    warm.parent_type = 'OBJECT'
    if home is not None and len(home) == 16:
        warm.matrix_world = Matrix([home[0:4], home[4:8], home[8:12], home[12:16]])
        del warm["cs2_viewmodel_home"]


BODY_BONES = "Body (not used in first person)"


def _hide_body(rig, actions, meshes):
    """The arms come on the agent's whole skeleton. The bones of the body (spine, head, legs, pouches) have no mesh here
    and no first-person clip moves them, so they would only lie around the scene: they go into a hidden bone collection."""
    used = set()
    for act in actions:
        for bag in (b for layer in act.layers for strip in layer.strips for b in strip.channelbags):
            used.update(fc.data_path.split('"')[1] for fc in bag.fcurves if fc.data_path.startswith('pose.bones["'))
    if not used:
        return
    for me in meshes:
        names = {g.index: g.name for g in me.vertex_groups}
        used.update(names[i] for i in {g.group for v in me.data.vertices for g in v.groups if g.weight > 0.0} if i in names)
    idle = [b for b in rig.data.bones if b.name not in used and not b.hide]
    if not idle:
        return
    body = rig.data.collections.new(BODY_BONES)
    for b in idle:
        body.assign(b)
    body.is_visible = False


# ---------------------------------------------------------------------- import

def dress(context, coll, game, rig, model, title, glove):
    """The agent's sleeves and hands on the rig, or the gloves in their place. Returns ([objects], the gloves or None)."""
    arms = model.mesh(ARMS_MESH) if ARMS_MESH in model.mesh_names else None
    skin_tone = _skin_tone(arms["materials"]) if arms else None
    parts = []
    if SLEEVES_MESH in model.mesh_names:
        parts.append(_mesh_object(context, coll, rig, game, title + " Sleeves", model.mesh(SLEEVES_MESH)))
    if glove is not None and not _glove_armature(glove):
        glove = None
    if glove is None and arms is not None:
        parts.append(_mesh_object(context, coll, rig, game, title + " Arms", arms))
    elif glove is not None:
        old = rig_of(glove)
        if old is not None and old != rig:
            _release_glove(old)
        garm = _glove_armature(glove)
        follow(garm, rig)
        garm["cs2_viewmodel_rig"] = rig
        rig["cs2_viewmodel_glove"] = glove
        fore = _glove_forearms(context, coll, game, glove, skin_tone, title)
        if fore is not None:
            parts.append(fore)
    for p in parts:
        p["cs2_viewmodel_rig"] = rig
    return parts, glove


def import_viewmodel(context, game, weapon, agent_path, glove=None, camera=True, view=None, left=False):
    """Arms of the agent (model path agent_path) holding an imported weapon (with its armature), wearing the glove
    object `glove` (None: the agent's own gloves). camera: True (a new one), False (none) or a camera object to hang
    the viewmodel under. Returns the rig."""
    from . import molotov, utility
    key = weapon.get("cs2_weapon")
    warm = importer.armature_of(weapon)
    if key not in ws.WEAPONS or warm is None:
        raise RuntimeError("the viewmodel needs a weapon imported with its armature")
    model = agent_model(game, agent_path)
    title = "%s Viewmodel" % ws.display(key)
    coll = weapon.users_collection[0] if weapon.users_collection else context.scene.collection

    rig = importer._build_armature(context, coll, model, title + " Rig")
    rig.location = context.scene.cursor.location
    wsk = weapon_skeleton(game, key)
    wnames = _add_weapon_bones(context, rig, wsk, {"c4": utility.BONE, "molotov": molotov.BONE}.get(key))
    add_twists(rig, model)
    rig["cs2_viewmodel"] = key
    rig["cs2_agent"] = agent_path
    for prop, value in zip(VIEW_PROPS.values(), view or DEFAULT_VIEW):
        setattr(rig, prop, value)

    rig["cs2_viewmodel_weapon"] = weapon

    parts, glove = dress(context, coll, game, rig, model, title, glove)
    follow(warm, rig, {n: wnames[n] for n in warm.data.bones.keys() if n in wnames})
    warm["cs2_viewmodel_rig"] = rig
    _carry(warm, rig, wnames, wsk)
    if key == "c4":
        utility.follow_rig(weapon)
    elif key == "molotov":
        molotov.add_fire(context, game, rig, weapon)

    actions = import_clips(context, game, rig, key, wnames)
    for act, _clip in actions:
        act["cs2_viewmodel_rig"] = rig
    if key != "molotov":                # (its fire is made above)
        from . import effects
        try:
            effects.add(context, game, rig, weapon, wnames, [a for a, _c in actions])
        except (ValueError, KeyError, IndexError, RuntimeError, OSError) as e:      # a viewmodel without its flash is still one
            print("CS2 effects:", e)
    if actions:
        by_name = {a["cs2_clip_name"]: a for a, _c in actions}
        first = next((by_name[n] for n in PREFERRED_ACTIONS if n in by_name), actions[0][0])
        set_action(context, rig, first)
        _hide_body(rig, [first], parts + ([glove] if glove is not None and glove.type == 'MESH' else []))
    cam = add_camera(context, coll, rig, title, camera if isinstance(camera, bpy.types.Object) else None) \
        if camera else None
    if cam is not None:
        cam["cs2_viewmodel_rig"] = rig
        if context.scene.camera is None:
            context.scene.camera = cam
    rig.cs2studio_vm_left = left
    from . import glitter
    glitter.set_small(weapon, True)             # as the game draws it in first person
    if key == "molotov":
        utility.refresh(weapon, context)
    for o in context.selected_objects:
        o.select_set(False)
    weapon.select_set(True)
    context.view_layer.objects.active = weapon
    return rig


# ---------------------------------------------------------------------- finding, changing, removing

def _glove_armature(glove):
    p = glove.parent
    return p if p is not None and p.type == 'ARMATURE' else None


def rig_of(obj):
    """The viewmodel rig an object belongs to (the rig, its weapon, gloves, sleeves, camera...), or None."""
    seen = 0
    while obj is not None and seen < 8:
        if obj.get("cs2_viewmodel") and obj.type == 'ARMATURE':
            return obj
        rig = obj.get("cs2_viewmodel_rig")
        if isinstance(rig, bpy.types.Object) and rig.name in bpy.data.objects:
            return rig
        if obj.type == 'MESH':
            arm = next((m.object for m in obj.modifiers if m.type == 'ARMATURE' and m.object), None)
            if arm is not None and arm is not obj.parent:
                obj = arm
                seen += 1
                continue
        obj = obj.parent
        seen += 1
    return None


def weapon_of(rig):
    w = rig.get("cs2_viewmodel_weapon") if rig is not None else None
    return w if isinstance(w, bpy.types.Object) and w.name in bpy.data.objects else None


def glove_of(rig):
    g = rig.get("cs2_viewmodel_glove") if rig is not None else None
    return g if isinstance(g, bpy.types.Object) and g.name in bpy.data.objects else None


def _unfollow(arm):
    for pb in arm.pose.bones:
        c = pb.constraints.get("CS2 Viewmodel")
        if c is not None:
            pb.constraints.remove(c)
    if "cs2_viewmodel_rig" in arm:
        del arm["cs2_viewmodel_rig"]


def _release_glove(rig):
    """The rig's gloves go back to being standalone gloves (their forearms are deleted)."""
    glove = glove_of(rig)
    if glove is None:
        return
    garm = _glove_armature(glove)
    if garm is not None:
        for ch in list(garm.children):
            if ch is not glove and ch.get("cs2_viewmodel_rig") is not None:
                bpy.data.objects.remove(ch)
        _unfollow(garm)
    from . import weather
    weather.undrive(glove)              # standalone gloves keep their own wet and frost again
    del rig["cs2_viewmodel_glove"]


def remove(rig, keep_glove_link=False, keep=None):
    """Delete the viewmodel: rig, sleeves, arms, forearms, camera and its clips. The weapon and gloves stay."""
    from . import firstperson
    shared = firstperson.body_of(rig) is not None
    if shared:
        firstperson.apart(rig)
    weapon = weapon_of(rig)
    for scene in bpy.data.scenes:
        firing.clear(rig, scene)
    if weapon is not None:
        warm = importer.armature_of(weapon)
        if warm is not None:
            _unfollow(warm)
            if warm.parent == rig:
                _drop(warm)
    if not keep_glove_link:
        _release_glove(rig)
    for act in list(bpy.data.actions):
        if act.get("cs2_viewmodel_rig") == rig:
            bpy.data.actions.remove(act)
    for o in list(bpy.data.objects):
        if o is not rig and o is not keep and (o.get("cs2_viewmodel_rig") == rig or o.parent == rig):
            data = o.data
            shown = o.animation_data.action if o.get("cs2_defusing") and o.animation_data is not None else None
            bpy.data.objects.remove(o)
            if shown is not None and shown.users == 0:
                bpy.data.actions.remove(shown)
            if isinstance(data, bpy.types.Curve) and data.users == 0:
                bpy.data.curves.remove(data)
            elif data is not None and data.users == 0 and isinstance(data, (bpy.types.Mesh, bpy.types.Camera, bpy.types.Light)):
                (bpy.data.meshes if isinstance(data, bpy.types.Mesh) else bpy.data.cameras if isinstance(data, bpy.types.Camera)
                 else bpy.data.lights).remove(data)
    arm_data = rig.data
    bpy.data.objects.remove(rig)
    if arm_data.users == 0:
        bpy.data.armatures.remove(arm_data)
    from . import utility
    if utility.is_bomb(weapon):
        utility.follow_rig(weapon)          # the display shows its own setting again
    elif weapon is not None and weapon.get("cs2_liquid_centre") is not None:
        utility._level_size(weapon, None)
    if shared:
        for scene in bpy.data.scenes:
            firstperson.clear(scene)


FIRING = ("cs2studio_sound_on", "cs2studio_sound_volume", "cs2studio_fx_on", "cs2studio_fx_strength", "cs2studio_fx_seed")


def rebuild(context, game, rig, agent_path=None, glove=False):
    """The viewmodel again with another agent and / or gloves (glove=False: keep the current ones), at the same
    clip and frame."""
    weapon = weapon_of(rig)
    if rig.get("cs2_whole"):
        raise RuntimeError("this is a whole agent: change it in the program and send it again")
    if weapon is None:
        raise RuntimeError("the viewmodel's weapon is gone")
    agent_path = agent_path or rig.get("cs2_agent")
    if glove is False:
        glove = glove_of(rig)
    clip = rig.animation_data.action.get("cs2_clip_name") if rig.animation_data and rig.animation_data.action else None
    frame = context.scene.frame_current
    view = view_of(rig)
    left = rig.cs2studio_vm_left
    from . import sequence
    seq = sequence.save(rig)
    kept = {k: getattr(rig, k) for k in FIRING}
    # the camera stays (with whatever flight the user gave it); the new viewmodel hangs under it
    cam = camera_of(rig)
    if cam is not None and cam.parent == rig:
        mw = cam.matrix_world.copy()
        cam.parent = None
        cam.matrix_world = mw
    location = rig.location.copy()
    remove(rig, keep=cam)
    new = import_viewmodel(context, game, weapon, agent_path, glove=glove, camera=cam if cam is not None else False,
                           view=view, left=left)
    if cam is None:
        new.location = location
    for k, v in kept.items():
        setattr(new, k, v)
    if clip:
        act = next((a for a in clip_actions(new) if a.get("cs2_clip_name") == clip), None)
        if act is not None:
            set_action(context, new, act)
    sequence.restore(context, new, seq)
    context.scene.frame_set(frame)
    return new


def clip_actions(rig):
    return sorted((a for a in bpy.data.actions if a.get("cs2_viewmodel_rig") == rig and a.get("cs2_clip")),
                  key=lambda a: a.name)


DEFAULT_AGENT = "customplayer_ct_map_based"


def agent_path(context, data, did=None):
    """Model path of agent item did (default: the one picked in the browser, else the map-based CT)."""
    agents = data.get("agents") or {}
    did = did or context.window_manager.cs2studio_ui_items.agent
    if did in agents:
        return agents[did][1]
    return next((a[1] for a in agents.values() if a[1].endswith("ctm_sas/ctm_sas.vmdl")),
                next(iter(agents.values()))[1] if agents else None)


def build_for(context, weapon):
    """A viewmodel around a weapon just imported, with the agent, gloves and camera choice of the browser."""
    from . import browser
    ui = context.window_manager.cs2studio_ui_items
    data = browser.load_index(context)
    path = agent_path(context, data)
    if path is None:
        raise RuntimeError("no agents in the item list: refresh it")
    game = cd.Game.open(browser.cs2_root(context))
    glove = ui.viewmodel_glove if ui.viewmodel_glove is not None and ui.viewmodel_glove.name in bpy.data.objects else None
    return import_viewmodel(context, game, weapon, path, glove=glove, camera=ui.viewmodel_camera,
                            view=(ui.vm_fov, ui.vm_x, ui.vm_y, ui.vm_z), left=ui.vm_left)


# ---------------------------------------------------------------------- clip choice (Object.cs2studio_clip)

_ENUM_KEEP = []


def _clip_items(self, context):
    rig = rig_of(self)
    items = [(a.name, a.get("cs2_clip_name", a.name), "Play %s" % a.get("cs2_clip", "").split("|")[0], i)
             for i, a in enumerate(clip_actions(rig))] if rig is not None else []
    _ENUM_KEEP[:] = items or [("NONE", "No Clips", "", 0)]
    return _ENUM_KEEP


def _clip_get(self):
    rig = rig_of(self)
    if rig is None or rig.animation_data is None or rig.animation_data.action is None:
        return 0
    names = [a.name for a in clip_actions(rig)]
    act = rig.animation_data.action.name
    return names.index(act) if act in names else 0


def _clip_set(self, value):
    rig = rig_of(self)
    acts = clip_actions(rig) if rig is not None else []
    if 0 <= value < len(acts):
        set_action(bpy.context, rig, acts[value])


def register():
    bpy.types.Object.cs2studio_clip = bpy.props.EnumProperty(
        name="Clip", items=_clip_items, get=_clip_get, set=_clip_set,
        description="The clip that plays (the scene's frame range follows it)")
    for name, prop in view_props(_view_update).items():
        setattr(bpy.types.Object, name, prop)
    bpy.types.Object.cs2studio_vm_left = bpy.props.BoolProperty(
        name="Left Hand", default=False, update=_hand_update,
        description="Left-handed viewmodel (cl_prefer_lefthanded 1): mirrored like in the game")


def unregister():
    del bpy.types.Object.cs2studio_clip
    for name in VIEW_PROPS.values():
        delattr(bpy.types.Object, name)
    del bpy.types.Object.cs2studio_vm_left


def view_props(update=None):
    """FloatProperties for viewmodel_fov / viewmodel_offset_x y z, in the game's limits."""
    from bpy.props import FloatProperty
    (flo, fhi), (xlo, xhi), (ylo, yhi), (zlo, zhi) = (LIMITS[k] for k in VIEW_PROPS)
    kw = {"update": update} if update else {}
    return {
        "cs2studio_vm_fov": FloatProperty(name="FOV", default=DEFAULT_VIEW[0], min=flo, max=fhi, precision=1,
                                          description="viewmodel_fov", **kw),
        "cs2studio_vm_x": FloatProperty(name="X", default=DEFAULT_VIEW[1], min=xlo, max=xhi, precision=2, step=10,
                                        description="viewmodel_offset_x (right)", **kw),
        "cs2studio_vm_y": FloatProperty(name="Y", default=DEFAULT_VIEW[2], min=ylo, max=yhi, precision=2, step=10,
                                        description="viewmodel_offset_y (forward)", **kw),
        "cs2studio_vm_z": FloatProperty(name="Z", default=DEFAULT_VIEW[3], min=zlo, max=zhi, precision=2, step=10,
                                        description="viewmodel_offset_z (up)", **kw),
    }


VIEW_HINTS = {"viewmodel_fov": "higher = gun smaller, more screen", "viewmodel_offset_x": "+ right / - left",
              "viewmodel_offset_y": "+ away / - closer", "viewmodel_offset_z": "+ up / - down"}


def draw_small_view(layout, rig):
    """The view of an imported viewmodel: the console values and the hand."""
    if camera_of(rig) is None:
        return
    col = layout.column(align=True)
    for pair in (("fov", "x"), ("y", "z")):
        row = col.row(align=True)
        for p in pair:
            row.prop(rig, "cs2studio_vm_" + p)
    col.prop(rig, "cs2studio_vm_left", toggle=True)


def draw_view(layout, owner, prefix, left_prop):
    """Hand switch and one slider per console value, for a viewmodel (prefix "cs2studio_vm_") or the settings
    of new ones (prefix "vm_")."""
    col = layout.column(align=True)
    col.label(text="Hand (cl_prefer_lefthanded)")
    row = col.row(align=True)
    row.prop(owner, left_prop, text="Right", toggle=True, invert_checkbox=True)
    row.prop(owner, left_prop, text="Left", toggle=True)
    for cmd, prop in VIEW_PROPS.items():
        col = layout.column(align=True)
        col.label(text="%s   (%s)" % (cmd, VIEW_HINTS[cmd]))
        col.prop(owner, prefix + prop[len("cs2studio_vm_"):], text="", slider=True)


def apply_console(context, text):
    """Console text -> the selected viewmodel (if any) and the settings for new viewmodels. Returns (values,
    clamped, unknown) as parse_console."""
    values, clamped, unknown = parse_console(text)
    ui = context.window_manager.cs2studio_ui_items
    rig = rig_of(context.active_object)
    hand = values.pop("hand", None)
    if hand is not None:
        left = (not (rig.cs2studio_vm_left if rig is not None else ui.vm_left)) if hand == "switch" else hand == "left"
        ui.vm_left = left
        if rig is not None:
            rig.cs2studio_vm_left = left
        values["hand"] = "left" if left else "right"
    for cmd, v in values.items():
        if cmd == "hand":
            continue
        prop = VIEW_PROPS[cmd]
        setattr(ui, prop.replace("cs2studio_", ""), v)
        if rig is not None:
            setattr(rig, prop, v)
    return values, clamped, unknown
