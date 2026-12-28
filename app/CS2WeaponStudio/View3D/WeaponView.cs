using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CS2WeaponStudio.View3D;

/// <summary>A sticker in the view. Code names its tile (a slot number, or a code of the window for extra stickers); the offsets
/// and the rotation are the custom placement, as inspect links have them.</summary>
public sealed record ViewSticker(int Code, int Id, string Material, SlotPlace Slot, double OffsetX, double OffsetY, double Rotation, double Wear, bool PerfectWorld);

/// <summary>A slot without a sticker.</summary>
public sealed record FreeSlot(int Code, SlotPlace Slot);

/// <summary>The 3D view: the item under studio light. Drag turns it, the wheel zooms, stickers are dragged over the surface and
/// turned by the dots on their corners. It draws a new frame on every refresh of the screen.</summary>
public sealed partial class WeaponView : OpenGlControlBase, ICustomHitTest
{
    const float Fov = 24 * MathF.PI / 180;

    readonly ConcurrentQueue<Action<Renderer>> _todo = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    Renderer? _renderer;
    Func<int, bool>? _formats;
    SceneLoader? _loader;
    Game.Catalog? _catalog;
    CancellationTokenSource? _load;
    SceneRequest? _request;
    SceneData? _scene;                              // the one picking works on
    SceneRequest? _shown;                           // what it was made for
    string _reading = "";                           // the key of the scene that is being read
    int _pendingStickers;
    double _last;
    readonly double[] _frames = new double[240];
    int _frameCount;

    // camera: where it is and where it glides to
    float _yaw, _pitch, _zoom = 1, _toYaw = 0.12f, _toPitch = 0.10f, _toZoom = 1;
    Vector3 _pan, _toPan;
    bool _first = true;

    List<ViewSticker> _stickers = new();
    List<FreeSlot> _free = new();
    readonly List<StickerPlace> _places = new();
    readonly List<OutlinePlace> _outlines = new();
    readonly HashSet<string> _loadingStickers = new();
    int _selected;                                  // 0: none
    int _hover, _hoverHandle;
    float _fade;                                    // of the outlines, while the pointer is over the view
    bool _over;

    enum Drag { None, Orbit, Pan, Move, Turn, Press, Charm }
    Drag _drag;
    Point _from;
    Vector2 _grab;
    float _turnFrom;
    double _turnStart;
    int _pressFree;
    double _pressTime;

    public WeaponView()
    {
        Focusable = true;
        ClipToBounds = true;
        _rest.Tick += (_, _) => { _rest.Stop(); if (IsEffectivelyVisible) RequestNextFrameRendering(); };
    }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    // ------------------------------------------------------------------ what it shows

    /// <summary>A sticker was moved or turned: code, offsets, rotation, and whether the drag ended.</summary>
    public event Action<int, double, double, double, bool>? StickerMoved;
    public event Action<int>? SelectionChanged;
    public event Action<int>? FreeSlotClicked;
    public event Action<string>? StatusChanged;
    /// <summary>The graphics card can't show the view.</summary>
    public event Action<string>? Failed;

    public float Wear { get; set; } = 0.1f;
    public float GloveWear { get; set; } = 0.15f;
    /// <summary>The first-person camera: viewmodel_fov, offsets and the hand.</summary>
    public EyeView Eye { get; set; } = new(68, 2.5f, 0, -1.5f, false);
    /// <summary>The viewmodel's sequence as it lies on the timeline, the time shown and whether it runs.</summary>
    public SeqPlan? Plan => _scene?.Viewmodel?.Plan;
    public double Time => _scene?.Viewmodel?.Time ?? 0;
    public bool Playing => _scene?.Viewmodel?.Playing ?? false;
    /// <summary>The sequence on the timeline changed (its clips are read by now).</summary>
    public event Action? PlanChanged;
    IReadOnlyList<SeqEntry> _entries = [];
    double _fps = 30;
    public bool ShowSlots { get; set; } = true;
    /// <summary>0: lit; 1 base colour, 2 roughness, 3 metalness, 4 normal map, as the textures hold them.</summary>
    public int Map { get; set; }
    /// <summary>The game draws the glitter of skins, stickers and charms finer in first person (2.5 to 1.75 repeats) than when the item is
    /// inspected or seen from outside.</summary>
    public bool SmallFlakes { get; set; }
    /// <summary>Something on screen has glitter that comes in two sizes.</summary>
    public bool HasGlitter { get; private set; }
    public event Action? GlitterChanged;
    readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> _glittering = new();

