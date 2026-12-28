using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CS2WeaponStudio.Link;

namespace CS2WeaponStudio;

/// <summary>Development checks without a screen:
/// --screenshot out.png [search text] [card index to select]   renders the window after the icons are loaded
/// --send defindex paintindex wear seed                       sends one import to Blender and prints the reply</summary>
static class SelfTest
{
    public static int Screenshot(string path, string[] rest)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        Pump(() => w.Ready.IsCompleted || w.ChooseCs2.IsVisible, 120);
        if (!w.Ready.IsCompleted) { Console.WriteLine("game files not loaded: " + w.LoadingText.Text); return 1; }
        // "stickers:<search>" opens the sticker browser; "cat:<category>:<weapon key>" opens a category
        var q = rest.Length > 0 ? rest[0] : "";
        if (q.StartsWith("pw:")) { w.PwToggle.IsChecked = true; q = q[3..]; Pump(() => false, 1); }
        if (q.StartsWith("stickers:")) { w.SetMode(BrowseMode.Stickers); q = q[9..]; }
        else if (q.StartsWith("charms:")) { w.SetMode(BrowseMode.Charms); q = q[7..]; }
        else if (q.StartsWith("stickercol:")) { w.SetMode(BrowseMode.Stickers); var p = q.Split(':'); w.TestFilter(p[1], p.Length > 2 ? p[2] : ""); q = ""; }
        else if (q.StartsWith("cat:")) { var p = q.Split(':'); w.TestFilter(p[1], p.Length > 2 ? p[2] : ""); q = ""; }
        if (q.Length > 0) w.TestSearch(q);
        Pump(() => false, 1);
        if (rest.Length > 1 && int.TryParse(rest[1], out var idx) && idx < w.Shown.Count) w.Select(w.Shown[idx]);
        // wait until the icons of the visible cards are loaded
        Pictures(w);
        Pump(() => false, 1);
        var frame = w.CaptureRenderedFrame();
        frame?.Save(path);
        Console.WriteLine($"{w.Shown.Count} cards shown, {w.CountText.Text}; saved {path}");
        return frame == null ? 1 : 0;
    }

    /// --item-test out.png : with Blender running, sets up AK-47 | Redline with two stickers and a charm,
    /// takes a screenshot in the Stickers tab and sends the import.
    public static int ItemTest(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        Pump(() => w.Ready.IsCompleted, 120);
        var t = w.WaitLinked();
        Pump(() => t.IsCompleted, 10);
        var ak = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" });
        if (ak == null) { Console.WriteLine("no redline"); return 1; }
        w.Select(ak);
        Pump(() => w.SlotCount > 0, 30);
        Console.WriteLine($"slots: {w.SlotCount}; note: {w.StickerNote.Text}");
        var holo = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo");
        var gold = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Gold");
        var charm = w.FindCard(BrowseMode.Charms, c => true);
        if (holo != null) w.TestSetSticker(1, holo);
        if (gold != null) w.TestSetSticker(2, gold);
        if (charm != null) w.TestSetCharm(charm);
        w.TestOpenSlot(3);
        Pump(() => false, 1);
        Pictures(w);
        Pump(() => false, 1);
        w.CaptureRenderedFrame()?.Save(path);
        var req = w.BuildRequest();
        Console.WriteLine($"request: {req.Stickers.Count} stickers [{string.Join(", ", req.Stickers)}], charm {req.Charm}");
        var link = TestLink();
        try
        {
            // off the UI thread: waiting on it here would block the continuations
            var send = Task.Run(() => link.ImportSkin(req));
            Pump(() => send.IsCompleted, 300);
            Console.WriteLine("reply: " + send.GetAwaiter().GetResult());
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    /// --list-skins out.tsv : every skin card as weapon, finish, defindex, paint index
    public static int ListSkins(string path)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        File.WriteAllLines(path, cat.Skins.Select(s => $"{s.WeaponName}\t{s.Name}\t{s.DefIndex}\t{s.PaintIndex}\t{s.Category}"));
        Console.WriteLine($"{cat.Skins.Count} skins written to {path}");
        return 0;
    }

    /// --debug-catalog [sticker search] : counts, glove items and how each matching sticker icon resolves
    public static int DebugCatalog(string[] a)
    {
        var root = Game.Cs2Locator.Find();
        using var game = Game.GameFiles.Open(root);
        var cat = Game.Catalog.Build(game);
        foreach (var g in cat.Skins.GroupBy(s => s.Category)) Console.WriteLine($"{g.Key}: {g.Count()}");
        foreach (var g in cat.Skins.Where(s => s.IsGloves).GroupBy(s => s.WeaponName)) Console.WriteLine($"  glove {g.Key}: {g.Count()}");
        Console.WriteLine($"stickers {cat.Stickers.Count}, charms {cat.Charms.Count}");
        foreach (var g in cat.CharmCollections) Console.WriteLine($"  charm collection {g.Label}: {cat.Charms.Count(c => c.Group == g.Label)}");
        foreach (var c in cat.Charms.Where(c => c.Group == Game.Catalog.SlabGroup)) Console.WriteLine($"  slab {c.Id} {c.Name} | {c.IconPath} | {c.Rarity}");
        Console.WriteLine("  tournaments: " + string.Join(", ", cat.StickerCollections.Where(c => c.Tournament).Take(8).Select(c => c.Label)) + $" ... ({cat.StickerCollections.Count(c => c.Tournament)})");
        Console.WriteLine("  capsules: " + string.Join(", ", cat.StickerCollections.Where(c => !c.Tournament).Take(8).Select(c => c.Label)) + $" ... ({cat.StickerCollections.Count(c => !c.Tournament)})");
        if (game.HasPerfectWorld)
        {
            var pwSkins = cat.Skins.Where(s => game.HasPerfectWorldVersion(s.IconPath)).ToList();
            var pwStickers = cat.Stickers.Where(s => game.HasPerfectWorldVersion(s.IconPath)).ToList();
            Console.WriteLine($"perfect world: {pwSkins.Count} skins, {pwStickers.Count} stickers; e.g. "
                + string.Join(", ", pwSkins.Take(6).Select(s => $"{s.FullName} ({s.DefIndex}/{s.PaintIndex})")));
        }
        if (a.Length > 0)
            foreach (var st in cat.Stickers.Where(s => s.Search.Contains(a[0])).Take(40))
            {
                var raw = game.Read(st.IconPath);
                string res;
                if (raw == null) res = "MISSING";
                else
                {
                    try
                    {
                        using var r = new ValveResourceFormat.Resource();
                        r.Read(new MemoryStream(raw));
                        var tex = (ValveResourceFormat.ResourceTypes.Texture)r.DataBlock!;
                        using var bmp = tex.GenerateBitmap();
                        res = $"ok {bmp.Width}x{bmp.Height}";
                    }
                    catch (Exception e) { res = "ERROR " + e.GetType().Name + ": " + e.Message; }
                }
                Console.WriteLine($"{st.Id} {st.Name} | {st.Material} | {res}");
            }
        return 0;
    }

    /// <summary>A console link for an item, as the game writes it (key byte 0): for tests.</summary>
    public static string EncodeLink(int def, int paint, float wear, int seed, int kills, string name,
        (int Slot, int Id, float Wear, float OffX, float OffY, float Rot)[] stickers, (int Id, int Pattern)? charm, int wrapped = 0)
    {
        var p = new List<byte>();
        void Var(ulong v) { while (v >= 0x80) { p.Add((byte)(v | 0x80)); v >>= 7; } p.Add((byte)v); }
        void Tag(int f, int w) => Var((ulong)(f << 3 | w));
        void Fx(List<byte> to, int f, float v) { var t = new List<byte>(); to.Add((byte)(f << 3 | 5)); to.AddRange(BitConverter.GetBytes(v)); }
        Tag(3, 0); Var((ulong)def);
        Tag(4, 0); Var((ulong)paint);
        Tag(7, 0); Var((uint)BitConverter.SingleToInt32Bits(wear));
        Tag(8, 0); Var((ulong)seed);
        if (kills >= 0) { Tag(10, 0); Var((ulong)kills); }
        if (name.Length > 0) { var b = System.Text.Encoding.UTF8.GetBytes(name); Tag(11, 2); Var((ulong)b.Length); p.AddRange(b); }
        foreach (var st in stickers)
        {
            var m = new List<byte> { 1 << 3, (byte)st.Slot, 2 << 3 };
            var id = (ulong)st.Id; while (id >= 0x80) { m.Add((byte)(id | 0x80)); id >>= 7; } m.Add((byte)id);
            Fx(m, 3, st.Wear); Fx(m, 5, st.Rot); Fx(m, 7, st.OffX); Fx(m, 8, st.OffY);
            Tag(12, 2); Var((ulong)m.Count); p.AddRange(m);
        }
        if (charm is { } c)
        {
            var m = new List<byte> { 2 << 3 };
            var id = (ulong)c.Id; while (id >= 0x80) { m.Add((byte)(id | 0x80)); id >>= 7; } m.Add((byte)id);
            m.Add(10 << 3);
            var pt = (ulong)c.Pattern; while (pt >= 0x80) { m.Add((byte)(pt | 0x80)); pt >>= 7; } m.Add((byte)pt);
            if (wrapped > 0)
            {
                m.Add(12 << 3);
                var wv = (ulong)wrapped; while (wv >= 0x80) { m.Add((byte)(wv | 0x80)); wv >>= 7; } m.Add((byte)wv);
            }
            Tag(20, 2); Var((ulong)m.Count); p.AddRange(m);
        }
        var payload = p.ToArray();
        var crcIn = new byte[payload.Length + 1];
        payload.CopyTo(crcIn, 1);
        uint crc = System.IO.Hashing.Crc32.HashToUInt32(crcIn);
        uint folded = (crc & 0xFFFF) ^ (uint)(payload.Length * (long)crc);
        var all = new List<byte> { 0 };
        all.AddRange(payload);
        all.AddRange(new[] { (byte)(folded >> 24), (byte)(folded >> 16), (byte)(folded >> 8), (byte)folded });
        return "csgo_econ_action_preview " + Convert.ToHexString(all.ToArray());
    }

    /// --link-test out.png : loads a made-up link for AK-47 | Redline into the editor, screenshots it and sends it to Blender
    public static int LinkTest(string path, string? given = null)
    {
        var link = given ?? EncodeLink(7, 282, 0.05f, 77, 500, "Link Test",
            [(0, 12617, 0.2f, 0, 0, 0), (0, 12618, 0f, 0.05f, -0.02f, 30f), (2, 4149, 0.5f, 0, 0, 0)], (145, 1234));
        File.WriteAllText(Path.ChangeExtension(path, ".link.txt"), link);
        Console.WriteLine("link: " + link);
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        Pump(() => w.Ready.IsCompleted, 120);
        var t = w.WaitLinked();
        Pump(() => t.IsCompleted, 10);
        w.LoadLink(link);
        Pump(() => w.SlotCount > 0, 30);
        Pump(() => false, 2);
        w.CaptureRenderedFrame()?.Save(path);
        var req = w.BuildRequest();
        Console.WriteLine($"editor: wear {req.Wear} uncapped {req.Uncapped} seed {req.Seed} stattrak {req.StatTrak} {req.Kills} name '{req.NameTag}'");
        Console.WriteLine($"stickers: {string.Join(" ", req.Stickers)}");
        Console.WriteLine($"charm: {req.Charm}; note: {w.LinkNote.Text}; search box: '{w.SearchBox.Text}'");
        Console.WriteLine("tiles: " + string.Join(" | ", w.TestTileRow.OfType<Avalonia.Controls.Border>()
            .Select(b => ((b.Child as Avalonia.Controls.Grid)?.Children.OfType<Avalonia.Controls.Grid>().FirstOrDefault()?.Children
                .OfType<Avalonia.Controls.TextBlock>().FirstOrDefault()?.Text ?? "?")
                + ": " + ((b.Child as Avalonia.Controls.Grid)?.Children.OfType<Avalonia.Controls.TextBlock>().FirstOrDefault()?.Text ?? ""))));
        var link2 = TestLink();
        var send = Task.Run(() => link2.ImportSkin(req));
        Pump(() => send.IsCompleted, 300);
        try { Console.WriteLine("reply: " + send.GetAwaiter().GetResult()); return 0; }
        catch (Exception e) { Console.WriteLine("error: " + e.Message); return 1; }
    }

    /// --slab-test out.png : picks the Sticker Slab for an AK-47 | Redline, then its sticker, screenshots, sends it;
    /// then loads a link with a slab and checks the slab's sticker comes along.
    public static int SlabTest(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        Pump(() => w.Ready.IsCompleted, 120);
        var t = w.WaitLinked();
        Pump(() => t.IsCompleted, 10);
        var ak = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!;
        w.Select(ak);
        Pump(() => w.SlotCount > 0, 30);
        var slab = w.FindCard(BrowseMode.Charms, c => c.Group == Game.Catalog.SlabGroup)!;
        w.TestSetCharm(slab);
        Console.WriteLine($"after slab: mode {w.Mode}, active {w.ActiveSlot}, header '{w.PickTitle.Text}'");
        var sticker = w.FindCard(BrowseMode.Stickers, c => c.Name.StartsWith("device (Gold)"))!;
        w.Pick(sticker);
        Console.WriteLine($"after sticker: mode {w.Mode}");
        Pump(() => false, 2);
        w.CaptureRenderedFrame()?.Save(path);
        var req = w.BuildRequest();
        Console.WriteLine($"request charm: {req.Charm}");
        var link = TestLink();
        var send = Task.Run(() => link.ImportSkin(req));
        Pump(() => send.IsCompleted, 300);
        try { Console.WriteLine("reply: " + send.GetAwaiter().GetResult()); }
        catch (Exception e) { Console.WriteLine("error: " + e.Message); return 1; }
        // a link with a slab and its sticker
        var text = EncodeLink(7, 282, 0.2f, 1, -1, "", [], (37, 0), ((Game.Sticker)sticker.Payload).Id);
        w.LoadLink(text);
        Pump(() => false, 1);
        Console.WriteLine($"link charm: {w.BuildRequest().Charm}");
        return 0;
    }

    public static int Send(string[] a)
    {
        var link = TestLink();
        var st = link.Hello().GetAwaiter().GetResult();
        Console.WriteLine($"hello: connected={st.Connected} addon={st.AddonVersion} blender={st.BlenderVersion} problem={st.Problem}");
        if (!st.Connected) return 1;
        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var req = new ImportRequest(int.Parse(a[0]), int.Parse(a[1]), double.Parse(a[2], inv), int.Parse(a[3]));
            // optional key=value options: stattrak=123 nametag=text model=LEGACY armature=1 wet=0.5 frost=1 uncapped=1 res=512
            foreach (var kv in a.Skip(4).Select(x => x.Split('=', 2)).Where(x => x.Length == 2))
                req = kv[0] switch
                {
                    "stattrak" => req with { StatTrak = true, Kills = int.Parse(kv[1]) },
                    "nametag" => req with { NameTag = kv[1] },
                    "model" => req with { Model = kv[1] },
                    "armature" => req with { Armature = kv[1] == "1" },
                    "wet" => req with { Wet = double.Parse(kv[1], inv) },
                    "frost" => req with { Frost = double.Parse(kv[1], inv) },
                    "uncapped" => req with { Uncapped = kv[1] == "1" },
                    "res" => req with { GloveResolution = int.Parse(kv[1]) },
                    "pw" => req with { PerfectWorld = kv[1] == "1" },
                    "small" => req with { SmallFlakes = kv[1] == "1" },
                    _ => req,
                };
            var msg = link.ImportSkin(req).GetAwaiter().GetResult();
            Console.WriteLine("reply: " + msg);
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    /// <summary>The link for tests: the port in the test settings, never the normal port (a Blender the user has open
    /// listens there, and test imports must not land in it).</summary>
    /// --vm-test out.png : with Blender running on the test port, sets up a viewmodel (a T agent, Sport Gloves, AK-47 |
    /// Redline with a sticker, the Inspect clip at 30 FPS), takes screenshots and sends it.
    public static int VmTest(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        Pump(() => w.Ready.IsCompleted, 120);
        var t = w.WaitLinked();
        Pump(() => t.IsCompleted, 10);
        TestLink();                                       // refuses the user's port
        w.SetViewmodel(true);
        Console.WriteLine($"viewmodel on; gloves in the skins list: {w.Shown.Count(c => c.Skin is { IsGloves: true })}");
        var agent = w.FindCard(BrowseMode.Agents, c => c.Payload is Game.Agent { Team: "t" } a && a.Rarity != "default");
        w.SetMode(BrowseMode.Agents);
        Console.WriteLine($"agents mode: {w.Shown.Count} cards, header '{w.PickTitle.Text}'");
        if (agent != null) w.Pick(agent);
        var glove = w.FindCard(BrowseMode.Gloves, c => c.Skin is { WeaponName: "Sport Gloves" });
        w.SetMode(BrowseMode.Gloves);
        Console.WriteLine($"gloves mode: {w.Shown.Count} cards");
        if (glove != null) w.Pick(glove);
        var ak = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" });
        if (ak == null) { Console.WriteLine("no redline"); return 1; }
        w.Select(ak);
        Pump(() => w.SlotCount > 0 && w.ClipBox.ItemCount > 0, 60);
        var holo = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo");
        if (holo != null) w.TestSetSticker(1, holo);
        if (w.ClipBox.Items.OfType<string>().Contains("Inspect 1")) w.ClipBox.SelectedItem = "Inspect 1";
        Console.WriteLine($"mode {w.Mode}; clips {w.ClipBox.ItemCount}: {string.Join(", ", w.ClipBox.Items.OfType<string>().Take(8))}; picked {w.ClipBox.SelectedItem}");
        Pump(() => false, 2);
        Pictures(w);
        Pump(() => false, 1);
        w.CaptureRenderedFrame()?.Save(path);
        w.SetMode(BrowseMode.Agents);
        Pictures(w);
        Pump(() => false, 1);
        w.CaptureRenderedFrame()?.Save(Path.ChangeExtension(path, null) + "_agents.png");
        w.SetMode(BrowseMode.Skins);
        w.GloveBakeBox.SelectedIndex = 2;
        var req = w.BuildViewmodelRequest();
        if (req.Gloves is { GloveResolution: not 2048 }) { Console.WriteLine("FAIL the gloves' bake size is not in the request"); return 1; }
        Console.WriteLine($"request: agent {req.Agent}, gloves {req.Gloves?.DefIndex}/{req.Gloves?.PaintIndex} wear {req.Gloves?.Wear}, weapon {req.Weapon.DefIndex}/{req.Weapon.PaintIndex} "
                          + $"armature {req.Weapon.Armature} stickers {req.Weapon.Stickers.Count}, view {req.Fov}/{req.X}/{req.Y}/{req.Z} left {req.Left} cam {req.Camera}, {req.Fps} fps, clip {req.Clip}");
        try
        {
            var send = Task.Run(() => TestLink().ImportViewmodel(req));
            Pump(() => send.IsCompleted, 600);
            Console.WriteLine("reply: " + send.GetAwaiter().GetResult());
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    /// --ui-tour prefix : with Blender on the test port, walks through the program's states and saves a screenshot of each
    public static int UiTour(string prefix)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        Pump(() => w.Ready.IsCompleted, 120);
        var t = w.WaitLinked();
        Pump(() => t.IsCompleted, 10);
        TestLink();
        void Shot(string name)
        {
            Pictures(w);
            Pump(() => false, 1.5);
            var file = $"{prefix}_{name}.png";
            w.CaptureRenderedFrame()?.Save(file);
            Console.WriteLine($"{name}: mode {w.Mode}, {w.CountText.Text}");
        }
        Shot("01_home");
        var ak = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!;
        w.TestFilter("Rifles", "ak47");
        w.Select(ak);
        Pump(() => w.SlotCount > 0, 30);
        var holo = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo" && c.Group.Contains("2026"));
        var gold = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Gold" && c.Group.Contains("2026"));
        if (holo != null) w.TestSetSticker(1, holo);
        if (gold != null) w.TestSetSticker(2, gold);
        var charm = w.FindCard(BrowseMode.Charms, c => c.Group != Game.Catalog.SlabGroup);
        if (charm != null) w.TestSetCharm(charm);
        w.SetMode(BrowseMode.Skins);
        Shot("02_item");
        w.TestOpenSlot(3);
        Shot("03_stickers");
        w.TestOpenCharms();
        Shot("04_charms");
        w.SetMode(BrowseMode.Skins);
        w.TestCompact(true);
        Shot("05_compact");
        w.TestCompact(false);
        w.TestFilter("Rifles", "");
        w.TestRarity("ancient");
        Shot("06_filter");
        w.TestClearRarities();
        var gloves = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponName: "Sport Gloves" } s && s.Name.Contains("Amphibious"))!;
        w.TestFilter("Gloves", "");
        w.Select(gloves);
        Shot("07_gloves");
        w.SetViewmodel(true);
        w.TestFilter("All", "");
        var agent = w.FindCard(BrowseMode.Agents, c => c.Payload is Game.Agent { Team: "t" } a && a.Rarity != "default");
        w.SetMode(BrowseMode.Agents);
        if (agent != null) w.Pick(agent);
        w.Select(ak);
        Pump(() => w.SlotCount > 0 && w.ClipBox.ItemCount > 0, 60);
        w.VmEdit.IsChecked = true;
        Shot("08_viewmodel");
        var gl = w.FindCard(BrowseMode.Gloves, c => c.Skin is { WeaponName: "Sport Gloves" } s && s.Name.Contains("Nocts"))
                 ?? w.FindCard(BrowseMode.Gloves, c => true)!;
        w.SetMode(BrowseMode.Gloves);
        w.Pick(gl);
        Shot("08b_viewmodel_gloves");
        Console.WriteLine($"gloves request: {w.BuildViewmodelRequest().Gloves}");
        w.Select(ak);
        w.SetMode(BrowseMode.Agents);
        Shot("09_agents");
        w.SetMode(BrowseMode.Skins);
        w.VmEdit.IsChecked = false;
        var sw = w.TestSettings();
        Pump(() => false, 1.5);
        sw.CaptureRenderedFrame()?.Save($"{prefix}_10_settings.png");
        Console.WriteLine("10_settings: dialog");
        sw.Close();
        w.SetViewmodel(false);
        w.TestSearch("zzzzqq");
        Shot("11_empty");
        w.TestSearch("");
        w.LoadLink(EncodeLink(7, 282, 0.05f, 77, 500, "Tour", [(0, 12617, 0.2f, 0, 0, 0), (2, 4149, 0.5f, 0, 0, 0)], (145, 1234)));
        Pump(() => w.SlotCount > 0, 30);
        Shot("12_link_toast");
        // keys: Esc leaves a picker, Ctrl+F goes to the search box
        w.TestOpenSlot(3);
        w.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
        Console.WriteLine($"after Esc: mode {w.Mode}");
        w.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.F,
            KeyModifiers = Avalonia.Input.KeyModifiers.Control });
        Pump(() => false, 0.3);
        Console.WriteLine($"after Ctrl+F: search box focused {w.SearchBox.IsFocused}");
        // the smallest window
        w.Width = 1180;
        w.Height = 720;
        Pump(() => false, 1);
        Shot("13_min_size");
        return 0;
    }

    /// --make-icon folder : the program's icon, a karambit: app.ico (16 to 256 px), app.png and mark.png for the title bar
    public static int MakeIcon(string folder)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        Directory.CreateDirectory(folder);
        var sizes = new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pictures = sizes.Select(s => Karambit(s, s)).ToList();
        using (var w = new BinaryWriter(File.Create(Path.Combine(folder, "app.ico"))))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int at = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0); w.Write((short)1); w.Write((short)32);   // 256 is written as 0
                w.Write(pictures[i].Length); w.Write(at);
                at += pictures[i].Length;
            }
            foreach (var p in pictures) w.Write(p);
        }
        File.WriteAllBytes(Path.Combine(folder, "app.png"), pictures[^1]);
        File.WriteAllBytes(Path.Combine(folder, "mark.png"), Karambit(48, 16));
        Console.WriteLine("saved app.ico, app.png and mark.png in " + folder);
        return 0;
    }

    /// <summary>The icon as a PNG. It is drawn bolder for small sizes: "shownAt" is the size it is meant for.</summary>
    static byte[] Karambit(int size, int shownAt)
    {
        // middle and radius of the arc; tip, guard, handle and ring as angles on it; widths of blade and handle; ring; edge and corners
        var (cx, cy, r, tip, guard, handle, end, ring, blade, wide, thin, ringSize, ringWidth, edge, corner) =
            shownAt <= 20 ? (101, 130, 84, -156, -43, -25, 40, 60, 70, 54, 40, 26, 24, 0, 48)
            : shownAt <= 32 ? (103, 132, 82, -154, -39, -28, 42, 59, 62, 48, 32, 23, 19, 0, 50)
            : (103, 134, 80, -152, -37, -30, 42, 58, 56, 44, 28, 22, 16, 6, 52);
        Avalonia.Media.Geometry Arc(double from, double to, Func<double, double> width)
        {
            const int n = 96;
            var g = new Avalonia.Media.StreamGeometry();
            using var c = g.Open();
            for (int i = 0; i <= 2 * n + 1; i++)
            {
                bool outer = i <= n;
                double k = (outer ? i : 2 * n + 1 - i) / (double)n, q = (from + (to - from) * k) * Math.PI / 180, d = r + (outer ? .5 : -.5) * width(k);
                var p = new Point(cx + d * Math.Cos(q), cy + d * Math.Sin(q));
                if (i == 0) c.BeginFigure(p, true); else c.LineTo(p);
            }
            c.EndFigure(true);
            return g;
        }
        var white = Avalonia.Media.Brushes.White;
        var black = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0c0c0c"));
        using var rtb = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var ctx = rtb.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(size / 256.0, size / 256.0)))
        {
            ctx.DrawRectangle(black, null, new RoundedRect(new Rect(edge, edge, 256 - 2 * edge, 256 - 2 * edge), corner));
            ctx.DrawGeometry(white, null, Arc(tip, guard, k => blade * Math.Pow(k, .72)));
            ctx.DrawGeometry(white, null, Arc(handle, end, k => wide + (thin - wide) * k * k));
            double a = ring * Math.PI / 180;
            ctx.DrawEllipse(black, new Avalonia.Media.Pen(white, ringWidth), new Point(cx + r * Math.Cos(a), cy + r * Math.Sin(a)), ringSize, ringSize);
        }
        using var m = new MemoryStream();
        rtb.Save(m);
        return m.ToArray();
    }

    /// <summary>Waits until the list shows its pictures.</summary>
    static void Pictures(MainWindow w)
    {
        Pump(() => false, 0.2);
        w.CaptureRenderedFrame();
        Pump(() => !w.CardList.Icons!.Busy, 60);
    }

    public static BlenderLink TestLink()
    {
        var port = Settings.Load().BlenderPort;
        if (port == BlenderLink.DefaultPort)
            throw new InvalidOperationException("Tests must use their own port: set BlenderPort in the test settings (CS2WS_DATA)");
        return new BlenderLink { Port = port };
    }

    public static void Pump(Func<bool> done, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        do
        {
            // a real loop, so that timers run too
            using var enough = new CancellationTokenSource(25);
            Dispatcher.UIThread.MainLoop(enough.Token);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        } while (!done() && DateTime.UtcNow < end);
    }
}

