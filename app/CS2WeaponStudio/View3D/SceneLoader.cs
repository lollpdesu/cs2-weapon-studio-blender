using System.Numerics;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>What the 3D view shows: a weapon or knife with a finish.</summary>
public sealed record SceneRequest(string WeaponKey, int PaintIndex, int Seed, float Wear, bool Legacy, bool PerfectWorld)
{
    public string Key => $"{WeaponKey}/{PaintIndex}/{Seed}/{(Legacy ? "L" : "H")}{(PerfectWorld ? "P" : "")}{(Wires > 0 ? $"w{Wires}" : "")}{(Age > 0 ? $"a{Age}" : "")}{(Hat > 0 ? $"h{Hat}" : "")}{(Text.Length > 0 ? "t" + Text : "")}{Viewmodel?.Key}";
    /// <summary>The life stage of a chicken (Pets).</summary>
    public int Age { get; init; }
    /// <summary>What a chicken wears: a number in Pets.Hats, counted from 1; 0 for nothing.</summary>
    public int Hat { get; init; }
    /// <summary>A chicken or an egg with nobody who holds it.</summary>
    public bool IsPetAlone => Viewmodel is { AgentModel: "" };
    /// <summary>The colours of the multimeter's wires (Defusing).</summary>
    public int Wires { get; init; }
    /// <summary>What a trophy prints instead of its own text, line by line.</summary>
    public string Text { get; init; } = "";
    public ViewmodelSetup? Viewmodel { get; init; }
}

/// <summary>First person: the agent whose arms hold the weapon and the clip they play; the gloves come with their finish.</summary>
public sealed record ViewmodelSetup(string AgentModel, string Clip)
{
    public int GloveDef { get; init; }              // 0: the agent's own gloves
    public int GlovePaint { get; init; }
    public int GloveSeed { get; init; }
    public float GloveWear { get; init; }
    public bool GlovePerfectWorld { get; init; }
    /// <summary>The whole agent as others see them, instead of only the arms.</summary>
    public bool World { get; init; }
    /// <summary>The materials of the patches on the agent's three places with commas between them; empty for none.</summary>
    public string Patches { get; init; } = "";
    public bool AgentPerfectWorld { get; init; }
    /// <summary>One of the clips defuses the bomb: the multimeter and the bomb are there.</summary>
    public bool Defuses { get; init; }
    public string Key => $"/{AgentModel}/{GloveDef}/{GlovePaint}/{GloveSeed}/{GlovePerfectWorld}{(World ? $"/world/{Patches}/{AgentPerfectWorld}/{Defuses}" : "")}";
}

/// <summary>Builds scenes from the game files, on a worker thread.</summary>
/// <param name="onCard">Textures the graphics card holds already, by key: they aren't read again.</param>
public sealed partial class SceneLoader(GameFiles game, Catalog catalog, Func<int, bool> supports, Func<string, bool>? onCard = null)
{
    public Catalog Catalog => catalog;
    readonly TextureSource _textures = new(game, supports);
    /// <summary>The largest side a texture is read with.</summary>
    public int TextureSize { set => _textures.MaxSize = value; }
    readonly Dictionary<string, GameModel> _models = new();
    Dictionary<string, string>? _compMats;

    public const string FlatNormal = "flat normal", White = "white", Black = "black", Plain = "plain surface", Open = "stickers everywhere, no cavity";

    /// <summary>A model of the game; perfectWorld: in its Perfect World version, if there is one.</summary>
    public GameModel Model(string path, bool perfectWorld = false)
    {
        bool pw = perfectWorld && game.HasPerfectWorldVersion(Kv.Compiled(path));
        var key = pw ? "pw:" + path : path;
        lock (_models)
        {
            if (_models.TryGetValue(key, out var m)) return m;
            if (_models.Count > 6) _models.Clear();
            return _models[key] = GameModel.Load(game, path, pw);
        }
    }

    readonly Dictionary<(GameModel, string, bool, bool), MeshData> _bodies = new();

    /// <summary>The weapon's mesh; the same for every finish and pattern.</summary>
    internal MeshData BodyOf(GameModel model, string key, bool legacy, bool held)
    {
        lock (_bodies)
        {
            if (_bodies.TryGetValue((model, key, legacy, held), out var m)) return m;
            if (_bodies.Count > 6) _bodies.Clear();
            m = Body(model, key, legacy, held);
            return _bodies[(model, key, legacy, held)] = key switch { "defuser" => FrontFirst(m), "multimeter" => Defusing.AsItem(m), WeaponModels.Backing => WithBack(m), _ => m };
        }
    }

    /// <summary>The defuse kit lies across the side that is looked at first: a quarter turn, and its tools are in front.</summary>
    static MeshData FrontFirst(MeshData m)
    {
        static Vector3 Turn(Vector3 v) => new(v.Y, -v.X, v.Z);
        var o = new MeshData { Vertices = (Vertex[])m.Vertices.Clone(), Indices = m.Indices, Parts = m.Parts, BoneNames = m.BoneNames };
        for (int i = 0; i < o.Vertices.Length; i++)
        {
            ref var v = ref o.Vertices[i];
            (v.Pos, v.Normal) = (Turn(v.Pos), Turn(v.Normal));
            v.Tangent = new(Turn(new(v.Tangent.X, v.Tangent.Y, v.Tangent.Z)), v.Tangent.W);
        }
        o.UpdateBounds();
        return o;
    }

    /// <summary>The backing of a loose sticker: its two sides lie in the same place in the game, which never turns it round, and both show
    /// the sticker. Here the back is a part of its own a hair behind the front: plain paper with the logo the right way round.</summary>
    static MeshData WithBack(MeshData m)
    {
        const float Behind = 0.02f;
        var o = new MeshData { Vertices = (Vertex[])m.Vertices.Clone(), BoneNames = m.BoneNames };
        bool Back(int i) => m.Vertices[i].Normal.Y < 0;
        for (int i = 0; i < o.Vertices.Length; i++)
        {
            if (!Back(i)) continue;
            ref var v = ref o.Vertices[i];
            (v.Pos.Y, v.Uv0.X, v.Tangent) = (v.Pos.Y - Behind, 1 - v.Uv0.X, new(-v.Tangent.X, -v.Tangent.Y, -v.Tangent.Z, -v.Tangent.W));
        }
        var sides = m.Indices.Chunk(3).ToLookup(t => Back(t[0]));
        o.Indices = [.. sides[false].SelectMany(t => t), .. sides[true].SelectMany(t => t)];
        int front = sides[false].Count() * 3;
        o.Parts = [new(m.Parts[0].Material, 0, front), new(m.Parts[0].Material, front, o.Indices.Length - front)];
        o.UpdateBounds();
        return o;
    }

