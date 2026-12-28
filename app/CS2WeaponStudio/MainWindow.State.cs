using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Ui;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>A sticker of an ItemState. Slot: the tile's number, or for an extra one the game's index of the slot it starts on.</summary>
public sealed record StickerState(int Slot, int Id, double Wear, double X, double Y, double Turn, bool Extra);

/// <summary>The item being set up, as plain numbers: a step of Undo, and what the next start opens again.</summary>
public sealed record ItemState
{
    public bool Viewmodel { get; init; }
    public bool Agents { get; init; }               // the Agents tab
    public int Def { get; init; }                   // 0: none
    public int Paint { get; init; }
    public double Wear { get; init; }
    public bool KeepRange { get; init; } = true;
    public int Seed { get; init; }
    public int Age { get; init; }                   // a chicken: 0 grown up, 1 young
    public int Hat { get; init; }                   // and what it wears, 0: nothing
    public bool StatTrak { get; init; }
    public int Kills { get; init; }
    public bool Tagged { get; init; }
    public string Tag { get; init; } = "";
    public int BombCode { get; init; }              // digits on the bomb's display
    public int Wires { get; init; }                 // the colours of the multimeter's wires, as an item
    public int AgentWires { get; init; }            // and in an agent's hand (0: like the game)
    public string[] TrophyText { get; init; } = []; // what a trophy prints instead of its own text
    public int Model { get; init; }
    public bool Armature { get; init; }
    public int BakeSize { get; init; } = 1;
    public bool PerfectWorld { get; init; }
    public double Wet { get; init; }
    public double Frost { get; init; }
    public List<StickerState> Stickers { get; init; } = new();
    public int ExtraSlot { get; init; } = -1;
    public int Charm { get; init; }                 // 0: none
    public int CharmPattern { get; init; }
    public int CharmAnswer { get; init; }
    public double CharmX { get; init; }
    public double CharmY { get; init; }
    public double CharmZ { get; init; }
    public int Slab { get; init; }
    public string Agent { get; init; } = "";
    public int[] Patches { get; init; } = [];       // by place, 0: none
    public bool AgentPerfectWorld { get; init; }
    public int AgentKit { get; init; }                  // the defuse kit: while defusing, always, never
    public int GloveDef { get; init; }              // 0: the agent's own
    public int GlovePaint { get; init; }
    public double GloveWear { get; init; }
    public bool GloveKeepRange { get; init; } = true;
    public int GloveSeed { get; init; }
    public int GloveBakeSize { get; init; } = 1;
    public bool GlovePerfectWorld { get; init; }
    public List<SeqEntry> Clips { get; init; } = new();
}

/// <summary>Undo and Redo, the item that the next start opens again, the window's place, and inspect links made from the item.</summary>
public partial class MainWindow
{
    /// <summary>Set by the self-tests: nothing is opened from the last time, and nothing is remembered.</summary>
    public static bool TestRun { get; set; }

    const int MostSteps = 100;
    readonly List<string> _past = new(), _future = new();
    string _present = "";
    readonly DispatcherTimer _noteTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    bool _restoring;
    Skin? _exactFor;                    // the stickers and the charm already fit this item, whose slots are being read

    void InitState()
    {
        _noteTimer.Tick += (_, _) => { _noteTimer.Stop(); NoteStep(); };
        MenuUndo.Click += (_, _) => Undo();
        MenuRedo.Click += (_, _) => Redo();
        MenuCopyLink.Click += async (_, _) => await CopyLink();
        ErrorLog.Happened += text => Status(text, error: true);
        UiScale.Set(TestRun ? _settings.UiScale : Math.Min(_settings.UiScale, UiScale.Largest(Screens.ScreenFromPoint(new PixelPoint(_settings.WindowX + 200, _settings.WindowY + 10)) ?? Screens.Primary, BaseWidth, BaseHeight)));
        View3D.ScreenRate.Wanted = _settings.FrameRate;
        UiScale.Attach(this, free: true);
        UiScale.Changed += Rescaled;
        Closed += (_, _) => UiScale.Changed -= Rescaled;
        PlaceWindow();
    }

