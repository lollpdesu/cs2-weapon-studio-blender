using Avalonia.Controls;
using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.Ui;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>The Agents tab: a whole agent with patches, something in their hands and the animations other players see.</summary>
public partial class MainWindow
{
    bool _ag;                                                                  // the Agents tab; _vm is on as well: it has a weapon, gloves and clips too
    readonly Card?[] _patches = new Card?[3];
    int _activePatch;                                                          // the place a patch is being picked for
    List<(int Slot, string Name)> _patchPlaces = new();                        // where the agent takes patches
    string _patchPlacesOf = "";
    readonly Dictionary<int, Card> _patchBy = new();
    WorldClips? _worldFinder;
    List<WorldClip> _worldClips = new();
    readonly ClipPicker _clipPicker = new();
    readonly List<SeqEntry>[] _seqOf = [new(), new(), new()];                         // what Viewmodel and Agents play, while the other one is open

    int Workspace => _ag ? 2 : _vm ? 1 : 0;

    /// <summary>The list one starts from: the items, or in the Agents tab the agents.</summary>
    BrowseMode Home => _ag && !_in3D ? BrowseMode.Agents : BrowseMode.Skins;
    void GoHome() => SetMode(Home);
    /// <summary>Something is being picked for a tile.</summary>
    bool Picking => _mode != Home || _pickWeapon;

    Agent? AgentOfStage => _agent?.Payload as Agent ?? _catalog?.Agents.FirstOrDefault(a => a.Model.EndsWith("ctm_sas/ctm_sas.vmdl")) ?? _catalog?.Agents.FirstOrDefault();
    string AgentName => (_agent?.Payload as Agent)?.Name ?? "Default CT";

    void InitAgents()
    {
        MainColumn.Children.Add(_clipPicker);
        AgentClip.Click += (_, _) => _clipPicker.Open(AgentClip, _worldClips, SelectedClip?.Clip ?? "", false, UseClip);
        SeqPick.Click += (_, _) => _clipPicker.Open(SeqPick, _worldClips, SelectedClip?.Clip ?? "", true, UseClip);
        AgentPw.IsCheckedChanged += (_, _) => { if (_catalog == null) return; ListPictures(); BuildTiles(); };
        AgentKit.SelectionChanged += (_, _) => { ShowKit(); Changed(); };
        AgentWires.SelectionChanged += (_, _) => { ShowKit(); Changed(); };
        AgentFps.SelectionChanged += (_, _) => { if (AgentFps.SelectedIndex >= 0) FpsBox.SelectedIndex = AgentFps.SelectedIndex; };
        FpsBox.SelectionChanged += (_, _) => AgentFps.SelectedIndex = FpsBox.SelectedIndex;
        LookFront.Click += (_, _) => Stage.LookFrom(MathF.PI / 2, 0.03f);
        LookBack.Click += (_, _) => Stage.LookFrom(-MathF.PI / 2, 0.03f);
        LookFace.Click += (_, _) => Stage.LookAtFace();
        LookFace.IsVisible = LookFront.IsVisible = LookBack.IsVisible = false;
    }

    /// <summary>Another animation for the selected block.</summary>
    void UseClip(WorldClip c)
    {
        if (SelectedClip is not { } e || e.Clip == c.Name) return;
        _seq[_seqSel] = e with { Clip = c.Name, Path = c.Path, CutStart = 0, CutEnd = 0 };
        SeqChanged(restart: _seq.Count == 1);
    }

    /// <summary>The agent wears the defuse kit: while one of the animations defuses the bomb, always or never. Only the CTs have one.</summary>
    bool KitWorn => _ag && AgentOfStage?.Team == "ct" && AgentKit.SelectedIndex switch { 1 => true, 2 => false, _ => _seq.Any(e => Defusing.Is(e.Path)) };

