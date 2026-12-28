"""The agent around a first-person view, and renders that keep the two apart.

An imported viewmodel brings its agent along. They stand where the viewmodel's camera is, turn with it, bend with it when it
looks up or down, and play the third-person clip that goes with the first-person one.

Two view layers are rendered, and the compositor lays the first over the second:
    Viewmodel   only the arms and the weapon, on nothing. The scene around them gives light, shadow and reflections, but the
                camera doesn't see it. The agent isn't there.
    Scene       everything else. The viewmodel isn't there; the agent is, but the viewmodel's own camera only sees their
                shadow and their reflections.
From any other camera the agent is seen and the viewmodel is not: a driver on each object asks which camera is active.
The layer one works in keeps showing everything and isn't rendered.

Collections and layers are never touched while Blender renders (it crashes)."""

import json
import math

import bpy
from bpy.app.handlers import persistent
from bpy.props import BoolProperty, StringProperty
from mathutils import Matrix, Vector

from . import firing, viewmodel as vm

EYE = 64.0 * vm.INCH                # the game's eyes above the feet, standing
NUMBER = "cs2_first_person"         # on the camera of a viewmodel with an agent, and on both rigs: which one it is
BODY, VIEW = "cs2_fp_body", "cs2_fp_view"
TAG = "cs2_fp"                      # what a collection or a view layer of ours is for
# how much of the look up and down each bone of the spine takes; together all of it, so the weapon points where one looks
BEND = {"spine_0": 0.15, "spine_1": 0.2, "spine_2": 0.3, "spine_3": 0.35}
BLEND = 0.15                        # seconds from one third-person clip into the next
REST = "Stand"
STAYS = ("Throw", "Plant", "Inject")        # after these the hands are empty: no going back to holding the thing
LOOSE = "Loose Objects (for the viewmodel's light)"
OVER, FILES = "CS2 Viewmodel Over Scene", "CS2 Save Separately"


# ---------------------------------------------------------------------- who belongs together

def body_of(rig):
    b = rig.get(BODY) if rig is not None else None
    return b if isinstance(b, bpy.types.Object) and b.name in bpy.data.objects else None


def view_of(body):
    r = body.get(VIEW) if body is not None else None
    return r if isinstance(r, bpy.types.Object) and r.name in bpy.data.objects else None


def _empty(name, coll, parent=None, at=(0.0, 0.0, 0.0)):
    o = bpy.data.objects.new(name, None)
    o.empty_display_type, o.empty_display_size = 'PLAIN_AXES', 0.02
    o.hide_select = o.hide_render = True
    coll.objects.link(o)
    o.parent = parent
    o.location = at
    return o


def _stand(body, cam, coll, title):
    """The agent under the camera: feet on the floor, turned and bent with it."""
    look = _empty(title + " Look", coll, cam, (0.0, 0.0, -1.0))
    turn = _empty(title + " Turn", coll)
    c = turn.constraints.new('COPY_LOCATION')
    c.target = cam
    c = turn.constraints.new('LOCKED_TRACK')
    c.target, c.track_axis, c.lock_axis = look, 'TRACK_Y', 'LOCK_Z'
    nod = _empty(title + " Nod", coll, turn)
    c = nod.constraints.new('LOCKED_TRACK')
    c.target, c.track_axis, c.lock_axis = look, 'TRACK_Y', 'LOCK_X'
    for o in (look, turn, nod):
        o[VIEW] = body
    body.parent = turn
    body.matrix_parent_inverse = Matrix.Identity(4)
    # (a Source model looks down -Y here)
    body.matrix_basis = Matrix.Translation((0.0, 0.0, -EYE)) @ Matrix.Rotation(math.pi, 4, 'Z')
    for bone, part in BEND.items():
        pb = body.pose.bones.get(bone)
        if pb is None:
            continue
        c = pb.constraints.new('COPY_ROTATION')
        c.name = "CS2 Look Up and Down"
        c.target = nod
        c.owner_space = c.target_space = 'CUSTOM'
        c.space_object = turn
        c.mix_mode = 'BEFORE'
        c.influence = part