    /// <summary>The one place on the backing: all of it.</summary>
    static readonly SlotPlace WholeCard = new(0, false, false, 0, 0, 1, 0, "");

    readonly Dictionary<string, StickerSurface> _surfaces = new();
    (string Key, GunSide? Side) _side = ("", null);

    GunSide SideOf(MeshData mesh, string key)
    {
        lock (_surfaces)
        {
            if (_side.Key != key || _side.Side == null) _side = (key, new GunSide(mesh));
            return _side.Side!;
        }
    }

    /// <summary>Where stickers show on the scene's weapon; read once for every model.</summary>
    StickerSurface? SurfaceOf(SceneData s, string key)
    {
        if (s.StickerMesh is not { } d) return null;
        lock (_surfaces)
        {
            if (_surfaces.TryGetValue(key, out var f)) return f;
            if (_surfaces.Count > 12) _surfaces.Clear();
            return _surfaces[key] = new StickerSurface(d, m =>
            {
                var cut = m.Mask.LastIndexOf('|');
                return cut < 0 ? null : _textures.Red(m.Mask[..cut], m.Mask[cut..].Contains('p'));
            });
        }
    }

    /// <summary>Does this finish show on the weapon's legacy model? ("DEFAULT", "CS2" or "LEGACY" as chosen.)</summary>
    public static bool UsesLegacy(Catalog catalog, string key, int paint, string model) =>
        !WeaponModels.OneModel(key) && (model == "LEGACY" || model != "CS2" && catalog.Kits.TryGetValue(paint, out var k) && k.Legacy);

    /// <summary>The weapon's live sticker slots on a model, Slot 1 first.</summary>
    public List<SlotPlace> Slots(string key, bool legacy)
    {
        if (key == WeaponModels.Backing) return [WholeCard];
        if (!WeaponModels.TakesStickers(key) || WeaponModels.ModelPath(game, key) is not { } path) return new();
        return WeaponModels.Ordered(key, legacy, Model(path).Slots().Where(s => s.Legacy == legacy && !s.Deprecated), s => s.Index);
    }

