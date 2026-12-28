using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CS2WeaponStudio.Ui;

namespace CS2WeaponStudio;

/// <summary>The program at other sizes (File > Settings > UI scale): the settings' list changes it, and the windows, the lists that drop
/// down, the menus, the tips and the 3D view follow.</summary>
static class SelfTestScale
{
    /// <summary>--scale-test folder [real]: without a screen, with pictures, or in real windows.</summary>
    public static int Run(string folder, bool real)
    {
        Directory.CreateDirectory(folder);
        int bad = 0, n = 0;
        void Check(string what, bool ok) { n++; if (!ok) bad++; if (!ok || !real) Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }
        if (!real)
        {
            AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var t = Go(folder, false, Check);
            SelfTest.Pump(() => t.IsCompleted, 100);
            Check("it went through", t.IsCompletedSuccessfully);
            if (t.Exception is { } e) Console.WriteLine(e);
        }
        else
        {
            Program.BuildAvaloniaApp().AfterSetup(_ => Dispatcher.UIThread.Post(async () =>
            {
                try { await Go(folder, true, Check); }
                catch (Exception e) { Check(e.ToString(), false); }
                (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)!.Shutdown();
            })).StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }
        Console.WriteLine($"{n} checks, {bad} problems");
        return bad;
    }

    static async Task Wait(Func<bool> until, double most = 5) { var t = Environment.TickCount64; while (!until() && Environment.TickCount64 - t < most * 1000) await Task.Delay(20); }

    /// <summary>How large a control is drawn in its window or popup.</summary>
    static double SizeOf(Visual v) => TopLevel.GetTopLevel(v) is { } top && v.TransformToVisual(top) is { } m ? m.M11 : 0;

    static async Task Go(string folder, bool real, Action<string, bool> check)
    {
        ToolTip? tip = null;
        Control.LoadedEvent.AddClassHandler<ToolTip>((t, _) => tip = t, RoutingStrategies.Direct, true);
        var w = new MainWindow { ShowActivated = false };
        w.Show();
        await w.Ready;
        (w.Width, w.Height) = (1400, 860);
        w.Select(w.FindCard(BrowseMode.Skins, c => c.Skin is { WeaponKey: "ak47", Name: "Redline" })!);
        await Wait(() => w.SlotCount > 0, 30);
        void Shot(TopLevel t, string name) { if (!real) t.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png")); }
        int most = w.LargestUi;
        Console.WriteLine($"up to {most} % on this screen, {w.RenderScaling} by the system");
        foreach (var p in new[] { 130, 70, 110, 200, 150, 100 }.Where(p => p <= most))
        {
            double k = p / 100.0, s = w.RenderScaling;
            var box = w.TestSettings();
            await Task.Delay(150);
            box.ScaleBox.IsDropDownOpen = true;
            await Task.Delay(150);
            box.ScaleBox.SelectedItem = box.ScaleBox.Items.OfType<ComboBoxItem>().First(i => i.Tag is int x && x == p);
            box.ScaleBox.IsDropDownOpen = false;
            await Wait(() => w.UiPercent == p);
            await Task.Delay(300);
            check($"{p} %: the settings changed it ({w.UiPercent} %), and the box shows {box.ScaleBox.SelectionBoxItem}", w.UiPercent == p && box.ScaleBox.SelectionBoxItem as string == $"{p} %");
            check($"{p} %: the settings are {box.ClientSize.Width:0} x {box.ClientSize.Height:0}", Math.Abs(box.ClientSize.Width - 560 * k) < 1.5 && Math.Abs(SizeOf(box.CloseButton) - k) < 1e-6);
            Shot(box, $"settings_{p}");
            box.Close();
            check($"{p} %: the window is {w.ClientSize.Width:0} x {w.ClientSize.Height:0}, at least {w.MinWidth:0} x {w.MinHeight:0}", w.ClientSize.Width >= w.MinWidth - 1 && w.ClientSize.Height >= w.MinHeight - 1 && Math.Abs(w.MinWidth - 1180 * k) < 0.01);

            // the 3D view: the screen's own size, on whole pixels
            w.Set3D(true);
            await Task.Delay(400);
            var m = w.Stage.TransformToVisual(w)!.Value;
            var pane = ((Control)w.Stage.Parent!).Bounds;
            check($"{p} %: the 3D view is {w.Stage.Bounds.Width:0.##} x {w.Stage.Bounds.Height:0.##} in {pane.Width:0.##} x {pane.Height:0.##}, drawn at {m.M11:0.#####}, from {m.M31 * s:0.###} / {m.M32 * s:0.###}",
                Math.Abs(m.M11 - 1) < 1e-9 && Math.Abs(w.Stage.Bounds.Width - pane.Width * k) < 1.01 && Math.Abs(w.Stage.Bounds.Height - pane.Height * k) < 1.01
                && Math.Abs(m.M31 * s - Math.Round(m.M31 * s)) < 1e-3 && Math.Abs(m.M32 * s - Math.Round(m.M32 * s)) < 1e-3);
            Shot(w, $"stage_{p}");
            w.Set3D(false);
            await Task.Delay(200);

            // a list that drops down, below its box
            w.SortBox.IsDropDownOpen = true;
            await Wait(() => w.SortBox.ContainerFromIndex(0) is { IsLoaded: true });
            await Task.Delay(250);
            if (w.SortBox.ContainerFromIndex(0) is { } item)
            {
                PixelPoint a = item.PointToScreen(default), b = w.SortBox.PointToScreen(new Point(0, w.SortBox.Bounds.Height));
                check($"{p} %: the list drops down at {SizeOf(item):0.###}, {(a.X - b.X) / s:0.#} / {(a.Y - b.Y) / s:0.#} from its box, {item.Bounds.Width * SizeOf(item):0} wide for a box of {w.SortBox.Bounds.Width * k:0}",
                    Math.Abs(SizeOf(item) - k) < 1e-6 && Math.Abs(a.X - b.X) / s < 8 * k && a.Y - b.Y >= -2 && (a.Y - b.Y) / s < 14 * k && item.Bounds.Width > w.SortBox.Bounds.Width - 14);
            }
            else check($"{p} %: the list drops down", false);
            Shot(w, $"drop_{p}");
            w.SortBox.IsDropDownOpen = false;

            // a menu
            var menu = (MenuItem)w.MenuUndo.Parent!;
            menu.Open();
            await Wait(() => w.MenuUndo.IsLoaded);
            await Task.Delay(250);
            check($"{p} %: the menu opens at {SizeOf(w.MenuUndo):0.###}", Math.Abs(SizeOf(w.MenuUndo) - k) < 1e-6);
            Shot(w, $"menu_{p}");
            menu.Close();

            // a tip
            tip = null;
            ToolTip.SetIsOpen(w.DiceButton, true);
            await Wait(() => tip != null);
            await Task.Delay(200);
            check($"{p} %: the tip opens at {(tip == null ? 0 : SizeOf(tip)):0.###}", tip != null && Math.Abs(SizeOf(tip) - k) < 1e-6);
            Shot(w, $"tip_{p}");
            ToolTip.SetIsOpen(w.DiceButton, false);
        }
        w.Close();
    }
}
