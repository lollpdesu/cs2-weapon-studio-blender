"""The chickens of the game: the three colours that walk around on some maps, the breeds one can raise (Catalana, Silkie,
Polish), chicks, eggs and their feed. What there is of them, how the game builds each one from its number, and their
animations. (The program's Pets.cs and PetRig.cs do the same; pet.py brings them into Blender.)"""

import re
import struct
import threading

import numpy as np

from . import cs2data as cd
from . import grip as gr
from . import meshdata as md
from . import vmclip as vc

KEY = "pet:"                                # an item's key in the lists: "pet:silkie:3"
SHELF = "chickens"
EGG, CHICK, PULLET, HEN = 0, 1, 2, 3        # the game's life stages
SIZES = (1.0, 0.25, 0.6, 1.0)               # how large each is; all animations are made for a hen (client.dll)
FIRST, EGG_ITEM, FEED_ITEM = 200000, 4948, 4949         # our numbers for them; the egg and the feed are items of the game
BREEDS = (("map", "Map Chickens"), ("catalana", "Catalana"), ("silkie", "Silkie"), ("polish", "Polish"), ("young", "Eggs and Chicks"))
MODELS = {
    "map": "models/chicken/chicken.vmdl", "catalana": "models/chicken/chicken.vmdl", "silkie": "models/chicken/chicken_silkie.vmdl", "polish": "models/chicken/chicken_polish.vmdl",
    "chick": "models/chicken/chick.vmdl", "egg": "models/chicken/egg_pristine.vmdl", "hatch": "models/chicken/chick.vmdl", "feed": "models/chicken_feed/chicken_feed_bag.vmdl",
}
SHELL = "models/chicken/chicknegg.vmdl"
FEED_MESHES = {1: "chick_feed_bag", 2: "poult_feed_bag", 3: "chicken_feed_bag"}
# what a chicken can wear in the game's photo booth, in its order (pet_photo_tag.vts); how large it is on a bird of each
# age, on top of the bird's own size (popup_pet_photobooth.vts)
HATS = (("helmet", "Helmet"), ("armor_helmet", "Armor Helmet"), ("alien", "Alien"), ("banana", "Banana"), ("glasses", "Glasses"), ("nose_glasses", "Nose Glasses"), ("party", "Party Hat"),
        ("sprout", "Sprout"), ("top_hat", "Top Hat"), ("wizard_hat", "Wizard Hat"))
HAT_SIZES = (1.0, 1.0, 0.43, 0.55)
HENS, EGGS = "animation/skeletons/characters/chicken/chicken.vnmskel", "animation/skeletons/egg/pristine_egg_world.vnmskel"
HANDS = "animation/skeletons/characters/worldmodel.vnmskel"         # what the agent's side of their clips is made for
_CHICKEN = "animation/anims/chicken/"
# The number with which each looks most like it was painted (the program's --pet-looks finds them); with others the game
# shifts the colours, so that a pink one can be blue.
OWN_LOOKS = {
    "catalana:4": 712, "catalana:5": 683, "catalana:6": 496, "catalana:7": 490, "catalana:8": 184, "catalana:9": 434, "catalana:10": 160, "catalana:11": 184, "catalana:12": 836, "catalana:13": 836,
    "chick:0": 931, "egg:0": 104, "hatch:0": 931, "map:1": 434, "map:2": 771, "map:3": 431,
    "polish:1": 287, "polish:2": 176, "polish:3": 426, "polish:4": 103, "polish:5": 440, "polish:6": 67, "polish:7": 839, "polish:8": 708, "polish:9": 103, "polish:10": 363, "polish:11": 718, "polish:12": 206,
    "silkie:1": 403, "silkie:2": 842, "silkie:3": 1000, "silkie:4": 591, "silkie:5": 82, "silkie:6": 631, "silkie:7": 743, "silkie:8": 753, "silkie:9": 303,
}
# colours whose file name reads badly
_COLOURS = {
    "black_white_head": "Black with White Head", "yellow_and_red": "Yellow and Red", "light_blue_and_red": "Light Blue and Red", "black_with_red_head": "Black with Red Head",
    "blue_and_light_orange": "Blue and Light Orange", "orange_blue_neck": "Orange with Blue Neck", "yellow_red_gradient": "Yellow to Red", "blue_with_red_beard": "Blue with Red Beard",
    "aqua_with_yellow": "Aqua with Yellow", "black_with_white_head": "Black with White Head", "white_with_black_wing_tips": "White with Black Wing Tips",
    "brown_with_black_wing_tips": "Brown with Black Wing Tips", "white_black_head_color": "White with Black Head", "green_with_red_head": "Green with Red Head",
    "blue_yellow": "Blue and Yellow", "orange_white_blue": "Orange, White and Blue", "orange_with_black_stripes": "Orange with Black Stripes",
}


