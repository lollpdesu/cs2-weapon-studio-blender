"""What the first-person clips set off: the weapon's sounds as strips in the scene's sequencer, and when a shot flashes
(drawn by effects.py). Every clip keeps its list of moments on its action, so this works for single clips and sequences,
also in a project that is opened without the game."""

import json
import math
import os
import re
import struct

import bpy

from . import cs2data as cd

SOUND_TABLE = "soundevents/game_sounds_weapons.vsndevts"
# what the chickens sound like is with the menus, the world and the ground
MORE_SOUNDS = tuple("soundevents/game_sounds_%s.vsndevts" % n for n in ("ui", "world", "physics"))
WEAPONS = "scripts/weapons.vdata"
STRIP = "cs2_sound_of"          # on a strip: the name of the rig it belongs to
_TABLES = {}


# ---------------------------------------------------------------------- the game's data

def _table(game, path):
    from . import composite as cp
    key = (getattr(game, "path", None) or id(game), path)
    if key not in _TABLES:
        kv = cp.read_kv3(game, path) or {}
        _TABLES[key] = {k.lower(): v for k, v in kv.items() if isinstance(v, dict)}
    return _TABLES[key]


def weapon_data(game, key):
    """The game's own numbers of a weapon (scripts/weapons.vdata)."""
    from .weapon_list import WEAPONS as names
    return _table(game, WEAPONS).get(names[key][2] if key in names else "weapon_" + key, {})


def shot_sound(game, key):
    s = weapon_data(game, key).get("m_aShootSounds") or {}
    quiet = str(s.get("WEAPON_SOUND_SPECIAL1") or "") if key.endswith("_silencer") else ""
    return quiet or str(s.get("WEAPON_SOUND_SINGLE") or "")


def _num(e, key, default=0.0):
    try:
        return float(e.get(key, default))
    except (TypeError, ValueError):
        return default


def sound_event(game, name, depth=0):
    """[(files, volume, pitch, delay)] of a sound event and everything that sounds with it."""
    e = _table(game, SOUND_TABLE).get(name.lower())
    if e is None:
        e = next((t[name.lower()] for t in (_table(game, p) for p in MORE_SOUNDS) if name.lower() in t), None)
    if e is None:
        return []

    def names(key):
        v = e.get(key)
        return [str(x) for x in v] if isinstance(v, (list, tuple)) else [str(v)] if v else []
    files = [f.replace("resource:", "").strip('"') for f in names("vsnd_files_track_01") + names("vsnd_files")]
    files = [f for f in files if f.endswith(".vsnd")]
    near = 1.0                  # as loud as for the player who holds the weapon: the near end of the curve over the distance
    curve = e.get("distance_volume_mapping_curve")
    if _num(e, "use_distance_volume_mapping_curve") and isinstance(curve, (list, tuple)) and curve and len(curve[0]) > 1:
        near = float(curve[0][1])
    out = [(files, _num(e, "volume", 1.0) * near, _num(e, "pitch", 1.0) + (_num(e, "pitch_random_min") + _num(e, "pitch_random_max")) / 2.0,
            _num(e, "delay"))] if files else []
    if depth < 3 and _num(e, "enable_child_events"):
        for i in range(1, 5):
            for n in names("soundevent_0%d" % i):
                out += sound_event(game, n, depth + 1)
    return out


