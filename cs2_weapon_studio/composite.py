"""CS2 weapon skins: evaluate a paint kit's composite material (.vcompmat) offline.

CS2 builds every skin texture at runtime. weapons/paints/**/<kit>.vcompmat lists input containers
(the weapon's material, its "composite_inputs" material, the paint material, loose variables such as
the wear and the pattern seed) and mutators that

  * roll the seed-dependent variables (pattern offset/rotation, wear and grunge placement) with the
    engine's uniform random stream, each between the variable's min and max,
  * fill the parameters of two compositing passes (csgo_customweapon: g_tColor and g_tMetalness),
  * copy a few values (normal map, pearlescence) onto the weapon material itself.

This module reproduces those steps and returns plain parameter dictionaries; skin.py turns them into
Blender nodes. Nothing here depends on bpy.
"""

import math

import numpy as np

from . import cs2data as cd
from .sourceio.file_utils import MemoryBuffer
from .sourceio.keyvalues3.binary_keyvalues import read_valve_keyvalue3


# ====================================================================== random stream

class UniformRandomStream:
    """The engine's CUniformRandomStream (Park-Miller with a Bays-Durham shuffle, "ran1")."""

    NTAB, IA, IM, IQ, IR = 32, 16807, 2147483647, 127773, 2836
    NDIV = 1 + (2147483647 - 1) // 32
    AM = 1.0 / 2147483647
    RNMX = 1.0 - 1.2e-7

    def __init__(self, seed=0):
        self.set_seed(seed)

    def set_seed(self, seed):
        seed = int(seed)
        self.idum = seed if seed < 0 else -seed
        self.iy = 0
        self.iv = [0] * self.NTAB

    def _step(self):
        k = self.idum // self.IQ
        self.idum = self.IA * (self.idum - k * self.IQ) - self.IR * k
        if self.idum < 0:
            self.idum += self.IM

    def next_int(self):
        if self.idum <= 0 or not self.iy:
            self.idum = 1 if -self.idum < 1 else -self.idum
            for j in range(self.NTAB + 7, -1, -1):
                self._step()
                if j < self.NTAB:
                    self.iv[j] = self.idum
            self.iy = self.iv[0]
        self._step()
        j = self.iy // self.NDIV
        if j >= self.NTAB or j < 0:
            j = (j % self.NTAB) & 0x7FFFFFFF
        self.iy = self.iv[j]
        self.iv[j] = self.idum
        return self.iy

    def random_float(self, lo, hi):
        f32 = np.float32
        fl = f32(self.AM * self.next_int())
        if fl > self.RNMX:
            fl = f32(self.RNMX)
        return float(fl * (f32(hi) - f32(lo)) + f32(lo))


# ====================================================================== reading

class Params(dict):
    """{name: value} whose names don't care about upper and lower case, like the engine's. The first spelling stays."""

    def __init__(self, src=()):
        super().__init__()
        self._low = {}
        self.update(src)

    def _key(self, k):
        return self._low.get(k.lower(), k)

    def __setitem__(self, k, v):
        super().__setitem__(self._low.setdefault(k.lower(), k), v)

    def __getitem__(self, k):
        return super().__getitem__(self._key(k))

    def __contains__(self, k):
        return super().__contains__(self._key(k))

    def get(self, k, default=None):
        return super().get(self._key(k), default)

    def update(self, src=()):
        for k, v in dict(src).items():
            self[k] = v


def _path(p):
    p = str(p or "")
    if p.startswith("resource_name:"):
        p = p[len("resource_name:"):]
    return p.strip('"').replace("\\", "/")


def read_kv3(game, path):
    """Plain dict of a compiled KV3 resource (vcompmat_c, vmat_c ...), or None if missing."""
    p = _path(path)
    raw = game.read(p if p.endswith("_c") else p + "_c")
    if raw is None:
        return None
    off, size = cd.resource_blocks(raw)["DATA"]
    return cd._plain(read_valve_keyvalue3(MemoryBuffer(raw[off:off + size])))