    void ShowKit()
    {
        AgentKit.IsVisible = AgentKitLabel.IsVisible = AgentOfStage?.Team == "ct";
        Stage.Kit = KitWorn;
        Stage.Wires = AgentWires.SelectedIndex > 0 ? AgentWires.SelectedIndex - 1 : KitWorn ? Defusing.BlueGreen : Defusing.BlueYellow;
        if (StageShown) Stage.Wake();
    }

    void AddWorldClip() => _clipPicker.Open(SeqAdd, _worldClips, "", true, c => { _clipPicker.IsOpen = false; InsertClip(_seqSel + 1, new SeqEntry(c.Name, c.Path)); });

    /// <summary>0: single items. 1: first person, the weapon in an agent's arms. 2: the whole agent.</summary>
    public void SetWorkspace(int to)
    {
        if (ModeSwitch.SelectedIndex != to) ModeSwitch.SelectedIndex = to;
        MenuItems.IsChecked = to == 0;
        MenuViewmodel.IsChecked = to == 1;
        MenuAgents.IsChecked = to == 2;
        if (to == Workspace) return;
        _seqOf[SeqPlace] = _seq;
        _vm = to > 0;
        _ag = to == 2;
        GlitterSize.SelectedIndex = to == 1 ? 1 : 0;
        _seq = _seqOf[SeqPlace];
        _seqSel = 0;
        _clipKey = "";
        // the clips of the other one don't fit this skeleton
        Stage.SetSequence([], SeqFps);
        _clipPicker.IsOpen = false;
        _editGloves = false;
        _pickWeapon = false;
        VmBar.IsVisible = to == 1;
        AgentBar.IsVisible = _ag;
        AgentFps.SelectedIndex = FpsBox.SelectedIndex;
        ShowClipTools();
        if (_vm && _selected?.Skin is { IsGloves: true })
        {
            // gloves are the arms' gloves, not their weapon
            SetGlove(_selected, WearSlider.Value, (int)SeedBox.Value, WearLock.IsChecked == true);
            _selected = null;
        }
        if (_vm && _selected?.Skin is { } had && !Holds(had)) _selected = null;      // the defuse kit is worn, not held
        if (!_ag && _in3D && _selected == null) Set3D(false);
        // the list doesn't stay where there is nothing to hold
        if (_places[BrowseMode.Skins] is var at && (at.Category == "Gloves" || _vm && at.Weapon.Length > 0 && _held.GetValueOrDefault((at.Category, at.Weapon)) - (_ag && _eggs.Contains((at.Category, at.Weapon)) ? 1 : 0) <= 0)) (at.Category, at.Weapon) = ("All", "");
        if (_mode != Home) GoHome();
        if (_selected != null) Select(_selected);
        else ShowEmptyWeapon();
        BuildSidebar();
        ApplyFilter();
        BuildTiles();
        UpdateSendButton();
        _ = RefreshPatchPlaces();
        _ = RefreshClips();
    }

    // ------------------------------------------------------------------ patches

    /// <summary>Reads where the agent takes patches: from the materials, the names from the model.</summary>
    async Task RefreshPatchPlaces()
    {
        if (!_ag || AgentOfStage is not { } a || Stage.Loader is not { } loader || a.Model == _patchPlacesOf) return;
        try
        {
            var places = await Worker.Run(() => loader.PatchPlaces(a.Model));
            if (AgentOfStage?.Model != a.Model) return;
            (_patchPlaces, _patchPlacesOf) = (places, a.Model);
            BuildTiles();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Status("The places for patches could not be read: " + e.Message, error: true); }
    }

    bool TakesPatch(int slot) => _patchPlaces.Any(p => p.Slot == slot);
    string PatchName(int slot) => _patchPlaces.FirstOrDefault(p => p.Slot == slot).Name ?? $"Patch {slot + 1}";

