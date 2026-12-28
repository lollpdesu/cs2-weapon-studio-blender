"""Leaner sticker groups for the stickers on weapons.

The full sticker graph has every feature of the game's sticker shader. A weapon's sticker uses the few its material
switches on, so the rest is taken out: switches and values that never change become constants, everything that has no
effect then goes, and the inputs that do nothing are removed from the node. The picture stays the same; the material
compiles and renders faster and needs fewer textures (OpenGL allows 32 per material).

Sticker materials made by hand (the CS2 Studio Sticker panel) keep the full graph.
"""

import hashlib
import json

import bpy

from . import nodes_build as nb

TAG = "cs2_lean"
TEMPLATE = ".CS2 Sticker Shader"
# inputs whose value is fixed by the sticker's material
FIXED = ("Holographic", "Glitter", "Foil Using Glitter Mask", "Self Illum", "Metallic", "Automatic PBR Color Fitting",
         "Legacy Tint Multiply", "Clamp Spectrum V", "Paper Backing", "Preserve Roughness", "UV Placement",
         "Layer Over Base Shader", "Standard Normal Maps", "DirectX Normals", "Base Normal Hemi-Oct",
         "Base Normal DirectX", "Invert Glitter Mask", "Wear Mask From Sticker Alpha", "Tint Saturate", "Wear Bias X",
         "Wear Bias Y", "Wear Scratches", "Metalness Bias", "Half Metal", "Point Holo")
# inputs the add-on itself sets or connects: they stay even when the sticker doesn't use them
KEEP = ("Sticker UV", "Base Shader", "Base Normal", "Base Normal Strength", "Weapon Sticker Mask", "Weapon Cavity", "Occlusion",
        "Soft Occlusion", "Wear", "Slot X",
        "Slot Y", "Slot Scale", "Rotation", "Enable Sticker")

_FOLD = {"ADD": lambda x, y: x + y, "SUBTRACT": lambda x, y: x - y, "MULTIPLY": lambda x, y: x * y, "MAXIMUM": max,
         "MINIMUM": min, "GREATER_THAN": lambda x, y: float(x > y), "LESS_THAN": lambda x, y: float(x < y),
         "DIVIDE": lambda x, y: x / y if y else 0.0}
_MIX = {"FLOAT": ("Factor_Float", "A_Float", "B_Float", "Result_Float"),
        "VECTOR": ("Factor_Float", "A_Vector", "B_Vector", "Result_Vector")}


def full_group(name):
    """A new full sticker group, copied from a hidden one that is built once per session (copying is 100x faster)."""
    base = bpy.data.node_groups.get(TEMPLATE)
    if base is None or base.get("cs2_version") != nb.VERSION or base.library is not None or len(base.nodes) < 100:
        base = bpy.data.node_groups.new(TEMPLATE, 'ShaderNodeTree')
        base.name = TEMPLATE
        nb.build_main_group(base)
    g = base.copy()
    g.name = name
    return g


# ---------------------------------------------------------------------- simplifying a graph

def _val(s):
    v = s.default_value
    try:
        return tuple(v)
    except TypeError:
        return float(v)


def _set(s, v):
    try:
        n = len(s.default_value)
    except TypeError:
        s.default_value = float(v[0] if isinstance(v, tuple) else v)
        return
    if not isinstance(v, tuple):
        v = (v,) * 3
    s.default_value = tuple(v)[:n] + (1.0,) * max(0, n - len(v))


def _flat(img):
    """(rgb, alpha) as the shader reads them, if every pixel of a tiny image is the same."""
    if img is None or img.size[0] * img.size[1] > 64 or img.size[0] == 0:
        return None
    px = list(img.pixels)
    first = px[:4]
    if any(abs(px[i] - first[i % 4]) > 1e-6 for i in range(len(px))):
        return None
    rgb = first[:3]
    if img.colorspace_settings.name == 'sRGB':
        rgb = [c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in rgb]
    return tuple(rgb), first[3]


