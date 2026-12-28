"""A whole agent as other players see them, sent by the program: the body with its patches, gloves, something in the
hands, and the third-person clips. The rig works like a viewmodel's (weapon, sounds, firing effects and sequencer hang
on it) without the first-person view."""

import base64
import json
import math
import re
import zlib

import bpy
import numpy as np
from bpy.props import BoolProperty, EnumProperty, PointerProperty
from bpy.types import Operator
from mathutils import Matrix

from . import firing, grip as gr, importer, materials as mats, meshdata as md, textures as tx, viewmodel as vm, vmclip as vc
from . import weapon_list as ws

WORLD_SKELETON = "animation/skeletons/characters/worldmodel.vnmskel"
BODY_MESH = "thirdperson_body"
HANDS_MESH = "thirdperson_default_gloves"
KIT_MESH = "defusekit"          # the CTs have one
CLIP_DIR = "animation/anims/"
_FULL = ".vnmclip+non_additive.vnmclip"


# ---------------------------------------------------------------------- clips

class _Laid:
    """Clips laid over each other, in the form of one clip (vmclip.Clip)."""


def _sample(c, at):
    """(positions, rotations, scales) of a clip at frames that may lie between two."""
    at = np.clip(at, 0, c.frames - 1)
    a = np.floor(at).astype(int)
    b = np.minimum(a + 1, c.frames - 1)
    k = (at - a)[:, None]
    qa, qb = c.rot[a], c.rot[b]
    qb = np.where(np.sum(qa * qb, -1, keepdims=True) < 0, -qb, qb)
    k3 = k[..., None]
    return c.pos[a] + (c.pos[b] - c.pos[a]) * k3, gr.unit(qa + (qb - qa) * k3), c.scale[a] + (c.scale[b] - c.scale[a]) * k


def _still(name, pos, rot, scale):
    """A clip of one picture, a second long."""
    c = _Laid()
    c.name, c.skeleton, c.frames, c.duration, c.additive, c.fps = name, "", 2, 1.0, False, 1.0
    c.pos, c.rot, c.scale = (np.repeat(np.asarray(a, np.float64)[None], 2, 0) for a in (pos, rot, scale))
    c.secondary, c.cues, c.events = [], [], []
    return c


def own_part(clip, weapon_skeleton):
    """What a clip has for the weapon's own bones, or None."""
    return next((s for s in clip.secondary if weapon_skeleton and s.skeleton.endswith("/" + weapon_skeleton + ".vnmskel")), None)


def read_clip(game, path, arms, gun=None, weapon_skeleton=None):
    """A third-person clip with what belongs to it, with "|" between: "run|grip|shot" are laid over each other, and
    sound= a clip whose sounds it has, parts= one whose last picture has the weapon's own parts where they belong,
    grip= the weapon's own pose, for clips that know nothing of it, far= the same for the pictures in which it is nowhere
    near the hands, flash= the blinded pose, frame= the one picture to show. "rest": the skeleton without a clip,
    "tpose" with the arms straight out. (The program's ClipData.World.) arms, gun: the skeletons."""
    paths = [p for p in path.split("|") if "=" not in p]
    more = dict(p.split("=", 1) for p in path.split("|") if "=" in p)
    hold = gr.Grip(arms, gun)
    if paths[0] in ("rest", "tpose"):
        clip = _still(paths[0], arms.ref_pos, arms.ref_rot, np.ones(len(arms.bones)))
        if paths[0] == "tpose":
            hold.spread(clip.pos, clip.rot)
    else:
        clip = _layered(game, paths, more.get("sound"), weapon_skeleton)
    if more.get("frame", "").isdigit():
        k = min(int(more["frame"]), clip.frames - 1)
        clip = _still(clip.name, clip.pos[k], clip.rot[k], clip.scale[k])
    if gun is None:
        return clip
    sec = own_part(clip, weapon_skeleton)
    own = sec is not None
    rest = own_part(vc.read_clip(game, more["parts"]), weapon_skeleton) if more.get("parts") and (not own or "far" in more) else None
    if not own and rest is not None:
        sec = _Laid()
        sec.name, sec.skeleton, sec.frames = rest.name, rest.skeleton, clip.frames
        sec.pos, sec.rot, sec.scale = (np.repeat(a[-1:], clip.frames, 0).astype(np.float64) for a in (rest.pos, rest.rot, rest.scale))
        clip.secondary = [sec]
    gpos, grot = (sec.pos, sec.rot) if sec is not None else (None, None)
    laid = len(paths) > 1
    if laid or "grip" in more or "flash" in more:
        if "flash" in more:
            hold.blind(clip.pos, clip.rot, vc.read_clip(game, more["flash"]))
        # knives, grenades and the healthshot leave the left hand free
        reach = laid and "flash" not in more and not any(k in p for p in paths for k in ("/world/knife/", "/world/grenade/", "/healthshot/"))
        hold.apply(clip.pos, clip.rot, gpos, grot, hold.held(vc.read_clip(game, more["grip"])) if "grip" in more else None, not laid, reach)
    elif own:
        if "far" in more:
            hold.catch(clip.pos, clip.rot, gpos, grot, hold.held(vc.read_clip(game, more["far"])), (rest.pos[-1], rest.rot[-1]) if rest is not None else None)
        hold.hide_lost(clip.pos, clip.rot, gpos, grot, sec.scale)
    return clip


def _layered(game, paths, heard, weapon_skeleton):
    """Clips laid over each other. The first one runs on as long as the others need."""
    parts = [vc.read_clip(game, p) for p in paths]
    if len(parts) == 1:
        one = parts[0]
        if heard and not any(c[1] == "sound" for c in one.cues) and one.duration > 0:
            # what other players hear of a reload is in the first-person clip only, which is as long
            first = vc.read_clip(game, heard)
            if first.duration > 0 and abs(first.duration / one.duration - 1) < 0.25:
                one.cues += [(c[0] / first.duration * one.duration, *c[1:]) for c in first.cues if c[1] == "sound"]
        return one

    def still(c):
        return c.frames <= 2
    longest = max([c.duration for c in parts[1:] if not still(c)] or [0.0])
    first = parts[0].duration
    if still(parts[0]):
        length = max(longest, first)
    elif longest > 0:
        length = first * max(1, math.ceil(longest / first - 0.1))
    else:
        length = first
    n = max(2, int(round(length * 30)) + 1)
    t = np.arange(n) / (n - 1) * length

    def at(c, loops):
        if still(c):
            return np.zeros(n)
        part = np.minimum(1.0, t / c.duration)
        if loops:
            part = np.where(t > c.duration + 1e-9, (t % c.duration) / c.duration, part)
            part[-1] = 1.0
        return part * (c.frames - 1)
    out = _Laid()
    out.name, out.skeleton, out.frames, out.duration, out.additive = parts[-1].name, parts[0].skeleton, n, length, False
    out.fps = (n - 1) / length if length > 0 else 30.0
    out.pos, out.rot, out.scale = _sample(parts[0], at(parts[0], True))
    for c in parts[1:]:
        p, r, s = _sample(c, at(c, False))
        out.pos, out.rot, out.scale = out.pos + p, gr.unit(gr.times(out.rot, r)), out.scale + s
    # the weapon's own parts: from the last layer that moves them, its finished version (a layer only has the difference)
    out.secondary = []

    def has(c):
        return own_part(c, weapon_skeleton)
    moves = next((i for i in range(len(parts) - 1, -1, -1) if has(parts[i]) is not None), -1)
    if moves >= 0:
        whole = parts[moves]
        full = paths[moves][:-len(".vnmclip")] + _FULL
        if moves > 0 and game.read(full + "_c") is not None:
            whole = vc.read_clip(game, full)
        sec = has(whole) or has(parts[moves])
        s = _Laid()
        s.name, s.skeleton, s.frames = sec.name, sec.skeleton, n
        s.pos, s.rot, s.scale = _sample(sec, at(parts[moves], moves == 0) * (sec.frames - 1) / max(1, parts[moves].frames - 1))
        out.secondary = [s]
    out.cues = [(c[0] + k * first, *c[1:]) for k in range(max(1, int(round(length / max(first, 0.05))))) for c in parts[0].cues
                if c[0] + k * first < length]
    for c in parts[1:]:
        out.cues += c.cues
    out.events = [(c[0], c[2]) for c in out.cues if c[1] == "sound"]
    return out


