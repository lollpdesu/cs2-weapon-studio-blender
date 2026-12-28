using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio;

/// <summary>Checks of the texture folder: finding and deleting the days, the weekly question, the settings, and what goes to Blender.</summary>
static class SelfTestTextures
{
    /// --texture-test folder [blender | bin] : folder is a scratch folder. blender: also sends items to the Blender on the test port. bin: puts one
    /// small folder of the test into the real recycle bin
    public static int Run(string[] a)
    {
        if (a.Length == 0 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("a scratch folder and CS2WS_DATA are needed"); return 1; }
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        var root = Path.Combine(Path.GetFullPath(a[0]), "textures-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);

        // ---------------------------------------------------------------- the folder
        JsonArray Texts(string[]? a) => new((a ?? []).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        string Day(string name, int files, string[]? items = null, string[]? projects = null)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            var list = new JsonObject();
            for (int i = 0; i < files; i++) { File.WriteAllBytes(Path.Combine(dir, $"texture_{i}.png"), new byte[300_000]); list[$"texture_{i}.png"] = 300_000; }
            list["gone.png"] = 5;                           // the user deleted it
            list["../outside.txt"] = 5;                     // never outside the folder
            File.WriteAllText(Path.Combine(dir, "cs2-textures.json"), new JsonObject { ["version"] = 1, ["files"] = list, ["items"] = Texts(items), ["projects"] = Texts(projects) }.ToJsonString());
            return dir;
        }
        File.WriteAllText(Path.Combine(root, "outside.txt"), "mine");
        var project = Path.Combine(root, "vault.blend");
        File.WriteAllText(project, "a project");
        var first = Day("2026-12-08", 3, ["AK-47 | Redline"]);
        var second = Day("2026-12-15", 4, ["M4A4 | Howl", "Karambit | Doppler", "Sport Gloves | Vice"], [project, Path.Combine(root, "deleted.blend")]);
        Directory.CreateDirectory(Path.Combine(root, "2026-12-16"));                                // no list: not ours
        File.WriteAllText(Path.Combine(root, "2026-12-16", "holiday.png"), "x");
        Directory.CreateDirectory(Path.Combine(root, "my own textures"));
        Directory.CreateDirectory(Path.Combine(root, "2026-13-45"));
        Directory.CreateDirectory(Path.Combine(root, "2026-12-17"));
        File.WriteAllText(Path.Combine(root, "2026-12-17", "cs2-textures.json"), "{broken");
        var days = SavedTextures.Find(root);
        Check("two days, the newest first", days.Count == 2 && days[0].Folder == second && days[1].Folder == first, string.Join(" ", days.Select(d => d.Folder)));
        Check("only what is there and in the folder", days[0].Files.Count == 4 && days[0].Bytes == 1_200_000 && days.All(d => d.Files.All(f => Path.GetDirectoryName(f) == d.Folder)));
        Check("only projects that still exist", days[0].Projects.SequenceEqual([project]), string.Join(" ", days[0].Projects));
        Check("no folder, no days", SavedTextures.Find("").Count == 0 && SavedTextures.Find(Path.Combine(root, "nowhere")).Count == 0);
        List<string> binned = [];
        string Bin(List<string> paths) { binned.AddRange(paths); foreach (var p in paths) if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p); return ""; }
        File.WriteAllText(Path.Combine(first, "my notes.txt"), "keep me");
        Check("a file of the user's stays", SavedTextures.Delete(days[1], Bin) == "" && File.Exists(Path.Combine(first, "my notes.txt")) && Directory.GetFiles(first).Length == 1 && !binned.Contains(first), string.Join(" ", binned));
        Check("nothing outside was touched", File.ReadAllText(Path.Combine(root, "outside.txt")) == "mine");
        if (a.Contains("bin"))
        {
            // the real recycle bin, once with a whole folder and once with single files
            var whole = Day("2026-01-01", 2);
            var part = Day("2026-01-02", 2);
            File.WriteAllText(Path.Combine(part, "mine.txt"), "x");
            foreach (var d in SavedTextures.Find(root).Where(d => d.Day.Month == 1)) { var said = SavedTextures.Delete(d); Check("the recycle bin takes " + d.Folder, said == "", said); }
            Check("the folder is gone, the user's file isn't", !Directory.Exists(whole) && Directory.GetFiles(part).Length == 1);
            Console.WriteLine("in the bin: " + root);
        }

        // ---------------------------------------------------------------- the window
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        void Do(Task t) { SelfTest.Pump(() => t.IsCompleted, 300); SelfTest.Pump(() => false, 0.1); t.GetAwaiter().GetResult(); }
        void Shot(Window x, string name) { SelfTest.Pump(() => false, 0.4); x.CaptureRenderedFrame()?.Save(Path.Combine(a[0], name + ".png")); }
        Check("at first everything goes into the .blend", w.TextureMode == TextureMode.Blend && w.TestBlender.Textures == null);
        Do(w.TestAskTextures(DateTime.UtcNow.AddYears(1)));
        Check("without a folder it never asks", w.TestTexturesWindow == null);
        w.TestTextures(TextureMode.Both, root, Bin);
        Check("both: Blender gets the folder and keeps the textures", w.TestBlender.Textures == new Link.TextureTarget(root, true));
        w.TestOpenSettings();
        SelfTest.Pump(() => false, 0.2);
        var settings = w.OwnedWindows.OfType<SettingsWindow>().First();
        Check("the settings show it", settings.TextureSwitch.SelectedIndex == 1 && settings.TexturePath.Text == root && settings.TexturePanel.IsVisible);
        Shot(settings, "settings_both");
        settings.TextureSwitch.SelectedIndex = 2;
        SelfTest.Pump(() => false, 0.2);
        Check("only the folder", w.TextureMode == TextureMode.Folder && w.TestBlender.Textures == new Link.TextureTarget(root, false) && settings.TextureNote.Text!.Contains("links to the folder"));
        Shot(settings, "settings_folder");
        settings.TextureSwitch.SelectedIndex = 0;
        SelfTest.Pump(() => false, 0.2);
        Check("only the .blend", w.TestBlender.Textures == null && !settings.TexturePanel.IsVisible && w.TextureFolder == root);
        Shot(settings, "settings_blend");
        settings.TextureSwitch.SelectedIndex = 1;
        var now = DateTime.UtcNow;
        Do(w.TestAskTextures(now.AddDays(6.9)));
        Check("not before a week", w.TestTexturesWindow == null);
        Do(w.TestAskTextures(now.AddDays(7.1)));
        Check("after a week it asks", w.TestTexturesWindow is { TestRows: 1 } && w.TestTexturesWindow.Question.Text!.StartsWith("Do you want to keep"));
        Day("2026-12-18", 5, ["AWP | Dragon Lore"]);
        w.TestTexturesWindow!.Close();
        SelfTest.Pump(() => false, 0.1);
        Check("closing it keeps everything", SavedTextures.Find(root).Count == 2 && w.TestTexturesWindow == null);
        Do(w.TestAskTextures(now.AddDays(13)));
        Check("and it is quiet for another week", w.TestTexturesWindow == null);
        w.AskTextures = false;
        Do(w.TestAskTextures(now.AddDays(40)));
        Check("switched off it doesn't ask", w.TestTexturesWindow == null);
        w.AskTextures = true;
        Do(w.TestAskTextures(now.AddDays(40)));
        var q = w.TestTexturesWindow!;
        Check("two days in the list, nothing chosen", q.TestRows == 2 && !q.DeleteButton.IsEnabled && !q.Warning.IsVisible);
        Shot(q, "question");
        q.TestTick(1);
        Check("a project that links to them is named", q.DeleteButton.IsEnabled && q.Warning.IsVisible && q.Warning.Text!.StartsWith("vault.blend uses"), q.Warning.Text ?? "");
        Shot(q, "question_warns");
        Do(q.TestDelete());
        Check("deleted, the other day stays", q.TestRows == 1 && !Directory.Exists(second) && binned.Contains(second) && File.Exists(project), string.Join(" ", SavedTextures.Find(root).Select(d => d.Folder)));
        Check("the status bar says so", w.StatusText.Text!.Contains("recycle bin"), w.StatusText.Text ?? "");
        q.TestTick(0);
        Do(q.TestDelete());
        Shot(q, "question_empty");
        Check("the last one too", q.TestRows == 0 && !q.DeleteButton.IsEnabled);
        q.Close();
        SelfTest.Pump(() => false, 0.1);
        Do(w.ShowTextures());
        Check("the menu opens it as well", w.TestTexturesWindow is { TestRows: 0 });
        w.TestTexturesWindow!.Close();

        // ---------------------------------------------------------------- Blender
        if (a.Contains("blender"))
        {
            Do(w.WaitLinked());
            var card = w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!;
            foreach (var mode in new[] { TextureMode.Both, TextureMode.Folder })
            {
                w.TestTextures(mode, root, Bin);
                w.Select(card);
                SelfTest.Pump(() => w.SlotCount > 0, 30);
                w.TestSetSticker(1, w.FindCard(BrowseMode.Stickers, c => c.Sub == "Holo")!);
                w.SetMode(BrowseMode.Skins);
                Do(w.TestSend());
                Console.WriteLine($"{mode}: {w.StatusText.Text}");
                var today = SavedTextures.Find(root).FirstOrDefault();
                Check($"{mode}: today's folder has the textures", today != null && today.Day == DateTime.Today && today.Files.Count > 8 && today.Items.Contains("AK-47 | Redline"), $"{today}");
                Check($"{mode}: the message says so", w.StatusText.Text!.Contains($"textures saved in {DateTime.Today:yyyy-MM-dd}"), w.StatusText.Text);
            }
            w.TestTextures(TextureMode.Both, Path.Combine(root, "unplugged drive"), Bin);
            Do(w.TestSend());
            Console.WriteLine("no folder: " + w.StatusText.Text);
            Check("a folder that is gone doesn't stop the import", w.StatusText.Text!.Contains("only in the .blend") && !w.StatusText.Text.Contains("failed"));
        }
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad;
    }
}
