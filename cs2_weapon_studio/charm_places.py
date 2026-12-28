"""Where a charm hangs on a weapon: the areas in the weapon model's key values (KeychainMarkup).

An area is a patch of the gun's surface with four corners, for the CS2 or the legacy model, and the bone of the part it
belongs to (body, slide, magazine). The charm's mount lies flat on it, so on an area that faces backwards the charm
faces backwards too. One area of every gun is marked as the place of a charm that wasn't moved.

Points and directions here are the game's: inches on the weapon's model, X along the barrel, Y to its left, Z up.
"""

import numpy as np
from mathutils import Matrix

from . import cs2data as cd
from . import importer

SIDE = np.array((0.0, 1.0, 0.0))


def to_game(v):
    """A point on the weapon object (metres) in the game's inches."""
    return np.asarray(v, float) @ importer._AXES / importer.INCH


class Place:
    """A point on the weapon, the bone it moves with and the direction its surface faces."""

    def __init__(self, point, bone="", out=SIDE):
        self.point, self.bone, self.out = np.asarray(point, float), bone, np.asarray(out, float)


def _unit(v):
    l = float(np.linalg.norm(v))
    return v / l if l > 1e-6 else SIDE


def areas(model, legacy):
    """[(corners (4 x 3), bone, out, is it the default one)] of one of the weapon's two models."""
    text = (model.info.get("m_modelInfo") or {}).get("m_keyValueText") or ""
    if "KeychainMarkup" not in text:
        return []
    out = []
    for a in cd.parse_kv3_text(text).get("KeychainMarkup") or []:
        c = [float(x) for x in a.get("Corners") or []]
        if bool(a.get("LegacyModel")) != bool(legacy) or len(c) < 12:
            continue
        p = np.array(c[:12]).reshape(4, 3)
        out.append((p, str(a.get("BoneName") or ""), _unit(np.cross(p[3] - p[0], p[2] - p[1])), bool(a.get("DefaultLocation"))))
    return [(p, bone, _facing(p.mean(0), bone, way, out) if mark else way, mark) for p, bone, way, mark in out]


def default(model, legacy):
    """The place of a charm that wasn't moved."""
    for corners, bone, out, is_default in areas(model, legacy):
        if is_default:
            return Place(corners.mean(0), bone, out)
    name, att = importer._attachment(model, "keychain", legacy)
    if att is None:
        return Place((0.0, 0.0, 0.0))
    return Place(att[:3, 3], model.attachment_bones().get(name, ""), nearest(model, legacy, att[:3, 3]).out)


def _facing(point, bone, out, every):
    """Where the gun faces at its default place. The game marks it with a patch that can be 0.03 inches small: on the MAG-7 it
    lies on a bevelled edge and faces 30 degrees down, into the side below it. Then the surface it lies on counts."""
    best, far = out, 0.05
    for (a, b, c, d), its, way, is_default in every:
        f = min(float(np.linalg.norm(_closest(point, *t) - point)) for t in ((a, b, c), (b, d, c))) if its == bone and not is_default else 1.0
        if f < far:
            best, far = way, f
    return best if float(best @ out) < 0.966 else out           # 15 degrees


def nearest(model, legacy, point):
    """The area next to a point: the point stays, the bone and the direction are the area's."""
    point = np.asarray(point, float)
    best, far = Place(point), None
    for (a, b, c, d), bone, out, _default in areas(model, legacy):
        for tri in ((a, b, c), (b, d, c)):
            way = _closest(point, *tri) - point
            # the way along the surface counts, not how far the point floats in front of it
            f = float(way @ way) - float(way @ out) ** 2 * 0.95
            if far is None or f < far - 1e-9:
                best, far = Place(point, bone, out), f
    return best


def _closest(p, a, b, c):
    """The point of a triangle next to p (Ericson, Real-Time Collision Detection)."""
    ab, ac, ap = b - a, c - a, p - a
    d1, d2 = ab @ ap, ac @ ap
    if d1 <= 0 and d2 <= 0:
        return a
    bp = p - b
    d3, d4 = ab @ bp, ac @ bp
    if d3 >= 0 and d4 <= d3:
        return b
    vc = d1 * d4 - d3 * d2
    if vc <= 0 and d1 >= 0 and d3 <= 0:
        return a + ab * (d1 / (d1 - d3))
    cp = p - c
    d5, d6 = ab @ cp, ac @ cp
    if d6 >= 0 and d5 <= d6:
        return c
    vb = d5 * d2 - d1 * d6
    if vb <= 0 and d2 >= 0 and d6 <= 0:
        return a + ac * (d2 / (d2 - d6))
    va = d3 * d6 - d5 * d4
    if va <= 0 and d4 - d3 >= 0 and d5 - d6 >= 0:
        return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)))
    k = 1.0 / (va + vb + vc)
    return a + ab * (vb * k) + ac * (vc * k)


def matrix(place):
    """The mount's matrix on the weapon object (metres): X out of the surface, Z as upright as it goes."""
    y = _unit(place.out)
    up = np.array((0.0, 0.0, 1.0)) - y * y[2]
    z = up / np.linalg.norm(up) if up @ up > 1e-4 else np.array((1.0, 0.0, 0.0))
    x = np.cross(y, z)
    m = np.eye(4)
    # the charm's own axes in Blender: X is the game's Y, Y its -X
    b = importer.to_blender(np.stack((y, -x, z))) / importer.INCH
    m[:3, :3] = b.T
    m[:3, 3] = importer.to_blender(place.point)
    return Matrix(m.tolist())
