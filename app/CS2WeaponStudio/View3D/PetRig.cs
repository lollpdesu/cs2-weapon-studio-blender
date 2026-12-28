using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using ValveKeyValue;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using ValveResourceFormat.ResourceTypes.ModelAnimation2;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>What the seed of a chicken decides (client.dll): values for its material, and how it is built. For each trait there are two poses, the least and the most of
/// it; each pose only has the differences of a few bones, which are put on whatever the bones do in a clip.</summary>
sealed class PetShape
{
    public int Stage { get; }
    public float Size => Pets.Sizes[Stage];
    /// <summary>Render attributes of the material ($ChickenHue ...).</summary>
    public (string Name, Vector4 Value)[] Attributes { get; }
    /// <summary>How far its traits are from the middle, 0 to 1.</summary>
    public float Unusual { get; }
    /// <summary>What is put on a bone, by its name.</summary>
    public Dictionary<string, FrameBone> Bones { get; } = new();

    static readonly Lock Gate = new();
    static (GameFiles? Of, Dictionary<string, Dictionary<string, FrameBone>> Poses) _poses;

    public PetShape(GameFiles game, GameModel model, int stage, int seed)
    {
        Stage = stage;
        var about = model.KeyValues.Get("chicken_metadata");
        var roll = new UniformRandomStream(seed);
        var values = Enumerable.Range(0, 10).Select(_ => roll.Next(0, 1)).ToArray();
        Attributes = about.List("matparams").Select(p => (p.Str("name"), new Vector4(values[Math.Clamp((int)p.Num("value"), 0, 9)]))).ToArray();
        if (about.Get("procedural_geometry_poses") is not { } poses || stage is not (Pets.Pullet or Pets.Hen)) return;
        // another roll of the same seed: the game begins anew for the build
        roll = new UniformRandomStream(seed);
        var most = Poses(game);
        var amount = poses.List("characteristics").ToDictionary(c => c.Str("name"), _ => 0.5f);
        foreach (var t in poses.Get("presets").List(stage == Pets.Pullet ? "adolescent" : "adult"))
        {
            float v = roll.Next((float)t.Num("min"), (float)t.Num("max"));
            if (t.Str("name") != "comb") { amount[t.Str("name")] = v; continue; }
            // the comb's two halves differ a little
            amount["comb_front"] = Math.Clamp(roll.Next(0.8f, 1.2f) * v, 0, 1);
            amount["comb_back"] = Math.Clamp(roll.Next(0.8f, 1.2f) * v, 0, 1);
        }
        Unusual = amount.Values.Average(v => MathF.Abs(v - 0.5f)) * 2;
        foreach (var c in poses.List("characteristics"))
        {
            float v = amount[c.Str("name")], weight = v > 0.5f ? 2 * (v - 0.5f) : 1 - 2 * v;
            if (!most.TryGetValue(c.Str(v > 0.5f ? "sequence_max" : "sequence_min"), out var pose)) continue;
            foreach (var (bone, d) in pose)
            {
                var part = new FrameBone(d.Position * weight, 1 + (d.Scale - 1) * weight, Quaternion.Normalize(Quaternion.Lerp(Quaternion.Identity, d.Angle, weight)));
                Bones[bone] = Bones.TryGetValue(bone, out var had) ? On(had, part) : part;
            }
        }
    }

    /// <summary>b put on a: in a's space.</summary>
    public static FrameBone On(FrameBone a, FrameBone b) => new(a.Position + a.Scale * Vector3.Transform(b.Position, a.Angle), a.Scale * b.Scale, Quaternion.Normalize(a.Angle * b.Angle));

    static Dictionary<string, Dictionary<string, FrameBone>> Poses(GameFiles game)
    {
        lock (Gate)
        {
            if (_poses.Of == game) return _poses.Poses;
            var all = new Dictionary<string, Dictionary<string, FrameBone>>();
            using var r = Kv.Open(game, "models/chicken/chicken_animset.vmdl");
            if (r?.DataBlock is Model m)
                foreach (var (name, frames) in Old(m, _ => true))
                {
                    var bones = new Dictionary<string, FrameBone>();
                    for (int i = 0; i < frames[0].Length; i++)
                    {
                        var b = frames[0][i];
                        if (b.Angle.W < 0) b.Angle = -b.Angle;
                        if (b.Position.Length() > 0.0008f || MathF.Abs(b.Scale - 1) > 0.0008f || b.Angle.W < 0.999999f) bones[m.Skeleton.Bones[i].Name] = b;
                    }
                    all[name] = bones;
                }
            _poses = (game, all);
            return all;
        }
    }

