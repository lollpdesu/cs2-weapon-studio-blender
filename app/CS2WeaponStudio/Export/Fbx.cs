using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace CS2WeaponStudio.Export;

/// <summary>A mesh for other programs: every point once, and for each corner of the triangles its point, normal and place on the texture (V up).</summary>
public sealed class ExportMesh
{
    public string Name = "";
    public List<Vector3> Points = new();
    public List<int> Corners = new(), Materials = new();        // three corners and one material a triangle
    public List<Vector3> Normals = new();
    public List<Vector2> Uvs = new();
}

/// <summary>A material: its name and its pictures by what they are for ("BaseColor", "Roughness", "Metallic", "Normal"), relative to the model's file.</summary>
public sealed record ExportMaterial(string Name, Dictionary<string, string> Pictures, float Opacity = 1);

/// <summary>Writes binary FBX 7.4, which Blender, Unity, Unreal, Maya, 3ds Max and Substance read. Y is up, one unit is a centimetre.</summary>
public static class Fbx
{
    sealed class Node(string name, params object[] values)
    {
        public readonly string Name = name;
        public readonly object[] Values = values;
        public readonly List<Node> Nodes = new();
        public Node Add(string name, params object[] values) { var n = new Node(name, values); Nodes.Add(n); return n; }
        public Node With(string name, params object[] values) { Add(name, values); return this; }
        /// <summary>One entry of a Properties70 list.</summary>
        public Node P(string name, string type, string label, string flags, params object[] values) => With("P", [name, type, label, flags, .. values]);
    }

    // which slots of an FBX material the programs look for these pictures in
    static readonly (string Picture, string Slot)[] Slots = [("BaseColor", "DiffuseColor"), ("Normal", "NormalMap"), ("Roughness", "ShininessExponent"), ("Metallic", "ReflectionFactor")];