def import_clips(context, game, rig, key, wnames, clips):
    """The chosen clips [(name, path)] as actions on the rig."""
    wsk = vm.weapon_skeleton(game, key) if key else None
    sk = vc.read_skeleton(game, WORLD_SKELETON)
    skeleton = vc.skeleton_name(ws.folder(key)) if key else None
    rest, order = vm._rest(rig), vm._bone_order(rig)
    scene_fps = context.scene.render.fps / context.scene.render.fps_base
    out = []
    for name, path in dict(clips).items():
        clip = read_clip(game, path, sk, wsk, skeleton)
        beside = {}
        if "|pet=" in path:                 # a chicken on the same rig
            from . import pet
            beside = pet.held_targets(game, rig, path, clip)
        targets = vm._clip_targets(clip, sk, wsk, wnames)
        targets.update(beside)
        step = scene_fps / clip.fps
        act = vm._write_action(rig, "Agent %s" % name, targets, clip.frames, step, rest, order)
        last = [p for p in path.split("|") if "=" not in p][-1]
        if key == "c4":
            from . import utility
            utility.key_clip(game, rig, act, last, clip.frames, step)
        elif key == "molotov":
            from . import molotov
            molotov.key_clip(rig, act, last, clip.frames, step, clip.fps)
        try:
            firing.write_moments(game, act, clip, key, last, scene_fps)
        except (ValueError, KeyError, OSError) as e:        # a clip without its sounds is still a clip
            print("CS2 clip events", path, e)
        act["cs2_clip"], act["cs2_clip_name"], act["cs2_viewmodel_rig"] = path, name, rig
        out.append(act)
    return out


def hang_on_hands(context, rig, wnames):
    """The weapon's bones under the hands instead of the game's own chain: posing an arm takes the weapon along, and it
    stays in the hand where one clip fades into the next. (The clips are keyed for whatever bones hang where.)"""
    prev = context.view_layer.objects.active
    context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='EDIT')
    try:
        ebs = rig.data.edit_bones
        for bone, hand in (("wpn", "hand_R"), (wnames.get("weapon_hand_l"), "hand_L")):
            if bone and bone in ebs and hand in ebs:
                ebs[bone].parent = ebs[hand]
                ebs[bone].use_connect = False
    finally:
        bpy.ops.object.mode_set(mode='OBJECT')
        context.view_layer.objects.active = prev


def free(path):
    """Is this a pose to work on, and not a clip of the game?"""
    return path.split("|")[0] in ("rest", "tpose")


def pose_only(context, rig, act):
    """The first picture of an action as the rig's pose, without keys: free to be posed and animated."""
    from . import sequence
    ad = rig.animation_data or rig.animation_data_create()
    keep_own(rig)
    ad.action = None
    for pb in rig.pose.bones:
        pb.location, pb.rotation_quaternion, pb.scale = (0.0, 0.0, 0.0), (1.0, 0.0, 0.0, 0.0), (1.0, 1.0, 1.0)
    for fc in sequence._fcurves(act):
        name, _dot, prop = fc.data_path.rpartition(".")
        pb = rig.pose.bones.get(name[len('pose.bones["'):-2])
        if pb is not None and prop in ("location", "rotation_quaternion", "scale"):
            getattr(pb, prop)[fc.array_index] = fc.evaluate(act.frame_start)
    bpy.data.actions.remove(act)
    firing.changed(rig, context.scene)


def keep_own(rig):
    """An animation the user made stays in the file when the rig shows another one."""
    act = rig.animation_data.action if rig.animation_data is not None else None
    if act is not None and not act.get("cs2_clip"):
        act.use_fake_user = True


# ---------------------------------------------------------------------- patches

PATCH_GROUP = "CS2 Patch"


def patch_group():
    """Node group: where a patch lies on the cloth. UV and the place's numbers -> the patch's and its backing's UV, and
    1 inside its square (the game's character shader)."""
    ng = bpy.data.node_groups.get(PATCH_GROUP)
    if ng is not None and ng.get("cs2_version") == 1:
        return ng
    ng = ng or bpy.data.node_groups.new(PATCH_GROUP, "ShaderNodeTree")
    ng.nodes.clear()
    ng.interface.clear()
    ng.interface.new_socket("UV", in_out='INPUT', socket_type='NodeSocketVector')
    for n, v in (("Offset X", 0.0), ("Offset Y", 0.0), ("Scale", 1.0), ("Squash", 1.0), ("Rotation", 0.0), ("Backing Scale", 1.0)):
        ng.interface.new_socket(n, in_out='INPUT', socket_type='NodeSocketFloat').default_value = v
    ng.interface.new_socket("Patch UV", in_out='OUTPUT', socket_type='NodeSocketVector')
    ng.interface.new_socket("Backing UV", in_out='OUTPUT', socket_type='NodeSocketVector')
    ng.interface.new_socket("Inside", in_out='OUTPUT', socket_type='NodeSocketFloat')
    ng["cs2_version"] = 1
    N, L = ng.nodes, ng.links
    gin, gout = N.new("NodeGroupInput"), N.new("NodeGroupOutput")
    gin.location, gout.location = (-1500, 0), (900, 0)
    col = [-1300]

    def math_(op, a, b=None, c=None):
        n = N.new("ShaderNodeMath")
        n.operation = op
        n.location = (col[0] % 2000 - 1300, -(len(N) % 9) * 150 + 500)
        col[0] += 170
        for i, v in enumerate((a, b, c)):
            if isinstance(v, (int, float)):
                n.inputs[i].default_value = float(v)
            elif v is not None:
                L.new(v, n.inputs[i])
        return n.outputs[0]
    sep = N.new("ShaderNodeSeparateXYZ")
    sep.location = (-1300, 700)
    L.new(gin.outputs["UV"], sep.inputs[0])
    s = math_('ABSOLUTE', gin.outputs["Scale"])
    # the game counts V from the top
    x = math_('MULTIPLY', math_('SUBTRACT', math_('SUBTRACT', sep.outputs[0], 0.5), gin.outputs["Offset X"]), s)
    y = math_('MULTIPLY', math_('MULTIPLY', math_('SUBTRACT', math_('SUBTRACT', 0.5, sep.outputs[1]), gin.outputs["Offset Y"]), s),
              gin.outputs["Squash"])
    cos, sin = math_('COSINE', gin.outputs["Rotation"]), math_('SINE', gin.outputs["Rotation"])
    ax = math_('SUBTRACT', math_('MULTIPLY', cos, x), math_('MULTIPLY', sin, y))
    ay = math_('ADD', math_('MULTIPLY', sin, x), math_('MULTIPLY', cos, y))
    inside = math_('MULTIPLY', math_('LESS_THAN', math_('ABSOLUTE', ax), 0.5), math_('LESS_THAN', math_('ABSOLUTE', ay), 0.5))
    b = gin.outputs["Backing Scale"]
    less = math_('LESS_THAN', b, 1.0)
    size = math_('MAXIMUM', math_('ABSOLUTE', b), 1e-4)
    k = math_('ADD', math_('MULTIPLY', math_('DIVIDE', 1.0, size), less), math_('MULTIPLY', size, math_('SUBTRACT', 1.0, less)))

    def out(name, factor):
        v = N.new("ShaderNodeCombineXYZ")
        v.location = (650, 200 if name == "Patch UV" else -100)
        L.new(math_('MULTIPLY_ADD', ax, factor, 0.5), v.inputs[0])
        L.new(math_('SUBTRACT', 0.5, math_('MULTIPLY', ay, factor)), v.inputs[1])
        L.new(v.outputs[0], gout.inputs[name])
    # a backing smaller than the patch, or a patch smaller than its backing
    out("Patch UV", math_('ADD', less, math_('MULTIPLY', k, math_('SUBTRACT', 1.0, less))))
    out("Backing UV", math_('ADD', math_('SUBTRACT', 1.0, less), math_('MULTIPLY', k, less)))
    L.new(inside, gout.inputs["Inside"])
    return ng


