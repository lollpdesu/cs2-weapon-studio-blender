using System.Net.Sockets;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Ui;

namespace CS2WeaponStudio;

/// <summary>Several items of the inventory at once: ticked in the list, then imported one after another. Blender lays them out side by side.</summary>
public partial class MainWindow
{
    CancellationTokenSource? _batchStop;
    Func<ImportRequest, BatchPlace, Task<(string Message, bool Placed)>>? _batchSend;            // the tests' Blender

    void InitBatch()
    {
        InventorySelect.Click += (_, _) => InventoryItems.Selecting = !InventoryItems.Selecting;
        InventoryItems.TicksChanged += UpdateBatch;
        BatchAll.Click += (_, _) => InventoryItems.Tick(InventoryItems.Rows.Select(r => r.Item.AssetId), true);
        BatchNone.Click += (_, _) => InventoryItems.Tick(InventoryItems.Ticked.ToList(), false);
        BatchImport.Click += async (_, _) => await ImportTicked();
        BatchStop.Click += (_, _) =>
        {
            _batchStop?.Cancel();
            BatchStop.IsEnabled = false;
            BatchStop.Content = "Stopping…";
        };
        UpdateBatch();
    }

    void UpdateBatch()
    {
        int n = InventoryItems.Ticked.Count;
        bool on = InventoryItems.Selecting, running = _batchStop != null;
        InventorySelect.Content = on ? "Done" : "Select";
        InventorySelect.IsEnabled = !running;
        BatchBar.IsVisible = on || running;
        (BatchPick.IsVisible, BatchRun.IsVisible) = (!running, running);
        BatchCount.Text = n == 0 ? "Click the skins to import" : $"{n:N0} selected";
        BatchImport.Content = n == 0 ? "Import into Blender" : $"Import {n:N0} into Blender";
        BatchImport.IsEnabled = n > 0 && !_sending && (_linked || _batchSend != null);
        Avalonia.Controls.ToolTip.SetTip(BatchImport, _linked ? null : NoBlender);
    }

    /// <summary>An item of an inventory as Blender imports it: what the editor would send for it.</summary>
    ImportRequest RequestOf(InventoryRow row)
    {
        var (x, s) = (row.Item.Item, row.Skin.Skin!);
        bool gun = s.TakesCharm;
        var charm = gun ? x.Charms.FirstOrDefault(c => _charmById.ContainsKey(c.StickerId)) : null;
        return new ImportRequest(s.DefIndex, s.PaintIndex, Math.Round(x.Wear, 9), x.Seed)
        {
            Uncapped = x.Wear < s.WearMin - 1e-6 || x.Wear > s.WearMax + 1e-6,
            StatTrak = x.StatTrak && s.TakesStatTrak,
            Kills = x.Kills,
            NameTag = s.TakesNameTag ? x.NameTag.Trim() : "",
            Armature = !s.IsGloves && !s.IsKept && BatchArmature.IsChecked == true,
            GloveResolution = GloveResBox.SelectedIndex switch { 0 => 512, 2 => 2048, _ => 1024 },
            Stickers = s.TakesStickers ? x.Stickers.Where(t => _stickerBy.ContainsKey(t.StickerId)).Select(t => new StickerRequest(t.Slot, t.StickerId, t.Wear, t.OffsetX, t.OffsetY, t.Rotation)).ToList() : [],
            Charm = charm == null ? null : new CharmRequest(charm.StickerId, charm.Pattern, charm.OffsetX, charm.OffsetY, charm.OffsetZ, _stickerBy.ContainsKey(charm.WrappedSticker) ? charm.WrappedSticker : 0),
            PerfectWorld = PwToggle.IsChecked == true && (HasPw(s.IconPath, s)
                || gun && x.Stickers.Any(t => HasPw(_stickerBy.GetValueOrDefault(t.StickerId))) || charm != null && (HasPw(_charmById.GetValueOrDefault(charm.StickerId)) || HasPw(_stickerBy.GetValueOrDefault(charm.WrappedSticker)))),
            Title = s.FullName,
        };
    }

