using CS2WeaponStudio.Audio;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>Checks of the weapon sounds: every clip's events are found and decoded, and come at their time.</summary>
static class SelfTestSound
{
    /// --sound-test [folder] : with a folder it also writes a few weapons' clips as WAV files, mixed as the program plays them
    public static int Run(string[] a)
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var catalog = Catalog.Build(game);
        var sounds = new WeaponSounds(game);
        var finder = new ClipFinder(game);
        int bad = 0, checks = 0, files = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        var agent = catalog.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model;
        var loader = new SceneLoader(game, catalog, _ => true);
        var missing = new SortedSet<string>();
        var read = new HashSet<string>();
        double longest = 0;
        foreach (var weapon in catalog.Skins.Where(s => s.IsVanilla && !s.IsGloves).Select(s => s.WeaponKey).Distinct())
        {
            var clips = finder.Find(weapon);
            if (clips.Count == 0) continue;
            bool gun = clips.Any(c => c.Path.Contains("/shoot1_"));
            var shot = sounds.Shot(catalog.ClassOf(weapon)!);
            if (gun) Check($"{weapon}: the sound of a shot", shot != null && sounds.All(shot).Any(e => e.Files.Length > 0), shot ?? "none");
            var vm = loader.Build(new SceneRequest(weapon, 0, 0, 0, false, false) { Viewmodel = new ViewmodelSetup(agent, clips[0].Path) }).Viewmodel!;
            int heard = 0;
            foreach (var c in clips)
            {
                var data = vm.Load(c.Path);
                foreach (var cue in data.Cues.Where(q => q.Kind == CueKind.Sound))
                {
                    heard++;
                    if (sounds.Find(cue.Name) == null) { missing.Add(cue.Name); continue; }
                    foreach (var f in sounds.All(cue.Name).SelectMany(e => e.Files))
                    {
                        if (!read.Add(f)) continue;
                        files++;
                        var pcm = sounds.File(f);
                        Check($"{weapon}: {f}", pcm is { Seconds: > 0.02 } && pcm.Data.Any(x => MathF.Abs(x) > 0.002f), pcm == null ? "can't be read" : $"{pcm.Seconds:0.00} s");
                        longest = Math.Max(longest, pcm?.Seconds ?? 0);
                    }
                }
                if (c.Path.Contains("/shoot1_")) Check($"{weapon}: {c.Name} has one shot and its effects", data.Cues.Count(q => q.Kind == CueKind.Shot) == 1 && data.Cues.Any(q => q.Kind == CueKind.Effect), string.Join(", ", data.Cues));
            }
            Check($"{weapon}: its clips sound", heard > 0);
        }
        Console.WriteLine($"{files} sound files read, the longest {longest:0.0} s; names without an event: {(missing.Count == 0 ? "none" : string.Join(", ", missing))}");

