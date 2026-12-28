using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CS2WeaponStudio.Export;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>Export FBX: the open item for other programs, its model and its textures.</summary>
public partial class MainWindow
{
    static readonly int[] ExportSizes = [1024, 2048, 4096];
    CancellationTokenSource? _exporting;
    string _exportedTo = "";
    Flyout ExportFlyout => (Flyout)ExportButton.Flyout!;

    void InitExport()
    {
        ExportAs.SelectedIndex = _settings.ExportFolders ? 1 : 0;
        ExportSize.SelectedIndex = Math.Clamp(_settings.ExportSize, 0, ExportSizes.Length - 1);
        ExportNormals.SelectedIndex = _settings.ExportDirectX ? 1 : 0;
        ExportStickers.IsChecked = _settings.ExportStickers;
        ExportAs.SelectionChanged += (_, _) => { _settings.ExportFolders = ExportAs.SelectedIndex == 1; QueueSave(); };
        ExportSize.SelectionChanged += (_, _) => { _settings.ExportSize = ExportSize.SelectedIndex; QueueSave(); };
        ExportNormals.SelectionChanged += (_, _) => { _settings.ExportDirectX = ExportNormals.SelectedIndex == 1; QueueSave(); };
        ExportStickers.IsCheckedChanged += (_, _) => { _settings.ExportStickers = ExportStickers.IsChecked == true; QueueSave(); };
        ExportFlyout.Opened += (_, _) => ShowExportFolder();
        ExportChoose.Click += async (_, _) => await PickExportFolder();
        ExportStart.Click += async (_, _) => { ExportFlyout.Hide(); await Export(); };
        ExportOpen.Click += async (_, _) => { if (Directory.Exists(_exportedTo)) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_exportedTo)); };
        MenuExport.Click += (_, _) => ExportFlyout.ShowAt(ExportButton.IsEffectivelyVisible ? ExportButton : SendButton);
    }

    /// <summary>Weapons, knives and gloves, with a finish or as they come.</summary>
    static bool Exports(Skin? s) => s is { IsKept: false, IsPet: false, IsBacking: false } && s.Category != "Misc";

    void ShowExport()
    {
        bool there = Exports(_selected?.Skin);
        ExportRow.IsVisible = there && _editorFull && !_editGloves;
        MenuExport.IsEnabled = there && _exporting == null;
        ExportButton.IsEnabled = _exporting == null;
        ExportStickers.IsVisible = TakesStickers;
    }

    void ShowExportFolder()
    {
        ExportTo.Text = _settings.BakeFolder.Length > 0 ? _settings.BakeFolder : "No folder yet";
        ToolTip.SetTip(ExportTo, _settings.BakeFolder.Length > 0 ? _settings.BakeFolder : null);
    }

    internal void TestExportTo(string folder) => _settings.BakeFolder = folder;
    internal string TestStatus => StatusText.Text ?? "";

    async Task<bool> PickExportFolder()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for the exported items" });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } path) return false;
        if (Unusable(path) is { Length: > 0 } why) { Status(why, error: true); return false; }
        _settings.BakeFolder = path;
        QueueSave();
        ShowExportFolder();
        return true;
    }

    /// <summary>Everything the files are made from, as the item is set now.</summary>
    internal ExportJob? ExportJobOf()
    {
        if (_selected?.Skin is not { } s || !Exports(s) || _catalog == null || Stage.Loader is not { } loader) return null;
        bool legacy = SceneLoader.UsesLegacy(_catalog, s.WeaponKey, s.PaintIndex, ModelValue), pw = ItemPw;
        var stickers = new List<ViewSticker>();
        if (TakesStickers && _settings.ExportStickers)
        {
            var places = loader.AllSlots(s.WeaponKey, legacy);
            foreach (var (slot, p) in _slots.Where(x => _stickers.ContainsKey(x.Number)).Select(x => (x.Index, _stickers[x.Number])).Concat(_extraStickers.Select(x => (x.Slot, x.Pick))))
                if (places.TryGetValue(slot, out var place) && p.Card.Payload is Sticker k) stickers.Add(new(stickers.Count + 1, k.Id, k.Material, place, p.OffsetX, p.OffsetY, p.Rotation, p.Wear, pw));
        }
        return new(new SceneRequest(s.WeaponKey, s.PaintIndex, (int)SeedBox.Value, (float)WearSlider.Value, legacy, pw), stickers, ExportSizes[Math.Clamp(_settings.ExportSize, 0, ExportSizes.Length - 1)],
            _settings.ExportDirectX, _settings.BakeFolder, ItemExport.Clean((s.IsVanilla ? s.WeaponName : s.FullName) + (pw ? " Perfect World" : "")), !_settings.ExportFolders);
    }

    public async Task Export()
    {
        if (_exporting != null || _game == null || _catalog == null || !Exports(_selected?.Skin)) return;
        if (_settings.BakeFolder.Length == 0 && !await PickExportFolder()) return;
        var stop = _exporting = new CancellationTokenSource();
        var (key, paint, model) = (_selected!.Skin!.WeaponKey, _selected.Skin.PaintIndex, ModelValue);
        // the places of the stickers are in the model, which takes a moment to read
        if (Stage.Loader is { } loader && _catalog is { } all) await Task.Run(() => loader.AllSlots(key, SceneLoader.UsesLegacy(all, key, paint, model)));
        if (ExportJobOf() is not { } job) { _exporting = null; return; }
        var (game, catalog, title) = (_game, _catalog, _selected!.Skin!.FullName);
        ShowExport();
        ExportOpen.IsVisible = false;
        ExportNote.Text = "0 %";
        Status($"Exporting {title}");
        try
        {
            int last = -1;
            void Told(double done)
            {
                if ((int)(done * 20) == last) return;
                last = (int)(done * 20);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_exporting == stop) ExportNote.Text = $"{done * 100:0} %"; });
            }
            // a thread of its own: the graphics card's context belongs to it
            var made = await Task.Factory.StartNew(() => ItemExport.Write(game, catalog, job, Told, stop.Token, AppPaths.ShaderCache, Offscreen.Own), stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _exportedTo = job.Zip ? job.Folder : made.Path;
            ExportNote.Text = "Saved";
            ExportOpen.IsVisible = true;
            Status($"{title} saved as {Path.GetFileName(made.Path)} in {job.Folder}: the model and {made.Pictures} textures");
        }
        catch (OperationCanceledException) { ExportNote.Text = ""; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ExportNote.Text = "Not saved";
            Status($"{title} wasn't exported: {e.Message}", error: true);
        }
        finally
        {
            _exporting = null;
            ShowExport();
        }
    }
}