    /// <summary>Finds out what of an item has a Perfect World version, before its request asks for it.</summary>
    async Task LookForPw(InventoryRow row)
    {
        if (PwToggle.IsChecked != true || Stage.Loader is not { } loader) return;
        var on = row.Item.Item.Stickers.Select(t => t.StickerId).Concat(row.Item.Item.Charms.Select(c => c.WrappedSticker)).Select(id => _stickerBy.GetValueOrDefault(id)?.Payload).Where(p => p != null).ToList();
        await Task.Run(() => { loader.HasOwnVersion(row.Skin.Skin); on.ForEach(p => loader.HasOwnVersion(p)); });
    }

    /// <summary>Imports the ticked items, in the order of the inventory. What worked loses its tick; what didn't can be tried again.</summary>
    public async Task ImportTicked()
    {
        var rows = _inventoryRows.Where(r => InventoryItems.Ticked.Contains(r.Item.AssetId)).ToList();
        if (rows.Count == 0 || _sending || _batchStop != null) return;
        var stop = _batchStop = new CancellationTokenSource();
        var place = new BatchPlace(Guid.NewGuid().ToString("N"), rows.Count);
        _sending = true;
        (BatchStop.IsEnabled, BatchStop.Content) = (true, "Stop");
        (BatchProgress.Maximum, BatchProgress.Value) = (rows.Count, 0);
        UpdateSendButton();
        int done = 0;
        bool placed = true, lost = false;
        List<string> problems = [];
        try
        {
            foreach (var (n, row) in rows.Index())
            {
                if (stop.IsCancellationRequested) break;
                var name = row.Skin.FullName;
                BatchText.Text = $"{n + 1:N0} of {rows.Count:N0}: {name}";
                Status($"Importing {n + 1:N0} of {rows.Count:N0} into Blender: {name}");
                try
                {
                    await LookForPw(row);
                    placed &= await SendOne(RequestOf(row), place, stop.Token);
                    done++;
                    InventoryItems.Tick([row.Item.AssetId], false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception e) when (e is SocketException or IOException) { lost = true; break; }
                catch (Exception e) when (e is not OutOfMemoryException) { problems.Add($"{name}: {(e is OperationCanceledException ? "Blender didn't answer in time" : e.Message)}"); }
                BatchProgress.Value = n + 1;
            }
        }
        finally
        {
            _batchStop = null;
            _sending = false;
            UpdateSendButton();
        }
        var text = $"{done:N0} of {rows.Count:N0} skins imported into Blender";
        if (lost) text += ". Blender was closed or the add-on stopped answering";
        else if (stop.IsCancellationRequested && done < rows.Count) text += ". Stopped";
        if (problems.Count > 0) text += $". {(problems.Count == 1 ? "Not imported" : $"{problems.Count:N0} not imported, the first is")} {problems[0]}";
        if (done > 0 && !placed) text += ". They lie on each other: update the Blender add-on in File > Settings";
        Status(text, error: lost || problems.Count > 0 || !placed);
        if (done == rows.Count) InventoryItems.Selecting = false;
    }

    /// <summary>One item. While Blender is still busy with the one before (it compiles materials), it waits.</summary>
    async Task<bool> SendOne(ImportRequest r, BatchPlace place, CancellationToken stop)
    {
        if (_batchSend != null) return (await _batchSend(r, place)).Placed;
        for (int tries = 0; ; tries++)
            try { return (await Task.Run(() => _link.ImportSkin(r, place))).Placed; }
            catch (BusyException) when (tries < 60)
            {
                Status("Blender is busy. The import goes on when it answers");
                await Task.Delay(1000, stop);
            }
    }

    // for the self-test
    public void TestBatch(Func<ImportRequest, BatchPlace, Task<(string, bool)>>? send) { _batchSend = send; UpdateBatch(); }
    public ImportRequest TestRequestOf(InventoryRow row) => RequestOf(row);
}
