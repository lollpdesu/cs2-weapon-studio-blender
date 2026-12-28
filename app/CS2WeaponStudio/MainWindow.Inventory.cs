using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Ui;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>The inventory under the categories: the weapons, knives and gloves of a public Steam inventory, with what is on them.</summary>
public partial class MainWindow
{
    Inventory? _inventory;
    List<InventoryRow> _inventoryRows = new();                  // all of them; the list shows those that match its search box
    CancellationTokenSource? _inventoryLoad;
    string _inventoryLink = "";                                 // what was asked for last, for Refresh
    bool _pickingInventory;

    void InitInventory()
    {
        MenuInventory.Click += async (_, _) => await PasteInventory();
        MenuShowInventory.Click += (_, _) => ShowInventoryPanel(MenuShowInventory.IsChecked);
        InventoryClose.Click += (_, _) => ShowInventoryPanel(false);
        InventoryRefresh.Click += async (_, _) => { if (_inventory is { } i) await LoadInventory(_inventoryLink.Length > 0 ? _inventoryLink : i.SteamId); };
        InventoryItems.Picture = (path, w, h) => _icons?.Single(path, PwToggle.IsChecked == true, w, h) ?? Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null);
        InventoryItems.Picked += PickFromInventory;
        InventoryBox.TextChanged += (_, _) => OnInventoryText();
        InventoryBox.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var text = InventoryBox.Text ?? "";
                if (InventoryReader.Find(text) != null) { InventoryBox.Text = ""; await LoadInventory(text); }
                else if (_inventory == null) InventorySays("This is no link to a Steam inventory. It looks like steamcommunity.com/id/name/inventory", true);
                else if (InventoryItems.Rows.Count > 0) PickFromInventory(InventoryItems.Rows[0]);
            }
            else if (e.Key == Key.Down) { e.Handled = true; InventoryItems.Enter(); }
            else if (e.Key == Key.Escape && InventoryBox.Text?.Length > 0) { e.Handled = true; InventoryBox.Text = ""; }
        }, RoutingStrategies.Tunnel);
        SideGrid.SizeChanged += (_, _) => FitSidebar();
        InitBatch();
        ShowInventoryPanel(_settings.InventoryOpen, save: false);
    }

    // ------------------------------------------------------------------ the panel

    void ShowInventoryPanel(bool on, bool save = true)
    {
        MenuShowInventory.IsChecked = on;
        if (save) { _settings.InventoryOpen = on; QueueSave(); }
        if (!on) _inventoryLoad?.Cancel();
        if (on && _inventory == null) InventorySays("Paste the link of a public Steam inventory above and press Enter");
        FitSidebar();
    }

    /// <summary>The categories take the height they need, at most half of it; the inventory gets the rest. While a sticker, charm or
    /// agent is picked the sidebar belongs to its list.</summary>
    void FitSidebar()
    {
        bool on = _settings.InventoryOpen && (_mode == BrowseMode.Skins || _ag && _mode == BrowseMode.Agents);
        InventoryPanel.IsVisible = on;
        SideGrid.RowDefinitions[2].Height = on ? GridLength.Auto : GridLength.Star;
        SideGrid.RowDefinitions[3].Height = on ? GridLength.Star : GridLength.Auto;
        SidebarScroll.MaxHeight = on ? Math.Max(160, SideGrid.Bounds.Height * 0.5) : double.PositiveInfinity;
    }

    void InventorySays(string text, bool error = false)
    {
        InventoryNote.Text = text;
        InventoryNote.Foreground = error ? Bright : Muted;
        InventoryNote.IsVisible = text.Length > 0;
    }

    // ------------------------------------------------------------------ loading

    /// <summary>Edit > Paste Inventory Link: loads the inventory whose link is in the clipboard, or asks for one.</summary>
    async Task PasteInventory()
    {
        var text = await ClipboardText();
        ShowInventoryPanel(true);
        if (_mode != Home) { GoHome(); BuildTiles(); }
        if (InventoryReader.Find(text) != null) { await LoadInventory(text!); return; }
        InventoryBox.Focus();
        InventoryBox.SelectAll();
        Status("The clipboard holds no link to a Steam inventory: paste it into the box on the left", error: true);
    }

    async Task<string?> ClipboardText()
    {
        if (Clipboard is not { } clip) return null;
        try
        {
            using var data = await clip.TryGetDataAsync();
            return data is null ? null : await data.TryGetTextAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }      // another program holds it
    }

    public async Task LoadInventory(string link, InventoryReader? reader = null)
    {
        ShowInventoryPanel(true);
        _inventoryLoad?.Cancel();
        var mine = _inventoryLoad = new CancellationTokenSource();
        InventoryRefresh.IsEnabled = false;
        bool done = false;          // what is on its way to the window then comes too late
        void Say(string text) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!done && _inventoryLoad == mine && !mine.IsCancellationRequested) InventorySays(text + "…"); });
        try
        {
            var read = await Task.Run(() => new InventoryReader { Progress = Say, Ask = (reader ?? new()).Ask, Waits = (reader ?? new()).Waits }.Read(link, mine.Token), mine.Token);
            done = true;
            if (_inventoryLoad != mine || mine.IsCancellationRequested) return;
            _inventory = read;
            _inventoryLink = link;
            MakeInventoryRows();
            LiveLog.Hide(read.Owner);
            Status((_inventoryRows.Count > 0 ? $"{_inventoryRows.Count:N0} skins in the inventory of {read.Owner}" : $"The inventory of {read.Owner} has no skins")
                + (read.All ? "" : ". Steam didn't show what was traded in the last days: refresh it in some minutes"));
            if (!TestRun) _ = Task.Run(read.Save);
        }
        catch (OperationCanceledException) { if (_inventoryLoad == mine && _inventory != null) InventorySays(""); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            done = true;
            if (_inventoryLoad != mine) return;
            InventorySays(e is InventoryException ? e.Message : "The inventory could not be read: " + e.Message, error: true);
        }
        finally { if (_inventoryLoad == mine) InventoryRefresh.IsEnabled = true; }
    }

    /// <summary>The inventory of the last time, from the data folder.</summary>
    async Task OpenInventory()
    {
        if (TestRun || !_settings.InventoryOpen) return;
        var read = await Worker.Run(() =>
        {
            var i = Inventory.Load();
            i?.Items.RemoveAll(x => { try { return x.Item.DefIndex <= 0; } catch (Exception e) when (e is not OutOfMemoryException) { return true; } });
            return i;
        });
        if (read == null || _inventory != null) return;
        _inventory = read;
        MakeInventoryRows();
    }

    void MakeInventoryRows()
    {
        if (_inventory is not { } inventory || _catalog == null) return;
        _inventoryRows = inventory.Items.Select(RowOf).OfType<InventoryRow>().ToList();
        LiveLog.Hide(inventory.Owner);
        InventoryTitle.Text = inventory.Owner;
        ToolTip.SetTip(InventoryTitle, $"The inventory of {inventory.Owner}, read on {inventory.Read:d} at {inventory.Read:t}");
        InventoryBox.PlaceholderText = "Search the inventory";
        InventoryRefresh.IsVisible = true;
        InventorySelect.IsVisible = _inventoryRows.Count > 0;
        InventoryItems.Selecting = false;           // another inventory, or the same one read again
        FilterInventory();
    }

    /// <summary>An item with the pictures and names of this CS2 install; null if it is no weapon, knife or gloves (a case, a sticker ...).</summary>
    InventoryRow? RowOf(InventoryItem item)
    {
        var x = item.Item;
        if (_skinBy.GetValueOrDefault((x.DefIndex, x.PaintIndex)) is not { Skin: { IsBacking: false } s } card) return null;
        static string Number(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        var stickers = x.Stickers.Select(i => _stickerBy.GetValueOrDefault(i.StickerId)).OfType<Card>().ToList();
        var charm = x.Charms.Count > 0 ? _charmById.GetValueOrDefault(x.Charms[0].StickerId) : null;
        var slab = charm != null && x.Charms[0].WrappedSticker > 0 ? _stickerBy.GetValueOrDefault(x.Charms[0].WrappedSticker) : null;
        var under = $"{(x.StatTrak ? "StatTrak™ " : "")}{s.WeaponName}{(s.IsVanilla ? "" : $"  {WearBar.ExteriorOf(x.Wear)} {Number(x.Wear, "0.0000")}")}";
        var small = stickers.Select(c => c.IconPath).Concat(charm == null ? [] : [(slab ?? charm).IconPath]).ToList();
        var tip = new List<string> { (x.StatTrak ? "StatTrak™ " : "") + s.FullName };
        if (!s.IsVanilla) tip.Add($"{WearBar.ExteriorName(x.Wear)}, {Number(x.Wear, "0.000000")}, pattern {x.Seed}");
        if (x.StatTrak) tip.Add($"{x.Kills:N0} kills");
        if (x.NameTag.Length > 0) tip.Add($"Name tag “{x.NameTag}”");
        tip.AddRange(stickers.Select(c => "Sticker " + c.FullName));
        if (charm != null) tip.Add(slab != null ? $"Sticker slab {slab.FullName}" : $"Charm {charm.Name}, pattern {x.Charms[0].Pattern}");
        var search = string.Join(' ', [.. tip, x.StatTrak ? "stattrak" : "", WearBar.ExteriorOf(x.Wear), s.Category, card.Search]).ToLowerInvariant();
        return new InventoryRow(item, card, under, small, x.NameTag, search, string.Join('\n', tip));
    }

    // ------------------------------------------------------------------ its search box

    string _inventoryText = "";

    /// <summary>The box searches the inventory; a pasted link loads another one.</summary>
    void OnInventoryText()
    {
        var text = InventoryBox.Text ?? "";
        bool pasted = text.Length > _inventoryText.Length + 8;
        _inventoryText = text;
        if (pasted && InventoryReader.Find(text) != null)
        {
            InventoryBox.Text = "";
            _ = LoadInventory(text);
            return;
        }
        if (_inventory != null) FilterInventory();
    }

    void FilterInventory()
    {
        var words = InventoryReader.Find(InventoryBox.Text) != null ? [] : (InventoryBox.Text ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rows = words.Length == 0 ? _inventoryRows : _inventoryRows.Where(r => words.All(w => r.Search.Contains(w, StringComparison.Ordinal))).ToList();
        InventoryItems.Rows = rows;
        InventoryCount.Text = rows.Count == _inventoryRows.Count ? $"{rows.Count:N0}" : $"{rows.Count:N0} of {_inventoryRows.Count:N0}";
        InventorySays(_inventoryRows.Count == 0 ? "There are no weapons, knives or gloves in this inventory" : rows.Count == 0 ? "Nothing here matches" : "");
    }

    // ------------------------------------------------------------------ an item of it

    /// <summary>The item goes into the editor as it is in the inventory, in the list as well as in the 3D view.</summary>
    public void PickFromInventory(InventoryRow row)
    {
        _pickingInventory = true;
        try { LoadItem(row.Item.Item, $"the inventory of {_inventory?.Owner}"); }
        finally { _pickingInventory = false; }
        InventoryItems.Current = row.Item.AssetId;
    }

    // ------------------------------------------------------------------ for the self-test

    public InventoryList TestInventory => InventoryItems;
    public int TestInventoryRows => _inventoryRows.Count;
    public void TestShowInventory(IEnumerable<LinkItem>? items)
    {
        ShowInventoryPanel(true);
        if (items == null) return;
        _inventory = new Inventory("76561198000000001", "Somebody with a long name", DateTime.Now, items.Select((x, i) => new InventoryItem("" + i, InspectLink.Encode(x, 4, x.StatTrak ? 9 : 4).Split("%20")[^1])).ToList());
        MakeInventoryRows();
    }

    /// <summary>Guns, knives and gloves with stickers, charms, name tags and counters, as they come.</summary>
    public List<LinkItem> TestItems(int count, int seed, bool full = false)
    {
        var random = new Random(seed);
        var (skins, stickers, charms) = (_cards[BrowseMode.Skins], _cards[BrowseMode.Stickers], _cards[BrowseMode.Charms]);
        int Sticker() => ((Sticker)stickers[random.Next(stickers.Count)].Payload).Id;
        var items = new List<LinkItem>();
        while (items.Count < count)
        {
            var s = skins[random.Next(skins.Count)].Skin!;
            bool gun = s.TakesCharm;
            if (full && !gun || s.DefIndex >= Catalog.SecondLook || s.IsBacking) continue;
            double wear = s.IsVanilla ? 0 : (float)(s.WearMin + random.NextDouble() * (s.WearMax - s.WearMin));
            var on = Enumerable.Range(0, gun ? full ? 5 : random.Next(6) : 0).Select(n => new LinkSticker(full ? n % 4 : random.Next(5), Sticker(), (float)Math.Round(random.NextDouble(), 2), random.Next(-90, 90),
                (float)(random.NextDouble() * 0.1 - 0.05), (float)(random.NextDouble() * 0.1 - 0.05), 0, 0, 0)).ToList();
            var hung = new List<LinkSticker>();
            if (gun && (full || random.Next(3) == 0))
            {
                var c = (Charm)charms[random.Next(charms.Count)].Payload;
                hung.Add(new LinkSticker(0, c.Id, 0, 0, 1.5, 0.5, -0.25, c.Id == 37 ? 0 : random.Next(100000), c.Id == 37 ? Sticker() : 0));
            }
            bool counter = s.TakesStatTrak && (full || random.Next(4) == 0);
            items.Add(new LinkItem(s.DefIndex, s.PaintIndex, wear, random.Next(1001), counter, counter ? random.Next(9999) : 0, s.TakesNameTag && (full || random.Next(4) == 0) ? "Näme ❤ " + items.Count : "", on, hung));
        }
        return items;
    }
    public string TestInventoryNote => InventoryNote.IsVisible ? InventoryNote.Text ?? "" : "";
}
