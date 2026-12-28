"""Read CS2 first-person animation: clips (.vnmclip_c), their skeletons (.vnmskel_c) and which clips a weapon uses
(.vnmgraph_c variations). Decoding follows ValveResourceFormat's ModelAnimation2/AnimationClip (MIT).

Poses stay in inches and Source axes. A pose is (positions (F, B, 3), rotations (F, B, 4) as x y z w, scales (F, B))
in the parent space of the clip's skeleton."""

import re

import numpy as np

from . import cs2data as cd
from . import meshdata as md

VIEWMODEL_SKELETON = "animation/skeletons/characters/viewmodel.vnmskel"
GRAPH_DIR = "animation/graphs/viewmodel"

_HALF = 1.0 / np.sqrt(2.0)
# where the left-out (largest) quaternion component goes, for each stored index
_SHUFFLE = np.array([[3, 0, 1, 2], [0, 3, 1, 2], [0, 1, 3, 2], [0, 1, 2, 3]])


def _data(raw):
    blocks = cd.resource_block_list(raw)
    names = [b[0] for b in blocks]
    return md._kv(raw, blocks[len(names) - 1 - names[::-1].index("DATA")])


def external_refs(raw):
    """The resource names a compiled file refers to (its RERL block)."""
    import struct
    for name, o, s in cd.resource_block_list(raw):
        if name != "RERL":
            continue
        off, count = struct.unpack_from("<II", raw, o)
        base = o + off
        out = []
        for i in range(count):
            e = base + i * 16
            str_off = struct.unpack_from("<I", raw, e + 8)[0]
            p = e + 8 + str_off
            end = raw.index(b"\0", p)
            out.append(raw[p:end].decode("utf-8", "replace"))
        return out
    return []


# ---------------------------------------------------------------------- skeleton

class Skeleton:
    """Bone names, parents and the reference pose (parent space) of a .vnmskel."""

    def __init__(self, raw):
        d = _data(raw)
        self.name = d.get("m_ID", "")
        self.bones = list(d.get("m_boneIDs") or [])
        self.parents = [int(p) for p in d.get("m_parentIndices") or []]
        pose = np.array(d.get("m_parentSpaceReferencePose") or [], np.float64).reshape(-1, 8)
        self.ref_pos = pose[:, :3]
        self.ref_scale = pose[:, 3]
        self.ref_rot = pose[:, 4:8]
        self.attached = [(s.get("m_attachToBoneID", ""), str(s.get("m_skeleton", "")))
                         for s in d.get("m_secondarySkeletons") or []]


# ---------------------------------------------------------------------- clip

def _decode_quats(words):
    """(N, 3) uint16 -> (N, 4) x y z w."""
    w = words.astype(np.int64)
    v = np.empty((len(w), 4))
    v[:, 0] = w[:, 0] & 0x7FFF
    v[:, 1] = w[:, 1] & 0x7FFF
    v[:, 2] = w[:, 2]
    v[:, :3] = v[:, :3] * ((2 * _HALF) / 0x7FFF) - _HALF
    v[:, 3] = np.sqrt(np.maximum(0.0, 1.0 - np.sum(v[:, :3] ** 2, axis=1)))
    largest = ((w[:, 0] >> 14) & 2) | (w[:, 1] >> 15)
    return np.take_along_axis(v, _SHUFFLE[largest], axis=1)


def _unorm(words, start, length):
    return words.astype(np.float64) / 65535.0 * length + start


