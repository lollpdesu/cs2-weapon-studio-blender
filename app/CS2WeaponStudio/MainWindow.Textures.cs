using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;

namespace CS2WeaponStudio;

/// <summary>Where the textures of an import go: into the .blend, into a folder with the day's date, or both; and once a week the question whether
/// to keep what is in the folder.</summary>
public partial class MainWindow
{
    TexturesWindow? _texturesWindow;
    Func<List<string>, string>? _recycle;           // the tests don't use the real recycle bin
    static readonly TimeSpan Week = TimeSpan.FromDays(7);

    void InitTextures()
    {
        MenuTextures.Click += async (_, _) => await ShowTextures();
        TellLink();
        if (TestRun) return;
        Opened += async (_, _) =>
        {
            await Task.Delay(8000);
            while (IsVisible)
            {
                await AskAboutTextures(DateTime.UtcNow);
                await Task.Delay(TimeSpan.FromMinutes(30));
            }
        };
    }

    void TellLink() => _link.Textures = _settings.TextureMode == TextureMode.Blend || _settings.TextureFolder.Length == 0 ? null
        : new TextureTarget(_settings.TextureFolder, _settings.TextureMode == TextureMode.Both);

    public TextureMode TextureMode => _settings.TextureFolder.Length == 0 ? TextureMode.Blend : _settings.TextureMode;
    public string TextureFolder => _settings.TextureFolder;

    /// <summary>Changes where textures go. The first time a folder is needed, it asks for one.</summary>
    public async Task SetTextureMode(TextureMode mode)
    {
        if (mode != TextureMode.Blend && _settings.TextureFolder.Length == 0 && !await PickTextureFolder()) return;
        UseTextures(mode, _settings.TextureFolder);
    }

    /// <summary>False: no folder was chosen, or it can't be used.</summary>
    public async Task<bool> PickTextureFolder()
    {
        var owner = (Window?)_settingsWindow ?? this;
        var picked = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for the textures" });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } path) return false;
        if (Unusable(path) is { Length: > 0 } why) { Status(why, error: true); return false; }
        UseTextures(_settings.TextureMode, path);
        return true;
    }

    static string Unusable(string path)
    {
        try
        {
            using (new FileStream(Path.Combine(path, ".cs2ws-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Nothing can be saved in this folder: " + e.Message; }
    }

    void UseTextures(TextureMode mode, string folder)
    {
        // the week starts when the first folder is chosen
        if (_settings.TexturesAsked == default) _settings.TexturesAsked = DateTime.UtcNow;
        (_settings.TextureMode, _settings.TextureFolder) = (mode, folder);
        TellLink();
        QueueSave();
        _settingsWindow?.Refresh();
    }

    public bool AskTextures { get => _settings.AskTextures; set { _settings.AskTextures = value; QueueSave(); _settingsWindow?.Refresh(); } }

    public async Task OpenTextureFolder()
    {
        if (TestRun || !Directory.Exists(TextureFolder)) return;
        try { await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(TextureFolder)); }
        catch (Exception e) { Status("The folder could not be opened: " + e.Message, error: true); }
    }

    /// <summary>Once a week: does the user want to keep the textures? Closing the window means yes.</summary>
    async Task AskAboutTextures(DateTime now)
    {
        if (!_settings.AskTextures || _settings.TextureFolder.Length == 0 || now - _settings.TexturesAsked < Week || _sending || _texturesWindow != null) return;
        var days = await FindTextures();
        if (days.Count == 0) return;            // nothing to ask about: as soon as there is something
        _settings.TexturesAsked = now;
        QueueSave();
        OpenTextures(days, asked: true);
    }

    public async Task ShowTextures()
    {
        if (_texturesWindow != null) { _texturesWindow.Activate(); return; }
        if (_settings.TextureFolder.Length == 0) { Status("No texture folder yet: choose one in File > Settings"); OpenSettings(); return; }
        OpenTextures(await FindTextures(), asked: false);
    }

    void OpenTextures(List<TextureDay> days, bool asked)
    {
        if (_texturesWindow != null) return;
        _texturesWindow = new TexturesWindow(this, days, asked);
        _texturesWindow.Closed += (_, _) => _texturesWindow = null;
        _texturesWindow.Show(this);
    }

    Task<List<TextureDay>> FindTextures()
    {
        var folder = _settings.TextureFolder;
        return Task.Run(() =>
        {
            try { return SavedTextures.Find(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        });
    }

    /// <summary>Moves the textures of these days to the recycle bin. Returns what is left.</summary>
    public async Task<List<TextureDay>> DeleteTextures(List<TextureDay> days)
    {
        var problems = await Task.Run(() => days.Select(d => SavedTextures.Delete(d, _recycle)).Where(p => p.Length > 0).ToList());
        if (problems.Count > 0) Status(problems[0], error: true);
        else Status($"{SavedTextures.Size(days.Sum(d => d.Bytes))} of textures moved to the recycle bin");
        return await FindTextures();
    }

    // for the self-test
    public void TestTextures(TextureMode mode, string folder, Func<List<string>, string>? recycle) { _recycle = recycle; UseTextures(mode, folder); }
    public Task TestAskTextures(DateTime now) => AskAboutTextures(now);
    public TexturesWindow? TestTexturesWindow => _texturesWindow;
    public BlenderLink TestBlender => _link;
}