        // through a device of another kind, as on Linux: what arrives there is what was mixed, and it comes back after it was gone
        {
            var shot = sounds.File(sounds.All(sounds.Shot(catalog.ClassOf("ak47")!)!).First(e => e.Files.Length > 0).Files[0])!;
            var devices = new List<TestSpeaker>();
            bool none = true;
            using var mixer = new Mixer { Volume = 0.8f, Speaker = () => { if (none) return null; var d = new TestSpeaker(); lock (devices) devices.Add(d); return d; } };
            bool Wait(Func<bool> until, double seconds) { var w = System.Diagnostics.Stopwatch.StartNew(); while (w.Elapsed.TotalSeconds < seconds) { if (until()) return true; Thread.Sleep(5); } return until(); }
            mixer.Play(shot, 0.9f);
            Check("no device: nothing plays, nothing breaks", Wait(() => mixer.Playing == 0, 2) && devices.Count == 0);
            none = false;
            mixer.Play(shot, 0.9f);
            Check("and not asked again at once", mixer.Playing == 0);
            Thread.Sleep(5100);
            mixer.Play(shot, 0.9f);
            mixer.Play(shot, 0.6f, 1.2f, 0.1);
            Check("two shots play to their end", Wait(() => devices.Count == 1 && mixer.Playing == 0, shot.Seconds + 3), $"{devices.Count} devices, {mixer.Playing} left");
            using var paper = new Mixer { Silent = true, Volume = 0.8f };
            paper.Play(shot, 0.9f);
            paper.Play(shot, 0.6f, 1.2f, 0.1);
            var want = new float[(int)(Pcm.Rate * Math.Min(0.8, shot.Seconds)) / 441 * 882];
            paper.Mix(want);
            short[] got;
            lock (devices[0].Got) got = devices[0].Got.ToArray();
            int off = 0;
            // (the second one may have come a piece later than the first)
            for (int i = 0; i < Math.Min(4410, want.Length); i++) if (Math.Abs(got[i] - (short)(want[i] * 32767)) > 1) off++;
            Check("what arrives is what was mixed", got.Length >= want.Length && off == 0 && got.Any(x => Math.Abs((int)x) > 3000), $"{off} values differ, {got.Length} arrived");
            devices[0].Gone = true;
            Thread.Sleep(60);
            mixer.Play(shot, 0.9f);
            Thread.Sleep(1200);
            mixer.Play(shot, 0.9f);
            Check("after the device was gone the next one is used", Wait(() => devices.Count == 2, 1) && devices[0].Closed, $"{devices.Count} devices");
            // (this device takes up to 16 ms for its 10)
            Check("it is given back after three quiet seconds", Wait(() => devices[1].Closed, shot.Seconds * 1.6 + 6));
            if (OperatingSystem.IsWindows())
            {
                using var live = new Mixer { Volume = 0 };          // Windows' own device, without a sound
                live.Play(shot, 0.9f);
                Check("Windows' device takes it", live.Playing == 1 && Wait(() => live.Playing == 0, shot.Seconds + 2));
            }
        }