def patch_places(info):
    """The places a material has for patches: {slot: (offset x, offset y, scale, squash, rotation, backing scale, backing)}."""
    out = {}
    if not info["ints"].get("F_PATCHES"):
        return out
    f = info["floats"]
    for i in range(3):
        scale = float(f.get("g_flPatch%dScale" % i, 0.0))
        if not scale:
            continue
        off = info["vectors"].get("g_vPatch%dOffset" % i) or [0.0, 0.0]
        out[i] = (float(off[0]), float(off[1]), scale, float(f.get("g_flPatch%dSquash" % i, 1.0)), float(f.get("g_flPatch%dRotation" % i, 0.0)),
                  float(f.get("g_flPatch%dBackingScale" % i, 0.0)), info["textures"].get("g_tPatch%dBacking" % i))
    return out


def sew(game, mat, info, patches):
    """Puts patches (material names by place, "" for none) on an agent's material."""
    nt = mat.node_tree
    bsdf = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeBsdfPrincipled"), None)
    places = patch_places(info)
    if bsdf is None or not any(i < len(patches) and patches[i] for i in places):
        return
    uv = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap").outputs["UV"]
    ao = nt.nodes.get(mats.AO_MIX)

    def mix(socket, value, alpha, loc, kind='RGBA'):
        """What feeds a socket, with value over it where the patch is."""
        was = socket.links[0].from_socket if socket.is_linked else None
        n = nt.nodes.new("ShaderNodeMix")
        n.data_type = kind
        n.location = loc
        a, b, out = (n.inputs[6], n.inputs[7], n.outputs[2]) if kind == 'RGBA' else (n.inputs[4], n.inputs[5], n.outputs[1]) if kind == 'VECTOR' else (n.inputs[2], n.inputs[3], n.outputs[0])
        if was is not None:
            nt.links.new(was, a)
        elif kind != 'VECTOR':
            a.default_value = socket.default_value
        if hasattr(value, "links"):
            nt.links.new(value, b)
        else:
            b.default_value = value
        nt.links.new(alpha, n.inputs[0])
        nt.links.new(out, socket)
        return n
    for i, (ox, oy, scale, squash, turn, back, backing) in sorted(places.items()):
        name = patches[i] if i < len(patches) else ""
        kit = mats.read_vmat(game, "patches/%s.vmat" % name) if name else None
        picture = kit["textures"].get("g_tPatch0") if kit else None
        if not picture:
            continue
        y = 900 + i * 700
        g = nt.nodes.new("ShaderNodeGroup")
        g.node_tree = patch_group()
        g.name = g.label = "Patch %d" % (i + 1)
        g.location = (-1300, y)
        nt.links.new(uv, g.inputs["UV"])
        for k, v in zip(("Offset X", "Offset Y", "Scale", "Squash", "Rotation", "Backing Scale"), (ox, oy, scale, squash, turn, back or 1.0)):
            g.inputs[k].default_value = v
        img = mats._image_node(nt, tx.load_image(game, picture, "rgba"), (-1050, y), g.outputs["Patch UV"], "Patch %d Picture" % (i + 1), 'EXTEND')
        color, alpha = img.outputs["Color"], img.outputs["Alpha"]
        if back and backing:
            under = mats._image_node(nt, tx.load_image(game, backing, "rgba"), (-1050, y - 300), g.outputs["Backing UV"], "Patch %d Backing" % (i + 1), 'EXTEND')
            m = nt.nodes.new("ShaderNodeMix")
            m.data_type = 'RGBA'
            m.location = (-750, y)
            nt.links.new(alpha, m.inputs[0])
            nt.links.new(under.outputs["Color"], m.inputs[6])
            nt.links.new(color, m.inputs[7])
            color = m.outputs[2]
            top = nt.nodes.new("ShaderNodeMath")
            top.operation = 'MAXIMUM'
            top.location = (-750, y - 250)
            nt.links.new(alpha, top.inputs[0])
            nt.links.new(under.outputs["Alpha"], top.inputs[1])
            alpha = top.outputs[0]
        cover = nt.nodes.new("ShaderNodeMath")
        cover.operation = 'MULTIPLY'
        cover.location = (-550, y - 250)
        nt.links.new(alpha, cover.inputs[0])
        nt.links.new(g.outputs["Inside"], cover.inputs[1])
        a = cover.outputs[0]
        mix(bsdf.inputs["Base Color"], color, a, (-300, y))
        mix(bsdf.inputs["Roughness"], 0.7, a, (-300, y - 200), 'FLOAT')
        mix(bsdf.inputs["Metallic"], 0.3, a, (-300, y - 350), 'FLOAT')
        if ao is not None:
            mix(ao.inputs[0], 1.0, a, (-100, y - 350), 'FLOAT')
        if bsdf.inputs["Normal"].is_linked:
            geo = nt.nodes.new("ShaderNodeNewGeometry")
            geo.location = (-550, y - 450)
            mix(bsdf.inputs["Normal"], geo.outputs["Normal"], a, (-300, y - 500), 'VECTOR')


# ---------------------------------------------------------------------- eyes

