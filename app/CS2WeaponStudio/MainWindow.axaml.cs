using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Ui;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>What the card grid shows: skins, or stickers / charms while a tile of the item is being filled;
/// in Viewmodel mode also agents and gloves, opened from their tiles.</summary>
public enum BrowseMode { Skins, Stickers, Charms, Agents, Gloves, Patches }

/// <summary>A sticker in a tile; offsets and rotation are a custom placement from an inspect link.</summary>
public sealed record StickerPick(Card Card, double Wear, double OffsetX = 0, double OffsetY = 0, double Rotation = 0);

/// <summary>A link sticker without a tile of its own: in a slot the model retired (the game keeps it at the old place)
/// or sharing a slot with another sticker through a custom placement. Slot is the game's slot index.</summary>
public sealed record ExtraPick(int Slot, StickerPick Pick);

/// <summary>What the settings dialog shows.</summary>
public sealed record SettingsView(string Cs2Path, string Cs2State, int Port, string LinkState);

public partial class MainWindow : Window
{
    static readonly (string Name, double Wear)[] WearPresets = [("FN", 0.03), ("MW", 0.10), ("FT", 0.25), ("WW", 0.41), ("BS", 0.70)];
    static readonly IBrush Grey = new SolidColorBrush(Color.Parse("#555555"));
    static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#7c7c7c"));
    static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#b2b2b2"));
    static readonly IBrush Bright = new SolidColorBrush(Color.Parse("#f0f0f0"));
    const string Recent = "\u0001recent";          // the sidebar's Recent entry (never a real collection name)
    const string ProjectUrl = "https://github.com/lollpdesu/cs2-weapon-studio-blender";

    readonly Settings _settings = Settings.Load();
    readonly BlenderLink _link = new();
    readonly DispatcherTimer _linkTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly TaskCompletionSource _ready = new();
    GameFiles? _game;
    Catalog? _catalog;
    readonly Dictionary<BrowseMode, List<Card>> _cards = new()
    {
        [BrowseMode.Skins] = new(), [BrowseMode.Stickers] = new(), [BrowseMode.Charms] = new(), [BrowseMode.Agents] = new(), [BrowseMode.Gloves] = new(), [BrowseMode.Patches] = new(),
    };
    readonly Dictionary<(BrowseMode Mode, string Group, string Sub), int> _counts = new();        // Sub "*": the whole group
    readonly Dictionary<(int Def, int Paint), Card> _skinBy = new();
    readonly Dictionary<int, Card> _stickerBy = new();
    List<Card> _shown = new();
    BrowseMode _mode = BrowseMode.Skins;

    /// <summary>Where one was in a list: each kind of item keeps its place while another one is picked.</summary>
    sealed class Browsing
    {
        public string Category = "All";     // skins: category; stickers: collection; charms: collection; agents: side; Recent
        public string Weapon = "";          // skins: one weapon key; stickers: a finish type; gloves: a glove type
        public string Rarity = "", Query = "";
        public int Sort;
        public double Top, SideTop;         // how far the list and the sidebar were scrolled
    }
    readonly Dictionary<BrowseMode, Browsing> _places = new()
    {
        [BrowseMode.Skins] = new(), [BrowseMode.Stickers] = new() { Sort = 2 }, [BrowseMode.Charms] = new() { Sort = 2 }, [BrowseMode.Agents] = new(), [BrowseMode.Gloves] = new(), [BrowseMode.Patches] = new(),
    };
    Browsing Here => _places[_mode];
    List<string> _rarityKeys = new();
    bool _fillingRarities, _fillingSort;
    bool _linked, _sending, _checking, _compact;
    string _linkState = "";
    SettingsWindow? _settingsWindow;

    // the item being set up
    Card? _selected;
    List<StickerSlot> _slots = new();
    readonly Dictionary<int, StickerPick> _stickers = new();                // by slot number
    readonly List<ExtraPick> _extraStickers = new();                         // link stickers in retired or shared slots
    LinkItem? _pendingLink;                                                  // link stickers waiting for the slots
    CharmRequest? _charmPlacement;                                           // a link charm's offsets and slab sticker
    readonly Dictionary<int, Card> _charmById = new();
    IconLoader? _icons;
    int _activeSlot;                                                          // 0: none, -1: the charm, -100 - i: extra i
    const int ExtraBase = -100;
    string _placedOn = "";                                                    // the gun _charmPlacement was chosen on
    const int GameStickerLimit = 5;                                           // max_stickers in the game's own menus
    int _extraSlot = -1;                                                      // the game's index of the slot the extra sticker starts on
    Card? _charm;
    Card? _slabSticker;                                                       // the sticker inside a sticker slab
    const int SlabSlot = -2;                                                  // _activeSlot while picking it
    int _charmPattern;
    string _slotKey = "";
    int _slotsAsked;
    bool _linkNoteShown;

    // Viewmodel mode: the weapon in the editor, held by an agent wearing gloves
    bool _vm;
    Card? _agent;                                                             // null: the default CT
    Card? _glove;                                                             // null: the agent's own gloves
    double _gloveWear = 0.15;
    int _gloveSeed;
    string _clipKey = "";
    bool _editGloves;                                                         // the editor shows the gloves (their tile was clicked)

    public Task Ready => _ready.Task;
    public IReadOnlyList<Card> Shown => _shown;

    public MainWindow()
    {
        InitializeComponent();
        // a test never talks to the Blender that is in use
        _link.Port = TestRun && _settings.BlenderPort == BlenderLink.DefaultPort ? BlenderLink.TestPort : _settings.BlenderPort;
        VersionText.Text = BlenderLink.ProgramVersion;
        LoadMark();

        // menus
        MenuChoose.Click += async (_, _) => await PickCs2Folder();
        MenuDetect.Click += async (_, _) => await DetectCs2();
        MenuSettings.Click += (_, _) => OpenSettings();
        MenuExit.Click += (_, _) => Close();
        MenuFind.Click += (_, _) => FocusSearch();
        MenuPaste.Click += async (_, _) => await PasteLink();
        MenuSend.Click += async (_, _) => await Send();
        MenuClose.Click += (_, _) => CloseItem();
        MenuItems.Click += (_, _) => SetViewmodel(false);
        MenuViewmodel.Click += (_, _) => SetViewmodel(true);
        MenuAgents.Click += (_, _) => SetWorkspace(2);
        MenuFold.Click += (_, _) => SetCompact(MenuFold.IsChecked);
        MenuPw.Click += (_, _) => PwToggle.IsChecked = MenuPw.IsChecked;
        MenuProject.Click += async (_, _) => await OpenProjectPage();
        MenuAbout.Click += (_, _) => OpenSettings();
        MenuLicenses.Click += async (_, _) => await ShowLicenses();

        // workspace tabs and the toolbar
        ModeSwitch.SelectionChanged += (_, _) => SetWorkspace(ModeSwitch.SelectedIndex);
        PwToggle.IsCheckedChanged += (_, _) => { MenuPw.IsChecked = PwToggle.IsChecked == true; SetPerfectWorld(PwToggle.IsChecked == true); };
        SearchBox.TextChanged += (_, _) => OnSearchChanged();
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ApplyFilter(); };