def is_pet(key):
    return (key or "").startswith(KEY)


def breed_of(key):
    return key.split(":")[1] if key.count(":") == 2 else ""


def look_of(key):
    n = key.rsplit(":", 1)[-1]
    return int(n) if n.isdigit() else 0


def grows(key):
    """It is there as a young and as a grown-up chicken."""
    return breed_of(key) in ("map", "catalana", "silkie", "polish")


def is_held(key):
    """An agent can have it in the hands."""
    return grows(key) or breed_of(key) in ("chick", "egg")


def moves(key):
    return is_pet(key) and breed_of(key) != "feed"


def stage_of(key, young=False):
    return (PULLET if young else HEN) if grows(key) else EGG if breed_of(key) == "egg" else CHICK


def wears(key):
    return grows(key) or breed_of(key) == "chick"


def hat_named(name):
    """One of the hats by its key, or "" for anything else."""
    return name if isinstance(name, str) and name in dict(HATS) else ""


def hat_model(hat):
    return "models/photobooth/silly_hats/%s.vmdl" % hat


def hat_place(hat):
    return "eyewear_attach" if "glasses" in hat else "head_attach"


def own_look(key):
    return OWN_LOOKS.get(key[len(KEY):], 0)


def shelf_of(key):
    return "%s/%s" % (SHELF, breed_of(key) if grows(key) else "young")


def icon_of(key):
    """The game only has pictures of the feed: the others are the add-on's own."""
    if breed_of(key) == "feed":
        return "panorama/images/econ/pets/chicken_feed_bag_%d_png.vtex_c" % look_of(key)
    return "previews/pet_%s_%d|" % (breed_of(key), look_of(key))


def _colour(material):
    s = re.sub(r"^chicken_(catalana?|silkie|polish)_", "", material.rsplit("/", 1)[-1].rsplit(".", 1)[0])
    return _COLOURS.get(s) or " ".join(w.capitalize() for w in s.split("_"))


def _path(v):
    return str(v).split(":", 1)[-1].strip('"').replace("\\", "/")


def _data(raw):
    return vc._data(raw)


def looks(game, model):
    """[(name, [materials])]: the material groups of a model, the default one first."""
    raw = game.read(model + "_c")
    if raw is None:
        return []
    return [(str(g["m_name"]), [_path(m) for m in g["m_materials"]]) for g in _data(raw).get("m_materialGroups") or []]


