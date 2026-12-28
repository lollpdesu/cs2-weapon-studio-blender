"""The multimeter: what the game puts into the left hand of whoever defuses the bomb, with two wires that run to the bomb.

The wires are straight in the game's model and hang by its cloth. Here each one is a curve with handles: small balls that are
moved like any object (G), and the wire bends along. It begins at the meter and ends at a ball on the bomb. How it hangs at
first is worked out as the desktop program does it (Defusing.cs).
"""
import functools
import math

import bpy
import numpy as np
from mathutils import Matrix, Vector

from . import importer
from . import meshdata as md

METER = "weapons/models/c4/defuse_multimeter.vmdl_c"
BOMB = "weapons/models/c4/weapon_c4.vmdl_c"
PLANTED = (22.0, -11.0, 0.0)                    # in front of the agent's feet (inches, the game's axes)
SLACK = ((9.0, -8.0, 0.0), (9.0, -12.0, 0.0))    # where it falls: forward, away from the knees
START, LENGTH, BESIDE, LEVEL = 5.3759, 48.4094, (1.229, 0.0544), 0.1787
POINTS = 10
# how the game hangs the meter on the bone hand_L: the place, and pitch, yaw and roll (from its program, no model has them)
IN_HAND = ((5.65, 1.26, -1.58), (40.85, -27.3, -134.84))
NAMES = ("A", "B")
# the colours of the two wires; the program numbers them like this. The game has blue with yellow, and with green for whoever
# has a defuse kit; the third pair is ours
PAIRS = ('BY', 'BG', 'GY')
PAIR_NAMES = {'BY': "Blue + Yellow", 'BG': "Blue + Green", 'GY': "Green + Yellow"}
_CABLE = "weapons/models/c4/materials/defuse_multimeter_cable_"


def _looks(game):
    """The materials of each wire: its own colour, and green."""
    from . import materials as mats
    blue, yellow, green = [mats.build(game, _CABLE + c + ".vmat") for c in "abc"]
    return [blue, green], [yellow, green]


def paint(wires, pair):
    """Gives the wires (their meshes) one of the PAIRS."""
    for o in wires:
        k = o.get("cs2_wire_mesh")
        if k is None or len(o.data.materials) < 2:
            continue
        want = 1 if pair == ('GY' if k == 0 else 'BG') else 0
        faces = o.data.polygons
        if len(faces) and faces[0].material_index != want:
            faces.foreach_set("material_index", np.full(len(faces), want, np.int32))
            o.data.update()


def wires_of(meter):
    """The wires of a multimeter that was imported as an item."""
    return [o for o in meter.children if o.get("cs2_wire_mesh") is not None]


def _in_hand():
    (sp, cp), (sy, cy), (sr, cr) = [(math.sin(math.radians(a)), math.cos(math.radians(a))) for a in IN_HAND[1]]
    m = np.eye(4)
    m[:3, 0] = cp * cy, cp * sy, -sp
    m[:3, 1] = sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp
    m[:3, 2] = cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp
    m[:3, 3] = IN_HAND[0]
    return m


def is_defusing(path):
    return "/defuse/" in str(path or "")


# ---------------------------------------------------------------------- how a wire lies

def lay(start, end, slack):
    """The ten points of a wire between two places: held at both ends, stiff, it falls and lies on the floor."""
    return np.array(_laid(*[tuple(round(float(x), 3) for x in p) for p in (start, end, slack)]))


@functools.lru_cache(32)
def _laid(start, end, slack):
    piece, step, last = LENGTH / (POINTS - 1), 1 / 120.0, POINTS - 1
    p = []
    for i in range(POINTS):
        t = i / last
        p.append([a * (1 - t) + b * t + c * 4 * t * (1 - t) for a, b, c in zip(start, end, slack)])
    was, keep, fall = [list(q) for q in p], math.exp(-8.0 * step), 360.0 * step * step
    rods = [(i, i + 2, 2 * piece, 0.25) for i in range(POINTS - 2)] + [(i, i + 1, piece, 1.0) for i in range(last)]
    rods = [(p[a], p[b], far, 0.0 if a == 0 else much if b == last else much / 2, 0.0 if b == last else much if a == 0 else much / 2) for a, b, far, much in rods]
    free = list(zip(p[1:-1], was[1:-1]))
    for _ in range(600):
        for q, w in free:
            for i in (0, 1, 2):
                now = q[i]
                q[i] = now + (now - w[i]) * keep - (fall if i == 2 else 0.0)
                w[i] = now
        for _k in range(12):
            for a, b, far, mine, other in rods:
                x, y, z = b[0] - a[0], b[1] - a[1], b[2] - a[2]
                long = math.sqrt(x * x + y * y + z * z) or 1e-4
                k = (long - far) / long
                a[0] += x * k * mine
                a[1] += y * k * mine
                a[2] += z * k * mine
                b[0] -= x * k * other
                b[1] -= y * k * other
                b[2] -= z * k * other
            for q, _w in free:
                if q[2] < 0.7:             # half as thick as the wire, and a little for the curve between the points
                    q[2] = 0.7
    return p


