using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>Checks of the grenades, the bomb and the healthshot.</summary>
static class SelfTestUtility
{
    /// --utility-test folder [blender] : folder is for the pictures. blender: also sends them to the Blender on the test port
    public static int Run(string[] a)
    {
        if (a.Length == 0 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("a scratch folder and CS2WS_DATA are needed"); return 1; }
        Directory.CreateDirectory(a[0]);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        void Wait(double s = 0.1) => SelfTest.Pump(() => false, s);
        void Do(Task t, double s = 300) { SelfTest.Pump(() => t.IsCompleted, s); Wait(); if (!t.IsCompleted) throw new TimeoutException(); t.GetAwaiter().GetResult(); }
        void Shot(string name) { Wait(1.2); w.CaptureRenderedFrame()?.Save(Path.Combine(a[0], name + ".png")); }
        string[] keys = ["hegrenade", "flashbang", "smokegrenade", "smokegrenade_t", "decoy", "molotov", "incgrenade", "c4", "healthshot"];
        Card Of(string key) => w.FindCard(BrowseMode.Skins, c => c.Skin!.WeaponKey == key)!;
        using var game = GameFiles.Open(Cs2Locator.Find());
        var clips = new ClipFinder(game);

        foreach (var k in keys)
        {
            var card = Of(k);
            var s = card.Skin!;
            w.Select(card);
            SelfTest.Pump(() => !w.TestReading, 10);
            Wait(0.2);
            bool bomb = k == "c4";
            Check($"{k}: one card with its own name", w.FindCards(BrowseMode.Skins).Count(c => c.Skin!.WeaponKey == k) == 1 && s.FullName == s.WeaponName && !s.FullName.Contains("weapon_") && card.FullName == s.WeaponName, card.FullName);
            Check($"{k}: only what it has", !w.StatTrakRow.IsVisible && w.NameTagRow.IsVisible == bomb && w.BombRow.IsVisible == bomb && !w.PatternRow.IsVisible && !w.ModelRow.IsVisible && !w.WearSection.IsVisible && w.SlotStrip.IsVisible == bomb);
            w.StatTrakBox.IsChecked = true;
            w.NameTagBox.IsChecked = true;
            w.NameTagText.Text = "Test";
            var r = w.BuildRequest();
            Check($"{k}: only that is sent", !r.StatTrak && r.NameTag == (bomb ? "Test" : "") && r.DefIndex == s.DefIndex && r.PaintIndex == 0 && r.Stickers.Count == 0, $"{r}");
            w.StatTrakBox.IsChecked = w.NameTagBox.IsChecked = false;
            using (var own = IconLoader.Own(s.IconPath)) Check($"{k}: a CS2 picture, in the tab Misc", own != null && s.Category == "Misc", s.IconPath);
            var list = clips.Find(k);
            Check($"{k}: its animations", list.Count >= 3 && list.Any(c => c.Name == "Idle") && list.Any(c => c.Name == "Draw") && list.Select(c => c.Name).Distinct().Count() == list.Count, string.Join(", ", list.Select(c => c.Name)));
        }
        // the defuse kit: an item of its own, but nothing one holds
        {
            var kit = Of("defuser");
            w.Select(kit);
            SelfTest.Pump(() => !w.TestReading, 10);
            var r = w.BuildRequest();
            using var own = IconLoader.Own(kit.Skin!.IconPath);
            Check("the defuse kit: its name, number, tab and picture", kit.FullName == "Defuse Kit" && r.DefIndex == 55 && kit.Skin.Category == "Misc" && own != null, $"{kit.FullName} {r}");
            Check("the defuse kit: only what it has", !w.StatTrakRow.IsVisible && !w.NameTagRow.IsVisible && !w.BombRow.IsVisible && !w.PatternRow.IsVisible && !w.ModelRow.IsVisible && !w.SlotStrip.IsVisible);
            w.Set3D(true);
            Shot("defuser_3d");
            using var view = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
            w.TestStage(view, Path.Combine(a[0], "defuser_3d.view.png"), () => SelfTest.Pump(() => true, 0.01));
            Check("the defuse kit in the 3D view", w.StagePane.IsVisible && w.Selected3D.Contains("Defuse Kit"), w.Selected3D);
            w.Set3D(false);
            var meter = Of("multimeter");
            w.Select(meter);
            SelfTest.Pump(() => !w.TestReading, 10);
            r = w.BuildRequest();
            Check("the multimeter: its name, number and tab", meter.FullName == "Multimeter" && r.DefIndex == 55 + Catalog.SecondLook && meter.Skin!.Category == "Misc" && !w.StatTrakRow.IsVisible && !w.NameTagRow.IsVisible && !w.SlotStrip.IsVisible, $"{meter.FullName} {r}");
            w.Set3D(true);
            Shot("multimeter_3d");
            w.TestStage(view, Path.Combine(a[0], "multimeter_3d.view.png"), () => SelfTest.Pump(() => true, 0.01));
            w.Set3D(false);
            Check("its wires have a switch, the kit has none", w.WireRow.IsVisible && r.Wires == 0);
            w.Set3D(true);
            for (int i = 0; i < 3; i++)
            {
                w.WireBox.SelectedIndex = i;
                Check($"wires {i}: what Blender gets", w.BuildRequest().Wires == i);
                w.TestStage(view, Path.Combine(a[0], $"wires_{i}.png"), () => SelfTest.Pump(() => true, 0.01));
            }
            Shot("wires_item");
            w.Set3D(false);
            w.WireBox.SelectedIndex = 0;
            w.Select(kit);
            Check("the kit has no wires", !w.WireRow.IsVisible && w.BuildRequest().Wires == 0);
            w.Select(meter);
            w.TestFilter("Misc", "defuser");
            Wait(0.3);
            Check("both are under Defuse Kit", w.TestShown.Select(c => c.Skin!.WeaponKey).Order().SequenceEqual(["defuser", "multimeter"]) && w.TestRows.Count(r => r.Text is "Defuse Kit" or "Multimeter") == 1 && w.TestRows.First(r => r.Text == "Defuse Kit").Count == 2,
                string.Join(", ", w.TestRows.Where(r => r.Sub).Select(r => $"{r.Text} {r.Count}")));
            Shot("defuse_kit_entry");
            w.TestFilter("Misc", WeaponModels.Grenades);
            Wait(0.3);
            Check("one entry for the grenades", w.TestShown.Select(c => c.Skin!.WeaponKey).Order().SequenceEqual(keys.Where(WeaponModels.IsGrenade).Order())
                && string.Join(", ", w.TestRows.Where(r => r.Inner).Select(r => $"{r.Text} {r.Count}")) == "Grenades 7, C4 Explosive 1, Medi-Shot 1, Defuse Kit 2, Sticker Backing 1" && string.Join(", ", w.TestRows.Where(r => r.Sub && !r.Inner).Select(r => $"{r.Text} {r.Count}")) == "Equipment 12, Chickens 40, Tournaments 192, Medals and Coins 442", string.Join(", ", w.TestRows.Where(r => r.Sub).Select(r => $"{r.Text} {r.Count}")));
            Shot("grenades_entry");
            w.TestFilter("Misc", "defuser");
            foreach (var place in new[] { 1, 2 })
            {
                w.SetWorkspace(0);
                w.Select(kit);
                w.SetWorkspace(place);
                Wait(0.5);
                if (place == 2) w.TestPickWeapon();
                Wait(0.3);
                Check($"tab {place}: no hand holds the defuse kit", w.TestSelected == "" && w.TestShown.Count > 100 && w.TestShown.All(c => c.Skin is { IsHeld: true }) && w.TestRows.First(r => r.Text == "Misc").Count == 9 + 34 + (place == 1 ? 2 : 1) && w.TestRows.All(r => r.Text != "Defuse Kit"), $"{w.TestSelected}, {w.TestShown.Count}");
            }
            w.SetWorkspace(0);
        }
        // the shared graph doesn't give the guns other clips than before
        Check("the AK's clips are its own", clips.Find("ak47").All(c => c.Path.Contains("ak")), string.Join(", ", clips.Find("ak47").Select(c => c.Path)));

        // the bomb and the Zeus take stickers, a charm and (the bomb) a code
        var sticker = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!;
        foreach (var (k, slots) in new[] { ("c4", 4), ("taser", 5) })
        {
            w.Select(Of(k));
            SelfTest.Pump(() => w.SlotCount == slots, 20);
            Check($"{k}: {slots} slots", w.SlotCount == slots, $"{w.SlotCount}");
            w.TestSetSticker(2, sticker);
            w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Group != Catalog.SlabGroup)!);
            w.SetMode(BrowseMode.Skins);
            Wait();
            var r = w.BuildRequest();
            Check($"{k}: with a sticker and a charm", r.Stickers.Count == 1 && r.Charm != null, $"{r.Stickers.Count} {r.Charm}");
        }
        w.Select(Of("c4"));
        SelfTest.Pump(() => w.SlotCount == 4, 20);
        w.TestSetSticker(1, sticker);
        w.SetMode(BrowseMode.Skins);
        w.NameTagBox.IsChecked = true;
        w.NameTagText.Text = "Boom Box";
        Wait(0.6);
        w.BombBox.SelectedIndex = 7;
        Wait(0.6);
        Check("the code is sent and named", w.BuildRequest().BombCode == 7 && w.SendSummary.Text!.Contains("display 7355608"), w.SendSummary.Text ?? "");
        w.Undo();
        Wait(0.2);
        Check("Undo takes the code back", w.BombBox.SelectedIndex == 0 && w.BuildRequest().BombCode == 0);
        w.Redo();
        Wait(0.2);
        Check("Redo brings it again", w.BombBox.SelectedIndex == 7);
        var link = InspectLink.Decode(w.MakeLink()!);
        Check("as an inspect link", link.DefIndex == 49 && link.NameTag == "Boom Box" && link.Stickers.Count >= 1 && link.Charms.Count == 1, $"{link}");
        w.TestFilter("Misc", "");
        Shot("bomb");
        w.TestFilter("Misc", "");
        w.Select(Of("smokegrenade_t"));
        Check("the T smoke's link is the game's item", InspectLink.Decode(w.MakeLink()!).DefIndex == 45, w.MakeLink()!);
        Shot("grenades");
        foreach (var (text, key) in new[] { ("flash", "flashbang"), ("molly", "molotov"), ("bomb", "c4"), ("he grenade", "hegrenade"), ("medishot", "healthshot"), ("orange smoke", "smokegrenade_t"), ("smoke ct", "smokegrenade") })
        {
            w.TestFilter("All", "");
            w.SearchBox.Text = text;
            Wait(0.5);
            Check($"\"{text}\" finds it", w.Shown.Any(c => c.Skin?.WeaponKey == key), string.Join(", ", w.Shown.Take(5).Select(c => c.FullName)));
        }
        w.SearchBox.Text = "";

        // first person
        w.SetViewmodel(true);
        w.TestFilter("Misc", "");
        w.Select(Of("molotov"));
        SelfTest.Pump(() => w.ClipBox.ItemCount >= 10, 20);
        Check("the clip list", w.ClipBox.ItemCount == clips.Find("molotov").Count, $"{w.ClipBox.ItemCount}");
        Shot("viewmodel");
        // the bomb's display through the plant clip
        var loader = new SceneLoader(game, Catalog.Build(game), _ => true);
        var agent = loader.Catalog.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model;
        var plant = loader.Build(new SceneRequest("c4", 0, 0, 0, false, false) { Viewmodel = new ViewmodelSetup(agent, clips.Find("c4").First(c => c.Name == "Plant").Path) }).Viewmodel!;
        var rows = new List<float>();
        for (double t = 0; t < 4; t += 1 / 60.0) { plant.Time = t; rows.Add(plant.Value("c4_digits") ?? -1); }
        Check("Plant types the code", rows.Distinct().SequenceEqual([0, 1, 2, 3, 4, 5, 6, 7, 8]), string.Join(" ", rows.Distinct()));
        foreach (var k in keys)
            foreach (var c in clips.Find(k))
            {
                var rig = loader.Build(new SceneRequest(k, 0, 0, 0, false, false) { Viewmodel = new ViewmodelSetup(agent, c.Path) }).Viewmodel!;
                var v = new FrameView();
                rig.Time = rig.Plan!.Length / 2;
                rig.Pose(ref v);
                Check($"{k}, {c.Name}: a sound pose", v.Bones!.All(b => float.IsFinite(b.M11 + b.M41 + b.M42 + b.M43)) && rig.Load(c.Path).Weapon.Length > 0);
            }

        // the molotov's liquid: level at rest, behind when the bottle starts, over the level when it stops, calm in the end
        float Tilt(LiquidSwing q) => MathF.Acos(Math.Clamp(q.Up.Z, -1, 1)) * 180 / MathF.PI;
        var liquid = new LiquidSwing();
        float x = 0, behind = 0, over = 0, most = 0, frame = 1 / 60f;
        for (int i = 0; i < 60; i++) liquid.Move(new(0, 0, 0), frame);
        Check("the liquid is level at rest", Tilt(liquid) < 0.01f, $"{Tilt(liquid)}");
        for (int i = 0; i < 12; i++) { x += 30 * frame; liquid.Move(new(x, 0, 0), frame); behind = Math.Max(behind, liquid.Up.X); }
        for (int i = 0; i < 90; i++) { liquid.Move(new(x, 0, 0), frame); over = Math.Min(over, liquid.Up.X); most = Math.Max(most, Tilt(liquid)); }
        Check("it stays behind and swings over", behind > 0.05f && over < -0.05f && most is > 4 and < 40, $"{behind:0.000} {over:0.000} {most:0.0}");
        for (int i = 0; i < 240; i++) liquid.Move(new(x, 0, 0), frame);
        Check("it comes to rest", Tilt(liquid) < 0.5f && liquid.Speed < 0.05f, $"{Tilt(liquid):0.00} degrees, {liquid.Speed:0.000}");
        liquid.Move(new(500, 0, 0), frame);
        for (int i = 0; i < 30; i++) { liquid.Move(new(500, 0, 0), frame); most = Math.Max(most, Tilt(liquid)); }
        Check("a jump doesn't throw it over", most < 60, $"{most:0.0}");
        var told = new List<string>();
        foreach (var c in clips.Find("molotov"))
        {
            var held = loader.Build(new SceneRequest("molotov", 0, 0, 0, false, false) { Viewmodel = new ViewmodelSetup(agent, c.Path) });
            var bottle = held.Draws.First(d => d.Group == DrawGroup.Weapon);
            var q = new LiquidSwing();
            float top = 0;
            for (double t = 0; t < held.Viewmodel!.Plan!.Length * 2; t += frame)
            {
                held.Viewmodel.Time = t % held.Viewmodel.Plan.Length;
                var v = new FrameView();
                held.Viewmodel.Pose(ref v);
                q.Move(System.Numerics.Vector3.Transform(LiquidSwing.Hung, held.Viewmodel.Moved(bottle, "molotov")), frame);
                top = Math.Max(top, Tilt(q));
                if (a.Contains("path") && c.Name == "Inspect 2" && (int)Math.Round(t * 60) is var n && n % 16 == 0 && t < held.Viewmodel.Plan.Length) Console.WriteLine($"path {n + 1}: tilt {Tilt(q):0.0}, at {System.Numerics.Vector3.Transform(LiquidSwing.Hung, held.Viewmodel.Moved(bottle, "molotov")):0.00}");
            }
            told.Add($"{c.Name} {top:0}");
            Check($"{c.Name}: the liquid moves and stays in the bottle", top < 75 && (top > 2 || held.Viewmodel.Plan.Length < 0.1 || c.Name.StartsWith("Throw")), $"{top:0.0}");
        }
        Console.WriteLine("the liquid's tilt in degrees: " + string.Join(", ", told));

        // the cloth in its neck: hangs from the bottle, stays behind, comes to rest; and the fire at its end
        static float Down(RagSwing r, Matrix4x4 held) => Vector3.Transform(RagSwing.Tip, r.Turn * held).Z - Vector3.Transform(new Vector3(0, 0, 8), held).Z;
        var cloth = new RagSwing();
        for (int i = 0; i < 60; i++) cloth.Move(Matrix4x4.Identity, frame);
        var home = Vector3.Transform(RagSwing.Tip, cloth.Turn);
        Check("the cloth of a standing bottle hangs as on the model", Vector3.Distance(home, RagSwing.Tip) < 0.6f && cloth.Speed < 0.3f, $"{Vector3.Distance(home, RagSwing.Tip):0.00} in, {cloth.Speed:0.0} in/s");
        float swung = 0;
        for (int i = 0; i < 40; i++)
        {
            cloth.Move(Matrix4x4.CreateTranslation(0, Math.Min(i, 12) * 0.5f, 0), frame);
            swung = Math.Max(swung, Vector3.Distance(Vector3.Transform(RagSwing.Tip, cloth.Turn), home));
        }
        Check("it swings when the bottle moves", swung is > 0.4f and < 4.8f, $"{swung:0.00} in");
        for (int i = 0; i < 240; i++) cloth.Move(Matrix4x4.CreateTranslation(0, 6, 0), frame);
        Check("it comes to rest", cloth.Speed < 0.3f && Vector3.Distance(Vector3.Transform(RagSwing.Tip, cloth.Turn), home) < 0.1f, $"{cloth.Speed:0.0} in/s");
        foreach (var (a1, a2) in new[] { (0.9f, 0f), (-0.9f, 0.3f), (0f, 1.2f), (2.6f, 0f) })
        {
            var held = Matrix4x4.CreateRotationX(a1) * Matrix4x4.CreateRotationY(a2);
            cloth = new RagSwing();
            for (int i = 0; i < 240; i++) cloth.Move(held, frame);
            Check($"tilted {a1} {a2}: the cloth hangs lower than fixed to the bottle", Down(cloth, held) < Vector3.Transform(RagSwing.Tip, held).Z - Vector3.Transform(new Vector3(0, 0, 8), held).Z + 0.05f && float.IsFinite(Down(cloth, held)), $"{Down(cloth, held):0.00}");
        }
        var burning = new List<string>();
        foreach (var c in clips.Find("molotov"))
        {
            var held = loader.Build(new SceneRequest("molotov", 0, 0, 0, false, false) { Viewmodel = new ViewmodelSetup(agent, c.Path) });
            if (held.Fire is not { } strips) { Check(c.Name + ": the fire's pictures", false); continue; }
            var bottle = held.Draws.First(d => d.Group == DrawGroup.Weapon);
            var fire = new Fire(strips.Flames, strips.Blue);
            cloth = new RagSwing();
            int early = 0, late = 0, top = 0;
            float far = 0, length = held.Viewmodel!.Plan!.Length <= 0 ? 0.5f : (float)held.Viewmodel.Plan.Length;
            for (float t = 0; t < length - 0.001f; t += frame)
            {
                held.Viewmodel.Time = t;
                var v = new FrameView();
                held.Viewmodel.Pose(ref v);
                var at = held.Viewmodel.Moved(bottle, "molotov");
                cloth.Move(at, frame);
                var end = Vector3.Transform(RagSwing.Tip, cloth.Turn * at);
                far = Math.Max(far, Vector3.Distance(end, Vector3.Transform(RagSwing.Tip, at)));
                fire.Move(end, held.Viewmodel.Value("fire") ?? -1, frame);
                if (t < 0.35f) early = Math.Max(early, fire.Count);
                (late, top) = (fire.Count, Math.Max(top, fire.Count));
            }
            burning.Add($"{c.Name} {late}");
            bool pull = c.Name == "Pull Pin", charge = c.Name.StartsWith("Throw Charge");
            Check($"{c.Name}: the fire burns when it should", pull ? early == 0 && late > 20 : charge ? late > 20 : top == 0, $"{early}/{late}/{top}");
            Check($"{c.Name}: the cloth stays on the bottle", far < 4.8f && top <= 67, $"{far:0.00} in, {top}");
            if (pull)
            {
                int least = 99;
                for (int i = 0; i < 180; i++) { fire.Move(fire.Tip, Fire.Steady, frame); least = Math.Min(least, fire.Count); }
                Check("it goes on burning into the next clip", least > 10 && fire.Count > 20, $"{least} {fire.Count}");
            }
        }
        // the fire's shape on average, to compare the add-on's with (scratch test misc/shape.py)
        var strip = new FireStrip("", [Enumerable.Repeat(new Vector4(0, 0, 1, 1), 34).ToArray()]);
        foreach (float lit in new[] { 0.7f, 1f, 1.5f, 5f })
        {
            var still = new Fire(strip, strip);
            float mean = 0, highest = 0, cover = 0, number = 0;
            const int N = 300;
            for (int i = 0; i < N; i++)
            {
                still.Move(default, -1, 0);
                still.Move(default, lit, frame);
                var (m, top, c) = still.Spread;
                (mean, highest, cover, number) = (mean + m / N, highest + top / N, cover + c / N, number + still.Count / (float)N);
            }
            Console.WriteLine($"shape {lit:0.0} s: {number:0.0} flames, height {mean:0.00}, highest {highest:0.0}, cover {cover:0.00}");
            Check($"the fire after {lit} s is as large as the game's", highest < 13 && number is > 8 and < 45, $"{highest:0.0} {number:0.0}");
        }
        Console.WriteLine("flames at the end of each clip: " + string.Join(", ", burning));

        // ---------------------------------------------------------------- Blender
        if (a.Contains("blender"))
        {
            Do(w.WaitLinked());
            foreach (var k in keys)
            {
                var ask = new BlenderLink { Port = BlenderLink.TestPort }.Clips(Of(k).Skin!.DefIndex);
                Do(ask);
                Check($"{k}: the add-on knows the same clips", ask.Result.Clips.SequenceEqual(clips.Find(k).Select(c => c.Name)), $"{string.Join(", ", ask.Result.Clips)} | {string.Join(", ", clips.Find(k).Select(c => c.Name))}");
            }
            foreach (var vm in new[] { false, true })
                foreach (var k in new[] { "c4", "molotov", "healthshot", "smokegrenade_t" })
                {
                    w.SetViewmodel(vm);
                    w.Select(Of(k));
                    SelfTest.Pump(() => !w.TestReading && (!vm || w.ClipBox.ItemCount == clips.Find(k).Count), 20);
                    Wait(0.3);
                    Do(w.TestSend());
                    Console.WriteLine($"{(vm ? "viewmodel" : "item")} {k}: {w.StatusText.Text}");
                    Check($"{k} arrives", !w.StatusText.Text!.Contains("failed") && w.StatusText.Text.Contains(Of(k).Skin!.WeaponName), w.StatusText.Text);
                }
        }
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad;
    }
}