        // grid
        CardList.Picked += Pick;
        Sidebar.Picture = (path, w, h) => _icons?.Single(path, PwToggle.IsChecked == true, w, h) ?? Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null);
        MainColumn.SizeChanged += (_, e) => TopScroll.MaxHeight = Math.Max(160, e.NewSize.Height - 240);
        SortBox.SelectionChanged += (_, _) => { if (_fillingSort) return; Here.Sort = SortBox.SelectedIndex; ApplyFilter(); };
        RarityBox.SelectionChanged += (_, _) =>
        {
            if (_fillingRarities) return;
            var i = RarityBox.SelectedIndex;
            Here.Rarity = i > 0 && i - 1 < _rarityKeys.Count ? _rarityKeys[i - 1] : "";
            ApplyFilter();
        };
        EmptyAll.Click += (_, _) => SetFilter("All", "");
        EmptyClear.Click += (_, _) => { Here.Rarity = ""; FillRarityBox(); SearchBox.Text = ""; ApplyFilter(); };
        BackButton.Click += (_, _) => { GoHome(); BuildTiles(); };

        // the search box and the title share what the two lists leave free
        BrowseHead.SizeChanged += (_, e) =>
        {
            double free = e.NewSize.Width - 375;
            SearchBox.Width = Math.Clamp(free - 230, 140, 280);
            BrowseTitle.MaxWidth = Math.Max(60, free - SearchBox.Width - 95);
        };

        // editor
        WearSlider.ValueChanged += (_, _) => UpdateWearText();
        AddPresets(WearPresetRow, SetWear);
        AddPresets(GlovePresetRow, w => GloveWearField.Value = GloveLock.IsChecked == true && _glove?.Skin is { } g ? Math.Clamp(w, g.WearMin, g.WearMax) : w);
        foreach (var x in new[] { GloveResBox, GloveBakeBox }) x.SelectionChanged += (_, _) => Changed();
        ArmatureBox.IsCheckedChanged += (_, _) => Changed();
        GloveWearField.ValueChanged += (_, _) => { _gloveWear = Math.Round(GloveWearField.Value, 9); UpdateGloveWear(); ShowGloveWear(); };
        GloveLock.IsCheckedChanged += (_, _) => { GloveWearField.Locked = GloveLock.IsChecked == true && _glove != null; UpdateGloveWear(); };
        GloveSeedBox.ValueChanged += (_, _) => { _gloveSeed = (int)GloveSeedBox.Value; RefreshSummary(); SyncStage(); };
        GloveDice.Click += (_, _) => GloveSeedBox.Value = Random.Shared.Next(0, 1001);
        GlovePwBox.IsCheckedChanged += (_, _) => { if (_editGloves) ShowTarget(); if (_catalog != null) BuildTiles(); Changed(); };
        ChangeGloves.Click += (_, _) => { SetMode(BrowseMode.Gloves); BuildTiles(); };
        WearLock.IsCheckedChanged += (_, _) => { WearSlider.Locked = WearLock.IsChecked == true && _selected != null; UpdateWearText(); };
        DiceButton.Click += (_, _) => SeedBox.Value = Random.Shared.Next(0, 1001);
        SeedBox.ValueChanged += (_, _) => { RefreshSummary(); SyncStage(); };
        StatTrakBox.IsCheckedChanged += (_, _) => RefreshSummary();
        NameTagBox.IsCheckedChanged += (_, _) => RefreshSummary();
        NameTagText.TextChanged += (_, _) => RefreshSummary();
        ModelBox.SelectionChanged += async (_, _) => await RefreshSlots();
        BombBox.SelectionChanged += (_, _) => { RefreshSummary(); ShowAddOns(); };
        WireBox.SelectionChanged += (_, _) => { RefreshSummary(); SyncStage(); };
        PwBox.IsCheckedChanged += (_, _) => { if (_selected != null && !_editGloves) ShowPicture(_selected, ItemPw); ListPictures(); if (_catalog != null) BuildTiles(); Changed(); };
        SendButton.Click += async (_, _) => await Send();
        CollapseButton.Click += (_, _) =>
        {
            // beside the 3D view the triangle shows and hides the properties; the tiles stay
            if (StageShown && _vm && !_compact) { _props3D = !_props3D; ApplyCompact(); }
            else SetCompact(!_compact);
        };
        CloseButton.Click += (_, _) =>
        {
            if (_editGloves) { _glove = null; ShowWeaponEditor(); BuildTiles(); }
            else CloseItem();
        };

        // viewmodel view
        FovSlider.Value = _settings.ViewFov;
        SoundToggle.IsChecked = Stage.SoundOn = _settings.SoundOn;
        SoundVolume.Value = _settings.SoundVolume;
        EffectsToggle.IsChecked = Stage.EffectsOn = _settings.EffectsOn;
        Stage.SoundVolume = (float)_settings.SoundVolume / 100;
        XSlider.Value = _settings.ViewX;
        YSlider.Value = _settings.ViewY;
        ZSlider.Value = _settings.ViewZ;
        HandSwitch.SelectedIndex = _settings.ViewLeft ? 1 : 0;
        CameraSwitch.IsChecked = _settings.ViewCamera;
        BodySwitch.IsChecked = _settings.ViewBody;
        FpsBox.SelectedIndex = Math.Max(0, Array.IndexOf(FpsChoices, _settings.ViewFps));
        VmEdit.IsChecked = _settings.ViewOpen;
        VmDetails.IsVisible = _settings.ViewOpen;
        VmEditIcon.Data = _settings.ViewOpen ? Icons.TriDown : Icons.TriRight;
        foreach (var f in new[] { FovSlider, XSlider, YSlider, ZSlider }) f.ValueChanged += (_, _) => OnViewChanged();
        HandSwitch.SelectionChanged += (_, _) => OnViewChanged();
        CameraSwitch.IsCheckedChanged += (_, _) => OnViewChanged();
        BodySwitch.IsCheckedChanged += (_, _) => OnViewChanged();
        FpsBox.SelectionChanged += (_, _) => { OnViewChanged(); if (_seq.Count > 0) SeqChanged(); };        // cuts count in frames
        VmEdit.IsCheckedChanged += (_, _) =>
        {
            VmDetails.IsVisible = VmEdit.IsChecked == true && _mode == BrowseMode.Skins;
            VmEditIcon.Data = VmEdit.IsChecked == true ? Icons.TriDown : Icons.TriRight;
            _settings.ViewOpen = VmEdit.IsChecked == true;
            QueueSave();
        };
        ConsoleBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyConsole(ConsoleBox.Text ?? ""); e.Handled = true; } };
        ViewReset.Click += (_, _) =>
        {
            FovSlider.Value = 68; XSlider.Value = 2.5; YSlider.Value = 0; ZSlider.Value = -1.5; HandSwitch.SelectedIndex = 0;
        };
        OnViewChanged();

        InitStage();
        InitState();
        InitInventory();
        InitUpdates();
        InitTextures();
        InitLog();
        _tileTimer.Tick += (_, _) => { _tileTimer.Stop(); var c = _tileClick; _tileClick = null; c?.Invoke(); };
        ChooseCs2.Click += async (_, _) => await PickCs2Folder();
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); if (!TestRun) _settings.Save(later: true); };
        _linkTimer.Tick += async (_, _) => { await RefreshLink(); await WatchGame(); };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) => NumberField.ClickedOn(e.Source as Visual), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextInputEvent, OnTypedAnywhere, RoutingStrategies.Bubble);
        SearchBox.AddHandler(KeyDownEvent, OnSearchKey, RoutingStrategies.Tunnel);
        Opened += async (_, _) => { _linkTimer.Start(); await RefreshLink(); };
        _ = LoadGame(_settings.Cs2Path);
    }

    static void AddPresets(StackPanel row, Action<double> set)
    {
        for (int i = 0; i < WearPresets.Length; i++)
        {
            var (name, wear) = WearPresets[i];
            var b = new Button { Content = name, Classes = { "preset" } };
            if (i == 0) b.Classes.Add("first");
            if (i == WearPresets.Length - 1) b.Classes.Add("last");
            ToolTip.SetTip(b, WearBar.ExteriorName(wear));
            b.Click += (_, _) => set(wear);
            row.Children.Add(b);
        }
    }

    static void MarkPresets(StackPanel row, double wear, Skin? skin, bool locked)
    {
        var current = WearBar.ExteriorOf(wear);
        foreach (var b in row.Children.OfType<Button>())
        {
            var name = (string)b.Content!;
            var ext = WearBar.Exteriors.First(x => x.Name == name);
            b.Classes.Set("on", name == current);
            // an exterior the skin can't have is greyed out while the range is kept
            b.IsEnabled = skin == null || !locked || ext.To > skin.WearMin && ext.From <= skin.WearMax;
        }
    }

    static string F2(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    static string N(double v, string fmt = "0.#") => v.ToString(fmt, CultureInfo.InvariantCulture);
    void QueueSave() { _saveTimer.Stop(); _saveTimer.Start(); }

    void LoadMark()
    {
        try
        {
            Stream Open(string name) => Avalonia.Platform.AssetLoader.Open(new Uri("avares://CS2WeaponStudio/Assets/" + name));
            using var mark = Open("mark.png");
            AppMark.Source = new Avalonia.Media.Imaging.Bitmap(mark);
            // Windows picks the drawing made for its size out of the .ico
            using var icon = Open(OperatingSystem.IsWindows() ? "app.ico" : "app.png");
            Icon = new WindowIcon(icon);
        }
        catch (Exception) { }
    }

    /// <summary>A message in the status bar (errors in white until the next message).</summary>
    public void Status(string text, bool error = false)
    {
        StatusText.Text = text;
        StatusText.Foreground = error ? Bright : Muted;
        if (error) LiveLog.Problem("message", text); else LiveLog.Note("message", text);
    }

    // ------------------------------------------------------------------ game files

    async Task LoadGame(string root)
    {
        if (!Cs2Locator.IsValid(root)) root = await Task.Run(Cs2Locator.Find);
        LiveLog.Note("game", Cs2Locator.IsValid(root) ? "Counter-Strike 2 in " + root : "Counter-Strike 2 was not found");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!Cs2Locator.IsValid(root))
        {
            Loading.IsVisible = true;
            LoadingPanel.Opacity = 1;
            LoadingText.Text = "Counter-Strike 2 was not found";
            LoadingBar.IsVisible = false;
            ChooseCs2.IsVisible = true;
            return;
        }
        Loading.IsVisible = true;
        LoadingText.Text = "Reading the game files";
        // it takes a fraction of a second: no flicker of a bar that is gone again at once
        LoadingPanel.Opacity = 0;
        DispatcherTimer.RunOnce(() => LoadingPanel.Opacity = 1, TimeSpan.FromMilliseconds(400));
        LoadingBar.IsVisible = true;
        ChooseCs2.IsVisible = false;
        try
        {
            var (game, catalog) = await (Preload.Take(root) ?? Task.Run(() => Preload.Read(root)));
            LiveLog.Note("game", $"The files were read in {clock.ElapsedMilliseconds} ms, Perfect World files: {(game.HasPerfectWorld ? "yes" : "no")}");
            Use(game, catalog);
            _settings.Cs2Path = root;
            if (!TestRun) _settings.Save();
            Status($"{Contents(catalog)} read from {Cs2Locator.Display(root)}");
            bool first = !_ready.Task.IsCompleted;
            if (first) OpenLast();
            _ready.TrySetResult();
        }
        catch (Exception e)
        {
            LiveLog.Problem("game", e.ToString());
            LoadingPanel.Opacity = 1;
            LoadingText.Text = "Could not read the game files: " + e.Message;
            LoadingBar.IsVisible = false;
            ChooseCs2.IsVisible = true;
        }
    }

    static string Contents(Catalog c) => $"{c.Skins.Count:N0} items, {c.Stickers.Count:N0} stickers, {c.Charms.Count:N0} charms and {c.Agents.Count:N0} agents";

    /// <summary>The window shows these game files: at the start, for another folder, and after an update. The item that is open stays.</summary>
    void Use(GameFiles game, Catalog catalog)
    {
        var open = _catalog == null ? null : State();
        var old = _game;
        _game = game;
        _catalog = catalog;
        Stage.Open(game, catalog);
        old?.Dispose();
        _clipFinder = new ClipFinder(game);
        _worldFinder = new WorldClips(game, catalog, _clipFinder);
        if (Stage.Loader is { } sl) sl.World = _worldFinder;
        AgentPw.IsVisible = game.HasPerfectWorld;
        _clipKey = _slotKey = "";
        _icons = new IconLoader(game) { PerfectWorld = PwToggle.IsChecked == true };
        CardList.Icons = _icons;
        Sidebar.ForgetPictures();
        PwToggle.IsVisible = game.HasPerfectWorld;
        MenuPw.IsVisible = game.HasPerfectWorld;
        MakeCards(catalog);
        Loading.IsVisible = false;
        BuildSidebar();
        FillRarityBox();
        SyncSortBox();
        ApplyFilter();
        if (open != null) Restore(open);
        InventoryItems.ForgetPictures();
        if (_inventory != null) MakeInventoryRows();
        else _ = OpenInventory();
    }

    string _newStamp = "";
    bool _rereading;

    /// <summary>Steam updated the game while the program runs: once the files have come to rest they are read again.</summary>
    async Task WatchGame()
    {
        if (_game is not { } game || _rereading || Loading.IsVisible) return;
        _rereading = true;
        try
        {
            var now = await Task.Run(() => GameFiles.StampOf(game.Root));
            if (now.Length == 0 || now == game.Stamp || game != _game) { _newStamp = ""; return; }
            if (now != _newStamp) { _newStamp = now; return; }          // it may still be at it: look again in a moment
            var (files, catalog) = await Task.Run(() => Preload.Read(game.Root));
            if (game != _game) { files.Dispose(); return; }
            int more = catalog.Skins.Count + catalog.Stickers.Count + catalog.Charms.Count - _catalog!.Skins.Count - _catalog.Stickers.Count - _catalog.Charms.Count;
            Use(files, catalog);
            _newStamp = "";
            Status($"Counter-Strike 2 was updated: {Contents(catalog)}" + (more > 0 ? $", {more:N0} of them new" : ""));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Status("Counter-Strike 2 is being updated, its files can't be read yet: " + e.Message, error: true); }
        finally { _rereading = false; }
    }

    void MakeCards(Catalog catalog)
    {
        var brushes = catalog.RarityColor.ToDictionary(kv => kv.Key, kv => (IBrush)new SolidColorBrush(Color.Parse(kv.Value)).ToImmutable());
        IBrush Brush(string r) => brushes.GetValueOrDefault(r, Grey);
        _cards[BrowseMode.Skins] = catalog.Skins.Select(s => new Card(s, s.IsKept ? s.Top : s.IsPet ? Pets.Grows(s.WeaponKey) ? s.WeaponName.Split(" (")[0] : s.Top : s.IsUtility ? WeaponModels.IsGrenade(s.WeaponKey) ? "Grenade" : s.IsBacking ? "Sticker" : "Equipment" : s.WeaponName, s.IsUtility && !s.IsKept && !Pets.Grows(s.WeaponKey) ? s.WeaponName : s.Name, s.IconPath, s.Category, s.Search + (s.IsVanilla && !s.IsUtility ? " vanilla" : ""), Brush(s.Rarity), s.Shelf.Length > 0 ? s.Shelf : WeaponModels.Shelf(s.WeaponKey)) { Part = s.Part, Set = s.Set.Length > 0 ? "set:" + s.Set : "" }).ToList();
        // the event stands above the name already: "yuurih (Gold, Champion)" instead of "yuurih (Gold, Champion) | Singapore 2026"
        static string Short(Sticker s) => s.Tournament && s.Name.LastIndexOf(" | ", StringComparison.Ordinal) is > 0 and var i ? s.Name[..i] : s.Name;
        _cards[BrowseMode.Stickers] = catalog.Stickers.Select(s => new Card(s, s.Collection, Short(s), s.IconPath, s.Collection, s.Search, Brush(s.Rarity), s.Type)).ToList();
        _cards[BrowseMode.Charms] = catalog.Charms.Select(c => new Card(c, c.Group, c.Name, c.IconPath, c.Group, c.Search, Brush(c.Rarity))).ToList();
        _cards[BrowseMode.Gloves] = _cards[BrowseMode.Skins].Where(c => c.Skin!.IsGloves).ToList();
        _cards[BrowseMode.Agents] = catalog.Agents.Select(a => new Card(a, a.Group, a.Short, a.IconPath, a.Team == "ct" ? "Counter-Terrorists" : "Terrorists",
            a.Search, Brush(a.Rarity))).ToList();
        _cards[BrowseMode.Patches] = catalog.Patches.Select(p => new Card(p, p.Collection, p.Tournament && p.Name.LastIndexOf(" | ", StringComparison.Ordinal) is > 0 and var i ? p.Name[..i] : p.Name, p.IconPath, p.Collection,
            p.Search, Brush(p.Rarity))).ToList();
        _patchBy.Clear();
        foreach (var c in _cards[BrowseMode.Patches]) _patchBy.TryAdd(((Patch)c.Payload).Id, c);
        _skinBy.Clear();
        _stickerBy.Clear();
        _charmById.Clear();
        _counts.Clear();
        _held.Clear();
        _eggs.Clear();
        _sorted.Clear();
        foreach (var c in _cards[BrowseMode.Skins]) _skinBy.TryAdd((c.Skin!.DefIndex, c.Skin.PaintIndex), c);
        foreach (var c in _cards[BrowseMode.Stickers]) _stickerBy.TryAdd(((Sticker)c.Payload).Id, c);
        foreach (var c in _cards[BrowseMode.Charms]) _charmById.TryAdd(((Charm)c.Payload).Id, c);
        foreach (var (twin, listed) in catalog.CharmTwins) if (_charmById.TryGetValue(listed, out var c)) _charmById.TryAdd(twin, c);
        foreach (var (mode, list) in _cards)
            foreach (var c in list)
            {
                foreach (var at in new[] { "*", c.Sub, c.Part, c.Set })
                {
                    if (at.Length == 0) continue;
                    _counts[(mode, c.Group, at)] = _counts.GetValueOrDefault((mode, c.Group, at)) + 1;
                    if (c.Skin is not { IsGloves: false, IsHeld: true }) continue;
                    _held[(c.Group, at)] = _held.GetValueOrDefault((c.Group, at)) + 1;
                    if (Pets.BreedOf(c.Skin.WeaponKey) == "egg") _eggs.Add((c.Group, at));
                }
            }
    }

    /// <summary>What an agent can have in the hands, counted for itself.</summary>
    readonly Dictionary<(string, string), int> _held = new();
    readonly HashSet<(string, string)> _eggs = new();                          // where the egg is counted; nobody holds it in third person
    bool HeldOnly => _vm && _mode == BrowseMode.Skins;
    int Count(string group, string sub = "*") => HeldOnly ? _held.GetValueOrDefault((group, sub)) - (_ag && _eggs.Contains((group, sub)) ? 1 : 0) : _counts.GetValueOrDefault((_mode, group, sub));

    public async Task PickCs2Folder()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Counter-Strike 2 folder" });
        var path = picked.FirstOrDefault()?.TryGetLocalPath();
        if (path == null) return;
        if (!Cs2Locator.IsValid(path)) { Status("That folder has no game/csgo/pak01_dir.vpk: it isn't a Counter-Strike 2 folder", error: true); return; }
        await LoadGame(path);
    }

    public async Task DetectCs2()
    {
        var found = await Task.Run(Cs2Locator.Find);
        if (Cs2Locator.IsValid(found)) await LoadGame(found);
        else Status("Counter-Strike 2 was not found: choose its folder with File > Choose Counter-Strike 2 Folder", error: true);
    }

    // ------------------------------------------------------------------ browser (sidebar + grid)

    /// <summary>Skins is the normal view; stickers and charms (and in Viewmodel mode agents and gloves) open from the item's tiles.</summary>
    public void SetMode(BrowseMode m)
    {
        if (m == _mode)
        {
            if (m == BrowseMode.Skins && _pickWeapon) EndWeaponPick();
            UpdatePickHeader();
            return;
        }
        _pickWeapon = false;
        if (!StageShown) Here.Top = CardList.ScrollTop;
        Here.SideTop = Sidebar.ScrollTop;
        _mode = m;
        ListPictures();
        if (m == Home) { _activeSlot = 0; BuildTiles(); }
        SearchBox.Text = Here.Query;
        SearchBox.PlaceholderText = m switch
        {
            BrowseMode.Skins => "Search, or paste an inspect link",
            BrowseMode.Stickers => "Search stickers, players, teams, events",
            BrowseMode.Agents => "Search agents",
            BrowseMode.Gloves => "Search gloves",
            BrowseMode.Patches => "Search patches, teams",
            _ => "Search charms",
        };
        SidebarTitle.Text = m switch
        {
            BrowseMode.Stickers => "Stickers", BrowseMode.Charms => "Charms", BrowseMode.Agents => "Agents", BrowseMode.Gloves => "Gloves", BrowseMode.Patches => "Patches", _ => "Browse",
        };
        UpdatePickHeader();
        FitSidebar();
        BuildSidebar();
        Sidebar.ScrollTop = Here.SideTop;
        FillRarityBox();
        SyncSortBox();
        var top = Here.Top;
        ApplyFilter();
        ApplyPane();
        if (Editor.IsVisible) ApplyCompact();
        // back to where the list was: once the editor above it has its new height
        if (top > 0) Dispatcher.UIThread.Post(() => { if (_mode == m && !StageShown) CardList.ScrollTop = top; }, DispatcherPriority.Loaded);
    }

    void UpdatePickHeader()
    {
        PickHeader.IsVisible = Picking;
        var item = _selected?.Skin is { } s ? $"For {s.FullName}" : "";
        (PickKind.Text, PickTitle.Text, PickSub.Text) = _mode switch
        {
            BrowseMode.Skins when _ag => ("Agent", "Choose what they hold", "A weapon, a knife, a grenade or the bomb"),
            BrowseMode.Agents when _ag => ("Agent", "Choose the agent", ""),
            BrowseMode.Gloves when _ag => ("Agent", "Choose the gloves", "The agent wears them"),
            BrowseMode.Patches => ("Patch", $"Choose a patch: {PatchName(_activePatch).ToLowerInvariant()}", $"For {AgentName}"),
            BrowseMode.Skins => ("Viewmodel", "Choose what the arms hold", "A weapon, a knife, a grenade or the bomb"),
            BrowseMode.Charms => ("Charm", "Choose a charm or a sticker slab", item),
            BrowseMode.Agents => ("Viewmodel", "Choose the agent", "Their arms, sleeves and skin hold the weapon"),
            BrowseMode.Gloves => ("Viewmodel", "Choose the gloves", "The arms wear them"),
            _ when _activeSlot == SlabSlot => ("Sticker slab", "Choose the sticker inside the slab", item),
            _ when _activeSlot <= ExtraBase && ExtraTitle(ExtraBase - _activeSlot) is { } t => ("Sticker", HasExtraSlot ? "Choose the extra sticker" : $"Choose a sticker for {t.ToLowerInvariant()}", item),
            _ => ("Sticker", $"Choose a sticker for slot {_activeSlot}", item),
        };
    }

    // a representative weapon's picture for each category
    static readonly Dictionary<string, string> CategoryIcon = new()
    {
        ["Pistols"] = "weapon_deagle", ["SMGs"] = "weapon_mp9", ["Rifles"] = "weapon_ak47", ["Heavy"] = "weapon_nova", ["Knives"] = "weapon_knife_karambit",
        ["Misc"] = "weapon_hegrenade",
    };

    string? CategoryPicture(string cat) => CategoryIcon.TryGetValue(cat, out var cls) ? string.Format(Catalog.BaseIcon, cls)
        : _catalog?.Weapons.FirstOrDefault(w => w.Category == cat)?.IconPath;

    void BuildSidebar()
    {
        if (_catalog == null) { Sidebar.Rows = []; return; }
        var rows = new List<NavRow>();
        var here = Here;
        void Section(string text) => rows.Add(new NavRow(text, null));
        void All(string text, int count) => rows.Add(new NavRow(text, () => SetFilter("All", "")) { On = here.Category == "All" && here.Weapon == "", Count = count });
        var recent = RecentCards().Count;
        if (recent > 0) rows.Add(new NavRow("Recent", () => SetFilter(Recent, "")) { On = here.Category == Recent, Count = recent });
        // a group whose row opens and lists what is in it
        void Group(string name, string icon, IEnumerable<(string Key, string Name, string Icon)> inside)
        {
            bool open = here.Category == name, on = open && here.Weapon == "";
            rows.Add(new NavRow(name, () => SetFilter(on ? "All" : name, "")) { On = on, Count = Count(name), Icon = icon, Expanded = open });
            if (!open) return;
            if (name != "Misc") { foreach (var x in inside) Entry(name, "", x.Key, x.Name, x.Icon); return; }
            // Misc has too many things for one list: they stand in groups that open
            foreach (var (key, title) in Catalog.Sets)
            {
                var set = "set:" + key;
                if (Count(name, set) is not (> 0 and var n)) continue;
                var own = _catalog!.Shelves.Where(w => w.Set == key).ToList();
                bool all = here.Weapon == set, wide = all || own.Any(w => here.Weapon == w.Key || here.Weapon.StartsWith(w.Key + "/"));
                rows.Add(new NavRow(title, () => SetFilter(name, all ? "" : set)) { On = all, Count = n, Sub = true, Expanded = wide });
                if (wide) foreach (var w in own) Entry(name, set, w.Key, w.Name, w.IconPath);
            }
        }
        // a weapon, or an entry of Misc. Trophies and most coins open once more: an entry for each event, year, season ..., the newest first
        void Entry(string name, string set, string key, string title, string icon)
        {
            if (Count(name, key) is not (> 0 and var n)) return;
            bool all = here.Weapon == key, inner = set.Length > 0;
            if (!_catalog!.Parts.TryGetValue(key, out var parts)) { rows.Add(new NavRow(title, () => SetFilter(name, key)) { On = all, Count = n, Icon = icon, Sub = !inner, Inner = inner }); return; }
            bool wide = all || here.Weapon.StartsWith(key + "/");
            rows.Add(new NavRow(title, () => SetFilter(name, all ? set : key)) { On = all, Count = n, Icon = icon, Sub = !inner, Inner = inner, Expanded = wide });
            if (!wide) return;
            foreach (var (part, about) in parts) rows.Add(new NavRow(about, () => SetFilter(name, part)) { On = here.Weapon == part, Count = Count(name, part), Deep = true, Inner = inner });
        }
        switch (_mode)
        {
            case BrowseMode.Skins:
                // the hands hold no gloves and nothing that is only worn
                All("All items", _vm ? Catalog.Categories.Sum(c => Count(c)) : _cards[_mode].Count);
                Section("Categories");
                foreach (var cat in Catalog.Categories.Where(c => !_vm || c != "Gloves"))
                    Group(cat, CategoryPicture(cat) ?? "", _catalog.Shelves.Where(w => w.Category == cat).Select(w => (w.Key, w.Name, w.IconPath)));
                break;
            case BrowseMode.Stickers:
                // tournaments, then capsules, newest first; the open one lists the finish types it has
                All("All stickers", _cards[_mode].Count);
                foreach (var tournaments in new[] { true, false })
                {
                    Section(tournaments ? "Tournaments" : "Capsules");
                    foreach (var col in _catalog.StickerCollections.Where(c => c.Tournament == tournaments))
                        Group(col.Label, "", Catalog.StickerTypes.Select(t => (t, t, "")));
                }
                break;
            case BrowseMode.Agents:
                All("All agents", _cards[_mode].Count);
                Section("Sides");
                foreach (var team in new[] { "Counter-Terrorists", "Terrorists" })
                    rows.Add(new NavRow(team, () => SetFilter(team, "")) { On = here.Category == team, Count = Count(team) });
                break;
            case BrowseMode.Patches:
                All("All patches", _cards[_mode].Count);
                Section("Collections");
                foreach (var col in _catalog.PatchCollections.OrderByDescending(c => c.Newest))
                    rows.Add(new NavRow(col.Label, () => SetFilter(col.Label, "")) { On = here.Category == col.Label, Count = Count(col.Label) });
                break;
            case BrowseMode.Gloves:
                All("All gloves", _cards[_mode].Count);
                Section("Types");
                foreach (var w in _catalog.Weapons.Where(w => w.Category == "Gloves"))
                    rows.Add(new NavRow(w.Name, () => SetFilter("All", w.Key)) { On = here.Weapon == w.Key, Count = Count("Gloves", w.Key), Icon = w.IconPath });
                break;
            default:
                All("All charms", _cards[_mode].Count);
                Section("Collections");
                foreach (var col in _catalog.CharmCollections)
                    rows.Add(new NavRow(col.Label, () => SetFilter(col.Label, "")) { On = here.Category == col.Label, Count = Count(col.Label) });
                break;
        }
        Sidebar.Rows = rows;
    }

    /// <summary>The mode's recently picked cards, newest first.</summary>
    List<Card> RecentCards() => _mode switch
    {
        BrowseMode.Skins => _settings.RecentSkins.Select(SkinOf).OfType<Card>().Where(c => !(_vm && (c.Skin!.IsGloves || !Holds(c.Skin)))).ToList(),
        BrowseMode.Gloves => _settings.RecentSkins.Select(SkinOf).OfType<Card>().Where(c => c.Skin!.IsGloves).ToList(),
        BrowseMode.Stickers => _settings.RecentStickers.Select(k => _stickerBy.GetValueOrDefault(k)).OfType<Card>().ToList(),
        BrowseMode.Patches => _settings.RecentPatches.Select(k => _patchBy.GetValueOrDefault(k)).OfType<Card>().ToList(),
        BrowseMode.Charms => _settings.RecentCharms.Select(k => _charmById.GetValueOrDefault(k)).OfType<Card>().Distinct().ToList(),
        _ => new(),
    };

    /// <summary>The card of a "defindex/paintindex" in the settings.</summary>
    Card? SkinOf(string key) => key.Split('/') is [var d, var p] && int.TryParse(d, out var def) && int.TryParse(p, out var paint) ? _skinBy.GetValueOrDefault((def, paint)) : null;

    void SetFilter(string category, string weapon)
    {
        (Here.Category, Here.Weapon) = (category, weapon);
        if (StageShown) Set3D(false);       // the list is what was asked for
        BuildSidebar();
        ApplyFilter();
    }

    static string RarityOf(Card c) => c.Payload switch
    {
        Skin s => s.Rarity, Sticker s => s.Rarity, Charm h => h.Rarity, Agent a => a.Rarity, Patch p => p.Rarity, _ => "",
    };

    static int NewestKey(Card c) => c.Payload switch
    {
        Skin s => s.PaintIndex, Sticker s => s.Id, Charm h => h.Id, Agent a => int.TryParse(a.Id, out var i) ? i : 0, Patch p => p.Id, _ => 0,
    };

    static int RankOf(string rarity) => rarity == "default" ? 0 : Array.FindIndex(Catalog.Rarities, r => r.Key == rarity) + 1;

    ItemKind KindOfMode => _mode switch
    {
        BrowseMode.Stickers => ItemKind.Sticker, BrowseMode.Charms => ItemKind.Charm, BrowseMode.Agents => ItemKind.Agent,
        BrowseMode.Gloves => ItemKind.Gloves, _ => ItemKind.Weapon,
    };

    /// <summary>The rarity filter lists the rarities the current cards have, with the game's names for this kind of item.</summary>
    void FillRarityBox()
    {
        if (_catalog == null) return;
        _fillingRarities = true;
        _rarityKeys = _cards[_mode].Select(RarityOf).Where(r => r.Length > 0).Distinct().OrderByDescending(RankOf).ToList();
        var items = new List<string> { "All" };
        items.AddRange(_rarityKeys.Select(r => r == "unusual" ? "★ Knives and gloves" : _catalog.RarityName(r, KindOfMode)));
        RarityBox.ItemsSource = items;
        var i = _rarityKeys.IndexOf(Here.Rarity);
        RarityBox.SelectedIndex = i >= 0 ? i + 1 : 0;
        if (i < 0) Here.Rarity = "";
        _fillingRarities = false;
    }

    void SyncSortBox()
    {
        _fillingSort = true;
        SortBox.SelectedIndex = Here.Sort;
        _fillingSort = false;
    }

    public void ApplyFilter()
    {
        var here = Here;
        var words = here.Query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // a viewmodel's gloves come from their tile: the skins list has weapons and knives only
        bool noGloves = _vm && _mode == BrowseMode.Skins;
        int all = noGloves ? Catalog.Categories.Sum(c => Count(c)) : _cards[_mode].Count;
        IEnumerable<Card> source = here.Category == Recent ? RecentCards() : Sorted(_mode, here.Sort);
        _shown = source.Where(c => (here.Category == "All" || here.Category == Recent || c.Group == here.Category)
                                   && (here.Weapon == "" || c.Sub == here.Weapon || c.Part == here.Weapon || c.Set == here.Weapon)
                                   && (here.Rarity == "" || RarityOf(c) == here.Rarity)
                                   && !(noGloves && c.Skin is { } held && (held.IsGloves || !Holds(held)))
                                   && words.All(w => c.Search.Contains(w, StringComparison.Ordinal))).ToList();
        var what = _mode switch
        {
            BrowseMode.Skins => "items", BrowseMode.Stickers => "stickers", BrowseMode.Agents => "agents", BrowseMode.Gloves => "gloves", BrowseMode.Patches => "patches", _ => "charms",
        };
        CountText.Text = _shown.Count == all ? $"{all:N0}" : $"{_shown.Count:N0} of {all:N0}";
        BrowseTitle.Text = BrowseHeading();
        EmptyState.IsVisible = _shown.Count == 0 && !Loading.IsVisible && !StageShown;
        EmptyText.Text = words.Length > 0 ? $"No {what} match “{here.Query.Trim()}”" + (here.Category != "All" || here.Weapon != "" ? $" in {BrowseHeading()}" : "") + (here.Rarity != "" ? " with this rarity." : ".")
            : here.Rarity != "" ? $"No {what} with this rarity here." : $"No {what} here yet.";
        EmptyClear.IsVisible = words.Length > 0 || here.Rarity != "";
        EmptyClear.Content = words.Length == 0 ? "Show every rarity" : here.Rarity != "" ? "Clear the search and the rarity" : "Clear the search";
        // found in another category: one click searches everywhere
        EmptyAll.IsVisible = words.Length > 0 && (here.Category != "All" || here.Weapon != "");
        EmptyAll.Content = $"Search all {what}";
        CardList.Cards = _shown;
        MarkCurrent();
    }

    readonly Dictionary<(BrowseMode, int), List<Card>> _sorted = new();

    /// <summary>All cards of a kind in an order; sorted once.</summary>
    List<Card> Sorted(BrowseMode mode, int sort)
    {
        if (_sorted.TryGetValue((mode, sort), out var done)) return done;
        var list = _cards[mode];
        return _sorted[(mode, sort)] = (sort switch
        {
            1 => list.OrderBy(c => c.Skin is { Order: > 0 }).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Skin?.Order ?? 0).ThenBy(c => c.Top, StringComparer.OrdinalIgnoreCase),
            2 => list.OrderByDescending(NewestKey).ThenBy(c => c.Skin?.Order ?? 0),
            _ => list.OrderByDescending(c => RankOf(RarityOf(c))).ThenBy(c => c.Skin?.Order ?? 0).ThenBy(c => c.Top, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase),
        }).ToList();
    }

    /// <summary>Frames the card that is in use: the editor's item, or what lies in the tile that is being filled.</summary>
    void MarkCurrent() => CardList.Current = _mode switch
    {
        BrowseMode.Skins => _selected,
        BrowseMode.Charms => _charm,
        BrowseMode.Agents => _agent,
        BrowseMode.Gloves => _glove,
        BrowseMode.Patches => _patches[_activePatch],
        _ => _activeSlot == SlabSlot ? _slabSticker : PickOf(_activeSlot)?.Card,
    };

    string BrowseHeading()
    {
        var (category, weapon) = (Here.Category, Here.Weapon);
        if (category == Recent) return "Recent";
        if (weapon.StartsWith("set:")) return Catalog.Sets.FirstOrDefault(s => s.Key == weapon[4..]).Name ?? category;
        string Weapon(string key) => _catalog?.Shelves.FirstOrDefault(w => w.Key == key)?.Name ?? (_catalog?.Parts.Values.SelectMany(p => p).FirstOrDefault(p => p.Part == key).Name is { } part ? $"{Weapon(key.Split('/')[0])}, {part}" : key);
        return _mode switch
        {
            BrowseMode.Skins => weapon != "" ? Weapon(weapon) : category == "All" ? "All items" : category,
            BrowseMode.Stickers => category == "All" ? "Stickers" : weapon != "" ? $"{category}, {weapon}" : category,
            BrowseMode.Agents => category == "All" ? "Agents" : category,
            BrowseMode.Gloves => weapon != "" ? Weapon(weapon) : "Gloves",
            BrowseMode.Patches => category == "All" ? "Patches" : category,
            _ => category == "All" ? "Charms" : category,
        };
    }

    /// <summary>A click on a card: a skin is selected; a sticker or charm goes into the tile being filled.</summary>
    public void Pick(Card card)
    {
        LiveLog.Note("click", $"picked {card.Top} {card.Name}");
        switch (card.Payload)
        {
            case Agent when _mode == BrowseMode.Agents:
                _agent = card;
                GoHome();
                BuildTiles();
                if (_ag) ShowTarget();
                _ = RefreshPatchPlaces();
                break;
            case Patch when _mode == BrowseMode.Patches:
                PutPatch(card);
                break;
            case Skin gs when _mode == BrowseMode.Gloves && gs.IsGloves:
                SetGlove(card, gs.WearMin, _gloveSeed);
                Settings.Remember(_settings.RecentSkins, $"{gs.DefIndex}/{gs.PaintIndex}");
                QueueSave();
                if (_in3D) ShowWeaponEditor();      // their wear and pattern are beside the view
                else ShowGloveEditor();
                BuildTiles();
                break;
            case Skin s:
                Backing(s);
                Select(card);
                if (_pickWeapon) GoHome();
                break;
            case Sticker st when _selected != null && _activeSlot > 0:
                Settings.Remember(_settings.RecentStickers, st.Id);
                QueueSave();
                var wear = _stickers.TryGetValue(_activeSlot, out var old) ? old.Wear : 0.0;
                // another sticker in the same place keeps its position
                _stickers[_activeSlot] = old != null ? old with { Card = card } : new StickerPick(card, wear);
                if (_in3D)
                {
                    var put = _activeSlot;
                    GoHome();
                    Stage.Selected = put;
                    BuildTiles();
                    break;
                }
                // go on with the next empty slot; back to the skins when every slot has a sticker
                var next = _slots.FirstOrDefault(s => s.Number > _activeSlot && !_stickers.ContainsKey(s.Number))
                           ?? _slots.FirstOrDefault(s => !_stickers.ContainsKey(s.Number));
                if (next == null) GoHome();
                else { _activeSlot = next.Number; UpdatePickHeader(); }
                BuildTiles();
                break;
            case Sticker st when _selected != null && _activeSlot <= ExtraBase && ExtraBase - _activeSlot <= _extraStickers.Count:
                // the extra sticker, or another one for its tile: that keeps its slot, scrape and placement
                Settings.Remember(_settings.RecentStickers, st.Id);
                QueueSave();
                var i = ExtraBase - _activeSlot;
                if (i == _extraStickers.Count) _extraStickers.Add(new ExtraPick(_extraSlot, new StickerPick(card, 0)));
                else _extraStickers[i] = _extraStickers[i] with { Pick = _extraStickers[i].Pick with { Card = card } };
                var made = _activeSlot;
                GoHome();
                if (_in3D) Stage.Selected = made;
                BuildTiles();
                break;
            case Sticker st when _selected != null && _activeSlot == SlabSlot:
                Settings.Remember(_settings.RecentStickers, st.Id);
                QueueSave();
                _slabSticker = card;
                GoHome();
                BuildTiles();
                break;
            case Charm ch when _selected != null:
                Settings.Remember(_settings.RecentCharms, ch.Id);
                QueueSave();
                _charm = card;
                _charmPlacement = null;
                if (IsSlab(card))
                {
                    // a slab holds a sticker: pick it next
                    _slabSticker = null;
                    _activeSlot = SlabSlot;
                    SetMode(BrowseMode.Stickers);
                }
                else
                {
                    _slabSticker = null;
                    GoHome();
                }
                BuildTiles();
                break;
        }
    }

    // ------------------------------------------------------------------ selected item

    static ItemKind KindOf(Skin s) => s.IsGloves ? ItemKind.Gloves : s.IsKnife ? ItemKind.Knife : ItemKind.Weapon;

    public void Select(Card card)
    {
        if (card.Skin is not { } s) return;
        bool fresh = false;
        if (_selected != card)
        {
            _selected = card;
            if (!_pickingInventory) InventoryItems.Current = "";
            Settings.Remember(_settings.RecentSkins, $"{s.DefIndex}/{s.PaintIndex}");
            QueueSave();
            fresh = true;
        }
        _editGloves = false;
        Editor.IsVisible = true;
        EditorBody.IsEnabled = true;
        _pendingLink = null;
        LinkNote.IsVisible = false;
        _linkNoteShown = false;
        WeaponEmpty.IsVisible = false;
        DetailIcon.IsVisible = true;
        DetailName.Text = s.FullName;
        DetailRarity.Text = s.IsUtility ? "" : _catalog?.RarityName(s.Rarity, KindOf(s)) ?? "";
        DetailRarity.Foreground = card.RarityBrush;
        PreviewBar.Background = card.RarityBrush;
        WearSlider.RangeMin = s.WearMin;
        WearSlider.RangeMax = s.WearMax;
        WearSlider.Locked = WearLock.IsChecked == true;
        if (fresh) WearSlider.Value = s.WearMin;        // a newly picked skin starts at its lowest float
        WearLock.Content = $"Keep in float range ({F2(s.WearMin)} to {F2(s.WearMax)})";
        // only what this kind of item uses: guns pick a model, gloves a bake size, gloves always have an armature
        StatTrakRow.IsVisible = s.TakesStatTrak;
        NameTagRow.IsVisible = s.TakesNameTag;
        ShowPetRows(s);
        if (fresh) StartLook(s);
        BombRow.IsVisible = s.WeaponKey == "c4";
        WireRow.IsVisible = s.WeaponKey == "multimeter";
        ShowTrophyRows();
        ModelRow.IsVisible = !s.IsGloves && !WeaponModels.OneModel(s.WeaponKey);
        GloveResRow.IsVisible = s.IsGloves;
        ArmatureRow.IsVisible = !s.IsGloves && !s.IsKept && !s.IsBacking && !s.IsPet && !_vm;      // a viewmodel always has it
        // Perfect World: only when the game has a Perfect World version of this skin or of something on it
        PwBox.IsChecked = PwToggle.IsChecked == true;
        ShowPwRow();
        ShowPicture(card, ItemPw);
        ApplyCompact();
        UpdateWearText();
        UpdateSendButton();
        if (_mode != Home) GoHome();
        BuildTiles();
        _ = RefreshSlots();
        _ = RefreshClips();
    }

    bool TakesStickers => _selected?.Skin?.TakesStickers == true;
    bool TakesCharm => _selected?.Skin?.TakesCharm == true;

    // the stickers of the gun that was open before the backing of a loose sticker, for when one goes back to a gun
    (string Key, Dictionary<int, StickerPick> Stickers, List<ExtraPick> Extra)? _aside;
    const int BackingSticker = 76;                                              // Titan (Holo) | Katowice 2014, as on its picture

    /// <summary>The backing starts with a sticker of its own, and a gun gets its own ones back after it.</summary>
    void Backing(Skin next)
    {
        bool was = _selected?.Skin?.IsBacking == true;
        if (was == next.IsBacking) return;
        if (next.IsBacking) _aside = (_slotKey, new(_stickers), new(_extraStickers));
        _stickers.Clear();
        _extraStickers.Clear();
        if (next.IsBacking)
        {
            if (_stickerBy.GetValueOrDefault(BackingSticker) is { } titan) _stickers[1] = new StickerPick(titan, 0);
        }
        else if (_aside is { } back)
        {
            foreach (var (n, p) in back.Stickers) _stickers[n] = p;
            _extraStickers.AddRange(back.Extra);
            if (back.Key == SlotKeyOf(next)) _exactFor = next;
            _aside = null;
        }
    }

    /// <summary>Closes the item: the editor goes away (in Viewmodel mode it waits for the next weapon).</summary>
    public void CloseItem()
    {
        _selected = null;
        _stickers.Clear();
        _extraStickers.Clear();
        _charm = null;
        _slabSticker = null;
        _charmPlacement = null;
        _pendingLink = null;
        _slots = new();
        _slotPlaces = new();
        _slotKey = "";
        if (!_ag) Set3D(false);         // the agent stays
        if (_mode != Home) GoHome();
        ShowEmptyWeapon();
        UpdateSendButton();
        BuildTiles();
        _ = RefreshClips();
    }

    /// <summary>Viewmodel mode without a weapon yet: the editor shows agent and gloves and asks for the weapon.</summary>
    void ShowEmptyWeapon()
    {
        Editor.IsVisible = _vm;
        if (!_vm) { _editGloves = false; return; }
        LinkNote.IsVisible = false;
        WearSlider.Locked = false;
        ShowTarget();
    }

    void SetWear(double wear)
    {
        var s = _selected?.Skin;
        WearSlider.Value = WearLock.IsChecked == true && s != null ? Math.Clamp(wear, s.WearMin, s.WearMax) : wear;
    }

    void UpdateWearText()
    {
        double w = WearSlider.Value;
        WearSlider.Label = WearBar.ExteriorName(w);
        MarkPresets(WearPresetRow, w, _selected?.Skin, WearLock.IsChecked == true);
        if (StageShown)
        {
            Stage.Wear = (float)w;          // only the finish is baked again
            _syncingStage = true;
            StageWear.Value = w;
            _syncingStage = false;
        }
        RefreshSummary();
    }

    void UpdateGloveWear()
    {
        GloveWearField.Label = WearBar.ExteriorName(GloveWearField.Value);
        MarkPresets(GlovePresetRow, GloveWearField.Value, _glove?.Skin, GloveLock.IsChecked == true);
        RefreshSummary();
    }

    /// <summary>New gloves for the viewmodel: their float range on the wear field, the wear kept inside it.</summary>
    void SetGlove(Card card, double wear, int seed, bool keepRange = true)
    {
        var g = card.Skin!;
        _glove = card;
        GloveWearField.Locked = false;
        GloveWearField.RangeMin = g.WearMin;
        GloveWearField.RangeMax = g.WearMax;
        GloveLock.IsChecked = keepRange;
        GloveLock.Content = $"Keep in float range ({F2(g.WearMin)} to {F2(g.WearMax)})";
        GloveWearField.Value = keepRange ? Math.Clamp(wear, g.WearMin, g.WearMax) : wear;
        GloveWearField.Locked = keepRange;
        GloveSeedBox.Value = seed;
        GlovePwRow.IsVisible = HasPw(g.IconPath, g);
        GlovePwBox.IsChecked = PwToggle.IsChecked == true;
        _gloveWear = GloveWearField.Value;
        _gloveSeed = seed;
        UpdateGloveWear();
    }

    /// <summary>The editor shows the viewmodel's gloves (their tile was clicked).</summary>
    void ShowGloveEditor()
    {
        if (_glove == null) return;
        _editGloves = true;
        if (_mode != Home) GoHome();
        ShowTarget();
    }

    /// <summary>The editor shows the weapon again.</summary>
    void ShowWeaponEditor()
    {
        _editGloves = false;
        if (_mode != Home) GoHome();
        ShowTarget();
    }

    /// <summary>The editor's header and picture for what it shows: the weapon or the gloves.</summary>
    void ShowTarget()
    {
        Editor.IsVisible = _selected != null || _vm;
        if (_editGloves && _glove?.Skin is { } g)
        {
            DetailName.Text = g.FullName;
            DetailRarity.Text = _catalog?.RarityName(g.Rarity, ItemKind.Gloves) ?? "";
            DetailRarity.Foreground = _glove.RarityBrush;
            PreviewBar.Background = _glove.RarityBrush;
            DetailIcon.IsVisible = true;
            ShowPicture(_glove, GlovePwRow.IsVisible && GlovePwBox.IsChecked == true);
            ToolTip.SetTip(CloseButton, "Take the gloves off (the agent's own gloves)");
        }
        else if (_selected?.Skin is { } s)
        {
            DetailName.Text = s.FullName;
            DetailRarity.Text = s.IsUtility ? "" : _catalog?.RarityName(s.Rarity, KindOf(s)) ?? "";
            DetailRarity.Foreground = _selected.RarityBrush;
            PreviewBar.Background = _selected.RarityBrush;
            DetailIcon.IsVisible = true;
            ShowPicture(_selected, ItemPw);
            ToolTip.SetTip(CloseButton, "Close this item");
        }
        else
        {
            // nothing in the hands: in the Agents tab the agent themself
            var who = _ag ? _agent : null;
            ShowPicture(who, PwOf(who));
            DetailIcon.IsVisible = who != null;
            DetailName.Text = _ag ? AgentName : "Viewmodel";
            DetailRarity.Text = who?.Payload is Agent w ? _catalog?.RarityName(w.Rarity, ItemKind.Agent) ?? "" : "";
            DetailRarity.Foreground = who?.RarityBrush ?? Grey;
            PreviewBar.Background = who?.RarityBrush ?? Grey;
            ToolTip.SetTip(CloseButton, "Close");
        }
        ApplyCompact();
    }

    string ModelValue => ModelRow.IsVisible ? ModelBox.SelectedIndex switch { 1 => "CS2", 2 => "LEGACY", _ => "DEFAULT" } : "DEFAULT";

    public ImportRequest BuildRequest()
    {
        var s = _selected!.Skin!;
        var stickers = new List<StickerRequest>();
        if (TakesStickers)
        {
            foreach (var slot in _slots)
                if (_stickers.TryGetValue(slot.Number, out var st))
                    stickers.Add(new StickerRequest(slot.Index, ((Sticker)st.Card.Payload).Id, st.Wear, st.OffsetX, st.OffsetY, st.Rotation));
            foreach (var e in _extraStickers)
                stickers.Add(new StickerRequest(e.Slot, ((Sticker)e.Pick.Card.Payload).Id, e.Pick.Wear, e.Pick.OffsetX, e.Pick.OffsetY, e.Pick.Rotation));
        }
        return new ImportRequest(s.DefIndex, s.PaintIndex, Math.Round(WearSlider.Value, 9), (int)SeedBox.Value)
        {
            Uncapped = WearLock.IsChecked != true,
            StatTrak = s.TakesStatTrak && StatTrakBox.IsChecked == true,
            Kills = (int)KillsBox.Value,
            NameTag = s.TakesNameTag && NameTagBox.IsChecked == true ? (NameTagText.Text ?? "").Trim() : "",
            BombCode = s.WeaponKey == "c4" ? Math.Max(0, BombBox.SelectedIndex) : 0,
            Wires = WiresOf(s),
            Model = ModelValue,
            Armature = !s.IsGloves && !s.IsKept && !s.IsBacking && !s.IsPet && ArmatureBox.IsChecked == true,
            TrophyText = TrophyWords,
            Pet = PetForBlender(),
            GloveResolution = GloveResBox.SelectedIndex switch { 0 => 512, 2 => 2048, _ => 1024 },
            Wet = Math.Round(WetSlider.Value, 4),
            Frost = Math.Round(FrostSlider.Value, 4),
            Stickers = stickers,
            Charm = TakesCharm && _charm?.Payload is Charm c
                ? (_charmPlacement ?? new CharmRequest(c.Id, 0)) with
                {
                    Id = c.Id, Pattern = _charmPattern, Answer = c.Answers ? Stage.Answer : 0,
                    WrappedSticker = IsSlab(_charm) && _slabSticker?.Payload is Sticker ws ? ws.Id : 0,
                } : null,
            PerfectWorld = ItemPw,
            SmallFlakes = Stage.SmallFlakes,
            Title = s.FullName,
        };
    }

    // ------------------------------------------------------------------ folding the editor

    void SetCompact(bool on)
    {
        _compact = on;
        MenuFold.IsChecked = on;
        ApplyCompact();
    }

    /// <summary>Folded: the panel shrinks to its header and one line with the picture, a summary and the Send button.
    /// While a sticker, charm, agent or gloves are picked the editor folds by itself and keeps its tiles.</summary>
    void ApplyCompact()
    {
        bool picking = Picking;
        // a single weapon keeps its properties open above the 3D view; a viewmodel opens them with a double click
        bool full = _editorFull = !_compact && !picking && (!StageShown || !_vm || _props3D);
        Open3D.IsVisible = full && !StageShown && (_ag || _selected?.Skin != null) && !_editGloves;
        bool weapon = _selected != null;
        CollapseIcon.Data = full ? Icons.TriDown : Icons.TriRight;
        ToolTip.SetTip(CollapseButton, full ? "Fold the editor to one line" : "Unfold the editor");
        EditorBody.ColumnDefinitions[0].Width = new GridLength(full ? 232 : 96);
        PreviewFrame.Height = full ? 160 : 48;
        DetailIcon.Margin = full ? new Thickness(12) : new Thickness(4);
        DrawPicture();
        bool gloves = _editGloves && _glove != null;
        WeaponEmpty.Text = _ag ? "Pick an agent below." : "Nothing in hand yet.\nPick an item below.";
        WeaponEmpty.IsVisible = !weapon && !gloves && _vm && full && !(_ag && _agent != null);
        WearSection.IsVisible = full && weapon && !gloves && _selected?.Skin?.IsVanilla != true;
        Fields.IsVisible = full && weapon && !gloves;
        GloveProps.IsVisible = full && gloves;
        DiceButton.IsVisible = PatternRow.IsVisible;
        WeatherTitle.IsVisible = WetSlider.IsVisible = FrostSlider.IsVisible = full && (weapon || !_ag);         // the agents themselves stay dry
        SendStatus.IsVisible = full;
        SendSummary.IsVisible = full;
        LinkNote.IsVisible = full && _linkNoteShown;
        CompactSummary.IsVisible = !full;
        EditorBody.Margin = full ? new Thickness(10) : new Thickness(8, 6, 8, 6);
        ActionColumn.VerticalAlignment = full ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        VmDetails.IsVisible = VmEdit.IsChecked == true && !picking;
        RefreshSummary();
        ShowExport();
        BuildTiles();
    }

    /// <summary>The line that says what Send imports (above the button, and in the folded editor).</summary>
    void RefreshSummary()
    {
        Changed();
        Title = _ag ? $"{AgentName} - CS2 Weapon Studio" : _selected?.Skin is { } s ? $"{s.FullName} - CS2 Weapon Studio" : "CS2 Weapon Studio";
        var text = SummaryText();
        SendSummary.Text = text;
        CompactSummary.Text = text;
    }

    string SummaryText()
    {
        if (_selected?.Skin is not { } s) return _ag ? AgentSummaryText() : _vm ? "Pick an item below" : "";
        var parts = new List<string>();
        if (!s.IsVanilla) parts.Add($"{WearSlider.Value.ToString("0.0000", CultureInfo.InvariantCulture)} {WearBar.ExteriorOf(WearSlider.Value)}");
        if (!s.IsVanilla) parts.Add($"pattern {(int)SeedBox.Value}");
        if (StatTrakRow.IsVisible && StatTrakBox.IsChecked == true) parts.Add("StatTrak™");
        if (TakesStickers)
        {
            var n = _slots.Count(x => _stickers.ContainsKey(x.Number)) + _extraStickers.Count;
            if (n > 0) parts.Add(n == 1 ? "1 sticker" : $"{n} stickers");
            if (_charm != null && TakesCharm) parts.Add(IsSlab(_charm) ? "sticker slab" : $"charm {_charmPattern}");
        }
        if (s.IsPet && PetSummary(s) is { Length: > 0 } about) parts.Add(about);
        if (WiresOf(s) > 0) parts.Add(WiresOf(s) == View3D.Defusing.BlueGreen ? "blue and green wires" : "green and yellow wires");
        if (TrophyWords.Length > 0) parts.Add("own text");
        if (s.WeaponKey == "c4" && BombBox.SelectedIndex > 0) parts.Add($"display {(BombBox.SelectedItem as ComboBoxItem)?.Content}");
        if (NameTagRow.IsVisible && NameTagBox.IsChecked == true && (NameTagText.Text ?? "").Trim().Length > 0) parts.Add($"“{NameTagText.Text!.Trim()}”");
        if (_vm)
        {
            if (!_ag) parts.Add(_agent?.Name ?? "default CT");         // the Agents tab names them above
            if (_ag && _patchPlaces.Count(p => _patches[p.Slot] != null) is > 0 and var sewn) parts.Add(sewn == 1 ? "1 patch" : $"{sewn} patches");
            if (_seq.Count > 1) parts.Add($"{_seq.Count} clips");
            if (_glove?.Skin is { } g) parts.Add($"{g.Name} {GloveWearField.Value.ToString("0.000", CultureInfo.InvariantCulture)}");
        }
        return string.Join(", ", parts);
    }

    // ------------------------------------------------------------------ sticker, charm, agent and glove tiles

    /// <summary>Reads the weapon's slots from its model (they depend on the finish and the model).</summary>
    async Task RefreshSlots()
    {
        int asked = ++_slotsAsked;
        if (_selected?.Skin is not { } s || !TakesStickers || _catalog == null || Stage.Loader is not { } loader) { _exactFor = null; SyncStage(); return; }
        bool legacy = SceneLoader.UsesLegacy(_catalog, s.WeaponKey, s.PaintIndex, ModelValue);
        var key = SlotKeyOf(s);
        if (key == _slotKey && _slots.Count > 0) { _exactFor = null; ApplyLinkStickers(); BuildTiles(); return; }
        try
        {
            var (slots, places) = await Worker.Run(() => (loader.Slots(s.WeaponKey, legacy), loader.AllSlots(s.WeaponKey, legacy)));
            if (_selected?.Skin != s || asked != _slotsAsked) return;         // another item or model was chosen meanwhile
            bool counting = _noteTimer.IsEnabled, exact = _exactFor == s;
            _exactFor = null;
            var before = _slots;
            _slots = slots.Select((x, i) => new StickerSlot(i + 1, x.Index, x.Identifier)).ToList();
            _slotPlaces = places;
            _slotKey = key;
            foreach (var n in _stickers.Keys.Where(n => _slots.All(x => x.Number != n)).ToList())
                _stickers.Remove(n);
            // the extra sticker goes on to the slot with the same number; guns with five slots have none
            int Same(int index) => before.FirstOrDefault(x => x.Index == index) is { } was && _slots.FirstOrDefault(x => x.Number == was.Number) is { } now ? now.Index : -1;
            if (before.Count > 0 && !exact)
            {
                // a place by hand belongs to the gun it was chosen on
                if (_pendingLink == null && _placedOn != s.WeaponKey) _charmPlacement = null;
                for (int i = _extraStickers.Count - 1; i >= 0; i--)
                    if (!HasExtraSlot || Same(_extraStickers[i].Slot) is < 0) _extraStickers.RemoveAt(i);
                    else _extraStickers[i] = _extraStickers[i] with { Slot = Same(_extraStickers[i].Slot) };
            }
            _placedOn = s.WeaponKey;
            if (!exact || _slots.All(x => x.Index != _extraSlot)) _extraSlot = Same(_extraSlot) is >= 0 and var to ? to : _slots.FirstOrDefault()?.Index ?? -1;
            ApplyLinkStickers();
            StickerNote.Text = _slots.Count == 0 ? "This weapon has no sticker slots" : "";
            BuildTiles();
            if (!counting) Absorb();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            StickerNote.Text = "Could not read the slots: " + e.Message;
            _pendingLink = null;
            BuildTiles();
        }
    }

    /// <summary>What the slots depend on: the weapon and which of its two models it has.</summary>
    string SlotKeyOf(Skin s) => $"{s.WeaponKey}/{SceneLoader.UsesLegacy(_catalog!, s.WeaponKey, s.PaintIndex, ModelValue)}";

    bool _pickWeapon;                                                          // the weapon is picked from the 3D view
    bool _editorFull;                                                          // the properties are open
    bool _props3D;                                                             // the properties are open above the 3D view

    /// <summary>The weapon list, for another weapon or knife in the arms. From the 3D view it comes back there after the pick.</summary>
    void PickWeapon()
    {
        if (_in3D)
        {
            if (_mode != BrowseMode.Skins) SetMode(BrowseMode.Skins);
            _pickWeapon = true;
            UpdatePickHeader();
            ApplyPane();
            ApplyCompact();
        }
        else if (_mode != BrowseMode.Skins) { SetMode(BrowseMode.Skins); BuildTiles(); }
        else Status("Pick an item in the list below");
    }

    void EndWeaponPick()
    {
        _pickWeapon = false;
        ApplyPane();
        ApplyCompact();
    }

    /// <summary>Opens the properties of the weapon or the gloves and stays where one is: in the list or in the 3D view.</summary>
    void ShowProperties(bool gloves)
    {
        if (_compact) SetCompact(false);
        _pickWeapon = false;
        if (_in3D) _props3D = true;
        if (gloves) ShowGloveEditor();
        else ShowWeaponEditor();
        ApplyPane();
        ApplyCompact();
    }

    /// <summary>A card's picture in a box of this size, as sharp as the screen shows it.</summary>
    Task<Avalonia.Media.Imaging.Bitmap?> Picture(string path, double width, double height, bool? perfectWorld = null) => _icons is { } icons
        ? icons.Single(path, perfectWorld ?? PwToggle.IsChecked == true, (int)Math.Ceiling(width * RenderScaling * UiScale.Value), (int)Math.Ceiling(height * RenderScaling * UiScale.Value)) : Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null);

    async Task Fill(Image img, Card card) => img.Source = await Picture(card.IconPath, 106, 74, PwOf(card));

    int WiresOf(Skin s) => s.WeaponKey == "multimeter" ? Math.Max(0, WireBox.SelectedIndex) : 0;

    internal IconLoader? TestIcons => _icons;
    internal IReadOnlyList<NavRow> TestRows => Sidebar.Rows;
    internal Avalonia.Media.IImage? TestTile(string name) => (_tileBy.GetValueOrDefault(name) as TileView)?.Shown;
    internal bool TestHasPw(Card c) => _game?.HasPerfectWorldVersion(c.IconPath) == true;
    internal Avalonia.Media.IImage? TestItemPicture => DetailIcon.Source;

    /// <summary>The item, its stickers and its charm are the Perfect World versions.</summary>
    bool ItemPw => PwRow.IsVisible && PwBox.IsChecked == true;

    /// <summary>Another picture, or only other files: the Dust II pin's picture is the same in both.</summary>
    bool HasPw(Card? c) => c != null && HasPw(c.IconPath, c.Payload);
    bool HasPw(string icon, object? item)
    {
        if (_game?.HasPerfectWorldVersion(icon) == true) return true;
        if (item == null || Stage.Loader is not { } loader) return false;
        if (loader.KnownVersion(item) is { } known) return known;
        if (_pwLooks.Add(item)) _ = LookForPw(loader, item);
        return false;
    }

    readonly HashSet<object> _pwLooks = new(ReferenceEqualityComparer.Instance);

    /// <summary>Compares the files in the background; the switch comes when they are different.</summary>
    async Task LookForPw(View3D.SceneLoader loader, object item)
    {
        bool own = await Task.Run(() => loader.HasOwnVersion(item));
        _pwLooks.Remove(item);
        if (!own || loader != Stage.Loader) return;
        if (_glove != null) GlovePwRow.IsVisible = HasPw(_glove);
        if (_selected != null) BuildTiles();
    }

    /// <summary>The switch that decides about this card where it is used: the agent's, the gloves' or the item's.</summary>
    bool PwOf(Card? c) => c?.Payload switch
    {
        Agent or Patch => AgentPw.IsVisible && AgentPw.IsChecked == true,
        Sticker or Charm => PwBox.IsChecked == true,
        _ => ReferenceEquals(c, _glove) ? GlovePwRow.IsVisible && GlovePwBox.IsChecked == true : ItemPw,
    };

    /// <summary>The item's switch is there as soon as the skin or anything on it has a Perfect World version.</summary>
    void ShowPwRow() => PwRow.IsVisible = _selected != null && (HasPw(_selected) || _stickers.Values.Any(p => HasPw(p.Card)) || _extraStickers.Any(p => HasPw(p.Pick.Card)) || HasPw(_charm) || HasPw(_slabSticker));

    /// <summary>The list shows its cards as they will be used: stickers as the item has them, patches as the agent has them.</summary>
    void ListPictures()
    {
        if (_icons == null) return;
        bool on = _mode switch
        {
            BrowseMode.Stickers or BrowseMode.Charms => PwBox.IsChecked == true,
            BrowseMode.Agents or BrowseMode.Patches => AgentPw.IsVisible && AgentPw.IsChecked == true,
            _ => PwToggle.IsChecked == true,
        };
        if (_icons.PerfectWorld == on) return;
        _icons.PerfectWorld = on;
        CardList.InvalidateVisual();
    }

    (Card? Card, bool PerfectWorld) _picture;

    /// <summary>The editor's picture.</summary>
    void ShowPicture(Card? card, bool perfectWorld) { _picture = (card, perfectWorld); DrawPicture(); }

    async void DrawPicture()
    {
        var what = _picture;
        bool small = PreviewFrame.Height < 100;
        var b = what.Card == null ? null : await Picture(what.Card.IconPath, small ? 86 : 206, small ? 38 : 134, what.PerfectWorld);
        if (_picture == what && small == PreviewFrame.Height < 100) DetailIcon.Source = b;
    }

    static bool IsSlab(Card? card) => card?.Payload is Charm { Group: Catalog.SlabGroup };

    /// <summary>Guns with four slots take a fifth sticker in the game, placed by hand.</summary>
    bool HasExtraSlot => TakesStickers && _slots.Count == GameStickerLimit - 1;

    /// <summary>The title of extra tile i: "Extra Sticker" where the gun takes one more, else "Old slot 0" for a retired slot or
    /// "Slot 2, second" for a second sticker in a slot.</summary>
    string? ExtraTitle(int i)
    {
        if (HasExtraSlot && i >= 0 && i <= _extraStickers.Count) return i == 0 ? "Extra Sticker" : $"Extra Sticker {i + 1}";
        if (i < 0 || i >= _extraStickers.Count) return null;
        var slot = _extraStickers[i].Slot;
        var live = _slots.FirstOrDefault(x => x.Index == slot);
        return live != null ? $"Slot {live.Number}, second" : $"Old slot {slot}";
    }

    // ------------------------------------------------------------------ search and inspect links

    /// <summary>The search box also takes inspect links: a pasted link loads its item and the search stays as it was.</summary>
    void OnSearchChanged()
    {
        var text = SearchBox.Text ?? "";
        if (InspectLink.LooksLikeLink(text))
        {
            SearchBox.Text = Here.Query;
            LoadLink(text);
            return;
        }
        if (text.Length > Here.Query.Length + 8 && InventoryReader.Find(text) != null)
        {
            SearchBox.Text = Here.Query;
            _ = LoadInventory(text);
            return;
        }
        if (text == Here.Query) return;
        Here.Query = text;
        if (StageShown && text.Length > 0) Set3D(false);
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    void FocusSearch()
    {
        if (StageShown) Set3D(false);
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    async Task PasteLink()
    {
        var text = await ClipboardText();
        if (text != null && InspectLink.LooksLikeLink(text)) LoadLink(text);
        else if (InventoryReader.Find(text) != null) await LoadInventory(text!);
        else Status("The clipboard holds no inspect link and no link to a Steam inventory", error: true);
    }

    /// <summary>Loads the item of an inspect link into the editor; it is imported with Send to Blender.</summary>
    public void LoadLink(string text)
    {
        LinkItem link;
        try
        {
            link = InspectLink.Decode(text);
        }
        catch (Exception e) when (e is Game.LinkException or FormatException or ArgumentException or OverflowException)
        {
            Status("The inspect link can't be read: " + e.Message, error: true);
            return;
        }
        LoadItem(link, "an inspect link");
    }

    string _itemFrom = "";

    /// <summary>Puts an item with everything on it into the editor. from: where it comes from, for the messages.</summary>
    void LoadItem(LinkItem link, string from)
    {
        if (_catalog == null) return;
        _itemFrom = from;
        var card = _skinBy.GetValueOrDefault((link.DefIndex, link.PaintIndex));
        if (card == null)
        {
            Status($"The inspect link is for item {link.DefIndex} with finish {link.PaintIndex}, which isn't in the skin list", error: true);
            return;
        }
        GoHome();
        if (_vm && card.Skin!.IsGloves)
        {
            // in Viewmodel mode a glove link fills the gloves
            SetGlove(card, link.Wear, link.Seed, keepRange: link.Wear >= card.Skin.WearMin - 1e-6 && link.Wear <= card.Skin.WearMax + 1e-6);
            ShowGloveEditor();
            BuildTiles();
            Status($"Gloves loaded from {from}: {card.Skin.FullName}, wear {link.Wear.ToString("0.0000", CultureInfo.InvariantCulture)}");
            return;
        }
        _stickers.Clear();
        _aside = null;
        _charm = null;
        _slabSticker = null;
        _charmPlacement = null;
        Select(card);
        var s = card.Skin!;
        // a wear outside the skin's float range lets go of the range, so the item keeps its exact wear
        WearLock.IsChecked = link.Wear >= s.WearMin - 1e-6 && link.Wear <= s.WearMax + 1e-6;
        WearSlider.Value = link.Wear;
        SeedBox.Value = link.Seed;
        StatTrakBox.IsChecked = link.StatTrak && s.TakesStatTrak;
        KillsBox.Value = link.Kills;
        NameTagBox.IsChecked = link.NameTag.Length > 0;
        NameTagText.Text = link.NameTag;
        if (link.Charms.FirstOrDefault() is { } lc && _charmById.TryGetValue(lc.StickerId, out var charmCard))
        {
            _charm = charmCard;
            _charmPattern = lc.Pattern;
            _charmPlacement = new CharmRequest(lc.StickerId, lc.Pattern, lc.OffsetX, lc.OffsetY, lc.OffsetZ, lc.WrappedSticker);
            _slabSticker = lc.WrappedSticker > 0 ? _stickerBy.GetValueOrDefault(lc.WrappedSticker) : null;
        }
        _pendingLink = link;
        ShowLinkNote($"Loaded from {from}.");
        ApplyLinkStickers();
        if (_pendingLink != null)
            ShowLinkNote($"Loaded from {from}. Its stickers are being read.");
        BuildTiles();
        Status($"Loaded {s.FullName} from {from}");
    }

    void ShowLinkNote(string text, bool warning = false)
    {
        LinkNote.Text = text;
        LinkNote.Foreground = warning ? Bright : Muted;
        _linkNoteShown = true;
        LinkNote.IsVisible = !_compact && _mode == Home;
    }

    /// <summary>Puts the link's stickers into the tiles once the weapon's slots are known.</summary>
    void ApplyLinkStickers()
    {
        // the slots of the weapon before don't count
        if (_pendingLink is not { } link || TakesStickers && _selected?.Skin is { } s && _slotKey != SlotKeyOf(s)) return;
        _pendingLink = null;
        _extraStickers.Clear();
        var missing = 0;
        foreach (var ls in link.Stickers)
        {
            if (!_stickerBy.TryGetValue(ls.StickerId, out var sc)) { missing++; continue; }
            var tile = _slots.FirstOrDefault(x => x.Index == ls.Slot && !_stickers.ContainsKey(x.Number));
            if (tile != null) _stickers[tile.Number] = new StickerPick(sc, ls.Wear, ls.OffsetX, ls.OffsetY, ls.Rotation);
            else _extraStickers.Add(new ExtraPick(ls.Slot, new StickerPick(sc, ls.Wear, ls.OffsetX, ls.OffsetY, ls.Rotation)));
        }
        ShowLinkNote($"Loaded from {_itemFrom}." + (missing == 1 ? " One of its stickers isn't in this CS2 install." : missing > 1 ? $" {missing} of its stickers aren't in this CS2 install." : ""),
            warning: missing > 0);
        BuildTiles();
    }

    /// <summary>The licenses of the libraries in the program, as a text file in the program's own folder.</summary>
    async Task ShowLicenses()
    {
        try
        {
            var file = Path.Combine(AppPaths.DataFolder, "licenses.txt");
            await using (var from = typeof(MainWindow).Assembly.GetManifestResourceStream("licenses.txt")!)
            await using (var to = File.Create(file)) await from.CopyToAsync(to);
            await Launcher.LaunchFileInfoAsync(new FileInfo(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status("The licenses can't be shown: " + e.Message, error: true); }
    }

    void SetPerfectWorld(bool on)
    {
        if (_icons == null) return;
        Sidebar.ForgetPictures();
        InventoryItems.ForgetPictures();
        PwBox.IsChecked = on;
        if (_glove != null) GlovePwBox.IsChecked = on;
        AgentPw.IsChecked = on;
        ListPictures();
        BuildTiles();
    }

    // ------------------------------------------------------------------ viewmodel mode

    /// <summary>Items: single weapons, knives and gloves. Viewmodel: the weapon in an agent's arms, first person.</summary>
    public void SetViewmodel(bool on) => SetWorkspace(on ? 1 : 0);

    static readonly int[] FpsChoices = [24, 25, 30, 50, 60, 120, 144, 240];

    void OnViewChanged()
    {
        var fps = FpsChoices[Math.Clamp(FpsBox.SelectedIndex, 0, FpsChoices.Length - 1)];
        VmSummary.Text = $"FOV {N(FovSlider.Value)}, offset {N(XSlider.Value)} {N(YSlider.Value)} {N(ZSlider.Value)}, "
                         + $"{(HandSwitch.SelectedIndex == 1 ? "left" : "right")} hand, {(CameraSwitch.IsChecked == true ? "camera" : "no camera")}{(CameraSwitch.IsChecked == true && BodySwitch.IsChecked == true ? " and agent" : "")}, {fps} FPS";
        _settings.ViewFov = Math.Round(FovSlider.Value, 2);
        _settings.ViewX = Math.Round(XSlider.Value, 2);
        _settings.ViewY = Math.Round(YSlider.Value, 2);
        _settings.ViewZ = Math.Round(ZSlider.Value, 2);
        _settings.ViewLeft = HandSwitch.SelectedIndex == 1;
        _settings.ViewCamera = CameraSwitch.IsChecked == true;
        _settings.ViewBody = BodySwitch.IsChecked == true;
        BodySwitch.IsEnabled = _settings.ViewCamera;            // without the camera there is nobody to move with
        _settings.ViewFps = fps;
        Stage.Eye = new EyeView((float)FovSlider.Value, (float)XSlider.Value, (float)YSlider.Value, (float)ZSlider.Value, HandSwitch.SelectedIndex == 1);
        QueueSave();
    }

    /// <summary>CS2 console text ("viewmodel_fov 68; viewmodel_offset_x 2.5", also a whole autoexec): the viewmodel values in it,
    /// kept in the game's limits (as the add-on's viewmodel.parse_console).</summary>
    void ApplyConsole(string text)
    {
        var limits = new Dictionary<string, (NumberField Field, double Lo, double Hi)>
        {
            ["viewmodel_fov"] = (FovSlider, 60, 68), ["viewmodel_offset_x"] = (XSlider, -2, 2.5),
            ["viewmodel_offset_y"] = (YSlider, -2, 2), ["viewmodel_offset_z"] = (ZSlider, -2, 2),
        };
        int applied = 0;
        var clamped = new List<string>();
        foreach (var part in text.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var words = part.Replace('"', ' ').Replace('\'', ' ').Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            var name = words[0].ToLowerInvariant();
            if (name is "switchhandsleft") { HandSwitch.SelectedIndex = 1; applied++; continue; }
            if (name is "switchhandsright") { HandSwitch.SelectedIndex = 0; applied++; continue; }
            if (name is "switchhands") { HandSwitch.SelectedIndex = 1 - HandSwitch.SelectedIndex; applied++; continue; }
            if (name == "cl_prefer_lefthanded" && words.Length > 1)
            {
                HandSwitch.SelectedIndex = words[1] is "0" or "false" ? 0 : 1;
                applied++;
                continue;
            }
            if (!limits.TryGetValue(name, out var l) || words.Length < 2
                || !double.TryParse(words[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            if (v < l.Lo || v > l.Hi) clamped.Add(name);
            l.Field.Value = Math.Clamp(v, l.Lo, l.Hi);
            applied++;
        }
        if (applied == 0) { Status("No viewmodel commands found: use viewmodel_fov, viewmodel_offset_x/y/z or cl_prefer_lefthanded", error: true); return; }
        ConsoleBox.Text = "";
        Status((applied == 1 ? "1 console value applied" : $"{applied} console values applied")
               + (clamped.Count > 0 ? "; kept in the game's limits: " + string.Join(", ", clamped) : ""));
    }

    public ViewmodelRequest BuildViewmodelRequest()
    {
        var weapon = BuildRequest() with { Armature = true };
        return new ViewmodelRequest(weapon)
        {
            Gloves = GloveRequest(),
            Agent = (_agent?.Payload as Agent)?.Id ?? "",
            Fov = Math.Round(FovSlider.Value, 2), X = Math.Round(XSlider.Value, 2), Y = Math.Round(YSlider.Value, 2), Z = Math.Round(ZSlider.Value, 2),
            Left = HandSwitch.SelectedIndex == 1,
            Camera = CameraSwitch.IsChecked == true,
            Body = CameraSwitch.IsChecked == true && BodySwitch.IsChecked == true && _clipFinder is { } first && _worldFinder is { } world && _selected?.Skin is { } held ? BodyClips.Json(first, world, held.WeaponKey) : null,
            Sounds = SoundToggle.IsChecked == true,
            Effects = EffectsToggle.IsChecked == true,
            Fps = FpsChoices[Math.Clamp(FpsBox.SelectedIndex, 0, FpsChoices.Length - 1)],
            Clip = _seq.FirstOrDefault()?.Clip ?? "",
            Sequence = IsSequence ? _seq.ToList() : [],
        };
    }

    // ------------------------------------------------------------------ Blender

    LinkStatus? _heard;             // what the log knows

    /// <summary>Looks whether Blender is there. now: not only if no look is under way, which may still be at the port before.</summary>
    async Task RefreshLink(bool now = false)
    {
        while (now && _checking) await Task.Delay(50);
        if (_checking || _sending) return;          // while it imports, Blender answers nothing else
        _checking = true;
        LinkStatus st;
        int port = _link.Port;
        // beside the window's thread: where nobody listens, or something checks the connection, it can take a while
        try { st = await Task.Run(() => _link.Hello()); }
        finally { _checking = false; }
        if (_sending || port != _link.Port) return;
        if (st != _heard)
        {
            _heard = st;
            LiveLog.Note("blender", st.Busy ? $"busy (port {port})" : !st.Connected ? $"nobody answers on port {port}{(st.Problem.Length > 0 ? ": " + st.Problem : "")}"
                : $"Blender {st.BlenderVersion}, add-on {st.AddonVersion}, port {port}{(st.Problem.Length > 0 ? ": " + st.Problem : "")}");
        }
        if (st.Exe.Length > 0) KnowBlender(st.Exe);
        if (st.Focus) ComeToFront();
        var was = _linked;
        if (st.Busy)
        {
            // it is there, but draws or calculates: nothing to report
            LinkText.Text = "Blender is busy";
            _linkState = $"Blender is busy (port {_link.Port}).";
            _settingsWindow?.Refresh();
            return;
        }
        _linked = st.Connected;
        if (!st.Connected)
        {
            LinkText.Text = string.IsNullOrEmpty(st.Problem) ? "Blender not connected" : st.Problem;
            _linkState = $"Not connected. Open Blender with the CS2 Weapon Studio add-on (port {_link.Port}).";
        }
        else if (st.Problem.Length > 0)
        {
            LinkText.Text = st.Problem;
            _linkState = $"Connected to Blender {st.BlenderVersion}. {st.Problem}.";
        }
        else
        {
            LinkText.Text = $"Blender {st.BlenderVersion} connected";
            _linkState = $"Connected to Blender {st.BlenderVersion} with add-on {st.AddonVersion} on port {_link.Port}.";
        }
        ToolTip.SetTip(LinkText, _linkState);
        if (_linked != was)
        {
            if (_ready.Task.IsCompleted) Status(_linked ? $"Connected to Blender {st.BlenderVersion}" : "Blender was closed or the add-on stopped listening");
        }
        _settingsWindow?.Refresh();
        UpdateSendButton();
    }

    /// <summary>Blender's Open CS2 Studio button was clicked while the program runs.</summary>
    void ComeToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Topmost = true;             // Windows only lets a background program take the front for a moment
        Activate();
        Topmost = false;
    }

    const string NoBlender = "Blender isn't connected";

    void UpdateSendButton()
    {
        SendText.Text = _sending ? _vm ? "Building…" : "Importing…" : _ag ? "Send agent to Blender" : _vm ? "Send viewmodel to Blender" : "Send to Blender";
        SendButton.IsEnabled = (_selected != null || _ag) && _linked && !_sending && !(_vm && _selected?.Skin is { IsGloves: true });
        MenuSend.IsEnabled = SendButton.IsEnabled;
        UpdateBatch();
        // why it is grey
        if (!_linked && !_sending) SendStatus.Text = NoBlender;
        else if (SendStatus.Text == NoBlender) SendStatus.Text = "";
        ToolTip.SetTip(SendButton, !_linked ? "Start Blender with the CS2 Weapon Studio add-on"
            : _selected == null && !_ag ? "Pick an item first" : "Ctrl+Enter");
    }

    async Task Send()
    {
        NumberField.Finish();
        var s = _selected?.Skin;
        if (s == null && !_ag || !SendButton.IsEnabled) return;
        _sending = true;
        UpdateSendButton();
        SendStatus.Text = "";
        Status(_ag ? $"Building {AgentName} in Blender…" : _vm ? $"Building the viewmodel with {s!.FullName} in Blender…" : $"Importing {s!.FullName} into Blender…");
        try
        {
            // right after another weapon or agent was picked, what belongs to it may still be on its way
            if (_ag) await RefreshPatchPlaces();
            if (_vm) await RefreshClips();
            if (_selected?.Skin == null && !_ag) { Status("Nothing was sent: the item was closed"); return; }
            var msg = _ag ? await _link.ImportAgent(BuildAgentRequest()) : _vm ? await _link.ImportViewmodel(BuildViewmodelRequest()) : await _link.ImportSkin(BuildRequest());
            SendStatus.Text = msg;
            Status($"{msg} ({DateTime.Now:HH:mm})");
        }
        catch (Exception e)
        {
            SendStatus.Text = "Import failed: " + (e is OperationCanceledException ? "Blender didn't answer in time" : e.Message);
            Status(SendStatus.Text, error: true);
        }
        finally
        {
            _sending = false;
            UpdateSendButton();
        }
    }

    // ------------------------------------------------------------------ keys and settings

    async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var focused = FocusManager?.GetFocusedElement();
        bool typing = focused is TextBox;
        if (!ctrl && StageKey(e, typing)) { e.Handled = true; return; }
        if (ctrl && e.Key == Key.F)
        {
            FocusSearch();
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.Enter)
        {
            e.Handled = true;
            await Send();
        }
        else if (ctrl && !typing && e.Key == Key.Z)
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Redo(); else Undo();
        }
        else if (ctrl && !typing && e.Key == Key.Y)
        {
            e.Handled = true;
            Redo();
        }
        else if (ctrl && !typing && e.Key == Key.C && _selected != null)
        {
            e.Handled = true;
            await CopyLink();
        }
        else if (e.Key == Key.Escape && focused is TextBox box && box != SearchBox) return;
        else if (e.Key == Key.Escape && focused == SearchBox && Here.Query.Length > 0)
        {
            e.Handled = true;
            SearchBox.Text = "";
        }
        else if (e.Key == Key.Escape)
        {
            if (Picking) { GoHome(); BuildTiles(); }
            else if (Here.Query.Length > 0) SearchBox.Text = "";
            else return;
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.V && !typing)
        {
            // an inspect link pasted anywhere outside a text field loads its item
            e.Handled = true;
            await PasteLink();
        }
    }

    void OpenSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show(this);
    }

    public SettingsView SettingsInfo() => new(
        _settings.Cs2Path.Length > 0 ? Cs2Locator.Display(_settings.Cs2Path) : "Not set",
        _catalog != null
            ? $"{Contents(_catalog)} read"
              + (_game?.HasPerfectWorld == true ? "; the Perfect World files are there too." : ".")
            : "The game files aren't read yet.",
        _link.Port, _linkState);

    public async Task ApplyPort(int port)
    {
        _settings.BlenderPort = port;
        if (!TestRun) _settings.Save();
        _link.Port = port;
        await RefreshLink(now: true);
        Status($"Blender port set to {port}");
    }

    public bool OpensLast { get => _settings.OpenLast; set { _settings.OpenLast = value; QueueSave(); } }

    public Task OpenProjectPage() => OpenPage(ProjectUrl);

    async Task OpenPage(string url)
    {
        if (TestRun) return;
        try { await Launcher.LaunchUriAsync(new Uri(url)); }
        catch (Exception e) { Status("The page could not be opened: " + e.Message, error: true); }
    }

    // ------------------------------------------------------------------ for the self-test

    public Task WaitLinked() => RefreshLink(now: true);
    public Task TestSend() => Send();
    public int SlotCount => _slots.Count;
    public Card? Selected => _selected;
    public void TestSetSticker(int slotNumber, Card sticker) { _activeSlot = slotNumber; SetMode(BrowseMode.Stickers); Pick(sticker); }
    public void TestSetCharm(Card charm) { _activeSlot = -1; SetMode(BrowseMode.Charms); Pick(charm); }
    public BrowseMode Mode => _mode;
    public int ActiveSlot => _activeSlot;
    public void TestOpenSlot(int n) { _activeSlot = n; SetMode(BrowseMode.Stickers); UpdatePickHeader(); BuildTiles(); }
    public Card? FindCard(BrowseMode mode, Func<Card, bool> match) => _cards[mode].FirstOrDefault(match);
    public void TestTiles() => BuildTiles();
    public Task TestWatch() => WatchGame();
    public string TestSelected => _selected?.FullName ?? "";
    public int TestFilled => _stickers.Count;
    public bool TestViewmodel => _vm;
    public IReadOnlyList<Control> TestTileRow => _tileRow;
    public bool TestNoting => _noteTimer.IsEnabled;
    public string TestTileClick => $"waiting {_tileClick != null}, timer {_tileTimer.IsEnabled}";
    public string TestStateJson() => System.Text.Json.JsonSerializer.Serialize(State(), StateJson.Default.ItemState);
    public void TestRestore(ItemState s) => Restore(s);
    public void TestPlaceCharm(double x, double y, double z) { if (_charm?.Payload is Charm c) { _charmPlacement = new CharmRequest(c.Id, _charmPattern, x, y, z); Changed(); } }
    public bool TestReading => _pendingLink != null;
    public string? Selected3D => StageShown ? $"{_selected?.FullName}{(_vm ? $" in the arms with {_glove?.FullName ?? "the agent's gloves"}" : "")}{(_charm != null && TakesCharm ? $", {_charm.Name}" : "")}, {_stickers.Count} stickers" : null;
    public (int Back, int Forward) TestSteps() => (_past.Count, _future.Count);
    public void TestPlace(int slot, double x, double y, double turn) { if (_stickers.TryGetValue(slot, out var p)) { SetPick(slot, p with { OffsetX = x, OffsetY = y, Rotation = turn }); SyncStage(); } }
    public void TestSidebar() => BuildSidebar();
    public IReadOnlyList<Card> FindCards(BrowseMode mode) => _cards[mode];
    public void TestFilter(string category, string weapon) => SetFilter(category, weapon);
    public void TestCompact(bool on) => SetCompact(on);
    public SettingsWindow TestSettings() { OpenSettings(); return _settingsWindow!; }
    public void TestRarity(string rarity) { Here.Rarity = rarity; FillRarityBox(); ApplyFilter(); }
    public void TestGloveEditor() { ShowGloveEditor(); BuildTiles(); }
    public void TestOpenCharms() { _activeSlot = -1; SetMode(BrowseMode.Charms); BuildTiles(); }
    public void TestClearRarities() { Here.Rarity = ""; FillRarityBox(); ApplyFilter(); }
    public void TestSearch(string text) { SearchBox.Text = Here.Query = text; ApplyFilter(); }
}
