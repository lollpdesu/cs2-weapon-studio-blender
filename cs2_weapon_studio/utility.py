"""Grenades, the bomb and the healthshot: what they have that guns don't.

The bomb: its display shows the digits typed so far (a row of a texture for every digit, picked by the game's render
attribute "c4_digits") and its lamp blinks ("c4_light"). Both are live here: the material reads two values of the bomb
object, the object takes them from its own setting, or in first person from the clip that plays. The game's clips carry
the timing as events; import_clips writes them on a helper bone of the rig, so the sequencer bakes them like any bone.

The molotov: the bottle shows its liquid (csgo_simple_liquid, as in liquid charms), and in first person the other hand
holds a lighter with a flame. Without a viewmodel the lighter is left out, or hidden on the armature. Its cloth and the
fire are in molotov.py.
"""

import math

import bpy
from bpy.app.handlers import persistent

from . import cs2data as cd, molotov

BONE = "cs2_bomb"                   # of the viewmodel rig: location X = row of the display (-1: not said), Y = lamp
CODE = "7355608"
_LAMP = "min(8, pow(2, 12*l*l - 6)*l)"          # the material's own: 2 ^ brightness * scale, brightness = 12 l^2 - 6


def is_bomb(obj):
    return obj is not None and obj.type == 'MESH' and obj.get("cs2_weapon") == "c4"


# ---------------------------------------------------------------------- materials

def finish(game, weapon, arm=None, mesh=None):
    """After the import: the materials only these items have."""
    key = weapon.get("cs2_weapon")
    if key == "c4":
        _bomb(game, weapon)
    elif key == "molotov":
        _molotov(game, weapon, arm)
        molotov.hang(weapon, arm, mesh or {})
    elif key == "multimeter":
        from . import defusing
        defusing.as_item(game, weapon)


def _swap(weapon, slot, mat):
    old = slot.material
    slot.material = mat
    if old is not None and old != mat and old.users == 0:
        bpy.data.materials.remove(old)


def _value_driver(sock, obj, prop, expression, name):
    """Drive a socket's value from a custom property of an object."""
    fc = sock.driver_add("default_value")
    fc.driver.type = 'SCRIPTED'
    var = fc.driver.variables.new()
    var.name = name
    var.type = 'SINGLE_PROP'
    var.targets[0].id = obj
    var.targets[0].data_path = '["%s"]' % prop
    fc.driver.expression = expression


def _bomb(game, weapon):
    from . import charm_mats, materials as mats, textures as tx
    for prop, value in (("cs2_bomb_code", 0), ("cs2_bomb_row", 0.0), ("cs2_bomb_light", 0.0)):
        if prop not in weapon:
            weapon[prop] = value
    for slot in weapon.material_slots:
        m = slot.material
        src = str(m.get("cs2_source") or "") if m is not None else ""
        if src.endswith("weapon_c4_digits.vmat"):
            mat = charm_mats.build(game, src, 0.0, "C4 Display")
            if mat is None:
                continue
            _swap(weapon, slot, mat)
            v = mat.node_tree.nodes.get("Detail V")
            if v is not None:
                base = v.inputs[1].default_value          # row 0; Blender's V points up
                _value_driver(v.inputs[1], weapon, "cs2_bomb_row", "%.6f - floor(r + 0.5)/16" % base, "r")
        elif src.endswith("weapon_c4.vmat"):
            vm = mats.read_vmat(game, src)
            mask = vm["textures"].get("g_tSelfIllumMask") if vm else None
            nt = m.node_tree
            bsdf = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeBsdfPrincipled"), None)
            col = next((n for n in nt.nodes if n.bl_idname == "ShaderNodeTexImage" and n.label == "Color"), None)
            if not mask or bsdf is None or col is None:
                continue
            uv = next(n for n in nt.nodes if n.bl_idname == "ShaderNodeUVMap").outputs["UV"]
            lamp = mats._image_node(nt, tx.load_image(game, mask, "data"), (-700, -650), uv, "Lamp Mask")
            mix = nt.nodes.new("ShaderNodeMix")
            mix.data_type, mix.blend_type = 'RGBA', 'MULTIPLY'
            mix.name = mix.label = "Lamp"
            mix.location = (-250, -600)
            mix.inputs[0].default_value = 1.0
            nt.links.new(col.outputs["Color"], mix.inputs[6])
            nt.links.new(lamp.outputs["Color"], mix.inputs[7])
            for l in [l for l in nt.links if l.to_socket == bsdf.inputs["Emission Color"]]:
                nt.links.remove(l)
            nt.links.new(mix.outputs[2], bsdf.inputs["Emission Color"])
            _value_driver(bsdf.inputs["Emission Strength"], weapon, "cs2_bomb_light", _LAMP, "l")
    set_code(weapon, int(weapon.get("cs2_bomb_code", 0)))