    /// <summary>The patches the agent wears, as materials with commas between them.</summary>
    string PatchesOfStage() => string.Join(',', Enumerable.Range(0, 3).Select(i => TakesPatch(i) && _patches[i]?.Payload is Patch p ? p.Vmat : ""));

    void OpenPatch(int slot)
    {
        _activePatch = slot;
        SetMode(BrowseMode.Patches);
        UpdatePickHeader();
        MarkCurrent();
        BuildTiles();
    }

    void PutPatch(Card card)
    {
        _patches[_activePatch] = card;
        Settings.Remember(_settings.RecentPatches, ((Patch)card.Payload).Id);
        QueueSave();
        // on to the next empty place; with the 3D view open one wants to see it
        var next = _in3D ? -1 : _patchPlaces.Select(p => p.Slot).Where(s => _patches[s] == null).DefaultIfEmpty(-1).First();
        if (next < 0) GoHome();
        else { _activePatch = next; UpdatePickHeader(); MarkCurrent(); }
        BuildTiles();
    }

    // ------------------------------------------------------------------ to Blender

    ImportRequest? GloveRequest() => _glove?.Skin is not { } g ? null : new ImportRequest(g.DefIndex, g.PaintIndex, Math.Round(GloveWearField.Value, 9), (int)GloveSeedBox.Value)
    {
        Uncapped = GloveLock.IsChecked != true,
        GloveResolution = GloveBakeBox.SelectedIndex switch { 0 => 512, 2 => 2048, _ => 1024 },
        PerfectWorld = GlovePwRow.IsVisible && GlovePwBox.IsChecked == true,
    };

    public AgentRequest BuildAgentRequest() => new(AgentOfStage?.Id ?? "", AgentName.Split(" | ")[0])
    {
        Weapon = _selected?.Skin is { IsGloves: false } ? BuildRequest() with { Armature = true } : null,
        Gloves = GloveRequest(),
        Patches = Enumerable.Range(0, 3).Select(i => TakesPatch(i) && _patches[i]?.Payload is Patch p ? p.Material : "").ToArray(),
        PerfectWorld = AgentPw.IsVisible && AgentPw.IsChecked == true,
        Fps = FpsChoices[Math.Clamp(FpsBox.SelectedIndex, 0, FpsChoices.Length - 1)],
        Sounds = SoundToggle.IsChecked == true,
        Effects = EffectsToggle.IsChecked == true,
        Sequence = _seq.ToList(),
        Arranged = IsSequence,
        Library = _worldClips.Where(c => c.Other.Length == 0).ToList(),
        Wires = AgentWires.SelectedIndex - 1,
        Kit = AgentKit.SelectedIndex switch { 1 => "always", 2 => "never", _ => "defusing" },
    };

    // ------------------------------------------------------------------ tiles

    void AgentTiles()
    {
        var agent = Next("whole agent", () => NewTile(() => { SetMode(BrowseMode.Agents); BuildTiles(); }, () => { _agent = null; _ = RefreshPatchPlaces(); BuildTiles(); }));
        Show(agent, "Agent", _agent, _mode == BrowseMode.Agents, "Default CT", _agent == null ? "Click to pick an agent" : null);
        foreach (var slot in Enumerable.Range(0, 3))
        {
            if (!TakesPatch(slot)) continue;
            var t = Next($"patch {slot}", () => NewTile(() => OpenPatch(slot), () => { _patches[slot] = null; BuildTiles(); }));
            Show(t, PatchName(slot), _patches[slot], _mode == BrowseMode.Patches && _activePatch == slot, "No patch");
        }
        var weapon = Next("their weapon", () => NewTile(PickWeapon, CloseItem));
        weapon.Doubled = _selected != null ? () => ShowProperties(false) : null;
        Show(weapon, "Weapon", _selected, _pickWeapon || !_in3D && _mode == BrowseMode.Skins, "Nothing",
            _selected != null ? "Click to pick another item, double-click for its properties" : "A weapon, a knife, a grenade or the bomb. Click to pick it");
        var gloves = Next("their gloves", () => NewTile(() => { SetMode(BrowseMode.Gloves); BuildTiles(); }, () => { _glove = null; if (_editGloves) ShowWeaponEditor(); BuildTiles(); }));
        gloves.Doubled = _glove != null ? () => ShowProperties(true) : null;
        Show(gloves, "Gloves", _glove, _mode == BrowseMode.Gloves || _editGloves && !Picking, "The agent's own",
            _glove != null ? "Click to pick other gloves, double-click for their properties" : "Empty: the agent's own");
        if (TakesStickers) Line("after the arms");
        int sewn = _patchPlaces.Count(p => _patches[p.Slot] != null);
        AgentSummary.Text = AgentName + (_selected?.Skin is { } s ? $" with {s.FullName}" : "") + (sewn > 0 ? sewn == 1 ? ", 1 patch" : $", {sewn} patches" : "");
    }

