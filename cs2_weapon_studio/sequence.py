"""Clip sequences on a viewmodel rig: the game's clips one after another, blended into each other and baked into
one action on an NLA track, with a tweak action on top (Combine) for the user's own keys."""

import math

import bpy
import numpy as np
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, StringProperty
from bpy.types import Operator, PropertyGroup, UIList

from . import firing, viewmodel as vm

# The game's viewmodel graphs blend linearly; their transitions take 0 to 0.3 s (most cut straight over).
DEFAULT_BLEND = 0.1
TRACK = "CS2 Sequence"
ENTRY_KEYS = ("clip", "repeat", "speed", "blend", "hold", "cut_start", "cut_end")
_DEFAULTS = {"location": (0.0, 0.0, 0.0), "rotation_quaternion": (1.0, 0.0, 0.0, 0.0), "scale": (1.0, 1.0, 1.0)}


# ---------------------------------------------------------------------- reading actions

def _fcurves(act):
    """Every F-curve of an action (layered actions keep them in channel bags)."""
    out = []
    for layer in getattr(act, "layers", ()):
        for strip in layer.strips:
            for bag in getattr(strip, "channelbags", ()):
                out.extend(bag.fcurves)
    if not out and hasattr(act, "fcurves"):
        out = list(act.fcurves)
    return out


def _channels(act):
    """{(data path, index): (frames, values)} of an action's keys."""
    out = {}
    for fc in _fcurves(act):
        n = len(fc.keyframe_points)
        if n == 0:
            continue
        co = np.empty(n * 2, np.float64)
        fc.keyframe_points.foreach_get("co", co)
        out[(fc.data_path, fc.array_index)] = (co[0::2], co[1::2])
    return out


def clip_action(rig, name):
    return next((a for a in vm.clip_actions(rig) if a.get("cs2_clip_name") == name), None)


# ---------------------------------------------------------------------- layout and bake

class _Part:
    __slots__ = ("act", "start", "src0", "length", "total", "speed", "dur", "blend")


def plan(rig, fps):
    """The entries that have a clip, placed on the timeline: each starts its blend frames before the previous one
    ends. Blends are kept short enough that no more than two clips overlap."""
    out = []
    end = 1.0
    for e in rig.cs2studio_seq:
        act = clip_action(rig, e.clip)
        if act is None:
            continue
        a0, a1 = act.frame_range
        src0 = min(a0 + e.cut_start, a1 - 1.0)
        src1 = max(a1 - e.cut_end, src0 + 1.0)
        p = _Part()
        p.act, p.src0, p.length, p.speed = act, src0, src1 - src0, e.speed
        p.total = p.length * e.repeat
        p.dur = p.total / e.speed + e.hold * fps
        if out:
            last = out[-1]
            p.blend = max(0.0, min(e.blend * fps, p.dur, last.dur - last.blend))
            p.start = end - p.blend
        else:
            p.blend, p.start = 0.0, 1.0
        end = p.start + p.dur
        out.append(p)
    return out


def _source_frames(p, frames):
    """The clip frame each scene frame shows: looped repeat times, then held on the last frame."""
    u = np.clip((frames - p.start) * p.speed, 0.0, p.total)
    loop = p.src0 + np.mod(u, p.length)
    return np.where(u >= p.total, p.src0 + p.length, loop)