# ---------------------------------------------------------------------- collections

def _collection(name, kind, parent):
    c = bpy.data.collections.new(name)
    c[TAG] = kind
    parent.children.link(c)
    return c


def _move(objects, coll):
    for o in objects:
        for c in list(o.users_collection):
            c.objects.unlink(o)
        coll.objects.link(o)


def _backdrop(cam, coll, title):
    """A hole behind the viewmodel, for its own layer only: the sky lights it, but the background stays empty."""
    import bmesh
    me = bpy.data.meshes.new(title + " Backdrop")
    bm = bmesh.new()
    bmesh.ops.create_icosphere(bm, subdivisions=3, radius=1.0)
    bm.to_mesh(me)
    bm.free()
    mat = bpy.data.materials.get("CS2 Backdrop")
    if mat is None:
        mat = bpy.data.materials.new("CS2 Backdrop")
        mat.use_nodes = True
        nt = mat.node_tree
        nt.nodes.clear()
        nt.links.new(nt.nodes.new('ShaderNodeHoldout').outputs[0], nt.nodes.new('ShaderNodeOutputMaterial').inputs["Surface"])
    me.materials.append(mat)
    o = bpy.data.objects.new(me.name, me)
    coll.objects.link(o)
    o.parent = cam
    o.hide_select = True
    o.display_type = 'WIRE'
    for ray in ("diffuse", "glossy", "transmission", "volume_scatter", "shadow"):
        if hasattr(o, "visible_" + ray):
            setattr(o, "visible_" + ray, False)
    _fit(o, cam)
    return o


def _fit(ball, cam):
    r = min(500.0, cam.data.clip_end * 0.5)
    if abs(ball.scale.x - r) > 1e-3:
        ball.scale = (r, r, r)


def _seen(o, number, own):
    """Seen by its viewmodel's camera only (own), or by every other camera only."""
    if o.type in ('EMPTY', 'ARMATURE', 'CAMERA', 'SPEAKER') or not hasattr(o, "visible_camera"):
        return
    # (the frame is only in it so that it is looked at again when a marker switches the camera)
    expression = "(fp %s %d) + frame * 0" % ("==" if own else "!=", number)
    fc = o.animation_data.drivers.find("visible_camera") if o.animation_data is not None else None
    if fc is None:
        if not o.visible_camera:
            return
        fc = o.driver_add("visible_camera")
        v = fc.driver.variables.new()
        v.name, v.type = "fp", 'CONTEXT_PROP'
        t = v.targets[0]
        t.context_property = 'ACTIVE_SCENE'
        t.data_path = 'camera["%s"]' % NUMBER
        t.use_fallback_value, t.fallback_value = True, 0.0
        fc.driver.type = 'SCRIPTED'
    if fc.driver.expression != expression:
        fc.driver.expression = expression


# ---------------------------------------------------------------------- view layers

def layers(scene):
    return {vl[TAG]: vl for vl in scene.view_layers if vl.get(TAG)}


def _like(a, b):
    """The settings of one view layer on another."""
    for src, dst in ((a, b), (getattr(a, "cycles", None), getattr(b, "cycles", None)), (getattr(a, "eevee", None), getattr(b, "eevee", None))):
        if src is None or dst is None:
            continue
        for p in src.bl_rna.properties:
            if p.is_readonly or p.identifier in ("name", "use") or p.identifier.startswith("active_") or p.type in ('COLLECTION',):
                continue
            try:
                setattr(dst, p.identifier, getattr(src, p.identifier))
            except (AttributeError, TypeError, RuntimeError):
                pass


def _make_layers(context, scene):
    have = layers(scene)
    work = have.get("work")
    if work is None:
        work = context.view_layer if context.view_layer.name in scene.view_layers else scene.view_layers[0]
        work[TAG] = "work"
        work["cs2_fp_use"] = int(work.use)
    for kind, name in (("room", "Scene"), ("view", "Viewmodel")):
        if kind not in have:
            vl = scene.view_layers.new(name)
            vl[TAG] = kind
            _like(work, vl)
    work.use = False
    scene.render.use_single_layer = False


