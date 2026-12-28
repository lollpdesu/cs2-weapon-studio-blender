using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Ui;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>The row of tiles under the editor: a viewmodel's weapon, agent and gloves, the sticker slots and the charm.</summary>
public partial class MainWindow
{
    readonly Dictionary<string, Control> _tileBy = new();                      // every tile that was needed once
    readonly List<Control> _tileRow = new();                                   // those of the item, in order
    readonly Dictionary<int, NumberField> _scrapes = new();                    // the Scrape field of each filled tile
    NumberField? _charmTile;                                                   // the pattern in the charm's tile
    bool _syncingTiles;
    bool _tilesWanted;

    /// <summary>Shows the item's tiles anew: once, however many changes a click makes.</summary>
    void BuildTiles()
    {
        ShowPwRow();
        if (_ag) ShowKit();
        RefreshSummary();
        SyncStage();
        MarkCurrent();
        if (_tilesWanted) return;
        _tilesWanted = true;
        Dispatcher.UIThread.Post(MakeTiles, DispatcherPriority.Render);
    }

    void MakeTiles()
    {
        _tilesWanted = false;
        _tileRow.Clear();
        SlotStrip.IsVisible = !_compact && (TakesStickers || _vm);
        StripTitle.Text = _ag ? "Agent, patches and what they hold" : _vm ? (TakesStickers ? "Weapon, agent, gloves, stickers and charm" : "Weapon, agent and gloves") : TakesCharm ? "Stickers and charm" : "Sticker";
        _syncingTiles = true;
        if (!_compact)
        {
            if (_ag) AgentTiles();
            else if (_vm) ViewmodelTiles();
            if (TakesStickers) StickerTiles();
        }
        _syncingTiles = false;
        foreach (var code in _scrapes.Keys.Where(c => PickOf(c) == null).ToList()) _scrapes.Remove(code);
        // tiles that aren't needed are hidden: taking them out and putting them in again costs the 3D view several pictures
        foreach (var c in SlotTiles.Children) c.IsVisible = _tileRow.Contains(c);
        ShowTileNumbers();
        FitTiles();
    }

    /// <summary>The next tile of the row: the one that had this name before, or a new one. The order of the names never changes.</summary>
    T Next<T>(string name, Func<T> make) where T : Control
    {
        if (!_tileBy.TryGetValue(name, out var c))
        {
            c = _tileBy[name] = make();
            SlotTiles.Children.Insert(_tileRow.Count == 0 ? 0 : SlotTiles.Children.IndexOf(_tileRow[^1]) + 1, c);
        }
        _tileRow.Add(c);
        return (T)c;
    }

    void Line(string name) => Next("line " + name, () => new Border { Width = 1, Background = new SolidColorBrush(Color.Parse("#1c1c1c")), Margin = new Thickness(3, 6) });

    TileView NewTile(Action click, Action clear, Control? bottom = null)
    {
        var t = new TileView(bottom);
        t.Clicked += () =>
        {
            if (t.Doubled == null) { click(); return; }
            // a second click may follow: only then is it clear what is meant
            _tileClick = click;
            _tileTimer.Stop();
            _tileTimer.Start();
        };
        t.DoubleTapped += (_, _) => { _tileTimer.Stop(); _tileClick = null; };
        t.Cleared += clear;
        return t;
    }

    void Show(TileView t, string title, Card? card, bool active, string empty = "Empty", string? tip = null) =>
        t.Show(title, card, active, empty, tip ?? (card != null ? $"{card.Name}. Click to change it" : "Click to choose"), Fill, (_icons, PwOf(card), RenderScaling * UiScale.Value));

    readonly DispatcherTimer _tileTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    Action? _tileClick;

    // ------------------------------------------------------------------ the tiles

    /// <summary>The weapon and the gloves show their properties in the editor when clicked twice.</summary>
    void ViewmodelTiles()
    {
        var weapon = Next("weapon", () => NewTile(PickWeapon, CloseItem));
        weapon.Doubled = _selected != null ? () => ShowProperties(false) : null;
        Show(weapon, "Weapon", _selected, _pickWeapon || _selected != null && !_editGloves && _mode == BrowseMode.Skins, "Pick one below",
            _selected != null ? "Click to pick another item, double-click for its properties" : "What the arms hold. Click to pick it");
        var agent = Next("agent", () => NewTile(() => { SetMode(BrowseMode.Agents); BuildTiles(); }, () => { _agent = null; BuildTiles(); }));
        Show(agent, "Agent", _agent, _mode == BrowseMode.Agents, "Default CT", "The agent whose arms hold the weapon. Empty: the default CT");
        var gloves = Next("gloves", () => NewTile(() => { SetMode(BrowseMode.Gloves); BuildTiles(); },
            () => { _glove = null; if (_editGloves) ShowWeaponEditor(); BuildTiles(); }));
        gloves.Doubled = _glove != null ? () => ShowProperties(true) : null;
        Show(gloves, "Gloves", _glove, _mode == BrowseMode.Gloves || _editGloves && _mode == BrowseMode.Skins && !_pickWeapon, "The agent's own",
            _glove != null ? "Click to pick other gloves, double-click for their properties" : "The gloves the arms wear. Empty: the agent's own");
        if (TakesStickers) Line("after the arms");
    }

