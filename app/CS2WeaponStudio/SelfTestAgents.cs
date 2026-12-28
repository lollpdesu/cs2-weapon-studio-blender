using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;
using Avalonia;
using Avalonia.Headless;

namespace CS2WeaponStudio;

/// <summary>Whole agents: --agent-shot folder agent=.. weapon=.. clip=path t=0,0.5 view=yaw:pitch:zoom:height,.. size=600x800 patches=a,b,c paint=.. pw=1</summary>
static class SelfTestAgents
{
    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>--agent-clips [weapon] [load]: the third-person clips of every weapon; load: each one is read as well.</summary>
    public static int Clips(string[] a)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var sw = Stopwatch.StartNew();
        var finder = new WorldClips(game, catalog, new ClipFinder(game));
        int bad = 0, read = 0;
        void Check(bool ok, string what) { if (!ok) { bad++; Console.WriteLine("FAIL " + what); } }
        var used = new HashSet<string>();
        var arms = new ClipSkeleton(game, "animation/skeletons/characters/worldmodel.vnmskel");
        foreach (var w in catalog.Weapons.Where(w => w.Category != "Gloves" && WeaponModels.IsHeld(w.Key)).Select(w => w.Key).Append("").Where(k => a.Length == 0 || a[0] == "all" || k == a[0]))
        {
            var list = finder.Find(w);
            var own = list.Where(c => c.Other == "").ToList();
            Console.WriteLine($"{(w == "" ? "(empty)" : w)}: {own.Count} + {list.Count - own.Count}, {list.First(c => c.Group == "Run").Path.Split('/')[3]}; " + string.Join(", ", own.Where(c => c.Group == "Weapon").Select(c => c.Name)));
            Check(own.Select(c => c.Name).Contains("Stand") && list.Select(c => c.Name).Distinct().Count() == list.Count, w + ": names");
            Check(w == "" || own.Any(c => c.Group == "Weapon" && c.Name.StartsWith("Draw")), w + ": no draw");
            foreach (var c in list) foreach (var p in c.Path.Split('|').Select(p => p[(p.IndexOf('=') + 1)..]).Where(p => p != "rest" && p.Contains('/'))) { used.Add(p); Check(game.Exists(p + "_c"), $"{w}: {c.Name} is not there: {p}"); }
            if (a.Length > 0 && a[0] == w) foreach (var g in list.GroupBy(c => c.Group)) Console.WriteLine($"  {g.Key}: " + string.Join(" / ", g.Select(c => c.Name + (c.Other == "" ? "" : $" [{c.Other}]"))));
            if (!a.Contains("load")) continue;
            var gun = w == "" ? new ClipSkeleton() : new ClipSkeleton(game, ClipFinder.SkeletonPath(WeaponModels.Folder(w)!));
            Parallel.ForEach(own.Where(c => c.Group is not ("Main Menu" or "Buy Menu" or "Round Won" or "Round Lost" or "MVP") || w is "" or "ak47"), c =>
            {
                try
                {
                    var d = ClipData.Load(game, c.Path, arms, gun, w == "" ? "" : ClipFinder.SkeletonName(WeaponModels.Folder(w)!));
                    Interlocked.Increment(ref read);
                    Check(d.Frames > 0 && d.Arms.All(f => f.All(b => float.IsFinite(b.Position.X + b.Angle.W) && MathF.Abs(b.Angle.Length() - 1) < 0.01f)), $"{w}: {c.Name} has broken bones");
                    Check(d.Arms.All(f => MathF.Abs(f[5].Scale - 1) < 0.01f), $"{w}: {c.Name} is scaled");
                }
                catch (Exception e) { Check(false, $"{w}: {c.Name}: {e.Message}"); }
            });
        }
        Console.WriteLine($"{sw.ElapsedMilliseconds} ms, {read} read");
        if (a.Length == 0 || a[0] == "all")
        {
            var left = game.Paths("vnmclip_c", "animation/anims/world/").Concat(game.Paths("vnmclip_c", "animation/anims/ui_anims/")).Where(p => !used.Contains(p + ".vnmclip")).ToList();
            var plain = left.Where(p => !p.EndsWith("+non_additive")).Select(p => p["animation/anims/".Length..]).ToList();
            Console.WriteLine($"not used: {left.Count}, of them {plain.Count} that aren't the finished version of a layer: {string.Join(" ", plain)}");
        }
        Console.WriteLine($"== {bad} problems");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>--pw-test folder: every picture follows the Perfect World switch that decides about it.</summary>
    public static int PerfectWorld(string folder)
    {
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        (w.Width, w.Height) = (1600, 940);
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        void Wait(double s = 0.4) => SelfTest.Pump(() => false, s);
        void Save(string name) { Wait(0.8); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Avalonia.Media.Imaging.Bitmap Of(Card c, bool pw) { var t = w.TestIcons!.Single(c.IconPath, pw, (int)Math.Ceiling(106 * w.RenderScaling), (int)Math.Ceiling(74 * w.RenderScaling)); SelfTest.Pump(() => t.IsCompleted, 10); return t.Result!; }
        // which of its two pictures a tile shows
        string Tile(string name, Card c) { Wait(); var x = w.TestTile(name); return x == null ? "none" : ReferenceEquals(x, Of(c, true)) ? "pw" : ReferenceEquals(x, Of(c, false)) ? "normal" : "other"; }
        bool First(BrowseMode m, Func<Card, bool> which, out Card c) => (c = w.FindCard(m, x => w.TestHasPw(x) && which(x))!) != null;

        using (var game = GameFiles.Open(Cs2Locator.Find()))
        {
            var cat = Catalog.Build(game);
            Console.WriteLine($"pictures of their own: {cat.Skins.Count(s => game.HasPerfectWorldVersion(s.IconPath))} skins, {cat.Stickers.Count(s => game.HasPerfectWorldVersion(s.IconPath))} stickers, "
                + $"{cat.Patches.Count(p => game.HasPerfectWorldVersion(p.IconPath))} patches, {cat.Charms.Count(p => game.HasPerfectWorldVersion(p.IconPath))} charms, {cat.Agents.Count(p => game.HasPerfectWorldVersion(p.IconPath))} agents");
            string[] ends = ["", "_c"];
            bool Files(string p) => ends.Any(e => game.HasPerfectWorldVersion(p + e));
            Console.WriteLine("patches with another material but no picture: " + string.Join(", ", cat.Patches.Where(p => Files(p.Vmat) && !game.HasPerfectWorldVersion(p.IconPath)).Select(p => p.Name)));
            Console.WriteLine("agents with another model but no picture: " + string.Join(", ", cat.Agents.Where(p => Files(p.Model) && !game.HasPerfectWorldVersion(p.IconPath)).Select(p => p.Name)));
        }

        Check("a sticker, a patch and a skin with two versions", First(BrowseMode.Stickers, _ => true, out var sticker) & First(BrowseMode.Patches, _ => true, out var patch) & First(BrowseMode.Skins, c => c.Skin is { TakesStickers: true }, out var skin));
        var plain = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!;
        Console.WriteLine($"  {sticker.Name}, {patch.Name}, {skin.Name}");

        // an ordinary skin with a Perfect World sticker
        w.Pick(plain);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        Check("an ordinary skin alone has no switch", !w.PwRow.IsVisible);
        w.TestSetSticker(1, sticker);
        Wait();
        Check("with the sticker it has one", w.PwRow.IsVisible && w.PwBox.IsChecked != true);
        Check("the tile shows the normal one: " + Tile("slot 1", sticker), Tile("slot 1", sticker) == "normal");
        w.PwBox.IsChecked = true;
        Check("its own switch changes the tile: " + Tile("slot 1", sticker), Tile("slot 1", sticker) == "pw");
        Check("and what Blender gets", w.BuildRequest().PerfectWorld);
        w.SetMode(BrowseMode.Stickers);
        Wait();
        Check("and the list of stickers", w.TestIcons!.PerfectWorld);
        w.SearchBox.Text = sticker.Name;
        Save("1_stickers_pw");
        w.PwBox.IsChecked = false;
        Check("off again: list and tile", !w.TestIcons!.PerfectWorld && Tile("slot 1", sticker) == "normal");
        Save("2_stickers");
        w.SetMode(BrowseMode.Skins);

        // the switch at the top does it for everything
        w.PwToggle.IsChecked = true;
        Wait();
        Check("the switch at the top: list, tile, item, agent", w.TestIcons!.PerfectWorld && Tile("slot 1", sticker) == "pw" && w.PwBox.IsChecked == true && w.AgentPw.IsChecked == true && w.BuildRequest().PerfectWorld);
        w.Pick(skin);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        Wait();
        Check("a skin with its own version comes with it on", w.PwRow.IsVisible && w.PwBox.IsChecked == true);
        var on = w.TestItemPicture;
        w.PwBox.IsChecked = false;
        Wait();
        Check("its picture changes", on != null && w.TestItemPicture != null && !ReferenceEquals(on, w.TestItemPicture));
        w.PwToggle.IsChecked = false;
        w.Pick(plain);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        w.TestSetSticker(1, plain == null ? sticker : w.FindCard(BrowseMode.Stickers, c => !w.TestHasPw(c))!);
        w.TestSetSticker(2, sticker);
        Wait(2);            // so the switch is a step of its own
        w.PwBox.IsChecked = true;
        Wait(2);
        w.Undo();
        Wait();
        Check("Undo takes the switch back, with the tile", w.PwBox.IsChecked != true && Tile("slot 2", sticker) == "normal");

        // agents: the patches follow the agent's switch
        w.SetWorkspace(2);
        SelfTest.Pump(() => w.TestWorldClips.Count > 0, 30);
        w.Pick(w.FindCard(BrowseMode.Agents, c => c.Name.StartsWith("Bloody Darryl"))!);
        SelfTest.Pump(() => w.TestPatchPlaces.Count == 3, 30);
        w.TestPickPatch(0);
        w.Pick(patch);
        w.TestPickPatch(0);
        Check("a patch, normal: " + Tile("patch 0", patch), Tile("patch 0", patch) == "normal" && !w.TestIcons!.PerfectWorld);
        w.AgentPw.IsChecked = true;
        Check("the agent's switch changes tile and list: " + Tile("patch 0", patch), Tile("patch 0", patch) == "pw" && w.TestIcons!.PerfectWorld);
        w.SearchBox.Text = patch.Name;
        Save("3_patches_pw");
        w.AgentPw.IsChecked = false;
        Check("and back", Tile("patch 0", patch) == "normal" && !w.TestIcons!.PerfectWorld);
        Save("4_patches");
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>--agent-window folder: the Agents tab as one uses it, with pictures of the window.</summary>
    public static int Window(string folder)
    {
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        (w.Width, w.Height) = (1600, 940);
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        void Wait(double s = 0.1) => SelfTest.Pump(() => false, s);
        void P() => SelfTest.Pump(() => true, 0.01);
        void Save(string name) { Wait(0.8); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Card Agent(string start) => w.FindCard(BrowseMode.Agents, c => c.Name.StartsWith(start))!;
        Card Skin(string key, string name) => w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.WeaponKey == key && (name == "" || s.Name == name))!;
        void Clips() => SelfTest.Pump(() => w.TestWorldClips.Count > 0 && w.TestSequence.Count > 0, 30);

        w.SetWorkspace(2);
        Clips();
        Check("the tab opens with the list of agents", w.TestMode == BrowseMode.Agents && w.TestShown.All(c => c.Payload is Game.Agent) && !w.PickHeader.IsVisible);
        Save("1_agents");
        w.Pick(Agent("Bloody Darryl"));
        SelfTest.Pump(() => w.TestPatchPlaces.Count == 3, 30);
        Check($"three places: {string.Join(", ", w.TestPatchPlaces.Select(p => p.Name))}", w.TestPatchPlaces.Count == 3);
        Check("the list of agents stays", w.TestMode == BrowseMode.Agents);
        w.TestPickPatch(0);
        Check($"patches: {w.TestShown.Count}", w.TestShown.Count == 112 && w.TestShown.All(c => c.Payload is Game.Patch) && w.PickHeader.IsVisible);
        Save("2_patches");
        w.Pick(w.FindCard(BrowseMode.Patches, c => c.Payload is Game.Patch { Id: 4550 })!);
        Check("after one patch comes the next place", w.TestMode == BrowseMode.Patches && w.TestActivePatch == 1);
        w.Pick(w.FindCard(BrowseMode.Patches, c => c.Payload is Game.Patch { Id: 5116 })!);
        w.Pick(w.FindCard(BrowseMode.Patches, c => c.Payload is Game.Patch { Id: 4598 })!);
        Check("and after the last one the agents again", w.TestMode == BrowseMode.Agents);
        Check("a T has no defuse kit", !w.AgentKit.IsVisible && !w.Stage.Kit);
        w.TestPickWeapon();
        Check("their weapon is picked from the items, without gloves", w.TestMode == BrowseMode.Skins && w.TestShown.All(c => c.Skin is { IsGloves: false }) && w.PickHeader.IsVisible);
        w.Pick(Skin("ak47", "Redline"));
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        Check("back to the agents with the weapon in the editor", w.TestMode == BrowseMode.Agents && w.Editor.IsVisible && w.DetailName.Text!.Contains("Redline"));
        var sticker = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!;
        w.TestSetSticker(1, sticker);
        w.TestSetSticker(2, sticker);
        Save("3_weapon");
        w.Set3D(true);
        Clips();
        Check($"the 3D view has the agent: {w.Selected3D}", w.StagePane.IsVisible);
        using var off = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
        void Stage3D(string name) { w.TestStage(off, Path.Combine(folder, name + ".view.png"), P); Save(name); }
        Stage3D("4_3d");
        Check($"it plays {w.TestSequence[0].Clip}", w.TestSequence.Count == 1 && w.TestSequence[0].Clip == "Stand" && w.Stage.Plan is { Length: > 5 });
        var own = w.TestWorldClips.Where(c => c.Other == "").ToList();
        w.TestUseClip("Run Forward");
        {
            w.SetMode(BrowseMode.Agents);
            w.Pick(Agent("Special Agent Ava"));
            Wait(0.5);
            Check("a CT has one, but not while running", w.AgentKit.IsVisible && !w.Stage.Kit);
            w.TestUseClip("Defuse");
            Wait(0.3);
            Check("while defusing the kit is there", w.Stage.Kit && w.BuildAgentRequest().Kit == "defusing");
            SelfTest.Pump(() => w.Stage.TestTools > 0, 20);
            Check($"and the multimeter with the bomb: {w.Stage.TestTools} parts", w.Stage.TestTools == 4);
            Stage3D("4b_defuse");
            Check("the wires: blue and green with the kit", w.AgentWires.IsVisible && w.Stage.Wires == Defusing.BlueGreen && w.BuildAgentRequest().Wires == -1);
            for (int i = 1; i < 4; i++)
            {
                w.AgentWires.SelectedIndex = i;
                Check($"the wires: {(w.AgentWires.SelectedItem as Avalonia.Controls.ComboBoxItem)?.Content}", w.Stage.Wires == i - 1 && w.BuildAgentRequest().Wires == i - 1);
            }
            w.AgentWires.SelectedIndex = 0;
            w.AgentKit.SelectedIndex = 2;
            Check("never", !w.Stage.Kit && w.BuildAgentRequest().Kit == "never");
            w.AgentKit.SelectedIndex = 1;
            w.TestUseClip("Run Forward");
            Wait(0.3);
            Check("always", w.Stage.Kit && w.BuildAgentRequest().Kit == "always");
            w.AgentKit.SelectedIndex = 0;
            Wait(0.3);
            Check("and back", !w.Stage.Kit);
            w.SetMode(BrowseMode.Agents);
            w.Pick(Agent("Bloody Darryl"));
            Wait(0.5);
        }
        SelfTest.Pump(() => w.Stage.Plan is { Length: < 2 }, 10);
        Check("running", w.Stage.Plan is { Length: > 0.6 and < 1 });
        w.Stage.Seek(0.25);
        Stage3D("5_run");
        // the shot: flash, casing and sound, seen from where one looks
        w.TestUseClip("Shoot");
        SelfTest.Pump(() => w.Stage.Plan is { } p && p.Cues.Any(c => c.Cue.Kind == View3D.CueKind.Shot), 10);
        w.Stage.LookFrom(0.3f, 0.05f);
        w.Stage.Seek(0.03);
        Wait(0.3);
        foreach (var t in new[] { 0.005, 0.015, 0.03, 0.05, 0.08, 0.15 })
        {
            w.Stage.Seek(t);
            w.TestStage(off, Path.Combine(folder, FormattableString.Invariant($"shot_{t:0.000}.png")), P);
            Console.WriteLine(FormattableString.Invariant($"     {t:0.000}: {w.Stage.TestStage?.Grains} grains"));
        }
        Check($"a shot sets off {w.Stage.TestStage?.Busy}", w.Stage.TestStage is { Busy: true } && w.Stage.Plan!.Cues.Any(c => c.Cue.Kind == View3D.CueKind.Shot));
        Stage3D("8_shot");
        w.TestUseClip("Reload");
        SelfTest.Pump(() => w.Stage.Plan is { Length: > 2 }, 10);
        Check($"reloading sounds: {w.Stage.Plan!.Cues.Count(c => c.Cue.Kind == View3D.CueKind.Sound)}", w.Stage.Plan!.Cues.Any(c => c.Cue.Kind == View3D.CueKind.Sound));
        w.TestUseClip("Run Forward");
        w.TestAddClip("Reload");
        w.TestAddClip("Shoot, Running");
        SelfTest.Pump(() => w.Stage.Plan?.Parts.Count == 3, 10);
        Check("three animations in a row", w.Stage.Plan?.Parts.Count == 3);
        // the list of animations
        w.TestPicker.Open(w.SeqPick, w.TestWorldClips, "Reload", true, _ => { });
        Wait(0.4);
        Check($"the list opens at the group of the clip: {w.TestPicker.TestShown}", w.TestPicker.IsOpen && w.TestPicker.TestShown == own.Count(c => c.Group == "Weapon"));
        Save("6_picker");
        w.TestPicker.TestSearch("run left");
        Check($"search: {w.TestPicker.TestShown}", w.TestPicker.TestShown == own.Count(c => c.Name.Contains("Run") && c.Name.Contains("Left")));
        w.TestPicker.TestSearch("");
        w.TestPicker.Open(w.Stage, w.TestWorldClips, "Reload", true, _ => { });
        w.TestPicker.TestSearch("shoot");
        Check($"a search goes over all groups: {w.TestPicker.TestShown}", w.TestPicker.TestShown == own.Count(c => (c.Name + " " + c.Group).Contains("shoot", StringComparison.OrdinalIgnoreCase)));
        w.TestPicker.IsOpen = false;
        // another weapon: what has the same name goes on
        w.TestSetSequence("Reload");
        w.Select(Skin("awp", "Asiimov"));
        SelfTest.Pump(() => w.TestSequence.Count > 0 && w.TestSequence[0].Path.Contains("awp"), 20);
        Check($"with the AWP it goes on with {w.TestSequence[0].Clip}", w.TestSequence[0] is { Clip: "Reload" } e1 && e1.Path.Contains("awp"));
        w.Select(Skin("knife_karambit", ""));
        SelfTest.Pump(() => w.TestSequence.Count > 0 && w.TestSequence[0].Clip == "Stand", 20);
        Check($"a knife can't be reloaded: {w.TestSequence[0].Clip}", w.TestSequence[0].Clip == "Stand");
        w.CloseItem();
        SelfTest.Pump(() => w.TestSequence[0].Path.Contains("_default_knife"), 20);
        Check("empty hands, still in the 3D view", w.StagePane.IsVisible && w.TestSequence[0].Path.Contains("_default_knife"));
        w.Pick(Agent("Lt. Commander"));
        Stage3D("7_empty");
        // the tabs don't disturb each other
        w.Select(Skin("ak47", "Redline"));
        w.TestSetSequence("Walk Left");
        w.SetWorkspace(1);
        SelfTest.Pump(() => w.TestSequence.Count > 0 && w.TestSequence[0].Path.Contains("viewmodel"), 20);
        Check($"the viewmodel has its own clips: {w.TestSequence[0].Clip}", w.TestSequence[0].Path.Contains("viewmodel") && w.VmBar.IsVisible && !w.AgentBar.IsVisible);
        w.SetWorkspace(2);
        SelfTest.Pump(() => w.TestSequence.Count > 0 && w.TestSequence[0].Clip == "Walk Left", 20);
        Check($"back in Agents: {w.TestSequence[0].Clip}", w.TestSequence[0].Clip == "Walk Left" && w.StagePane.IsVisible);
        w.SetWorkspace(0);
        Check("Items", w.TestMode == BrowseMode.Skins && !w.AgentBar.IsVisible && !w.VmBar.IsVisible && w.StagePane.IsVisible);
        w.Set3D(false);
        w.SetWorkspace(2);
        Check("Agents without the 3D view shows the agents", w.TestMode == BrowseMode.Agents);
        // undo
        Wait(0.5);
        var before = w.TestPatchIds;
        w.TestPatch(1, 4550);
        Wait(0.6);
        w.Undo();
        Wait(0.2);
        Check($"undo gives the patch back: {before}", w.TestPatchIds == before);
        w.Redo();
        Check("redo", w.TestPatchIds != before);
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>--agent-request out.json key=value..: what the window sends to Blender for an agent, and where the bones are at some moments.</summary>
    public static int Request(string[] a)
    {
        var o = a.Skip(1).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x.Length > 1 ? x[1] : "");
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        w.SetWorkspace(2);
        w.Pick(w.FindCard(BrowseMode.Agents, c => ((Game.Agent)c.Payload).Model.EndsWith("/" + o["agent"] + ".vmdl"))!);
        SelfTest.Pump(() => w.TestPatchPlaces.Count > 0, 5);
        int k = 0;
        foreach (var p in o.GetValueOrDefault("patches", "").Split(',')) { if (p.Length > 0) w.TestPatch(k, int.Parse(p)); k++; }
        if (o.TryGetValue("weapon", out var key)) { w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.WeaponKey == key && s.PaintIndex == int.Parse(o.GetValueOrDefault("paint", s.PaintIndex.ToString())))!); SelfTest.Pump(() => w.SlotCount > 0 || !w.TestTakesStickers, 30); }
        if (o.TryGetValue("sticker", out var id)) { var c = w.FindCard(BrowseMode.Stickers, x => x.Payload is Game.Sticker q && q.Id == int.Parse(id))!; w.TestSetSticker(1, c); w.TestSetSticker(2, c); }
        if (o.ContainsKey("charm")) w.TestSetCharm(w.FindCard(BrowseMode.Charms, _ => true)!);
        if (o.TryGetValue("gloves", out var gp)) { w.SetMode(BrowseMode.Gloves); w.Pick(w.FindCard(BrowseMode.Gloves, c => c.Skin!.PaintIndex == int.Parse(gp))!); }
        w.TestAgentPw = o.ContainsKey("pw");
        SelfTest.Pump(() => w.TestWorldClips.Count > 0 && w.TestWorldFor == (key ?? ""), 30);
        var clips = o.GetValueOrDefault("clip", "Stand").Split(';');
        w.TestSetSequence(clips[0]);
        foreach (var c in clips.Skip(1)) w.TestAddClip(c);
        var json = Link.BlenderLink.AgentJson(w.BuildAgentRequest());
        File.WriteAllText(a[0], new System.Text.Json.Nodes.JsonObject { ["request"] = json, ["views"] = System.Text.Json.Nodes.JsonNode.Parse(o.GetValueOrDefault("views", "[[20,5,1,0]]")), ["bones"] = o.ContainsKey("bones") ? a[0] + ".bones" : "" }.ToJsonString());
        if (!o.TryGetValue("bones", out var times)) return 0;
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        using var off = new Offscreen(64, 64);
        var scene = new SceneLoader(game, catalog, Renderer.Formats(off.Gl)).Build(new SceneRequest(key ?? "", 0, 1, 0.05f, false, false) { Viewmodel = new ViewmodelSetup(((Game.Agent)w.FindCard(BrowseMode.Agents, c => ((Game.Agent)c.Payload).Model.EndsWith("/" + o["agent"] + ".vmdl"))!.Payload).Model, "") { World = true } });
        var vm = scene.Viewmodel!;
        vm.Use(SeqPlan.Make([(w.TestSequence[0], vm.Load(w.TestSequence[0].Path))], 30));
        var lines = new List<string>();
        foreach (var t in times.Split(',').Select(F))
        {
            vm.Time = t;
            var v = new FrameView();
            vm.Pose(ref v);
            lines.AddRange(vm.TestBones.Select((b, i) => FormattableString.Invariant($"x|{t}|{b}|{v.Bones![i].M41:0.0000}|{v.Bones[i].M42:0.0000}|{v.Bones[i].M43:0.0000}")));
        }
        File.WriteAllLines(a[0] + ".bones", lines);
        return 0;
    }

