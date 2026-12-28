using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;
using SkiaSharp;

namespace CS2WeaponStudio.Export;

/// <summary>What to save: an item with its finish, wear and pattern, the stickers on it (none: without them), the side of the pictures in pixels, and where it
/// goes. DirectX: the green of the normal map points down. Zip: one file instead of a folder.</summary>
public sealed record ExportJob(SceneRequest Item, IReadOnlyList<ViewSticker> Stickers, int Size, bool DirectX, string Folder, string Name, bool Zip);

/// <summary>Saves an item for other programs: its model as FBX and its surface as ordinary pictures, in a ZIP or a folder. The pictures (base colour,
/// roughness, metalness, normal and occlusion of every material) are drawn by a second, hidden renderer with the shaders of the 3D view.</summary>
public static class ItemExport
{
    const float Inch = 2.54f;
    static readonly Lock One = new();

    public sealed record Result(string Path, int Pictures, List<ExportMesh> Meshes, List<ExportMaterial> Materials);

    /// <summary>A material of the saved item: the parts of one drawing that wear it, or only some triangles of them.</summary>
    sealed record Look(int Draw, string Path, List<int> Parts, bool Stickers, bool Glass) { public int Triangles; public string Name = ""; }

    /// <summary>told: what is done, from 0 to 1.</summary>
    public static Result Write(GameFiles game, Catalog catalog, ExportJob job, Action<double>? told = null, CancellationToken ct = default, string? shaders = null, (IntPtr, int)? device = null)
    {
        lock (One)
        {
            using var off = new Offscreen(64, 64, device);
            using var r = new Renderer(off.Gl, shaders) { AdaptiveScale = false };
            r.SetStudio(Studio.Build());
            var loader = new SceneLoader(game, catalog, Renderer.Formats(off.Gl)) { TextureSize = Math.Max(2048, job.Size) };
            var scene = loader.Build(job.Item with { Viewmodel = null }, ct);
            foreach (var b in scene.Bakes) foreach (var stage in b.Stages) stage.Size = job.Size;
            r.SetScene(scene);
            var places = new List<StickerPlace>();
            foreach (var s in job.Stickers)
            {
                if (places.All(p => p.Id != WeaponView.KeyOf(s))) r.AddSticker(loader.Sticker(WeaponView.KeyOf(s), s.Material, s.PerfectWorld));
                places.Add(WeaponView.PlaceOf(s));
            }
            told?.Invoke(0.1);
            var (meshes, looks) = Shape(scene, places, job);
            if (looks.All(l => l.Glass)) throw new InvalidOperationException("this item has no surface to save");
            var materials = looks.ConvertAll(l => new ExportMaterial(l.Name, l.Glass ? new() : Enum.GetNames<TextureMap>().ToDictionary(m => m, m => $"textures/{l.Name}_{m}.png"), l.Glass ? 0.25f : 1));
            told?.Invoke(0.2);
            var view = new FrameView { Model = Matrix4x4.Identity, View = Matrix4x4.CreateLookAt(new(0, 60, 0), default, Vector3.UnitZ), Projection = Cam.Perspective(0.5f, 1, 0.5f, 500), Eye = new(0, 60, 0),
                Stickers = places, Outlines = [], Wear = job.Item.Wear, GloveWear = job.Item.Wear };
            for (int i = 0; !r.Settled || r.Compiling || i < 5; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (r.Error is { } e) throw new InvalidOperationException(e);
                if (i > 6000) throw new TimeoutException("the graphics card didn't finish the skin");
                r.Render(off.Fbo, off.Width, off.Height, view);
                off.Gl.Finish();
                if (!r.Settled) Thread.Sleep(2);
            }
            told?.Invoke(0.4);

            using var into = new Package(job.Folder, job.Name, job.Zip);
            into.Put(job.Name + ".fbx", s => Fbx.Write(s, job.Name, meshes, materials));
            var drawn = looks.Index().Where(l => !l.Item.Glass).ToList();
            var writing = new List<Task>();
            int done = 0, all = drawn.Count * Enum.GetValues<TextureMap>().Length;
            foreach (var (i, look) in drawn)
                foreach (var map in Enum.GetValues<TextureMap>())
                {
                    if (writing.Count(t => !t.IsCompleted) >= 3) Task.WaitAny([.. writing.Where(t => !t.IsCompleted)], ct);         // not all of them in memory at once
                    ct.ThrowIfCancellationRequested();
                    var pixels = new SKBitmap(new SKImageInfo(job.Size, job.Size, SKColorType.Rgb888x, SKAlphaType.Opaque));
                    r.DrawMap(look.Draw, look.Parts, map, job.Size, look.Stickers ? places : [], pixels.GetPixelSpan());
                    var name = materials[i].Pictures[map.ToString()];
                    writing.Add(Task.Run(() => Picture(pixels, map, job.DirectX, data => into.Put(name, s => data.SaveTo(s))), CancellationToken.None));
                    told?.Invoke(0.4 + 0.6 * ++done / all);
                }
            Task.WaitAll([.. writing], CancellationToken.None);
            return new(into.Finish(), all, meshes, materials);
        }
    }