    // ------------------------------------------------------------------ the size of everything

    const double BaseWidth = 1180, BaseHeight = 720;            // the smallest window at 100 %

    /// <summary>Pictures a second in the 3D view; 0: as many as the monitor shows.</summary>
    public int FrameRate
    {
        get => _settings.FrameRate;
        set
        {
            if (value == _settings.FrameRate) return;
            _settings.FrameRate = View3D.ScreenRate.Wanted = value;
            QueueSave();
        }
    }

    /// <summary>The monitor's rate as the system tells it now; 0: not known.</summary>
    public double MonitorRate { get { View3D.ScreenRate.Look(TryGetPlatformHandle()?.Handle ?? 0); return View3D.ScreenRate.Monitor; } }

    /// <summary>File > Settings > UI scale, in percent.</summary>
    public int UiPercent
    {
        get => (int)Math.Round(UiScale.Value * 100);
        set
        {
            if (value == UiPercent) return;
            _settings.UiScale = value;
            UiScale.Set(value);
            QueueSave();
        }
    }

    public int LargestUi => UiScale.Largest(Screens.ScreenFromWindow(this) ?? Screens.Primary, BaseWidth, BaseHeight);

    void Rescaled()
    {
        BuildTiles();               // their pictures, and the one of the item, in the new sharpness
        DrawPicture();
        LiveLog.Note("window", $"UI scale {UiPercent} %");
    }

    /// <summary>Something about the item changed. A drag is one step: it counts once the changes come to rest.</summary>
    void Changed()
    {
        if (_restoring || _catalog == null) return;
        _noteTimer.Stop();
        _noteTimer.Start();
    }

    void NoteStep()
    {
        if (_pendingLink != null) { _noteTimer.Start(); return; }       // its stickers are on their way
        var state = State();
        var now = JsonSerializer.Serialize(state, StateJson.Default.ItemState);
        if (now == _present) return;
        if (_present.Length > 0) _past.Add(_present);
        if (_past.Count > MostSteps) _past.RemoveAt(0);
        _future.Clear();
        _present = now;
        Remember(state);
    }

    /// <summary>The slots or the clips of another weapon were read: what follows from them belongs to the step before.</summary>
    void Absorb()
    {
        _noteTimer.Stop();
        var state = State();
        _present = JsonSerializer.Serialize(state, StateJson.Default.ItemState);
        Remember(state);
    }

    void Remember(ItemState state)
    {
        MenuUndo.IsEnabled = _past.Count > 0;
        MenuRedo.IsEnabled = _future.Count > 0;
        _settings.Last = state;
        QueueSave();
    }

    public void Undo() => Step(_past, _future);
    public void Redo() => Step(_future, _past);

    void Step(List<string> from, List<string> to)
    {
        NumberField.Finish();
        if (_noteTimer.IsEnabled) { _noteTimer.Stop(); NoteStep(); }        // the change of a moment ago is a step too
        if (from.Count == 0) return;
        var was = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(_present);
        _present = was;
        var state = JsonSerializer.Deserialize(was, StateJson.Default.ItemState)!;
        Restore(state);
        Remember(state);
    }

