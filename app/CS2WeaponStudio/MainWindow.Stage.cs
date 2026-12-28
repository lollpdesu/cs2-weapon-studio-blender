using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Ui;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>The 3D view of the window: it shows the item of the editor and places its stickers by hand.</summary>
public partial class MainWindow
{
    bool _in3D;                                                                // the 3D View tab is chosen
    bool _syncingStage;
    Dictionary<int, SlotPlace> _slotPlaces = new();                            // every slot of the model by the game's index
    readonly DispatcherTimer _fpsTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    /// <summary>The view is on screen: its tab is chosen and nothing is being picked.</summary>
    bool StageShown => _in3D && _mode == BrowseMode.Skins && !_pickWeapon;

    void InitStage()
    {
        InitExport();
        PaneTabs.SelectionChanged += (_, _) => Set3D(PaneTabs.SelectedIndex == 1);
        // the 3D View tab while something is picked for it: back to the view
        PaneTabs.Reselected += (_, _) => { if (_in3D && !StageShown) { GoHome(); BuildTiles(); } };
        StageGloveDice.Click += (_, _) => GloveSeedBox.Value = Random.Shared.Next(0, 1001);
        Open3D.Click += (_, _) => Set3D(true);
        Menu3D.Click += (_, _) => Set3D(Menu3D.IsChecked);
        LookLeft.Click += (_, _) => Stage.LookFrom(0, 0);
        LookRight.Click += (_, _) => Stage.LookFrom(MathF.PI, 0);
        LookTop.Click += (_, _) => Stage.LookFrom(0, 1.45f);
        LookReset.Click += (_, _) => Stage.ResetView();
        MapSwitch.SelectionChanged += (_, _) => { Stage.Map = MapSwitch.SelectedIndex; Stage.Wake(); };
        SlotsToggle.IsCheckedChanged += (_, _) => Stage.ShowSlots = SlotsToggle.IsChecked == true;
        GlitterSize.SelectionChanged += (_, _) => { Stage.SmallFlakes = GlitterSize.SelectedIndex == 1; Stage.Wake(); };
        Stage.GlitterChanged += () => GlitterRow.IsVisible = Stage.HasGlitter;
        Stage.StatusChanged += t => Status(t, error: true);
        Stage.Failed += t => StageNote.Text = "The 3D view can't start on this graphics card.\n" + t;
        Stage.SelectionChanged += _ => { ShowPlace(); BuildTiles(); };
        Stage.StickerMoved += (code, x, y, turn, final) =>
        {
            if (PickOf(code) is not { } p) return;
            SetPick(code, p with { OffsetX = x, OffsetY = y, Rotation = turn });
            ShowPlace();
        };
        Stage.FreeSlotClicked += n => OpenSlot(n);
        Stage.CharmMoved += (x, y, z, final) =>
        {
            if (_charm?.Payload is not Charm c) return;
            _charmPlacement = new CharmRequest(c.Id, _charmPattern, x, y, z);
            Changed();
            ShowPlace();
        };
        CharmReset.Click += (_, _) => { _charmPlacement = null; Changed(); SyncStage(); ShowPlace(); };
        CharmChange.Click += (_, _) => { _activeSlot = -1; SetMode(BrowseMode.Charms); BuildTiles(); };
        CharmRemove.Click += (_, _) => RemoveSelectedSticker();
        CharmAnswer.SelectionChanged += (_, _) => { if (_syncingStage || CharmAnswer.SelectedIndex < 0) return; Stage.Answer = 2 - CharmAnswer.SelectedIndex; Changed(); };
        Stage.Answered += _ => { Changed(); ShowPlace(); };
        CharmDice.Click += (_, _) => SetCharmPattern(Random.Shared.Next(0, 100001));
        CharmSeed.ValueChanged += (_, _) => { if (!_syncingStage) SetCharmPattern((int)CharmSeed.Value); };
        foreach (var f in new[] { CharmX, CharmZ }) f.ValueChanged += (_, _) => { if (!_syncingStage && _charm != null) Stage.PlaceCharm(CharmX.Value, CharmZ.Value); };
        SlotStrip.SizeChanged += (_, _) => FitTiles();
        // what is on the weapon besides its finish
        foreach (var f in new[] { WetSlider, FrostSlider }) f.ValueChanged += (_, _) => ShowAddOns();
        StageWet.ValueChanged += (_, _) => { if (!_syncingStage) WetSlider.Value = StageWet.Value; };
        StageFrost.ValueChanged += (_, _) => { if (!_syncingStage) FrostSlider.Value = StageFrost.Value; };
        foreach (var b in new[] { StatTrakBox, NameTagBox }) b.IsCheckedChanged += (_, _) => ShowAddOns();
        KillsBox.ValueChanged += (_, _) => ShowAddOns();
        NameTagText.TextChanged += (_, _) => ShowAddOns();

        // the panel beside the view
        foreach (var f in new[] { PlaceX, PlaceY, PlaceTurn, PlaceScrape }) f.ValueChanged += (_, _) => PlaceEdited();
        PlaceReset.Click += (_, _) =>
        {
            if (PickOf(Stage.Selected) is not { } p) return;
            SetPick(Stage.Selected, p with { OffsetX = 0, OffsetY = 0, Rotation = 0 });
            SyncStage();
            ShowPlace();
        };
        PlaceChange.Click += (_, _) => OpenSlot(Stage.Selected);
        PlaceRemove.Click += (_, _) => RemoveSelectedSticker();
        StageWear.ValueChanged += (_, _) => { if (!_syncingStage) WearSlider.Value = StageWear.Value; };
        StageSeed.ValueChanged += (_, _) => { if (!_syncingStage) SeedBox.Value = StageSeed.Value; };
        StageDice.Click += (_, _) => SeedBox.Value = Random.Shared.Next(0, 1001);

        _fpsTimer.Tick += (_, _) =>
        {
            var (fps, worst) = Stage.FrameRate();
            FpsText.Text = Stage.Idle ? "Idle" : fps > 0 ? $"{Math.Round(fps)} FPS" : "";
            ToolTip.SetTip(FpsText, Stage.Idle ? "Another window is in use and nothing moves here: the view draws only a few pictures a second" : $"Pictures per second. Longest wait between two pictures: {worst.ToString("0.0", CultureInfo.InvariantCulture)} ms\n{Stage.Info}");
        };
        InitClipBar();
        InitAgents();
        InitPets();
    }