    void StickerTiles()
    {
        bool Active(int code) => _mode == BrowseMode.Stickers && _activeSlot == code || StageShown && Stage.Selected == code;
        foreach (var n in _slots.Select(s => s.Number))
        {
            var t = Next($"slot {n}", () => NewTile(() => { if (!SelectInStage(n)) OpenSlot(n); }, () => { _stickers.Remove(n); BuildTiles(); }, ScrapeField(() => n)));
            var card = _stickers.GetValueOrDefault(n)?.Card;
            t.Bottom!.IsVisible = card != null;
            if (card != null) _scrapes[n] = (NumberField)t.Bottom;
            Show(t, TakesCharm ? $"Slot {n}" : "Sticker", card, Active(n));
        }

        // the game takes five stickers on every gun: one more where the model has four slots, and whatever else a link has
        for (int i = 0; i < Math.Max(_extraStickers.Count, HasExtraSlot ? 1 : 0); i++)
        {
            int at = i, code = ExtraBase - i;
            var t = Next($"extra {i}", () => NewTile(() => { if (!SelectInStage(code)) OpenSlot(code); },
                () => { if (at < _extraStickers.Count) _extraStickers.RemoveAt(at); BuildTiles(); }, new ExtraFields(ScrapeField(() => code), slot => ChooseExtraSlot(at, slot))));
            var fields = (ExtraFields)t.Bottom!;
            var e = i < _extraStickers.Count ? _extraStickers[i] : null;
            fields.Show(HasExtraSlot ? _slots.Select(x => (x.Number, x.Index)).ToList() : null, e?.Slot ?? _extraSlot, e != null);
            t.Tag = HasExtraSlot && e != null ? 170.0 : null;           // two fields beside each other
            if (e != null) _scrapes[code] = fields.Scrape;
            Show(t, e != null ? ExtraTitle(i)! : "Extra Sticker", e?.Pick.Card, Active(code), tip: e == null ? "The fifth sticker the game allows. It starts on the slot chosen here; move it in the 3D view"
                : _slots.All(x => x.Index != e.Slot) ? $"From the link: game slot {e.Slot}, which this model no longer offers. The game keeps the sticker at its old place"
                : HasExtraSlot ? null : "From the link: a second sticker in this slot, placed by its custom offset");
        }
        SlotLimitNote.IsVisible = _slots.Count(x => _stickers.ContainsKey(x.Number)) + _extraStickers.Count > GameStickerLimit;

        if (!TakesCharm) return;
        Line("before the charm");
        var charm = Next("charm", () => NewTile(ClickCharm, () => { _charm = null; _slabSticker = null; _charmPlacement = null; BuildTiles(); }, MakeCharmFields()));
        bool slab = IsSlab(_charm);
        var parts = ((Panel)charm.Bottom!).Children;
        charm.Bottom!.IsVisible = _charm != null;
        parts[0].IsVisible = !slab;
        parts[1].IsVisible = slab;
        // a sticker slab: the tile shows the sticker inside, the button picks another one
        ((Button)parts[1]).Content = _slabSticker == null ? "Choose sticker" : "Change sticker";
        Show(charm, slab ? "Sticker slab" : "Charm", slab ? _slabSticker ?? _charm : _charm, _mode == BrowseMode.Charms || Active(SlabSlot) || StageShown && Stage.Selected == WeaponView.CharmCode);
    }

    NumberField ScrapeField(Func<int> code)
    {
        var f = new NumberField { Label = "Scrape", Maximum = 1, Step = 0.001, Format = "0.00", Height = 18 };
        f.ValueChanged += (_, _) =>
        {
            if (_syncingTiles || PickOf(code()) is not { } p) return;
            SetPick(code(), p with { Wear = Math.Round(f.Value, 3) });
            SyncStage();
            ShowPlace();
        };
        return f;
    }

    void ChooseExtraSlot(int at, int slot)
    {
        if (_syncingTiles) return;
        _extraSlot = slot;
        // a sticker that is there starts over on the new slot
        if (at < _extraStickers.Count) _extraStickers[at] = new ExtraPick(slot, _extraStickers[at].Pick with { OffsetX = 0, OffsetY = 0, Rotation = 0 });
        Changed();
        BuildTiles();
        ShowPlace();
    }