class _Graph:
    """The node tree read once into plain Python (asking Blender's sockets for their links is slow), simplified there
    and written back at the end. An input is ("link", (node, output index)) or ("value", constant)."""

    def __init__(self, g, const):
        self.g = g
        self.nodes = {n.name: n for n in g.nodes}
        self.inp, self.out, self.old = {}, {}, {}
        for n in g.nodes:
            for k, s in enumerate(n.inputs):
                self.inp[(n.name, k)] = ("value", _val(s) if hasattr(s, "default_value") else None)
        index = {}
        for n in g.nodes:
            for side, socks in ((0, n.inputs), (1, n.outputs)):
                for k, s in enumerate(socks):
                    index[s.as_pointer()] = (n.name, k)
        fixed = {}
        for n in g.nodes:
            if n.bl_idname == 'NodeGroupInput':
                for k, s in enumerate(n.outputs):
                    if s.name in const:
                        fixed[(n.name, k)] = const[s.name]
        for l in g.links:
            src, dst = index[l.from_socket.as_pointer()], index[l.to_socket.as_pointer()]
            self.old[dst] = src
            if src in fixed:
                self.inp[dst] = ("value", self._fit(dst, fixed[src]))
            else:
                self.inp[dst] = ("link", src)
                self.out.setdefault(src, set()).add(dst)

    def _fit(self, dst, v):
        """A constant as this input holds it (number or tuple)."""
        s = self.nodes[dst[0]].inputs[dst[1]]
        try:
            n = len(s.default_value)
        except TypeError:
            return float(v[0] if isinstance(v, tuple) else v)
        except AttributeError:
            return None
        if not isinstance(v, tuple):
            v = (v,) * 3
        return tuple(v)[:n] + (1.0,) * max(0, n - len(v))

    def val(self, key):
        kind, v = self.inp[key]
        return v if kind == "value" else None

    def equals(self, key, x):
        v = self.val(key)
        return v is not None and all(abs(c - x) < 1e-9 for c in (v if isinstance(v, tuple) else (v,)))

    def replace(self, out, new):
        """Everything that reads output `out` reads `new` instead."""
        for dst in self.out.pop(out, set()):
            if new[0] == "link":
                self.inp[dst] = new
                self.out.setdefault(new[1], set()).add(dst)
            else:
                self.inp[dst] = ("value", self._fit(dst, new[1]))
        return True

    def step(self, name):
        n = self.nodes[name]
        kind, I, O = n.bl_idname, (lambda k: (name, k)), (lambda k: (name, k))
        if kind == "ShaderNodeMix":
            ids = _MIX.get(n.data_type)
            if ids is None:
                return False
            f, a, b = (next(k for k, s in enumerate(n.inputs) if s.identifier == i) for i in ids[:3])
            r = next(k for k, s in enumerate(n.outputs) if s.identifier == ids[3])
            if self.equals(I(f), 0.0):
                return self.replace(O(r), self.inp[I(a)])
            return self.replace(O(r), self.inp[I(b)]) if self.equals(I(f), 1.0) else False
        if kind == "ShaderNodeMath":
            op, clamp = n.operation, n.use_clamp
            a, b = self.val(I(0)), self.val(I(1))
            if a is not None and b is not None and op in _FOLD:
                r = _FOLD[op](a, b)
                return self.replace(O(0), ("value", min(1.0, max(0.0, r)) if clamp else r))
            if op == "MULTIPLY" and (a == 0.0 or b == 0.0):
                return self.replace(O(0), ("value", 0.0))
            if clamp:
                return False
            if (op == "MULTIPLY" and a == 1.0) or (op == "ADD" and a == 0.0):
                return self.replace(O(0), self.inp[I(1)])
            if (op == "MULTIPLY" and b == 1.0) or (op in ("ADD", "SUBTRACT") and b == 0.0):
                return self.replace(O(0), self.inp[I(0)])
            return False
        if kind == "ShaderNodeVectorMath":
            op = n.operation
            o = O(next((k for k in range(len(n.outputs)) if self.out.get((name, k))), 0))
            zero = ("value", (0.0, 0.0, 0.0))
            if op == "SCALE":
                if self.equals(I(3), 0.0) or self.equals(I(0), 0.0):
                    return self.replace(o, zero)
                return self.replace(o, self.inp[I(0)]) if self.equals(I(3), 1.0) else False
            if op == "MULTIPLY" and (self.equals(I(0), 0.0) or self.equals(I(1), 0.0)):
                return self.replace(o, zero)
            if op in ("ADD", "SUBTRACT") and self.equals(I(1), 0.0):
                return self.replace(o, self.inp[I(0)])
            if op == "ADD" and self.equals(I(0), 0.0):
                return self.replace(o, self.inp[I(1)])
            return False
        if kind == "ShaderNodeMixShader":
            p = I(1) if self.equals(I(0), 0.0) else I(2) if self.equals(I(0), 1.0) else None
            return self.replace(O(0), self.inp[p]) if p is not None and self.inp[p][0] == "link" else False
        if kind == "ShaderNodeTexImage":
            flat = _flat(n.image)
            if flat is None:
                return False
            for k, s in enumerate(n.outputs):
                self.replace(O(k), ("value", flat[0] if s.name == "Color" else flat[1]))
            return True
        if kind == "ShaderNodeSeparateXYZ" and self.val(I(0)) is not None:
            v = self.val(I(0))
            for k in range(3):
                self.replace(O(k), ("value", v[k]))
            return True
        return False

    def live(self, name):
        return any(self.out.get((name, k)) for k in range(len(self.nodes[name].outputs)))

    def run(self):
        todo = [n for n, x in self.nodes.items() if x.bl_idname not in ("NodeGroupInput", "NodeGroupOutput")]
        counts = {n: (len(self.nodes[n].inputs), len(self.nodes[n].outputs)) for n in self.nodes}
        changed = True
        while changed:
            changed = False
            for name in list(todo):
                if not any(self.out.get((name, k)) for k in range(counts[name][1])):
                    # nothing reads it: it no longer reads anything either
                    for k in range(counts[name][0]):
                        kind, src = self.inp[(name, k)]
                        if kind == "link":
                            self.out.get(src, set()).discard((name, k))
                            self.inp[(name, k)] = ("value", None)
                    todo.remove(name)
                    changed = True
                elif self.step(name):
                    changed = True
        ends = {name: n.bl_idname for name, n in self.nodes.items()
                if n.bl_idname in ("NodeGroupInput", "NodeGroupOutput")}
        alive = set(todo) | {name for name, kind in ends.items() if kind == "NodeGroupOutput"}
        for name, n in self.nodes.items():
            if name not in alive and name not in ends:
                self.g.nodes.remove(n)
        # inputs that lost their connection to a node that stays, and inputs with a new value or connection
        links = {}
        for l in self.g.links:
            links[(l.to_node.name, l.to_socket.as_pointer())] = l
        for (name, k), (kind, v) in self.inp.items():
            if name not in alive:
                continue
            n, was = self.nodes[name], self.old.get((name, k))
            if kind == "link":
                if v != was:
                    self.g.links.new(self.nodes[v[0]].outputs[v[1]], n.inputs[k])
            elif was is not None:
                l = links.get((name, n.inputs[k].as_pointer()))
                if l is not None:
                    self.g.links.remove(l)
                if v is not None:
                    _set(n.inputs[k], v)