    /// <summary>Browse or 3D View, for the panel under the editor.</summary>
    public void Set3D(bool on)
    {
        if (on && !_ag && _selected == null)
        {
            Status("Pick an item first", error: true);
            on = false;
        }
        if (PaneTabs.SelectedIndex != (on ? 1 : 0)) { PaneTabs.SelectedIndex = on ? 1 : 0; return; }     // comes back here
        Menu3D.IsChecked = on;
        if (on == _in3D) return;
        _in3D = on;
        _pickWeapon = _props3D = false;
        UpdatePickHeader();
        if (_mode != Home && (on || _ag)) GoHome();
        if (on) _editGloves = false;
        ApplyPane();
        if (on) ShowTarget();           // the header names the weapon; it also folds the editor
        else ApplyCompact();
        if (on) Stage.Focus();
    }

    /// <summary>Shows what the tab and the picking ask for: the cards or the view.</summary>
    void ApplyPane()
    {
        bool stage = StageShown;
        StagePane.IsVisible = stage;
        StageHead.IsVisible = stage;
        if (stage && CardScroll.IsVisible) Here.Top = CardList.ScrollTop;
        CardScroll.IsVisible = !stage;
        BrowseHead.IsVisible = !stage;
        EmptyState.IsVisible = !stage && _shown.Count == 0 && !Loading.IsVisible;
        _fpsTimer.IsEnabled = stage;
        Worker.FineClock(stage);
        _clipTimer.IsEnabled = stage && Plays;
        // while the view runs the memory is tidied up in the background, not in pauses
        System.Runtime.GCSettings.LatencyMode = stage ? System.Runtime.GCLatencyMode.SustainedLowLatency : System.Runtime.GCLatencyMode.Interactive;
        if (!stage) return;
        SyncStage();
        ShowPlace();
        Stage.Wake();
    }

