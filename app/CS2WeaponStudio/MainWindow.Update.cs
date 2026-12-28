using Avalonia.Controls;
using Avalonia.Threading;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Update;

namespace CS2WeaponStudio;

/// <summary>What the settings show about updates. Can: what the add-on's button does ("" for nothing).</summary>
public sealed record UpdateView(string Program, string Addon, string Can, bool Busy);

/// <summary>Updates: the program downloads a new version by itself and takes it when it closes, and the Blender add-on follows as soon as
/// Blender is closed. Without "Update automatically" it only says so.</summary>
public partial class MainWindow
{
    ProgramUpdater _updater = new();
    BlenderAddon _addon = new();
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    string _programNote = "Not checked yet.", _addonNote = "Looking for Blender…";
    string _freshVersion = "";          // downloaded, and used at the next start
    string _pageVersion = "";           // out, but the user has to fetch it
    bool _askingGitHub, _installing, _lookedForBlender, _blenderOpen, _byHand, _addonFailed, _watching;
    DateTime _asked = DateTime.MinValue;
    List<BlenderInstall> _blenders = [];
    Action? _updateClick;

    void InitUpdates()
    {
        UpdateButton.Click += (_, _) => _updateClick?.Invoke();
        MenuNews.Click += async (_, _) => await OpenPage(ProgramUpdater.Page);
        if (TestRun) return;
        _updateTimer.Tick += async (_, _) => await Updates();
        Opened += async (_, _) =>
        {
            await Task.Delay(5000);         // the start is for the game's files and the first pictures
            _ = Task.Run(() => _updater.Clean());
            if (_settings.LastVersion != BlenderLink.ProgramVersion)
            {
                if (_settings.LastVersion.Length > 0) Status($"Updated to version {BlenderLink.ProgramVersion}. Help > What's New shows the changes");
                _settings.LastVersion = BlenderLink.ProgramVersion;
                QueueSave();
            }
            _updateTimer.Start();
            await Updates();
        };
    }

    async Task Updates()
    {
        await WatchAddon();
        if (_settings.AutoUpdate && DateTime.UtcNow - _asked > TimeSpan.FromHours(12)) await CheckProgram();
    }

    // ------------------------------------------------------------------ the program

    /// <summary>Looks for a new version, and downloads it if updates are automatic or the user asked for it.</summary>
    public async Task CheckProgram(bool byHand = false)
    {
        if (_askingGitHub || _freshVersion.Length > 0) return;
        _askingGitHub = true;
        _asked = DateTime.UtcNow;
        Say("Looking for a new version…");
        try
        {
            var r = await Task.Run(() => _updater.Newer());
            if (r == null) Say($"Version {BlenderLink.ProgramVersion} is the newest.");
            else if (r.Url.Length == 0 || !_updater.CanReplace())
            {
                _pageVersion = r.Name;
                Say($"Version {r.Name} is out. The program can't replace itself here: download it from the project page.");
            }
            else
            {
                int shown = -5;
                var file = await Task.Run(() => _updater.Download(r, done =>
                {
                    int percent = (int)(done * 100);
                    if (percent < shown + 5) return;
                    shown = percent;
                    Dispatcher.UIThread.Post(() => { if (_askingGitHub) Say($"Downloading version {r.Name}: {percent} %"); });
                }));
                ProgramUpdater.AtClose(_updater.Exe, file);
                _freshVersion = r.Name;
                Say($"Version {r.Name} is ready. It is used at the next start.");
                Status($"Version {r.Name} is ready and used at the next start");
            }
        }
        catch (UpdateException e)
        {
            Say(e.Message + ".");
            if (byHand) Status(e.Message, error: true);
            _asked = DateTime.UtcNow.AddHours(-11);         // once more in an hour
        }
        finally
        {
            _askingGitHub = false;
            ShowUpdates();
        }

        void Say(string note) { _programNote = note; ShowUpdates(); }
    }

