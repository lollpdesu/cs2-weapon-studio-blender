using System.Diagnostics;
using System.Numerics;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>The camera of one frame. Matrices take row vectors (p * M).</summary>
public struct FrameView
{
    public Matrix4x4 View, Projection, Model;
    public Vector3 Eye;
    public bool Mirrored;               // left-handed viewmodel: triangles turn over
    public Matrix4x4[]? Bones;          // the pose, in model space, for skinned meshes
    public IReadOnlyList<StickerPlace> Stickers;
    public IReadOnlyList<OutlinePlace> Outlines;
    public float Wear, GloveWear;
    public float OutlineFade;
    public float Wet, Frost, Seconds;
    public int Wires;                   // the colours of the multimeter's wires (Defusing)
    public bool StatTrak, NameTag, Kit, Tool; // the counter and the tag are on the weapon, the defuse kit and the multimeter on the agent
    public int Kills;
    public Matrix4x4[]? CharmBones;     // null: no charm
    public Vector3 CharmUp;             // "up" of the liquid in it
    public Vector2 CharmShake;          // the seconds since it was shaken, and which answer that gave (see CharmLook.Answer)
    public Vector3 LiquidUp;            // "up" of the liquid in the weapon (the molotov); zero: level
    public Matrix4x4? Rag;              // how the molotov's cloth hangs, on the resting model
    public Fire? Fire;                  // its fire
    public EffectStage? Effects;        // muzzle flashes, casings, tracers
    public float WorldScale;            // how much smaller the world is than the hands (see Fire)
    public bool World;                  // a whole agent: what burns and shines is in the scene, not behind the hands
    public Matrix4x4[]? Eyes;           // an agent's eyes: where they are and where they look
    public Vector3 HandEye;             // the player's own eye, also when one looks around
    public bool Plain;                  // without the look of a map
    public float BombRow, BombLight;    // the row of the bomb's display (0: blank, 1: ready, 2 to 8: the digits typed) and its lamp, 0 to 1
    public bool SmallFlakes;            // glitter as in first person
    public int Map;                     // 0: lit, 1 base colour, 2 roughness, 3 metalness, 4 normal map
}

/// <summary>Draws the scene with OpenGL ES 3.0. All slow work is spread over frames so the picture keeps its frame rate: shaders
/// compile in the driver's threads, textures upload in small portions, the skin bakes in strips as fast as the graphics card
/// keeps up, and the new item appears once everything is there. If the card can't hold the rate, the 3D picture is drawn a
/// little smaller and scaled up.</summary>
public sealed unsafe partial class Renderer : IDisposable
{
    sealed class Program
    {
        public int Id, Vs, Fs;
        public bool Ready;
        public string Name = "", Vertex = "", Fragment = "";
        public ShaderCache.Use Use;
        public Task<(int Format, byte[] Data)?>? Built;     // made by the shader thread
        public string[] Samplers = [];
        readonly Dictionary<string, int> _loc = new();
        public int Loc(Gl gl, string n) => _loc.TryGetValue(n, out var l) ? l : _loc[n] = gl.UniformLocation(Id, n);
    }

    sealed class Tex
    {
        public int Id, Width, Height, NextMip, NextRow, SentAt;
        public Vector2 Levels;          // how many of the file's levels were left out, and its last level
        public TextureData? Data;       // what is still to upload
        public int LastUse;
        public long Bytes;
        public bool Ready => Data == null;
    }

    sealed class GpuMesh
    {
        public int Vao, Vbo, Ibo;
        public DrawData Source = null!;
    }

    sealed class Target
    {
        public int[] Tex = [];
        public int Fbo, Size;
        public string Kind = "";        // size and formats: targets of the same kind are used again
    }

    sealed class GpuBake
    {
        public BakeData Data = null!;
        public Target? Front;
        public float BakedWear = -1;
        public BakeData? BakedData;
    }

    sealed class Scene
    {
        public SceneData Data = null!;
        public List<GpuMesh> Meshes = new();
        public List<GpuBake> Bakes = new();
    }

    const int BoneRows = 600, StripCount = 8;
    readonly Gl _gl;
    readonly Dictionary<string, Program> _programs = new();
    readonly Queue<Program> _compile = new();
    readonly Dictionary<string, Tex> _textures = new();
    readonly List<Tex> _uploads = new();
    // what lies on the card, for the threads that read scenes; while one of them reads, nothing is thrown away
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _onCard = new();
    int _readers;
    readonly int _vao, _ubo;
    readonly bool _parallelCompile;
    readonly float _aniso;
    readonly int _samples;
    readonly float[] _rows = new float[BoneRows * 4];
    Studio? _studio;
    int _envTex;
    Scene? _scene, _next;
    readonly Dictionary<int, StickerData> _stickers = new();
    readonly Dictionary<string, Stack<Target>> _spare = new();
    int _frame;

    // the bake in progress
    GpuBake? _bake;
    readonly List<Target> _bakeTargets = new();        // one per stage
    int _bakeStage;
    BakeData? _bakeData;
    float _bakeWear;
    int _bakeStrip;
    int _stripsPerFrame = 2, _inTime;
    nint _bakeFence;
    long _bakeFenceFrame;

    // drawing size
    int _msFbo, _msColor, _msDepth, _sceneFbo, _sceneTex, _rtW, _rtH;
    float _scale = 1;
    readonly Queue<(nint Fence, int Frame, long At)> _frameFences = new();
    internal static double Behind = 15;           // milliseconds: a picture that is done sooner was never late, however many wait
    int _late, _good;

    public bool AdaptiveScale { get; init; } = true;
    public string? Error { get; private set; }
    public string Trace { get; private set; } = "";
    public float Scale => _scale;
    public string Name => _gl.RendererName;
    /// <summary>What the card can do, for the log.</summary>
    public string Card => $"{_samples}x smoothing, {(_hdr ? "bloom" : "no bloom")}, {(_parallelCompile ? "shaders beside the drawing" : "shaders one by one")}, {(_cache != null ? "finished shaders are kept" : "finished shaders are not kept")}";
    /// <summary>What lies on the graphics card, in megabytes.</summary>
    public string Memory
    {
        get
        {
            static long Of(Target t) => t.Tex.Length * 4L * t.Size * t.Size * 4 / 3;
            var fronts = new[] { _scene, _next }.Where(s => s != null).SelectMany(s => s!.Bakes).Where(b => b.Front != null).Sum(b => Of(b.Front!));
            return $"{_textures.Count} textures {_textures.Values.Sum(t => t.Bytes) >> 20} MB, finishes {fronts >> 20} MB, spare targets {_spare.Values.SelectMany(x => x).Sum(Of) >> 20} MB ({string.Join(", ", _spare.Select(x => $"{x.Value.Count} x {x.Key}"))}), picture {_rtW} x {_rtH}";
        }
    }
    public SceneData? Current => _scene?.Data;
    public bool Loading => _next != null || _uploads.Count > 0;
    /// <summary>Nothing left to do that could be done before something is shown.</summary>
    public bool Warm => _compile.Count == 0 && _compiling.Count == 0 && _envTex != 0 && !Loading;
    public string Pending => $"{_uploads.Count} textures, {(_next != null ? "a scene" : "no scene")}, {(_bake != null ? $"baking at {_stripsPerFrame} strips a frame" : "no bake")}, {_frameFences.Count} frames on the card";
    /// <summary>The scene shown is complete and its skin is baked with the wanted wear.</summary>
    public bool Settled => _next == null && _nextCharm == null && _nextTag.Length == 0 && _bake == null && _scene != null && _scene.Bakes.All(b => b.Front != null && b.BakedData == b.Data);
    public Vector3 Top = new(0.060f), Bottom = new(0.020f);

    readonly ShaderCache? _cache;

    public Renderer(Gl gl, string? shaderFolder = null)
    {
        _gl = gl;
        _cache = shaderFolder != null ? ShaderCache.Start(gl, shaderFolder) : null;
        _parallelCompile = gl.Has("KHR_parallel_shader_compile", "ARB_parallel_shader_compile");
        _aniso = gl.Has("EXT_texture_filter_anisotropic", "ARB_texture_filter_anisotropic") ? Math.Min(8, gl.GetFloat(Gl.MAX_TEXTURE_MAX_ANISOTROPY)) : 1;
        _samples = Math.Min(4, gl.GetInteger(Gl.MAX_SAMPLES));
        _vao = gl.GenVertexArray();
        _ubo = gl.GenBuffer();
        gl.BindBuffer(Gl.UNIFORM_BUFFER, _ubo);
        gl.BufferData(Gl.UNIFORM_BUFFER, BoneRows * 16, Gl.STREAM_DRAW);
        if (!gl.Es) { gl.Enable(Gl.TEXTURE_CUBE_MAP_SEAMLESS); gl.Enable(Gl.FRAMEBUFFER_SRGB); }
        foreach (var d in new[]
                 {
                     TextureData.Solid(SceneLoader.White, 255, 255, 255, 255), TextureData.Solid(SceneLoader.Black, 0, 0, 0, 0),
                     TextureData.Solid(SceneLoader.FlatNormal, 128, 128, 255, 255), TextureData.Solid(SceneLoader.Plain, 128, 0, 0, 255), TextureData.Solid(SceneLoader.Open, 255, 128, 0, 255),
                 })
            AddTexture(d);
        string[] light = ["uEnv"];
        Add("present", Shaders.FullscreenVertex, Shaders.PresentFragment, ["tScene", "tBloom", "tTable"], ShaderCache.Use.Window);
        _hdr = !_gl.Es || _gl.Has("EXT_color_buffer_float", "EXT_color_buffer_half_float");
        if (_hdr)
        {
            Add("bloom", Shaders.FullscreenVertex, Shaders.BloomThresholdFragment, ["tScene", "tFire"]);
            Add("blur", Shaders.FullscreenVertex, Shaders.BloomBlurFragment, ["tFrom"]);
            Add("join", Shaders.FullscreenVertex, Shaders.BloomJoinFragment, ["tSmaller", "tLevel"]);
        }
        Add("background", Shaders.FullscreenVertex, Shaders.BackgroundFragment, []);
        string[] mesh = ["tColor", "tSurface", "tNormal", "tAO", "tGlitter", .. light, "tText", "tDrops", "tFrost"];
        Add("mesh", Shaders.MeshVertex, Shaders.MeshFragment, [.. mesh, "tPatch0", "tBack0", "tPatch1", "tBack1", "tPatch2", "tBack2"]);
        Add("charm", Shaders.MeshVertex, Shaders.CharmFragment, [.. mesh, "tTintMask", "tDetail", "tRefractMask", "tBehind"]);
        Add("liquid", Shaders.MeshVertex, Shaders.LiquidFragment, ["tColor", "tNormal", "tMask", .. light, "tDrops", "tFrost"]);
        Add("sticker", Shaders.MeshVertex, Shaders.StickerFragment, ["tSticker", "tStickerNormal", "tSfx", "tSpectrum", "tGlitter", "tScratches", "tNormal", "tMask", "tAO", .. light, "tDrops", "tFrost", "tColor", "tSurface"]);
        Add("outline", Shaders.MeshVertex, Shaders.OutlineFragment, []);
        Add("fire", Shaders.FireVertex, Shaders.FireFragment, ["tFire"]);
        Add("effect", Shaders.EffectVertex, Shaders.EffectFragment, ["tFirst", "tSecond", "tThird"]);
        Add("firelayer", Shaders.FireLayerVertex, Shaders.FireLayerFragment, ["tFire"]);
    }

