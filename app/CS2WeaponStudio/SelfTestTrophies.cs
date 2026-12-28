using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

static class SelfTestTrophies
{
    /// --trophy-list : what is read about every trophy, a line each (misc/trolist.py prints the add-on's).
    public static int List()
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        using var game = GameFiles.Open(Cs2Locator.Find());
        var cat = Catalog.Build(game);
        foreach (var t in cat.Trophies.Values.OrderBy(t => t.Id))
            Console.WriteLine(string.Join(" ; ", ["T", "" + t.Id, t.Name, t.Place, "" + t.Event, t.Label, t.Model, t.IconPath, string.Join("|", t.Lines), t.About]));
        foreach (var c in cat.Coins.Values.OrderBy(c => c.Id))
            Console.WriteLine(string.Join(" ; ", ["C", "" + c.Id, c.Name, c.Shelf, c.Part, c.GroupName, c.Top, c.Label, c.Model, c.IconPath, "" + c.Colour, "" + c.Bars, c.Map, "" + (cat.Skins.First(s => s.WeaponKey == c.Key).Order - cat.Trophies.Count - 1)]));
        return 0;
    }

    /// --trophy-sheet folder [part=0/2] [frost] [back] : every different trophy as the 3D view draws it, on sheets, and whether it is all there.
    public static int Sheet(string[] a)
    {
        Directory.CreateDirectory(a[0]);
        using var game = GameFiles.Open(Cs2Locator.Find());
        var cat = Catalog.Build(game);
        const int W = 240, H = 320, Across = 7;
        using var off = new Offscreen(W, H);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        var loader = new SceneLoader(game, cat, Renderer.Formats(off.Gl));
        if (loader.WeatherTextures() is ({ } drops, { } ice)) r.SetWeather(drops, ice);
        var part = (a.FirstOrDefault(x => x.StartsWith("part="))?[5..] ?? "0/1").Split('/').Select(int.Parse).ToArray();
        float frost = a.Contains("frost") ? 1 : 0, yaw = a.Contains("back") ? MathF.PI + 0.3f : 0.3f;
        var all = cat.Trophies.Values.GroupBy(t => t.IconPath).Select(g => g.First()).Where((_, i) => i % part[1] == part[0]).ToList();
        using var sheet = new SkiaSharp.SKBitmap(Across * W, (all.Count + Across - 1) / Across * H);
        using var c = new SkiaSharp.SKCanvas(sheet);
        using var ink = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Yellow, IsAntialias = true };
        using var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.FromFamilyName("Segoe UI"), 11);
        int bad = 0;
        foreach (var (k, t) in all.Index())
        {
            var s = loader.Build(new SceneRequest(t.Key, 0, 0, 0, false, false));
            r.SetScene(s);
            var mid = (s.Min + s.Max) / 2;
            float far = (s.Max - s.Min).Length() * 2.1f;
            var v = new FrameView { Stickers = [], Outlines = [], Model = System.Numerics.Matrix4x4.Identity, Frost = frost };
            v.Eye = mid + new System.Numerics.Vector3(MathF.Sin(yaw), MathF.Cos(yaw), 0.14f) * far;
            v.View = System.Numerics.Matrix4x4.CreateLookAt(v.Eye, mid, System.Numerics.Vector3.UnitZ);
            v.Projection = Cam.Perspective(0.5f, W / (float)H, far * 0.2f, far * 3);
            for (int i = 0, seen = 0; i < 6000 && seen < 2; i++)
            {
                bool there = r.Settled && r.Current == s && !r.Compiling && !r.Loading;
                r.Render(off.Fbo, W, H, v);
                off.Gl.Finish();
                if (there) seen++; else Thread.Sleep(1);
            }
            var px = new byte[W * H * 4];
            off.Gl.BindFramebuffer(Gl.FRAMEBUFFER, off.Fbo);
            off.Gl.ReadPixels(0, 0, W, H, Gl.RGBA, Gl.UNSIGNED_BYTE, px);
            var missing = s.Draws.SelectMany(d => d.Materials).SelectMany(m => new[] { m.Color, m.Normal, m.Surface, m.Occlusion, m.Text }).Where(x => x.Length > 0 && !s.Textures.ContainsKey(x)).Distinct().ToList();
            var white = s.Draws.SelectMany(d => d.Materials).Where(m => m.Color == SceneLoader.White && m.Special is not (8 or 9)).Select(m => m.Path).ToList();
            bool ok = r.Current == s && missing.Count == 0 && white.Count == 0 && off.Gl.GetError() == 0;
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {t.Name}: {s.Draws[0].Mesh.Parts.Count} parts{(missing.Count > 0 ? ", missing " + string.Join(", ", missing) : "")}{(white.Count > 0 ? ", no colour " + string.Join(", ", white) : "")}");
            using var one = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(W, H, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
            System.Runtime.InteropServices.Marshal.Copy(px, 0, one.GetPixels(), px.Length);
            c.Save();
            c.Translate(k % Across * W, k / Across * H + H);
            c.Scale(1, -1);
            c.DrawBitmap(one, 0, 0);
            c.Restore();
            c.DrawText(t.Name, k % Across * W + 4, k / Across * H + 13, font, ink);
        }
        using (var file = File.Create(Path.Combine(a[0], $"sheet{part[0]}{(frost > 0 ? "_frost" : "")}{(yaw > 3 ? "_back" : "")}.png"))) sheet.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 90);
        Console.WriteLine($"{all.Count} trophies, {bad} problems");
        return bad == 0 ? 0 : 1;
    }

    /// --coin-sheet folder [part=0/4] [only=shelf] [frost] [back] : every coin, medal and pin as the 3D view draws it, next to the game's own picture.
    public static int Coins(string[] a)
    {
        Directory.CreateDirectory(a[0]);
        using var game = GameFiles.Open(Cs2Locator.Find());
        var cat = Catalog.Build(game);
        const int W = 150, H = 130, Pairs = 6, Down = 8;
        using var off = new Offscreen(W * 2, H * 2);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        var loader = new SceneLoader(game, cat, Renderer.Formats(off.Gl));
        if (loader.WeatherTextures() is ({ } drops, { } ice)) r.SetWeather(drops, ice);
        var part = (a.FirstOrDefault(x => x.StartsWith("part="))?[5..] ?? "0/1").Split('/').Select(int.Parse).ToArray();
        var only = a.FirstOrDefault(x => x.StartsWith("only="))?[5..];
        float frost = a.Contains("frost") ? 1 : 0, yaw = a.Contains("back") ? MathF.PI : -0.42f;
        var all = cat.Coins.Values.Where(c => only == null || only.Split(',').Any(o => c.Shelf == o || c.Part == o || c.Id.ToString() == o)).OrderBy(c => cat.Skins.First(s => s.WeaponKey == c.Key).Order).Where((_, i) => i % part[1] == part[0]).ToList();
        using var ink = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Yellow, IsAntialias = true };
        using var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.FromFamilyName("Segoe UI"), 10);
        int bad = 0;
        SkiaSharp.SKBitmap? sheet = null;
        SkiaSharp.SKCanvas? c = null;
        void Save(int page) { if (sheet == null) return; using (var file = File.Create(Path.Combine(a[0], $"coins{part[0]}_{page}.png"))) sheet.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 90); c!.Dispose(); sheet.Dispose(); sheet = null; }
        foreach (var (n, t) in all.Index())
        {
            int k = n % (Pairs * Down);
            if (k == 0) { Save(n / (Pairs * Down) - 1); sheet = new SkiaSharp.SKBitmap(Pairs * W * 2, Down * H); c = new SkiaSharp.SKCanvas(sheet); c.Clear(new SkiaSharp.SKColor(40, 40, 40)); }
            var s = loader.Build(new SceneRequest(t.Key, 0, 0, 0, false, false));
            r.SetScene(s);
            var mid = (s.Min + s.Max) / 2;
            float far = (s.Max - s.Min).Length() * 1.7f;
            var v = new FrameView { Stickers = [], Outlines = [], Model = System.Numerics.Matrix4x4.Identity, Frost = frost };
            v.Eye = mid + new System.Numerics.Vector3(MathF.Sin(yaw), MathF.Cos(yaw), -0.14f) * far;
            v.View = System.Numerics.Matrix4x4.CreateLookAt(v.Eye, mid, System.Numerics.Vector3.UnitZ);
            v.Projection = Cam.Perspective(0.5f, W / (float)H, far * 0.2f, far * 3);
            // the picture after the one in which it took its place
            for (int i = 0, seen = 0; i < 6000 && seen < 2; i++)
            {
                bool there = r.Settled && r.Current == s && !r.Compiling && !r.Loading;
                r.Render(off.Fbo, W * 2, H * 2, v);
                off.Gl.Finish();
                if (there) seen++; else Thread.Sleep(1);
            }
            var px = new byte[W * H * 16];
            off.Gl.BindFramebuffer(Gl.FRAMEBUFFER, off.Fbo);
            off.Gl.ReadPixels(0, 0, W * 2, H * 2, Gl.RGBA, Gl.UNSIGNED_BYTE, px);
            var parts = s.Draws.SelectMany(d => d.Materials).ToList();
            var missing = parts.SelectMany(m => new[] { m.Color, m.Normal, m.Surface, m.Occlusion, m.Text, m.Glitter, m.TintMask, m.Detail }).Where(x => x.Length > 0 && !s.Textures.ContainsKey(x)).Distinct().ToList();
            var white = parts.Where(m => m.Color == SceneLoader.White && m.Special is not (8 or 9)).Select(m => m.Path).ToList();
            bool ok = r.Current == s && missing.Count == 0 && white.Count == 0 && off.Gl.GetError() == 0 && parts.Any(m => !m.Hidden);
            if (!ok) bad++;
            if (!ok) Console.WriteLine($"FAIL {t.Id} {t.Name}{(missing.Count > 0 ? ", missing " + string.Join(", ", missing) : "")}{(white.Count > 0 ? ", no colour " + string.Join(", ", white) : "")}");
            using var one = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(W * 2, H * 2, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
            System.Runtime.InteropServices.Marshal.Copy(px, 0, one.GetPixels(), px.Length);
            int x0 = k % Pairs * W * 2, y0 = k / Pairs * H;
            c!.Save();
            c.Translate(x0, y0 + H);
            c.Scale(1, -1);
            using (var im = SkiaSharp.SKImage.FromBitmap(one)) c.DrawImage(im, new SkiaSharp.SKRect(0, 0, W, H), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
            c.Restore();
            if (game.Read(t.IconPath) is { } raw)
            {
                using var file = new ValveResourceFormat.Resource();
                file.Read(new MemoryStream(raw));
                using var icon = ((ValveResourceFormat.ResourceTypes.Texture)file.DataBlock!).GenerateBitmap();
                using var im = SkiaSharp.SKImage.FromBitmap(icon);
                float q = Math.Min(W / (float)icon.Width, H / (float)icon.Height);
                c.DrawImage(im, new SkiaSharp.SKRect(x0 + W + (W - icon.Width * q) / 2, y0 + (H - icon.Height * q) / 2, x0 + W + (W + icon.Width * q) / 2, y0 + (H + icon.Height * q) / 2), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
            }
            else { bad++; Console.WriteLine($"FAIL {t.Name}: no picture {t.IconPath}"); }
            c.DrawText($"{t.Id} {t.Top} {t.Label}", x0 + 3, y0 + 11, font, ink);
        }
        Save((all.Count - 1) / (Pairs * Down));
        Console.WriteLine($"{all.Count} coins, {bad} problems");
        return bad == 0 ? 0 : 1;
    }

    /// --trophy-test folder [blender] : the trophies in the window: the list, the search, the text fields, undo, the 3D view and what Blender
    /// would get. blender: only sends some to the Blender on the test port.
    public static int Run(string folder, bool blender)
    {
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        var w = new MainWindow { Width = 1500, Height = 1000 };
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        void P() => SelfTest.Pump(() => true, 0.01);
        void Wait(double s = 0.3) => SelfTest.Pump(() => false, s);
        void Shot(string name) { Wait(0.8); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Card Find(string name) => w.FindCard(BrowseMode.Skins, c => c.Skin is { IsKept: true } s && s.WeaponName == name)!;
        w.SetWorkspace(0);
        if (blender)
        {
            void Do(Task t) => SelfTest.Pump(() => t.IsCompleted, 60);
            Do(w.WaitLinked());
            foreach (var (name, own) in new[] { ("Champion at PGL Singapore 2026", false), ("Quarterfinalist at PGL Singapore 2026", true), ("Finalist at BLAST.tv Paris 2023", false), ("Semifinalist at DreamHack 2013", false),
                ("Premier Season Five Medal (Red, 3 bars)", false), ("El Dorado Map Coin", false), ("2027 Service Medal (Level 6)", false), ("Global Offensive Badge", false) })
            {
                w.Pick(Find(name));
                Wait();
                if (own) w.TestTrophyLine(4, "Ägypten • 42");
                Do(w.TestSend());
                Check($"{name} arrives{(own ? " with its own text" : "")}: {w.StatusText.Text}", !w.StatusText.Text!.Contains("failed") && w.StatusText.Text.Contains(name));
            }
            Console.WriteLine($"{n} checks, {bad} problems");
            return bad == 0 ? 0 : 1;
        }
        w.TestFilter("Misc", "trophies");
        Wait();
        var shown = w.TestShown;
        Check($"Misc > Tournament Trophies lists them all: {shown.Count}", shown.Count == 100 && w.Sidebar.Rows.Any(x => x is { Text: "Tournament Trophies", Count: 100, Inner: true, On: true, Expanded: true }));
        var events = w.Sidebar.Rows.Where(x => x.Deep).ToList();
        Check($"below it every event, the newest first: {string.Join(", ", events.Take(3).Select(x => $"{x.Text} {x.Count}"))} ...", events.Count == 25 && events.All(x => x.Count == 4) && events[0].Text == "PGL Singapore 2026" && events[1].Text == "IEM Cologne 2026" && events[^1].Text == "DreamHack 2013");
        Check($"no name is cut off: {string.Join(", ", w.Sidebar.TestCut())}", w.Sidebar.TestCut().Count == 0);
        Check($"the newest first, by place: {string.Join(", ", shown.Take(4).Select(c => c.Top + " " + c.Name))}", shown.Take(4).Select(c => c.Top).SequenceEqual(Trophy.Places) && shown.Take(4).All(c => c.Name == "PGL Singapore 2026"));
        Shot("1_list");
        events[1].Click!();
        Wait();
        Check($"a click on IEM Cologne 2026 shows its four: {string.Join(", ", w.TestShown.Select(c => c.Top))}", w.TestShown.Count == 4 && w.TestShown.All(c => c.Name == "IEM Cologne 2026") && w.TestShown.Select(c => c.Top).SequenceEqual(Trophy.Places)
            && w.BrowseTitle.Text == "Tournament Trophies, IEM Cologne 2026" && w.Sidebar.Rows.Single(x => x.On).Text == "IEM Cologne 2026" && w.Sidebar.Rows.Count(x => x.Deep) == 25);
        Shot("1b_event");
        w.Sidebar.Rows.First(x => x.Text == "Tournament Trophies").Click!();
        Wait();
        Check("a click on the trophies shows all again", w.TestShown.Count == 100 && w.BrowseTitle.Text == "Tournament Trophies");
        w.Sidebar.Rows.First(x => x.Text == "Tournament Trophies").Click!();
        Wait();
        Check($"another one closes them ({w.TestShown.Count} in Tournaments)", w.Sidebar.Rows.All(x => !x.Deep) && w.TestShown.Count == 192 && w.BrowseTitle.Text == "Tournaments");
        w.TestFilter("All", "");
        var every = w.TestShown.ToList();
        Check("in All items they come last", every.Skip(every.Count - 634).Take(100).All(c => c.Skin!.IsTrophy) && every.Skip(every.Count - 534).All(c => c.Skin!.IsKept) && every.Take(every.Count - 634).All(c => !c.Skin!.IsKept));

        // coins, medals and pins: an entry each, most with one more level
        foreach (var (shelf, count, first, parts) in new[]
        {
            ("Major Coins", 92, "PGL Singapore 2026", 23), ("Service Medals", 75, "2027", 13), ("Premier Medals", 145, "Season 5", 5), ("Operation Coins", 37, "Operation Riptide", 11),
            ("Pins", 79, "Collectible Pins", 3), ("Map Coins", 100, "CS2 Maps", 2), ("Badges", 6, "", 0),
        })
        {
            w.TestFilter("Misc", "");
            w.Sidebar.Rows.First(x => x.Text == (shelf == "Major Coins" ? "Tournaments" : "Medals and Coins")).Click!();
            w.Sidebar.Rows.First(x => x.Text == shelf).Click!();
            Wait(0.1);
            var below = w.Sidebar.Rows.Where(x => x.Deep).ToList();
            Check($"{shelf}: {w.TestShown.Count} in {below.Count} groups, first {below.FirstOrDefault()?.Text}", w.TestShown.Count == count && below.Count == parts && (parts == 0 || below[0].Text == first && below.Sum(x => x.Count) == count)
                && w.BrowseTitle.Text == shelf && w.Sidebar.TestCut().Count == 0);
            if (parts == 0) continue;
            below[^1].Click!();
            Wait(0.1);
            Check($"  {below[^1].Text}: {string.Join(", ", w.TestShown.Take(4).Select(c => $"{c.Top} / {c.Name}"))}", w.TestShown.Count == below[^1].Count && w.BrowseTitle.Text == $"{shelf}, {below[^1].Text}" && w.TestShown.All(c => c.Top.Length > 0 && c.Name.Length > 0));
        }
        w.TestFilter("Misc", "medals/2026");
        Shot("1c_medals");
        w.TestFilter("Misc", "premier/5");
        Shot("1d_premier");
        w.TestFilter("Misc", "");
        Shot("1e_misc");
        w.TestFilter("All", "");
        foreach (var words in new[] { "2027 service medal level 6", "premier season five red 3 bars", "howl pin", "el dorado map coin", "diamond katowice 2019", "operation hydra gold", "loyalty badge" })
        {
            w.TestSearch(words);
            Check($"\"{words}\" finds {w.TestShown.FirstOrDefault()?.Skin!.FullName} ({w.TestShown.Count})", w.TestShown.Count > 0 && w.TestShown.Any(c => c.Skin!.IsKept));
        }
        w.TestSearch("");
        foreach (var (words, want) in new[] { ("furia trophy champion", "Champion at PGL Singapore 2026"), ("s1mple", "Champion at PGL Stockholm 2021"), ("karrigan falcons", "Champion at IEM Cologne 2026"), ("major cup semifinalist austin", "Semifinalist at BLAST.tv Austin 2025") })
        {
            w.TestSearch(words);
            Check($"\"{words}\" finds {want} ({w.TestShown.Count} shown)", w.TestShown.Any(c => c.Skin!.WeaponName == want));
        }
        w.TestSearch("");

        var cup = Find("Champion at PGL Singapore 2026");
        w.Pick(cup);
        Wait();
        Check("the editor names it", w.TestSelected == "Champion at PGL Singapore 2026" && w.Editor.IsVisible);
        Check($"its text is there: {string.Join(" | ", w.TestTrophyFields)}", w.TrophyRows.IsVisible && w.TestTrophyFields.Length == 7 && w.TestTrophyFields[1] == "FURIA");
        Check("nothing a trophy doesn't have", !w.StatTrakRow.IsVisible && !w.NameTagRow.IsVisible && !w.PatternRow.IsVisible && !w.ModelRow.IsVisible && !w.ArmatureRow.IsVisible && !w.WearSection.IsVisible && !w.TestTakesStickers);
        Check("unchanged, Blender uses its own", w.BuildRequest() is { TrophyText.Length: 0, DefIndex: 5419, PaintIndex: 0, Armature: false });
        Shot("2_editor");
        w.TestTrophyLine(1, "Lollp");
        w.TestTrophyLine(6, "Zoë's Ägypten 42 ♥");
        Wait(0.9);
        Check("a changed text is sent", w.BuildRequest().TrophyText is { Length: 7 } t7 && t7[1] == "Lollp" && t7[0] == "PGL Singapore 2026");
        w.Set3D(true);
        Wait();
        Check("the view opens, its buttons name the sides", w.StagePane.IsVisible && w.LookLeft.Content is "Front" && w.LookRight.Content is "Back");
        using var off = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
        void Show(string name)
        {
            w.TestStage(off, Path.Combine(folder, name + ".view.png"), P);
            // something has to stand in the middle: the background is the same from left to right
            using var b = SkiaSharp.SKBitmap.Decode(Path.Combine(folder, name + ".view.png"));
            int busy = 0;
            for (int y = 0; y < b.Height; y += 4) if (Math.Abs(b.GetPixel(b.Width / 2, y).Green - b.GetPixel(4, y).Green) > 12) busy++;
            Check($"{name}: the trophy is in the picture ({busy * 400 / b.Height} %)", busy * 400 / b.Height > 50);
            Shot(name);
        }
        Show("3_own_text");
        Check("it shows the trophy", w.Stage.HasScene && w.Stage.TestSettled);
        w.Undo();
        Wait(0.6);
        Check($"undo takes a step back: {w.TestTrophyFields[6]}, {w.TestTrophyFields[1]}", w.TestTrophyFields[6] != "Zoë's Ägypten 42 ♥");
        w.Redo();
        Wait(0.6);
        Check("redo", w.TestTrophyFields[6] == "Zoë's Ägypten 42 ♥");
        var saved = w.TestStateJson();
        w.Pick(Find("Quarterfinalist at IEM Cologne 2026"));
        Wait();
        Check($"another one has its own text: {string.Join(" | ", w.TestTrophyFields)}", w.TestTrophyFields.Length == 5 && w.TestTrophyFields[1] == "Falcons" && w.BuildRequest().TrophyText.Length == 0);
        Show("4_quarterfinalist");
        w.TestRestore(JsonSerializer.Deserialize(saved, StateJson.Default.ItemState)!);
        Wait();
        Check("what was saved comes back with its text", w.TestSelected == "Champion at PGL Singapore 2026" && w.TestTrophyFields[1] == "Lollp" && w.BuildRequest().TrophyText.Length == 7);
        w.Pick(Find("Champion at MLG Columbus 2016"));
        Wait();
        Check("the older ones have no fields", !w.TrophyRows.IsVisible && w.BuildRequest().TrophyText.Length == 0);
        w.FrostSlider.Value = 0.8;
        Show("5_columbus_frost");
        w.FrostSlider.Value = 0;
        foreach (var (name, file) in new[] { ("Premier Season Five Medal (Light Blue, 4 bars)", "6_premier"), ("2026 Service Medal (Level 3)", "7_medal"), ("Cologne 2026 Diamond Coin", "8_diamond"), ("El Dorado Map Coin", "9_map") })
        {
            w.Pick(Find(name));
            Wait();
            Check($"{name} in the editor, nothing a coin doesn't have", w.TestSelected == name && !w.TrophyRows.IsVisible && !w.StatTrakRow.IsVisible && !w.ArmatureRow.IsVisible && !w.WearSection.IsVisible && w.LookLeft.Content is "Front"
                && w.BuildRequest() is { Armature: false, PaintIndex: 0, TrophyText.Length: 0 });
            Show(file);
        }
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47" } s && s.Name.StartsWith("Redline"))!);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        Check("and back to a rifle", !w.TrophyRows.IsVisible && w.StatTrakRow.IsVisible && w.LookLeft.Content is "Left");
        // nobody holds a trophy
        w.SetWorkspace(1);
        Wait();
        w.TestPickWeapon();
        w.TestFilter("Misc", "");
        Wait();
        Check($"Viewmodel doesn't offer them ({w.TestShown.Count} in Misc)", w.TestShown.Count > 0 && w.TestShown.All(c => !c.Skin!.IsKept) && w.Sidebar.Rows.All(x => x.Text is not ("Tournament Trophies" or "Pins" or "Service Medals")));
        w.TestSearch("champion");
        Check("nor finds them", w.TestShown.All(c => !c.Skin!.IsKept));
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad == 0 ? 0 : 1;
    }
}
