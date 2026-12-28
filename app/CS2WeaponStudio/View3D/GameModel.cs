using System.Numerics;
using System.Runtime.InteropServices;
using ValveKeyValue;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.ResourceTypes;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>A vertex as the renderer takes it: positions in inches, Source axes (X forward, Y left, Z up), V pointing down.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct Vertex
{
    public Vector3 Pos, Normal;
    public Vector4 Tangent;
    public Vector2 Uv0, Uv1;
    public uint Bones, Weights;         // four bytes each
    public const int Size = 64;
}

/// <summary>A run of triangles with one material.</summary>
public sealed record MeshPart(string Material, int Start, int Count);

/// <summary>A mesh on the CPU, ready to upload. BoneNames is what the vertices' bone indices refer to.</summary>
public sealed class MeshData
{
    public Vertex[] Vertices = [];
    public int[] Indices = [];
    public List<MeshPart> Parts = new();
    public string[] BoneNames = [];
    public Vector3 Min, Max;

    public void UpdateBounds()
    {
        Min = new(float.MaxValue);
        Max = new(float.MinValue);
        foreach (var i in Indices)
        {
            Min = Vector3.Min(Min, Vertices[i].Pos);
            Max = Vector3.Max(Max, Vertices[i].Pos);
        }
    }

    /// <summary>The same mesh at another place, all of it on one bone.</summary>
    public MeshData At(Matrix4x4 place, string bone)
    {
        var m = new MeshData { Vertices = (Vertex[])Vertices.Clone(), Indices = Indices, Parts = Parts, BoneNames = [bone] };
        for (int i = 0; i < m.Vertices.Length; i++)
        {
            ref var v = ref m.Vertices[i];
            v.Pos = Vector3.Transform(v.Pos, place);
            v.Normal = One(Vector3.TransformNormal(v.Normal, place));
            v.Tangent = new(One(Vector3.TransformNormal(new(v.Tangent.X, v.Tangent.Y, v.Tangent.Z), place)), v.Tangent.W);
            (v.Bones, v.Weights) = (0, 255);
        }
        if (m.Indices.Length > 0) m.UpdateBounds();
        return m;
        static Vector3 One(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : v;
    }

    /// <summary>Several meshes of a model as one; their bones by name.</summary>
    public static MeshData Merge(IReadOnlyList<MeshData> all)
    {
        if (all.Count == 1) return all[0];
        var m = new MeshData();
        var bones = new List<string>();
        var verts = new List<Vertex>();
        var idx = new List<int>();
        foreach (var d in all)
        {
            int at = verts.Count, start = idx.Count;
            var map = d.BoneNames.Select(b => { int i = bones.IndexOf(b); if (i < 0) { i = bones.Count; bones.Add(b); } return (uint)i; }).ToArray();
            foreach (var v in d.Vertices)
            {
                var n = v;
                uint b = 0;
                for (int k = 0; k < 4; k++) if ((v.Bones >> 8 * k & 255) is var o && o < map.Length) b |= map[o] << 8 * k;
                n.Bones = b;
                verts.Add(n);
            }
            foreach (var i in d.Indices) idx.Add(i + at);
            foreach (var p in d.Parts) m.Parts.Add(p with { Start = p.Start + start });
        }
        (m.Vertices, m.Indices, m.BoneNames) = (verts.ToArray(), idx.ToArray(), bones.ToArray());
        if (m.Indices.Length > 0) m.UpdateBounds();
        return m;
    }

    /// <summary>The same mesh with only the triangles that pass (material, first index in Indices).</summary>
    public MeshData Where(Func<string, int, bool> keep)
    {
        var m = new MeshData { Vertices = Vertices, BoneNames = BoneNames };
        var idx = GC.AllocateUninitializedArray<int>(Indices.Length);
        int n = 0;
        foreach (var p in Parts)
        {
            int start = n;
            for (int t = p.Start; t < p.Start + p.Count; t += 3)
                if (keep(p.Material, t)) { idx[n++] = Indices[t]; idx[n++] = Indices[t + 1]; idx[n++] = Indices[t + 2]; }
            if (n > start) m.Parts.Add(new MeshPart(p.Material, start, n - start));
        }
        m.Indices = n == idx.Length ? idx : idx.AsSpan(0, n).ToArray();
        if (m.Indices.Length > 0) m.UpdateBounds();
        return m;
    }
}

/// <summary>A sticker slot of a weapon model (its StickerMarkup): the centre sits at UV (0.5 + X, 0.5 + Y) of the second UV map
/// (V down), the sticker covers 1 / Scale of it, Rotation in degrees.</summary>
public sealed record SlotPlace(int Index, bool Legacy, bool Deprecated, float X, float Y, float Scale, float Rotation, string Identifier);

/// <summary>A compiled model of the game: meshes, bones (bind pose), attachments and sticker slots.</summary>
public sealed class GameModel
{
    readonly Model _model;
    readonly List<(string Name, Mesh Mesh)> _meshes = new();

