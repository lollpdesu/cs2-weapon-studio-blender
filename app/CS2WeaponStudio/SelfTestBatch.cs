using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;

namespace CS2WeaponStudio;

/// <summary>Checks of importing several items of an inventory at once.</summary>
static class SelfTestBatch
{
    /// --batch-test folder [blender] : folder is for the pictures. blender: also imports a dozen items into the Blender on the test port
    public static int Run(string[] a)
    {
        if (a.Length == 0 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CS2WS_DATA"))) { Console.WriteLine("a scratch folder and CS2WS_DATA are needed"); return 1; }
        Directory.CreateDirectory(a[0]);
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var w = new MainWindow();
        w.Show();
        SelfTest.Pump(() => w.Ready.IsCompleted, 120);
        int bad = 0, checks = 0;
        void Check(string what, bool ok, string more = "") { checks++; if (!ok) { bad++; Console.WriteLine($"FAIL {what} {more}"); } }
        void Wait(double s = 0.1) => SelfTest.Pump(() => false, s);
        void Do(Task t, double s = 300) { SelfTest.Pump(() => t.IsCompleted, s); Wait(); if (!t.IsCompleted) throw new TimeoutException(); t.GetAwaiter().GetResult(); }
        void Shot(string name) { Wait(1); w.CaptureRenderedFrame()?.Save(Path.Combine(a[0], name + ".png")); }
        void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var list = w.TestInventory;
        void Click(int i, RawInputModifiers m = RawInputModifiers.None)
        {
            var p = list.TranslatePoint(list.TestPoint(i), w)!.Value;
            w.MouseMove(p, m);
            w.MouseDown(p, MouseButton.Left, m);
            w.MouseUp(p, MouseButton.Left, m);
            Wait(0.03);
        }
        string Id(int i) => list.Rows[i].Item.AssetId;

        // ---------------------------------------------------------------- what is sent is what the editor would send
        w.TestShowInventory(w.TestItems(150, 9));
        static string Text(ImportRequest r) => $"{r with { Stickers = [] }} {string.Join(" ", r.Stickers.Select(s => s.ToString()).Order())}";
        foreach (var r in list.Rows.ToList())
        {
            w.PickFromInventory(r);
            SelfTest.Pump(() => !w.TestReading, 5);
            Wait(0.02);
            var (editor, batch) = (Text(w.BuildRequest()), Text(w.TestRequestOf(r)));
            Check($"{r.Skin.FullName} is sent as the editor sends it", editor == batch, $"\n   {editor}\n   {batch}");
        }

        // ---------------------------------------------------------------- ticking
        Click(1);
        Check("a click opens an item", list.Current == Id(1) && !list.Selecting && !w.BatchBar.IsVisible);
        Press(w.InventorySelect);
        Check("Select shows the boxes and the bar", list.Selecting && w.BatchBar.IsEffectivelyVisible && !w.BatchImport.IsEnabled && list.Current == Id(1));
        Click(0); Click(2); Click(3); Click(2);
        Check("clicks tick and untick, the editor stays", list.Ticked.Order().SequenceEqual(new[] { Id(0), Id(3) }.Order()) && list.Current == Id(1), string.Join(" ", list.Ticked));
        Click(1);
        Click(4, RawInputModifiers.Shift);
        Check("Shift ticks all between", Enumerable.Range(0, 5).All(i => list.Ticked.Contains(Id(i))) && list.Ticked.Count == 5, string.Join(" ", list.Ticked));
        w.TestBatch((_, _) => Task.FromResult(("", true)));
        Check("the button counts", w.BatchCount.Text == "5 selected" && w.BatchImport.Content as string == "Import 5 into Blender" && w.BatchImport.IsEnabled);
        Shot("selecting");
        Press(w.BatchNone);
        Check("None", list.Ticked.Count == 0 && list.Selecting);
        w.InventoryBox.Text = "stattrak";
        Wait(0.1);
        int some = list.Rows.Count;
        Press(w.BatchAll);
        w.InventoryBox.Text = "";
        Wait(0.1);
        Check("All takes what the search shows, and it stays ticked", some > 3 && some < 150 && list.Ticked.Count == some, $"{some} {list.Ticked.Count}");
        Press(w.InventorySelect);
        Check("Done puts it all away", !list.Selecting && list.Ticked.Count == 0 && !w.BatchBar.IsVisible);
        Click(2, RawInputModifiers.Control);
        Check("Ctrl and a click start it too", list.Selecting && list.Ticked.Single() == Id(2) && list.Current == Id(1));
        w.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        Wait();
        Check("Ctrl+A takes all", list.Ticked.Count == list.Rows.Count, $"{list.Ticked.Count}");
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Wait();
        Check("Esc ends it", !list.Selecting);

        // ---------------------------------------------------------------- one after another, with a made-up Blender
        List<(string Name, BatchPlace Place)> sent = [];
        int running = 0, most = 0, slow = 60;
        Func<int, Exception?> trouble = _ => null;
        async Task<(string, bool)> Blender(ImportRequest r, BatchPlace p)
        {
            most = Math.Max(most, ++running);
            await Task.Delay(slow);
            running--;
            sent.Add((r.Title, p));
            return trouble(sent.Count) is { } e ? throw e : ("ok", true);
        }
        w.TestBatch(Blender);
        void Tick(int n) { list.Selecting = true; list.Tick(list.Ticked.ToList(), false); list.Tick(list.Rows.Take(n).Select(r => r.Item.AssetId), true); sent.Clear(); }
        Tick(8);
        slow = 400;
        var t = w.ImportTicked();
        SelfTest.Pump(() => sent.Count == 2, 10);
        Check("while it runs: progress, and nothing else can be sent", w.BatchRun.IsEffectivelyVisible && !w.BatchPick.IsVisible && !w.InventorySelect.IsEnabled && !w.SendButton.IsEnabled && w.BatchText.Text!.Contains("of 8:"), w.BatchText.Text ?? "");
        w.CaptureRenderedFrame()?.Save(Path.Combine(a[0], "running.png"));
        Do(t);
        slow = 60;
        Check("all of them, in order, one at a time", sent.Select(x => x.Name).SequenceEqual(list.Rows.Take(8).Select(r => r.Skin.FullName)) && most == 1, $"{sent.Count} {most}");
        Check("one place for all", sent.Select(x => x.Place).Distinct().Count() == 1 && sent[0].Place.Count == 8);
        Check("then it is done", !list.Selecting && !w.BatchBar.IsVisible && w.StatusText.Text == "8 of 8 skins imported into Blender", w.StatusText.Text ?? "");
        Tick(6);
        trouble = n => n is 2 or 5 ? new Link.LinkException("The files of this finish aren't in this CS2 install") : null;
        Do(w.ImportTicked());
        Check("a skin that fails doesn't stop the others", sent.Count == 6 && list.Ticked.Order().SequenceEqual(new[] { Id(1), Id(4) }.Order()) && w.StatusText.Text!.StartsWith("4 of 6") && w.StatusText.Text.Contains("2 not imported"), w.StatusText.Text ?? "");
        trouble = _ => null;
        sent.Clear();
        Do(w.ImportTicked());
        Check("the failed ones are still ticked and can be tried again", sent.Count == 2 && !list.Selecting);
        Tick(20);
        t = w.ImportTicked();
        SelfTest.Pump(() => sent.Count >= 3, 10);
        Press(w.BatchStop);
        Do(t);
        Check("Stop", sent.Count is >= 3 and < 7 && list.Ticked.Count == 20 - sent.Count && w.StatusText.Text!.EndsWith("Stopped") && w.BatchPick.IsVisible, $"{sent.Count} {list.Ticked.Count} {w.StatusText.Text}");
        Tick(5);
        trouble = n => n == 3 ? new IOException("gone") : null;
        Do(w.ImportTicked());
        Check("Blender closed in between", sent.Count == 3 && list.Ticked.Count == 3 && w.StatusText.Text!.Contains("Blender was closed"), w.StatusText.Text ?? "");
        Shot("closed");
        Tick(2);
        w.TestBatch((_, _) => Task.FromResult(("ok", false)));
        Do(w.ImportTicked());
        Check("an old add-on is told", w.StatusText.Text!.Contains("update the Blender add-on"), w.StatusText.Text ?? "");
        list.Selecting = true;
        w.TestShowInventory(w.TestItems(5, 3));
        Check("another inventory starts anew", !list.Selecting && list.Ticked.Count == 0);

        // ---------------------------------------------------------------- the real thing
        if (a.Contains("blender"))
        {
            w.TestBatch(null);
            Do(w.WaitLinked());
            var kinds = w.TestItems(400, 21);
            bool Is(LinkItem i, Func<Skin, bool> f) => w.FindCard(BrowseMode.Skins, c => c.Skin is { } s && s.DefIndex == i.DefIndex && s.PaintIndex == i.PaintIndex)?.Skin is { } s && f(s);
            var chosen = kinds.Where(i => Is(i, s => s.IsGloves)).Take(2).Concat(kinds.Where(i => Is(i, s => s.IsKnife && !s.IsVanilla)).Take(2)).Concat(kinds.Where(i => Is(i, s => !s.IsKnife && !s.IsGloves) && i.Stickers.Count > 1).Take(8)).ToList();
            // a Zeus with a slab on its back
            chosen.Add(new LinkItem(31, 1172, 0.05, 1, true, 5, "", [], [new LinkSticker(0, 37, 0, 0, -1.4821, -0.0341, 6.4755, 0, 7468)]));
            w.TestShowInventory(chosen);
            list.Selecting = true;
            Press(w.BatchAll);
            var began = DateTime.UtcNow;
            Do(w.ImportTicked(), 200);
            Console.WriteLine($"{w.StatusText.Text} ({(DateTime.UtcNow - began).TotalSeconds:0} s)");
            Check("a dozen skins are in Blender", w.StatusText.Text == $"{chosen.Count} of {chosen.Count} skins imported into Blender", w.StatusText.Text ?? "");
        }
        Console.WriteLine($"{checks} checks, {bad} problems");
        return bad;
    }
}
