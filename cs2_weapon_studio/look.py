"""The look of a CS2 map in Blender's compositor: exposure, film curve, bloom and colour table, as the game finishes its picture.

The numbers come from the map's settings file (.vpost), the steps from the game's own shaders (downsample_bloomthreshold,
gaussian_bloom_blur, post_process). The desktop program does the same (GameLook.cs).

A look is one node group between the picture and the compositor's output. The user's own nodes stay: the group is put in
front of the output and taken out again. The group gives the finished colours of the screen, so the view transform has to
be Standard while a look is on; what was set before comes back when it is turned off.

The switch in the panels always takes the game's basic look, CS2 Default. The maps' looks are for the map import.
"""

import math

import bpy
import numpy as np

P = "lighting/postprocessing/"
LOOKS = (
    ("CS2 Default", P + "basepostprocess.vpost"),
    ("Ancient", P + "de_ancient_prefab/de_ancient_postprocess_v1.vpost"),
    ("Ancient (Night)", P + "de_ancient_prefab/de_ancient_postprocess_v2.vpost"),
    ("Anubis", P + "de_anubis_prefab/de_anubis_prefab.vpost"),
    ("Baggage", P + "ar_baggage_prefab/ar_baggage_postprocess.vpost"),
    ("Cache", P + "de_cache_prefab/de_cache_prefab.vpost"),
    ("Cobblestone", P + "de_cbble_prefab/de_cbble_prefab.vpost"),
    ("Dust II", P + "de_dust2_prefab/de_dust2_prefab.vpost"),
    ("Inferno", P + "de_inferno_prefab/de_inferno_prefab.vpost"),
    ("Italy", P + "cs_italy_s2_prefab/cs_italy_s2_postprocess.vpost"),
    ("Mirage", P + "de_mirage_prefab/de_mirage.vpost"),
    ("Nuke", P + "de_nuke_prefab/de_nuke_post.vpost"),
    ("Office", P + "cs_office_prefab/cs_office_postprocess.vpost"),
    ("Overpass", P + "basepostprocess.vpost"),
    ("Shoots", P + "ar_shoots_prefab/ar_shoots_postprocess_v1.vpost"),
    ("Shoots (Night)", P + "ar_shoots_prefab/ar_shoots_postprocess_v2.vpost"),
    ("Train", P + "de_train_prefab/de_train_postprocess.vpost"),
    ("Vertigo", P + "de_vertigo_prefab/de_vertigo_prefab.vpost"),
)
DEFAULT = "CS2 Default"
VERSION = 1
SCALE = 2.8                             # a constant of the game's shader: the scene before the curve

# How wide the levels of the game's bloom are (sigma in pixels of a picture 1080 high, measured on the game's own chain),
# without the first 13 samples (FIRST), and what Blender's blur calls that size
FIRST = 2.06
LEVELS = (5.56, 13.02, 26.85, 54.88)
BLUR_SIZE = 3.03


# ---------------------------------------------------------------------- the settings file