    ItemState State()
    {
        var s = _selected?.Skin;
        var stickers = _stickers.OrderBy(x => x.Key).Select(x => Saved(x.Key, x.Value, false)).Concat(_extraStickers.Select(x => Saved(x.Slot, x.Pick, true))).ToList();
        static StickerState Saved(int slot, StickerPick p, bool extra) => new(slot, ((Sticker)p.Card.Payload).Id, p.Wear, p.OffsetX, p.OffsetY, p.Rotation, extra);
        return new ItemState
        {
            Viewmodel = _vm, Agents = _ag, Patches = _patches.Any(p => p != null) ? _patches.Select(p => (p?.Payload as Patch)?.Id ?? 0).ToArray() : [], AgentPerfectWorld = AgentPw.IsChecked == true, AgentKit = Math.Max(0, AgentKit.SelectedIndex), AgentWires = Math.Max(0, AgentWires.SelectedIndex), Wires = s?.WeaponKey == "multimeter" ? Math.Max(0, WireBox.SelectedIndex) : 0, Def = s?.DefIndex ?? 0, Paint = s?.PaintIndex ?? 0, Wear = Math.Round(WearSlider.Value, 9), KeepRange = WearLock.IsChecked == true, Seed = (int)SeedBox.Value,
            StatTrak = StatTrakBox.IsChecked == true, Kills = (int)KillsBox.Value, Tagged = NameTagBox.IsChecked == true, Tag = NameTagText.Text ?? "", BombCode = s?.WeaponKey == "c4" ? Math.Max(0, BombBox.SelectedIndex) : 0, Model = ModelBox.SelectedIndex,
            TrophyText = TrophyWords, Armature = ArmatureBox.IsChecked == true, BakeSize = GloveResBox.SelectedIndex, PerfectWorld = ItemPw, Wet = Math.Round(WetSlider.Value, 3), Frost = Math.Round(FrostSlider.Value, 3),
            Stickers = stickers, ExtraSlot = _extraSlot,
            Charm = (_charm?.Payload as Charm)?.Id ?? 0, CharmPattern = _charmPattern, CharmAnswer = _charm?.Payload is Charm { Answers: true } ? Stage.Answer : 0, CharmX = _charmPlacement?.OffsetX ?? 0, CharmY = _charmPlacement?.OffsetY ?? 0, CharmZ = _charmPlacement?.OffsetZ ?? 0,
            Slab = (_slabSticker?.Payload as Sticker)?.Id ?? 0,
            Agent = (_agent?.Payload as Agent)?.Id ?? "",
            GloveDef = _glove?.Skin?.DefIndex ?? 0, GlovePaint = _glove?.Skin?.PaintIndex ?? 0, GloveWear = _glove == null ? 0 : _gloveWear, GloveKeepRange = _glove == null || GloveLock.IsChecked == true,
            GloveSeed = _glove == null ? 0 : _gloveSeed, GloveBakeSize = GloveBakeBox.SelectedIndex, GlovePerfectWorld = _glove != null && GlovePwRow.IsVisible && GlovePwBox.IsChecked == true,
            Clips = (_vm || PetAlone ? _seq : _seqOf[0]).ToList(), Age = AgeRow.IsVisible ? Math.Max(0, AgeBox.SelectedIndex) : 0, Hat = PetHat,
        };
    }