    void LookForGlitter()
    {
        static bool Any(List<MaterialData> l) { foreach (var m in l) if (m.Sfx.Y != 0 && m.Glitter.Length > 0) return true; return false; }
        bool on = _charmShown is { } c && (Any(c.Draw.Materials) || c.Slab is { } s && s.Glitters);
        if (!on && _scene != null) foreach (var d in _scene.Draws) if (on = Any(d.Materials)) break;
        if (!on) foreach (var s2 in _stickers) if (on = _glittering.GetValueOrDefault(KeyOf(s2))) break;
        if (on == HasGlitter) return;
        HasGlitter = on;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => GlitterChanged?.Invoke());
    }

    public bool HasScene => _scene != null;
    public int Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; SelectionChanged?.Invoke(value); }
    }

    /// <summary>Frames per second over the last second or so, and the longest time between two of them in milliseconds.</summary>
    public (double Fps, double Worst) FrameRate()
    {
        int n = Math.Min(_frameCount, 120);
        if (n < 2) return (0, 0);
        double sum = 0, worst = 0;
        for (int i = 0; i < n; i++)
        {
            var t = _frames[(_frameCount - 1 - i + _frames.Length * 2) % _frames.Length];
            sum += t;
            worst = Math.Max(worst, t);
        }
        return (n / sum, worst * 1000);
    }

    /// <summary>Starts drawing again after the view was hidden.</summary>
    public void Wake()
    {
        _rest.Stop();
        if (_renderer != null) RequestNextFrameRendering();
    }

    public string Info => _renderer is { } r ? $"{r.Name}, picture scale {r.Scale:0.00}" : "";

    Game.GameFiles? _game;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Game.LookData?> _looks = new();
    string _look = Game.GameLook.Standard;

    /// <summary>How the picture is finished: a GameLook's name. Always the game's basic look so far; the maps' ones are for the map
    /// import.</summary>
    public string Look
    {
        get => _look;
        set { if (_look == value) return; _look = value; LoadLook(); Wake(); }
    }

    void LoadLook()
    {
        if (_game is not { } game) return;
        var look = Game.GameLook.Find(_look);
        _ = Worker.Run(() =>
        {
            try
            {
                var d = _looks.GetOrAdd(look.Name, _ => Game.LookData.Read(game, look));
                _todo.Enqueue(r => { if (Game.GameLook.Find(_look) == look) r.SetLook(d); });
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Say($"The look of {look.Name} can't be read: {e.Message}"); }
        });
    }

    bool _renew;            // the game files changed: what lies on the card may be out of date
    Gl? _gl;

    public void Open(Game.GameFiles game, Game.Catalog catalog)
    {
        _renew = _loader != null && _renderer != null;
        _catalog = catalog;
        _game = game;
        _looks.Clear();
        _sounds = new Game.WeaponSounds(game);
        LoadLook();
        _loader = new SceneLoader(game, catalog, f => _formats?.Invoke(f) ?? false, k => _renderer?.Has(k) == true);
        if (_renew) { Wake(); return; }         // everything is read again with the next picture
        if (_request is { } r) { _request = null; Show(r with { Wear = Wear }); }
        LoadExtras();
        if (_charm is { } c) SetCharm(c);
    }

    public SceneLoader? Loader => _loader;
    internal string TestCaches => $"{_loader?.TestMemory}, clips {(_scene?.Viewmodel?.TestClips ?? default) switch { var (n, b) => $"{n} with {b >> 20} MB" }}";

    /// <summary>Shows an item. The current picture stays until the new one is complete.</summary>
    public void Show(SceneRequest? r)
    {
        if (r == null) { _request = null; _reading = ""; _load?.Cancel(); return; }
        var old = _request;
        _request = r;
        Wear = r.Wear;
        if (_loader == null || _formats == null || _renderer is not { } card || old?.Key == r.Key && (_scene != null || _reading == r.Key)) return;
        _load?.Cancel();
        _load = new CancellationTokenSource();
        var ct = _load.Token;
        _began = _clock.Elapsed.TotalSeconds;
        // only the pattern changed: the mesh and the textures stay, the finish is placed and baked anew
        if (_scene is { Bakes.Count: > 0 } && _shown != null && (_shown with { Seed = r.Seed, Wear = r.Wear, Viewmodel = SameButSeed(_shown.Viewmodel, r.Viewmodel) }).Equals(r))
        {
            _shown = r;
            _ = Worker.Run(() =>
            {
                try
                {
                    var b = _loader.Rebake(r);
                    if (!ct.IsCancellationRequested) _todo.Enqueue(x => x.SetBakes(b));
                }
                catch (Exception e) when (e is not OutOfMemoryException) { Say("The pattern could not be read: " + e.Message); }
            }, ct);
            return;
        }
        bool world = r.Viewmodel is { World: true }, was = _shown?.Viewmodel is { World: true };
        // an agent keeps the view when something else is put in their hands, or somebody else stands there
        bool other = _shown == null || world != was || !world && (_shown.WeaponKey != r.WeaponKey || _shown.Legacy != r.Legacy || (_shown.Viewmodel == null) != (r.Viewmodel == null));
        _reading = r.Key;
        LiveLog.Note("3d", "reading " + r.Key);
        if (IsEffectivelyVisible && !Worker.Busy)
        {
            // .NET cleans up by itself after every 16 MB, and would do it in the middle of the loading or right behind it, when the view
            // has the most to do. Now it costs a millisecond, and the 16 MB last until everything is there
            GC.Collect(0, GCCollectionMode.Forced, blocking: false);
            _allocated = GC.GetAllocatedBytesForCurrentThread();
        }
        card.BeginReading();
        _ = Worker.Run(() =>
        {
            bool sent = false;
            try
            {
                var s = _loader.Build(r, ct);
                if (ct.IsCancellationRequested) return;
                sent = true;
                // another card by now (the context was made anew): it gets its own, this one lacks what the old one had already
                _todo.Enqueue(x => { if (x == card) x.SetScene(s); card.EndReading(); });
                Dispatcher.UIThread.Post(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    _reading = "";
                    s.Viewmodel?.Follow(_scene?.Viewmodel);
                    _scene = s;
                    _shown = r;
                    if (r.Viewmodel != null) SetSequence(_entries, _fps);
                    if (other) ResetView();
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is not OutOfMemoryException) { LiveLog.Problem("3d", e.ToString()); Say("The 3D view can't show this item: " + e.Message); }
            finally { if (!sent) card.EndReading(); }
        });
    }

    static ViewmodelSetup? SameButSeed(ViewmodelSetup? a, ViewmodelSetup? b) => a == null || b == null ? a : a with { GloveSeed = b.GloveSeed, GloveWear = b.GloveWear, Clip = b.Clip };

    /// <summary>Plays these clips. restart: from the beginning, else on from where it is.</summary>
    public void SetSequence(IReadOnlyList<SeqEntry> entries, double fps, bool restart = false)
    {
        _entries = entries;
        _fps = fps;
        if (_scene?.Viewmodel is not { } vm || entries.Count == 0 || entries.Any(e => !vm.Fits(e.Path))) return;
        if (restart) vm.Time = 0;
        if (entries.All(e => vm.Has(e.Path))) { Use(vm, entries, fps); return; }
        _ = Worker.Run(() =>
        {
            foreach (var e in entries)
                try { vm.Load(e.Path); }
                catch (Exception x) when (x is not OutOfMemoryException)
                {
                    // not while another item is on its way: the clips are already meant for that one
                    Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_entries, entries) && _scene?.Viewmodel == vm && _reading.Length == 0) StatusChanged?.Invoke($"The clip {e.Clip} can't be played: {x.Message}"); });
                }
            Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_entries, entries)) Use(vm, entries, fps); });
        });
    }

    void Use(Viewmodel vm, IReadOnlyList<SeqEntry> entries, double fps)
    {
        vm.Use(SeqPlan.Make(entries.Where(e => vm.Has(e.Path)).Select(e => (e, vm.Load(e.Path))), fps));
        if (_sounds is { } s && vm.Plan is { } plan)
            s.Prepare(plan.Cues.Where(c => c.Cue.Kind == CueKind.Sound).Select(c => c.Cue.Name).Concat(plan.Cues.Any(c => c.Cue.Kind == CueKind.Shot) && ShotOf(s) is { } shot ? [shot] : []));
        PlanChanged?.Invoke();
        Wake();
    }

    // ------------------------------------------------------------------ what the clips sound like

    Game.WeaponSounds? _sounds;
    readonly Audio.Mixer _mixer = new();
    bool _soundOn = true;

    public bool SoundOn { get => _soundOn; set { _soundOn = value; if (!value) _mixer.Stop(); } }
    /// <summary>0 to 1.</summary>
    public float SoundVolume { get => _mixer.Volume; set => _mixer.Volume = value; }
    public Audio.Mixer TestMixer => _mixer;

    string? ShotOf(Game.WeaponSounds s) => _shown is { } r && _catalog?.ClassOf(r.WeaponKey) is { } weapon ? s.Shot(weapon) : null;

    void Sounds()
    {
        if (_renderer?.Current?.Viewmodel is not { Happened: { Count: > 0 } now } || !_soundOn || _sounds is not { } s) return;
        // the user is somewhere else: quiet
        if (TopLevel.GetTopLevel(this) is Window { IsActive: false } && !_mixer.Silent) return;
        foreach (var c in now)
        {
            if (c.Kind == CueKind.Sound) s.Play(c.Name, _mixer);
            else if (c.Kind == CueKind.Shot && ShotOf(s) is { } shot) s.Play(shot, _mixer);
        }
    }

    public void Play(bool on) { if (_scene?.Viewmodel is { } v) { v.Playing = on; Wake(); } }

    /// <summary>Shows a moment of the sequence and stops there.</summary>
    public void Seek(double seconds)
    {
        if (_scene?.Viewmodel is not { Plan: { } p } v) return;
        v.Playing = false;
        v.Time = Math.Clamp(seconds, 0, p.Length);
        CatchUp();
        Wake();
    }

    void Say(string text) => Dispatcher.UIThread.Post(() => StatusChanged?.Invoke(text));

    public void SetStickers(List<ViewSticker> stickers, List<FreeSlot> free)
    {
        _stickers = stickers;
        _free = free;
        if (_selected is not 0 and not CharmCode && stickers.All(s => s.Code != _selected)) Selected = 0;
        if (_loader is not { } loader || _formats == null || _renderer is not { } card) return;
        if (_loadingStickers.Count > 24)
        {
            // tried on and taken off again: only those on the weapon stay in memory
            var used = stickers.Select(KeyOf).ToHashSet();
            _loadingStickers.RemoveWhere(k => stickers.All(s => $"{s.Id}/{s.PerfectWorld}" != k));
            _todo.Enqueue(x => x.KeepStickers(used));
        }
        foreach (var s in stickers)
        {
            var key = $"{s.Id}/{s.PerfectWorld}";
            if (!_loadingStickers.Add(key)) continue;
            Interlocked.Increment(ref _pendingStickers);
            card.BeginReading();
            _ = Worker.Run(() =>
            {
                bool sent = false;
                try
                {
                    var d = loader.Sticker(KeyOf(s), s.Material, s.PerfectWorld);
                    _glittering[d.Id] = d.Glitters;
                    sent = true;
                    _todo.Enqueue(x => { if (x == card) x.AddSticker(d); card.EndReading(); });
                }
                catch (Exception e) when (e is not OutOfMemoryException) { Say($"Sticker {s.Id} can't be shown: {e.Message}"); }
                finally { Interlocked.Decrement(ref _pendingStickers); if (!sent) card.EndReading(); }
            });
        }
    }

    // ------------------------------------------------------------------ camera

    /// <summary>The side the game shows first, a little from above.</summary>
    public void ResetView()
    {
        if (Whole) LookFrom(MathF.PI / 2 - 0.45f, 0.06f);
        // flat metal straight from the front only mirrors the dark behind the camera: turned a little, it catches the big light
        else if (_shown?.WeaponKey.StartsWith("coin:") == true) LookFrom(-0.42f, -0.14f);
        else LookFrom(0.12f, 0.10f);
    }

    /// <summary>A whole agent is shown, not a weapon or the player's own arms.</summary>
    bool Whole => _scene?.Viewmodel is { World: true };

    /// <summary>For the self-tests: at once. yaw as in LookFrom, up in inches.</summary>
    public void TestLook(float yaw, float pitch, float zoom, float up)
    {
        (_yaw, _pitch, _zoom, _pan) = (yaw, pitch, zoom, new(0, 0, up));
        (_toYaw, _toPitch, _toZoom, _toPan) = (_yaw, _pitch, _zoom, _pan);
    }

    /// <summary>Close to the agent's face.</summary>
    public void LookAtFace()
    {
        if (!Whole || _scene!.Viewmodel!.Face() is not { } face) return;
        LookFrom(MathF.Atan2(face.Ahead.X, face.Ahead.Y) - 0.25f, 0.02f);
        _toPan = face.At - Middle(_scene);
        _toZoom = 5.5f;
    }

    /// <summary>Yaw 0 looks at the weapon's left side (barrel to the left), pi at the right one.</summary>
    public void LookFrom(float yaw, float pitch)
    {
        // the short way round
        while (yaw - _toYaw > MathF.PI) yaw -= MathF.Tau;
        while (yaw - _toYaw < -MathF.PI) yaw += MathF.Tau;
        _toYaw = yaw;
        _toPitch = pitch;
        _toZoom = 1;
        _toPan = default;
    }

    /// <summary>Turns the camera to a sticker and comes close.</summary>
    public void FocusSticker(int code)
    {
        if (code == CharmCode && _scene is { Viewmodel: null } at && _charm != null)
        {
            LookFrom(MathF.Atan2(_hang.Out.X, _hang.Out.Y), Math.Clamp(MathF.Asin(Math.Clamp(_hang.Out.Z, -1, 1)), -1.3f, 1.2f) + 0.1f);
            _toPan = CharmPoint - Vector3.UnitZ - Middle(at);
            _toZoom = 3.5f;
            return;
        }
        if (_scene is not { Viewmodel: null, StickerMesh: { } d } || _stickers.FirstOrDefault(s => s.Code == code) is not { } st) return;
        var place = PlaceOf(st);
        // its middle can lie beside the weapon: then the nearest part of it that shows
        if ((Picking.Surface(d, new Vector2(place.X, place.Y)) ?? (_scene.Surface?.Seen(place) is { } seen ? Picking.Surface(d, seen) : null)) is not { } hit) return;
        LookFrom(MathF.Atan2(hit.Normal.X, hit.Normal.Y), Math.Clamp(MathF.Asin(Math.Clamp(hit.Normal.Z, -1, 1)), -1.3f, 1.3f));
        _toPan = hit.Pos - Middle(_scene);
        _toZoom = 3;
    }

    internal SceneData? TestScene => _scene;
    /// <summary>The highest and the lowest place the view shows of it in the beginning.</summary>
    internal static (float Top, float Bottom) TestRoom(SceneData s)
    {
        float half = (Distance(s, 2) - (s.Max.Y - s.Min.Y) / 2) * MathF.Tan(Fov / 2);
        return (Middle(s).Z + half, Middle(s).Z - half);
    }

    static Vector3 Middle(SceneData s) => (s.Min + s.Max) / 2 + new Vector3(0, 0, Rise(s) / 2 + s.Above * 0.25f);

    /// <summary>What a chicken's head needs above the model at rest.</summary>
    static float Rise(SceneData s) => s.Viewmodel is { Stretches: true } ? (s.Max.Z - s.Min.Z) * 0.24f : 0;

    static float Distance(SceneData s, float aspect)
    {
        // an agent: room for every pose, whatever the arms do at rest
        if (s.Viewmodel is { World: true, Alone: false }) return MathF.Max(30 / aspect, 41) / MathF.Tan(Fov / 2) * 1.12f;
        var e = (s.Max - s.Min) / 2;
        e.Z += Rise(s) / 2;
        float room = s.Viewmodel is { Stretches: true } ? 1.42f : s.Viewmodel is { Alone: true } ? 1.35f : 1.12f;         // a chicken flaps
        // (a hat has its own height on top, and a little below for when the bird pecks: the bird stays as large as it can)
        return MathF.Max(MathF.Sqrt(e.X * e.X + e.Y * e.Y) / aspect * room, e.Z * room + s.Above * 0.75f) / MathF.Tan(Fov / 2) + e.Y;
    }

    FrameView Frame(SceneData? s, float aspect)
    {
        var v = new FrameView { Model = Matrix4x4.Identity, Stickers = _places, Outlines = _outlines, OutlineFade = _fade, Wear = Wear, GloveWear = GloveWear, Map = Map, SmallFlakes = SmallFlakes };
        LookForGlitter();
        CharmFrame(ref v);
        if (s?.Viewmodel is { } vm)
        {
            vm.Eye = Eye;
            if (!FreeCamera && !vm.World)
            {
                vm.Camera(ref v, aspect);
                return v;
            }
        }
        var mid = s == null ? default : (s.Viewmodel is { World: false } ? _centre : Middle(s) + (s.Viewmodel?.Away ?? default)) + _pan;
        float dist = (s != null ? Distance(s, aspect) * (s.Viewmodel is { World: false } ? 1.25f : 1) : 40) / _zoom;
        var dir = new Vector3(MathF.Sin(_yaw) * MathF.Cos(_pitch), MathF.Cos(_yaw) * MathF.Cos(_pitch), MathF.Sin(_pitch));
        v.Eye = mid + dir * dist;
        v.View = Matrix4x4.CreateLookAt(v.Eye, mid, Vector3.UnitZ);
        v.Projection = Cam.Perspective(Fov, aspect, 0.4f, 1200);
        s?.Viewmodel?.Pose(ref v);
        if (s?.Viewmodel is { World: true }) (v.HandEye, _seen, v.World) = (v.Eye, v.Eye, true);
        return v;
    }

    /// <summary>In first person: look around freely instead of through the game's camera.</summary>
    public bool FreeCamera
    {
        get => _free3D;
        set
        {
            if (value == _free3D) return;
            _free3D = value;
            if (value && _scene is { Viewmodel: { World: false } vm } s && s.Draws.FirstOrDefault(d => d.Group == DrawGroup.Weapon) is { } gun)
            {
                // it starts behind the arms, looking at the weapon where it is now
                _centre = vm.Place(gun, Middle(s));
                _yaw = _toYaw = -1.1f;
                _pitch = _toPitch = 0.25f;
                _zoom = _toZoom = 1;
                _pan = _toPan = default;
            }
            FreeCameraChanged?.Invoke(value);
        }
    }

    public event Action<bool>? FreeCameraChanged;
    bool _free3D;
    Vector3 _centre;

    // ------------------------------------------------------------------ drawing

    protected override void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            var g = new Gl(gl.GetProcAddress, GlVersion.Type == GlProfileType.OpenGLES);
            var r = new Renderer(g, AppPaths.ShaderCache);
            r.Prepare();
            _gl = g;
            var reads = Renderer.Formats(g);
            LiveLog.Note("3d", $"{g.RendererName}, {(g.Es ? "OpenGL ES" : "OpenGL")} {g.Version}, asked for {GlVersion.Major}.{GlVersion.Minor}");
            LiveLog.Note("3d", $"{g.Extensions.Count} extensions, {r.Card}, compressed textures: BC1 {YesNo(reads(Gl.BC1))}, BC3 {YesNo(reads(Gl.BC3))}, BC7 {YesNo(reads(Gl.BC7))}");
            Begin(r, g);
        }
        catch (Exception e)
        {
            _renderer = null;
            _refused = true;
            LiveLog.Problem("3d", e.ToString());
            Say($"The 3D view needs {(GlVersion.Type == GlProfileType.OpenGLES ? "OpenGL ES 3.0" : "OpenGL 3.3")}: " + e.Message);
            Dispatcher.UIThread.Post(() => Failed?.Invoke(e.Message));
        }
    }

    static string YesNo(bool b) => b ? "yes" : "no";
    bool _refused;

    /// <summary>Without a graphics driver the window's framework never asks the view to draw: then somebody has to say so.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DispatcherTimer wait = new() { Interval = TimeSpan.FromSeconds(1) };
        int shown = 0;
        wait.Tick += (_, _) =>
        {
            if (_renderer != null || _refused || TopLevel.GetTopLevel(this) == null) { wait.Stop(); return; }
            if (!IsEffectivelyVisible || Bounds.Width < 1 || ++shown < 5) return;
            wait.Stop();
            Say("The 3D view got no OpenGL from this system");
            Failed?.Invoke("The system gave it no OpenGL. Is the graphics driver installed?");
        };
        wait.Start();
    }

    // ------------------------------------------------------------------ for the log

    double _began;                  // when the item was asked for (0: it is there)
    double _since;                  // when the counting began
    int _drawn, _late;
    double _slowest;
    bool _rested;                   // the time since the last picture was a pause

    void Count(Renderer r, double dt, int w, int h)
    {
        double now = _clock.Elapsed.TotalSeconds;
        if (_began > 0 && _reading.Length == 0 && r.Current != null && r.Settled && !r.Loading)
        {
            LiveLog.Note("3d", $"{_shown?.Key} is complete after {(now - _began) * 1000:0} ms");
            _began = 0;
        }
        if (!_rested && dt is > 0 and < 5)
        {
            _drawn++;
            // (the own clock is a millisecond off now and then)
            if (dt > 1 / 60.0 + (ScreenRate.Hold > 0 ? 0.0015 : 0)) _late++;
            _slowest = Math.Max(_slowest, dt);
        }
        _rested = false;
        if (now - _since < 10) return;
        if (_since > 0 && _drawn > 30)
            LiveLog.Note("3d", $"{_drawn / (now - _since):0} pictures a second, slowest {_slowest * 1000:0.0} ms, {_late} of {_drawn} slower than 60 fps, {w} x {h}, picture scale {r.Scale:0.00}");
        if (LiveLog.TestBuild.Length > 0 && _gl is { } g)
            for (int i = 0, e; i < 5 && (e = g.GetError()) != 0; i++) LiveLog.Problem("3d", $"OpenGL error 0x{e:X4}");
        (_since, _drawn, _late, _slowest) = (now, 0, 0, 0);
    }

    /// <summary>A new graphics context: everything has to go to the card (again).</summary>
    void Begin(Renderer r, Gl g)
    {
        _todo.Clear();              // made for the one before
        _renew = false;
        _renderer = r;
        _formats = Renderer.Formats(g);
        _loadingStickers.Clear();
        _ = Worker.Run(() => { var s = Studio.Build(); _todo.Enqueue(x => { if (x == r) x.SetStudio(s); }); });
        if (_request is { } q) { _request = null; _scene = null; _shown = null; Show(q with { Wear = Wear }); }        // the wear may have been dragged since
        SetStickers(_stickers, _free);
        _extras = false;
        LoadExtras();
        LoadLook();
        _charmLoading = "";
        _charmShown = null;
        if (_charm is { } c) SetCharm(c);
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        _renderer?.Dispose();
        _renderer = null;
    }

    protected override void OnOpenGlLost()
    {
        _renderer?.Abandon();
        _renderer = null;
        base.OnOpenGlLost();
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (_renew && _renderer is { } before && _gl is { } card)
        {
            before.Dispose();
            var anew = new Renderer(card, AppPaths.ShaderCache);
            anew.Prepare();
            Begin(anew, card);
        }
        if (_renderer is not { } r) return;
        var t0 = _clock.Elapsed.TotalMilliseconds;
        // what arrived: not all at once while something is shown, each sticker alone brings five new textures
        while ((r.Current == null || _clock.Elapsed.TotalMilliseconds - t0 < 1) && _todo.TryDequeue(out var a)) a(r);
        var t1 = _clock.Elapsed.TotalMilliseconds;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int w = Math.Max(1, (int)(Bounds.Width * scale)), h = Math.Max(1, (int)(Bounds.Height * scale));
        double before3 = _last;
        Step();
        var v = Frame(r.Current, w / (float)h);
        r.Render(fb, w, h, v);
        if (LiveLog.On) Count(r, _last - before3, w, h);
        if (TestPicture is { } file) { TestPicture = null; TestSave(fb, w, h, file); }
        if (r.Error is { } bad && bad != _told) { _told = bad; Say("The 3D view: " + bad); }
        var t3 = _clock.Elapsed.TotalMilliseconds;
        Tidy(r, t3 - t0);
        var t2 = _clock.Elapsed.TotalMilliseconds;
        if (FrameLog != null && t2 - t0 > 8) Console.WriteLine($"   slow frame: input {t1 - t0:0.0} ms, drawing {t2 - t1:0.0} ms, of it tidying {t2 - t3:0.0} {r.Trace}");
        // hidden, and everything is prepared: Wake draws the next one
        if (FrameLog == null && !Seen && r.Warm && _todo.IsEmpty) { _rested = Idle = true; return; }
        if (Resting(r)) { _rested = Idle = true; _rest.Start(); }
        else { Idle = false; Next(); }
    }

    bool Seen => IsEffectivelyVisible && Bounds is { Width: >= 1, Height: >= 1 };

    /// <summary>The view draws only a few pictures a second: another window is in use, and nothing moves.</summary>
    public bool Idle { get; private set; }

    double _due;                            // when the next picture should begin
    double _asked = -10;                    // when the monitor's rate was asked for last
    System.Threading.Timer? _pace;

    /// <summary>The next picture: with the screen's next refresh where the system waits for it, else by the view's own clock.</summary>
    void Next()
    {
        double now = _clock.Elapsed.TotalSeconds;
        if (now - _asked > 2)
        {
            // the window may be on another monitor by now, or the monitor set to another rate
            _asked = now;
            ScreenRate.Drawn(FrameRate().Fps);
            var window = TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle ?? 0;
            _ = Task.Run(() => ScreenRate.Look(window));
        }
        if (ScreenRate.Hold <= 0) { RequestNextFrameRendering(); return; }
        // from when it should have begun, not from when it did: the wait for the monitor doesn't add up. Up to one picture is caught up with
        double step = 1 / ScreenRate.Hold;
        _due = Math.Max(_due + step, now - step);
        int wait = (int)((_due - now) * 1000);
        if (wait < 1) { RequestNextFrameRendering(); return; }
        _pace ??= new(_ => Avalonia.Threading.Dispatcher.UIThread.Post(RequestNextFrameRendering, Avalonia.Threading.DispatcherPriority.Render));
        _pace.Change(wait, Timeout.Infinite);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && Idle && Seen) Wake();
    }

    long _allocated;
    double _loaded;             // when something was loading last; 0: the memory was looked through since

    /// <summary>The window's framework leaves about twenty small objects a frame that have to be finalized. Left to itself .NET waits
    /// until ten thousand are there and then stops everything for about 10 ms: two pictures. In small portions, right after a
    /// picture was drawn, it takes about one. Not while something is loading: no cleanup can begin while a thread gets a large
    /// block of memory, and the view would wait for it.</summary>
    void Tidy(Renderer r, double worked)
    {
        long now = GC.GetAllocatedBytesForCurrentThread();
        bool busy = Worker.Busy || r.Loading;
        if (busy) _loaded = _clock.Elapsed.TotalSeconds;
        else if (_loaded > 0 && _clock.Elapsed.TotalSeconds - _loaded > 1.5)
        {
            // what the loading left behind, beside the pictures
            _loaded = 0;
            if (FrameLog != null) Console.WriteLine("   looking through the memory");
            _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Forced, blocking: false));
            return;
        }
        if (now - _allocated < (busy || worked > 2 ? 10_000_000 : 1_000_000)) return;
        // not "blocking": .NET may make a full cleanup of it when one is due, and that has to run beside the view
        GC.Collect(0, GCCollectionMode.Forced, blocking: false);
        _allocated = GC.GetAllocatedBytesForCurrentThread();
    }

    string? _told;
    readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(120) };

    /// <summary>Another window is in use (Blender, say), the pointer is elsewhere and nothing moves: a few pictures a second are
    /// enough and the graphics card stays free.</summary>
    bool Resting(Renderer r) => FrameLog == null && !_over && _drag == Drag.None && TopLevel.GetTopLevel(this) is Window { IsActive: false }
        && r.Settled && !Swinging && r.Current?.Viewmodel is not { Playing: true } && _fade == 0
        && MathF.Abs(_yaw - _toYaw) + MathF.Abs(_pitch - _toPitch) + MathF.Abs(_zoom - _toZoom) + (_pan - _toPan).Length() < 1e-3f;


    /// <summary>Moves the camera, the clip and the fades on by the time that passed.</summary>
    void Step()
    {
        double now = _clock.Elapsed.TotalSeconds, dt = now - _last;
        _last = now;
        if (dt is > 0 and < 1 && !Idle) _frames[_frameCount++ % _frames.Length] = dt;
        FrameLog?.Add(dt);
        if (FrameLog != null && dt > 1 / 60.0) Console.WriteLine($"   long wait {dt * 1000:0.0} ms: collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, {_renderer?.Pending}");
        float t = (float)Math.Min(dt, 0.1);
        float k = _first ? 1 : 1 - MathF.Exp(-t * 18);
        _first = false;
        _yaw += (_toYaw - _yaw) * k;
        _pitch += (_toPitch - _pitch) * k;
        _zoom *= MathF.Pow(_toZoom / _zoom, k);
        _pan += (_toPan - _pan) * k;
        _fade = Math.Clamp(_fade + (_over && ShowSlots ? t : -t) * 6, 0, 1);
        _renderer?.Current?.Viewmodel?.Advance(t);
        Sounds();
        StepCharm(t);
        StepLiquid(t);
        StepEffects(t);

        _places.Clear();
        _outlines.Clear();
        foreach (var s in _stickers)
        {
            var p = PlaceOf(s);
            _places.Add(p);
            int look = s.Code == _selected ? 3 : s.Code == _hover && _drag is Drag.None ? 2 : 0;
            if (look > 0) _outlines.Add(new(p.X, p.Y, p.Scale, p.Rotation, look, look == 3 ? _hoverHandle > 0 || _drag == Drag.Turn ? 2 : 1 : 0));
        }
        if (_fade > 0)
            foreach (var f in _free)
                _outlines.Add(new(0.5f + f.Slot.X, 0.5f + f.Slot.Y, f.Slot.Scale, f.Slot.Rotation, f.Code == _hover && _drag is Drag.None or Drag.Press ? 2 : 1, 0));
    }

    /// <summary>The Perfect World version of a sticker is another picture: it gets a number of its own.</summary>
    internal static int KeyOf(ViewSticker s) => s.PerfectWorld ? -s.Id : s.Id;

    internal static StickerPlace PlaceOf(ViewSticker s) => new(KeyOf(s), (float)(0.5 + s.Slot.X + s.OffsetX), (float)(0.5 + s.Slot.Y + s.OffsetY), s.Slot.Scale,
        (float)(s.Slot.Rotation + s.Rotation), (float)s.Wear);

    // ------------------------------------------------------------------ mouse

    /// <summary>The surface under the pointer.</summary>
    Picking.Hit? Pick(Point p)
    {
        if (_scene?.StickerMesh is not { } d || Bounds.Width < 1) return null;
        var v = Frame(_scene, (float)(Bounds.Width / Bounds.Height));
        return Picking.Ray(d, v, new Vector2((float)(p.X / Bounds.Width * 2 - 1), (float)(1 - p.Y / Bounds.Height * 2)));
    }

    /// <summary>A place on the second UV map in the sticker's own square (0..1, V down).</summary>
    static Vector2 Local(in StickerPlace s, Vector2 uv)
    {
        float r = s.Rotation * MathF.PI / 180, c = MathF.Cos(r), n = MathF.Sin(r);
        var d = uv - new Vector2(s.X, s.Y);
        return new Vector2(d.X * c - d.Y * n, d.Y * c + d.X * n) * s.Scale;
    }

    /// <summary>What lies under the pointer: a sticker (or one of the selected one's corner dots), or a free slot.</summary>
    (int Code, bool Handle, bool Free) Under(Picking.Hit hit)
    {
        // the size of eight pixels on the sticker
        foreach (var s in _stickers.Where(s => s.Code == _selected))
        {
            var l = Local(PlaceOf(s), hit.Uv);
            float near = Math.Max(0.04f, hit.UvPerPixel * s.Slot.Scale * 9);
            if (new Vector2(MathF.Abs(l.X) - 0.5f, MathF.Abs(l.Y) - 0.5f).Length() < near) return (s.Code, true, false);
            if (MathF.Abs(l.X) < 0.5f && MathF.Abs(l.Y) < 0.5f) return (s.Code, false, false);
        }
        for (int i = _stickers.Count - 1; i >= 0; i--)
        {
            var l = Local(PlaceOf(_stickers[i]), hit.Uv);
            if (MathF.Abs(l.X) < 0.5f && MathF.Abs(l.Y) < 0.5f) return (_stickers[i].Code, false, false);
        }
        if (ShowSlots)
            foreach (var f in _free)
            {
                var l = Local(new StickerPlace(0, 0.5f + f.Slot.X, 0.5f + f.Slot.Y, f.Slot.Scale, f.Slot.Rotation, 0), hit.Uv);
                if (MathF.Abs(l.X) < 0.5f && MathF.Abs(l.Y) < 0.5f) return (f.Code, false, true);
            }
        return default;
    }

    void Hover(Point p)
    {
        var hit = Pick(p);
        var (code, handle, _) = hit is { } h ? Under(h) : default;
        if (CharmAt(p) is { } near && (hit == null || near < hit.Value.Distance)) (code, handle) = (CharmCode, false);
        _hover = code;
        _hoverHandle = handle ? 1 : 0;
        Cursor = handle ? Turning : code == CharmCode ? Moving : code != 0 ? _stickers.Any(s => s.Code == code) ? Moving : Hand : Arrow;
    }

    static readonly Cursor Arrow = new(StandardCursorType.Arrow), Hand = new(StandardCursorType.Hand), Moving = new(StandardCursorType.SizeAll), Turning = new(StandardCursorType.Cross);

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); _over = true; Wake(); }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_drag != Drag.None) return;
        _over = false;
        _hover = 0;
        _hoverHandle = 0;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_drag != Drag.None) return;
        var pt = e.GetCurrentPoint(this);
        _from = pt.Position;
        _pressTime = _clock.Elapsed.TotalSeconds;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (pt.Properties.IsLeftButtonPressed && !shift)
        {
            var hit = Pick(_from);
            var (code, handle, free) = hit is { } h ? Under(h) : default;
            if (CharmAt(_from) is { } near && (hit == null || near < hit.Value.Distance))
            {
                Selected = CharmCode;
                _charmGrab = GrabCharm(_from);
                _drag = Drag.Charm;
            }
            else if (code != 0 && !free)
            {
                var s = _stickers.First(x => x.Code == code);
                var pl = PlaceOf(s);
                Selected = code;
                _grab = hit!.Value.Uv - new Vector2(pl.X, pl.Y);
                _drag = handle ? Drag.Turn : Drag.Move;
                _turnFrom = MathF.Atan2(_grab.Y, _grab.X);
                _turnStart = s.Rotation;
            }
            else
            {
                _pressFree = free ? code : 0;
                _drag = Drag.Press;
            }
        }
        else if (pt.Properties.IsMiddleButtonPressed || pt.Properties.IsRightButtonPressed || pt.Properties.IsLeftButtonPressed)
            _drag = shift ? Drag.Pan : Drag.Orbit;
        if (_drag != Drag.None) e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        var d = p - _from;
        _over = true;
        switch (_drag)
        {
            case Drag.None: Hover(p); return;
            case Drag.Press when Math.Abs(d.X) + Math.Abs(d.Y) < 4: return;
            case Drag.Press: _drag = Drag.Orbit; _pressFree = 0; break;
        }
        // turning in first person leaves the game's camera
        if (_drag is Drag.Orbit or Drag.Pan && _scene?.Viewmodel is { World: false } && !FreeCamera) FreeCamera = true;
        _from = p;
        switch (_drag)
        {
            case Drag.Orbit:
                _toYaw += (float)d.X * 0.0085f;
                _toPitch = Math.Clamp(_toPitch + (float)d.Y * 0.0085f, -1.5f, 1.5f);
                break;
            case Drag.Pan when _scene != null:
            {
                float per = 2 * MathF.Tan(Fov / 2) * Distance(_scene, (float)(Bounds.Width / Bounds.Height)) / _zoom / (float)Bounds.Height;
                var right = new Vector3(-MathF.Cos(_yaw), MathF.Sin(_yaw), 0);
                var up = new Vector3(-MathF.Sin(_yaw) * MathF.Sin(_pitch), -MathF.Cos(_yaw) * MathF.Sin(_pitch), MathF.Cos(_pitch));
                _toPan += (-right * (float)d.X + up * (float)d.Y) * per;
                var lim = (_scene.Max - _scene.Min) * 0.75f;
                _toPan = Vector3.Clamp(_toPan, -lim, lim);
                break;
            }
            case Drag.Charm: DragCharm(p); break;
            case Drag.Move when Pick(p) is { } hit: MoveTo(hit.Uv - _grab, false); break;
            case Drag.Turn when Pick(p) is { } hit:
            {
                var i = _stickers.FindIndex(s => s.Code == _selected);
                if (i < 0) break;
                var s = _stickers[i];
                var pl = PlaceOf(s);
                var v = hit.Uv - new Vector2(pl.X, pl.Y);
                // rotation counts counter-clockwise, V points down
                double turn = _turnStart - (MathF.Atan2(v.Y, v.X) - _turnFrom) * 180 / Math.PI;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) turn = Math.Round((s.Slot.Rotation + turn) / 15) * 15 - s.Slot.Rotation;
                Change(i, s with { Rotation = Math.Round(Wrap(turn), 2) }, false);
                break;
            }
        }
        e.Handled = true;
    }

    static double Wrap(double a) { while (a > 180) a -= 360; while (a <= -180) a += 360; return a; }

    void MoveTo(Vector2 centre, bool final)
    {
        var i = _stickers.FindIndex(s => s.Code == _selected);
        if (i < 0) return;
        var s = _stickers[i];
        Change(i, s with { OffsetX = Math.Round(Math.Clamp(centre.X, 0, 1) - 0.5 - s.Slot.X, 5), OffsetY = Math.Round(Math.Clamp(centre.Y, 0, 1) - 0.5 - s.Slot.Y, 5) }, final);
    }

    /// <summary>A placement that keeps the sticker on the weapon: moved too far it stops at the edge, where it can still be grabbed.
    /// One that is already lost (typed in or from a link) comes back with the next move.</summary>
    public ViewSticker Keep(ViewSticker was, ViewSticker s)
    {
        if (_scene?.Surface is not { } f || was.OffsetX == s.OffsetX && was.OffsetY == s.OffsetY) return s;
        // some slots lie partly beside the surface themselves
        float least = Math.Min(0.25f, f.Visible(PlaceOf(s with { OffsetX = 0, OffsetY = 0 })) * 0.6f);
        var c = f.Move(PlaceOf(was) with { Rotation = (float)(s.Slot.Rotation + s.Rotation) }, new Vector2((float)(0.5 + s.Slot.X + s.OffsetX), (float)(0.5 + s.Slot.Y + s.OffsetY)), least);
        var at = PlaceOf(s);
        if (c.X == at.X && c.Y == at.Y) return s;
        return s with { OffsetX = Math.Round(c.X - 0.5 - s.Slot.X, 5), OffsetY = Math.Round(c.Y - 0.5 - s.Slot.Y, 5) };
    }

    /// <summary>The same for values typed beside the view.</summary>
    public (double X, double Y) Keep(int code, double x, double y) =>
        _stickers.FirstOrDefault(s => s.Code == code) is { } w && Keep(w, w with { OffsetX = x, OffsetY = y }) is var k ? (k.OffsetX, k.OffsetY) : (x, y);

    void Change(int i, ViewSticker s, bool final)
    {
        s = Keep(_stickers[i], s);
        _stickers[i] = s;
        StickerMoved?.Invoke(s.Code, s.OffsetX, s.OffsetY, s.Rotation, final);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var was = _drag;
        _drag = Drag.None;
        e.Pointer.Capture(null);
        if (was is Drag.Move or Drag.Turn && _stickers.FirstOrDefault(s => s.Code == _selected) is { } s)
            StickerMoved?.Invoke(s.Code, s.OffsetX, s.OffsetY, s.Rotation, true);
        if (was == Drag.Charm && _charm is { AtDefault: false } c) CharmMoved?.Invoke(c.X, c.Y, c.Z, true);
        if (was == Drag.Press)
        {
            if (_pressFree != 0) FreeSlotClicked?.Invoke(_pressFree);
            else Selected = 0;
        }
        _over = new Rect(Bounds.Size).Contains(e.GetPosition(this));
        Hover(e.GetPosition(this));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag != Drag.None && !IsPointerOver) (_over, _hover, _hoverHandle) = (false, 0, 0);        // the pointer left during the drag
        _drag = Drag.None;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var i = _stickers.FindIndex(s => s.Code == _selected);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && i >= 0)
        {
            var step = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;         // some systems turn Shift + wheel into sideways scrolling
            Change(i, _stickers[i] with { Rotation = Wrap(Math.Round(_stickers[i].Rotation + step * (e.KeyModifiers.HasFlag(KeyModifiers.Control) ? 15 : 1), 2)) }, true);
        }
        else _toZoom = Math.Clamp(_toZoom * MathF.Pow(1.16f, (float)e.Delta.Y), 0.6f, 14);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var i = _stickers.FindIndex(s => s.Code == _selected);
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.0002 : 0.001;
        (double X, double Y) move = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => default };
        if (_selected == CharmCode && move != default)
        {
            NudgeCharm(move.X * 40, move.Y * 40);
            e.Handled = true;
        }
        else if (i >= 0 && move != default)
        {
            var s = _stickers[i];
            Change(i, s with { OffsetX = Math.Round(s.OffsetX + move.X, 5), OffsetY = Math.Round(s.OffsetY + move.Y, 5) }, true);
            e.Handled = true;
        }
        else if (e.Key is Key.Home) { ResetView(); e.Handled = true; }
        else if (e.Key is Key.OemPeriod or Key.Decimal && (i >= 0 || _selected == CharmCode)) { FocusSticker(_selected); e.Handled = true; }
    }

    // ------------------------------------------------------------------ self-test

    /// <summary>Draws the view's current state into an offscreen target (the headless tests have no graphics window).</summary>
    public void RenderTest(Offscreen off, string path, Action pump)
    {
        if (_renew) TestForget();
        if (_renderer == null) Begin(new Renderer(off.Gl) { AdaptiveScale = false }, off.Gl);
        _over = true;
        for (int i = 0; i < 3000; i++)
        {
            pump();
            while (_todo.TryDequeue(out var a)) a(_renderer);
            Step();
            _renderer.Render(off.Fbo, off.Width, off.Height, Frame(_renderer.Current, off.Width / (float)off.Height));
            off.Gl.Finish();
            if (_renderer.Settled && !Worker.Busy && !_renderer.Compiling && _pendingStickers == 0 && _todo.IsEmpty && _reading.Length == 0 && i > 80) break;
            if (i == 1500) Console.WriteLine($"     still waiting for {_request?.Key}: settled {_renderer.Settled}, reading {_renderer.Loading}, worker {Worker.Busy}, shaders {_renderer.Compiling}, stickers {_pendingStickers}, to do {_todo.Count}, {_renderer.Error}");
            Thread.Sleep(4);
        }
        off.Save(path);
    }

    public string TestMemory => _renderer?.Memory ?? "";

    /// <summary>The next picture on the window goes into this file.</summary>
    public string? TestPicture { get; set; }
    void TestSave(int fb, int w, int h, string file)
    {
        _gl!.BindFramebuffer(Gl.FRAMEBUFFER, fb);
        var px = new byte[w * h * 4];
        _gl.ReadPixels(0, 0, w, h, Gl.RGBA, Gl.UNSIGNED_BYTE, px);
        using var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque));
        for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(px, (h - 1 - y) * w * 4, bmp.GetPixels() + y * w * 4, w * 4);
        using var to = File.Create(file);
        bmp.Encode(to, SkiaSharp.SKEncodedImageFormat.Png, 100);
    }
    public bool TestSettled => _renderer is { Settled: true, Loading: false } && _reading.Length == 0 && !Worker.Busy && _pendingStickers == 0 && _todo.IsEmpty;

    /// <summary>As if the graphics context was lost: the next picture starts from nothing.</summary>
    public void TestForget() { _renderer?.Dispose(); _renderer = null; }

    /// <summary>Every frame's time goes in here during a measurement.</summary>
    public List<double>? FrameLog { get; set; }

    public void TestMove(int code, double x, double y, double turn)
    {
        var i = _stickers.FindIndex(s => s.Code == code);
        if (i >= 0) Change(i, _stickers[i] with { OffsetX = x, OffsetY = y, Rotation = turn }, false);
    }

    /// <summary>The share of a sticker that lies on the weapon.</summary>
    public float TestVisible(int code) => _scene?.Surface is { } f && _stickers.FirstOrDefault(s => s.Code == code) is { } s ? f.Visible(PlaceOf(s)) : -1;

    public void TestDrag(Point from, Point to)
    {
        // what a drag with the left button does, without a window
        _from = from;
        if (Pick(from) is not { } h) return;
        var (code, handle, free) = Under(h);
        if (code == 0 || free) return;
        Selected = code;
        var pl = PlaceOf(_stickers.First(x => x.Code == code));
        _grab = h.Uv - new Vector2(pl.X, pl.Y);
        _ = handle;
        for (int i = 1; i <= 20; i++)
            if (Pick(from + (to - from) * (i / 20.0)) is { } q) MoveTo(q.Uv - _grab, i == 20);
    }

    public (float Yaw, float Pitch, float Zoom) TestCamera => (_toYaw, _toPitch, _toZoom);
    public Point? TestFree(int code) => _free.FirstOrDefault(f => f.Code == code) is { } f ? Screen(new(0, 0.5f + f.Slot.X, 0.5f + f.Slot.Y, f.Slot.Scale, f.Slot.Rotation, 0)) : null;
    public Point? TestScreen(int code) => _stickers.FirstOrDefault(s => s.Code == code) is { } st ? Screen(PlaceOf(st)) : null;

    Point? Screen(StickerPlace pl)
    {
        if (_scene?.StickerMesh is not { } d) return null;
        if (Picking.Surface(d, new Vector2(pl.X, pl.Y)) is not { } hit) return null;
        var v = Frame(_scene, (float)(Bounds.Width / Bounds.Height));
        var c = Vector4.Transform(new Vector4(hit.Pos, 1), v.View * v.Projection);
        return new Point((c.X / c.W + 1) / 2 * Bounds.Width, (1 - c.Y / c.W) / 2 * Bounds.Height);
    }
}

