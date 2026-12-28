using System.IO.Compression;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Update;

namespace CS2WeaponStudio;

/// <summary>Checks of the updates, with made-up releases and a Blender profile of its own.</summary>
static class SelfTestUpdate
{
    static string BlenderVersion => Link.BlenderLink.ProgramVersion;

    /// --self-update-test online : asks the real project page. With restart as the last word the new program also starts.
    /// --self-update-test folder [newer-program] [its version] [restart] : folder is a scratch folder. BLENDER_USER_RESOURCES must point into it, so that the Blender in use
    /// is never touched. newer-program: a build with a higher version; with it the program replaces itself in the end
    public static int Run(string[] a)
    {
        if (a.Length == 1 && a[0] == "online")
        {
            // the real page, as an old version and as this one
            foreach (var v in new[] { "1.0.0", BlenderVersion })
                Console.WriteLine($"{v}: {new ProgramUpdater { Mine = Version.Parse(v) }.Newer().GetAwaiter().GetResult()?.ToString() ?? "nothing newer"}");
            return 0;
        }
        var dir = a.Length > 0 ? Path.GetFullPath(a[0]) : "";
        var profile = Environment.GetEnvironmentVariable("BLENDER_USER_RESOURCES") ?? "";
        if (dir.Length == 0 || profile.Length == 0 || !Path.GetFullPath(profile).StartsWith(dir, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA")))
        {
            Console.WriteLine("BLENDER_USER_RESOURCES must be inside the scratch folder, and CS2WS_DATA set");
            return 1;
        }
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        string Fails(Func<Task> f) { try { f().GetAwaiter().GetResult(); return ""; } catch (UpdateException e) { return e.Message; } }
        Directory.CreateDirectory(dir);

        // ---------------------------------------------------------------- releases
        var work = Directory.CreateDirectory(Path.Combine(dir, "program")).FullName;
        foreach (var f in Directory.GetFiles(work)) File.Delete(f);
        var exe = Path.Combine(work, "CS2WeaponStudio.exe");
        File.WriteAllText(exe, "the old program");
        var data = a.Length > 1 ? File.ReadAllBytes(a[1]) : new byte[100_000];
        string Sum(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
        string Json(string tag, string? digest = null, string? url = null, string? name = null, long? size = null) =>
            $"{{\"tag_name\":\"{tag}\",\"assets\":[{{\"name\":\"cs2_weapon_studio.zip\",\"size\":5,\"digest\":\"sha256:00\",\"browser_download_url\":\"{ProgramUpdater.Files}x/cs2_weapon_studio.zip\"}},"
            + $"{{\"name\":\"{name ?? ProgramUpdater.FileName}\",\"size\":{size ?? data.Length},\"digest\":{(digest == "" ? "null" : $"\"{digest ?? "sha256:" + Sum(data)}\"")},\"browser_download_url\":\"{url ?? ProgramUpdater.Files + "v/" + ProgramUpdater.FileName}\"}}]}}";
        int fetched = 0;
        ProgramUpdater Up(string json, int status = 200, byte[]? sent = null, string mine = "3.0.0") => new()
        {
            Ask = _ => Task.FromResult((status, json)), Mine = Version.Parse(mine), Exe = exe,
            Get = (_, _) => { fetched++; return Task.FromResult<Stream>(new MemoryStream(sent ?? data)); },
        };
        Release? Newer(ProgramUpdater u) => u.Newer().GetAwaiter().GetResult();
        Check("an older release is none", Newer(Up(Json("v2.2.2"))) == null);
        Check("the same release is none", Newer(Up(Json("v3.0.0"))) == null);
        Check("3.0.10 is newer than 3.0.9", Newer(Up(Json("v3.0.10"), mine: "3.0.9"))?.Name == "3.0.10");
        Check("3.1 counts as 3.1.0", Newer(Up(Json("3.1")))?.Name == "3.1.0");
        Check("a release without the program has no file", Newer(Up(Json("v3.0.1", name: "other.exe")))?.Url == "");
        Check("a file from elsewhere doesn't count", Newer(Up(Json("v3.0.1", url: "https://example.com/CS2WeaponStudio.exe")))?.Url == "");
        Check("a file without a checksum doesn't count", Newer(Up(Json("v3.0.1", digest: "")))?.Url == "");
        Check("a file that is far too big doesn't count", Newer(Up(Json("v3.0.1", size: 1L << 40)))?.Url == "");
        Check("a pause of GitHub", Fails(() => Up("", 403).Newer()).Contains("pause"));
        Check("an error page", Fails(() => Up("<html>").Newer()).Contains("unreadable"));
        Check("a list instead of a release", Fails(() => Up("[]").Newer()).Contains("unreadable"));
        Check("no internet", Fails(() => new ProgramUpdater { Ask = _ => throw new HttpRequestException("x") }.Newer()).Contains("reached"));
        // a damaged, a too long and a file that isn't a program: nothing of them stays
        var good = Newer(Up(Json("v3.0.1")))!;
        var changed = (byte[])data.Clone();
        changed[500] ^= 1;
        foreach (var (what, sent) in new[] { ("damaged", changed), ("too long", [.. data, 1]), ("cut off", data[..^1]) })
            Check($"a {what} download is refused", Fails(() => Up("", sent: sent).Download(good)).Contains("damaged") && Directory.GetFiles(work).Length == 1, string.Join(" ", Directory.GetFiles(work)));
        var text = "no program"u8.ToArray();
        Check("a file that doesn't start is refused", Fails(() => Up("", sent: text).Download(good with { Size = text.Length, Sha256 = Sum(text) })).Contains("doesn't start") && Directory.GetFiles(work).Length == 1);
        Check("the old program is still there", File.ReadAllText(exe) == "the old program");
        Check("a folder it may write to", Up("").CanReplace());
        Check("no program, no update", !new ProgramUpdater { Exe = Path.Combine(work, "nothing.exe") }.CanReplace());
        // taking its place, and back if the new file is gone
        var fresh = Path.Combine(work, "fresh.exe");
        File.WriteAllText(fresh, "the new program");
        ProgramUpdater.Swap(exe, fresh);
        Check("the new one is in its place", File.ReadAllText(exe) == "the new program" && File.ReadAllText(exe + ".old") == "the old program");
        Up("").Clean();
        Check("the old one is cleared away", Directory.GetFiles(work).Length == 1);
        try { ProgramUpdater.Swap(exe, fresh); Check("a missing file is an error", false); } catch (IOException) { }
        Check("without a new file the program stays", File.ReadAllText(exe) == "the new program" && Directory.GetFiles(work).Length == 1);

        // ---------------------------------------------------------------- a Blender from Flatpak, as Flathub's lies there
        var box = Path.Combine(dir, "flatpak");
        if (Directory.Exists(box)) Directory.Delete(box, true);
        var boxed = new BlenderAddon { Running = () => [], FlatpakApps = [Path.Combine(box, "nothing"), Path.Combine(box, "apps")], FlatpakData = Path.Combine(box, "data"), Override = Path.Combine(box, "not this one") };
        BlenderInstall? Boxed() => boxed.Find([], []).FirstOrDefault(x => x.Flatpak);
        Check("no Flatpak, nothing found", Boxed() == null && boxed.Unusable() == "");
        var its = Directory.CreateDirectory(Path.Combine(box, "apps", "org.blender.Blender", "current", "active", "files", "blender")).FullName;
        Directory.CreateDirectory(Path.Combine(its, "4.5"));
        Directory.CreateDirectory(Path.Combine(its, "lib"));
        Check("one that is too old", Boxed() == null && boxed.Unusable().Contains("older"));
        Directory.CreateDirectory(Path.Combine(its, "5.3"));
        Check("the Flatpak is found", Boxed() is { State: AddonState.Missing, Name: "Blender 5.3 (Flatpak)" } f1 && f1.Version == new Version(5, 3), $"{Boxed()}");
        var there = Path.Combine(box, "data", "org.blender.Blender", "config", "blender", "5.3", "extensions", "user_default", "cs2_weapon_studio");
        ZipFile.ExtractToDirectory(Unpack(boxed), there);
        Check("its add-on is seen", Boxed() is { State: AddonState.Current });
        File.AppendAllText(Path.Combine(there, "anim.py"), "\n# changed\n");
        Check("and that it isn't the program's", Boxed() is { State: AddonState.Changed });
        var (command, arguments) = BlenderAddon.Command(Boxed()!, Path.Combine(box, "addon.zip"));
        Check("it is installed through flatpak", command == "flatpak" && string.Join(' ', arguments) == $"run --filesystem={box}:ro org.blender.Blender --factory-startup --command extension install-file --repo user_default --no-prefs {Path.Combine(box, "addon.zip")}", string.Join(' ', arguments));
        string Unpack(BlenderAddon a) { var z = Path.Combine(box, "package.zip"); using (var to = File.Create(z)) using (var from = a.Package()) from.CopyTo(to); return z; }

        // ---------------------------------------------------------------- the add-on, in a profile of its own
        var mine = new BlenderAddon { Running = () => [] };
        Console.WriteLine($"the program carries add-on {mine.Version}");
        using (var zip = new ZipArchive(mine.Package()))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Console.WriteLine($"{names.Count} files, {zip.Entries.Sum(e => e.Length) / 1e6:0.0} MB");
            Check("the package is as Blender wants it", names.Contains("blender_manifest.toml") && names.Contains("sourceio/pylib/windows/pylib.pyd") && names.All(n => !n.Contains('\\')));
            Check("nothing in it that doesn't belong there", !names.Any(n => n.Contains("__pycache__") || n.EndsWith(".pyc") || n.EndsWith(".blend1") || n.EndsWith(".zip")));
        }
        if (Directory.Exists(profile)) Directory.Delete(profile, true);
        Directory.CreateDirectory(Path.Combine(profile, "config"));
        var prefs = Path.Combine(profile, "config", "userpref.blend");
        File.WriteAllText(prefs, "the user's preferences");
        var folder = Path.Combine(profile, "extensions", "user_default", "cs2_weapon_studio");
        var other = Directory.CreateDirectory(Path.Combine(profile, "extensions", "user_default", "someone_elses")).FullName;
        File.WriteAllText(Path.Combine(other, "file.py"), "x = 1");
        var libraries = Cs2Locator.Libraries();
        BlenderInstall Now(BlenderAddon? x = null) => (x ?? mine).Find([], libraries).First();
        var b = Now();
        Console.WriteLine($"{b.Name}: {b.Exe}");
        Check("it looks in the scratch profile", Path.GetFullPath(b.Extensions).StartsWith(dir, StringComparison.OrdinalIgnoreCase), b.Extensions);
        if (bad > 0) { Console.WriteLine($"{bad} problems"); return 1; }
        Check("no add-on yet", b.State == AddonState.Missing);
        Check("not while Blender is open", Fails(() => new BlenderAddon { Running = () => [b.Exe] }.Install(b)).Contains("Close Blender") && !Directory.Exists(folder));
        Check("it is installed", Fails(() => mine.Install(b)) == "" && Now().State == AddonState.Current, Now().ToString());
        void Manifest(string version) => File.WriteAllText(Path.Combine(folder, "blender_manifest.toml"), System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Path.Combine(folder, "blender_manifest.toml")), "(?m)^version = \"[^\"]+\"", $"version = \"{version}\""));
        File.AppendAllText(Path.Combine(folder, "anim.py"), "\n# changed\n");
        Check("a changed file is seen", Now().State == AddonState.Changed);
        File.WriteAllText(Path.Combine(folder, "left_over.py"), "");
        Manifest("2.2.2");
        Check("an older add-on is seen", Now() is { State: AddonState.Older, Addon: "2.2.2" });
        Check("it is updated", Fails(() => mine.Install(Now())) == "" && Now().State == AddonState.Current);
        Check("files of the old version are gone", !File.Exists(Path.Combine(folder, "left_over.py")));
        File.Delete(Path.Combine(folder, "blender_manifest.toml"));
        Check("a broken one is seen", Now().State == AddonState.Broken);
        Check("and repaired", Fails(() => mine.Install(Now())) == "" && Now().State == AddonState.Current);
        Manifest("9.0.0");
        Check("a newer one stays", Now().State == AddonState.Newer && Fails(() => mine.Install(Now())).Contains("doesn't replace"));
        Manifest(mine.Version);
        var apart = Path.Combine(profile, "extensions", "mine");
        Directory.CreateDirectory(apart);
        Directory.Move(folder, Path.Combine(apart, "cs2_weapon_studio"));
        Check("one in another place is left alone", Now().State == AddonState.Elsewhere && Fails(() => mine.Install(Now())).Contains("doesn't replace"));
        Directory.Move(Path.Combine(apart, "cs2_weapon_studio"), folder);
        Directory.Delete(apart);
        Check("Blender's preferences weren't touched", File.ReadAllText(prefs) == "the user's preferences" && Directory.GetFiles(Path.Combine(profile, "config")).Length == 1, string.Join(" ", Directory.GetFiles(Path.Combine(profile, "config"))));
        Check("other add-ons weren't touched", File.ReadAllText(Path.Combine(other, "file.py")) == "x = 1");
        Check("nothing is left in the data folder", !Directory.Exists(Path.Combine(AppPaths.DataFolder, "addon")) || Directory.GetFiles(Path.Combine(AppPaths.DataFolder, "addon")).Length == 0);

        // ---------------------------------------------------------------- the window
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        void Do(Task t) { SelfTest.Pump(() => t.IsCompleted, 60); SelfTest.Pump(() => false, 0.1); t.GetAwaiter().GetResult(); }
        void Shot(Window x, string name) { SelfTest.Pump(() => false, 0.4); x.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png")); }
        bool open = true;
        var blender = new BlenderAddon { Running = () => open ? [b.Exe] : [] };
        Manifest("2.2.2");
        w.AutoUpdate = true;
        w.TestUpdates(Up(Json("v3.0.0")), blender);
        Do(w.TestWatchAddon());
        Check("with Blender open it waits", w.TestUpdateText == "Close Blender to update the add-on" && Now().State == AddonState.Older, w.TestUpdateText);
        w.TestOpenSettings();
        Do(w.CheckProgram(true));
        var settings = w.OwnedWindows.OfType<SettingsWindow>().First();
        Shot(settings, "settings_waits");
        Shot(w, "window_waits");
        Check("the newest version says so", w.UpdateInfo().Program.Contains("is the newest"), w.UpdateInfo().Program);
        open = false;
        Do(w.TestWatchAddon());
        Check("once Blender is closed the add-on is updated", Now().State == AddonState.Current && w.TestUpdateText == "", w.UpdateInfo().ToString());
        Check("and the window says so", w.StatusText.Text?.Contains("was updated to " + mine.Version) == true, w.StatusText.Text ?? "");
        Shot(settings, "settings_current");
        w.AutoUpdate = false;
        Manifest("2.2.2");
        w.TestUpdates(Up(Json("v3.0.0")), blender);
        Do(w.TestWatchAddon());
        Check("without automatic updates it only offers", Now().State == AddonState.Older && w.TestUpdateText == "Update the Blender add-on" && w.UpdateInfo().Can == "Update Add-on", w.TestUpdateText);
        Do(w.AskForAddon());
        Check("and does it on a click", Now().State == AddonState.Current && w.UpdateInfo().Can == "", w.UpdateInfo().ToString());
        Directory.Delete(folder, true);
        w.AutoUpdate = true;
        w.TestUpdates(Up(Json("v3.0.0")), blender);
        Do(w.TestWatchAddon());
        Check("a missing add-on is never installed unasked", !Directory.Exists(folder) && w.TestUpdateText == "Install the Blender add-on", w.TestUpdateText);
        open = true;
        Do(w.AskForAddon());
        Check("asked for while Blender is open, it waits", !Directory.Exists(folder) && w.TestUpdateText == "Close Blender to install the add-on", w.TestUpdateText);
        open = false;
        Do(w.TestWatchAddon());
        Check("then it is installed, and the note says what is left to do", Now().State == AddonState.Current && w.UpdateInfo().Addon.Contains("Switch it on"), w.UpdateInfo().Addon);
        Shot(settings, "settings_new");
        // an installation that fails is tried once
        Manifest("2.2.2");
        int tries = 0;
        var stuck = new BlenderAddon { Running = () => { tries++; return tries % 2 == 0 ? [b.Exe] : []; } };
        w.TestUpdates(Up(Json("v3.0.0")), stuck);
        Do(w.TestWatchAddon());
        Check("a failed update says so", w.UpdateInfo().Addon.Contains("could not be updated"), w.UpdateInfo().Addon);
        Check("the preferences are still untouched", File.ReadAllText(prefs) == "the user's preferences");

        // ---------------------------------------------------------------- the program itself
        w.TestUpdates(new ProgramUpdater { Ask = _ => Task.FromResult((200, Json("v3.0.1", name: "other.exe"))) }, mine);
        Do(w.CheckProgram());
        Check("a version it can't fetch is named", w.TestUpdateText.Contains("3.0.1 is out"), w.TestUpdateText);
        w.TestUpdates(Up(Json("v3.0.1"), sent: changed), mine);
        Do(w.CheckProgram());
        Check("a damaged download is told", w.UpdateInfo().Program.Contains("damaged"), w.UpdateInfo().Program);
        bool swap = a.Length > 1;
        if (swap)
        {
            // this very program replaces itself: it has to run from the scratch folder
            var self = Environment.ProcessPath!;
            Check("the program runs from the scratch folder", Path.GetFullPath(self).StartsWith(dir, StringComparison.OrdinalIgnoreCase), self);
            if (bad > 0) { Console.WriteLine($"{bad} problems"); return 1; }
            fetched = 0;
            var real = new ProgramUpdater { Ask = _ => Task.FromResult((200, Json("v" + (a.Length > 2 ? a[2] : "3.0.1")))), Get = (_, _) => { fetched++; return Task.FromResult<Stream>(new MemoryStream(data)); } };
            w.TestUpdates(real, mine);
            Do(w.CheckProgram());
            Check("the new version is ready", w.TestUpdateText.StartsWith("Restart for version") && fetched == 1, w.UpdateInfo().Program);
            Shot(w, "window_ready");
            Shot(settings, "settings_ready");
            // a second look takes the file that is already there
            w.TestUpdates(real, mine);
            Do(w.CheckProgram());
            Check("it isn't downloaded twice", fetched == 1 && w.TestUpdateText.StartsWith("Restart"));
        }
        Console.WriteLine($"{checks} checks, {bad} problems");
        if (swap && bad == 0)
        {
            if (a.Length > 3) ProgramUpdater.StartAgain();
            ProgramUpdater.Finish();
        }
        return bad;
    }
}