def _liquid_empties(weapon, arm):
    """The centre of the bottle's liquid (it turns with the bottle) and the same place with the world's axes, as
    charm_mats.liquid_empties makes them for charms."""
    from mathutils import Matrix
    coll = weapon.users_collection[0] if weapon.users_collection else bpy.context.scene.collection
    e1 = bpy.data.objects.new(weapon.name + " Liquid Centre", None)
    e1.empty_display_type, e1.empty_display_size = 'SPHERE', 0.01
    coll.objects.link(e1)
    bone = arm.data.bones.get("molotov") if arm is not None else None
    if bone is not None:
        e1.parent, e1.parent_type, e1.parent_bone = arm, 'BONE', bone.name
        e1.matrix_parent_inverse = (bone.matrix_local @ Matrix.Translation((0.0, bone.length, 0.0))).inverted()
    else:
        e1.parent = weapon
        e1.matrix_parent_inverse = Matrix.Identity(4)
    e2 = bpy.data.objects.new(weapon.name + " Liquid Level", None)
    e2.empty_display_type, e2.empty_display_size = 'PLAIN_AXES', 0.01
    coll.objects.link(e2)
    e2.constraints.new('COPY_LOCATION').target = e1
    e2.parent = None
    for e in (e1, e2):
        e.hide_render = True
        e["cs2_molotov_part"] = weapon.name
    weapon["cs2_liquid_centre"] = e1
    return e1, e2


def _molotov(game, weapon, arm):
    from . import charm_mats, materials as mats
    for slot in weapon.material_slots:
        m = slot.material
        src = str(m.get("cs2_source") or "") if m is not None else ""
        if src.endswith("weapon_molotov_liquid.vmat"):
            mat = charm_mats.build(game, src, 0.0, "Molotov Bottle", empties=_liquid_empties(weapon, arm))
            if mat is not None:
                _swap(weapon, slot, mat)
        elif src.endswith("weapon_molotov_flame.vmat"):
            _swap(weapon, slot, mats.build_flame(game, src))
    if arm is not None:
        hide_lighter(arm)


LIGHTER = ("lighter", "lighter_flame", "lighter_hinge", "lighter_lever")


def hide_lighter(arm):
    """Nobody holds the lighter: its bones at size 0. In first person they copy the rig's bones, sizes included."""
    for n in LIGHTER:
        pb = arm.pose.bones.get(n)
        if pb is not None:
            pb.scale = (0.0, 0.0, 0.0)


# ---------------------------------------------------------------------- the molotov's liquid moves

# Its surface is a pendulum, as in the cloth of the game's model (bone liquid_surface and its node C): where it hangs in the
# bottle, how long it is (inches) and how hard it is pulled. The desktop program does the same (LiquidSwing.cs).
HUNG, LENGTH, GRAVITY = 2.82, 6.12, 1440.0
STEP, DRAG = 1.0 / 120.0, 1.7
FELT_SPEED, FELT_DELAY = 120.0, 0.02        # the fastest the bottle seems to move for it, and how long a change takes
_SLOSH = {}                                 # object name -> _Liquid