    /// <summary>Closes the program; the new version takes its place and starts.</summary>
    void RestartForUpdate()
    {
        if (_sending) { Status("Blender is still importing. Restart when it is done"); return; }
        ProgramUpdater.StartAgain();
        Close();
    }

    // ------------------------------------------------------------------ the add-on

    /// <summary>Looks at the add-on at the start and whenever Blender was closed, and brings it up to date.</summary>
    async Task WatchAddon()
    {
        if (_installing || _watching) return;
        _watching = true;
        try
        {
            var open = await Task.Run(() => _addon.Running());
            bool was = _blenderOpen;
            _blenderOpen = open.Count > 0;
            // where Blender is, for the time when it is closed
            foreach (var f in open.Distinct()) KnowBlender(f);
            if (was && !_blenderOpen) _addonFailed = _lookedForBlender = false;
            if (!_lookedForBlender) await LookAtAddon();
            else if (was != _blenderOpen) ShowUpdates();
            if (_blenderOpen || _addonFailed) return;
            if (_blenders.FirstOrDefault(b => b.State is AddonState.Older or AddonState.Broken && _settings.AutoUpdate) is { } due) await InstallAddon(due);
            else if (_byHand && Told is { State: AddonState.Missing or AddonState.Older or AddonState.Changed or AddonState.Broken } asked) await InstallAddon(asked);
        }
        finally { _watching = false; }
    }

    /// <summary>A Blender that is open, or that just said where it is: next time it is found while it is closed.</summary>
    void KnowBlender(string file)
    {
        if (file.Length == 0 || _settings.Blenders.Contains(file, StringComparer.OrdinalIgnoreCase) || !File.Exists(file)) return;
        Settings.Remember(_settings.Blenders, file);
        QueueSave();
        _lookedForBlender = false;
    }

