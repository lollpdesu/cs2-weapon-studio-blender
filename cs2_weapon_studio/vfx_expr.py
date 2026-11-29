"""Run Source 2 material expressions (a .vmat's m_dynamicParams), e.g. a charm's hue shift from its pattern.

A charm material can compute some of its parameters from render attributes: `$KeychainSeed` is the charm's
pattern scaled to 0..1 (pattern / 100000), so g_fHueShift = lerp(45, -140, $KeychainSeed) recolours each
pattern differently. The bytecode is a small stack machine; opcodes and function numbers follow
ValveResourceFormat's VfxEval (MIT). Values are 4-component vectors, like the shader's float4.
"""

import math
import struct

_FUNCS = {   # number: (name, argument count)
    0: ("sin", 1), 1: ("cos", 1), 2: ("tan", 1), 3: ("frac", 1), 4: ("floor", 1), 5: ("ceil", 1),
    6: ("saturate", 1), 7: ("clamp", 3), 8: ("lerp", 3), 9: ("dot4", 2), 10: ("dot3", 2), 11: ("dot2", 2),
    12: ("log", 1), 13: ("log2", 1), 14: ("log10", 1), 15: ("exp", 1), 16: ("exp2", 1), 17: ("sqrt", 1),
    18: ("rsqrt", 1), 19: ("sign", 1), 20: ("abs", 1), 21: ("pow", 2), 22: ("step", 2), 23: ("smoothstep", 3),
    24: ("float4", 4), 25: ("float3", 3), 26: ("float2", 2), 27: ("time", 0), 28: ("min", 2), 29: ("max", 2),
    30: ("SrgbLinearToGamma", 1), 31: ("SrgbGammaToLinear", 1), 33: ("normalize", 1), 34: ("length", 1),
    35: ("sqr", 1), 36: ("rotation2d", 1), 37: ("rotate2d", 2), 38: ("sincos", 1), 40: ("TextureAverageColor", 1),
    50: ("normalize_safe", 1), 51: ("Remap01ScaleOffset", 1), 52: ("radians", 1), 53: ("degrees", 1),
    56: ("RemapVal", 5), 57: ("RemapValClamped", 5),
}
# functions that build 4x4 matrices (a matrix is four stack entries, its rows, as in ValveResourceFormat):
# number: (name, [kind of each argument: "v" value, "m" matrix])
_MATRIX_FUNCS = {
    41: ("MatrixIdentity", []), 42: ("MatrixScale", ["v"]), 43: ("MatrixTranslate", ["v"]),
    46: ("MatrixMultiply", ["m", "m"]), 47: ("MatrixColorCorrect", ["v"]), 48: ("MatrixColorCorrect2", ["v", "v"]),
    49: ("MatrixColorTint", ["v"]), 54: ("MatrixColorTint2", ["v", "v"]), 55: ("MatrixColorTint3", ["v", "v", "v"]),
}

SEED_ATTRIBUTE = "$keychainseed"
PATTERN_RANGE = 100000.0


def murmur2(data, seed=0x31415926):
    """MurmurHash2 (32-bit), as Source 2 hashes lower-cased parameter and attribute names."""
    m, r = 0x5bd1e995, 24
    h = (seed ^ len(data)) & 0xFFFFFFFF
    i, n = 0, len(data)
    while n - i >= 4:
        k = struct.unpack_from("<I", data, i)[0]
        k = (k * m) & 0xFFFFFFFF
        k ^= k >> r
        k = (k * m) & 0xFFFFFFFF
        h = (h * m) & 0xFFFFFFFF
        h ^= k
        i += 4
    rem = n - i
    if rem == 3:
        h ^= data[i + 2] << 16
    if rem >= 2:
        h ^= data[i + 1] << 8
    if rem >= 1:
        h ^= data[i]
        h = (h * m) & 0xFFFFFFFF
    h ^= h >> 13
    h = (h * m) & 0xFFFFFFFF
    h ^= h >> 15
    return h


