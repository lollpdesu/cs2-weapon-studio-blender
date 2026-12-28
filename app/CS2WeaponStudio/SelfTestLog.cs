using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CS2WeaponStudio.Ui;

namespace CS2WeaponStudio;

static class SelfTestLog
{
    /// <summary>--log-test folder: a real window with the live log. Goes through the 3D view's materials and saves a picture of each: with
    /// CS2WS_GL=desktop through plain OpenGL, as on Linux.</summary>
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        LiveLog.Start();
        ErrorLog.Start();
        MainWindow.ShowLog = true;
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        var app = Program.BuildAvaloniaApp();
        Avalonia.Logging.Logger.Sink = new LiveLog.Framework();
        app.AfterSetup(_ => Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var w = new MainWindow { ShowActivated = false };
                w.Show();
                await w.Ready;
                (w.Width, w.Height) = (1500, 900);
                async Task Wait(Func<bool> until, double most = 30) { var t = Environment.TickCount64; while (!until() && Environment.TickCount64 - t < most * 1000) await Task.Delay(20); }
                async Task Shot(string name, double time = -1)
                {
                    await Task.Delay(300);
                    await Wait(() => w.Stage.TestSettled);
                    if (time >= 0) { w.Stage.Seek(time); await Task.Delay(400); }
                    await Task.Delay(500);
                    w.Stage.TestPicture = Path.Combine(folder, name + ".png");
                    await Wait(() => w.Stage.TestPicture == null, 5);
                    Check($"{name}: {w.Stage.Info}", w.Stage.TestSettled && File.Exists(Path.Combine(folder, name + ".png")));
                }
                void Item(string key, string name) => w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.WeaponKey == key && (name == "" || s.Name == name))!);
                Item("ak47", "Case Hardened");
                w.Set3D(true);
                await Wait(() => w.SlotCount > 0);
                foreach (var (i, sub) in new[] { (1, "Holo"), (2, "Gold"), (3, "Foil"), (4, "Glitter") })
                    if (w.FindCard(BrowseMode.Stickers, c => c.Sub == sub) is { } st) w.TestSetSticker(i, st);
                w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Name == "Butane Buddy")!);
                w.StatTrakBox.IsChecked = w.NameTagBox.IsChecked = true;
                w.NameTagText.Text = "Test";
                await Task.Delay(1500);
                await Shot("ak");
                (w.WetSlider.Value, w.FrostSlider.Value) = (0.7, 1);
                await Shot("ak_wet");
                (w.WetSlider.Value, w.FrostSlider.Value) = (0, 0);
                Item("deagle", "Printstream");
                await Shot("deagle");
                Item("molotov", "");
                await Shot("molotov");
                // the 8 Ball in the real view: shaken until every answer came
                Item("ak47", "Redline");
                w.TestSetCharm(w.FindCard(BrowseMode.Charms, c => c.Name.StartsWith("8 Ball"))!);
                w.Stage.LookFrom(-1.1f, 0.05f);
                await Shot("ball_before");
                Check("it is the ball", w.Stage.TestAnswers);
                var said = new HashSet<int>();
                int shaken = 0;
                w.Stage.Answered += x => { said.Add(x); shaken++; };
                for (int i = 0; i < 14 && said.Count < 3; i++)
                {
                    for (int k = 0; k < 40; k++) { w.Stage.TestTurn(k / 6 % 2 == 0 ? 6 : -6, 1 / 60f); }
                    if (i == 0) { await Task.Delay(150); w.Stage.TestPicture = Path.Combine(folder, "ball_shaken.png"); await Task.Delay(400); }
                    for (int k = 0; k < 200; k++) w.Stage.TestTurn(0, 1 / 60f);
                }
                Check($"shaken {shaken} times: {string.Join(", ", said.Order())}", said.Count == 3);
                await Shot("ball_after");
                w.SetViewmodel(true);
                Item("ak47", "Redline");
                await Wait(() => w.TestSequence.Count > 0 && w.TestSequence[0].Path.Contains("ak47"));
                w.TestSetSequence("Shoot 1");
                await Shot("vm_shot", 0.03);
                Item("molotov", "");
                await Wait(() => w.TestSequence.Count > 0 && w.TestSequence[0].Path.Contains("molotov"));
                w.TestSetSequence("Pull Pin");
                await Shot("vm_fire", 1.2);
                w.SetWorkspace(2);
                w.Pick(w.FindCard(BrowseMode.Agents, c => c.Name.StartsWith("Cmdr. Davida"))!);
                Item("ak47", "Redline");
                await Shot("agent");
                w.TestSetSequence("Defuse");
                await Shot("agent_defuse", 1);
                w.Stage.Play(true);
                w.Stage.FrameLog = [];
                await Task.Delay(4000);
                w.Stage.FrameLog = null;
                Console.WriteLine("log lines: " + LiveLog.All().Count);
                Check("no problem in the log", LiveLog.All().All(l => !l.Problem));
                foreach (var l in LiveLog.All().Where(l => l.Problem)) Console.WriteLine("   " + l);
            }
            catch (Exception e) { bad++; Console.WriteLine("FAIL " + e); }
            Console.WriteLine($"{n} checks, {bad} problems");
            (Avalonia.Application.Current!.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)!.Shutdown(bad);
        }));
        return app.StartWithClassicDesktopLifetime([]);
    }

    /// <summary>--log-window folder: the log window with lines, only the problems, and what follows while somebody reads.</summary>
    public static int Window(string folder)
    {
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LiveLog.Start();
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        void Wait(double s) => SelfTest.Pump(() => false, s);
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 60);
        w.SetWorkspace(2);
        w.MenuLog.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
        Wait(0.5);
        var log = w.TestLog!;
        Check("Edit > Log opens it", log is { IsVisible: true } && w.MenuLog.Parent is Avalonia.Controls.MenuItem { Header: "_Edit" });
        int Rows() => log.View.Rows;
        int before = Rows();
        Check($"{before} lines", before > 5 && before == LiveLog.All().Sum(l => l.Text.Split('\n').Length));
        Console.Error.WriteLine("add-on: something that went wrong");
        try { throw new InvalidOperationException("an example"); } catch (Exception e) { LiveLog.Problem("error", e.ToString()); }
        for (int i = 0; i < 5; i++) LiveLog.Note("test", "again and again");
        LiveLog.Note("test", "another");
        Wait(0.6);
        var all = LiveLog.All();
        Check("errors of the program are problems", all.Any(l => l is { Area: "add-on", Text: "something that went wrong", Problem: true }));
        Check("repeated lines are counted", all.Any(l => l.Text == "(the same 4 more times)") && all.Count(l => l.Text == "again and again") == 1);
        log.CaptureRenderedFrame()?.Save(Path.Combine(folder, "all.png"));
        log.ProblemsBox.IsChecked = true;
        Wait(0.4);
        Check($"only problems: {Rows()}", Rows() == all.Where(l => l.Problem).Sum(l => l.Text.Split('\n').Length));
        log.CaptureRenderedFrame()?.Save(Path.Combine(folder, "problems.png"));
        log.ProblemsBox.IsChecked = false;
        for (int i = 0; i < 300; i++) LiveLog.Note("test", "line " + i);
        Wait(0.6);
        Check($"it follows: {log.View.Top:0} of {log.View.Lowest:0}", log.View.Lowest > 1000 && log.View.Top == log.View.Lowest);
        log.View.Top = 200;
        Wait(0.2);
        LiveLog.Note("test", "later");
        Wait(0.5);
        Check($"but not while somebody reads further up: {log.View.Top:0}", log.View.Top == 200);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 6000; i++) LiveLog.Note("test", "many " + i);
        double each = watch.Elapsed.TotalMilliseconds / 6000;
        Wait(1);
        Check($"6,000 lines at once: {each * 1000:0} microseconds each, {Rows()} shown", each < 0.2 && Rows() <= 6000);
        var file = new StreamReader(new FileStream(LiveLog.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)).ReadToEnd();
        Check("the file has them too", file.Contains("many 5999") && file.Contains("something that went wrong"));
        w.Close();
        Wait(0.2);
        Check("it closes with the program", w.TestLog == null);
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad;
    }

    /// <summary>--ball-test folder: the 8 Ball gives another answer when it is shaken, as in the game.</summary>
    public static int Ball(string folder)
    {
        Directory.CreateDirectory(folder);
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        // what counts as a shake. speed: degrees a second, half: how long it goes one way
        static (int Shakes, float Since) Turn(float speed, float half, float seconds, float fps)
        {
            var s = new View3D.ShakeSense();
            int shakes = 0;
            for (int i = 0; i < seconds * fps; i++) if (s.Feel(speed / fps * ((int)(i / fps / half) % 2 == 0 ? 1 : -1), 0, 1 / fps)) shakes++;
            return (shakes, s.Since);
        }
        foreach (float fps in new[] { 60f, 144f, 165f, 240f })
            Check($"{fps:0} pictures a second: to and fro {Turn(300, 0.12f, 1.5f, fps).Shakes}, for 7 seconds {Turn(300, 0.12f, 7, fps).Shakes}, one way {Turn(300, 9, 3, fps).Shakes}, slowly to and fro {Turn(40, 0.12f, 3, fps).Shakes}, looking left and right {Turn(200, 0.5f, 5, fps).Shakes}",
                Turn(300, 0.12f, 1.5f, fps).Shakes == 1 && Turn(300, 0.12f, 7, fps).Shakes is 2 or 3 && Turn(300, 9, 3, fps).Shakes == 0 && Turn(40, 0.12f, 3, fps).Shakes == 0 && Turn(200, 0.5f, 5, fps).Shakes == 0);

        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 60);
        (w.Width, w.Height) = (1500, 900);
        void Wait(double s) => SelfTest.Pump(() => false, s);
        Card Charm(string name) => w.FindCard(BrowseMode.Charms, c => c.Name.StartsWith(name))!;
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!);
        SelfTest.Pump(() => w.SlotCount > 0, 30);
        w.Set3D(true);
        w.TestSetCharm(Charm("Hot Wurst"));
        Wait(0.3);
        w.Stage.Selected = View3D.WeaponView.CharmCode;
        Wait(0.3);
        Check("another charm has no answer", w.CharmFields.IsVisible && !w.CharmAnswerRow.IsVisible && w.BuildRequest().Charm!.Answer == 0);
        w.TestSetCharm(Charm("8 Ball"));
        w.Stage.Selected = View3D.WeaponView.CharmCode;
        Wait(0.5);
        Check($"the 8 Ball has one, MID at first: {w.CharmAnswer.SelectedIndex}", w.CharmAnswerRow.IsVisible && w.CharmAnswer.SelectedIndex == 2 && w.Stage.Answer == 0);
        w.CharmAnswer.SelectedIndex = 0;
        Wait(0.6);
        Check("A is picked and goes to Blender", w.Stage.Answer == 2 && w.BuildRequest().Charm!.Answer == 2);
        w.CaptureRenderedFrame()?.Save(Path.Combine(folder, "panel.png"));
        w.CharmAnswer.SelectedIndex = 1;
        Wait(0.6);
        w.Undo();
        Wait(0.6);
        Check($"undo: {w.Stage.Answer}, the panel {w.CharmAnswer.SelectedIndex}", w.Stage.Answer == 2 && w.CharmAnswer.SelectedIndex == 0);
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad;
    }

    /// <summary>--log-clean: what must not get into a log.</summary>
    public static int Clean()
    {
        int bad = 0;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var me = Environment.UserName;
        LiveLog.Hide("Some Body");
        foreach (var (text, want) in new[]
                 {
                     (Path.Combine(home, "Games", "x.vpk"), Path.Combine("~", "Games", "x.vpk")),
                     ($"/run/media/{me}/disk/SteamLibrary", "/run/media/(user)/disk/SteamLibrary"),
                     ($"Could not find '/mnt/{me}'", "Could not find '/mnt/(user)'"),
                     ("https://steamcommunity.com/id/somebody/inventory/#730 failed", "https://steamcommunity.com/(profile) failed"),
                     ("steam://run/730//+csgo_econ_action_preview%20S76561198000000001A1D1 x", "steam://(inspect link) x"),
                     ("number 76561198000000001.", "number (Steam number)."),
                     ("82 skins in the inventory of Some Body", "82 skins in the inventory of (name)"),
                     ("ak47/282/1/H", "ak47/282/1/H"),
                 })
        {
            var got = LiveLog.Clean(text);
            if (got != want) bad++;
            Console.WriteLine($"{(got == want ? "ok  " : "FAIL")} {got.Replace(me, "<me>")}");
        }
        return bad;
    }
}
