using System.Numerics;
using System.Text.RegularExpressions;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using ValveResourceFormat.ResourceTypes.ModelAnimation2;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>The game's first-person view: viewmodel_fov, the offsets, the hand.</summary>
public readonly record struct EyeView(float Fov, float X, float Y, float Z, bool Left);

/// <summary>A skeleton file (.vnmskel): the bones clips are made for.</summary>
public sealed class ClipSkeleton
{
    public string[] Bones { get; }
    public int[] Parents { get; }
    public Matrix4x4[] RestLocal { get; }

    /// <summary>None: empty hands.</summary>
    public ClipSkeleton() => (Bones, Parents, RestLocal) = ([], [], []);

    /// <summary>The bones of a model that has its animations in its own file.</summary>
    public ClipSkeleton(GameModel m) => (Bones, Parents, RestLocal) = (m.BoneNames, m.BoneParents, m.BindLocal);

    public ClipSkeleton(GameFiles game, string path)
    {
        var d = Kv.Data(game, path) ?? throw new FileNotFoundException("skeleton not found: " + path);
        Bones = d.List("m_boneIDs").Select(b => b.ToString()).ToArray();
        Parents = d.List("m_parentIndices").Select(p => (int)Kv.AsNum(p, -1)).ToArray();
        var pose = d.Floats("m_parentSpaceReferencePose");
        RestLocal = new Matrix4x4[Bones.Length];
        for (int i = 0; i < Bones.Length; i++)
            RestLocal[i] = GameModel.Pose(pose[(i * 8)..(i * 8 + 3)], pose[(i * 8 + 4)..(i * 8 + 8)]);
    }
}

/// <summary>Which first-person clips a weapon has, found through the game's animation graphs (the add-on's vmclip.py).</summary>
public sealed class ClipFinder(GameFiles game)
{
    const string WeaponSkeletons = "animation/skeletons/weapons/";
    readonly Dictionary<string, List<string>> _graphs = new(), _byWeapon = new();
    readonly Dictionary<string, string?> _owner = new();
    readonly object _lock = new();

    public static string SkeletonName(string folder) => folder[(folder.LastIndexOf('/') + 1)..] is var t && t == "galilar" ? "galil" : t;
    public static string SkeletonPath(string folder) => WeaponSkeletons + SkeletonName(folder) + ".vnmskel";

    List<string> Refs(string path)
    {
        using var r = Kv.Open(game, path);
        return r?.ExternalReferences?.ResourceRefInfoList.Select(x => Kv.Path(x.Name)).ToList() ?? new();
    }

    List<string> ClipsOf(string graph, HashSet<string> seen)
    {
        if (!seen.Add(graph)) return new();
        var o = new List<string>();
        foreach (var r in Refs(graph))
            if (r.EndsWith(".vnmclip")) o.Add(r);
            else if (r.EndsWith(".vnmgraph")) o.AddRange(ClipsOf(r, seen).Where(c => !o.Contains(c)).ToList());
        return o;
    }

    string? Owner(string clip)
    {
        if (_owner.TryGetValue(clip, out var o)) return o;
        if (!game.Exists(Kv.Compiled(clip))) return _owner[clip] = null;
        var s = Refs(clip).FirstOrDefault(r => r.StartsWith(WeaponSkeletons));
        return _owner[clip] = s == null ? "" : s[WeaponSkeletons.Length..].Split('.')[0];
    }

    /// <summary>The weapon's clips as (name shown, path), in the graphs' order.</summary>
    public List<(string Name, string Path)> Find(string weaponKey)
    {
        if (WeaponModels.Folder(weaponKey) is not { } folder) return new();
        var skeleton = SkeletonName(folder);
        lock (_lock)
        {
            if (!_byWeapon.TryGetValue(skeleton, out var list))
            {
                list = new();
                foreach (var g in game.Names("vnmgraph_c", "animation/graphs/viewmodel").Order(StringComparer.Ordinal))
                {
                    // the shared parent graphs: their variations name the weapon
                    if (!g.Contains('+') && g.Split('.')[0] is "viewmodel" or "viewmodel_gun" or "viewmodel_grenade" or "viewmodel_inspects" or "viewmodel_knife") continue;
                    if (!_graphs.TryGetValue(g, out var clips)) clips = _graphs[g] = ClipsOf($"animation/graphs/viewmodel/{g}.vnmgraph", new());
                    if (clips.Any(c => Owner(c) == skeleton)) list.AddRange(clips.Where(c => Owner(c) is { } o && (o == skeleton || o == "") && !list.Contains(c)).ToList());
                }
                if (weaponKey is "c4" or "healthshot")
                {
                    // most of theirs are only in the shared graph
                    list.AddRange(ClipsOf("animation/graphs/viewmodel/viewmodel.vnmgraph", new()).Where(c => Owner(c) == skeleton && !list.Contains(c)).ToList());
                    list.Sort(StringComparer.Ordinal);
                }
                _byWeapon[skeleton] = list;
            }
            static string File(string p) => p[(p.LastIndexOf('/') + 1)..].Split('.')[0];
            static string Nice(string p)
            {
                var n = File(p);
                if (n.Contains('_')) n = Regex.Replace(n, "_[a-z0-9]+$", "");
                n = Regex.Replace(n, @"^lookat0?(\d+)", "inspect $1");
                n = Regex.Replace(n, @"([a-z])(\d+)$", "$1 $2").Replace("pullpin", "pull pin").Replace("throwcharge", "throw charge");
                return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n.Replace('_', ' ').Trim());
            }
            var names = list.Select(Nice).ToList();
            return list.Select((p, i) => (names.Count(n => n == names[i]) == 1 ? names[i] : File(p), p)).ToList();
        }
    }

    public static string First(IReadOnlyList<(string Name, string Path)> clips) =>
        new[] { "Inspect 1", "Idle", "Draw" }.FirstOrDefault(n => clips.Any(c => c.Name == n)) ?? (clips.Count > 0 ? clips[0].Name : "");
}

public enum CueKind { Sound, Shot, Effect }

/// <summary>Something that happens at a moment of a clip (seconds): a sound event, the shot itself, or an effect of the game (a .vpcf file with the
/// setup of its points, or the attachment it sits on).</summary>
public sealed record Cue(CueKind Kind, float At, string Name = "", string Setup = "", string Point = "", string Tags = "");

/// <summary>A clip, decoded: the arms' bones and the weapon's own ones for every frame.</summary>
public sealed class ClipData
{
    public required string Path { get; init; }
    public required FrameBone[][] Arms { get; init; }
    public required FrameBone[][] Weapon { get; init; }
    public required float Duration { get; init; }
    public int Frames => Arms.Length;
    /// <summary>Values the clip gives the weapon's materials while it plays (the digits on the bomb's display): from and to are parts of
    /// the clip, the points a curve over that time.</summary>
    public List<(string Name, float From, float To, Vector2[] Curve)> Values { get; } = new();
    public List<Cue> Cues { get; } = new();

    /// <summary>One of these values at a moment (0 to 1), or null if the clip says nothing about it then. keep: what was typed last stays.</summary>
    public float? Value(string name, float at, bool keep)
    {
        float? last = null;
        foreach (var (n, from, to, c) in Values)
        {
            if (n != name || at < from || c.Length == 0) continue;
            if (at >= to && to < 0.9999f) { if (keep) last = c[^1].Y; continue; }
            float x = to > from ? (at - from) / (to - from) : 0;
            int i = 0;
            while (i < c.Length - 1 && c[i + 1].X < x) i++;
            if (i >= c.Length - 1) return c[^1].Y;
            float w = c[i + 1].X > c[i].X ? Math.Clamp((x - c[i].X) / (c[i + 1].X - c[i].X), 0, 1) : 1;
            return c[i].Y + (c[i + 1].Y - c[i].Y) * w;
        }
        return last;
    }