def material_params(game, path):
    """One flat {name: value} dict of a compiled material (ints incl. F_ combos, floats, vectors, textures)
    plus its string attributes under "__attrs__". None if the material is missing."""
    kv = read_kv3(game, path)
    if kv is None:
        return None
    out = {}
    for key, vkey in (("m_intParams", "m_nValue"), ("m_floatParams", "m_flValue"), ("m_vectorParams", "m_value"),
                      ("m_textureParams", "m_pValue")):
        for item in kv.get(key) or []:
            if isinstance(item, dict) and "m_name" in item:
                v = item.get(vkey)
                if key == "m_textureParams":
                    v = _path(v)
                elif key == "m_vectorParams":
                    v = [float(x) for x in (list(v) + [0, 0, 0, 0])[:4]]
                out[item["m_name"]] = v
    out["__attrs__"] = {a.get("m_name"): _path(a.get("m_value")) for a in kv.get("m_stringAttributes") or []
                        if isinstance(a, dict)}
    # the gloves' "left" / "seed_offset" are numbers
    for a in kv.get("m_intAttributes") or []:
        if isinstance(a, dict) and a.get("m_name"):
            out["__attrs__"].setdefault(a["m_name"], a.get("m_nValue"))
    out["__path__"] = _path(path)
    return out


# ---------------------------------------------------------------------- loose variables

class LooseVar:
    __slots__ = ("name", "type", "value", "mins", "maxs", "bounds", "expose")

    def __init__(self, d):
        self.name = d.get("m_strName", "")
        self.type = d.get("m_nVariableType", "")
        self.bounds = bool(d.get("m_bHasFloatBounds"))
        self.expose = bool(d.get("m_bExposeExternally"))
        t = self.type
        comps = "XYZW"
        if t.startswith("LOOSE_VARIABLE_TYPE_FLOAT"):
            self.value = [float(d.get("m_flValueFloat" + c, 0.0)) for c in comps]
            self.mins = [float(d.get("m_flValueFloat%s_Min" % c, 0.0)) for c in comps]
            self.maxs = [float(d.get("m_flValueFloat%s_Max" % c, 0.0)) for c in comps]
        else:
            self.mins = self.maxs = [0.0] * 4
            if t == "LOOSE_VARIABLE_TYPE_INTEGER1":
                self.value = int(d.get("m_nValueIntX", 0))
            elif t == "LOOSE_VARIABLE_TYPE_BOOLEAN":
                self.value = 1 if d.get("m_bValueBoolean") else 0
            elif t == "LOOSE_VARIABLE_TYPE_COLOR4":
                c = list(d.get("m_cValueColor4") or [255, 255, 255]) + [255, 255, 255, 255]
                self.value = [c[0] / 255.0, c[1] / 255.0, c[2] / 255.0, c[3] / 255.0]
            elif t == "LOOSE_VARIABLE_TYPE_RESOURCE_TEXTURE":
                self.value = _path(d.get("m_strTextureRuntimeResourcePath", ""))
            elif t == "LOOSE_VARIABLE_TYPE_RESOURCE_MATERIAL":
                self.value = _path(d.get("m_strResourceMaterial", "") or d.get("m_strMaterialPath", ""))
            else:
                self.value = None

    def param(self):
        """The value as a material parameter (float for FLOAT1, 4-list for FLOAT2..4)."""
        if self.type == "LOOSE_VARIABLE_TYPE_FLOAT1":
            return self.value[0]
        if isinstance(self.value, list):
            return list(self.value)
        return self.value


class Container:
    def __init__(self, d):
        self.alias = d.get("m_strAlias", "")
        self.source = d.get("m_nCompositeMaterialInputContainerSourceType", "")
        self.material = _path(d.get("m_strSpecificContainerMaterial", ""))
        self.attr = d.get("m_strAttrName", "")
        self.attr_var = d.get("m_strAttrNameForVar", "")     # VARIABLE_FROM_TARGET_ATTR (gloves: left, seed_offset)
        self.vars = Params()
        for v in d.get("m_vecLooseVariables") or []:
            lv = LooseVar(v)
            if lv.name:
                self.vars[lv.name] = lv

    def merge(self, other):
        """`other` (from the including file) overrides this container (from the include)."""
        if other.source:
            self.source = other.source
        if other.material:
            self.material = other.material
        if other.attr:
            self.attr = other.attr
        if other.attr_var:
            self.attr_var = other.attr_var
        self.vars.update(other.vars)