def loop(k):
    """The points of a wire that makes a loop around the meter lying there, one to each side."""
    steps, side = 400, 1.0 if k == 0 else -1.0
    h, turn, at = LENGTH / steps, 0.0, np.array([START, BESIDE[k]])
    out = []
    for i in range(steps + 1):
        s = i * h
        out.append((at[0], at[1], LEVEL + (0.0 if k == 0 else 0.55 * min(1.0, s / 4.0))))
        at = at + h * np.array([math.cos(turn), math.sin(turn)])
        turn += h * side * (0.0 if s < 0.8 else 1 / 2.6 if s < 6.0 else 1 / 7.6)
    return np.array(out)


def _through(points, places):
    """The line of points at these places (0 its start, 1 its end), each with the way it runs there, and the distances between them."""
    far = np.concatenate([[0.0], np.cumsum(np.linalg.norm(np.diff(points, axis=0), axis=1))])
    way = np.gradient(points, far, axis=0)
    at = np.asarray(places) * far[-1]
    place = np.stack([np.interp(at, far, points[:, i]) for i in range(3)], 1)
    along = np.stack([np.interp(at, far, way[:, i]) for i in range(3)], 1)
    return place, along / np.linalg.norm(along, axis=1)[:, None], np.diff(at)


# ---------------------------------------------------------------------- a wire as an object

def _straight(m, k):
    """The wire's mesh along +X from 0, with enough points to bend: the game's has some every five inches only."""
    from . import viewmodel as vm
    part = vm._part(m, lambda p: ("_cable_a" if k == 0 else "_cable_b") in p)
    pos, nor, uv = [list(map(tuple, part[n])) for n in ("positions", "normals", "uv0")]
    tris, middles = [], {}

    def middle(a, b):
        key = (min(a, b), max(a, b))
        if key not in middles:
            middles[key] = len(pos)
            pos.append(tuple((x + y) / 2 for x, y in zip(pos[a], pos[b])))
            n = [x + y for x, y in zip(nor[a], nor[b])]
            long = math.sqrt(sum(x * x for x in n)) or 1.0
            nor.append(tuple(x / long for x in n))
            uv.append(tuple((x + y) / 2 for x, y in zip(uv[a], uv[b])))
        return middles[key]
    todo = [tuple(int(i) for i in t) for t in part["triangles"]]
    while todo:
        a, b, c = todo.pop()
        ab, bc, ca = abs(pos[a][0] - pos[b][0]), abs(pos[b][0] - pos[c][0]), abs(pos[c][0] - pos[a][0])
        if max(ab, bc, ca) <= 0.7:
            tris.append((a, b, c))
            continue
        if bc > ab and bc >= ca:
            a, b, c = b, c, a
        elif ca > ab and ca > bc:
            a, b, c = c, a, b
        d = middle(a, b)
        todo += [(a, d, c), (d, b, c)]
    p, n = np.array(pos), np.array(nor)
    # (the builder turns the game's axes into Blender's: turned back before, the wire lies along X)
    turn = lambda v: np.stack([-v[:, 1], v[:, 0], v[:, 2]], 1)
    return dict(part, positions=turn(p - (START, BESIDE[k], LEVEL)), normals=turn(n), uv0=np.array(uv), uv1=None, triangles=np.array(tris, np.int64),
                tri_material=np.zeros(len(tris), np.int32), bone_idx=None, bone_w=None)


def _ball(coll, name, parent, at, tag):
    e = bpy.data.objects.new(name, None)
    e.empty_display_type, e.empty_display_size = 'SPHERE', 0.012
    e.show_in_front = True
    coll.objects.link(e)
    e.parent = parent
    e.matrix_parent_inverse = Matrix.Identity(4)
    e.location = at
    e["cs2_wire_ball"] = True
    _mark(e, tag)
    return e


def _mark(o, tag):
    o[tag[0]] = tag[1]