def name_hash(name):
    return murmur2(name.lower().encode())


def _v(x):
    if isinstance(x, (list, tuple)):
        x = [float(c) for c in x] + [0.0] * (4 - len(x))
        return tuple(x[:4])
    return (float(x),) * 4


def _map(f, *vs):
    return tuple(f(*cs) for cs in zip(*vs))


class TexRef:
    """A texture parameter on the stack (expressions can ask for its average colour)."""
    __slots__ = ("path",)

    def __init__(self, path):
        self.path = path


def _srgb_to_lin(x):
    return x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4


def _lin_to_srgb(x):
    x = max(x, 0.0)
    return x * 12.92 if x <= 0.0031308 else 1.055 * x ** (1.0 / 2.4) - 0.055


def _call(name, args, texture_average=None):
    if name == "TextureAverageColor":
        t = args[0]
        if isinstance(t, TexRef) and texture_average is not None:
            r, g, b = texture_average(t.path)
            return (float(r), float(g), float(b), 1.0)
        return (1.0, 1.0, 1.0, 1.0)
    a = [_v(x) if not isinstance(x, TexRef) else (0.0, 0.0, 0.0, 0.0) for x in args]
    if name == "SrgbGammaToLinear":
        return tuple(_srgb_to_lin(c) for c in a[0][:3]) + (a[0][3],)
    if name == "SrgbLinearToGamma":
        return tuple(_lin_to_srgb(c) for c in a[0][:3]) + (a[0][3],)
    if name in ("normalize", "normalize_safe"):
        l = math.sqrt(sum(c * c for c in a[0][:3]))
        return tuple(c / l for c in a[0][:3]) + (a[0][3],) if l > 0 else (0.0, 0.0, 0.0, a[0][3])
    if name == "length":
        return _v(math.sqrt(sum(c * c for c in a[0][:3])))
    if name == "sqr":
        return _map(lambda x: x * x, a[0])
    if name == "rotation2d":
        sn, cs = math.sin(a[0][0]), math.cos(a[0][0])
        return (cs, -sn, sn, cs)
    if name == "rotate2d":
        sn, cs = math.sin(a[1][0]), math.cos(a[1][0])
        v = a[0]
        return (v[0] * cs - v[1] * sn, v[0] * sn + v[1] * cs, v[2], v[3])
    if name == "sincos":
        sn, cs = math.sin(a[0][0]), math.cos(a[0][0])
        return (sn, cs, -sn, -cs)
    if name == "Remap01ScaleOffset":
        v = a[0]
        return (v[1] - v[0], v[0], v[2], v[3])
    if name in ("radians", "degrees"):
        k = math.pi / 180.0 if name == "radians" else 180.0 / math.pi
        return _map(lambda x: x * k, a[0])
    if name in ("RemapVal", "RemapValClamped"):
        x, i0, i1, o0, o1 = a
        out = tuple(oo0 + (xx - ii0) / (ii1 - ii0) * (oo1 - oo0) if ii1 != ii0 else oo0
                    for xx, ii0, ii1, oo0, oo1 in zip(x, i0, i1, o0, o1))
        if name == "RemapValClamped":
            out = tuple(min(max(c, min(lo, hi)), max(lo, hi)) for c, lo, hi in zip(out, o0, o1))
        return out
    if name == "lerp":
        return _map(lambda x, y, t: x + (y - x) * t, *a)
    if name == "clamp":
        return _map(lambda x, lo, hi: min(max(x, lo), hi), *a)
    if name == "saturate":
        return _map(lambda x: min(max(x, 0.0), 1.0), a[0])
    if name == "pow":
        return _map(lambda x, y: math.copysign(abs(x) ** y, 1.0) if x >= 0 or float(y).is_integer() else 0.0, *a)
    if name == "frac":
        return _map(lambda x: x - math.floor(x), a[0])
    if name in ("float2", "float3", "float4"):
        n = int(name[-1])
        return _v([c[0] for c in a][:n])
    if name in ("dot2", "dot3", "dot4"):
        n = int(name[-1])
        return _v(sum(x * y for x, y in zip(a[0][:n], a[1][:n])))
    if name == "step":
        return _map(lambda e, x: 1.0 if x >= e else 0.0, *a)
    if name == "smoothstep":
        def ss(e0, e1, x):
            t = min(max((x - e0) / (e1 - e0), 0.0), 1.0) if e1 != e0 else (1.0 if x >= e1 else 0.0)
            return t * t * (3.0 - 2.0 * t)
        return _map(ss, *a)
    if name in ("min", "max"):
        return _map(min if name == "min" else max, *a)
    if name == "time":
        return _v(0.0)
    fn = {"sin": math.sin, "cos": math.cos, "tan": math.tan, "floor": math.floor, "ceil": math.ceil,
          "abs": abs, "exp": math.exp, "exp2": lambda x: 2.0 ** x,
          "sqrt": lambda x: math.sqrt(max(x, 0.0)), "rsqrt": lambda x: 1.0 / math.sqrt(x) if x > 0 else 0.0,
          "log": lambda x: math.log(x) if x > 0 else 0.0, "log2": lambda x: math.log2(x) if x > 0 else 0.0,
          "log10": lambda x: math.log10(x) if x > 0 else 0.0,
          "sign": lambda x: (x > 0) - (x < 0)}.get(name)
    if fn is None:
        raise ValueError("unsupported function " + name)
    return _map(lambda x: float(fn(x)), a[0])