def _put(lc, **flags):
    for k, v in flags.items():
        if getattr(lc, k) != v:
            setattr(lc, k, v)


def _loose(scene):
    """A view layer can only be told about collections: what lies in none gets a second place in one."""
    coll = next((c for c in scene.collection.children if c.get(TAG) == "loose"), None)
    out = list(scene.collection.objects)
    if coll is None:
        if not out:
            return
        coll = _collection(LOOSE, "loose", scene.collection)
    for o in out:
        if o.name not in coll.objects:
            coll.objects.link(o)
    for o in list(coll.objects):
        if o.name not in scene.collection.objects and len(o.users_collection) > 1:
            coll.objects.unlink(o)


def sync(scene):
    """Collections and settings one adds or changes later, in both rendered layers."""
    have = layers(scene)
    work, room, view = (have.get(k) for k in ("work", "room", "view"))
    if work is None or room is None or view is None:
        return
    _loose(scene)
    # Cycles can leave something out for the camera alone; EEVEE cuts its shape out instead
    hide, other = ("indirect_only", "holdout") if scene.render.engine == 'CYCLES' else ("holdout", "indirect_only")

    def walk(lc, mine, layer):
        for c in lc.children:
            kind = c.collection.get(TAG)
            w = next((x for x in mine.children if x.collection == c.collection), None) if mine is not None else None
            if kind in ("backdrop", "loose") and layer == "work":
                _put(c, exclude=True)
            elif layer == "view":
                if kind in ("top", "view", "backdrop"):
                    _put(c, exclude=False, holdout=False, indirect_only=False)
                elif kind == "body":
                    _put(c, exclude=True)
                else:
                    _put(c, exclude=bool(w is not None and w.exclude and kind != "loose"))
                    if not c.exclude:
                        _put(c, **{hide: True, other: False})
            elif layer == "room":
                if kind in ("view", "backdrop", "loose"):
                    _put(c, exclude=True)
                elif kind is None and w is not None:
                    _put(c, exclude=w.exclude)
                    if not c.exclude:
                        _put(c, holdout=w.holdout, indirect_only=w.indirect_only)
            walk(c, w, layer)
    for kind, vl in (("work", work), ("room", room), ("view", view)):
        walk(vl.layer_collection, work.layer_collection, kind)
    for coll in bpy.data.collections:
        kind = coll.get(TAG)
        if kind in ("view", "body"):
            for o in coll.all_objects:
                _seen(o, coll.get(NUMBER, 0), kind == "view")
        elif kind == "backdrop":
            for o in coll.objects:
                if o.parent is not None and o.parent.type == 'CAMERA':
                    _fit(o, o.parent)


# ---------------------------------------------------------------------- compositor

def _layer_node(tree, scene, layer, at):
    n = tree.nodes.new("CompositorNodeRLayers")
    n.scene, n.layer = scene, layer
    n.location = at
    n.label = layer
    return n


def compose(scene):
    """The viewmodel over the scene, before anything else the compositor does (as CS2 Look)."""
    from . import look
    have = layers(scene)
    if "view" not in have:
        return
    tree = scene.compositing_node_group
    if tree is not None and tree.library is not None:
        return
    if tree is None:
        tree = bpy.data.node_groups.new("CS2 First Person Compositing", "CompositorNodeTree")
        tree["cs2_fp_tree"] = 1
        tree.interface.new_socket("Image", in_out='OUTPUT', socket_type='NodeSocketColor')
        out = tree.nodes.new("NodeGroupOutput")
        out.location = (500, 0)
        tree.links.new(_layer_node(tree, scene, have["room"].name, (0, 0)).outputs["Image"], out.inputs[0])
        scene.compositing_node_group = tree
    if tree.nodes.get(OVER) is None:
        for n in tree.nodes:
            if n.bl_idname == "CompositorNodeRLayers" and n.scene == scene and n.layer == have["work"].name:
                n["cs2_fp_layer"] = n.layer
                n.layer = have["room"].name
        shade = look.node_of(scene)
        end = shade.inputs["Image"] if shade is not None else look._output(tree)
        if end is None or not end.is_linked:
            return
        source = end.links[0].from_socket
        over = tree.nodes.new("CompositorNodeAlphaOver")
        over.name = over.label = OVER
        x, y = source.node.location
        over.location = (x + 280, y - 220)
        tree.links.new(source, over.inputs["Background"])
        tree.links.new(_layer_node(tree, scene, have["view"].name, (x, y - 420)).outputs["Image"], over.inputs["Foreground"])
        tree.links.new(over.outputs["Image"], end)
        if "cs2_fp_compositing" not in scene:
            scene["cs2_fp_compositing"] = int(scene.render.use_compositing)
        scene.render.use_compositing = True
    _files(scene, tree)