    public string[] BoneNames { get; }
    public int[] BoneParents { get; }
    /// <summary>Bind pose in model space (row vectors: p' = p * M).</summary>
    public Matrix4x4[] Bind { get; }
    public Matrix4x4[] BindLocal { get; }
    public IReadOnlyList<string> MeshNames => _meshes.Select(m => m.Name).ToList();
    public KVObject Info { get; }

    GameModel(Resource r)
    {
        _model = (Model)r.DataBlock!;
        Info = _model.Data;
        foreach (var m in _model.GetEmbeddedMeshes()) _meshes.Add((m.Name, m.Mesh));
        var sk = Info.Get("m_modelSkeleton");
        BoneNames = sk.List("m_boneName").Select(x => x.ToString()).ToArray();
        BoneParents = sk.List("m_nParent").Select(x => (int)Kv.AsNum(x, -1)).ToArray();
        var pos = sk.List("m_bonePosParent").Select(Kv.Floats).ToArray();
        var rot = sk.List("m_boneRotParent").Select(Kv.Floats).ToArray();
        Bind = new Matrix4x4[BoneNames.Length];
        BindLocal = new Matrix4x4[BoneNames.Length];
        for (int i = 0; i < BoneNames.Length; i++)
        {
            BindLocal[i] = Pose(pos[i], rot[i]);
            int p = BoneParents[i];
            Bind[i] = p >= 0 && p < i ? BindLocal[i] * Bind[p] : BindLocal[i];
        }
    }

    public static Matrix4x4 Pose(float[] pos, float[] quat)
    {
        var m = Matrix4x4.CreateFromQuaternion(quat.Length >= 4 ? Quaternion.Normalize(new(quat[0], quat[1], quat[2], quat[3])) : Quaternion.Identity);
        m.Translation = pos.Length >= 3 ? new(pos[0], pos[1], pos[2]) : default;
        return m;
    }

    public static GameModel Load(GameFiles game, string path, bool perfectWorld = false) =>
        new(Kv.Open(game, path, perfectWorld) ?? throw new FileNotFoundException("model not found: " + path));

    /// <summary>The looks of a model: groups with one material for each of the default ones, in their order.</summary>
    public IReadOnlyList<(string Name, string[] Materials)> Looks => _looks ??= Looks_(Info).ToList();
    IReadOnlyList<(string, string[])>? _looks;
    static IEnumerable<(string, string[])> Looks_(KVObject? info) => info.List("m_materialGroups").Select(g => (g.Str("m_name"), g.List("m_materials").Select(m => Kv.Path(m.ToString())).ToArray()));

    /// <summary>The same without the rest of the model.</summary>
    public static List<(string Name, string[] Materials)> Groups(GameFiles game, string path)
    {
        using var r = Kv.Open(game, path);
        return r?.DataBlock is Model m ? Looks_(m.Data).ToList() : [];
    }