def read(game, path):
    """A look's numbers, with the colour table as an array [blue][green][red] of RGB (None: it has none)."""
    from . import composite as cp
    k = cp.read_kv3(game, path)
    if not k:
        raise FileNotFoundError(path)
    d = {"bias": 1.0, "a": 0.15, "b": 0.5, "c": 0.1, "d": 0.2, "e": 0.02, "f": 0.3, "white": 16.0,
         "add": 0.0, "screen": 0.0, "blur": 0.0, "threshold": 1.0, "width": 1.0, "levels": [(0.4,) * 3] + [(0.2,) * 3] * 3,
         "table": None}
    t = k.get("m_toneMapParams") or {}
    if k.get("m_bHasTonemapParams"):
        for key, name in (("a", "m_flShoulderStrength"), ("b", "m_flLinearStrength"), ("c", "m_flLinearAngle"),
                          ("d", "m_flToeStrength"), ("e", "m_flToeNum"), ("f", "m_flToeDenom")):
            d[key] = float(t.get(name, d[key]))
        d["bias"] = 2.0 ** float(t.get("m_flExposureBias", 0.0))
        d["white"] = 2.0 ** float(t.get("m_flWhitePoint", 4.0))
    b = k.get("m_bloomParams") or {}
    if k.get("m_bHasBloomParams"):
        mode = str(b.get("m_blendMode", "")).rsplit("_", 1)[-1]
        for key, name, own in (("add", "m_flBloomStrength", "ADD"), ("screen", "m_flScreenBloomStrength", "SCREEN"),
                               ("blur", "m_flBlurBloomStrength", "BLUR")):
            if mode == own or mode not in ("ADD", "SCREEN", "BLUR"):
                d[key] = float(b.get(name, 0.0))
        d["threshold"], d["width"] = float(b.get("m_flBloomThreshold", 1.0)), float(b.get("m_flBloomThresholdWidth", 1.0))
        w = [float(x) for x in b.get("m_flBlurWeight") or [0.2] * 5]
        c = [[float(y) for y in x] for x in b.get("m_vBlurTint") or [[1.0] * 3] * 5]
        s = [[w[i] * c[i][j] for j in range(3)] for i in range(5)]
        d["levels"] = [tuple(s[0][j] + s[1][j] for j in range(3)), tuple(s[2]), tuple(s[3]), tuple(s[4])]
    raw = k.get("m_colorCorrectionVolumeData")
    if k.get("m_bHasColorCorrection") and raw is not None and int(k.get("m_nColorCorrectionVolumeDim", 0)) == 32 \
            and len(raw) == 32 ** 3 * 4:
        d["table"] = np.frombuffer(bytes(raw), np.uint8).reshape(32, 32, 32, 4)[..., :3].astype(np.float32) / 255.0
    return d


def curve(d, x):
    return (x * (d["a"] * x + d["c"] * d["b"]) + d["d"] * d["e"]) / (x * (d["a"] * x + d["b"]) + d["d"] * d["f"]) - d["e"] / d["f"]


# ---------------------------------------------------------------------- the node group

def _table_image(name, table):
    """The colour table as a strip: 32 pictures side by side, one for every blue."""
    title = "CS2 Look %s" % name
    img = bpy.data.images.get(title)
    if img is not None and (img.library is not None or tuple(img.size) != (1024, 32)):
        img = None
    if img is None:
        img = bpy.data.images.new(title, 1024, 32, float_buffer=True, is_data=True)
    px = np.ones((32, 1024, 4), np.float32)
    px[..., :3] = table.transpose(1, 0, 2, 3).reshape(32, 1024, 3)
    img.pixels.foreach_set(px.ravel())
    img.update()
    img.pack()
    return img