class _Liquid:
    """The surface's pendulum, from the point it hangs from, with the world's axes. state(): all that changes."""

    def __init__(self, ptr):
        self.ptr, self.frame, self.cache = ptr, None, {}
        self.cloth, self.fire = molotov.Cloth(), molotov.Fire()
        self.rest((0.0, 0.0, 0.0))

    def rest(self, at):
        down = (0.0, 0.0, -LENGTH)
        self.end = self.before = self.was = down
        self.at, self.speed, self.left = tuple(at), (0.0, 0.0, 0.0), 0.0

    def state(self):
        return self.end, self.before, self.was, self.at, self.speed, self.left

    def restore(self, s):
        self.end, self.before, self.was, self.at, self.speed, self.left = s

    def move(self, at, seconds):
        v = [(a - b) / max(seconds, 1e-3) for a, b in zip(at, self.at)]
        self.at = tuple(at)
        k = FELT_SPEED / (FELT_SPEED + math.sqrt(sum(c * c for c in v)))
        w = 1.0 - math.exp(-seconds / FELT_DELAY)
        felt = [s + (c * k - s) * w for s, c in zip(self.speed, v)]
        push = [(s - f) / max(seconds, 1e-3) for s, f in zip(self.speed, felt)]     # the liquid stays behind
        push[2] -= GRAVITY
        self.speed = tuple(felt)
        self.left += seconds
        steps = int(self.left / STEP + 1e-4)
        self.left = max(0.0, self.left - steps * STEP)
        keep = math.exp(-DRAG * STEP)
        for _ in range(steps):
            self.was = self.end
            n = [e + (e - b) * keep + p * STEP * STEP for e, b, p in zip(self.end, self.before, push)]
            size = LENGTH / max(math.sqrt(sum(c * c for c in n)), 1e-6)
            self.before, self.end = self.end, tuple(c * size for c in n)

    def up(self):
        k = self.left / STEP
        return tuple(-(a + (b - a) * k) / LENGTH for a, b in zip(self.was, self.end))


def _rig_over(weapon):
    """The first-person rig the bottle hangs on, or None."""
    p = weapon.parent
    while p is not None and not p.get("cs2_viewmodel"):
        p = p.parent
    return p


def _level_size(weapon, view):
    """The liquid's height is measured from the "Liquid Level" empty with the world's axes: in first person it takes the
    view's stretch along, else the bottle would look emptier than it is. view: (the rig's 3x3 matrix, the same unstretched)."""
    centre = weapon.get("cs2_liquid_centre")
    size = (1.0, 1.0, 1.0)
    if view is not None:
        drawn = view[0] @ view[1].inverted()            # from the plain world into the stretched one
        size = tuple(max(abs(drawn[i][i]), 1e-3) for i in range(3))
    for o in bpy.data.objects:
        if o.type == 'EMPTY' and o.get("cs2_molotov_part") and any(c.type == 'COPY_LOCATION' and c.target == centre for c in o.constraints):
            if any(abs(a - b) > 1e-5 for a, b in zip(o.scale, size)):
                o.scale = size


