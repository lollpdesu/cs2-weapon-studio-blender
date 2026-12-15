"""Write shader math as Python expressions and get Blender shader nodes.

    F = NodeMath(tree)
    x = F.smoothstep(0.56, 0.74, wear * 7.0) + 0.1     # -> Map Range + Math nodes

Values are either Python numbers / 3-tuples (constants, folded right away) or Ex handles that wrap a
node output socket with a kind: 'f' (float) or 'v' (vector/colour). Mixing a float into vector math
broadcasts it, like GLSL does.
"""

import math

import bpy

LUM = (0.2125000059604645, 0.7153999805450439, 0.07209999859333038)


def sock(coll, ident):
    for s in coll:
        if s.identifier == ident:
            return s
    raise KeyError(ident)


def _isnum(v):
    return isinstance(v, (int, float)) and not isinstance(v, bool)


def _istup(v):
    return isinstance(v, tuple)


class Ex:
    __slots__ = ("F", "s", "k")

    def __init__(self, F, s, k):
        self.F, self.s, self.k = F, s, k

    def __add__(self, o): return self.F.add(self, o)
    def __radd__(self, o): return self.F.add(o, self)
    def __sub__(self, o): return self.F.sub(self, o)
    def __rsub__(self, o): return self.F.sub(o, self)
    def __mul__(self, o): return self.F.mul(self, o)
    def __rmul__(self, o): return self.F.mul(o, self)
    def __truediv__(self, o): return self.F.div(self, o)
    def __rtruediv__(self, o): return self.F.div(o, self)
    def __neg__(self): return self.F.mul(self, -1.0)

    @property
    def x(self): return self.F.sep(self)[0]

    @property
    def y(self): return self.F.sep(self)[1]

    @property
    def z(self): return self.F.sep(self)[2]


def kind(v):
    if isinstance(v, Ex):
        return v.k
    return 'v' if _istup(v) else 'f'


def _t3(v):
    return v if _istup(v) else (float(v),) * 3


def _cfold(op, a, b):
    """Constant fold for numbers and 3-tuples."""
    if _istup(a) or _istup(b):
        a3, b3 = _t3(a), _t3(b)
        return tuple(op(x, y) for x, y in zip(a3, b3))
    return op(float(a), float(b))