def read(game):
    """{item number: {"key", "name", "label", "model"}} of everything there is, in the order of the list. A chicken of a map
    only gets the first three colours of its model, a raised Catalana only the others."""
    if game.read(MODELS["silkie"] + "_c") is None:          # a game from before the chickens
        return {}
    out = {}

    def add(did, key, name, label):
        out[str(did)] = {"key": key, "name": name, "label": label, "model": MODELS[breed_of(key)]}
    groups = {}
    for b, (breed, title) in enumerate(BREEDS[:4]):
        if MODELS[breed] not in groups:
            groups[MODELS[breed]] = looks(game, MODELS[breed])
        for group, materials in groups[MODELS[breed]]:
            if not group.isdigit() or not materials or breed == "map" and int(group) > 3 or breed == "catalana" and int(group) <= 3:
                continue
            colour = _colour(materials[0])
            add(FIRST + b * 100 + int(group), "%s%s:%s" % (KEY, breed, group), "%s (%s)" % ("Map Chicken" if breed == "map" else title, colour), colour)
    add(EGG_ITEM, KEY + "egg:0", "Chicken Egg", "Egg")
    add(FIRST + 401, KEY + "hatch:0", "Hatching Egg", "Egg and chick")
    add(FIRST + 400, KEY + "chick:0", "Chick", "Baby chicken")
    if game.read(MODELS["feed"] + "_c") is not None:
        for n, who in ((1, "Chicks"), (2, "Pullets"), (3, "Hens")):
            add(FEED_ITEM if n == 1 else FIRST + 400 + n, "%sfeed:%d" % (KEY, n), "Chicken Feed (for %s)" % who, "For " + who.lower())
    return out


# ---------------------------------------------------------------------- the number

class _Stream:
    """The engine's CUniformRandomStream, as the pattern of a skin uses it."""

    def __init__(self, seed):
        from .composite import UniformRandomStream
        self._s = UniformRandomStream(int(seed))

    def __call__(self, lo, hi):
        return self._s.random_float(lo, hi)


_poses = {"of": None, "poses": {}}
_lock = threading.Lock()


def _on(a, b):
    """b put on a, each (position, rotation, scale): in a's space."""
    return a[0] + a[2] * _turn(a[1], b[0]), gr.unit(gr.times(a[1], b[1])), a[2] * b[2]


def _turn(q, v):
    """Vectors turned by quaternions (x y z w)."""
    u, w = q[..., :3], q[..., 3:]
    t = 2 * np.cross(u, v)
    return v + w * t + np.cross(u, t)


def build_poses(game):
    """{name: {bone: (position, rotation, scale)}}: the least and the most of every trait, only the bones that differ."""
    with _lock:
        if _poses["of"] is not game:
            out = {}
            for name, bones, pos, rot, scale, _fps in old_animations(game.read("models/chicken/chicken_animset.vmdl_c")):
                q = np.where(rot[0][:, 3:] < 0, -rot[0], rot[0])
                far = (np.linalg.norm(pos[0], axis=1) > 0.0008) | (np.abs(scale[0] - 1) > 0.0008) | (q[:, 3] < 0.999999)
                out[name] = {bones[i]: (pos[0][i], q[i], float(scale[0][i])) for i in np.flatnonzero(far)}
            _poses.update(of=game, poses=out)
        return _poses["poses"]


class Shape:
    """What the number of a chicken decides: values for its material ({"$ChickenHue": 0.3}), and what is put on its bones
    whatever they do in a clip ({bone: (position, rotation, scale)})."""

    def __init__(self, game, info, stage, seed):
        self.stage, self.size = stage, SIZES[stage]
        about = info.get("chicken_metadata") or {}
        roll = _Stream(seed)
        values = [roll(0.0, 1.0) for _i in range(10)]
        self.attributes = {str(p["name"]): values[min(max(int(p.get("value", 0)), 0), 9)] for p in about.get("matparams") or []}
        self.bones = {}
        poses = about.get("procedural_geometry_poses")
        if not poses or stage not in (PULLET, HEN):
            return
        roll = _Stream(seed)                # the game begins anew for the build
        amount = {c["name"]: 0.5 for c in poses["characteristics"]}
        for t in poses["presets"]["adolescent" if stage == PULLET else "adult"]:
            v = roll(float(t["min"]), float(t["max"]))
            if t["name"] == "comb":         # its two halves differ a little
                amount["comb_front"] = min(max(roll(0.8, 1.2) * v, 0.0), 1.0)
                amount["comb_back"] = min(max(roll(0.8, 1.2) * v, 0.0), 1.0)
            else:
                amount[t["name"]] = v
        most = build_poses(game)
        for c in poses["characteristics"]:
            v = amount[c["name"]]
            weight = 2 * (v - 0.5) if v > 0.5 else 1 - 2 * v
            for bone, (p, q, s) in most.get(c["sequence_max" if v > 0.5 else "sequence_min"], {}).items():
                one = np.array([0.0, 0.0, 0.0, 1.0])
                part = (p * weight, gr.unit(one + (q - one) * weight), 1 + (s - 1) * weight)
                self.bones[bone] = _on(self.bones[bone], part) if bone in self.bones else part