    /// <summary>What happens in a clip that is this long.</summary>
    public static List<Cue> Events(GameFiles game, string path, float duration)
    {
        var cues = new List<Cue>();
        if (Kv.Data(game, path) is not { } kv) return cues;
        foreach (var e in kv.List("m_events"))
        {
            float at = (float)(e.Get("m_flStartTime").Num("m_flValue") * duration);
            if (e.Str("_class") == "CNmSoundEvent" && e.Str("m_name") is { Length: > 0 } sound) cues.Add(new(CueKind.Sound, at, sound));
            else if (e.Str("_class") == "CNmParticleEvent" && Kv.Path(e.Str("m_hParticleSystem")) is { Length: > 0 } fx && e.Str("m_type").StartsWith("Create"))
                cues.Add(new(CueKind.Effect, at, fx, e.Str("m_type") == "Create_CFG" ? e.Str("m_config") : "", e.Str("m_attachmentPoint0"), e.Str("m_tags")));
        }
        // the shot: its sound isn't in the clip, the game plays it with the bullet
        var file = path[(path.LastIndexOf('/') + 1)..];
        if (file.StartsWith("shoot") || file.StartsWith("ironsight_shoot")) cues.Add(new(CueKind.Shot, cues.FirstOrDefault(q => q.Kind == CueKind.Effect && q.Name.Contains("muz"))?.At ?? 0));
        return cues;
    }

    /// <summary>A third-person clip with what belongs to it, with "|" between: "run|grip|shot" are laid over each other, and
    /// sound= a clip whose sounds it has, parts= one whose last picture has the weapon's own parts where they belong, grip= the weapon's own
    /// pose, for clips that know nothing of it, far= the same for the pictures in which it is nowhere near the hands, flash= the blinded pose, frame= the one picture to show. "rest": the skeleton without a clip,
    /// "tpose" with the arms straight out.</summary>
    static ClipData World(GameFiles game, string path, ClipSkeleton arms, ClipSkeleton gun, string weaponSkeleton)
    {
        var all = path.Split('|');
        string? Of(string what) => all.FirstOrDefault(p => p.StartsWith(what + "="))?[(what.Length + 1)..];
        ClipData Read(string p) => Load(game, p, arms.Bones.Length, gun.Bones.Length, weaponSkeleton);
        var paths = all.Where(p => !p.Contains('=')).ToArray();
        ClipData clip;
        if (paths[0] is "rest" or "tpose")
        {
            var rest = arms.RestLocal.Select(m => new FrameBone { Position = m.Translation, Angle = Quaternion.CreateFromRotationMatrix(m), Scale = 1 }).ToArray();
            if (paths[0] == "tpose") new Grip(arms, gun).Spread(rest);
            clip = new ClipData { Path = path, Arms = [rest, (FrameBone[])rest.Clone()], Weapon = [], Duration = 1 };
        }
        else clip = Layered(game, paths, Of("sound"), arms.Bones.Length, gun.Bones.Length, weaponSkeleton);
        if (Of("frame") is { } one && int.TryParse(one, out var number))
        {
            // one of several poses in a clip
            var pose = clip.Arms[Math.Clamp(number, 0, clip.Frames - 1)];
            clip = new ClipData { Path = path, Arms = [pose, (FrameBone[])pose.Clone()], Weapon = [], Duration = 1 };
        }
        var weapon = clip.Weapon;
        if (weapon.Length == 0 && gun.Bones.Length > 0 && Of("parts") is { } parts && Read(parts) is { Weapon.Length: > 0 } still)
            weapon = Enumerable.Range(0, clip.Frames).Select(_ => (FrameBone[])still.Weapon[^1].Clone()).ToArray();
        bool laid = paths.Length > 1;
        if (gun.Bones.Length > 0 && (laid || Of("grip") != null || Of("flash") != null))
        {
            var grip = new Grip(arms, gun);
            var held = Of("grip") is { } own ? grip.Of(Read(own).Arms[0]) : null;
            var blind = Of("flash") is { } f ? Read(f).Arms[0] : null;
            // knives, grenades and the healthshot leave the left hand free
            bool reach = laid && blind == null && !paths.Any(p => p.Contains("/world/knife/") || p.Contains("/world/grenade/") || p.Contains("/healthshot/"));
            for (int i = 0; i < clip.Frames; i++)
            {
                if (blind != null) grip.Blind(clip.Arms[i], blind);
                grip.Apply(clip.Arms[i], weapon.Length > 0 ? weapon[Math.Min(i, weapon.Length - 1)] : null, held, !laid, reach);
            }
        }
        else if (clip.Weapon.Length > 0)
        {
            var grip = new Grip(arms, gun);
            if (Of("far") is { } own) grip.Catch(clip.Arms, weapon, grip.Of(Read(own).Arms[0]), Of("parts") is { } q ? Read(q).Weapon.LastOrDefault() : null);
            grip.HideLost(clip.Arms, weapon);
        }
        var o = new ClipData { Path = path, Arms = clip.Arms, Weapon = weapon, Duration = clip.Duration };
        o.Cues.AddRange(clip.Cues);
        o.Values.AddRange(clip.Values);
        return o;
    }