class NodeMath:
    def __init__(self, tree):
        self.tree = tree
        self.nodes = tree.nodes
        self.links = tree.links
        self._sep = {}

    # ------------------------------------------------------------------ plumbing
    def new(self, idname, hide=True, **props):
        n = self.nodes.new(idname)
        for k, v in props.items():
            setattr(n, k, v)
        n.hide = hide
        return n

    def feed(self, s, v):
        if v is None:
            return
        if isinstance(v, Ex):
            self.links.new(v.s, s)
            return
        if isinstance(v, bpy.types.NodeSocket):
            self.links.new(v, s)
            return
        if s.type in {'VECTOR', 'RGBA'}:
            n = len(s.default_value)
            vals = list(_t3(v)) if not (_istup(v) and len(v) >= n) else list(v)
            while len(vals) < n:
                vals.append(1.0)
            s.default_value = vals[:n]
        else:
            s.default_value = float(v) if not _istup(v) else float(v[0])

    def wrap(self, s, k='f'):
        return Ex(self, s, k)

    # ------------------------------------------------------------------ core ops
    def _math(self, op, *args, clamp=False):
        n = self.new('ShaderNodeMath', operation=op, use_clamp=clamp)
        for i, a in enumerate(args):
            self.feed(n.inputs[i], a)
        return Ex(self, n.outputs[0], 'f')

    def _vmath(self, op, *args, out=0):
        n = self.new('ShaderNodeVectorMath', operation=op)
        for i, a in enumerate(args):
            self.feed(n.inputs[i], a)
        return Ex(self, n.outputs[out], 'v' if out == 0 else 'f')

    def _bin(self, fop, vop, pyop, a, b):
        if not isinstance(a, Ex) and not isinstance(b, Ex):
            return _cfold(pyop, a, b)
        if kind(a) == 'v' or kind(b) == 'v':
            return self._vmath(vop, a, b)
        return self._math(fop, a, b)

    def add(self, a, b):
        if _isnum(b) and b == 0 and isinstance(a, Ex):
            return a
        if _isnum(a) and a == 0 and isinstance(b, Ex):
            return b
        return self._bin('ADD', 'ADD', lambda x, y: x + y, a, b)

    def sub(self, a, b):
        if _isnum(b) and b == 0 and isinstance(a, Ex):
            return a
        return self._bin('SUBTRACT', 'SUBTRACT', lambda x, y: x - y, a, b)

    def mul(self, a, b):
        if _isnum(b) and b == 1 and isinstance(a, Ex):
            return a
        if _isnum(a) and a == 1 and isinstance(b, Ex):
            return b
        if (_isnum(a) and a == 0) or (_isnum(b) and b == 0):
            return 0.0 if kind(a) == 'f' and kind(b) == 'f' else (0.0, 0.0, 0.0)
        return self._bin('MULTIPLY', 'MULTIPLY', lambda x, y: x * y, a, b)

    def div(self, a, b):
        if _isnum(b) and b == 1 and isinstance(a, Ex):
            return a
        return self._bin('DIVIDE', 'DIVIDE', lambda x, y: x / y if y else 0.0, a, b)

    def min(self, a, b):
        return self._bin('MINIMUM', 'MINIMUM', min, a, b)

    def max(self, a, b):
        return self._bin('MAXIMUM', 'MAXIMUM', max, a, b)

    def pow(self, a, b):
        if not isinstance(a, Ex) and not isinstance(b, Ex):
            return _cfold(lambda x, y: x ** y if x > 0 else (0.0 if x == 0 else 0.0), a, b)
        if _isnum(b) and b == 1:
            return a
        if kind(a) == 'v':
            x, y, z = self.sep(a)
            return self.vec3(self.pow(x, b), self.pow(y, b), self.pow(z, b))
        return self._math('POWER', a, b)

    def _unary(self, fop, vop, pyf, a):
        if not isinstance(a, Ex):
            return tuple(pyf(x) for x in a) if _istup(a) else pyf(float(a))
        if a.k == 'v':
            return self._vmath(vop, a)
        return self._math(fop, a)

    def abs(self, a): return self._unary('ABSOLUTE', 'ABSOLUTE', abs, a)
    def floor(self, a): return self._unary('FLOOR', 'FLOOR', math.floor, a)
    def fract(self, a): return self._unary('FRACT', 'FRACTION', lambda x: x - math.floor(x), a)
    def sin(self, a): return self._unary('SINE', 'SINE', math.sin, a)
    def cos(self, a): return self._unary('COSINE', 'COSINE', math.cos, a)
    def sqrt(self, a): return self._math('SQRT', a) if isinstance(a, Ex) else math.sqrt(max(0.0, a))

    def sat(self, a):
        if not isinstance(a, Ex):
            return tuple(min(1.0, max(0.0, x)) for x in a) if _istup(a) else min(1.0, max(0.0, float(a)))
        if a.k == 'v':
            return self.min(self.max(a, 0.0), 1.0)
        return self._math('ADD', a, 0.0, clamp=True)

    def lt(self, a, b):
        if not isinstance(a, Ex) and not isinstance(b, Ex):
            return 1.0 if a < b else 0.0
        return self._math('LESS_THAN', a, b)

    def gt(self, a, b):
        if not isinstance(a, Ex) and not isinstance(b, Ex):
            return 1.0 if a > b else 0.0
        return self._math('GREATER_THAN', a, b)

    def ge(self, a, b):
        """a >= b as 0/1 (GLSL step(b, a))."""
        return self.sub(1.0, self.lt(a, b))

    def step(self, edge, x):
        return self.ge(x, edge)

    def mix(self, a, b, t):
        if not any(isinstance(v, Ex) for v in (a, b, t)):
            if _istup(a) or _istup(b) or _istup(t):
                a3, b3, t3 = _t3(a), _t3(b), _t3(t)
                return tuple(x + (y - x) * w for x, y, w in zip(a3, b3, t3))
            return a + (b - a) * t
        if _isnum(t) and t == 0:
            return a
        if _isnum(t) and t == 1:
            return b
        if kind(a) == 'v' or kind(b) == 'v' or kind(t) == 'v':
            n = self.new('ShaderNodeMix', data_type='VECTOR', clamp_factor=False)
            if kind(t) == 'v':
                n.factor_mode = 'NON_UNIFORM'
                self.feed(sock(n.inputs, 'Factor_Vector'), t)
            else:
                n.factor_mode = 'UNIFORM'
                self.feed(sock(n.inputs, 'Factor_Float'), t)
            self.feed(sock(n.inputs, 'A_Vector'), a)
            self.feed(sock(n.inputs, 'B_Vector'), b)
            return Ex(self, sock(n.outputs, 'Result_Vector'), 'v')
        n = self.new('ShaderNodeMix', data_type='FLOAT', clamp_factor=False)
        self.feed(sock(n.inputs, 'Factor_Float'), t)
        self.feed(sock(n.inputs, 'A_Float'), a)
        self.feed(sock(n.inputs, 'B_Float'), b)
        return Ex(self, sock(n.outputs, 'Result_Float'), 'f')

    def smoothstep(self, e0, e1, x):
        """GLSL smoothstep (edges may be reversed)."""
        if not any(isinstance(v, Ex) for v in (e0, e1, x)):
            def ss(a, b, v):
                if a == b:
                    return 0.0
                t = min(1.0, max(0.0, (v - a) / (b - a)))
                return t * t * (3.0 - 2.0 * t)
            if _istup(x) or _istup(e0) or _istup(e1):
                return tuple(ss(a, b, v) for a, b, v in zip(_t3(e0), _t3(e1), _t3(x)))
            return ss(float(e0), float(e1), float(x))
        if kind(x) == 'v':
            n = self.new('ShaderNodeMapRange', data_type='FLOAT_VECTOR', interpolation_type='SMOOTHSTEP', clamp=True)
            self.feed(sock(n.inputs, 'Vector'), x)
            self.feed(sock(n.inputs, 'From_Min_FLOAT3'), e0)
            self.feed(sock(n.inputs, 'From_Max_FLOAT3'), e1)
            self.feed(sock(n.inputs, 'To_Min_FLOAT3'), 0.0)
            self.feed(sock(n.inputs, 'To_Max_FLOAT3'), 1.0)
            return Ex(self, sock(n.outputs, 'Vector'), 'v')
        n = self.new('ShaderNodeMapRange', data_type='FLOAT', interpolation_type='SMOOTHSTEP', clamp=True)
        self.feed(sock(n.inputs, 'Value'), x)
        self.feed(sock(n.inputs, 'From Min'), e0)
        self.feed(sock(n.inputs, 'From Max'), e1)
        self.feed(sock(n.inputs, 'To Min'), 0.0)
        self.feed(sock(n.inputs, 'To Max'), 1.0)
        return Ex(self, sock(n.outputs, 'Result'), 'f')

    # ------------------------------------------------------------------ vectors
    def dot(self, a, b):
        if not isinstance(a, Ex) and not isinstance(b, Ex):
            return sum(x * y for x, y in zip(_t3(a), _t3(b)))
        return self._vmath('DOT_PRODUCT', a, b, out=1)

    def lum(self, v):
        return self.dot(v, LUM)

    def normalize(self, v):
        if not isinstance(v, Ex):
            l = math.sqrt(sum(x * x for x in v)) or 1.0
            return tuple(x / l for x in v)
        return self._vmath('NORMALIZE', v)

    def length(self, v):
        if not isinstance(v, Ex):
            return math.sqrt(sum(x * x for x in _t3(v)))
        return self._vmath('LENGTH', v, out=1)

    def sep(self, v):
        if not isinstance(v, Ex):
            return _t3(v)
        if v.k == 'f':
            return v, v, v
        key = v.s.as_pointer()
        if key not in self._sep:
            n = self.new('ShaderNodeSeparateXYZ')
            self.feed(n.inputs[0], v)
            self._sep[key] = tuple(Ex(self, n.outputs[i], 'f') for i in range(3))
        return self._sep[key]

    def vec3(self, x, y, z):
        if not any(isinstance(v, Ex) for v in (x, y, z)):
            return (float(x), float(y), float(z))
        n = self.new('ShaderNodeCombineXYZ')
        for i, c in enumerate((x, y, z)):
            self.feed(n.inputs[i], c)
        return Ex(self, n.outputs[0], 'v')

    def max3(self, v):
        x, y, z = self.sep(v)
        return self.max(x, self.max(y, z))

    def lin_to_srgb(self, v):
        """Per channel linear -> sRGB (piecewise)."""
        out = []
        for c in self.sep(v):
            lo = self.mul(c, 12.92)
            hi = self.sub(self.mul(self.pow(self.max(c, 0.0), 1.0 / 2.4), 1.055), 0.055)
            out.append(self.mix(hi, lo, self.lt(c, 0.0031308)))
        return self.vec3(*out)

    def value(self, v, name=None, label=None):
        """A Value node (editable constant), e.g. for transform rows set from Python."""
        n = self.new('ShaderNodeValue', hide=False)
        n.outputs[0].default_value = float(v)
        if name:
            n.name = name
        if label:
            n.label = label
        return Ex(self, n.outputs[0], 'f')
