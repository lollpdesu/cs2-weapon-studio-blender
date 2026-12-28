using System.Globalization;
using System.Text.RegularExpressions;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>A third-person clip for the weapon in the agent's hands. Path: the clip, and behind "|" what the game lays over it (the weapon's
/// grip over the run every rifle shares). Other: the weapon it was made for, if that is another one.</summary>
public sealed record WorldClip(string Group, string Name, string Path, string Other = "");

/// <summary>Finds the clips other players see: each weapon has its own for standing, drawing, reloading and shooting; moving, jumping, ladders
/// and so on are shared by all rifles, all pistols or everything held in one hand. The menus and the round's end have their own.</summary>
public sealed class WorldClips(GameFiles game, Catalog catalog, ClipFinder hands)
{
    const string World = "animation/anims/world/", Menus = "animation/anims/ui_anims/", Skeletons = "animation/skeletons/weapons/", Full = ".vnmclip+non_additive";
    readonly object _lock = new();
    readonly Dictionary<string, List<WorldClip>> _found = new();
    List<string>? _all;                                                  // every clip without its ending
    Dictionary<string, string>? _folderOf;                               // the weapon's skeleton: its folder of clips
    List<(string Path, string Weapon)>? _menus;                          // and the skeleton of the weapon in it
    Dictionary<string, string>? _weaponNames;

    /// <summary>The groups in the order they are listed.</summary>
    public static readonly string[] Groups = ["Standing", "Weapon", "Run", "Walk", "Crouch Walk", "Jump", "Turn", "Start and Stop", "Ladder", "Defuse", "Hit", "Death", "Hostage",
        "Inventory", "Buy Menu", "Team Select", "Match Intro", "Round Won", "Round Lost", "MVP", "Main Menu"];

    /// <summary>The clip a new agent starts with.</summary>
    public static string First(IReadOnlyList<WorldClip> clips) => clips.FirstOrDefault(c => c.Name == "Stand")?.Name ?? clips.FirstOrDefault()?.Name ?? "";