    /// <summary>Clips laid over each other. The first one runs on as long as the others need.</summary>
    static ClipData Layered(GameFiles game, string[] paths, string? heard, int bones, int weaponBones, string weaponSkeleton)
    {
        if (paths.Length == 1)
        {
            var one = Load(game, paths[0], bones, weaponBones, weaponSkeleton);
            if (heard != null && one.Cues.All(q => q.Kind != CueKind.Sound))
            {
                // only if it is the same movement: as long as this one
                using var r = Kv.Open(game, heard);
                if (r?.DataBlock is AnimationClip { Duration: > 0 } mine && MathF.Abs(mine.Duration / one.Duration - 1) < 0.25f)
                    one.Cues.AddRange(Events(game, heard, one.Duration).Where(q => q.Kind == CueKind.Sound));
            }
            return one;
        }
        var parts = paths.Select(p => Load(game, p, bones, weaponBones, weaponSkeleton)).ToArray();
        // two pictures that are the same: a pose
        static bool Still(ClipData c) => c.Frames <= 2;
        float longest = parts.Skip(1).Where(c => !Still(c)).Select(c => c.Duration).DefaultIfEmpty(0).Max(), first = parts[0].Duration, length = first;
        if (Still(parts[0])) length = Math.Max(longest, first);
        else if (longest > 0) length = first * MathF.Max(1, MathF.Ceiling(longest / first - 0.1f));
        int n = Math.Max(2, (int)MathF.Round(length * 30) + 1);
        var arms = new FrameBone[n][];
        // the weapon's own parts: from the last layer that moves them, its finished version (the layer only has the difference)
        int moves = Array.FindLastIndex(parts, c => c.Weapon.Length > 0);
        var gun = moves < 0 ? null : moves == 0 || !game.Exists(Kv.Compiled(paths[moves][..^8] + ".vnmclip+non_additive.vnmclip")) ? parts[moves] : Load(game, paths[moves][..^8] + ".vnmclip+non_additive.vnmclip", bones, weaponBones, weaponSkeleton);
        if (gun?.Weapon.Length == 0) gun = null;
        var weapon = gun == null ? [] : new FrameBone[n][];
        static void Sample(FrameBone[][] f, float at, FrameBone[] into)
        {
            at = Math.Clamp(at, 0, f.Length - 1);
            int a = (int)at, b = Math.Min(a + 1, f.Length - 1);
            float k = at - a;
            for (int i = 0; i < into.Length; i++)
                into[i] = new FrameBone { Position = Vector3.Lerp(f[a][i].Position, f[b][i].Position, k), Angle = Quaternion.Normalize(Quaternion.Slerp(f[a][i].Angle, f[b][i].Angle, k)), Scale = f[a][i].Scale + (f[b][i].Scale - f[a][i].Scale) * k };
        }
        var layer = new FrameBone[bones];
        for (int f = 0; f < n; f++)
        {
            float t = (float)f / (n - 1) * length;
            float At(ClipData c, bool loops) => Still(c) ? 0 : (loops && t > c.Duration ? (f == n - 1 ? 1 : t % c.Duration / c.Duration) : Math.Min(1, t / c.Duration)) * (c.Frames - 1);
            var o = arms[f] = new FrameBone[bones];
            Sample(parts[0].Arms, At(parts[0], true), o);
            foreach (var c in parts.Skip(1))
            {
                Sample(c.Arms, At(c, false), layer);
                for (int i = 0; i < bones; i++)
                    o[i] = new FrameBone { Position = o[i].Position + layer[i].Position, Angle = Quaternion.Normalize(o[i].Angle * layer[i].Angle), Scale = o[i].Scale + layer[i].Scale };
            }
            if (gun != null) Sample(gun.Weapon, At(gun, moves == 0), weapon[f] = new FrameBone[weaponBones]);
        }
        var clip = new ClipData { Path = string.Join('|', paths), Arms = arms, Weapon = weapon, Duration = length };
        for (int k = 0; k < Math.Max(1, (int)MathF.Round(length / Math.Max(first, 0.05f))); k++) clip.Cues.AddRange(parts[0].Cues.Select(q => q with { At = q.At + k * first }).Where(q => q.At < length));
        foreach (var c in parts.Skip(1)) clip.Cues.AddRange(c.Cues);
        foreach (var c in parts) clip.Values.AddRange(c.Values);
        return clip;
    }

    /// <summary>What an agent plays, seen by others.</summary>
    public static ClipData Load(GameFiles game, string path, ClipSkeleton arms, ClipSkeleton gun, string weaponSkeleton) => World(game, path, arms, gun, weaponSkeleton);

    public static ClipData Load(GameFiles game, string path, int armBones, int weaponBones, string weaponSkeleton)
    {
        using var r = Kv.Open(game, path) ?? throw new FileNotFoundException("clip not found: " + path);
        if (r.DataBlock is not AnimationClip c) throw new InvalidDataException("not a clip: " + path);
        static FrameBone[][] Decode(AnimationClip a)
        {
            var f = new FrameBone[Math.Max(1, a.NumFrames)][];
            for (int i = 0; i < f.Length; i++)
            {
                f[i] = new FrameBone[a.TrackCompressionSettings.Length];
                a.ReadFrame(i, f[i]);
            }
            return f;
        }
        var arms = Decode(c);
        if (arms[0].Length != armBones) throw new InvalidDataException("the clip is made for other arms: " + path);
        var sec = c.SecondaryAnimations.FirstOrDefault(s => s.SkeletonName.Contains("/" + weaponSkeleton + ".") && s.TrackCompressionSettings.Length == weaponBones);
        var clip = new ClipData { Path = path, Arms = arms, Weapon = sec != null ? Decode(sec) : [], Duration = c.Duration };
        // the game lights the cloth when the pin is pulled and lets it burn until the bottle is thrown: seconds since it was lit
        var file = path[(path.LastIndexOf('/') + 1)..];
        if (weaponSkeleton == "molotov" && file.StartsWith("pullpin")) clip.Values.Add(("fire", 0, 1, [new(0, 0), new(1, c.Duration)]));
        else if (weaponSkeleton == "molotov" && file.StartsWith("throwcharge")) clip.Values.Add(("fire", 0, 1, [new(0, Fire.Steady)]));
        clip.Cues.AddRange(Events(game, path, c.Duration));
        if (weaponSkeleton == "c4" && Kv.Data(game, path) is { } values)
            foreach (var e in values.List("m_events"))
                if (e.Str("_class") == "CNmMaterialAttributeEvent" && e.Get("m_flStartTime") is { } start && e.Get("m_flDuration") is { } lasts && e.Get("m_x") is { } curve)
                    clip.Values.Add((e.Str("m_attributeName"), (float)start.Num("m_flValue"), (float)(start.Num("m_flValue") + lasts.Num("m_flValue")),
                        curve.List("m_spline").Select(q => new Vector2((float)q.Num("x"), (float)q.Num("y"))).ToArray()));
        return clip;
    }
}

/// <summary>The first-person rig: the agent's skeleton with the weapon's bones under "wpn", moved by a clip. Clips are posed in model
/// space and matched by bone name; bones a clip leaves out follow their parent (the add-on's viewmodel.py).</summary>
public sealed class Viewmodel
{
    const string ArmsMesh = "firstperson_default_gloves_arms", SleevesMesh = "firstperson_sleeves", BodyMesh = "thirdperson_body", HandsMesh = "thirdperson_default_gloves", KitMesh = "defusekit";

    readonly List<string> _names = new();
    readonly List<int> _parents = new();
    readonly List<Matrix4x4> _rest = new();          // in the parent's space
    readonly Dictionary<string, int> _index = new();
    readonly ClipSkeleton _arms, _gun;
    int[] _armOf = [], _gunOf = [];                  // the clip bone behind every rig bone, -1: none
    (int Slave, int Target, float Weight)[] _twists = [];
    readonly int _wpn;                               // of the arms' clip skeleton
    readonly string _gunName;
    readonly GameFiles _game;

    // per frame, kept to avoid garbage
    Matrix4x4[] _armPose = [], _gunPose = [], _pose = [], _full = [];
    Vector3[] _restPos = [];
    Quaternion[] _restRot = [];
    Local[] _now = [], _before = [];

    /// <summary>A bone in its parent's space.</summary>
    struct Local { public Vector3 Pos; public Quaternion Rot; public float Scale; }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, ClipData> _clips = new();

    internal (int Count, long Bytes) TestClips => (_clips.Count, _clips.Values.Sum(c => (c.Arms.Sum(f => f.LongLength) + c.Weapon.Sum(f => f.LongLength)) * System.Runtime.CompilerServices.Unsafe.SizeOf<ValveResourceFormat.ResourceTypes.ModelAnimation.FrameBone>()));
    /// <summary>What plays: one clip, or several blended into each other.</summary>
    public SeqPlan? Plan { get; private set; }
    public bool Playing { get; set; } = true;
    /// <summary>Seconds since the start of the sequence.</summary>
    public double Time { get; set; }
    public EyeView Eye { get; set; } = new(68, 2.5f, 0, -1.5f, false);

    /// <summary>The whole agent, seen from outside.</summary>
    public bool World { get; }
    /// <summary>A chicken, a chick or an egg: by itself, or in the agent's hands.</summary>
    public bool Alone { get; }
    readonly PetShape? _pet;
    (int Bone, FrameBone Way)[] _built = [];         // what its build puts on the bones
    int _petRoot = -1, _petBody = -1, _petEnd;       // its first bone, the one that carries the body, and the first bone that isn't its own any more
    (int Hip, int Knee, int Ankle, int Foot, int Target)[] _legs = [];
    Matrix4x4[] _step = [];                          // every bone in its parent's space