    // ------------------------------------------------------------------ names

    /// <summary>A name every program and system takes: letters, digits, hyphens and underscores.</summary>
    public static string Clean(string name)
    {
        var s = new StringBuilder();
        // Sunset Storm 1 and 2: the only names that differ in nothing but a Japanese number
        name = name.Replace("壱", "1").Replace("弐", "2");
        foreach (var c in name.Normalize(NormalizationForm.FormD))
            if (char.IsAsciiLetterOrDigit(c) || c == '-') s.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && s.Length > 0 && s[^1] != '_') s.Append('_');
        return s.ToString().Trim('_', '-') is { Length: > 0 } clean ? clean : "Item";
    }

    // what the game's file names say about the kind of weapon, not about the part
    static readonly HashSet<string> Common = new("weapon rif pist smg snip shot mach knife glove shared default ct t legacy hd".Split(' '));

    /// <summary>The largest surface has the item's name, the others add what they are: Scope, Left, Bullet.</summary>
    static void NameThem(List<Look> looks, string item)
    {
        var known = WeaponModels.Keys.SelectMany(k => k.Split('_')).ToHashSet();
        string Part(Look l) => l.Glass ? "Glass" : string.Join('_', Path.GetFileNameWithoutExtension(l.Path).Split('_').Where(w => w.Length > 0 && !Common.Contains(w) && !known.Contains(w) && !w.Any(char.IsDigit)).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        var main = looks.Where(l => !l.Glass).MaxBy(l => l.Triangles);
        bool hands = looks.Any(l => Part(l).EndsWith("Left")) && looks.Any(l => Part(l).EndsWith("Right"));
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in looks.OrderByDescending(l => l == main || l.Path == main?.Path).ToList())
        {
            var part = hands ? Part(l).Split('_')[^1] : l == main || l.Path == main?.Path ? "" : Part(l) is { Length: > 0 } p ? p : "Part";
            if (!l.Stickers && looks.Any(o => o != l && o.Path == l.Path && o.Draw == l.Draw && o.Stickers)) part += (part.Length > 0 ? "_" : "") + "NoStickers";
            var name = part.Length > 0 ? $"{item}_{part}" : item;
            for (int n = 2; !taken.Add(name); n++) name = $"{item}{(part.Length > 0 ? "_" + part : "")}_{n}";
            l.Name = name;
        }
    }

    // ------------------------------------------------------------------ the model

    static (List<ExportMesh>, List<Look>) Shape(SceneData scene, List<StickerPlace> places, ExportJob job)
    {
        var (meshes, looks) = (new List<ExportMesh>(), new List<Look>());
        foreach (var (d, draw) in scene.Draws.Index())
        {
            if (draw.Group is not (DrawGroup.Weapon or DrawGroup.Gloves)) continue;
            var (v, index) = (draw.Mesh.Vertices, draw.Mesh.Indices);
            var mesh = new ExportMesh();
            var layers = new List<Dictionary<Vector3, int>>();
            var faces = new HashSet<(int, int, int)>();
            var spots = new Dictionary<int, Vector3>();
            foreach (var g in draw.Materials.Index().Where(m => !m.Item.Hidden && m.Item.Special == 0 && !m.Item.Path.Contains("sticker_gaps")).GroupBy(m => m.Item.Path))
            {
                var parts = g.Select(m => m.Index).ToList();
                bool glass = g.First().Item.Translucent, stickers = !glass && places.Count > 0 && g.First().Item.TakesStickers;
                var bare = stickers ? Beside(draw.Mesh, parts, places) : [];
                Look look = new(d, g.Key, parts, stickers, glass), plain = new(d, g.Key, parts, false, false);
                int a = looks.Count, b = a + 1;
                looks.Add(look);
                if (bare.Count > 0) looks.Add(plain);
                foreach (int i in parts)
                {
                    var part = draw.Mesh.Parts[i];
                    for (int t = part.Start; t < part.Start + part.Count; t += 3)
                    {
                        Vertex p = v[index[t]], q = v[index[t + 1]], r = v[index[t + 2]];
                        var out_ = Vector3.Cross(q.Pos - p.Pos, r.Pos - p.Pos);
                        if (out_.LengthSquared() < 1e-12f) continue;                    // no surface at all
                        // the corners run round the outer side the normals point to
                        if (Vector3.Dot(out_, p.Normal + q.Normal + r.Normal) < 0) (q, r) = (r, q);
                        Vector3[] at = [Turned(p.Pos) * Inch, Turned(q.Pos) * Inch, Turned(r.Pos) * Inch];
                        // one point for all corners at a place. A second face on the same three (the back of a thin sheet) has points of its own: programs drop doubles
                        int[] corner = [];
                        for (int layer = 0; ; layer++)
                        {
                            if (layer == layers.Count) layers.Add(new());
                            var known = layers[layer];
                            corner = [.. at.Select(x => { if (known.TryGetValue(x, out int k)) return k; mesh.Points.Add(x); return known[x] = mesh.Points.Count - 1; })];
                            var key = corner.Order().ToArray();
                            if (faces.Add((key[0], key[1], key[2]))) break;
                        }
                        mesh.Corners.AddRange(corner);
                        foreach (var c in new[] { p, q, r })
                        {
                            mesh.Normals.Add(Vector3.Normalize(Turned(c.Normal)));
                            mesh.Uvs.Add(new(c.Uv0.X, 1 - c.Uv0.Y));
                        }
                        bool second = bare.Contains(t);
                        mesh.Materials.Add(second ? b : a);
                        if (second) plain.Triangles++; else look.Triangles++;
                    }
                }
            }
            if (mesh.Corners.Count > 0) meshes.Add(mesh);
        }
        // the game's axes are X forward, Y left, Z up: the item looks along Z and Y is up
        static Vector3 Turned(Vector3 p) => new(p.Y, p.Z, p.X);
        NameThem(looks, job.Name);
        foreach (var (i, m) in meshes.Index()) m.Name = i == 0 ? job.Name : $"{job.Name}_{i + 1}";
        return (meshes, looks);
    }

    /// <summary>The triangles that share a sticker's place on the texture without having it themselves: some models use one half of the texture for both sides.
    /// Empty when nobody would see the sticker there, inside the weapon.</summary>
    static HashSet<int> Beside(MeshData mesh, List<int> parts, List<StickerPlace> places)
    {
        const int N = 1024;
        var (v, index) = (mesh.Vertices, mesh.Indices);
        var under = new bool[N * N];
        float worn = 0;                                          // how much of the weapon has stickers
        var bare = new List<(int Triangle, List<int> Cells)>();
        bool Covered(Vector2 uv) => places.Any(p =>
        {
            var d = uv - new Vector2(p.X, p.Y);
            var (sin, cos) = MathF.SinCos(p.Rotation * MathF.PI / 180);
            return MathF.Abs(d.X * cos - d.Y * sin) * p.Scale < 0.5f && MathF.Abs(d.Y * cos + d.X * sin) * p.Scale < 0.5f;
        });
        foreach (int i in parts)
            for (int t = mesh.Parts[i].Start; t < mesh.Parts[i].Start + mesh.Parts[i].Count; t += 3)
            {
                var (a, b, c) = (v[index[t]], v[index[t + 1]], v[index[t + 2]]);
                Vector2 p = a.Uv0 * N, q = b.Uv0 * N, r = c.Uv0 * N;
                float area = (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
                if (MathF.Abs(area) < 1e-6f) continue;
                int x0 = (int)MathF.Floor(Math.Min(p.X, Math.Min(q.X, r.X))), x1 = (int)MathF.Ceiling(Math.Max(p.X, Math.Max(q.X, r.X)));
                int y0 = (int)MathF.Floor(Math.Min(p.Y, Math.Min(q.Y, r.Y))), y1 = (int)MathF.Ceiling(Math.Max(p.Y, Math.Max(q.Y, r.Y)));
                if (x1 - x0 > N * 2 || y1 - y0 > N * 2) continue;
                int has = 0;
                var cells = new List<int>();
                void Look(float w1, float w2, float x, float y)
                {
                    int cell = ((int)MathF.Floor(y) & (N - 1)) * N + ((int)MathF.Floor(x) & (N - 1));             // the picture repeats
                    if (Covered(a.Uv1 * (1 - w1 - w2) + b.Uv1 * w1 + c.Uv1 * w2)) { has++; under[cell] = true; }
                    else cells.Add(cell);
                }
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float u = x + 0.5f, w = y + 0.5f, w1 = ((u - p.X) * (r.Y - p.Y) - (w - p.Y) * (r.X - p.X)) / area, w2 = ((q.X - p.X) * (w - p.Y) - (q.Y - p.Y) * (u - p.X)) / area;
                        if (w1 >= 0 && w2 >= 0 && w1 + w2 <= 1) Look(w1, w2, u, w);
                    }
                var mid = (p + q + r) / 3;
                Look(1 / 3f, 1 / 3f, mid.X, mid.Y);
                if (has == 0) bare.Add((t, cells)); else worn += Size(mesh, t) * has / (has + cells.Count);
            }
        var found = bare.Select(x => (x.Triangle, Share: x.Cells.Count(k => under[k]) / (float)x.Cells.Count)).Where(x => x.Share > 0).ToList();
        // (not on every core: the 3D view goes on meanwhile) what one would see of the sticker there: a rim or something deep in the weapon isn't worth a material of its own
        float seen = found.AsParallel().WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount / 2, 1, 16)).Where(x => Seen(mesh, parts, x.Triangle)).Sum(x => Size(mesh, x.Triangle) * x.Share);
        TestShare = worn > 0 ? seen / worn : 0;
        return seen > worn * Few ? [.. found.Select(x => x.Triangle)] : [];
    }

    static float Size(MeshData m, int t)
    {
        var (a, b, c) = (m.Vertices[m.Indices[t]].Pos, m.Vertices[m.Indices[t + 1]].Pos, m.Vertices[m.Indices[t + 2]].Pos);
        return Vector3.Cross(b - a, c - a).Length() / 2;
    }

    const float Few = 0.1f;
    internal static float TestShare;
    internal static void TestBeside(SceneData scene, List<StickerPlace> places)
    {
        var d = scene.Draws.First(x => x.Group == DrawGroup.Weapon);
        foreach (var g in d.Materials.Index().Where(m => m.Item.TakesStickers && !m.Item.Hidden && !m.Item.Path.Contains("sticker_gaps")).GroupBy(m => m.Item.Path))
        {
            float before = TestShare;
            Beside(d.Mesh, g.Select(m => m.Index).ToList(), places);
            TestShare = Math.Max(before, TestShare);
        }
    }

    /// <summary>Is there a way out from the front of this triangle?</summary>
    static bool Seen(MeshData mesh, List<int> parts, int t)
    {
        var (v, index) = (mesh.Vertices, mesh.Indices);
        var (a, b, c) = (v[index[t]], v[index[t + 1]], v[index[t + 2]]);
        var n = Vector3.Normalize(a.Normal + b.Normal + c.Normal);
        var side = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
        var from = (a.Pos + b.Pos + c.Pos) / 3 + n * 0.01f;
        int ways = 0;
        foreach (var way in new[] { n, n + side * 0.5f, n - side * 0.5f, n + Vector3.Cross(n, side) * 0.5f, n - Vector3.Cross(n, side) * 0.5f })
        {
            bool free = true;
            foreach (int i in parts)
                for (int k = mesh.Parts[i].Start; free && k < mesh.Parts[i].Start + mesh.Parts[i].Count; k += 3)
                    if (k != t && Hits(from, way, v[index[k]].Pos, v[index[k + 1]].Pos, v[index[k + 2]].Pos)) free = false;
            if (free && ++ways == 3) return true;
        }
        return false;
    }

    static bool Hits(Vector3 from, Vector3 way, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e = b - a, f = c - a, p = Vector3.Cross(way, f), s = from - a, q = Vector3.Cross(s, e);
        float det = Vector3.Dot(e, p);
        if (MathF.Abs(det) < 1e-9f) return false;
        float u = Vector3.Dot(s, p) / det, w = Vector3.Dot(way, q) / det;
        return u >= 0 && w >= 0 && u + w <= 1 && Vector3.Dot(f, q) / det > 0.001f;
    }

    // ------------------------------------------------------------------ the pictures

    /// <summary>Colours and normals with three channels, the others as grey pictures. The pixels lie outside the program's own memory: at 4K they are
    /// 64 MB each, and clearing up after them would hold up the 3D view.</summary>
    static unsafe void Picture(SKBitmap px, TextureMap map, bool directX, Action<SKData> save)
    {
        using var _ = px;
        int size = px.Width;
        byte* p = (byte*)px.GetPixels();
        bool grey = map is TextureMap.Roughness or TextureMap.Metallic or TextureMap.AO;
        if (map == TextureMap.Normal && directX) for (long i = 1; i < 4L * size * size; i += 4) p[i] = (byte)(255 - p[i]);
        using var one = grey ? new SKBitmap(new SKImageInfo(size, size, SKColorType.Gray8, SKAlphaType.Opaque)) : null;
        if (one != null)
            for (int y = 0; y < size; y++)
            {
                byte* from = p + 4L * y * size, to = (byte*)one.GetPixels() + (long)y * one.RowBytes;
                for (int x = 0; x < size; x++) to[x] = from[x * 4];
            }
        using var pix = (one ?? px).PeekPixels();
        using var data = pix.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.AllFilters, 5)) ?? throw new IOException("a picture can't be written");
        save(data);
    }
}