    /// <summary>Every slot of a model by the game's index, also those it no longer offers (old items keep them).</summary>
    public Dictionary<int, SlotPlace> AllSlots(string key, bool legacy)
    {
        if (key == WeaponModels.Backing) return new() { [0] = WholeCard };
        if (WeaponModels.ModelPath(game, key) is not { } path) return new();
        return Model(path).Slots().Where(s => s.Legacy == legacy).GroupBy(s => s.Index).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>The composite material of a paint kit: named in the item list, or found by the kit's name.</summary>
    public string? CompositePath(PaintKit kit)
    {
        if (kit.CompMat.Length > 0 && game.Exists(Kv.Compiled(kit.CompMat))) return kit.CompMat;
        if (_compMats == null)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in game.Paths("vcompmat_c", "weapons/paints").Order(StringComparer.Ordinal))
            {
                var name = p[(p.LastIndexOf('/') + 1)..];
                if (!name.StartsWith('_')) d.TryAdd(name, p + ".vcompmat");
            }
            _compMats = d;
        }
        return _compMats.GetValueOrDefault(kit.Name);
    }

    public SceneData Build(SceneRequest r, CancellationToken ct = default)
    {
        var scene = new SceneData { Key = r.Key };
        Defaults(scene);
        if (r.WeaponKey.Length == 0 && r.Viewmodel is { } alone)
        {
            // an agent with empty hands
            Viewmodel.Build(this, game, scene, null, null, r, alone, ct);
            LoadTextures(scene, ct);
            return scene;
        }
        if (Pets.Is(r.WeaponKey))
        {
            Animal(scene, r, ct);
            ct.ThrowIfCancellationRequested();
            LoadTextures(scene, ct);
            return scene;
        }
        if (GlovePair.TypeOf(r.WeaponKey) != 0)
        {
            Pair(scene, r);
            ct.ThrowIfCancellationRequested();
            LoadTextures(scene, ct);
            return scene;
        }
        if (WeaponModels.IsKept(r.WeaponKey))
        {
            Kept(scene, r);
            ct.ThrowIfCancellationRequested();
            LoadTextures(scene, ct);
            return scene;
        }
        var path = WeaponModels.ModelPath(game, r.WeaponKey) ?? throw new FileNotFoundException("no model for " + r.WeaponKey);
        var model = Model(path, r.PerfectWorld);
        var mesh = BodyOf(model, r.WeaponKey, r.Legacy, r.Viewmodel != null);
        CompositeMaterial? finish = null;
        if (r.PaintIndex > 0 && catalog.Kits.TryGetValue(r.PaintIndex, out var kit) && CompositePath(kit) is { } cp)
            finish = CompositeMaterial.Load(game, cp, r.PerfectWorld);
        var draw = new DrawData { Mesh = mesh, Group = DrawGroup.Weapon };
        foreach (var part in mesh.Parts)
        {
            ct.ThrowIfCancellationRequested();
            var look = Defusing.Look(WeaponModels.Look(r.WeaponKey, part.Material), r.Wires);
            var p = Params.Read(game, look, r.PerfectWorld) ?? Params.Read(game, part.Material, r.PerfectWorld) ?? new Params { Path = part.Material };
            bool paintable = !part.Material.Contains("sticker_gaps") && p.Attrs.TryGetValue("composite_inputs", out var ci) && ci is string { Length: > 0 };
            draw.Materials.Add(finish != null && paintable && finish.Matches(p) ? Painted(scene, p, finish, r) : Look(scene, p, r.PerfectWorld));
        }
        if (r.WeaponKey == WeaponModels.Backing) draw.Materials[^1].TakesStickers = false;           // its back
        scene.Draws.Add(draw);
        scene.Min = mesh.Min;
        scene.Max = mesh.Max;
        Modules(scene, model, r);
        if (WeaponModels.TakesCharm(r.WeaponKey)) (scene.Charms, scene.Side) = (CharmPlaces.Of(model, r.Legacy), SideOf(mesh, $"{r.WeaponKey}/{r.Legacy}"));
        if (r.Viewmodel is { } vm) Viewmodel.Build(this, game, scene, draw, model, r, vm, ct);
        if (r.Viewmodel != null && r.WeaponKey == "molotov")
        {
            FireStrip? Strip(string p) => FireStrip.Read(game, "materials/particle/" + p + ".vtex", q => Want(scene, q, true, false));
            if (Strip("fire_small_sim/fire_small_sim_a") is { } flames && Strip("fire_gas/fire_gas_batch_b") is { } blue) scene.Fire = (flames, blue);
        }
        else if (r.Viewmodel != null) scene.Effects = EffectsOf(scene, model, r);
        LoadTextures(scene, ct);
        scene.Surface = SurfaceOf(scene, $"{r.WeaponKey}/{r.Legacy}/{r.PerfectWorld}");
        return scene;
    }

    /// <summary>A pair of gloves with nobody in them.</summary>
    void Pair(SceneData scene, SceneRequest r)
    {
        var setup = GlovePair.Setup(r);
        if (!catalog.GloveModels.TryGetValue(setup.GloveDef, out var path)) throw new FileNotFoundException("no model for " + r.WeaponKey);
        var model = Model(path, r.PerfectWorld);
        MeshData? mesh;
        lock (_bodies)
        {
            if (!_bodies.TryGetValue((model, r.WeaponKey, false, false), out mesh))
            {
                if (_bodies.Count > 6) _bodies.Clear();
                mesh = _bodies[(model, r.WeaponKey, false, false)] = GlovePair.Mesh(model, model.Mesh(Viewmodel.GloveMesh(model, false)));
            }
        }
        var draw = new DrawData { Mesh = mesh, Group = DrawGroup.Gloves };
        foreach (var part in mesh.Parts) draw.Materials.Add(Material(scene, Params.Read(game, part.Material, r.PerfectWorld) ?? new Params { Path = part.Material }, r.PerfectWorld));
        Viewmodel.Gloves(this, game, scene, setup, draw);
        foreach (var b in scene.Bakes) b.Glove = false;                 // it is the item here: its wear is the item's
        foreach (var m in draw.Materials) m.TwoSided = true;            // one looks into them at the wrist
        scene.Draws.Add(draw);
        (scene.Min, scene.Max) = (mesh.Min, mesh.Max);
    }

    /// <summary>Finds the clips of a weapon; the window shares its own one.</summary>
    public ClipFinder Clips { get; set; } = new(game);
    WorldClips? _world;
    /// <summary>The same for what other players see.</summary>
    public WorldClips World { get => _world ??= new(game, catalog, Clips); set => _world = value; }
    public WeaponSounds Data { get; set; } = new(game);
    internal string TestMemory
    {
        get
        {
            long Mesh(MeshData m) => m.Vertices.LongLength * Vertex.Size + m.Indices.LongLength * 4;
            lock (_models) lock (_bodies) lock (_surfaces) lock (_effects)
                return $"sounds {Data.Bytes >> 20} MB, blocks {Blocks.Kept >> 20} MB, {_models.Count} models, bodies {_bodies.Values.Sum(Mesh) >> 20} MB, {_surfaces.Count} surfaces, {_effects.Count} effects";
        }
    }
    readonly Dictionary<string, EffectSet?> _effects = new();

    /// <summary>The muzzle flashes, casings and tracers of a weapon, with their pictures.</summary>
    EffectSet? EffectsOf(SceneData scene, GameModel model, SceneRequest r)
    {
        EffectSet? all;
        // others see other files than the player: a flash made to be looked at from the side
        bool world = r.Viewmodel is { World: true };
        var key = r.WeaponKey + (world ? "/world" : "");
        lock (_effects)
            if (!_effects.TryGetValue(key, out all))
            {
                var clips = world ? World.Find(r.WeaponKey).Where(c => c.Group == "Weapon").SelectMany(c => c.Path.Split('|')).Where(p => !p.Contains('=')).Distinct() : Clips.Find(r.WeaponKey).Select(c => c.Path);
                if (_effects.Count > 11) _effects.Clear();          // what is shown keeps its own
                all = _effects[key] = catalog.ClassOf(r.WeaponKey) is { } name ? EffectSet.Load(game, clips.ToList(), Data, r.WeaponKey, name, model) : null;
            }
        if (all == null) return null;
        var set = all.Copy();
        foreach (var f in set.All)
        {
            foreach (var d in f.Draws) foreach (var l in d.Layers) l.Key = Want(scene, l.Texture, true, false);
            foreach (var (path, _) in f.Models)
            {
                if (set.Shells.ContainsKey(path) || !game.Exists(Kv.Compiled(path))) continue;
                var shell = new DrawData { Mesh = Model(path).Mesh(), Group = DrawGroup.Shell };
                foreach (var part in shell.Mesh.Parts) shell.Materials.Add(Material(scene, Params.Read(game, part.Material, false) ?? new Params { Path = part.Material }, false));
                set.Shells[path] = shell;
                scene.Draws.Add(shell);
            }
        }
        EffectStage.Warm(set);
        return set;
    }

    /// <summary>The seed-dependent values of the scene's bakes, for a new pattern on the same weapon.</summary>
    public List<BakeData> Rebake(SceneRequest r)
    {
        var s = new SceneData();
        if (GlovePair.TypeOf(r.WeaponKey) != 0)
        {
            Viewmodel.Gloves(this, game, s, GlovePair.Setup(r), null);
            foreach (var b in s.Bakes) b.Glove = false;
            return s.Bakes;
        }
        var finish = r.PaintIndex > 0 && catalog.Kits.TryGetValue(r.PaintIndex, out var kit) && CompositePath(kit) is { } cp ? CompositeMaterial.Load(game, cp, r.PerfectWorld) : null;
        if (finish != null) foreach (var part in BodyOf(Model(WeaponModels.ModelPath(game, r.WeaponKey)!, r.PerfectWorld), r.WeaponKey, r.Legacy, r.Viewmodel != null).Parts)
        {
            var p = Params.Read(game, part.Material, r.PerfectWorld);
            if (p != null && !part.Material.Contains("sticker_gaps") && p.Attrs.TryGetValue("composite_inputs", out var ci) && ci is string { Length: > 0 } && finish.Matches(p))
                Painted(s, p, finish, r);
        }
        if (r.Viewmodel is { } vm) Viewmodel.Gloves(this, game, s, vm, null);
        return s.Bakes;
    }

    /// <summary>The StatTrak counter and the name tag, at the weapon's places for them. They are always there; the view shows them
    /// when they are switched on.</summary>
    void Modules(SceneData scene, GameModel model, SceneRequest r)
    {
        var places = model.Attachments();
        void Add(string at, string path, DrawGroup group, Func<string, int> special)
        {
            if (!(r.Legacy && places.TryGetValue(at + "_legacy", out var place)) && !places.TryGetValue(at, out place)) return;
            if (!game.Exists(Kv.Compiled(path))) return;
            var d = new DrawData { Mesh = Model(path).Mesh().At(place.Place, place.Bone), Group = group };
            foreach (var part in d.Mesh.Parts)
            {
                var m = Material(scene, Params.Read(game, part.Material, r.PerfectWorld) ?? new Params { Path = part.Material }, r.PerfectWorld);
                m.Special = special(part.Material);
                d.Materials.Add(m);
            }
            scene.Draws.Add(d);
        }
        const string Shared = "weapons/models/shared/";
        bool knife = r.WeaponKey.StartsWith("knife") || r.WeaponKey == "bayonet";
        Add("stattrak", Shared + (knife ? "stattrak/stattrak_module_knife.vmdl" : "stattrak/stattrak_module.vmdl"), DrawGroup.StatTrak, p => p.Contains("_display") ? 1 : 0);
        Add("nametag", Shared + "nametag/nametag_module.vmdl", DrawGroup.NameTag, _ => 2);
    }

    // ------------------------------------------------------------------ the molotov and the bomb

    /// <summary>A weapon's material; the molotov's liquid and flame and the bomb's display and lamp are drawn in their own way.</summary>
    MaterialData Look(SceneData s, Params p, bool pw)
    {
        if (p.Shader.StartsWith("csgo_simple_liquid"))
        {
            p.Derive(("$bone_upvector$liquid_surface", new Vector4(0, 0, 1, 0)), ("molotov_rag_charred", Vector4.One));
            return Liquid(s, p, pw, 0);
        }
        if (p.Path.EndsWith("weapon_c4_digits.vmat"))
        {
            p.Derive(("c4_digits", Vector4.Zero));
            var d = CharmMaterial(s, p, new ViewCharm(0, "", "", 0, 0, 0, 0, pw));
            d.Charm!.Display = true;
            return d;
        }
        if (p.On("F_ADDITIVE_BLEND"))
        {
            var f = Material(s, p, pw);
            (f.Translucent, f.TwoSided, f.Special) = (true, true, 5);
            f.Tint = new(Linear(p.V("g_vSelfIllumTint", 1, 1, 1)), f.Tint.W);
            return f;
        }
        var m = Material(s, p, pw);
        if (p.Path.EndsWith("weapon_molotov.vmat")) m.Special = 6;
        if (p.Path.EndsWith("weapon_c4.vmat") && p.Tex("g_tSelfIllumMask") is { } lamp)
        {
            (m.Special, m.Text) = (4, Want(s, lamp, false, pw, Black));
            m.Lamp = new float[17];
            for (int i = 0; i < m.Lamp.Length; i++)
            {
                var lit = new Params(p);
                lit.Derive(("c4_light", new Vector4(i / 16f)));
                m.Lamp[i] = Math.Min(8, MathF.Pow(2, lit.F("g_flSelfIllumBrightness")) * lit.F("g_flSelfIllumScale"));
            }
        }
        return m;
    }

    /// <summary>The game's raindrops and frost.</summary>
    public (TextureData? Drops, TextureData? Frost) WeatherTextures() =>
        (_textures.Load("materials/dev/water_droplets.vtex", false, false), _textures.Load("materials/dev/frost.vtex", false, false));

    // ------------------------------------------------------------------ charms

    (string Key, CharmData Data, Dictionary<string, Params> Materials)? _lastCharm;

    public CharmData Charm(ViewCharm c)
    {
        var key = $"{c.Id}/{c.Model}/{c.Override}/{c.PerfectWorld}/{c.SlabId}";
        lock (_surfaces)
        {
            // the same charm with another pattern: only what the materials' expressions give is new
            if (_lastCharm is { } last && last.Key == key && Whole(last.Data.Textures) && (last.Data.Slab == null || Whole(last.Data.Slab.Data))) return Patterned(c, last.Data, last.Materials);
        }
        var files = new Dictionary<string, Params>();
        var r = ReadCharm(c, files);
        lock (_surfaces) _lastCharm = (key, r, files);
        return r;
    }

    /// <summary>Every texture still has its data or lies on the graphics card.</summary>
    bool Whole(Dictionary<string, TextureData> t) => t.All(x => x.Value.Data.Length > 0 || onCard?.Invoke(x.Key) == true);

    CharmData Patterned(ViewCharm c, CharmData was, Dictionary<string, Params> files)
    {
        var r = new CharmData { Key = c.Key, Model = was.Model, Cloth = was.Cloth, Textures = was.Textures, Slab = was.Slab, MountBack = was.MountBack, MountRadius = was.MountRadius };
        r.Draw = new DrawData { Mesh = was.Draw.Mesh, Group = DrawGroup.Charm, Skinned = true, PoseBones = was.Draw.PoseBones, InverseBind = was.Draw.InverseBind };
        CharmMaterials(new SceneData(), r.Draw, c, files);
        return r;
    }

    void CharmMaterials(SceneData s, DrawData d, ViewCharm c, Dictionary<string, Params> files)
    {
        float seed = Math.Clamp(c.Pattern, 0, 100000) / 100000f;
        foreach (var part in d.Mesh.Parts)
        {
            // community charms put their artwork on the shared blank model's single material
            var path = c.Override.Length > 0 && d.Mesh.Parts.Count == 1 ? c.Override : part.Material;
            if (!files.TryGetValue(path, out var file)) files[path] = file = Params.Read(game, path, c.PerfectWorld) ?? new Params { Path = path };
            var p = new Params(file);
            p.Derive(("$KeychainSeed", new Vector4(seed)), ("$bone_upvector$liquid_surface", new Vector4(0, 0, 1, 0)));
            d.Materials.Add(p.Shader.StartsWith("csgo_simple_liquid") ? Liquid(s, p, c.PerfectWorld, seed)
                : p.Shader.StartsWith("csgo_weapon") ? CharmMaterial(s, p, c) : Material(s, p, c.PerfectWorld));
        }
    }

    CharmData ReadCharm(ViewCharm c, Dictionary<string, Params> files)
    {
        var model = Model(c.Model, c.PerfectWorld);
        var r = new CharmData { Key = c.Key, Model = c.Model, Cloth = CharmCloth.Load(game, c.Model) };
        var s = new SceneData();
        Defaults(s);
        var mesh = MeshData.Merge(model.MeshNames.Select(model.Mesh).ToList());
        var d = r.Draw = new DrawData { Mesh = mesh, Group = DrawGroup.Charm, Skinned = true };
        d.PoseBones = mesh.BoneNames.Select(n => r.Cloth == null ? 0 : n switch { "joint1" => 0, "joint2" => 1, "joint3" => 2, "liquid_surface" => 3, _ => 2 }).ToArray();
        d.InverseBind = mesh.BoneNames.Select(_ => Matrix4x4.Identity).ToArray();
        CharmMaterials(s, d, c, files);
        // the mount: what hangs on joint1
        int ring = Array.IndexOf(mesh.BoneNames, "joint1");
        (r.MountBack, r.MountRadius) = (0.0315f, 0.118f);
        var on = mesh.Vertices.Where(v => ring >= 0 && (v.Bones & 255) == ring && (v.Weights & 255) > 127).ToList();
        if (on.Count > 0) (r.MountBack, r.MountRadius) = (-on.Min(v => v.Pos.Y), on.Max(v => Math.Max(MathF.Abs(v.Pos.X), MathF.Abs(v.Pos.Z))));
        LoadTextures(s, default);
        r.Textures = s.Textures;
        if (c.SlabId != 0) r.Slab = Sticker(c.SlabId, c.SlabMaterial, c.PerfectWorld);
        return r;
    }

    static float Lin(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    static bool Own(string? path, string dflt) => path != null && !path.Contains("materials/default/" + dflt);

    MaterialData CharmMaterial(SceneData s, Params p, ViewCharm c)
    {
        bool pw = c.PerfectWorld;
        var m = Material(s, p, pw);
        var tint = p.V("g_vColorTint", 1, 1, 1, 1);
        m.Tint = new(1, 1, 1, m.Tint.W);
        m.Sfx.X = p.F("g_flPearlescentScale");
        if (p.On("F_IRIDESCENCE")) m.Irid = new(p.F("g_flIridescentStrength"), p.F("g_flIridescentScale", 1), p.F("g_flIridescentHueShift"), 1);
        // (many charms use flakes that lie among the game's default textures, and a flat one makes the bumps themselves sparkle)
        if (p.On("F_GLITTER") && p.F("g_fGlitterIntensity") != 0 && p.Tex("g_tGlitterNormal") is { } flakes)
        {
            m.Glitter = Want(s, flakes, false, pw);
            m.Sfx = new(m.Sfx.X, p.F("g_fGlitterIntensity"), p.F("g_fGlitterRainbowSpread"), p.F("g_fGlitterRainbowBalance", 0.25f));
            m.Irid.W = p.F("g_fGlitterScale", 10) * p.F("g_flUvScale1", 1);
        }
        var look = m.Charm = new CharmLook { TintMask = White, Detail = White };
        bool slab = p.On("F_STICKERS");
        if ((p.On("F_TINT_MASK") || slab) && Own(p.Tex("g_tTintMask"), "")) look.TintMask = Want(s, p.Tex("g_tTintMask"), false, pw, White);
        if (p.On("F_OPAQUE_REFRACT") && p.Tex("g_tOpaqueRefractMask") is { } clear)
        {
            look.RefractMask = Want(s, clear, false, pw, Black);
            look.Refract = new(p.F("g_flRefractStrength"), p.F("g_flRefractBlur"), p.F("g_flRefractGlancingMask"), p.F("g_flRefractOpacity", 1));
            look.RefractLook = new(p.F("g_flRefractContrast"), p.F("g_flRefractBrightness", 1));
        }
        float detail = 0;
        if (Own(p.Tex("g_tDetail"), "default_detail")) { look.Detail = Want(s, p.Tex("g_tDetail"), true, pw, White); detail = p.F("g_fDetailBlendFactor", 1); }
        var scale = p.V("g_vDetailTexCoordScale", 1, 1);
        var off = p.V("g_vDetailTexCoordOffset", 0, 0);
        float a = p.F("g_flDetailTexCoordRotation") * MathF.PI / 180;
        var range = p.V("g_vMetalnessRemapRange", 0, 1);
        if (slab)
        {
            // the label's frame takes the colour of the sticker's rarity, its text is printed over it
            var rgb = Convert.FromHexString(c.SlabColor.TrimStart('#').PadRight(6, '0')[..6]);
            tint = [rgb[0] / 255f, rgb[1] / 255f, rgb[2] / 255f, 1];
            if (c.SlabId != 0)
            {
                var t = TextDraw.Slab(c.SlabName, c.SlabId, Path.Combine(game.Root, "game", "csgo"));
                s.Textures[t.Key] = t;
                (m.Special, m.Text) = (3, t.Key);
            }
        }
        look.Values =
        [
            new(Lin(tint[0]), Lin(tint[1]), Lin(tint[2]), detail),
            new(p.F("g_fContrast", 1), p.F("g_fBrightness", 1), p.F("g_fHueShift") * MathF.PI / 180, p.F("g_fSaturation", 1)),
            new(p.F("g_fTextureRoughnessContrast", 1), p.F("g_fTextureRoughnessBrightness", 1), p.On("F_ENABLE_ADJUSTMENTS") ? 1 : 0, p.On("g_bMaskRoughnessAdjustmentsByTintMask") ? 1 : 0),
            new(p.On("g_bMaskDetailTextureByTintMask") ? 1 : 0, p.I("F_DETAIL_TEXTURE") == 1 ? 1 : 0, range[0], range[1]),
            .. CharmLook.DetailRows(new(scale[0], scale[1]), new(off[0], off[1]), a),
        ];
        // the answer in the 8 Ball: it goes with a shake and comes back as another one
        if (p.Expressions.GetValueOrDefault("g_fDetailBlendFactor") is { } shown && VfxExpr.Uses(shown, "$ent_weapon_shake"))
            (look.Shown, look.Turn, look.Place, look.DetailScale) = (shown, p.Expressions.GetValueOrDefault("g_flDetailTexCoordRotation"), p.Expressions.GetValueOrDefault("g_vDetailTexCoordOffset"), new(scale[0], scale[1]));
        return m;
    }

    MaterialData Liquid(SceneData s, Params p, bool pw, float seed)
    {
        var m = new MaterialData
        {
            Path = p.Path,
            Color = Want(s, p.Tex("g_tColorA") ?? p.Tex("g_tColor"), true, pw, White),
            Normal = Want(s, p.Tex("g_tNormalA") ?? p.Tex("g_tNormal"), false, pw, FlatNormal),
        };
        float F(string n, float d = 0) => p.F(n, d);
        Vector4 V(string n, float w, float d = 0) { var v = p.V(n, d, d, d); return new(v[0], v[1], v[2], w); }
        Vector4 C(string n, float w, float d = 0) { var v = p.V(n, d, d, d); return new(Lin(v[0]), Lin(v[1]), Lin(v[2]), w); }
        var centre = p.V("g_flLiquidCenterOffset", 0, 0, 0);
        m.Charm = new CharmLook
        {
            Liquid = true, Seed = seed, Centre = new(centre[0], centre[1], centre[2]),
            LiquidMask = Want(s, p.Tex("g_tLiquidMask"), false, pw, White),
            Agitation = p.Expressions.GetValueOrDefault("g_flTestAgitation"), Gravity = p.Expressions.GetValueOrDefault("g_vTestGravityDir"),
            L =
            [
                new(F("g_flTestAgitation"), 0, p.On("F_OPAQUE_REFRACT") ? 1 : 0, F("g_flLiquidLevelHeight", 0.5f)),
                V("g_vLiquidLevelUpwardsMinMidMax", F("g_flMaskMinimum")), V("g_vLiquidLevelSidewardsMinMidMax", F("g_flMaskMaximum", 1)),
                V("g_vLiquidLevelDownwardsMinMidMax", F("g_flFresnelGlassThickness", 0.2f)),
                C("g_vLiquidColor", F("g_flLiquidBrightness", 1)), C("g_vBubbleColorInner", F("g_flLiquidColorHueShift") * MathF.PI / 180),
                C("g_vBubbleColorOuter", F("g_flLiquidInnerGlow"), 1),
                new(F("g_flSurfaceTension"), F("g_flLiquidSharpness", 100), F("g_flWaterLineStrength", 1), F("g_flBrightenEmptyArea")),
                new(F("g_flLiquidBackOffset"), F("g_flLiquidBackCylinderOrSphere", 1), F("g_flLiquidBackFade"), F("g_flLiquidRoughness", 0.2f)),
                new(F("g_flLiquidWobbleSpeed", 0.3f), F("g_flLiquidWobbleScale", 0.02f), F("g_flLiquidWobbleWavelength", 6), F("g_flRefractRoughnessMultiplier", 1)),
                new(F("g_flCubeRefractTransparency", 1), F("g_flCubeRefractLiquidTransparency", 1), F("g_flCubeRefractBrightness", 1), F("g_flBubbleStrength", 1)),
                new(F("g_flGlassRefraction", 1.04f), F("g_flLiquidRefraction", 0.8f), F("g_flLiquidSurfaceRefraction", 0.85f), F("g_flBubbleOpacity", 1)),
            ],
            B =
            [
                new(F("g_flBubbleScale"), F("g_flBubbleSpaceScale", 1), F("g_flBubblesMinimum"), F("g_flBubblesMaximum", 1)),
                new(F("g_flBubbleDepthFalloff", 1), F("g_flBubbleSpeed", 1), F("g_flLiquidSpecularStrength", 1), F("g_flLiquidSurfaceSpecularStrength", 1)),
                new(F("g_flTransmissiveStrength", 1), 0, 0, 0),
            ],
        };
        return m;
    }

    static void Defaults(SceneData s)
    {
        s.Textures[White] = TextureData.Solid(White, 255, 255, 255, 255);
        s.Textures[Black] = TextureData.Solid(Black, 0, 0, 0, 0);
        s.Textures[FlatNormal] = TextureData.Solid(FlatNormal, 128, 128, 255, 255);
        s.Textures[Plain] = TextureData.Solid(Plain, 128, 0, 0, 255);
    }

    /// <summary>Puts patches on the places of an agent's clothes. patches: a material for each of the three, "" for none.</summary>
    /// <summary>Where an agent takes patches: the game's numbers, with the names of the places.</summary>
    public List<(int Slot, string Name)> PatchPlaces(string agentModel)
    {
        var m = Model(agentModel);
        var slots = new SortedSet<int>();
        foreach (var part in m.Mesh("thirdperson_body").Parts)
            if (Params.Read(game, part.Material, false) is { } p && p.On("F_PATCHES"))
                for (int i = 0; i < 3; i++) if (One(p, $"g_flPatch{i}Scale") != 0) slots.Add(i);
        var names = new Dictionary<int, string>();
        void Walk(ValveKeyValue.KVObject o)
        {
            foreach (var (k, v) in o)
            {
                if (k?.StartsWith("camera_preset_") == true && int.TryParse(k["camera_preset_".Length..], out var n) && !v.IsCollection && !v.IsArray) names.TryAdd(n, v.ToString() ?? "");
                else if (v.IsCollection || v.IsArray) Walk(v);
            }
        }
        if (m.KeyValues is { } kv) Walk(kv);
        static string Nice(string n) => n.ToLowerInvariant().Replace("_", "") switch
        {
            "chest" => "Chest", "leftarm" => "Left arm", "rightarm" => "Right arm", "back" => "Back", "leftleg" => "Left leg", "rightleg" => "Right leg", "" => "",
            var x => char.ToUpperInvariant(x[0]) + x[1..],
        };
        return slots.Select(i => (i, names.TryGetValue(i, out var n) && Nice(n) is { Length: > 0 } nice ? nice : $"Patch {i + 1}")).ToList();
    }

    public void Sew(SceneData s, DrawData d, string[] patches, bool pw)
    {
        foreach (var m in d.Materials)
            for (int i = 0; i < m.Patches.Length; i++)
            {
                var at = m.Patches[i];
                if (at.Slot >= patches.Length || patches[at.Slot] is not { Length: > 0 } path || Params.Read(game, path, pw)?.Tex("g_tPatch0") is not { } picture) continue;
                m.Patches[i] = at with { Picture = Want(s, picture, true, pw), Backing = at.BackScale != 0 ? Want(s, at.BackPath, true, false, Black) : Black };
            }
    }

    string Want(SceneData s, string? path, bool srgb, bool pw, string dflt = "")
    {
        // the game's own default textures are read too: the blue channel of its flat normal maps is a roughness
        if (string.IsNullOrEmpty(path)) return dflt;
        var key = TextureSource.KeyOf(path, srgb, pw);
        s.Textures.TryAdd(key, new TextureData { Key = path });         // loaded at the end, in parallel
        return key;
    }

    void LoadTextures(SceneData s, CancellationToken ct)
    {
        var todo = s.Textures.Where(t => t.Value.Mips.Count == 0 && onCard?.Invoke(t.Key) != true).Select(t => t.Key).ToList();
        var done = new TextureData?[todo.Count];
        Parallel.For(0, todo.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6), CancellationToken = ct }, i =>
        {
            var key = todo[i];
            var cut = key.LastIndexOf('|');
            using var behind = Worker.Lower();
            try { done[i] = _textures.Load(key[..cut], key[cut..].Contains('s'), key[cut..].Contains('p')); }
            catch (Exception e) when (e is not OperationCanceledException) { Console.Error.WriteLine($"texture {key}: {e.Message}"); }
        });
        for (int i = 0; i < todo.Count; i++)
            if (done[i] is { } t) s.Textures[todo[i]] = t;
            else s.Textures.Remove(todo[i]);
    }

    static float One(Params t, string n, float d = 0) => t.F(n, d);

    /// <summary>A material as it is in the game files.</summary>
    public MaterialData Material(SceneData s, Params p, bool pw)
    {
        bool character = p.Shader.Contains("csgo_character");
        var tint = p.V("g_vColorTint", 1, 1, 1, 0);
        bool translucent = p.On("F_TRANSLUCENT"), test = p.On("F_ALPHA_TEST"), gaps = p.Path.Contains("sticker_gaps");
        var m = new MaterialData
        {
            Path = p.Path,
            Color = Want(s, p.Tex("g_tColor") ?? p.Tex("g_tColorA"), true, pw, White),
            Surface = Want(s, p.Tex("g_tMetalness"), false, pw, Plain),
            Normal = Want(s, p.Tex("g_tNormal") ?? p.Tex("g_tNormalA"), false, pw, FlatNormal),
            Occlusion = Want(s, p.Tex("g_tAmbientOcclusion"), false, pw, White),
            Tint = new(Linear(tint), translucent && !test ? 1 : 0),         // stored as a colour picker shows it
            Translucent = translucent && !test,
            TwoSided = p.On("F_RENDER_BACKFACES") && !p.On("F_DONT_FLIP_BACKFACE_NORMALS"),       // (it only says whether the back is lit from the back)
            Hidden = gaps || p.Shader.Contains("unlitgeneric"),
            Reflects = p.Shader.StartsWith("csgo_weapon") ? 0.02f : 0.04f,
            Weather = !character ? 0 : p.On("F_SUBSURFACE_SCATTERING") ? 2 : 1,
        };
        float glow = p.On("F_SELF_ILLUM") ? MathF.Pow(2, One(p, "g_flSelfIllumBrightness", 1)) * One(p, "g_flSelfIllumScale", 1) * p.V("TextureSelfIllumMask", 1)[0] : 0;
        // the simple shader (casings) has one number for the metal and keeps the roughness in the normal map, as agents do
        float inNormal = character ? 1 : p.Shader.StartsWith("csgo_simple.") && p.Tex("g_tMetalness") == null && p.Tex("g_tNormal") != null ? 2 + Math.Clamp(One(p, "g_flMetalness"), 0, 1) : 0;
        m.Mode = new(character && p.On("F_CLOTH_SHADING") ? 1 : 0, test ? One(p, "g_flAlphaTestReference", 0.5f) : 0, glow, inNormal);
        if (character && p.On("F_ANISOTROPIC_GLOSS") && p.Tex("g_tAnisoGloss") is { } gloss) m.Gloss = Want(s, gloss, false, pw);
        if (character && p.On("F_EYEBALLS") && p.Tex("g_tEyeAlbedo1") is { } iris && p.Tex("g_tEyeMask1") is { } where)
        {
            const float Rad = MathF.PI / 180;
            m.Eyes = new(Want(s, iris, true, pw), Want(s, where, false, pw), One(p, "g_flEyeBallRadius1", 0.6f), One(p, "g_flEyeIrisSize1", 1), One(p, "g_flEyePupilSize1", 0.15f), One(p, "g_flEyeHueShift1"),
                One(p, "g_flEyeSaturation1", 1), One(p, "g_flEyeBallWalleyeL1") * Rad, One(p, "g_flEyeBallWalleyeR1") * Rad);
        }
        // the mask tells skin from the cloth, hair and masks on the same material: only the skin itself stays (almost) without frost
        if (m.Weather == 2 && p.Tex("g_tSssMask") is { } skin) m.Text = Want(s, skin, false, pw, Black);
        if (character && p.On("F_PATCHES"))
            m.Patches = Enumerable.Range(0, 3).Where(i => One(p, $"g_flPatch{i}Scale") != 0).Select(i => new PatchPlace(i, new(p.V($"g_vPatch{i}Offset")[0], p.V($"g_vPatch{i}Offset")[1]),
                One(p, $"g_flPatch{i}Scale"), One(p, $"g_flPatch{i}Squash", 1), One(p, $"g_flPatch{i}Rotation"), One(p, $"g_flPatch{i}BackingScale"), p.Tex($"g_tPatch{i}Backing") ?? "")).ToArray();
        if (character)
        {
            var sheen = p.V("g_flSheenTintColor", 1, 1, 1);
            m.Sheen = new Vector4(Linear(sheen), 0) * One(p, "g_flSheenScale", 1);
        }
        Stickers(s, m, p, pw);
        return m;
    }

    void Stickers(SceneData s, MaterialData m, Params p, bool pw)
    {
        if (!p.On("F_STICKERS")) return;
        m.TakesStickers = true;
        var mask = p.Tex("g_tStickerWepInputs");
        m.Mask = mask != null && mask.Contains("/stickers/") ? Want(s, mask, false, pw, Open) : Open;
        m.MetalBias = p.F("g_flMetalnessTransitionBias", 2);
    }

    MaterialData Painted(SceneData s, Params p, CompositeMaterial finish, SceneRequest r)
    {
        bool pw = r.PerfectWorld;
        var ev = finish.Evaluate(game, p, r.Seed, r.Wear, pw);
        var t = new Params(p);
        t.Merge(ev.Target);
        var m = Material(s, t, pw);
        m.Bake = s.Bakes.Count;
        int style = ev.Color.I("F_PAINT_STYLE");
        bool ch = ev.Color.On("F_CASE_HARDENING");
        var (color, metal) = (ev.Color, ev.Metal);
        if (style is < 0 or > 8) style = 6;
        var bake = new BakeStage
        {
            Program = "skin" + style, Fragment = SkinShader.Fragment(style), Samplers = SkinShader.Samplers,
            Params = SkinShader.Pack(color, metal), Colors = SkinShader.Colors(color),
        };
        bake.Textures = SkinShader.Textures(style, ch).Select(x =>
            WantBake(s, x.Metal ? metal.Tex(x.Param) ?? color.Tex(x.Param) : color.Tex(x.Param) ?? metal.Tex(x.Param), x.Srgb, pw)).ToArray();
        bake.Xf = CompositeMaterial.Transforms(color).SelectMany(x => new[] { new Vector4(x.Row0[0], x.Row0[1], x.Row0[2], 0), new Vector4(x.Row1[0], x.Row1[1], x.Row1[2], 0) }).ToArray();
        if (p.TryGetValue("g_vMetalnessRemapRange", out var rm) && rm is float[] range) bake.Remap = new(range[0], range[1]);
        s.Bakes.Add(new BakeData { Stages = { bake } });

        m.Sfx.X = One(t, "g_flPearlescentScale");
        if (t.On("F_IRIDESCENCE")) m.Irid = new(One(t, "g_flIridescentStrength"), One(t, "g_flIridescentScale", 1), One(t, "g_flIridescentHueShift"), 1);
        if (t.On("F_GLITTER") && One(t, "g_fGlitterIntensity") != 0 && t.Tex("g_tGlitterNormal") is { } gt)
        {
            m.Glitter = Want(s, gt, false, pw);
            m.Sfx = new(m.Sfx.X, One(t, "g_fGlitterIntensity"), One(t, "g_fGlitterRainbowSpread"), One(t, "g_fGlitterRainbowBalance", 0.25f));
            m.Irid.W = One(t, "g_fGlitterScale", 10) * One(t, "g_flUvScale1", 1);
        }
        return m;
    }

    // the compositor tells missing textures apart, so there is no default here
    public string WantBake(SceneData s, string? path, bool srgb, bool pw)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var key = TextureSource.KeyOf(path, srgb, pw);
        s.Textures.TryAdd(key, new TextureData { Key = path });
        return key;
    }

    /// <summary>The weapon's mesh without loose reload parts and stray triangles.</summary>
    public static MeshData Body(GameModel model, string key, bool legacy, bool held = false)
    {
        var names = model.MeshNames;
        var name = WeaponModels.OneModel(key) || names.Count == 1 ? names[0] : legacy ? "body_legacy" : "body_hd";
        // the bomb's display is a mesh of its own
        var m = key == "c4" ? MeshData.Merge(names.Select(model.Mesh).ToList()) : model.Mesh(names.Contains(name) ? name : names[0]);
        var v = m.Vertices;
        bool Flat(int t) => Vector3.Cross(v[m.Indices[t + 1]].Pos - v[m.Indices[t]].Pos, v[m.Indices[t + 2]].Pos - v[m.Indices[t]].Pos).Length() < 3e-6f;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int t = 0; t < m.Indices.Length; t += 3)
            if (!Flat(t))
                for (int k = 0; k < 3; k++) { var p = v[m.Indices[t + k]].Pos; lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        lo -= new Vector3(0.01f);
        hi += new Vector3(0.01f);
        var loose = WeaponModels.Loose(key, held).Select(b => Array.IndexOf(m.BoneNames, b)).Where(b => b >= 0).ToHashSet();
        bool Loose(int i) => loose.Contains((int)(v[i].Bones & 255));
        bool Out(int i) => v[i].Pos is var p && (p.X < lo.X || p.Y < lo.Y || p.Z < lo.Z || p.X > hi.X || p.Y > hi.Y || p.Z > hi.Z);
        return m.Where((_, t) =>
        {
            int a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2];
            if (loose.Count > 0 && Loose(a) && Loose(b) && Loose(c)) return false;
            return !(Flat(t) && (Out(a) || Out(b) || Out(c)));
        });
    }

    // ------------------------------------------------------------------ stickers

    public StickerData Sticker(int id, string material, bool pw)
    {
        var path = material.StartsWith("stickers/") ? material : "stickers/" + material;
        var p = Params.Read(game, path + ".vmat", pw) ?? throw new FileNotFoundException("sticker material not found: " + path);
        var d = new StickerData { Id = id };
        var s = new SceneData();
        string T(string n, bool srgb, string dflt) => p.Tex(n) is { } t ? Want(s, t, srgb, pw, dflt) : dflt;
        // a glitter normal is wanted even when it is the default one
        string G(string n) => p.Tex(n) is { } t ? WantBake(s, t, false, pw) : FlatNormal;
        d.Textures = [T("g_tSticker0", true, Black), T("g_tNormalRoughnessSticker0", false, FlatNormal), T("g_tSfxMaskSticker0", false, White),
            T("g_tHoloSpectrumSticker0", true, Black), G("g_tGlitterNormalSticker0"), T("g_tStickerScratches", false, Black)];
        float F(string n, float dflt) => p.F(n, dflt);
        var tint = p.V("g_vColorTintSticker0", 1, 1, 1);
        var bias = p.V("g_vWearBiasSticker0", 1, 1);
        d.Values =
        [
            new(Lin(tint[0]), Lin(tint[1]), Lin(tint[2]), F("g_flTintSaturateSticker0", 1)),
            new(F("g_bAutomaticPBRColorFittingSticker0", 1), F("g_bLegacyTintMultiplySticker0", 0), F("g_flColorBoostSticker0", 1), F("g_bMetallicSticker0", 0)),
            new(F("g_bHolographicSticker0", 0), F("g_bClampSpectrumVSticker0", 1), F("g_flSfxColorBoostSticker0", 1), F("g_bFoilUsingGlitterMaskSticker0", 0)),
            new(F("g_bGlitterSticker0", 0), F("g_flGlitterScaleSticker0", 1), F("g_bSelfIllumSticker0", 0), 0),
            new(bias[0], bias[1], F("g_fWearScratchesSticker0", 1), (F("g_bPaperBackingSticker0", 0) > 0 ? 1 : 0) + (F("g_bPreserveRoughnessSticker0", 0) > 0 ? 2 : 0)),
        ];
        LoadTextures(s, default);
        d.Data = s.Textures;
        return d;
    }
}
