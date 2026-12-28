"""Keeps weapon and hands together in third person, as the game does after it has played its clips (its "snap weapon" and
hand IK). The clips have a marker for each hand on the weapon, wpnHand_R and wpnHand_L: in a finished clip the hands are
exactly there. Where clips are laid over each other, or know nothing of the weapon, they aren't: then the weapon goes to
the right hand and the left arm reaches for its marker. (The program's Grip.cs does the same.)

A clip here is three arrays in the parents' space: positions (F, B, 3), rotations (F, B, 4) as x y z w, scales (F, B)."""

import numpy as np

_BLINDED = {"spine_0": 0.1, "spine_1": 0.25, "spine_2": 0.7, "spine_3": 0.9, "neck_0": 1.0, "head_0": 1.0, "clavicle_L": 1.0,
            "arm_upper_L": 1.0, "clavicle_R": 0.2}


def times(q, r):
    """Quaternion products (x y z w): first r, then q around it."""
    ax, ay, az, aw = np.moveaxis(q, -1, 0)
    bx, by, bz, bw = np.moveaxis(r, -1, 0)
    return np.stack([aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
                     aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz], -1)


def unit(q):
    return q / np.maximum(np.linalg.norm(q, axis=-1, keepdims=True), 1e-12)


def _matrix(pos, rot):
    """(..., 3), (..., 4) -> (..., 4, 4); a point p is seen from the parent as m @ p."""
    x, y, z, w = np.moveaxis(unit(rot), -1, 0)
    m = np.zeros(pos.shape[:-1] + (4, 4))
    m[..., 0, 0], m[..., 0, 1], m[..., 0, 2] = 1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)
    m[..., 1, 0], m[..., 1, 1], m[..., 1, 2] = 2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)
    m[..., 2, 0], m[..., 2, 1], m[..., 2, 2] = 2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)
    m[..., :3, 3] = pos
    m[..., 3, 3] = 1.0
    return m


def _quat(m):
    """The rotations of (F, 4, 4) as x y z w."""
    r = m[..., :3, :3]
    t = np.stack([1 + r[..., 0, 0] - r[..., 1, 1] - r[..., 2, 2], 1 - r[..., 0, 0] + r[..., 1, 1] - r[..., 2, 2],
                  1 - r[..., 0, 0] - r[..., 1, 1] + r[..., 2, 2], 1 + r[..., 0, 0] + r[..., 1, 1] + r[..., 2, 2]], -1)
    a, b, c = r[..., 2, 1] - r[..., 1, 2], r[..., 0, 2] - r[..., 2, 0], r[..., 1, 0] - r[..., 0, 1]
    d, e, f = r[..., 0, 1] + r[..., 1, 0], r[..., 0, 2] + r[..., 2, 0], r[..., 1, 2] + r[..., 2, 1]
    all_ = np.stack([np.stack([t[..., 0], d, e, a], -1), np.stack([d, t[..., 1], f, b], -1),
                     np.stack([e, f, t[..., 2], c], -1), np.stack([a, b, c, t[..., 3]], -1)], -2)
    best = np.argmax(t, -1)
    return unit(np.take_along_axis(all_, best[..., None, None], -2)[..., 0, :])


def _inv(m):
    o = np.zeros_like(m)
    r = np.swapaxes(m[..., :3, :3], -1, -2)
    o[..., :3, :3] = r
    o[..., :3, 3] = -np.einsum("...ij,...j->...i", r, m[..., :3, 3])
    o[..., 3, 3] = 1.0
    return o


def _way(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-9)


def _between(a, b):
    """The shortest turns (matrices without a place) from directions a to b."""
    a, b = _way(a), _way(b)
    d = np.sum(a * b, -1, keepdims=True)
    q = np.concatenate([np.cross(a, b), 1 + d], -1)
    if (d < -0.999999).any():               # the opposite way: around anything across
        axis = _way(np.cross(a, np.where(np.abs(a[..., :1]) < 0.9, [1.0, 0.0, 0.0], [0.0, 1.0, 0.0])))
        q = np.where(d < -0.999999, np.concatenate([axis, np.zeros_like(d)], -1), q)
    return _matrix(np.zeros(a.shape), q)


def _with(m, place):
    m = m.copy()
    m[..., :3, 3] = place
    return m