class Clip:
    """One decoded clip: its skeleton name, frame count, duration, pose arrays, the weapon's clip
    (secondary, may be None) and sound events [(time in s, name)]."""

    def __init__(self, d, name=""):
        self.name = name
        self.skeleton = str(d.get("m_skeleton", "")).split(":", 1)[-1].strip('"')
        self.frames = int(d.get("m_nNumFrames", 1)) or 1
        self.duration = float(d.get("m_flDuration", 0.0))
        self.additive = bool(d.get("m_bIsAdditive", False))
        tracks = d.get("m_trackCompressionSettings") or []
        data = d.get("m_compressedPoseData") or b""
        words = np.frombuffer(bytes(data), np.uint16) if data else np.zeros(0, np.uint16)
        offsets = [int(o) for o in d.get("m_compressedPoseOffsets") or [0]]
        nb, nf = len(tracks), self.frames
        self.pos = np.zeros((nf, nb, 3))
        self.rot = np.zeros((nf, nb, 4))
        self.scale = np.ones((nf, nb))
        cursor = np.array([offsets[min(f, len(offsets) - 1)] for f in range(nf)], np.int64)
        for b, t in enumerate(tracks):
            rng = [t.get(k) or {} for k in ("m_translationRangeX", "m_translationRangeY", "m_translationRangeZ")]
            start = np.array([float(r.get("m_flRangeStart", 0.0)) for r in rng])
            length = np.array([float(r.get("m_flRangeLength", 0.0)) for r in rng])
            sr = t.get("m_scaleRange") or {}
            self.pos[:, b] = start
            self.scale[:, b] = float(sr.get("m_flRangeStart", 1.0))
            self.rot[:, b] = (list(t.get("m_constantRotation") or [0, 0, 0, 1]) + [0, 0, 0, 1])[:4]
            if not t.get("m_bIsRotationStatic", True):
                self.rot[:, b] = _decode_quats(words[cursor[:, None] + np.arange(3)])
                cursor += 3
            if not t.get("m_bIsTranslationStatic", True):
                self.pos[:, b] = _unorm(words[cursor[:, None] + np.arange(3)], start, length)
                cursor += 3
            if not t.get("m_bIsScaleStatic", True):
                self.scale[:, b] = _unorm(words[cursor], float(sr.get("m_flRangeStart", 1.0)),
                                          float(sr.get("m_flRangeLength", 0.0)))
                cursor += 1
        self.secondary = [Clip(s, name) for s in d.get("m_secondaryAnimations") or []]
        self.events = []
        for e in d.get("m_events") or []:
            if e.get("_class") == "CNmSoundEvent":
                t = (e.get("m_flStartTime") or {}).get("m_flValue", 0.0)
                self.events.append((float(t) * self.duration, e.get("m_name", "")))
        # everything that happens: (seconds, "sound", name) and (seconds, "effect", file, setup of its points, attachment, tags)
        self.cues = [(t, "sound", str(n)) for t, n in self.events if n]
        for e in d.get("m_events") or []:
            if e.get("_class") == "CNmParticleEvent" and str(e.get("m_type")).startswith("Create"):
                t = float((e.get("m_flStartTime") or {}).get("m_flValue", 0.0)) * self.duration
                fx = str(e.get("m_hParticleSystem") or "").split(":", 1)[-1].strip('"')
                if fx:
                    setup = str(e.get("m_config") or "") if e.get("m_type") == "Create_CFG" else ""
                    self.cues.append((t, "effect", fx, setup, str(e.get("m_attachmentPoint0") or ""), str(e.get("m_tags") or "")))

    @property
    def fps(self):
        return (self.frames - 1) / self.duration if self.duration > 0 and self.frames > 1 else 30.0


def read_clip(game, path):
    raw = game.read(path if path.endswith("_c") else path + "_c")
    if raw is None:
        raise FileNotFoundError(path)
    name = path.rsplit("/", 1)[-1].split(".", 1)[0]
    return Clip(_data(raw), name)


def read_skeleton(game, path):
    raw = game.read(path if path.endswith("_c") else path + "_c")
    if raw is None:
        raise FileNotFoundError(path)
    return Skeleton(raw)


# ---------------------------------------------------------------------- which clips a weapon uses

def _graph_files(game):
    return cd.find_files(game, GRAPH_DIR + "/*.vnmgraph_c")