def _eye_mesh(radius, iris, turn):
    """The front of an eyeball around the origin, looking along X (Y left, Z up), in metres. The UVs say where on the
    game's eye picture a point is, "Eye" how far from the middle of the iris."""
    rings, around = 40, 56
    th = np.linspace(0.0, math.radians(100.0), rings + 1)[1:]
    ph = np.arange(around) / around * 2 * math.pi
    on = np.stack([np.repeat(np.cos(th), around), np.outer(np.sin(th), np.cos(ph)).ravel(), np.outer(np.sin(th), np.sin(ph)).ravel()], 1)
    on = np.concatenate([[[1.0, 0.0, 0.0]], on])
    at = np.stack([on[:, 1], -on[:, 2]], 1)
    r = np.linalg.norm(at, axis=1, keepdims=True)
    r = np.where(on[:, :1] < 0, 2.0 - r, r)
    uv = at * (2.0 - iris) * (1 - r) + at * r
    faces = [(0, 1 + i, 1 + (i + 1) % around) for i in range(around)]
    for k in range(rings - 1):
        a, b = 1 + k * around, 1 + (k + 1) * around
        faces += [(a + i, b + i, b + (i + 1) % around, a + (i + 1) % around) for i in range(around)]
    c, s = math.cos(turn), math.sin(turn)
    pos = on @ np.array([[c, s, 0], [-s, c, 0], [0, 0, 1]]) * radius * importer.INCH
    me = bpy.data.meshes.new("Agent Eye")
    me.from_pydata(pos.tolist(), [], faces)
    me.shade_smooth()
    uvs = me.uv_layers.new(name=mats.UV0, do_init=False)
    loops = np.empty(len(me.loops), np.int32)
    me.loops.foreach_get("vertex_index", loops)
    game_uv = uv * 0.5 + 0.5
    flipped = np.stack([game_uv[:, 0], 1.0 - game_uv[:, 1]], 1)
    uvs.uv.foreach_set("vector", flipped[loops].astype(np.float32).ravel())
    me.attributes.new("Eye", 'FLOAT', 'POINT').data.foreach_set("value", r.astype(np.float32).ravel())
    return me


def _eye_material(game, info):
    f = info["floats"]
    mat, nt, bsdf = mats._new_material("Agent Eye")
    uv = mats._uv(nt).outputs["UV"]
    img = mats._image_node(nt, tx.load_image(game, info["textures"]["g_tEyeAlbedo1"], "rgba"), (-1000, 300), uv, "Eye", 'MIRROR')
    # the iris' colour: turned around grey and more or less colourful, as one matrix
    h, sat = float(f.get("g_flEyeHueShift1", 0.0)), float(f.get("g_flEyeSaturation1", 1.0))
    k = np.full(3, 0.57735002)
    m = math.cos(h) * np.eye(3) + math.sin(h) * np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]]) + (1 - math.cos(h)) * np.outer(k, k)
    m = (sat * np.eye(3) + (1 - sat) * np.outer(np.ones(3), [0.2125, 0.7154, 0.0721])) @ m
    join = nt.nodes.new("ShaderNodeCombineColor")
    join.location = (-500, 100)
    for i in range(3):
        d = nt.nodes.new("ShaderNodeVectorMath")
        d.operation = 'DOT_PRODUCT'
        d.location = (-700, 150 - i * 150)
        nt.links.new(img.outputs["Color"], d.inputs[0])
        d.inputs[1].default_value = m[i].tolist()
        nt.links.new(d.outputs["Value"], join.inputs[i])
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = 'RGBA'
    mix.location = (-300, 300)
    nt.links.new(img.outputs["Alpha"], mix.inputs[0])
    nt.links.new(img.outputs["Color"], mix.inputs[6])
    nt.links.new(join.outputs[0], mix.inputs[7])
    # the pupil
    pupil = float(f.get("g_flEyePupilSize1", 0.15))
    at = nt.nodes.new("ShaderNodeAttribute")
    at.attribute_name = "Eye"
    at.location = (-700, -350)
    dark = nt.nodes.new("ShaderNodeMapRange")
    dark.interpolation_type = 'SMOOTHSTEP'
    dark.location = (-500, -350)
    dark.inputs["From Min"].default_value, dark.inputs["From Max"].default_value = pupil, pupil + 0.03
    nt.links.new(at.outputs["Fac"], dark.inputs["Value"])
    mul = nt.nodes.new("ShaderNodeVectorMath")
    mul.operation = 'SCALE'
    mul.location = (-120, 300)
    nt.links.new(mix.outputs[2], mul.inputs[0])
    nt.links.new(dark.outputs["Result"], mul.inputs["Scale"])
    nt.links.new(mul.outputs[0], bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.1
    # the cornea bulges over the iris: its normal leans away from where the eye looks
    geo, look = nt.nodes.new("ShaderNodeNewGeometry"), nt.nodes.new("ShaderNodeVectorTransform")
    geo.location, look.location = (-900, -600), (-900, -850)
    look.vector_type, look.convert_from, look.convert_to = 'VECTOR', 'OBJECT', 'WORLD'
    look.inputs[0].default_value = (1.0, 0.0, 0.0)
    unit = nt.nodes.new("ShaderNodeVectorMath")
    unit.operation = 'NORMALIZE'
    unit.location = (-700, -850)
    nt.links.new(look.outputs[0], unit.inputs[0])
    half = nt.nodes.new("ShaderNodeMath")
    half.operation = 'MULTIPLY'
    half.location = (-700, -650)
    half.inputs[1].default_value = -0.5
    nt.links.new(img.outputs["Alpha"], half.inputs[0])
    lean, add, norm = (nt.nodes.new("ShaderNodeVectorMath") for _ in range(3))
    lean.operation, add.operation, norm.operation = 'SCALE', 'ADD', 'NORMALIZE'
    lean.location, add.location, norm.location = (-500, -750), (-320, -650), (-150, -650)
    nt.links.new(unit.outputs[0], lean.inputs[0])
    nt.links.new(half.outputs[0], lean.inputs["Scale"])
    nt.links.new(geo.outputs["Normal"], add.inputs[0])
    nt.links.new(lean.outputs[0], add.inputs[1])
    nt.links.new(add.outputs[0], norm.inputs[0])
    nt.links.new(norm.outputs[0], bsdf.inputs["Normal"])
    return mat


def _open_lids(game, mat, info):
    """The face lets one see the eyeballs behind it where the game draws them."""
    nt = mat.node_tree
    out = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeOutputMaterial")
    face = out.inputs["Surface"].links[0].from_socket
    uv = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap").outputs["UV"]
    mask = mats._image_node(nt, tx.load_image(game, info["textures"]["g_tEyeMask1"], "data"), (out.location.x - 500, 700), uv, "Eye Mask")
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    sep.location = (out.location.x - 250, 700)
    nt.links.new(mask.outputs["Color"], sep.inputs[0])
    clear = nt.nodes.new("ShaderNodeBsdfTransparent")
    clear.location = (out.location.x - 250, 500)
    mix = nt.nodes.new("ShaderNodeMixShader")
    mix.location = (out.location.x, 300)
    out.location.x += 220
    nt.links.new(sep.outputs[0], mix.inputs[0])
    nt.links.new(face, mix.inputs[1])
    nt.links.new(clear.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], out.inputs["Surface"])
    mats._set_blend(mat, 'CLIP')