    /// <summary>--agent-view out key=value..: the window's 3D view with everything that moves. views=yaw:pitch:zoom:up:t;..</summary>
    public static int View(string[] a)
    {
        var o = a.Skip(1).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x.Length > 1 ? x[1] : "");
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        w.SetWorkspace(2);
        w.Pick(w.FindCard(BrowseMode.Agents, c => ((Game.Agent)c.Payload).Model.EndsWith("/" + o["agent"] + ".vmdl"))!);
        var key = o.GetValueOrDefault("weapon", "");
        if (key != "") w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.WeaponKey == key && s.PaintIndex == int.Parse(o.GetValueOrDefault("paint", s.PaintIndex.ToString())))!);
        SelfTest.Pump(() => w.TestWorldFor == key, 30);
        w.Set3D(true);
        w.TestSetSequence(o.GetValueOrDefault("clip", "Stand"));
        var size = o.GetValueOrDefault("size", "500x350").Split('x').Select(int.Parse).ToArray();
        using var off = new Offscreen(size[0], size[1]);
        void P() => SelfTest.Pump(() => true, 0.01);
        SelfTest.Pump(() => w.Stage.Plan != null && w.Stage.Time > 0, 20);
        w.TestStage(off, a[0] + "_x.png", P);
        int k = 0;
        foreach (var v in o["views"].Split(';').Select(x => x.Split(':').Select(F).ToArray()))
        {
            w.Stage.TestLook(v[0] * MathF.PI / 180, v[1] * MathF.PI / 180, v[2], v[3]);
            w.Stage.Seek(0);
            w.TestStage(off, a[0] + "_x.png", P);
            // played up to there: the liquid and the fire go on from picture to picture
            w.Stage.Play(true);
            SelfTest.Pump(() => { w.TestStage(off, a[0] + "_x.png", () => { }); return w.Stage.Time >= v[4]; }, 12);
            w.Stage.Play(false);
            if (o.ContainsKey("seek")) w.Stage.Seek(v[4]);
            w.TestStage(off, $"{a[0]}_{k++}.png", P);
        }
        File.Delete(a[0] + "_x.png");
        return 0;
    }

    /// <summary>--agent-link: sends agents to a Blender on the test port, as the button does.</summary>
    public static int LinkTest()
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0;
        w.SetWorkspace(2);
        foreach (var (who, key, clips) in new[] { ("Bloody Darryl", "ak47", new[] { "Shoot, Running", "Reload" }), ("Lt. Commander", "", new[] { "Stand" }), ("Cmdr. Mae", "c4", new[] { "Plant" }) })
        {
            w.Pick(w.FindCard(BrowseMode.Agents, c => c.Name.StartsWith(who))!);
            SelfTest.Pump(() => w.TestPatchPlaces.Count == 3, 20);
            w.TestPatch(0, 4550);
            if (key == "") w.CloseItem(); else w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin!.WeaponKey == key)!);
            SelfTest.Pump(() => w.TestWorldFor == key, 20);
            w.TestSetSequence(clips[0]);
            foreach (var c in clips.Skip(1)) w.TestAddClip(c);
            var r = w.BuildAgentRequest();
            var send = Task.Run(() => SelfTest.TestLink().ImportAgent(r));
            SelfTest.Pump(() => send.IsCompleted, 120);
            var ok = send.IsCompletedSuccessfully && send.Result.StartsWith("Imported ") && (clips.Length == 1 || send.Result.Contains("2 animations in a row"));
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {who}: {(send.IsCompletedSuccessfully ? send.Result : send.Exception?.InnerException?.Message)}");
        }
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    /// <summary>--agent-grip out.txt [weapon,weapon]: where the weapon and its loose parts are in the hands, in every clip.</summary>
    public static int Grip(string[] a)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var loader = new SceneLoader(game, catalog, _ => true, _ => true);
        var only = a.Length > 1 ? a[1].Split(',') : null;
        var o = new System.Collections.Concurrent.ConcurrentBag<string>();
        var agent = catalog.Agents.First(x => x.Model.EndsWith("/ctm_st6_varianti.vmdl")).Model;
        foreach (var w in catalog.Weapons.Where(w => w.Category != "Gloves" && WeaponModels.IsHeld(w.Key)).Select(w => w.Key).Where(k => only == null || only.Contains(k)))
        {
            var clips = loader.World.Find(w).Where(c => c.Other == "").ToList();
            Parallel.ForEach(clips.Chunk(60), new ParallelOptions { MaxDegreeOfParallelism = 6 }, some =>
            {
                Viewmodel vm;
                DrawData gun;
                lock (loader)
                {
                    var scene = loader.Build(new SceneRequest(w, 0, 1, 0.05f, SceneLoader.UsesLegacy(catalog, w, 0, "DEFAULT"), false) { Viewmodel = new ViewmodelSetup(agent, "") { World = true } });
                    (vm, gun) = (scene.Viewmodel!, scene.Draws.First(d => d.Group == DrawGroup.Weapon));
                }
                // the middle of what hangs on each bone of the weapon, at rest
                var n = gun.Mesh.BoneNames.Length;
                var mid = new Vector3[n];
                var count = new int[n];
                foreach (var v in gun.Mesh.Vertices) { int b = (int)(v.Bones & 255); if (b < n) { mid[b] += v.Pos; count[b]++; } }
                for (int b = 0; b < n; b++) if (count[b] > 0) mid[b] /= count[b];
                int hr = vm.TestBones.ToList().IndexOf("hand_R"), hl = vm.TestBones.ToList().IndexOf("hand_L");
                foreach (var c in some)
                {
                    var d = vm.Load(c.Path);
                    vm.Use(SeqPlan.Make([(new SeqEntry(c.Name, c.Path), d)], 30));
                    foreach (var part in new[] { 0f, 0.5f, 0.95f })
                    {
                        vm.Time = d.Duration * part;
                        var f = new FrameView();
                        vm.Pose(ref f);
                        var B = f.Bones!;
                        for (int b = 0; b < n; b++)
                        {
                            if (count[b] < 8 || gun.PoseBones[b] < 0) continue;
                            var m = gun.InverseBind[b] * B[gun.PoseBones[b]];
                            var at = Vector3.Transform(mid[b], m);
                            float size = new Vector3(m.M11, m.M12, m.M13).Length();
                            Matrix4x4.Invert(B[hr], out var ir);
                            var q = Vector3.Transform(at, ir);
                            o.Add(FormattableString.Invariant($"{w}|{c.Group}|{c.Name}|{part}|{gun.Mesh.BoneNames[b]}|{count[b]}|{size:0.00}|{q.X:0.00}|{q.Y:0.00}|{q.Z:0.00}|{(at - B[hr].Translation).Length():0.0}|{(at - B[hl].Translation).Length():0.0}|{(d.Weapon.Length > 0 ? 1 : 0)}"));
                        }
                    }
                }
            });
        }
        File.WriteAllLines(a[0], o);
        Console.WriteLine($"{o.Count} lines");
        return 0;
    }

    /// <summary>--agent-snap [weapons]: the marker bones for the hands on the weapon against the hands themselves.</summary>
    public static int Snap(string[] a)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var loader = new SceneLoader(game, catalog, _ => true, _ => true);
        var agent = catalog.Agents.First(x => x.Model.EndsWith("/ctm_st6_varianti.vmdl")).Model;
        var names = a.Length > 1 ? a[1].Split(';') : ["Stand Still", "Crouch Still", "Run Forward", "Walk Left", "Jump Forward", "Ladder Facing, Fast", "Reload", "Draw", "Hit Chest", "Flashed", "Defuse", "Death Chest A", "CT Pose 1", "Pull Pin", "Plant"];
        foreach (var w in (a.Length > 0 ? a[0] : "ak47,m249,elite,deagle,knife_karambit,c4,molotov,healthshot,hegrenade").Split(','))
        {
            var clips = loader.World.Find(w);
            var scene = loader.Build(new SceneRequest(w, 0, 1, 0.05f, SceneLoader.UsesLegacy(catalog, w, 0, "DEFAULT"), false) { Viewmodel = new ViewmodelSetup(agent, "") { World = true } });
            var vm = scene.Viewmodel!;
            var sk = new ClipSkeleton(game, "animation/skeletons/characters/worldmodel.vnmskel");
            if (w == "ak47") Console.WriteLine(string.Join(" ", new[] { "wpnPivot", "wpn", "wpnHand_L", "wpnHand_R", "attachHand_L", "attachHand_R", "wpnAimIntent", "attachWorld" }.Select(b => $"{b}<{sk.Bones[Math.Max(0, sk.Parents[Array.IndexOf(sk.Bones, b)])]}")));
            foreach (var n in names)
            {
                if (clips.FirstOrDefault(c => c.Name == n) is not { } c) continue;
                var d = vm.Load(c.Path);
                var fr = d.Arms[d.Frames / 2];
                var ms = new Matrix4x4[sk.Bones.Length];
                for (int q = 0; q < ms.Length; q++)
                {
                    var l = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(fr[q].Angle));
                    l.Translation = fr[q].Position;
                    ms[q] = sk.Parents[q] >= 0 ? l * ms[sk.Parents[q]] : l;
                }
                Matrix4x4 M(string b) => ms[Array.IndexOf(sk.Bones, b)];
                string Off(string x, string y)
                {
                    Matrix4x4 p = M(x), q = M(y);
                    var r = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(p)) * Quaternion.Inverse(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(q)));
                    return FormattableString.Invariant($"{(p.Translation - q.Translation).Length():0.00}in {2 * MathF.Acos(MathF.Min(1, MathF.Abs(r.W))) * 57.3f:0}\u00b0");
                }
                Console.WriteLine($"{w,-15} {n,-20} R: marker-attach {Off("wpnHand_R", "attachHand_R"),-14} marker-hand {Off("wpnHand_R", "hand_R"),-14} L: marker-attach {Off("wpnHand_L", "attachHand_L"),-14} marker-hand {Off("wpnHand_L", "hand_L"),-14} sec {d.Weapon.Length > 0}");
            }
        }
        return 0;
    }

    /// <summary>--agent-idle-weapon: clips whose weapon bone never leaves its default place in the hand: the game has no weapon there.</summary>
    public static int NoWeapon()
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var sk = new ClipSkeleton(game, "animation/skeletons/characters/worldmodel.vnmskel");
        int R = Array.IndexOf(sk.Bones, "wpnHand_R");
        var by = new SortedDictionary<string, List<string>>();
        foreach (var c in new WorldClips(game, catalog, new ClipFinder(game)).Find("ak47").Where(c => c.Other == "" && !c.Path.Contains('|')))
        {
            var d = ClipData.Load(game, c.Path, sk, new ClipSkeleton(), "");
            // how far the marker is from where the skeleton has it, and how much it moves
            var rest = sk.RestLocal[R].Translation;
            var at = d.Arms.Select(f => f[R].Position).ToList();
            var move = at.Max(p => (p - at[0]).Length());
            var key = $"{c.Group}: marker {(at[0] - rest).Length():0.0} in from its rest, moves {(move < 0.05 ? "never" : "yes")}";
            if (!by.TryGetValue(key, out var l)) by[key] = l = new();
            l.Add(c.Name);
        }
        foreach (var (k, l) in by) Console.WriteLine($"{k}: {l.Count}  {string.Join(", ", l.Take(5))}");
        return 0;
    }

    public static int Shot(string[] a)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var o = a.Skip(1).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x.Length > 1 ? x[1] : "");
        var size = o.GetValueOrDefault("size", "600x800").Split('x').Select(int.Parse).ToArray();
        using var off = new Offscreen(size[0], size[1]);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        if (o.ContainsKey("look")) r.SetLook(LookData.Read(game, GameLook.Find(null)));
        var loader = new SceneLoader(game, catalog, Renderer.Formats(off.Gl));
        var part = o.GetValueOrDefault("part", "0/1").Split('/').Select(int.Parse).ToArray();
        foreach (var name in o["agent"] == "all" ? catalog.Agents.Select(x => x.Model.Split('/')[^1][..^5]).Where((_, k) => k % part[1] == part[0]).ToArray() : o["agent"].Split(','))
        {
            var agent = catalog.Agents.First(x => x.Model.EndsWith("/" + name + ".vmdl"));
            var weapon = o.GetValueOrDefault("weapon", "");
            var patches = o.GetValueOrDefault("patches", "").Split(',').Concat(["", "", ""]).Take(3).Select(p => p.Length > 0 ? $"patches/{p}.vmat" : "").ToArray();
            var sew = string.Join(',', patches);
            var sw = Stopwatch.StartNew();
            var g = o.GetValueOrDefault("gloves", "0:0:0:0").Split(':');
            int paint = int.Parse(o.GetValueOrDefault("paint", "0"));
            var scene = loader.Build(new SceneRequest(weapon, paint, 1, 0.05f, weapon.Length > 0 && SceneLoader.UsesLegacy(catalog, weapon, paint, "DEFAULT"), o.ContainsKey("pw"))
            {
                Viewmodel = new ViewmodelSetup(agent.Model, "") { World = true, Patches = sew, Defuses = o.GetValueOrDefault("clip", "").Contains("Defuse"), AgentPerfectWorld = o.ContainsKey("pw"), GloveDef = int.Parse(g[0]), GlovePaint = int.Parse(g[1]), GloveSeed = int.Parse(g[2]), GloveWear = F(g[3]) },
            });
            var vm = scene.Viewmodel!;
            if (o.TryGetValue("clip", out var clip) && clip.Length > 0) { var named = new WorldClips(game, catalog, new ClipFinder(game)).Find(weapon); vm.Use(SeqPlan.Make(clip.Split(';').Select(c => named.FirstOrDefault(x => x.Name == c)?.Path ?? c).Select(c => (new SeqEntry("", c), vm.Load(c))), 30)); }
            Console.WriteLine($"{agent.Name} ({name}): {sw.ElapsedMilliseconds} ms, {scene.Draws.Sum(d => d.Mesh.Indices.Length) / 3} triangles, {scene.Textures.Count} textures, {scene.Min:0} to {scene.Max:0}, places {string.Join(", ", scene.Draws.SelectMany(d => d.Materials).SelectMany(m => m.Patches.Select(p => $"{p.Slot}{(p.Picture.Length > 0 ? "*" : "")}")))}, clip {vm.Plan?.Length:0.00} s");
            r.SetScene(scene);
            foreach (var t in o.GetValueOrDefault("t", "0").Split(','))
            {
                vm.Time = F(t);
                int k = 0;
                foreach (var w in o.GetValueOrDefault("view", "0:0:1:0").Split(','))
                {
                    var q = w.Split(':').Select(F).Concat([1f, 0f]).ToArray();
                    float yaw = q[0] * MathF.PI / 180, pitch = q[1] * MathF.PI / 180, fov = 24 * MathF.PI / 180;
                    var mid = new Vector3(0, 0, 36 + q[3]);
                    var dir = new Vector3(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch));
                    var eye = mid + dir * (42 / MathF.Tan(fov / 2) / q[2]);
                    var v = new FrameView { Kit = o.ContainsKey("kit"), Wires = o.TryGetValue("wires", out var colours) ? int.Parse(colours) : o.ContainsKey("kit") ? 1 : 0, Model = Matrix4x4.Identity, Stickers = [], Outlines = [], Eye = eye, View = Matrix4x4.CreateLookAt(eye, mid, Vector3.UnitZ), Projection = Cam.Perspective(fov, off.Width / (float)off.Height, 1, 1000), WorldScale = 1 };
                    vm.Pose(ref v);
                    int there = 0;
                    for (int i = 0; i < 3000; i++)
                    {
                        r.Render(off.Fbo, off.Width, off.Height, v);
                        off.Gl.Finish();
                        if (r.Current == scene && r.Settled && !r.Compiling && ++there > 3) break;
                        Thread.Sleep(2);
                    }
                    off.Save(Path.Combine(a[0], $"{name}{o.GetValueOrDefault("tag", "")}_{t}_{k++}.png"));
                }
            }
        }
        return 0;
    }
}