# ---------------------------------------------------------------------- matrices (System.Numerics conventions)

_LUM = (0.2125000059604645, 0.7153999805450439, 0.07209999859333038)


def _m_scale(x, y, z):
    return [[x, 0.0, 0.0, 0.0], [0.0, y, 0.0, 0.0], [0.0, 0.0, z, 0.0], [0.0, 0.0, 0.0, 1.0]]


def _m_translate(x, y, z):
    return [[1.0, 0.0, 0.0, 0.0], [0.0, 1.0, 0.0, 0.0], [0.0, 0.0, 1.0, 0.0], [x, y, z, 1.0]]


def _m_mul(a, b):
    return [[sum(a[i][k] * b[k][j] for k in range(4)) for j in range(4)] for i in range(4)]


def _m_t(a):
    return [[a[j][i] for j in range(4)] for i in range(4)]


def _m_axis_angle(axis, angle):
    """System.Numerics Matrix4x4.CreateFromAxisAngle (row vectors)."""
    x, y, z = axis
    s, c = math.sin(angle), math.cos(angle)
    xx, yy, zz, xy, xz, yz = x * x, y * y, z * z, x * y, x * z, y * z
    return [[xx + c * (1 - xx), xy - c * xy + s * z, xz - c * xz - s * y, 0.0],
            [xy - c * xy - s * z, yy + c * (1 - yy), yz - c * yz + s * x, 0.0],
            [xz - c * xz + s * y, yz - c * yz - s * x, zz + c * (1 - zz), 0.0],
            [0.0, 0.0, 0.0, 1.0]]


def _vnorm(v):
    l = math.sqrt(sum(c * c for c in v))
    return tuple(c / l for c in v)


_LUMN = _vnorm(_LUM)


def _lum_rotation():
    # rotation taking the luminance axis onto +Z: axis = cross(lum, Z), angle = atan2(|cross|, dot(lum, Z))
    cross = (_LUMN[1], -_LUMN[0], 0.0)
    l = math.sqrt(sum(c * c for c in cross))
    return _m_axis_angle(_vnorm(cross), math.atan2(l, _LUMN[2]))


_ROT = _lum_rotation()


