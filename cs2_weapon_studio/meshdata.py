"""Read meshes, skeleton and attachments from compiled CS2 models (.vmdl_c).

Two storage layouts are handled:
  * older models (the weapons, the StatTrak module): CTRL lists each embedded mesh with its vertex and
    index buffers, each buffer in its own MVTX / MIDX block;
  * newer models (the name tag module): CTRL points at one MBUF block that holds all buffers (VBIB).
Every draw call picks its own vertex and index buffer, so meshes with several buffers come out whole.
Positions stay in inches and Source axes (X forward, Y left, Z up); see importer.to_blender.
Layouts follow ValveResourceFormat (MIT).
"""

import struct

import numpy as np

from . import cs2data as cd
from .sourceio.keyvalues3.binary_keyvalues import read_valve_keyvalue3
from .sourceio.file_utils import MemoryBuffer
from .sourceio.pylib.compression import zstd_decompress


def _kv(data, block):
    _n, o, s = block
    return cd._plain(read_valve_keyvalue3(MemoryBuffer(data[o:o + s])))


# ---------------------------------------------------------------------- buffers

def _decode_buffer(raw, size, count, index, zstd=False, meshopt=None):
    """Raw buffer bytes -> plain (uncompressed) bytes of count * size."""
    from .sourceio.pylib import mesh as pm
    want = size * count
    if zstd:
        raw = zstd_decompress(raw, want)
    if meshopt is None:
        meshopt = len(raw) != want
    if meshopt:
        raw = (pm.decode_index_buffer if index else pm.decode_vertex_buffer)(bytes(raw), size, count)
    return bytes(raw)


def _ctrl_buffers(data, blocks, desc, index):
    _n, o, s = blocks[desc["m_nBlockIndex"]]
    size, count = desc["m_nElementSizeInBytes"], desc["m_nElementCount"]
    raw = _decode_buffer(data[o:o + s], size, count, index, bool(desc.get("m_bCompressedZSTD")),
                         bool(desc.get("m_bMeshoptCompressed")))
    fields = [(f["m_pSemanticName"].upper(), f["m_nSemanticIndex"], f["m_Format"], f["m_nOffset"])
              for f in desc.get("m_inputLayoutFields") or []]
    return {"raw": raw, "size": size, "count": count, "fields": fields}


def _vbib_buffers(block_bytes):
    """MBUF / VBIB block -> (vertex buffers, index buffers)."""
    b = block_bytes
    v_off, v_count, i_off, i_count = struct.unpack_from("<4I", b, 0)

    def one(at, index):
        count, size_raw, a_off, a_count, d_off, d_size = struct.unpack_from("<IIIIIi", b, at)
        zstd = bool(size_raw & 0x8000000)
        size = size_raw & 0x3FFFFFF
        fields = []
        for j in range(a_count):
            p = at + 8 + a_off + j * 56
            name = b[p:p + 32].split(b"\0")[0].decode("ascii", "replace").upper()
            si, fmt, off = struct.unpack_from("<iII", b, p + 32)
            fields.append((name, si, fmt, off))
        start = at + 16 + d_off
        raw = _decode_buffer(b[start:start + d_size], size, count, index, zstd)
        return {"raw": raw, "size": size, "count": count, "fields": fields}

    vbs = [one(v_off + k * 24, False) for k in range(v_count)]
    ibs = [one(8 + i_off + k * 24, True) for k in range(i_count)]
    return vbs, ibs


def _old_normals(b):
    """Normals of two bytes: the signs of z and of the tangent's side are folded into x and y, which lie in an octant."""
    x, y = b[:, 0].astype(np.float64) - 128.0, b[:, 1].astype(np.float64) - 128.0
    down = x < 0
    x, y = np.where(down, -x - 1.0, x) - 64.0, np.where(y < 0, -y - 1.0, y) - 64.0
    left, back = x < 0, y < 0
    x, y = np.where(left, -x - 1.0, x) / 63.0, np.where(back, -y - 1.0, y) / 63.0
    v = np.stack([np.where(left, -x, x), np.where(back, -y, y), np.where(down, x + y - 1.0, 1.0 - x - y)], -1)
    return v / np.maximum(np.linalg.norm(v, axis=1, keepdims=True), 1e-9)