    public static void Write(Stream to, string title, IReadOnlyList<ExportMesh> meshes, IReadOnlyList<ExportMaterial> materials)
    {
        long next = 1000000;
        long Id() => next += 1000;
        static string Named(string name, string kind) => $"{name}\0\u0001{kind}";
        var root = new Node("");
        var now = DateTime.Now;
        var head = root.Add("FBXHeaderExtension").With("FBXHeaderVersion", 1003).With("FBXVersion", 7400).With("EncryptionType", 0);
        head.Add("CreationTimeStamp").With("Version", 1000).With("Year", now.Year).With("Month", now.Month).With("Day", now.Day).With("Hour", now.Hour).With("Minute", now.Minute).With("Second", now.Second).With("Millisecond", 0);
        head.With("Creator", "CS2 Weapon Studio");
        var info = head.Add("SceneInfo", Named("GlobalInfo", "SceneInfo"), "UserData").With("Type", "UserData").With("Version", 100);
        info.Add("MetaData").With("Version", 100).With("Title", title).With("Subject", "").With("Author", "").With("Keywords", "").With("Revision", "").With("Comment", "");
        info.Add("Properties70").P("DocumentUrl", "KString", "Url", "", title + ".fbx").P("SrcDocumentUrl", "KString", "Url", "", title + ".fbx");
        // the number belongs to this moment: programs that check it accept the pair
        root.With("FileId", (object)new byte[] { 0x28, 0xb3, 0x2a, 0xeb, 0xb6, 0x24, 0xcc, 0xc2, 0xbf, 0xc8, 0xb0, 0x2a, 0xa9, 0x2b, 0xfc, 0xf1 }).With("CreationTime", "1970-01-01 10:00:00:000").With("Creator", "CS2 Weapon Studio");
        root.Add("GlobalSettings").With("Version", 1000).Add("Properties70")
            .P("UpAxis", "int", "Integer", "", 1).P("UpAxisSign", "int", "Integer", "", 1).P("FrontAxis", "int", "Integer", "", 2).P("FrontAxisSign", "int", "Integer", "", 1).P("CoordAxis", "int", "Integer", "", 0)
            .P("CoordAxisSign", "int", "Integer", "", 1).P("OriginalUpAxis", "int", "Integer", "", 1).P("OriginalUpAxisSign", "int", "Integer", "", 1).P("UnitScaleFactor", "double", "Number", "", 1.0)
            .P("OriginalUnitScaleFactor", "double", "Number", "", 1.0).P("AmbientColor", "ColorRGB", "Color", "", 0.0, 0.0, 0.0).P("DefaultCamera", "KString", "", "", "Producer Perspective").P("TimeMode", "enum", "", "", 0);
        var scene = root.Add("Documents").With("Count", 1).Add("Document", Id(), "Scene", "Scene");
        scene.Add("Properties70").P("SourceObject", "object", "", "").P("ActiveAnimStackName", "KString", "", "", "");
        scene.With("RootNode", 0L);
        root.Add("References");
        int pictures = materials.Sum(m => Slots.Count(s => m.Pictures.ContainsKey(s.Picture)));
        var kinds = root.Add("Definitions").With("Version", 100).With("Count", 1 + meshes.Count * 2 + materials.Count + pictures * 2);
        kinds.Add("ObjectType", "GlobalSettings").With("Count", 1);
        foreach (var (kind, template, count) in new[] { ("Geometry", "FbxMesh", meshes.Count), ("Model", "FbxNode", meshes.Count), ("Material", "FbxSurfacePhong", materials.Count), ("Texture", "FbxFileTexture", pictures), ("Video", "FbxVideo", pictures) })
            if (count > 0) kinds.Add("ObjectType", kind).With("Count", count).Add("PropertyTemplate", template).Add("Properties70");

        var objects = root.Add("Objects");
        var links = new Node("Connections");
        var ids = new long[materials.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = Id();
        foreach (var mesh in meshes)
        {
            long shape = Id(), model = Id();
            Geometry(objects.Add("Geometry", shape, Named(mesh.Name, "Geometry"), "Mesh"), mesh, out var used);
            objects.Add("Model", model, Named(mesh.Name, "Model"), "Mesh").With("Version", 232).With("MultiLayer", 0).With("MultiTake", 0).With("Shading", true).With("Culling", "CullingOff")
                .Add("Properties70").P("InheritType", "enum", "", "", 1).P("DefaultAttributeIndex", "int", "Integer", "", 0).P("Lcl Translation", "Lcl Translation", "", "A", 0.0, 0.0, 0.0)
                .P("Lcl Rotation", "Lcl Rotation", "", "A", 0.0, 0.0, 0.0).P("Lcl Scaling", "Lcl Scaling", "", "A", 1.0, 1.0, 1.0);
            links.With("C", "OO", model, 0L).With("C", "OO", shape, model);
            foreach (int m in used) links.With("C", "OO", ids[m], model);           // in this order they are the mesh's material slots
        }
        foreach (var (i, m) in materials.Index())
        {
            double light = m.Opacity < 1 ? 0.05 : 0.8;
            objects.Add("Material", ids[i], Named(m.Name, "Material"), "").With("Version", 102).With("ShadingModel", "Phong").With("MultiLayer", 0)
                .Add("Properties70").P("DiffuseColor", "Color", "", "A", light, light, light).P("DiffuseFactor", "Number", "", "A", 1.0).P("SpecularFactor", "Number", "", "A", 0.25).P("ShininessExponent", "Number", "", "A", 25.0)
                .P("ReflectionFactor", "Number", "", "A", 0.0).P("TransparencyFactor", "Number", "", "A", (double)(1 - m.Opacity)).P("Opacity", "double", "Number", "", (double)m.Opacity);
            foreach (var (picture, slot) in Slots)
            {
                if (!m.Pictures.TryGetValue(picture, out var file)) continue;
                var name = Path.GetFileNameWithoutExtension(file);
                long texture = Id(), video = Id();
                var t = objects.Add("Texture", texture, Named(name, "Texture"), "").With("Type", "TextureVideoClip").With("Version", 202).With("TextureName", Named(name, "Texture"));
                t.Add("Properties70").P("UseMaterial", "bool", "", "", 1);
                t.With("Media", Named(name, "Video")).With("FileName", file).With("RelativeFilename", file).With("ModelUVTranslation", 0.0, 0.0).With("ModelUVScaling", 1.0, 1.0).With("Texture_Alpha_Source", "None").With("Cropping", 0, 0, 0, 0);
                var v = objects.Add("Video", video, Named(name, "Video"), "Clip").With("Type", "Clip");
                v.Add("Properties70").P("Path", "KString", "XRefUrl", "", file);
                v.With("UseMipMap", 0).With("Filename", file).With("RelativeFilename", file);
                links.With("C", "OP", texture, ids[i], slot).With("C", "OO", video, texture);
            }
        }
        root.Nodes.Add(links);
        root.Add("Takes").With("Current", "");
        Save(to, root);
    }

    static void Geometry(Node g, ExportMesh m, out List<int> used)
    {
        // the slots in the order they first appear
        var slots = used = m.Materials.Distinct().ToList();
        var points = new double[m.Points.Count * 3];
        for (int i = 0; i < m.Points.Count; i++) (points[i * 3], points[i * 3 + 1], points[i * 3 + 2]) = (m.Points[i].X, m.Points[i].Y, m.Points[i].Z);
        var corners = m.Corners.Select((c, i) => i % 3 == 2 ? ~c : c).ToArray();              // the last corner of a face is marked
        var normals = new double[m.Normals.Count * 3];
        for (int i = 0; i < m.Normals.Count; i++) (normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]) = (m.Normals[i].X, m.Normals[i].Y, m.Normals[i].Z);
        var places = new Dictionary<Vector2, int>();
        var at = m.Uvs.Select(uv => places.TryGetValue(uv, out int k) ? k : places[uv] = places.Count).ToArray();
        var uvs = new double[places.Count * 2];
        foreach (var (uv, k) in places) (uvs[k * 2], uvs[k * 2 + 1]) = (uv.X, uv.Y);
        g.Add("Properties70");
        g.With("GeometryVersion", 124).With("Vertices", points).With("PolygonVertexIndex", corners);
        g.Add("LayerElementNormal", 0).With("Version", 101).With("Name", "").With("MappingInformationType", "ByPolygonVertex").With("ReferenceInformationType", "Direct").With("Normals", normals);
        g.Add("LayerElementUV", 0).With("Version", 101).With("Name", "UVMap").With("MappingInformationType", "ByPolygonVertex").With("ReferenceInformationType", "IndexToDirect").With("UV", uvs).With("UVIndex", at);
        g.Add("LayerElementSmoothing", 0).With("Version", 102).With("Name", "").With("MappingInformationType", "ByPolygon").With("ReferenceInformationType", "Direct").With("Smoothing", Enumerable.Repeat(1, m.Materials.Count).ToArray());
        g.Add("LayerElementMaterial", 0).With("Version", 101).With("Name", "").With("MappingInformationType", "ByPolygon").With("ReferenceInformationType", "IndexToDirect").With("Materials", m.Materials.Select(x => slots.IndexOf(x)).ToArray());
        var layer = g.Add("Layer", 0).With("Version", 100);
        foreach (var kind in new[] { "LayerElementNormal", "LayerElementUV", "LayerElementSmoothing", "LayerElementMaterial" }) layer.Add("LayerElement").With("Type", kind).With("TypedIndex", 0);
    }