    public MeshData Mesh(string? name = null)
    {
        var (_, mesh) = name == null ? _meshes[0] : _meshes.FirstOrDefault(m => m.Name == name);
        if (mesh == null) throw new InvalidDataException($"mesh {name} not found (model has {string.Join(", ", MeshNames)})");
        var vbib = mesh.VBIB;
        var d = new MeshData { BoneNames = mesh.Data.Get("m_skeleton").List("m_bones").Select(b => b.Str("m_boneName")).ToArray() };
        // everything in arrays of just the right size: a gun has megabytes of this
        var starts = new int[vbib.VertexBuffers.Count];
        for (int i = 1; i < starts.Length; i++) starts[i] = starts[i - 1] + (int)vbib.VertexBuffers[i - 1].ElementCount;
        d.Vertices = new Vertex[starts.Length == 0 ? 0 : starts[^1] + (int)vbib.VertexBuffers[^1].ElementCount];
        for (int i = 0; i < starts.Length; i++) Vertices(vbib.VertexBuffers[i], d.Vertices.AsSpan(starts[i], (int)vbib.VertexBuffers[i].ElementCount));
        var byMat = new List<(string Mat, List<(int Buffer, int Start, int Count, int Offset)> Runs)>();
        foreach (var so in mesh.Data.List("m_sceneObjects"))
            foreach (var dc in so.List("m_drawCalls"))
            {
                if (dc.Str("m_nPrimitiveType", "RENDER_PRIM_TRIANGLES") is not ("RENDER_PRIM_TRIANGLES" or "5")) continue;
                int vb = (int)(dc.List("m_vertexBuffers").FirstOrDefault()?.Num("m_hBuffer") ?? 0);
                var ibd = dc.Get("m_indexBuffer");
                var ib = vbib.IndexBuffers[(int)ibd.Num("m_hBuffer")];
                int size = (int)ib.ElementSizeInBytes, buffer = (int)ibd.Num("m_hBuffer");
                int start = (int)dc.Num("m_nStartIndex") + (int)ibd.Num("m_nBindOffsetBytes") / size, count = (int)dc.Num("m_nIndexCount") / 3 * 3;
                int off = (int)dc.Num("m_nBaseVertex") + starts[vb];
                var mat = Kv.Path(dc.Str("m_material"));
                var runs = byMat.FirstOrDefault(b => b.Mat == mat).Runs;
                if (runs == null) byMat.Add((mat, runs = new()));
                runs.Add((buffer, start, count, off));
            }
        d.Indices = new int[byMat.Sum(m => m.Runs.Sum(r => r.Count))];
        int n = 0;
        foreach (var (mat, runs) in byMat)
        {
            int first = n;
            foreach (var r in runs)
            {
                var ib = vbib.IndexBuffers[r.Buffer];
                if (ib.ElementSizeInBytes == 2)
                    foreach (var x in MemoryMarshal.Cast<byte, ushort>(ib.Data).Slice(r.Start, r.Count)) d.Indices[n++] = x + r.Offset;
                else
                    foreach (var x in MemoryMarshal.Cast<byte, uint>(ib.Data).Slice(r.Start, r.Count)) d.Indices[n++] = (int)x + r.Offset;
            }
            d.Parts.Add(new MeshPart(mat, first, n - first));
        }
        if (d.Indices.Length > 0) d.UpdateBounds();
        return d;
    }