def build(name, d):
    """The node group of a look."""
    title = "CS2 Look: %s" % name
    tree = next((t for t in bpy.data.node_groups if t.get("cs2_look") == name and t.library is None), None)
    if tree is not None and tree.get("cs2_look_version") == VERSION:
        return tree
    if tree is None:
        tree = bpy.data.node_groups.new(title, "CompositorNodeTree")
        tree.interface.new_socket("Image", in_out='INPUT', socket_type='NodeSocketColor')
        s = tree.interface.new_socket("Exposure", in_out='INPUT', socket_type='NodeSocketFloat')
        s.default_value, s.min_value, s.max_value = 1.0, 0.0, 1000.0
        tree.interface.new_socket("Image", in_out='OUTPUT', socket_type='NodeSocketColor')
    tree["cs2_look"], tree["cs2_look_version"] = name, VERSION
    tree.nodes.clear()
    link = tree.links.new

    def node(kind, x, y, label="", **props):
        n = tree.nodes.new(kind)
        n.location = (x * 190, -y * 170)
        if label:
            n.label = label
        for k, v in props.items():
            setattr(n, k, v)
        return n

    def put(sock, v):
        if isinstance(v, bpy.types.NodeSocket):
            link(v, sock)
        elif isinstance(v, (tuple, list)) or sock.type not in ('VECTOR', 'RGBA'):
            sock.default_value = v
        else:
            sock.default_value = (v,) * len(sock.default_value)

    def math_(op, a, b, x, y, label="", clamp=False):
        n = node("ShaderNodeMath", x, y, label, operation=op, use_clamp=clamp)
        put(n.inputs[0], a)
        if b is not None:
            put(n.inputs[1], b)
        return n.outputs[0]

    def vec(op, a, b, x, y, label=""):
        n = node("ShaderNodeVectorMath", x, y, label, operation=op)
        put(n.inputs[0], a)
        if op == 'SCALE':
            put(n.inputs["Scale"], b)
        elif b is not None:
            put(n.inputs[1], b)
        return n.outputs[0]

    def convert(sock, a, b, x, y):
        n = node("CompositorNodeConvertColorSpace", x, y, from_color_space=a, to_color_space=b)
        link(sock, n.inputs["Image"])
        return n.outputs["Image"]

    gi, go = node("NodeGroupInput", 0, 0), node("NodeGroupOutput", 24, 0)
    picture, exposure = gi.outputs["Image"], gi.outputs["Exposure"]
    scene = vec('SCALE', picture, exposure, 1, 0, "Exposure")
    strongest = max(d["add"], d["screen"], d["blur"])
    bloom = None
    if strongest > 1e-5:
        info = node("CompositorNodeImageInfo", 1, 3)
        link(picture, info.inputs["Image"])
        size = node("ShaderNodeSeparateXYZ", 2, 3)
        link(info.outputs["Dimensions"], size.inputs[0])
        unit = math_('MULTIPLY', size.outputs["Y"], BLUR_SIZE / 1080.0, 3, 3, "Pixels of a 1080p picture")

        def blur(sock, sigma, x, y, label):
            width = math_('MULTIPLY', unit, sigma, x, y + 0.6)
            both = node("ShaderNodeCombineXYZ", x + 0.95, y + 0.6)
            link(width, both.inputs[0])
            link(width, both.inputs[1])
            b = node("CompositorNodeBlur", x + 1.9, y, label)
            link(sock, b.inputs["Image"])
            link(both.outputs[0], b.inputs["Size"])
            return b.outputs["Image"]
        small = blur(picture, FIRST, 4, 2, "First Samples")
        lum = vec('DOT_PRODUCT', small, (0.3, 0.59, 0.11), 7, 3)
        lum = tree.nodes[-1].outputs["Value"]
        bright = math_('MULTIPLY', lum, exposure, 8, 3, "Brightness")
        width = max(d["width"], 1e-4)
        n = node("ShaderNodeMath", 9, 3, "Threshold", operation='MULTIPLY_ADD', use_clamp=True)
        link(bright, n.inputs[0])
        n.inputs[1].default_value, n.inputs[2].default_value = 1.0 / width, -d["threshold"] / width
        lets = vec('SCALE', small, n.outputs[0], 10, 2, "What Blooms")
        for i, (sigma, tint) in enumerate(zip(LEVELS, d["levels"])):
            part = blur(lets, math.sqrt(sigma ** 2 - FIRST ** 2), 11, 2 + i * 1.6, "Level %d" % (i + 1))
            part = vec('MULTIPLY', part, tint, 14, 2 + i * 1.6)
            bloom = part if bloom is None else vec('ADD', bloom, part, 15, 2 + i * 1.6)
    c = vec('SCALE', scene, d["bias"] * (1.0 - d["blur"]), 15, 0) if d["bias"] != 1.0 or d["blur"] else scene
    if d["blur"]:
        c = vec('ADD', c, vec('SCALE', vec('SCALE', bloom, exposure, 15.5, 1), d["blur"] * d["bias"], 16, 1), 16, 0)
    if d["add"]:
        c = vec('ADD', c, vec('SCALE', bloom, d["add"], 16, 1), 16, 0, "Bloom")
    # the film curve
    c = vec('MINIMUM', vec('SCALE', c, SCALE, 17, 0), (d["white"],) * 3, 18, 0, "White")
    top = vec('ADD', vec('MULTIPLY', c, vec('ADD', vec('SCALE', c, d["a"], 18, 1), (d["b"] * d["c"],) * 3, 18.5, 1), 19, 1), (d["d"] * d["e"],) * 3, 19.5, 1)
    low = vec('ADD', vec('MULTIPLY', c, vec('ADD', vec('SCALE', c, d["a"], 18, 2), (d["b"],) * 3, 18.5, 2), 19, 2), (d["d"] * d["f"],) * 3, 19.5, 2)
    c = vec('SCALE', vec('SUBTRACT', vec('DIVIDE', top, low, 20, 0, "Film Curve"), (d["e"] / d["f"],) * 3, 20.5, 0), 1.0 / curve(d, d["white"]), 21, 0)
    c = convert(c, "Linear Rec.709", "sRGB", 21.5, 0)
    over = None
    if d["screen"]:
        # laid over the finished colours: a + b - a * b
        b = vec('SCALE', vec('SCALE', bloom, exposure, 18, 4), d["bias"] * d["screen"], 18.5, 4)
        b = vec('SCALE', vec('DIVIDE', b, vec('ADD', b, (0.187,) * 3, 19, 5), 19.5, 4), 1.035, 20, 4)
        b = vec('MINIMUM', vec('MAXIMUM', b, (0.0,) * 3, 20.5, 4), (1.0,) * 3, 21, 4)
        over = vec('SCALE', b, d["screen"] / strongest, 21.5, 4, "Bloom")
        c = vec('SUBTRACT', vec('ADD', c, over, 22, 1), vec('MULTIPLY', c, over, 22, 2), 22.5, 1)
    c = vec('MINIMUM', vec('MAXIMUM', c, (0.0,) * 3, 22, 0), (1.0,) * 3, 22.5, 0)
    if d["table"] is not None:
        img = node("CompositorNodeImage", 22, 7, "Colour Table", image=_table_image(name, d["table"]))
        sep = node("ShaderNodeSeparateXYZ", 22, 5)
        link(vec('SCALE', c, 31.0, 21.5, 5), sep.inputs[0])
        first = math_('MINIMUM', math_('FLOOR', sep.outputs["Z"], None, 22.5, 5), 30.0, 23, 5)
        v = math_('DIVIDE', math_('ADD', sep.outputs["Y"], 0.5, 22.5, 6), 32.0, 23, 6)
        two = []
        for i in range(2):
            u = math_('ADD', math_('MULTIPLY_ADD', first, 32.0, 23.5, 5 + i), 0.0, 24, 5 + i)
            m = u.node.inputs[0].links[0].from_node
            link(sep.outputs["X"], m.inputs[2])
            u.node.inputs[1].default_value = 0.5 + 32.0 * i
            uv = node("ShaderNodeCombineXYZ", 24.5, 5 + i)
            link(math_('DIVIDE', u, 1024.0, 24.2, 5.5 + i), uv.inputs[0])
            link(v, uv.inputs[1])
            uv.inputs[2].default_value = 1.0
            look = node("CompositorNodeMapUV", 25, 5 + i)
            link(img.outputs["Image"], look.inputs["Image"])
            link(uv.outputs[0], look.inputs["UV"])
            two.append(look.outputs["Image"])
        mix = node("ShaderNodeMix", 25.5, 5, "Colour Table", data_type='RGBA')
        link(math_('SUBTRACT', sep.outputs["Z"], first, 24, 4.5), mix.inputs[0])
        link(two[0], mix.inputs[6])
        link(two[1], mix.inputs[7])
        c = mix.outputs[2]
    # the screen's colours back into the scene's, for the view transform Standard
    c = convert(c, "sRGB", "Linear Rec.709", 26, 0)
    # a transparent background stays one, as far as nothing glows there
    alpha = node("CompositorNodeSeparateColor", 1, 1)
    link(picture, alpha.inputs[0])
    a = alpha.outputs["Alpha"]
    if over is not None or d["add"]:
        s = node("ShaderNodeSeparateXYZ", 25, 2)
        link(over if over is not None else vec('SCALE', bloom, d["add"] * SCALE, 24, 2), s.inputs[0])
        a = math_('MAXIMUM', a, math_('MAXIMUM', math_('MAXIMUM', s.outputs[0], s.outputs[1], 25.5, 2), s.outputs[2], 26, 2), 26.5, 2, clamp=True)
    parts, whole = node("CompositorNodeSeparateColor", 27, 0), node("CompositorNodeCombineColor", 28, 0)
    link(c, parts.inputs[0])
    for i in range(3):
        link(parts.outputs[i], whole.inputs[i])
    link(a, whole.inputs["Alpha"])
    go.location = (29 * 190, 0)
    link(whole.outputs[0], go.inputs["Image"])
    return tree