    static string File(string p) => p[(p.LastIndexOf('/') + 1)..];
    static string Title(string t) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Regex.Replace(Regex.Replace(t.Replace('_', ' '), @"(?<=[a-z])0?(\d+)", " $1"), @"\s+", " ").Trim());

    /// <summary>Which third-person movement a weapon uses.</summary>
    string KindOf(string weaponKey, string skeleton) => weaponKey == "c4" ? "pistol"
        : _folderOf!.GetValueOrDefault(skeleton, "") is var f && f.StartsWith(World + "rifle/") ? "rifle" : f.StartsWith(World + "pistol/") ? "pistol" : "knife";

    // what the menus' clips call the weapons, and words that are run together
    static readonly Dictionary<string, string> Words = new()
    {
        ["ak"] = "AK-47", ["ak47"] = "AK-47", ["aug"] = "AUG", ["awp"] = "AWP", ["bizon"] = "PP-Bizon", ["cz75"] = "CZ75-Auto", ["deagle"] = "Desert Eagle", ["elite"] = "Dual Berettas", ["elites"] = "Dual Berettas",
        ["famas"] = "FAMAS", ["fiveseven"] = "Five-SeveN", ["g3sg"] = "G3SG1", ["g3sg1"] = "G3SG1", ["galil"] = "Galil AR", ["galilar"] = "Galil AR", ["glock18"] = "Glock-18", ["hkp2000"] = "P2000", ["m249"] = "M249",
        ["m4"] = "M4", ["m4a1"] = "M4A1", ["m4a1s"] = "M4A1-S", ["m4a4"] = "M4A4", ["mac10"] = "MAC-10", ["mag7"] = "MAG-7", ["mp5sd"] = "MP5-SD", ["mp7"] = "MP7", ["mp9"] = "MP9", ["negev"] = "Negev", ["nova"] = "Nova",
        ["p250"] = "P250", ["p90"] = "P90", ["revolver"] = "R8 Revolver", ["sawedoff"] = "Sawed-Off", ["scar"] = "SCAR-20", ["scar20"] = "SCAR-20", ["sg553"] = "SG 553", ["sg556"] = "SG 553", ["ssg"] = "SSG 08", ["ssg08"] = "SSG 08",
        ["taser"] = "Zeus x27", ["tec9"] = "Tec-9", ["ump"] = "UMP-45", ["ump45"] = "UMP-45", ["usp"] = "USP-S", ["silencer"] = "", ["xm1014"] = "XM1014", ["c4"] = "C4", ["hegrenade"] = "HE Grenade", ["push"] = "Shadow Daggers",
        ["pushknife"] = "Shadow Daggers", ["frag"] = "Grenade", ["incen"] = "Incendiary", ["handrepo"] = "", ["generic"] = "", ["alt"] = "2", ["v2"] = "2", ["v3"] = "3",
        ["walkup"] = "Walk Up", ["weightshift"] = "Shift Weight", ["lookat"] = "Look At", ["lookataround"] = "Look Around", ["lookatgun"] = "Look At Gun", ["lookbatgun"] = "Look At Gun", ["lookatwatch"] = "Look At Watch",
        ["lookaround"] = "Look Around", ["lookback"] = "Look Back", ["lookbehind"] = "Look Behind", ["lookbehindscreen"] = "Look Behind", ["lookbehindscreenl"] = "Look Behind", ["lookleft"] = "Look Left",
        ["lookscreenlshakehand"] = "Shake Hand", ["scanscreen"] = "Scan", ["scanscreenl"] = "Scan", ["slicedice"] = "Slice and Dice", ["headtilt"] = "Tilt Head", ["headcock"] = "Cock Head", ["headgrab"] = "Grab Head",
        ["headscratch"] = "Scratch Head", ["buttscratch"] = "Scratch Behind", ["bellyrub"] = "Rub Belly", ["bellyscratch"] = "Scratch Belly", ["bladewipe"] = "Wipe Blade", ["slidepull"] = "Pull Slide", ["gunlift"] = "Lift Gun",
        ["shouldershrug"] = "Shrug", ["fancymoves"] = "Fancy Moves", ["flipandslice"] = "Flip and Slice", ["frontandback"] = "Front and Back", ["aimguns"] = "Aim Guns", ["aimknife"] = "Aim Knife",
        ["3shot"] = "3 Kills", ["4shot"] = "4 Kills", ["pistol3shot"] = "Pistol, 3 Kills", ["pistol4shot"] = "Pistol, 4 Kills", ["wet"] = "Wet", ["sox"] = "Sox",
    };

    /// <summary>A file name of the menus in words: "rifle_awp_weightshift02" is "Rifle AWP Shift Weight 2".</summary>
    static string Menu(string file)
    {
        var o = new List<string>();
        foreach (var w in file.Split('_'))
        {
            if (Words.TryGetValue(w, out var known)) { o.Add(known); continue; }
            var m = Regex.Match(w, @"^([a-z]*[a-z])0*(\d+)$");
            if (m.Success) { o.Add(Words.GetValueOrDefault(m.Groups[1].Value) ?? Title(m.Groups[1].Value)); o.Add(m.Groups[2].Value); }
            else o.Add(int.TryParse(w, out var n) ? n.ToString() : Title(w));
        }
        return Regex.Replace(string.Join(' ', o.Where(x => x.Length > 0)), @"\s+", " ").Replace("Ver ", "").Trim();
    }

    string Holds(string clip)
    {
        using var r = Kv.Open(game, clip + ".vnmclip");
        var s = r?.ExternalReferences?.ResourceRefInfoList.Select(x => Kv.Path(x.Name)).FirstOrDefault(x => x.StartsWith(Skeletons));
        return s == null ? "" : s[Skeletons.Length..].Split('.')[0];
    }

    void Read()
    {
        if (_all != null) return;
        _folderOf = new();
        var all = game.Paths("vnmclip_c", World).Concat(game.Paths("vnmclip_c", Menus)).Order(StringComparer.Ordinal).ToList();
        foreach (var draw in all.Where(p => p.StartsWith(World) && File(p).StartsWith("draw_") && !p.Contains("/_default") && !File(p).Contains("crouch")))
            if (Holds(draw) is { Length: > 0 } s)
            {
                // the clips of the two default knives name each other's knife; the game's graphs go by the folder
                var folder = draw[..draw.LastIndexOf('/')];
                _folderOf.TryAdd(s.StartsWith("knife_default_") ? "knife_" + File(folder) : s, folder);
            }
        _menus = all.Where(p => p.StartsWith(Menus) && !p.EndsWith("+non_additive") && !p.Contains("/additive_anims/")).AsParallel().AsOrdered().Select(p => (p, Holds(p))).ToList();
        _weaponNames = new();
        foreach (var w in catalog.Weapons) if (WeaponModels.Folder(w.Key) is { } f) _weaponNames.TryAdd(ClipFinder.SkeletonName(f), w.Name);
        _all = all;
    }

    static readonly Dictionary<string, string> Ways = new()
    {
        ["n"] = "Forward", ["s"] = "Back", ["e"] = "Right", ["w"] = "Left", ["ne"] = "Forward Right", ["nw"] = "Forward Left", ["se"] = "Back Right", ["sw"] = "Back Left", ["stand"] = "",
    };

    static readonly string[] Circle = ["Forward", "Forward Right", "Right", "Back Right", "Back", "Back Left", "Left", "Forward Left"];

    /// <summary>The clips for a weapon ("": empty hands), those of its own first.</summary>
    public List<WorldClip> Find(string weaponKey)
    {
        lock (_lock)
        {
            if (_found.TryGetValue(weaponKey, out var known)) return known;
            Read();
            var o = new List<WorldClip>();
            void Add(string group, string name, string path, string other = "") => o.Add(new(group, name, path, other));
            bool There(string p) => _all!.BinarySearch(p, StringComparer.Ordinal) >= 0;
            static string With(params string[] layers) => string.Join('|', layers.Where(l => l.Length > 0).Select(l => l + ".vnmclip"));

            var skeleton = weaponKey.Length > 0 && WeaponModels.Folder(weaponKey) is { } folder ? ClipFinder.SkeletonName(folder) : "";
            var kind = KindOf(weaponKey, skeleton);
            var shared = $"{World}{kind}/_default_{kind}/";
            bool grenade = WeaponModels.IsGrenade(weaponKey), knife = kind == "knife" && WeaponModels.Folder(weaponKey)?.StartsWith("knife/") == true;
            string own = grenade ? World + (skeleton == "molotov" ? "grenade/grenade_molotov" : "grenade/_default_grenade") : _folderOf!.GetValueOrDefault(skeleton, "");
            var mine = own.Length > 0 ? _all!.Where(p => p.StartsWith(own + "/")).ToList() : [];
            string Of(string start) => mine.FirstOrDefault(p => File(p).StartsWith(start) && !p.EndsWith("+non_additive") && (start.Contains("crouch") || !File(p).Contains("crouch"))) ?? "";
            string grip = Of("idle_"), gripLow = Of("idle_crouch_");
            // the finished pose, or the shared one with the grip over it
            string Pose(string g, string low) => g.Length > 0 && There(g + Full) ? g + Full : $"{shared}idle_{low}{kind}";
            string stand = Pose(grip, ""), crouch = Pose(gripLow, "crouch_");
            const string Breath = World + "shared/breathing";

            // the weapon's own pose, for clips that know nothing of the weapon, and where its own parts are while they rest
            bool posed = skeleton.Length > 0 && File(stand).EndsWith("+non_additive") && File(crouch).EndsWith("+non_additive");
            string held = posed ? "|grip=" + stand + ".vnmclip" : "", heldLow = posed ? "|grip=" + crouch + ".vnmclip" : "";
            string drawn = Of("draw_");
            Add("Standing", "Stand", With(stand, Breath) + held);
            Add("Standing", "Crouch", With(crouch, Breath) + heldLow);
            Add("Standing", "Stand Still", With(stand));
            Add("Standing", "Crouch Still", With(crouch));
            Add("Standing", "T-Pose", "tpose" + held);
            Add("Standing", "A-Pose", "rest" + held);

            // the weapon's own
            foreach (var p in mine.Where(p => !p.EndsWith("+non_additive") && !File(p).StartsWith("idle") && !File(p).StartsWith("turn_"))) Action(p);
            if (skeleton == "molotov")
                foreach (var p in _all!.Where(p => p.StartsWith(World + "grenade/_default_grenade/") && File(p).Contains("throw"))) Action(p);
            if (knife)
            {
                // the attacks: the game's graph of the knife names them (the Karambit cuts like the Talon)
                var draw = Of("draw_") + ".vnmclip";
                foreach (var g in game.Names("vnmgraph_c", "animation/graphs/worldmodel").Where(g => g.StartsWith("worldmodel_knife.")).Order(StringComparer.Ordinal))
                {
                    using var r = Kv.Open(game, $"animation/graphs/worldmodel/{g}.vnmgraph");
                    var refs = r?.ExternalReferences?.ResourceRefInfoList.Select(x => Kv.Path(x.Name)).ToList() ?? [];
                    if (!refs.Contains(draw)) continue;
                    if (refs.Any(x => x.Contains("/_default_knife/frontstab")))
                        foreach (var p in _all!.Where(p => p.StartsWith(shared) && File(p).Contains("_moving_"))) Action(p);
                    foreach (var p in refs.Where(x => x.EndsWith(".vnmclip")).Select(x => x[..^8]).Where(p => !mine.Contains(p) && !File(p).StartsWith("draw"))) Action(p);
                    break;
                }
            }

            void Action(string p)
            {
                var f = File(p);
                bool low = f.Contains("crouch");
                // the weapon's name at the end says nothing here
                f = Regex.Replace(Regex.Replace(f, "_(crouching|crouch)", "").Replace("crouch_", ""), "_default(?=_c?t$)", "");
                bool quiet = f.EndsWith("_silent");
                if (quiet) f = f[..^7];
                int cut = f.LastIndexOf('_');
                if (cut > 0 && !f.StartsWith("planting")) f = f[..cut];
                bool moving = f.Contains("_moving");
                var name = Title(f.Replace("_moving", "").Replace("frontswing_b", "slash 2").Replace("frontswing", "slash").Replace("frontstab", "stab").Replace("backstab_overhead", "backstab overhead").Replace("pullpin", "pull pin")
                    .Replace("draw2", "draw 2").Replace("reload2", "reload 2").Replace("planting", "plant").Replace("leftlast", "left last").Replace("rightlast", "right last")) + (quiet ? " Slow" : "") + (moving ? ", Moving" : "");
                if (weaponKey == "healthshot") name = name.Replace("Shoot", "Inject");
                if (!There(p + Full)) { Add("Weapon", name + (low ? ", Crouching" : ""), With(p) + (p.StartsWith(own + "/") ? "" : low ? heldLow : held)); return; }
                // a shot is laid over whatever the agent does
                Add("Weapon", name, With(p + Full));
                Add("Weapon", name + ", Crouching", With(crouch, p) + heldLow);
                Add("Weapon", name + ", Walking", With($"{shared}walk_n_{kind}", grip, p) + held);
                Add("Weapon", name + ", Running", With($"{shared}run_n_{kind}", grip, p) + held);
            }

            // moving, with the weapon's grip over it
            foreach (var p in _all!.Where(p => p.StartsWith(shared) && (p.EndsWith("_" + kind) || File(p).StartsWith("planted_")) && !p.EndsWith("+non_additive")))
            {
                var t = (p.EndsWith("_" + kind) ? File(p)[..^(kind.Length + 1)] : File(p)).Split('_').ToList();
                bool low = t.Contains("crouch");
                var path = With(p, low ? gripLow : grip) + (low ? heldLow : held);
                string Way() => t.Skip(1).Select(x => Ways.GetValueOrDefault(x)).FirstOrDefault(x => x != null) ?? "";
                string Legs() => (t.Contains("fwd") ? ", Legs Forward" : t.Contains("bck") ? ", Legs Back" : "") + (t.Contains("mir") ? ", Mirrored" : "");
                switch (t[0])
                {
                    case "run": Add("Run", $"Run {Way()}{Legs()}", path); break;
                    case "walk": Add("Walk", $"Walk {Way()}{Legs()}", path); break;
                    case "crouch": Add("Crouch Walk", $"Crouch Walk {Way()}{Legs()}", path); break;
                    case "jump" or "inair":
                        Add("Jump", $"{(t[0] == "jump" ? "Jump" : "In the Air")} {Way()}".Trim() + (low ? ", Crouching" : "") + (t.Contains("trnch") ? ", Short" : ""), path);
                        break;
                    case "turn" when weaponKey == "c4" && !low: break;           // the bomb has its own
                    case "turn":
                        Add("Turn", $"Turn {Title(t[1])} {t.FirstOrDefault(x => char.IsDigit(x[0])) ?? "0"}°" + (t.Contains("loop") ? ", Loop" : "") + (t.Contains("fast") ? ", Fast" : "") + (low ? ", Crouching" : ""), path);
                        break;
                    case "planted":
                        var what = t[1] == "start" ? $"Start {Ways[t[2]]}" : t.FirstOrDefault(x => x.Length == 3 && x[1] == '2') is { } q ? $"{Ways[q[..1]]} to {Ways[q[2..]]}" : "Short Step";
                        Add("Start and Stop", what + (t.Contains("walk") ? ", Walking" : t.Contains("slow") ? ", Slow" : "") + (t.Contains("crossleg") ? ", Legs Crossed" : ""), path);
                        break;
                    case "ladder":
                        var turn = t.FirstOrDefault(x => char.IsDigit(x[^1])) ?? "0";
                        Add("Ladder", $"Ladder {(t[1] == "back" ? "Backwards" : "Facing")}, {(low ? "Crouching" : Title(t[2]))}" + (turn == "0" ? "" : $", {turn.Replace("neg", "-")}°"), path);
                        break;
                }
            }

            foreach (var p in mine.Where(p => File(p).StartsWith("turn_left") || File(p).StartsWith("turn_right")).Where(p => !p.EndsWith("+non_additive")))
                Add("Turn", $"Turn {Title(File(p).Split('_')[1])} {Regex.Match(File(p), @"\d+").Value}°, Loop" + (p.Contains("_fast_") ? ", Fast" : ""), With(There(p + Full) ? p + Full : p) + (There(p + Full) ? "" : held));

            // shared by everybody
            var ending = kind == "rifle" ? "" : "_" + kind;
            var jump = kind == "knife" ? "" : "_" + kind;
            foreach (var (file, name, low) in new[] { ("jump_additive_start", "Take Off", false), ("jump_additive_crouch_start", "Take Off, Crouching", true), ("jump_additive_land", "Land", false), ("jump_additive_crouch_land", "Land, Crouching", true) })
                if (There($"{World}shared/{file}{jump}")) Add("Jump", name, With(low ? crouch : stand, $"{World}shared/{file}{jump}") + (low ? heldLow : held));
            foreach (var p in _all!.Where(p => p.StartsWith(World + "shared/") && !p.EndsWith("+non_additive")))
            {
                var f = File(p);
                if (f.StartsWith("flinch_"))
                {
                    var end = f.EndsWith("_knife") ? "_knife" : f.EndsWith("_pistol") ? "_pistol" : "";
                    if (end == ending) Add("Hit", "Hit " + Title(f["flinch_".Length..^end.Length].Replace("molotov", "by fire")), With(stand, p) + held);
                }
                else if (f.StartsWith("death_poses"))
                    for (int k = 0; k < 10; k++)            // ten poses, one after the other
                        Add("Death", $"Lying, {(f.Contains("head") ? "Headshot" : "Body Shot")} {k + 1}{(f.Contains("crouch") ? ", Crouching" : "")}", With(p) + $"|frame={k}" + held);
                else if (f.StartsWith("death_")) Add("Death", "Death " + Title(f["death_".Length..].Replace("rknee", "right knee").Replace("rshoulder", "right shoulder").Replace("lowviolence", "low violence")), With(p) + held);
                else if (f.StartsWith("flashed")) Add("Hit", f.Contains("crouch") ? "Flashed, Crouching" : "Flashed", With(f.Contains("crouch") ? crouch : stand) + "|flash=" + p + ".vnmclip" + (f.Contains("crouch") ? heldLow : held));
                else if (f.StartsWith("sh_hostage")) Add("Hostage", Title(f["sh_".Length..]), With(p) + held);
                else if (f.StartsWith("defuse_"))
                {
                    bool talon = skeleton is "knife_talon" or "knife_karambit", plain = f is "defuse_crouch_enter" or "defuse_crouch_loop";
                    var end = talon ? "_knife_talon" : "_" + kind;
                    if (!f.EndsWith(end) || plain) continue;
                    var n = f[..^end.Length];
                    Add("Defuse", (n.Contains("enter") ? "Defuse, Start" : "Defuse") + (n.Contains("crouch") ? ", Crouching" : ""), With(p) + held);
                }
            }

            // the menus, the intro, the round's end
            foreach (var (p, weapon) in _menus!)
            {
                var part = p[Menus.Length..].Split('/');
                string f = File(p), side = f.StartsWith("ct_") || f.StartsWith("cu_ct") || part.Contains("ct") ? "CT " : f.StartsWith("t_") || f.StartsWith("cu_t") || part.Contains("t") ? "T " : "";
                var group = part[0] switch
                {
                    "buy_menu" => "Buy Menu", "end_round" => part[1] == "celebrate" ? "Round Won" : "Round Lost", "intro_anims" or "rush" or "wingman" => "Match Intro", "inventory_pose" => "Inventory",
                    "mvp" => "MVP", "team_select" => "Team Select", "main_menu" => "Main Menu", _ => "Inventory",
                };
                f = Regex.Replace(f, "^(cu_ct_|cu_t_|cu_|ct_|t_|sh_)", "");
                f = Regex.Replace(f, "^(main_menu_|buymenu_|sel_|team_sel_|celebrate_|defeat_|banner_|ui_)", "");
                if (part[0] == "buy_menu") f = Regex.Replace(f, @"_0\d$", "");
                bool yours = weapon == "" || weapon == skeleton;
                var name = side + (part[0] == "end_round" ? Menu(f.Replace("_idle", part[1] == "celebrate" ? "_celebrate" : "_defeat").Replace("_start", part[1] == "celebrate" ? "_celebrate_start" : "_defeat_start"))
                    : part[0] == "team_select" ? "Select " + Menu(f) : part[0] == "buy_menu" ? "Buy " + Menu(f) : part[0] == "inventory_pose" ? Menu(f) : part[0] == "mvp" ? "MVP " + Menu(f) : Menu(f));
                // the grenades that are tossed there leave the hand
                bool tossed = grenade && skeleton != "molotov" && File(p).Contains("frag");
                Add(group, name, With(There(p + Full) ? p + Full : p) + (weapon.Length > 0 && weapon == skeleton || tossed ? held.Replace("|grip=", "|far=") : held), yours ? "" : _weaponNames!.GetValueOrDefault(weapon, Title(weapon.Replace("knife_", ""))));
            }

            if (skeleton.Length > 0 && drawn.Length > 0)
                for (int i = 0; i < o.Count; i++) o[i] = o[i] with { Path = $"{o[i].Path}|parts={drawn}.vnmclip" };

            // what other players hear of a reload is in the first-person clip only: "sound=" and that clip
            if (skeleton.Length > 0)
            {
                var heard = hands.Find(weaponKey);
                for (int i = 0; i < o.Count; i++)
                {
                    if (o[i].Group != "Weapon" || o[i].Path.Split('|').Count(p => !p.Contains('=')) > 1 || o[i].Name.Contains("Slow")) continue;
                    var name = o[i].Name.Split(',')[0];
                    if (heard.FirstOrDefault(h => h.Name == name).Path is { Length: > 0 } first) o[i] = o[i] with { Path = $"{o[i].Path}|sound={first}" };
                }
            }

            // the same name twice: the second one says what it is
            var seen = new HashSet<string>();
            for (int i = 0; i < o.Count; i++)
            {
                var n = o[i].Name;
                for (int k = 2; !seen.Add(n); k++) n = $"{o[i].Name} ({k})";
                if (n != o[i].Name) o[i] = o[i] with { Name = n };
            }
            // what is done standing before what is done crouching
            int Round(WorldClip c)
            {
                if (c.Group is not ("Run" or "Walk" or "Crouch Walk")) return 0;
                var way = c.Name.Split(',')[0][(c.Group.Length + 1)..];
                return Array.IndexOf(Circle, way) + (c.Name.Contains(',') ? 10 : 0);
            }
            o = o.OrderBy(c => Array.IndexOf(Groups, c.Group)).ThenBy(Round).ThenBy(c => c.Other.Length > 0).ThenBy(c => c.Group is "Weapon" or "Jump" or "Turn" or "Hit" && c.Name.Contains(", Crouching")).ToList();
            return _found[weaponKey] = o;
        }
    }
}