    // ------------------------------------------------------------------ the file

    static void Save(Stream to, Node root)
    {
        using var all = new MemoryStream();
        using var w = new BinaryWriter(all, Encoding.UTF8, true);
        w.Write("Kaydara FBX Binary  \0\u001a\0"u8);
        w.Write(7400u);
        foreach (var n in root.Nodes) Save(w, n);
        w.Write(new byte[13]);
        w.Write([0xfa, 0xbc, 0xab, 0x09, 0xd0, 0xc8, 0xd4, 0x66, 0xb1, 0x76, 0xfb, 0x83, 0x1c, 0xf7, 0x26, 0x7e]);
        w.Write(new byte[4]);
        w.Write(new byte[16 - all.Position % 16]);             // 1 to 16, never none
        w.Write(7400u);
        w.Write(new byte[120]);
        w.Write([0xf8, 0x5a, 0x8c, 0x6a, 0xde, 0xf5, 0xd9, 0x7e, 0xec, 0xe9, 0x0c, 0xe3, 0x75, 0x8f, 0x29, 0x0b]);
        w.Flush();
        all.Position = 0;
        all.CopyTo(to);
    }

    static void Save(BinaryWriter w, Node n)
    {
        long start = w.BaseStream.Position;
        w.Write(0u);                                            // where it ends, filled in below
        w.Write((uint)n.Values.Length);
        w.Write(0u);                                            // how long its values are
        w.Write((byte)n.Name.Length);
        w.Write(Encoding.ASCII.GetBytes(n.Name));
        long values = w.BaseStream.Position;
        foreach (var v in n.Values) Save(w, v);
        long nodes = w.BaseStream.Position;
        foreach (var c in n.Nodes) Save(w, c);
        if (n.Nodes.Count > 0 || n.Values.Length == 0) w.Write(new byte[13]);
        long end = w.BaseStream.Position;
        w.BaseStream.Position = start;
        w.Write(checked((uint)end));
        w.BaseStream.Position = start + 8;
        w.Write((uint)(nodes - values));
        w.BaseStream.Position = end;
    }

    static void Save(BinaryWriter w, object v)
    {
        void Text(char kind, byte[] b) { w.Write((byte)kind); w.Write((uint)b.Length); w.Write(b); }
        void List<T>(char kind, T[] a) where T : unmanaged
        {
            var plain = System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan());
            using var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(plain);
            bool pack = packed.Length < plain.Length;
            w.Write((byte)kind);
            w.Write((uint)a.Length);
            w.Write(pack ? 1u : 0u);
            w.Write((uint)(pack ? packed.Length : plain.Length));
            w.Write(pack ? packed.GetBuffer().AsSpan(0, (int)packed.Length) : plain);
        }
        switch (v)
        {
            case bool b: w.Write((byte)'C'); w.Write(b); break;
            case int i: w.Write((byte)'I'); w.Write(i); break;
            case long l: w.Write((byte)'L'); w.Write(l); break;
            case double d: w.Write((byte)'D'); w.Write(d); break;
            case string s: Text('S', Encoding.UTF8.GetBytes(s)); break;
            case byte[] raw: Text('R', raw); break;
            case double[] a: List('d', a); break;
            case int[] a: List('i', a); break;
            default: throw new NotSupportedException(v.GetType().Name);
        }
    }
}