def bake(rig, fps):
    """(frames, {(path, index): values}) of the sequence, or None without clips."""
    parts = plan(rig, fps)
    if not parts:
        return None
    end = parts[-1].start + parts[-1].dur
    frames = np.arange(1.0, math.ceil(end) + 1.0)
    count = len(frames)
    starts = np.array([p.start for p in parts])
    cur = np.clip(np.searchsorted(starts, frames, side="right") - 1, 0, len(parts) - 1)
    w = np.ones(count)
    for i, p in enumerate(parts):
        if i and p.blend > 0.0:
            m = (cur == i) & (frames < p.start + p.blend)
            w[m] = (frames[m] - p.start) / p.blend          # linear, as the game's transitions
    prev = np.maximum(cur - 1, 0)
    idx = np.arange(count)

    chans = [_channels(p.act) for p in parts]
    src = [_source_frames(p, frames) for p in parts]
    groups = {}
    for ch in chans:
        for path, i in ch:
            groups.setdefault(path, set()).add(i)

    out = {}
    for path in sorted(groups):
        prop = path.rsplit(".", 1)[-1]
        default = _DEFAULTS.get(prop)
        if default is None:
            continue
        n = len(default)
        stack = np.empty((len(parts), count, n))
        for e, (ch, s) in enumerate(zip(chans, src)):
            for i in range(n):
                key = ch.get((path, i))
                stack[e, :, i] = np.interp(s, key[0], key[1]) if key is not None else default[i]
        c, pv = stack[cur, idx], stack[prev, idx]
        t = w[:, None]
        if prop == "rotation_quaternion":
            pv = pv / np.maximum(np.linalg.norm(pv, axis=1, keepdims=True), 1e-9)
            c = c / np.maximum(np.linalg.norm(c, axis=1, keepdims=True), 1e-9)
            c = np.where(np.sum(pv * c, axis=1, keepdims=True) < 0.0, -c, c)
            v = pv * (1.0 - t) + c * t
            v /= np.maximum(np.linalg.norm(v, axis=1, keepdims=True), 1e-9)
            flip = np.sum(v[1:] * v[:-1], axis=1) < 0.0           # keep neighbouring keys on one side
            sign = np.concatenate([[1.0], np.cumprod(np.where(flip, -1.0, 1.0))])
            v *= sign[:, None]
        elif prop == "scale":
            # a part one clip hides (scale 0) switches at the middle of the blend instead of growing
            hidden = (np.abs(pv) < 1e-6) | (np.abs(c) < 1e-6)
            v = np.where(hidden, np.where(t >= 0.5, c, pv), pv * (1.0 - t) + c * t)
        else:
            v = pv * (1.0 - t) + c * t
        for i in range(n):
            out[(path, i)] = v[:, i]
    return frames, out


# ---------------------------------------------------------------------- actions on the rig

def _tag(act, rig, kind):
    act[kind] = True
    act["cs2_viewmodel_rig"] = rig


def tweak_of(rig):
    act = rig.get("cs2_viewmodel_tweak")
    return act if isinstance(act, bpy.types.Action) and act.name in bpy.data.actions else None


def _ensure_tweak(rig):
    act = tweak_of(rig)
    if act is None:
        held = vm.weapon_of(rig)
        act = bpy.data.actions.new("%s Tweak" % (held.name if held is not None else rig.name))
        act.use_fake_user = True
        _tag(act, rig, "cs2_tweak")
        rig["cs2_viewmodel_tweak"] = act
    return act


def _assign(ad, act):
    ad.action = act
    slots = getattr(act, "slots", None) if act is not None else None
    if slots and getattr(ad, "action_slot", None) is None and len(slots):
        ad.action_slot = slots[0]


def _sequence_action(rig):
    ad = rig.animation_data
    track = ad.nla_tracks.get(TRACK) if ad is not None else None
    if track is None:
        return None, None
    strip = next(iter(track.strips), None)
    return track, (strip.action if strip is not None else None)


def _drop_sequence(rig):
    track, act = _sequence_action(rig)
    if track is not None:
        rig.animation_data.nla_tracks.remove(track)
    if act is not None and act.users == 0:
        bpy.data.actions.remove(act)


def _write(rig, name, frames, values):
    act = bpy.data.actions.new(name)
    _tag(act, rig, "cs2_sequence")
    ad = rig.animation_data
    ad.action = act
    count = len(frames)
    co = np.empty(count * 2, np.float32)
    co[0::2] = frames
    for (path, i), arr in values.items():
        bone = path.split('"')[1] if '"' in path else ""
        fc = act.fcurve_ensure_for_datablock(rig, path, index=i, group_name=bone)
        fc.keyframe_points.add(count)
        co[1::2] = arr
        fc.keyframe_points.foreach_set("co", co)
        fc.keyframe_points.foreach_set("interpolation", np.full(count, 1, np.int32))   # LINEAR
        fc.update()
    act.use_frame_range = True
    act.frame_start, act.frame_end = 1.0, max(2.0, float(frames[-1]))
    return act