    /// <summary>Which compressed formats this graphics card reads.</summary>
    public static Func<int, bool> Formats(Gl gl)
    {
        bool s3tc = gl.Has("EXT_texture_compression_s3tc", "EXT_texture_compression_dxt1"), s3srgb = gl.Has("EXT_texture_compression_s3tc_srgb", "EXT_texture_sRGB", "NV_sRGB_formats");
        bool rgtc = !gl.Es || gl.Has("EXT_texture_compression_rgtc"), bptc = gl.Has("EXT_texture_compression_bptc", "ARB_texture_compression_bptc");
        return f => f switch
        {
            Gl.BC1 or Gl.BC3 => s3tc,
            Gl.BC1_SRGB or Gl.BC3_SRGB => s3tc && s3srgb,
            Gl.BC4 or Gl.BC5 => rgtc,
            Gl.BC7 or Gl.BC7_SRGB or Gl.BC6H => bptc,
            _ => false,
        };
    }

    // ------------------------------------------------------------------ input (called between frames)

    public void SetStudio(Studio s) => _studio = s;

    /// <summary>Is this texture complete on the card? (From any thread.)</summary>
    public bool Has(string key) => _onCard.ContainsKey(key);
    /// <summary>Around reading a scene, a sticker or a charm: textures it found here stay until it has arrived.</summary>
    public void BeginReading() => Interlocked.Increment(ref _readers);
    public void EndReading() => Interlocked.Decrement(ref _readers);

    /// <summary>The next scene to show; the current one stays until it is ready.</summary>
    public void SetScene(SceneData data)
    {
        if (_next != null) Free(_next);
        _next = new Scene { Data = data };
        foreach (var t in data.Textures.Values) if (t.Mips.Count > 0) AddTexture(t);
        foreach (var d in data.Draws) _next.Meshes.Add(Upload(d));
        foreach (var b in data.Bakes)
        {
            _next.Bakes.Add(new GpuBake { Data = b });
            foreach (var st in b.Stages) BakeProgram(st.Program, st.Fragment, st.Samplers);
        }
    }

    /// <summary>New seed values for the same item.</summary>
    public void SetBakes(IReadOnlyList<BakeData> bakes)
    {
        var s = _next ?? _scene;
        if (s == null || s.Bakes.Count != bakes.Count) return;
        for (int i = 0; i < bakes.Count; i++) s.Bakes[i].Data = bakes[i];
    }

    public void AddSticker(StickerData s)
    {
        _stickers[s.Id] = s;
        foreach (var t in s.Data.Values) if (t.Mips.Count > 0) AddTexture(t);
    }

    /// <summary>Forgets the stickers that aren't in use; their textures leave the card when it needs the room.</summary>
    public void KeepStickers(HashSet<int> used) { foreach (var id in _stickers.Keys.Where(k => !used.Contains(k)).ToList()) _stickers.Remove(id); }

    // ------------------------------------------------------------------ programs

    Program Add(string name, string vertex, string fragment, string[] samplers, ShaderCache.Use use = ShaderCache.Use.Scene)
    {
        var head = Shaders.Header(_gl.Es);
        var p = new Program { Name = name, Vertex = head + vertex, Fragment = head + fragment, Samplers = samplers, Use = use };
        _programs[name] = p;
        p.Built = _cache?.Get(p.Vertex, p.Fragment, use);
        _compile.Enqueue(p);
        return p;
    }

    Program BakeProgram(string name, string fragment, string[] samplers) => _programs.TryGetValue(name, out var p) ? p
        : Add(name, Shaders.FullscreenVertex, fragment, samplers, ShaderCache.Use.Bake);

    /// <summary>Compiles the programs of every paint style in the background, so the first pick of a style doesn't wait.</summary>
    public void Prepare() { foreach (var s in new[] { 6, 8, 1, 7, 0, 2, 3, 4, 5 }) BakeProgram("skin" + s, SkinShader.Fragment(s), SkinShader.Samplers); }

    readonly List<Program> _compiling = new();
    /// <summary>Some programs are still on their way.</summary>
    public bool Compiling => _compile.Count > 0 || _compiling.Count > 0;

    void StepPrograms()
    {
        // start: at most two at a time with a compiler thread in the driver, else one per frame
        for (int n = _compile.Count; n > 0 && _compiling.Count < (_parallelCompile ? 3 : 1); n--)
        {
            var p = _compile.Dequeue();
            if (p.Built is { } built)
            {
                if (!built.IsCompleted) { _compile.Enqueue(p); continue; }      // the shader thread is still at it
                p.Built = null;
                if (built.Result is { } bin)
                {
                    p.Id = _gl.CreateProgram();
                    _gl.LoadBinary(p.Id, bin.Format, bin.Data);
                    if (_gl.GetProgram(p.Id, Gl.LINK_STATUS) != 0) { Finish(p); return; }       // one a frame
                    _gl.DeleteProgram(p.Id);
                }
            }
            p.Vs = _gl.CreateShader(Gl.VERTEX_SHADER, p.Vertex);
            p.Fs = _gl.CreateShader(Gl.FRAGMENT_SHADER, p.Fragment);
            p.Id = _gl.CreateProgram();
            _gl.AttachShader(p.Id, p.Vs);
            _gl.AttachShader(p.Id, p.Fs);
            _gl.LinkProgram(p.Id);
            _compiling.Add(p);
            if (!_parallelCompile) break;
        }
        for (int i = _compiling.Count - 1; i >= 0; i--)
        {
            var p = _compiling[i];
            if (_parallelCompile && _gl.GetProgram(p.Id, Gl.COMPLETION_STATUS) == 0) continue;
            _compiling.RemoveAt(i);
            if (_gl.GetProgram(p.Id, Gl.LINK_STATUS) == 0)
            {
                Error = $"shader {p.Name}: {_gl.ProgramLog(p.Id)} {_gl.ShaderLog(p.Vs)} {_gl.ShaderLog(p.Fs)}";
                Console.Error.WriteLine(Error);
                continue;
            }
            _gl.DeleteShader(p.Vs);
            _gl.DeleteShader(p.Fs);
            Finish(p);
        }
    }

    void Finish(Program p)
    {
        _gl.UseProgram(p.Id);
        for (int s = 0; s < p.Samplers.Length; s++) _gl.Uniform(p.Loc(_gl, p.Samplers[s]), s);
        _gl.UniformBlock(p.Id, "Bones", 0);
        p.Ready = true;
    }

    Program? Use(string name)
    {
        var p = _programs[name];
        if (!p.Ready) return null;
        _gl.UseProgram(p.Id);
        return p;
    }

    // ------------------------------------------------------------------ textures