    Panel MakeCharmFields()
    {
        _charmTile = new NumberField { Label = "Pattern", Maximum = 100000, Step = 50, Snap = 1, Format = "0", Relative = true, Height = 18 };
        ToolTip.SetTip(_charmTile, "Charm pattern (0 to 100000): on many charms it changes the colours. Click to type it, drag to go through them");
        _charmTile.ValueChanged += (s, _) => { if (!_syncingTiles) SetCharmPattern((int)((NumberField)s!).Value); };
        var change = new Button { FontSize = 11, MinHeight = 0, Height = 20, Padding = new Thickness(6, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        change.Click += (_, e) => { e.Handled = true; _activeSlot = SlabSlot; SetMode(BrowseMode.Stickers); UpdatePickHeader(); BuildTiles(); };
        return new Panel { Children = { _charmTile, change } };
    }

    void ClickCharm()
    {
        // in the view the first click selects it, the next one goes close, as with stickers
        if (StageShown && _charm != null)
        {
            if (Stage.Selected == WeaponView.CharmCode) Stage.FocusSticker(WeaponView.CharmCode);
            else Stage.Selected = WeaponView.CharmCode;
            return;
        }
        _activeSlot = -1;
        SetMode(BrowseMode.Charms);
        BuildTiles();
    }

    /// <summary>The numbers in the tiles, where they were changed elsewhere (beside the 3D view, or by Undo).</summary>
    void ShowTileNumbers()
    {
        _syncingTiles = true;
        foreach (var (code, f) in _scrapes) if (!f.Busy && PickOf(code) is { } p) f.Value = p.Wear;
        if (_charmTile is { Busy: false } c) c.Value = _charmPattern;
        _syncingTiles = false;
    }

    /// <summary>All tiles next to each other: they get narrower before the row starts to scroll.</summary>
    void FitTiles()
    {
        var tiles = _tileRow.OfType<TileView>().ToList();
        double room = SlotStrip.Bounds.Width - 20;
        if (tiles.Count == 0 || room <= 0) return;
        double wide = tiles.Where(b => b.Tag is double).Sum(b => (double)b.Tag!), lines = (_tileRow.Count - tiles.Count) * 7;
        int n = tiles.Count(b => b.Tag is not double);
        double w = n == 0 ? 128 : Math.Clamp(Math.Floor((room - wide - lines - (_tileRow.Count - 1) * SlotTiles.Spacing) / n), 88, 128);
        foreach (var b in tiles) b.Width = b.Tag is double d ? d : w;
    }

    /// <summary>Under an extra sticker: the slot it starts on, and its scrape.</summary>
    sealed class ExtraFields : Grid
    {
        readonly ComboBox _slot = new() { FontSize = 11, Height = 18, MinHeight = 0, MinWidth = 0, Padding = new Thickness(6, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center, Classes = { "tiny" } };
        List<(string Name, int Index)> _slots = new();
        public NumberField Scrape { get; }

        public ExtraFields(NumberField scrape, Action<int> chosen)
        {
            Scrape = scrape;
            ColumnDefinitions = new ColumnDefinitions("*,0,0");
            ToolTip.SetTip(_slot, "The slot the sticker starts on");
            _slot.Tapped += (_, e) => e.Handled = true;             // not a click on the tile
            _slot.SelectionChanged += (_, _) => { if (_slot.SelectedIndex >= 0 && _slot.SelectedIndex < _slots.Count) chosen(_slots[_slot.SelectedIndex].Index); };
            SetColumn(scrape, 2);
            Children.Add(_slot);
            Children.Add(scrape);
        }

        /// <param name="slots">Number and index of the slots to choose from; null: there is no choice.</param>
        public void Show(List<(int Number, int Index)>? slots, int index, bool filled)
        {
            _slot.IsVisible = slots != null;
            Scrape.IsVisible = filled;
            IsVisible = slots != null || filled;
            ColumnDefinitions[0].Width = slots == null ? new GridLength(0) : filled ? new GridLength(76) : GridLength.Star;
            ColumnDefinitions[1].Width = new GridLength(slots != null && filled ? 4 : 0);
            ColumnDefinitions[2].Width = filled ? GridLength.Star : new GridLength(0);
            if (slots == null) return;
            var all = slots.Select(x => ($"Slot {x.Number}", x.Index)).ToList();
            if (all.All(x => x.Index != index)) all.Add(($"Old {index}", index));
            if (!all.SequenceEqual(_slots))
            {
                _slots = all;
                _slot.ItemsSource = all.Select(x => x.Item1).ToList();
            }
            _slot.SelectedIndex = all.FindIndex(x => x.Index == index);
        }
    }
}