def _files(scene, tree):
    """Both pictures as files of their own, next to the finished one."""
    n, over = tree.nodes.get(FILES), tree.nodes.get(OVER)
    if not scene.cs2studio_fp_files:
        for x in [x for x in tree.nodes if x.name.startswith(FILES)]:
            tree.nodes.remove(x)
        return
    if over is None:
        return
    if n is None:
        x, y = over.location
        n = tree.nodes.new("CompositorNodeOutputFile")
        n.name = n.label = FILES
        n.location = (x + 260, y - 420)
        n.format.media_type = 'IMAGE'
        n.format.file_format, n.format.color_mode, n.format.color_depth = 'PNG', 'RGBA', '8'
        n.file_name = ""
        n.save_as_render = True                 # in the colours one sees, like the finished picture
        for name in ("viewmodel", "scene"):
            n.file_output_items.new('RGBA', name).save_as_render = True
        front, back = over.inputs["Foreground"].links[0].from_socket, over.inputs["Background"].links[0].from_socket
        # a flash adds light and covers nothing: in a file it needs to cover as much as it glows, or it is lost
        parts = tree.nodes.new("CompositorNodeSeparateColor")
        parts.name, parts.location = FILES + " 1", (x - 60, y - 420)
        tree.links.new(front, parts.inputs[0])
        a = parts.outputs["Alpha"]
        for i in range(3):
            m = tree.nodes.new("ShaderNodeMath")
            m.name, m.operation, m.use_clamp, m.hide = "%s %d" % (FILES, i + 2), 'MAXIMUM', True, True
            m.location = (x + 40 + 40 * i, y - 600 - 40 * i)
            tree.links.new(a, m.inputs[0])
            tree.links.new(parts.outputs[i], m.inputs[1])
            a = m.outputs[0]
        whole = tree.nodes.new("CompositorNodeCombineColor")
        whole.name, whole.location = FILES + " 5", (x + 130, y - 420)
        for i in range(3):
            tree.links.new(parts.outputs[i], whole.inputs[i])
        tree.links.new(a, whole.inputs["Alpha"])
        tree.links.new(whole.outputs[0], n.inputs[0])
        tree.links.new(back, n.inputs[1])
    n.directory = scene.cs2studio_fp_folder


# ---------------------------------------------------------------------- the third-person clips, in time with the first-person ones