    void SetCharmPattern(int pattern)
    {
        pattern = Math.Clamp(pattern, 0, 100000);
        if (pattern == _charmPattern) return;
        _charmPattern = pattern;
        ShowTileNumbers();
        RefreshSummary();
        if (StageShown) Stage.SetCharm(CharmOfStage(ItemPw));
        ShowPlace();
    }

    /// <summary>The counter, the name tag and the weather: they show at once, nothing is loaded for them.</summary>
    void ShowAddOns()
    {
        Changed();
        var s = _selected?.Skin;
        Stage.Wet = (float)WetSlider.Value;
        Stage.Frost = (float)FrostSlider.Value;
        bool was = _syncingStage;
        _syncingStage = true;
        StageWet.Value = WetSlider.Value;
        StageFrost.Value = FrostSlider.Value;
        _syncingStage = was;
        Stage.StatTrak = s?.TakesStatTrak == true && StatTrakBox.IsChecked == true;
        Stage.BombCode = Math.Max(0, BombBox.SelectedIndex);
        Stage.Kills = (int)KillsBox.Value;
        Stage.NameTag = s?.TakesNameTag == true && NameTagBox.IsChecked == true;
        Stage.TagText = (NameTagText.Text ?? "").Trim();
        if (StageShown) Stage.Wake();
    }

    ViewCharm? CharmOfStage(bool pw)
    {
        if (!TakesCharm || _charm?.Payload is not Charm c) return null;
        var at = _charmPlacement;
        var v = new ViewCharm(c.Id, c.Model, c.Material, _charmPattern, at?.OffsetX ?? 0, at?.OffsetY ?? 0, at?.OffsetZ ?? 0, pw);
        return IsSlab(_charm) && _slabSticker?.Payload is Sticker s
            ? v with { SlabId = s.Id, SlabMaterial = s.Material, SlabName = s.Name, SlabColor = _catalog!.RarityColor.GetValueOrDefault(s.Rarity, "#b0c3d9") } : v;
    }

