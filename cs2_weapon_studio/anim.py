"""Keyframes and drivers on wear, pattern, StatTrak kills and charm pattern.

Blender writes animated values while it evaluates the scene: from several threads, on the evaluated copy of the object
and on the object itself. Materials can't be changed there. The properties only remember such a value, and the handlers
below show it once the evaluation is over."""

import threading

import bpy
from bpy.app.handlers import persistent

_TODO = {}                    # (object name, kind) -> value
_FRAME = {"changing": False}
_APPLY = {}                   # kind -> function(object, value)
_BUSY = threading.Lock()      # a render changes frames in its own thread while the interface goes on


def handles(kind):
    """Decorator: the function that shows a value of this kind on an object."""
    def add(fn):
        _APPLY[kind] = fn
        return fn
    return add


def _curves(action):
    for layer in action.layers:
        for strip in layer.strips:
            for bag in getattr(strip, "channelbags", ()):
                yield from bag.fcurves


def animated(obj, path):
    """Does an action, a driver or the NLA write this property of the object?"""
    ad = obj.animation_data
    if ad is None:
        return False
    actions = [ad.action] + [s.action for t in ad.nla_tracks for s in t.strips]
    return any(f.data_path == path for f in ad.drivers) or \
        any(f.data_path == path for a in actions if a is not None for f in _curves(a))


def evaluating(obj):
    """Is the value being written from inside an evaluation, and not by the user or a script?"""
    return _FRAME["changing"] or obj.is_evaluated or threading.get_ident() != threading.main_thread().ident


def postponed(obj, kind, path, value):
    """Called by a property that stores `value`: True if the materials must wait for the end of the evaluation."""
    inside = evaluating(obj)
    owner = obj.original if obj.is_evaluated else obj
    if not inside and not animated(owner, path):
        _TODO.pop((owner.name, kind), None)
        return False
    if owner.library is None:
        _TODO[owner.name, kind] = value
    if not inside and not bpy.app.timers.is_registered(_flush):
        bpy.app.timers.register(_flush, first_interval=0.0)
    return True


def _flush(wait=0.0):
    """Show the remembered values. wait: seconds to wait for another thread that is at it; a frame that is about to be
    rendered needs all of them."""
    if not _BUSY.acquire(timeout=wait) if wait else not _BUSY.acquire(blocking=False):
        return None
    try:
        while _TODO:
            try:
                (name, kind), value = _TODO.popitem()
            except KeyError:
                break
            obj = bpy.data.objects.get((name, None))
            if obj is None:
                continue
            try:
                _APPLY[kind](obj, value)
            except Exception as e:      # never break playback
                print("CS2 Studio: keyframed %s of %s:" % (kind, name), e)
    finally:
        _BUSY.release()
    return None


@persistent
def _before_frame(_scene=None, _depsgraph=None):
    _FRAME["changing"] = True


@persistent
def _after_frame(_scene=None, _depsgraph=None):
    _FRAME["changing"] = False
    _flush(wait=2.0)


@persistent
def _after_update(_scene=None, _depsgraph=None):
    if _TODO and not _FRAME["changing"]:
        _flush()


@persistent
def _on_load(_dummy=None):
    _TODO.clear()
    _FRAME["changing"] = False


def _handlers():
    h = bpy.app.handlers
    return ((h.frame_change_pre, _before_frame), (h.frame_change_post, _after_frame),
            (h.depsgraph_update_post, _after_update), (h.load_post, _on_load))


def register():
    for lst, fn in _handlers():
        if fn not in lst:
            lst.append(fn)


def unregister():
    for lst, fn in _handlers():
        while fn in lst:
            lst.remove(fn)
    if bpy.app.timers.is_registered(_flush):
        bpy.app.timers.unregister(_flush)
    _on_load()