def _spans(rig, acts, which, fps):
    """What the agent does: [(start, stop, action, first frame, speed, stands still)] on the timeline."""
    from . import sequence
    rest = acts.get(REST)
    # [action, start, first frame of it, frames of one round, rounds, speed]
    if rig.cs2studio_seq_on:
        plan = sequence.plan(rig, fps)
        parts = [[p.act, p.start, p.src0, p.length, max(1, round(p.total / p.length)), p.speed] for p in plan]
        end = plan[-1].start + plan[-1].dur if plan else 0.0
        for x, p in zip(parts[1:], plan[1:]):
            # in the middle of the blend, so that the last shot before it still happens; a shot itself keeps its moment
            if firing.moments_of(p.act).get("shot") is None:
                x[1] += p.blend * 0.5
                x[2] += p.blend * 0.5 * p.speed
    else:
        parts = [[a, at, src, length, 1, speed] for a, at, src, length, _all, speed in firing.playing(rig, fps)]
        end = parts[0][1] + parts[0][3] / parts[0][5] if parts else 0.0
    if not parts or rest is None:
        return []
    out = []

    def add(start, stop, act=rest, first=0.0, speed=1.0, still=False):
        if stop - start < 0.5:
            return
        if out and act is rest and out[-1][2] is rest:
            out[-1] = (out[-1][0], stop) + out[-1][2:]
        else:
            out.append((start, stop, act, first, speed, still))
    for i, (act, start, src0, length, turns, speed) in enumerate(parts):
        stop = parts[i + 1][1] if i + 1 < len(parts) else end
        name, only_end = which.get(act.get("cs2_clip_name"), ("", 0))
        world = acts.get(name)
        if world is None:
            add(start, stop)
            continue
        whole = world.frame_range[1] - world.frame_range[0]
        if only_end:
            add(start, stop, world, whole - 1.0, 1.0, True)
            continue
        first, period = max(0.0, src0 - act.frame_range[0]), length / speed
        for k in range(turns):
            a = start + k * period
            if a >= stop - 0.5:
                break
            b = stop if k == turns - 1 else min(stop, a + period)
            run = (whole - first) / speed
            if run < 1.0:
                add(a, b)
            elif name.startswith(STAYS):
                add(a, b, world, first, speed)
            else:
                add(a, min(b, a + run), world, first, speed)
                add(a + run, b)
    return out


