using Avalonia.Controls;
using Avalonia.Threading;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Ui;

namespace CS2WeaponStudio;

/// <summary>File > Settings: the Counter-Strike 2 folder, the Blender port, where textures go, what a start opens, updates, and the program's version.</summary>
public partial class SettingsWindow : Window
{
    readonly MainWindow? _main;
    bool _filling;

    public SettingsWindow() : this(null) { }

    public SettingsWindow(MainWindow? main)
    {
        _main = main;
        InitializeComponent();
        UiScale.Attach(this);
        FillScale();
        ScaleBox.SelectionChanged += (_, _) =>
        {
            // once the list has closed: it would change its size while it does
            if (_main != null && ScaleBox.SelectedItem is ComboBoxItem { Tag: int percent }) Dispatcher.UIThread.Post(() => _main.UiPercent = percent, DispatcherPriority.Background);
        };
        FillRate();
        RateBox.SelectionChanged += (_, _) => { if (_main != null && RateBox.SelectedItem is ComboBoxItem { Tag: int rate }) _main.FrameRate = rate; };
        AboutText.Text = $"CS2 Weapon Studio {BlenderLink.ProgramVersion}";
        BrowseButton.Click += async (_, _) => { if (_main != null) await _main.PickCs2Folder(); Refresh(); };
        DetectButton.Click += async (_, _) => { if (_main != null) await _main.DetectCs2(); Refresh(); };
        PortApply.Click += async (_, _) =>
        {
            if (_main != null) await _main.ApplyPort((int)(PortBox.Value ?? BlenderLink.DefaultPort));
            Refresh();
        };
        LastBox.IsChecked = main?.OpensLast != false;
        LastBox.IsCheckedChanged += (_, _) => { if (_main != null) _main.OpensLast = LastBox.IsChecked == true; };
        PortBox.Value = main?.SettingsInfo().Port ?? BlenderLink.DefaultPort;
        TextureSwitch.SelectionChanged += async (_, _) =>
        {
            if (_main == null || _filling || (int)_main.TextureMode == TextureSwitch.SelectedIndex) return;
            await _main.SetTextureMode((TextureMode)TextureSwitch.SelectedIndex);
            Refresh();                  // back to what it was, if no folder was chosen
        };
        TextureBrowse.Click += async (_, _) => { if (_main != null) await _main.PickTextureFolder(); Refresh(); };
        TextureShow.Click += async (_, _) => { if (_main != null) await _main.ShowTextures(); };
        TextureAsk.IsCheckedChanged += (_, _) => { if (_main != null && !_filling) _main.AskTextures = TextureAsk.IsChecked == true; };
        // on a small screen it scrolls
        Opened += (_, _) => { if (Screens.ScreenFromWindow(this) is { } s) MaxHeight = Math.Max(300, s.WorkingArea.Height / s.Scaling - 60); };
        UpdateBox.IsChecked = main?.AutoUpdate != false;
        UpdateBox.IsCheckedChanged += (_, _) => { if (_main != null) _main.AutoUpdate = UpdateBox.IsChecked == true; };
        CheckButton.Click += async (_, _) => { if (_main != null) await _main.CheckProgram(byHand: true); };
        AddonButton.Click += async (_, _) => { if (_main != null) await _main.AskForAddon(); };
        ProjectButton.Click += async (_, _) => { if (_main != null) await _main.OpenProjectPage(); };
        CloseButton.Click += (_, _) => Close();
        Refresh();
    }

    /// <summary>The sizes with which the program's window still fits this screen.</summary>
    void FillScale()
    {
        int most = _main?.LargestUi ?? 100, now = _main?.UiPercent ?? 100;
        foreach (var s in UiScale.Steps.Where(s => s <= most)) ScaleBox.Items.Add(new ComboBoxItem { Content = $"{s} %", Tag = s, IsSelected = s == now });
        ScaleBox.SelectedIndex = Array.IndexOf(UiScale.Steps, now);
        ScaleNote.Text = "The size of text, buttons and lists, on top of your system's own scaling."
            + (most < UiScale.Steps[^1] ? $" Above {most} % the window wouldn't fit your screen." : "");
    }

    /// <summary>The monitor's rate, and the ones to choose instead. Above the monitor's only where it isn't known for sure (Linux).</summary>
    void FillRate()
    {
        int now = _main?.FrameRate ?? 0, monitor = (int)Math.Round(_main?.MonitorRate ?? 0);
        var steps = View3D.ScreenRate.Steps.Where(s => monitor == 0 || !OperatingSystem.IsWindows() || s < monitor).Append(now).Where(s => s > 0).Distinct().Order();
        RateBox.Items.Add(new ComboBoxItem { Content = monitor > 0 ? $"Monitor ({monitor} Hz)" : "Monitor (not known)", Tag = 0 });
        foreach (var s in steps) RateBox.Items.Add(new ComboBoxItem { Content = $"{s} FPS", Tag = s });
        RateBox.SelectedIndex = RateBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => i.Tag is int t && t == now);
        RateNote.Text = monitor > 0 ? "The 3D view draws as often as your monitor shows a new picture. A lower rate saves power."
            : $"Your monitor's refresh rate isn't known, so the 3D view draws {View3D.ScreenRate.Unknown} pictures a second. Choose your monitor's rate here.";
    }

    /// <summary>What the window reports; the port stays as it is typed.</summary>
    public void Refresh()
    {
        if (_main == null) return;
        var info = _main.SettingsInfo();
        Cs2Path.Text = info.Cs2Path;
        Cs2State.Text = info.Cs2State;
        LinkState.Text = info.LinkState;
        _filling = true;
        var mode = _main.TextureMode;
        TextureSwitch.SelectedIndex = (int)mode;
        TexturePanel.IsVisible = mode != TextureMode.Blend;
        TexturePath.Text = _main.TextureFolder;
        TextureAsk.IsChecked = _main.AskTextures;
        TextureNote.Text = mode switch
        {
            TextureMode.Both => "The .blend keeps every texture, and copies go into a folder with the day's date. Deleting the copies doesn't harm a project.",
            TextureMode.Folder => "The .blend stays small and links to the folder with the day's date. If you move or delete that folder, the project turns pink until you click Repair Textures in the add-on.",
            _ => "Every texture is inside the .blend. It works on other computers too, but the file gets large.",
        };
        _filling = false;
        var updates = _main.UpdateInfo();
        ProgramState.Text = updates.Program;
        AddonNote.Text = updates.Addon;
        CheckButton.IsEnabled = !updates.Busy;
        AddonButton.IsVisible = updates.Can.Length > 0;
        if (updates.Can.Length > 0) AddonButton.Content = updates.Can;
    }
}