def _vertex_arrays(vb):
    raw, stride, n = vb["raw"], vb["size"], vb["count"]
    out = {"positions": None, "uv0": None, "uv1": None, "normals": None, "bone_idx": None, "bone_w": None}
    for sem, si, fmt, off in vb["fields"]:
        if sem == "POSITION" and fmt == 6:                     # R32G32B32_FLOAT
            out["positions"] = np.ndarray((n, 3), np.float32, raw, off, (stride, 4)).astype(np.float64)
        elif sem == "TEXCOORD" and si in (0, 1):
            uv = cd._decode_uv(raw, n, stride, off, fmt).astype(np.float64)
            uv[:, 1] = 1.0 - uv[:, 1]                          # Source V points down
            out["uv%d" % si] = uv
        elif sem == "NORMAL" and si == 0 and fmt == 42:        # R32_UINT compressed tangent frame
            out["normals"] = cd._decode_tangent_frame(
                np.ndarray((n,), np.uint32, raw, off, (stride,)).copy()).astype(np.float64)
        elif sem == "NORMAL" and si == 0 and fmt == 28:        # the older packing, two bytes each for normal and tangent
            out["normals"] = _old_normals(np.ndarray((n, 2), np.uint8, raw, off, (stride, 1)))
        elif sem == "BLENDINDICES" and si == 0:
            # indices into the mesh's own bone list (MDAT m_skeleton.m_bones)
            if fmt == 30:                                      # R8G8B8A8_UINT
                out["bone_idx"] = np.ndarray((n, 4), np.uint8, raw, off, (stride, 1)).astype(np.int32)
            elif fmt == 12:                                    # R16G16B16A16_UINT
                out["bone_idx"] = np.ndarray((n, 4), np.uint16, raw, off, (stride, 2)).astype(np.int32)
        elif sem in ("BLENDWEIGHT", "BLENDWEIGHTS") and si == 0:
            if fmt == 28:                                      # R8G8B8A8_UNORM
                out["bone_w"] = np.ndarray((n, 4), np.uint8, raw, off, (stride, 1)).astype(np.float32) / 255.0
            elif fmt == 11:                                    # R16G16B16A16_UNORM
                out["bone_w"] = np.ndarray((n, 4), np.uint16, raw, off, (stride, 2)).astype(np.float32) / 65535.0
    if out["bone_idx"] is not None and out["bone_w"] is None:
        # rigid skinning (CS2 weapons): one bone per vertex
        out["bone_w"] = np.zeros((n, 4), np.float32)
        out["bone_w"][:, 0] = 1.0
    if out["positions"] is None:
        raise ValueError("vertex buffer has no float positions")
    return out


# ---------------------------------------------------------------------- model