# ---------------------------------------------------------------------- in the scene

def node_of(scene):
    tree = scene.compositing_node_group
    return next((n for n in tree.nodes if n.type == 'GROUP' and n.node_tree is not None and n.node_tree.get("cs2_look")), None) \
        if tree is not None else None


def _output(tree):
    outs = [n for n in tree.nodes if n.type == 'GROUP_OUTPUT']
    n = next((n for n in outs if n.is_active_output), outs[0] if outs else None)
    return next((s for s in n.inputs if s.type == 'RGBA'), None) if n is not None else None


def _own_tree(scene):
    tree = bpy.data.node_groups.new("CS2 Look Compositing", "CompositorNodeTree")
    tree["cs2_look_tree"] = 1
    tree.interface.new_socket("Image", in_out='OUTPUT', socket_type='NodeSocketColor')
    layers, out = tree.nodes.new("CompositorNodeRLayers"), tree.nodes.new("NodeGroupOutput")
    layers.scene = scene
    out.location = (700, 0)
    tree.links.new(layers.outputs["Image"], out.inputs[0])
    scene.compositing_node_group = tree
    return tree


def turn_on(context, scene, name):
    from . import browser, cs2data as cd
    path = dict(LOOKS)[name]
    group = next((t for t in bpy.data.node_groups if t.get("cs2_look") == name and t.library is None
                  and t.get("cs2_look_version") == VERSION), None)
    if group is None:
        root = browser.cs2_root(context)
        if not root:
            raise RuntimeError("CS2 wasn't found")
        group = build(name, read(cd.Game.open(root), path))
    tree = scene.compositing_node_group or _own_tree(scene)
    if tree.library is not None:
        raise RuntimeError("the scene's compositor is linked from another file")
    n = node_of(scene)
    if n is None:
        end = _output(tree)
        if end is None or not end.is_linked:
            raise RuntimeError("the scene's compositor has no picture at its output")
        n = tree.nodes.new("CompositorNodeGroup")
        n.name = n.label = "CS2 Look"
        n.width = 200
        n.location = (end.node.location.x - 40, end.node.location.y - 160)
        n.node_tree = group
        source = end.links[0].from_socket
        tree.links.new(source, n.inputs["Image"])
        tree.links.new(n.outputs["Image"], end)
    else:
        n.node_tree = group
    n.inputs["Exposure"].default_value = 2.0 ** scene.cs2studio_look_exposure
    v = scene.view_settings
    if "cs2_look_before" not in scene:
        scene["cs2_look_before"] = {"transform": v.view_transform, "look": v.look, "exposure": v.exposure, "gamma": v.gamma,
                                    "compositing": int(scene.render.use_compositing)}
    v.view_transform = 'Standard'
    v.look = 'None'
    v.exposure, v.gamma = 0.0, 1.0
    scene.render.use_compositing = True
    _tidy()