def _behind_eyes(context, coll, game, rig, body, path, mat, info):
    """The part of the face the eyeballs show through, once more behind them: at the corners one looks past the eyeball,
    and the game shows the face there."""
    img = tx.load_image(game, info["textures"]["g_tEyeMask1"], "data")
    w, h = img.size
    px = np.empty(w * h * img.channels, np.float32)
    img.pixels.foreach_get(px)
    mask = px.reshape(h, w, img.channels)[..., 0]
    uv = np.asarray(body["uv0"], np.float64)
    sel = np.nonzero(body["tri_material"] == body["materials"].index(path))[0]
    tris = body["triangles"][sel]
    seen = np.zeros(len(tris), bool)
    # each triangle is looked at in a few places: some are bigger than the eye's opening
    for a in np.linspace(0, 1, 5):
        for b in np.linspace(0, 1 - a, 5):
            p = uv[tris[:, 0]] * (1 - a - b) + uv[tris[:, 1]] * a + uv[tris[:, 2]] * b
            seen |= mask[((1.0 - p[:, 1]) % 1.0 * h).astype(int) % h, (p[:, 0] % 1.0 * w).astype(int) % w] > 0.02
    if not seen.any():
        return None
    m = dict(body)
    m["triangles"], m["tri_material"], m["materials"] = tris[seen], np.zeros(int(seen.sum()), np.int32), [path]
    m = importer._unused_vertices_removed(m)
    # as far back as an eyeball is deep, away from where the agent looks
    m["positions"] = np.asarray(m["positions"], np.float64) - np.array([float(info["floats"].get("g_flEyeBallRadius1", 0.6)) * 1.15, 0.0, 0.0])
    return vm._mesh_object(context, coll, rig, game, "Agent Eye Corners", m, materials={path: mat})


def add_eyes(context, coll, game, rig, model, info):
    """Eyeballs that follow the head and look at the rig's bone "eye_target"."""
    bones = rig.data.bones
    head, target = bones.get("head_0"), bones.get("eye_target")
    if head is None or target is None or not all(n in bones for n in ("eyeball_l", "eyeball_r")):
        return []
    f = info["floats"]
    radius, iris = float(f.get("g_flEyeBallRadius1", 0.6)), float(f.get("g_flEyeIrisSize1", 1.0))
    mat = _eye_material(game, info)
    out = []
    for bone, turn in (("eyeball_l", float(f.get("g_flEyeBallWalleyeL1", 0.0))), ("eyeball_r", -float(f.get("g_flEyeBallWalleyeR1", 0.0)))):
        me = _eye_mesh(radius, iris, math.radians(turn))
        me.materials.append(mat)
        o = bpy.data.objects.new("Agent Eye " + ("Left" if bone.endswith("l") else "Right"), me)
        coll.objects.link(o)
        b = bones[bone].matrix_local
        ahead = (target.matrix_local.translation - b.translation).normalized()
        up = b.to_3x3().col[2]
        left = up.cross(ahead).normalized()
        up = ahead.cross(left)
        place = Matrix((ahead, left, up)).transposed().to_4x4()
        place.translation = b.translation
        o.parent = rig
        o.parent_type = 'BONE'
        o.parent_bone = "head_0"
        o.matrix_parent_inverse = Matrix.Translation((0.0, head.length, 0.0)).inverted()
        o.matrix_basis = head.matrix_local.inverted() @ place
        c = o.constraints.new('DAMPED_TRACK')
        c.name = "Looks At"
        c.target, c.subtarget, c.track_axis = rig, "eye_target", 'TRACK_X'
        o["cs2_viewmodel_rig"] = rig
        out.append(o)
    return out


# ---------------------------------------------------------------------- the agent

def _eyes_on_head(model, m):
    """What is around the eyes moves with the head. (One vertex of Vypa Sista's left eye hangs on her neck in the game's file.)"""
    names, bones = list(m.get("bone_names") or []), model.bone_matrices()
    if m.get("bone_idx") is None or "head_0" not in names:
        return m
    near = np.zeros(len(m["positions"]), bool)
    for e in ("eyeball_l", "eyeball_r"):
        if e in bones:
            near |= np.linalg.norm(np.asarray(m["positions"]) - np.asarray(bones[e])[:3, 3], axis=1) < 1.3
    wrong = near[:, None] & (np.asarray(m["bone_idx"]) != names.index("head_0")) & (np.asarray(m["bone_w"]) > 0)
    if wrong.any():
        m = dict(m)
        m["bone_idx"] = np.where(wrong, names.index("head_0"), m["bone_idx"])
    return m


def _look(game, path, patches):
    """(material, its parameters) for a part of an agent."""
    info = mats.read_vmat(game, path) or {"textures": {}, "ints": {}, "floats": {}, "vectors": {}}
    mat = mats.build(game, path)
    sew(game, mat, info, patches)
    return mat, info


def _world_gloves(context, coll, game, rig, glove, skin, title):
    """The third-person mesh of imported gloves with their finish; the imported ones (first-person hands) go away."""
    from . import browser
    known = (browser.load_index(context).get("gloves") or {}).get(str(glove.get("cs2_glove")))
    raw = game.read(known[2] + "_c") if known else None
    if raw is None:
        return None
    model = md.Model(raw)
    names = model.mesh_names
    name = next((n for n in ("worldmodel", "thirdperson") if n in names), None) or next((n for n in names if n != "viewmodel"), names[0])
    m = model.mesh(name)
    # the finish was made for the first-person mesh: the same materials by their file's name, else by the hand
    own = [s.material for s in glove.material_slots if s.material is not None]

    def fits(p):
        file = p.rsplit("/", 1)[-1].split(".")[0]
        same = next((q for q in own if str(q.get("cs2_target", q.get("cs2_source", ""))).rsplit("/", 1)[-1].split(".")[0] == file), None)
        hand = "left" if "_left" in file else "right" if "_right" in file else ""
        return same or next((q for q in own if hand and hand in q.name.lower()), own[0] if own else None)
    use = {p: mats.build(game, skin or p) if "/bare_arms/" in p else fits(p) for p in m["materials"]}
    out = vm._mesh_object(context, coll, rig, game, title + " Gloves", m, materials={p: q for p, q in use.items() if q is not None})
    # wear and pattern can be changed on these as on the imported ones
    for k, v in glove.items():
        if k.startswith("cs2_") and not isinstance(v, bpy.types.ID):
            out[k] = v
    out.cs2studio_float_unlocked = glove.cs2studio_float_unlocked
    return out


def _throw_away(obj):
    """Deletes an imported object with its armature, when only its materials were needed."""
    arm = obj.parent if obj.parent is not None and obj.parent.type == 'ARMATURE' else None
    for o in [obj] + ([arm] if arm is not None else []):
        data = o.data
        bpy.data.objects.remove(o)
        if data is not None and data.users == 0:
            (bpy.data.meshes if isinstance(data, bpy.types.Mesh) else bpy.data.armatures).remove(data)