    /// <summary>The line above the Send button when the hands are empty.</summary>
    string AgentSummaryText()
    {
        int sewn = _patchPlaces.Count(p => _patches[p.Slot] != null);
        var parts = new List<string>();
        if (sewn > 0) parts.Add(sewn == 1 ? "1 patch" : $"{sewn} patches");
        if (_seq.Count > 0) parts.Add(_seq.Count > 1 ? $"{_seq.Count} animations" : _seq[0].Clip);
        if (_glove?.Skin is { } g) parts.Add(g.FullName);
        return string.Join(", ", parts);
    }

    // ------------------------------------------------------------------ animations

    /// <summary>The third-person clips for what is in the hands.</summary>
    async Task RefreshWorldClips()
    {
        if (_worldFinder is not { } finder) return;
        string Key() => _selected?.Skin is { IsGloves: false } s ? s.IsPet ? $"{s.WeaponKey} {PetAge}" : s.WeaponKey : "";
        var key = Key();
        if (_clipKey == "agent " + key && _worldClips.Count > 0) return;
        try
        {
            var (pet, age) = (PetHere?.WeaponKey, PetAge);
            var list = await Worker.Run(() => pet != null ? PetClips.Held(_game!, pet, age, true) : finder.Find(key));
            if (!_ag || Key() != key) return;
            TakeClips(list, "agent " + key, WorldClips.First);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Status("Could not read the animations: " + e.Message, error: true); }
    }

    public ClipPicker TestPicker => _clipPicker;
    public IReadOnlyList<WorldClip> TestWorldClips => _worldClips;
    public IReadOnlyList<(int Slot, string Name)> TestPatchPlaces => _patchPlaces;
    public BrowseMode TestMode => _mode;
    public bool TestTakesStickers => TakesStickers;
    public string TestWorldFor => _clipKey.StartsWith("agent ") ? _clipKey[6..] : "-";
    public IReadOnlyList<Card> TestShown => _shown;
    public int TestActivePatch => _activePatch;
    public void TestPickWeapon() => PickWeapon();
    public int TestMode2 => Workspace;
    public void TestUseClip(string name) => UseClip(_worldClips.First(c => c.Name == name));
    public void TestSetSequence(string name) { _seq = [new SeqEntry(name, PathOf(name))]; _seqSel = 0; SeqChanged(); }
    public string TestPatchIds => string.Join(',', _patches.Select(p => (p?.Payload as Patch)?.Id ?? 0));
    public List<Card> TestShownAgents => _cards[BrowseMode.Agents];
    public void TestAgent(Card c) { _agent = c; _ = RefreshPatchPlaces(); BuildTiles(); }
    public void TestPickPatch(int slot) => OpenPatch(slot);
    public bool TestAgentPw { get => AgentPw.IsChecked == true; set => AgentPw.IsChecked = value; }
    public void TestPatch(int slot, int id) { _patches[slot] = _patchBy.GetValueOrDefault(id); BuildTiles(); }
}