def _entries(spans, fps):
    """The spans as entries of the sequencer: each begins where the one before ends, minus its blend."""
    out, end = [], None

    def add(clip, start, frames, speed=1.0, **more):
        nonlocal end
        blend = max(0.0, end - start) if end is not None else 0.0
        out.append(dict({"clip": clip["cs2_clip_name"], "speed": speed, "blend": blend / fps}, **more))
        end = (start if end is None else end - blend) + frames
    for i, (start, stop, act, first, speed, still) in enumerate(spans):
        # (no blend longer than half of what comes next, or the sequencer moves things apart)
        tail = min(BLEND * fps, 0.5 * (spans[i + 1][1] - spans[i + 1][0])) if i + 1 < len(spans) else 0.0
        need = stop - start + tail
        whole = act.frame_range[1] - act.frame_range[0]
        if still:
            add(act, start, max(1.0, need), cut_start=max(0, int(whole) - 1), hold=max(0.0, need - 1.0) / fps)
        elif act.get("cs2_clip_name") == REST:
            n = min(50, int(need // whole))
            if n:
                add(act, start, n * whole, repeat=n)
            left = need - n * whole
            if left > 0.5:
                cut = max(0, int(whole - left))
                add(act, start if not n else end, whole - cut, cut_end=cut)
        else:
            first = int(first)
            there = (whole - first) / speed
            cut = max(0, int((there - need) * speed)) if there > need else 0
            wait = max(0.0, need - there)
            add(act, start, (whole - first - cut) / speed + wait, speed, cut_start=first, cut_end=cut, hold=wait / fps)
    return out


def mirror(rig, scene=None):
    """The agent plays what their first-person view plays."""
    from . import sequence
    body = body_of(rig)
    if body is None:
        return
    scene = scene or bpy.context.scene
    fps = scene.render.fps / scene.render.fps_base
    try:
        which = json.loads(rig.get("cs2_fp_clips") or "{}")
    except ValueError:
        which = {}
    acts = {a["cs2_clip_name"]: a for a in vm.clip_actions(body)}
    entries = _entries(_spans(rig, acts, which, fps), fps)
    if not entries:
        return
    keep = (scene.frame_start, scene.frame_end, scene.frame_current)
    before, sequence._QUIET = sequence._QUIET, True
    try:
        body.cs2studio_seq.clear()
        for d in entries:
            e = body.cs2studio_seq.add()
            for k, v in d.items():
                setattr(e, k, v)
        body.cs2studio_seq_index = 0
        body["cs2_seq_on"] = True
        body.cs2studio_sound_on = False             # one hears it from the viewmodel already
        body.cs2studio_fx_on = rig.cs2studio_fx_on
    finally:
        sequence._QUIET = before
    sequence.build(body, scene)
    scene.frame_start, scene.frame_end = keep[:2]
    scene.frame_set(keep[2])


# ---------------------------------------------------------------------- putting it together

def join(context, rig, body, which, title, view_objects, body_objects, made):
    """The viewmodel and its agent as one. which: {first-person clip: (third-person clip, only its end)}. made: the
    collections the import made, which are empty afterwards."""
    scene = context.scene
    cam = vm.camera_of(rig)
    number = 1 + max((int(o.get(NUMBER, 0)) for o in bpy.data.objects), default=0)
    for o in (cam, rig, body):
        o[NUMBER] = number
    rig[BODY], body[VIEW] = body, rig
    rig["cs2_fp_clips"] = json.dumps(which, separators=(",", ":"))
    cam.location = scene.cursor.location + Vector((0.0, 0.0, EYE))

    top = _collection(title + " First Person", "top", scene.collection)
    view, whole, back = (_collection("%s %s" % (title, n), k, top) for n, k in (("Viewmodel", "view"), ("Agent", "body"), ("Backdrop", "backdrop")))
    for c in (top, view, whole, back):
        c[NUMBER] = number
    _move([o for o in view_objects if o != cam], view)
    _move(body_objects, whole)
    _move([cam], top)
    _stand(body, cam, top, title)
    _backdrop(cam, back, title)
    for c in made:
        if c.name in bpy.data.collections and not c.all_objects and not c.children:
            bpy.data.collections.remove(c)
    whole.name = title + " Agent"            # (the import's own collection had that name until now)
    scene.camera = cam
    _make_layers(context, scene)
    sync(scene)
    compose(scene)
    mirror(rig, scene)


def apart(rig):
    """Before a viewmodel goes: its agent goes too, with what they hold."""
    body = body_of(rig)
    if body is None:
        return
    number = rig.get(NUMBER, 0)
    del rig[BODY]
    weapon = vm.weapon_of(body)
    gone = [weapon] + list(weapon.children_recursive) if weapon is not None else []
    from . import importer
    warm = importer.armature_of(weapon) if weapon is not None else None
    if warm is not None:
        gone += [warm] + list(warm.children_recursive)
    names = {o.name for o in gone}
    vm.remove(body)
    for c in [c for c in bpy.data.collections if c.get(NUMBER) == number and c.get(TAG) == "body"]:
        names |= {o.name for o in c.all_objects}
    names |= {o.name for c in bpy.data.collections if c.get(NUMBER) == number and c.get(TAG) == "backdrop" for o in c.objects}
    names |= {o.name for o in bpy.data.objects if o.get(VIEW) == body or o.get(VIEW) is None and o.name.endswith((" Look", " Turn", " Nod")) and VIEW in o}
    for n in names:
        o = bpy.data.objects.get(n)
        if o is not None:
            bpy.data.objects.remove(o)


def clear(scene):
    """Without a viewmodel that has an agent, the scene renders as it did before."""
    if any(o.get(BODY) for o in scene.objects) or not layers(scene):
        return
    tree = scene.compositing_node_group
    if tree is not None:
        over = tree.nodes.get(OVER)
        if over is not None:
            source = over.inputs["Background"].links[0].from_socket if over.inputs["Background"].is_linked else None
            ends = [l.to_socket for l in over.outputs["Image"].links]
            front = over.inputs["Foreground"].links[0].from_node if over.inputs["Foreground"].is_linked else None
            for n in [x for x in tree.nodes if x.name.startswith(FILES)] + [over] + ([front] if front is not None else []):
                tree.nodes.remove(n)
            for e in ends if source is not None else []:
                tree.links.new(source, e)
        for n in tree.nodes:
            if n.bl_idname == "CompositorNodeRLayers" and n.get("cs2_fp_layer"):
                n.layer = n["cs2_fp_layer"]
                del n["cs2_fp_layer"]
            elif n.bl_idname == "CompositorNodeRLayers" and n.scene == scene and n.layer == layers(scene)["room"].name:
                n.layer = layers(scene)["work"].name
        if tree.get("cs2_fp_tree") and len(tree.nodes) <= 2:
            scene.compositing_node_group = None
            if tree.users == 0:
                bpy.data.node_groups.remove(tree)
    if "cs2_fp_compositing" in scene:
        scene.render.use_compositing = bool(scene["cs2_fp_compositing"])
        del scene["cs2_fp_compositing"]
    for coll in [c for c in bpy.data.collections if c.get(TAG)]:
        if coll[TAG] in ("view", "top"):
            for o in list(coll.objects):
                if o.animation_data is not None and o.animation_data.drivers.find("visible_camera") is not None:
                    o.driver_remove("visible_camera")
                    o.visible_camera = True
        if coll[TAG] in ("loose", "backdrop", "body") or not coll.all_objects:
            bpy.data.collections.remove(coll)
    for coll in [c for c in bpy.data.collections if c.get(TAG)]:
        del coll[TAG]
    have = layers(scene)
    work = have.get("work")
    if work is not None:
        work.use = bool(work.get("cs2_fp_use", 1))
        del work[TAG]
        for k in ("room", "view"):
            if k in have and len(scene.view_layers) > 1:
                scene.view_layers.remove(have[k])


# ---------------------------------------------------------------------- later changes

_KNOWN = {}


def _state(scene, work):
    """What the layers depend on; compared after every change, so it has to be quick."""
    out = [scene.render.engine, len(bpy.data.collections)]

    def walk(lc):
        for c in lc.children:
            out.append((c.name, c.exclude, c.holdout, c.indirect_only))
            walk(c)
    walk(work.layer_collection)
    out.extend(o.name for o in scene.collection.objects)
    for c in scene.collection.children:
        if c.get(TAG) == "top":
            out.append(len(c.all_objects))
    return tuple(out)


@persistent
def _on_update(scene, _depsgraph=None):
    work = next((vl for vl in scene.view_layers if vl.get(TAG) == "work"), None)
    if work is None or bpy.app.is_job_running('RENDER'):
        return
    if _KNOWN.get(scene.name) != _state(scene, work) and not bpy.app.timers.is_registered(_later):
        bpy.app.timers.register(_later, first_interval=0.05)


def _later():
    if bpy.app.is_job_running('RENDER'):
        return 1.0
    for scene in bpy.data.scenes:
        work = next((vl for vl in scene.view_layers if vl.get(TAG) == "work"), None)
        if work is None:
            continue
        try:
            sync(scene)
        except (RuntimeError, ReferenceError, AttributeError) as e:
            print("CS2 first person:", e)
        _KNOWN[scene.name] = _state(scene, work)
    return None


@persistent
def _on_load(_dummy=None):
    _KNOWN.clear()


def _files_changed(self, _context):
    if layers(self):
        compose(self)


def draw(layout, scene, rig):
    if body_of(rig) is None:
        return
    col = layout.column(align=True)
    col.prop(scene, "cs2studio_fp_files", icon='FILE_IMAGE')
    if scene.cs2studio_fp_files:
        col.prop(scene, "cs2studio_fp_folder", text="")


def register():
    bpy.types.Scene.cs2studio_fp_files = BoolProperty(
        name="Save Both Pictures", default=False, update=_files_changed,
        description="Every render also saves the viewmodel alone (transparent background) and the scene without it, as PNG files")
    bpy.types.Scene.cs2studio_fp_folder = StringProperty(
        name="Folder", subtype='DIR_PATH', default="//First Person\\" if bpy.app.build_platform == b'Windows' else "//First Person/", update=_files_changed,
        description="Where they go. // is the folder of the .blend file")
    for lst, fn in ((bpy.app.handlers.depsgraph_update_post, _on_update), (bpy.app.handlers.load_post, _on_load)):
        if fn not in lst:
            lst.append(fn)


def unregister():
    for lst, fn in ((bpy.app.handlers.depsgraph_update_post, _on_update), (bpy.app.handlers.load_post, _on_load)):
        while fn in lst:
            lst.remove(fn)
    if bpy.app.timers.is_registered(_later):
        bpy.app.timers.unregister(_later)
    del bpy.types.Scene.cs2studio_fp_folder
    del bpy.types.Scene.cs2studio_fp_files