def import_agent(context, game, agent_path, title, clips, weapon=None, glove=None, patches=("", "", ""), library=(), kit="defusing", wires=-1, keep_glove=False, bird=None):
    """The agent with the model agent_path at the 3D cursor. game: with the Perfect World files or without. weapon: an
    imported one with its armature. clips: [(name, path)], the first one plays. library: [(group, name, path)] of all that
    fit, to pick from later. kit: when a CT wears the defuse kit ("defusing", "always", "never").
    wires: the colours of the multimeter's (a place in defusing.PAIRS, -1: like the game). keep_glove: glove is worn by
    somebody else too, only its finish is shared. bird: a chicken in the hands instead of a weapon (an entry of the item
    list with its "stage" and "look"). Returns the rig."""
    from . import molotov, utility
    key = weapon.get("cs2_weapon") if weapon is not None else ""
    warm = importer.armature_of(weapon) if weapon is not None else None
    if weapon is not None and (key not in ws.WEAPONS or warm is None):
        raise RuntimeError("the agent needs a weapon imported with its armature")
    model = vm.agent_model(game, agent_path)
    coll = bpy.data.collections.new(title)
    context.scene.collection.children.link(coll)
    if weapon is not None:
        for o in [weapon, warm] + list(weapon.children_recursive) + list(warm.children_recursive):
            for c in list(o.users_collection):
                c.objects.unlink(o)
            if o.name not in coll.objects:
                coll.objects.link(o)

    rig = importer._build_armature(context, coll, model, title + " Rig")
    rig.location = context.scene.cursor.location
    wnames, wsk = {}, None
    if weapon is not None:
        wsk = vm.weapon_skeleton(game, key)
        wnames = vm._add_weapon_bones(context, rig, wsk, {"c4": utility.BONE, "molotov": molotov.BONE}.get(key))
        hang_on_hands(context, rig, wnames)
    if bird is not None:
        from . import pet
        pet.hold(context, game, rig, bird["key"], bird["stage"], bird["look"], bird["name"], bird.get("hat", ""))
    vm.add_twists(rig, model)
    rig["cs2_viewmodel"] = key or "agent"
    rig["cs2_whole"] = True
    rig["cs2_agent"] = agent_path
    if library:
        rig["cs2_agent_clips"] = base64.b64encode(zlib.compress(json.dumps(list(library), separators=(",", ":")).encode(), 9)).decode()

    parts, eyes = [], None
    looks = {}

    def look(p):
        nonlocal eyes
        if p not in looks:
            looks[p], info = _look(game, p, patches)
            if info["ints"].get("F_EYEBALLS") and info["textures"].get("g_tEyeAlbedo1") and info["textures"].get("g_tEyeMask1"):
                eyes = (looks[p], info, p)
        return looks[p]
    body = _eyes_on_head(model, model.mesh(BODY_MESH))
    parts.append(vm._mesh_object(context, coll, rig, game, title + " Body", body, materials={p: look(p) for p in body["materials"]}))
    if eyes is not None:
        balls = add_eyes(context, coll, game, rig, model, eyes[1])
        if balls:
            face = eyes[0].copy()
            face.name = eyes[0].name + " Behind"
            corners = _behind_eyes(context, coll, game, rig, body, eyes[2], face, eyes[1])
            balls += [corners] if corners is not None else []
            _open_lids(game, eyes[0], eyes[1])
        parts += balls
    hands = model.mesh(HANDS_MESH) if HANDS_MESH in model.mesh_names else None
    if glove is not None:
        skin = vm._skin_tone(hands["materials"]) if hands else None
        worn = _world_gloves(context, coll, game, rig, glove, skin, title)
        if worn is not None:
            parts.append(worn)
            hands = None
        if not keep_glove:
            _throw_away(glove)
    if hands is not None:
        parts.append(vm._mesh_object(context, coll, rig, game, title + " Hands", hands, materials={p: look(p) for p in hands["materials"]}))
    if KIT_MESH in model.mesh_names:
        mesh = model.mesh(KIT_MESH)
        worn = vm._mesh_object(context, coll, rig, game, title + " Defuse Kit", mesh, materials={p: look(p) for p in mesh["materials"]})
        worn["cs2_kit"] = True
        parts.append(worn)
        rig.cs2studio_kit = {"always": 'ON', "never": 'OFF'}.get(kit, 'AUTO')
    for p in parts:
        p["cs2_viewmodel_rig"] = rig
        p["cs2_agent_part"] = True              # rain and frost of the weapon stay on the weapon

    if weapon is not None:
        rig["cs2_viewmodel_weapon"] = weapon
        vm.follow(warm, rig, {n: wnames[n] for n in warm.data.bones.keys() if n in wnames})
        warm["cs2_viewmodel_rig"] = rig
        vm._carry(warm, rig, wnames, wsk)
        if key == "c4":
            utility.follow_rig(weapon)
        elif key == "molotov":
            molotov.add_fire(context, game, rig, weapon)
    actions = import_clips(context, game, rig, key, wnames, clips)
    if weapon is not None and key != "molotov":
        from . import effects
        try:
            effects.add(context, game, rig, weapon, wnames, actions)
        except (ValueError, KeyError, IndexError, RuntimeError, OSError) as e:      # an agent without the flash is still one
            print("CS2 effects:", e)
    _hold_tools(context, game, rig, model)
    if wires in (0, 1, 2):
        from . import defusing
        rig.cs2studio_wires = defusing.PAIRS[wires]
    if len(clips) == 1 and free(clips[0][1]):
        pose_only(context, rig, actions[0])
    elif actions:
        vm.set_action(context, rig, actions[0])
    if key == "molotov":
        utility.refresh(weapon, context)
    show_kit(rig)
    for o in context.selected_objects:
        o.select_set(False)
    rig.select_set(True)
    context.view_layer.objects.active = rig
    return rig


def safe_clip(path):
    """A clip the program may ask for: inside the game's animation folder."""
    first, *more = path.split("|")
    clip = r"animation/anims/[A-Za-z0-9_/]+\.vnmclip(\+non_additive\.vnmclip)?"
    return bool(re.fullmatch(clip, first) or first in ("rest", "tpose")) and \
        all(re.fullmatch(r"((sound|parts|grip|far|flash|pet)=)?" + clip, p) or re.fullmatch(r"frame=\d{1,3}|shell=\w+(\+end)?|say=[A-Za-z.]+", p) for p in more)


def safe_patch(name):
    return name == "" or bool(re.fullmatch(r"[A-Za-z0-9_]+(/[A-Za-z0-9_]+)*", name))


# ---------------------------------------------------------------------- what one changes after the import

LOOK = "CS2 Look At"
_LIBRARY = {"key": None, "clips": [], "items": []}


def selected(context, viewmodels=False):
    """The rig of the selected agent (the rig, the body, what they hold), or None. viewmodels: or of a viewmodel."""
    rig = vm.rig_of(context.active_object)
    return rig if rig is not None and (viewmodels or rig.get("cs2_whole")) else None


def kit_of(rig):
    return next((c for c in rig.children if c.get("cs2_kit")), None)


def _playing(rig):
    """The names of the clips that play."""
    act = rig.animation_data.action if rig.animation_data is not None else None
    return {e.clip for e in rig.cs2studio_seq} if rig.cs2studio_seq_on else {act.get("cs2_clip_name")} if act is not None else set()


def show_tools(rig, scene=None):
    """The multimeter and the bomb are there while somebody defuses; in a sequence they come and go with those clips."""
    from . import defusing, sequence
    if not defusing.tools_of(rig):
        return
    scene = scene or bpy.context.scene
    kit = kit_of(rig)
    pair = rig.cs2studio_wires if rig.cs2studio_wires != 'AUTO' else 'BG' if kit is not None and not kit.hide_render else 'BY'
    if rig.cs2studio_seq_on:
        times = []
        for p in sequence.plan(rig, scene.render.fps / scene.render.fps_base):
            if defusing.is_defusing(p.act.get("cs2_clip")):
                a, b = int(p.start + p.blend / 2), int(math.ceil(p.start + p.dur))
                if times and a <= times[-1][1] + 1:
                    times[-1] = (times[-1][0], b)
                else:
                    times.append((a, b))
        if times and times[0][0] <= scene.frame_start and times[-1][1] >= scene.frame_end:
            times = None                    # all the time
        elif times and times[-1][1] >= scene.frame_end:
            times[-1] = (times[-1][0], scene.frame_end + 1)
        defusing.show(rig, scene, times, pair)
        return
    act = rig.animation_data.action if rig.animation_data is not None else None
    on = act is not None and defusing.is_defusing(act.get("cs2_clip"))
    defusing.show(rig, scene, None if on else [], pair)
    if on:
        frame = scene.frame_current
        scene.frame_set(int(act.frame_range[1]))        # standing or crouching: the wires hang from where the hand is then
        defusing.relay(rig)
        scene.frame_set(frame)