class CompositeMaterial:
    """A vcompmat with its includes merged in (the including file wins)."""

    def __init__(self):
        self.containers = {}
        self.mutators = []
        self.filters = []

    @classmethod
    def load(cls, game, path, _depth=0):
        kv = read_kv3(game, path)
        if kv is None:
            raise FileNotFoundError("composite material not found: %s" % path)
        cm = cls()
        procs = [p for pt in kv.get("m_Points") or [] for p in pt.get("m_vecCompositeMaterialAssemblyProcedures") or []]
        if not procs:
            raise ValueError("composite material has no procedure: %s" % path)
        proc = procs[0]
        if _depth < 8:
            for inc in proc.get("m_vecCompMatIncludes") or []:
                base = cls.load(game, _path(inc), _depth + 1)
                for alias, c in base.containers.items():
                    cm.containers[alias] = c
                cm.mutators += base.mutators
                cm.filters += base.filters
        for d in proc.get("m_vecCompositeInputContainers") or []:
            c = Container(d)
            if c.alias in cm.containers:
                cm.containers[c.alias].merge(c)
            else:
                cm.containers[c.alias] = c
        cm.mutators += list(proc.get("m_vecPropertyMutators") or [])
        cm.filters += list(proc.get("m_vecMatchFilters") or [])
        return cm

    def matches(self, target):
        """Is the finish meant for this weapon material (a material_params dict)? Many of the legacy SSG 08's finishes
        leave the scope's material out."""
        attrs, path = target.get("__attrs__") or {}, target.get("__path__") or ""
        for f in self.filters:
            kind, what = f.get("m_nCompositeMaterialMatchFilterType", ""), f.get("m_strMatchFilter", "")
            if kind == "MATCH_FILTER_MATERIAL_ATTRIBUTE_EXISTS":
                hit = what in attrs
            elif kind == "MATCH_FILTER_MATERIAL_ATTRIBUTE_EQUALS":
                hit = what in attrs and str(attrs[what]) == str(f.get("m_strMatchValue", ""))
            elif kind == "MATCH_FILTER_MATERIAL_NAME_SUBSTR":
                hit = what in path
            else:
                continue
            if hit != bool(f.get("m_bPassWhenTrue", True)):
                return False
        return True


# ====================================================================== evaluation

_SWIZZLE = {"x": 0, "y": 1, "z": 2, "w": 3, "r": 0, "g": 1, "b": 2, "a": 3}


def _truthy(v):
    if isinstance(v, str):
        return v.strip().lower() in ("1", "true", "yes")
    if isinstance(v, list):
        return bool(v and v[0])
    return bool(v)


class Evaluation:
    """Result of evaluating a skin: the two compositing passes and the weapon material overrides."""

    def __init__(self):
        self.passes = {}          # target param ("g_tColor", "g_tMetalness") -> {param: value}
        self.target = Params()    # values copied onto the weapon material (g_tNormal, g_flPearlescentScale ...)
        self.rolled = {}          # "container.var" -> rolled value (for display / debugging)

    @property
    def color(self):
        return self.passes.get("g_tColor", {})

    @property
    def metal(self):
        return self.passes.get("g_tMetalness", self.color)