class Grip:
    """arms, gun: skeletons (vmclip.Skeleton); gun None: empty hands."""

    def __init__(self, arms, gun):
        self.arms, self.gun = arms, gun
        self.b = {n: i for i, n in enumerate(arms.bones)}
        self.left = gun.bones.index("weapon_hand_l") if gun is not None and "weapon_hand_l" in gun.bones else -1

    def held(self, pose):
        """How the weapon lies in the hand in its own pose: a clip whose first picture is it."""
        r, l = self.b["wpnHand_R"], self.b["wpnHand_L"]
        return {"right": _matrix(pose.pos[0, r], pose.rot[0, r]), "left": _matrix(pose.pos[0, l], pose.rot[0, l]),
                "pos": pose.pos[0], "rot": pose.rot[0]}

    def _world(self, pos, rot):
        local = _matrix(pos, rot)
        w = np.empty_like(local)
        for i, p in enumerate(self.arms.parents):
            w[:, i] = w[:, p] @ local[:, i] if p >= 0 else local[:, i]
        return w

    @staticmethod
    def _set(pos, rot, i, m, frames=slice(None)):
        pos[frames, i], rot[frames, i] = m[..., :3, 3], _quat(m)

    def _hangs(self, gpos, grot, bone):
        """Where the bone above `bone` of the weapon is, seen from the hand's weapon bone."""
        chain, p = [], self.gun.parents[bone]
        while p >= 0:
            chain.append(p)
            p = self.gun.parents[p]
        m = np.broadcast_to(np.eye(4), (len(gpos), 4, 4)).copy()
        for i in reversed(chain):
            m = m @ _matrix(gpos[:, i], grot[:, i])
        return m

    def apply(self, pos, rot, gpos, grot, held, fingers, reach, only=None):
        """Changes a clip in place. gpos, grot: the weapon's own bones, or None. held: see held(). fingers: the clip
        doesn't know the weapon, so they come from its own pose too. reach: the left hand belongs on the weapon.
        only: the frames (a mask), None for all."""
        at = np.arange(len(pos)) if only is None else np.nonzero(only)[0]
        if not len(at) or "wpn" not in self.b:
            return
        r, l, wpn, pivot, hr, hl = (self.b[n] for n in ("wpnHand_R", "wpnHand_L", "wpn", "wpnPivot", "hand_R", "hand_L"))
        p, q = pos[at], rot[at]
        right, left = _matrix(p[:, r], q[:, r]), _matrix(p[:, l], q[:, l])
        if held is not None:
            if fingers:
                # made for this weapon after all, or for one that lies the same way: its own fingers are better
                same = (np.linalg.norm(right[:, :3, 3] - held["right"][:3, 3], axis=1) < 0.35) & \
                       (np.abs(np.sum(_quat(right) * _quat(held["right"]), -1)) > 0.998)
                f = [i for n, i in self.b.items() if n.startswith("finger_") and (n.endswith("_R") or self.left >= 0)]
                take = np.nonzero(~same)[0]
                p[np.ix_(take, f)], q[np.ix_(take, f)] = held["pos"][f], held["rot"][f]
            right, left = np.broadcast_to(held["right"], right.shape), np.broadcast_to(held["left"], left.shape)
            p[:, r], q[:, r], p[:, l], q[:, l] = held["pos"][r], held["rot"][r], held["pos"][l], held["rot"][l]
        w = self._world(p, q)
        gun = w[:, hr] @ _inv(right)
        self._set(p, q, wpn, _inv(w[:, pivot]) @ gun)
        if self.left >= 0:
            # a part of its own in the left hand (the lighter, the second pistol or dagger) goes with that hand
            if gpos is not None:
                gp, gq = gpos[at], grot[at]
                to = self._hangs(gp, gq, self.left)
                part = to @ _matrix(gp[:, self.left], gq[:, self.left])
                self._set(gpos, grot, self.left, _inv(to) @ _inv(gun) @ w[:, hl] @ _inv(left) @ part, at)
        elif reach:
            self._reach(p, q, w, gun @ left)
        pos[at], rot[at] = p, q

    def _reach(self, pos, rot, w, target):
        """Upper and lower arm turned so that the left hand is at a place; the elbow stays on its side."""
        u, f, h, s = (self.b[n] for n in ("arm_upper_L", "arm_lower_L", "hand_L", "clavicle_L"))
        a, b, c, t = w[:, u, :3, 3], w[:, f, :3, 3], w[:, h, :3, 3], target[:, :3, 3]
        one, two = np.linalg.norm(b - a, axis=1), np.linalg.norm(c - b, axis=1)
        far = np.linalg.norm(t - a, axis=1)
        way = _way(t - a)
        far = np.clip(far, np.abs(one - two) + 0.01, one + two - 0.01)
        swing = _between(c - a, way)
        turn = lambda m, v: np.einsum("nij,nj->ni", m[:, :3, :3], v)
        elbow, fore = turn(swing, b - a), turn(swing, c - b)
        side = _way(elbow - way * np.sum(elbow * way, 1, keepdims=True))
        x = (one * one + far * far - two * two) / (2 * far)
        bend = way * x[:, None] + side * np.sqrt(np.maximum(0.0, one * one - x * x))[:, None]
        hand = way * far[:, None]
        upper = _with(_between(elbow, bend) @ swing @ _with(w[:, u], 0.0), a)
        lower = _with(_between(fore, hand - bend) @ swing @ _with(w[:, f], 0.0), a + bend)
        self._set(pos, rot, u, _inv(w[:, s]) @ upper)
        self._set(pos, rot, f, _inv(upper) @ lower)
        self._set(pos, rot, h, _inv(lower) @ _with(target, a + hand))

    def catch(self, pos, rot, gpos, grot, held, still):
        """Some of the menu's clips begin with the weapon far away, where the camera doesn't see it yet: it is in the hand
        from the start. still: (positions, rotations) of the weapon's own bones at rest, or None."""
        body = next((self.gun.bones.index(n) for n in ("weapon_hand_r", "weapon_offset", "weapon") if n in self.gun.bones), 0)
        w = self._world(pos, rot)
        at = (w[:, self.b["wpn"]] @ self._hangs(gpos, grot, body) @ _matrix(gpos[:, body], grot[:, body]))[:, :3, 3]
        lost = np.minimum(*(np.linalg.norm(at - w[:, self.b[h], :3, 3], axis=1) for h in ("hand_R", "hand_L"))) >= 40.0
        if not lost.any():
            return
        if still is not None:
            gpos[lost], grot[lost] = still
        self.apply(pos, rot, gpos, grot, held, True, False, lost)

    def hide_lost(self, pos, rot, gpos, grot, gscale):
        """A part for the left hand that is nowhere near it in a clip of the weapon's own: the game doesn't show it there."""
        if self.left < 0:
            return
        w = self._world(pos, rot)
        at = (w[:, self.b["wpn"]] @ self._hangs(gpos, grot, self.left) @ _matrix(gpos[:, self.left], grot[:, self.left]))[:, :3, 3]
        if not (np.linalg.norm(at - w[:, self.b["hand_L"], :3, 3], axis=1) < 12.0).any():
            gscale[:, self.left] = 0.0

    def blind(self, pos, rot, flashed):
        """The game's mask "Flashed": how much of the blinded pose each bone takes over; bones without a number do as the
        one above them."""
        share = np.zeros(len(self.arms.bones))
        for i, n in enumerate(self.arms.bones):
            p = self.arms.parents[i]
            share[i] = _BLINDED.get(n, share[p] if p >= 0 else 0.0)
        k = share[None, :, None]
        to = np.where(np.sum(rot * flashed.rot[:1], -1, keepdims=True) < 0, -flashed.rot[:1], flashed.rot[:1])
        # along the arc, as the program does
        d = np.clip(np.sum(rot * to, -1, keepdims=True), -1.0, 1.0)
        th = np.arccos(d)
        s = np.maximum(np.sin(th), 1e-9)
        arc = np.where(th < 1e-4, rot + (to - rot) * k, (np.sin((1 - k) * th) * rot + np.sin(k * th) * to) / s)
        rot[:] = np.where(k > 0, unit(arc), rot)
        pos[:] = pos + (flashed.pos[:1] - pos) * k

    def spread(self, pos, rot):
        """Both arms straight out to the sides: the T-Pose. (The models rest with their arms halfway down.)"""
        for side, y in (("_L", 1.0), ("_R", -1.0)):
            chain = [self.b.get(n + side) for n in ("arm_upper", "arm_lower", "hand", "finger_middle_0")]
            if None in chain:
                continue
            for a, b in zip(chain, chain[1:]):
                w = self._world(pos, rot)
                place = w[:, a, :3, 3]
                m = _with(_between(w[:, b, :3, 3] - place, np.broadcast_to([0.0, y, 0.0], place.shape)) @ _with(w[:, a], 0.0), place)
                self._set(pos, rot, a, _inv(w[:, self.arms.parents[a]]) @ m)