/// <summary>Finds the place on a mesh under the pointer.</summary>
public static class Picking
{
    /// <summary>Uv: on the second UV map; UvPerPixel: how far it goes across one pixel there.</summary>
    public readonly record struct Hit(Vector3 Pos, Vector3 Normal, Vector2 Uv, float Distance, float UvPerPixel);

    /// <summary>The nearest surface that takes stickers along the ray through a point of the view (-1..1). Nearer parts without
    /// stickers hide it.</summary>
    public static Hit? Ray(DrawData d, in FrameView v, Vector2 at)
    {
        if (!Matrix4x4.Invert(v.View * v.Projection, out var inv)) return null;
        var a = Vector4.Transform(new Vector4(at, -1, 1), inv);
        var b = Vector4.Transform(new Vector4(at, 1, 1), inv);
        if (!Matrix4x4.Invert(v.Model, out var toModel)) return null;
        var o = Vector3.Transform(new Vector3(a.X, a.Y, a.Z) / a.W, toModel);
        var e = Vector3.Transform(new Vector3(b.X, b.Y, b.Z) / b.W, toModel);
        var dir = Vector3.Normalize(e - o);
        // moving parts: the ray goes into each bone's rest space instead of moving the mesh
        int bones = d.Skinned && v.Bones != null ? d.PoseBones.Length : 1;
        Span<Vector3> os = stackalloc Vector3[Math.Min(bones, 64)], ds = stackalloc Vector3[Math.Min(bones, 64)];
        for (int i = 0; i < os.Length; i++)
        {
            (os[i], ds[i]) = (o, dir);
            if (!d.Skinned || v.Bones == null || d.PoseBones[i] < 0) continue;
            if (!Matrix4x4.Invert(d.InverseBind[i] * v.Bones[d.PoseBones[i]], out var back)) continue;
            (os[i], ds[i]) = (Vector3.Transform(o, back), Vector3.TransformNormal(dir, back));
        }
        float best = float.MaxValue;
        int tri = -1;
        Vector2 bary = default;
        bool takes = false;
        var vs = d.Mesh.Vertices;
        var ix = d.Mesh.Indices;
        for (int p = 0; p < d.Mesh.Parts.Count; p++)
        {
            var part = d.Mesh.Parts[p];
            var m = d.Materials[p];
            if (m.Hidden && !m.TakesStickers) continue;
            for (int t = part.Start; t < part.Start + part.Count; t += 3)
            {
                ref var v0 = ref vs[ix[t]];
                int bone = d.Skinned ? Math.Min((int)(v0.Bones & 255), os.Length - 1) : 0;
                var e1 = vs[ix[t + 1]].Pos - v0.Pos;
                var e2 = vs[ix[t + 2]].Pos - v0.Pos;
                var pv = Vector3.Cross(ds[bone], e2);
                float det = Vector3.Dot(e1, pv);
                if (MathF.Abs(det) < 1e-10f) continue;
                var tv = os[bone] - v0.Pos;
                float u = Vector3.Dot(tv, pv) / det;
                if (u < 0 || u > 1) continue;
                var qv = Vector3.Cross(tv, e1);
                float w = Vector3.Dot(ds[bone], qv) / det;
                if (w < 0 || u + w > 1) continue;
                float dist = Vector3.Dot(e2, qv) / det;
                if (dist <= 0 || dist >= best) continue;
                (best, tri, bary, takes) = (dist, t, new(u, w), m.TakesStickers);
            }
        }
        if (tri < 0 || !takes) return null;
        var (p0, p1, p2) = (vs[ix[tri]], vs[ix[tri + 1]], vs[ix[tri + 2]]);
        var uv = p0.Uv1 + (p1.Uv1 - p0.Uv1) * bary.X + (p2.Uv1 - p0.Uv1) * bary.Y;
        var pos = p0.Pos + (p1.Pos - p0.Pos) * bary.X + (p2.Pos - p0.Pos) * bary.Y;
        float area = Vector3.Cross(p1.Pos - p0.Pos, p2.Pos - p0.Pos).Length(), au = MathF.Abs((p1.Uv1.X - p0.Uv1.X) * (p2.Uv1.Y - p0.Uv1.Y) - (p2.Uv1.X - p0.Uv1.X) * (p1.Uv1.Y - p0.Uv1.Y));
        if (au < 1e-12f) return null;       // no place on the sticker map
        float perUnit = MathF.Sqrt(au / Math.Max(area, 1e-9f)), perPixel = 2 * best / (v.Projection.M22 * 700);
        return new Hit(pos, p0.Normal, uv, best, perUnit * perPixel);
    }