def _shape(curve, points, places):
    """Lets the curve run through the points (inches, the game's axes)."""
    place, along, apart = _through(np.asarray(points), places)
    place, way = importer.to_blender(place), importer.to_blender(along) / 3
    apart = [apart[0], *apart, apart[-1]]
    spline = curve.data.splines[0]
    for i, (bp, p, w) in enumerate(zip(spline.bezier_points, place, way)):
        bp.handle_left_type = bp.handle_right_type = 'FREE'
        bp.co, bp.handle_left, bp.handle_right = p, p - w * apart[i], p + w * apart[i + 1]
    return [Vector(p) for p in place]


def _wire(coll, game, m, k, root, meter, bomb, points, places, title, tag, mats):
    """One wire from the meter to the bomb (None: to a loose end); at the places between them are balls to move."""
    count = len(places)
    name = "%s Wire %s" % (title, NAMES[k])
    data = bpy.data.curves.new(name + " Path", 'CURVE')
    data.dimensions, data.resolution_u, data.twist_mode = '3D', 24, 'MINIMUM'
    data.use_stretch = data.use_deform_bounds = True            # the whole wire fits between its ends, wherever they are
    data.splines.new('BEZIER').bezier_points.add(count - 1)
    curve = bpy.data.objects.new(name + " Path", data)
    me = importer._build_mesh(name, _straight(m, k))
    for mat in mats:
        me.materials.append(mat)
    wire = bpy.data.objects.new(name, me)
    for o in (curve, wire):
        coll.objects.link(o)
        o.parent = root
        o.matrix_parent_inverse = Matrix.Identity(4)
        _mark(o, tag)
    curve.hide_render = curve.hide_select = True
    curve["cs2_wire"] = k
    wire["cs2_wire_mesh"] = k
    mod = wire.modifiers.new("Along the Wire", 'CURVE')
    mod.object, mod.deform_axis = curve, 'POS_X'
    at = _shape(curve, points, places)
    curve["cs2_places"] = list(places)
    bpy.context.view_layer.update()
    into = root.matrix_world.inverted()
    for i, p in enumerate(at):
        if i == 0:
            to = meter
        elif i < count - 1:
            to = _ball(coll, "%s %d" % (name, i), root, p, tag)
        elif bomb is not None:
            to = _ball(coll, name + " End", bomb, bomb.matrix_basis.inverted() @ p, tag)
        else:
            to = _ball(coll, name + " End", root, p, tag)
        h = curve.modifiers.new("Point %d" % i, 'HOOK')
        h.object = to
        h.vertex_indices_set([3 * i, 3 * i + 1, 3 * i + 2])
        h.falloff_type = 'NONE'
        bpy.context.view_layer.update()
        h.matrix_inverse = (into @ to.matrix_world).inverted()
        if to is not meter:
            to["cs2_laid"] = list(to.location)
    return curve


# ---------------------------------------------------------------------- the item

def as_item(game, weapon):
    """The multimeter by itself: its wires lie around it in a loop, with four balls each to lay them differently."""
    model = md.Model(game.read(METER))
    looks = _looks(game)
    m = model.mesh()
    coll = weapon.users_collection[0] if weapon.users_collection else bpy.context.scene.collection
    for k in (0, 1):
        _wire(coll, game, m, k, weapon, weapon, None, loop(k), (0.0, 0.09, 0.31, 0.54, 0.77, 1.0), weapon.name, ("cs2_wire_part", weapon.name), looks[k])


# ---------------------------------------------------------------------- in an agent's hand

def tools_of(rig):
    return [o for o in rig.children_recursive if o.get("cs2_defusing")]


def _source(v):
    return importer._AXES.T @ np.array(v) / importer.INCH


def _ends(rig, tools):
    """Where the two wires begin and end now, in the rig's space (inches, the game's axes)."""
    meter = next(o for o in tools if o.get("cs2_defusing") == "meter")
    bomb = next(o for o in tools if o.get("cs2_defusing") == "bomb")
    bpy.context.view_layer.update()
    into = rig.matrix_world.inverted()
    starts = [_source(into @ meter.matrix_world @ Vector(importer.to_blender((START, b, LEVEL)))) for b in BESIDE]
    ends = [_source(into @ bomb.matrix_world @ Vector(bomb["cs2_socket_%d" % k])) for k in (0, 1)]
    return meter, bomb, starts, ends