    void Restore(ItemState x)
    {
        _restoring = true;
        try
        {
            SetWorkspace(x.Agents ? 2 : x.Viewmodel ? 1 : 0);
            for (int i = 0; i < _patches.Length; i++) _patches[i] = i < x.Patches.Length ? _patchBy.GetValueOrDefault(x.Patches[i]) : null;
            AgentPw.IsChecked = x.AgentPerfectWorld;
            AgentKit.SelectedIndex = Math.Clamp(x.AgentKit, 0, 2);
            AgentWires.SelectedIndex = Math.Clamp(x.AgentWires, 0, 3);
            _agent = x.Agent.Length > 0 ? _cards[BrowseMode.Agents].FirstOrDefault(c => ((Agent)c.Payload).Id == x.Agent) : null;
            if (x.GloveDef != 0 && _skinBy.GetValueOrDefault((x.GloveDef, x.GlovePaint)) is { } glove)
            {
                SetGlove(glove, x.GloveWear, x.GloveSeed, x.GloveKeepRange);
                GlovePwBox.IsChecked = x.GlovePerfectWorld;
            }
            else { _glove = null; if (_editGloves) _editGloves = false; }
            GloveBakeBox.SelectedIndex = x.GloveBakeSize;
            _seq = x.Clips.Select(e => e with { }).ToList();
            _seqSel = Math.Clamp(_seqSel, 0, Math.Max(0, _seq.Count - 1));
            if (!_vm && _skinBy.GetValueOrDefault((x.Def, x.Paint))?.Skin is not { IsPet: true }) (_seqOf[0], _seq) = (_seq, _seqOf[2]);
            _ = RefreshPatchPlaces();

            var card = x.Def == 0 ? null : _skinBy.GetValueOrDefault((x.Def, x.Paint));
            // Undo and Redo on the backing of a loose sticker keep what the gun before it had
            if (card?.Skin?.IsBacking != true) _aside = null;
            else if (_selected?.Skin?.IsBacking != true) _aside = (_slotKey, new(_stickers), new(_extraStickers));
            if (card == null) { if (_selected != null) CloseItem(); }
            else
            {
                bool other = card != _selected;
                if (other || _editGloves) { _exactFor = card.Skin; Select(card); }
                WearLock.IsChecked = x.KeepRange;
                WearSlider.Value = x.Wear;
                SeedBox.Value = x.Seed;
                if (card.Skin!.IsPet)
                {
                    AgeBox.SelectedIndex = Math.Clamp(x.Age, 0, 1);
                    if (Pets.Wears(card.Skin.WeaponKey)) HatBox.SelectedIndex = Math.Clamp(x.Hat, 0, Pets.Hats.Length);
                }
                StatTrakBox.IsChecked = x.StatTrak;
                KillsBox.Value = x.Kills;
                NameTagBox.IsChecked = x.Tagged;
                NameTagText.Text = x.Tag;
                BombBox.SelectedIndex = Math.Clamp(x.BombCode, 0, 7);
                WireBox.SelectedIndex = Math.Clamp(x.Wires, 0, 2);
                SetTrophyText(x.TrophyText);
                ArmatureBox.IsChecked = x.Armature;
                GloveResBox.SelectedIndex = x.BakeSize;
                if (x.Model != ModelBox.SelectedIndex) { _exactFor = card.Skin; ModelBox.SelectedIndex = x.Model; }
            }
            WetSlider.Value = x.Wet;
            FrostSlider.Value = x.Frost;
            _stickers.Clear();
            _extraStickers.Clear();
            foreach (var s in x.Stickers)
                if (_stickerBy.GetValueOrDefault(s.Id) is { } c)
                {
                    var pick = new StickerPick(c, s.Wear, s.X, s.Y, s.Turn);
                    if (s.Extra) _extraStickers.Add(new ExtraPick(s.Slot, pick)); else _stickers[s.Slot] = pick;
                }
            _extraSlot = x.ExtraSlot;
            _charm = x.Charm == 0 ? null : _charmById.GetValueOrDefault(x.Charm);
            _slabSticker = x.Slab == 0 ? null : _stickerBy.GetValueOrDefault(x.Slab);
            _charmPattern = x.CharmPattern;
            Stage.Answer = x.CharmAnswer;
            _charmPlacement = x.CharmX == 0 && x.CharmY == 0 && x.CharmZ == 0 ? null : new CharmRequest(x.Charm, x.CharmPattern, x.CharmX, x.CharmY, x.CharmZ);
            if (card != null) _placedOn = card.Skin!.WeaponKey;
            // nothing on it has a Perfect World version: the box is out of sight and waits as the switch above says
            ShowPwRow();
            PwBox.IsChecked = PwRow.IsVisible || _pwLooks.Count > 0 ? x.PerfectWorld : PwToggle.IsChecked == true;
        }
        finally { _restoring = false; }
        ApplyCompact();
        BuildTiles();
        ShowPlace();
        if (Plays && _clipKey.Length > 0 && _seq.Count > 0) SeqChanged();
    }

    /// <summary>Opens what was open the last time.</summary>
    void OpenLast()
    {
        if (!TestRun && _settings.OpenLast && _settings.Last is { } last && (last.Def != 0 || last.Viewmodel))
            try { Restore(last); }
            catch (Exception e) when (e is not OutOfMemoryException) { Console.Error.WriteLine("last item: " + e.Message); }
        // Undo starts here
        _present = JsonSerializer.Serialize(State(), StateJson.Default.ItemState);
        (MenuUndo.IsEnabled, MenuRedo.IsEnabled) = (false, false);
    }

    // ------------------------------------------------------------------ the window's place