class Model:
    """A compiled model: its embedded meshes, skeleton (bind pose) and attachments."""

    def __init__(self, data):
        self.data = data
        self.blocks = cd.resource_block_list(data)
        names = [b[0] for b in self.blocks]
        if "CTRL" not in names:
            raise ValueError("model has no embedded meshes")
        self.ctrl = _kv(data, self.blocks[names.index("CTRL")])
        self.info = _kv(data, self.blocks[len(names) - 1 - names[::-1].index("DATA")])
        self._meshes = {}
        for e in self.ctrl.get("embedded_meshes") or []:
            name = e.get("m_Name", e.get("name", ""))
            self._meshes[name] = e

    @property
    def mesh_names(self):
        return list(self._meshes)

    # -- mesh

    def _mesh_parts(self, e):
        """(MDAT kv, vertex buffers, index buffers) of one embedded mesh."""
        if "m_vertexBuffers" in e:                              # older layout
            mdat = _kv(self.data, self.blocks[e["m_nDataBlock"]])
            vbs = [_ctrl_buffers(self.data, self.blocks, d, False) for d in e["m_vertexBuffers"]]
            ibs = [_ctrl_buffers(self.data, self.blocks, d, True) for d in e["m_indexBuffers"]]
        else:                                                   # newer layout (MBUF / VBIB)
            mdat = _kv(self.data, self.blocks[e["data_block"]])
            _n, o, s = self.blocks[e["vbib_block"]]
            vbs, ibs = _vbib_buffers(self.data[o:o + s])
        return mdat, vbs, ibs

    def mdat(self, name=None):
        e = self._meshes[name] if name else next(iter(self._meshes.values()))
        return self._mesh_parts(e)[0]

    def mesh(self, name=None):
        """One embedded mesh (the first one if name is None), merged over all its draw calls.

        Returns dict(positions (N,3) inches/Source axes, normals (N,3) or None, uv0/uv1 (N,2) with V up
        or None, triangles (M,3), tri_material (M,), materials [vmat paths])."""
        if name is None:
            e = next(iter(self._meshes.values()))
        elif name in self._meshes:
            e = self._meshes[name]
        else:
            raise ValueError("mesh '%s' not found (model has: %s)" % (name, ", ".join(self._meshes)))
        mdat, vbs, ibs = self._mesh_parts(e)
        base = []
        total = 0
        for k, vb in enumerate(vbs):
            base.append(total)
            total += vb["count"]

        used_vb = set()
        tris, mats, mat_names = [], [], []
        for so in mdat.get("m_sceneObjects") or []:
            for dc in so.get("m_drawCalls") or []:
                if dc.get("m_nPrimitiveType", "RENDER_PRIM_TRIANGLES") != "RENDER_PRIM_TRIANGLES":
                    continue
                vbi = ((dc.get("m_vertexBuffers") or [{}])[0]).get("m_hBuffer", 0)
                ibd = dc.get("m_indexBuffer") or {}
                ibi = ibd.get("m_hBuffer", 0)
                ib = ibs[ibi]
                isize = ib["size"]
                idx = np.frombuffer(ib["raw"], np.uint16 if isize == 2 else np.uint32).astype(np.int64)
                start = dc["m_nStartIndex"] + ibd.get("m_nBindOffsetBytes", 0) // isize
                seg = idx[start:start + dc["m_nIndexCount"]] + dc.get("m_nBaseVertex", 0) + base[vbi]
                used_vb.add(vbi)
                mat = str(dc.get("m_material", "")).split(":", 1)[-1].strip('"')
                if mat not in mat_names:
                    mat_names.append(mat)
                t = seg[:len(seg) // 3 * 3].reshape(-1, 3)
                tris.append(t)
                mats.append(np.full(len(t), mat_names.index(mat), np.int32))

        out = {"positions": [], "normals": [], "uv0": [], "uv1": [], "bone_idx": [], "bone_w": []}
        have = {"normals": True, "uv0": True, "uv1": True, "bone_idx": True, "bone_w": True}
        arrays = [_vertex_arrays(vb) for vb in vbs]
        # a part without the second UV map (the Nova's shells) doesn't take it away from the rest: stickers are
        # placed on it
        for key in ("uv0", "uv1"):
            if any(arrays[k][key] is not None for k in used_vb):
                for a, vb in zip(arrays, vbs):
                    if a[key] is None:
                        a[key] = np.zeros((vb["count"], 2))
        for k, vb in enumerate(vbs):
            a = arrays[k]
            n = vb["count"]
            out["positions"].append(a["positions"])
            for key, width in (("normals", 3), ("uv0", 2), ("uv1", 2), ("bone_idx", 4), ("bone_w", 4)):
                if a[key] is None:
                    if k in used_vb:
                        have[key] = False
                    a[key] = np.zeros((n, width))
                out[key].append(a[key])
        res = {k: np.concatenate(v) for k, v in out.items()}
        for key, ok in have.items():
            if not ok:
                res[key] = None
        res["triangles"] = np.concatenate(tris) if tris else np.zeros((0, 3), np.int64)
        res["tri_material"] = np.concatenate(mats) if mats else np.zeros(0, np.int32)
        res["materials"] = mat_names
        # bone_idx values index this list (the mesh's render skeleton), not the model skeleton
        res["bone_names"] = [b.get("m_boneName", "") for b in (mdat.get("m_skeleton") or {}).get("m_bones") or []]
        return res

    # -- skeleton / attachments

    def bone_matrices(self):
        """{bone name: 4x4 bind-pose matrix in model space}."""
        sk = self.info.get("m_modelSkeleton") or {}
        names = sk.get("m_boneName") or []
        parents = sk.get("m_nParent") or []
        pos = sk.get("m_bonePosParent") or []
        rot = sk.get("m_boneRotParent") or []
        out = {}
        mats = []
        for i, name in enumerate(names):
            local = _matrix(pos[i], rot[i])
            p = parents[i] if i < len(parents) else -1
            m = mats[p] @ local if 0 <= p < len(mats) else local
            mats.append(m)
            out[name] = m
        return out

    def attachments(self):
        """{attachment name: 4x4 matrix in model space (inches, Source axes)}."""
        bones = self.bone_matrices()
        out = {}
        for e in self._meshes.values():
            mdat = self._mesh_parts(e)[0]
            for a in mdat.get("m_attachments") or []:
                v = a.get("value") or {}
                name = v.get("m_name") or a.get("key")
                if not name or name in out:
                    continue
                n = max(1, int(v.get("m_nInfluences", 1)))
                # weapon attachments have a single influence; blend positions if there are more
                m = np.zeros((4, 4))
                total = 0.0
                for k in range(n):
                    w = float((v.get("m_influenceWeights") or [1.0])[k])
                    bone = (v.get("m_influenceNames") or [""])[k]
                    local = _matrix(v["m_vInfluenceOffsets"][k], v["m_vInfluenceRotations"][k])
                    parent = bones.get(bone, np.eye(4))
                    m += w * (parent @ local)
                    total += w
                    if k == 0:
                        rot_m = parent @ local
                m = m / total if total else m
                m[:3, :3] = rot_m[:3, :3]
                out[name] = m
            break     # every mesh of a model carries the same attachment list
        return out

    def attachment_bones(self):
        """{attachment name: the bone it hangs on (its first influence)}."""
        out = {}
        for e in self._meshes.values():
            for a in self._mesh_parts(e)[0].get("m_attachments") or []:
                v = a.get("value") or {}
                name = v.get("m_name") or a.get("key")
                if name and name not in out:
                    out[name] = ((v.get("m_influenceNames") or [""])[0]) or ""
            break
        return out


def _matrix(pos, quat):
    x, y, z, w = (list(quat) + [0, 0, 0, 1])[:4]
    m = np.eye(4)
    m[:3, :3] = [
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
    ]
    m[:3, 3] = pos[:3]
    return m