/// <summary>A ZIP or a folder in the making. It has its name only once everything is in it, and never takes the place of one that is there.</summary>
public sealed class Package : IDisposable
{
    readonly Lock _one = new();
    readonly string _folder, _name, _part;
    readonly ZipArchive? _zip;
    bool _done;

    public Package(string folder, string name, bool zip)
    {
        (_folder, _name) = (folder, name);
        Directory.CreateDirectory(folder);
        _part = Path.Combine(folder, $".{name}-{Guid.NewGuid().ToString("N")[..8]}.part");
        if (zip) _zip = new ZipArchive(new FileStream(_part, FileMode.CreateNew, FileAccess.ReadWrite), ZipArchiveMode.Create);
        else Directory.CreateDirectory(_part);
    }

    /// <summary>From any thread. name: with / between folders.</summary>
    public void Put(string name, Action<Stream> write)
    {
        if (_zip == null)
        {
            var file = Path.Combine(_part, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var f = File.Create(file);
            write(f);
            return;
        }
        // one after the other; a PNG is packed already
        lock (_one)
        {
            using var s = _zip.CreateEntry(name, name.EndsWith(".png") ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
            write(s);
        }
    }

    /// <summary>Gives it its name, with a number if there is one already, and returns the path.</summary>
    public string Finish()
    {
        _zip?.Dispose();
        var end = _zip != null ? ".zip" : "";
        for (int n = 1; ; n++)
        {
            var to = Path.Combine(_folder, _name + (n > 1 ? $"_{n}" : "") + end);
            if (File.Exists(to) || Directory.Exists(to)) continue;
            if (_zip != null) File.Move(_part, to); else Directory.Move(_part, to);
            _done = true;
            return to;
        }
    }

    public void Dispose()
    {
        if (_done) return;
        try
        {
            _zip?.Dispose();
            if (_zip != null) File.Delete(_part); else Directory.Delete(_part, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