def build(rig, scene=None):
    """Bake the sequence and play it: its action on the CS2 Sequence track, the tweak action above it."""
    scene = scene or bpy.context.scene
    ad = rig.animation_data or rig.animation_data_create()
    _drop_sequence(rig)
    tweak = _ensure_tweak(rig)
    fps = scene.render.fps / scene.render.fps_base
    baked = bake(rig, fps)
    if baked is not None:
        frames, values = baked
        held = vm.weapon_of(rig)
        act = _write(rig, "%s Sequence" % (held.name if held is not None else rig.name), frames, values)
        ad.action = None
        track = ad.nla_tracks.new()
        track.name = TRACK
        strip = track.strips.new(act.name, 1, act)
        strip.extrapolation = 'HOLD'
        scene.frame_start = 1
        scene.frame_end = int(frames[-1])
    _assign(ad, tweak)
    ad.action_blend_type = 'COMBINE'
    firing.changed(rig, scene)
    scene.frame_set(min(max(scene.frame_current, scene.frame_start), scene.frame_end))


def leave(context, rig):
    """Back to one clip: the sequence track goes (the list and the tweak keys stay for later)."""
    _drop_sequence(rig)
    ad = rig.animation_data
    if ad is None:
        return
    entries = rig.cs2studio_seq
    pick = entries[rig.cs2studio_seq_index].clip if 0 <= rig.cs2studio_seq_index < len(entries) else ""
    act = clip_action(rig, pick) or next(iter(vm.clip_actions(rig)), None)
    if act is not None:
        vm.set_action(context, rig, act)
    else:
        ad.action = None


def _current_clip(rig):
    ad = rig.animation_data
    act = ad.action if ad is not None else None
    if act is not None and act.get("cs2_clip_name"):
        return act["cs2_clip_name"]
    names = [a.get("cs2_clip_name") for a in vm.clip_actions(rig)]
    return next((n for n in vm.PREFERRED_ACTIONS if n in names), names[0] if names else "")


# ---------------------------------------------------------------------- saving across a rebuild

def save(rig):
    """The rig's sequence settings and tweak action, to give to the rebuilt rig (the tweak action is untied so the
    old rig's removal keeps it)."""
    tweak = tweak_of(rig)
    if tweak is not None and "cs2_viewmodel_rig" in tweak:
        del tweak["cs2_viewmodel_rig"]
    return {"on": rig.cs2studio_seq_on, "index": rig.cs2studio_seq_index, "tweak": tweak,
            "influence": rig.animation_data.action_influence if rig.animation_data else 1.0,
            "entries": [{k: getattr(e, k) for k in ENTRY_KEYS} for e in rig.cs2studio_seq]}


def restore(context, rig, saved):
    global _QUIET
    _QUIET = True
    try:
        for d in saved["entries"]:
            e = rig.cs2studio_seq.add()
            for k, v in d.items():
                setattr(e, k, v)
        rig.cs2studio_seq_index = saved["index"]
        tweak = saved["tweak"]
        if tweak is not None and tweak.name in bpy.data.actions:
            tweak["cs2_viewmodel_rig"] = rig
            rig["cs2_viewmodel_tweak"] = tweak
            ad = rig.animation_data or rig.animation_data_create()
            if getattr(ad, "action", None) is not None:
                ad.action = None
            _assign(ad, tweak)            # the tweak action's slot moves to the new rig
    finally:
        _QUIET = False
    if saved["on"]:
        rig["cs2_seq_on"] = True
        build(rig, context.scene)
        rig.animation_data.action_influence = saved["influence"]


# ---------------------------------------------------------------------- properties

_QUIET = False
_PENDING = set()
_ENUM_KEEP = []


def _rebuild_later(rig):
    """Bake again a moment after the last change (a slider drag changes the value many times)."""
    if _QUIET or not rig.cs2studio_seq_on or rig.name in _PENDING:
        return
    _PENDING.add(rig.name)

    def run(name=rig.name):
        _PENDING.discard(name)
        r = bpy.data.objects.get(name)
        if r is not None and r.cs2studio_seq_on:
            build(r)
        return None
    bpy.app.timers.register(run, first_interval=0.25)