    static void Vertices(VBIB.OnDiskBufferData vb, Span<Vertex> v)
    {
        bool weights = false;
        foreach (var f in vb.InputLayoutFields)
        {
            if (f.SemanticIndex > 1) continue;
            switch (f.SemanticName.ToUpperInvariant())
            {
                case "POSITION" when f.SemanticIndex == 0:
                    var p = VBIB.GetVector3AttributeArray(vb, f);
                    for (int i = 0; i < v.Length; i++) v[i].Pos = p[i];
                    break;
                // the second one is the older packing (the trophies up to 2023)
                case "NORMAL" when f.SemanticIndex == 0 && f.Format is DXGI_FORMAT.R32_UINT or DXGI_FORMAT.R8G8B8A8_UNORM:
                    var (n, t) = VBIB.GetNormalTangentArray(vb, f);
                    for (int i = 0; i < v.Length; i++) { v[i].Normal = n[i]; v[i].Tangent = t[i]; }
                    break;
                case "TEXCOORD" when VBIB.GetFormatInfo(f).Item2 == 2:
                    var uv = VBIB.GetVector2AttributeArray(vb, f);
                    if (f.SemanticIndex == 0) for (int i = 0; i < v.Length; i++) v[i].Uv0 = uv[i];
                    else for (int i = 0; i < v.Length; i++) v[i].Uv1 = uv[i];
                    break;
                case "BLENDINDICES" when f.SemanticIndex == 0:
                    int bs = VBIB.GetFormatInfo(f).Item1;
                    for (int i = 0; i < v.Length; i++)
                    {
                        var at = vb.Data.AsSpan((int)(i * vb.ElementSizeInBytes + f.Offset));
                        uint b = 0;
                        for (int k = 0; k < 4; k++) b |= (uint)(bs == 2 ? at[k * 2] : at[k]) << (8 * k);
                        v[i].Bones = b;
                    }
                    break;
                case "BLENDWEIGHT" or "BLENDWEIGHTS" when f.SemanticIndex == 0:
                    var w = VBIB.GetBlendWeightsArray(vb, f);
                    for (int i = 0; i < v.Length; i++)
                    {
                        var s = w[i].X + w[i].Y + w[i].Z + w[i].W;
                        var q = w[i] * (255f / (s > 0 ? s : 1));
                        uint b1 = (uint)MathF.Round(q.Y), b2 = (uint)MathF.Round(q.Z), b3 = (uint)MathF.Round(q.W);
                        v[i].Weights = 255u - Math.Min(255u, b1 + b2 + b3) | b1 << 8 | b2 << 16 | b3 << 24;
                    }
                    weights = true;
                    break;
            }
        }
        if (!weights) for (int i = 0; i < v.Length; i++) v[i].Weights = 255;        // rigid: one bone per vertex
    }

    /// <summary>Attachments in model space: the bone they hang on and their place.</summary>
    public Dictionary<string, (string Bone, Matrix4x4 Place)> Attachments()
    {
        var r = new Dictionary<string, (string, Matrix4x4)>();
        foreach (var a in _meshes[0].Mesh.Data.List("m_attachments"))
        {
            var v = a.Get("value");
            var name = v.Str("m_name", a.Str("key"));
            if (name.Length == 0 || r.ContainsKey(name)) continue;
            var bone = v.List("m_influenceNames").FirstOrDefault()?.ToString() ?? "";
            var local = Pose(v.List("m_vInfluenceOffsets").Select(Kv.Floats).FirstOrDefault() ?? [], v.List("m_vInfluenceRotations").Select(Kv.Floats).FirstOrDefault() ?? []);
            int b = Array.IndexOf(BoneNames, bone);
            r[name] = (bone, b >= 0 ? local * Bind[b] : local);
        }
        return r;
    }

    public KVObject? KeyValues => Info.Get("m_modelInfo").Str("m_keyValueText").Length > 0 ? _model.KeyValues : null;

    public List<SlotPlace> Slots()
    {
        var r = new List<SlotPlace>();
        int n = 0;
        foreach (var s in KeyValues.List("StickerMarkup"))
        {
            var o = s.Floats("Offset");
            r.Add(new SlotPlace((int)s.Num("Index", n), s.Bool("LegacyModel"), s.Bool("Deprecated"), o.Length > 0 ? o[0] : 0, o.Length > 1 ? o[1] : 0,
                (float)s.Num("Scale", 1), (float)s.Num("Rotation") * 360f, s.Str("SpecialIdentifier")));
            n++;
        }
        return r.OrderBy(s => s.Index).ToList();
    }
}