    /// <summary>Animations in a model's own file, as models had them before the clips.</summary>
    public static IEnumerable<(string Name, FrameBone[][] Frames)> Old(Model m, Func<string, bool> wanted)
    {
        foreach (var a in m.GetEmbeddedAnimations())
        {
            if (!wanted(a.Name)) continue;
            var cache = new AnimationFrameCache(m.Skeleton, m.FlexControllers);         // it knows a picture by its number only: one for each animation
            var frames = new FrameBone[Math.Max(1, a.FrameCount)][];
            for (int i = 0; i < frames.Length; i++) frames[i] = (FrameBone[])cache.GetFrame(a, i).Bones.Clone();
            yield return (a.Name, frames);
        }
    }
}

/// <summary>The clips of the chickens and eggs. A path can have more than one part, with "|" between them: "shell=" the animation of the egg's shell, "pet=" the chicken's
/// clip beside the agent's, "say=" the sound of a clip that has none (the game's code plays it).</summary>
static class PetClips
{
    const string Chicken = "animation/anims/chicken/", Hens = "animation/skeletons/characters/chicken/chicken.vnmskel", Eggs = "animation/skeletons/egg/pristine_egg_world.vnmskel";
    /// <summary>The skeleton the agent's side of these clips is made for, also in first person.</summary>
    public const string Hands = "animation/skeletons/characters/worldmodel.vnmskel";
    public static readonly string[] Groups = ["Standing", "Moving", "Water", "Turning", "Startled", "Sitting and Sleeping", "Tricks", "Feeding", "Growing Up", "Hatching", "Photo Poses", "Egg"];

    /// <summary>A clip for one of these rigs. A pet by itself and one in somebody's hands have clips of their own.</summary>
    public static bool Fits(string path, bool pet, bool alone, bool egg)
    {
        bool eggs = path.Contains("anims/egg/") || path.Contains("viewmodel/egg/");
        return eggs || path.Contains("/chicken/") ? pet && egg == eggs && alone != path.Contains("|pet=") : !pet;
    }

    public static string SkeletonOf(string key) => Pets.BreedOf(key) == "egg" ? Eggs : Hens;

