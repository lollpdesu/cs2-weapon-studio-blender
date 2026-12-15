"""Fit the CS2 Studio workspace template to the user's window.

A sidebar that is even one pixel wider than its area is not drawn at all, and a sidebar's width can't be set from
Python. So the widths are written into a copy of the template file before it is appended: the area edges (ScrVert)
and the sidebars' sizes (ARegion.sizex) are found through the file's own struct descriptions (SDNA).

The template was laid out in a 2560 px window: its areas have the column edges 573 / 2001, the rail edges 193 / 2174
and the bar edges 1075 / 1079, in the screen rectangle x 0..2559, y 21..1343.
"""

import os
import re
import struct

SCREEN = b"SRCS2 Studio"
T_W, T_BOTTOM, T_TOP = 2559, 21, 1343
X_LEFT, X_LEFT_RAIL, X_RIGHT, X_RIGHT_RAIL = 573, 193, 2001, 2174
Y_LEFT, Y_RIGHT = 1075, 1079
TEXT_EDITOR, SIDEBAR = 9, 4

# sizes in unscaled pixels: columns, rails, bars (a narrow or low window gets less)
LEFT, RIGHT, LEFT_RAIL, RIGHT_RAIL, LEFT_BAR, RIGHT_BAR = 570, 555, 190, 170, 306, 262


class _Blend:
    """The few parts of a .blend file (Blender 5 layout, not compressed) this needs."""

    def __init__(self, buf):
        if bytes(buf[:9]) != b"BLENDER17":
            raise ValueError("unknown template format")
        self.buf, pos = buf, 17
        self.blocks, self.by_ptr = [], {}
        while True:
            code, _sdna, old, size, _n = struct.unpack_from("<4siQqq", buf, pos)
            block = (code.rstrip(b"\0"), pos + 32, size)
            self.blocks.append(block)
            self.by_ptr[old] = block
            pos += 32 + size
            if code == b"ENDB":
                break
        _c, start, size = next(b for b in self.blocks if b[0] == b"DNA1")
        self._read_dna(bytes(buf[start:start + size]))

    def _read_dna(self, d):
        pos = 4

        def strings(pos, tag):
            assert d[pos:pos + 4] == tag
            n, = struct.unpack_from("<i", d, pos + 4)
            pos += 8
            out = []
            for _ in range(n):
                e = d.index(b"\0", pos)
                out.append(d[pos:e].decode())
                pos = e + 1
            return out, (pos + 3) & ~3
        names, pos = strings(pos, b"NAME")
        types, pos = strings(pos, b"TYPE")
        assert d[pos:pos + 4] == b"TLEN"
        sizes = struct.unpack_from("<%dh" % len(types), d, pos + 4)
        pos = (pos + 4 + 2 * len(types) + 3) & ~3
        assert d[pos:pos + 4] == b"STRC"
        n, = struct.unpack_from("<i", d, pos + 4)
        pos += 8
        self.fields = {}
        for _ in range(n):
            t, count = struct.unpack_from("<hh", d, pos)
            pos += 4
            off, out = 0, {}
            for _f in range(count):
                ft, fn = struct.unpack_from("<hh", d, pos)
                pos += 4
                name = names[fn]
                size = 8 if name.startswith(("*", "(*")) else sizes[ft]
                for m in re.findall(r"\[(\d+)\]", name):
                    size *= int(m)
                out[re.sub(r"[*()]|\[.*", "", name)] = off
                off += size
            self.fields[types[t]] = out

    def get(self, base, struct_name, field, fmt):
        return struct.unpack_from("<" + fmt, self.buf, base + self.fields[struct_name][field])

    def listbase(self, base, struct_name, field):
        ptr = self.get(base, struct_name, field, "Q")[0]
        while ptr:
            pos = self.by_ptr[ptr][1]
            yield pos
            ptr = struct.unpack_from("<Q", self.buf, pos)[0]       # Link.next


def layout(width, height, scale):
    """(left, right, left rail, right rail, left bar, right bar) in pixels for a window of this size and UI scale."""
    left, right = min(LEFT * scale, 0.28 * width), min(RIGHT * scale, 0.27 * width)
    return (left, right, min(LEFT_RAIL * scale, 0.35 * left), min(RIGHT_RAIL * scale, 0.35 * right),
            min(LEFT_BAR * scale, 0.45 * height), min(RIGHT_BAR * scale, 0.45 * height))


def fitted(template, out, width, height, scale):
    """Write a copy of the template laid out for a window (width of the window, height of its area space, UI scale)."""
    with open(template, "rb") as f:
        buf = bytearray(f.read())
    b = _Blend(buf)
    left, right, lrail, rrail, lbar, rbar = layout(width, height, scale)
    fx, fy = T_W / (width - 1.0), (T_TOP - T_BOTTOM) / float(height)
    xs = {X_LEFT: round((left + 3) * fx), X_LEFT_RAIL: round((lrail + 3) * fx),
          X_RIGHT: T_W - round((right + 3) * fx), X_RIGHT_RAIL: T_W - round((right - rrail) * fx)}
    ys = {Y_LEFT: T_TOP - round((lbar + 2) * fy), Y_RIGHT: T_TOP - round((rbar + 2) * fy)}
    name = b.fields["ID"]["name"]
    for code, pos, _size in b.blocks:
        if code != b"SN" or not bytes(buf[pos + name:pos + name + 64]).startswith(SCREEN + b"\0"):
            continue
        edges = {}
        for a in b.listbase(pos, "bScreen", "areabase"):
            if b.get(a, "ScrArea", "spacetype", "b")[0] != TEXT_EDITOR:
                continue
            x0, x1 = (b.get(b.by_ptr[b.get(a, "ScrArea", v, "Q")[0]][1], "ScrVert", "vec", "hh")[0]
                      for v in ("v1", "v3"))
            for r in b.listbase(a, "ScrArea", "regionbase"):
                if b.get(r, "ARegion", "regiontype", "h")[0] == SIDEBAR:
                    edges[r] = (xs.get(x0, x0), xs.get(x1, x1))
        for v in b.listbase(pos, "bScreen", "vertbase"):
            x, y = b.get(v, "ScrVert", "vec", "hh")
            struct.pack_into("<hh", buf, v + b.fields["ScrVert"]["vec"], xs.get(x, x), ys.get(y, y))
        for r, (x0, x1) in edges.items():
            # a few pixels narrower than the area: rounding must never make it wider
            size = max(40, int(((x1 - x0) / fx - 5) / scale) - 1)
            struct.pack_into("<h", buf, r + b.fields["ARegion"]["sizex"], size)
    os.makedirs(os.path.dirname(out), exist_ok=True)
    with open(out, "wb") as f:
        f.write(buf)
    return out
