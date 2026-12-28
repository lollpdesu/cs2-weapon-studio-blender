using Avalonia;
using Avalonia.Headless;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

static class SelfTestGloves
{
    /// --glove-view-test folder : gloves on their own in the Items tab's 3D view: the switches, the finish, and what happens on the way
    /// to another item or tab. Works without Blender.
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        Avalonia.AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        void P() => SelfTest.Pump(() => true, 0.01);
        Card Item(string start, string name) => w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.WeaponName.StartsWith(start) && s.Name.StartsWith(name))!;
        w.SetWorkspace(0);
        w.Select(Item("Sport Gloves", "Pandora"));
        SelfTest.Pump(() => false, 0.3);
        Check("gloves offer the 3D view", w.Open3D.IsVisible);
        w.Set3D(true);
        SelfTest.Pump(() => false, 0.2);
        Check("it opens", w.StagePane.IsVisible && w.StageTitle.Text!.Contains("Pandora"));
        using var off = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
        void Show(string name) { w.TestStage(off, Path.Combine(folder, name + ".view.png"), P); SelfTest.Pump(() => false, 0.5); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Show("1_backs");
        Check("the pair is there", w.Stage.HasScene && w.Stage.TestSettled);
        Check("the buttons name the sides of a hand", w.LookLeft.Content is "Backs" && w.LookRight.Content is "Palms" && w.LookButtons.IsVisible);
        Check("no stickers, charm or clips", !w.PlacePanel.IsVisible && !w.ClipBar.IsVisible && !w.GlovePanel.IsVisible);
        Check("the open editor has wear and weather, the view doesn't show them twice", !w.WeatherPanel.IsVisible && !w.FinishPanel.IsVisible && w.WearSlider.IsEffectivelyVisible);
        w.CollapseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        SelfTest.Pump(() => false, 0.2);
        Check("folded, they are beside the view", w.WeatherPanel.IsVisible && w.FinishPanel.IsVisible);
        Show("1b_folded");
        w.WearSlider.Value = 0.7;
        w.SeedBox.Value = 321;
        SelfTest.Pump(() => false, 0.2);
        Check($"the view wears with the item: {w.Stage.Wear:0.00}", Math.Abs(w.Stage.Wear - 0.7f) < 0.01f);
        w.LookRight.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        SelfTest.Pump(() => false, 0.2);
        Show("2_palms_worn");
        w.FrostSlider.Value = 1;
        Show("3_frost");
        w.FrostSlider.Value = 0;
        w.Select(Item("AK-47", "Redline"));
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        Show("4_rifle");
        Check("a rifle in the same view", w.StagePane.IsVisible && w.LookLeft.Content is "Left" && w.LookRight.Content is "Right" && w.PlacePanel.IsVisible);
        w.Select(Item("Driver Gloves", "Wave Chaser"));
        SelfTest.Pump(() => false, 0.2);
        Show("5_driver");
        Check("and gloves again", w.StagePane.IsVisible && w.StageTitle.Text!.Contains("Wave Chaser") && w.Stage.TestSettled);
        w.SetWorkspace(1);
        SelfTest.Pump(() => false, 0.5);
        Check("Viewmodel puts them on the arms and waits for a weapon", !w.StagePane.IsVisible);
        w.Select(Item("AK-47", "Redline"));
        SelfTest.Pump(() => w.ClipBox.ItemCount > 0, 30);
        w.Set3D(true);
        SelfTest.Pump(() => false, 0.2);
        Show("6_arms");
        Check("on the arms they have their own panel", w.GlovePanel.IsVisible && w.LookLeft.Content is "Left");
        w.SetWorkspace(0);
        Check("no error on the way", w.Stage.TestSettled || w.Stage.HasScene);
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad == 0 ? 0 : 1;
    }

    /// --frost-arms folder [weapon] [world] [page=0] : every agent's arms in first person with frost (world: the whole agent), on
    /// sheets of 20, and how much each of their materials changed (measured on the base colour).
    public static int Arms(string[] a)
    {
        Directory.CreateDirectory(a[0]);
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var cat = Game.Catalog.Build(game);
        bool world = a.Contains("world");
        int only = a.FirstOrDefault(x => x.StartsWith("page=")) is { } pg ? int.Parse(pg[5..]) : -1;
        int W = world ? 330 : 400, H = world ? 440 : 225, across = world ? 10 : 4, down = world ? 2 : 5;
        using var off = new Offscreen(W, H);
        var r = new Renderer(off.Gl) { AdaptiveScale = false };
        r.SetStudio(Studio.Build());
        var loader = new SceneLoader(game, cat, Renderer.Formats(off.Gl));
        var (drops, ice) = loader.WeatherTextures();
        if (drops != null && ice != null) r.SetWeather(drops, ice);
        var weapon = a.Skip(1).FirstOrDefault(x => !x.Contains('=') && x != "world") ?? "knife_m9_bayonet";
        var clips = new ClipFinder(game).Find(weapon);
        var clip = world ? loader.World.Find(weapon).First(c => c.Name == "Stand").Path : clips.First(c => c.Name == ClipFinder.First(clips)).Path;
        var agents = cat.Agents.GroupBy(x => x.Model).Select(g => g.First()).OrderBy(x => x.Model, StringComparer.Ordinal).ToList();
        byte[] Draw(SceneData s, float frost, int map)
        {
            var v = new FrameView { Stickers = [], Outlines = [], Model = System.Numerics.Matrix4x4.Identity, Wear = 0.05f, Frost = frost, Map = map };
            for (int i = 0; i < 900; i++)
            {
                (r.Current ?? s).Viewmodel!.Camera(ref v, W / (float)H);
                if (world)
                {
                    v.Eye = new(150, 45, 48);
                    v.View = System.Numerics.Matrix4x4.CreateLookAt(v.Eye, new(0, 0, 37), System.Numerics.Vector3.UnitZ);
                    v.Projection = Cam.Perspective(0.52f, W / (float)H, 4, 600);
                }
                r.Render(off.Fbo, W, H, v);
                off.Gl.Finish();
                if (r.Settled && r.Current == s && !r.Compiling && !r.Loading && i > 3) break;
                Thread.Sleep(1);
            }
            var px = new byte[W * H * 4];
            off.Gl.BindFramebuffer(Gl.FRAMEBUFFER, off.Fbo);
            off.Gl.ReadPixels(0, 0, W, H, Gl.RGBA, Gl.UNSIGNED_BYTE, px);
            return px;
        }
        using var face = SkiaSharp.SKTypeface.FromFamilyName("Segoe UI");
        for (int page = 0; page * 20 < agents.Count; page++)
        {
            if (only >= 0 && page != only) continue;
            using var sheet = new SkiaSharp.SKBitmap(across * W, down * H);
            using var c = new SkiaSharp.SKCanvas(sheet);
            using var ink = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Yellow, IsAntialias = true };
            using var font = new SkiaSharp.SKFont(face, 13);
            for (int k = 0; k < 20 && page * 20 + k < agents.Count; k++)
            {
                var g = agents[page * 20 + k];
                var s = loader.Build(new SceneRequest(weapon, 0, 0, 0.05f, false, false) { Viewmodel = new ViewmodelSetup(g.Model, clip) { World = world } });
                r.SetScene(s);
                var lit = Draw(s, 1, 0);
                var parts = new List<string>();
                var all = s.Draws.SelectMany(x => x.Materials).Where(x => !x.Hidden).ToList();
                foreach (var x in all) x.Hidden = true;
                var empty = Draw(s, 0, 1);
                foreach (var x in all) x.Hidden = false;
                // every material by itself: the others are not drawn
                foreach (var d in s.Draws.Where(d => d.Group is DrawGroup.Arms or DrawGroup.Gloves))
                    for (int m = 0; m < d.Materials.Count; m++)
                    {
                        var hide = s.Draws.SelectMany(x => x.Materials).Where(x => x != d.Materials[m] && !x.Hidden).ToList();
                        foreach (var x in hide) x.Hidden = true;
                        var before = Draw(s, 0, 1);
                        var after = Draw(s, 1, 1);
                        foreach (var x in hide) x.Hidden = false;
                        int n = 0;
                        double white = 0;
                        for (int q = 0; q < before.Length; q += 4)
                        {
                            if (Math.Abs(before[q] - empty[q]) + Math.Abs(before[q + 1] - empty[q + 1]) + Math.Abs(before[q + 2] - empty[q + 2]) < 4) continue;
                            n++;
                            white += Math.Abs(after[q] - before[q]) + Math.Abs(after[q + 1] - before[q + 1]) + Math.Abs(after[q + 2] - before[q + 2]);
                        }
                        if (n > 60) parts.Add($"{Path.GetFileNameWithoutExtension(d.Materials[m].Path)} kind {d.Materials[m].Weather}: {white / n / 3:0.0} on {n} px");
                    }
                var id = Path.GetFileNameWithoutExtension(g.Model);
                Console.WriteLine($"{id,-30} {string.Join(" | ", parts)}");
                using var one = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(W, H, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
                for (int y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(lit, (H - 1 - y) * W * 4, one.GetPixels() + y * W * 4, W * 4);
                c.DrawBitmap(one, k % across * W, k / across * H);
                c.DrawText(id, k % across * W + 5, k / across * H + 15, font, ink);
            }
            using var to = File.Create(Path.Combine(a[0], $"{(world ? "agents" : "arms")}{page}.jpg"));
            sheet.Encode(to, SkiaSharp.SKEncodedImageFormat.Jpeg, 88);
        }
        return 0;
    }
}