    /// <summary>The place of a point of the second UV map on the resting mesh.</summary>
    public static Hit? Surface(DrawData d, Vector2 uv)
    {
        var vs = d.Mesh.Vertices;
        var ix = d.Mesh.Indices;
        for (int p = 0; p < d.Mesh.Parts.Count; p++)
        {
            if (!d.Materials[p].TakesStickers) continue;
            var part = d.Mesh.Parts[p];
            for (int t = part.Start; t < part.Start + part.Count; t += 3)
            {
                var (a, b, c) = (vs[ix[t]], vs[ix[t + 1]], vs[ix[t + 2]]);
                var (e1, e2, q) = (b.Uv1 - a.Uv1, c.Uv1 - a.Uv1, uv - a.Uv1);
                float det = e1.X * e2.Y - e2.X * e1.Y;
                if (MathF.Abs(det) < 1e-12f) continue;
                float u = (q.X * e2.Y - e2.X * q.Y) / det, w = (e1.X * q.Y - q.X * e1.Y) / det;
                if (u < 0 || w < 0 || u + w > 1) continue;
                return new Hit(a.Pos + (b.Pos - a.Pos) * u + (c.Pos - a.Pos) * w, Vector3.Normalize(a.Normal + b.Normal + c.Normal), uv, 0, 0);
            }
        }
        return null;
    }
}
