using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace CS2WeaponStudio;

/// <summary>The log window, and what the log hears about clicks and keys.</summary>
public partial class MainWindow
{
    /// <summary>The log window opens with the program (--log, or a build for testers).</summary>
    public static bool ShowLog { get; set; } = LiveLog.TestBuild.Length > 0;
    static bool _listening;
    LogWindow? _logWindow;

    void InitLog()
    {
        MenuLog.Click += (_, _) => OpenLog();
        Closed += (_, _) => _logWindow?.Close();            // or the program would stay open with it
        if (!LiveLog.On) return;
        Opened += (_, _) =>
        {
            string Seen() => string.Join(", ", Screens.All.Select(s => $"{s.Bounds.Width} x {s.Bounds.Height} at {s.Scaling:0.##}"));
            LiveLog.Note("window", $"{Bounds.Width:0} x {Bounds.Height:0}, scaling {RenderScaling:0.##}, UI scale {UiPercent} %, screens: {(Seen() is { Length: > 0 } all ? all : "not known yet")}");
            // a Wayland desktop tells about its screens a moment later
            if (Screens.ScreenCount == 0) Avalonia.Threading.DispatcherTimer.RunOnce(() => LiveLog.Note("window", $"screens: {(Seen() is { Length: > 0 } now ? now : "none")}, this one: {(Screens.ScreenFromWindow(this) is { } on ? $"{on.Bounds.Width} x {on.Bounds.Height}" : "not known")}, UI scale up to {LargestUi} %"), TimeSpan.FromSeconds(3));
            if (OperatingSystem.IsLinux()) LiveLog.Note("window", $"shown through {(OnX11 ? "X11" : "Wayland")}" + (Program.WindowSystem.Length > 0 ? ", started with " + Program.WindowSystem : ""));
            if (ShowLog) OpenLog();
        };
        if (_listening) return;
        _listening = true;
        Button.ClickEvent.AddClassHandler<Button>((b, _) => LiveLog.Note("click", NameOf(b)), RoutingStrategies.Bubble, handledEventsToo: true);
        MenuItem.ClickEvent.AddClassHandler<MenuItem>((m, _) => LiveLog.Note("click", $"menu {m.Header}"), RoutingStrategies.Bubble, handledEventsToo: true);
        SelectingItemsControl.SelectionChangedEvent.AddClassHandler<SelectingItemsControl>((s, e) =>
        {
            if (s is not ListBox { Name: "List" } && e.AddedItems is [{ } to, ..] && s.IsKeyboardFocusWithin) LiveLog.Note("click", $"{s.Name ?? s.GetType().Name}: {(to as ContentControl)?.Content ?? to}");
        });
        AddHandler(KeyDownEvent, (_, e) =>
        {
            // keys that do something, never what somebody types
            if (e.Key is >= Key.F1 and <= Key.F12 or Key.Escape or Key.Enter or Key.Delete || e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is not (Key.LeftCtrl or Key.RightCtrl))
                LiveLog.Note("key", (e.KeyModifiers != 0 ? $"{e.KeyModifiers}+" : "") + e.Key);
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>What a button is called: its text, else its name in the program.</summary>
    static string NameOf(Button b)
    {
        var text = b.Content as string ?? b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        var on = b is ToggleButton t ? t.IsChecked == true ? " on" : " off" : "";
        return (b.Name, text) switch { ({ Length: > 0 } n, { Length: > 0 } x) => $"{n} \"{x}\"", (_, { Length: > 0 } x) => $"\"{x}\"", ({ Length: > 0 } n, _) => n, _ => b.GetType().Name } + on;
    }

    public LogWindow? TestLog => _logWindow;

    void OpenLog()
    {
        if (_logWindow != null) { _logWindow.Activate(); return; }
        _logWindow = new LogWindow { Icon = Icon, ShowActivated = false };
        _logWindow.Closed += (_, _) => _logWindow = null;
        // beside the program if the screen has the room, else over its lower right corner
        if (Screens.ScreenFromWindow(this) is { WorkingArea: var area } screen)
        {
            int w = (int)(_logWindow.Width * screen.Scaling), h = (int)(_logWindow.Height * screen.Scaling), right = Position.X + (int)(Bounds.Width * screen.Scaling) + 8;
            _logWindow.WindowStartupLocation = WindowStartupLocation.Manual;
            _logWindow.Position = new PixelPoint(right + w <= area.Right ? right : area.Right - w - 12, right + w <= area.Right ? Math.Max(area.Y, Position.Y) : area.Bottom - h - 48);
        }
        _logWindow.Show();
    }
}