def _sound_file(game, path, pitch):
    """The sound as a file Blender reads, in the add-on's folder. Its name, or None."""
    from . import meshdata as md, textures as tx
    raw = game.read(path + "_c")
    if raw is None:
        return None
    size = struct.unpack_from("<I", raw, 0)[0]
    data = raw[size:]
    blocks = cd.resource_blocks(raw)
    if "CTRL" in blocks:
        s = (md._kv(raw, next(b for b in cd.resource_block_list(raw) if b[0] == "CTRL")) or {}).get("m_vSound") or {}
        kind, rate, channels = str(s.get("m_nFormat")), int(s.get("m_nRate", 44100)), int(s.get("m_nChannels", 1))
    elif blocks.get("DATA", (0, 0))[1] >= 4:
        rate, k, channels = struct.unpack_from("<HBB", raw, blocks["DATA"][0])
        kind = {0: "PCM16", 1: "PCM8", 2: "MP3"}.get(k, "")
    else:
        return None
    if len(data) < 16 or kind not in ("PCM16", "PCM8", "MP3"):
        return None
    base = re.sub(r"[^a-z0-9_]+", "_", path.lower().replace("sounds/weapons/", "").replace(".vsnd", ""))
    folder = tx.cache_dir("sounds")
    if kind == "MP3" and abs(pitch - 1.0) > 0.004:
        # the samples themselves, to write them down at another speed like the others
        plain = _sound_file(game, path, 1.0)
        out = tx.cache_path(folder, base + "_p%d" % round(pitch * 100), ".wav")
        if os.path.isfile(out):
            return os.path.basename(out)
        try:
            import aud
            import numpy as np
            sound = aud.Sound(os.path.join(folder, plain))
            samples = np.asarray(sound.data(), np.float32)
            rate, channels = int(sound.specs[0]), samples.shape[1] if samples.ndim > 1 else 1
        except Exception as e:
            print("CS2 sound", path, e)
            return plain
        kind, data = "PCM16", (np.clip(samples, -1.0, 1.0) * 32767.0).astype("<i2").tobytes()
    if kind == "MP3":
        ext, head = ".mp3", b""
    else:
        # another pitch is another speed: written down as another sample rate
        bits = 8 if kind == "PCM8" else 16
        if abs(pitch - 1.0) > 0.004:
            rate = int(round(rate * pitch))
            base += "_p%d" % round(pitch * 100)
        align = channels * bits // 8
        ext = ".wav"
        head = b"RIFF" + struct.pack("<I", 36 + len(data)) + b"WAVEfmt " + struct.pack("<IHHIIHH", 16, 1, channels, rate, rate * align, align, bits) + b"data" + struct.pack("<I", len(data))
    out = tx.cache_path(folder, base, ext)
    if not os.path.isfile(out) or os.path.getsize(out) != len(head) + len(data):
        tmp = out + ".tmp"
        with open(tmp, "wb") as f:
            f.write(head + data)
        os.replace(tmp, out)
    return os.path.basename(out)


def write_moments(game, act, clip, key, path, scene_fps):
    """Keeps on the action what happens in its clip: {"sound": [[seconds, volume, delay, files]], "effect": [[seconds, file,
    setup, attachment, tags]], "shot": seconds or None}."""
    file = path.rsplit("/", 1)[-1]
    cues = clip.cues
    flash = next((t for t, kind, name, *_ in cues if kind == "effect" and "muz" in name), 0.0)
    shot = flash if file.startswith(("shoot", "ironsight_shoot")) else None
    names = [(t, n) for t, kind, n, *_ in cues if kind == "sound"]
    if shot is not None and shot_sound(game, key):
        names.append((shot, shot_sound(game, key)))
    sounds = []
    for t, n in sorted(names):
        for files, volume, pitch, delay in sound_event(game, n):
            out = []
            for f in files:
                try:
                    out.append(_sound_file(game, f, pitch))
                except (OSError, ValueError, KeyError, struct.error) as e:
                    print("CS2 sound", f, e)
            out = [f for f in out if f]
            if out and volume > 0.001:
                sounds.append([round(t, 4), round(volume, 4), round(delay, 4), out])
    act["cs2_moments"] = json.dumps({"fps": scene_fps, "sound": sounds, "shot": shot,
                                     "effect": [[round(t, 4), n, *more] for t, kind, n, *more in cues if kind == "effect"]})


def moments_of(act):
    try:
        return json.loads(act.get("cs2_moments") or "") if act is not None else {}
    except ValueError:
        return {}


# ---------------------------------------------------------------------- what the rig plays

def playing(rig, fps):
    """[(action, first frame, frames in the action it starts at, frames of one round, frames of all rounds, speed)]."""
    from . import sequence, viewmodel
    if rig.cs2studio_seq_on:
        return [(p.act, p.start, p.src0, p.length, p.total, p.speed) for p in sequence.plan(rig, fps)]
    act = rig.animation_data.action if rig.animation_data is not None else None
    if act is None or act not in viewmodel.clip_actions(rig):
        return []
    a, b = act.frame_range
    return [(act, a, a, max(1.0, b - a), max(1.0, b - a), 1.0)]


def happens(rig, fps, kind):
    """[(frame, what, speed)] of everything of one kind ("sound", "effect", "shot") on the timeline."""
    out = []
    for act, start, src, length, total, speed in playing(rig, fps):
        m = moments_of(act)
        list_ = [[m["shot"]]] if kind == "shot" and m.get("shot") is not None else m.get(kind) or [] if kind != "shot" else []
        for item in list_:
            at = act.frame_range[0] + item[0] * m.get("fps", fps) - src
            if not -0.01 <= at < length - 0.01:
                continue
            for r in range(int(math.ceil(total / length - 1e-6))):
                u = r * length + max(at, 0.0)
                if u < total - 0.01:
                    out.append((start + u / speed, item, speed))
    return sorted(out, key=lambda x: x[0])


# ---------------------------------------------------------------------- the strips

def _ours(ed, rig=None):
    was = rig.get("cs2_sounds_as") if rig is not None else None
    if was and was != rig.name and bpy.data.objects.get(was) is None:       # the rig was renamed: its strips come along
        for s in ed.strips:
            if s.get(STRIP) == was:
                s[STRIP] = rig.name
        rig["cs2_sounds_as"] = rig.name
    return [s for s in ed.strips if s.get(STRIP) and (rig is None or s[STRIP] == rig.name)]


