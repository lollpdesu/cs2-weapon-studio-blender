using CS2WeaponStudio.Game;
using CS2WeaponStudio.Link;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio;

/// <summary>Chickens, chicks and eggs: their age, the number their look follows from, and their animations, which also play while they are by themselves (the Items tab).</summary>
public partial class MainWindow
{
    Skin? PetHere => _selected?.Skin is { IsPet: true } s ? s : null;
    /// <summary>One of them by itself, with animations of its own.</summary>
    bool PetAlone => !_vm && PetHere is { } s && Pets.Moves(s.WeaponKey);
    /// <summary>The 3D view plays clips.</summary>
    bool Plays => _vm || PetAlone;
    int PetAge => PetHere is { } s ? Pets.StageOf(s.WeaponKey, AgeBox.SelectedIndex == 1) : 0;
    /// <summary>What it wears (0: nothing).</summary>
    int PetHat => PetHere is { } s && Pets.Wears(s.WeaponKey) ? Math.Max(0, HatBox.SelectedIndex) : 0;
    /// <summary>Which of the three kept sequences this is: the viewmodel's, the agents' or that of a pet by itself.</summary>
    int SeqPlace => Workspace == 0 ? 2 : Workspace - 1;
    /// <summary>What an agent can hold here; for an egg there is nothing in third person.</summary>
    bool Holds(Skin s) => s.IsHeld && !(_ag && Pets.BreedOf(s.WeaponKey) == "egg");

    void InitPets()
    {
        HatBox.ItemsSource = Pets.Hats.Select(h => h.Name).Prepend("None").ToList();
        HatBox.SelectedIndex = 0;
        HatBox.SelectionChanged += (_, _) =>
        {
            if (PetHere == null) return;
            RefreshSummary();
            SyncStage();
        };
        AgeBox.SelectionChanged += (_, _) =>
        {
            if (PetHere == null) return;
            RefreshSummary();
            SyncStage();
            _ = RefreshClips();
        };
    }

    /// <summary>The rows of the editor that only these have.</summary>
    void ShowPetRows(Skin s)
    {
        bool varies = s.IsPet && Pets.Varies(s.WeaponKey);
        AgeRow.IsVisible = s.IsPet && Pets.Grows(s.WeaponKey);
        HatRow.IsVisible = s.IsPet && Pets.Wears(s.WeaponKey);
        PatternRow.IsVisible = !s.IsVanilla || varies;
        PatternLabel.Text = StageSeed.Label = varies ? "Look" : "Pattern";
        Avalonia.Controls.ToolTip.SetTip(PatternLabel, varies ? "The game makes each of them a little different: how it is built and the shade of its colours follow from this number" : null);
    }

    int? _seedAside;                    // the pattern of the skin before the chickens

    /// <summary>A newly picked chicken starts with the number its picture has; a skin after it gets its pattern back.</summary>
    void StartLook(Skin s)
    {
        if (s.IsPet)
        {
            if (!Pets.Varies(s.WeaponKey)) return;
            _seedAside ??= (int)SeedBox.Value;
            SeedBox.Value = Pets.OwnLook(s.WeaponKey);
        }
        else if (_seedAside is { } before) (SeedBox.Value, _seedAside) = (before, null);
    }

    string PetSummary(Skin s) => string.Join(", ", new[] { Pets.Grows(s.WeaponKey) ? PetAge == Pets.Pullet ? "young" : "grown up" : "", Pets.Varies(s.WeaponKey) ? $"look {(int)SeedBox.Value}" : "", PetHat > 0 ? Pets.Hats[PetHat - 1].Name.ToLowerInvariant() : "" }.Where(x => x.Length > 0));

    /// <summary>What the 3D view shows of it.</summary>
    SceneRequest PetRequestOfStage(Skin s) => new(s.WeaponKey, 0, (int)SeedBox.Value, 0, false, false)
    {
        Age = PetAge, Hat = PetHat, Viewmodel = PetAlone ? new ViewmodelSetup("", _seq.FirstOrDefault()?.Path ?? "") { World = true } : ViewmodelOfStage(),
    };

    /// <summary>The buttons of the clip bar and around the view that fit what is shown.</summary>
    void ShowClipTools()
    {
        bool alone = PetAlone;
        FreeCamera.IsVisible = SeqClip.IsVisible = _vm && !_ag;
        SeqPick.IsVisible = _ag || alone;
        LookTop.IsVisible = !_ag;
        LookFace.IsVisible = _ag;
        LookFront.IsVisible = LookBack.IsVisible = _ag || alone;
        EffectsToggle.IsVisible = PetHere == null;
    }

    /// <summary>The animations of a pet by itself.</summary>
    async Task RefreshPetClips()
    {
        if (PetHere is not { } s || _game is not { } game) return;
        int age = PetAge;
        var key = $"pet {(Pets.Grows(s.WeaponKey) ? "hen" : Pets.BreedOf(s.WeaponKey))} {age}";
        if (_clipKey == key && _worldClips.Count > 0) return;
        try
        {
            var list = await Worker.Run(() => PetClips.Alone(game, s.WeaponKey, age));
            if (!PetAlone || PetHere?.WeaponKey != s.WeaponKey || PetAge != age) return;
            TakeClips(list, key, WorldClips.First);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Status("Could not read the animations: " + e.Message, error: true); }
    }

    /// <summary>A new list of animations: the sequence goes on with those of the same name.</summary>
    void TakeClips(List<WorldClip> list, string key, Func<IReadOnlyList<WorldClip>, string> first)
    {
        bool counting = _noteTimer.IsEnabled;
        _worldClips = list;
        _clips = list.Select(c => (c.Name, c.Path)).ToList();
        var by = list.ToDictionary(c => c.Name, c => c.Path);
        // (one that was saved under another name is still the same file)
        _seq = _seq.Select(e => by.ContainsKey(e.Clip) ? e : e with { Clip = list.FirstOrDefault(c => c.Path == e.Path)?.Name ?? "" }).Where(e => by.ContainsKey(e.Clip)).Select(e => e with { Path = by[e.Clip] }).ToList();
        if (_seq.Count == 0) _seq.Add(new SeqEntry(first(list), by.GetValueOrDefault(first(list), "")));
        _seqSel = Math.Clamp(_seqSel, 0, _seq.Count - 1);
        _clipKey = key;
        _clipPicker.Update(list);
        SeqChanged();
        SyncStage();
        if (!counting) Absorb();
    }

    /// <summary>What Blender needs to know about it.</summary>
    PetRequest? PetForBlender() => PetHere is not { } s ? null : new PetRequest(s.WeaponKey, PetAge)
    {
        Hat = PetHat > 0 ? Pets.Hats[PetHat - 1].Key : "",
        Fps = FpsChoices[Math.Clamp(FpsBox.SelectedIndex, 0, FpsChoices.Length - 1)],
        Sounds = SoundToggle.IsChecked == true,
        Sequence = PetAlone ? _seq.ToList() : [],
        Arranged = PetAlone && IsSequence,
    };

    public int TestAge { get => AgeBox.SelectedIndex; set => AgeBox.SelectedIndex = value; }
    public int TestHat { get => HatBox.SelectedIndex; set => HatBox.SelectedIndex = value; }
    public bool TestPlays => Plays;
    public void TestUseClip(WorldClip c) => UseClip(c);
}