def turn_off(scene):
    n = node_of(scene)
    tree = scene.compositing_node_group
    if n is not None:
        source = n.inputs["Image"].links[0].from_socket if n.inputs["Image"].is_linked else None
        ends = [l.to_socket for l in n.outputs["Image"].links]
        tree.nodes.remove(n)
        if source is not None:
            for e in ends:
                tree.links.new(source, e)
    if tree is not None and tree.get("cs2_look_tree") and len(tree.nodes) <= 2:
        scene.compositing_node_group = None         # ours, and nothing was added to it
        if tree.users == 0:
            bpy.data.node_groups.remove(tree)
    was = scene.get("cs2_look_before")
    if was is not None:
        v = scene.view_settings
        for key, value in (("view_transform", was["transform"]), ("look", was["look"])):
            try:
                setattr(v, key, value)
            except TypeError:
                pass
        v.exposure, v.gamma = was["exposure"], was["gamma"]
        scene.render.use_compositing = bool(was["compositing"])
        del scene["cs2_look_before"]
    _tidy()


def _tidy():
    """Looks nothing uses any more go, with their tables."""
    for t in [t for t in bpy.data.node_groups if t.get("cs2_look") and t.users == 0 and t.library is None]:
        imgs = [n.image for n in t.nodes if n.type == 'IMAGE' and n.image is not None]
        bpy.data.node_groups.remove(t)
        for i in imgs:
            if i.users == 0:
                bpy.data.images.remove(i)