    Viewmodel(GameFiles game, GameModel agent, string weaponKey, bool world, PetShape? pet = null, bool alone = false)
    {
        _game = game;
        World = world;
        if (pet != null)
        {
            (_pet, Alone) = (pet, alone);
            _arms = new ClipSkeleton(game, alone ? PetClips.SkeletonOf(weaponKey) : PetClips.Hands);
            _gun = !alone ? new ClipSkeleton(game, PetClips.SkeletonOf(weaponKey)) : Pets.BreedOf(weaponKey) == "hatch" ? new ClipSkeleton(GameModel.Load(game, Pets.Shell)) : new ClipSkeleton();
            _gunName = $"pet {PetClips.SkeletonOf(weaponKey)} {alone} {_gun.Bones.Length}";
            _wpn = -1;
            for (int i = 0; i < agent.BoneNames.Length; i++) Add(agent.BoneNames[i], agent.BoneParents[i], agent.BindLocal[i]);
            // it stands where the agent does, not in the bone the weapons hang on
            GunBone = new int[_gun.Bones.Length];
            for (int i = 0; i < _gun.Bones.Length; i++)
                GunBone[i] = Add(_index.ContainsKey(_gun.Bones[i]) ? "weapon_" + _gun.Bones[i] : _gun.Bones[i], _gun.Parents[i] >= 0 ? GunBone[_gun.Parents[i]] : -1, _gun.RestLocal[i]);
            return;
        }
        _arms = new ClipSkeleton(game, $"animation/skeletons/characters/{(world ? "worldmodel" : "viewmodel")}.vnmskel");
        var folder = weaponKey.Length > 0 ? WeaponModels.Folder(weaponKey)! : "";
        _gun = weaponKey.Length > 0 ? new ClipSkeleton(game, ClipFinder.SkeletonPath(folder)) : new ClipSkeleton();
        _gunName = weaponKey.Length > 0 ? ClipFinder.SkeletonName(folder) : "";
        _wpn = Array.IndexOf(_arms.Bones, "wpn");
        for (int i = 0; i < agent.BoneNames.Length; i++) Add(agent.BoneNames[i], agent.BoneParents[i], agent.BindLocal[i]);
        // the weapon's bones under the rig's "wpn"
        int wpn = _index.GetValueOrDefault("wpn", -1);
        GunBone = new int[_gun.Bones.Length];
        for (int i = 0; i < _gun.Bones.Length; i++)
        {
            var n = _gun.Bones[i];
            GunBone[i] = Add(_index.ContainsKey(n) ? "weapon_" + n : n, _gun.Parents[i] >= 0 ? GunBone[_gun.Parents[i]] : wpn, _gun.RestLocal[i]);
        }
        if (!world) return;
        // on the hands themselves: so the weapon stays in them where one clip fades into the next
        Hang(wpn, _index.GetValueOrDefault("hand_R", -1));
        int left = Array.IndexOf(_gun.Bones, "weapon_hand_l");
        if (left >= 0) Hang(GunBone[left], _index.GetValueOrDefault("hand_L", -1));
    }

    /// <summary>A bone under another one, at the place it has.</summary>
    void Hang(int bone, int parent)
    {
        if (bone < 0 || parent < 0 || parent > bone) return;            // (bones are worked out in their order)
        Matrix4x4 Rest(int i) => _parents[i] >= 0 ? _rest[i] * Rest(_parents[i]) : _rest[i];
        if (Matrix4x4.Invert(Rest(parent), out var up)) (_rest[bone], _parents[bone]) = (Rest(bone) * up, parent);
    }

    int[] GunBone { get; }
    public IReadOnlyList<string> TestBones => _names;
    Dictionary<string, int> _gunMap = new();

    /// <summary>Where a bone of the weapon is now, from the resting weapon model into the scene.</summary>
    public Matrix4x4 Moved(DrawData weapon, string bone)
    {
        int at = Array.IndexOf(weapon.Mesh.BoneNames, bone);
        // a bone no vertex hangs on: the weapon's first one
        if (at < 0) at = Math.Max(0, Array.IndexOf(weapon.Mesh.BoneNames, "weapon_offset"));
        return at < weapon.PoseBones.Length && weapon.PoseBones[at] >= 0 && weapon.PoseBones[at] < _full.Length ? weapon.InverseBind[at] * _full[weapon.PoseBones[at]] : Matrix4x4.Identity;
    }

    int Add(string name, int parent, Matrix4x4 local)
    {
        _names.Add(name);
        _parents.Add(parent);
        _rest.Add(local);
        return _index[name] = _names.Count - 1;
    }

    void Finish(GameModel agent)
    {
        int n = _names.Count;
        _armOf = new int[n];
        _gunOf = new int[n];
        Array.Fill(_armOf, -1);
        Array.Fill(_gunOf, -1);
        for (int i = 0; i < _arms.Bones.Length; i++) if (_index.TryGetValue(_arms.Bones[i], out var b)) _armOf[b] = i;
        for (int i = 0; i < GunBone.Length; i++) _gunOf[GunBone[i]] = i;
        _armPose = new Matrix4x4[_arms.Bones.Length];
        _gunPose = new Matrix4x4[_gun.Bones.Length];
        _pose = new Matrix4x4[n];
        _full = new Matrix4x4[n];
        _now = new Local[n];
        _before = new Local[n];
        _restPos = _rest.Select(m => m.Translation).ToArray();
        _restRot = _rest.Select(Quaternion.CreateFromRotationMatrix).ToArray();
        if (World) (_eyeL, _eyeR, _eyeAt) = (_index.GetValueOrDefault("eyeball_l", -1), _index.GetValueOrDefault("eyeball_r", -1), _index.GetValueOrDefault("eye_target", -1));
        _twists = Twists(agent).Where(t => _parents[t.Slave] != t.Target).ToArray();
    }

    /// <summary>Twist bones turn with a share of the bone they follow (the model's tilt-twist constraints).</summary>
    IEnumerable<(int Slave, int Target, float Weight)> Twists(GameModel agent)
    {
        var byHash = new Dictionary<uint, string>();
        foreach (var b in agent.BoneNames) byHash[VfxExpr.Hash(b)] = b;
        IEnumerable<ValveKeyValue.KVObject> Walk(ValveKeyValue.KVObject o)
        {
            if (o.IsCollection)
            {
                yield return o;
                foreach (var v in o.Values) foreach (var x in Walk(v)) yield return x;
            }
            else if (o.IsArray) foreach (var v in Kv.Items(o)) foreach (var x in Walk(v)) yield return x;
        }
        if (agent.KeyValues is not { } kv) yield break;
        foreach (var c in Walk(kv))
        {
            if (c.Str("_class") != "CTiltTwistConstraint" || c.Num("m_nSlaveAxis") != 0) continue;
            var target = c.List("m_targets").FirstOrDefault();
            if (target == null || !byHash.TryGetValue((uint)target.Num("m_nBoneHash"), out var tn) || !_index.TryGetValue(tn, out var t)) continue;
            foreach (var s in c.List("m_slaves"))
                if (byHash.TryGetValue((uint)s.Num("m_nBoneHash"), out var sn) && _index.TryGetValue(sn, out var si)) yield return (si, t, (float)s.Num("m_flWeight", 1));
        }
    }