class Evaluator:
    def __init__(self, game, compmat, target_vmat, seed=0, wear=0.0, seed_alt=None):
        self.game = game
        self.cm = compmat
        self.target = material_params(game, target_vmat) or {"__attrs__": {}}
        self.seed = int(seed)
        self.seed_alt = int(seed) + 1 if seed_alt is None else int(seed_alt)    # as the game does
        self.wear = float(wear)
        self.values = {}                      # alias -> {name: value}
        self.loose = {}                       # alias -> {name: LooseVar}
        for alias, c in self.cm.containers.items():
            self.values[alias] = Params(self._container_values(c))
        # what the target material's own attributes say (gloves: "left", "seed_offset")
        self.target_vars = {k: v for alias, c in self.cm.containers.items()
                            if c.source == "CONTAINER_SOURCE_TYPE_VARIABLE_FROM_TARGET_ATTR"
                            for k, v in self.values[alias].items()}

    def _container_values(self, c):
        s = c.source
        if s == "CONTAINER_SOURCE_TYPE_LOOSE_VARIABLES":
            self.loose[c.alias] = c.vars
            vals = {n: v.param() for n, v in c.vars.items()}
            if c.alias == "econ_instance":
                vals["g_nRandomSeed"] = self.seed
                vals["g_nRandomSeedAlt"] = self.seed_alt        # the right hand of gloves
                vals["g_flWearAmount"] = self.wear
            # a container naming a material (gloves' "paint") stands for that material's values
            res = c.vars.get("m_strResourceMaterial")
            if res is not None and res.value:
                mat = material_params(self.game, res.value) or {}
                vals.update({k: v for k, v in mat.items() if not k.startswith("__")})
            return vals
        if s == "CONTAINER_SOURCE_TYPE_VARIABLE_FROM_TARGET_ATTR":
            raw = self.target["__attrs__"].get(c.attr_var)
            try:
                val = float(raw) if raw not in (None, "") else None
            except (TypeError, ValueError):
                val = raw
            return {c.attr_var: val} if val is not None else {}
        if s in ("CONTAINER_SOURCE_TYPE_TARGET_MATERIAL", "CONTAINER_SOURCE_TYPE_TARGET_INSTANCE_MATERIAL"):
            return dict(self.target)
        if s == "CONTAINER_SOURCE_TYPE_MATERIAL_FROM_TARGET_ATTR":
            p = self.target["__attrs__"].get(c.attr)
            return (material_params(self.game, p) if isinstance(p, str) and p else None) or {}
        if s == "CONTAINER_SOURCE_TYPE_SPECIFIC_MATERIAL":
            return (material_params(self.game, c.material) if c.material else None) or {}
        return {}

    # -- conditions

    def _value(self, alias, name):
        return self.values.get(alias, {}).get(name)

    def _ok(self, conds):
        for c in conds or []:
            kind = c.get("m_nMutatorCondition", "")
            alias = c.get("m_strMutatorConditionContainerName", "")
            name = c.get("m_strMutatorConditionContainerVarName", "")
            want_true = c.get("m_bPassWhenTrue", True)
            v = self._value(alias, name)
            if kind == "COMP_MAT_MUTATOR_CONDITION_INPUT_CONTAINER_VALUE_EQUALS":
                want = c.get("m_strMutatorConditionContainerVarValue", "")
                if v is None:
                    # "instance_params.seed_offset" in glove finishes: the container has none, the hand's attribute counts
                    v = self.target_vars.get(name)
                if v is None:
                    res = False
                elif isinstance(v, (int, float)) and not isinstance(v, bool):
                    try:
                        res = float(v) == float(1 if want.lower() == "true" else 0 if want.lower() == "false" else want)
                    except ValueError:
                        res = False
                else:
                    res = str(v) == want or _truthy(v) == _truthy(want)
            elif kind == "COMP_MAT_MUTATOR_CONDITION_INPUT_CONTAINER_VALUE_EXISTS":
                res = v is not None
            else:
                res = True
            if bool(res) != bool(want_true):
                return False
        return True

    # -- mutators

    def run(self):
        ev = Evaluation()
        self._run_list(self.cm.mutators, ev, ev.target)
        ev.composite_inputs = self.values.get("composite_inputs", {})
        ev.values = self.values
        return ev

    def _run_list(self, mutators, ev, dest):
        for m in mutators:
            if not self._ok(m.get("m_vecConditions")):
                continue
            t = m.get("m_nMutatorCommandType", "")
            if t == "COMP_MAT_PROPERTY_MUTATOR_CONDITIONAL_MUTATORS":
                self._run_list(m.get("m_vecConditionalMutators") or [], ev, dest)
            elif t == "COMP_MAT_PROPERTY_MUTATOR_RANDOM_ROLL_INPUT_VARIABLES":
                self._roll(m, ev)
            elif t == "COMP_MAT_PROPERTY_MUTATOR_GENERATE_TEXTURE":
                params = Params({k: v for k, v in
                                 self.values.get(m.get("m_strGenerateTexture_InitialContainer", ""), {}).items()
                                 if not k.startswith("__")})
                self._run_list(m.get("m_vecTexGenInstructions") or [], ev, params)
                ev.passes[m.get("m_strGenerateTexture_TargetParam", "")] = params
            elif t == "COMP_MAT_PROPERTY_MUTATOR_COPY_MATCHING_KEYS":
                src = self.values.get(m.get("m_strCopyMatchingKeys_InputContainerSrc", ""), {})
                for k, v in src.items():
                    if k in dest and not k.startswith("__"):
                        dest[k] = v
            elif t == "COMP_MAT_PROPERTY_MUTATOR_COPY_PROPERTY":
                src = self.values.get(m.get("m_strCopyProperty_InputContainerSrc", ""), {})
                name = m.get("m_strCopyProperty_InputContainerProperty", "")
                if name in src:
                    dest[m.get("m_strCopyProperty_TargetProperty", "") or name] = src[name]
            elif t == "COMP_MAT_PROPERTY_MUTATOR_SET_VALUE":
                lv = LooseVar(m.get("m_nSetValue_Value") or {})
                if lv.name:
                    dest[lv.name] = lv.param()
            # INIT and anything else: nothing to do offline

    def _roll(self, m, ev):
        seed_ref = m.get("m_strRandomRollInputVars_SeedInputVar", "econ_instance.g_nRandomSeed")
        alias, _, name = seed_ref.partition(".")
        seed = self._value(alias, name)
        rng = UniformRandomStream(int(seed or 0))
        for ref in m.get("m_vecRandomRollInputVars_InputVarsToRoll") or []:
            parts = ref.split(".")
            alias, name = parts[0], parts[1]
            swz = parts[2] if len(parts) > 2 else "x"
            lv = self.loose.get(alias, {}).get(name)
            for ch in swz:
                i = _SWIZZLE.get(ch, 0)
                if lv is None or not isinstance(lv.value, list):
                    rng.next_int()          # the roll happens even when the variable is missing
                    continue
                v = rng.random_float(lv.mins[i], lv.maxs[i])
                if lv.bounds:
                    lv.value[i] = v
            if lv is not None and isinstance(lv.value, list):
                self.values[alias][name] = lv.param()
                ev.rolled["%s.%s" % (alias, name)] = lv.param()


