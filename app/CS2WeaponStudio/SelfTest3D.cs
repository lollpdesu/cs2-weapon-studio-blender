using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

static partial class SelfTest3D
{
    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    /// --3d-render out.png weapon paint seed wear [yaw=.. pitch=.. zoom=.. size=WxH legacy=1 stickers=id:slot:x:y:rot:wear,... outline=1 at=x:y:z frames=N]
    public static int Render(string[] a)
    {
        var o = a.Skip(5).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[1]);
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var sw = Stopwatch.StartNew();
        var catalog = Game.Catalog.Build(game);
        Console.WriteLine($"catalog {sw.ElapsedMilliseconds} ms");
        var size = (o.GetValueOrDefault("size") ?? "1280x720").Split('x');
        using var off = new Offscreen(int.Parse(size[0]), int.Parse(size[1]));
        var gl = off.Gl;
        Console.WriteLine($"{gl.RendererName}; parallel compile {gl.Has("KHR_parallel_shader_compile")}; bc7 {Renderer.Formats(gl)(Gl.BC7)} rgtc {Renderer.Formats(gl)(Gl.BC5)} s3tc srgb {Renderer.Formats(gl)(Gl.BC1_SRGB)}");
        var r = new Renderer(gl) { AdaptiveScale = false };
        sw.Restart();
        r.SetStudio(Studio.Build());
        Console.WriteLine($"studio {sw.ElapsedMilliseconds} ms");
        var loader = new SceneLoader(game, catalog, Renderer.Formats(gl));
        int paint = int.Parse(a[2]);
        bool legacy = o.TryGetValue("legacy", out var lg) ? lg == "1" : SceneLoader.UsesLegacy(catalog, a[1], paint, "DEFAULT");
        sw.Restart();
        ViewmodelSetup? setup = null;
        if (o.TryGetValue("vm", out var agentModel) && !Game.Pets.Is(a[1]))
        {
            var clips = new ClipFinder(game).Find(a[1]);
            Console.WriteLine($"clips in {sw.ElapsedMilliseconds} ms: {string.Join(", ", clips.Select(c => c.Name))}");
            var clip = o.GetValueOrDefault("clip", ClipFinder.First(clips)).Replace('_', ' ');
            var g = o.GetValueOrDefault("gloves", "0:0:0:0").Split(':');
            setup = new ViewmodelSetup(agentModel.Length > 1 ? agentModel : catalog.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model, clips.First(c => c.Name == clip).Path)
                { GloveDef = int.Parse(g[0]), GlovePaint = int.Parse(g[1]), GloveSeed = int.Parse(g[2]), GloveWear = F(g[3]), GlovePerfectWorld = o.ContainsKey("pw") };
            sw.Restart();
        }
        int age = int.Parse(o.GetValueOrDefault("age", Game.Pets.StageOf(a[1], false).ToString()));
        if (Game.Pets.Is(a[1]))
        {
            // vm=1: in the hands, world=1: in the hands of a whole agent, else by itself
            bool world = o.ContainsKey("world");
            var clips = agentModel != null ? PetClips.Held(game, a[1], age, world) : Game.Pets.Moves(a[1]) ? PetClips.Alone(game, a[1], age) : [];
            Console.WriteLine($"{clips.Count} clips: {string.Join("; ", clips.GroupBy(c => c.Group).Select(g => g.Key + ": " + string.Join(", ", g.Select(c => c.Name))))}");
            var clip = clips.FirstOrDefault(c => c.Name.Replace(' ', '_') == o.GetValueOrDefault("clip", "")) ?? clips.FirstOrDefault();
            setup = agentModel != null ? new ViewmodelSetup(agentModel.Length > 1 ? agentModel : catalog.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model, clip!.Path) { World = world }
                : Game.Pets.Moves(a[1]) ? new ViewmodelSetup("", clip?.Path ?? "") { World = true } : null;
        }
        var scene = loader.Build(new SceneRequest(a[1], paint, int.Parse(a[3]), F(a[4]), legacy, o.ContainsKey("pw")) { Viewmodel = setup, Age = Game.Pets.Is(a[1]) ? age : 0, Hat = o.TryGetValue("hat", out var hat) ? int.Parse(hat) : 0 });
        Console.WriteLine($"scene {sw.ElapsedMilliseconds} ms; {scene.Textures.Count} textures, {scene.Textures.Values.Sum(t => t.Data.Length) >> 20} MB; bakes {string.Join(",", scene.Bakes.Select(b => b.Stages[^1].Program))}");
        r.SetScene(scene);
        var stickers = new List<StickerPlace>();
        var slots = loader.Slots(a[1], legacy);
        foreach (var s in (o.GetValueOrDefault("stickers") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = s.Split(':');
            var st = catalog.Stickers.First(x => x.Id == int.Parse(p[0]));
            sw.Restart();
            r.AddSticker(loader.Sticker(st.Id, st.Material, false));
            Console.WriteLine($"sticker {st.Name} {sw.ElapsedMilliseconds} ms");
            var slot = slots[int.Parse(p[1]) - 1];
            stickers.Add(new(st.Id, 0.5f + slot.X + (p.Length > 2 ? F(p[2]) : 0), 0.5f + slot.Y + (p.Length > 3 ? F(p[3]) : 0), slot.Scale,
                slot.Rotation + (p.Length > 4 ? F(p[4]) : 0), p.Length > 5 ? F(p[5]) : 0));
        }
        // charm=name[:pattern[:x:y:z]] kills=N tag=Text wet=.. frost=..
        ViewCharm? charm = null;
        if (o.TryGetValue("charm", out var chs))
        {
            var q = chs.Split(':');
            var ch = catalog.Charms.First(x => x.Name.Replace(' ', '_') == q[0] || x.Id.ToString() == q[0]);
            charm = new ViewCharm(ch.Id, ch.Model, ch.Material, q.Length > 1 ? int.Parse(q[1]) : 0, q.Length > 4 ? F(q[2]) : 0, q.Length > 4 ? F(q[3]) : 0, q.Length > 4 ? F(q[4]) : 0, false);
            if (ch.Group == Game.Catalog.SlabGroup && o.TryGetValue("slab", out var sid) && catalog.Stickers.First(x => x.Id == int.Parse(sid)) is { } ws)
                charm = charm with { SlabId = ws.Id, SlabMaterial = ws.Material, SlabName = ws.Name, SlabColor = catalog.RarityColor.GetValueOrDefault(ws.Rarity, "#b0c3d9") };
            o["charmid"] = ch.Id.ToString();
            sw.Restart();
            CharmCloth.TestAllBalls = o.ContainsKey("allballs");
            var cd = loader.Charm(charm);
            Console.WriteLine($"charm {ch.Name}: {sw.ElapsedMilliseconds} ms, {cd.Draw.Mesh.Indices.Length / 3} triangles, {string.Join(", ", cd.Draw.Materials.Select(m => m.Path[(m.Path.LastIndexOf('/') + 1)..] + (m.Charm == null ? " (plain)" : m.Charm.Liquid ? " (liquid)" : "")))}, mount {cd.MountBack:0.000} {cd.MountRadius:0.000}");
            r.SetCharm(cd);
        }
        if (loader.WeatherTextures() is ({ } wd, { } wf)) r.SetWeather(wd, wf);
        if (o.TryGetValue("tag", out var tag)) r.SetTag(TextDraw.NameTag(tag.Replace('_', ' ')));
        var outlines = o.ContainsKey("outline") ? slots.Select((s, i) => new OutlinePlace(0.5f + s.X, 0.5f + s.Y, s.Scale, s.Rotation, i < stickers.Count ? (i == 0 ? 3 : 0) : 1, i == 0 ? 1 : 0)).ToList() : new();
        float yaw = F(o.GetValueOrDefault("yaw") ?? "0") * MathF.PI / 180, pitch = F(o.GetValueOrDefault("pitch") ?? "0") * MathF.PI / 180;
        var mid = (scene.Min + scene.Max) / 2 + (scene.Viewmodel?.Away ?? default) + new Vector3(0, 0, scene.Above / 2);
        if (o.TryGetValue("at", out var at) && at == "charm") mid = scene.Charms.Point + new Vector3(0, 0.4f, -0.8f);
        else if (at != null) { var p = at.Split(':').Select(F).ToArray(); mid = new(p[0], p[1], p[2]); }
        float fov = F(o.GetValueOrDefault("fov") ?? "24") * MathF.PI / 180, aspect = off.Width / (float)off.Height;
        var ext = (scene.Max - scene.Min) / 2 + new Vector3(0, 0, scene.Above / 2);
        float dist = MathF.Max(ext.X / aspect, ext.Z) / MathF.Tan(fov / 2) * 1.15f / F(o.GetValueOrDefault("zoom") ?? "1");
        var dir = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(pitch));
        var eye = mid + dir * dist;
        var view = new FrameView
        {
            View = Matrix4x4.CreateLookAt(eye, mid, Vector3.UnitZ), Projection = Cam.Perspective(fov, aspect, 0.5f, 500), Model = Matrix4x4.Identity, Eye = eye,
            Stickers = stickers, Outlines = outlines, OutlineFade = 1, Wear = F(a[4]), Map = int.Parse(o.GetValueOrDefault("map", "0")),
            StatTrak = o.ContainsKey("kills"), Kills = int.Parse(o.GetValueOrDefault("kills", "0")), NameTag = o.ContainsKey("tag"),
            Wet = F(o.GetValueOrDefault("wet", "0")), Frost = F(o.GetValueOrDefault("frost", "0")), Seconds = F(o.GetValueOrDefault("time", "0")), SmallFlakes = o.ContainsKey("small"),
        };
        if (scene.Viewmodel is { } rig)
        {
            rig.Time = F(o.GetValueOrDefault("t", "0"));
            if (o.TryGetValue("seq", out var sq))
            {
                // clip:repeat:speed:blend:hold:cutstart:cutend,...
                var all = new ClipFinder(game).Find(a[1]);
                var plan = SeqPlan.Make(sq.Split(',').Select(x => x.Split(':')).Select(x =>
                {
                    var n = x[0].Replace('_', ' ');
                    var e = new SeqEntry(n, all.First(c => c.Name == n).Path) { Repeat = int.Parse(x[1]), Speed = F(x[2]), Blend = F(x[3]), Hold = F(x[4]), CutStart = int.Parse(x[5]), CutEnd = int.Parse(x[6]) };
                    return (e, rig.Load(e.Path));
                }), 30);
                rig.Use(plan);
                Console.WriteLine($"sequence {plan.Length:0.000} s: " + string.Join(", ", plan.Parts.Select(x => $"{x.Entry.Clip} {x.Start:0.000}-{x.End:0.000} fade {x.Blend:0.00}")));
            }
            rig.Eye = new EyeView(68, 2.5f, 0, -1.5f, o.ContainsKey("left"));
            view.GloveWear = setup!.GloveWear;
            if (o.ContainsKey("free") || rig.World) rig.Pose(ref view); else rig.Camera(ref view, aspect);
        }
        if (charm != null)
        {
            CharmCloth.TestStiff = o.ContainsKey("stiff");
            SideMap.TestWall = o.ContainsKey("wall");
            view.CharmShake = o.TryGetValue("shake", out var sh) ? new(F(sh.Split(':')[0]), F(sh.Split(':')[1])) : new(99, 0.5f);
            var (bones, up, told) = WeaponView.TestHang(scene, loader.Charm(charm), charm, view.Bones != null);
            (view.CharmBones, view.CharmUp) = (bones, o.TryGetValue("lean", out var ln) ? Vector3.Normalize(ln.Split(':').Select(F).ToArray() is { Length: 3 } l3 ? new(l3[0], l3[1], l3[2]) : new(F(ln), 0, 1)) : up);
            Console.WriteLine(told);
        }
        if (o.TryGetValue("look", out var lk))
        {
            var ld = Game.LookData.Read(game, Game.GameLook.All.First(x => x.Name.Replace(" ", "").Equals(lk, StringComparison.OrdinalIgnoreCase)));
            r.SetLook(ld);
            Console.WriteLine($"look {ld?.Name}: white {ld?.White:0.00}, bloom {ld?.Add:0.000}/{ld?.Screen:0.000}/{ld?.Blur:0.000}, table {ld?.Table != null}");
        }
        view.BombRow = scene.Viewmodel?.Value("c4_digits") ?? (o.TryGetValue("code", out var typed) && typed != "0" ? int.Parse(typed) + 1 : 0);
        if (o.TryGetValue("slosh", out var way)) view.LiquidUp = Vector3.Normalize(new(F(way.Split(':')[0]), F(way.Split(':')[1]), 1));
        if (o.TryGetValue("bg", out var dark)) r.Top = r.Bottom = new(F(dark));
        if (a[1] == "molotov")
        {
            // how the cloth hangs after a second in this pose; burn=seconds since it was lit
            var rag = new RagSwing();
            var bottle = scene.Draws.First(d => d.Group == DrawGroup.Weapon);
            var held = scene.Viewmodel?.Moved(bottle, "molotov") ?? Matrix4x4.Identity;
            if (o.TryGetValue("tilt", out var lean)) held = Matrix4x4.CreateFromYawPitchRoll(0, F(lean.Split(':')[0]), F(lean.Split(':')[1]));
            for (int i = 0; i < 120; i++) rag.Move(held, 1 / 60f);
            view.Rag = rag.Turn;
            float lit = o.TryGetValue("burn", out var since) ? F(since) : scene.Viewmodel?.Value("fire") ?? -1;
            if (scene.Fire is { } strips)
            {
                view.Fire = new Fire(strips.Flames, strips.Blue) { Scale = Fire.ScaleFor(68) };
                view.Fire.Move(Vector3.Transform(RagSwing.Tip, rag.Turn * held), lit, 1 / 60f);
                Console.WriteLine($"fire: {view.Fire.Count} flames, glow {view.Fire.Glow:0.00}");
            }
        }
        view.BombLight = scene.Viewmodel?.Value("c4_light") ?? F(o.GetValueOrDefault("lamp", "0"));
        if (o.TryGetValue("compare", out var cmp)) Compare(cmp, a, o, legacy, slots, stickers, eye, mid, fov, view.View, off);
        sw.Restart();
        int frames = 0;
        while ((!r.Settled || r.Compiling || frames < 5) && frames < 4000 && r.Error == null)
        {
            r.Render(off.Fbo, off.Width, off.Height, view);
            gl.Finish();
            frames++;
            if (!r.Settled) Thread.Sleep(2);
        }
        Console.WriteLine($"ready after {frames} frames, {sw.ElapsedMilliseconds} ms; error {r.Error ?? "none"}; gl error {gl.GetError():x}");
        for (int i = 0; i < 12; i++) { r.Render(off.Fbo, off.Width, off.Height, view); gl.Finish(); }
        off.Save(a[0]);
        var times = new List<double>();
        int n = int.Parse(o.GetValueOrDefault("frames") ?? "200");
        for (int i = 0; i < n; i++)
        {
            sw.Restart();
            r.Render(off.Fbo, off.Width, off.Height, view);
            gl.Finish();
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Console.WriteLine($"frame (cpu + gpu, {off.Width} x {off.Height}): median {times[n / 2]:0.00} ms, 99% {times[(int)(n * 0.99)]:0.00} ms, worst {times[^1]:0.00} ms");
        for (int i = 0; i < n; i++)
        {
            view.Wear = i / (float)n;
            sw.Restart();
            r.Render(off.Fbo, off.Width, off.Height, view);
            gl.Finish();
            times[i] = sw.Elapsed.TotalMilliseconds;
        }
        times.Sort();
        Console.WriteLine($"while the wear is dragged (the skin bakes): median {times[n / 2]:0.00} ms, 99% {times[(int)(n * 0.99)]:0.00} ms, worst {times[^1]:0.00} ms");
        r.Dispose();
        return 0;
    }