/// <summary>Checks of the 3D view's game data (no window).</summary>
static partial class SelfTest3D
{
    public static int Probe(string[] a)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var model = View3D.GameModel.Load(game, a[0]);
        Console.WriteLine($"meshes {string.Join(", ", model.MeshNames)}; bones {model.BoneNames.Length}");
        foreach (var s in model.Slots()) Console.WriteLine("  " + s);
        foreach (var n in model.MeshNames)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var m = model.Mesh(n);
            Console.WriteLine($"{n}: {m.Vertices.Length} vertices, {m.Indices.Length / 3} triangles, {m.Min} .. {m.Max}, {sw.ElapsedMilliseconds} ms, bones [{string.Join(",", m.BoneNames)}]");
            // does cross(N, T) * sign follow V (down) of the first UV map?
            int same = 0, opp = 0, tu = 0;
            for (int t = 0; t < m.Indices.Length; t += 3)
            {
                var (v0, v1, v2) = (m.Vertices[m.Indices[t]], m.Vertices[m.Indices[t + 1]], m.Vertices[m.Indices[t + 2]]);
                var e1 = v1.Pos - v0.Pos; var e2 = v2.Pos - v0.Pos; var d1 = v1.Uv0 - v0.Uv0; var d2 = v2.Uv0 - v0.Uv0;
                float det = d1.X * d2.Y - d2.X * d1.Y;
                if (MathF.Abs(det) < 1e-9f) continue;
                var dv = (e2 * d1.X - e1 * d2.X) / det; var du = (e1 * d2.Y - e2 * d1.Y) / det;
                var b = System.Numerics.Vector3.Cross(v0.Normal, new(v0.Tangent.X, v0.Tangent.Y, v0.Tangent.Z)) * v0.Tangent.W;
                if (System.Numerics.Vector3.Dot(b, dv) > 0) same++; else opp++;
                if (System.Numerics.Vector3.Dot(new(v0.Tangent.X, v0.Tangent.Y, v0.Tangent.Z), du) > 0) tu++;
            }
            Console.WriteLine($"   bitangent along V: {same}, against: {opp}; tangent along U: {tu}");
            foreach (var p in m.Parts)
            {
                var mat = View3D.Params.Read(game, p.Material, false);
                Console.WriteLine($"   {p.Material} {p.Count / 3} tris [{mat?.Shader}] " + string.Join(" ", mat?.Where(k => k.Key.StartsWith("F_") || k.Value is string).Select(k => $"{k.Key}={k.Value}") ?? []));
                Console.WriteLine("      attrs " + string.Join(" ", mat?.Attrs.Select(k => $"{k.Key}={k.Value}") ?? []));
                foreach (var tx in mat?.Values.OfType<string>().Where(s => s.EndsWith(".vtex")).Distinct() ?? [])
                {
                    using var r = View3D.Kv.Open(game, tx);
                    if (r?.DataBlock is ValveResourceFormat.ResourceTypes.Texture t) Console.WriteLine($"      {tx.Split('/')[^1]} {t.Width}x{t.Height} {t.Format} mips {t.NumMipLevels} {t.RetrieveCodecFromResourceEditInfo()}");
                }
            }
        }
        return 0;
    }
}