def _clips_of_graph(game, path, seen=None):
    """Clip paths a graph (variation) refers to, following the graphs it refers to."""
    seen = set() if seen is None else seen
    if path in seen:
        return []
    seen.add(path)
    raw = game.read(path)
    if raw is None:
        return []
    out = []
    for r in external_refs(raw):
        if r.endswith(".vnmclip"):
            out.append(r)
        elif r.endswith(".vnmgraph"):
            out += [c for c in _clips_of_graph(game, r + "_c", seen) if c not in out]
    return out


_CLIPS_CACHE = {}
_GRAPH_CACHE = {}       # (vpk, graph) -> clips it refers to
_OWNER_CACHE = {}       # (vpk, clip) -> the weapon skeleton it animates
_SKELETON_ALIAS = {"galilar": "galil"}
WEAPON_SKELETONS = "animation/skeletons/weapons/"


def skeleton_name(folder):
    """Weapon skeleton name for a model folder ("knife/knife_karambit" -> "knife_karambit")."""
    tail = folder.rsplit("/", 1)[-1]
    return _SKELETON_ALIAS.get(tail, tail)


def _weapon_skeleton_of(game, clip):
    raw = game.read(clip + "_c")
    if raw is None:
        return None
    for r in external_refs(raw):
        if r.startswith(WEAPON_SKELETONS):
            return r[len(WEAPON_SKELETONS):].split(".", 1)[0]
    return ""


def weapon_clips(game, skeleton):
    """Clip paths for a weapon skeleton (e.g. "ak47"): the graphs whose clips animate it, without clips made for
    another weapon. Found by the skeleton the clips refer to, so variation names (glock, m4a1s, navajo) need no
    table."""
    key = (getattr(game, "vpk_file", id(game)), skeleton)
    if key in _CLIPS_CACHE:
        return _CLIPS_CACHE[key]
    owner = {}
    out = []
    for g in _graph_files(game):
        base = g.rsplit("/", 1)[-1]
        if "+" not in base and base.split(".")[0] in ("viewmodel", "viewmodel_gun", "viewmodel_grenade",
                                                       "viewmodel_inspects", "viewmodel_knife"):
            continue                 # the shared parent graphs; their variations name the weapon
        gk = (key[0], g)
        if gk not in _GRAPH_CACHE:
            _GRAPH_CACHE[gk] = _clips_of_graph(game, g)
        clips = _GRAPH_CACHE[gk]
        for c in clips:
            if c not in owner:
                ck = (key[0], c)
                if ck not in _OWNER_CACHE:
                    _OWNER_CACHE[ck] = _weapon_skeleton_of(game, c)
                owner[c] = _OWNER_CACHE[ck]
        if any(owner[c] == skeleton for c in clips):
            out += [c for c in clips if owner[c] in (skeleton, "") and c not in out]
    if skeleton in ("c4", "healthshot"):
        # most of theirs are only in the shared graph
        for c in _clips_of_graph(game, GRAPH_DIR + "/viewmodel.vnmgraph_c"):
            ck = (key[0], c)
            if ck not in _OWNER_CACHE:
                _OWNER_CACHE[ck] = _weapon_skeleton_of(game, c)
            if _OWNER_CACHE[ck] == skeleton and c not in out:
                out.append(c)
        out.sort()
    _CLIPS_CACHE[key] = out
    return out


def nice_names(paths):
    """Action names: draw_ak -> Draw, lookat01_ak -> Inspect 1, reload_silent_rifle -> Reload Silent. Names
    that would repeat keep the file name."""
    def one(p):
        n = p.rsplit("/", 1)[-1].split(".", 1)[0]
        n = re.sub(r"_[a-z0-9]+$", "", n) if "_" in n else n
        n = re.sub(r"^lookat0?(\d+)", r"inspect \1", n)
        n = re.sub(r"([a-z])(\d+)$", r"\1 \2", n).replace("pullpin", "pull pin").replace("throwcharge", "throw charge")
        return n.replace("_", " ").strip().title()
    names = [one(p) for p in paths]
    return [n if names.count(n) == 1 else p.rsplit("/", 1)[-1].split(".", 1)[0] for n, p in zip(names, paths)]