    Tex AddTexture(TextureData d)
    {
        if (_textures.TryGetValue(d.Key, out var old))
        {
            old.LastUse = _frame;
            if (old.Data != d && d.Data.Length > 64) d.Release();           // it is there, or the same one is on its way
            return old;
        }
        var t = new Tex { Data = d, Width = d.Width, Height = d.Height, NextMip = d.Mips.Count - 1, LastUse = _frame, Levels = new(d.Skip, d.Stored - 1),
            Bytes = d.Mips.Sum(m => (long)m.Length) * (d.MakeMips ? 4 : 3) / 3 };
        _textures[d.Key] = t;
        t.Id = _gl.GenTexture();
        _gl.BindTexture(Gl.TEXTURE_2D, t.Id);
        int levels = d.MakeMips ? 1 + (int)Math.Log2(Math.Max(d.Width, d.Height)) : d.Mips.Count;
        _gl.TexStorage2D(Gl.TEXTURE_2D, levels, d.Format, d.Width, d.Height);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MIN_FILTER, levels > 1 ? Gl.LINEAR_MIPMAP_LINEAR : Gl.LINEAR);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MAG_FILTER, Gl.LINEAR);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_S, Gl.REPEAT);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_T, Gl.REPEAT);
        if (_aniso > 1 && levels > 1) _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MAX_ANISOTROPY, _aniso);
        _uploads.Add(t);
        return t;
    }

    /// <summary>Sends waiting textures to the card for about this many milliseconds: the picture must not wait. Large levels go in
    /// pieces, and the next piece of a level only some frames later: the graphics layer writes them through one buffer, and waits
    /// for the card if that is still read. Other textures go in between. bytes: how much the card gets at most in one frame. Returns
    /// whether it got much.</summary>
    bool StepUploads(double most, int bytes)
    {
        const int Piece = 4 << 20, Apart = 3;
        var began = Stopwatch.GetTimestamp();
        _gl.PixelStore(0x0CF5, 1);      // rows are packed
        int sent = 0;
        for (int i = 0; i < _uploads.Count && (sent == 0 || sent < bytes && Stopwatch.GetElapsedTime(began).TotalMilliseconds < most);)
        {
            var t = _uploads[i];
            if (t.NextRow > 0 && _frame - t.SentAt < Apart) { i++; continue; }
            var d = t.Data!;
            var m = d.Mips[t.NextMip];
            _gl.BindTexture(Gl.TEXTURE_2D, t.Id);
            // compressed ones come in rows of blocks, four pixels high
            int unit = d.Compressed ? 4 : 1, units = (m.Height + unit - 1) / unit, row = m.Length / units;
            int take = Math.Min(units - t.NextRow, Math.Max(1, Piece / row)), y = t.NextRow * unit, h = Math.Min(take * unit, m.Height - y);
            var data = d.Data.AsSpan(m.Offset + t.NextRow * row, take * row);
            if (d.Compressed) _gl.CompressedTexSubImage2D(Gl.TEXTURE_2D, t.NextMip, 0, y, m.Width, h, d.Format, data);
            else _gl.TexSubImage2D(Gl.TEXTURE_2D, t.NextMip, 0, y, m.Width, h, d.PixelFormat, d.PixelType, data);
            sent += data.Length + 16384;
            t.SentAt = _frame;
            if ((t.NextRow += take) < units) continue;
            t.NextRow = 0;
            if (--t.NextMip >= 0) continue;
            if (d.MakeMips) { _gl.GenerateMipmap(Gl.TEXTURE_2D); sent += m.Length / 2; }
            t.Data = null;
            // the card has it now: tens of megabytes less in the program's own memory
            if (d.Data.Length > 64) d.Release();
            _onCard[d.Key] = true;
            _uploads.RemoveAt(i);
        }
        return sent > 1 << 20;
    }

    /// <summary>What a shader needs to read one of the file's own mip levels: how many were left out, and the last one.</summary>
    Vector2 Levels(string key) => key.Length > 0 && _textures.TryGetValue(key, out var t) ? t.Levels : default;

    int Id(string key, string fallback)
    {
        if (key.Length > 0 && _textures.TryGetValue(key, out var t) && t.Ready) { t.LastUse = _frame; return t.Id; }
        return _textures[fallback].Id;
    }

    void Bind(int unit, int id, int target = Gl.TEXTURE_2D)
    {
        _gl.ActiveTexture(unit);
        _gl.BindTexture(target, id);
    }

    /// <summary>How often unused textures are looked for (in frames), and how many pixels of them may stay. The tests ask for less.</summary>
    internal static int CollectEvery = 600;
    internal static long KeepPixels = 120_000_000;

    /// <summary>Textures no scene used for a while leave the card's memory.</summary>
    void Collect()
    {
        if (_frame % CollectEvery != 0 || _next != null || Volatile.Read(ref _readers) > 0) return;
        var keep = new HashSet<string>(_scene?.Data.Textures.Keys ?? Enumerable.Empty<string>());
        foreach (var s in _stickers.Values) keep.UnionWith(s.Textures);
        foreach (var c in new[] { _charm, _nextCharm })
            if (c != null) { keep.UnionWith(c.Data.Textures.Keys); if (c.Data.Slab != null) keep.UnionWith(c.Data.Slab.Textures); }
        keep.UnionWith([_weather.Drops, _weather.Frost, _tag, _nextTag]);
        long total = _textures.Values.Sum(t => (long)t.Width * t.Height);
        foreach (var (k, t) in _textures.Where(t => t.Value.Ready && !keep.Contains(t.Key) && t.Value.Width > 1).OrderBy(t => t.Value.LastUse).ToList())
        {
            if (total < KeepPixels) break;
            total -= (long)t.Width * t.Height;
            _gl.DeleteTexture(t.Id);
            _textures.Remove(k);
            _onCard.TryRemove(k, out _);
        }
    }

    // ------------------------------------------------------------------ meshes

    GpuMesh Upload(DrawData d)
    {
        var m = new GpuMesh { Source = d, Vao = _gl.GenVertexArray(), Vbo = _gl.GenBuffer(), Ibo = _gl.GenBuffer() };
        _gl.BindVertexArray(m.Vao);
        _gl.BindBuffer(Gl.ARRAY_BUFFER, m.Vbo);
        _gl.BufferData<Vertex>(Gl.ARRAY_BUFFER, d.Mesh.Vertices, Gl.STATIC_DRAW);
        _gl.BindBuffer(Gl.ELEMENT_ARRAY_BUFFER, m.Ibo);
        _gl.BufferData<int>(Gl.ELEMENT_ARRAY_BUFFER, d.Mesh.Indices, Gl.STATIC_DRAW);
        Layout(_gl);
        _gl.BindVertexArray(0);
        return m;
    }

    internal static void Layout(Gl _gl)
    {
        const int S = Vertex.Size;
        _gl.VertexAttrib(0, 3, Gl.FLOAT, false, S, 0);
        _gl.VertexAttrib(1, 3, Gl.FLOAT, false, S, 12);
        _gl.VertexAttrib(2, 4, Gl.FLOAT, false, S, 24);
        _gl.VertexAttrib(3, 2, Gl.FLOAT, false, S, 40);
        _gl.VertexAttrib(4, 2, Gl.FLOAT, false, S, 48);
        _gl.VertexAttribI(5, 4, Gl.UNSIGNED_BYTE, S, 56);
        _gl.VertexAttrib(6, 4, Gl.UNSIGNED_BYTE, true, S, 60);
    }

    void Free(Scene s)
    {
        foreach (var m in s.Meshes) Free(m);
        foreach (var b in s.Bakes)
        {
            if (b == _bake) StopBake();
            if (b.Front != null) FreeTarget(b.Front);
        }
    }

    // ------------------------------------------------------------------ baking the skin

    Target NewTarget(int size, bool[] outputs)
    {
        var kind = size + string.Concat(outputs.Select(o => o ? "s" : "l"));
        if (_spare.TryGetValue(kind, out var pool) && pool.Count > 0) return pool.Pop();
        var t = new Target { Size = size, Fbo = _gl.GenFramebuffer(), Kind = kind, Tex = new int[outputs.Length] };
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, t.Fbo);
        int levels = 1 + (int)Math.Log2(size);
        for (int i = 0; i < outputs.Length; i++)
        {
            int id = t.Tex[i] = _gl.GenTexture();
            _gl.BindTexture(Gl.TEXTURE_2D, id);
            _gl.TexStorage2D(Gl.TEXTURE_2D, levels, outputs[i] ? Gl.SRGB8_ALPHA8 : Gl.RGBA8, size, size);
            _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MIN_FILTER, Gl.LINEAR_MIPMAP_LINEAR);
            _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MAG_FILTER, Gl.LINEAR);
            _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_S, Gl.REPEAT);
            _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_T, Gl.REPEAT);
            if (_aniso > 1) _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MAX_ANISOTROPY, _aniso);
            _gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0 + i, Gl.TEXTURE_2D, id, 0);
        }
        _gl.DrawBuffers(outputs.Length);
        if (_gl.CheckFramebuffer() != Gl.FRAMEBUFFER_COMPLETE) Error = "the finish can't be baked on this graphics card";
        return t;
    }

    void FreeTarget(Target t)
    {
        // a few are kept: while the wear is dragged the same ones are filled again and again
        var pool = _spare.TryGetValue(t.Kind, out var p) ? p : _spare[t.Kind] = new();
        if (pool.Count < (t.Size > 1024 ? 1 : 5)) pool.Push(t);
        else Delete(t);
    }

    void Delete(Target t)
    {
        foreach (var x in t.Tex) _gl.DeleteTexture(x);
        _gl.DeleteFramebuffer(t.Fbo);
    }

    void StopBake()
    {
        foreach (var t in _bakeTargets) FreeTarget(t);
        _bakeTargets.Clear();
        _bake = null;
        _bakeFence = DropFence(_bakeFence);
    }

    nint DropFence(nint f) { _gl.DeleteFence(f); return 0; }

    static float WearOf(BakeData b, in FrameView v) => b.Glove ? v.GloveWear : v.Wear;

    void StepBake(in FrameView view)
    {
        // how many strips a frame: one more after a while in which the card was always done before the next frame, half as many at
        // once when it wasn't. A card that was idle runs slowly at first
        if (_bakeFence != 0)
        {
            if (!_gl.FenceDone(_bakeFence))
            {
                if (_frame - _bakeFenceFrame == 1) (_stripsPerFrame, _inTime) = (Math.Max(1, _stripsPerFrame / 2), 0);
                if (_frame - _bakeFenceFrame < 30) return;
            }
            else if (_frame - _bakeFenceFrame <= 1 && ++_inTime >= 12) (_stripsPerFrame, _inTime) = (Math.Min(StripCount / 2, _stripsPerFrame + 1), 0);
            _bakeFence = DropFence(_bakeFence);
        }
        if (_bake == null)
        {
            var s = _next ?? _scene;
            if (s != null)
                foreach (var b in s.Bakes)
                    if (b.Front == null || b.BakedData != b.Data || b.BakedWear != WearOf(b.Data, view)) { _bake = b; break; }
            if (_bake == null) return;
            foreach (var st in _bake.Data.Stages)
                if (!BakeProgram(st.Program, st.Fragment, st.Samplers).Ready || !st.Textures.All(t => t.Length == 0 || t[0] == '@' || !_textures.TryGetValue(t, out var x) || x.Ready)) { _bake = null; return; }
            _bakeData = _bake.Data;
            _bakeWear = WearOf(_bakeData, view);
            _bakeStage = _bakeStrip = 0;
        }
        for (int left = _stripsPerFrame; left > 0 && _bake != null;) left -= Strips(left);
        _bakeFence = _gl.Fence();
        _bakeFenceFrame = _frame;
    }

    /// <summary>Draws the next strips of the bake, at most this many. Returns how many it were.</summary>
    int Strips(int most)
    {
        var st = _bakeData!.Stages[_bakeStage];
        if (_bakeTargets.Count <= _bakeStage) _bakeTargets.Add(NewTarget(st.Size, st.Outputs));
        var tgt = _bakeTargets[_bakeStage];
        var p = Use(st.Program)!;
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, tgt.Fbo);
        _gl.Viewport(0, 0, tgt.Size, tgt.Size);
        _gl.Disable(Gl.DEPTH_TEST);
        _gl.Disable(Gl.BLEND);
        _gl.Disable(Gl.CULL_FACE);
        _gl.Enable(Gl.SCISSOR_TEST);
        int has = 0;
        for (int i = 0; i < st.Textures.Length; i++)
        {
            var key = st.Textures[i];
            if (key.Length > 0 && key[0] == '@')
            {
                has |= 1 << i;
                Bind(i, _bakeTargets[key[1] - '0'].Tex[key[3] - '0']);
                continue;
            }
            bool there = key.Length > 0 && _textures.ContainsKey(key);
            if (there) has |= 1 << i;
            Bind(i, Id(there ? key : "", SceneLoader.Black));
        }
        _gl.Uniform(p.Loc(_gl, "uHas"), has);
        _gl.Uniform(p.Loc(_gl, "uSize"), (float)tgt.Size);
        _gl.Uniform(p.Loc(_gl, "uW"), _bakeWear);
        _gl.Uniform4(p.Loc(_gl, "uP"), st.Params);
        if (st.Xf.Length > 0) _gl.Uniform4(p.Loc(_gl, "uXf"), st.Xf);
        if (st.Colors.Length > 0) _gl.Uniform4(p.Loc(_gl, "uC"), st.Colors);
        _gl.Uniform(p.Loc(_gl, "uRemap"), st.Remap.X, st.Remap.Y);
        _gl.BindVertexArray(_vao);
        // small targets have fewer strips: a strip is always about as much work
        int strips = tgt.Size > 1024 ? StripCount : StripCount / 4, h = tgt.Size / strips, n = 0;
        for (; n < most && _bakeStrip < strips; n++, _bakeStrip++)
        {
            _gl.Scissor(0, _bakeStrip * h, tgt.Size, h);
            _gl.DrawArrays(Gl.TRIANGLES, 0, 3);
        }
        _gl.Disable(Gl.SCISSOR_TEST);
        if (_bakeStrip < strips) return n;
        foreach (var t in tgt.Tex)
        {
            Bind(0, t);
            _gl.GenerateMipmap(Gl.TEXTURE_2D);
        }
        _bakeStrip = 0;
        if (++_bakeStage < _bakeData.Stages.Count) return n;
        var old = _bake!.Front;
        _bake.Front = tgt;
        _bake.BakedWear = _bakeWear;
        _bake.BakedData = _bakeData;
        _bake = null;
        _bakeTargets.RemoveAt(_bakeTargets.Count - 1);
        foreach (var t in _bakeTargets) FreeTarget(t);
        _bakeTargets.Clear();
        if (old != null) FreeTarget(old);
        return n;
    }

    // ------------------------------------------------------------------ the frame

    bool NextReady() => _next is { } n && _envTex != 0 && n.Bakes.All(b => b.Front != null) && _programs["mesh"].Ready && _programs["present"].Ready
        && n.Data.Textures.Keys.All(k => !_textures.TryGetValue(k, out var t) || t.Ready);

    void UploadStudio()
    {
        if (_envTex != 0 || _studio == null) return;
        _envTex = _gl.GenTexture();
        _gl.BindTexture(Gl.TEXTURE_CUBE_MAP, _envTex);
        _gl.TexStorage2D(Gl.TEXTURE_CUBE_MAP, Studio.Levels, Gl.RGBA16F, Studio.Size, Studio.Size);
        for (int l = 0; l < Studio.Levels; l++)
            for (int f = 0; f < 6; f++)
                _gl.TexSubImage2D(Gl.TEXTURE_CUBE_MAP_POSITIVE_X + f, l, 0, 0, Studio.Size >> l, Studio.Size >> l, Gl.RGBA, Gl.HALF_FLOAT, _studio.Faces[l][f]);
        _gl.TexParameter(Gl.TEXTURE_CUBE_MAP, Gl.TEXTURE_MIN_FILTER, Gl.LINEAR_MIPMAP_LINEAR);
        _gl.TexParameter(Gl.TEXTURE_CUBE_MAP, Gl.TEXTURE_MAG_FILTER, Gl.LINEAR);
        _gl.TexParameter(Gl.TEXTURE_CUBE_MAP, Gl.TEXTURE_WRAP_S, Gl.CLAMP_TO_EDGE);
        _gl.TexParameter(Gl.TEXTURE_CUBE_MAP, Gl.TEXTURE_WRAP_T, Gl.CLAMP_TO_EDGE);
        _gl.TexParameter(Gl.TEXTURE_CUBE_MAP, Gl.TEXTURE_WRAP_R, Gl.CLAMP_TO_EDGE);
    }

    // ------------------------------------------------------------------ the look of a map (GameLook)

    bool _hdr;                                          // the card can draw into pictures with bright light
    LookData? _look;
    int _table, _noTable, _bloomFbo, _bloomW, _bloomH;
    readonly int[] _level = new int[4], _spare4 = new int[4];

    /// <summary>The look from the next frame on; null: neutral.</summary>
    public void SetLook(LookData? look)
    {
        _look = look;
        _gl.DeleteTexture(_table);
        _table = look?.Table is { } t ? _gl.ColorCube(32, t) : 0;
    }

    public LookData? Look => _look;

    /// <summary>The bloom of the finished scene into a small picture, as the game makes it: what is bright, four times smaller and smaller,
    /// each blurred, and all together again. As large as in a game that is 1080 pixels high. 0: none.</summary>
    int Bloom(LookData look, int w, int h, float exposure, bool burns, bool sparks)
    {
        if (!_hdr || look.Strongest < 1e-5f && !burns && !sparks || Use("bloom") is null || Use("blur") is null || Use("join") is null) return 0;
        int bh = 270, bw = Math.Clamp((int)MathF.Round(bh * (w / (float)h)), 32, 1024);
        if (_bloomFbo == 0) _bloomFbo = _gl.GenFramebuffer();
        if (bw != _bloomW || bh != _bloomH)
        {
            (_bloomW, _bloomH) = (bw, bh);
            for (int i = 0; i < 8; i++)
            {
                var set = i < 4 ? _level : _spare4;
                _gl.DeleteTexture(set[i & 3]);
                set[i & 3] = _gl.GenTexture();
                _gl.BindTexture(Gl.TEXTURE_2D, set[i & 3]);
                _gl.TexStorage2D(Gl.TEXTURE_2D, 1, Gl.RGBA16F, Math.Max(1, bw >> (i & 3)), Math.Max(1, bh >> (i & 3)));
                _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MIN_FILTER, Gl.LINEAR);
                _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MAG_FILTER, Gl.LINEAR);
                _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_S, Gl.CLAMP_TO_EDGE);
                _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_T, Gl.CLAMP_TO_EDGE);
            }
        }
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, _bloomFbo);
        _gl.BindVertexArray(_vao);
        void Into(int texture, int level)
        {
            _gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0, Gl.TEXTURE_2D, texture, 0);
            _gl.Viewport(0, 0, Math.Max(1, bw >> level), Math.Max(1, bh >> level));
        }
        float X(int level) => 1f / Math.Max(1, bw >> level);
        float Y(int level) => 1f / Math.Max(1, bh >> level);
        var p = Use("bloom")!;
        Into(_level[0], 0);
        Bind(0, _sceneTex);
        _gl.Uniform(p.Loc(_gl, "uStep"), X(0) / 4, Y(0) / 4, exposure, look.Strongest);
        float width = Math.Max(look.Width, 1e-4f);
        _gl.Uniform(p.Loc(_gl, "uThreshold"), -look.Threshold / width, 1 / width);
        // the second drawing of the flames: 6 times as bright and added twice, against 2.75 times and three times in the picture
        _gl.Uniform(p.Loc(_gl, "uGlow"), burns ? 6 * 3 / (2.75f * 4) : sparks ? 1f : 0f);
        Bind(1, burns ? _fireTex : sparks ? _glowTex : Id(SceneLoader.Black, SceneLoader.Black));
        _gl.DrawArrays(Gl.TRIANGLES, 0, 3);
        p = Use("blur")!;
        void Step(int from, int into, int level, float x, float y)
        {
            Into(into, level);
            Bind(0, from);
            _gl.Uniform(p.Loc(_gl, "uStep"), x, y);
            _gl.DrawArrays(Gl.TRIANGLES, 0, 3);
        }
        for (int l = 0; l < 4; l++)
        {
            if (l > 0) Step(_level[l - 1], _level[l], l, 0, 0);
            Step(_level[l], _spare4[l], l, X(l), 0);
            Step(_spare4[l], _level[l], l, 0, Y(l));
        }
        p = Use("join")!;
        Vector3 Tint(int i) => i < look.Tints.Length && i < look.Weights.Length ? new Vector3(look.Tints[i][0], look.Tints[i][1], look.Tints[i][2]) * look.Weights[i] : default;
        int smaller = _level[3];
        for (int l = 2; l >= 0; l--)
        {
            Into(_spare4[l], l);
            Bind(0, smaller);
            Bind(1, _level[l]);
            Vector3 s = l == 2 ? Tint(4) : Vector3.One, own = l == 0 ? Tint(0) + Tint(1) : Tint(l + 1);
            _gl.Uniform(p.Loc(_gl, "uStep"), X(l), Y(l));
            _gl.Uniform(p.Loc(_gl, "uSmaller"), s.X, s.Y, s.Z);
            _gl.Uniform(p.Loc(_gl, "uLevel"), own.X, own.Y, own.Z);
            _gl.DrawArrays(Gl.TRIANGLES, 0, 3);
            smaller = _spare4[l];
        }
        return smaller;
    }

    /// <summary>The scene's picture on its way to the window.</summary>
    void Finish(Program p, LookData? look, int bloom, float exposure, bool flip)
    {
        Bind(0, _sceneTex);
        _gl.Uniform(p.Loc(_gl, "uPart"), 1, 1, flip ? 1 : 0, look != null ? 1 : 0);
        if (_noTable == 0) _noTable = _gl.ColorCube(1, stackalloc byte[4]);
        Bind(1, bloom != 0 ? bloom : Id(SceneLoader.Black, SceneLoader.Black));
        Bind(2, _table != 0 ? _table : _noTable, Gl.TEXTURE_3D);
        if (look == null) return;
        _gl.Uniform(p.Loc(_gl, "uCurve"), look.Shoulder, look.Linear, look.Linear * look.Angle, look.White);
        _gl.Uniform(p.Loc(_gl, "uToe"), look.Toe * look.ToeNum, look.Toe * look.ToeDenom, look.ToeNum / look.ToeDenom, 1 / look.Curve(look.White));
        float most = Math.Max(look.Strongest, 1e-5f);
        bool blooms = bloom != 0;
        _gl.Uniform(p.Loc(_gl, "uBloom"), blooms ? look.Add / most : 0, blooms ? look.Screen / most : 0, blooms ? look.Blur / most : 0, blooms ? look.Blur : 0);
        _gl.Uniform(p.Loc(_gl, "uLook"), exposure, _table != 0 ? 1 : 0);
    }

    void Resize(int w, int h)
    {
        if (w == _rtW && h == _rtH) return;
        _rtW = w;
        _rtH = h;
        _gl.DeleteRenderbuffer(_msColor);
        _gl.DeleteRenderbuffer(_msDepth);
        _gl.DeleteTexture(_sceneTex);
        if (_msFbo == 0) { _msFbo = _gl.GenFramebuffer(); _sceneFbo = _gl.GenFramebuffer(); }
        _msColor = _gl.GenRenderbuffer();
        _gl.RenderbufferStorage(_msColor, _samples, _hdr ? Gl.RGBA16F : Gl.SRGB8_ALPHA8, w, h);
        _msDepth = _gl.GenRenderbuffer();
        _gl.RenderbufferStorage(_msDepth, _samples, Gl.DEPTH_COMPONENT24, w, h);
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, _msFbo);
        _gl.FramebufferRenderbuffer(Gl.COLOR_ATTACHMENT0, _msColor);
        _gl.FramebufferRenderbuffer(Gl.DEPTH_ATTACHMENT, _msDepth);
        if (_gl.CheckFramebuffer() != Gl.FRAMEBUFFER_COMPLETE)
        {
            if (_hdr)
            {
                // without bright light: no bloom, everything else as before
                _hdr = false;
                _rtW = 0;
                Resize(w, h);
                return;
            }
            Error = "the 3D view can't draw on this graphics card";
        }
        _sceneTex = _gl.GenTexture();
        _gl.BindTexture(Gl.TEXTURE_2D, _sceneTex);
        _gl.TexStorage2D(Gl.TEXTURE_2D, 1, _hdr ? Gl.RGBA16F : Gl.SRGB8_ALPHA8, w, h);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MIN_FILTER, Gl.LINEAR);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MAG_FILTER, Gl.LINEAR);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_S, Gl.CLAMP_TO_EDGE);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_T, Gl.CLAMP_TO_EDGE);
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, _sceneFbo);
        _gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0, Gl.TEXTURE_2D, _sceneTex, 0);
    }

    /// <summary>Follows how far the card is behind: late frames make the 3D picture smaller, steady ones larger again.</summary>
    void Pace()
    {
        while (_frameFences.Count > 0 && _gl.FenceDone(_frameFences.Peek().Fence))
        {
            var f = _frameFences.Dequeue();
            _gl.DeleteFence(f.Fence);
            if (_frame - f.Frame > 2 && Stopwatch.GetElapsedTime(f.At).TotalMilliseconds > Behind) { _late++; _good = 0; }
            else _good++;
        }
        if (!AdaptiveScale) return;
        if (_frameFences.Count > 3 && Stopwatch.GetElapsedTime(_frameFences.Peek().At).TotalMilliseconds > Behind) { _late++; _good = 0; }
        if (_late > 12 && _scale > 0.5f) { _scale = Math.Max(0.5f, _scale - 0.15f); _late = 0; _good = 0; }
        else if (_good > 600 && _scale < 1) { _scale = Math.Min(1, _scale + 0.15f); _good = 0; _late = 0; }
        else if (_good > 60) _late = 0;
    }

    /// <summary>Draws a frame into the framebuffer, w x h pixels. flip: the target's first row is the top (a window of ANGLE).</summary>
    public void Render(int target, int w, int h, in FrameView view, bool flip = false)
    {
        _frame++;
        var sw = Stopwatch.GetTimestamp();
        double Ms() { var n = Stopwatch.GetTimestamp(); var d = (n - sw) * 1000.0 / Stopwatch.Frequency; sw = n; return d; }
        Pace();
        StepPrograms();
        var a = Ms();
        UploadStudio();
        // not both in one frame while something is shown: the card has the window to draw as well
        bool much = StepUploads(_scene != null ? 1.5 : 8, _scene != null ? 4 << 20 : 64 << 20);
        var b = Ms();
        if (!much || _scene == null || (_frame & 3) == 0) StepBake(view);
        StepCharm();
        var c = Ms();
        Trace = a + b + c > 5 ? $"[programs {a:0.0}, uploads {b:0.0}, bake {c:0.0}]" : "";
        Collect();

        int rw = Math.Max(16, (int)(w * _scale)), rh = Math.Max(16, (int)(h * _scale));
        Resize(rw, rh);
        // ready before the first shot
        if (view.Effects != null && _hdr) { FireTarget(rw, rh); GlowTarget(rw, rh); }
        bool burns = Flames(view, rw, rh), sparks = !burns && Sparks(view, rw, rh);
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, _msFbo);
        _gl.Viewport(0, 0, rw, rh);
        _gl.DepthMask(true);
        _gl.Clear(Gl.DEPTH_BUFFER_BIT);
        _gl.Disable(Gl.DEPTH_TEST);
        _gl.Disable(Gl.BLEND);
        _gl.Disable(Gl.CULL_FACE);
        _gl.BindVertexArray(_vao);
        if (Use("background") is { } bg)
        {
            _gl.Uniform(bg.Loc(_gl, "uTop"), Top.X, Top.Y, Top.Z, 1);
            _gl.Uniform(bg.Loc(_gl, "uBottom"), Bottom.X, Bottom.Y, Bottom.Z, 1);
            _gl.DrawArrays(Gl.TRIANGLES, 0, 3);
        }
        else { _gl.ClearColor(Bottom.X, Bottom.Y, Bottom.Z, 0); _gl.Clear(Gl.COLOR_BUFFER_BIT); }
        void FireLayer(float depth)
        {
            _gl.Enable(Gl.BLEND);
            _gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA, Gl.ZERO, Gl.ONE);
            _gl.Uniform(Use("firelayer")!.Loc(_gl, "uDepth"), depth);
            Bind(0, _fireTex);
            _gl.BindVertexArray(_vao);
            _gl.DrawArrays(Gl.TRIANGLES, 0, 3);
            _gl.Disable(Gl.BLEND);
        }
        if ((burns || sparks) && !view.World) FireLayer(0);
        if (_scene != null && _envTex != 0) Draw(_scene, view);
        if ((burns || sparks) && view.World && MathF.Abs(_fireDepth) < 1)
        {
            // where the flash or the flame is: the body hides it, or it shines in front of the body
            _gl.Enable(Gl.DEPTH_TEST);
            _gl.DepthMask(false);
            FireLayer(_fireDepth);
            _gl.DepthMask(true);
            _gl.Disable(Gl.DEPTH_TEST);
        }

        var d = Ms();
        _gl.BindFramebuffer(Gl.READ_FRAMEBUFFER, _msFbo);
        _gl.BindFramebuffer(Gl.DRAW_FRAMEBUFFER, _sceneFbo);
        _gl.Blit(rw, rh, rw, rh, Gl.COLOR_BUFFER_BIT, Gl.NEAREST);
        _gl.Invalidate(Gl.READ_FRAMEBUFFER, Gl.COLOR_ATTACHMENT0);
        _gl.Disable(Gl.DEPTH_TEST);
        _gl.Disable(Gl.BLEND);
        // the maps of a material are shown as they are
        var look = view.Map == 0 && !view.Plain ? _look : null;
        float exposure = look?.Bias ?? 1;
        int bloom = look != null ? Bloom(look, w, h, 1, burns, sparks) : 0;        // (the game leaves the look's own exposure out of it)
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, target);
        _gl.Viewport(0, 0, w, h);
        if (!_gl.Es) _gl.Disable(Gl.FRAMEBUFFER_SRGB);
        if (Use("present") is { } pr)
        {
            Finish(pr, look, bloom, exposure, flip);
            _gl.BindVertexArray(_vao);
            _gl.DrawArrays(Gl.TRIANGLES, 0, 3);
        }
        if (!_gl.Es) _gl.Enable(Gl.FRAMEBUFFER_SRGB);
        var e = Ms();
        // the next scene takes over between two frames: its pose comes with the next view
        if (NextReady())
        {
            if (_scene != null) Free(_scene);
            _scene = _next;
            _next = null;
        }
        _frameFences.Enqueue((_gl.Fence(), _frame, Stopwatch.GetTimestamp()));
        _gl.BindVertexArray(0);
        var f = Ms();
        _gl.Flush();
        var g = Ms();
        if (a + b + c + d + e + f + g > 5) Trace = $"[programs {a:0.0}, uploads {b:0.0}, bake {c:0.0}, draw {d:0.0}, present {e:0.0}, swap {f:0.0}, flush {g:0.0}]";
    }

    void Common(Program p, in FrameView v, in Matrix4x4 viewProj, in Matrix4x4 env, int envUnit)
    {
        _gl.UniformMatrix(p.Loc(_gl, "uViewProj"), viewProj);
        _gl.UniformMatrix(p.Loc(_gl, "uModel"), v.Model);
        if (envUnit < 0) return;
        _gl.UniformMatrix(p.Loc(_gl, "uEnvRot"), env);
        _gl.Uniform(p.Loc(_gl, "uEnvMips"), (float)(Studio.Levels - 1));
        _gl.Uniform4(p.Loc(_gl, "uSh"), _studio!.Sh);
        _gl.Uniform(p.Loc(_gl, "uEye"), v.Eye.X, v.Eye.Y, v.Eye.Z);
        Matrix4x4.Invert(env, out var back);
        var key = Vector3.TransformNormal(Studio.Key, back);
        _gl.Uniform(p.Loc(_gl, "uKey"), key.X, key.Y, key.Z);
        _gl.Uniform(p.Loc(_gl, "uMirror"), v.Mirrored ? -1f : 1f);
        _gl.Uniform(p.Loc(_gl, "uMap"), v.Map);
        _gl.Uniform(p.Loc(_gl, "uFlakes"), v.SmallFlakes ? 2.5f : 1.75f);
        Bind(envUnit, _envTex, Gl.TEXTURE_CUBE_MAP);
    }

    /// <summary>Gives the shader the bones of a mesh. False: it stands still.</summary>
    bool Bones(DrawData d, Matrix4x4[]? pose, Matrix4x4? rag = null)
    {
        int cloth = rag != null && d.Group == DrawGroup.Weapon ? Array.IndexOf(d.Mesh.BoneNames, "molotov_rag_jiggle") : -1;
        bool posed = d.Skinned && pose != null;
        if (!posed && cloth < 0) return false;
        int n = Math.Min(posed ? d.PoseBones.Length : d.Mesh.BoneNames.Length, BoneRows / 3);
        for (int i = 0; i < n; i++)
        {
            int b = posed ? d.PoseBones[i] : -1;
            var m = b >= 0 && b < pose!.Length ? d.InverseBind[i] * pose[b] : Matrix4x4.Identity;
            if (i == cloth) m = rag!.Value * m;
            int o = i * 12;
            (_rows[o], _rows[o + 1], _rows[o + 2], _rows[o + 3]) = (m.M11, m.M21, m.M31, m.M41);
            (_rows[o + 4], _rows[o + 5], _rows[o + 6], _rows[o + 7]) = (m.M12, m.M22, m.M32, m.M42);
            (_rows[o + 8], _rows[o + 9], _rows[o + 10], _rows[o + 11]) = (m.M13, m.M23, m.M33, m.M43);
        }
        _gl.BindBuffer(Gl.UNIFORM_BUFFER, _ubo);
        _gl.BufferData(Gl.UNIFORM_BUFFER, BoneRows * 16, Gl.STREAM_DRAW);
        _gl.BufferSubData<float>(Gl.UNIFORM_BUFFER, 0, _rows.AsSpan(0, n * 12));
        return true;
    }

    /// <summary>Every bone at one place: a rigid mesh somewhere else.</summary>
    void All(in Matrix4x4 m)
    {
        for (int o = 0; o < BoneRows * 4; o += 12)
        {
            (_rows[o], _rows[o + 1], _rows[o + 2], _rows[o + 3]) = (m.M11, m.M21, m.M31, m.M41);
            (_rows[o + 4], _rows[o + 5], _rows[o + 6], _rows[o + 7]) = (m.M12, m.M22, m.M32, m.M42);
            (_rows[o + 8], _rows[o + 9], _rows[o + 10], _rows[o + 11]) = (m.M13, m.M23, m.M33, m.M43);
            if (o >= 7 * 12) break;
        }
        _gl.BindBuffer(Gl.UNIFORM_BUFFER, _ubo);
        _gl.BufferData(Gl.UNIFORM_BUFFER, BoneRows * 16, Gl.STREAM_DRAW);
        _gl.BufferSubData<float>(Gl.UNIFORM_BUFFER, 0, _rows.AsSpan(0, 8 * 12));
    }

    static bool Shown(DrawData d, in FrameView v) => d.Group switch { DrawGroup.StatTrak => v.StatTrak, DrawGroup.NameTag => v.NameTag, DrawGroup.Kit => v.Kit, DrawGroup.Tool => v.Tool, DrawGroup.WireBlue => v.Tool && v.Wires != Defusing.GreenYellow,
        DrawGroup.WireGreen1 => v.Tool && v.Wires == Defusing.GreenYellow, DrawGroup.WireYellow => v.Tool && v.Wires != Defusing.BlueGreen, DrawGroup.WireGreen2 => v.Tool && v.Wires == Defusing.BlueGreen, DrawGroup.Shell => false, _ => true };

    void Draw(Scene s, in FrameView v)
    {
        var viewProj = v.View * v.Projection;
        var env = v.View;
        env.M41 = env.M42 = env.M43 = 0;
        _gl.BindBufferBase(Gl.UNIFORM_BUFFER, 0, _ubo);
        _gl.Enable(Gl.DEPTH_TEST);
        _gl.DepthFunc(Gl.LEQUAL);
        if (Use("mesh") is not { } p) return;
        Common(p, v, viewProj, env, 5);
        foreach (var m in s.Meshes)
        {
            if (!Shown(m.Source, v)) continue;
            _gl.Uniform(p.Loc(_gl, "uSkinned"), Bones(m.Source, v.Bones, v.Rag) ? 1 : 0);
            DrawParts(p, s, m, false, v);
        }
        if (v.Effects is { Shells.Count: > 0 } fx && v.Map == 0)
            foreach (var (mesh, place) in fx.Shells)
            {
                if (s.Meshes.FirstOrDefault(m => m.Source == mesh) is not { } shell) continue;
                All(place);
                _gl.Uniform(p.Loc(_gl, "uSkinned"), 1);
                DrawParts(p, s, shell, false, v);
            }
        foreach (var m in s.Meshes)
            if (m.Source.Group == DrawGroup.Weapon && m.Source.Materials.Any(x => x.Charm != null)) DrawLooks(m, v.Bones, v.LiquidUp == default ? Vector3.UnitZ : v.LiquidUp, v, viewProj, env, false, true);
        Stickers(s, v, viewProj, env, false);
        if (_charm is { } c && v.CharmBones != null)
        {
            if (c.Mesh.Source.Materials.Any(m => m.Charm is { Refract.W: > 0 })) CopyPicture();
            DrawLooks(c.Mesh, v.CharmBones, v.CharmUp, v, viewProj, env, false);
            if (c.Data.Slab != null) Stickers(s, v, viewProj, env, true);
        }
        // glass last
        bool glass = s.Meshes.Any(m => m.Source.Materials.Any(x => x.Translucent && !x.Hidden)), charmGlass = _charm is { } cg && v.CharmBones != null && cg.Mesh.Source.Materials.Any(x => x.Translucent && !x.Hidden);
        bool adds = false;
        foreach (var m in s.Meshes) adds |= glass && Shown(m.Source, v) && m.Source.Materials.Any(x => x.Adds && !x.Hidden);
        if (adds) CopyPicture();
        if (glass || charmGlass)
        {
            _gl.Enable(Gl.BLEND);
            _gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA, Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA);
            _gl.DepthMask(false);
            if (glass)
            {
                p = Use("mesh")!;
                Bind(5, _envTex, Gl.TEXTURE_CUBE_MAP);
                foreach (var m in s.Meshes)
                {
                    if (!Shown(m.Source, v) || !m.Source.Materials.Any(x => x.Translucent)) continue;
                    _gl.Uniform(p.Loc(_gl, "uSkinned"), Bones(m.Source, v.Bones) ? 1 : 0);
                    DrawParts(p, s, m, true, v);
                }
            }
            if (charmGlass) DrawLooks(_charm!.Mesh, v.CharmBones, v.CharmUp, v, viewProj, env, true);
        }
        Outlines(s, v, viewProj, env);
        _gl.DepthMask(true);
        _gl.Disable(Gl.BLEND);
        _gl.Disable(Gl.CULL_FACE);
    }

    int _fireVao, _fireVbo, _fireFbo, _fireTex, _fireW, _fireH;
    float _fireDepth;                   // how far away it is, as the depth buffer counts

    static float DepthOf(Vector3 at, in Matrix4x4 viewProj)
    {
        var p = Vector4.Transform(new Vector4(at, 1), viewProj);
        return p.W > 0 ? p.Z / p.W : 2;
    }

    /// <summary>The flames into a picture of their own, where they can add up far beyond white. False: there are none.</summary>
    bool Flames(in FrameView v, int w, int h)
    {
        if (v.Fire is not { Count: > 0 } fire || v.Map != 0 || !_hdr || _scene == null || Use("firelayer") == null) return false;
        var viewProj = v.View * v.Projection;
        if (!_textures.TryGetValue(fire.Flames.Texture, out var a) || !a.Ready || !_textures.TryGetValue(fire.Blue.Texture, out var b) || !b.Ready || Use("fire") is not { } p) return false;
        FirePicture(w, h);
        p = Use("fire")!;
        _gl.UniformMatrix(p.Loc(_gl, "uViewProj"), viewProj);
        // the camera's axes in the world
        var corners = fire.Corners(new(v.View.M11, v.View.M21, v.View.M31), new(v.View.M12, v.View.M22, v.View.M32), out int blues);
        if (v.World)
        {
            var mid = Vector3.Zero;
            foreach (ref readonly var q in corners) mid += q.Pos;
            _fireDepth = DepthOf(mid / Math.Max(1, corners.Length) + (v.View.M13 != 0 || v.View.M23 != 0 ? new Vector3(v.View.M13, v.View.M23, v.View.M33) * -2 : default), viewProj);
        }
        if (_fireVao == 0)
        {
            (_fireVao, _fireVbo) = (_gl.GenVertexArray(), _gl.GenBuffer());
            _gl.BindVertexArray(_fireVao);
            _gl.BindBuffer(Gl.ARRAY_BUFFER, _fireVbo);
            _gl.VertexAttrib(0, 3, Gl.FLOAT, false, FireVertex.Size, 0);
            _gl.VertexAttrib(1, 2, Gl.FLOAT, false, FireVertex.Size, 12);
            _gl.VertexAttrib(2, 2, Gl.FLOAT, false, FireVertex.Size, 20);
            _gl.VertexAttrib(3, 1, Gl.FLOAT, false, FireVertex.Size, 28);
            _gl.VertexAttrib(4, 4, Gl.FLOAT, false, FireVertex.Size, 32);
        }
        _gl.BindVertexArray(_fireVao);
        _gl.BindBuffer(Gl.ARRAY_BUFFER, _fireVbo);
        _gl.BufferData(Gl.ARRAY_BUFFER, corners, Gl.STREAM_DRAW);
        _gl.Enable(Gl.BLEND);
        _gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA, Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA);
        _gl.DepthMask(false);
        Bind(0, Id(fire.Blue.Texture, SceneLoader.Black));
        if (blues > 0) _gl.DrawArrays(Gl.TRIANGLES, 0, blues);
        Bind(0, Id(fire.Flames.Texture, SceneLoader.Black));
        if (corners.Length > blues) _gl.DrawArrays(Gl.TRIANGLES, blues, corners.Length - blues);
        _gl.DepthMask(true);
        _gl.Disable(Gl.BLEND);
        return true;
    }

    void FirePicture(int w, int h)
    {
        FireTarget(w, h);
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, _fireFbo);
        _gl.Viewport(0, 0, w, h);
        _gl.Disable(Gl.DEPTH_TEST);
        _gl.Disable(Gl.CULL_FACE);
        _gl.ClearColor(0, 0, 0, 0);
        _gl.Clear(Gl.COLOR_BUFFER_BIT);
    }

    void FireTarget(int w, int h)
    {
        if (_fireW != w || _fireH != h)
        {
            (_fireW, _fireH) = (w, h);
            if (_fireFbo == 0) _fireFbo = _gl.GenFramebuffer();
            _gl.DeleteTexture(_fireTex);
            _fireTex = Picture(w, h);
            _gl.BindFramebuffer(Gl.FRAMEBUFFER, _fireFbo);
            _gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0, Gl.TEXTURE_2D, _fireTex, 0);
        }
    }

    int _fxVao, _fxVbo, _glowFbo, _glowTex, _glowW, _glowH;
    readonly Vector4[] _ramp = new Vector4[6];

    /// <summary>Muzzle flashes, smoke and tracers into the same picture, and what only glows into a smaller one for the bloom.</summary>
    bool Sparks(in FrameView v, int w, int h)
    {
        if (v.Effects is not { Busy: true } stage || v.Map != 0 || !_hdr || _scene == null || Use("firelayer") == null || Use("effect") is not { } p) return false;
        stage.Build(new(v.View.M11, v.View.M21, v.View.M31), new(v.View.M12, v.View.M22, v.View.M32), v.Eye, v.HandEye, v.WorldScale, 0.8f);
        if (stage.Batches.Count == 0) return false;
        if (v.World)
        {
            // the first thing that was set off sits at the muzzle
            var first = stage.Corners.Slice(stage.Batches[0].Start, stage.Batches[0].Count);
            var mid = Vector3.Zero;
            foreach (ref readonly var q in first) mid += q.Pos;
            _fireDepth = DepthOf(mid / Math.Max(1, first.Length), v.View * v.Projection);
        }
        FirePicture(w, h);
        GlowTarget(w, h);
        int gw = _glowW, gh = _glowH;
        p = Use("effect")!;
        _gl.UniformMatrix(p.Loc(_gl, "uViewProj"), v.View * v.Projection);
        if (_fxVao == 0)
        {
            (_fxVao, _fxVbo) = (_gl.GenVertexArray(), _gl.GenBuffer());
            _gl.BindVertexArray(_fxVao);
            _gl.BindBuffer(Gl.ARRAY_BUFFER, _fxVbo);
            _gl.VertexAttrib(0, 3, Gl.FLOAT, false, EffectVertex.Size, 0);
            _gl.VertexAttrib(1, 2, Gl.FLOAT, false, EffectVertex.Size, 12);
            _gl.VertexAttrib(2, 2, Gl.FLOAT, false, EffectVertex.Size, 20);
            _gl.VertexAttrib(3, 1, Gl.FLOAT, false, EffectVertex.Size, 28);
            _gl.VertexAttrib(4, 4, Gl.FLOAT, false, EffectVertex.Size, 32);
            _gl.VertexAttrib(5, 2, Gl.FLOAT, false, EffectVertex.Size, 48);
            _gl.VertexAttrib(6, 2, Gl.FLOAT, false, EffectVertex.Size, 56);
        }
        _gl.BindVertexArray(_fxVao);
        _gl.BindBuffer(Gl.ARRAY_BUFFER, _fxVbo);
        _gl.BufferData(Gl.ARRAY_BUFFER, stage.Corners, Gl.STREAM_DRAW);
        _gl.Enable(Gl.BLEND);
        _gl.DepthMask(false);
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
            {
                _gl.BindFramebuffer(Gl.FRAMEBUFFER, _glowFbo);
                _gl.Viewport(0, 0, gw, gh);
                _gl.ClearColor(0, 0, 0, 0);
                _gl.Clear(Gl.COLOR_BUFFER_BIT);
            }
            foreach (var b in stage.Batches)
            {
                var d = b.Draw;
                if (d.Glow != (pass == 1)) continue;
                _gl.BlendEquation(d.Blend == EffectBlend.Lighten ? Gl.MAX : Gl.FUNC_ADD);
                if (d.Blend == EffectBlend.Lighten) _gl.BlendFunc(Gl.ONE, Gl.ONE, Gl.ONE, Gl.ONE);
                else _gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA, Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA);
                _gl.Uniform(p.Loc(_gl, "uLook"), b.Factor, 0, b.Second, b.Third);
                // what the colour is multiplied by its opacity for, and how much it hides what is behind it
                _gl.Uniform(p.Loc(_gl, "uOut"), d.Blend == EffectBlend.BlendAdd ? 0 : 1, d.Blend switch { EffectBlend.Add => 0, EffectBlend.HalfBlendAdd => 0.5f, _ => 1 });
                float Edge(int l) => l < d.Layers.Count && d.Layers[l] is { Clamp: true, Sheet: false } ? 1 : 0;
                _gl.Uniform(p.Loc(_gl, "uClamp"), Edge(0), Edge(1), Edge(2));
                int Code(int l) => l < d.Layers.Count ? d.Layers[l].Mix * 8 + d.Layers[l].Mode : 0;
                _gl.Uniform(p.Loc(_gl, "uMix"), Code(0), Code(1), Code(2), d.Ramp.Length);
                Array.Clear(_ramp);
                d.Ramp.CopyTo(_ramp, 0);
                _gl.Uniform4(p.Loc(_gl, "uRamp"), _ramp);
                for (int l = 0; l < 3; l++) Bind(l, Id(l < d.Layers.Count ? d.Layers[l].Key : "", l == 0 ? SceneLoader.Black : SceneLoader.White));
                _gl.DrawArrays(Gl.TRIANGLES, b.Start, b.Count);
            }
        }
        _gl.BlendEquation(Gl.FUNC_ADD);
        _gl.DepthMask(true);
        _gl.Disable(Gl.BLEND);
        return true;
    }

    void GlowTarget(int w, int h)
    {
        int gw = Math.Max(16, w / 2), gh = Math.Max(16, h / 2);
        if (_glowW != gw || _glowH != gh)
        {
            (_glowW, _glowH) = (gw, gh);
            if (_glowFbo == 0) _glowFbo = _gl.GenFramebuffer();
            _gl.DeleteTexture(_glowTex);
            _glowTex = Picture(gw, gh);
            _gl.BindFramebuffer(Gl.FRAMEBUFFER, _glowFbo);
            _gl.FramebufferTexture(Gl.COLOR_ATTACHMENT0, Gl.TEXTURE_2D, _glowTex, 0);
        }
    }

    int Picture(int w, int h)
    {
        int t = _gl.GenTexture();
        _gl.BindTexture(Gl.TEXTURE_2D, t);
        _gl.TexStorage2D(Gl.TEXTURE_2D, 1, Gl.RGBA16F, w, h);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MIN_FILTER, Gl.LINEAR);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_MAG_FILTER, Gl.LINEAR);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_S, Gl.CLAMP_TO_EDGE);
        _gl.TexParameter(Gl.TEXTURE_2D, Gl.TEXTURE_WRAP_T, Gl.CLAMP_TO_EDGE);
        return t;
    }

    void Weather(Program p, in FrameView v, int kind)
    {
        bool on = kind >= 0 && _weather.Drops.Length > 0 && _textures.TryGetValue(_weather.Drops, out var d) && d.Ready && _textures.TryGetValue(_weather.Frost, out var f) && f.Ready;
        _gl.Uniform(p.Loc(_gl, "uWeather"), on ? v.Wet : 0, on ? v.Frost : 0, v.Seconds, Math.Max(0, kind));
    }

    void DrawParts(Program p, Scene? s, GpuMesh mesh, bool translucent, in FrameView v)
    {
        _gl.BindVertexArray(mesh.Vao);
        for (int i = 0; i < mesh.Source.Mesh.Parts.Count; i++)
        {
            var m = mesh.Source.Materials[i];
            if (m.Hidden || m.Translucent != translucent || m.Charm != null) continue;
            DrawPart(p, mesh, i, m.Bake >= 0 && s != null && m.Bake < s.Bakes.Count ? s.Bakes[m.Bake].Front : null, v, m.Weather);
        }
    }

    readonly Vector4[] _patches = new Vector4[6], _eye = new Vector4[8];

    void DrawPart(Program p, GpuMesh mesh, int i, Target? bake, in FrameView v, int weather)
    {
        var part = mesh.Source.Mesh.Parts[i];
        var m = mesh.Source.Materials[i];
        Bind(0, bake?.Tex[0] ?? Id(m.Color, SceneLoader.White));
        Bind(1, bake?.Tex[1] ?? Id(m.Surface, SceneLoader.Plain));
        Bind(2, bake?.Tex.Length > 2 ? bake.Tex[2] : Id(m.Normal, SceneLoader.FlatNormal));
        Bind(3, Id(m.Occlusion, SceneLoader.White));
        _gl.Uniform(p.Loc(_gl, "uBakedAO"), m.BakedOcclusion && bake != null ? 1 : 0);
        Bind(4, Id(m.Glitter, SceneLoader.Black));
        Bind(6, Id(m.Special == 2 ? _tag : m.Text, SceneLoader.Black));
        Bind(7, Id(_weather.Drops, SceneLoader.Black));
        Bind(8, Id(_weather.Frost, SceneLoader.Black));
        Weather(p, v, weather);
        var tint = bake != null ? new Vector4(1, 1, 1, 0) : m.Tint;
        _gl.Uniform(p.Loc(_gl, "uTint"), tint.X, tint.Y, tint.Z, tint.W);
        _gl.Uniform(p.Loc(_gl, "uSfx"), m.Sfx.X, m.Sfx.Y, m.Sfx.Z, m.Sfx.W);
        _gl.Uniform(p.Loc(_gl, "uIrid"), m.Irid.X, m.Irid.Y, m.Irid.Z, m.Irid.W);
        _gl.Uniform(p.Loc(_gl, "uMode"), m.Mode.X, m.Mode.Y, m.Mode.Z, m.Mode.W);
        _gl.Uniform(p.Loc(_gl, "uSheen"), m.Sheen.X, m.Sheen.Y, m.Sheen.Z, m.Reflects);
        _gl.Uniform(p.Loc(_gl, "uTwoSided"), m.TwoSided ? 1 : 0);
        if (p.Name == "mesh")
        {
            int on = 0;
            for (int k = 0; k < m.Patches.Length; k++)
            {
                var q = m.Patches[k];
                if (q.Picture.Length == 0 || !_textures.TryGetValue(q.Picture, out var picture) || !picture.Ready) continue;
                Bind(9 + on * 2, Id(q.Picture, SceneLoader.Black));
                Bind(10 + on * 2, Id(q.Backing, SceneLoader.Black));
                _patches[on * 2] = new(q.Offset, q.Scale, q.Squash);
                _patches[on * 2 + 1] = new(MathF.Cos(q.Rotation), MathF.Sin(q.Rotation), q.BackScale, 0);
                on++;
            }
            // agents have eyes or patches on a material, never both: they share the places for textures
            bool sees = on == 0 && m.Eyes is { } e && v.Eyes != null && _textures.TryGetValue(e.Picture, out var ball) && ball.Ready && _textures.TryGetValue(e.Mask, out var lids) && lids.Ready;
            _gl.Uniform(p.Loc(_gl, "uEyes"), sees ? 1 : 0);
            if (sees)
            {
                var look = m.Eyes!;
                Bind(9, Id(look.Picture, SceneLoader.Black));
                Bind(10, Id(look.Mask, SceneLoader.Black));
                for (int k = 0; k < 2; k++)
                {
                    var q = v.Eyes![k];
                    float turn = k == 0 ? look.OutLeft : -look.OutRight, cos = MathF.Cos(turn), sin = MathF.Sin(turn);
                    Vector3 ahead = new(q.M11, q.M12, q.M13), left = new(q.M21, q.M22, q.M23);
                    _eye[k * 4] = new(ahead * cos + left * sin, 0);
                    _eye[k * 4 + 1] = new(left * cos - ahead * sin, 0);
                    _eye[k * 4 + 2] = new(q.M31, q.M32, q.M33, 0);
                    _eye[k * 4 + 3] = new(q.M41, q.M42, q.M43, 0);
                }
                _gl.Uniform4(p.Loc(_gl, "uBall"), _eye);
                _gl.Uniform(p.Loc(_gl, "uBallLook"), look.Radius, look.Iris, look.Pupil, look.Hue);
                _gl.Uniform(p.Loc(_gl, "uBallSaturation"), look.Saturation);
            }
            bool sheen = m.Gloss.Length > 0 && _textures.TryGetValue(m.Gloss, out var g_) && g_.Ready;
            _gl.Uniform(p.Loc(_gl, "uGloss"), sheen ? 1 : 0);
            if (sheen) Bind(4, Id(m.Gloss, SceneLoader.Black));
            _gl.Uniform(p.Loc(_gl, "uPatches"), on);
            // coins have neither eyes nor patches: their tint mask and their pattern take the first places
            bool masked = m.TintMask.Length > 0, brushed = m.Detail.Length > 0;
            if (masked) Bind(9, Id(m.TintMask, SceneLoader.White));
            if (brushed) Bind(10, Id(m.Detail, SceneLoader.White));
            _gl.Uniform(p.Loc(_gl, "uPlume"), m.Plume != null ? 1 : 0);
            if (m.Plume is { } plume)
            {
                Bind(9, Id(plume.Mask, SceneLoader.White));
                Bind(10, Id(plume.FaceTexture, SceneLoader.White));
                Bind(11, Id(plume.Shimmer, SceneLoader.Black));
                _gl.Uniform(p.Loc(_gl, "uPlumage"), plume.Colour.X, plume.Colour.Y, plume.Colour.Z, plume.Colour.W);
                _gl.Uniform(p.Loc(_gl, "uFace"), plume.Face.X, plume.Face.Y, plume.Face.Z, plume.Face.W);
                _gl.Uniform(p.Loc(_gl, "uFaceTile"), plume.FaceTile.X, plume.FaceTile.Y, plume.FaceTile.Z, plume.FaceTile.W);
                _gl.Uniform(p.Loc(_gl, "uShimmer"), plume.Shimmer.Length > 0 ? plume.Irid.X : 0, plume.Irid.Y, plume.Irid.Z, plume.FaceAmount);
                _gl.Uniform(p.Loc(_gl, "uFaceWhere"), plume.FaceWhere);
            }
            _gl.Uniform(p.Loc(_gl, "uTile"), m.Tile.X, m.Tile.Y, m.Tile.Z, m.Tile.W);
            _gl.Uniform(p.Loc(_gl, "uPart"), masked ? 1 : 0, brushed ? m.Part.X : 0, m.Part.Y, m.Part.Z);
            if (on > 0) _gl.Uniform4(p.Loc(_gl, "uPatch"), _patches);
        }
        _gl.Uniform(p.Loc(_gl, "uSpecial"), m.Special);
        _gl.Uniform(p.Loc(_gl, "uKills"), v.Kills);
        if (m.Special == 4)
        {
            float at = Math.Clamp(v.BombLight, 0, 1) * (m.Lamp.Length - 1);
            int low = Math.Min((int)at, m.Lamp.Length - 2);
            _gl.Uniform(p.Loc(_gl, "uLamp"), v.BombLight <= 0 ? 0f : m.Lamp[low] + (m.Lamp[low + 1] - m.Lamp[low]) * (at - low));
        }
        else if (m.Special == 5) _gl.Uniform(p.Loc(_gl, "uLamp"), 3.2f + 0.5f * MathF.Sin(v.Seconds * 31) * MathF.Sin(v.Seconds * 17.3f));      // 2 ^ brightness 7 * opacity 0.025
        else if (m.Special is 7 or 10 or 12)
        {
            _gl.Uniform(p.Loc(_gl, "uLamp"), m.Lamp[0]);
            _gl.Uniform(p.Loc(_gl, "uGlow"), m.Glow.X, m.Glow.Y, m.Glow.Z, m.Glow.W);
        }
        if (m.Adds && m.Charm == null) Bind(14, _sceneTex);
        if (m.Special == 3) { var b = TextDraw.SlabBox; _gl.Uniform(p.Loc(_gl, "uTextBox"), b.X, b.Y, b.Z, b.W); }
        _gl.DrawElements(Gl.TRIANGLES, part.Count, Gl.UNSIGNED_INT, part.Start * 4);
    }

    // ------------------------------------------------------------------ the charm

    sealed class GpuCharm
    {
        public CharmData Data = null!;
        public GpuMesh Mesh = null!;
    }

    GpuCharm? _charm, _nextCharm;
    (string Drops, string Frost) _weather = ("", "");
    string _tag = "", _nextTag = "";

    /// <summary>The next charm to show (null: none); the current one stays until it is ready.</summary>
    public void SetCharm(CharmData? d)
    {
        if (_nextCharm != null) Free(_nextCharm.Mesh);
        _nextCharm = null;
        if (d == null)
        {
            if (_charm != null) Free(_charm.Mesh);
            _charm = null;
            return;
        }
        foreach (var t in d.Textures.Values) if (t.Mips.Count > 0) AddTexture(t);
        if (d.Slab != null) foreach (var t in d.Slab.Data.Values) if (t.Mips.Count > 0) AddTexture(t);
        _nextCharm = new GpuCharm { Data = d, Mesh = Upload(d.Draw) };
    }

    public CharmData? Charm => _charm?.Data;
    public bool CharmLoading => _nextCharm != null;

    public void SetWeather(TextureData drops, TextureData frost)
    {
        AddTexture(drops);
        AddTexture(frost);
        _weather = (drops.Key, frost.Key);
    }

    /// <summary>The name printed on the name tag.</summary>
    public void SetTag(TextureData text)
    {
        AddTexture(text);
        _nextTag = text.Key;
    }

    void StepCharm()
    {
        if (_nextTag.Length > 0 && _textures.TryGetValue(_nextTag, out var tag) && tag.Ready) (_tag, _nextTag) = (_nextTag, "");
        if (_nextCharm is not { } n || !_programs["charm"].Ready || !_programs["liquid"].Ready) return;
        bool Ready(IEnumerable<string> keys) => keys.All(k => !_textures.TryGetValue(k, out var t) || t.Ready);
        if (!Ready(n.Data.Textures.Keys) || n.Data.Slab != null && !Ready(n.Data.Slab.Data.Keys)) return;
        if (_charm != null) Free(_charm.Mesh);
        _charm = n;
        _nextCharm = null;
    }

    /// <summary>The picture so far, for what is seen through clear plastic.</summary>
    void CopyPicture()
    {
        _gl.BindFramebuffer(Gl.READ_FRAMEBUFFER, _msFbo);
        _gl.BindFramebuffer(Gl.DRAW_FRAMEBUFFER, _sceneFbo);
        _gl.Blit(_rtW, _rtH, _rtW, _rtH, Gl.COLOR_BUFFER_BIT, Gl.NEAREST);
        _gl.BindFramebuffer(Gl.FRAMEBUFFER, _msFbo);
    }

    /// <summary>A charm, or (only) the parts of a weapon that are drawn like one: the molotov's liquid, the bomb's display.</summary>
    void DrawLooks(GpuMesh mesh, Matrix4x4[]? pose, Vector3 up, in FrameView v, in Matrix4x4 viewProj, in Matrix4x4 env, bool translucent, bool only = false)
    {
        var d = mesh.Source;
        Program? at = null;
        for (int i = 0; i < d.Mesh.Parts.Count; i++)
        {
            var m = d.Materials[i];
            if (m.Hidden || m.Translucent != translucent || only && m.Charm == null) continue;
            if (Use(m.Charm == null ? "mesh" : m.Charm.Liquid ? "liquid" : "charm") is not { } p) continue;
            if (p != at)
            {
                Common(p, v, viewProj, env, m.Charm is { Liquid: true } ? 3 : 5);
                _gl.Uniform(p.Loc(_gl, "uSkinned"), Bones(d, pose) ? 1 : 0);
                at = p;
            }
            _gl.BindVertexArray(mesh.Vao);
            if (m.Charm is not { } look) { DrawPart(p, mesh, i, null, v, -1); continue; }
            if (!look.Liquid)
            {
                Bind(9, Id(look.TintMask, SceneLoader.White));
                Bind(10, Id(look.Detail, SceneLoader.White));
                Span<Vector4> values = stackalloc Vector4[look.Values.Length];
                look.Values.CopyTo(values);
                if (look.Display) values[5].Z = v.BombRow / 16;
                if (look.Shown != null) (values[0].W, values[4], values[5]) = look.Answer(v.CharmShake);
                _gl.Uniform4(p.Loc(_gl, "uCh"), values);
                _gl.Uniform(p.Loc(_gl, "uRefract"), look.Refract.X, look.Refract.Y, look.Refract.Z, look.Refract.W);
                if (look.Refract.W > 0)
                {
                    Bind(11, Id(look.RefractMask, SceneLoader.Black));
                    Bind(12, _sceneTex);
                    _gl.Uniform(p.Loc(_gl, "uRefractLook"), look.RefractLook.X, look.RefractLook.Y, 1f / _rtW, 1f / _rtH);
                    _gl.Uniform(p.Loc(_gl, "uForward"), -v.View.M13, -v.View.M23, -v.View.M33);
                    _gl.Uniform(p.Loc(_gl, "uUp"), v.View.M12, v.View.M22, v.View.M32);
                }
                DrawPart(p, mesh, i, null, v, only ? 0 : -1);
                if (look.Refract.W > 0) Bind(12, _textures[SceneLoader.Black].Id);
                continue;
            }
            Bind(0, Id(m.Color, SceneLoader.White));
            Bind(1, Id(m.Normal, SceneLoader.FlatNormal));
            Bind(2, Id(look.LiquidMask, SceneLoader.White));
            Bind(4, Id(_weather.Drops, SceneLoader.Black));
            Bind(5, Id(_weather.Frost, SceneLoader.Black));
            Weather(p, v, only ? 0 : -1);
            var (gravity, stirred) = look.Stir(up);
            Span<Vector4> l = stackalloc Vector4[look.L.Length];
            look.L.CopyTo(l);
            (l[0].X, l[0].Y) = (stirred, v.Seconds % 200);
            _gl.Uniform4(p.Loc(_gl, "uL"), l);
            _gl.Uniform4(p.Loc(_gl, "uB"), look.B);
            _gl.UniformMatrix(p.Loc(_gl, "uView"), v.View);
            _gl.Uniform(p.Loc(_gl, "uGravity"), gravity.X, gravity.Y, gravity.Z);
            _gl.Uniform(p.Loc(_gl, "uCentre"), look.Centre.X, look.Centre.Y, look.Centre.Z);
            _gl.DrawElements(Gl.TRIANGLES, d.Mesh.Parts[i].Count, Gl.UNSIGNED_INT, d.Mesh.Parts[i].Start * 4);
        }
    }

    void Free(GpuMesh m) { _gl.DeleteVertexArray(m.Vao); _gl.DeleteBuffer(m.Vbo); _gl.DeleteBuffer(m.Ibo); }

    // ------------------------------------------------------------------ stickers

    /// <summary>The stickers on the weapon, or (inSlab) the one in a sticker slab.</summary>
    void Stickers(Scene s, in FrameView v, in Matrix4x4 viewProj, in Matrix4x4 env, bool inSlab)
    {
        var slab = inSlab && v.CharmBones != null ? _charm?.Data.Slab : null;
        if ((inSlab ? slab == null : v.Stickers.Count == 0) || Use("sticker") is not { } p) return;
        Common(p, v, viewProj, env, 9);
        _gl.Uniform(p.Loc(_gl, "uCamRight"), v.View.M11, v.View.M21, v.View.M31, 0);
        _gl.Uniform(p.Loc(_gl, "uCamUp"), v.View.M12, v.View.M22, v.View.M32, 0);
        _gl.Uniform(p.Loc(_gl, "uDim"), 1f);
        Bind(10, Id(_weather.Drops, SceneLoader.Black));
        Bind(11, Id(_weather.Frost, SceneLoader.Black));
        _gl.Enable(Gl.BLEND);
        _gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA, Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA);
        _gl.DepthMask(false);
        if (slab != null)
        {
            // the sticker in a sticker slab fills its second UV map
            Weather(p, v, -1);
            _gl.Uniform(p.Loc(_gl, "uSkinned"), Bones(_charm!.Mesh.Source, v.CharmBones) ? 1 : 0);
            _gl.BindVertexArray(_charm.Mesh.Vao);
            DrawSticker(p, null, _charm.Mesh, slab, new StickerPlace(slab.Id, 0.5f, 0.5f, 1, 0, 0));
        }
        Weather(p, v, 0);
        if (!inSlab) foreach (var mesh in s.Meshes)
        {
            if (!mesh.Source.Materials.Any(m => m.TakesStickers)) continue;
            _gl.Uniform(p.Loc(_gl, "uSkinned"), Bones(mesh.Source, v.Bones) ? 1 : 0);
            _gl.BindVertexArray(mesh.Vao);
            for (int k = 0; k < v.Stickers.Count; k++)
                if (_stickers.TryGetValue(v.Stickers[k].Id, out var d)) DrawSticker(p, s, mesh, d, v.Stickers[k]);
        }
        _gl.DepthMask(true);
        _gl.Disable(Gl.BLEND);
    }

    /// <summary>only: for a texture file, just these parts, and the sticker's print without its hologram and glitter.</summary>
    void DrawSticker(Program p, Scene? s, GpuMesh mesh, StickerData d, in StickerPlace st, IReadOnlyList<int>? only = null)
    {
        if (!d.Textures.All(t => !_textures.TryGetValue(t, out var x) || x.Ready)) return;
        Bind(0, Id(d.Textures[0], SceneLoader.Black));
        Bind(1, Id(d.Textures[1], SceneLoader.FlatNormal));
        Bind(2, Id(d.Textures[2], SceneLoader.White));
        Bind(3, Id(d.Textures[3], SceneLoader.Black));
        Bind(4, Id(d.Textures[4], SceneLoader.FlatNormal));
        Bind(5, Id(d.Textures[5], SceneLoader.Black));
        Span<Vector4> values = stackalloc Vector4[5];
        d.Values.CopyTo(values);
        values[3].W = st.Wear;
        if (only != null) values[2].X = values[3].X = 0;
        _gl.Uniform4(p.Loc(_gl, "uS"), values);
        _gl.Uniform(p.Loc(_gl, "uPlace"), st.X, st.Y, st.Scale, st.Rotation * MathF.PI / 180);
        for (int i = 0; i < mesh.Source.Mesh.Parts.Count; i++)
        {
            var part = mesh.Source.Mesh.Parts[i];
            var m = mesh.Source.Materials[i];
            if (!m.TakesStickers || only != null && !only.Contains(i)) continue;
            Bind(6, Id(m.Normal, SceneLoader.FlatNormal));
            Bind(7, Id(m.Mask, SceneLoader.Open));
            _gl.Uniform(p.Loc(_gl, "uMetalBias"), m.MetalBias);
            Bind(8, Id(m.Occlusion, SceneLoader.White));
            var bake = m.Bake >= 0 && s != null && m.Bake < s.Bakes.Count ? s.Bakes[m.Bake].Front : null;
            Bind(12, bake?.Tex[0] ?? Id(m.Color, SceneLoader.White));
            Bind(13, bake?.Tex[1] ?? Id(m.Surface, SceneLoader.Plain));
            Vector2 n = Levels(m.Normal), o = Levels(m.Occlusion);
            _gl.Uniform(p.Loc(_gl, "uLevels"), n.X, n.Y, o.X, o.Y);
            _gl.DrawElements(Gl.TRIANGLES, part.Count, Gl.UNSIGNED_INT, part.Start * 4);
        }
    }

    void Outlines(Scene s, in FrameView v, in Matrix4x4 viewProj, in Matrix4x4 env)
    {
        if (v.Outlines.Count == 0 || v.OutlineFade <= 0 || Use("outline") is not { } p) return;
        Common(p, v, viewProj, env, -1);
        int n = Math.Min(12, v.Outlines.Count);
        Span<Vector4> place = stackalloc Vector4[n], look = stackalloc Vector4[n];
        for (int i = 0; i < n; i++)
        {
            var o = v.Outlines[i];
            place[i] = new(o.X, o.Y, o.Scale, o.Rotation * MathF.PI / 180);
            look[i] = new(o.Look, o.Handle, o.Look >= 3 ? 1 : v.OutlineFade, 0);
        }
        _gl.Uniform4(p.Loc(_gl, "uPlace"), place);
        _gl.Uniform4(p.Loc(_gl, "uLook"), look);
        _gl.Uniform(p.Loc(_gl, "uCount"), n);
        _gl.Enable(Gl.BLEND);
        _gl.BlendFunc(Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA, Gl.ONE, Gl.ONE_MINUS_SRC_ALPHA);
        _gl.DepthMask(false);
        foreach (var mesh in s.Meshes)
        {
            if (!mesh.Source.Materials.Any(m => m.TakesStickers)) continue;
            _gl.Uniform(p.Loc(_gl, "uSkinned"), Bones(mesh.Source, v.Bones) ? 1 : 0);
            _gl.BindVertexArray(mesh.Vao);
            for (int i = 0; i < mesh.Source.Mesh.Parts.Count; i++)
                if (mesh.Source.Materials[i].TakesStickers)
                    _gl.DrawElements(Gl.TRIANGLES, mesh.Source.Mesh.Parts[i].Count, Gl.UNSIGNED_INT, mesh.Source.Mesh.Parts[i].Start * 4);
        }
    }

    /// <summary>The graphics context is gone with everything in it: only the shader thread is left to end.</summary>
    public void Abandon() => _cache?.Dispose();

    public void Dispose()
    {
        _cache?.Dispose();
        StopBake();
        if (_next != null) Free(_next);
        if (_scene != null) Free(_scene);
        SetCharm(null);
        foreach (var t in _spare.Values.SelectMany(p => p)) Delete(t);
        _spare.Clear();
        foreach (var t in _textures.Values) _gl.DeleteTexture(t.Id);
        foreach (var p in _programs.Values) _gl.DeleteProgram(p.Id);
        foreach (var f in _frameFences) _gl.DeleteFence(f.Fence);
        _gl.DeleteTexture(_envTex);
        _gl.DeleteTexture(_sceneTex);
        _gl.DeleteTexture(_table);
        _gl.DeleteTexture(_noTable);
        foreach (var t in _level.Concat(_spare4)) _gl.DeleteTexture(t);
        _gl.DeleteFramebuffer(_bloomFbo);
        _gl.DeleteTexture(_fireTex);
        _gl.DeleteFramebuffer(_fireFbo);
        _gl.DeleteRenderbuffer(_msColor);
        _gl.DeleteRenderbuffer(_msDepth);
        _gl.DeleteFramebuffer(_msFbo);
        _gl.DeleteFramebuffer(_sceneFbo);
        _gl.DeleteBuffer(_ubo);
        _gl.DeleteVertexArray(_vao);
    }
}