    /// <summary>Gives the view the editor's item and stickers.</summary>
    void SyncStage()
    {
        if (!StageShown || _catalog == null) return;
        var s = _selected?.Skin;
        if (s == null && !_ag) { Stage.Show(null); return; }
        StageTitle.Text = _ag ? AgentName + (s != null ? $" with {s.FullName}" : "") : s!.FullName;
        StageNote.Text = "";
        bool pw = ItemPw;
        var request = s is { IsPet: true } ? PetRequestOfStage(s) : s == null ? new SceneRequest("", 0, 0, 0, false, false) { Viewmodel = ViewmodelOfStage() } : new SceneRequest(s.WeaponKey, s.PaintIndex, (int)SeedBox.Value, (float)WearSlider.Value,
            SceneLoader.UsesLegacy(_catalog, s.WeaponKey, s.PaintIndex, ModelValue), pw) { Viewmodel = ViewmodelOfStage(), Wires = WiresOf(s), Text = string.Join('\n', TrophyWords) };
        Stage.GloveWear = (float)_gloveWear;
        Stage.Show(request);

        var stickers = new List<ViewSticker>();
        var free = new List<FreeSlot>();
        ViewSticker? Make(int code, int index, StickerPick p) => _slotPlaces.TryGetValue(index, out var place)
            ? new ViewSticker(code, ((Sticker)p.Card.Payload).Id, ((Sticker)p.Card.Payload).Material, place, p.OffsetX, p.OffsetY, p.Rotation, p.Wear, pw) : null;
        if (TakesStickers)
        {
            foreach (var slot in _slots)
                if (_stickers.TryGetValue(slot.Number, out var p)) { if (Make(slot.Number, slot.Index, p) is { } v) stickers.Add(v); }
                else if (_slotPlaces.TryGetValue(slot.Index, out var place)) free.Add(new FreeSlot(slot.Number, place));
            for (int i = 0; i < _extraStickers.Count; i++)
                if (Make(ExtraBase - i, _extraStickers[i].Slot, _extraStickers[i].Pick) is { } v) stickers.Add(v);
        }
        Stage.SetStickers(stickers, free);
        Stage.SetCharm(CharmOfStage(pw));
        ShowAddOns();

        _syncingStage = true;
        PlacePanel.IsVisible = TakesStickers;
        PlaceTitle.Text = TakesCharm ? "Stickers and charm" : "Sticker";
        PlaceHint.Text = TakesCharm ? "Click a sticker or the charm to select it, drag it to move it. A sticker turns by its corner dots. Click a free slot to add one."
            : "Click the sticker to select it, drag it to move it. It turns by its corner dots.";
        bool varies = s is { IsPet: true } && Pets.Varies(s.WeaponKey);
        FinishPanel.IsVisible = (s is { IsVanilla: false } || varies) && !(_editorFull && !_editGloves);      // not twice on the screen
        StageWear.IsVisible = !varies;
        FinishTitle.Text = varies ? "Chicken" : "Finish";
        ShowClipTools();
        StageWear.Locked = false;
        (StageWear.RangeMin, StageWear.RangeMax) = (WearSlider.RangeMin, WearSlider.RangeMax);
        StageWear.Value = WearSlider.Value;
        StageWear.Locked = WearSlider.Locked;
        StageSeed.Value = SeedBox.Value;
        ClipBar.IsVisible = Plays;
        _clipTimer.IsEnabled = Plays;
        GlovePanel.IsVisible = _vm && _glove?.Skin is { IsVanilla: false } && !(_editorFull && _editGloves);
        WeatherPanel.IsVisible = !_editorFull && s != null;
        StageSide.IsVisible = WeatherPanel.IsVisible || PlacePanel.IsVisible || FinishPanel.IsVisible || GlovePanel.IsVisible;
        if (GlovePanel.IsVisible)
        {
            StageGloveWear.Locked = false;
            (StageGloveWear.RangeMin, StageGloveWear.RangeMax) = (GloveWearField.RangeMin, GloveWearField.RangeMax);
            StageGloveWear.Value = GloveWearField.Value;
            StageGloveWear.Locked = GloveWearField.Locked;
            StageGloveSeed.Value = GloveSeedBox.Value;
        }
        LookButtons.IsVisible = !_vm || _ag || Stage.FreeCamera;
        bool pair = !_vm && s is { IsGloves: true }, cup = !_vm && s is { IsKept: true } or { IsBacking: true };
        (LookLeft.Content, LookRight.Content) = pair ? ("Backs", "Palms") : cup ? ("Front", "Back") : ("Left", "Right");
        ToolTip.SetTip(LookLeft, pair ? "Look at the backs of the hands" : cup ? "Look at the front" : "Look at the left side");
        ToolTip.SetTip(LookRight, pair ? "Look at the palms" : cup ? "Look at the back" : "Look at the right side");
        _syncingStage = false;
    }

    /// <summary>The sticker behind a code of the view: a slot's tile or an extra one.</summary>
    StickerPick? PickOf(int code) => code > 0 ? _stickers.GetValueOrDefault(code)
        : code <= ExtraBase && ExtraBase - code < _extraStickers.Count ? _extraStickers[ExtraBase - code].Pick : null;

    void SetPick(int code, StickerPick p)
    {
        Changed();
        if (code > 0) _stickers[code] = p;
        else if (code <= ExtraBase && ExtraBase - code < _extraStickers.Count) _extraStickers[ExtraBase - code] = _extraStickers[ExtraBase - code] with { Pick = p };
        ShowTileNumbers();
    }