def _changed(self, context):
    _rebuild_later(self.id_data)


def _pick_items(self, context):
    rig = self.id_data
    _ENUM_KEEP[:] = [(a.get("cs2_clip_name"), a.get("cs2_clip_name"), a.get("cs2_clip", ""), i)
                     for i, a in enumerate(vm.clip_actions(rig))] or [("NONE", "No Clips", "", 0)]
    return _ENUM_KEEP


def _pick_get(self):
    names = [a.get("cs2_clip_name") for a in vm.clip_actions(self.id_data)]
    return names.index(self.clip) if self.clip in names else 0


def _pick_set(self, value):
    names = [a.get("cs2_clip_name") for a in vm.clip_actions(self.id_data)]
    if 0 <= value < len(names):
        self.clip = names[value]
        _rebuild_later(self.id_data)


class CS2STUDIO_SeqEntry(PropertyGroup):
    clip: StringProperty(name="Clip", default="")
    pick: EnumProperty(name="Clip", items=_pick_items, get=_pick_get, set=_pick_set,
                       description="The clip this entry plays")
    repeat: IntProperty(name="Repeat", default=1, min=1, max=50, update=_changed,
                        description="How many times the clip plays in a row")
    speed: FloatProperty(name="Speed", default=1.0, min=0.1, max=4.0, step=10, precision=2, update=_changed,
                         description="Playback speed (2 = twice as fast)")
    blend: FloatProperty(name="Blend In", default=DEFAULT_BLEND, min=0.0, max=2.0, step=5, precision=2,
                         unit='TIME_ABSOLUTE', update=_changed,
                         description="Seconds this clip fades in over the previous one (the game uses 0 to 0.3 s)")
    hold: FloatProperty(name="Hold", default=0.0, min=0.0, max=60.0, step=10, precision=2, unit='TIME_ABSOLUTE',
                        update=_changed, description="Seconds the clip stays on its last frame before the next one")
    cut_start: IntProperty(name="Cut Start", default=0, min=0, update=_changed,
                           description="Frames cut off the start of the clip")
    cut_end: IntProperty(name="Cut End", default=0, min=0, update=_changed,
                         description="Frames cut off the end of the clip")


def _seq_on_get(self):
    return bool(self.get("cs2_seq_on", False))


def _seq_on_set(self, value):
    if bool(value) == _seq_on_get(self):
        return
    self["cs2_seq_on"] = bool(value)
    if _QUIET:
        return
    context = bpy.context
    if value:
        if not len(self.cs2studio_seq):
            e = self.cs2studio_seq.add()
            e.clip = _current_clip(self)
        build(self, context.scene)
    else:
        leave(context, self)


# ---------------------------------------------------------------------- operators

def _rig(context):
    rig = vm.rig_of(context.active_object)
    if rig is None:
        from .studio_browser import selected_weapon
        w = selected_weapon(context)
        rig = vm.rig_of(w) if w is not None else None
    return rig


class _RigOp:
    bl_options = {'REGISTER', 'UNDO'}

    @classmethod
    def poll(cls, context):
        rig = _rig(context)
        return rig is not None and rig.cs2studio_seq_on


class CS2STUDIO_OT_seq_add(_RigOp, Operator):
    bl_idname = "cs2studio.seq_add"
    bl_label = "Add Clip"
    bl_description = "Add a clip after the selected one"

    def execute(self, context):
        rig = _rig(context)
        seq, i = rig.cs2studio_seq, rig.cs2studio_seq_index
        e = seq.add()
        e.clip = seq[i].clip if 0 <= i < len(seq) - 1 else _current_clip(rig)
        seq.move(len(seq) - 1, min(i + 1, len(seq) - 1))
        rig.cs2studio_seq_index = min(i + 1, len(seq) - 1)
        build(rig, context.scene)
        return {'FINISHED'}


