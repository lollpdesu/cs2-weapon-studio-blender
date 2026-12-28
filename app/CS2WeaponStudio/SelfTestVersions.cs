using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>Which items have a Perfect World version, and which materials have glitter.</summary>
static class SelfTestVersions
{
    /// <summary>--pw-list: every item with a version of its own; the ones whose picture doesn't tell are named.</summary>
    public static int PerfectWorld()
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var cat = Catalog.Build(game);
        var loader = new SceneLoader(game, cat, _ => true, _ => false);
        double worst = 0; string slowest = "";
        void List<T>(string kind, IEnumerable<T> all, Func<T, string> icon, Func<T, string> name)
        {
            var (both, picture, files, n) = (0, new List<string>(), new List<string>(), 0);
            foreach (var x in all)
            {
                n++;
                var t = Stopwatch.StartNew();
                bool own = loader.HasOwnVersion(x), pic = game.HasPerfectWorldVersion(icon(x));
                if (t.Elapsed.TotalMilliseconds > worst) (worst, slowest) = (t.Elapsed.TotalMilliseconds, $"{kind} {name(x)}");
                if (own && pic) both++;
                else if (own) files.Add(name(x));
                else if (pic) picture.Add(name(x));
            }
            Console.WriteLine($"{kind}: {n}, with both {both}, only another picture {picture.Count}: {string.Join(", ", picture)}\n   only other files {files.Count}: {string.Join(", ", files)}");
        }
        // one entry per finish and weapon; every finish is only looked at once
        List("weapons", cat.Skins.Where(s => s.PaintIndex > 0 && !s.IsGloves), s => s.IconPath, s => s.FullName);
        List("gloves", cat.Skins.Where(s => s.PaintIndex > 0 && s.IsGloves), s => s.IconPath, s => s.FullName);
        List("misc", cat.Skins.Where(s => s.IsKept), s => s.IconPath, s => s.FullName);
        List("stickers", cat.Stickers, s => s.IconPath, s => s.Name);
        List("patches", cat.Patches, s => s.IconPath, s => s.Name);
        Console.WriteLine($"the slowest look: {worst:0.0} ms, {slowest}");
        return 0;
    }

    /// <summary>--glitter-list: every material of the game that has glitter, by shader and folder.</summary>
    public static int Glitter()
    {
        using var game = GameFiles.Open(Cs2Locator.Find());
        var found = new ConcurrentBag<(string Shader, string How, string Path)>();
        int n = 0;
        Parallel.ForEach(game.Paths("vmat_c", ""), path =>
        {
            Interlocked.Increment(ref n);
            Params? p = null;
            try { p = Params.Read(game, path + ".vmat", false); } catch (Exception) { }
            if (p == null) return;
            var how = string.Join("+", p.Where(x => x.Key.Contains("litter", StringComparison.OrdinalIgnoreCase) && x.Key is not (['g', '_', 't', ..]) && x.Value is float f && f != 0 && (x.Key.StartsWith("F_") || x.Key.StartsWith("g_b"))).Select(x => x.Key).Order());
            if (how.Length > 0) found.Add((p.Shader, how, path));
        });
        Console.WriteLine($"{n} materials");
        foreach (var g in found.GroupBy(x => (x.Shader, x.How, Folder: string.Join('/', x.Path.Split('/').Take(3)))).OrderBy(g => g.Key.ToString()))
            Console.WriteLine($"{g.Count(),5}  {g.Key.Shader}  {g.Key.How}  {g.Key.Folder}  e.g. {string.Join(", ", g.Take(4).Select(x => Path.GetFileName(x.Path)))}");
        return 0;
    }

    /// <summary>--versions-test folder: the window's Perfect World switch and its glitter switch.</summary>
    public static int Window(string folder)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("CS2WS_DATA is needed"); return 1; }
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        (w.Width, w.Height) = (1600, 940);
        int bad = 0, n = 0;
        void Check(string what, bool ok, string more = "") { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what} {more}"); }
        void Wait(double s = 0.3) => SelfTest.Pump(() => false, s);
        Card Skin(string key, int paint) => w.FindCard(BrowseMode.Skins, c => c.Skin!.WeaponKey == key && c.Skin.PaintIndex == paint)!;
        void Pick(Card c) { w.Pick(c); SelfTest.Pump(() => !w.TestReading, 10); Wait(); }
        bool Row(double s = 5) { SelfTest.Pump(() => w.PwRow.IsVisible, s); return w.PwRow.IsVisible; }

        // Perfect World: also what only has other files
        foreach (var (key, paint) in new[] { ("coin:6130", 0), ("coin:6101", 0), ("coin:6019", 0), ("glock", 789), ("p250", 813), ("usp_silencer", 504) })
        {
            var c = Skin(key, paint);
            if (c == null) { Check("the item " + key + "/" + paint, false); continue; }
            Pick(c);
            Check($"{c.FullName}: the switch is there, off", Row() && w.PwBox.IsChecked != true && !w.BuildRequest().PerfectWorld);
            w.PwBox.IsChecked = true;
            Wait();
            Check("   and on it goes to Blender", w.BuildRequest().PerfectWorld);
        }
        Pick(Skin("ak47", 282));
        Check("an ordinary skin has none", !Row(1.5));
        var smfc = w.FindCard(BrowseMode.Stickers, c => ((Sticker)c.Payload).Id == 3454)!;
        w.TestSetSticker(1, smfc);
        Check($"with {smfc.Name} it has one", Row());
        w.PwToggle.IsChecked = true;
        Pick(Skin("coin:6101", 0));
        Check("the switch above the list decides for new ones", Row() && w.PwBox.IsChecked == true && w.BuildRequest().PerfectWorld);
        w.Set3D(true);
        Wait();
        using var view = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
        void Draw(string name) { Wait(); w.TestStage(view, Path.Combine(folder, name + ".view.png"), () => SelfTest.Pump(() => true, 0.01)); Wait(); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Draw("dust2_pw");
        w.PwToggle.IsChecked = false;
        Wait();
        Check("off again", w.PwBox.IsChecked != true && !w.BuildRequest().PerfectWorld);
        Draw("dust2");
        Check("a pin has no glitter switch", !w.GlitterRow.IsVisible);

        // glitter
        Pick(Skin("deagle", 938));
        Draw("deagle_big");
        Check("a glitter skin has the switch, big", w.GlitterRow.IsVisible && w.GlitterSize.SelectedIndex == 0 && !w.BuildRequest().SmallFlakes);
        w.GlitterSize.SelectedIndex = 1;
        Draw("deagle_small");
        Check("a click makes it small", w.Stage.SmallFlakes && w.BuildRequest().SmallFlakes);
        w.GlitterSize.SelectedIndex = 0;
        w.SetWorkspace(1);
        Draw("deagle_viewmodel");
        Check("first person: small by itself", w.GlitterRow.IsVisible && w.GlitterSize.SelectedIndex == 1 && w.Stage.SmallFlakes && w.BuildRequest().SmallFlakes);
        w.GlitterSize.SelectedIndex = 0;
        Wait();
        Check("   and big with a click", !w.Stage.SmallFlakes && !w.BuildRequest().SmallFlakes);
        w.SetWorkspace(2);
        Wait();
        Check("agents: big", w.GlitterSize.SelectedIndex == 0 && !w.Stage.SmallFlakes);
        w.SetWorkspace(1);
        w.SetWorkspace(0);
        Wait();
        Check("back to the items: big", w.GlitterSize.SelectedIndex == 0 && !w.Stage.SmallFlakes);
        w.Set3D(true);
        Pick(Skin("ak47", 282));
        Draw("ak");
        Check("a skin without glitter has no switch", !w.GlitterRow.IsVisible);
        var faze = w.FindCard(BrowseMode.Stickers, c => ((Sticker)c.Payload).Id == 7949)!;
        w.TestSetSticker(1, faze);
        Draw("ak_sticker");
        Check($"with {faze.Name} it has one", w.GlitterRow.IsVisible);
        w.Undo();
        Draw("ak_none");
        Check("without it none again", !w.GlitterRow.IsVisible);
        w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Name == "Lil' Monster")!);
        Draw("ak_charm");
        Check("with a glitter charm it has one", w.GlitterRow.IsVisible);
        Console.WriteLine($"{n} checks, {bad} failed");
        return bad;
    }
}
