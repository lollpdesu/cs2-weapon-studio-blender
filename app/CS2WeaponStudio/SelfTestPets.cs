using System.Numerics;
using Avalonia;
using Avalonia.Headless;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// The chickens: every clip of every kind, the sounds in them, their feet on the floor, and the window with them.
static class SelfTestPets
{
    static int _bad, _checks;
    static void Check(string what, bool ok, string more = "") { _checks++; if (!ok) { _bad++; Console.WriteLine($"FAIL {what} {more}"); } }

    /// --pet-clips : reads and plays everything there is, without a window
    public static int Clips()
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var pets = catalog.Skins.Where(s => s.IsPet).ToList();
        Console.WriteLine($"{pets.Count} pets: " + string.Join(", ", catalog.Shelves.Where(s => s.Set == "chickens").Select(s => $"{s.Name} {pets.Count(p => p.Shelf == s.Key)}")));
        Check("the four groups of Misc", catalog.Shelves.Where(s => s.Category == "Misc").All(s => Catalog.Sets.Any(x => x.Key == s.Set)) && Catalog.Sets.All(x => catalog.Shelves.Any(s => s.Set == x.Key)));
        Check("numbers of their own", catalog.Skins.GroupBy(s => (s.DefIndex, s.PaintIndex)).All(g => g.Count() == 1), string.Join(", ", catalog.Skins.GroupBy(s => (s.DefIndex, s.PaintIndex)).Where(g => g.Count() > 1).Take(5).Select(g => g.Key.ToString())));
        var loader = new SceneLoader(game, catalog, _ => true);
        var sounds = new WeaponSounds(game);
        var heard = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        var used = new System.Collections.Concurrent.ConcurrentBag<string>();
        var kinds = pets.Where(p => Pets.Moves(p.WeaponKey)).GroupBy(p => Pets.BreedOf(p.WeaponKey)).Select(g => g.First()).ToList();
        var jobs = kinds.SelectMany(p => (Pets.Grows(p.WeaponKey) ? new[] { Pets.Pullet, Pets.Hen } : [Pets.StageOf(p.WeaponKey, false)]).Select(a => (Pet: p, Age: a))).ToList();
        var agent = catalog.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model;
        var told = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, job =>
        {
            var (p, age) = job;
            var who = $"{p.WeaponKey} age {age}";
            foreach (var way in new[] { "alone", "hands", "agent" })
            {
                var clips = way == "alone" ? PetClips.Alone(game, p.WeaponKey, age) : Pets.IsHeld(p.WeaponKey) ? PetClips.Held(game, p.WeaponKey, age, way == "agent") : [];
                told.Add($"{who} {way}: {clips.Count}");
                lock (jobs) Check($"{who} {way}: clips", clips.Count > 0 || way == "agent" && Pets.BreedOf(p.WeaponKey) is "egg" or "hatch" || way == "hands" && Pets.BreedOf(p.WeaponKey) == "hatch");
                lock (jobs) Check($"{who} {way}: every name once", clips.GroupBy(c => c.Name).All(g => g.Count() == 1), string.Join(", ", clips.GroupBy(c => c.Name).Where(g => g.Count() > 1).Select(g => g.Key)));
                if (clips.Count == 0) continue;
                var setup = way == "alone" ? new ViewmodelSetup("", clips[0].Path) { World = true } : new ViewmodelSetup(agent, clips[0].Path) { World = way == "agent" };
                foreach (var seed in new[] { 3, 661 })
                {
                    var vm = loader.Build(new SceneRequest(p.WeaponKey, 0, seed, 0, false, false) { Age = age, Viewmodel = setup }).Viewmodel!;
                    foreach (var c in seed == 3 ? clips : clips.Where(c => c.Group is "Standing" or "Hands"))
                    {
                        try
                        {
                            used.Add(c.Path.Split('|')[0]);
                            var data = vm.Load(c.Path);
                            vm.Use(SeqPlan.Make([(new SeqEntry(c.Name, c.Path), data)], 30));
                            foreach (var cue in data.Cues) heard.TryAdd(cue.Name, true);
                            float worst = 0;
                            for (int k = 0; k <= 12; k++)
                            {
                                vm.Time = data.Duration * k / 12;
                                var v = new FrameView();
                                vm.Pose(ref v);
                                foreach (var m in v.Bones!) if (!float.IsFinite(m.M11 + m.M22 + m.M33 + m.M41 + m.M42 + m.M43)) throw new InvalidDataException("a bone has no place");
                                worst = MathF.Max(worst, vm.TestFeet());
                            }
                            // standing, and in the hands: the feet are where the clip has them
                            if (c.Group == "Standing" && worst > 0.02f) lock (jobs) Check($"{who} {c.Name}, look {seed}: its feet stay", false, $"{worst:0.000} in away");
                        }
                        catch (Exception e) { lock (jobs) Check($"{who} {way} {c.Name}", false, e.Message); }
                    }
                }
            }
        });
        foreach (var t in told.Order()) Console.WriteLine("  " + t);
        var all = new[] { "world", "ui" }.SelectMany(f => game.Names("vnmclip_c", "animation/anims/chicken/" + f).Select(n => $"animation/anims/chicken/{f}/{n}.vnmclip")).Concat(game.Names("vnmclip_c", "animation/anims/egg").Select(n => $"animation/anims/egg/{n}.vnmclip"));
        Console.WriteLine("not used: " + string.Join(", ", all.Except(used).Select(p => Path.GetFileName(p))));
        foreach (var n in heard.Keys) Check($"the sound {n}", sounds.All(n).SelectMany(e => e.Files).Any() && sounds.All(n).SelectMany(e => e.Files).All(f => sounds.File(f) is { Data.Length: > 0 }));
        Console.WriteLine($"{heard.Count} sounds");
        Console.WriteLine($"{_checks} checks, {_bad} problems");
        return _bad;
    }

    static bool IsHat(string material) => material.Contains("/silly_hats/") || material.Contains("/w_eq_armor/helmet");

    /// --pet-dump file : where every bone is at some moments, and the clips of each kind, for a comparison with the add-on
    public static int Dump(string file)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var loader = new SceneLoader(game, catalog, _ => true);
        var agent = catalog.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model;
        var lists = new Dictionary<string, List<string[]>>();
        foreach (var p in Pets.Read(game, []).GroupBy(p => p.Breed).Select(g => g.First()))
            foreach (var age in Pets.Grows(p.Key) ? new[] { 2, 3 } : [Pets.StageOf(p.Key, false)])
            {
                if (Pets.Moves(p.Key)) lists[$"{p.Key} {age} alone"] = PetClips.Alone(game, p.Key, age).Select(c => new[] { c.Group, c.Name, c.Path }).ToList();
                if (!Pets.IsHeld(p.Key)) continue;
                lists[$"{p.Key} {age} hands"] = PetClips.Held(game, p.Key, age, false).Select(c => new[] { c.Group, c.Name, c.Path }).ToList();
                lists[$"{p.Key} {age} agent"] = PetClips.Held(game, p.Key, age, true).Select(c => new[] { c.Group, c.Name, c.Path }).ToList();
            }
        var cases = new List<object>();
        void Case(string key, int age, int look, string way, string name, int hat = 0)
        {
            var c = (way == "alone" ? PetClips.Alone(game, key, age) : PetClips.Held(game, key, age, way == "agent")).First(c => c.Name == name);
            var setup = way == "alone" ? new ViewmodelSetup("", c.Path) { World = true } : new ViewmodelSetup(agent, c.Path) { World = way == "agent" };
            var scene = loader.Build(new SceneRequest(key, 0, look, 0, false, false) { Age = age, Viewmodel = setup, Hat = hat });
            var vm = scene.Viewmodel!;
            var data = vm.Load(c.Path);
            // the middle of the hat's triangles, and its corner farthest from there
            float[] HatNow()
            {
                if (hat == 0) return [];
                var d = scene.Draws.First(d => d.Mesh.Parts.Any(p => IsHat(p.Material)));
                var m = vm.Moved(d, "head");
                var at = d.Mesh.Parts.Where(p => IsHat(p.Material)).SelectMany(p => Enumerable.Range(p.Start, p.Count)).Select(i => System.Numerics.Vector3.Transform(d.Mesh.Vertices[d.Mesh.Indices[i]].Pos, m)).ToList();
                var mid = at.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b) / at.Count;
                var far = at.MaxBy(p => System.Numerics.Vector3.DistanceSquared(p, mid));
                return [mid.X, mid.Y, mid.Z, far.X, far.Y, far.Z];
            }
            foreach (var part in new[] { 0.0, 0.37, 0.8 })
            {
                int frame = (int)Math.Round(part * (data.Frames - 1));
                vm.Time = data.Duration * frame / Math.Max(1, data.Frames - 1);
                var v = new FrameView();
                vm.Pose(ref v);
                cases.Add(new { hat = hat > 0 ? Pets.Hats[hat - 1].Key : "", worn = HatNow(), key, age, look, way, clip = name, path = c.Path, frame, frames = data.Frames, seconds = data.Duration, cues = data.Cues.Count, bones = vm.TestBones.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => new[] { v.Bones![x.i].M41, v.Bones[x.i].M42, v.Bones[x.i].M43, v.Bones[x.i].M11, v.Bones[x.i].M12, v.Bones[x.i].M13 }) });
            }
        }
        Case("pet:catalana:4", 3, 661, "alone", "Idle 1", 10); Case("pet:catalana:4", 2, 12, "alone", "Walk", 4); Case("pet:silkie:9", 3, 303, "alone", "Fly a Loop", 9); Case("pet:polish:1", 2, 1000, "alone", "Idle 4", 5);
        Case("pet:chick:0", 1, 5, "alone", "Run", 2); Case("pet:egg:0", 0, 5, "alone", "Reaction 3"); Case("pet:hatch:0", 1, 5, "alone", "Hatch 1"); Case("pet:hatch:0", 1, 5, "alone", "Hatch 2, after");
        Case("pet:map:1", 3, 40, "hands", "Inspect 2", 1); Case("pet:map:1", 2, 40, "hands", "Inspect 1", 7); Case("pet:chick:0", 1, 40, "hands", "Draw", 3); Case("pet:egg:0", 0, 40, "hands", "Inspect 1");
        Case("pet:polish:9", 2, 103, "agent", "Take the Knee", 6); Case("pet:chick:0", 1, 40, "agent", "Finger", 8);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new { lists, cases, pets = Pets.Read(game, []).ToDictionary(p => p.Id.ToString(), p => new[] { p.Key, p.Name, p.Label, Pets.OwnLook(p.Key).ToString() }) }));
        return 0;
    }

    /// --pet-room : how often a hat goes out of the picture on top or below while a bird stands, walks or does a trick, against the bird without one
    public static int Room()
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        foreach (var (key, age) in new[] { ("pet:map:3", 3), ("pet:map:3", 2), ("pet:silkie:9", 3), ("pet:silkie:9", 2), ("pet:polish:9", 3), ("pet:polish:9", 2), ("pet:chick:0", 1) })
        {
            var said = new string[Pets.Hats.Length + 1];
            var clips = PetClips.Alone(game, key, age).Where(c => c.Group is "Standing" or "Moving" or "Tricks" or "Feeding").ToList();
            Parallel.For(0, said.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, hat =>
            {
                var loader = new SceneLoader(game, catalog, _ => true, _ => true);
                int cut = 0, under = 0, all = 0;
                float fill = 0, deep = 0;
                foreach (var look in new[] { 5, 400, 900 })
                {
                    var scene = loader.Build(new SceneRequest(key, 0, look, 0, false, false) { Age = age, Hat = hat, Viewmodel = new ViewmodelSetup("", clips[0].Path) { World = true } });
                    var (vm, d) = (scene.Viewmodel!, scene.Draws[0]);
                    var (top, bottom) = WeaponView.TestRoom(scene);
                    // the corners that can be the highest: every fourth is enough
                    var points = d.Mesh.Vertices.Where((_, i) => i % 4 == 0).ToArray();
                    foreach (var c in clips)
                    {
                        var data = vm.Load(c.Path);
                        vm.Use(SeqPlan.Make([(new SeqEntry("", c.Path), data)], 30));
                        for (int k = 0; k < 6; k++)
                        {
                            vm.Time = data.Duration * k / 6;
                            var v = new FrameView();
                            vm.Pose(ref v);
                            var m = d.PoseBones.Select((b, i) => b >= 0 ? d.InverseBind[i] * v.Bones![b] : System.Numerics.Matrix4x4.Identity).ToArray();
                            var at = points.Select(p => System.Numerics.Vector3.Transform(p.Pos, m[p.Bones & 255]).Z).ToArray();
                            float high = at.Max(), low = at.Min();
                            if (low < bottom) under++;
                            deep = MathF.Max(deep, (bottom - low) / (top - bottom));
                            all++;
                            if (high > top) cut++;
                            fill += (high - bottom) / (top - bottom);
                        }
                    }
                }
                said[hat] = $"{(hat == 0 ? "none" : Pets.Hats[hat - 1].Key)} {100f * cut / all:0.0}% / {100f * under / all:0.0}% by {deep:0.00}";
            });
            Console.WriteLine($"{key} {age}: {string.Join(", ", said)}");
        }
        return 0;
    }

    /// --pet-looks : for each of them the number (0 to 1000) with which it looks most like its picture was painted, and is built most evenly
    public static int Looks()
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var o = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        var info = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(Pets.Read(game, []).Where(p => Pets.Varies(p.Key)), p =>
        {
            var model = GameModel.Load(game, p.Model);
            var path = model.Looks.FirstOrDefault(l => l.Name == $"{p.Look}").Materials?[0] ?? model.Mesh().Parts[0].Material;
            var file = Params.Read(game, path, false)!;
            int stage = Pets.StageOf(p.Key, false);
            var rolled = new List<(float Hue, float FaceHue, float Full, float Contrast, float Bright, float Odd)>();
            for (int seed = 0; seed <= 1000; seed++)
            {
                var shape = new PetShape(game, model, stage, seed);
                var m = new Params(file);
                m.Derive(shape.Attributes);
                static float Hue(float h) { h = MathF.Abs(h) % 360; return MathF.Min(h, 360 - h) / 30; }
                rolled.Add((Hue(m.F("g_fHueShift")), Hue(m.F("g_fDetailHueShift")), m.F("g_fSaturation", 1), m.F("g_fContrast", 1), m.F("g_fBrightness", 1), shape.Unusual));
            }
            // black, white and grey ones get there because the game takes the colour out of what is painted; the others are closest to their name as painted
            bool white = p.Label.StartsWith("White"), plain = white || p.Label.StartsWith("Black") || p.Label.StartsWith("Grey");
            var (low, high) = (rolled.Min(x => x.Full), rolled.Max(x => x.Full));
            float full = plain ? MathF.Min(0.5f, low + 0.15f * (high - low)) : 1;
            if (low > full) full = low;
            var (best, least) = (0, float.MaxValue);
            foreach (var (seed, x) in rolled.Index())
            {
                float off = (plain && x.Full < 0.3f ? 0.2f : 1) * x.Hue + 0.4f * x.FaceHue + 3 * MathF.Abs(x.Full - full) + 3 * MathF.Abs(x.Bright - 1) + 2 * MathF.Abs(x.Contrast - 1) + 1.2f * x.Odd;
                if (off < least) (best, least) = (seed, off);
            }
            o[p.Key] = $"[\"{p.Key[4..]}\"] = {best}";
            info.Add($"{p.Key} {best} ({least:0.00})");
        });
        Console.WriteLine(string.Join(", ", o.OrderBy(x => x.Key.Split(':')[1], StringComparer.Ordinal).ThenBy(x => Pets.LookOf(x.Key)).Select(x => x.Value)));
        Console.WriteLine(string.Join("; ", info.Order()));
        return 0;
    }

    /// --pet-test folder [blender] : folder is for the pictures. blender: only sends some to the Blender on the test port
    public static int Run(string folder, bool blender)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("CS2WS_DATA is needed"); return 1; }
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        void Wait(double s = 0.3) => SelfTest.Pump(() => false, s);
        void Shot(string name) { Wait(1.2); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Card Skin(string key) => w.FindCard(BrowseMode.Skins, c => c.Skin!.WeaponKey == key && c.Skin.PaintIndex == 0)!;
        void Settle() { SelfTest.Pump(() => !w.TestReading, 20); Wait(0.5); }
        void Pick(Card c) { w.Pick(c); Settle(); }
        using var view = new Offscreen(900, 420);
        void View(string name) => w.TestStage(view, Path.Combine(folder, name + ".view.png"), () => SelfTest.Pump(() => true, 0.01));

        if (blender)
        {
            void Do(Task t) => SelfTest.Pump(() => t.IsCompleted, 60);
            void Sent(string what, string name) { Do(w.TestSend()); Check($"{what}: {w.StatusText.Text}", !w.StatusText.Text!.Contains("failed") && w.StatusText.Text.Contains(name)); }
            Do(w.WaitLinked());
            Pick(Skin("pet:silkie:9"));
            Sent("from the list alone", "Silkie");
            w.TestAge = 1;
            w.TestHat = 7;
            w.Set3D(true);
            Settle();
            w.TestUseClip(w.TestWorldClips.First(c => c.Name == "Walk"));
            Settle();
            Sent("a young one that walks", "Silkie");
            foreach (var (key, name) in new[] { ("pet:hatch:0", "Hatch"), ("pet:egg:0", "Egg"), ("pet:feed:1", "Feed"), ("pet:map:1", "Chicken") }) { Pick(Skin(key)); Sent(key, name); }
            Pick(Skin("pet:chick:0"));
            w.SetWorkspace(1);
            Settle();
            Sent("the chick in first person", "first person");
            w.SetWorkspace(0);
            Settle();
            Pick(Skin("pet:polish:9"));
            w.SetWorkspace(2);
            Settle();
            Sent("in an agent's hands", "Imported");
            Console.WriteLine($"{_checks} checks, {_bad} problems");
            return _bad;
        }
        w.TestFilter("Misc", "");
        Wait();
        var sets = w.TestRows.Where(r => r.Sub).Select(r => r.Text).ToList();
        Check("Misc opens four groups", sets.SequenceEqual(Catalog.Sets.Select(s => s.Name)), string.Join(", ", sets));
        Shot("misc");
        w.TestFilter("Misc", "set:chickens");
        Wait();
        var rows = w.TestRows.Where(r => r.Inner).Select(r => $"{r.Text} {r.Count}").ToList();
        Check("the breeds", rows.SequenceEqual(["Map Chickens 3", "Catalana 10", "Silkie 9", "Polish 12", "Eggs and Chicks 6"]), string.Join(", ", rows));
        Check("all of them are listed", w.Shown.Count == 40, $"{w.Shown.Count}");
        Shot("chickens");
        w.TestFilter("Misc", "chickens/young");
        Wait();
        Check("eggs and chicks", w.Shown.Count == 6, string.Join(", ", w.Shown.Select(c => c.Name)));
        Shot("young");
        w.TestFilter("Misc", "set:tournaments");
        Wait();
        Shot("tournaments");
        w.TestFilter("Misc", "majorcoins/" + (w.FindCard(BrowseMode.Skins, c => c.Skin!.Shelf == "majorcoins")!.Part.Split('/')[1]));
        Wait();
        Check("four levels", w.TestRows.Any(r => r.Deep && r.Inner && r.On), string.Join(", ", w.TestRows.Where(r => r.On).Select(r => r.Text)));
        Shot("events");
        foreach (var (text, key) in new[] { ("silkie purple", "pet:silkie:8"), ("chick", "pet:chick:0"), ("baby chicken", "pet:chick:0"), ("chicken egg", "pet:egg:0"), ("hatch", "pet:hatch:0") })
        {
            w.TestFilter("All", "");
            w.TestSearch(text);
            Check($"\"{text}\" finds it", w.Shown.Any(c => c.Skin?.WeaponKey == key));
        }
        w.TestSearch("");

        Pick(Skin("pet:catalana:4"));
        Check("it starts with its own look", w.BuildRequest().Seed == 712, $"{w.BuildRequest().Seed}");
        Check("its rows", w.AgeRow.IsVisible && w.PatternRow.IsVisible && w.PatternLabel.Text == "Look" && !w.WearSection.IsVisible && !w.ArmatureRow.IsVisible && !w.ModelRow.IsVisible && !w.StatTrakRow.IsVisible);
        Check("no clips in the list yet", !w.StagePane.IsVisible);
        Shot("editor");
        w.Set3D(true);
        Settle();
        View("hen");
        Check("it plays by itself", w.TestPlays && w.ClipBar.IsVisible && w.SeqPick.IsVisible && !w.SeqClip.IsVisible && !w.FreeCamera.IsVisible && !w.EffectsToggle.IsVisible && w.Stage.Plan is { Length: > 0 }, $"{w.Stage.Plan?.Length} {w.TestSequence.Count}");
        Shot("hen");
        w.TestAge = 1;
        Settle();
        var r0 = w.BuildRequest();
        Check("a young one", r0.Pet is { Stage: Pets.Pullet, Sequence.Count: 1, Arranged: false } && r0.Pet.Json()["sequence"]![0]!["path"]!.GetValue<string>().Contains(".vnmclip") && w.SendSummary.Text!.StartsWith("young"), $"{r0.Pet?.Json()} {w.SendSummary.Text}");
        View("pullet");
        // hats
        Check("a hat to choose", w.HatRow.IsVisible && w.HatBox.ItemCount == Pets.Hats.Length + 1 && w.TestHat == 0 && w.BuildRequest().Pet!.Hat == "");
        for (int h = 1; h <= Pets.Hats.Length; h++)
        {
            w.TestHat = h;
            Settle();
            var parts = w.Stage.TestScene!.Draws.SelectMany(d => d.Mesh.Parts).Count(p => IsHat(p.Material));
            Check($"{Pets.Hats[h - 1].Name} is on", parts == (Pets.Hats[h - 1].Key == "top_hat" ? 2 : 1) && w.BuildRequest().Pet!.Hat == Pets.Hats[h - 1].Key && w.SendSummary.Text!.Contains(Pets.Hats[h - 1].Name.ToLowerInvariant()), $"{parts} {w.SendSummary.Text}");
            if (h is 2 or 10) View("hat_" + Pets.Hats[h - 1].Key);
        }
        Shot("hat");
        w.Undo();
        Settle();
        Check("Undo of a hat", w.TestHat == Pets.Hats.Length - 1, $"{w.TestHat}");
        w.Redo();
        Settle();
        Check("Redo of a hat", w.TestHat == Pets.Hats.Length, $"{w.TestHat}");
        var picker = w.TestWorldClips.First(c => c.Name == "Walk");
        w.TestPicker.Open(w.SeqPick, w.TestWorldClips, "", false, _ => { });
        Wait();
        Shot("picker");
        w.TestPicker.IsOpen = false;
        w.TestUseClip(picker);
        Settle();
        Check("another animation", w.TestSequence is [{ Clip: "Walk" }] && w.Stage.Plan?.Parts[0].Entry.Clip == "Walk");
        var state = w.TestStateJson();
        w.Undo();
        Settle();
        Check("Undo", w.TestSequence is [{ Clip: not "Walk" }], w.TestSequence[0].Clip);
        w.Redo();
        Settle();
        Check("Redo", w.TestSequence is [{ Clip: "Walk" }], w.TestSequence[0].Clip);
        Pick(Skin("pet:silkie:9"));
        Check("another breed goes on", w.TestSequence is [{ Clip: "Walk" }] && w.TestAge == 1 && w.TestHat == Pets.Hats.Length);
        // each of the others, and a weapon between them
        foreach (var key in new[] { "pet:egg:0", "ak47", "pet:hatch:0", "pet:chick:0", "pet:feed:3", "pet:polish:9", "c4", "pet:egg:0" })
        {
            Pick(Skin(key));
            bool moves = Pets.Moves(key);
            View(key.Replace(':', '_'));
            Check($"{key}: the hat", w.HatRow.IsVisible == (Pets.Is(key) && Pets.Wears(key)) && (w.BuildRequest().Pet?.Hat is { Length: > 0 }) == (Pets.Is(key) && Pets.Wears(key)), $"{w.HatRow.IsVisible} {w.BuildRequest().Pet?.Hat}");
            Check($"{key}: the bar", w.ClipBar.IsVisible == moves && (!moves || w.Stage.Plan is { Length: > 0 }), $"{w.ClipBar.IsVisible} {w.Stage.Plan?.Length}");
        }
        Shot("egg");
        w.TestRestore(System.Text.Json.JsonSerializer.Deserialize(state, StateJson.Default.ItemState)!);
        Settle();
        Check("saved and opened again", w.TestSelected.StartsWith("Catalana") && w.TestAge == 1 && w.TestHat == Pets.Hats.Length && w.TestSequence is [{ Clip: "Walk" }], $"{w.TestSelected} {w.TestHat} {w.TestAge} {w.TestSequence.FirstOrDefault()?.Clip}");

        // names: each only once, no trick without one, and an animation saved under its old name is found again
        Check("names of the clips", w.TestWorldClips.Select(c => c.Name).Distinct().Count() == w.TestWorldClips.Count && w.TestWorldClips.Count(c => c.Group == "Tricks") == 13 && !w.TestWorldClips.Any(c => c.Name.StartsWith("Trick ")),
            string.Join(", ", w.TestWorldClips.Where(c => c.Group == "Tricks").Select(c => c.Name)));
        var sit = w.TestWorldClips.First(c => c.Path.Contains("chick_trick03."));
        Check("Sit is the photo booth's", sit.Name == "Sit", sit.Name);
        w.TestRestore(System.Text.Json.JsonSerializer.Deserialize(state.Replace("\"Walk\"", "\"Trick 3\"").Replace(w.TestWorldClips.First(c => c.Name == "Walk").Path, sit.Path), StateJson.Default.ItemState)!);
        Settle();
        Pick(Skin("pet:map:1"));            // (its list of clips is read again)
        Pick(Skin("pet:chick:0"));
        Pick(Skin("pet:catalana:4"));
        Check("an old name", w.TestSequence is [{ Clip: "Sit" }], w.TestSequence.FirstOrDefault()?.Clip ?? "none");

        // in first person
        w.SetWorkspace(1);
        Settle();
        Check("in the hands", w.TestSequence is [{ Clip: "Inspect 1" }] && w.SeqClip.IsVisible && !w.SeqPick.IsVisible, $"{w.TestSequence.FirstOrDefault()?.Clip}");
        w.Set3D(true);
        Settle();
        View("vm_pullet");
        Shot("vm");
        foreach (var key in new[] { "pet:chick:0", "ak47", "pet:egg:0", "pet:map:1" })
        {
            Pick(Skin(key));
            View("vm_" + key.Replace(':', '_'));
            Check($"{key} in the hands", w.Stage.Plan is { Length: > 0 } && w.TestSequence.Count == 1, $"{w.Stage.Plan?.Length}");
        }
        w.TestFilter("Misc", "chickens/young");
        Wait();
        Check("only what one can hold", w.Shown.Count == 2 && w.TestRows.Any(r => r.Text == "Eggs and Chicks" && r.Count == 2), string.Join(", ", w.Shown.Select(c => c.Name)));

        // and as others see it
        Pick(Skin("pet:map:1"));
        w.SetWorkspace(2);
        Settle();
        w.Set3D(true);
        Settle();
        Check("the photo booth's poses", w.TestWorldClips.Count == 7 && w.TestWorldClips.All(c => c.Group == "Photo Poses"), $"{w.TestWorldClips.Count}");
        View("agent");
        Shot("agent");
        w.Set3D(false);
        w.TestPickWeapon();
        w.TestFilter("Misc", "chickens/young");
        Wait();
        Check("no egg there", w.Shown.Count == 1 && w.TestRows.Any(r => r.Text == "Eggs and Chicks" && r.Count == 1), string.Join(", ", w.Shown.Select(c => c.Name)));
        w.SetWorkspace(0);
        Settle();
        Check("back in the items", !w.TestReading);
        Console.WriteLine($"{_checks} checks, {_bad} problems");
        return _bad;
    }
}