def _hold_tools(context, game, rig, model=None):
    """After clips were read: the multimeter and the bomb come along with the first one that defuses."""
    from . import defusing
    if defusing.tools_of(rig):
        return
    act = next((a for a in vm.clip_actions(rig) if defusing.is_defusing(a.get("cs2_clip"))), None)
    if act is None:
        return
    ad = rig.animation_data or rig.animation_data_create()
    was, frame = ad.action, context.scene.frame_current
    muted = [(t, t.mute) for t in ad.nla_tracks]
    for t, _m in muted:
        t.mute = True
    ad.action = act
    context.scene.frame_set(int(act.frame_range[1]))
    try:
        defusing.add(context, game, rig, model or vm.agent_model(game, rig["cs2_agent"]))
    except (ValueError, KeyError, IndexError, RuntimeError, OSError) as e:      # an agent without them can still defuse
        print("CS2 defusing:", e)
    ad.action = was
    for t, m in muted:
        t.mute = m
    context.scene.frame_set(frame)


def show_kit(rig):
    """The defuse kit is there always, never, or while one of the clips that play defuses the bomb."""
    kit = kit_of(rig) if rig.get("cs2_whole") else None
    if kit is None:
        show_tools(rig)
        return
    on = rig.cs2studio_kit == 'ON'
    if rig.cs2studio_kit == 'AUTO':
        names = _playing(rig)
        on = any("/defuse/" in str(a.get("cs2_clip") or "") for a in vm.clip_actions(rig) if a.get("cs2_clip_name") in names)
    if kit.hide_render == on or kit.hide_viewport == on:
        kit.hide_render = kit.hide_viewport = not on
    show_tools(rig)


def unpack(text):
    """[(group, name, path)] from the packed list the program sends and the rig keeps; [] if it can't be read."""
    if not isinstance(text, str) or not text:
        return []
    try:
        z = zlib.decompressobj()
        raw = z.decompress(base64.b64decode(text), 4 << 20)
        if z.unconsumed_tail:                   # far more than the game has
            return []
        return [tuple(str(x)[:400] for x in c) for c in json.loads(raw)[:3000] if isinstance(c, list) and len(c) == 3]
    except (ValueError, TypeError, zlib.error):
        return []


def library(rig):
    """[(group, name, path)] of the clips that fit the agent and what they hold."""
    raw = rig.get("cs2_agent_clips") or ""
    if _LIBRARY["key"] != raw:
        clips = unpack(raw)
        items = [(str(i), name if name.startswith(group) else "%s  (%s)" % (name, group), path.split("|")[0], i) for i, (group, name, path) in enumerate(clips)]
        _LIBRARY.update(key=raw, clips=clips, items=items)      # (Blender needs the texts to stay alive)
    return _LIBRARY["clips"]


def _weapon_bones(rig, wsk):
    """{bone of the weapon: the rig's bone}, as viewmodel._add_weapon_bones named them."""
    return {n: "weapon_" + n if "weapon_" + n in rig.data.bones else n for n in wsk.bones}


def play(context, rig, name, path):
    """Shows one of the library's clips; it is read when it isn't there yet. In a sequence it comes after the selected one."""
    from . import browser as br, cs2data as cd, effects, sequence
    act = next((a for a in vm.clip_actions(rig) if a.get("cs2_clip_name") == name), None)
    if act is None:
        game = cd.Game.open(br.cs2_root(context))
        weapon = vm.weapon_of(rig)
        key = weapon.get("cs2_weapon") if weapon is not None else ""
        names = _weapon_bones(rig, vm.weapon_skeleton(game, key)) if key else {}
        now = rig.animation_data.action if rig.animation_data is not None else None
        if rig.get("cs2_pet") and not rig.get("cs2_agent"):
            from . import pet
            act = pet.import_clips(context, game, rig, [(name, path)])[0]
        else:
            act = import_clips(context, game, rig, key, names, [(name, path)])[0]
        rig.animation_data.action = now
        if rig.get("cs2_agent"):
            _hold_tools(context, game, rig)
        if key and key != "molotov":
            try:
                effects.renew(context, game, rig, weapon, names, vm.clip_actions(rig))
            except (ValueError, KeyError, IndexError, RuntimeError, OSError) as e:
                print("CS2 effects:", e)
    if free(path) and not rig.cs2studio_seq_on:
        pose_only(context, rig, act)
        return None
    if rig.cs2studio_seq_on:
        seq, i = rig.cs2studio_seq, rig.cs2studio_seq_index
        e = seq.add()
        e.clip = name
        at = min(i + 1, len(seq) - 1)
        seq.move(len(seq) - 1, at)
        rig.cs2studio_seq_index = at
        sequence.build(rig, context.scene)
    else:
        keep_own(rig)
        vm.set_action(context, rig, act)
    return act


def _library_items(self, context):
    rig = selected(context)
    if rig is None or not library(rig):
        return [("NONE", "No Animations", "", 0)]
    return _LIBRARY["items"]


class CS2STUDIO_OT_agent_clip(Operator):
    bl_idname = "cs2studio.agent_clip"
    bl_label = "All Animations"
    bl_description = "Search every animation of the game that fits this agent and what they hold"
    bl_options = {'REGISTER', 'UNDO'}
    bl_property = "pick"

    pick: EnumProperty(name="Animation", items=_library_items)

    @classmethod
    def poll(cls, context):
        rig = selected(context)
        return rig is not None and bool(rig.get("cs2_agent_clips"))

    def invoke(self, context, _event):
        context.window_manager.invoke_search_popup(self)
        return {'FINISHED'}

    def execute(self, context):
        rig = selected(context)
        clips = library(rig)
        if not self.pick.isdigit() or int(self.pick) >= len(clips):
            return {'CANCELLED'}
        _group, name, path = clips[int(self.pick)]
        try:
            play(context, rig, name, path)
        except (ValueError, KeyError, OSError, RuntimeError) as e:
            self.report({'ERROR'}, "The animation can't be read: %s" % e)
            return {'CANCELLED'}
        return {'FINISHED'}


class CS2STUDIO_OT_agent_remove(Operator):
    bl_idname = "cs2studio.agent_remove"
    bl_label = "Remove Agent"
    bl_description = "Delete the agent with their gloves and animations. What they hold stays"
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        return selected(context) is not None

    def execute(self, context):
        rig = selected(context)
        weapon = vm.weapon_of(rig)
        vm.remove(rig)
        if weapon is not None:
            context.view_layer.objects.active = weapon
            weapon.select_set(True)
        return {'FINISHED'}


