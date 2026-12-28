"""The game's Panorama fonts (game/csgo/panorama/fonts/*.uifont).

A .uifont file is a protobuf package (field 1 = version 1, repeated field 2 = encrypted font file, its field 1 = the
bytes). Each entry is AES-256: the first 16 bytes ECB-decrypted give the IV, the rest is CBC with PKCS7 padding. The
plain text is another protobuf: field 1 = file name, field 2 = the OpenType / TrueType data. (Format and key as read
by Source 2 Viewer, ValveResourceFormat/ValveFont/UIFontFilePackage.cs.) The cipher runs on every block at once in
numpy, a font of 100 kB takes a few milliseconds."""

import numpy as np

_KEY = bytes((0x13, 0xE6, 0x21, 0x14, 0xC7, 0xFA, 0x3C, 0xB9, 0x3E, 0x86, 0xF4, 0x76, 0xF6, 0xB3, 0x2C, 0x20,
              0x4D, 0x82, 0xA4, 0x19, 0xAF, 0xF3, 0x13, 0xAE, 0xBB, 0xA1, 0xAF, 0x92, 0xE7, 0xA0, 0xAC, 0x8D))


def _sbox():
    sbox = [0] * 256
    p = q = 1
    while True:
        p = (p ^ ((p << 1) & 0xFF) ^ (0x1B if p & 0x80 else 0)) & 0xFF
        q ^= q << 1
        q ^= q << 2
        q ^= q << 4
        q &= 0xFF
        if q & 0x80:
            q ^= 0x09
        x = q ^ ((q << 1) | (q >> 7)) & 0xFF ^ ((q << 2) | (q >> 6)) & 0xFF ^ ((q << 3) | (q >> 5)) & 0xFF \
            ^ ((q << 4) | (q >> 4)) & 0xFF
        sbox[p] = (x ^ 0x63) & 0xFF
        if p == 1:
            break
    sbox[0] = 0x63
    return sbox


_S = _sbox()
_INV_S = np.zeros(256, np.uint8)
for _i, _v in enumerate(_S):
    _INV_S[_v] = _i


def _xt(a):
    return ((a << 1) ^ (0x1B if a & 0x80 else 0)) & 0xFF


def _mul(a, b):
    r = 0
    while b:
        if b & 1:
            r ^= a
        a = _xt(a)
        b >>= 1
    return r


_M = {k: np.array([_mul(a, k) for a in range(256)], np.uint8) for k in (9, 11, 13, 14)}


def _round_keys(key):
    w = [list(key[i:i + 4]) for i in range(0, 32, 4)]
    rcon = 1
    for i in range(8, 60):
        t = list(w[i - 1])
        if i % 8 == 0:
            t = t[1:] + t[:1]
            t = [_S[b] for b in t]
            t[0] ^= rcon
            rcon = _xt(rcon)
        elif i % 8 == 4:
            t = [_S[b] for b in t]
        w.append([a ^ b for a, b in zip(w[i - 8], t)])
    return [np.array(sum(w[r * 4:r * 4 + 4], []), np.uint8) for r in range(15)]


_RK = _round_keys(_KEY)
# state byte i = row (i % 4), column (i // 4); inverse ShiftRows moves row r right by r columns
_SRC = np.array([((i // 4 - i % 4) % 4) * 4 + i % 4 for i in range(16)])     # where each byte comes from


def _decrypt_blocks(blocks):
    """AES-256 inverse cipher on an (n, 16) uint8 array."""
    s = blocks ^ _RK[14]
    for r in range(13, -1, -1):
        s = _INV_S[s[:, _SRC]]
        s = s ^ _RK[r]
        if r:
            c = s.reshape(-1, 4, 4)
            a0, a1, a2, a3 = c[:, :, 0], c[:, :, 1], c[:, :, 2], c[:, :, 3]
            out = np.empty_like(c)
            out[:, :, 0] = _M[14][a0] ^ _M[11][a1] ^ _M[13][a2] ^ _M[9][a3]
            out[:, :, 1] = _M[9][a0] ^ _M[14][a1] ^ _M[11][a2] ^ _M[13][a3]
            out[:, :, 2] = _M[13][a0] ^ _M[9][a1] ^ _M[14][a2] ^ _M[11][a3]
            out[:, :, 3] = _M[11][a0] ^ _M[13][a1] ^ _M[9][a2] ^ _M[14][a3]
            s = out.reshape(-1, 16)
    return s


def _varint(b, p):
    r = s = 0
    while True:
        c = b[p]
        p += 1
        r |= (c & 0x7F) << s
        s += 7
        if not c & 0x80:
            return r, p


def _fields(b):
    p, out = 0, []
    while p < len(b):
        key, p = _varint(b, p)
        f, wt = key >> 3, key & 7
        if wt == 0:
            v, p = _varint(b, p)
        elif wt == 2:
            n, p = _varint(b, p)
            v = bytes(b[p:p + n])
            p += n
        elif wt == 5:
            v, p = b[p:p + 4], p + 4
        elif wt == 1:
            v, p = b[p:p + 8], p + 8
        else:
            raise ValueError("unsupported protobuf wire type %d" % wt)
        out.append((f, v))
    return out


def _decrypt(blob):
    data = np.frombuffer(blob, np.uint8)
    iv = _decrypt_blocks(data[:16].reshape(1, 16))[0]
    ct = data[16:].reshape(-1, 16)
    plain = _decrypt_blocks(ct)
    plain ^= np.vstack([iv[None, :], ct[:-1]])
    out = plain.tobytes()
    pad = out[-1]
    if not 1 <= pad <= 16:
        raise ValueError("bad padding")
    return out[:-pad]


def fonts(path):
    """{file name: font bytes} of a .uifont file."""
    with open(path, "rb") as f:
        raw = f.read()
    out = {}
    top = _fields(raw)
    if not top or top[0] != (1, 1):
        raise ValueError("not a version 1 .uifont package")
    for field, entry in top:
        if field != 2:
            continue
        blob = next(v for f, v in _fields(entry) if f == 1)
        inner = dict(_fields(_decrypt(blob)))
        out[inner[1].decode("utf-8", "replace")] = inner[2]
    return out