    /// <summary>Hangs a mesh on the rig: its bones by name (or through map), others of its model follow their parents.</summary>
    void Attach(DrawData d, GameModel model, Dictionary<string, int>? map = null)
    {
        var own = new Dictionary<string, int>();
        int Bone(string name)
        {
            if (own.TryGetValue(name, out var b)) return b;
            if (map != null ? map.TryGetValue(name, out b) : _index.TryGetValue(name, out b)) return own[name] = b;
            int i = Array.IndexOf(model.BoneNames, name);
            if (i < 0) return -1;
            int p = model.BoneParents[i] >= 0 ? Bone(model.BoneNames[model.BoneParents[i]]) : map?.Values.FirstOrDefault(-1) ?? -1;
            _names.Add("own " + name);
            _parents.Add(p);
            _rest.Add(model.BindLocal[i]);
            return own[name] = _names.Count - 1;
        }
        d.Skinned = true;
        d.PoseBones = d.Mesh.BoneNames.Select(Bone).ToArray();
        d.InverseBind = d.Mesh.BoneNames.Select(n =>
        {
            int i = Array.IndexOf(model.BoneNames, n);
            return i >= 0 && Matrix4x4.Invert(model.Bind[i], out var inv) ? inv : Matrix4x4.Identity;
        }).ToArray();
    }

    public static void Build(SceneLoader loader, GameFiles game, SceneData scene, DrawData? weapon, GameModel? model, SceneRequest r, ViewmodelSetup setup, CancellationToken ct)
    {
        bool alone = r.IsPetAlone;
        var agent = alone ? model! : loader.Model(setup.AgentModel, setup.World && setup.AgentPerfectWorld);
        var pet = Pets.Is(r.WeaponKey) ? new PetShape(game, model!, r.Age, r.Seed) : null;
        var vm = new Viewmodel(game, agent, r.WeaponKey, setup.World, pet, alone);
        if (alone) { Lonely(loader, game, scene, weapon!, model!, r, setup, vm); return; }
        var gun = new Dictionary<string, int>();
        for (int i = 0; i < vm._gun.Bones.Length; i++) gun[vm._gun.Bones[i]] = vm.GunBone[i];
        if (weapon != null && model != null)
        {
            vm.Attach(weapon, model, gun);
            foreach (var d in scene.Draws) if (d.Group is DrawGroup.StatTrak or DrawGroup.NameTag) vm.Attach(d, model, gun);
        }
        vm._gunMap = gun;
        int ends = vm._names.Count;

        DrawData Part(GameModel m, MeshData mesh, DrawGroup group, Func<string, MaterialData> look)
        {
            var d = new DrawData { Mesh = mesh, Group = group };
            foreach (var p in mesh.Parts) d.Materials.Add(look(p.Material));
            vm.Attach(d, m);
            scene.Draws.Add(d);
            return d;
        }
        bool pw = setup.World && setup.AgentPerfectWorld;
        MaterialData Plain(string path) => loader.Material(scene, Params.Read(game, path, pw) ?? new Params { Path = path }, pw);

        if (setup.World)
        {
            var body = Part(agent, EyesOnHead(agent, agent.Mesh(BodyMesh)), DrawGroup.Arms, Plain);
            loader.Sew(scene, body, setup.Patches.Split(','), pw);
            (scene.Min, scene.Max) = (body.Mesh.Min, body.Mesh.Max);
            if (agent.MeshNames.Contains(KitMesh)) Part(agent, agent.Mesh(KitMesh), DrawGroup.Kit, Plain);
            if (setup.Defuses && vm._index.TryGetValue("hand_L", out int hand))
            {
                // the multimeter, its wires in every colour they can have, and the bomb
                var meter = loader.Model(Defusing.Meter);
                var whole = Defusing.Fine(meter.Mesh());
                int at = vm.Add("multimeter", hand, Defusing.InHand);
                vm._wireBones = new int[2 * Wire.Points];
                for (int k = 0; k < 2 * Wire.Points; k++) vm._wireBones[k] = vm.Add($"cable_{(k < Wire.Points ? 'a' : 'b')}{k % Wire.Points:000}", -1, Matrix4x4.Identity);
                vm.Add("cable_floor", -1, Matrix4x4.Identity);
                vm._meter = at;
                MeshData Only(Func<string, bool> which) => new() { Vertices = whole.Vertices, Indices = whole.Indices, Parts = whole.Parts.Where(p => which(p.Material)).ToList(), BoneNames = whole.BoneNames, Min = whole.Min, Max = whole.Max };
                Part(meter, Only(p => !p.Contains("_cable_")), DrawGroup.Tool, Plain);
                Part(meter, Only(p => p.Contains("cable_a")), DrawGroup.WireBlue, Plain);
                Part(meter, Only(p => p.Contains("cable_a")), DrawGroup.WireGreen1, p => Plain(Defusing.Look(p, Defusing.GreenYellow)));
                Part(meter, Only(p => p.Contains("cable_b")), DrawGroup.WireYellow, Plain);
                Part(meter, Only(p => p.Contains("cable_b")), DrawGroup.WireGreen2, p => Plain(Defusing.Look(p, Defusing.BlueGreen)));
                var bomb = loader.Model(Defusing.Bomb);
                var shell = loader.BodyOf(bomb, "c4", false, false);
                var lies = Matrix4x4.CreateTranslation(Defusing.Planted - new Vector3(0, 0, shell.Min.Z));
                var map = bomb.BoneNames.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => vm.Add("planted " + x.n, -1, bomb.Bind[x.i] * lies));
                Part2(bomb, shell, map);
                int offset = Array.IndexOf(bomb.BoneNames, "weapon_offset");
                vm._sockets = [Vector3.Transform(Defusing.SocketA, bomb.Bind[offset] * lies), Vector3.Transform(Defusing.SocketB, bomb.Bind[offset] * lies)];
                void Part2(GameModel m, MeshData mesh, Dictionary<string, int> bones)
                {
                    var d = new DrawData { Mesh = mesh, Group = DrawGroup.Tool };
                    foreach (var p in mesh.Parts) d.Materials.Add(Plain(p.Material));
                    vm.Attach(d, m, bones);
                    scene.Draws.Add(d);
                }
            }
        }
        string? skin = null;
        var hands = setup.World ? HandsMesh : ArmsMesh;
        var arms = agent.MeshNames.Contains(hands) ? agent.Mesh(hands) : null;
        if (arms != null) skin = arms.Parts.Select(p => p.Material).FirstOrDefault(p => p.Contains("/bare_arms/"));
        if (!setup.World && agent.MeshNames.Contains(SleevesMesh)) Part(agent, agent.Mesh(SleevesMesh), DrawGroup.Arms, Plain);
        ct.ThrowIfCancellationRequested();
        if (setup.GloveDef != 0 && loader.Catalog.GloveModels.TryGetValue(setup.GloveDef, out var gp))
        {
            // the Perfect World layer has another model of some gloves (the Bloodhound ones)
            var glove = loader.Model(gp, setup.GlovePerfectWorld);
            var mesh = glove.Mesh(GloveMesh(glove, setup.World));
            var d = Part(glove, mesh, DrawGroup.Gloves, p => Plain(p.Contains("/bare_arms/") ? skin ?? p : p));
            Gloves(loader, game, scene, setup, d);
        }
        else if (arms != null) Part(agent, arms, DrawGroup.Arms, Plain);