class CS2STUDIO_OT_seq_remove(_RigOp, Operator):
    bl_idname = "cs2studio.seq_remove"
    bl_label = "Remove Clip"
    bl_description = "Remove the selected clip from the sequence"

    def execute(self, context):
        rig = _rig(context)
        seq, i = rig.cs2studio_seq, rig.cs2studio_seq_index
        if 0 <= i < len(seq):
            seq.remove(i)
            rig.cs2studio_seq_index = max(0, min(i, len(seq) - 1))
        build(rig, context.scene)
        return {'FINISHED'}


class CS2STUDIO_OT_seq_move(_RigOp, Operator):
    bl_idname = "cs2studio.seq_move"
    bl_label = "Move Clip"
    bl_description = "Move the selected clip earlier or later"

    direction: EnumProperty(items=[('UP', "Up", ""), ('DOWN', "Down", "")])

    def execute(self, context):
        rig = _rig(context)
        seq, i = rig.cs2studio_seq, rig.cs2studio_seq_index
        j = i - 1 if self.direction == 'UP' else i + 1
        if 0 <= i < len(seq) and 0 <= j < len(seq):
            seq.move(i, j)
            rig.cs2studio_seq_index = j
            build(rig, context.scene)
        return {'FINISHED'}


class CS2STUDIO_OT_seq_pose(_RigOp, Operator):
    bl_idname = "cs2studio.seq_pose"
    bl_label = "Pose Mode"
    bl_description = ("Select the viewmodel rig in Pose Mode: bones you move and key (I) go into the tweak layer, "
                      "on top of the sequence")

    def execute(self, context):
        from .studio_browser import _view3d_override
        rig = _rig(context)
        ov = _view3d_override(context)
        with context.temp_override(**ov):
            ctx = bpy.context
            if ctx.object is not None and ctx.object.mode != 'OBJECT':
                bpy.ops.object.mode_set(mode='OBJECT')
            for o in ctx.selected_objects:
                o.select_set(False)
            rig.hide_set(False)
            rig.select_set(True)
            ctx.view_layer.objects.active = rig
            bpy.ops.object.mode_set(mode='POSE')
        return {'FINISHED'}


def _selected(pb):
    sel = getattr(pb, "select", None)           # Blender 5 keeps pose selection on the pose bone
    return bool(pb.bone.select if sel is None else sel)


class CS2STUDIO_OT_seq_key_original(_RigOp, Operator):
    bl_idname = "cs2studio.seq_key_original"
    bl_label = "Key Original"
    bl_description = ("Key the selected bones (all bones when none is selected) back to the sequence's own pose at "
                      "this frame, so a tweak keyed elsewhere fades out here")

    def execute(self, context):
        rig = _rig(context)
        tweak = _ensure_tweak(rig)
        ad = rig.animation_data
        if ad.action != tweak:
            _assign(ad, tweak)
        bones = [pb for pb in rig.pose.bones if _selected(pb)] or list(rig.pose.bones)
        frame = context.scene.frame_current
        for pb in bones:
            path = 'pose.bones["%s"].' % pb.name
            for prop, default in _DEFAULTS.items():
                for i, v in enumerate(default):
                    fc = tweak.fcurve_ensure_for_datablock(rig, path + prop, index=i, group_name=pb.name)
                    fc.keyframe_points.insert(frame, v, options={'FAST'})
                    fc.update()
        context.scene.frame_set(frame)
        self.report({'INFO'}, "Keyed %d bone%s at frame %d" % (len(bones), "" if len(bones) == 1 else "s", frame))
        return {'FINISHED'}


class CS2STUDIO_OT_seq_clear_tweak(_RigOp, Operator):
    bl_idname = "cs2studio.seq_clear_tweak"
    bl_label = "Clear Tweaks"
    bl_description = "Delete every key of the tweak layer"

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        rig = _rig(context)
        old = tweak_of(rig)
        if old is not None:
            if rig.animation_data and rig.animation_data.action == old:
                rig.animation_data.action = None
            bpy.data.actions.remove(old)
        build(rig, context.scene)
        return {'FINISHED'}


