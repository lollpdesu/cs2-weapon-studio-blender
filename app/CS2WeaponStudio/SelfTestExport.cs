using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using Avalonia;
using Avalonia.Headless;
using CS2WeaponStudio.Export;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;
using SkiaSharp;

namespace CS2WeaponStudio;

/// <summary>The export for other programs.</summary>
static class SelfTestExport
{
    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>--export folder item paint seed wear [size=2048 stickers=id:slot[:wear],... dx=1 pw=1 zip=1 name=...]</summary>
    public static int Write(string[] a)
    {
        var o = a.Skip(5).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[1]);
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        int paint = int.Parse(a[2]);
        bool legacy = o.TryGetValue("legacy", out var lg) ? lg == "1" : SceneLoader.UsesLegacy(catalog, a[1], paint, "DEFAULT"), pw = o.ContainsKey("pw");
        var slots = new SceneLoader(game, catalog, _ => true).Slots(a[1], legacy);
        var stickers = (o.GetValueOrDefault("stickers") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).Select((p, i) =>
            new ViewSticker(i + 1, int.Parse(p[0]), catalog.Stickers.First(s => s.Id == int.Parse(p[0])).Material, slots[int.Parse(p[1]) - 1], 0, 0, 0, p.Length > 2 ? F(p[2]) : 0, pw)).ToList();
        var skin = catalog.Skins.First(s => s.WeaponKey == a[1] && s.PaintIndex == paint);
        var t = Stopwatch.StartNew();
        var made = ItemExport.Write(game, catalog, new(new SceneRequest(a[1], paint, int.Parse(a[3]), F(a[4]), legacy, pw), stickers, int.Parse(o.GetValueOrDefault("size", "2048")), o.ContainsKey("dx"), a[0],
            o.GetValueOrDefault("name") ?? ItemExport.Clean(skin.IsVanilla ? skin.WeaponName : skin.FullName), o.ContainsKey("zip")));
        Console.WriteLine($"{Path.GetFileName(made.Path)}: {made.Pictures} pictures in {t.Elapsed.TotalSeconds:0.0} s; {string.Join(", ", made.Meshes.Select(m => $"{m.Name} {m.Points.Count} points {m.Materials.Count} triangles"))}; materials {string.Join(", ", made.Materials.Select(m => m.Name))}");
        return 0;
    }

    /// <summary>--export-names : the clean name of every item, the odd ones first.</summary>
    public static int Names()
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var all = Catalog.Build(game).Skins.Where(s => !s.IsKept && s.Category != "Misc").Select(s => (s.FullName, Clean: ItemExport.Clean(s.IsVanilla ? s.WeaponName : s.FullName))).Distinct().ToList();
        Console.WriteLine($"{all.Count} names; not clean: {all.Count(x => x.Clean.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')) || x.Clean.Contains("__"))}; the same for two items: "
            + string.Join(", ", all.GroupBy(x => x.Clean).Where(g => g.Count() > 1).Select(g => string.Join(" = ", g.Select(x => x.FullName)))));
        foreach (var x in all.Where(x => x.FullName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '|' or '-'))).Take(40)) Console.WriteLine($"  {x.FullName}  ->  {x.Clean}");
        return 0;
    }

    /// <summary>--export-twice : how much of a sticker shows in a second place, for every slot of every weapon and both of its models.</summary>
    public static int Twice(int part, int parts)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var loader = new SceneLoader(game, catalog, _ => true);
        foreach (var key in catalog.Skins.Where(s => s.TakesStickers && s.Category != "Misc").Select(s => s.WeaponKey).Distinct().Index().Where(x => x.Index % parts == part).Select(x => x.Item))
            foreach (bool legacy in WeaponModels.OneModel(key) ? new[] { false } : [false, true])
            {
                var slots = loader.Slots(key, legacy);
                if (slots.Count == 0) continue;
                var scene = loader.Build(new SceneRequest(key, 0, 0, 0, legacy, false));
                var shares = slots.Select(s => { ItemExport.TestShare = 0; ItemExport.TestBeside(scene, [new StickerPlace(1, 0.5f + s.X, 0.5f + s.Y, s.Scale, s.Rotation, 0)]); return ItemExport.TestShare; }).ToList();
                if (shares.Any(x => x > 0.01f)) Console.WriteLine($"{key}{(legacy ? " legacy" : "")}: {string.Join(" ", shares.Select(x => $"{x * 100:0}%"))}");
            }
        return 0;
    }

    /// <summary>--export-check folder item/paint[/sticker] ... (or every=part/parts: one finish of each weapon, knife and pair of gloves) : the exported model with
    /// its pictures, drawn beside the item itself, for every map and from three sides.</summary>
    public static int Check(string[] a)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        const int W = 900, H = 600;
        int bad = 0;
        var items = a.Skip(1).Where(x => !x.StartsWith("every=") && x != "new").ToList();
        if (a.FirstOrDefault(x => x.StartsWith("every=")) is { } every)
        {
            var part = every[6..].Split('/').Select(int.Parse).ToArray();
            // another place in the list for each type, so all kinds of finishes come up
            var one = catalog.Skins.Where(s => !s.IsKept && s.WeaponKey is not "" && s.Category != "Misc").GroupBy(s => s.WeaponKey).Index().Select(g => g.Item.ElementAt(g.Index * 7 % g.Item.Count())).ToList();
            items.AddRange(one.Index().Where(x => x.Index % part[1] == part[0]).Select(x => $"{x.Item.WeaponKey}/{x.Item.PaintIndex}" + (x.Item.TakesStickers ? "/75" : "")));
        }
        foreach (var item in items)
        {
            var w = item.Split('/');
            int paint = int.Parse(w[1]);
            bool legacy = SceneLoader.UsesLegacy(catalog, w[0], paint, "DEFAULT");
            var request = new SceneRequest(w[0], paint, 7, 0.2f, legacy, false);
            var slots = new SceneLoader(game, catalog, _ => true).Slots(w[0], legacy);
            var stickers = w.Skip(2).Take(slots.Count).Select((id, i) => new ViewSticker(i + 1, int.Parse(id), catalog.Stickers.First(s => s.Id == int.Parse(id)).Material, slots[i], 0, 0, 0, i * 0.3, false)).ToList();
            var folder = Path.Combine(a[0], item.Replace(':', '_').Replace('/', '_'));
            if (a.Contains("new") && Directory.Exists(folder)) continue;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            var skin = catalog.Skins.First(s => s.WeaponKey == w[0] && s.PaintIndex == paint);
            var t = Stopwatch.StartNew();
            ItemExport.Result made;
            try { made = ItemExport.Write(game, catalog, new(request, stickers, 2048, false, folder, ItemExport.Clean(skin.IsVanilla ? skin.WeaponName : skin.FullName), false)); }
            catch (Exception e) { bad++; Console.WriteLine($"FAIL {item}: {e}"); continue; }
            double took = t.Elapsed.TotalSeconds;
            var pictures = new List<byte[]>();
            foreach (bool saved in new[] { false, true })
            {
                using var off = new Offscreen(W, H);
                using var r = new Renderer(off.Gl) { AdaptiveScale = false };
                r.SetStudio(Studio.Build());
                var loader = new SceneLoader(game, catalog, Renderer.Formats(off.Gl));
                var scene = loader.Build(request);
                scene.Draws.RemoveAll(d => d.Group is not (DrawGroup.Weapon or DrawGroup.Gloves));
                foreach (var b in scene.Bakes) foreach (var stage in b.Stages) stage.Size = 2048;           // as large as the files; the view makes gloves smaller
                foreach (var d in scene.Draws)
                    for (int i = 0; i < d.Materials.Count; i++)
                    {
                        var m = d.Materials[i].WithoutEffects();
                        if (m.Translucent || m.Special != 0 || m.Path.Contains("sticker_gaps")) m.Hidden = true;
                        (m.Mode, m.Sheen) = (new(0, m.Mode.Y, m.Mode.Z, m.Mode.W), default);                 // the sheen of cloth is light, no map
                        d.Materials[i] = m;
                    }
                if (saved)
                {
                    var was = scene.Draws.SelectMany(d => d.Materials).First(m => !m.Hidden);
                    // the same way round as the game's own tangents
                    float hand = Hand(scene.Draws[0].Mesh);
                    scene.Bakes.Clear();
                    scene.Draws.Clear();
                    foreach (var m in made.Meshes)
                    {
                        var (mesh, used) = Back(m, hand);
                        scene.Draws.Add(new DrawData { Mesh = mesh, Group = DrawGroup.Weapon, Materials = used.ConvertAll(k => Saved(scene, was, made.Materials[k], made.Path)) });
                    }
                }
                r.SetScene(scene);
                var places = new List<StickerPlace>();
                if (!saved) foreach (var s in stickers) { r.AddSticker(loader.Sticker(s.Id, s.Material, false)); places.Add(WeaponView.PlaceOf(s)); }
                Vector3 mid = (scene.Min + scene.Max) / 2, half = (scene.Max - scene.Min) / 2;
                foreach (var dir in new[] { new Vector3(0.15f, 1, 0.2f), new Vector3(-0.2f, -1, 0.15f), new Vector3(0.1f, 0.3f, 1) })
                {
                    var eye = mid + Vector3.Normalize(dir) * MathF.Max(half.X / 0.36f, half.Z / 0.24f) * 1.05f;
                    for (int map = 0; map <= 5; map++)
                    {
                        var v = new FrameView { Model = Matrix4x4.Identity, Eye = eye, View = Matrix4x4.CreateLookAt(eye, mid, Vector3.UnitZ), Projection = Cam.Perspective(0.45f, W / (float)H, 0.5f, 500), Stickers = places, Outlines = [], Wear = 0.2f, GloveWear = 0.2f, Map = map };
                        // until it is there, and then a few more: the last picture is the finished one
                        for (int i = 0, after = 0; after < 4 && i < 4000; i++) { r.Render(off.Fbo, W, H, v); off.Gl.Finish(); if (r.Settled && !r.Compiling) after++; else Thread.Sleep(2); }
                        var px = new byte[W * H * 4];
                        off.Gl.BindFramebuffer(Gl.FRAMEBUFFER, off.Fbo);
                        off.Gl.ReadPixels(0, 0, W, H, Gl.RGBA, Gl.UNSIGNED_BYTE, px);
                        pictures.Add(px);
                    }
                }
            }
            int n = pictures.Count / 2;
            string[] names = ["lit", "colour", "rough", "metal", "normal", "ao"];
            var worst = new double[6];
            var filled = new List<double>();
            for (int k = 0; k < n; k++)
            {
                // of the pixels that show the item (its occlusion is no part of the background), how many are clearly different
                var ground = pictures[k / 6 * 6 + 5];
                long far = 0, on = 0;
                for (int i = 0; i < pictures[k].Length; i += 4)
                {
                    int d = 0;
                    for (int c = 0; c < 3; c++) d = Math.Max(d, Math.Abs(pictures[k][i + c] - pictures[k + n][i + c]));
                    int column = i / 4 / W * W * 4;
                    if (Math.Abs(ground[i] - ground[column]) > 1 || d > 24) on++;
                    if (d > 24) far++;
                }
                worst[k % 6] = Math.Max(worst[k % 6], 100.0 * far / Math.Max(1, on));
                if (k % 6 == 5) filled.Add(100.0 * on / (W * H));
            }
            // light: the tangents here are made anew, as another program does it. Metal: the view shows a sticker's black on bright metal a little too light
            bool ok = worst.Index().All(x => x.Item < (x.Index is 0 or 3 ? 6 : 2.5)) && filled.Count(x => x > 3) >= 2;             // (from above one looks between two pistols)
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {item}{(legacy ? " legacy" : "")}: {took:0.0} s; {string.Join(", ", names.Zip(worst, (x, y) => $"{x} {y:0.00}%"))}; {string.Join("/", filled.Select(x => $"{x:0}"))}% of the picture; {made.Meshes.Sum(m => m.Points.Count)} points, {made.Meshes.Sum(m => m.Materials.Count)} triangles; {string.Join(", ", made.Materials.Select(m => m.Name))}");
            for (int k = 0; k < 2; k++) for (int side = 0; side < 3; side++) for (int map = 0; map < (ok ? 1 : 6); map++) Picture(Path.Combine(folder, (k == 0 ? "view" : "files") + side + (map > 0 ? names[map] : "") + ".png"), pictures[k * n + side * 6 + map], W, H);
        }
        return bad;
    }

    /// <summary>1 or -1: how the game marks the way of the texture's second axis.</summary>
    static float Hand(MeshData m)
    {
        double same = 0;
        for (int t = 0; t < m.Indices.Length; t += 3)
        {
            var (a, b, c) = (m.Vertices[m.Indices[t]], m.Vertices[m.Indices[t + 1]], m.Vertices[m.Indices[t + 2]]);
            if (Tangent(a.Pos, b.Pos, c.Pos, a.Uv0, b.Uv0, c.Uv0) is not { } at) continue;
            same += MathF.Sign(Vector3.Dot(Vector3.Cross(a.Normal, at.U), at.V)) * a.Tangent.W;
        }
        return same < 0 ? -1 : 1;
    }

    static (Vector3 U, Vector3 V)? Tangent(Vector3 a, Vector3 b, Vector3 c, Vector2 u, Vector2 v, Vector2 w)
    {
        Vector3 e = b - a, f = c - a;
        Vector2 g = v - u, h = w - u;
        float det = g.X * h.Y - h.X * g.Y;
        return MathF.Abs(det) < 1e-12f ? null : ((e * h.Y - f * g.Y) / det, (f * g.X - e * h.X) / det);
    }

    /// <summary>The exported mesh as one of the 3D view, a part for each material.</summary>
    static (MeshData, List<int>) Back(ExportMesh m, float hand)
    {
        var o = new MeshData();
        var used = m.Materials.Distinct().ToList();
        var (vertices, indices) = (new List<Vertex>(), new List<int>());
        var sums = new Dictionary<(Vector3, Vector3, Vector2), Vector3>();
        static Vector3 Game(Vector3 p) => new(p.Z, p.X, p.Y);
        foreach (int k in used)
        {
            int start = indices.Count;
            for (int t = 0; t < m.Materials.Count; t++)
            {
                if (m.Materials[t] != k) continue;
                var c = Enumerable.Range(t * 3, 3).Select(i => new Vertex { Pos = Game(m.Points[m.Corners[i]]) / 2.54f, Normal = Game(m.Normals[i]), Uv0 = new(m.Uvs[i].X, 1 - m.Uvs[i].Y), Uv1 = new(-9, -9) }).ToArray();
                var (u, v) = Tangent(c[0].Pos, c[1].Pos, c[2].Pos, c[0].Uv0, c[1].Uv0, c[2].Uv0) ?? (Vector3.UnitX, Vector3.UnitY);
                for (int i = 0; i < 3; i++)
                {
                    float sign = MathF.Sign(Vector3.Dot(Vector3.Cross(c[i].Normal, u), v)) * hand;
                    var key = (c[i].Pos, c[i].Normal, c[i].Uv0);
                    sums[key] = sums.GetValueOrDefault(key) + (u.LengthSquared() > 0 ? Vector3.Normalize(u) : default);
                    c[i].Tangent = new(u, sign == 0 ? hand : sign);
                    indices.Add(vertices.Count);
                    vertices.Add(c[i]);
                }
            }
            o.Parts.Add(new($"exported {k}", start, indices.Count - start));
        }
        o.Vertices = [.. vertices];
        for (int i = 0; i < o.Vertices.Length; i++)
        {
            ref var v = ref o.Vertices[i];
            var u = sums[(v.Pos, v.Normal, v.Uv0)];
            u -= v.Normal * Vector3.Dot(u, v.Normal);
            v.Tangent = new(u.LengthSquared() > 1e-12f ? Vector3.Normalize(u) : Vector3.UnitX, v.Tangent.W);
        }
        o.Indices = [.. indices];
        o.UpdateBounds();
        return (o, used);
    }

    static MaterialData Saved(SceneData s, MaterialData was, ExportMaterial m, string folder)
    {
        if (m.Pictures.Count == 0) return new MaterialData { Path = m.Name, Hidden = true };
        byte[] Read(string map, out int size)
        {
            using var bmp = SKBitmap.Decode(Path.Combine(folder, m.Pictures[map]));
            using var plain = new SKBitmap(new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            bmp.CopyTo(plain, SKColorType.Rgba8888);
            size = bmp.Width;
            return plain.GetPixelSpan().ToArray();
        }
        string Put(string map, byte[] px, int size, bool srgb)
        {
            var d = new TextureData { Key = $"saved {m.Name} {map}", Mips = { new(size, size, 0, px.Length) }, Format = srgb ? Gl.SRGB8_ALPHA8 : Gl.RGBA8, PixelFormat = Gl.RGBA, PixelType = Gl.UNSIGNED_BYTE, MakeMips = true };
            d.Take(px.Length);
            px.CopyTo(d.Data, 0);
            s.Textures[d.Key] = d;
            return d.Key;
        }
        byte[] colour = Read("BaseColor", out int n), rough = Read("Roughness", out _), metal = Read("Metallic", out _), normal = Read("Normal", out _), ao = Read("AO", out _);
        for (int i = 0; i < rough.Length; i += 4) (rough[i + 1], rough[i + 2]) = (metal[i], 0);
        for (int i = 0; i < normal.Length; i += 4)
        {
            // back into the two numbers the game keeps a normal in
            float x = normal[i] / 127.5f - 1, y = normal[i + 1] / 127.5f - 1, z = Math.Max(normal[i + 2] / 127.5f - 1, 0), l = Math.Max(MathF.Abs(x) + MathF.Abs(y) + z, 1e-4f);
            (x, y) = (x / l, y / l);
            (normal[i], normal[i + 1], normal[i + 2]) = ((byte)Math.Clamp((x + y + 1.0039216f) * 127.5f + 0.5f, 0, 255), (byte)Math.Clamp((x - y + 1.0039216f) * 127.5f + 0.5f, 0, 255), 0);
        }
        return new MaterialData { Path = m.Name, Color = Put("c", colour, n, true), Surface = Put("s", rough, n, false), Normal = Put("n", normal, n, false), Occlusion = Put("o", ao, n, false), Reflects = was.Reflects, TwoSided = was.TwoSided };
    }

    static void Picture(string file, byte[] px, int w, int h)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgb888x, SKAlphaType.Opaque));
        for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(px, (h - 1 - y) * w * 4, bmp.GetPixels() + y * bmp.RowBytes, w * 4);
        using var f = File.Create(file);
        bmp.Encode(f, SKEncodedImageFormat.Png, 90);
    }

    /// <summary>--export-window folder : the button, its popup, what it saves and under which names.</summary>
    public static int Window(string folder)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("CS2WS_DATA is needed"); return 1; }
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        (w.Width, w.Height) = (1600, 940);
        int bad = 0, n = 0;
        void Check(string what, bool ok, string more = "") { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what} {more}"); }
        void Wait(double s = 0.3) => SelfTest.Pump(() => false, s);
        void Shot(string name) { Wait(0.8); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Card Skin(string key, int paint) => w.FindCard(BrowseMode.Skins, c => c.Skin!.WeaponKey == key && c.Skin.PaintIndex == paint)!;
        void Pick(Card c) { w.Pick(c); SelfTest.Pump(() => !w.TestReading, 10); Wait(); }
        void Go() { var going = w.Export(); SelfTest.Pump(() => going.IsCompleted, 60); }
        string[] In(string zip) { using var z = ZipFile.OpenRead(Path.Combine(folder, zip)); return [.. z.Entries.Select(e => e.FullName).Order()]; }
        w.TestExportTo(folder);

        Pick(Skin("ak47", 282));
        w.TestSetSticker(1, w.FindCard(BrowseMode.Stickers, c => ((Sticker)c.Payload).Id == 75)!);
        w.SetMode(BrowseMode.Skins);
        Wait();
        Check("the button is there", w.ExportRow.IsVisible && w.MenuExport.IsEnabled);
        w.ExportButton.Flyout!.ShowAt(w.ExportButton);
        Shot("popup");
        w.ExportButton.Flyout.Hide();
        var job = w.ExportJobOf()!;
        Check("what is asked for", job is { Size: 2048, DirectX: false, Zip: true, Name: "AK-47_Redline" } && job.Stickers.Count == 1, job.Name);
        Go();
        Check("a ZIP", File.Exists(Path.Combine(folder, "AK-47_Redline.zip")) && w.ExportOpen.IsVisible, w.TestStatus);
        var names = In("AK-47_Redline.zip");
        Check("with clean names", names.Contains("AK-47_Redline.fbx") && names.Contains("textures/AK-47_Redline_BaseColor.png") && names.Count(x => x.StartsWith("textures/AK-47_Redline_")) == names.Length - 1 && names.Length % 5 == 1, string.Join(" ", names));
        Shot("done");
        Go();
        Check("a second time beside it", File.Exists(Path.Combine(folder, "AK-47_Redline_2.zip")) && In("AK-47_Redline_2.zip").SequenceEqual(names));
        (w.ExportAs.SelectedIndex, w.ExportSize.SelectedIndex, w.ExportNormals.SelectedIndex, w.ExportStickers.IsChecked) = (1, 0, 1, false);
        job = w.ExportJobOf()!;
        Check("folder, 1K, DirectX, no stickers", !job.Zip && job.Size == 1024 && job.DirectX && job.Stickers.Count == 0);
        foreach (var (key, paint, name, files) in new[] { ("knife_karambit", 418, "Karambit_Doppler_Phase_1", 6), ("ak47", 0, "AK-47", 6), ("awp", 344, "AWP_Dragon_Lore", 11) })
        {
            Pick(Skin(key, paint));
            Go();
            var made = Directory.Exists(Path.Combine(folder, name)) ? Directory.GetFiles(Path.Combine(folder, name), "*", SearchOption.AllDirectories) : [];
            Check($"{name}: {made.Length} files", made.Length == files, string.Join(" ", made.Select(Path.GetFileName)));
        }
        Check("nothing half done is left", !Directory.EnumerateFileSystemEntries(folder, "*.part").Any());
        Pick(w.FindCard(BrowseMode.Skins, c => c.Skin!.IsGloves && !c.Skin.IsVanilla)!);
        Check("gloves have it too", w.ExportRow.IsVisible && w.ExportJobOf() != null && !w.ExportStickers.IsVisible, w.ExportJobOf()?.Name ?? "");
        Pick(Skin("coin:6130", 0));
        Check("a pin doesn't", !w.ExportRow.IsVisible && !w.MenuExport.IsEnabled && w.ExportJobOf() == null);
        Console.WriteLine($"{n} checks, {bad} failed");
        return bad;
    }
}