    void ShowPlace()
    {
        bool charm = Stage.Selected == WeaponView.CharmCode && _charm != null;
        CharmFields.IsVisible = charm;
        if (charm)
        {
            _syncingStage = true;
            CharmName.Text = _charm!.Name;
            var at = Stage.CharmPoint;
            CharmX.Label = Stage.CharmAcross ? "Across the gun" : "Along the gun";
            if (!CharmX.Busy) CharmX.Value = Math.Round(Stage.CharmAcross ? at.Y : at.X, 2);
            if (!CharmZ.Busy) CharmZ.Value = Math.Round(at.Z, 2);
            CharmPatternRow.IsVisible = !IsSlab(_charm);
            CharmAnswerRow.IsVisible = _charm.Payload is Charm { Answers: true };
            CharmAnswer.SelectedIndex = 2 - Stage.Answer;
            if (CharmSeed.Value != _charmPattern) CharmSeed.Value = _charmPattern;
            CharmReset.IsEnabled = _charmPlacement is { } q && (q.OffsetX != 0 || q.OffsetY != 0 || q.OffsetZ != 0);
            _syncingStage = false;
        }
        var p = PickOf(Stage.Selected);
        PlaceHint.IsVisible = p == null && !charm;
        PlaceFields.IsVisible = p != null;
        if (p == null) return;
        _syncingStage = true;
        PlaceName.Text = $"{(Stage.Selected > 0 ? $"Slot {Stage.Selected}" : ExtraTitle(ExtraBase - Stage.Selected))}: {p.Card.Name}";
        if (!PlaceX.Busy) PlaceX.Value = p.OffsetX;
        if (!PlaceY.Busy) PlaceY.Value = p.OffsetY;
        if (!PlaceTurn.Busy) PlaceTurn.Value = p.Rotation;
        if (!PlaceScrape.Busy) PlaceScrape.Value = p.Wear;
        PlaceReset.IsEnabled = p.OffsetX != 0 || p.OffsetY != 0 || p.Rotation != 0;
        _syncingStage = false;
    }

    void PlaceEdited()
    {
        if (_syncingStage || PickOf(Stage.Selected) is not { } p) return;
        var (x, y) = Stage.Keep(Stage.Selected, Math.Round(PlaceX.Value, 5), Math.Round(PlaceY.Value, 5));
        SetPick(Stage.Selected, p with
        {
            OffsetX = x, OffsetY = y, Rotation = Math.Round(PlaceTurn.Value, 2), Wear = Math.Round(PlaceScrape.Value, 3),
        });
        SyncStage();
        PlaceReset.IsEnabled = true;
    }

    /// <summary>Opens the sticker browser for a slot or an extra tile.</summary>
    void OpenSlot(int code)
    {
        if (code == 0) return;
        _activeSlot = code;
        SetMode(BrowseMode.Stickers);
        UpdatePickHeader();
        BuildTiles();
    }

    /// <summary>A click on a filled sticker tile while the view is open selects the sticker there.</summary>
    bool SelectInStage(int code)
    {
        if (!StageShown || PickOf(code) == null) return false;
        if (Stage.Selected == code) Stage.FocusSticker(code);
        else Stage.Selected = code;
        return true;
    }

    void RemoveSelectedSticker()
    {
        int code = Stage.Selected;
        if (code == WeaponView.CharmCode && _charm != null)
        {
            (_charm, _slabSticker, _charmPlacement) = (null, null, null);
            Stage.Selected = 0;
            BuildTiles();
            ShowPlace();
            return;
        }
        if (PickOf(code) == null) return;
        if (code > 0) _stickers.Remove(code);
        else _extraStickers.RemoveAt(ExtraBase - code);
        Stage.Selected = 0;
        SyncStage();
        ShowPlace();
        BuildTiles();
    }

