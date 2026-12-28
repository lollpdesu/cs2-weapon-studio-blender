using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Ui;

namespace CS2WeaponStudio;

/// <summary>Checks of the window itself: its layout at several sizes, Undo, inspect links, and random use.</summary>
static class SelfTestUi
{
    static MainWindow Open()
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        return w;
    }

    static void Wait(double seconds = 0.1) => SelfTest.Pump(() => false, seconds);

    static Card Skin(MainWindow w, string key, string name) => w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.WeaponKey == key && s.Name == name)!;

    // ------------------------------------------------------------------ layout

    /// --layout-test [out-prefix] : controls that lie on each other or are cut off, in every state of the window and at several sizes
    /// <summary>[pictures] [scale=150]: every state of the window in five sizes.</summary>
    public static int Layout(string[] a)
    {
        var w = Open();
        double ui = a.FirstOrDefault(x => x.StartsWith("scale=")) is { } given ? int.Parse(given[6..]) / 100.0 : 1;
        a = a.Where(x => !x.StartsWith("scale=")).ToArray();
        if (ui != 1) w.UiPercent = (int)Math.Round(ui * 100);
        int bad = 0, checks = 0;
        var ak = Skin(w, "ak47", "Redline");
        var glove = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponName: "Sport Gloves" })!;
        var sticker = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!;
        var charm = w.FindCard(BrowseMode.Charms, _ => true)!;
        void Items(Card c) { w.SetViewmodel(false); w.SetMode(BrowseMode.Skins); w.Set3D(false); w.TestCompact(false); w.Select(c); }
        var states = new (string Name, Action Go)[]
        {
            ("empty", () => { }),
            ("item", () => { w.Select(ak); SelfTest.Pump(() => w.SlotCount > 0, 30); w.TestSetSticker(1, sticker); w.TestSetCharm(charm); w.SetMode(BrowseMode.Skins); }),
            ("folded", () => { Items(ak); w.TestCompact(true); }),
            ("picking", () => { Items(ak); w.TestOpenSlot(3); }),
            ("knife", () => Items(w.FindCard(BrowseMode.Skins, c => c.Skin is { IsKnife: true, WeaponKey: "knife_butterfly" })!)),
            ("multimeter", () => Items(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "multimeter" })!)),
            ("bomb", () => Items(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "c4" })!)),
            ("trophy", () => Items(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "trophy:5419" })!)),
            ("trophy 3d", () => w.Set3D(true)),
            ("gloves", () => Items(glove)),
            ("3d", () => { Items(ak); w.Set3D(true); }),
            ("inventory empty", () => { Items(ak); w.TestShowInventory(null); }),
            ("inventory", () => { w.TestShowInventory(w.TestItems(40, 3)); w.PickFromInventory(w.TestInventory.Rows[1]); Wait(0.5); }),
            ("inventory selecting", () => { w.TestInventory.Selecting = true; w.TestInventory.Tick(w.TestInventory.Rows.Take(12).Select(r => r.Item.AssetId), true); }),
            ("inventory and rifles", () => w.TestFilter("Rifles", "")),
            ("viewmodel", () => { Items(ak); w.SetViewmodel(true); SelfTest.Pump(() => w.ClipBox.ItemCount > 0, 30); w.VmEdit.IsChecked = true; }),
            ("viewmodel gloves", () => { w.SetMode(BrowseMode.Gloves); w.Pick(w.FindCard(BrowseMode.Gloves, c => c.Skin is { WeaponName: "Sport Gloves" })!); w.TestGloveEditor(); }),
            ("viewmodel 3d", () => { w.Select(ak); w.Set3D(true); }),
            ("agents", () => { w.Set3D(false); w.CloseItem(); w.SetWorkspace(2); w.Pick(w.FindCard(BrowseMode.Agents, c => c.Name.StartsWith("Bloody Darryl"))!); SelfTest.Pump(() => w.TestPatchPlaces.Count == 3 && w.TestWorldClips.Count > 0, 30); }),
            ("agents patch", () => w.TestPickPatch(1)),
            ("agents weapon", () => { w.SetMode(BrowseMode.Agents); w.TestPatch(0, 4550); w.Select(ak); }),
            ("agents 3d", () => w.Set3D(true)),
        };
        foreach (var (name, go) in states)
        {
            go();
            foreach (var (width, height) in new[] { (1180, 720), (1280, 720), (1366, 768), (1500, 940), (1920, 1080) })
            {
                (w.Width, w.Height) = (width * ui, height * ui);
                Wait(0.15);
                checks++;
                foreach (var problem in Problems(w))
                {
                    Console.WriteLine($"{name} at {width}x{height}: {problem}");
                    bad++;
                }
                if (a.Length > 0 && (width is 1180 or 1500)) { Wait(0.6); w.CaptureRenderedFrame()?.Save($"{a[0]}_{name.Replace(' ', '_')}_{width}.png"); }
            }
        }
        Console.WriteLine($"{checks} layouts, {bad} problems");
        return bad;
    }

    static string NameOf(Control c) => c switch
    {
        TextBlock t => $"text \"{t.Text}\"",
        CheckBox { Content: string s } => $"check box \"{s}\"",
        Button { Content: string s } => $"button \"{s}\"",
        _ => $"{c.GetType().Name} {c.Name}",
    };

    /// <summary>What can be seen of a control, in window coordinates.</summary>
    static Rect Seen(Control c, Window w, out Rect whole)
    {
        whole = c.TransformToVisual(w) is { } m ? new Rect(c.Bounds.Size).TransformToAABB(m) : default;
        var r = whole;
        foreach (var p in c.GetVisualAncestors().OfType<Control>())
            if (p.ClipToBounds && p.TransformToVisual(w) is { } pm) r = r.Intersect(new Rect(p.Bounds.Size).TransformToAABB(pm));
        return r;
    }

    static IEnumerable<string> Problems(Window w)
    {
        var parts = w.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0
            && (c is TextBlock or Button or CheckBox or NumberField or ComboBox or TextBox or NumericUpDown or Image or Segmented)
            // the parts of a bigger control come with it
            && !c.GetVisualAncestors().Any(p => p is Button or CheckBox or ComboBox or TextBox or NumericUpDown or MenuItem or ScrollBar or CardGrid or NavList)).ToList();
        var seen = parts.Select(c => (C: c, R: Seen(c, w, out var all), All: all)).ToList();
        foreach (var (c, r, all) in seen)
        {
            // a scroll viewer may hide things; anything else may not
            bool scrolls = c.GetVisualAncestors().OfType<ScrollViewer>().Any(s => s.Extent.Height > s.Viewport.Height + 1 || s.Extent.Width > s.Viewport.Width + 1);
            if (!scrolls && (r.Width < all.Width - 1 || r.Height < all.Height - 1)) yield return $"{NameOf(c)} is cut off: {r.Width:0}x{r.Height:0} of {all.Width:0}x{all.Height:0}";
            if (c is TextBlock { TextTrimming: var trim, TextWrapping: TextWrapping.NoWrap } t && trim == TextTrimming.None && t.TextLayout.WidthIncludingTrailingWhitespace > t.Bounds.Width + 1)
                yield return $"{NameOf(c)} needs {t.TextLayout.WidthIncludingTrailingWhitespace:0}, has {t.Bounds.Width:0}";
        }
        for (int i = 0; i < seen.Count; i++)
            for (int j = i + 1; j < seen.Count; j++)
            {
                var (x, y) = (seen[i], seen[j]);
                if (x.C.IsVisualAncestorOf(y.C) || y.C.IsVisualAncestorOf(x.C)) continue;
                if (x.C is Image || y.C is Image) continue;                 // the 3D View button lies on the picture
                // texts of one line that almost touch
                if (x.C is TextBlock tx && y.C is TextBlock ty && tx.Parent != ty.Parent && Math.Min(x.R.Bottom, y.R.Bottom) - Math.Max(x.R.Y, y.R.Y) > 6)
                {
                    static double End(TextBlock t, Rect r) => r.X + Math.Min(r.Width, t.TextLayout.WidthIncludingTrailingWhitespace);
                    var (left, right) = x.R.X <= y.R.X ? ((T: tx, x.R), (T: ty, y.R)) : ((T: ty, y.R), (T: tx, x.R));
                    if (left.R.Width > 0 && right.R.Width > 0 && End(left.T, left.R) + 5 > right.R.X) yield return $"{NameOf(left.T)} and {NameOf(right.T)} almost touch";
                }
                var both = x.R.Intersect(y.R);
                if (both.Width > 1 && both.Height > 1) yield return $"{NameOf(x.C)} and {NameOf(y.C)} overlap by {both.Width:0}x{both.Height:0}";
            }
        // fields and buttons of one row are equally high
        foreach (var row in parts.Where(c => c is not CheckBox && c is Button or ComboBox or TextBox or NumericUpDown or NumberField or Segmented && c.Parent is StackPanel { Orientation: Avalonia.Layout.Orientation.Horizontal }).GroupBy(c => c.Parent))
            if (row.Select(c => Math.Round(c.Bounds.Height)).Distinct().Count() > 1)
                yield return $"uneven row: {string.Join(", ", row.Select(c => $"{NameOf(c)} {c.Bounds.Height:0}"))}";
    }

    // ------------------------------------------------------------------ undo, the last item, links

    /// --state-test : Undo and Redo, opening the last item again, the item as an inspect link, and damaged links
    public static int State()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("CS2WS_DATA must be set: this test writes settings"); return 1; }
        var w = Open();
        int bad = 0;
        void Check(string what, bool ok, string more = "") { if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        string Now() => w.TestStateJson();
        void Settle() => Wait(0.5);

        var ak = Skin(w, "ak47", "Redline");
        var deagle = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "deagle", Name: "Blaze" })!;
        var holo = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!;
        var gold = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Gold")!;
        var slab = w.FindCard(BrowseMode.Charms, c => ((Charm)c.Payload).Id == 37)!;
        var charm = w.FindCard(BrowseMode.Charms, c => ((Charm)c.Payload).Id != 37)!;
        var agent = w.FindCard(BrowseMode.Agents, c => ((Agent)c.Payload).Team == "t")!;
        var glove = w.FindCard(BrowseMode.Gloves, _ => true)!;

        // every kind of change is one step, and the steps lead back and forth through the same states
        var steps = new (string Name, Action Do)[]
        {
            ("an item", () => { w.Select(ak); SelfTest.Pump(() => w.SlotCount > 0, 30); }),
            ("wear", () => w.WearSlider.Value = 0.3),
            ("a dragged wear", () => { for (int i = 0; i < 30; i++) { w.WearSlider.Value = 0.3 + i * 0.01; SelfTest.Pump(() => true, 0.01); } }),
            ("pattern", () => w.SeedBox.Value = 777),
            ("StatTrak", () => { w.StatTrakBox.IsChecked = true; w.KillsBox.Value = 1234; }),
            ("name tag", () => { w.NameTagBox.IsChecked = true; w.NameTagText.Text = "Undo"; }),
            ("a sticker", () => { w.TestSetSticker(1, holo); w.SetMode(BrowseMode.Skins); }),
            ("another sticker", () => { w.TestSetSticker(2, gold); w.SetMode(BrowseMode.Skins); }),
            ("a moved sticker", () => w.TestPlace(2, 0.02, -0.01, 30)),
            ("a charm", () => { w.TestSetCharm(charm); w.SetMode(BrowseMode.Skins); }),
            ("wet", () => w.WetSlider.Value = 0.5),
            ("frost", () => w.FrostSlider.Value = 1.2),
            ("the legacy model", () => { w.ModelBox.SelectedIndex = 2; Wait(1); }),
            ("another weapon", () => { w.Select(deagle); Wait(1); }),
            ("the viewmodel", () => { w.SetViewmodel(true); SelfTest.Pump(() => w.ClipBox.ItemCount > 0, 30); }),
            ("an agent", () => { w.SetMode(BrowseMode.Agents); w.Pick(agent); w.SetMode(BrowseMode.Skins); }),
            ("gloves", () => { w.SetMode(BrowseMode.Gloves); w.Pick(glove); w.SetMode(BrowseMode.Skins); }),
            ("a clip", () => { if (w.ClipBox.ItemCount > 2) w.ClipBox.SelectedIndex = 2; }),
            ("items again", () => w.SetViewmodel(false)),
            ("a slab", () => { w.TestSetCharm(slab); w.SetMode(BrowseMode.Skins); }),
        };
        Settle();
        var states = new List<string> { Now() };
        foreach (var (name, go) in steps)
        {
            go();
            Settle();
            var now = Now();
            Check($"{name} changes the state", now != states[^1]);
            Check($"{name} is one step", w.TestSteps().Back == states.Count, $"({w.TestSteps().Back} steps, expected {states.Count})");
            states.Add(now);
        }
        void Walk(int from, int to, Action step, string how)
        {
            for (int i = from; i != to; i += Math.Sign(to - from))
            {
                step();
                Wait(0.9);      // the slots and the clips of the weapon are read again
                int at = i + Math.Sign(to - from);
                var now = Now();
                Check($"{how} to {(at == 0 ? "the start" : steps[at - 1].Name)}", now == states[at], Difference(now, states[at]));
            }
        }
        Walk(steps.Length, 0, w.Undo, "undo");
        Check("nothing to undo at the start", w.TestSteps().Back == 0);
        Walk(0, steps.Length, w.Redo, "redo");
        Check("nothing to redo at the end", w.TestSteps().Forward == 0);
        w.Undo();
        Wait(0.5);
        w.SeedBox.Value = 5;
        Settle();
        Check("a change after Undo ends Redo", w.TestSteps().Forward == 0);

        // the next start opens the item again
        w.Undo(); Wait(0.5);
        w.Redo(); Wait(0.5);
        foreach (var i in new[] { 10, 12, 18, 20 })
        {
            var state = JsonSerializer.Deserialize(states[i], StateJson.Default.ItemState)!;
            var settings = Settings.Load();
            settings.Last = state;
            settings.Save();
            MainWindow.TestRun = false;
            var second = new MainWindow();
            second.Show();
            SelfTest.Pump(() => second.Ready.IsCompleted, 120);
            Wait(1.5);
            var got = second.TestStateJson();
            Check($"the next start opens {steps[i - 1].Name}", got == states[i], Difference(got, states[i]));
            Check("and has nothing to undo", second.TestSteps().Back == 0, $"({second.TestSteps().Back})");
            (second.Width, second.Height) = (1234, 789);
            Wait(0.2);
            second.Close();
            MainWindow.TestRun = true;
            var after = Settings.Load();
            Check("the window's size is remembered", after.WindowWidth == 1234 && after.WindowHeight == 789, $"{after.WindowWidth}x{after.WindowHeight}");
        }
        {
            var settings = Settings.Load();
            (settings.Last, settings.WindowWidth, settings.WindowHeight) = (null, 0, 0);
            settings.Save();
        }

        // an item as a link, and the link as an item
        foreach (var i in new[] { 6, 9, 10, 20 })
        {
            w.TestRestore(JsonSerializer.Deserialize(states[i], StateJson.Default.ItemState)!);
            Wait(0.8);
            var before = Text(w.BuildRequest());
            var link = w.MakeLink()!;
            w.CloseItem();
            Wait(0.2);
            w.LoadLink(link);
            Wait(1);
            var back = Text(w.BuildRequest());
            Check($"the link of {steps[i - 1].Name}", Same(before, back), $"\n  {before}\n  {back}");
        }

        // links one after the other, each into the window as the one before left it: every gun, half of them with all slots full, half with a charm moved by hand
        var random = new Random(5);
        var all = w.FindCards(BrowseMode.Stickers);
        var links = new List<(string Name, string Link, string Request)>();
        foreach (var g in w.FindCards(BrowseMode.Skins).Where(c => c.Skin is { IsGloves: false, IsKnife: false, IsVanilla: false }).GroupBy(c => c.Skin!.WeaponKey))
        {
            var gun = g.ElementAt(random.Next(g.Count()));
            w.CloseItem();
            w.Select(gun);
            SelfTest.Pump(() => w.SlotCount > 0, 2);
            bool full = random.Next(2) == 0, hung = !full || random.Next(2) == 0;
            for (int n = 1; full && n <= w.SlotCount; n++)
            {
                w.TestSetSticker(n, all[random.Next(all.Count)]);
                w.TestPlace(n, Math.Round(random.NextDouble() * 0.04 - 0.02, 4), Math.Round(random.NextDouble() * 0.04 - 0.02, 4), random.Next(-90, 90));
            }
            if (hung && w.SlotCount > 0) { w.TestSetCharm(charm); w.TestPlaceCharm(1.25, 0.5, -0.75); }
            w.SetMode(BrowseMode.Skins);
            links.Add((gun.FullName, w.MakeLink()!, Text(w.BuildRequest())));
        }
        for (int round = 0; round < 3; round++)
            foreach (var (name, link, request) in links.OrderBy(_ => random.Next()).ToList())
            {
                w.LoadLink(link);
                SelfTest.Pump(() => !w.TestReading, 5);
                Wait(0.1);
                var back = Text(w.BuildRequest());
                Check($"the link of {name} while another item is open", Same(request, back), $"\n  {request}\n  {back}");
            }
        Console.WriteLine($"{links.Count * 3} links one after the other");

        // in the arms another weapon brings other clips: still one step
        w.SetViewmodel(true);
        w.Select(ak); Wait(1.5);
        int count = w.TestSteps().Back;
        w.Select(deagle); Wait(1.5);
        Check("another weapon in the arms is one step", w.TestSteps().Back == count + 1, $"({w.TestSteps().Back - count})");
        w.SetViewmodel(false); Wait(0.5);

        // links as the game writes them, damaged in every way: a message, never a crash
        var good = InspectLink.Decode(w.MakeLink()!);
        Check("a link decodes", good.DefIndex > 0);
        var hex = w.MakeLink()!.Split("%20")[^1];
        int refused = 0, odd = 0;
        for (int n = 0; n < 200_000; n++)
        {
            var bytes = Convert.FromHexString(hex);
            int changes = random.Next(1, 6);
            for (int k = 0; k < changes; k++) bytes[random.Next(1, bytes.Length)] = (byte)random.Next(256);
            if (random.Next(4) == 0) bytes = bytes[..random.Next(1, bytes.Length)];
            // half of them with a right checksum, so that the content is read
            var text = random.Next(2) == 0 || bytes.Length < 8 ? Convert.ToHexString(bytes) : InspectLink.Seal(bytes[1..^4].ToList());
            try { InspectLink.Decode("csgo_econ_action_preview " + text); odd++; }
            catch (LinkException) { refused++; }
            catch (FormatException) { refused++; }
            catch (Exception e) { Check("a damaged link", false, $"{e.GetType().Name}: {e.Message} at {text}"); if (bad > 20) break; }
        }
        // and into the editor
        for (int n = 0; n < 400; n++)
        {
            var bytes = Convert.FromHexString(hex);
            for (int k = 0; k < 3; k++) bytes[random.Next(1, bytes.Length - 4)] = (byte)random.Next(256);
            w.LoadLink("csgo_econ_action_preview " + InspectLink.Seal(bytes[1..^4].ToList()));
            if (n % 8 == 0) Wait(0.05);
        }
        Console.WriteLine($"{steps.Length} steps back and forth; damaged links: {refused:N0} refused, {odd:N0} still readable; {bad} problems");
        return bad;
    }

    static string Text(Link.ImportRequest r) => $"{r with { Stickers = [] }} {string.Join(" ", r.Stickers)}";

    static bool Same(string a, string b)
    {
        // floats of a link have 32 bits
        static string Short(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"-?\d+\.\d+(E-?\d+)?", m => Math.Round(double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture), 5).ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
        return Short(a) == Short(b);
    }

    static string Difference(string a, string b)
    {
        if (a == b) return "";
        var (x, y) = (JsonDocument.Parse(a).RootElement, JsonDocument.Parse(b).RootElement);
        return string.Join("; ", x.EnumerateObject().Where(p => p.Value.GetRawText() != y.GetProperty(p.Name).GetRawText()).Select(p => $"{p.Name} {p.Value.GetRawText()} instead of {y.GetProperty(p.Name).GetRawText()}"));
    }

    // ------------------------------------------------------------------ inventories

    /// --inventory-test [out-prefix] [link] : an inventory from a made-up Steam, every item of it in the editor, and everything that can go wrong.
    /// With a link the real one is read instead and only looked at
    public static int Inventories(string[] a)
    {
        var w = Open();
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        void Shot(string name) { if (a.Length == 0) return; Wait(1); w.CaptureRenderedFrame()?.Save($"{a[0]}_{name}.png"); }
        void Load(string link, InventoryReader? reader = null, double seconds = 20) { var t = w.LoadInventory(link, reader); SelfTest.Pump(() => t.IsCompleted, seconds); }

        if (a.Length > 1)
        {
            Shot("empty");
            Load(a[1], null, 400);
            Console.WriteLine($"{w.StatusText.Text} | {w.TestInventoryNote}");
            Shot("real");
            foreach (var r in w.TestInventory.Rows) Console.WriteLine($"   {r.Skin.FullName} | {r.Under} | {r.Small.Count} on it | {r.Tag}");
            int shown = 0;
            foreach (var r in w.TestInventory.Rows.ToList())
            {
                // each one through the editor and back into a link: nothing may be lost
                w.PickFromInventory(r);
                SelfTest.Pump(() => !w.TestReading, 5);
                Wait(0.05);
                var (want, got) = (r.Item.Item, InspectLink.Decode(w.MakeLink()!));
                Check($"{r.Skin.FullName} arrives as it is", Alike(want, got), $"\n   {Show(want)}\n   {Show(got)}");
                if (r.Small.Count > 3 && shown++ == 0) Shot("real_item");
            }
            Console.WriteLine($"{w.TestInventory.Rows.Count} items, {bad} problems");
            return bad;
        }

        // links
        foreach (var (text, want) in new (string, string?)[]
                 {
                     ("https://steamcommunity.com/id/SomeBody/inventory/", "id/SomeBody"), ("steamcommunity.com/id/some-body_1", "id/some-body_1"), ("https://steamcommunity.com/id/a/inventory/#730_2_123", "id/a"),
                     ("https://steamcommunity.com/profiles/76561198000000001/inventory?x=1", "profiles/76561198000000001"), ("76561198000000001", "profiles/76561198000000001"),
                     ("https://steamcommunity.com/tradeoffer/new/?partner=39734273&token=abc", "profiles/76561198000000001"), ("https://steamcommunity.com/profiles/123/", null),
                     ("https://example.com/id/x", null), ("ak redline", null), ("", null), ("12345678901234567", null),
                 })
            Check($"the link {text}", InventoryReader.Find(text) is var f && (f == null ? null : $"{f.Value.Kind}/{f.Value.Who}") == want, $"{f}");

        // a made-up inventory: guns, knives and gloves with everything on them, and things that are none
        var stickers = w.FindCards(BrowseMode.Stickers);
        var items = w.TestItems(230, 4);
        var codes = items.Select(i => InspectLink.Encode(i, 4, i.StatTrak ? 9 : 4).Split("%20")[^1]).ToList();
        string Json(int from, int count, int total, bool more) => "{\"assets\":[" + string.Join(',', Enumerable.Range(from, count).Select(i => $"{{\"appid\":730,\"contextid\":\"2\",\"assetid\":\"{1000 + i}\",\"classid\":\"1\",\"instanceid\":\"0\",\"amount\":\"1\"}}"))
            + "],\"descriptions\":[],\"asset_properties\":[" + string.Join(',', Enumerable.Range(from, count).Select(i => $"{{\"appid\":730,\"assetid\":\"{1000 + i}\",\"asset_properties\":[{{\"propertyid\":1,\"int_value\":\"5\"}},{{\"propertyid\":6,\"string_value\":\"{(i % 50 == 49 ? "00112233445566778899" : codes[i])}\",\"name\":\"Item Certificate\"}}]}}"))
            + $"],{(more ? $"\"more_items\":1,\"last_assetid\":\"{1000 + from + count - 1}\"," : "")}\"total_inventory_count\":{total},\"success\":1,\"rwgrsn\":-2}}";
        const string Profile = "<?xml version=\"1.0\"?><profile><steamID64>76561198000000001</steamID64><steamID><![CDATA[Test <Person>]]></steamID></profile>";
        var asked = new List<string>();
        int refuse = 2;
        InventoryReader Steam(Func<string, (int, string)> inventory) => new()
        {
            Waits = [1, 1, 1],
            Ask = (address, _) => { asked.Add(address); return Task.FromResult(address.Contains("?xml=1") ? (200, Profile) : inventory(address)); },
        };
        Load("https://steamcommunity.com/id/test/inventory/", Steam(x => refuse-- > 0 ? (429, "null") : x.Contains("/730/16") ? (200, Json(200, 30, 30, false)) : x.Contains("start_assetid=1099") ? (200, Json(100, 100, 200, false)) : (200, Json(0, 100, 200, true))));
        int expected = Enumerable.Range(0, 230).Count(i => i % 50 != 49);
        Check("both pages and the traded items, after two refusals", w.TestInventory.Rows.Count == expected, $"{w.TestInventory.Rows.Count} of {expected}; {w.TestInventoryNote}");
        Check("no more questions than needed", asked.Count == 6, string.Join("\n", asked));
        Check("only Steam is asked", asked.All(x => x.StartsWith("https://steamcommunity.com/")));
        Check("the owner's name", w.InventoryTitle.Text == "Test <Person>", w.InventoryTitle.Text ?? "");
        Shot("list");

        // every item arrives in the editor as it is, one after the other, in the list, in the 3D view and in the arms
        int no = 0;
        foreach (var r in w.TestInventory.Rows.ToList())
        {
            if (no++ == 60) w.SetViewmodel(true);
            if (no == 110) w.SetViewmodel(false);
            w.PickFromInventory(r);
            SelfTest.Pump(() => !w.TestReading, 5);
            Wait(0.03);
            if (w.TestViewmodel && r.Skin.Skin!.IsGloves)
            {
                var g = w.BuildViewmodelRequest().Gloves;
                Check($"gloves on the arms: {r.Skin.FullName}", g != null && g.PaintIndex == r.Item.Item.PaintIndex && g.Seed == r.Item.Item.Seed && Math.Abs(g.Wear - r.Item.Item.Wear) < 1e-5, $"{g}");
                continue;
            }
            var got = InspectLink.Decode(w.MakeLink()!);
            Check($"{r.Skin.FullName} arrives as it is", Alike(r.Item.Item, got), $"\n   {Show(r.Item.Item)}\n   {Show(got)}");
            Check("it is marked in the list", w.TestInventory.Current == r.Item.AssetId);
        }
        Shot("item");
        w.Select(Skin(w, "ak47", "Redline"));
        Check("another item takes the mark away", w.TestInventory.Current == "");

        // its search box
        var tagged = w.TestInventory.Rows.First(r => r.Tag.Length > 0);
        w.InventoryBox.Text = tagged.Tag; Wait(0.1);
        Check("a name tag is found", w.TestInventory.Rows.Contains(tagged) && w.TestInventory.Rows.All(r => r.Tag.Length > 0), $"{w.TestInventory.Rows.Count}");
        var with = tagged;
        w.InventoryBox.Text = ""; Wait(0.1);
        with = w.TestInventory.Rows.First(r => r.Item.Item.Stickers.Count > 0);
        var sticker = (Sticker)stickers.First(c => ((Sticker)c.Payload).Id == with.Item.Item.Stickers[0].StickerId).Payload;
        w.InventoryBox.Text = sticker.Name; Wait(0.1);
        Check("a sticker is found", w.TestInventory.Rows.Contains(with), sticker.Name);
        w.InventoryBox.Text = "zzzqq"; Wait(0.1);
        Check("nothing found says so", w.TestInventory.Rows.Count == 0 && w.TestInventoryNote == "Nothing here matches", w.TestInventoryNote);
        w.InventoryBox.Text = ""; Wait(0.1);
        Check("and all are back", w.TestInventory.Rows.Count == expected);
        w.SetMode(BrowseMode.Stickers);
        Wait(0.1);
        Check("while a sticker is picked the sidebar is the stickers'", !w.InventoryPanel.IsVisible);
        w.SetMode(BrowseMode.Skins);
        Wait(0.1);
        Check("then the inventory is back", w.InventoryPanel.IsVisible);

        // what can go wrong: a message, and the inventory that was there stays
        foreach (var (what, steam, says) in new (string, InventoryReader, string)[]
                 {
                     ("private", Steam(_ => (403, "null")), "This inventory is private"),
                     ("refused for good", Steam(_ => (429, "null")), "Steam refuses for now"),
                     ("nonsense", Steam(_ => (200, "<html>hello")), "Steam sent something that isn't an inventory"),
                     ("a broken server", Steam(_ => (500, "")), "Steam didn't show this inventory (500)"),
                     ("no internet", new() { Ask = (_, _) => throw new HttpRequestException("x") }, "Steam can't be reached"),
                     ("no such profile", new() { Ask = (_, _) => Task.FromResult((200, "<response><error>The specified profile could not be found.</error></response>")) }, "There is no Steam profile with this link"),
                 })
        {
            Load("https://steamcommunity.com/id/test/inventory/", steam);
            Check(what, w.TestInventoryNote.StartsWith(says) && w.TestInventory.Rows.Count == expected, $"{w.TestInventoryNote} ({w.TestInventory.Rows.Count})");
        }
        Shot("refused");
        // only the part with the traded items is refused: the rest opens at once, and it says so
        asked.Clear();
        Load("https://steamcommunity.com/id/test/inventory/", Steam(x => x.Contains("/730/16") ? (429, "null") : (200, Json(0, 100, 100, false))));
        Check("only the traded items refused", w.TestInventory.Rows.Count == 98 && asked.Count(x => x.Contains("/730/16")) == 1, $"{w.TestInventory.Rows.Count} rows, asked {asked.Count(x => x.Contains("/730/16"))} times");
        Check("and it says so", (w.StatusText.Text ?? "").Contains("traded in the last days"), w.StatusText.Text ?? "");
        foreach (var (what, steam) in new[] { ("null", Steam(_ => (200, "null"))), ("no items", Steam(_ => (200, "{\"total_inventory_count\":0,\"success\":1,\"rwgrsn\":-2}"))), ("odd values", Steam(_ => (200, "{\"assets\":[{\"assetid\":5},{}],\"asset_properties\":[{\"assetid\":5,\"asset_properties\":7},{}],\"more_items\":\"x\"}"))) })
        {
            Load("https://steamcommunity.com/id/test/inventory/", steam);
            Check(what, w.TestInventory.Rows.Count == 0 && w.TestInventoryNote.StartsWith("There are no weapons"), $"{w.TestInventoryNote} ({w.TestInventory.Rows.Count})");
        }

        // a second one while the first is still on its way
        var slow = new InventoryReader { Ask = async (x, ct) => { await Task.Delay(700, ct); return x.Contains("?xml") ? (200, Profile) : (200, Json(0, 3, 3, false)); } };
        var first = w.LoadInventory("https://steamcommunity.com/id/slow", slow);
        Wait(0.2);
        Load("https://steamcommunity.com/id/test", Steam(x => x.Contains("/730/16") ? (200, "null") : (200, Json(10, 7, 7, false))));
        SelfTest.Pump(() => first.IsCompleted, 10);
        Wait(1);
        Check("the last one asked for is shown", w.TestInventory.Rows.Count == 7, $"{w.TestInventory.Rows.Count}");

        // kept for the next start
        var file = new Inventory("76561198000000001", "Test", DateTime.Now, codes.Take(5).Select((c, i) => new InventoryItem("" + i, c)).ToList());
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA")))
        {
            file.Save();
            var back = Inventory.Load();
            Check("saved and read again", back != null && back.Owner == "Test" && back.Items.Count == 5 && back.Items.Zip(items).All(x => Alike(x.Second, x.First.Item)));
            Inventory.Forget();
        }
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad;
    }

    static string Show(LinkItem i) => $"{i with { Stickers = [], Charms = [] }} {string.Join(" ", i.Stickers)} | {string.Join(" ", i.Charms)}";

    /// <summary>The same item; the order of the stickers doesn't matter.</summary>
    static bool Alike(LinkItem a, LinkItem b)
    {
        static bool Near(double x, double y) => Math.Abs(x - y) < 1e-6;
        static bool Same1(LinkSticker x, LinkSticker y) => x.Slot == y.Slot && x.StickerId == y.StickerId && Near(x.Wear, y.Wear) && Near(x.Rotation, y.Rotation) && Near(x.OffsetX, y.OffsetX) && Near(x.OffsetY, y.OffsetY) && Near(x.OffsetZ, y.OffsetZ)
            && x.Pattern == y.Pattern && x.WrappedSticker == y.WrappedSticker;
        static bool All(List<LinkSticker> x, List<LinkSticker> y) { var left = y.ToList(); return x.Count == y.Count && x.All(i => left.FindIndex(j => Same1(i, j)) is >= 0 and var at && Remove(left, at)); }
        static bool Remove(List<LinkSticker> l, int i) { l.RemoveAt(i); return true; }
        return a.DefIndex == b.DefIndex && a.PaintIndex == b.PaintIndex && Near(a.Wear, b.Wear) && a.Seed == b.Seed && a.StatTrak == b.StatTrak && a.Kills == b.Kills && a.NameTag == b.NameTag && All(a.Stickers, b.Stickers) && All(a.Charms, b.Charms);
    }

    // ------------------------------------------------------------------ a Blender that behaves badly

    /// --busy-test : a Blender that is closed, busy, slow, talks nonsense or hangs up (played by this test)
    public static int Busy()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("CS2WS_DATA must be set: this test writes into the data folder"); return 1; }
        var w = Open();
        int bad = 0;
        void Check(string what, bool ok, string more = "") { if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } else Console.WriteLine($"     {what}"); }
        var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        int port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
        string how = "well";
        var held = new List<System.Net.Sockets.TcpClient>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await server.AcceptTcpClientAsync();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var r = new StreamReader(c.GetStream());
                        var o = new StreamWriter(c.GetStream()) { AutoFlush = true, NewLine = "\n" };
                        if (how == "hangs up") { c.Dispose(); return; }
                        if (how == "silent") { lock (held) held.Add(c); return; }
                        while (await r.ReadLineAsync() is { } line)
                        {
                            if (how == "nonsense") { await o.WriteLineAsync("HTTP/1.1 400 Bad Request"); continue; }
                            if (how == "odd") { await o.WriteLineAsync("{\"ok\": 7, \"addon_version\": []}"); continue; }
                            if (line.Contains("\"hello\"")) { await o.WriteLineAsync($"{{\"ok\": true, \"addon_version\": \"{Link.BlenderLink.ProgramVersion}\", \"blender\": \"9.9\"}}"); continue; }
                            if (how == "breaks off") { c.Dispose(); return; }
                            await Task.Delay(3500);
                            await o.WriteLineAsync("{\"ok\": true, \"message\": \"Imported slowly\"}");
                        }
                    }
                    catch (Exception) { }
                });
            }
        });
        void Refresh() { var t = w.WaitLinked(); SelfTest.Pump(() => t.IsCompleted, 10); }
        w.Select(Skin(w, "ak47", "Redline"));
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        var p = w.ApplyPort(port); SelfTest.Pump(() => p.IsCompleted, 10);
        Refresh();
        Check("connected", w.LinkText.Text == "Blender 9.9 connected" && w.SendButton.IsEnabled, w.LinkText.Text ?? "");
        how = "silent"; Refresh();
        Check("a busy Blender is no closed one", w.LinkText.Text == "Blender is busy" && w.SendButton.IsEnabled && w.StatusText.Text?.Contains("closed") != true, $"{w.LinkText.Text}; {w.StatusText.Text}");
        foreach (var odd in new[] { "nonsense", "odd", "hangs up" })
        {
            how = odd; Refresh();
            Check($"one that {(odd == "odd" ? "answers oddly" : odd == "nonsense" ? "talks nonsense" : odd)} isn't connected", !w.SendButton.IsEnabled && w.LinkText.Text != "Blender 9.9 connected", w.LinkText.Text ?? "");
        }
        how = "well"; Refresh();
        Check("connected again", w.SendButton.IsEnabled);
        // an import that takes longer than the look at the connection, which comes every two seconds
        var send = w.TestSend();
        var seen = new HashSet<string>();
        SelfTest.Pump(() => { seen.Add($"{w.SendText.Text}/{w.LinkText.Text}"); return send.IsCompleted; }, 20);
        Check("a slow import", w.StatusText.Text?.StartsWith("Imported slowly") == true && seen.Contains("Importing…/Blender 9.9 connected") && seen.Count <= 2, string.Join(", ", seen) + "; " + w.StatusText.Text);
        Check("the button is itself again", w.SendText.Text == "Send to Blender" && w.SendButton.IsEnabled, w.SendText.Text ?? "");
        how = "breaks off";
        send = w.TestSend(); SelfTest.Pump(() => send.IsCompleted, 20);
        Check("one that breaks off: a message", w.StatusText.Text == "Import failed: Blender closed the connection", w.StatusText.Text ?? "");
        server.Stop();
        // an error nobody expected: written down, told, and the window goes on
        ErrorLog.Watch();
        if (File.Exists(AppPaths.ErrorLog)) File.Delete(AppPaths.ErrorLog);
        Dispatcher.UIThread.Post(() => throw new InvalidOperationException("made up by the test"));
        Wait(0.3);
        Check("an unexpected error is told", w.StatusText.Text?.Contains("made up by the test") == true, w.StatusText.Text ?? "");
        Check("and written down", File.Exists(AppPaths.ErrorLog) && File.ReadAllText(AppPaths.ErrorLog).Contains("made up by the test"));
        w.SeedBox.Value = 321;
        Wait(0.2);
        Check("and the window goes on", w.SendSummary.Text?.Contains("pattern 321") == true, w.SendSummary.Text ?? "");
        File.Delete(AppPaths.ErrorLog);
        // the old folder with picture copies: only goes if nothing else is in it
        var old = Path.Combine(AppPaths.DataFolder, "icons", "123-456");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "a.png"), "");
        File.WriteAllText(Path.Combine(old, "own.txt"), "");
        Settings.RemoveOldCache();
        Check("a folder with other files stays", File.Exists(Path.Combine(old, "own.txt")) && File.Exists(Path.Combine(old, "a.png")));
        File.Delete(Path.Combine(old, "own.txt"));
        Settings.RemoveOldCache();
        Check("the old picture copies go", !Directory.Exists(Path.Combine(AppPaths.DataFolder, "icons")));
        Refresh();
        Check("a closed one", w.LinkText.Text == "Blender not connected" && !w.SendButton.IsEnabled && w.SendStatus.Text == "Blender isn't connected", $"{w.LinkText.Text}, {w.SendStatus.Text}");
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    // ------------------------------------------------------------------ mouse and keys

    /// --input-test : the fields, the cards, the sidebar and the keys, with real input
    public static int Input()
    {
        var w = Open();
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        Point At(Control c, double x = 0.5, double y = 0.5) => c.TranslatePoint(new Point(c.Bounds.Width * x, c.Bounds.Height * y), w)!.Value;
        // past an empty place first, so that the tip of the place before closes (without a screen it lies in the window itself)
        void Click(Point p, int times = 1) { w.MouseMove(new Point(700, 15)); SelfTest.Pump(() => w.InputHitTest(p) is Visual v && v.FindAncestorOfType<ToolTip>(true) == null, 3); w.MouseMove(p); for (int i = 0; i < times; i++) { w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left); } SelfTest.Pump(() => true, 0.05); }
        void Apart() => Wait(0.6);                  // so that two clicks aren't a double click
        void Noted() { Wait(0.1); SelfTest.Pump(() => !w.TestNoting, 5); }          // a step of Undo of its own
        void Type(string text) { w.KeyTextInput(text); SelfTest.Pump(() => true, 0.05); }
        void Press(Key k, RawInputModifiers m = RawInputModifiers.None) { w.KeyPress(k, m, PhysicalKey.None, null); w.KeyRelease(k, m, PhysicalKey.None, null); SelfTest.Pump(() => true, 0.05); }
        void Drag(Point a, Point b, RawInputModifiers m = RawInputModifiers.None)
        {
            w.MouseMove(a); w.MouseDown(a, MouseButton.Left, m);
            for (int i = 1; i <= 10; i++) w.MouseMove(a + (b - a) * (i / 10.0), m | RawInputModifiers.LeftMouseButton);
            w.MouseUp(b, MouseButton.Left, m);
            SelfTest.Pump(() => true, 0.05);
        }
        Point Card(int i) => w.CardList.TranslatePoint(w.CardList.TestPoint(i), w)!.Value;

        // the list
        Click(Card(2));
        Check("a click picks the card", w.TestSelected == w.Shown[2].FullName, w.TestSelected);
        var ak = Skin(w, "ak47", "Redline");
        w.Select(ak);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        Apart();

        // the pattern: one click types, dragging goes through the numbers
        var seed = At(w.SeedBox);
        Click(seed); Type("421"); Press(Key.Enter);
        Check("one click and typing sets the pattern", w.SeedBox.Value == 421, $"{w.SeedBox.Value}");
        Apart();
        Drag(seed, seed + new Point(43, 0));
        Check("dragging changes the pattern", w.SeedBox.Value is > 430 and < 450 && w.SeedBox.Value == Math.Round(w.SeedBox.Value), $"{w.SeedBox.Value}");
        Apart();
        Click(seed); Type("5000"); Press(Key.Enter);
        Check("a pattern stops at 1000", w.SeedBox.Value == 1000, $"{w.SeedBox.Value}");
        Apart();
        Click(seed); Type("12"); Press(Key.Up);
        Check("arrow up counts on", w.SeedBox.Value == 13, $"{w.SeedBox.Value}");
        Press(Key.Escape);
        Apart();
        Click(seed); Type("77"); Press(Key.Escape);
        Check("Esc while typing keeps the old value", w.SeedBox.Value == 13, $"{w.SeedBox.Value}");
        Apart();
        Click(seed); Type("88"); Click(At(w.DetailName));
        Check("a click elsewhere takes what was typed", w.SeedBox.Value == 88, $"{w.SeedBox.Value}");
        Apart();

        // the wear: a click jumps there, a double click types and starts from the old value
        var wear = w.WearSlider.Value;
        Click(At(w.WearSlider, 0.4));
        Check("a click on the wear jumps there", Math.Abs(w.WearSlider.Value - 0.4) < 0.01, $"{w.WearSlider.Value}");
        Apart();
        Click(At(w.WearSlider, 0.6), 2);
        Check("a double click doesn't move the wear", Math.Abs(w.WearSlider.Value - 0.4) < 0.01, $"{w.WearSlider.Value}");
        Type("0.1234"); Press(Key.Enter);
        Check("typed wear", Math.Abs(w.WearSlider.Value - 0.1234) < 1e-6, $"{w.WearSlider.Value}");
        Apart();
        Click(At(w.WearSlider, 0.6), 2); Type("0,25"); Press(Key.Enter);
        Check("a comma counts too", Math.Abs(w.WearSlider.Value - 0.25) < 1e-6, $"{w.WearSlider.Value}");
        Apart();

        // one sticker at a time, also with a double click
        w.TestOpenSlot(1);
        Wait(0.2);
        Click(Card(1), 2);
        Check("a double click on a sticker fills one slot", w.TestFilled == 1, $"({w.TestFilled})");
        Apart();
        Click(Card(4));
        Check("the next click fills the next slot", w.TestFilled == 2, $"({w.TestFilled})");
        w.CardList.ScrollTop = 900;
        Wait(0.1);
        Press(Key.Escape);
        Check("Esc leaves the stickers", w.Mode == BrowseMode.Skins);
        w.TestOpenSlot(3);
        Wait(0.2);
        Check("the stickers are where they were", Math.Abs(w.CardList.ScrollTop - 900) < 2, $"{w.CardList.ScrollTop}");

        // typing anywhere searches, Enter takes the first one
        Click(At(w.DetailName));
        Press(Key.Escape);
        Click(At(w.DetailName));
        Type("f"); Type("a"); Type("de");
        Wait(0.5);
        Check("typing goes into the search box", w.SearchBox.Text == "fade", $"\"{w.SearchBox.Text}\"");
        Check("and searches", w.Shown.Count is > 5 and < 200 && w.Shown.All(c => c.Search.Contains("fade")), $"({w.Shown.Count})");
        Press(Key.Enter);
        Check("Enter takes the first card", w.TestSelected == w.Shown[0].FullName, w.TestSelected);
        Press(Key.Down);
        Press(Key.Right);
        Press(Key.Enter);
        Check("the arrows walk over the cards", w.TestSelected == w.Shown[1].FullName, w.TestSelected);
        w.SearchBox.Focus();
        Press(Key.Escape);
        Wait(0.4);
        Check("Esc clears the search", w.SearchBox.Text == "" && w.Shown.Count > 2000, $"\"{w.SearchBox.Text}\" {w.Shown.Count}");

        // undo with the keys
        w.CardList.Focus();
        Noted();
        int steps = w.TestSteps().Back;
        Press(Key.Z, RawInputModifiers.Control);
        Check("Ctrl+Z undoes", w.TestSteps() == (steps - 1, 1), $"{w.TestSteps()} of {steps}");
        Press(Key.Y, RawInputModifiers.Control);
        Check("Ctrl+Y does it again", w.TestSteps() == (steps, 0), $"{w.TestSteps()}");
        Press(Key.Z, RawInputModifiers.Control);
        Press(Key.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
        Check("Ctrl+Shift+Z too", w.TestSteps() == (steps, 0), $"{w.TestSteps()}");

        // the sidebar
        Point Row(string text) => w.Sidebar.TranslatePoint(w.Sidebar.TestPoint(text), w)!.Value;
        Click(Row("Rifles")); Apart();
        Check("a category opens", w.Shown.All(c => c.Group == "Rifles"), $"{w.Shown.Count}");
        Click(Row("AWP")); Apart();
        Check("a weapon in it", w.Shown.Count > 20 && w.Shown.All(c => c.Sub == "awp"), $"{w.Shown.Count}");
        Click(Row("Rifles")); Apart();
        Click(Row("Rifles")); Apart();
        Check("a second click closes it", w.Shown.Count > 2000, $"{w.Shown.Count}");

        // the highlight follows the pointer while the wheel turns
        w.MouseMove(Card(1));
        Wait(0.1);
        w.MouseWheel(Card(1), new Vector(0, -6));
        Wait(0.3);
        Check("the wheel scrolls the cards", w.CardList.ScrollTop > 100, $"{w.CardList.ScrollTop}");
        Check("and the card under the pointer is lit", w.CardList.TestState.Hover > 5 || w.CardList.TestState.Hover < 0, $"{w.CardList.TestState}");

        // a tile: one click the list, a double click the properties (viewmodel)
        w.SetViewmodel(true);
        w.Select(ak);
        w.SetMode(BrowseMode.Gloves);
        w.Pick(w.FindCard(BrowseMode.Gloves, _ => true)!);
        Wait(0.5);
        Point Tile(int i) => At((Control)w.TestTileRow[i], 0.5, 0.6);
        var gloveTile = w.TestTileRow[2];
        var tapped = 0;
        gloveTile.AddHandler(InputElement.TappedEvent, (_, _) => tapped++);
        var aim = Tile(2);
        string Hit() => string.Join(" < ", (w.InputHitTest(aim) as Visual)?.GetVisualAncestors().Take(5).Select(v => $"{v.GetType().Name} {(v as Control)?.Name}") ?? ["nothing"]);
        var under = Hit();
        Click(aim);
        under += $" | after: {Hit()}, tile at {Tile(2)}, aimed at {aim}";
        var made = !ReferenceEquals(gloveTile, w.TestTileRow[2]);
        Wait(0.5);
        Check("one click on the gloves opens their list", w.Mode == BrowseMode.Gloves, $"{w.Mode}, tapped {tapped}, tiles made anew {made}, {w.TestTileClick}; hit {under}");
        Press(Key.Escape);
        Wait(0.2);
        Click(Tile(2), 2); Wait(0.5);
        Check("a double click shows their properties", w.Mode == BrowseMode.Skins && w.GloveProps.IsEffectivelyVisible);
        // the tiles follow what is changed elsewhere, and stay what they are while they are used
        w.SetViewmodel(false);
        w.Select(ak);
        w.TestSetSticker(1, w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!);
        w.SetMode(BrowseMode.Skins);
        Noted();
        var tile = w.TestTileRow[0];
        NumberField Scrape() => w.TestTileRow[0].GetVisualDescendants().OfType<NumberField>().First();
        w.TestTiles(); Wait(0.1);
        Check("the tiles stay when nothing in them changed", ReferenceEquals(tile, w.TestTileRow[0]));
        w.Set3D(true);
        w.Stage.Selected = 1;
        Wait(0.3);
        w.PlaceScrape.Value = 0.4;
        Check("the scrape beside the 3D view is in the tile too", Math.Abs(Scrape().Value - 0.4) < 1e-9, $"{Scrape().Value}");
        Noted();
        Scrape().Value = 0.7;
        Check("and the other way round", Math.Abs(w.PlaceScrape.Value - 0.7) < 1e-9 && Math.Abs(w.BuildRequest().Stickers[0].Wear - 0.7) < 1e-9, $"{w.PlaceScrape.Value}");
        w.Set3D(false);
        Noted();
        w.Undo();
        Wait(0.3);
        Check("Undo shows the old scrape in the tile", Math.Abs(Scrape().Value - w.BuildRequest().Stickers[0].Wear) < 1e-9, $"{Scrape().Value} {w.BuildRequest().Stickers[0].Wear}");
        w.TestRestore(JsonSerializer.Deserialize(w.TestStateJson(), StateJson.Default.ItemState)! with { Stickers = [new(1, ((Sticker)w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!.Payload).Id, 0.123456, 0, 0, 0, false)] });
        Wait(0.3);
        Check("an exact scrape stays exact", w.BuildRequest().Stickers[0].Wear == 0.123456, $"{w.BuildRequest().Stickers[0].Wear}");
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad;
    }

    // ------------------------------------------------------------------ the game files while the program runs

    /// --update-test scratch-folder : Steam can replace the game files while the program has read them (on copies in that folder)
    public static int Update(string folder)
    {
        const string probe = "scripts/items/items_game.txt";
        var real = Cs2Locator.Find();
        var root = Path.Combine(folder, "fakecs2");
        int bad = 0;
        foreach (var layer in new[] { "csgo", "csgo_lv" })
        {
            var (from, to) = (Path.Combine(real, "game", layer), Path.Combine(root, "game", layer));
            if (!File.Exists(Path.Combine(from, "pak01_dir.vpk"))) continue;
            Directory.CreateDirectory(to);
            File.Copy(Path.Combine(from, "pak01_dir.vpk"), Path.Combine(to, "pak01_dir.vpk"), true);
        }
        using (var p = new ValvePak.Package())
        {
            p.Read(Cs2Locator.VpkPath(real));
            var chunk = $"pak01_{p.FindEntry(probe)!.ArchiveIndex:D3}.vpk";
            File.Copy(Path.Combine(real, "game", "csgo", chunk), Path.Combine(root, "game", "csgo", chunk), true);
        }
        using (var game = GameFiles.Open(root))
        {
            var a = game.Read(probe)!;
            using (var p = new ValvePak.Package())
            {
                // the same bytes as the library reads, for files of every kind
                p.Read(Cs2Locator.VpkPath(real));
                using var all = GameFiles.Open(real);
                var random = new Random(3);
                var some = p.Entries!.Values.SelectMany(x => x).Where(x => x.TotalLength < 3_000_000).OrderBy(_ => random.Next()).Take(3000)
                    .Concat(p.Entries.Values.SelectMany(x => x).Where(x => x.ArchiveIndex == 0x7FFF).Take(50)).ToList();
                int differ = 0;
                Parallel.ForEach(some, x =>
                {
                    byte[] want;
                    lock (p) p.ReadEntry(x, out want, true);
                    if (all.Read(x.GetFullPath()) is not { } got || !got.AsSpan().SequenceEqual(want)) Interlocked.Increment(ref differ);
                });
                Console.WriteLine($"{some.Count:N0} files read, {differ} differ; {some.Count(x => x.ArchiveIndex == 0x7FFF)} of them behind the list, {some.Count(x => x.SmallData?.Length > 0)} with a part in it");
                bad += differ;
            }
            Console.WriteLine($"read {a.Length:N0} bytes");
            foreach (var idle in new[] { false, true })
            {
                game.Read(probe);
                if (idle) Thread.Sleep(1000);
                foreach (var f in Directory.EnumerateFiles(root, "*.vpk", SearchOption.AllDirectories).ToList())
                    foreach (var (how, act) in new (string, Action)[]
                             {
                                 ("write", () => { if (idle) using (File.Open(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }),
                                 ("rename", () => { File.Move(f, f + ".old"); File.Move(f + ".old", f); }),
                                 ("replace", () => { if (idle) { File.Copy(f, f + ".new"); File.Move(f + ".new", f, true); } }),
                             })
                        try { act(); }
                        catch (Exception e) { bad++; Console.WriteLine($"FAIL {how} {Path.GetRelativePath(root, f)}{(idle ? "" : " right after it was read")}: {e.Message}"); }
            }
        }
        Directory.Delete(root, true);
        // an update while an item is open, in the list and in the 3D view
        var w = Open();
        using var off = new View3D.Offscreen(950, 418);
        var ak = Skin(w, "ak47", "Redline");
        w.Select(ak);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        w.TestSetSticker(1, w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!);
        w.TestSetSticker(3, w.FindCard(BrowseMode.Stickers, c => c.Sub == "Gold")!);
        w.TestPlace(3, 0.01, 0.005, 20);
        w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => ((Charm)c.Payload).Id != 37)!);
        w.WearSlider.Value = 0.37;
        w.SetMode(BrowseMode.Skins);
        w.TestFilter("Rifles", "ak47");
        Wait(0.6);
        w.Set3D(true);
        void Pump() => SelfTest.Pump(() => true, 0.01);
        string one = Path.Combine(folder, "before.png"), two = Path.Combine(folder, "after.png");
        for (int i = 0; i < 2; i++) w.TestStage(off, one, Pump);
        foreach (var view in new[] { true, false })
        {
            w.Set3D(view);
            var before = w.TestStateJson();
            int shown = w.Shown.Count, steps = w.TestSteps().Back;
            GameFiles.TestStamp = "update " + view;
            w.TestWatch().Wait(1);
            SelfTest.Pump(() => false, 0.3);
            if (w.FindCards(BrowseMode.Skins).Contains(ak) != view) { bad++; Console.WriteLine("FAIL read again before the files came to rest"); }
            var t = w.TestWatch();
            SelfTest.Pump(() => t.IsCompleted, 30);
            Wait(1);
            if (w.FindCards(BrowseMode.Skins).Contains(ak)) { bad++; Console.WriteLine("FAIL the files weren't read again"); }
            if (w.TestStateJson() != before) { bad++; Console.WriteLine("FAIL the item changed: " + Difference(w.TestStateJson(), before)); }
            if (w.Shown.Count != shown || w.TestSteps().Back != steps) { bad++; Console.WriteLine($"FAIL list {w.Shown.Count} of {shown}, steps {w.TestSteps().Back} of {steps}"); }
            Console.WriteLine($"update with the {(view ? "3D view" : "list")} open: \"{w.StatusText.Text}\"");
            if (!view) continue;
            for (int i = 0; i < 2; i++) w.TestStage(off, two, Pump);
            var (mean, far) = Compare(one, two);
            if (mean > 1 || far > 0.006) { bad++; Console.WriteLine("FAIL another picture after the update"); }
            Console.WriteLine($"picture after the update: mean difference {mean:0.00}, {far * 100:0.00}% far off");
        }
        GameFiles.TestStamp = "";
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    // ------------------------------------------------------------------ the 3D view after many changes

    /// <summary>--readme-shots folder items|viewmodel|agents : one of the pictures of the README, as the window looks with Blender open.</summary>
    public static int ReadmeShots(string folder, string which)
    {
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        (w.Width, w.Height) = (1600, 900);
        var status = w.StatusText.Text;
        void Wait(double s) => SelfTest.Pump(() => false, s);
        Card Skin(string key, string name) => w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.WeaponKey == key && s.Name == name)!;
        void Shot(string name)
        {
            Wait(1.5);
            using var view = new View3D.Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
            w.Stage.ShowSlots = false;
            w.TestStage(view, Path.Combine(folder, name + ".view.png"), () => SelfTest.Pump(() => true, 0.01));
            (w.FpsText.Text, w.LinkText.Text, w.SendStatus.Text) = ("", "Connected to Blender 5.3", "");
            w.SendButton.IsEnabled = true;
            Wait(0.3);
            (w.FpsText.Text, w.LinkText.Text, w.SendStatus.Text, w.StageNote.Text, w.StatusText.Text) = ("", "Connected to Blender 5.3", "", "", status);     // no window, so no OpenGL of its own
            w.SendButton.IsEnabled = true;
            w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png"));
            File.Delete(Path.Combine(folder, name + ".view.png"));
        }
        w.Pick(Skin("ak47", "Bloodsport"));
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        w.Set3D(true);
        foreach (var (n, id) in new[] { (1, 76), (2, 7949), (3, 4541), (4, 75) }) w.TestSetSticker(n, w.FindCard(BrowseMode.Stickers, c => ((Game.Sticker)c.Payload).Id == id)!);
        w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Name == "Butane Buddy")!);
        w.SetMode(BrowseMode.Skins);
        if (which == "items") { Shot(which); return 0; }
        w.SetWorkspace(1);
        SelfTest.Pump(() => w.TestSequence.Count > 0, 30);
        w.SetMode(BrowseMode.Gloves);
        w.Pick(w.FindCard(BrowseMode.Gloves, c => c.Skin is { IsGloves: true, Name: "Vice" })!);
        w.SetMode(BrowseMode.Skins);
        w.Set3D(true);
        foreach (var clip in new[] { "Shoot 1", "Reload" }) w.TestAddClip(clip);
        w.Stage.Play(true);
        Wait(3);
        if (which == "viewmodel") { Shot(which); return 0; }
        w.SetWorkspace(2);
        SelfTest.Pump(() => w.TestWorldClips.Count > 0, 30);
        w.SetMode(BrowseMode.Agents);
        w.Pick(w.FindCard(BrowseMode.Agents, c => c.Name.StartsWith("Cmdr. Davida"))!);
        w.SetMode(BrowseMode.Skins);
        w.Set3D(true);
        Wait(4);
        Shot(which);
        return 0;
    }


    /// --stage-test out-prefix [rounds] [seed] [gloves] [say] : after random changes the 3D view shows the same picture as one that starts from nothing
    public static int StageMemory(string[] a)
    {
        var w = Open();
        using var off = new View3D.Offscreen(950, 418);
        int rounds = a.Length > 1 && int.TryParse(a[1], out var n) ? n : 25, bad = 0;
        var random = new Random(a.Length > 2 && int.TryParse(a[2], out var s) ? s : 1);
        (View3D.Renderer.CollectEvery, View3D.Renderer.KeepPixels) = (25, 5_000_000);       // throws unused textures away all the time
        void Pump() => SelfTest.Pump(() => true, 0.01);
        Card Any(BrowseMode m, Func<Card, bool>? f = null) { var l = w.FindCards(m).Where(f ?? (_ => true)).ToList(); return l[random.Next(l.Count)]; }
        bool pairs = a.Contains("gloves"), say = a.Contains("say");        // only gloves on their own and what is done to them; every step
        var few = Enumerable.Range(0, 6).Select(_ => Any(BrowseMode.Skins, c => c.Skin is { IsGloves: false })).ToList();       // some come back
        var gloves = Enumerable.Range(0, 3).Select(_ => Any(BrowseMode.Gloves)).ToList();
        var agents = Enumerable.Range(0, 5).Select(_ => Any(BrowseMode.Agents)).ToList();
        string path = Path.ChangeExtension(a[0], null) + "_now.png", fresh = Path.ChangeExtension(a[0], null) + "_fresh.png";
        w.Select(few[0]);
        SelfTest.Pump(() => w.SlotCount > 0 || few[0].Skin!.IsKnife, 10);
        w.Set3D(true);
        w.TestStage(off, path, Pump);
        for (int r = 0; r < rounds; r++)
        {
            var did = new List<string>();
            for (int k = random.Next(2, 7); k > 0; k--)
            {
                var (what, act) = (pairs ? new[] { 0, 0, 3, 4, 9, 11 }[random.Next(6)] : random.Next(19)) switch
                {
                    0 or 1 or 2 => ("skin", () => w.Select(!w.TestViewmodel && (pairs ? random.Next(4) > 0 : random.Next(4) == 0) ? gloves[random.Next(gloves.Count)] : random.Next(3) > 0 ? few[random.Next(few.Count)] : Any(BrowseMode.Skins, c => c.Skin is { IsGloves: false }))),
                    3 => ("wear", () => w.WearSlider.Value = random.NextDouble()),
                    4 => ("pattern", () => w.SeedBox.Value = random.Next(1001)),
                    5 or 6 => ("sticker", () => { if (w.SlotCount > 0) { w.TestOpenSlot(random.Next(1, w.SlotCount + 1)); w.Pick(Any(BrowseMode.Stickers)); } }),
                    7 => ("charm", () => { if (w.SlotCount > 0) { w.TestSetCharm(Any(BrowseMode.Charms, c => ((Charm)c.Payload).Id != 37)); } }),
                    8 => ("viewmodel", () => w.SetViewmodel(random.Next(2) == 0)),
                    9 => ("perfect world", () => w.PwToggle.IsChecked = random.Next(2) == 0),
                    10 => ("gloves", () => { w.SetViewmodel(true); w.SetMode(BrowseMode.Gloves); w.Pick(gloves[random.Next(gloves.Count)]); }),
                    11 => ("undo", w.Undo),
                    12 or 13 => ("agent", () => { w.SetWorkspace(2); w.TestAgent(agents[random.Next(agents.Count)]); SelfTest.Pump(() => w.TestWorldClips.Count > 0, 10); }),
                    14 => ("patch", () => { w.SetWorkspace(2); w.TestPatch(random.Next(3), ((Patch)Any(BrowseMode.Patches).Payload).Id); }),
                    15 or 16 => ("clip", () => { if (w.TestMode2 == 2 && w.TestWorldClips.Count > 0 && w.TestSequence.Count > 0) w.TestUseClip(new[] { "Defuse", "Run Forward", "Stand", "Defuse, Crouching", "T-Pose" }[random.Next(5)]); }),
                    17 => ("kit and wires", () => (w.AgentKit.SelectedIndex, w.AgentWires.SelectedIndex, w.WireBox.SelectedIndex) = (random.Next(3), random.Next(4), random.Next(3))),
                    _ => ("misc", (Action)(() => { var key = new[] { "c4", "molotov", "healthshot", "multimeter", "defuser", "trophy:5419", "trophy:992", "trophy:5320", "coin:5356", "coin:5285", "coin:987", "coin:4558" }[random.Next(w.TestViewmodel ? 3 : 12)]; w.Select(w.FindCard(BrowseMode.Skins, x => x.Skin!.WeaponKey == key)!); })),
                };
                did.Add(what);
                if (say) Console.WriteLine($"       {what}, shown: {w.Selected3D}");
                act();
                if (say) Console.WriteLine($"         now: {w.Selected3D}");
                SelfTest.Pump(() => true, 0.05);
                if (random.Next(2) == 0) w.TestStage(off, path, Pump);
            }
            w.SetMode(BrowseMode.Skins);
            w.Set3D(true);
            if (w.Selected3D is not { } shown) { Console.WriteLine($"     round {r}: nothing to show after {string.Join(", ", did)}"); continue; }
            SelfTest.Pump(() => false, 1.2);                // slots and clips are read
            double Picture(string file)
            {
                for (int i = 0; i < 3; i++)
                {
                    w.Stage.Selected = 0;
                    if (w.Stage.Plan != null) w.Stage.Seek(0.8);
                    w.Stage.FreeCamera = false;
                    w.Stage.ResetView();
                    w.TestStage(off, file, Pump);
                }
                return 0;
            }
            Picture(path);
            w.Stage.TestForget();
            Picture(fresh);
            var (mean, far) = Compare(path, fresh);
            bool ok = mean < 1.2 && far < 0.006;
            if (!ok)
            {
                bad++;
                File.Copy(path, Path.ChangeExtension(a[0], null) + $"_{r}_now.png", true);
                File.Copy(fresh, Path.ChangeExtension(a[0], null) + $"_{r}_fresh.png", true);
            }
            Console.WriteLine($"{(ok ? "    " : "FAIL")} round {r}: {shown}, after {string.Join(", ", did)}: mean difference {mean:0.00}, {far * 100:0.00}% of the pixels far off; gl error {off.Gl.GetError()}");
        }
        Console.WriteLine($"{rounds} rounds, {bad} problems");
        return bad;
    }

    static (double Mean, double Far) Compare(string a, string b)
    {
        using var x = SkiaSharp.SKBitmap.Decode(a);
        using var y = SkiaSharp.SKBitmap.Decode(b);
        double sum = 0;
        int far = 0, n = x.Width * x.Height;
        for (int j = 0; j < x.Height; j++)
            for (int i = 0; i < x.Width; i++)
            {
                var (p, q) = (x.GetPixel(i, j), y.GetPixel(i, j));
                int d = Math.Max(Math.Abs(p.Red - q.Red), Math.Max(Math.Abs(p.Green - q.Green), Math.Abs(p.Blue - q.Blue)));
                sum += d;
                if (d > 32) far++;
            }
        return (sum / n, far / (double)n);
    }

    /// --memory-test 1|2|clips|agents : what stays in memory after one went through all weapons (in first person, in an agent's hands),
    /// all animations or all agents
    public static int Memory(string part)
    {
        var w = Open();
        using var off = new View3D.Offscreen(950, 418);
        var picture = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cs2ws-memory-{part}.png");
        void Pump() => SelfTest.Pump(() => true, 0.01);
        void Draw() => w.TestStage(off, picture, Pump);
        w.Stage.TestMixer.Silent = true;
        void Say(string what)
        {
            for (int k = 0; k < 3; k++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            var gc = GC.GetGCMemoryInfo(GCKind.Any);
            Console.WriteLine($"{what}: managed {GC.GetTotalMemory(true) >> 20} MB, private {me.PrivateMemorySize64 >> 20} MB, .NET holds {gc.TotalCommittedBytes >> 20} MB; {w.Stage.TestCaches}; {w.Stage.TestMemory}");
        }
        Say("open");
        if (part is "1" or "2")
        {
            w.SetWorkspace(int.Parse(part));
            var all = w.FindCards(BrowseMode.Skins).Where(c => c.Skin is { IsHeld: true, IsGloves: false }).GroupBy(c => c.Skin!.WeaponKey).Select(g => g.First()).ToList();
            if (part == "1") all = all.Skip(24).ToList();        // the guns; the other one begins with the knives
            foreach (var (n, c) in all.Index())
            {
                w.Select(c);
                w.Set3D(true);
                Draw();
                if (n % 10 == 9) Say($"{n + 1} of {all.Count} weapons");
            }
        }
        else
        {
            w.SetWorkspace(2);
            w.Set3D(true);
            SelfTest.Pump(() => w.TestWorldClips.Count > 0, 10);
            if (part == "clips")
                foreach (var (n, c) in w.TestWorldClips.Where(c => c.Other == "").ToList().Index())
                {
                    w.TestUseClip(c.Name);
                    SelfTest.Pump(() => false, 0.03);
                    if (n % 100 == 99) Say($"{n + 1} animations");
                }
            else
                foreach (var (n, c) in w.TestShownAgents.ToList().Index()) { w.TestAgent(c); Draw(); if (n % 10 == 9) Say($"{n + 1} agents"); }
        }
        w.SetWorkspace(0);
        w.CloseItem();
        Say("back to the list");
        return 0;
    }

    // ------------------------------------------------------------------ random use

    /// --monkey-test [steps] [seed] : clicks, keys and drags at random; any exception is a problem
    public static int Monkey(string[] a)
    {
        int steps = a.Length > 0 && int.TryParse(a[0], out var n) ? n : 3000, seed = a.Length > 1 && int.TryParse(a[1], out var s) ? s : 1;
        var w = Open();
        var random = new Random(seed);
        var last = new Queue<string>();
        var errors = new Dictionary<string, int>();
        void Try(string what, Action act)
        {
            last.Enqueue(what);
            if (last.Count > 12) last.Dequeue();
            try { act(); SelfTest.Pump(() => true, 0.02); }
            catch (Exception e)
            {
                var key = e.GetType().Name + ": " + e.Message + "\n" + string.Join("\n", (e.StackTrace ?? "").Split('\n').Take(6));
                if (!errors.TryAdd(key, 1)) { errors[key]++; return; }
                Console.WriteLine($"FAIL {key}\n  after: {string.Join(" > ", last)}");
            }
        }
        Card Any(BrowseMode m) => w.FindCards(m)[random.Next(w.FindCards(m).Count)];
        bool done = false;
        w.Closing += (_, e) => e.Cancel = !done;
        var started = DateTime.UtcNow;
        for (int i = 0; i < steps; i++)
        {
            int what = random.Next(100);
            if (what < 12) { var c = Any(BrowseMode.Skins); Try($"select {c.FullName}", () => w.Select(c)); }
            else if (what < 20) { var m = (BrowseMode)random.Next(6); Try($"list {m}", () => w.SetMode(m)); }
            else if (what < 40 && w.Shown.Count > 0) { var c = w.Shown[random.Next(w.Shown.Count)]; Try($"pick {c.FullName}", () => w.Pick(c)); }
            else if (what < 62)
            {
                // a real click somewhere
                var p = new Point(random.Next(5, (int)w.Width - 5), random.Next(34, (int)w.Height - 30));
                int clicks = random.Next(4) == 0 ? 2 : 1;
                Try($"click {p}", () => { for (int k = 0; k < clicks; k++) { w.MouseMove(p); w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left); } });
            }
            else if (what < 70)
            {
                var p = new Point(random.Next(5, (int)w.Width - 5), random.Next(34, (int)w.Height - 30));
                var q = p + new Point(random.Next(-200, 200), random.Next(-100, 100));
                Try($"drag {p} to {q}", () => { w.MouseMove(p); w.MouseDown(p, MouseButton.Left); for (int k = 1; k <= 5; k++) w.MouseMove(p + (q - p) * (k / 5.0)); w.MouseUp(q, MouseButton.Left); });
            }
            else if (what < 76) { var p = new Point(random.Next(5, (int)w.Width - 5), random.Next(34, (int)w.Height - 30)); var d = new Vector(0, random.Next(-5, 6)); Try($"wheel {p} {d}", () => w.MouseWheel(p, d)); }
            else if (what < 86)
            {
                var keys = new[] { Key.Escape, Key.Enter, Key.Up, Key.Down, Key.Left, Key.Right, Key.Delete, Key.Space, Key.Tab, Key.F3, Key.Home, Key.End, Key.PageDown, Key.OemPeriod };
                var key = keys[random.Next(keys.Length)];
                var mod = random.Next(6) == 0 ? RawInputModifiers.Shift : RawInputModifiers.None;
                Try($"key {mod} {key}", () => { w.KeyPress(key, mod, PhysicalKey.None, null); w.KeyRelease(key, mod, PhysicalKey.None, null); });
            }
            else if (what < 91) { bool back = random.Next(3) > 0; Try(back ? "undo" : "redo", () => { if (back) w.Undo(); else w.Redo(); }); }
            else if (what < 94) { int to = random.Next(3); Try($"tab {to}", () => w.SetWorkspace(to)); }
            else if (what < 96) { bool on = random.Next(2) == 0; Try($"3D {on}", () => w.Set3D(on)); }
            else if (what < 97) { var text = new[] { "ak", "gold 2026", "zz", "", "dragon", "★", "ñ" }[random.Next(7)]; Try($"search '{text}'", () => w.TestSearch(text)); }
            else if (what < 98) Try("sizes", () => (w.Width, w.Height) = (random.Next(1180, 1900), random.Next(720, 1100)));
            else if (what < 99) Try("perfect world", () => w.PwToggle.IsChecked = random.Next(2) == 0);
            else Try("compact", () => w.TestCompact(random.Next(2) == 0));
            // what came with the agents, the bomb and the inventory
            if (random.Next(6) == 0)
            {
                string Name() => w.TestWorldClips.Count > 0 ? w.TestWorldClips[random.Next(w.TestWorldClips.Count)].Name : "";
                switch (random.Next(14))
                {
                    case 0 or 1: { var c = Name(); if (c != "") Try($"clip {c}", () => { if (w.TestMode2 == 2 && w.TestSequence.Count > 0) w.TestUseClip(c); }); break; }
                    case 2: { var c = Name(); if (c != "") Try($"and clip {c}", () => { if (w.TestMode2 == 2 && w.TestSequence.Count < 6) w.TestAddClip(c); }); break; }
                    case 3: { int k = random.Next(3); Try($"kit {k}", () => w.AgentKit.SelectedIndex = k); break; }
                    case 4: { int k = random.Next(4); Try($"wires {k}", () => w.AgentWires.SelectedIndex = k); break; }
                    case 5: { var c = Any(BrowseMode.Agents); Try($"agent {c.Name}", () => { w.SetWorkspace(2); w.TestAgent(c); }); break; }
                    case 6: { int k = random.Next(3), id = ((Patch)Any(BrowseMode.Patches).Payload).Id; Try($"patch {k} {id}", () => w.TestPatch(k, id)); break; }
                    case 7: Try("agent's perfect world", () => w.AgentPw.IsChecked = random.Next(2) == 0); break;
                    case 8: Try("item's perfect world", () => w.PwBox.IsChecked = random.Next(2) == 0); break;
                    case 9: Try("sound", () => w.SoundToggle.IsChecked = random.Next(2) == 0); break;
                    case 10: Try("effects", () => w.EffectsToggle.IsChecked = random.Next(2) == 0); break;
                    case 11: { var key = new[] { "multimeter", "defuser", "c4", "molotov", "hegrenade", "taser", "knife_t", "trophy:5419", "trophy:931", "coin:996", "coin:4356" }[random.Next(11)]; var c = w.FindCard(BrowseMode.Skins, x => x.Skin!.WeaponKey == key)!; Try($"select {c.FullName}", () => w.Select(c)); break; }
                    case 12: { int k = random.Next(8); Try($"digits {k}", () => { w.BombBox.SelectedIndex = k; w.WireBox.SelectedIndex = k % 3; }); break; }
                    default: Try("inventory", () => w.TestShowInventory(random.Next(3) == 0 ? null : w.TestItems(random.Next(1, 40), random.Next(1000), true))); break;
                }
            }
            if (i % 25 == 24)
                Try("the same after saving", () =>
                {
                    SelfTest.Pump(() => !w.TestReading, 5);
                    SelfTest.Pump(() => w.TestMode2 == 0 || w.TestSequence.Count > 0 || w.TestMode2 == 1 && w.TestSelected == "", 5);
                    // a weapon picked just now still looks for its own version of the animation
                    var was = w.TestStateJson();
                    for (int k = 0; k < 20; k++)
                    {
                        SelfTest.Pump(() => false, 0.2);
                        if (w.TestStateJson() is var later && later == was) break; else was = later;
                    }
                    w.TestRestore(System.Text.Json.JsonSerializer.Deserialize(was, StateJson.Default.ItemState)!);
                    SelfTest.Pump(() => !w.TestReading, 5);
                    var now = w.TestStateJson();
                    if (now == was) return;
                    var (x, y) = (System.Text.Json.Nodes.JsonNode.Parse(was)!.AsObject(), System.Text.Json.Nodes.JsonNode.Parse(now)!.AsObject());
                    throw new InvalidDataException("not the same: " + string.Join("; ", x.Where(p => p.Value?.ToJsonString() != y[p.Key]?.ToJsonString()).Select(p => $"{p.Key} {Short(p.Value)} became {Short(y[p.Key])}")));
                    static string Short(System.Text.Json.Nodes.JsonNode? v) => v?.ToJsonString() is { } t ? t.Length > 90 ? t[..90] : t : "null";
                });
            if (i % 50 == 0) Try("picture", () => w.CaptureRenderedFrame()?.Dispose());
            if (i % 2000 == 1999)
            {
                for (int k = 0; k < 3; k++) { GC.Collect(); GC.WaitForPendingFinalizers(); Wait(0.05); }
                using var me = System.Diagnostics.Process.GetCurrentProcess();
                Console.WriteLine($"after {i + 1} steps: managed {GC.GetTotalMemory(true) >> 20} MB, process {me.PrivateMemorySize64 >> 20} MB");
            }
            // a dialog or a menu that a click has opened
            if (i % 20 == 0) foreach (var d in w.OwnedWindows.ToList()) Try("close a dialog", d.Close);
        }
        Wait(1);
        done = true;
        foreach (var (k, count) in errors.Where(x => x.Value > 1)) Console.WriteLine($"{count} times: {k.Split('\n')[0]}");
        Console.WriteLine($"{steps} steps in {(DateTime.UtcNow - started).TotalSeconds:0} s, {errors.Count} problems; process {Environment.WorkingSet / 1048576} MB");
        return errors.Count;
    }
}