        vm.Finish(agent);
        if (pet != null) vm.FindPet(b => gun.GetValueOrDefault(b, -1), ends);
        if (setup.Clip.Length > 0 && vm.Fits(setup.Clip)) vm.Use(SeqPlan.Make([(new SeqEntry("", setup.Clip), vm.Load(setup.Clip))], 30));
        scene.Viewmodel = vm;
    }

    /// <summary>A chicken, a chick or an egg by itself.</summary>
    static void Lonely(SceneLoader loader, GameFiles game, SceneData scene, DrawData body, GameModel model, SceneRequest r, ViewmodelSetup setup, Viewmodel vm)
    {
        vm.Attach(body, model);
        if (vm._gun.Bones.Length > 0)
        {
            var shell = loader.Model(Pets.Shell);
            var d = new DrawData { Mesh = shell.Mesh(), Group = DrawGroup.Arms };
            foreach (var p in d.Mesh.Parts) d.Materials.Add(loader.PetMaterial(scene, p.Material, new PetShape(game, shell, Pets.Egg, r.Seed)));
            var map = new Dictionary<string, int>();
            for (int i = 0; i < vm._gun.Bones.Length; i++) map[vm._gun.Bones[i]] = vm.GunBone[i];
            vm.Attach(d, shell, map);
            scene.Draws.Add(d);
        }
        vm.Finish(model);
        vm.FindPet(b => vm._index.GetValueOrDefault(b, -1), vm._names.Count);
        if (setup.Clip.Length > 0 && vm.Fits(setup.Clip)) vm.Use(SeqPlan.Make([(new SeqEntry("", setup.Clip), vm.Load(setup.Clip))], 30));
        scene.Viewmodel = vm;
    }

    /// <summary>What is around the eyes moves with the head. (One vertex of Vypa Sista's left eye hangs on her neck in the game's file.)</summary>
    static MeshData EyesOnHead(GameModel agent, MeshData m)
    {
        int head = Array.IndexOf(m.BoneNames, "head_0");
        var eyes = new[] { "eyeball_l", "eyeball_r" }.Select(e => Array.IndexOf(agent.BoneNames, e)).Where(i => i >= 0).Select(i => agent.Bind[i].Translation).ToArray();
        if (head is < 0 or > 255 || eyes.Length == 0) return m;
        for (int i = 0; i < m.Vertices.Length; i++)
        {
            ref var v = ref m.Vertices[i];
            var at = v.Pos;
            if (!eyes.Any(e => Vector3.DistanceSquared(e, at) < 1.3f * 1.3f)) continue;
            uint only = (uint)head * 0x01010101u;
            if (v.Bones != only) (v.Bones, v.Weights) = (only, 255);
        }
        return m;
    }

    internal static string? GloveMesh(GameModel glove, bool world) =>
        new[] { world ? "worldmodel" : "viewmodel", world ? "thirdperson" : "firstperson" }.FirstOrDefault(glove.MeshNames.Contains) ?? (world ? glove.MeshNames.FirstOrDefault(n => n != "viewmodel") : null);

    /// <summary>The gloves' finish: a bake for each hand. d null: only the bakes (a new pattern).</summary>
    public static void Gloves(SceneLoader loader, GameFiles game, SceneData scene, ViewmodelSetup setup, DrawData? d)
    {
        if (setup.GlovePaint <= 0 || !loader.Catalog.Kits.TryGetValue(setup.GlovePaint, out var kit) || GloveShader.Find(game, kit) is not { } finish) return;
        IEnumerable<string> parts = d?.Mesh.Parts.Select(p => p.Material) ?? [];
        if (d == null)
        {
            if (!loader.Catalog.GloveModels.TryGetValue(setup.GloveDef, out var gp)) return;
            var glove = loader.Model(gp, setup.GlovePerfectWorld);
            parts = glove.Mesh(GloveMesh(glove, setup.World)).Parts.Select(p => p.Material);
        }
        int i = -1;
        foreach (var path in parts)
        {
            i++;
            if (path.Contains("/bare_arms/") || Params.Read(game, path, setup.GlovePerfectWorld) is not { } target) continue;
            var (bake, sheen) = GloveShader.Build(game, finish, target, setup.GloveSeed, setup.GloveWear, setup.GlovePerfectWorld, (p, srgb) => loader.WantBake(scene, p, srgb, setup.GlovePerfectWorld));
            scene.Bakes.Add(bake);
            if (d == null) continue;
            d.Materials[i] = new MaterialData
            {
                Path = path, Bake = scene.Bakes.Count - 1, BakedOcclusion = true, Weather = 1, Mode = new(1, 0, 0, 0), Sheen = new(sheen, sheen, sheen, 0),
                Color = SceneLoader.White, Surface = SceneLoader.Plain, Normal = SceneLoader.FlatNormal, Occlusion = SceneLoader.White,
            };
        }
    }

    const int MostClips = 80;

    /// <summary>A clip for this rig; read once.</summary>
    public ClipData Load(string path) => _clips.GetOrAdd(path, p => _pet != null ? PetClips.Load(_game, p, _arms.Bones.Length, _gun.Bones.Length) : World ? ClipData.Load(_game, p, _arms, _gun, _gunName) : ClipData.Load(_game, p, _arms.Bones.Length, _gun.Bones.Length, _gunName));
    public bool Has(string path) => _clips.ContainsKey(path);
    /// <summary>The clip is made for what this rig is.</summary>
    public bool Fits(string path) => PetClips.Fits(path, _pet != null, Alone, _pet?.Stage == Pets.Egg);

    public void Use(SeqPlan plan)
    {
        Plan = plan;
        // whoever looks through hundreds of animations doesn't need them all in memory
        if (_clips.Count > MostClips) foreach (var (path, clip) in _clips.ToArray()) if (plan.Parts.All(p => p.Clip != clip)) _clips.TryRemove(path, out _);
        if (Time > plan.Length) Time = 0;
    }

    /// <summary>Goes on where another rig was (the same weapon with other gloves or another agent).</summary>
    public void Follow(Viewmodel? old)
    {
        if (old == null) return;
        Playing = old.Playing;
        if (old._gunName != _gunName || old.World != World) return;
        Time = old.Time;
        foreach (var (k, v) in old._clips) _clips.TryAdd(k, v);
        if (old.Plan != null) Plan = old.Plan;
    }

    /// <summary>Where a point of the resting weapon is in the current pose.</summary>
    public Vector3 Place(DrawData weapon, Vector3 p)
    {
        var v = new FrameView();
        Pose(ref v);
        return weapon.PoseBones.Length > 0 && weapon.PoseBones[0] >= 0 ? Vector3.Transform(p, weapon.InverseBind[0] * _full[weapon.PoseBones[0]]) : p;
    }

    /// <summary>What the clip that plays gives a value of the weapon's materials now, or null.</summary>
    public float? Value(string name)
    {
        if (Plan is not { Parts.Count: > 0 } plan) return null;
        var (now, _, _) = plan.At(Time);
        return now.Clip.Duration > 0 ? now.Clip.Value(name, Math.Clamp(now.At(Time) / now.Clip.Duration, 0, 1), name == "c4_digits") : null;
    }

    // ------------------------------------------------------------------ every frame

    /// <summary>What happened in the last step, for the one who plays it.</summary>
    public List<Cue> Happened { get; } = new();

    /// <summary>How fast the clip that plays goes: 1 as in the game.</summary>
    public float Speed => Plan is { Parts.Count: > 0 } p ? (float)p.At(Time).Now.Entry.Speed : 1;

    public void Advance(float seconds)
    {
        Happened.Clear();
        if (!Playing || Plan is not { Length: > 0 } p) return;
        double from = Time;
        Time += seconds;
        p.Between(from, Time, Happened);
        if (Time <= p.Length) return;
        Time %= p.Length;
        p.Between(0, Time, Happened);
    }

    static void Blend(FrameBone[][] f, float at, int[] parents, Matrix4x4[] into)
    {
        int a = Math.Clamp((int)at, 0, f.Length - 1), b = Math.Min(a + 1, f.Length - 1);
        float k = at - a;
        for (int i = 0; i < into.Length; i++)
        {
            ref var p = ref f[a][i];
            ref var q = ref f[b][i];
            var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Quaternion.Slerp(p.Angle, q.Angle, k)));
            m.Translation = Vector3.Lerp(p.Position, q.Position, k);
            into[i] = parents[i] >= 0 && parents[i] < i ? m * into[parents[i]] : m;
        }
    }

    static float ScaleAt(FrameBone[][] f, float at, int bone) => f[Math.Clamp((int)(at + 0.5f), 0, f.Length - 1)][bone].Scale;

    /// <summary>The bones at a moment of a clip, each in its parent's space: so two clips can be blended bone by bone. Bones the clip
    /// leaves out rest.</summary>
    void Locals(ClipData c, float seconds, Local[] into)
    {
        float at = c.Duration > 0 ? Math.Clamp(seconds / c.Duration, 0, 1) * (c.Frames - 1) : 0;
        Blend(c.Arms, at, _arms.Parents, _armPose);
        bool gun = c.Weapon.Length > 0 && (_wpn >= 0 || _pet != null);
        float gunAt = Math.Min(at, c.Weapon.Length - 1);
        if (gun) Blend(c.Weapon, gunAt, _gun.Parents, _gunPose);
        for (int i = 0; i < into.Length; i++)
        {
            int p = _parents[i];
            bool arm = _armOf[i] >= 0, own = !arm && gun && _gunOf[i] >= 0;
            if (!arm && !own)
            {
                _pose[i] = p >= 0 ? _rest[i] * _pose[p] : _rest[i];
                into[i] = new Local { Pos = _restPos[i], Rot = _restRot[i], Scale = 1 };
                continue;
            }
            _pose[i] = arm ? _armPose[_armOf[i]] : _wpn >= 0 ? _gunPose[_gunOf[i]] * _armPose[_wpn] : _gunPose[_gunOf[i]];
            var rel = _pose[i];
            if (p >= 0 && Matrix4x4.Invert(_pose[p], out var ip)) rel *= ip;
            into[i] = new Local
            {
                Pos = rel.Translation, Rot = Quaternion.CreateFromRotationMatrix(rel),
                Scale = arm ? ScaleAt(c.Arms, at, _armOf[i]) : ScaleAt(c.Weapon, gunAt, _gunOf[i]),
            };
        }
    }

    int _eyeL = -1, _eyeR = -1, _eyeAt = -1;
    readonly Matrix4x4[] _eyes = new Matrix4x4[2];

    /// <summary>Where the eyes are and where they look: forward, left, up and the middle of each.</summary>
    Matrix4x4[]? Eyes()
    {
        if (_eyeL < 0 || _eyeR < 0) return null;
        for (int i = 0; i < 2; i++)
        {
            var m = _full[i == 0 ? _eyeL : _eyeR];
            var up = Vector3.Normalize(new(m.M31, m.M32, m.M33));
            var ahead = _eyeAt >= 0 ? _full[_eyeAt].Translation - m.Translation : new(m.M11, m.M12, m.M13);
            ahead = Vector3.Normalize(ahead);
            var left = Vector3.Normalize(Vector3.Cross(up, ahead));
            up = Vector3.Cross(ahead, left);
            _eyes[i] = new(ahead.X, ahead.Y, ahead.Z, 0, left.X, left.Y, left.Z, 0, up.X, up.Y, up.Z, 0, m.M41, m.M42, m.M43, 1);
        }
        return _eyes;
    }

    /// <summary>Where the agent's face is now and where it looks.</summary>
    public (Vector3 At, Vector3 Ahead)? Face()
    {
        var v = new FrameView();
        Pose(ref v);
        if (v.Eyes is { } e) return ((e[0].Translation + e[1].Translation) / 2 - Vector3.UnitZ, Vector3.Normalize(new Vector3(e[0].M11 + e[1].M11, e[0].M12 + e[1].M12, 0)));
        // masks and helmets without eyes: the head's bone, looking the way the agent does
        return _index.TryGetValue("head_0", out var h) ? (_full[h].Translation + Vector3.UnitZ * 3, Vector3.UnitX) : null;
    }

    /// <summary>Poses the rig at the current time.</summary>
    public void Pose(ref FrameView v)
    {
        int n = _names.Count;
        v.Bones = _full;
        if (Plan is not { Parts.Count: > 0 } plan)
            for (int i = 0; i < n; i++) _now[i] = new Local { Pos = _restPos[i], Rot = _restRot[i], Scale = 1 };
        else
        {
            var (now, before, w) = plan.At(Time);
            Locals(now.Clip, now.At(Time), _now);
            if (before != null)
            {
                Locals(before.Clip, before.At(Time), _before);
                for (int i = 0; i < n; i++)
                {
                    ref var a = ref _before[i];
                    ref var b = ref _now[i];
                    b.Pos = Vector3.Lerp(a.Pos, b.Pos, w);
                    b.Rot = Quaternion.Lerp(a.Rot, b.Rot, w);           // the shorter way, normalized
                    // a part one clip hides switches in the middle of the fade instead of growing
                    b.Scale = MathF.Abs(a.Scale) < 1e-6f || MathF.Abs(b.Scale) < 1e-6f ? w >= 0.5f ? b.Scale : a.Scale : a.Scale + (b.Scale - a.Scale) * w;
                }
            }
        }
        // twist bones turn with a share of the bone they follow, around its length
        foreach (var (slave, target, weight) in _twists)
        {
            var q = Quaternion.Concatenate(_now[target].Rot, Quaternion.Inverse(_restRot[target]));
            float a = 2 * MathF.Atan2(q.X, q.W);
            if (a > MathF.PI) a -= MathF.Tau;
            else if (a < -MathF.PI) a += MathF.Tau;
            _now[slave].Rot = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, a * weight), _restRot[slave]);
        }
        if (_pet != null) Build();
        // a part hidden by a clip has the scale 0; scales pass on to the bones below
        for (int i = 0; i < n; i++)
        {
            ref var l = ref _now[i];
            var m = Matrix4x4.CreateFromQuaternion(l.Rot);
            m.Translation = l.Pos;
            if (l.Scale != 1) m = Matrix4x4.CreateScale(l.Scale) * m;
            if (_pet != null) _step[i] = m;
            _full[i] = _parents[i] >= 0 ? m * _full[_parents[i]] : m;
        }
        if (_pet != null) Stand();
        if (World) v.Eyes = Eyes();
        v.Tool = false;
        if (_meter >= 0 && Plan is { Parts.Count: > 0 } what)
        {
            var (now, before, w) = what.At(Time);
            v.Tool = Defusing.Is((before != null && w < 0.5f ? before : now).Entry.Path);
            if (v.Tool) Wires();
        }
    }

    // ------------------------------------------------------------------ chickens

    /// <summary>Finds the bones of the chicken. own: their place in the rig by the model's names.</summary>
    void FindPet(Func<string, int> own, int end)
    {
        _petRoot = own("root_motion");
        _petBody = own("root");
        if (_petRoot < 0) _petRoot = _petBody = own("egg_rm") is >= 0 and var e ? e : own("egg");
        _petEnd = end;
        _step = new Matrix4x4[_names.Count];
        _built = _pet!.Bones.Select(b => (own(b.Key), b.Value)).Where(b => b.Item1 >= 0).ToArray();
        // a chick keeps its legs as they are in the clip, only the others' feet stay where the clip puts them
        if (_pet.Stage is Pets.Pullet or Pets.Hen)
            _legs = new[] { "L", "R" }.Select(s => (own("leg_0_" + s), own("leg_1_" + s), own("leg_2_" + s), own("foot_" + s), own($"ankle_{s}_IKTARGET"))).Where(l => l is { Item1: >= 0, Item2: >= 0, Item3: >= 0, Item4: >= 0, Item5: >= 0 }).ToArray();
    }

    /// <summary>Puts the build and the size on the bones of this moment. By itself a small chicken is a small one all over; in somebody's hands only its body is, at the place the
    /// clip has for it.</summary>
    void Build()
    {
        foreach (var (i, way) in _built)
        {
            ref var l = ref _now[i];
            l.Pos += l.Scale * Vector3.Transform(way.Position, l.Rot);
            l.Rot = Quaternion.Normalize(l.Rot * way.Angle);
            l.Scale *= way.Scale;
        }
        if (_pet!.Size == 1) return;
        if (Alone) { ref var all = ref _now[_petRoot]; all.Pos *= _pet.Size; all.Scale *= _pet.Size; }
        else if (_petBody >= 0) _now[_petBody].Scale *= _pet.Size;
    }

    /// <summary>The feet go back to where the clip has them: other legs, or a smaller body, would leave them in the air or in the floor.</summary>
    void Stand()
    {
        foreach (var (hip, knee, ankle, foot, target) in _legs)
        {
            Vector3 h = _full[hip].Translation, k = _full[knee].Translation, a = _full[ankle].Translation, f = _full[foot].Translation, to = _full[target].Translation;
            if (Vector3.DistanceSquared(f, to) < 1e-6f) continue;
            // the last part of the leg keeps its direction as far as it can
            var want = a + (to - f);
            float upper = Vector3.Distance(h, k), lower = Vector3.Distance(k, a), last = Vector3.Distance(a, f), far = Vector3.Distance(h, want), most = (upper + lower) * 0.9995f, least = MathF.Abs(upper - lower) * 1.001f;
            if (upper < 1e-4f || lower < 1e-4f || far < 1e-4f) continue;
            var way = (want - h) / far;
            float d = Math.Clamp(far, least, most);
            var bend = k - h - way * Vector3.Dot(k - h, way);
            if (bend.LengthSquared() < 1e-8f) bend = Vector3.Cross(way, Vector3.UnitY);
            bend = Vector3.Normalize(bend);
            float along = (upper * upper - lower * lower + d * d) / (2 * d), off = MathF.Sqrt(Math.Max(0, upper * upper - along * along));
            var knee2 = h + way * along + bend * off;
            var ankle2 = h + way * d;
            var foot2 = Vector3.DistanceSquared(ankle2, want) < 1e-8f || last < 1e-4f ? to : ankle2 + Vector3.Normalize(to - ankle2) * last;
            var stays = _full[foot];
            // each part turns as little as it can from how it was
            Turn(hip, h, k - h, knee2 - h);
            Turn(knee, knee2, a - k, ankle2 - knee2);
            Turn(ankle, ankle2, f - a, foot2 - ankle2);
            stays.Translation = foot2;
            _full[foot] = stays;
            // everything that hangs on them
            for (int i = hip + 1; i < _petEnd; i++)
                if (i != knee && i != ankle && i != foot && Below(i, hip)) _full[i] = _step[i] * _full[_parents[i]];
        }

        void Turn(int bone, Vector3 to, Vector3 was, Vector3 now)
        {
            var m = _full[bone];
            m.Translation = default;
            var (a, b) = (Vector3.Normalize(was), Vector3.Normalize(now));
            var axis = Vector3.Cross(a, b);
            float s = axis.Length(), c = Vector3.Dot(a, b);
            if (s > 1e-7f) m *= Matrix4x4.CreateFromAxisAngle(axis / s, MathF.Atan2(s, c));
            m.Translation = to;
            _full[bone] = m;
        }
        bool Below(int i, int above) { while (i > above) i = _parents[i]; return i == above; }
    }

    /// <summary>How far the feet are from where the clip puts them.</summary>
    internal float TestFeet() => _legs.Select(l => Vector3.Distance(_full[l.Foot].Translation, _full[l.Target].Translation)).DefaultIfEmpty(0).Max();

    /// <summary>A grown bird by itself: it stands up to a quarter taller than the model at rest.</summary>
    public bool Stretches => Alone && _pet is { Stage: Pets.Pullet or Pets.Hen };

    /// <summary>How far away from where it stands the clip begins (the photo poses are on somebody's shoulder): the camera goes along.</summary>
    public Vector3 Away
    {
        get
        {
            if (!Alone || Plan is not { Parts.Count: > 0 } plan || _petBody < 0 || _armOf[_petBody] < 0) return default;
            var clip = plan.At(Time).Now.Clip;
            var at = Vector3.Zero;
            for (int b = _armOf[_petBody]; b >= 0; b = _arms.Parents[b])
            {
                ref var f = ref clip.Arms[0][b];
                at = f.Position + Vector3.Transform(at, f.Angle);
            }
            var off = at - (_restAt ??= Rest(_petBody));
            return _pet!.Stage == Pets.Egg || off.Length() > 14 ? off * _pet.Size : default;
            Vector3 Rest(int i) { var m = Matrix4x4.Identity; for (; i >= 0; i = _parents[i]) m *= _rest[i]; return m.Translation; }
        }
    }
    Vector3? _restAt;

    int _meter = -1;                                        // the bone of the multimeter, and those of its two wires
    int[] _wireBones = [];
    Vector3[] _sockets = [];
    readonly Wire[] _wires = [new(), new()];
    double _wiredAt;
    readonly Matrix4x4[] _wirePose = new Matrix4x4[Wire.Points];

    /// <summary>The wires hang between the multimeter and the bomb and follow the hand.</summary>
    void Wires()
    {
        double passed = Time - _wiredAt;
        _wiredAt = Time;
        // a clip that starts again goes on as if nothing had happened
        float seconds = passed < 0 ? 1 / 60f : (float)Math.Min(passed, 0.1);
        var meter = _full[_meter];
        var turn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(meter));
        for (int k = 0; k < 2; k++)
        {
            _wires[k].Move(Vector3.Transform(WireStarts[k], meter), _sockets[k], Defusing.Slack[k], seconds);
            _wires[k].Bones(turn, _wirePose);
            for (int i = 0; i < Wire.Points; i++) _full[_wireBones[k * Wire.Points + i]] = _wirePose[i];
        }
    }

    static readonly Vector3[] WireStarts = [new(5.3759f, 1.229f, 0.1787f), new(5.3759f, 0.0544f, 0.1787f)];

    /// <summary>The game's first-person camera: the eye stands at the rig's origin, the offsets move the arms.</summary>
    public void Camera(ref FrameView v, float aspect)
    {
        Pose(ref v);
        // a horizontal angle for a 4:3 screen; its height holds for every screen
        float fovY = 2 * MathF.Atan(MathF.Tan(Eye.Fov * MathF.PI / 360) * 0.75f);
        v.Eye = new Vector3(-Eye.Y, Eye.X, -Eye.Z);
        v.View = Matrix4x4.CreateLookAt(v.Eye, v.Eye + Vector3.UnitX, Vector3.UnitZ);
        v.Projection = Cam.Perspective(fovY, aspect, 0.5f, 400);
        v.Mirrored = Eye.Left;
        if (Eye.Left) v.Projection.M11 = -v.Projection.M11;
    }
}