def _m_color_correct2(csb, offset):
    r = _m_mul(_m_mul(_m_translate(-offset[0], -offset[1], -offset[2]), _m_scale(csb[0], csb[0], csb[0])),
               _m_translate(offset[0], offset[1], offset[2]))
    r = _m_mul(r, _m_scale(csb[2], csb[2], csb[2]))
    r = _m_mul(r, _m_scale(*_LUMN))
    r = _m_mul(r, _ROT)
    r = _m_mul(r, _m_scale(csb[1], csb[1], 1.0))
    r = _m_mul(r, _m_t(_ROT))
    r = _m_mul(r, _m_scale(1.0 / _LUMN[0], 1.0 / _LUMN[1], 1.0 / _LUMN[2]))
    return _m_t(r)


def _m_color_tint2(rgb, strength):
    mx, mn = max(rgb), min(rgb)
    sat = 0.0 if mx == 0 else (mx - mn) / mx
    lr = _m_mul(_m_scale(*_LUMN), _ROT)
    gray = [sum(rgb[k] * lr[k][j] for k in range(3)) + lr[3][j] for j in range(3)]
    desat = 1.0 - sat
    satf = 1.0 - sat * sat * strength
    r = lr
    r = _m_mul(r, _m_translate(-gray[0], -gray[1], 0.0))
    r = _m_mul(r, _m_scale(desat, desat, satf))
    r = _m_mul(r, _m_translate(gray[0], gray[1], (1.0 - satf) * gray[2]))
    r = _m_mul(r, _m_t(_ROT))
    r = _m_mul(r, _m_scale(1.0 / _LUMN[0], 1.0 / _LUMN[1], 1.0 / _LUMN[2]))
    return _m_t(r)


def _matrix_call(name, args):
    """args: values (4-tuples) or matrices (4 rows). Returns the matrix as the 4 rows the stack holds."""
    if name == "MatrixIdentity":
        return _m_scale(1.0, 1.0, 1.0)
    if name == "MatrixScale":
        return _m_scale(*args[0][:3])
    if name == "MatrixTranslate":
        return _m_t(_m_translate(*args[0][:3]))
    if name == "MatrixMultiply":
        return _m_mul(args[0], args[1])
    if name == "MatrixColorCorrect":
        return _m_color_correct2(args[0][:3], (0.5, 0.5, 0.5))
    if name == "MatrixColorCorrect2":
        return _m_color_correct2(args[0][:3], args[1][:3])
    if name == "MatrixColorTint":
        return _m_color_tint2(args[0][:3], 1.0)
    if name == "MatrixColorTint2":
        return _m_color_tint2(args[0][:3], args[1][0])
    if name == "MatrixColorTint3":
        mode = int(args[2][0])
        if mode == 1:
            return _m_color_tint2(args[0][:3], args[1][0])
        k = 2.0 if mode == 2 else 1.0
        return _m_scale(args[0][0] * k, args[0][1] * k, args[0][2] * k)
    raise ValueError("unsupported matrix function " + name)


_BIN = {
    0x0D: lambda x, y: float(x == y), 0x0E: lambda x, y: float(x != y), 0x0F: lambda x, y: float(x > y),
    0x10: lambda x, y: float(x >= y), 0x11: lambda x, y: float(x < y), 0x12: lambda x, y: float(x <= y),
    0x13: lambda x, y: x + y, 0x14: lambda x, y: x - y, 0x15: lambda x, y: x * y,
    0x16: lambda x, y: x / y if y != 0 else 0.0, 0x17: lambda x, y: math.fmod(x, y) if y != 0 else 0.0,
}