def _pour(weapon, scene, depsgraph):
    """The liquid, the cloth and its fire at the scene's current frame: carried on from the frame before, at rest on the
    first one."""
    from . import charm_mats, importer
    from mathutils import Matrix, Vector
    centre = weapon.get("cs2_liquid_centre")
    mats_ = [s.material for s in weapon.material_slots if s.material is not None and s.material.get("cs2_expr_g_vTestGravityDir") is not None]
    if not isinstance(centre, bpy.types.Object) or not mats_:
        return
    st = _SLOSH.get(weapon.name)
    if st is None or st.ptr != weapon.as_pointer():
        st = _SLOSH[weapon.name] = _Liquid(weapon.as_pointer())
    world = lambda o: (o.evaluated_get(depsgraph) if depsgraph is not None else o).matrix_world
    bottle = world(centre).copy()
    rig = _rig_over(weapon)
    if rig is not None:
        # first person is drawn wider and taller for viewmodel_fov (viewmodel.stretch): the liquid moves without that
        r = world(rig)
        plain = r.to_3x3()
        for i in range(3):
            plain.col[i].normalize()
        unstretched = Matrix.Translation(r.translation) @ plain.to_4x4()
        bottle = unstretched @ r.inverted() @ bottle
        size = importer.INCH
    else:
        size = max(world(weapon).median_scale, 1e-6) * importer.INCH
    _level_size(weapon, None if rig is None else (r.to_3x3(), plain))
    at = tuple(c / size for c in bottle @ Vector((0.0, 0.0, HUNG * importer.INCH)))
    hung = (bottle @ (molotov.HUNG * importer.INCH)) / size
    turn = bottle.to_3x3()
    for i in range(3):
        turn.col[i].normalize()
    burns = rig is not None and molotov.fire_of(rig) is not None
    lit = molotov.lit_now(rig, depsgraph) if burns else -1.0
    frame, seconds = scene.frame_current, scene.render.fps_base / max(scene.render.fps, 1)

    def tip():                              # inches, where the cloth's end is seen: the fire isn't stretched like the hands
        t = st.cloth.turned(turn) @ molotov.TIP if weapon.cs2studio_cloth else molotov.TIP
        p = bottle @ (t * importer.INCH)
        return (r @ (unstretched.inverted() @ p) if rig is not None else p) / size
    known = st.cache.get(frame)
    if known is not None and max(abs(a - b) for a, b in zip(known[0][3], at)) > 0.02:
        known = None                        # another clip or place since then
    if frame <= scene.frame_start or st.frame is None or (known is None and frame != st.frame + 1):
        # the start, or a jump to a frame that wasn't worked out: it begins here
        if frame <= scene.frame_start:
            st.cache.clear()
        st.rest(at)
        st.cloth.rest(hung, turn)
        st.fire.move(tip(), lit, 0.0, True)
    elif frame == st.frame + 1:
        st.move(at, seconds)
        st.cloth.move(hung, turn, seconds)
        st.fire.move(tip(), lit, seconds, False)
    else:
        st.restore(known[0])
        st.cloth.restore(known[1])
        st.fire.restore(known[2])
    st.frame = frame
    st.cache[frame] = (st.state(), st.cloth.state(), st.fire.state())
    if weapon.cs2studio_cloth:
        t = st.cloth.turned(turn)
        t.translation *= importer.INCH
        molotov.pose_cloth(weapon, importer.armature_of(weapon), t)
    if burns:
        from . import viewmodel
        cam = viewmodel.camera_of(rig) or scene.camera
        if cam is not None and cam.type == 'CAMERA':
            c = world(cam)
            pixel = 2.0 * math.tan(cam.data.angle_y / 2.0) / 1080.0 if cam.data.type != 'ORTHO' else 0.0014
            molotov.show_fire(rig, st.fire, r.inverted() @ Matrix.Scale(size, 4), c.translation / size, c.col[0].to_3d().normalized(),
                              c.col[1].to_3d().normalized(), pixel, weapon.cs2studio_fire)


def pour_now(rig, scene, depsgraph):
    """The bottle in a rig's hand at the current frame once more (the camera its fire faces was moved)."""
    from . import viewmodel
    held = viewmodel.weapon_of(rig)
    if held is not None:
        _pour(held, scene, depsgraph)


@persistent
def _on_frame(scene, depsgraph=None):
    if scene.frame_subframe > 1e-4:
        return
    try:
        for o in scene.objects:
            if o.type == 'MESH' and o.get("cs2_weapon") == "molotov" and o.library is None:
                _pour(o, scene, depsgraph)
    except Exception as e:                  # never break playback
        print("CS2 molotov:", e)


def refresh(weapon=None, context=None):
    """The current frame once more: after an import, or when a setting changed."""
    scene = (context or bpy.context).scene
    for o in [weapon] if weapon is not None else scene.objects:
        if o.type == 'MESH' and o.get("cs2_weapon") == "molotov" and o.library is None:
            _pour(o, scene, (context or bpy.context).evaluated_depsgraph_get())


def _changed(self, context):
    if self.get("cs2_weapon") == "molotov" and self.library is None:
        if not self.cs2studio_cloth:
            from . import importer
            molotov.pose_cloth(self, importer.armature_of(self), None)
        refresh(self, context)


@persistent
def _on_load(_dummy=None):
    _SLOSH.clear()
    molotov._STRIPS.clear()