def _look_changed(self, context):
    """The eyes follow the bone "eye_target": it goes to the object, or back to where the agent looks straight ahead."""
    pb = self.pose.bones.get("eye_target") if self.type == 'ARMATURE' and self.library is None else None
    if pb is None:
        return
    c = pb.constraints.get(LOOK)
    if self.cs2studio_look_at is None:
        if c is not None:
            pb.constraints.remove(c)
        return
    if c is None:
        c = pb.constraints.new('COPY_LOCATION')
        c.name = LOOK
    c.target = self.cs2studio_look_at


def draw(layout, context, rig):
    """What one changes on an agent or a viewmodel after the import."""
    from . import sequence
    whole = bool(rig.get("cs2_whole"))
    box = layout.box()
    row = box.row(align=True)
    name = rig.name
    row.label(text=name[:name.rfind(" Rig")] if " Rig" in name else name, icon='USER' if whole else 'VIEW_PAN')
    row.operator(CS2STUDIO_OT_agent_remove.bl_idname if whole else "cs2studio.viewmodel_remove", text="", icon='TRASH')

    def more(col):
        if rig.get("cs2_agent_clips"):
            col.operator(CS2STUDIO_OT_agent_clip.bl_idname, icon='VIEWZOOM', text="Add an Animation" if rig.cs2studio_seq_on else "All Animations")
    act = rig.animation_data.action if rig.animation_data is not None else None
    from . import firstperson
    if firstperson.view_of(rig) is not None:
        box.label(text="Moves with the viewmodel", icon='LINKED')
    elif not whole or rig.cs2studio_seq_on or act is not None and act.get("cs2_clip"):
        sequence.draw_clip(box, rig, more)
    else:
        # the T-Pose, or an animation of one's own
        box.label(text="Pose it yourself (Pose Mode)" if act is None else act.name, icon='POSE_HLT' if act is None else 'ACTION')
        more(box)
    if rig.get("cs2_pet"):
        from . import pet
        pet.draw(box, rig)
    if not whole:
        vm.draw_small_view(box, rig)
        firstperson.draw(box, context.scene, rig)
    if whole and kit_of(rig) is not None:
        split = box.split(factor=0.35, align=True)
        split.label(text="Defuse Kit")
        split.prop(rig, "cs2studio_kit", text="")
    if whole:
        from . import defusing
        if any(not o.hide_viewport for o in defusing.tools_of(rig)):
            split = box.split(factor=0.35, align=True)
            split.label(text="Wires")
            row = split.row(align=True)
            row.prop(rig, "cs2studio_wires", text="")
            row.operator(CS2STUDIO_OT_wires_reset.bl_idname, text="", icon='LOOP_BACK')
    if any(c.constraints.get("Looks At") for c in rig.children):
        box.prop(rig, "cs2studio_look_at", text="Eyes", icon='HIDE_OFF', placeholder="straight ahead")
    gloves = next((c for c in rig.children if c.get("cs2_glove")), None) or vm.glove_of(rig)
    if gloves is not None and not gloves.get("cs2_paintindex"):
        gloves = None
    if gloves is not None:
        col = box.column(align=True)
        col.label(text="Gloves", icon='VIEW_PAN')
        row = col.row(align=True)
        row.prop(gloves, "cs2studio_glove_wear", slider=True)
        row.prop(gloves, "cs2studio_float_unlocked", text="", icon='UNLOCKED' if gloves.cs2studio_float_unlocked else 'LOCKED')
        if gloves.get("cs2_glove_seeded"):
            col.prop(gloves, "cs2studio_glove_seed")


class CS2STUDIO_OT_agent_part(Operator):
    bl_idname = "cs2studio.agent_part"
    bl_label = "Show"
    bl_description = "Select the agent or viewmodel for its settings, or what it holds for the stickers and the charm"
    bl_options = {'REGISTER', 'UNDO'}

    weapon: BoolProperty(options={'SKIP_SAVE'})

    def execute(self, context):
        rig = selected(context, viewmodels=True)
        o = vm.weapon_of(rig) if rig is not None and self.weapon else rig
        if o is None or o.name not in context.view_layer.objects:
            return {'CANCELLED'}
        if context.object is not None and context.object.mode != 'OBJECT':
            bpy.ops.object.mode_set(mode='OBJECT')
        for x in context.selected_objects:
            x.select_set(False)
        o.hide_set(False)
        o.select_set(True)
        context.view_layer.objects.active = o
        return {'FINISHED'}


class CS2STUDIO_OT_wires_reset(Operator):
    bl_idname = "cs2studio.wires_reset"
    bl_label = "Reset Wires"
    bl_description = "The wires of the multimeter are curves: select one of the small balls on them and move it (G). This lays them as they were"
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        from . import defusing
        rig = selected(context)
        return rig is not None and defusing.moved(rig)

    def execute(self, context):
        from . import defusing
        defusing.relay(selected(context), anew=True)
        return {'FINISHED'}


def draw_in_studio(layout, context, rig):
    """In the CS2 Studio window there is room for one of them: the settings while the agent or viewmodel itself is
    selected (True), a row that leads to them while it is the weapon."""
    held, active = vm.weapon_of(rig), context.active_object
    own = [o for o in (held, importer.armature_of(held) if held is not None else None) if o is not None]
    if active in own or active is not None and active.parent in own:
        row = layout.row(align=True)
        name = rig.name
        row.label(text=name[:name.rfind(" Rig")] if " Rig" in name else name, icon='USER' if rig.get("cs2_whole") else 'VIEW_PAN')
        row.operator(CS2STUDIO_OT_agent_part.bl_idname, text="Clip and Settings", icon='PREFERENCES').weapon = False
        return False
    if held is not None:
        layout.operator(CS2STUDIO_OT_agent_part.bl_idname, text="Stickers and Charm", icon='BACK').weapon = True
    draw(layout, context, rig)
    return True


def register():
    bpy.utils.register_class(CS2STUDIO_OT_agent_clip)
    bpy.utils.register_class(CS2STUDIO_OT_agent_part)
    bpy.utils.register_class(CS2STUDIO_OT_wires_reset)
    bpy.utils.register_class(CS2STUDIO_OT_agent_remove)
    bpy.types.Object.cs2studio_kit = EnumProperty(
        name="Defuse Kit", description="When the agent wears the defuse kit", options=set(), update=lambda self, context: show_kit(self),
        items=[('AUTO', "While Defusing", "In the animations that defuse the bomb"), ('ON', "Always", "In every animation"), ('OFF', "Never", "Not at all")])
    bpy.types.Object.cs2studio_look_at = PointerProperty(
        name="Eyes Look At", type=bpy.types.Object, update=_look_changed, options=set(),
        poll=lambda self, o: o != self and not o.get("cs2_agent_part"),
        description="What the agent looks at, for example the camera. Empty: straight ahead")


def unregister():
    del bpy.types.Object.cs2studio_look_at
    del bpy.types.Object.cs2studio_kit
    bpy.utils.unregister_class(CS2STUDIO_OT_agent_remove)
    bpy.utils.unregister_class(CS2STUDIO_OT_wires_reset)
    bpy.utils.unregister_class(CS2STUDIO_OT_agent_part)
    bpy.utils.unregister_class(CS2STUDIO_OT_agent_clip)
    _LIBRARY.update(key=None, clips=[], items=[])