def evaluate(code, variables=None, attributes=None, texture_average=None, matrix=False):
    """Run one expression. variables: {name: value} (material parameters; a texture is its path);
    attributes: {"$name": value} (render attributes; a key may also be the name's hash when only that is
    known). Unknown names read as 0. texture_average(path) -> (r, g, b) answers TextureAverageColor.
    Returns a 4-tuple, or with matrix=True the matrix's 4 rows."""
    lookup = {}
    for d in (variables or {}), (attributes or {}):
        for k, val in d.items():
            lookup[k if isinstance(k, int) else name_hash(k)] = val
    code = bytes(code)
    stack, local = [], {}
    i = 0
    for _guard in range(10000):
        if i >= len(code):
            break
        op = code[i]
        i += 1
        if op == 0x00:
            break
        if op == 0x07:
            stack.append(_v(struct.unpack_from("<f", code, i)[0]))
            i += 4
        elif op in (0x19, 0x1D):
            h = struct.unpack_from("<I", code, i)[0]
            i += 4
            val = lookup.get(h, 0.0)
            stack.append(TexRef(val) if isinstance(val, str) else _v(val))
        elif op == 0x1F:                        # exists
            h = struct.unpack_from("<I", code, i)[0]
            i += 4
            stack.append(_v(1.0 if h in lookup else 0.0))
        elif op == 0x06:
            fid = struct.unpack_from("<H", code, i)[0]
            i += 2
            if fid in _MATRIX_FUNCS:
                name, kinds = _MATRIX_FUNCS[fid]
                args = []
                for kind in reversed(kinds):
                    if kind == "m":
                        rows = stack[-4:]
                        del stack[-4:]
                        args.append([list(_v(r)) for r in rows])
                    else:
                        args.append(_v(stack.pop()))
                args.reverse()
                for row in _matrix_call(name, args):
                    stack.append(tuple(float(c) for c in row))
                continue
            name, n = _FUNCS.get(fid, ("?", 0))
            if name == "?":
                raise ValueError("unsupported function #%d" % fid)
            args = stack[len(stack) - n:] if n else []
            del stack[len(stack) - n:]
            stack.append(_call(name, args, texture_average))
        elif op == 0x08:
            local[code[i]] = stack.pop()
            i += 1
        elif op == 0x09:
            stack.append(local.get(code[i], _v(0.0)))
            i += 1
        elif op in _BIN:
            b, a = stack.pop(), stack.pop()
            stack.append(_map(_BIN[op], a, b))
        elif op == 0x18:
            stack.append(_map(lambda x: -x, stack.pop()))
        elif op == 0x0C:
            stack.append(_map(lambda x: float(not x), stack.pop()))
        elif op == 0x1E:
            s = code[i]
            i += 1
            v = stack.pop()
            stack.append(tuple(v[(s >> (2 * k)) & 3] for k in range(4)))
        elif op == 0x02:
            i = struct.unpack_from("<H", code, i)[0]
        elif op == 0x04:
            t, f = struct.unpack_from("<HH", code, i)
            i = t if stack.pop()[0] != 0.0 else f
        else:
            raise ValueError("unsupported opcode 0x%02X" % op)
    if matrix:
        if len(stack) < 4:
            raise ValueError("the expression gives no matrix")
        return [list(_v(r)) for r in stack[-4:]]
    top = stack[-1] if stack else _v(0.0)
    return (0.0, 0.0, 0.0, 0.0) if isinstance(top, TexRef) else top


def dynamic_params(kv, params, seed01, extra_attributes=None):
    """{name: value} of a material's m_dynamicParams for a pattern seed (0..1). Scalars come back as floats,
    vector parameters (g_v*) as lists. Expressions that fail are left out (the static value stays)."""
    attrs = {SEED_ATTRIBUTE: seed01}
    attrs.update(extra_attributes or {})
    out = {}
    for dp in kv.get("m_dynamicParams") or []:
        name = dp.get("m_name")
        try:
            val = evaluate(dp.get("m_value") or b"", params, attrs)
        except Exception as e:
            print("CS2: expression for %s not evaluated: %s" % (name, e))
            continue
        out[name] = list(val) if name.startswith("g_v") else val[0]
    return out