        // the sequence tells every event once, also over its end
        {
            var clips = finder.Find("ak47");
            var vm = loader.Build(new SceneRequest("ak47", 0, 0, 0, false, false) { Viewmodel = new ViewmodelSetup(agent, clips[0].Path) }).Viewmodel!;
            SeqEntry E(string n, int repeat = 1) { var c = clips.First(x => x.Name == n); vm.Load(c.Path); return new(n, c.Path) { Repeat = repeat }; }
            vm.Use(SeqPlan.Make(new[] { E("Shoot 1", 3), E("Reload") }.Select(e => (e, vm.Load(e.Path))), 30));
            int shots = 0, others = 0, rounds = 3;
            for (double t = 0; t < vm.Plan!.Length * rounds - 0.02; t += 1 / 60.0) { vm.Advance(1 / 60f); shots += vm.Happened.Count(q => q.Kind == CueKind.Shot); others += vm.Happened.Count(q => q.Kind == CueKind.Sound); }
            int expected = vm.Plan.Cues.Count(q => q.Cue.Kind == CueKind.Sound) * rounds;
            Check("three shots and a reload, played three times", shots == 9 && others == expected && expected > 0, $"{shots} shots, {others} of {expected} sounds");
        }
        if (a.Length > 0)
        {
            Directory.CreateDirectory(a[0]);
            foreach (var (weapon, names) in new[] { ("ak47", new[] { "Draw", "Shoot 1", "Shoot 1", "Shoot 1", "Reload" }), ("awp", ["Draw", "Shoot 1", "Reload"]), ("usp_silencer", ["Shoot 1", "Shoot 1", "Reload"]), ("deagle", ["Shoot 1", "Reload"]) })
            {
                var clips = finder.Find(weapon);
                var vm = loader.Build(new SceneRequest(weapon, 0, 0, 0, false, false) { Viewmodel = new ViewmodelSetup(agent, clips[0].Path) }).Viewmodel!;
                var list = names.Where(n => clips.Any(c => c.Name == n)).Select(n => clips.First(c => c.Name == n)).ToList();
                vm.Use(SeqPlan.Make(list.Select(c => (new SeqEntry(c.Name, c.Path), vm.Load(c.Path))), 30));
                using var mixer = new Mixer { Silent = true, Volume = 0.8f };
                var shot = sounds.Shot(catalog.ClassOf(weapon)!)!;
                foreach (var q in vm.Plan!.Cues) foreach (var e in sounds.All(q.Cue.Kind == CueKind.Shot ? shot : q.Cue.Name)) foreach (var f in e.Files) sounds.File(f);
                sounds.Prepare([]);
                var o = new List<short>();
                var part = new float[441 * 2];
                float loud = 0;
                for (int i = 0; i < (vm.Plan.Length + 1) * 100; i++)
                {
                    if (i < vm.Plan.Length * 100 - 1) vm.Advance(0.01f); else vm.Happened.Clear();
                    foreach (var q in vm.Happened) if (q.Kind != CueKind.Effect) { foreach (var _ in sounds.All(q.Kind == CueKind.Shot ? shot : q.Name)) { } sounds.Play(q.Kind == CueKind.Shot ? shot : q.Name, mixer); }
                    mixer.Mix(part);
                    foreach (var x in part) { o.Add((short)(Math.Clamp(x, -1, 1) * 32767)); loud = Math.Max(loud, MathF.Abs(x)); }
                }
                Check($"{weapon}: the mix is heard and not cut off", loud is > 0.05f and <= 1, $"{loud:0.00}");
                using var w = new BinaryWriter(File.Create(Path.Combine(a[0], weapon + ".wav")));
                w.Write("RIFF"u8); w.Write(36 + o.Count * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(176400); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(o.Count * 2);
                foreach (var x in o) w.Write(x);
                Console.WriteLine($"{weapon}.wav: {o.Count / 88200.0:0.0} s, loudest {loud:0.00}: " + string.Join(", ", vm.Plan.Cues.Where(q => q.Cue.Kind != CueKind.Effect).Select(q => $"{q.Time:0.00} {(q.Cue.Kind == CueKind.Shot ? shot : q.Cue.Name)}")));
            }
        }
        // the real device, with nothing to hear
        if (sounds.Shot("weapon_ak47") is { } real && sounds.All(real).SelectMany(e => e.Files).Select(sounds.File).FirstOrDefault(x => x != null) is { } quietly)
            using (var device = new Mixer { Volume = 0 })
            {
                var wait = System.Diagnostics.Stopwatch.StartNew();
                device.Play(quietly, 1);
                bool began = device.Playing == 1;
                while (device.Playing > 0 && wait.Elapsed.TotalSeconds < quietly.Seconds + 2) Thread.Sleep(10);
                Check("the sound device plays a file in its own time", began && Math.Abs(wait.Elapsed.TotalSeconds - quietly.Seconds) < 0.4, $"{wait.Elapsed.TotalSeconds:0.00} s for {quietly.Seconds:0.00} s");
                Console.WriteLine($"device: {wait.Elapsed.TotalSeconds:0.00} s for a sound of {quietly.Seconds:0.00} s");
            }
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad == 0 ? 0 : 1;
    }
}

/// <summary>A device for the tests: takes 10 ms of sound in 10 ms and keeps them.</summary>
sealed class TestSpeaker : ISpeaker
{
    public readonly List<short> Got = new();
    public volatile bool Gone, Closed;
    public string Name => "a test";
    public bool Write(ReadOnlySpan<short> sound)
    {
        if (Gone) return false;
        lock (Got) Got.AddRange(sound);
        Thread.Sleep(sound.Length * 1000 / 2 / Pcm.Rate);
        return true;
    }
    public void Dispose() => Closed = true;
}