# ---------------------------------------------------------------------- animations in a model's own file

def _halves(r, n):
    return np.frombuffer(r, np.float16, n * 3).reshape(n, 3).astype(np.float64)


def _quats(r):
    """48 bit quaternions, as the animations before the clips have them."""
    b = np.frombuffer(r, np.uint8).reshape(-1, 6).astype(np.int64)
    c = np.sin(np.pi / 4) / 16384.0
    v = np.stack([b[:, k] + ((b[:, k + 1] & 63) << 8) - np.where(b[:, k + 1] & 64, 0, 16384) for k in (0, 2, 4)], 1) * c
    w = np.sqrt(np.maximum(0.0, 1 - (v ** 2).sum(1)))
    w = np.where(b[:, 5] & 128, -w, w)
    x, y, z = v.T
    s1, s2 = (b[:, 1] & 128) != 0, (b[:, 3] & 128) != 0
    out = np.stack([x, y, z, w], 1)
    out[~s1 & s2] = np.stack([w, x, y, z], 1)[~s1 & s2]
    out[s1 & ~s2] = np.stack([z, w, x, y], 1)[s1 & ~s2]
    out[s1 & s2] = np.stack([y, z, w, x], 1)[s1 & s2]
    return out


def old_animations(raw, wanted=None):
    """[(name, bones, positions (F, B, 3), rotations (F, B, 4) x y z w, scales (F, B), pictures a second)]."""
    blocks = {b[0]: b for b in cd.resource_block_list(raw)}
    anim, group = md._kv(raw, blocks["ANIM"]), md._kv(raw, blocks["AGRP"])
    key = group["m_decodeKey"]
    bones = [str(b["m_name"]) for b in key["m_boneArray"]]
    rest = [np.array([b["m_pos"] for b in key["m_boneArray"]], np.float64), np.array([b["m_quat"] for b in key["m_boneArray"]], np.float64), np.ones(len(bones))]
    channels = [(str(c["m_szVariableName"]), int(c["m_nElementIndexArray"][0]) if len(c["m_nElementIndexArray"]) else 0) for c in key["m_dataChannelArray"]]
    kinds = [str(d["m_szName"]) for d in anim["m_decoderArray"]]
    out = []
    for a in anim["m_animArray"]:
        name = str(a["m_name"])
        if wanted is not None and name not in wanted:
            continue
        n = max(1, int(a["m_pData"]["m_nFrames"]))
        pos, rot, scale = (np.repeat(r[None], n, 0) for r in rest)
        for block in a["m_pData"]["m_frameblockArray"]:
            lo, hi = int(block["m_nStartFrame"]), min(int(block["m_nEndFrame"]), n - 1)
            for i in block["m_segmentIndexArray"]:
                seg = anim["m_segmentArray"][int(i)]
                r = bytes(seg["m_container"])
                kind, _card, count, _all = struct.unpack("<4H", r[:8])
                what, first = channels[int(seg["m_nLocalChannel"])]
                at = np.frombuffer(r, np.uint16, count, 8).astype(int) - first
                r, kind, frames = r[8 + 2 * count:], kinds[kind], np.arange(lo, hi + 1)
                into = {"Position": pos, "Angle": rot, "Scale": scale}.get(what)
                if into is None or count == 0:
                    continue
                if kind == "CCompressedStaticVector3":
                    v = np.repeat(_halves(r, count)[None], len(frames), 0)
                elif kind == "CCompressedStaticFullVector3":
                    v = np.repeat(np.frombuffer(r, np.float32, count * 3).reshape(1, count, 3), len(frames), 0)
                elif kind == "CCompressedStaticFloat":
                    v = np.repeat(np.frombuffer(r, np.float32, count)[None], len(frames), 0)
                elif kind == "CCompressedStaticQuaternion":
                    v = np.repeat(_quats(r[:count * 6])[None], len(frames), 0)
                else:
                    have = {"CCompressedAnimVector3": lambda: np.frombuffer(r, np.float16, len(r) // (6 * count) * 3 * count).reshape(-1, count, 3),
                            "CCompressedFullVector3": lambda: np.frombuffer(r, np.float32, len(r) // (12 * count) * 3 * count).reshape(-1, count, 3),
                            "CCompressedFullFloat": lambda: np.frombuffer(r, np.float32, len(r) // (4 * count) * count).reshape(-1, count),
                            "CCompressedAnimQuaternion": lambda: _quats(r[:len(r) // (6 * count) * 6 * count]).reshape(-1, count, 4),
                            "CCompressedFullQuaternion": lambda: np.frombuffer(r, np.float32, len(r) // (16 * count) * 4 * count).reshape(-1, count, 4),
                            "CCompressedDeltaVector3": lambda: np.frombuffer(r, np.float32, count * 3).reshape(1, count, 3)
                            + np.frombuffer(r, np.float16, (len(r) - 12 * count) // (6 * count) * 3 * count, 12 * count).reshape(-1, count, 3)}[kind]()
                    v = have[np.minimum(np.arange(len(frames)), len(have) - 1)]
                into[np.ix_(frames, at)] = v
        out.append((name, bones, pos, rot, scale, float(a["fps"])))
    return out


# ---------------------------------------------------------------------- clips

GROUPS = ("Standing", "Moving", "Water", "Turning", "Startled", "Sitting and Sleeping", "Tricks", "Feeding", "Growing Up", "Hatching", "Photo Poses", "Egg")
_KNOWN = {
    "idle01": ("Standing", "Idle 1", "idle"), "idle02": ("Standing", "Idle 2", "idle"), "idle03": ("Standing", "Idle 3", "idle"), "idle03alt": ("Standing", "Idle 3, long", "idle"),
    "idle04": ("Standing", "Idle 4", "idle"), "idle05": ("Standing", "Idle 5", "idle"), "idle06": ("Standing", "Idle 6", "idle"), "idle07": ("Standing", "Idle 7", "idle"),
    "start_walk": ("Moving", "Start Walking", ""), "walk": ("Moving", "Walk", ""), "run": ("Moving", "Run", "panic"), "runflap": ("Moving", "Run and Flap", "panic"), "hop": ("Moving", "Hop", ""),
    "fall_flap": ("Moving", "Fall", "fly"), "land": ("Moving", "Land", ""),
    "idle01_water": ("Water", "Float", "idle"), "walk_swim": ("Water", "Swim", ""), "run_swim": ("Water", "Swim Fast", "panic"), "land_water": ("Water", "Land in Water", ""),
    "squat_start": ("Sitting and Sleeping", "Sit Down", ""), "squat_stand": ("Sitting and Sleeping", "Stand Up", ""),
    "feed01": ("Feeding", "Eat", ""), "feed01_loop": ("Feeding", "Eat, loop", ""), "feed02": ("Feeding", "Eat", ""), "feed02_loop": ("Feeding", "Eat, loop", ""),
    "feed_to_sad01": ("Feeding", "No Food", ""), "feed_to_sad01_loop": ("Feeding", "No Food, loop", ""), "feed_to_sad02": ("Feeding", "No Food", ""), "feed_to_sad02_loop": ("Feeding", "No Food, loop", ""),
    "reveal": ("Growing Up", "Now a Pullet", ""), "reveal_loop": ("Growing Up", "Now a Pullet, loop", ""), "reveal02": ("Growing Up", "Now a Hen", ""), "reveal02_loop": ("Growing Up", "Now a Hen, loop", ""),
    "retirement01": ("Growing Up", "Fly Away", ""), "retirement02": ("Growing Up", "Walk Away", ""), "retirement02_baby": ("Growing Up", "Walk Away", ""),
    "egg_hatch01": ("Hatching", "Hatch 1, short", ""), "egg_hatch01alt": ("Hatching", "Hatch 1", ""), "egg_hatch01alt_loop": ("Hatching", "Hatch 1, after", ""),
    "egg_hatch02": ("Hatching", "Hatch 2", ""), "egg_hatch02_loop": ("Hatching", "Hatch 2, after", ""),
}
# the tricks by their number: Fly, Sit, Dance, Wag, Jump and Kick are the photo booth's names (its variations count from 0),
# the others are ours
_TRICKS = ("", "Walk in a Circle", "Fly", "Sit", "Play Dead", "Fly a Loop", "Dance", "Fly in Circles",
           "Spin Around", "Hop Side to Side", "Wag", "Walk Over and Look", "Jump", "Kick")
# what the game's photo booth calls its poses
_POSES = ("Solo", "Shoulder", "Take the Knee", "Hawk", "Gaze", "Big Hug", "Overhead", "Head", "Bird in Hand", "Finger", "Protect")
# the sound the game's code plays with the clips that have none of their own
_SOUNDS = {("idle", CHICK): "Chicken.Idle.Chick", ("idle", PULLET): "Chicken.Idle.Pullet", ("idle", HEN): "Chicken.Idle", ("panic", CHICK): "Chicken.Panic.Chick"}


def sound_of(kind, stage):
    return {"panic": "Chicken.Panic", "fly": "Chicken.FlapWings"}.get(kind, "") if (kind, stage) not in _SOUNDS else _SOUNDS[kind, stage]


def skeleton_of(key):
    return EGGS if breed_of(key) == "egg" else HENS


def _about(file):
    n = re.sub("^(chick_|chickbaby_)", "", file)
    if n in _KNOWN:
        return _KNOWN[n]
    if re.fullmatch(r"\d+[lr]*", n):
        return "Turning", "On the Spot" if n == "0lr" else "%s\u00b0 %s" % (re.sub("[lr]+$", "", n), "Right" if n.endswith("r") else "Left"), ""
    m = re.fullmatch(r"([a-z_]+?)_?(\d+)([lr]*)", n)
    word, number = (m.group(1), int(m.group(2))) if m else (n, 0)
    return {
        "react": ("Startled", "Panic %d" % number, "panic"), "scared": ("Startled", "Jump up %d" % number, "panic"), "sleep_flinch": ("Sitting and Sleeping", "Twitch %d" % number, ""),
        "squat_loop": ("Sitting and Sleeping", "Sit %d" % number, "idle"), "sleep_loop": ("Sitting and Sleeping", "Sleep", ""), "shoulder": ("Sitting and Sleeping", "On a Shoulder %d" % number, ""),
        "trick": ("Tricks", _TRICKS[number] if 0 < number < len(_TRICKS) else "Trick %d" % number, ""), "snapshots": ("Photo Poses", _POSES[number] if number < len(_POSES) else "Pose %d" % number, ""),
    }.get(word) or ("Standing", n.replace("_", " ").title(), "")


def _natural(name):
    return re.sub(r"\d+", lambda m: m.group().zfill(4), name)


def _names(game, folder):
    """The clips of a folder without their ending, sorted."""
    end = ".vnmclip_c"
    return sorted(p.rsplit("/", 1)[-1][:-len(end)] for p in cd.find_files(game, folder + "/*" + end))


def alone(game, key, stage):
    """[(group, name, path)]: the clips of one by itself. A path can have more than one part, with "|" between them: "shell="
    the animation of the egg's shell, "pet=" the chicken's clip beside the agent's, "say=" the sound of a clip that has none."""
    out, breed = [], breed_of(key)
    if breed == "feed":
        return out
    if breed == "egg":
        for n in _names(game, "animation/anims/egg"):
            m = re.search(r"(idle_phase|reaction)0?(\d+)(_still)?$", n)
            if m:
                out.append(("Egg", ("Reaction " if m.group(1) == "reaction" else "Idle ") + m.group(2) + (", still" if m.group(3) else ""), "animation/anims/egg/%s.vnmclip" % n))
        return sorted(out, key=lambda c: c[1])
    young = set(_names(game, _CHICKEN + "snapshot"))
    for folder in ("world", "ui", "snapshot"):
        for n in _names(game, _CHICKEN + folder):
            if "_char" in n:                    # the agent's half of a photo pose
                continue
            baby, hatches = n.startswith("chickbaby_") or n.endswith("_baby"), "_egg_hatch" in n
            if hatches != (breed == "hatch"):
                continue
            if hatches:
                if n.endswith("hatch01"):       # an older one the shell doesn't fit
                    continue
                # the shell has two animations of its own; behind them its pieces stay where they fell
                shell = ("chicknegg_hatch02" if "hatch02" in n else "chicknegg_hatch01") + ("+end" if n.endswith("_loop") else "")
                out.append(("Hatching", _about(n)[1], "%s%s/%s.vnmclip|shell=%s" % (_CHICKEN, folder, n, shell)))
                continue
            if folder != "snapshot" and baby != (stage == CHICK) and (baby or n in ("chick_feed01", "chick_feed01_loop", "chick_feed_to_sad01", "chick_feed_to_sad01_loop", "chick_retirement02")):
                continue
            if "reveal" in n and stage != (HEN if "reveal02" in n else PULLET):        # growing up: into what it is
                continue
            file = n
            if folder == "snapshot":
                if n.endswith("_adolescent") or baby != (stage == CHICK):
                    continue
                if stage == PULLET and n + "_adolescent" in young:
                    file = n + "_adolescent"
            # two pictures to add to another clip; the finished version is the one to look at
            if "+" in n:
                if "non_additive" not in n:
                    continue
            elif "sleep_flinch" in n:
                continue
            base = n.split(".")[0]
            group, name, say = _about(base if "retirement" in n else re.sub("_baby$", "", base))
            path = "%s%s/%s.vnmclip" % (_CHICKEN, folder, file)
            sound = sound_of(say, stage) if say else ""
            out.append((group, name, path + ("|say=" + sound if sound else "")))
    return sorted(out, key=lambda c: (GROUPS.index(c[0]), _natural(c[1])))


def held(game, key, stage, world):
    """The same in an agent's hands: as the player sees it, or (world) the poses of the photo booth."""
    out, egg = [], breed_of(key) == "egg"

    def there(path):
        return game.read(path + ".vnmclip_c") is not None
    if not world:
        folder, stem = ("egg", "egg") if egg else ("chicken", "chickbaby" if stage == CHICK else "chick")
        at = "animation/anims/viewmodel/%s/%s_" % (folder, stem)
        for file, name in (("idle01", "Inspect 1"), ("idle02", "Inspect 2"), ("draw", "Draw")):
            if there(at + "arms_" + file) and there(at + file):
                out.append(("Hands", name, "%sarms_%s.vnmclip|pet=%s%s.vnmclip" % (at, file, at, file)))
        return out
    if egg:
        return out
    at = _CHICKEN + "snapshot/chick_snapshots_"
    for i in range(1, 11):
        baby = i >= 8                           # three poses are for a chick, the others for the bigger ones
        if baby != (stage == CHICK):
            continue
        own = "%s%02d" % (at, i)
        end = "_baby" if baby else "_adolescent" if stage == PULLET and there(own + "_adolescent") else ""
        agent = "%schar%02d" % (at, i)
        agent += end if there(agent + end) else ""
        if there(agent) and there(own + end):
            out.append(("Photo Poses", _POSES[i], "%s.vnmclip|pet=%s%s.vnmclip" % (agent, own, end)))
    return out


def is_clip(path):
    """Is this one of theirs?"""
    return "/chicken/" in path or "/anims/egg/" in path or "/viewmodel/egg/" in path


# ---------------------------------------------------------------------- posing

LEGS = tuple(("leg_0_" + s, "leg_1_" + s, "leg_2_" + s, "foot_" + s, "ankle_%s_IKTARGET" % s) for s in "LR")


def _unit(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-12)


def _between(a, b):
    """The shortest turn from the directions a to b, as quaternions."""
    a, b = _unit(a), _unit(b)
    q = np.concatenate([np.cross(a, b), 1 + np.sum(a * b, -1, keepdims=True)], -1)
    return gr.unit(q)


def _back(q):
    return q * np.array([-1.0, -1.0, -1.0, 1.0])


def pose(bones, parents, pos, rot, scale, shape, body=None):
    """Puts the build on a clip, and in somebody's hands (body: the bone its size is put on) the size. pos, rot, scale: (F, B, ..) in the
    parent's space, changed in place. The feet stay where the clip has them: other legs, or a smaller body, would leave them in the
    air or in the floor."""
    at = {n: i for i, n in enumerate(bones)}
    for bone, way in shape.bones.items():
        if bone in at:
            i = at[bone]
            pos[:, i], rot[:, i], scale[:, i] = pos[:, i] + scale[:, i, None] * _turn(rot[:, i], way[0][None]), gr.unit(gr.times(rot[:, i], way[1][None])), scale[:, i] * way[2]
    if body in at and shape.size != 1:
        scale[:, at[body]] *= shape.size
    if shape.stage not in (PULLET, HEN) or any(n not in at for leg in LEGS for n in leg):
        return                                  # a chick keeps its legs as they are in the clip
    # where every bone is: position, turn, size
    P, Q, S = np.empty_like(pos), np.empty_like(rot), np.empty_like(scale)

    def place(i):
        p = parents[i]
        if p < 0:
            P[:, i], Q[:, i], S[:, i] = pos[:, i], rot[:, i], scale[:, i]
        else:
            P[:, i], Q[:, i], S[:, i] = P[:, p] + S[:, p, None] * _turn(Q[:, p], pos[:, i]), gr.unit(gr.times(Q[:, p], rot[:, i])), S[:, p] * scale[:, i]
    for i in range(len(bones)):
        place(i)
    for leg in LEGS:
        hip, knee, ankle, foot, target = (at[n] for n in leg)
        h, k, a, f, to = P[:, hip], P[:, knee], P[:, ankle], P[:, foot], P[:, target]
        want = a + (to - f)
        upper, lower, last = (np.linalg.norm(x, axis=1, keepdims=True) for x in (k - h, a - k, f - a))
        far = np.maximum(np.linalg.norm(want - h, axis=1, keepdims=True), 1e-6)
        way = (want - h) / far
        d = np.clip(far, np.abs(upper - lower) * 1.001, (upper + lower) * 0.9995)
        bend = k - h - way * np.sum((k - h) * way, 1, keepdims=True)
        flat = np.linalg.norm(bend, axis=1, keepdims=True) < 1e-4
        bend = _unit(np.where(flat, np.cross(way, [0.0, 1.0, 0.0]), bend))
        along = (upper ** 2 - lower ** 2 + d ** 2) / (2 * d)
        knee2 = h + way * along + bend * np.sqrt(np.maximum(0.0, upper ** 2 - along ** 2))
        ankle2 = h + way * d
        foot2 = ankle2 + _unit(to - ankle2) * last
        stays = Q[:, foot].copy()
        for bone, was, now in ((hip, k - h, knee2 - h), (knee, a - k, ankle2 - knee2), (ankle, f - a, foot2 - ankle2)):
            Q[:, bone] = gr.unit(gr.times(_between(was, now), Q[:, bone]))
        Q[:, foot] = stays
        for bone in (hip, knee, ankle, foot):
            rot[:, bone] = gr.unit(gr.times(_back(Q[:, parents[bone]]), Q[:, bone]))