    /// <summary>Keys of the view. True if the key was one.</summary>
    bool StageKey(KeyEventArgs e, bool typing)
    {
        if (e.Key == Key.F3) { Set3D(!_in3D); return true; }
        if (!StageShown || typing) return false;
        switch (e.Key)
        {
            case Key.Delete or Key.Back when SeqBar.IsFocused: RemoveClip(_seqSel); return true;
            case Key.Delete or Key.Back when Stage.Selected != 0: RemoveSelectedSticker(); return true;
            case Key.Escape when Stage.Selected != 0: Stage.Selected = 0; return true;
            case Key.Escape: Set3D(false); return true;
            case Key.Space when Plays: TogglePlay(); return true;
            case Key.F when _vm && e.KeyModifiers == KeyModifiers.None: EffectsToggle.IsChecked = EffectsToggle.IsChecked != true; return true;
            case Key.M when Plays && e.KeyModifiers == KeyModifiers.None: SoundToggle.IsChecked = SoundToggle.IsChecked != true; return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ viewmodel

    ClipFinder? _clipFinder;
    List<(string Name, string Path)> _clips = new();
    List<SeqEntry> _seq = new();                                              // what the viewmodel plays; mostly one clip
    int _seqSel;
    bool _syncingSeq;
    readonly DispatcherTimer _clipTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

    SeqEntry? SelectedClip => _seqSel >= 0 && _seqSel < _seq.Count ? _seq[_seqSel] : null;
    double SeqFps => FpsChoices[Math.Clamp(FpsBox.SelectedIndex, 0, FpsChoices.Length - 1)];
    /// <summary>More than one clip as the game has it: Blender gets a sequence.</summary>
    bool IsSequence => _seq.Count > 1 || _seq.Count == 1 && !_seq[0].IsPlain;

    void InitClipBar()
    {
        ClipPlay.Click += (_, _) => TogglePlay();
        SoundToggle.IsCheckedChanged += (_, _) => { Stage.SoundOn = _settings.SoundOn = SoundToggle.IsChecked == true; QueueSave(); };
        EffectsToggle.IsCheckedChanged += (_, _) => { Stage.EffectsOn = _settings.EffectsOn = EffectsToggle.IsChecked == true; QueueSave(); };
        SoundVolume.ValueChanged += (_, _) => { Stage.SoundVolume = (float)SoundVolume.Value / 100; _settings.SoundVolume = SoundVolume.Value; QueueSave(); };
        FreeCamera.IsCheckedChanged += (_, _) => Stage.FreeCamera = FreeCamera.IsChecked == true;
        Stage.FreeCameraChanged += on => { FreeCamera.IsChecked = on; LookButtons.IsVisible = !_vm || _ag || on; };
        StageGloveWear.ValueChanged += (_, _) => { if (!_syncingStage) GloveWearField.Value = StageGloveWear.Value; };
        StageGloveSeed.ValueChanged += (_, _) => { if (!_syncingStage) GloveSeedBox.Value = StageGloveSeed.Value; };

        // the two clip lists: the one in the View row and the one under the timeline
        foreach (var box in new[] { ClipBox, SeqClip })
            box.SelectionChanged += (_, _) =>
            {
                if (_syncingSeq || box.SelectedItem is not string name || SelectedClip is not { } e || e.Clip == name) return;
                _seq[_seqSel] = e with { Clip = name, Path = PathOf(name), CutStart = 0, CutEnd = 0 };
                SeqChanged(restart: _seq.Count == 1);
            };
        void Field(NumberField f, Func<SeqEntry, double, SeqEntry> set) => f.ValueChanged += (_, _) =>
        {
            if (_syncingSeq || SelectedClip is not { } e) return;
            var n = set(e, f.Value);
            if (n == e) return;
            _seq[_seqSel] = n;
            SeqChanged();
        };
        Field(SeqRepeat, (e, v) => e with { Repeat = (int)Math.Round(v) });
        Field(SeqSpeed, (e, v) => e with { Speed = Math.Round(v, 2) });
        Field(SeqBlend, (e, v) => e with { Blend = Math.Round(v, 2) });
        Field(SeqHold, (e, v) => e with { Hold = Math.Round(v, 2) });
        Field(SeqCutStart, (e, v) => e with { CutStart = (int)Math.Round(v) });
        Field(SeqCutEnd, (e, v) => e with { CutEnd = (int)Math.Round(v) });
        SeqRemove.Click += (_, _) => RemoveClip(_seqSel);

        SeqBar.Seek += t => { Stage.Seek(t); ShowTime(); };
        SeqBar.SelectedChanged += i => { _seqSel = i; ShowSeq(); };
        SeqBar.Edited += (i, e) => { if (i < _seq.Count) { _seq[i] = e; SeqChanged(); } };
        SeqBar.Moved += (from, to) =>
        {
            if (from >= _seq.Count || to >= _seq.Count) return;
            var e = _seq[from];
            _seq.RemoveAt(from);
            _seq.Insert(to, e);
            _seqSel = to;
            SeqChanged();
        };
        SeqBar.MenuWanted += i =>
        {
            var menu = new MenuFlyout();
            void Item(string text, Action run, bool enabled = true)
            {
                var m = new MenuItem { Header = text, IsEnabled = enabled };
                m.Click += (_, _) => run();
                menu.Items.Add(m);
            }
            Item("Duplicate", () => InsertClip(i + 1, _seq[i]));
            Item("Reset Its Settings", () => { _seq[i] = new SeqEntry(_seq[i].Clip, _seq[i].Path); SeqChanged(); }, !_seq[i].IsPlain || _seq[i].Blend != SeqEntry.DefaultBlend);
            Item("Remove", () => RemoveClip(i), _seq.Count > 1);
            menu.ShowAt(SeqBar, true);
        };
        SeqAdd.Click += (_, _) =>
        {
            if (_ag || PetAlone) { AddWorldClip(); return; }
            var menu = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.Top };
            foreach (var c in _clips)
            {
                var m = new MenuItem { Header = c.Name };
                m.Click += (_, _) => InsertClip(_seqSel + 1, new SeqEntry(c.Name, c.Path));
                menu.Items.Add(m);
            }
            menu.ShowAt(SeqAdd);
        };
        Stage.PlanChanged += () => { SeqBar.Plan = Stage.Plan; ShowTime(); };
        _clipTimer.Tick += (_, _) => ShowTime();
    }

    string PathOf(string clip) => _clips.FirstOrDefault(c => c.Name == clip).Path ?? "";

    void InsertClip(int at, SeqEntry e)
    {
        at = Math.Clamp(at, 0, _seq.Count);
        _seq.Insert(at, e);
        _seqSel = at;
        SeqChanged();
    }

    /// <summary>Takes a clip out; the last one stays.</summary>
    void RemoveClip(int i)
    {
        if (_seq.Count < 2 || i < 0 || i >= _seq.Count) return;
        _seq.RemoveAt(i);
        _seqSel = Math.Min(i, _seq.Count - 1);
        SeqChanged();
    }

    bool _defuses;

    void SeqChanged(bool restart = false)
    {
        Stage.SetSequence(_seq.ToList(), SeqFps, restart);
        if (_ag)
        {
            ShowKit();
            // the multimeter and the bomb come along with the first clip that needs them
            if (_defuses != (_defuses = _seq.Any(e => View3D.Defusing.Is(e.Path)))) SyncStage();
        }
        ShowSeq();
        RefreshSummary();
    }

    /// <summary>The selected clip's settings under the timeline, and its name in the View row.</summary>
    void ShowSeq()
    {
        _syncingSeq = true;
        SeqBar.Selected = _seqSel;
        var e = SelectedClip;
        SeqFields.IsEnabled = e != null;
        ClipLabel.Text = _seq.Count > 1 ? $"Clip {_seqSel + 1} of {_seq.Count}" : "Clip";
        if (e != null)
        {
            if (!_ag) ClipBox.SelectedItem = SeqClip.SelectedItem = e.Clip;
            AgentClipText.Text = SeqPickText.Text = e.Clip;
            void Put(NumberField f, double v) { if (!f.Busy) f.Value = v; }
            Put(SeqRepeat, e.Repeat);
            Put(SeqSpeed, e.Speed);
            Put(SeqBlend, e.Blend);
            Put(SeqHold, e.Hold);
            Put(SeqCutStart, e.CutStart);
            Put(SeqCutEnd, e.CutEnd);
            SeqBlend.IsEnabled = _seqSel > 0;               // the first clip has nothing to fade from
            SeqRemove.IsEnabled = _seq.Count > 1;
        }
        _syncingSeq = false;
    }

    void ShowTime()
    {
        bool playing = Stage.Playing;
        var icon = playing ? Icons.Pause : Icons.Play;
        if (ClipPlayIcon.Data != icon) { ClipPlayIcon.Data = icon; ClipPlayIcon.Filled = !playing; }
        double t = Stage.Time;
        if (SeqBar.Plan != Stage.Plan && !SeqBar.Busy) SeqBar.Plan = Stage.Plan;
        SeqBar.Time = t;
        SeqTime.Text = $"{t.ToString("0.00", CultureInfo.InvariantCulture)} s  f {(int)Math.Round(t * SeqFps) + 1}";
    }

    /// <summary>The gloves' wear was changed: only their finish is baked again.</summary>
    void ShowGloveWear()
    {
        if (!StageShown) return;
        Stage.GloveWear = (float)_gloveWear;
        _syncingStage = true;
        StageGloveWear.Value = _gloveWear;
        _syncingStage = false;
    }

    void TogglePlay() { Stage.Play(!Stage.Playing); ShowTime(); }

    /// <summary>The agent, the gloves and the clip for the first-person view.</summary>
    ViewmodelSetup? ViewmodelOfStage()
    {
        if (!_vm || _catalog == null) return null;
        if (AgentOfStage is not { } agent) return null;
        var setup = new ViewmodelSetup(agent.Model, _seq.FirstOrDefault()?.Path ?? "");
        if (_ag) setup = setup with { World = true, Patches = PatchesOfStage(), Defuses = _seq.Any(e => View3D.Defusing.Is(e.Path)), AgentPerfectWorld = AgentPw.IsVisible && AgentPw.IsChecked == true };
        return _glove?.Skin is not { } g ? setup : setup with
        {
            GloveDef = g.DefIndex, GlovePaint = g.PaintIndex, GloveSeed = _gloveSeed, GloveWear = (float)_gloveWear,
            GlovePerfectWorld = GlovePwRow.IsVisible && GlovePwBox.IsChecked == true,
        };
    }

    /// <summary>The clips of the weapon, read from the game files.</summary>
    async Task RefreshClips()
    {
        if (_ag) { await RefreshWorldClips(); return; }
        if (PetAlone) { await RefreshPetClips(); return; }
        if (!_vm || _selected?.Skin is not { IsGloves: false } s || _clipFinder is not { } finder)
        {
            _syncingSeq = true;
            ClipBox.ItemsSource = null;
            SeqClip.ItemsSource = null;
            _syncingSeq = false;
            ClipBox.PlaceholderText = "Pick a weapon";
            _clipKey = "";
            return;
        }
        int age = PetAge;
        string KeyOf(Skin x) => x.IsPet ? $"{x.WeaponKey} {PetAge}" : x.WeaponKey;
        var key = KeyOf(s);
        if (key == _clipKey && ClipBox.ItemCount > 0) return;
        ClipBox.PlaceholderText = "Reading the clips";
        try
        {
            var list = await Worker.Run(() => s.IsPet ? PetClips.Held(_game!, s.WeaponKey, age, false).Select(c => (c.Name, c.Path)).ToList() : finder.Find(s.WeaponKey));
            if (!_vm || _ag || _selected?.Skin is not { } now || KeyOf(now) != key) return;
            bool counting = _noteTimer.IsEnabled;
            _clips = list;
            // the sequence goes on with the new weapon's clips of the same name
            _seq = _seq.Where(e => PathOf(e.Clip).Length > 0).Select(e => e with { Path = PathOf(e.Clip) }).ToList();
            if (_seq.Count == 0 && list.Count > 0) _seq.Add(new SeqEntry(ClipFinder.First(list), PathOf(ClipFinder.First(list))));
            _seqSel = Math.Clamp(_seqSel, 0, Math.Max(0, _seq.Count - 1));
            var names = list.Select(c => c.Name).ToList();
            _syncingSeq = true;
            ClipBox.ItemsSource = names;
            SeqClip.ItemsSource = names;
            _syncingSeq = false;
            ClipBox.PlaceholderText = list.Count == 0 ? "No clips" : "";
            _clipKey = key;
            SeqChanged();
            SyncStage();
            if (!counting) Absorb();
        }
        catch (Exception e)
        {
            ClipBox.ItemsSource = null;
            ClipBox.PlaceholderText = "Clips not read";
            Status("Could not read the clips: " + e.Message, error: true);
        }
    }

    // ------------------------------------------------------------------ for the self-test

    public IReadOnlyList<SeqEntry> TestSequence => _seq;
    public void TestAddClip(string name) => InsertClip(_seqSel + 1, new SeqEntry(name, PathOf(name)));

    public void TestStage(Offscreen off, string path, Action pump)
    {
        Stage.RenderTest(off, path, pump);
        StageTest.Source = new Avalonia.Media.Imaging.Bitmap(path);
        StageTest.IsVisible = true;
    }
}