# ---------------------------------------------------------------------- the bomb's code

def set_code(weapon, digits):
    """How many digits stand on the display when no clip says it."""
    digits = min(max(int(digits), 0), len(CODE))
    weapon["cs2_bomb_code"] = digits
    ad = weapon.animation_data
    if ad is None or not any(d.data_path == '["cs2_bomb_row"]' for d in ad.drivers):
        weapon["cs2_bomb_row"] = float(digits + 1 if digits else 0)
    weapon.update_tag()


def _code_get(self):
    return int(self.get("cs2_bomb_code", 0))


def _code_set(self, value):
    from . import own
    if own.make_own(self):
        adopt(self)
    set_code(self, value)
    follow_rig(self)


def adopt(weapon):
    """The materials a duplicated bomb got of its own read the copy's display and lamp, not the original's."""
    for slot in weapon.material_slots:
        ad = slot.material.node_tree.animation_data if slot.material is not None and slot.material.node_tree else None
        for fc in ad.drivers if ad is not None else ():
            for var in fc.driver.variables:
                t = var.targets[0]
                if t.data_path in ('["cs2_bomb_row"]', '["cs2_bomb_light"]') and t.id is not weapon:
                    t.id = weapon


def rig_of(weapon):
    from . import viewmodel
    rig = viewmodel.rig_of(weapon)
    return rig if rig is not None and BONE in rig.pose.bones else None


def follow_rig(weapon):
    """In first person display and lamp follow the helper bone of the rig, else the bomb's own setting."""
    rig = rig_of(weapon)
    for prop in ("cs2_bomb_row", "cs2_bomb_light"):
        weapon.driver_remove('["%s"]' % prop)
    if rig is None:
        set_code(weapon, weapon.get("cs2_bomb_code", 0))
        weapon["cs2_bomb_light"] = 0.0
        return
    digits = int(weapon.get("cs2_bomb_code", 0))
    own = digits + 1 if digits else 0
    for prop, axis, expression in (("cs2_bomb_row", 0, "v if v > -0.5 else %d" % own), ("cs2_bomb_light", 1, "v")):
        fc = weapon.driver_add('["%s"]' % prop)
        fc.driver.type = 'SCRIPTED'
        var = fc.driver.variables.new()
        var.name = "v"
        var.type = 'SINGLE_PROP'
        var.targets[0].id = rig
        var.targets[0].data_path = 'pose.bones["%s"].location[%d]' % (BONE, axis)
        fc.driver.expression = expression


def read_events(game, path):
    """{attribute: [(from, to, [(x, y), ...])]} of a clip: the values it gives the weapon's materials. Times are parts
    of the clip."""
    from . import composite as cp
    out = {}
    for e in (cp.read_kv3(game, path) or {}).get("m_events") or []:
        if e.get("_class") != "CNmMaterialAttributeEvent":
            continue
        a = float((e.get("m_flStartTime") or {}).get("m_flValue", 0.0))
        b = a + float((e.get("m_flDuration") or {}).get("m_flValue", 0.0))
        pts = [(float(p.get("x", 0.0)), float(p.get("y", 0.0))) for p in (e.get("m_x") or {}).get("m_spline") or []]
        if pts:
            out.setdefault(str(e.get("m_attributeName")), []).append((a, b, pts))
    return out


def value_at(events, t, default):
    import numpy as np
    for a, b, pts in events or ():
        if a <= t < b or (b >= 0.9999 and a <= t):
            x = (t - a) / (b - a) if b > a else 0.0
            return float(np.interp(x, [p[0] for p in pts], [p[1] for p in pts]))
    return default