class CS2STUDIO_UL_sequence(UIList):
    def draw_item(self, context, layout, data, item, icon, active_data, active_propname, index):
        row = layout.row(align=True)
        row.label(text="%d. %s" % (index + 1, item.clip or "?"), icon='ACTION')
        extra = []
        if item.repeat > 1:
            extra.append("x%d" % item.repeat)
        if abs(item.speed - 1.0) > 1e-3:
            extra.append("%.2fx speed" % item.speed)
        if item.hold > 0.0:
            extra.append("+%.2f s" % item.hold)
        if extra:
            sub = row.row()
            sub.alignment = 'RIGHT'
            sub.label(text="  ".join(extra))


def draw_entry(col, e, blends):
    """Repeat, speed, blend, hold and cuts of a sequence entry (the rig's or Viewmodel Mode's)."""
    row = col.row(align=True)
    row.prop(e, "repeat")
    row.prop(e, "speed")
    row = col.row(align=True)
    sub = row.row(align=True)
    sub.enabled = blends
    sub.prop(e, "blend")
    row.prop(e, "hold")
    row = col.row(align=True)
    row.prop(e, "cut_start")
    row.prop(e, "cut_end")


def draw_clip(layout, rig, more=None):
    """The rig's Clip row with the Sequence toggle, and the sequence under it when it is on. more: draws what comes
    between them and the sounds."""
    split = layout.split(factor=0.22, align=True)
    split.label(text="Clip")
    row = split.row(align=True)
    if not rig.cs2studio_seq_on:
        row.prop(rig, "cs2studio_clip", text="")
    row.prop(rig, "cs2studio_seq_on", toggle=True, icon='NLA')
    if rig.cs2studio_seq_on:
        draw(layout, rig)
    if more is not None:
        more(layout)
    firing.draw(layout, rig)


def draw(layout, rig):
    """The sequence list, the selected entry's settings and the tweak layer."""
    row = layout.row()
    row.template_list("CS2STUDIO_UL_sequence", "", rig, "cs2studio_seq", rig, "cs2studio_seq_index", rows=4)
    col = row.column(align=True)
    col.operator(CS2STUDIO_OT_seq_add.bl_idname, text="", icon='ADD')
    col.operator(CS2STUDIO_OT_seq_remove.bl_idname, text="", icon='REMOVE')
    col.separator()
    col.operator(CS2STUDIO_OT_seq_move.bl_idname, text="", icon='TRIA_UP').direction = 'UP'
    col.operator(CS2STUDIO_OT_seq_move.bl_idname, text="", icon='TRIA_DOWN').direction = 'DOWN'
    seq, i = rig.cs2studio_seq, rig.cs2studio_seq_index
    if 0 <= i < len(seq):
        col = layout.column(align=True)
        col.prop(seq[i], "pick", text="")
        draw_entry(col, seq[i], i > 0)
    box = layout.box()
    box.label(text="Tweak Layer", icon='POSE_HLT')
    if rig.animation_data is not None:
        box.prop(rig.animation_data, "action_influence", text="Strength", slider=True)
    row = box.row(align=True)
    row.operator(CS2STUDIO_OT_seq_pose.bl_idname, icon='POSE_HLT')
    row.operator(CS2STUDIO_OT_seq_key_original.bl_idname, icon='KEYFRAME')
    row.operator(CS2STUDIO_OT_seq_clear_tweak.bl_idname, text="", icon='TRASH')


classes = (
    CS2STUDIO_SeqEntry,
    CS2STUDIO_OT_seq_add,
    CS2STUDIO_OT_seq_remove,
    CS2STUDIO_OT_seq_move,
    CS2STUDIO_OT_seq_pose,
    CS2STUDIO_OT_seq_key_original,
    CS2STUDIO_OT_seq_clear_tweak,
    CS2STUDIO_UL_sequence,
)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.Object.cs2studio_seq = CollectionProperty(type=CS2STUDIO_SeqEntry)
    bpy.types.Object.cs2studio_seq_index = IntProperty(default=0, min=0)
    bpy.types.Object.cs2studio_seq_on = BoolProperty(
        name="Sequence", get=_seq_on_get, set=_seq_on_set,
        description="Play a list of clips one after another, blended, with a tweak layer for your own keys")


def unregister():
    del bpy.types.Object.cs2studio_seq_on
    del bpy.types.Object.cs2studio_seq_index
    del bpy.types.Object.cs2studio_seq
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
