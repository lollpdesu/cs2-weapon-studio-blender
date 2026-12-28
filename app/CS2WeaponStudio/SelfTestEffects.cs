using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>Firing effects: --fx-shot folder weapon clip ms,ms,... [w x h] draws the moments after the first shot; --fx-test checks all weapons.</summary>
static class SelfTestEffects
{
    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    static (GameFiles, Catalog) Open()
    {
        var game = GameFiles.Open(Cs2Locator.Find());
        return (game, Catalog.Build(game));
    }

    public static int Shot(string[] a)
    {
        var (game, catalog) = Open();
        var size = (a.Length > 4 ? a[4] : "800x450").Split('x');
        using var off = new Offscreen(int.Parse(size[0]), int.Parse(size[1]));
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        r.SetLook(LookData.Read(game, GameLook.Find(null)));
        var loader = new SceneLoader(game, catalog, Renderer.Formats(off.Gl));
        foreach (var key in a[1].Split(','))
        {
            var clips = loader.Clips.Find(key);
            var clip = clips.FirstOrDefault(c => c.Name == a[2].Replace('_', ' '));
            if (clip.Path == null) clip = clips.FirstOrDefault(c => c.Name.StartsWith("Shoot"));
            if (clip.Path == null) { Console.WriteLine($"{key}: no clip {a[2]} in {string.Join(", ", clips.Select(c => c.Name))}"); continue; }
            var sw = Stopwatch.StartNew();
            var scene = loader.Build(new SceneRequest(key, 0, 1, 0.01f, false, false) { Viewmodel = new ViewmodelSetup(catalog.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model, clip.Path) });
            long ms = sw.ElapsedMilliseconds;
            r.SetScene(scene);
            var vm = scene.Viewmodel!;
            var plan = SeqPlan.Make([(new SeqEntry(clip.Name, clip.Path), vm.Load(clip.Path))], 60);
            vm.Use(plan);
            var gun = scene.Draws.First(d => d.Group == DrawGroup.Weapon);
            double shot = plan.Cues.Where(c => c.Cue.Kind != CueKind.Sound).Select(c => c.Time).DefaultIfEmpty(0).First();
            Console.WriteLine($"{key} {clip.Name}: scene {ms} ms, shot at {shot:0.000} of {plan.Length:0.00} s, {string.Join("; ", plan.Cues.Where(c => c.Cue.Kind != CueKind.Sound).Select(c => $"{c.Cue.Kind} {c.Cue.Name[(c.Cue.Name.LastIndexOf('/') + 1)..]} [{c.Cue.Setup}{c.Cue.Point}] {c.Cue.Tags} {c.Time:0.000}"))}");
            if (scene.Effects is not { } set) { Console.WriteLine("  no effects"); continue; }
            var stage = new EffectStage(set);
            var eye = new Vector3(-vm.Eye.Y, vm.Eye.X, -vm.Eye.Z);
            foreach (var t in a[3].Split(','))
            {
                vm.Time = Math.Clamp(shot + F(t) / 1000, 0, plan.Length);
                stage.CatchUp(vm, gun, eye, Fire.ScaleFor(vm.Eye.Fov));
                var v = new FrameView { Model = Matrix4x4.Identity, Stickers = [], Outlines = [], Effects = stage, WorldScale = Fire.ScaleFor(vm.Eye.Fov), HandEye = eye };
                vm.Camera(ref v, off.Width / (float)off.Height);
                if (a.Length > 5 && a[5] == "free")
                {
                    // from behind the right shoulder, as with Look around
                    var mid = vm.Place(gun, (scene.Min + scene.Max) / 2);
                    v.Eye = mid + new Vector3(-55, -45, 28);
                    v.View = Matrix4x4.CreateLookAt(v.Eye, mid, Vector3.UnitZ);
                    v.Projection = Cam.Perspective(0.6f, off.Width / (float)off.Height, 0.4f, 600);
                }
                int there = 0;
                for (int i = 0; i < 2000; i++)
                {
                    r.Render(off.Fbo, off.Width, off.Height, v);
                    off.Gl.Finish();
                    if (r.Current == scene && r.Settled && !r.Compiling && ++there > 3) break;
                    Thread.Sleep(2);
                }
                off.Save(Path.Combine(a[0], $"{key}_{t}.png"));
                Console.WriteLine($"  +{t} ms: {stage.Grains} particles, {stage.Batches.Count} batches, {stage.Corners.Length / 6} cards, {stage.Shells.Count} casings; {string.Join(", ", stage.Batches.Select(b => $"{b.Draw.Shape}{(b.Draw.Glow ? "*" : "")} {b.Count / 6} x{b.Factor:0.#}"))}");
                foreach (var b in stage.Batches.Where(b => b.Draw.Shape == EffectShape.Trails && b.Count == 6))
                    Console.WriteLine($"     streak {b.Draw.Layers[0].Texture} {b.Draw.Blend} from {stage.Corners[b.Start].Pos:0.0} to {stage.Corners[b.Start + 1].Pos:0.0}, width {Vector3.Distance(stage.Corners[b.Start].Pos, stage.Corners[b.Start + 5].Pos):0.000}, colour {stage.Corners[b.Start].Color:0.00}, uv {stage.Corners[b.Start].Now:0.00} {stage.Corners[b.Start + 2].Now:0.00}");
                foreach (var (m, p) in stage.Shells) Console.WriteLine($"     casing at {p.Translation:0.0}");
            }
        }
        return 0;
    }

    public static int Test()
    {
        var (game, catalog) = Open();
        int bad = 0, n = 0;
        void Check(bool ok, string what) { n++; if (!ok) { bad++; Console.WriteLine("FAIL " + what); } }
        var loader = new SceneLoader(game, catalog, _ => true, _ => true);
        var known = new HashSet<string>();
        foreach (var (key, name) in Catalog.WeaponTable.Select(w => (w.Key, w.Class)))
        {
            var clips = loader.Clips.Find(key);
            if (!clips.Any(c => c.Name.StartsWith("Shoot"))) continue;
            var sw = Stopwatch.StartNew();
            var model = loader.Model(WeaponModels.ModelPath(game, key)!);
            var set = EffectSet.Load(game, loader.Clips.Find(key).Select(c => c.Path).ToList(), loader.Data, key, name, model);
            Check(set != null, $"{key}: no effects");
            if (set == null) continue;
            foreach (var f in set.All) foreach (var u in f.Unknown) if (known.Add(u)) Check(false, $"unknown building block {u} in {f.Path}");
            Check(set.Files.Keys.Any(p => p.Contains("muz") || p.Contains("taser")), $"{key}: no muzzle flash");
            Check(key == "taser" || key == "revolver" || set.Files.Values.SelectMany(f => f.All()).Any(f => f.Models.Count > 0), $"{key}: no casing");
            Check(set.Tracer.Length > 0 && set.Files.ContainsKey(set.Tracer), $"{key}: no tracer ({set.Tracer})");
            Check(set.Attach.ContainsKey("muzzle_flash"), $"{key}: no place for the flash");
            // the ones other players see
            var others = EffectSet.Load(game, loader.World.Find(key).Where(c => c.Group == "Weapon").SelectMany(c => c.Path.Split('|')).Where(p => !p.Contains('=')).Distinct().ToList(), loader.Data, key, name, model);
            Check(others != null && others.Files.Keys.Any(p => p.Contains("muz") || p.Contains("taser")), $"{key}: no muzzle flash for others: {string.Join(" ", others?.Files.Keys.AsEnumerable() ?? [])}");
            foreach (var f in others?.All ?? []) foreach (var u in f.Unknown) if (known.Add(u)) Check(false, $"unknown building block {u} in {f.Path}, seen by others");
            Console.WriteLine($"{key,-14} {sw.ElapsedMilliseconds,4} ms  every {set.Every}, {set.Bullets} bullets, {string.Join(" ", set.Files.Keys.Select(p => p[(p.LastIndexOf('/') + 1)..^5]))}; {string.Join(" ", set.Attach.Keys.Where(k => k.Contains("muzzle") || k.Contains("shell")))}");
        }
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad == 0 ? 0 : 1;
    }
}