def key_clip(game, rig, act, path, frames, step):
    """The display and the lamp of one clip, as keys of the helper bone."""
    import numpy as np
    if BONE not in rig.pose.bones:
        return
    ev = read_events(game, path)
    t = np.arange(frames) / max(1, frames - 1)
    x = 1.0 + np.arange(frames) * step
    rows, last = [], -1.0
    for v in t:
        last = value_at(ev.get("c4_digits"), v, last)       # what was typed last stays
        rows.append(last)
    lamp = [value_at(ev.get("c4_light"), v, 0.0) for v in t]
    for axis, arr in ((0, np.round(rows)), (1, np.array(lamp))):
        fc = act.fcurve_ensure_for_datablock(rig, 'pose.bones["%s"].location' % BONE, index=axis, group_name=BONE)
        fc.keyframe_points.add(frames)
        co = np.empty(frames * 2, np.float32)
        co[0::2], co[1::2] = x, arr
        fc.keyframe_points.foreach_set("co", co)
        fc.keyframe_points.foreach_set("interpolation", np.full(frames, 0 if axis == 0 else 1, np.int32))    # steps, line
        fc.update()


# ---------------------------------------------------------------------- UI

def draw(layout, weapon):
    if is_bomb(weapon):
        row = layout.row(align=True)
        row.prop(weapon, "cs2studio_bomb_code", slider=True)
    elif weapon is not None and weapon.get("cs2_weapon") == "multimeter":
        split = layout.split(factor=0.35, align=True)
        split.label(text="Wires")
        split.prop(weapon, "cs2studio_wires", text="")
    elif weapon is not None and weapon.get("cs2_weapon") == "molotov":
        col = layout.column(align=True)
        row = col.row(align=True)
        row.prop(weapon, "cs2studio_slosh", slider=True)
        row.prop(weapon, "cs2studio_cloth", toggle=True)
        rig = _rig_over(weapon)
        if rig is not None and molotov.fire_of(rig) is not None:
            col.prop(weapon, "cs2studio_fire", slider=True)


def _wires_changed(self, context):
    from . import agent, defusing
    if self.get("cs2_whole"):
        agent.show_tools(self)
    elif self.get("cs2_weapon") == "multimeter":
        defusing.paint(defusing.wires_of(self), self.cs2studio_wires)


def register():
    from . import defusing
    bpy.types.Object.cs2studio_wires = bpy.props.EnumProperty(
        name="Wires", options=set(), update=_wires_changed, description="The colours of the multimeter's two wires",
        items=[('AUTO', "Like the Game", "Yellow without a defuse kit, green with one")] + [(p, defusing.PAIR_NAMES[p], "") for p in defusing.PAIRS])
    bpy.types.Object.cs2studio_bomb_code = bpy.props.IntProperty(
        name="Digits on the Display", min=0, max=len(CODE), get=_code_get, set=_code_set, options=set(),
        description="How many digits of the bomb's code are typed (7355608). In first person the Plant clip types them "
                    "by itself")
    bpy.types.Object.cs2studio_slosh = bpy.props.FloatProperty(
        name="Slosh", default=1.0, min=0.0, max=3.0, options=set(), update=_changed,
        description="How strongly the liquid in the bottle moves when the bottle does (while the timeline plays and in renders)")
    bpy.types.Object.cs2studio_cloth = bpy.props.BoolProperty(
        name="Moving Cloth", default=True, options=set(), update=_changed,
        description="The cloth in the bottle's neck hangs and swings (while the timeline plays and in renders). Off: it "
                    "stays as it is, for your own pose")
    bpy.types.Object.cs2studio_fire = bpy.props.FloatProperty(
        name="Fire", default=1.0, min=0.0, soft_max=3.0, max=20.0, options=set(), update=_changed,
        description="How bright the burning cloth is, 0: no fire. It burns in the clips Pull Pin and Throw Charge, as in the "
                    "game")
    for lst, fn in ((bpy.app.handlers.frame_change_post, _on_frame), (bpy.app.handlers.load_post, _on_load)):
        if fn not in lst:
            lst.append(fn)


def unregister():
    for lst, fn in ((bpy.app.handlers.frame_change_post, _on_frame), (bpy.app.handlers.load_post, _on_load)):
        while fn in lst:
            lst.remove(fn)
    del bpy.types.Object.cs2studio_fire
    del bpy.types.Object.cs2studio_cloth
    del bpy.types.Object.cs2studio_slosh
    del bpy.types.Object.cs2studio_bomb_code
    del bpy.types.Object.cs2studio_wires