def add(context, game, rig, model):
    """The meter in the left hand, the bomb in front of the feet and the wires between them, for the pose the rig has now.
    model: the agent's."""
    from . import utility
    hand, place = rig.data.bones.get("hand_L"), model.bone_matrices().get("hand_L")
    raw, raw_bomb = game.read(METER), game.read(BOMB)
    if hand is None or place is None or raw is None or raw_bomb is None:
        return
    coll = rig.users_collection[0]
    title = rig.name[:rig.name.rfind(" Rig")] if " Rig" in rig.name else rig.name
    tag = ("cs2_defusing", "wire")
    from . import viewmodel as vm
    m = md.Model(raw).mesh()

    meter = bpy.data.objects.new(title + " Multimeter", importer.body_mesh(game, title + " Multimeter", vm._part(m, lambda p: "_cable_" not in p)))
    coll.objects.link(meter)
    meter["cs2_defusing"] = "meter"
    meter.parent, meter.parent_type, meter.parent_bone = rig, 'BONE', hand.name
    meter.matrix_parent_inverse = Matrix.Translation((0.0, hand.length, 0.0)).inverted()
    meter.matrix_basis = hand.matrix_local.inverted() @ importer.attachment_matrix(np.asarray(place) @ _in_hand())

    planted = md.Model(raw_bomb)
    b = importer.read_body(planted, "c4", None)
    bomb = bpy.data.objects.new(title + " Planted C4", importer.body_mesh(game, title + " Planted C4", b))
    coll.objects.link(bomb)
    bomb["cs2_defusing"] = "bomb"
    bomb.parent = rig
    bomb.matrix_parent_inverse = Matrix.Identity(4)
    bomb.location = importer.to_blender((PLANTED[0], PLANTED[1], -float(b["positions"][:, 2].min())))
    sockets = planted.attachments()
    for k, n in enumerate(("defuse_cable_a", "defuse_cable_b")):
        bomb["cs2_socket_%d" % k] = [float(x) for x in importer.attachment_matrix(sockets[n]).translation]
    try:
        utility._bomb(game, bomb)
    except (KeyError, ValueError, AttributeError, RuntimeError) as e:      # only its display
        print("CS2 defusing:", e)

    _meter, _bomb, starts, ends = _ends(rig, [meter, bomb])
    looks = _looks(game)
    for k in (0, 1):
        _wire(coll, game, m, k, rig, meter, bomb, lay(starts[k], ends[k], SLACK[k]), (0.0, 0.33, 0.67, 1.0), title, tag, looks[k])
    for o in tools_of(rig):
        o["cs2_viewmodel_rig"] = rig
        o["cs2_agent_part"] = True


def moved(rig):
    """Has somebody moved the wires?"""
    return any((o.location - Vector(o["cs2_laid"])).length > 1e-5 or o.rotation_euler[:] != (0.0, 0.0, 0.0) or o.scale[:] != (1.0, 1.0, 1.0)
               for o in tools_of(rig) if o.get("cs2_wire_ball"))


def relay(rig, anew=False):
    """Another animation: the wires are laid for it, unless somebody has moved them. anew: even then."""
    tools = tools_of(rig)
    balls = [o for o in tools if o.get("cs2_wire_ball")]
    if not balls or not anew and moved(rig):
        return
    for o in balls:
        o.rotation_euler, o.scale = (0.0, 0.0, 0.0), (1.0, 1.0, 1.0)
    meter, bomb, starts, ends = _ends(rig, tools)
    into = rig.matrix_world.inverted()
    for curve in [o for o in tools if o.type == 'CURVE']:
        k = curve["cs2_wire"]
        hooks = [h for h in curve.modifiers if h.type == 'HOOK']
        at = _shape(curve, lay(starts[k], ends[k], SLACK[k]), list(curve["cs2_places"]))
        for h, p in zip(hooks, at):
            if h.object.get("cs2_wire_ball"):
                h.object.location = bomb.matrix_basis.inverted() @ p if h.object.parent == bomb else p
                h.object["cs2_laid"] = list(h.object.location)
        bpy.context.view_layer.update()
        for h in hooks:
            h.matrix_inverse = (into @ h.object.matrix_world).inverted()


def show(rig, scene, times, pair):
    """times: [(from, to)] in frames when somebody defuses; None: always; []: never. pair: the colours of the wires."""
    paint(tools_of(rig), pair)
    for o in tools_of(rig):
        if o.animation_data is not None:
            act = o.animation_data.action
            o.animation_data_clear()
            if act is not None and act.users == 0:
                bpy.data.actions.remove(act)
        never = o.type == 'CURVE' or o.type == 'EMPTY'          # nothing to render
        if times:
            for prop in ("hide_viewport",) + (() if never else ("hide_render",)):
                setattr(o, prop, times[0][0] > scene.frame_start)
                o.keyframe_insert(prop, frame=min(scene.frame_start, times[0][0]) - 1)
                for a, b in times:
                    setattr(o, prop, False)
                    o.keyframe_insert(prop, frame=a)
                    setattr(o, prop, True)
                    o.keyframe_insert(prop, frame=b)
        else:
            o.hide_viewport = times is not None
            if not never:
                o.hide_render = times is not None