def _simplify(g, const):
    for item in list(g.interface.items_tree):
        if item.item_type == 'SOCKET' and item.in_out == 'OUTPUT' and item.name not in ("BSDF", "Occlusion"):
            g.interface.remove(item)
    _Graph(g, const).run()
    gin = next(n for n in g.nodes if n.bl_idname == 'NodeGroupInput')
    used = {l.from_socket.name for l in g.links if l.from_node == gin} | set(KEEP)
    for item in list(g.interface.items_tree):
        if item.item_type == 'SOCKET' and item.in_out == 'INPUT' and item.name not in used:
            g.interface.remove(item)
    for item in list(g.interface.items_tree):
        if item.item_type == 'PANEL' and not len(item.interface_items):
            g.interface.remove(item)
    nb.auto_layout(g)


# ---------------------------------------------------------------------- a sticker's group

def _signature(g, const):
    """Two stickers with the same switches and the same flat textures have the same lean graph."""
    flats = sorted((n.name, _flat(n.image)) for n in g.nodes if n.bl_idname == 'ShaderNodeTexImage')
    text = json.dumps([nb.VERSION, sorted(const.items()), [(n, f) for n, f in flats]])
    return hashlib.md5(text.encode()).hexdigest()[:12]


def trim(g, node):
    """Reduce the sticker group `g` to what its node's values use. Returns the group that takes its place (`g` itself
    is removed when a ready lean graph could be copied)."""
    const = {n: float(node.inputs[n].default_value) for n in FIXED if n in node.inputs and not node.inputs[n].is_linked}
    name, sig = g.name, _signature(g, const)
    base = bpy.data.node_groups.get(".CS2 Sticker Lean " + sig)
    if base is None or base.library is not None or base.get(TAG) is None:
        base = g.copy()
        base.name = ".CS2 Sticker Lean " + sig
        _simplify(base, const)
        # the ready graph is kept (hidden, until the file is saved) without this sticker's own data
        for k in [k for k in base.keys() if k != "cs2_version"]:
            del base[k]
        for n in base.nodes:
            if n.bl_idname == 'ShaderNodeTexImage':
                n.image = None
        base[TAG] = json.dumps(const)
    new = base.copy()
    images = {n.name: n.image for n in g.nodes if n.bl_idname == 'ShaderNodeTexImage'}
    for n in new.nodes:
        if n.bl_idname == 'ShaderNodeTexImage':
            n.image = images.get(n.name, n.image)
    for k in [k for k in g.keys() if k != TAG]:
        new[k] = g[k]
    # the node keeps the values and connections of the inputs that are left
    values = {s.name: _val(s) for s in node.inputs if hasattr(s, "default_value") and not s.is_linked}
    node.node_tree = new
    for s in node.inputs:
        if s.name in values and not s.is_linked and hasattr(s, "default_value"):
            _set(s, values[s.name])
    if g.users == 0:
        bpy.data.node_groups.remove(g)
    new.name = name
    return new


def constants(g):
    """The fixed values a lean group was made with ({} for a full one)."""
    try:
        return json.loads(g.get(TAG) or "{}")
    except ValueError:
        return {}
