using System.Text.RegularExpressions;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>What the rest of the world sees while a first-person clip plays: the third-person clip that goes with it. A viewmodel brings its
/// agent along into Blender, and that one moves by this list.</summary>
public static class BodyClips
{
    /// <summary>What the agent does while nothing else goes on.</summary>
    public const string Rest = "Stand";

    /// <summary>The name of the third-person clip for a first-person one, or null: the game has none, the agent just holds the weapon.
    /// own: the weapon's own third-person clips.</summary>
    public static string? Match(string first, IReadOnlyCollection<string> own)
    {
        string? Has(params string[] names) => names.FirstOrDefault(own.Contains);
        var n = first.ToLowerInvariant().Replace('_', ' ');
        int number = Regex.Match(n, @"(\d+)(?!.*\d)") is { Success: true } m ? int.Parse(m.Value) : 1;
        if (Regex.IsMatch(n, "inspect|lookat|idle|look at")) return null;
        // nothing is fired
        if (n.Contains("dryfire") || n.Contains("prepare")) return null;
        if (Has(first) is { } same) return same;
        // knives: what a stab or slash looks like from outside doesn't depend on whether it hits
        if (n.Contains("backstab")) return n.Contains("heavy") ? Has("Heavy Backstab", "Backstab Overhead", "Backstab") : Has("Light Backstab", "Backstab");
        if (n.Contains("light ") || n.Contains("slash")) return number % 2 == 0 ? Has("Slash 2", "Light Miss 2", "Slash") : Has("Slash", "Light Miss 1");
        if (n.Contains("heavy ") || n.Contains("stab")) return Has("Stab", "Heavy Miss 1");
        if (n.Contains("silencer")) return n.Contains("detach") || n.Contains("off") ? Has("Silencer Detach") : Has("Silencer Attach");
        if (n.Contains("reload"))
        {
            var which = Regex.IsMatch(n, "reload ?2") ? "Reload 2" : "Reload";
            return n.Contains("silent") ? Has(which + " Slow", which, "Reload") : n.Contains("empty") ? Has(which + " Empty", which, "Reload") : Has(which, "Reload");
        }
        if (n.Contains("pull pin")) return Has("Pull Pin");
        // the arm is drawn back: seen from outside that is the end of pulling the pin
        if (n.Contains("throw charge")) return Has("Pull Pin");
        if (n.Contains("throw")) return Regex.IsMatch(n, "low|under|short|near") ? Has("Throw Underhand", "Throw Near") : Has("Throw Overhand", "Throw Far");
        if (n.Contains("plant") || n.Contains("arm ")) return Has("Plant");
        if (n.Contains("inject") || n.Contains("use")) return Has("Inject");
        if (Regex.IsMatch(n, "shoot|fire|shot"))
        {
            if (n.Contains("left")) return Has(n.Contains("last") ? "Shoot Left Last" : "Shoot Left 1", "Shoot Left 1", "Shoot");
            if (n.Contains("right")) return Has(n.Contains("last") ? "Shoot Right Last" : "Shoot Right 1", "Shoot Right 1", "Shoot");
            if (Regex.IsMatch(n, "alt|secondary|fan")) return Has("Shoot Alt", "Shoot");
            if (Regex.IsMatch(n, "empty|dry|last")) return Has("Shoot Empty", "Shoot");
            return Has("Shoot", "Shoot Right 1");
        }
        if (Regex.IsMatch(n, "draw|deploy|equip|pickup")) return number == 2 ? Has("Draw 2", "Draw") : Has("Draw");
        return null;
    }

    /// <summary>Clips one stays in: the agent stands in the last picture of theirs.</summary>
    static bool Stays(string first) => first.Contains("Throw Charge", StringComparison.OrdinalIgnoreCase);

    /// <summary>The list as the add-on takes it, or null if there is nothing to go by.</summary>
    public static System.Text.Json.Nodes.JsonObject? Json(ClipFinder first, WorldClips world, string weaponKey)
    {
        var (which, files) = For(first, world, weaponKey);
        if (files.Count == 0) return null;
        return new()
        {
            ["clips"] = new System.Text.Json.Nodes.JsonObject(which.Select(x => KeyValuePair.Create<string, System.Text.Json.Nodes.JsonNode?>(x.Key, new System.Text.Json.Nodes.JsonArray(x.Value, Stays(x.Key) ? 1 : 0)))),
            ["files"] = new System.Text.Json.Nodes.JsonObject(files.Select(x => KeyValuePair.Create<string, System.Text.Json.Nodes.JsonNode?>(x.Key, x.Value))),
        };
    }

    /// <summary>For each first-person clip of a weapon the third-person name and file, and the pose in between (its name is Rest).</summary>
    public static (Dictionary<string, string> Which, Dictionary<string, string> Files) For(ClipFinder first, WorldClips world, string weaponKey)
    {
        var all = world.Find(weaponKey);
        var own = all.Where(c => c.Group == "Weapon" && c.Other == "" && !Regex.IsMatch(c.Name, ", (Crouching|Moving|Walking|Running)")).ToList();
        var names = own.Select(c => c.Name).ToHashSet();
        Dictionary<string, string> which = new(), files = new();
        if (all.FirstOrDefault(c => c.Name == Rest) is not { } stand) return (which, files);
        files[Rest] = stand.Path;
        foreach (var (name, _) in first.Find(weaponKey))
            if (Match(name, names) is { } w) { which[name] = w; files[w] = own.First(c => c.Name == w).Path; }
        return (which, files);
    }

    /// <summary>folder: writes the lists of all weapons there, for tests in Blender.</summary>
    public static int SelfTest(string? folder = null)
    {
        using var game = Game.GameFiles.Open(Game.Cs2Locator.Find());
        var catalog = Game.Catalog.Build(game);
        var first = new ClipFinder(game);
        var world = new WorldClips(game, catalog, first);
        int bad = 0;
        var table = new Dictionary<string, List<string>>();
        foreach (var w in catalog.Weapons.Where(w => w.Category != "Gloves" && WeaponModels.IsHeld(w.Key)).Select(w => w.Key))
        {
            var (which, files) = For(first, world, w);
            var clips = first.Find(w);
            if (folder != null) File.WriteAllText(Path.Combine(folder, w + ".json"), Json(first, world, w)!.ToJsonString());
            if (clips.Count == 0 || files.Count == 0 || !which.Values.Any(v => v.StartsWith("Draw"))) { bad++; Console.WriteLine($"FAIL {w}: {clips.Count} clips, {files.Count} files, draw missing"); }
            foreach (var f in files.Values.SelectMany(p => p.Split('|')).Select(p => p[(p.IndexOf('=') + 1)..]).Where(p => p.Contains('/')))
                if (!game.Exists(p(f))) { bad++; Console.WriteLine($"FAIL {w}: no file {f}"); }
            foreach (var (n, _) in clips)
            {
                var line = $"{n} -> {which.GetValueOrDefault(n, "(holds it)")}";
                (table.TryGetValue(line, out var l) ? l : table[line] = new()).Add(w);
            }
            static string p(string f) => f + "_c";
        }
        foreach (var (line, l) in table.OrderBy(x => x.Key)) Console.WriteLine($"{line,-60} {l.Count,3}  {string.Join(" ", l.Take(4))}");
        Console.WriteLine($"{table.Count} pairs, {bad} problems");
        return bad == 0 ? 0 : 1;
    }
}