def clear(rig, scene):
    ed = scene.sequence_editor
    if ed is None:
        return
    for s in _ours(ed, rig):
        snd = s.sound
        ed.strips.remove(s)
        if snd is not None and snd.users == 0:
            bpy.data.sounds.remove(snd)


def _load(name):
    old = next((s for s in bpy.data.sounds if s.get("cs2_file") == name and s.library is None), None)
    if old is not None:
        return old
    from . import textures as tx
    path = os.path.join(tx.cache_dir("sounds"), name)
    if not os.path.isfile(path):
        return None
    snd = bpy.data.sounds.load(path)
    snd["cs2_file"] = name
    snd.pack()                      # a project goes on sounding on another PC, and without the add-on
    return snd


def lay(rig, scene):
    """Puts the sounds of what the rig plays into the sequencer: each at its moment. Strips the user made stay."""
    clear(rig, scene)
    if rig.library is not None or not rig.cs2studio_sound_on:
        return 0
    fps = scene.render.fps / scene.render.fps_base
    todo = happens(rig, fps, "sound")
    if not todo:
        return 0
    ed = scene.sequence_editor or scene.sequence_editor_create()
    rig["cs2_sounds_as"] = rig.name
    busy = [(s.channel, s.left_handle, s.right_handle) for s in ed.strips]
    count, turn = 0, {}
    for frame, (t, volume, delay, files), speed in todo:
        k = tuple(files)
        turn[k] = turn.get(k, -1) + 1
        name = files[turn[k] % len(files)]      # another take every time, as in the game
        snd = _load(name)
        if snd is None:
            continue
        at = frame + delay * fps
        s = ed.strips.new_sound(name.rsplit(".", 1)[0], bpy.path.abspath(snd.filepath), 1, int(math.floor(at)))
        made = s.sound
        if made is not None and made != snd:
            s.sound = snd
            if made.users == 0:
                bpy.data.sounds.remove(made)
        s[STRIP] = rig.name
        s["cs2_volume"] = volume
        s.volume = volume * rig.cs2studio_sound_volume
        a, b = s.left_handle, s.right_handle
        ch = 1
        while any(c == ch and x < b and y > a for c, x, y in busy):
            ch += 1
        s.channel = ch
        busy.append((ch, a, b))
        count += 1
    return count


def changed(rig, scene=None):
    """The rig plays something else now."""
    if rig is not None and rig.get("cs2_whole"):
        from . import agent
        agent.show_kit(rig)
    scene = scene or bpy.context.scene
    try:
        lay(rig, scene)
    except Exception as e:          # the sounds must never stop a clip from being shown
        print("CS2 sounds:", e)
    try:
        from . import effects
        effects.changed(rig, scene)
    except Exception as e:
        print("CS2 effects:", e)
    if rig is not None and rig.get("cs2_fp_body"):
        from . import firstperson
        firstperson.mirror(rig, scene)          # the agent around this view does the same


# ---------------------------------------------------------------------- settings

def _sound_changed(self, context):
    if self.get("cs2_viewmodel"):
        lay(self, context.scene)


def _volume_changed(self, context):
    ed = context.scene.sequence_editor
    if ed is not None:
        for s in _ours(ed, self):
            s.volume = float(s.get("cs2_volume", 1.0)) * self.cs2studio_sound_volume


def draw(layout, rig):
    if not any(a.get("cs2_moments") for a in bpy.data.actions if a.get("cs2_viewmodel_rig") == rig):
        return
    col = layout.column(align=True)
    row = col.row(align=True)
    row.prop(rig, "cs2studio_sound_on", toggle=True, icon='SOUND' if rig.cs2studio_sound_on else 'MUTE_IPO_ON')
    sub = row.row(align=True)
    sub.active = rig.cs2studio_sound_on
    sub.prop(rig, "cs2studio_sound_volume", slider=True)
    from . import effects
    effects.draw(col, rig)


def register():
    bpy.types.Object.cs2studio_sound_on = bpy.props.BoolProperty(
        name="Sounds", default=True, options=set(), update=_sound_changed,
        description="The weapon's sounds as strips in the Video Sequencer, each at its moment. They play with the timeline "
                    "and go into rendered videos (Output > Encoding > Audio)")
    bpy.types.Object.cs2studio_sound_volume = bpy.props.FloatProperty(
        name="Volume", default=0.6, min=0.0, max=2.0, options=set(), update=_volume_changed, subtype='FACTOR',
        description="How loud the weapon's sounds are")


def unregister():
    del bpy.types.Object.cs2studio_sound_volume
    del bpy.types.Object.cs2studio_sound_on