    // the names of the clips whose files only have a number
    static readonly Dictionary<string, (string Group, string Name, string Say)> Known = new()
    {
        ["idle01"] = ("Standing", "Idle 1", "idle"), ["idle02"] = ("Standing", "Idle 2", "idle"), ["idle03"] = ("Standing", "Idle 3", "idle"), ["idle03alt"] = ("Standing", "Idle 3, long", "idle"),
        ["idle04"] = ("Standing", "Idle 4", "idle"), ["idle05"] = ("Standing", "Idle 5", "idle"), ["idle06"] = ("Standing", "Idle 6", "idle"), ["idle07"] = ("Standing", "Idle 7", "idle"),
        ["start_walk"] = ("Moving", "Start Walking", ""), ["walk"] = ("Moving", "Walk", ""), ["run"] = ("Moving", "Run", "panic"), ["runflap"] = ("Moving", "Run and Flap", "panic"), ["hop"] = ("Moving", "Hop", ""),
        ["fall_flap"] = ("Moving", "Fall", "fly"), ["land"] = ("Moving", "Land", ""),
        ["idle01_water"] = ("Water", "Float", "idle"), ["walk_swim"] = ("Water", "Swim", ""), ["run_swim"] = ("Water", "Swim Fast", "panic"), ["land_water"] = ("Water", "Land in Water", ""),
        ["squat_start"] = ("Sitting and Sleeping", "Sit Down", ""), ["squat_stand"] = ("Sitting and Sleeping", "Stand Up", ""),
        ["feed01"] = ("Feeding", "Eat", ""), ["feed01_loop"] = ("Feeding", "Eat, loop", ""), ["feed02"] = ("Feeding", "Eat", ""), ["feed02_loop"] = ("Feeding", "Eat, loop", ""),
        ["feed_to_sad01"] = ("Feeding", "No Food", ""), ["feed_to_sad01_loop"] = ("Feeding", "No Food, loop", ""), ["feed_to_sad02"] = ("Feeding", "No Food", ""), ["feed_to_sad02_loop"] = ("Feeding", "No Food, loop", ""),
        ["reveal"] = ("Growing Up", "Now a Pullet", ""), ["reveal_loop"] = ("Growing Up", "Now a Pullet, loop", ""), ["reveal02"] = ("Growing Up", "Now a Hen", ""), ["reveal02_loop"] = ("Growing Up", "Now a Hen, loop", ""),
        ["retirement01"] = ("Growing Up", "Fly Away", ""), ["retirement02"] = ("Growing Up", "Walk Away", ""), ["retirement02_baby"] = ("Growing Up", "Walk Away", ""),
        ["egg_hatch01"] = ("Hatching", "Hatch 1, short", ""), ["egg_hatch01alt"] = ("Hatching", "Hatch 1", ""), ["egg_hatch01alt_loop"] = ("Hatching", "Hatch 1, after", ""),
        ["egg_hatch02"] = ("Hatching", "Hatch 2", ""), ["egg_hatch02_loop"] = ("Hatching", "Hatch 2, after", ""),
    };
    // what the game's photo booth calls its poses
    static readonly string[] Poses = ["Solo", "Shoulder", "Take the Knee", "Hawk", "Gaze", "Big Hug", "Overhead", "Head", "Bird in Hand", "Finger", "Protect"];

    // the tricks by their number: Fly, Sit, Dance, Wag, Jump and Kick are the photo booth's names (its variations count from 0), the others are ours
    static readonly string[] Tricks = ["", "Walk in a Circle", "Fly", "Sit", "Play Dead", "Fly a Loop", "Dance", "Fly in Circles", "Spin Around", "Hop Side to Side", "Wag", "Walk Over and Look", "Jump", "Kick"];