    /// --3d-styles : one skin for every paint style and feature, as weapon:paint
    public static int Styles()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        var seen = new Dictionary<string, List<string>>();
        int bad = 0;
        foreach (var s in cat.Skins.Where(s => !s.IsGloves && !s.IsVanilla))
        {
            try
            {
                var cp = loader.CompositePath(cat.Kits[s.PaintIndex]);
                if (cp == null) { Console.WriteLine($"no composite: {s.FullName}"); bad++; continue; }
                var model = loader.Model(Game.WeaponModels.ModelPath(game, s.WeaponKey)!);
                bool legacy = SceneLoader.UsesLegacy(cat, s.WeaponKey, s.PaintIndex, "DEFAULT");
                var mesh = SceneLoader.Body(model, s.WeaponKey, legacy);
                var target = mesh.Parts.OrderByDescending(p => p.Count).Select(p => Params.Read(game, p.Material, false)).First(p => p!.Attrs.ContainsKey("composite_inputs"))!;
                var ev = CompositeMaterial.Load(game, cp, false).Evaluate(game, target, 1, 0.1f, false);
                var c = ev.Color;
                var f = new List<string> { "style" + c.I("F_PAINT_STYLE") };
                if (c.On("F_CASE_HARDENING")) f.Add("case" + c.I("F_PAINT_STYLE") + (c.On("F_CASE_HARDENING_TRILINEAR") ? "tri" : ""));
                if (c.On("F_OVERLAY_TEXTURE")) f.Add($"overlay{c.I("F_PAINT_STYLE")}_{c.I("F_OVERLAY_MASK")}_{c.I("F_OVERLAY_BLEND_MODE")}");
                if (c.On("F_SPRAYPAINT_HALFTONE")) f.Add("halftone" + c.I("F_PAINT_STYLE"));
                if (c.On("F_SEPARATE_CHANNEL_INPUTS")) f.Add("sep" + c.I("F_PAINT_STYLE"));
                if (ev.Metal.On("F_ROUGHNESS_TEXTURE")) f.Add("roughtex" + c.I("F_PAINT_STYLE"));
                if (ev.Metal.On("F_METALNESS_TEXTURE")) f.Add("metaltex" + c.I("F_PAINT_STYLE"));
                if (ev.Target.On("F_GLITTER")) f.Add("glitter");
                if (ev.Target.On("F_IRIDESCENCE")) f.Add("iridescence");
                if (ev.Target.F("g_flPearlescentScale") != 0) f.Add("pearl");
                foreach (var k in f) (seen.TryGetValue(k, out var l) ? l : seen[k] = new()).Add($"{s.WeaponKey}:{s.PaintIndex}");
            }
            catch (Exception e) { Console.WriteLine($"{s.FullName}: {e.Message}"); bad++; }
        }
        foreach (var (k, l) in seen.OrderBy(x => x.Key)) Console.WriteLine($"{k} {l.Count} {(k == "glitter" ? string.Join(" ", l) : l[0] + " " + l[l.Count / 2])}");
        Console.WriteLine($"problems: {bad}");
        return 0;
    }

    /// --3d-weapons : every weapon and knife in both models and in first person, drawn once
    public static int Weapons()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        using var off = new Offscreen(320, 180);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        var loader = new SceneLoader(game, cat, Renderer.Formats(off.Gl));
        var finder = new ClipFinder(game);
        var agent = cat.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model;
        int bad = 0, n = 0, totalClips = 0;
        foreach (var w in cat.Skins.Where(s => s.IsVanilla && !s.IsGloves))
            foreach (var mode in new[] { "CS2", "LEGACY", "VM" })
            {
                if (mode == "LEGACY" && Game.WeaponModels.OneModel(w.WeaponKey)) continue;
                try
                {
                    var clips = mode == "VM" ? finder.Find(w.WeaponKey) : new();
                    totalClips += clips.Count;
                    if (mode == "VM" && clips.Count == 0) { bad++; Console.WriteLine($"{w.WeaponName}: no clips"); }
                    var setup = mode == "VM" ? new ViewmodelSetup(agent, clips.FirstOrDefault(c => c.Name == ClipFinder.First(clips)).Path ?? "") : null;
                    var s = loader.Build(new SceneRequest(w.WeaponKey, 0, 0, 0.1f, mode == "LEGACY", false) { Viewmodel = setup });
                    foreach (var c in clips) s.Viewmodel!.Load(c.Path);
                    if (Game.WeaponModels.TakesStickers(w.WeaponKey) && mode != "VM")
                    {
                        var slots = loader.Slots(w.WeaponKey, mode == "LEGACY");
                        // every slot has to lie on the surface, so a sticker shows and can be dragged
                        var lost = slots.Where(x => s.StickerMesh == null || Picking.Surface(s.StickerMesh, new Vector2(0.5f + x.X, 0.5f + x.Y)) == null).Select(x => x.Index).ToList();
                        if (slots.Count == 0 || lost.Count > 0) { bad++; Console.WriteLine($"{w.WeaponName} {mode}: {slots.Count} slots, off the surface: {string.Join(",", lost)}"); }
                        if (s.StickerMesh != null && s.StickerMesh.Materials.Where(m => m.TakesStickers && !m.Hidden).All(m => m.Mask == SceneLoader.White)) Console.WriteLine($"{w.WeaponName} {mode}: no sticker mask");
                    }
                    r.SetScene(s);
                    var v = new FrameView { Stickers = [], Outlines = [], Model = Matrix4x4.Identity, View = Matrix4x4.CreateLookAt(new(5, 50, 0), new(5, 0, 0), Vector3.UnitZ), Projection = Cam.Perspective(0.5f, 16 / 9f, 1, 200), Eye = new(5, 50, 0) };
                    for (int i = 0; i < 600 && (!r.Settled || r.Current != s); i++) { v.Bones = null; r.Current?.Viewmodel?.Camera(ref v, 16 / 9f); r.Render(off.Fbo, 320, 180, v); off.Gl.Finish(); Thread.Sleep(1); }
                    n++;
                    if (!r.Settled || r.Error != null) { bad++; Console.WriteLine($"{w.WeaponName} {mode}: not drawn {r.Error}"); }
                }
                catch (Exception e) { bad++; Console.WriteLine($"{w.WeaponName} {mode}: {e.Message}"); }
            }
        Console.WriteLine($"{n} scenes drawn, {totalClips} clips read, {bad} problems; gl error {off.Gl.GetError():x}");
        return 0;
    }

    /// --3d-gloves : bakes every glove finish and reports the ones that fail or come out empty
    public static int Gloves()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        using var off = new Offscreen(320, 180);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        var loader = new SceneLoader(game, cat, Renderer.Formats(off.Gl));
        var clips = new ClipFinder(game).Find("ak47");
        int bad = 0, n = 0;
        foreach (var g in cat.Skins.Where(s => s.IsGloves && !s.IsVanilla))
        {
            var setup = new ViewmodelSetup(cat.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model, clips.First(c => c.Name == "Idle").Path)
                { GloveDef = g.DefIndex, GlovePaint = g.PaintIndex, GloveSeed = 5, GloveWear = 0.2f };
            try
            {
                var s = loader.Build(new SceneRequest("ak47", 0, 0, 0, false, false) { Viewmodel = setup });
                r.SetScene(s);
                var v = new FrameView { Stickers = [], Outlines = [], Model = Matrix4x4.Identity, GloveWear = 0.2f };
                for (int i = 0; i < 600 && (!r.Settled || r.Current != s); i++) { (r.Current ?? s).Viewmodel!.Camera(ref v, 16 / 9f); r.Render(off.Fbo, 320, 180, v); off.Gl.Finish(); Thread.Sleep(1); }
                n++;
                if (s.Bakes.Count != 2 || !r.Settled || r.Error != null) { bad++; Console.WriteLine($"{g.FullName}: bakes {s.Bakes.Count}, settled {r.Settled}, {r.Error}"); }
            }
            catch (Exception e) { bad++; Console.WriteLine($"{g.FullName}: {e.Message}"); }
        }
        Console.WriteLine($"{n} glove finishes baked, {bad} with problems; gl error {off.Gl.GetError():x}");
        // the same on their own, as the Items tab shows them
        int alone = 0, wrong = 0;
        foreach (var g in cat.Skins.Where(s => s.IsGloves))
        {
            try
            {
                var q = new SceneRequest(g.WeaponKey, g.PaintIndex, 5, 0.2f, false, alone % 5 == 0);
                var s = loader.Build(q);
                r.SetScene(s);
                var v = new FrameView { Stickers = [], Outlines = [], Model = Matrix4x4.Identity, Wear = 0.2f, View = Matrix4x4.CreateLookAt(new(0, 25, 5), new(0, 0, 5), Vector3.UnitZ), Projection = Matrix4x4.CreatePerspectiveFieldOfView(0.6f, 16 / 9f, 1, 100) };
                for (int i = 0; i < 600 && (!r.Settled || r.Current != s); i++) { r.Render(off.Fbo, 320, 180, v); off.Gl.Finish(); Thread.Sleep(1); }
                alone++;
                var size = s.Max - s.Min;
                // side by side, upright, backs to the front; a new pattern bakes as many maps as the first one
                bool lies = size.X is > 9 and < 16 && size.Y is > 2 and < 7 && size.Z is > 5 and < 13 && MathF.Abs(s.Min.X + s.Max.X) < 0.4f && s.Min.Z is > -0.1f and < 0.1f;
                bool maps = g.IsVanilla || s.Bakes.Count == 2 && loader.Rebake(q with { Seed = 9 }).Count == 2 && s.Bakes.All(b => !b.Glove);
                if (!lies || !maps || !r.Settled || r.Error != null) { wrong++; Console.WriteLine($"FAIL alone {g.FullName}: size {size}, from {s.Min}, bakes {s.Bakes.Count}, settled {r.Settled}, {r.Error}"); }
            }
            catch (Exception e) { wrong++; Console.WriteLine($"FAIL alone {g.FullName}: {e.Message}"); }
        }
        Console.WriteLine($"{alone} pairs shown on their own, {wrong} with problems; gl error {off.Gl.GetError():x}");
        return bad + wrong == 0 ? 0 : 1;
    }

    /// Writes what a Blender render of the same picture needs: the studio light as a world texture and the camera.
    static void Compare(string path, string[] a, Dictionary<string, string> o, bool legacy, List<SlotPlace> slots, List<StickerPlace> stickers, Vector3 eye, Vector3 mid, float fov, Matrix4x4 view, Offscreen off)
    {
        const int W = 1024, H = 512;
        var px = new float[W * H * 3];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float u = (x + 0.5f) / W, v = (y + 0.5f) / H, phi = -(u - 0.5f) * 2 * MathF.PI, th = (v - 0.5f) * MathF.PI;
                var b = new Vector3(MathF.Cos(th) * MathF.Cos(phi), MathF.Cos(th) * MathF.Sin(phi), MathF.Sin(th));
                var c = Studio.Radiance(Vector3.TransformNormal(new Vector3(-b.Y, b.X, b.Z), view));
                (px[(y * W + x) * 3], px[(y * W + x) * 3 + 1], px[(y * W + x) * 3 + 2]) = (c.X, c.Y, c.Z);
            }
        File.WriteAllBytes(path + ".env", System.Runtime.InteropServices.MemoryMarshal.AsBytes(px.AsSpan()).ToArray());
        var st = (o.GetValueOrDefault("stickers") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s =>
        {
            var p = s.Split(':');
            string N(int i) => p.Length > i ? p[i] : "0";
            return $"{{\"slot\":{slots[int.Parse(p[1]) - 1].Index},\"sticker_id\":{p[0]},\"wear\":{N(5)},\"offset_x\":{N(2)},\"offset_y\":{N(3)},\"rotation\":{N(4)}}}";
        });
        string V(Vector3 v) => FormattableString.Invariant($"[{v.X},{v.Y},{v.Z}]");
        var gl = o.GetValueOrDefault("gloves", "0:0:0:0").Split(':');
        var vm = o.ContainsKey("vm") ? $"\"clip\":\"{o.GetValueOrDefault("clip", "Inspect 1").Replace('_', ' ')}\",\"t\":{o.GetValueOrDefault("t", "0")},\"left\":{(o.ContainsKey("left") ? "true" : "false")},\"seq\":\"{o.GetValueOrDefault("seq", "")}\",\"gloves\":[{string.Join(",", gl)}]," : "";
        var ch = (o.GetValueOrDefault("charm") ?? "").Split(':');
        var more = $"\"stattrak\":{(o.ContainsKey("kills") ? "true" : "false")},\"kills\":{o.GetValueOrDefault("kills", "0")},\"nametag\":\"{o.GetValueOrDefault("tag", "").Replace('_', ' ')}\",\"wet\":{o.GetValueOrDefault("wet", "0")},\"frost\":{o.GetValueOrDefault("frost", "0")},\"perfect_world\":{(o.ContainsKey("pw") ? "true" : "false")},"
            + (ch[0].Length > 0 ? $"\"charm\":{{\"id\":{o["charmid"]},\"pattern\":{(ch.Length > 1 ? ch[1] : "0")},\"offset_x\":{(ch.Length > 4 ? ch[2] : "0")},\"offset_y\":{(ch.Length > 4 ? ch[3] : "0")},\"offset_z\":{(ch.Length > 4 ? ch[4] : "0")},\"wrapped_sticker\":{o.GetValueOrDefault("slab", "0")}}}," : "");
        File.WriteAllText(path, FormattableString.Invariant($"{{{vm}{more}\"map\":{o.GetValueOrDefault("map", "0")},\"key\":\"{a[1]}\",\"paint\":{a[2]},\"seed\":{a[3]},\"wear\":{a[4]},\"legacy\":{(legacy ? "true" : "false")},\"eye\":{V(eye)},\"mid\":{V(mid)},\"fov\":{fov},\"w\":{off.Width},\"h\":{off.Height},\"stickers\":[{string.Join(",", st)}]}}"));
    }

    /// --3d-ui out.png : the window with the 3D view open, a sticker selected and dragged (Blender isn't needed)
    public static int Ui(string path, bool vm)
    {
        Avalonia.AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        var ak = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!;
        if (vm) w.SetViewmodel(true);
        w.Select(ak);
        if (vm)
        {
            w.SetMode(BrowseMode.Gloves);
            w.Pick(w.FindCard(BrowseMode.Gloves, c => c.Skin is { PaintIndex: 10048 })!);
            w.SetMode(BrowseMode.Agents);
            w.Pick(w.FindCard(BrowseMode.Agents, c => c.Name.Contains("Ava"))!);
            SelfTest.Pump(() => w.ClipBox.ItemCount > 0, 30);
            Console.WriteLine($"clips without Blender: {w.ClipBox.ItemCount}, {w.ClipBox.SelectedItem}");
        }
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        Console.WriteLine($"slots without Blender: {w.SlotCount}");
        w.Set3D(true);
        var holo = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!;
        var gold = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Gold")!;
        w.TestSetSticker(1, holo);
        Console.WriteLine($"after the pick: mode {w.Mode}, view {w.StagePane.IsVisible}, selected {w.Stage.Selected}");
        w.TestSetSticker(2, gold);
        SelfTest.Pump(() => false, 1);
        int width = (int)w.Stage.Bounds.Width, height = (int)w.Stage.Bounds.Height;
        Console.WriteLine($"view {width} x {height}");
        if (Environment.GetEnvironmentVariable("CS2WS_MAP") is { } map) w.MapSwitch.SelectedIndex = int.Parse(map);
        using var off = new Offscreen(width, height);
        void P() => SelfTest.Pump(() => true, 0.01);
        w.TestStage(off, path + ".view.png", P);
        if (vm)
        {
            SelfTest.Pump(() => false, 1);
            w.CaptureRenderedFrame()?.Save(path);
            return 0;
        }
        var from = w.Stage.TestScreen(2)!.Value;
        Console.WriteLine($"sticker 2 at {from}");
        w.Stage.TestDrag(from, new Avalonia.Point(from.X + 60, from.Y + 14));
        w.TestStage(off, path + ".view.png", P);
        var at = w.Stage.TestScreen(2)!.Value;
        Console.WriteLine($"dragged by (60, 14); now at {at}; request {string.Join(" | ", w.BuildRequest().Stickers)}");
        // the same with real mouse events
        var o = w.Stage.TranslatePoint(new Point(0, 0), w)!.Value;
        void Drag(Point a, Point b, Avalonia.Input.MouseButton button = Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers mod = default)
        {
            w.MouseMove(a + o, mod);
            w.MouseDown(a + o, button, mod);
            var held = mod | (button == Avalonia.Input.MouseButton.Left ? Avalonia.Input.RawInputModifiers.LeftMouseButton : Avalonia.Input.RawInputModifiers.RightMouseButton);
            for (int i = 1; i <= 12; i++) { w.MouseMove(a + (b - a) * (i / 12.0) + o, held); SelfTest.Pump(() => true, 0.01); }
            w.MouseUp(b + o, button, mod);
            SelfTest.Pump(() => true, 0.01);
        }
        string At(int i) => w.BuildRequest().Stickers.ElementAtOrDefault(i)?.ToString() ?? "gone";
        var s1 = w.Stage.TestScreen(1)!.Value;
        Drag(s1, s1 + new Point(25, 5));
        w.TestStage(off, path + ".view.png", P);
        Console.WriteLine($"mouse drag by (25, 5): from {s1} to {w.Stage.TestScreen(1)}; selected {w.Stage.Selected}; {At(0)}");
        s1 = w.Stage.TestScreen(1)!.Value;
        Drag(s1 + new Point(27, -28), s1 + new Point(40, 0));
        Console.WriteLine($"corner drag: {At(0)}");
        w.TestStage(off, path + ".turned.png", P);
        w.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowRight, default);
        Console.WriteLine($"arrow key: {At(0)}");
        var eye = w.Stage.TestCamera;
        Drag(new Point(120, 480), new Point(320, 440));
        w.MouseWheel(new Point(400, 300) + o, new Avalonia.Vector(0, 2));
        Console.WriteLine($"orbit and wheel: {eye} -> {w.Stage.TestCamera}; selected after an empty drag {w.Stage.Selected}");
        w.TestStage(off, path + ".view.png", P);
        w.Stage.Selected = 1;
        w.KeyPressQwerty(Avalonia.Input.PhysicalKey.Delete, default);
        Console.WriteLine($"Delete: {w.BuildRequest().Stickers.Count} stickers left");
        w.Stage.ResetView();
        w.TestStage(off, path + ".view.png", P);
        var free = w.Stage.TestFree(1)!.Value;
        w.MouseMove(free + o); w.MouseDown(free + o, Avalonia.Input.MouseButton.Left); w.MouseUp(free + o, Avalonia.Input.MouseButton.Left);
        SelfTest.Pump(() => false, 0.2);
        Console.WriteLine($"click on the free slot: mode {w.Mode}, slot {w.ActiveSlot}, cards shown {w.CardList.IsVisible}");
        w.Pick(w.FindCard(BrowseMode.Stickers, c => c.Sub == "Foil")!);
        Console.WriteLine($"picked: view {w.StagePane.IsVisible}, selected {w.Stage.Selected}, {w.BuildRequest().Stickers.Count} stickers");
        w.TestStage(off, path + ".view.png", P);
        SelfTest.Pump(() => false, 1);
        w.CaptureRenderedFrame()?.Save(path);
        if (Environment.GetEnvironmentVariable("CS2WS_SEND") != null)
        {
            w.Stage.TestMove(1, -0.03, 0.012, 33);
            var req = w.BuildRequest();
            var send = Task.Run(() => SelfTest.TestLink().ImportSkin(req));
            SelfTest.Pump(() => send.IsCompleted, 120);
            Console.WriteLine("sent: " + send.GetAwaiter().GetResult());
            Console.WriteLine(string.Join(" | ", w.BuildRequest().Stickers));
        }
        return 0;
    }

    /// --find-sticker text : ids and names, for the stickers= option
    public static int FindSticker(string text)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        foreach (var s in Game.Catalog.Build(game).Stickers.Where(s => s.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(40)) Console.WriteLine($"{s.Id} {s.Name} {s.Material}");
        return 0;
    }

    /// --3d-fps : a real window for some seconds; turns the item, drags a sticker, the wear and the pattern, and measures every frame
    public static int Fps(string[] args)
    {
        bool vm = args.Contains("vm"), agents = args.Contains("agents");
        if (args.Contains("log")) { LiveLog.Start(); MainWindow.ShowLog = true; }         // with the log window open
        Program.BuildAvaloniaApp().AfterSetup(_ => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            var w = new MainWindow { ShowActivated = false };
            w.Show();
            await w.Ready;
            if (vm) w.SetViewmodel(true);
            if (agents)
            {
                w.SetWorkspace(2);
                w.Pick(w.FindCard(BrowseMode.Agents, c => c.Name.StartsWith("Cmdr. Davida"))!);
            }
            var item = args.FirstOrDefault(a => a.StartsWith("item="))?[5..];           // a grenade or the bomb instead of the AK
            if (args.FirstOrDefault(a => a.StartsWith("hat=")) is { } worn) w.TestHat = int.Parse(worn[4..]);
            w.Select(w.FindCard(BrowseMode.Skins, c => item != null ? c.Skin!.WeaponKey == item : c.Skin is { WeaponKey: "ak47", Name: "Case Hardened" })!);
            await Task.Delay(600);
            w.Set3D(true);
            foreach (var (n, sub) in new[] { (1, "Holo"), (2, "Gold"), (3, "Foil"), (4, "Glitter") })
                if (w.FindCard(BrowseMode.Stickers, c => c.Sub == sub) is { } st) w.TestSetSticker(n, st);
            if (args.Contains("all"))
            {
                w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Name == "Butane Buddy")!);
                w.StatTrakBox.IsChecked = w.NameTagBox.IsChecked = true;
                w.KillsBox.Value = 1234;
                w.NameTagText.Text = "Test";
                w.WetSlider.Value = 0.7;
                w.FrostSlider.Value = 1;
            }
            await Task.Delay(3000);
            Console.WriteLine($"{w.Stage.Info}; view {w.Stage.Bounds.Width:0} x {w.Stage.Bounds.Height:0} at scale {w.RenderScaling}");
            async Task Run(string name, double seconds, Action<double> step)
            {
                if (args.FirstOrDefault(a => a.StartsWith("only=")) is { } only && !name.Contains(only[5..])) return;
                w.Stage.FrameLog = new List<double>(8192);
                long before = GC.GetTotalAllocatedBytes(), here = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < seconds) { step(sw.Elapsed.TotalSeconds / seconds); await Task.Delay(8); }
                var f = w.Stage.FrameLog.Skip(3).Select(x => x * 1000).Order().ToList();
                w.Stage.FrameLog = null;
                Console.WriteLine($"   allocated {(GC.GetTotalAllocatedBytes() - before) / 1048576.0 / seconds:0.0} MB a second, {(GC.GetAllocatedBytesForCurrentThread() - here) / 1048576.0 / seconds:0.0} of it in the window's thread");
                if (f.Count == 0) { Console.WriteLine($"{name}: no frames"); return; }
                Console.WriteLine($"{name}: {f.Count / f.Sum() * 1000:0.0} FPS, median {f[f.Count / 2]:0.0} ms, 99% {f[(int)(f.Count * 0.99)]:0.0} ms, worst {f[^1]:0.0} ms, frames over 16.7 ms: {f.Count(x => x > 1000 / 60.0)} of {f.Count}");
            }
            if (agents)
            {
                foreach (var (i, id) in new[] { (0, 4550), (1, 5116), (2, 4598) }) w.TestPatch(i, id);
                w.TestSetSequence("Run Forward");
                w.TestAddClip("Reload");
                w.TestAddClip("Shoot, Running");
                w.TestAddClip("Shoot");
                await Task.Delay(1500);
                var every = w.TestWorldClips.Where(c => c.Other == "").ToList();
                int last;
                double t0 = args.FirstOrDefault(a => a.StartsWith("t=")) is { } tt ? F(tt[2..]) : 5;
                await Run("agent: four animations", t0, _ => { });
                await Run("agent: turning", t0, x => w.Stage.LookFrom((float)(x * 12), (float)Math.Sin(x * 9) * 0.5f));
                w.TestSetSequence("Defuse, Start");
                w.TestAddClip("Defuse");
                w.TestAddClip("Defuse, Crouching");
                await Task.Delay(1500);
                Console.WriteLine($"   {w.Stage.TestTools} parts of the multimeter and the bomb");
                await Run("agent: defusing", t0 * 2, x => w.Stage.LookFrom((float)(x * 6), 0.2f));
                last = 0;
                await Run("agent: to defusing and back", t0 * 2, x => { var i = (int)(x * 8); if (i != last) w.TestSetSequence((last = i) % 2 == 0 ? "Stand" : "Defuse"); });
                w.Stage.LookAtFace();
                await Run("agent: the face", t0, _ => { });
                w.Stage.ResetView();
                last = -1;
                await Run("agent: through the animations", t0 * 2, x => { var i = (int)(x * 24); if (i != last) w.TestUseClip(every[(last = i) * every.Count / 24].Name); });
                w.TestSetSequence("Stand");
                var who = w.TestShownAgents;
                last = -1;
                await Run("agent: through the agents", t0 * 2, x => { var i = (int)(x * 12); if (i != last) w.TestAgent(who[(last = i) * who.Count / 12]); });
                last = -1;
                var kinds = new[] { "awp", "deagle", "knife_butterfly", "c4", "molotov", "p90", "elite", "healthshot" };
                await Run("agent: through the weapons", t0 * 2, x => { var i = (int)(x * 8); if (i < 8 && i != last) w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin!.WeaponKey == kinds[last = i])!); });
                w.Close();
                Environment.Exit(0);
            }
            var slow = args.FirstOrDefault(a => a.StartsWith("t=")) is { } t ? F(t[2..]) : 4;
            if (vm) foreach (var c in args.FirstOrDefault(q => q.StartsWith("clips=")) is { } cl ? cl[6..].Replace('_', ' ').Split(',') : item == "molotov" ? new[] { "Pull Pin", "Throw Charge High", "Throw Charge Mid", "Throw Charge Low" } : item != null ? new[] { "Draw", "Inspect 1" } : ["Reload", "Shoot 1", "Draw"]) { w.TestAddClip(c); await Task.Delay(150); }
            if (args.FirstOrDefault(q => q.StartsWith("export=")) is { } dir)
            {
                // the 3D view while an export runs beside it
                w.TestExportTo(dir[7..]);
                foreach (var (i, size) in new[] { (1, "2K"), (2, "4K") })
                {
                    w.ExportSize.SelectedIndex = i;
                    var job = w.Export();
                    await Run($"turning while it exports with {size} textures", slow, x => { if (job.IsCompleted) job = w.Export(); w.Stage.LookFrom((float)(x * 12), (float)Math.Sin(x * 9)); });
                    await job;
                }
                w.Close();
                Environment.Exit(0);
            }
            await Run(vm ? "playing a sequence" : "standing still", slow, _ => { });
            if (vm) { await Run("trimming clips", slow, x => w.SeqCutEnd.Value = (int)(x * 20)); w.Stage.Play(true); }
            await Run("turning", slow, x => w.Stage.LookFrom((float)(x * 12), (float)Math.Sin(x * 9)));
            w.Stage.ResetView();
            await Run("dragging a sticker", slow, x => w.Stage.TestMove(1, 0.05 * Math.Sin(x * 20), 0.02 * Math.Cos(x * 20), x * 360 - 180));
            await Run("dragging the wear", slow, x => w.StageWear.Value = x * 0.8);
            await Run("changing the pattern", slow, x => w.StageSeed.Value = (int)(x * 60));
            if (args.Contains("all"))
            {
                await Run("dragging the charm", slow, x => w.Stage.PlaceCharm(6 + 4 * Math.Sin(x * 9), 2 + Math.Cos(x * 7)));
                await Run("changing its pattern", slow, x => w.CharmSeed.Value = (int)(x * 100000));
                await Run("counter and name", slow, x => { w.KillsBox.Value = (int)(x * 5000); w.NameTagText.Text = "Test " + (int)(x * 20); });
                await Run("frost", slow, x => w.FrostSlider.Value = x * 2);
                await Run("another charm", slow, x =>
                {
                    var i = (int)(x * 5);
                    var c = w.FindCard(BrowseMode.Charms, c => ((Game.Charm)c.Payload).Name == new[] { "Baby Karat T", "Dr. Brian", "Pocket AWP", "Flash Bomb", "Butane Buddy" }[Math.Min(i, 4)]);
                    if (c != null && w.Stage.Charm?.Id != ((Game.Charm)c.Payload).Id) w.TestSetCharm(c);
                });
                w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Payload is Game.Charm { Group: Game.Catalog.SlabGroup })!);
                w.Pick(w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!);             // a slab asks for its sticker next
                await Task.Delay(1500);
                Console.WriteLine($"   the slab holds {w.Stage.Charm?.SlabName}");
                await Run("a sticker slab, turning", slow, x => w.Stage.LookFrom((float)(x * 12), (float)Math.Sin(x * 9)));
                w.Stage.ResetView();
            }
            if (args.Contains("all"))
            {
                // items of an inventory, each with five stickers, a charm, a counter and a name tag
                var load = new List<double>();
                var opened = Stopwatch.StartNew();
                w.TestShowInventory(w.TestItems(60, 5, full: true));
                await Task.Delay(1500);
                int at = -1;
                await Run("through an inventory", slow * 2, x =>
                {
                    var i = (int)(x * Math.Min(16, w.TestInventory.Rows.Count));
                    if (i == at) return;
                    at = i;
                    var t0 = Stopwatch.GetTimestamp();
                    w.PickFromInventory(w.TestInventory.Rows[i]);
                    load.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                });
                await Run("scrolling an inventory", slow, x => w.TestInventory.ScrollTop = x * 3000);
            }
            if (args.Contains("gloves"))
            {
                // gloves on their own
                var pairs = w.FindCards(BrowseMode.Gloves).ToList();
                w.Select(pairs[3]);
                await Task.Delay(1500);
                await Run("gloves, turning", slow, x => w.Stage.LookFrom((float)(x * 12), (float)Math.Sin(x * 9)));
                await Run("gloves, wear", slow, x => w.WearSlider.Value = 0.06 + x * 0.7);
                await Run("gloves, pattern", slow, x => w.SeedBox.Value = (int)(x * 60));
                await Run("gloves, frost", slow, x => w.FrostSlider.Value = x * 2);
                await Run("other gloves", slow * 2, x => { var c = pairs[(int)(x * 11) * 8 % pairs.Count]; if (w.Selected != c) w.Select(c); });
            }
            int many = args.FirstOrDefault(a => a.StartsWith("n=")) is { } count ? int.Parse(count[2..]) : 8;
            await Run("changing the skin", slow * 2, x =>
            {
                var i = (int)(x * many);
                var all = w.Shown.Where(c => c.Skin is { IsGloves: false, IsVanilla: false }).ToList();
                if (i * 37 < all.Count && w.Selected != all[i * 37])
                {
                    var t0 = Stopwatch.StartNew();
                    w.Select(all[i * 37]);
                    Console.WriteLine($"   select {all[i * 37].Skin!.FullName}: {t0.Elapsed.TotalMilliseconds:0.0} ms");
                }
            });
            w.Close();
            Environment.Exit(0);
        })).StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    /// --tile-test out-prefix : one click and double click on the viewmodel tiles, in both tabs, with real mouse events
    public static int Tiles(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0;
        void Check(string what, bool ok) { if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        bool Click(int tile, int times, Func<bool> until, string on = "")
        {
            SelfTest.Pump(() => false, 0.7);            // not the second half of an earlier double click
            var b = w.TestTileRow.OfType<Border>().Where(x => x.Classes.Contains("tile")).ElementAt(tile);
            var p = on == "x" ? b.TranslatePoint(new Point(b.Bounds.Width - 11, 12), w)!.Value : b.TranslatePoint(new Point(60, 70), w)!.Value;
            w.MouseMove(p);
            for (int i = 0; i < times; i++) { w.MouseDown(p, Avalonia.Input.MouseButton.Left); w.MouseUp(p, Avalonia.Input.MouseButton.Left); }
            SelfTest.Pump(until, 6);
            return until();
        }
        string State() => $"[mode {w.Mode}, 3D {w.StagePane.IsVisible}, list {w.CardList.IsVisible}, weapon fields {w.WearSection.IsVisible}, glove fields {w.GloveProps.IsVisible}, title {w.DetailName.Text}]";
        w.SetViewmodel(true);
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "bayonet", PaintIndex: 415 })!);
        Check($"doppler starts at 0.0: {w.WearSlider.Value}", w.WearSlider.Value == 0);
        w.SetMode(BrowseMode.Gloves);
        w.Pick(w.FindCard(BrowseMode.Gloves, c => c.Skin is { PaintIndex: 10033 })!);
        Check($"gloves start at 0.06: {w.GloveWearField.Value}", Math.Abs(w.GloveWearField.Value - 0.06) < 1e-9);
        foreach (var in3D in new[] { false, true })
        {
            w.SetMode(BrowseMode.Skins);
            w.Set3D(in3D);
            var tab = in3D ? "3D View" : "Browse";
            { var hit = Click(2, 1, () => w.Mode == BrowseMode.Gloves && w.CardList.IsVisible); Check($"{tab}: one click on the gloves opens the glove browser {State()}", hit); }
            w.Pick(w.FindCard(BrowseMode.Gloves, c => c.Skin is { PaintIndex: 10048 })!);
            Check($"{tab}: after the pick the tab is the same {State()}", w.StagePane.IsVisible == in3D && w.Mode == BrowseMode.Skins);
            { var hit = Click(0, 2, () => w.WearSection.IsVisible && w.StagePane.IsVisible == in3D && w.Mode == BrowseMode.Skins); Check($"{tab}: double click on the weapon shows its properties {State()}", hit); }
            { var hit = Click(2, 2, () => w.GloveProps.IsVisible && w.StagePane.IsVisible == in3D && w.Mode == BrowseMode.Skins); Check($"{tab}: double click on the gloves shows theirs {State()}", hit); }
            w.CaptureRenderedFrame()?.Save($"{path}_{(in3D ? "3d" : "browse")}_gloves.png");
            { var hit = Click(0, 1, () => w.Mode == BrowseMode.Skins && w.CardList.IsVisible && (!in3D || w.PickHeader.IsVisible)); Check($"{tab}: one click on the weapon shows the weapon list {State()}", hit); }
            w.Pick(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!);
            Check($"{tab}: after the pick the tab is the same {State()}; redline starts at {w.WearSlider.Value}", w.StagePane.IsVisible == in3D && Math.Abs(w.WearSlider.Value - 0.1) < 1e-9 && !w.PickHeader.IsVisible);
            w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "bayonet", PaintIndex: 415 })!);
        }
        Click(0, 1, () => w.PickHeader.IsVisible);
        w.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, default);
        Check($"Esc goes back to the view {State()}", w.StagePane.IsVisible);
        var seeds = new HashSet<double>();
        for (int i = 0; i < 4; i++) { w.StageGloveDice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); seeds.Add(w.StageGloveSeed.Value); }
        Check($"random glove patterns: {string.Join(", ", seeds)}", seeds.Count > 1 && w.StageGloveDice.IsEffectivelyVisible);
        { var hit = Click(2, 1, () => w.Mode == BrowseMode.Skins && w.StagePane.IsVisible && !w.GlovePanel.IsVisible, "x"); Check($"the cross takes the gloves off and opens nothing {State()}", hit); }
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    /// --seq-test out.png : the sequencer with real mouse events
    public static int Seq(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        w.SetViewmodel(true);
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Case Hardened" })!);
        w.SetMode(BrowseMode.Gloves);
        w.Pick(w.FindCard(BrowseMode.Gloves, c => c.Skin is { PaintIndex: 10048 })!);
        SelfTest.Pump(() => w.ClipBox.ItemCount > 0, 30);
        w.Set3D(true);
        SelfTest.Pump(() => false, 0.5);
        using var off = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
        void P() => SelfTest.Pump(() => true, 0.01);
        w.TestStage(off, path + ".view.png", P);
        int bad = 0;
        void Check(string what, bool ok) { if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        string List() => string.Join(" | ", w.TestSequence.Select(e => $"{e.Clip} x{e.Repeat} speed {e.Speed} fade {e.Blend} hold {e.Hold} cut {e.CutStart}/{e.CutEnd}"));
        SelfTest.Pump(() => w.SeqBar.Plan != null, 5);
        Check($"starts with one clip: {List()}", w.TestSequence.Count == 1 && !w.BuildViewmodelRequest().Sequence.Any());
        void Add(string n) { w.TestAddClip(n); SelfTest.Pump(() => w.SeqBar.Plan?.Parts.Count == w.TestSequence.Count, 5); }
        Add("Reload");
        Add("Shoot 1");
        Check($"two more: {List()}", w.TestSequence.Count == 3 && w.SeqBar.Plan!.Parts.Count == 3);
        double X(double t) => 8 + t / w.SeqBar.Plan!.Length * (w.SeqBar.Bounds.Width - 16);
        void Drag(double x0, double y, double x1)
        {
            SelfTest.Pump(() => false, 0.6);
            var o = w.SeqBar.TranslatePoint(new Point(0, 0), w)!.Value;
            w.MouseMove(new Point(x0, y) + o);
            w.MouseDown(new Point(x0, y) + o, Avalonia.Input.MouseButton.Left);
            for (int i = 1; i <= 10; i++) { w.MouseMove(new Point(x0 + (x1 - x0) * i / 10, y) + o, Avalonia.Input.RawInputModifiers.LeftMouseButton); P(); }
            w.MouseUp(new Point(x1, y) + o, Avalonia.Input.MouseButton.Left);
            P();
        }
        Drag(X(1), 8, X(2));
        Check($"ruler: the time is {w.Stage.Time:0.00} and it stopped", Math.Abs(w.Stage.Time - 2) < 0.02 && !w.Stage.Playing);
        var part = w.SeqBar.Plan!.Parts[0];
        double len = w.SeqBar.Plan.Length;
        Drag(X(part.Start) + 2, 45, X(part.Start + 1) + 2);
        Check($"left end in by a second: {List()}", w.TestSequence[0].CutStart is >= 29 and <= 31);
        part = w.SeqBar.Plan.Parts[2];
        Drag(X(part.End) - 2, 45, X(part.End - 0.2) - 2);
        Check($"right end in: {List()}", w.TestSequence[2].CutEnd > 3);
        part = w.SeqBar.Plan.Parts[2];
        Drag(X(part.End) - 2, 45, X(part.End) + 6);
        Check($"right end out again: {List()}", w.TestSequence[2].CutEnd < 6);
        part = w.SeqBar.Plan.Parts[1];
        Drag(X((part.Start + part.Blend + part.End) / 2), 45, X((part.Start + part.Blend + part.End) / 2) + 1);       // a click selects
        Check($"click selects the second: field shows {w.SeqClip.SelectedItem}", w.SeqBar.Selected == 1 && (string?)w.SeqClip.SelectedItem == "Reload");
        Drag(X(part.Start + part.Blend), 21, X(part.Start + part.Blend + 0.4));
        Check($"fade dot: {List()}", w.TestSequence[1].Blend is > 0.4 and < 0.6);
        w.SeqHold.Value = 0.5;
        w.SeqSpeed.Value = 1.5;
        Check($"fields: {List()}", w.TestSequence[1] is { Hold: 0.5, Speed: 1.5 });
        w.TestStage(off, path + ".view.png", P);
        w.CaptureRenderedFrame()?.Save(path);
        if (Environment.GetEnvironmentVariable("CS2WS_SEND") != null)
        {
            var req = w.BuildViewmodelRequest();
            var send = Task.Run(() => SelfTest.TestLink().ImportViewmodel(req));
            SelfTest.Pump(() => send.IsCompleted, 60);
            Console.WriteLine("sent: " + send.GetAwaiter().GetResult());
            return bad;
        }
        part = w.SeqBar.Plan.Parts[1];
        Drag(X((part.Start + part.End) / 2), 45, X(0.1));
        Check($"moved to the front: {List()}", w.TestSequence[0].Clip == "Reload");
        Check($"sent to Blender: clip {w.BuildViewmodelRequest().Clip}, {w.BuildViewmodelRequest().Sequence.Count} entries", w.BuildViewmodelRequest().Sequence.Count == 3);
        w.SeqBar.Focus();
        w.KeyPressQwerty(Avalonia.Input.PhysicalKey.Delete, default);
        Check($"Delete: {List()}", w.TestSequence.Count == 2 && w.TestSequence.All(e => e.Clip != "Reload"));
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "m4a4", IsVanilla: false })!);
        SelfTest.Pump(() => w.TestSequence.Count > 0 && w.TestSequence[0].Path.Contains("m4"), 15);
        Check($"another weapon: {List()} {w.TestSequence[0].Path}", w.TestSequence.Count >= 1 && w.TestSequence.All(e => e.Path.Length > 0));
        w.KeyPressQwerty(Avalonia.Input.PhysicalKey.Space, default);
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    /// --props-test out-prefix : the properties stay open above a single weapon in 3D
    public static int Props(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0;
        void Check(string what, bool ok) { if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        string State() => $"[3D {w.StagePane.IsVisible}, wear {w.WearSection.IsVisible}, fields {w.Fields.IsVisible}, side panel {w.StageSide.IsVisible} (sticker {w.PlacePanel.IsVisible}, finish {w.FinishPanel.IsVisible}), view {w.Stage.Bounds.Width:0} x {w.Stage.Bounds.Height:0}]";
        void Shot(string name)
        {
            SelfTest.Pump(() => false, 0.4);
            using var off = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
            w.TestStage(off, path + ".view.png", () => SelfTest.Pump(() => true, 0.01));
            w.CaptureRenderedFrame()?.Save($"{path}_{name}.png");
        }
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "knife_karambit", PaintIndex: 418 })!);
        w.Set3D(true);
        w.MapSwitch.SelectedIndex = 1;
        SelfTest.Pump(() => false, 0.4);
        Check($"knife: properties open in 3D {State()}", w.StagePane.IsVisible && w.WearSection.IsVisible && w.Fields.IsVisible && !w.StageSide.IsVisible);
        Shot("knife");
        w.Width = 1180;
        w.Height = 720;
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!);
        SelfTest.Pump(() => w.SlotCount > 0, 20);
        SelfTest.Pump(() => false, 0.4);
        Check($"gun in the smallest window: properties open {State()}", w.WearSection.IsVisible && w.PlacePanel.IsVisible && !w.FinishPanel.IsVisible && w.Stage.Bounds.Height > 150);
        w.TestOpenSlot(1);
        Check($"picking a sticker folds it {State()}", !w.WearSection.IsVisible);
        w.Pick(w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!);
        Check($"and after the pick it is open again {State()}", w.StagePane.IsVisible && w.WearSection.IsVisible);
        w.TestCompact(true);
        Check($"folded by hand: wear and pattern move beside the view {State()}", !w.WearSection.IsVisible && w.FinishPanel.IsVisible);
        w.TestCompact(false);
        w.SetViewmodel(true);
        Check($"viewmodel: closed until the double click {State()}", w.StagePane.IsVisible && !w.WearSection.IsVisible && w.FinishPanel.IsVisible);
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    /// --sidebar-test out-prefix : pictures of the sidebar's lists, and every name that doesn't fit
    public static int SidebarLists(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        void Look(string name, bool shot)
        {
            SelfTest.Pump(() => false, shot ? 1.5 : 0.1);
            foreach (var t in w.Sidebar.TestCut()) Console.WriteLine($"{name}: \"{t}\" doesn't fit");
            if (shot) w.CaptureRenderedFrame()?.Save($"{path}_{name}.png");
        }
        foreach (var c in new[] { "All", "Pistols", "SMGs", "Rifles", "Heavy", "Knives", "Gloves" }) { w.TestFilter(c, ""); Look(c, c is "Rifles" or "Knives"); }
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!);
        w.SetMode(BrowseMode.Stickers); Look("stickers", true);
        w.SetMode(BrowseMode.Charms); Look("charms", false);
        w.SetMode(BrowseMode.Skins);
        w.SetViewmodel(true);
        w.SetMode(BrowseMode.Gloves); Look("glove types", false);
        return 0;
    }

    /// --edge-test : stickers dragged far off in every direction stay on the weapon, for every weapon, model and slot
    public static int Edges()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        int bad = 0, n = 0;
        double worst = 0, build = 0;
        foreach (var w in cat.Skins.Where(s => s.IsVanilla && Game.WeaponModels.TakesStickers(s.WeaponKey)))
            foreach (var legacy in new[] { false, true })
            {
                var s = loader.Build(new SceneRequest(w.WeaponKey, 0, 0, 0.1f, legacy, false));
                var sw = Stopwatch.StartNew();
                _ = new StickerSurface(s.StickerMesh!, _ => null);
                build = Math.Max(build, sw.Elapsed.TotalMilliseconds);
                var low = new List<string>();
                foreach (var slot in loader.Slots(w.WeaponKey, legacy))
                {
                    var p = new StickerPlace(0, 0.5f + slot.X, 0.5f + slot.Y, slot.Scale, slot.Rotation, 0);
                    float there = s.Surface!.Visible(p), least = Math.Min(0.25f, there * 0.6f);
                    if (there < 0.5f) low.Add($"{slot.Index}: {there:0.00}");
                    for (int d = 0; d < 16; d++)
                    {
                        var goal = new Vector2(p.X + MathF.Cos(d * MathF.Tau / 16) * 0.8f, p.Y + MathF.Sin(d * MathF.Tau / 16) * 0.8f);
                        sw.Restart();
                        var c = s.Surface.Move(p, goal, least);
                        var lost = p with { X = goal.X, Y = goal.Y };
                        var back = s.Surface.Move(lost, goal, least);
                        worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds);
                        n++;
                        if (s.Surface.Visible(p with { X = c.X, Y = c.Y }) < least) { bad++; Console.WriteLine($"{w.WeaponName} {legacy} slot {slot.Index}: lost in direction {d}"); }
                        if (s.Surface.Visible(p with { X = back.X, Y = back.Y }) < least) { bad++; Console.WriteLine($"{w.WeaponName} {legacy} slot {slot.Index}: a lost one doesn't come back"); }
                    }
                }
                if (low.Count > 0) Console.WriteLine($"{w.WeaponName} {(legacy ? "legacy" : "cs2")}: slots beside the surface {string.Join(", ", low)}");
            }
        Console.WriteLine($"{n} drags, {bad} problems; slowest {worst:0.0} ms, reading a surface at most {build:0} ms");
        return bad;
    }

    /// --3d-meshes model [model...] : the meshes of models, in the normal and the Perfect World version
    public static int Meshes(string[] paths)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        foreach (var path in paths)
            foreach (var pw in new[] { false, true })
            {
                if (pw && !game.HasPerfectWorldVersion(path + "_c")) continue;
                var m = GameModel.Load(game, path, pw);
                foreach (var n in m.MeshNames)
                {
                    var d = m.Mesh(n);
                    Console.WriteLine($"{(pw ? "PW " : "")}{path} / {n}: {d.Vertices.Length} vertices, {d.Indices.Length / 3} triangles, {d.Min} to {d.Max}; {string.Join(", ", d.Parts.Select(p => $"{p.Material[(p.Material.LastIndexOf('/') + 1)..]} {p.Count / 3}"))}; bones {d.BoneNames.Length}");
                }
                Console.WriteLine("   bones: " + string.Join(" ", m.BoneNames.Take(60)));
                Console.WriteLine("   attachments: " + string.Join(" ", m.Attachments().Select(a => $"{a.Key}({a.Value.Bone})")));
            }
        return 0;
    }

    /// --extra-test out-prefix : the extra sticker of guns with four slots and the note about six stickers
    public static int Extra(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0;
        void Check(string what, bool ok) { if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        List<Border> Tiles() => w.TestTileRow.OfType<Border>().Where(x => x.Classes.Contains("tile")).ToList();
        string Title(Border b) => ((b.Child as Grid)!.Children[0] as Grid)!.Children.OfType<TextBlock>().First().Text!;
        Border? Find(string t) => Tiles().FirstOrDefault(x => Title(x) == t);
        void Gun(string key) { w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { IsVanilla: true } s && s.WeaponKey == key)!); SelfTest.Pump(() => false, 1.2); }
        var holo = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!;
        var gold = w.FindCard(BrowseMode.Stickers, c => c.Sub == "Gold")!;
        foreach (var vm in new[] { false, true })
        {
            var m = vm ? "viewmodel" : "single";
            w.SetViewmodel(vm);
            Gun("ak47");
            w.Set3D(true);
            SelfTest.Pump(() => false, 0.5);
            var tile = Find("Extra Sticker");
            Check($"{m}: ak47 has the tile", tile != null);
            if (tile == null) continue;
            tile.BringIntoView();
            SelfTest.Pump(() => false, 0.3);
            var pt = tile.TranslatePoint(new Point(60, 60), w)!.Value;
            w.MouseMove(pt); w.MouseDown(pt, Avalonia.Input.MouseButton.Left); w.MouseUp(pt, Avalonia.Input.MouseButton.Left);
            SelfTest.Pump(() => w.Mode == BrowseMode.Stickers, 3);
            Check($"{m}: a click opens the stickers: {w.PickTitle.Text}", w.Mode == BrowseMode.Stickers);
            w.Pick(holo);
            SelfTest.Pump(() => false, 1);
            Check($"{m}: picked, back in the view and selected", w.StagePane.IsVisible && w.Stage.Selected == -100 && w.PlaceName.Text!.StartsWith("Extra Sticker"));
            for (int i = 1; i <= 4; i++) w.TestSetSticker(i, gold);
            w.Stage.TestMove(-100, 0.05, 0.01, 20);
            var r = w.BuildRequest();
            Check($"{m}: five stickers are sent: {string.Join(", ", r.Stickers.Select(x => $"{x.Slot} {x.OffsetX} {x.OffsetY} {x.Rotation}"))}", r.Stickers.Count == 5 && r.Stickers[4].OffsetX == 0.05);
            var box = ((Find("Extra Sticker")!.Child as Grid)!.Children[^1] as Grid)!.Children.OfType<ComboBox>().First();
            Check($"{m}: choices {string.Join(", ", box.Items)}", box.ItemCount == 4);
            box.SelectedIndex = 2;
            SelfTest.Pump(() => false, 0.3);
            r = w.BuildRequest();
            Check($"{m}: moved to slot 3: {r.Stickers[4].Slot} {r.Stickers[4].OffsetX}", r.Stickers[4].Slot == r.Stickers[2].Slot);
            using (var off = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height)) w.TestStage(off, path + ".view.png", () => SelfTest.Pump(() => true, 0.01));
            w.CaptureRenderedFrame()?.Save($"{path}_{m}.png");
            Gun("glock");
            Check($"{m}: on the Glock it stays on slot 3", w.BuildRequest().Stickers is { Count: 5 } g && g[4].Slot == g[2].Slot);
            Gun("m4a1_silencer");
            Check($"{m}: the M4A1-S has none ({Tiles().Count} tiles)", Find("Extra Sticker") == null && w.BuildRequest().Stickers.Count == 4 && !w.SlotLimitNote.IsVisible);
            Gun("mp5sd");
            w.TestSetSticker(5, gold);
            SelfTest.Pump(() => false, 0.3);
            Check($"{m}: mp5 with five, no note", w.BuildRequest().Stickers.Count == 5 && !w.SlotLimitNote.IsVisible && Find("Extra Sticker") == null);
            w.TestSetSticker(6, gold);
            SelfTest.Pump(() => false, 0.3);
            Check($"{m}: mp5 with six, the note shows", w.BuildRequest().Stickers.Count == 6 && w.SlotLimitNote.IsEffectivelyVisible);
            w.CaptureRenderedFrame()?.Save($"{path}_{m}_mp5.png");
            w.Stage.Selected = 6;
            w.PlaceRemove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            SelfTest.Pump(() => false, 0.3);
            Check($"{m}: one taken off, the note is gone", !w.SlotLimitNote.IsVisible && w.BuildRequest().Stickers.Count == 5);
            // a sticker dragged off the gun
            Gun("ak47");
            w.Stage.TestMove(1, 0.9, 0.9, 0);
            Check($"{m}: dragged far off it still shows ({w.Stage.TestVisible(1):0.00})", w.Stage.TestVisible(1) > 0.1f);
        }
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    /// --charm-survey : what the game's cloth data of every charm is made of
    public static int CharmSurvey()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var kinds = new Dictionary<string, List<string>>();
        foreach (var c in cat.Charms)
        {
            using var r = Kv.Open(game, c.Model);
            if (r == null) { Console.WriteLine($"{c.Name}: no model {c.Model}"); continue; }
            var m = GameModel.Load(game, c.Model);
            var phys = r.Blocks.FirstOrDefault(b => b.Type == ValveResourceFormat.BlockType.PHYS);
            var kv = phys switch { ValveResourceFormat.ResourceTypes.BinaryKV3 k => k.Data, ValveResourceFormat.ResourceTypes.KeyValuesOrNTRO n => n.Data, _ => null };
            var fe = kv.Get("m_pFeModel");
            string sig = fe == null ? $"no cloth ({phys?.GetType().Name})" : string.Join(" ", fe.Values is null ? [] : fe.Keys.Where(k => fe.Get(k) is { IsArray: true, Count: > 0 } && !k.StartsWith("m_Simd") && !k.StartsWith("m_Tree")).Select(k => $"{k[2..]}:{fe.Get(k)!.Count}"));
            sig = $"nodes {fe.Num("m_nNodeCount")} static {fe.Num("m_nStaticNodes")} driven {fe.Num("m_nFirstPositionDrivenNode")} it {fe.Num("m_nExtraIterations")} bones [{string.Join(",", m.BoneNames)}] " + sig;
            (kinds.TryGetValue(sig, out var l) ? l : kinds[sig] = new()).Add(c.Name);
        }
        foreach (var (k, l) in kinds.OrderByDescending(x => x.Value.Count)) Console.WriteLine($"{l.Count} x {string.Join(" / ", l.Take(3))}\n     {k}");
        foreach (var key in new[] { "ak47", "glock", "awp" })
        {
            var m = GameModel.Load(game, Game.WeaponModels.ModelPath(game, key)!);
            string Dump(ValveKeyValue.KVObject o) => o.IsArray ? "[" + string.Join(", ", Kv.Items(o).Select(Dump)) + "]" : o.IsCollection ? "{" + string.Join(", ", o.Keys.Select(k => k + "=" + Dump(o.Get(k)!))) + "}" : o.ToString();
            Console.WriteLine($"{key} KeychainMarkup: {(m.KeyValues.Get("KeychainMarkup") is { } km ? Dump(km) : "none")}");
            Console.WriteLine($"{key}: keys {string.Join(", ", m.KeyValues!.Keys)}; attachments {string.Join(", ", m.Attachments().Select(a => $"{a.Key} {a.Value.Bone} {a.Value.Place.Translation}").Where(a => a.Contains("key") || a.Contains("stat") || a.Contains("name")))}");
        }
        return 0;
    }

    /// <summary>As on Wayland, where nothing held the view back: as many pictures as the card takes. They mustn't get smaller for it,
    /// and must when the card really needs too long.</summary>
    public static int Pace()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var catalog = Game.Catalog.Build(game);
        int bad = 0;
        foreach (var (w, h, heavy, before) in new[] { (1, 1, false, false), (1188, 551, false, false), (1853, 706, false, false), (1188, 551, false, true), (7680, 4320, true, false) })
        {
            Renderer.Behind = before ? 0 : 15;          // 0: how it was judged before
            using var off = new Offscreen(w, h);
            var r = new Renderer(off.Gl);
            r.Prepare();
            r.SetStudio(Studio.Build());
            var loader = new SceneLoader(game, catalog, Renderer.Formats(off.Gl));
            r.SetScene(loader.Build(new SceneRequest("ak47", 282, 1, 0.1f, false, false)));
            var eye = new Vector3(0, 40, 0);
            var view = new FrameView { View = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitZ), Projection = Cam.Perspective(0.6f, w / (float)h, 0.5f, 500), Model = Matrix4x4.Identity, Eye = eye, Stickers = [], Outlines = [], Wear = 0.1f };
            var until = Stopwatch.StartNew();
            while ((r.Current == null || !r.Settled || r.Loading) && until.Elapsed.TotalSeconds < 20) { r.Render(off.Fbo, w, h, view); off.Gl.Finish(); }
            float least = 1;
            int n = 0, changes = 0;
            float was = r.Scale;
            for (var sw = Stopwatch.StartNew(); sw.Elapsed.TotalSeconds < 6; n++)
            {
                for (int k = 0; k < (heavy ? 12 : 1); k++) r.Render(off.Fbo, w, h, view);
                if (r.Scale != was) { changes++; was = r.Scale; }
                least = Math.Min(least, r.Scale);
            }
            bool ok = heavy || before || least == 1 && changes == 0;
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {w} x {h}: {n / 6} pictures a second, scale at least {least:0.00}, changed {changes} times{(before ? " (the old way, to compare)" : heavy ? " (only to see that it still reacts)" : "")}");
        }
        Renderer.Behind = 15;
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    /// --charm-areas : where each weapon lets charms hang, and which way those areas face
    public static int CharmAreas()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        foreach (var key in Game.Catalog.Build(game).Weapons.Select(x => x.Key).Distinct().Order())
        {
            if (Game.WeaponModels.ModelPath(game, key) is not { } path) continue;
            var m = GameModel.Load(game, path);
            string Dump(ValveKeyValue.KVObject o) => o.IsArray ? "[" + string.Join(", ", Kv.Items(o).Select(Dump)) + "]" : o.IsCollection ? "{" + string.Join(", ", o.Keys.Select(k => k + "=" + Dump(o.Get(k)!))) + "}" : o.ToString() ?? "";
            foreach (var (name, a) in m.Attachments().Where(a => a.Key.StartsWith("keychain")))
                Console.WriteLine($"{key,-14} attachment {name} on {a.Bone} at {a.Place.Translation}, X {Vector3.TransformNormal(Vector3.UnitX, a.Place)}, Y {Vector3.TransformNormal(Vector3.UnitY, a.Place)}, Z {Vector3.TransformNormal(Vector3.UnitZ, a.Place)}");
            foreach (var a in m.KeyValues.List("KeychainMarkup"))
            {
                var c = a.Floats("Corners");
                if (c.Length < 12) { Console.WriteLine($"{key} corners {c.Length}"); continue; }
                Vector3 At(int i) => new(c[i * 3], c[i * 3 + 1], c[i * 3 + 2]);
                var n = Vector3.Normalize(Vector3.Cross(At(1) - At(0), At(2) - At(0)));
                var o = Vector3.Normalize(Vector3.Cross(At(3) - At(1), At(2) - At(1)));
                Console.WriteLine($"{key,-14} {(a.Bool("LegacyModel") ? "legacy" : "cs2   ")} {a.Str("BoneName"),-16} faces ({n.X,5:0.00} {n.Y,5:0.00} {n.Z,5:0.00}) ({o.X,5:0.00} {o.Y,5:0.00} {o.Z,5:0.00}) size {(At(1) - At(0)).Length():0.00} x {(At(2) - At(0)).Length():0.00} middle {(At(0) + At(1) + At(2) + At(3)) / 4}  {string.Join(" ", a.Keys.Where(k => k is not ("Corners" or "BoneName" or "LegacyModel")).Select(k => k + "=" + Dump(a.Get(k)!)))}");
            }
        }
        return 0;
    }

    /// --charm-tilt weapon legacy charm : how a charm hangs at the default place, on the gun, without the lean and with no gun at all
    public static int CharmTilt(string[] a)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        var s = loader.Build(new SceneRequest(a[0], 0, 0, 0.1f, a[1] == "1", false));
        var (at, facing) = (s.Charms.Point, s.Charms.Out);
        var map = s.Side!.Map(at, facing)!;
        var o = map.On(at);
        Console.WriteLine($"{a[0]} at {at:0.00} facing {facing:0.00}; the gun beside it, in inches out of the charm's place (rows: down from it, columns: along)");
        for (float z = 0.4f; z > -3; z -= 0.2f) Console.WriteLine($"  {z,5:0.0}: " + string.Join(" ", Enumerable.Range(-5, 11).Select(i => map.Depth(o + new Vector3(i * 0.2f, 0, z), 0.01f, -99) is var d && d < -50 ? "    ." : $"{d,5:0.00}")));
        foreach (var name in a[2..])
        {
            var c = cat.Charms.First(x => x.Name.Contains(name.Replace('_', ' ')));
            var cloth = loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false)).Cloth!;
            Console.WriteLine($"{c.Name}: joints {string.Join("; ", cloth.Joints.Select(j => $"at {j.At:0.00} axis {j.Axis:0.0} {j.Low * 57.3f:0}..{j.High * 57.3f:0}"))}, middle {cloth.Middle:0.00}, balls {string.Join(" ", cloth.Body.Where(i => cloth.Radius[i] > 0).Select(i => $"{cloth.Rest[i]:0.00}r{cloth.Radius[i]:0.00}"))}");
            foreach (var (what, side, stiff) in new[] { ("on the gun", map, false), ("without the lean", map, true), ("no gun", null, true) })
            {
                CharmCloth.TestStiff = stiff;
                var w = new CharmSwing(cloth);
                w.RestOn(side, at);
                w.Reset(CharmArea.Frame(at, facing));
                var mid = Vector3.Transform(cloth.Middle, w.Bones[2]);
                var up = Vector3.TransformNormal(Vector3.UnitZ, w.Bones[2]);
                Console.WriteLine($"   {what,-17} lean {(side != null ? cloth.Lean(map, o) * 57.3f : 0),5:0.0}  the middle {mid:0.00}, the body stands {MathF.Atan2(up.Y, up.Z) * 57.3f:0} degrees; ring {MathF.Atan2(Vector3.TransformNormal(Vector3.UnitZ, w.Bones[1]).Y, Vector3.TransformNormal(Vector3.UnitZ, w.Bones[1]).Z) * 57.3f:0}");
            }
        }
        CharmCloth.TestStiff = false;
        return 0;
    }

    /// --charm-stand : how far every charm stands off at the default place of every gun, with every ball touching it as before, now, and with no gun
    public static int CharmStand(string file = "")
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        var every = cat.Charms.GroupBy(c => c.Model).Select(g => g.First()).Select(c => (c.Name, Cloth: loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false)).Cloth)).Where(x => x.Cloth is { Joints.Length: 3 }).ToList();
        CharmCloth.TestAllBalls = true;
        var all0 = cat.Charms.GroupBy(c => c.Model).Select(g => g.First()).Select(c => (c.Name, Cloth: CharmCloth.Load(game, c.Model))).Where(x => x.Cloth is { Joints.Length: 3 }).ToList();
        CharmCloth.TestAllBalls = false;
        var guns = cat.Weapons.Select(x => x.Key).Distinct().Where(Game.WeaponModels.TakesCharm).Order().SelectMany(k => new[] { false, true }.Select(l => (Key: k, Legacy: l, Scene: loader.Build(new SceneRequest(k, 0, 0, 0.1f, l, false))))).Where(x => !x.Legacy || x.Scene.Charms.Areas.Count > 0).ToList();
        var all = new System.Collections.Concurrent.ConcurrentDictionary<(string Gun, string Charm), (float Tilt, float Deep, float Speed)[]>();
        for (int mode = 0; mode < 3; mode++)
        {
            int m = mode;
            Parallel.ForEach(guns, g =>
            {
                var (at, facing) = (g.Scene.Charms.Point, g.Scene.Charms.Out);
                var map = g.Scene.Side!.Map(at, facing)!;
                foreach (var (name, cloth) in m == 0 ? all0 : every)
                {
                    var w = new CharmSwing(cloth!);
                    w.RestOn(m == 2 ? null : map, at);
                    var place = CharmArea.Frame(at, facing);
                    w.Reset(place);
                    for (int i = 0; i < 90; i++) w.Move(place, 1 / 60f);
                    var up = Vector3.TransformNormal(Vector3.UnitZ, w.Bones[2]);
                    float deep = cloth!.Body.Where(i => cloth.Radius[i] > 0).Select(i => map.Push(map.On(at) + Vector3.Transform(cloth.Rest[i], w.Bones[2]), cloth.Radius[i], map.On(at).Y)).DefaultIfEmpty(0).Max();
                    all.GetOrAdd(($"{g.Key} {(g.Legacy ? "legacy" : "cs2")}", name), _ => new (float, float, float)[3])[m] = (-MathF.Atan2(up.Y, up.Z) * 57.3f, deep, w.Speed);
                }
            });
        }
        if (file.Length > 0) File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(all.ToDictionary(x => x.Key.Gun + "|" + x.Key.Charm, x => new[] { x.Value[0].Tilt, x.Value[1].Tilt, x.Value[1].Deep, x.Value[0].Deep, x.Value[1].Speed })));
        Console.WriteLine($"{every.Count} charm models on {guns.Count} guns; how far the body tips away from the gun, in degrees: with every ball, now, with no gun; how deep it is in the gun now");
        foreach (var g in all.GroupBy(x => x.Key.Gun).OrderByDescending(g => g.Average(x => x.Value[0].Tilt - x.Value[1].Tilt)))
        {
            float Mid(Func<(float Tilt, float Deep, float Speed)[], float> f) => g.Select(x => f(x.Value)).Order().ElementAt(g.Count() / 2);
            var deepest = g.MaxBy(x => x.Value[1].Deep);
            Console.WriteLine($"  {g.Key,-22} {Mid(v => v[0].Tilt),5:0} {Mid(v => v[1].Tilt),5:0} {Mid(v => v[2].Tilt),5:0}   farthest {g.Max(x => x.Value[0].Tilt),4:0} -> {g.Max(x => x.Value[1].Tilt),4:0} ({g.MaxBy(x => x.Value[1].Tilt).Key.Charm})   deepest {deepest.Value[1].Deep:0.00} ({deepest.Key.Charm})   moving {g.Max(x => x.Value[1].Speed):0.00}");
        }
        Console.WriteLine($"deeper than 0.15: {all.Count(x => x.Value[0].Deep > 0.15f)} -> {all.Count(x => x.Value[1].Deep > 0.15f)}; tipped by more than 30 degrees: {all.Count(x => x.Value[0].Tilt > 30)} -> {all.Count(x => x.Value[1].Tilt > 30)}; not at rest: {all.Count(x => x.Value[1].Speed > 0.05f)}");
        return 0;
    }

    /// --charm-roll : how deep charms lie in a gun that is turned on its side, at rest and while it is turned there
    public static int CharmRoll(bool all)
    {
        CharmCloth.TestAllBalls = all;
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        var charms = new[] { "Diamond Dog", "Glitter Bomb", "8 Ball IGL", "Sticker Slab", "Baby's AK", "Hot Hands", "Lil' Squirt" }.Select(n => cat.Charms.First(x => x.Name == n)).Select(c => (c.Name, Cloth: CharmCloth.Load(game, c.Model)!)).ToList();
        var guns = new[] { "ak47", "awp", "m4a1_silencer", "mp7", "deagle", "glock", "galilar", "c4", "xm1014", "taser" }.Select(k => (Key: k, Scene: loader.Build(new SceneRequest(k, 0, 0, 0.1f, false, false)))).ToList();
        Console.WriteLine("inches in the gun (median and deepest of 10 guns) with it upright, 45 and 90 degrees over; the deepest while it turns; shaking at the end");
        var told = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        Parallel.ForEach(charms, c =>
        {
            var deep = new List<float>[] { [], [], [] };
            float turning = 0, shaking = 0;
            string where = "";
            foreach (var g in guns)
            {
                var (at, facing) = (g.Scene.Charms.Point, g.Scene.Charms.Out);
                var map = g.Scene.Side!.Map(at, facing)!;
                var w = new CharmSwing(c.Cloth);
                w.RestOn(map, at);
                var frame = CharmArea.Frame(at, facing);
                float Deep() => c.Cloth.Body.Where(i => c.Cloth.Radius[i] > 0).Select(i => map.Push(map.On(at) + Vector3.Transform(c.Cloth.Rest[i], w.Bones[2]), c.Cloth.Radius[i], 0)).Max();
                w.Reset(frame);
                float over = 0;
                for (int k = 0; k < 3; k++)
                {
                    for (int i = 0; i < 60 && k > 0; i++)
                    {
                        over += 45 / 60f;
                        w.Move(frame * Matrix4x4.CreateRotationX(over * MathF.PI / 180), 1 / 60f);
                        turning = Math.Max(turning, Deep());
                    }
                    for (int i = 0; i < 240; i++) w.Move(frame * Matrix4x4.CreateRotationX(over * MathF.PI / 180), 1 / 60f);
                    deep[k].Add(Deep());
                    if (w.Speed > shaking) (shaking, where) = (w.Speed, $"{g.Key} at {over:0}");
                }
            }
            told[c.Name] = $"  {c.Name,-14} " + string.Join("   ", deep.Select(d => $"{d.Order().ElementAt(d.Count / 2):0.00} {d.Max():0.00} ({guns[d.IndexOf(d.Max())].Key})")) + $"   turning {turning:0.00}   shaking {shaking:0.00} {where}";
        });
        foreach (var c in charms) Console.WriteLine(told[c.Name]);
        return 0;
    }

    /// --charm-lean [out.json] : charms at the default place and on three more of every gun, with the ring that leans out over what sticks
    /// out there and without: how deep they lie in the gun, and whether those that were fine stay as they are
    public static int CharmLean(string file)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        var charms = new[] { "Hot Wurst", "Baby's AK", "Butane Buddy", "Sticker Slab" }.Select(n => cat.Charms.First(x => x.Name == n))
            .Select(c => (c.Name, Data: loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false)))).ToList();
        foreach (var (n, d) in charms) Console.WriteLine($"{n}: {string.Join("; ", d.Cloth!.Joints.Select(j => $"at {j.At:0.00} axis {j.Axis:0.0} {j.Low:0.000}..{j.High:0.000}"))} middle {d.Cloth.Middle:0.00}");
        var rows = new SortedDictionary<string, double[]>();
        int fine = 0, turned = 0, sunk = 0, left = 0, worse = 0;
        double slowest = 0;
        foreach (var key in cat.Weapons.Select(x => x.Key).Distinct().Where(Game.WeaponModels.TakesCharm).Order())
            foreach (var legacy in new[] { false, true })
            {
                var s = loader.Build(new SceneRequest(key, 0, 0, 0.1f, legacy, false));
                if (legacy && s.Charms.Areas.Count == 0) continue;
                var spots = new List<(string Name, Vector3 At, Vector3 Out)> { ("default", s.Charms.Point, s.Charms.Out) };
                spots.AddRange(s.Charms.Areas.Where(a => MathF.Abs(a.Out.Y) > 0.7f).Take(3).Select((a, i) => ((i + 1).ToString(), s.Charms.Nearest((a.A + a.B + a.C + a.D) / 4))).Select(x => (x.Item1, x.Item2.Point, x.Item2.Out)));
                foreach (var (name, d) in charms)
                    foreach (var (spot, at, facing) in spots)
                    {
                        var map = s.Side!.Map(at, facing)!;
                        (float Deep, Vector3 Way) Hang(bool stiff)
                        {
                            CharmCloth.TestStiff = stiff;
                            var w = new CharmSwing(d.Cloth!);
                            w.RestOn(map, at);
                            w.Reset(CharmArea.Frame(at, facing));
                            float deep = d.Cloth!.Body.Where(i => d.Cloth.Radius[i] > 0).Max(i => map.Push(map.On(at) + Vector3.Transform(d.Cloth.Rest[i], w.Bones[2]), d.Cloth.Radius[i], map.On(at).Y));
                            return (deep, Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, w.Bones[2])));
                        }
                        var (was, now) = (Hang(true), Hang(false));
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        float lean = d.Cloth!.Lean(map, map.On(at));
                        slowest = Math.Max(slowest, clock.Elapsed.TotalMilliseconds);
                        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(was.Way, now.Way), -1, 1)) * 57.3f;
                        rows[$"{key}|{(legacy ? "True" : "False")}|{name}|{spot}"] = [now.Deep, lean, was.Deep];
                        if (was.Deep <= 0.1f) { fine++; if (angle > 3) turned++; }
                        else { sunk++; if (now.Deep > 0.1f) left++; }
                        if (now.Deep > was.Deep + 0.03f) worse++;
                        if (now.Deep > 0.12f || spot == "default" && was.Deep > 0.1f || now.Deep > was.Deep + 0.03f)
                            Console.WriteLine($"  {key,-14}{(legacy ? "legacy" : "cs2   ")} {name,-13}{spot,-8} deep {was.Deep:0.00} -> {now.Deep:0.00}, the ring leans {lean * 57.3f:0} degrees");
                    }
            }
        CharmCloth.TestStiff = false;
        if (file.Length > 0) File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(rows));
        // every charm there is, at the default places
        var every = cat.Charms.GroupBy(c => c.Model).Select(g => g.First()).AsParallel().Select(c => (c.Name, loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false)).Cloth)).Where(x => x.Cloth is { Joints.Length: 3 }).ToList();
        var guns = cat.Weapons.Select(x => x.Key).Distinct().Where(Game.WeaponModels.TakesCharm).Order().SelectMany(k => new[] { false, true }.Select(l => (Key: k, Legacy: l, Scene: loader.Build(new SceneRequest(k, 0, 0, 0.1f, l, false))))).Where(x => x.Scene.Charms.Areas.Count > 0).ToList();
        var deeps = new System.Collections.Concurrent.ConcurrentDictionary<(string, string), (float Was, float Now)>();
        foreach (var stiff in new[] { true, false })
        {
            CharmCloth.TestStiff = stiff;
            Parallel.ForEach(guns, g =>
            {
                var (at, facing) = (g.Scene.Charms.Point, g.Scene.Charms.Out);
                var map = g.Scene.Side!.Map(at, facing)!;
                foreach (var (name, cloth) in every)
                {
                    var w = new CharmSwing(cloth!);
                    w.RestOn(map, at);
                    w.Reset(CharmArea.Frame(at, facing));
                    float deep = cloth!.Body.Where(i => cloth.Radius[i] > 0).Select(i => map.Push(map.On(at) + Vector3.Transform(cloth.Rest[i], w.Bones[2]), cloth.Radius[i], map.On(at).Y)).DefaultIfEmpty(0).Max();
                    deeps.AddOrUpdate(($"{g.Key} {(g.Legacy ? "legacy" : "cs2")}", name), (deep, deep), (_, x) => (x.Was, deep));
                }
            });
        }
        CharmCloth.TestStiff = false;
        Console.WriteLine($"{every.Count} charm models on {guns.Count} guns, {deeps.Count} pairs: deeper than 0.15 in before {deeps.Count(x => x.Value.Was > 0.15f)}, now {deeps.Count(x => x.Value.Now > 0.15f)}; worse {deeps.Count(x => x.Value.Now > x.Value.Was + 0.03f)}");
        foreach (var g in deeps.Where(x => x.Value.Now > 0.15f).GroupBy(x => x.Key.Item2).OrderByDescending(g => g.Max(x => x.Value.Now)).Take(14)) Console.WriteLine($"  {g.Key,-26} {string.Join(", ", g.OrderByDescending(x => x.Value.Now).Take(5).Select(x => $"{x.Key.Item1} {x.Value.Was:0.00} -> {x.Value.Now:0.00}"))}");
        Console.WriteLine($"{rows.Count} places: {fine} were fine, {turned} of them turned by more than 3 degrees; {sunk} were sunk in, {left} still are; {worse} worse; a lean takes up to {slowest:0.0} ms");
        return worse;
    }

    /// --charm-places : charms on every area of every gun: the mount lies flat on the surface, the charm hangs calmly and outside of the gun
    public static int CharmOnAreas()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        var charms = new[] { "Butane Buddy", "Baby Karat T", "Sticker Slab" }.Select(n => cat.Charms.First(x => x.Name == n)).Select(c => (c, Data: loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false)))).ToList();
        int bad = 0, places = 0;
        foreach (var key in cat.Weapons.Select(x => x.Key).Distinct().Where(Game.WeaponModels.TakesCharm).Order())
            foreach (var legacy in new[] { false, true })
            {
                var s = loader.Build(new SceneRequest(key, 0, 0, 0.1f, legacy, false));
                int wrong = 0, loose = 0, off = 0, sunk = 0;
                string told = "";
                var deep = new List<(float Deep, string What)>();
                Parallel.ForEach(s.Charms.Areas, a =>
                {
                    var p = a.Closest((a.A + a.B + a.C + a.D) / 4);
                    var near = s.Charms.Nearest(p);
                    Interlocked.Increment(ref places);
                    if (Vector3.Dot(near.Out, a.Out) < 0.9f) lock (deep) { wrong++; told += $" [{a.Bone} {a.Out:0.00} taken for {near.Out:0.00}]"; }
                    foreach (var (c, d) in charms)
                    {
                        var (bones, _, _) = WeaponView.TestHang(s, d, new ViewCharm(c.Id, c.Model, c.Material, 0, p.X, p.Y, p.Z, false), false);
                        // the mount's axis is the surface's direction
                        if (Vector3.Dot(Vector3.TransformNormal(Vector3.UnitY, bones[0]), near.Out) < 0.999f) Interlocked.Increment(ref loose);
                        if (!float.IsFinite(bones[2].M41)) Interlocked.Increment(ref off);
                        // how deep the body's balls are in the gun
                        var map = s.Side!.Map(near.Point, near.Out)!;
                        var at = map.On(near.Point);
                        float most = d.Cloth!.Body.Where(i => d.Cloth.Radius[i] > 0).Max(i => map.Push(map.On(Vector3.Transform(d.Cloth.Rest[i], bones[2])), d.Cloth.Radius[i], at.Y));
                        if (most > 0.15f) lock (deep) { sunk++; deep.Add((most, $"{c.Name} {most:0.00} in at {near.Point:0.0} facing {near.Out:0.00}")); }
                    }
                });
                if (wrong + loose + off > 0) bad++;
                Console.WriteLine($"{(wrong + loose + off > 0 ? "BAD " : "ok  ")}{key,-14}{(legacy ? "legacy" : "cs2   ")} {s.Charms.Areas.Count,3} areas, {s.Charms.Areas.Count(a => a.Out.Y < 0.5f)} not on the side; {wrong} wrong direction, {loose} mounts not flat, {off} lost, {sunk} of {s.Charms.Areas.Count * 3} sunk in{(sunk > 0 ? ", deepest " + string.Join("; ", deep.OrderByDescending(x => x.Deep).Take(2).Select(x => x.What)) : "")}{told}");
            }
        Console.WriteLine($"{places} places, {bad} models with problems");
        return bad;
    }

    /// --charm-test : every charm hangs, swings, calms down, rests on the gun and draws
    public static int Charms()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        using var off = new Offscreen(320, 180);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        var loader = new SceneLoader(game, cat, Renderer.Formats(off.Gl));
        var scenes = new[] { "ak47", "awp", "glock" }.Select(k => loader.Build(new SceneRequest(k, 0, 0, 0.1f, false, false))).ToArray();
        r.SetScene(scenes[0]);
        int bad = 0, n = 0;
        double cost = 0;
        var calm = new List<double>();
        void Bad(string t) { bad++; Console.WriteLine(t); }
        foreach (var c in cat.Charms)
        {
            CharmData d;
            try { d = loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 12345, 0, 0, 0, false)); }
            catch (Exception e) { Bad($"{c.Name}: {e.Message}"); continue; }
            n++;
            if (d.Cloth == null) { Bad($"{c.Name}: no cloth"); continue; }
            if (d.Draw.Materials.Any(m => m.Charm == null)) Bad($"{c.Name}: plain material {string.Join(", ", d.Draw.Materials.Where(m => m.Charm == null).Select(m => m.Path))}");
            foreach (var s in scenes)
            {
                var w = new CharmSwing(d.Cloth);
                w.RestOn(s.Side?.Map(s.Charms.Point, s.Charms.Out), s.Charms.Point);
                var hang = CharmArea.Frame(s.Charms.Point, s.Charms.Out);
                w.Reset(hang);
                var rest = w.Bones[2];
                w.Move(hang, 1);
                for (int i = 0; i < 120; i++) w.Move(hang, 1 / 60f);
                float drift = (w.Bones[2].Translation - rest.Translation).Length();
                if (drift > 0.05f) Bad($"{c.Name} on {s.Key}: still moving after hanging still, {drift:0.000}");
                // shaken for a second
                float most = 0;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 60; i++)
                {
                    w.Move(hang * Matrix4x4.CreateTranslation(MathF.Sin(i * 0.25f) * 2, MathF.Sin(i * 0.31f) * 1.2f, MathF.Cos(i * 0.2f) - 1), 1 / 60f);
                    most = Math.Max(most, w.Speed);
                    if (!float.IsFinite(w.Bones[2].M11 + w.Bones[2].M41)) { Bad($"{c.Name}: not a number"); break; }
                }
                cost = Math.Max(cost, sw.Elapsed.TotalMilliseconds / 60);
                int k = 0;
                for (; k < 900; k++) { w.Move(hang, 1 / 60f); if (w.Speed < 0.6f) break; }
                calm.Add(k / 60.0);
                if (k >= 900) Bad($"{c.Name} on {s.Key}: never calms down, {w.Speed:0.0}");
                for (int i = 0; i < 300; i++) w.Move(hang, 1 / 60f);
                float back = Vector3.Distance(Vector3.Transform(d.Cloth.Rest[^3], w.Bones[2]), Vector3.Transform(d.Cloth.Rest[^3], rest));
                if (back > 0.25f) Bad($"{c.Name} on {s.Key}: hangs {back:0.00} away from where it hung before");
            }
            r.SetCharm(d);
            var v = new FrameView { Stickers = [], Outlines = [], Model = Matrix4x4.Identity, View = Matrix4x4.CreateLookAt(new(5, 50, 0), new(5, 0, 0), Vector3.UnitZ), Projection = Cam.Perspective(0.5f, 16 / 9f, 1, 200), Eye = new(5, 50, 0),
                CharmBones = [Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity], CharmUp = Vector3.UnitZ };
            for (int i = 0; i < 900 && (r.CharmLoading || r.Compiling || !r.Settled); i++) { r.Render(off.Fbo, 320, 180, v); off.Gl.Finish(); Thread.Sleep(1); }
            if (r.CharmLoading || r.Error != null) Bad($"{c.Name}: not drawn {r.Error}");
        }
        calm.Sort();
        Console.WriteLine($"{n} charms, {bad} problems; calm after {calm[0]:0.0} to {calm[^1]:0.0} s, mostly {calm[calm.Count / 2]:0.0} s; at most {cost:0.000} ms a frame; gl error {off.Gl.GetError():x}");
        // the liquid: how far its surface leans while the charm is pushed once
        {
            var c = cat.Charms.First(x => x.Name == "Butane Buddy");
            var d = loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false));
            var look = d.Draw.Materials.First(m => m.Charm is { Liquid: true, L: var l } && l[0].Z > 0).Charm!;
            var w = new CharmSwing(d.Cloth!);
            var map = scenes[0].Side!.Map(scenes[0].Charms.Point, scenes[0].Charms.Out);
            w.RestOn(map, scenes[0].Charms.Point);
            var hang = CharmArea.Frame(scenes[0].Charms.Point, scenes[0].Charms.Out);
            w.Reset(hang);
            foreach (var side in new[] { map, null })
            {
                var x = new CharmSwing(d.Cloth!);
                x.RestOn(side, scenes[0].Charms.Point);
                x.Reset(hang);
                var line = new List<string>();
                for (int i = 0; i < 300; i++)
                {
                    x.Move(hang * Matrix4x4.CreateTranslation(i < 12 ? 3 * i / 12f : 3, 0, 0), 1 / 60f);
                    if (i % 15 == 0) line.Add($"{Vector3.Transform(new(0, 0.2f, -1.4f), x.Bones[2]).X - Vector3.Transform(new(0, 0, 0), x.Bones[0]).X:0.00}");
                }
                Console.WriteLine($"sideways swing {(side == null ? "free" : "on the gun")}: {string.Join(" ", line)}");
            }
            var t = new List<string>();
            for (int i = 0; i < 240; i++)
            {
                w.Move(hang * Matrix4x4.CreateTranslation(i < 12 ? 3 * i / 12f : 3, 0, 0), 1 / 60f);
                if (i % 12 == 0) t.Add($"{i / 60.0:0.0}s {MathF.Acos(Math.Clamp(w.SurfaceUp.Z, -1, 1)) * 57.3f:0}° stirred {look.Stir(w.SurfaceUp).Agitation:0.00}");
            }
            Console.WriteLine("liquid: " + string.Join(", ", t));
        }
        return bad;
    }

    /// --addon-test out-prefix : counter, name tag, weather and charm in the window, in both modes, with the mouse
    public static int AddOns(string path)
    {
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0;
        void Check(string what, bool ok) { if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        using var off = new Offscreen(950, 424);
        foreach (var vm in new[] { false, true })
        {
            var m = vm ? "viewmodel" : "single";
            w.SetViewmodel(vm);
            w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "glock", Name: "Fade" })!);
            SelfTest.Pump(() => w.SlotCount == 4, 20);
            w.Set3D(true);
            w.StatTrakBox.IsChecked = true;
            w.KillsBox.Value = 4711;
            w.NameTagBox.IsChecked = true;
            w.NameTagText.Text = "Butane";
            w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Name == "Butane Buddy")!);
            Check($"{m}: after the pick the view is back", w.StagePane.IsVisible && w.Mode == BrowseMode.Skins);
            SelfTest.Pump(() => false, 0.5);
            void Draw(string? name = null)
            {
                w.TestStage(off, path + ".view.png", () => SelfTest.Pump(() => true, 0.01));
                if (name != null) w.CaptureRenderedFrame()?.Save($"{path}_{m}_{name}.png");
            }
            Draw("plain");
            Check($"{m}: charm, counter and tag are on ({w.Stage.Kills}, {w.Stage.TagText})", w.Stage.TestCharm != null && w.Stage.StatTrak && w.Stage.NameTag && w.Stage.Kills == 4711 && w.Stage.TagText == "Butane");
            // the charm with the mouse
            if (vm) { w.Stage.Play(false); w.Stage.Seek(0.1); Draw(); }
            var at = w.Stage.TestCharmAt();
            Check($"{m}: the charm is at {at} of {w.Stage.Bounds.Size}", at != null);
            if (at is { } q)
            {
                Point P(double dx, double dy) => w.Stage.TranslatePoint(new Point(q.X + dx, q.Y + dy), w)!.Value;
                var before = w.Stage.CharmPoint;
                w.MouseMove(P(0, 0));
                w.MouseDown(P(0, 0), Avalonia.Input.MouseButton.Left);
                Check($"{m}: a click selects it: {w.Stage.Selected}, {w.CharmName.Text}", w.Stage.Selected == WeaponView.CharmCode && w.CharmFields.IsVisible);
                for (int i = 1; i <= 12; i++) { w.MouseMove(P(-i * 8, -i * 2)); SelfTest.Pump(() => false, 0.02); }
                w.Stage.TestSwing(0.1);
                float swing = w.Stage.TestCharm!.Speed;
                w.MouseUp(P(-96, -24), Avalonia.Input.MouseButton.Left);
                var after = w.Stage.CharmPoint;
                var r = w.BuildRequest().Charm!;
                Check($"{m}: dragged from {before} to {after}, it swings ({swing:0.0}), sent {r.OffsetX} {r.OffsetY} {r.OffsetZ}", (after - before).Length() > 0.5f && swing > 0.3f && Math.Abs(r.OffsetX - after.X) < 1e-3);
                Draw("moved");
                // another pattern: the liquid takes another colour, the place stays
                w.CharmSeed.Value = 56250;
                SelfTest.Pump(() => false, 0.5);
                Draw();
                Check($"{m}: it has its liquid", w.Stage.TestLiquid);
                Check($"{m}: pattern {w.BuildRequest().Charm!.Pattern}, still at {w.Stage.CharmPoint}", w.BuildRequest().Charm!.Pattern == 56250 && (w.Stage.CharmPoint - after).Length() < 1e-3);
                w.CharmReset.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Check($"{m}: reset goes back to the gun's own place", (w.Stage.CharmPoint - before).Length() < 1e-3 && w.BuildRequest().Charm!.OffsetX == 0);
                // to the back of the slide, seen from behind
                if (!vm) w.Stage.LookFrom(-1.2f, 0.12f);
                SelfTest.Pump(() => false, 0.6);
                Draw();
                var slide = new Vector3(-1.4143f, 0, 2.6f);
                if (w.Stage.TestCharmAt() is { } q1 && w.Stage.OnScreen(w.Stage.CharmPoint, w.Stage.CharmBone) is { } hook && w.Stage.OnScreen(slide, "slide") is { } goal)
                {
                    var way = goal - hook;
                    Point P1(double k) => w.Stage.TranslatePoint(q1 + way * k, w)!.Value;
                    w.MouseMove(P1(0));
                    w.MouseDown(P1(0), Avalonia.Input.MouseButton.Left);
                    for (int i = 1; i <= 12; i++) { w.MouseMove(P1(i / 12.0)); SelfTest.Pump(() => false, 0.02); }
                    w.Stage.TestSwing(0.5);
                    w.MouseUp(P1(1), Avalonia.Input.MouseButton.Left);
                    Draw("back");
                    Check($"{m}: pulled to the back of the slide: {w.Stage.CharmPoint} on {w.Stage.CharmBone}, facing {w.Stage.CharmFacing:0.00}, {w.CharmX.Label} {w.CharmX.Value}", (w.Stage.CharmPoint - slide).Length() < 0.1f && w.Stage.CharmFacing.X < -0.99f && w.CharmX.Label == "Across the gun");
                    var was = w.Stage.CharmPoint;
                    w.Stage.Focus();
                    w.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowRight, default);
                    w.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowRight, default);
                    w.Stage.TestSwing(0.1);
                    Check($"{m}: two steps to the right: {w.Stage.CharmPoint}", Math.Abs(w.Stage.CharmPoint.Y - was.Y + 0.08f) < 0.01f && Math.Abs(w.Stage.CharmPoint.X - was.X) < 0.01f);
                    w.CharmX.Value = 0.2;
                    SelfTest.Pump(() => false, 0.1);
                    w.Stage.TestSwing(0.1);
                    Check($"{m}: typed 0.2 across: {w.Stage.CharmPoint}", Math.Abs(w.Stage.CharmPoint.Y - 0.2f) < 0.01f);
                }
                else Check($"{m}: charm and slide are in the picture", false);
                if (!vm) w.Stage.ResetView();
                w.CharmReset.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                SelfTest.Pump(() => false, 0.5);
                Draw();
            }
            w.WetSlider.Value = 1;
            w.FrostSlider.Value = 0.8;
            Draw("weather");
            Check($"{m}: wet {w.Stage.Wet}, frost {w.Stage.Frost}", w.Stage.Wet == 1 && w.Stage.Frost == 0.8f);
            if (Environment.GetEnvironmentVariable("CS2WS_SEND") == m)
            {
                w.Stage.PlaceCharm(5, 2.5);
                foreach (var (n, sub) in new[] { (1, "Holo"), (2, "Gold"), (3, "Foil"), (4, "Glitter"), (-100, "Holo") }) w.TestSetSticker(n, w.FindCard(BrowseMode.Stickers, c => c.Sub == sub)!);
                w.Stage.TestMove(-100, 0.04, 0.03, 15);
                var link = SelfTest.TestLink();
                var all = vm ? w.BuildViewmodelRequest() : null;
                var send = vm ? Task.Run(() => link.ImportViewmodel(all!)) : null;
                var one = vm ? null : w.BuildRequest();
                var r = vm ? null : Task.Run(() => link.ImportSkin(one!));
                SelfTest.Pump(() => send?.IsCompleted ?? r!.IsCompleted, 200);
                Console.WriteLine($"sent {m}: {(vm ? send!.GetAwaiter().GetResult().ToString() : r!.GetAwaiter().GetResult().ToString())}");
                var q2 = w.BuildRequest();
                Console.WriteLine($"   {string.Join(" | ", q2.Stickers)}\n   {q2.Charm}");
                return bad;
            }
            w.WetSlider.Value = w.FrostSlider.Value = 0;
            w.Stage.Selected = WeaponView.CharmCode;
            w.CharmRemove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            SelfTest.Pump(() => false, 0.2);
            Draw();
            Check($"{m}: removed", w.BuildRequest().Charm == null && w.Stage.TestCharm == null && !w.CharmFields.IsVisible);
            w.StatTrakBox.IsChecked = w.NameTagBox.IsChecked = false;
            Check($"{m}: counter and tag off", !w.Stage.StatTrak && !w.Stage.NameTag);
        }
        Console.WriteLine($"{bad} problems");
        return bad;
    }

    /// --charm-move : what a charm does on the gun while the view is turned with the mouse and while clips play, seen from the gun
    public static int CharmMove(string[] names)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        int bad = 0;
        if (names.Length == 0) names = ["Butane Buddy", "Baby Karat T", "Sticker Slab", "Pocket AWP"];
        foreach (var gun in new[] { "ak47", "awp", "glock", "deagle" })
        {
            var s = loader.Build(new SceneRequest(gun, 0, 0, 0.1f, false, false));
            foreach (var name in names)
            {
                var c = cat.Charms.First(x => x.Name == name);
                var d = loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false));
                foreach (var (what, pixels, time) in new[] { ("slow drag", 300f, 1.2f), ("normal drag", 500f, 0.5f), ("fast flick", 700f, 0.2f), ("shaking", 250f, 0.15f),
                    ("pulled along", 8f, 1.5f), ("pulled fast", 10f, 0.25f), ("put elsewhere", 10f, 0f) })
                {
                    var w = new CharmMotion(s, d);
                    float to = 0.12f, yaw = to;
                    float most = 0, jump = 0, worstTurn = 0;
                    Vector3 before = default;
                    var line = new List<string>();
                    const float dt = 1 / 165f;
                    for (int i = 0; i < 165 * 3; i++)
                    {
                        float t = i * dt;
                        if (what == "shaking") { if (t < 1.5f) to += pixels * 0.0085f * dt / time * ((int)(t / time) % 2 == 0 ? 1 : -1); }
                        else if (t < time) to += pixels * 0.0085f * dt / time;
                        yaw += (to - yaw) * (1 - MathF.Exp(-dt * 18));
                        // the last three move the charm itself: there and back, in inches
                        if (what.StartsWith("pu"))
                        {
                            to = yaw = 0.12f;
                            float along = time == 0 ? t < 0.5f ? 0 : 1 : t < time ? t / time : MathF.Max(0, 2 - t / time);
                            w.Place(along * pixels);
                        }
                        w.Step(yaw, dt);
                        var p = w.Tip;
                        float off = (p - w.TipRest).Length(), angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(p), Vector3.Normalize(w.TipRest)), -1, 1)) * 57.3f;
                        if (i > 0) jump = Math.Max(jump, (p - before).Length());
                        before = p;
                        most = Math.Max(most, off);
                        worstTurn = Math.Max(worstTurn, angle);
                        if (i % 16 == 0) line.Add($"{angle:0}");
                    }
                    bool ok = jump < 0.15f && worstTurn < 75;           // a charm that hangs free gets to 0.13 by itself in a hard shake
                    if (!ok) bad++;
                    Console.WriteLine($"{(ok ? "ok  " : "BAD ")}{gun,-7}{name,-14}{what,-12} away from rest at most {worstTurn,4:0} deg, biggest step between two pictures {jump:0.000} in;  {string.Join(" ", line.Take(26))}");
                }
            }
        }
        Console.WriteLine($"{bad} bad");
        return bad;
    }

    /// <summary>A charm on a gun that is turned, as the view does it.</summary>
    sealed class CharmMotion
    {
        readonly CharmSwing _w;
        readonly Vector3 _mid;
        readonly (SceneData S, CharmData D) _of;
        Vector3 _point, _out;
        public CharmMotion(SceneData s, CharmData d)
        {
            _of = (s, d);
            _point = s.Charms.Point;
            _mid = (s.Min + s.Max) / 2;
            _out = s.Charms.Out;
            _w = new CharmSwing(d.Cloth!);
            _w.RestOn(s.Side?.Map(_point, _out), _point);
            _w.Reset(Gun(0.12f));
            TipRest = Vector3.Transform(Probe, _w.Bones[2]);
        }
        /// <summary>Hangs it this far along the gun, at the nearest allowed place.</summary>
        public void Place(float along)
        {
            var (s, d) = _of;
            if (s.Charms.Areas.Count == 0) return;
            (_point, _, _out) = s.Charms.Nearest(s.Charms.Point + new Vector3(-along, 0, 0));
            _point -= _out * WeaponView.Gap(s.Draws.First(x => x.Group == DrawGroup.Weapon), _point, _out, d.MountBack, d.MountRadius, 0.157f);
            _w.RestOn(s.Side?.Map(_point, _out), _point);
        }
        static readonly Vector3 Probe = new(0, 0.2f, -1.4f);
        Matrix4x4 Gun(float yaw) => CharmArea.Frame(_point, _out) * Matrix4x4.CreateTranslation(-_mid) * Matrix4x4.CreateRotationZ(yaw);
        public Vector3 Tip, TipRest;
        public void Step(float yaw, float dt) { _w.Move(Gun(yaw), dt); Tip = Vector3.Transform(Probe, _w.Bones[2]); }
    }

    /// --charm-clips : charms on every gun while every one of its clips plays in first person
    public static int CharmClips()
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        var finder = new ClipFinder(game);
        var agent = cat.Agents.First(x => x.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model;
        var charms = new[] { "Butane Buddy", "Baby Karat T", "Sticker Slab", "Pocket AWP", "Dr. Brian" }.Select(n => cat.Charms.First(x => x.Name == n)).Select(c => (c.Name, Data: loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false)))).ToList();
        int clipsRun = 0, bad = 0;
        var all = new List<(float Jump, string What)>();
        double cost = 0;
        foreach (var w in cat.Skins.Where(s => s.IsVanilla && Game.WeaponModels.TakesStickers(s.WeaponKey)))
        {
            var clips = finder.Find(w.WeaponKey);
            var s = loader.Build(new SceneRequest(w.WeaponKey, 0, 0, 0.1f, false, false) { Viewmodel = new ViewmodelSetup(agent, clips[0].Path) });
            var vm = s.Viewmodel!;
            var gun = s.Draws.First(d => d.Group == DrawGroup.Weapon);
            foreach (var clip in clips)
            {
                vm.Use(SeqPlan.Make([(new SeqEntry(clip.Name, clip.Path), vm.Load(clip.Path))], 30));
                vm.Time = 0;
                clipsRun++;
                Matrix4x4 Now() { var v = new FrameView(); vm.Pose(ref v); return CharmArea.Frame(s.Charms.Point, s.Charms.Out) * vm.Moved(gun, s.Charms.Bone); }
                var swings = charms.Select(c => { var x = new CharmSwing(c.Data.Cloth!); x.RestOn(s.Side?.Map(s.Charms.Point, s.Charms.Out), s.Charms.Point); x.Reset(Now()); return x; }).ToList();
                var before = swings.Select(x => Vector3.Transform(new Vector3(0, 0.2f, -1.4f), x.Bones[2])).ToArray();
                var jump = new float[swings.Count];
                const float dt = 1 / 165f;
                // twice, so the start over at the end counts too
                float length = Math.Min((float)(vm.Plan?.Length ?? 1) * 2, 14);
                for (float t = 0; t < length; t += dt)
                {
                    vm.Playing = true;
                    vm.Advance(dt);
                    var g = Now();
                    var sw = Stopwatch.GetTimestamp();
                    for (int i = 0; i < swings.Count; i++)
                    {
                        swings[i].Move(g, dt);
                        var p = Vector3.Transform(new Vector3(0, 0.2f, -1.4f), swings[i].Bones[2]);
                        if (!float.IsFinite(p.X + p.Y + p.Z)) { bad++; Console.WriteLine($"{w.WeaponName} {clip.Name} {charms[i].Name}: not a number"); return 1; }
                        jump[i] = Math.Max(jump[i], (p - before[i]).Length());
                        before[i] = p;
                    }
                    cost = Math.Max(cost, (Stopwatch.GetTimestamp() - sw) * 1000.0 / Stopwatch.Frequency / swings.Count);
                }
                for (int i = 0; i < swings.Count; i++) all.Add((jump[i], $"{w.WeaponName} {clip.Name}, {charms[i].Name}"));
            }
        }
        all.Sort((a, b) => b.Jump.CompareTo(a.Jump));
        bad += all.Count(a => a.Jump > 0.2f);
        Console.WriteLine($"{clipsRun} clips, {all.Count} runs; biggest step on the gun between two pictures: median {all[all.Count / 2].Jump:0.000} in, 99% {all[all.Count / 100].Jump:0.000} in, worst {all[0].Jump:0.000} in ({all[0].What}); slowest {cost:0.00} ms");
        foreach (var a in all.Take(8)) Console.WriteLine($"   {a.Jump:0.000} {a.What}");
        Console.WriteLine($"{bad} over 0.2 in");
        return bad;
    }

    /// --charm-info name... : the hinges of a charm, what its nodes weigh, and how straight it hangs on some guns
    public static int CharmInfo(string[] names)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        string V(Vector3 v) => FormattableString.Invariant($"({v.X:0.000}, {v.Y:0.000}, {v.Z:0.000})");
        foreach (var name in names)
        {
            var c = cat.Charms.First(x => x.Name.Replace(' ', '_') == name);
            var m = GameModel.Load(game, c.Model);
            Console.WriteLine($"== {c.Name}: {c.Model}");
            for (int i = 0; i < m.BoneNames.Length; i++) { var b = m.Bind[i]; Console.WriteLine($"   bone {m.BoneNames[i],-16} at {V(b.Translation)}, its X axis {V(new(b.M11, b.M12, b.M13))}, Y {V(new(b.M21, b.M22, b.M23))}, Z {V(new(b.M31, b.M32, b.M33))}"); }
            var d = loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false));
            var l = d.Cloth!;
            for (int i = 0; i < l.Count; i++) Console.WriteLine($"   node {i,2} {V(l.Rest[i])} {(i < l.Static ? "fixed" : $"mass {1 / Math.Max(l.InvMass[i], 1e-6f):0.0}")}{(l.Simulated[i] ? "" : " (not simulated)")} gravity {l.Gravity[i]} ball {l.Radius[i]}{(l.Body.Contains(i) ? " body" : "")}");
            foreach (var q in l.Quads) Console.WriteLine($"   plate {string.Join(",", q.Node)} fixed {q.Fixed} shape {string.Join(" ", q.Shape.Select(V))} share {string.Join(" ", q.Weight.Select(w => w.ToString("0.000", CultureInfo.InvariantCulture)))}");
            foreach (var h in l.Hinges) Console.WriteLine($"   hinge {h.Node[0]}-{h.Node[1]}, axis {V(Vector3.Normalize(l.Rest[h.Node[1]] - l.Rest[h.Node[0]]))}: {string.Join(",", h.Node.Skip(2))} weights {h.W4} {h.W5}, middle {h.Centre * 57.3f:0.0} deg, +-{h.Extent * 57.3f:0.0} deg");
            foreach (var r in l.Rods) Console.WriteLine($"   rod {r.A}-{r.B} {r.Min:0.000} to {r.Max:0.000} share {r.ShareA:0.000}");
            foreach (var gun in new[] { "", "ak47", "awp", "glock", "deagle", "m4a1_silencer" })
                foreach (var legacy in gun == "ak47" ? new[] { false, true } : new[] { false })
                {
                    var s = gun == "" ? null : loader.Build(new SceneRequest(gun, 0, 0, 0.1f, legacy, false));
                    var w = new CharmSwing(l);
                    w.RestOn(s?.Side?.Map(s.Charms.Point, s.Charms.Out), s?.Charms.Point ?? default);
                    var at = s == null ? Matrix4x4.Identity : CharmArea.Frame(s.Charms.Point, s.Charms.Out);
                    w.Reset(at);
                    string Turn() { var b = w.Bones[2]; var x = Vector3.TransformNormal(Vector3.UnitX, b); var z = Vector3.TransformNormal(Vector3.UnitZ, b); return $"turned {MathF.Atan2(x.Z, x.X) * 57.3f:0.0} deg in the gun's plane, leaning {MathF.Asin(Math.Clamp(z.Y, -1, 1)) * 57.3f:0.0} deg"; }
                    var first = Turn();
                    for (int i = 0; i < 600; i++) w.Move(at, 1 / 60f);
                    Console.WriteLine($"   on {(gun == "" ? "nothing" : gun + (legacy ? " legacy" : "")),-16}: {first}; after 10 s {Turn()}");
                }
        }
        return 0;
    }

    /// --charm-trace folder name... : how charms swing with a few movements, to compare the add-on's with
    public static int CharmTrace(string folder, string[] names)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true);
        Directory.CreateDirectory(folder);
        bool all = names[0] == "all";                       // every charm, only hanging still
        foreach (var name in all ? cat.Charms.GroupBy(x => x.Model).Select(g => g.First().Name.Replace(' ', '_')) : names)
        {
            var c = cat.Charms.First(x => x.Name.Replace(' ', '_') == name);
            var d = loader.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false));
            foreach (var gun in all ? new[] { "", "ak47", "glock", "awp", "deagle", "m4a1_silencer", "mp9" } : new[] { "", "ak47", "glock" })
            {
                var s = gun == "" ? null : loader.Build(new SceneRequest(gun, 0, 0, 0.1f, false, false));
                var (point, facing) = s == null ? (default, Vector3.UnitY) : (s.Charms.Point, s.Charms.Out);
                var mount = CharmArea.Frame(point, facing);
                var to = Path.Combine(folder, all ? $"{gun}.mesh" : $"{name}_{gun}.mesh");
                if (s != null && !(all && File.Exists(to)))
                {
                    Matrix4x4.Invert(mount, out var back);
                    var mesh = s.Draws.First(x => x.Group == DrawGroup.Weapon).Mesh;
                    using var w0 = new BinaryWriter(File.Create(to));
                    w0.Write(mesh.Vertices.Length); w0.Write(mesh.Indices.Length);
                    foreach (var v in mesh.Vertices) { var p = Vector3.Transform(v.Pos, back); w0.Write(p.X); w0.Write(p.Y); w0.Write(p.Z); }
                    foreach (var i in mesh.Indices) w0.Write((int)i);
                }
                for (int kind = 0; kind < (all ? 1 : 4); kind++)
                {
                    using var o = new StreamWriter(Path.Combine(folder, $"{string.Concat(name.Split(Path.GetInvalidFileNameChars()))}_{gun}_{kind}.txt"));
                    var swing = new CharmSwing(d.Cloth!);
                    swing.RestOn(s?.Side?.Map(point, facing), point);
                    for (int f = 0; f < (all ? 1 : 420); f++)
                    {
                        float t = f / 60f, on = Math.Clamp(t - 0.5f, 0, 1.5f);
                        var move = kind switch
                        {
                            0 => Matrix4x4.CreateTranslation(Math.Min(on, 0.3f) * 40, 0, 0),
                            1 => Matrix4x4.CreateRotationZ(0.6f * MathF.Sin(on * MathF.Tau * 4 / 3)),
                            2 => Matrix4x4.CreateRotationY(Math.Min(on, 0.4f) / 0.4f * 1.2f) * Matrix4x4.CreateTranslation(0, 0, Math.Min(on, 0.4f) * 20),
                            _ => Matrix4x4.CreateRotationX(0.8f * MathF.Sin(on * MathF.Tau * 2 / 3)) * Matrix4x4.CreateTranslation(0, MathF.Sin(on * MathF.Tau * 2) * 2, 0),
                        };
                        var at = mount * move;
                        if (f == 0) swing.Reset(at); else swing.Move(at, 1 / 60f);
                        void Put(Matrix4x4 m) { foreach (var x in new[] { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43 }) o.Write(x.ToString("R", CultureInfo.InvariantCulture) + " "); }
                        Put(at); for (int b = 0; b < 3; b++) Put(swing.Bones[b]);
                        o.WriteLine(FormattableString.Invariant($"{swing.SurfaceUp.X} {swing.SurfaceUp.Y} {swing.SurfaceUp.Z}"));
                    }
                }
            }
            Console.WriteLine($"{name}\t{c.Model}");
        }
        return 0;
    }

    /// --bench : how long the program's steps take and what memory they need, without a window
    public static int Bench(string[] args)
    {
        if (args.Contains("start"))
        {
            // from the double click to the items on the screen (the picture itself is drawn without a window)
            double Since() { using var p = Process.GetCurrentProcess(); return (DateTime.Now - p.StartTime).TotalMilliseconds; }
            var main = Since();
            Game.Preload.Start();
            AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var up = Since();
            var win = new MainWindow();
            win.Show();
            win.CaptureRenderedFrame();
            var shown = Since();
            SelfTest.Pump(() => win.Ready.IsCompleted, 120);
            win.CaptureRenderedFrame();
            Console.WriteLine($"main {main:0}, framework {up:0}, window {shown:0}, items {Since():0} ms after the start");
            return 0;
        }
        var sw = Stopwatch.StartNew();
        double Lap() { var t = sw.Elapsed.TotalMilliseconds; sw.Restart(); return t; }
        string Mem() { using var p = Process.GetCurrentProcess(); return $"[managed {GC.GetTotalMemory(false) >> 20} MB, process {p.PrivateMemorySize64 >> 20} MB]"; }
        void Time(string what, int times, Action a)
        {
            a();
            var l = new List<double>();
            for (int i = 0; i < times; i++) { var t = Stopwatch.GetTimestamp(); a(); l.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds); }
            l.Sort();
            Console.WriteLine($"   {what,-44} median {l[l.Count / 2],8:0.00} ms, worst {l[^1],8:0.00} ms");
        }
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        Console.WriteLine($"framework {Lap():0} ms");
        var root = Game.Cs2Locator.Find();
        Console.WriteLine($"find the game {Lap():0} ms");
        var game = Game.GameFiles.Open(root);
        Console.WriteLine($"open the packages {Lap():0} ms");
        var cat = Game.Catalog.Build(game);
        Console.WriteLine($"catalog {Lap():0} ms {Mem()}");
        Game.Catalog.Build(game);
        Console.WriteLine($"catalog again {Lap():0} ms");
        var w = new MainWindow();
        Console.WriteLine($"window made {Lap():0} ms");
        w.Show();
        Console.WriteLine($"window shown {Lap():0} ms");
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        Console.WriteLine($"items on the screen {Lap():0} ms {Mem()}");
        SelfTest.Pump(() => false, 1);
        Console.WriteLine($"   {Mem()}");
        var ak = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!;
        var m4 = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "m4a4", Name: "Howl" })!;
        w.Select(ak);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        void Lay() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); }
        Time("layout when nothing changed", 20, Lay);
        Time("tiles made", 20, () => w.TestTiles());
        Time("tiles made, with layout", 20, () => { w.TestTiles(); Lay(); });
        Time("sidebar made", 20, () => w.TestSidebar());
        Time("sidebar made, with layout", 20, () => { w.TestSidebar(); Lay(); });
        Time("cards anew, with layout", 20, () => { w.ApplyFilter(); Lay(); });
        w.TestOpenSlot(1); Lay();
        Time("sticker sidebar made", 20, () => w.TestSidebar());
        Time("sticker sidebar made, with layout", 20, () => { w.TestSidebar(); Lay(); });
        Time("sticker cards anew, with layout", 20, () => { w.ApplyFilter(); Lay(); });
        w.SetMode(BrowseMode.Skins); Lay();
        Time("filter all skins", 20, () => w.ApplyFilter());
        Time("search skins", 20, () => w.TestSearch("redline"));
        w.TestSearch("");
        Time("open and close a category", 20, () => { w.TestFilter("Rifles", "ak47"); w.TestFilter("All", ""); });
        Time("pick another skin", 20, () => { w.Select(m4); w.Select(ak); });
        {
            int k = 0;
            void One(string what, Action a) => Time("   only " + what, 30, () => { k++; a(); Lay(); });
            One("the name", () => w.DetailName.Text = "AK-47 | " + k);
            One("the rarity", () => w.DetailRarity.Text = "Classified" + k % 2);
            One("the float range", () => w.WearLock.Content = $"Keep in float range (0.{k % 10}0 to 0.70)");
            One("the wear", () => w.WearSlider.Value = k % 2 * 0.1 + 0.2);
            One("the summary", () => w.SendSummary.Text = "0.1000 MW, pattern " + k);
            One("the picture", () => w.DetailIcon.Source = k % 2 == 0 ? null : w.AppMark.Source);
            One("the title", () => w.Title = "x" + k);
            One("the status", () => w.StatusText.Text = "x" + k);
            One("the sidebar", () => w.TestSidebar());
            One("a field row", () => w.ArmatureRow.IsVisible = k % 2 == 0);
            w.Select(ak); Lay();
            Console.WriteLine($"   AK-47 and M4A4: {string.Join(", ", Enumerable.Range(0, 6).Select(i => { var t = Stopwatch.GetTimestamp(); w.Select(i % 2 == 0 ? m4 : ak); var a = Stopwatch.GetElapsedTime(t).TotalMilliseconds; Avalonia.Threading.Dispatcher.UIThread.RunJobs(); var b = Stopwatch.GetElapsedTime(t).TotalMilliseconds; w.UpdateLayout(); return $"{a:0.0}+{b - a:0.0}+{Stopwatch.GetElapsedTime(t).TotalMilliseconds - b:0.0}"; }))} ms (picked, jobs, layout)");
        }
        {
            w.TestShowInventory(w.TestItems(60, 5, full: true)); Lay();
            var parts = new List<string>();
            for (int i = 0; i < 14; i++)
            {
                var t = Stopwatch.GetTimestamp();
                w.PickFromInventory(w.TestInventory.Rows[i]);
                var p0 = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.UpdateLayout();
                parts.Add($"{p0:0.0}+{Stopwatch.GetElapsedTime(t).TotalMilliseconds - p0:0.0}");
                SelfTest.Pump(() => false, 0.15);
            }
            Console.WriteLine($"   full items of an inventory: {string.Join(", ", parts)} ms (picked, tiles and layout)");
            w.CloseItem(); w.Select(ak); Lay();
        }
        Time("pick another skin, with layout", 20, () => { w.Select(m4); Lay(); w.Select(ak); Lay(); });
        Time("pick another skin, with the picture", 20, () => { w.Select(m4); Lay(); w.CaptureRenderedFrame(); w.Select(ak); Lay(); w.CaptureRenderedFrame(); });
        Time("to the stickers and back", 10, () => { w.TestOpenSlot(1); w.SetMode(BrowseMode.Skins); });
        Time("to the stickers and back, with layout", 10, () => { w.TestOpenSlot(1); Lay(); w.SetMode(BrowseMode.Skins); Lay(); });
        w.TestOpenSlot(1);
        Time("filter all stickers", 20, () => w.ApplyFilter());
        Time("search stickers", 20, () => w.TestSearch("holo 2026"));
        w.TestSearch("");
        Time("open and close a tournament", 10, () => { w.TestFilter("PGL Singapore 2026", ""); w.TestFilter("All", ""); });
        w.SetMode(BrowseMode.Skins);
        Lap();
        // scrolling through the list, a row and a half at a time: the time for a new picture of the window
        foreach (var (mode, what) in new[] { (BrowseMode.Skins, "skins"), (BrowseMode.Stickers, "stickers") })
        {
            if (mode == BrowseMode.Stickers) w.TestOpenSlot(1);
            Lay(); w.CaptureRenderedFrame();
            var frames = new List<double>();
            int late = 0;
            for (int i = 0; i < 300; i++)
            {
                var t = Stopwatch.GetTimestamp();
                w.CardList.ScrollTop += 250;
                Lay();
                w.CaptureRenderedFrame();
                frames.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                SelfTest.Pump(() => true, 0.1);
                if (w.CardList.Icons!.Busy) late++;
            }
            frames.Sort();
            Console.WriteLine($"   scrolling through {what}: {frames[150]:0.0} ms a step, worst {frames[^1]:0.0} ms; pictures still missing at {late} of 300 steps {Mem()}");
        }
        w.SetMode(BrowseMode.Skins);
        // pictures straight from the game files, without the cache
        foreach (var (what, list0) in new[] { ("skins", cat.Skins.Skip(700).Take(60).Select(x => x.IconPath).ToList()), ("stickers", cat.Stickers.Skip(3000).Take(60).Select(x => x.IconPath).ToList()) })
        {
            Lap();
            var sizes = new Dictionary<string, int>();
            double read = 0, parse = 0, decode = 0;
            foreach (var path in list0)
            {
                var t = Stopwatch.GetTimestamp();
                var raw = game.Read(path)!;
                read += Stopwatch.GetElapsedTime(t).TotalMilliseconds; t = Stopwatch.GetTimestamp();
                using var res = new ValveResourceFormat.Resource();
                res.Read(new MemoryStream(raw));
                var tex = (ValveResourceFormat.ResourceTypes.Texture)res.DataBlock!;
                parse += Stopwatch.GetElapsedTime(t).TotalMilliseconds; t = Stopwatch.GetTimestamp();
                using var b = tex.GenerateBitmap();
                decode += Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                var k = $"{tex.Format} {tex.Width}x{tex.Height} {tex.NumMipLevels} levels";
                sizes[k] = sizes.GetValueOrDefault(k) + 1;
            }
            Console.WriteLine($"   60 {what} from the game: {Lap() / 60:0.00} ms each (read {read / 60:0.00}, parse {parse / 60:0.00}, decode {decode / 60:0.00}); {string.Join(", ", sizes.Select(x => $"{x.Value} x {x.Key}"))}");
        }
        Console.WriteLine("3D scenes");
        using var off = new Offscreen(950, 418);
        // as the view does it: what an earlier scene brought to the graphics card isn't read again
        var card = new HashSet<string>();
        var loader = new SceneLoader(game, cat, Renderer.Formats(off.Gl), k => { lock (card) return card.Contains(k); });
        var agent = cat.Agents.First(a => a.Model.EndsWith("ctm_sas/ctm_sas.vmdl")).Model;
        var clips = new ClipFinder(game);
        Lap();
        var list = clips.Find("ak47");
        Console.WriteLine($"   clips of the AK-47, the first time {Lap():0} ms");
        clips.Find("awp");
        Console.WriteLine($"   clips of the AWP {Lap():0} ms");
        SceneRequest R(string k, int p, int seed = 0) => new(k, p, seed, 0.1f, SceneLoader.UsesLegacy(cat, k, p, "DEFAULT"), false);
        ViewmodelSetup V(int def, int paint) => new(agent, list[0].Path) { GloveDef = def, GlovePaint = paint, GloveWear = 0.1f };
        foreach (var (name, q) in new[] { ("AK-47 Redline, first", R("ak47", 282)), ("AK-47 Redline again", R("ak47", 282)), ("AK-47 Fuel Injector", R("ak47", 524)), ("M4A4 Howl", R("m4a4", 309)), ("AWP Dragon Lore", R("awp", 344)),
                     ("viewmodel, AK-47 and gloves", R("ak47", 282) with { Viewmodel = V(5030, 10037) }), ("viewmodel, other gloves", R("ak47", 282) with { Viewmodel = V(5030, 10048) }), ("viewmodel, other skin", R("ak47", 524) with { Viewmodel = V(5030, 10048) }) })
        {
            var s = loader.Build(q);
            Console.WriteLine($"   {name,-32} {Lap(),6:0} ms; {s.Textures.Count} textures, {s.Textures.Values.Sum(t => (long)t.Data.Length) >> 20} MB, {s.Draws.Sum(d => d.Mesh.Indices.Length / 3):N0} triangles {Mem()}");
            foreach (var k in s.Textures.Keys) lock (card) card.Add(k);
            Lap();
        }
        // the view of the window with the same items, and what stays in memory
        foreach (var (key, name) in new[] { ("ak47", "Redline"), ("ak47", "Fuel Injector"), ("m4a4", "Howl"), ("awp", "Dragon Lore"), ("deagle", "Blaze"), ("glock", "Fade") })
        {
            w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { } x && x.WeaponKey == key && x.Name == name)!);
            SelfTest.Pump(() => false, 0.2);
            w.Set3D(true);
            w.TestStage(off, Path.Combine(AppPaths.DataFolder, "bench.png"), () => SelfTest.Pump(() => true, 0.01));
            Console.WriteLine($"   {key}: {Mem()} {w.Stage.TestMemory}");
        }
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Console.WriteLine($"   six weapons looked at in the view {Mem()}");
        w.Set3D(false);
        Time("new pattern", 10, () => loader.Rebake(R("ak47", 282, 5)));
        var scene = loader.Build(R("ak47", 282));
        var gun = scene.StickerMesh!;
        var view = new FrameView { Model = Matrix4x4.Identity, Eye = new(0, 60, 0), View = Matrix4x4.CreateLookAt(new(0, 60, 0), default, Vector3.UnitZ), Projection = Cam.Perspective(0.4f, 2.2f, 0.5f, 500) };
        Console.WriteLine($"   the AK-47 has {gun.Mesh.Indices.Length / 3:N0} triangles");
        Time("what is under the pointer", 50, () => Picking.Ray(gun, view, new Vector2(0.1f, 0.05f)));
        var st = cat.Stickers.First(x => x.Type == "Holo");
        {
            void Cost(string what, Action a) { a(); var b = GC.GetTotalAllocatedBytes(true); var l = GC.GetGCMemoryInfo(GCKind.Any).GenerationInfo[3].SizeAfterBytes; for (int i = 0; i < 5; i++) a(); Console.WriteLine($"   {what} allocates {(GC.GetTotalAllocatedBytes(true) - b) / 5e6:0.00} MB"); }
            var all = new SceneLoader(game, cat, Renderer.Formats(off.Gl));
            int q = 0;
            var gs = cat.Skins.Where(s => !s.IsGloves && !s.IsKnife && !s.IsVanilla).ToList();
            Cost("a sticker", () => { var x = all.Sticker(1, cat.Stickers[q++ * 977 % cat.Stickers.Count].Material, false); foreach (var t in x.Data.Values) t.Release(); });
            Cost("a charm", () => { var c = cat.Charms[q++ * 7 % cat.Charms.Count]; var x = all.Charm(new ViewCharm(c.Id, c.Model, c.Material, 0, 0, 0, 0, false)); foreach (var t in x.Textures.Values) t.Release(); });
            Cost("a gun's scene", () => { var s = gs[q++ * 37 % gs.Count]; foreach (var t in all.Build(R(s.WeaponKey, s.PaintIndex)).Textures.Values) t.Release(); });
            Cost("only its textures", () => { var s = gs[q * 37 % gs.Count]; foreach (var t in all.Build(R(s.WeaponKey, s.PaintIndex)).Textures.Values) t.Release(); });
            Cost("the same, textures on the card", () => { var s = gs[q * 37 % gs.Count]; new SceneLoader(game, cat, Renderer.Formats(off.Gl), _ => true).Build(R(s.WeaponKey, s.PaintIndex)); });
var finder = new ClipFinder(game); finder.Find("ak47");
            { int c0 = GC.CollectionCount(0); object? keep = null; for (int i = 0; i < 300_000; i++) keep = new byte[1000]; Console.WriteLine($"   300 MB of small things: {GC.CollectionCount(0) - c0} collections {keep}"); }
            void Parts(string key, int paint)
            {
                long at = 0; var said = new List<string>();
                void Say(string what) { var n = GC.GetAllocatedBytesForCurrentThread(); if (at > 0) said.Add($"{what} {(n - at) / 1e6:0.0}"); at = GC.GetAllocatedBytesForCurrentThread(); }
                Say("");
                var raw = game.Read(Kv.Compiled(Game.WeaponModels.ModelPath(game, key)!))!; Say($"file ({raw.Length / 1e6:0.0})");
                var mo = GameModel.Load(game, Game.WeaponModels.ModelPath(game, key)!); Say("model");
                var legacy = SceneLoader.UsesLegacy(cat, key, paint, "DEFAULT");
                var me = SceneLoader.Body(mo, key, legacy); Say("mesh");
                mo.Slots(); Say("slots"); mo.Attachments(); Say("attachments"); CharmPlaces.Of(mo, legacy); Say("charm places");
                var sc = new SceneLoader(game, cat, Renderer.Formats(off.Gl), _ => true).Build(R(key, paint)); Say("whole scene");
                new StickerSurface(sc.StickerMesh!, _ => null); Say("sticker surface"); new GunSide(me).Map(new(0, 0, 0), new(0, 1, 0)); Say("side map");
                Console.WriteLine($"   {key}: {string.Join(", ", said)} MB");
            }
            Parts("ak47", 282); Parts("ak47", 282); Parts("awp", 344); Parts("m249", 1242);
            Cost("a gun's clips", () => finder.Find(gs[q++ * 37 % gs.Count].WeaponKey));
            Cost("a picture", () => { var b = w.CardList.Icons!.Single(cat.Skins[q++ * 13].IconPath, 100, 70); b.Wait(); });
        }
        Time("a sticker", 10, () => loader.Sticker(st.Id, st.Material, false));
        var ch = cat.Charms.First(x => x.Name == "Butane Buddy");
        int n = 0;
        Time("a charm", 5, () => loader.Charm(new ViewCharm(n++ % 2 == 0 ? ch.Id : ch.Id + 1, ch.Model, ch.Material, 0, 0, 0, 0, false)));
        Time("the studio light", 2, () => Studio.Build());
        GC.Collect();
        Console.WriteLine($"end {Mem()}");
        return 0;
    }
}