def evaluate(game, compmat_path, target_vmat, seed=0, wear=0.0, seed_alt=None):
    cm = CompositeMaterial.load(game, compmat_path)
    return Evaluator(game, cm, target_vmat, seed, wear, seed_alt).run()


# ====================================================================== texture coordinate transforms

def _round2(v):
    return math.floor((v + 0.005) * 100.0) / 100.0


def uv_transform(scale, rotation, offset, ignore_size=False, size_scale=1.0, extra_rotation=0.0):
    """The two rows ((a, b, w), (c, d, w)) the compositor applies to a texture coordinate:
    u' = a*u + b*v + w0, v' = c*u + d*v + w1 (rotation in degrees, about the UV centre)."""
    r = _round2(rotation + extra_rotation)
    s = _round2(scale * (1.0 if ignore_size else size_scale))
    ox = _round2(offset[0])
    oy = _round2(offset[1])
    th = r * 3.14159 / 180.0
    c, sn = math.cos(th), math.sin(th)
    h = 0.5 / (s if s != 0 else 1.0)
    c2, s2 = math.cos(-th), math.sin(-th)
    l9 = h * c2 - h * s2
    l10 = l9 * s2 + h * c2
    row0 = (c * s, -sn * s, s * c * l9 + s * -sn * l10 + (ox - 0.5))
    row1 = (sn * s, c * s, s * sn * l9 + s * c * l10 + (oy - 0.5))
    return row0, row1


def _f(p, name, default=0.0):
    v = p.get(name, default)
    if isinstance(v, list):
        return float(v[0]) if v else default
    try:
        return float(v)
    except (TypeError, ValueError):
        return default


def _v(p, name, default=(0.0, 0.0, 0.0, 0.0)):
    v = p.get(name)
    if isinstance(v, list):
        return [float(x) for x in (v + [0, 0, 0, 0])[:4]]
    if isinstance(v, (int, float)):
        return [float(v), 0.0, 0.0, 0.0]
    return list(default)


def transforms(p):
    """All texture coordinate transforms of a compositing pass: {"pattern", "wear", "grunge", "overlay",
    "halftone_a/b/c"} -> (row0, row1)."""
    style = int(p.get("F_PAINT_STYLE", 0) or 0)
    if style in (2, 5):                                    # Spraypaint, Anodized Airbrushed
        size = _f(p, "g_flWeaponLength1", 36.0) / 36.0
    else:
        size = _f(p, "g_flUvScale1", 1.0)
    ign = bool(_f(p, "g_bIgnoreWeaponSizeScale", 0))
    out = {}
    for key, base in (("pattern", "Pattern"), ("wear", "Wear"), ("grunge", "Grunge"), ("overlay", "Overlay")):
        out[key] = uv_transform(_f(p, "g_fl%sTexCoordScale" % base, 1.0), _f(p, "g_fl%sTexCoordRotation" % base),
                                _v(p, "g_v%sTexCoordOffset" % base), ign, size)
    for k in "ABC":
        out["halftone_" + k.lower()] = uv_transform(
            _f(p, "g_flPatternTexCoordScale", 1.0), _f(p, "g_flPatternTexCoordRotation"),
            _v(p, "g_vPatternTexCoordOffset"), ign, size, _f(p, "g_flHalftoneRotationOffset" + k))
    return out