    /// <summary>Linux: the window is X11's (also on a Wayland desktop, which can show those too).</summary>
    bool OnX11 => TryGetPlatformHandle()?.HandleDescriptor == "XID";

    void PlaceWindow()
    {
        if (TestRun) return;
        if (_settings.WindowWidth >= MinWidth && _settings.WindowHeight >= MinHeight)
        {
            (Width, Height) = (_settings.WindowWidth, _settings.WindowHeight);
            var at = new PixelPoint(_settings.WindowX, _settings.WindowY);
            // only where a screen is: the second one may be unplugged
            if (Screens.All.Any(s => s.WorkingArea.Contains(at + new PixelPoint(200, 10))))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = at;
            }
        }
        if (_settings.WindowMaximized) WindowState = WindowState.Maximized;
        Closing += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
            {
                (_settings.WindowWidth, _settings.WindowHeight) = (Math.Round(ClientSize.Width), Math.Round(ClientSize.Height));
                // Wayland doesn't tell a program where its window is
                if (!OperatingSystem.IsLinux() || OnX11) (_settings.WindowX, _settings.WindowY) = (Position.X, Position.Y);
            }
            _settings.WindowMaximized = WindowState == WindowState.Maximized;
            if (_noteTimer.IsEnabled) NoteStep();
            _saveTimer.Stop();
            _settings.Save();
        };
    }

    // ------------------------------------------------------------------ inspect links

    /// <summary>The item as an inspect link, or null if there is none.</summary>
    public string? MakeLink()
    {
        if (_selected?.Skin is not { } s) return null;
        var r = BuildRequest();
        var stickers = r.Stickers.Select(x => new LinkSticker(x.Slot, x.StickerId, x.Wear, x.Rotation, x.OffsetX, x.OffsetY, 0, 0, 0)).ToList();
        var charms = r.Charm is { } c ? new List<LinkSticker> { new(0, c.Id, 0, 0, c.OffsetX, c.OffsetY, c.OffsetZ, c.Pattern, c.WrappedSticker) } : new();
        int rarity = s.Rarity == "unusual" ? 6 : Math.Max(1, Array.IndexOf(Catalog.RaritySteps, s.Rarity));
        return InspectLink.Encode(new LinkItem(s.DefIndex % Catalog.SecondLook, s.PaintIndex, r.Wear, r.Seed, r.StatTrak, r.Kills, r.NameTag, stickers, charms), rarity,
            s.IsKnife || s.IsGloves ? 3 : r.StatTrak ? 9 : 4);
    }

    async Task CopyLink()
    {
        NumberField.Finish();
        if (MakeLink() is not { } link || Clipboard is not { } clip) { Status("Pick an item first", error: true); return; }
        try
        {
            await clip.SetTextAsync(link);
            Status($"Inspect link of {_selected!.Skin!.FullName} copied" + (_vm ? " (the weapon only: a link has no gloves, agent or clips)" : ""));
        }
        catch (Exception e) { Status("The link could not be copied: " + e.Message, error: true); }
    }

    // ------------------------------------------------------------------ typing anywhere searches

    /// <summary>Letters typed while the list is open go into the search box.</summary>
    void OnTypedAnywhere(object? sender, TextInputEventArgs e)
    {
        if (e.Handled || StageShown || Loading.IsVisible || string.IsNullOrWhiteSpace(e.Text) || char.IsControl(e.Text[0]) || FocusManager?.GetFocusedElement() is TextBox) return;
        SearchBox.Focus();
        SearchBox.Text = e.Text;
        SearchBox.CaretIndex = e.Text.Length;
        e.Handled = true;
    }

    /// <summary>In the search box: Enter takes the first card, the arrow down goes into the list.</summary>
    void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down) || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        if (_searchTimer.IsEnabled) { _searchTimer.Stop(); ApplyFilter(); }
        if (_shown.Count == 0) return;
        if (e.Key == Key.Down) CardList.Enter();
        else Pick(_shown[0]);
    }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(ItemState))]
internal partial class StateJson : JsonSerializerContext { }