    async Task LookAtAddon()
    {
        var known = _settings.Blenders.ToList();
        try { _blenders = await Task.Run(() => _addon.Find(known, Cs2Locator.Libraries())); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { _blenders = []; LiveLog.Problem("blender", "looking for Blender: " + e.Message); }
        foreach (var b in _blenders) LiveLog.Note("blender", $"{b.Name} in {b.Exe}, add-on {b.State}{(b.Addon.Length > 0 ? " " + b.Addon : "")}, extensions in {b.Extensions}");
        if (_blenders.Count == 0) LiveLog.Note("blender", "No Blender 5.3 or newer was found on this computer" + _addon.Unusable());
        _lookedForBlender = true;
        ShowUpdates();
    }

    async Task InstallAddon(BlenderInstall b)
    {
        _installing = true;
        _byHand = false;
        bool first = b.State == AddonState.Missing;
        _addonNote = $"Installing the add-on in {b.Name}…";
        ShowUpdates();
        try
        {
            await Task.Run(() => _addon.Install(b));
            Status(first ? $"The add-on is in {b.Name}. Switch it on there: Edit > Preferences > Add-ons > CS2 Weapon Studio" : $"The add-on in {b.Name} was updated to {_addon.Version}");
            if (first) { _settings.SwitchOn = true; QueueSave(); }
        }
        catch (UpdateException e)
        {
            _addonFailed = true;            // not again and again: after the next time Blender was open, or a click
            Status(e.Message, error: true);
        }
        finally { _installing = false; }
        await LookAtAddon();
    }

    /// <summary>The button of the add-on: now, or as soon as Blender is closed.</summary>
    public async Task AskForAddon()
    {
        _byHand = true;
        _addonFailed = false;
        ShowUpdates();
        await WatchAddon();
        ShowUpdates();
    }

    // ------------------------------------------------------------------ what the window says

    /// <summary>The Blender the window talks about: one whose add-on is behind, else one that has it, else the newest.</summary>
    BlenderInstall? Told => _blenders.FirstOrDefault(b => b.State is AddonState.Older or AddonState.Broken)
        ?? _blenders.FirstOrDefault(b => b.State != AddonState.Missing) ?? _blenders.FirstOrDefault();

    void ShowUpdates()
    {
        var told = Told;
        bool behind = told?.State is AddonState.Older or AddonState.Broken, missing = told?.State == AddonState.Missing;
        bool waits = _blenderOpen && (_byHand || behind && _settings.AutoUpdate);           // for Blender to be closed
        if (_linked && _settings.SwitchOn) { _settings.SwitchOn = false; QueueSave(); }
        if (!_installing)
            _addonNote = !_lookedForBlender ? "Looking for Blender…"
                : told is not { } b ? "No Blender 5.3 or newer was found. Open it once while this program runs, then it is known."
                : b.State switch
                {
                    AddonState.Missing => waits ? $"The add-on is installed as soon as {b.Name} is closed." : $"{b.Name} doesn't have the add-on yet.",
                    AddonState.Older or AddonState.Broken => $"{(b.Addon.Length > 0 ? $"Add-on {b.Addon}" : "The add-on")} in {b.Name} " + (_addonFailed ? "could not be updated."
                        : waits ? $"is updated to {_addon.Version} as soon as Blender is closed." : $"is out of date: {_addon.Version} belongs to this program."),
                    AddonState.Changed => waits ? "The add-on is installed again as soon as Blender is closed." : $"Add-on {b.Addon} in {b.Name} has other files than the one of this program.",
                    AddonState.Newer => $"Add-on {b.Addon} in {b.Name} is newer than this program.",
                    AddonState.Elsewhere => $"The add-on in {b.Name} was installed another way. The program leaves it alone.",
                    _ => _settings.SwitchOn ? $"Add-on {b.Addon} is in {b.Name}. Switch it on there: Edit > Preferences > Add-ons > CS2 Weapon Studio." : $"Add-on {b.Addon} in {b.Name} is up to date.",
                };

        // the status bar: only what there is to do
        var (text, tip, click) = _freshVersion.Length > 0 ? ($"Restart for version {_freshVersion}", "The new version is used when the program starts again", (Action?)RestartForUpdate)
            : _pageVersion.Length > 0 ? ($"Version {_pageVersion} is out", "Opens the project page", async () => await OpenPage(ProgramUpdater.Page))
            : _installing ? ("Installing the add-on…", "", null)
            : waits && (behind || missing) ? ($"Close Blender to {(missing ? "install" : "update")} the add-on", _addonNote, OpenSettings)
            : behind || missing ? (missing ? "Install the Blender add-on" : "Update the Blender add-on", _addonNote, async () => await AskForAddon())
            : ("", "", null);
        UpdateText.Text = text;
        UpdateButton.IsVisible = text.Length > 0;
        ToolTip.SetTip(UpdateButton, tip.Length > 0 ? tip : null);
        _updateClick = click;
        _settingsWindow?.Refresh();
    }

    public UpdateView UpdateInfo() => new(_programNote, _addonNote,
        _installing || _byHand || _blenderOpen && _settings.AutoUpdate && Told?.State is AddonState.Older or AddonState.Broken ? "" : Told?.State switch { AddonState.Missing => "Install Add-on", AddonState.Older or AddonState.Broken => "Update Add-on", AddonState.Changed => "Install Again", _ => "" },
        _askingGitHub);

    public bool AutoUpdate
    {
        get => _settings.AutoUpdate;
        set { _settings.AutoUpdate = value; QueueSave(); ShowUpdates(); }
    }

    // for the self-test
    public void TestUpdates(ProgramUpdater program, BlenderAddon addon) =>
        (_updater, _addon, _freshVersion, _pageVersion, _lookedForBlender, _addonFailed, _byHand, _blenderOpen) = (program, addon, "", "", false, false, false, false);
    public Task TestWatchAddon() => WatchAddon();
    public string TestUpdateText => UpdateButton.IsVisible ? UpdateText.Text ?? "" : "";
    public void TestUpdateClick() => _updateClick?.Invoke();
    public void TestOpenSettings() => OpenSettings();
}
