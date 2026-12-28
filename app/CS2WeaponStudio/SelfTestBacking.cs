using Avalonia;
using Avalonia.Headless;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// The backing of a loose sticker: its card, its one sticker, and what it leaves alone on the guns.
static class SelfTestBacking
{
    /// --backing-test folder : folder is for the pictures
    public static int Run(string folder)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("CS2WS_DATA is needed"); return 1; }
        Directory.CreateDirectory(folder);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        void Wait(double s = 0.3) => SelfTest.Pump(() => false, s);
        void Shot(string name) { Wait(1.2); w.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        Card Skin(string key, int paint = 0) => w.FindCard(BrowseMode.Skins, c => c.Skin!.WeaponKey == key && c.Skin.PaintIndex == paint)!;
        Card Sticker(int id) => w.FindCard(BrowseMode.Stickers, c => ((Sticker)c.Payload).Id == id)!;
        string On() => string.Join(",", w.BuildRequest().Stickers.Select(s => $"{s.Slot}:{s.StickerId}:{s.Wear}"));
        void Pick(Card c) { w.Pick(c); SelfTest.Pump(() => !w.TestReading, 10); Wait(); }

        var backing = Skin(WeaponModels.Backing);
        using (var own = IconLoader.Own(backing.Skin!.IconPath)) Check("its own picture", own != null, backing.Skin.IconPath);
        Check("name, tab and number", backing.FullName == "Sticker Backing" && backing.Skin.Category == "Misc" && backing.Skin.DefIndex == 1209, $"{backing.FullName} {backing.Skin.DefIndex}");
        w.TestFilter("Misc", "set:equipment");
        Wait();
        Check("an entry in the sidebar", w.TestRows.Count(r => r.Text == "Sticker Backing") == 1);
        Shot("misc");
        foreach (var text in new[] { "sticker backing", "loose sticker" })
        {
            w.TestFilter("All", "");
            w.TestSearch(text);
            Check($"\"{text}\" finds it", w.Shown.Contains(backing));
        }
        w.TestSearch("");

        // a gun with stickers first: they have to be there again afterwards
        Pick(Skin("ak47"));
        w.TestSetSticker(1, Sticker(12421));
        w.TestSetSticker(3, Sticker(75));
        w.TestSetCharm(w.FindCards(BrowseMode.Charms)[0]);
        Wait();
        var gun = On();
        Pick(backing);
        Check("it opens with the Titan of its picture", On() == "0:76:0", On());
        var r = w.BuildRequest();
        Check("no charm on it", r.Charm == null && !w.SendSummary.Text!.Contains("charm"), w.SendSummary.Text ?? "");
        Check("only what it has", !w.StatTrakRow.IsVisible && !w.NameTagRow.IsVisible && !w.PatternRow.IsVisible && !w.ModelRow.IsVisible && !w.WearSection.IsVisible && !w.ArmatureRow.IsVisible && !r.Armature && w.SlotStrip.IsVisible && w.StripTitle.Text == "Sticker"
            && w.TestTileRow.Count == 1, $"{w.TestTileRow.Count} tiles, {w.StripTitle.Text}");
        Shot("backing");
        w.TestSetSticker(1, Sticker(12421));
        Wait();
        Check("another sticker", On() == "0:12421:0", On());
        w.Undo();
        Wait();
        Check("Undo", On() == "0:76:0", On());
        w.Redo();
        Wait();
        w.Set3D(true);
        Shot("backing_3d");
        using var view = new Offscreen((int)w.Stage.Bounds.Width, (int)w.Stage.Bounds.Height);
        w.TestStage(view, Path.Combine(folder, "backing_3d.view.png"), () => SelfTest.Pump(() => true, 0.01));
        Check("the 3D view", w.Selected3D is { } t && t.StartsWith("Sticker Backing, 1 sticker"), w.Selected3D ?? "");
        Check("the words beside it", w.PlaceTitle.Text == "Sticker" && (string)w.LookLeft.Content! == "Front" && (string)w.LookRight.Content! == "Back");
        Check("all of the sticker is on it", w.Stage.TestVisible(1) > 0.99f, $"{w.Stage.TestVisible(1)}");
        w.Set3D(false);

        // its link is the one the game has for a loose sticker
        var text0 = w.MakeLink()!;
        var link = InspectLink.Decode(text0);
        Check("as a link", link.DefIndex == 1209 && link.Stickers.Count == 1 && link.Stickers[0].StickerId == 12421 && link.Charms.Count == 0, $"{link}");
        Pick(Skin("ak47"));
        Check("the gun has its stickers again", On() == gun, $"{On()} instead of {gun}");
        Check("and its charm", w.BuildRequest().Charm != null);
        w.LoadLink(text0);
        SelfTest.Pump(() => !w.TestReading, 10);
        Wait();
        Check("a loose sticker's link", w.TestSelected == "Sticker Backing" && On() == "0:12421:0", $"{w.TestSelected} {On()}");
        Pick(Skin("awp"));
        Check("after a link nothing comes back", On() == "", On());

        var before = w.TestStateJson();
        Pick(backing);
        var state = w.TestStateJson();
        Pick(Skin("ak47"));
        w.TestRestore(System.Text.Json.JsonSerializer.Deserialize(state, StateJson.Default.ItemState)!);
        SelfTest.Pump(() => !w.TestReading, 10);
        Wait();
        Check("saved and opened again", On() == "0:76:0" && w.TestSelected == "Sticker Backing", On());

        w.TestShowInventory([link, new LinkItem(7, 0, 0.1, 0, false, 0, "", [], [])]);
        Wait();
        Check("not in the inventory list", w.TestInventoryRows == 1, $"{w.TestInventoryRows}");
        w.SetViewmodel(true);
        w.TestFilter("Misc", "set:equipment");
        Wait();
        Check("nobody holds it", w.TestRows.All(x => x.Text != "Sticker Backing") && !w.Shown.Contains(backing));
        w.SetViewmodel(false);
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad;
    }
}