    static (string Group, string Name, string Say) About(string file)
    {
        var n = Regex.Replace(file, "^(chick_|chickbaby_)", "");
        if (Known.TryGetValue(n, out var k)) return k;
        var m = Regex.Match(n, @"^([a-z_]+?)_?(\d+)([lr]*)$");
        var (word, number, side) = m.Success ? (m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[3].Value) : (n, 0, "");
        if (Regex.IsMatch(n, @"^\d+[lr]*$")) return ("Turning", n == "0lr" ? "On the Spot" : Regex.Replace(n, "[lr]+$", "") + "° " + (n.EndsWith('r') ? "Right" : "Left"), "");
        return word switch
        {
            "react" => ("Startled", $"Panic {number}", "panic"), "scared" => ("Startled", $"Jump up {number}", "panic"), "sleep_flinch" => ("Sitting and Sleeping", $"Twitch {number}", ""),
            "squat_loop" => ("Sitting and Sleeping", $"Sit {number}", "idle"), "sleep_loop" => ("Sitting and Sleeping", "Sleep", ""), "shoulder" => ("Sitting and Sleeping", $"On a Shoulder {number}", ""),
            "trick" => ("Tricks", number > 0 && number < Tricks.Length ? Tricks[number] : $"Trick {number}", ""), "snapshots" => ("Photo Poses", number < Poses.Length ? Poses[number] : $"Pose {number}", ""),
            _ => ("Standing", CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n.Replace('_', ' ')), ""),
        };
    }

    /// <summary>The clips of a pet by itself, in their groups. A photo pose and the feeding have a version for each age.</summary>
    public static List<WorldClip> Alone(GameFiles game, string key, int stage)
    {
        var o = new List<WorldClip>();
        var breed = Pets.BreedOf(key);
        if (breed == "egg")
        {
            foreach (var n in game.Names("vnmclip_c", "animation/anims/egg").Order(StringComparer.Ordinal))
            {
                var m = Regex.Match(n, @"(idle_phase|reaction)0?(\d+)(_still)?$");
                if (m.Success) o.Add(new("Egg", (m.Groups[1].Value == "reaction" ? "Reaction " : "Idle ") + m.Groups[2].Value + (m.Groups[3].Success ? ", still" : ""), $"animation/anims/egg/{n}.vnmclip"));
            }
            return o.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        }
        foreach (var folder in new[] { "world", "ui", "snapshot" })
            foreach (var n in game.Names("vnmclip_c", Chicken + folder).Order(StringComparer.Ordinal))
            {
                if (n.Contains("_char")) continue;                              // the agent's half of a photo pose
                bool baby = n.StartsWith("chickbaby_") || n.EndsWith("_baby"), hatches = n.Contains("_egg_hatch"), young = n.EndsWith("_adolescent");
                if (hatches != (breed == "hatch")) continue;
                if (hatches)
                {
                    // the shell has two animations of its own; behind them its pieces stay where they fell
                    var shell = n.Contains("hatch02") ? "chicknegg_hatch02" : "chicknegg_hatch01";
                    if (n.EndsWith("hatch01")) continue;                        // an older one the shell doesn't fit
                    o.Add(new("Hatching", About(n).Name, $"{Chicken}{folder}/{n}.vnmclip|shell={shell}{(n.EndsWith("_loop") ? "+end" : "")}"));
                    continue;
                }
                if (folder != "snapshot" && baby != (stage == Pets.Chick) && (baby || n is "chick_feed01" or "chick_feed01_loop" or "chick_feed_to_sad01" or "chick_feed_to_sad01_loop" or "chick_retirement02")) continue;
                // growing up: into what it is
                if (n.Contains("reveal") && stage != (n.Contains("reveal02") ? Pets.Hen : Pets.Pullet)) continue;
                var file = n;
                if (folder == "snapshot")
                {
                    if (young) continue;
                    if (stage == Pets.Pullet && game.Exists($"{Chicken}snapshot/{n}_adolescent.vnmclip_c")) file = n + "_adolescent";
                    if (baby != (stage == Pets.Chick)) continue;                // the small ones have poses of their own
                }
                // two pictures to add to another clip; the finished version is the one to look at
                if (n.Contains('+')) { if (!n.Contains("non_additive")) continue; }
                else if (n.Contains("sleep_flinch")) continue;
                var (group, name, say) = About(Regex.Replace(n.Split('.')[0], "_baby$", n.Contains("retirement") ? "_baby" : ""));
                var path = $"{Chicken}{folder}/{file}.vnmclip";
                if (say.Length > 0 && Pets.Sound(say, stage) is { Length: > 0 } sound) path += "|say=" + sound;
                o.Add(new(group, name, path));
            }
        return o.OrderBy(c => Array.IndexOf(Groups, c.Group)).ThenBy(c => c.Name, Natural).ToList();
    }

    static readonly Comparer<string> Natural = Comparer<string>.Create((a, b) =>
    {
        static string Key(string s) => Regex.Replace(s, @"\d+", m => m.Value.PadLeft(4, '0'));
        return string.CompareOrdinal(Key(a), Key(b));
    });

    /// <summary>In an agent's hands: as the player sees it, or (world) the poses of the photo booth.</summary>
    public static List<WorldClip> Held(GameFiles game, string key, int stage, bool world)
    {
        var o = new List<WorldClip>();
        bool egg = Pets.BreedOf(key) == "egg";
        if (!world)
        {
            var (folder, stem) = egg ? ("egg", "egg") : ("chicken", stage == Pets.Chick ? "chickbaby" : "chick");
            foreach (var (file, name) in new[] { ("idle01", "Inspect 1"), ("idle02", "Inspect 2"), ("draw", "Draw") })
            {
                var at = $"animation/anims/viewmodel/{folder}/{stem}_";
                if (game.Exists($"{at}arms_{file}.vnmclip_c") && game.Exists($"{at}{file}.vnmclip_c")) o.Add(new("Hands", name, $"{at}arms_{file}.vnmclip|pet={at}{file}.vnmclip"));
            }
            return o;
        }
        if (egg) return o;
        for (int i = 1; i <= 10; i++)
        {
            // three poses are for a chick, the others for the bigger ones; pullets have versions of their own of some
            bool baby = i >= 8;
            if (baby != (stage == Pets.Chick)) continue;
            string File(string who) => $"{Chicken}snapshot/chick_snapshots_{who}{i:00}";
            var end = baby ? "_baby" : stage == Pets.Pullet && game.Exists(File("") + "_adolescent.vnmclip_c") ? "_adolescent" : "";
            var mine = File("char") + (game.Exists(File("char") + end + ".vnmclip_c") ? end : "");
            if (game.Exists(mine + ".vnmclip_c") && game.Exists(File("") + end + ".vnmclip_c")) o.Add(new("Photo Poses", Poses[i], $"{mine}.vnmclip|pet={File("")}{end}.vnmclip"));
        }
        return o;
    }

    static FrameBone[][] Frames(AnimationClip a)
    {
        var f = new FrameBone[Math.Max(1, a.NumFrames)][];
        for (int i = 0; i < f.Length; i++) a.ReadFrame(i, f[i] = new FrameBone[a.TrackCompressionSettings.Length]);
        return f;
    }

    static (FrameBone[][] Frames, float Duration) Read(GameFiles game, string path, int bones)
    {
        using var r = Kv.Open(game, path) ?? throw new FileNotFoundException("clip not found: " + path);
        if (r.DataBlock is not AnimationClip c) throw new InvalidDataException("not a clip: " + path);
        var f = Frames(c);
        if (f[0].Length != bones) throw new InvalidDataException("the clip is made for something else: " + path);
        return (f, c.Duration);
    }

    /// <summary>As many pictures as asked for, spread over the same time.</summary>
    static FrameBone[][] Fit(FrameBone[][] f, int n)
    {
        if (f.Length == n) return f;
        var o = new FrameBone[n][];
        for (int i = 0; i < n; i++)
        {
            float at = n > 1 ? (float)i / (n - 1) * (f.Length - 1) : 0;
            int a = (int)at, b = Math.Min(a + 1, f.Length - 1);
            float k = at - a;
            o[i] = new FrameBone[f[0].Length];
            for (int j = 0; j < o[i].Length; j++)
                o[i][j] = new FrameBone(Vector3.Lerp(f[a][j].Position, f[b][j].Position, k), f[a][j].Scale + (f[b][j].Scale - f[a][j].Scale) * k, Quaternion.Normalize(Quaternion.Slerp(f[a][j].Angle, f[b][j].Angle, k)));
        }
        return o;
    }

    public static ClipData Load(GameFiles game, string path, int arms, int gun)
    {
        var parts = path.Split('|');
        string? Of(string what) => parts.FirstOrDefault(p => p.StartsWith(what + "="))?[(what.Length + 1)..];
        var (frames, lasts) = Read(game, parts[0], arms);
        // one picture: a pose to stay in
        if (frames.Length == 1) (frames, lasts) = ([frames[0], (FrameBone[])frames[0].Clone()], 1);
        FrameBone[][] second = [];
        if (Of("pet") is { } pet)
        {
            var (f, d) = Read(game, pet, gun);
            int n = Math.Max(frames.Length, f.Length);
            (frames, second, lasts) = (Fit(frames, n), Fit(f, n), Math.Max(lasts, d));
        }
        else if (Of("shell") is { } shell && gun > 0)
        {
            bool end = shell.EndsWith("+end");
            if (end) shell = shell[..^4];
            using var r = Kv.Open(game, Pets.Shell);
            if (r?.DataBlock is Model m && PetShape.Old(m, x => x == shell).FirstOrDefault().Frames is { } f) second = end ? Fit([f[^1]], frames.Length) : Fit(f, frames.Length);
        }
        var clip = new ClipData { Path = path, Arms = frames, Weapon = second, Duration = lasts };
        clip.Cues.AddRange(ClipData.Events(game, parts[0], lasts).Where(c => c.Kind == CueKind.Sound));
        if (Of("pet") is { } own) clip.Cues.AddRange(ClipData.Events(game, own, lasts).Where(c => c.Kind == CueKind.Sound));
        if (Of("say") is { } say) clip.Cues.Add(new Cue(CueKind.Sound, 0, say));
        return clip;
    }
}