def _views(context):
    for w in context.window_manager.windows if context.window_manager is not None else ():
        for a in w.screen.areas:
            if a.type == 'VIEW_3D':
                yield a.spaces.active


def _is_on(self):
    return node_of(self) is not None


def _switch(self, value):
    context = bpy.context
    self["cs2_look_error"] = ""
    try:
        if not value:
            turn_off(self)
            if self.get("cs2_look_views"):
                for s in _views(context):
                    s.shading.use_compositor = 'DISABLED'
                del self["cs2_look_views"]
            return
        turn_on(context, self, DEFAULT)
        # to be seen in the viewport too, in Material Preview and Rendered
        for s in _views(context):
            if s.shading.use_compositor == 'DISABLED':
                s.shading.use_compositor = 'ALWAYS'
                self["cs2_look_views"] = 1
    except Exception as e:
        print("CS2 Studio: the look can't be set:", e)
        self["cs2_look_error"] = str(e)


def _exposed(self, context):
    n = node_of(self)
    if n is not None:
        n.inputs["Exposure"].default_value = 2.0 ** self.cs2studio_look_exposure


def draw(layout, context, narrow=False):
    scene = context.scene
    on = scene.cs2studio_game_look
    col = layout.column(align=True) if narrow else layout.box().column(align=True)
    row = col.row(align=True)
    row.prop(scene, "cs2studio_game_look", toggle=True, icon='IMAGE_RGB')
    sub = row.row(align=True)
    sub.active = on
    sub.prop(scene, "cs2studio_look_exposure", slider=True)
    if scene.get("cs2_look_error"):
        r = col.row()
        r.alert = True
        r.label(text=str(scene["cs2_look_error"]), icon='ERROR')
    elif on and scene.view_settings.view_transform != 'Standard':
        r = col.row()
        r.alert = True
        r.label(text="The view transform has to be Standard", icon='ERROR')


def register():
    bpy.types.Scene.cs2studio_game_look = bpy.props.BoolProperty(
        name="CS2 Look", get=_is_on, set=_switch, options=set(),
        description="Finishes the picture in the compositor as CS2 does: bloom, tone curve and gamma. Your own compositor "
                    "nodes stay")
    bpy.types.Scene.cs2studio_look_exposure = bpy.props.FloatProperty(
        name="Exposure", default=0.0, soft_min=-4.0, soft_max=4.0, min=-10.0, max=10.0, options=set(), update=_exposed,
        description="Brighter or darker before the look, in stops. The game sets this by itself")


def unregister():
    del bpy.types.Scene.cs2studio_look_exposure
    del bpy.types.Scene.cs2studio_game_look
