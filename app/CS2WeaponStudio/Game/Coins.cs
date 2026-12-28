using System.Text.RegularExpressions;

namespace CS2WeaponStudio.Game;

/// <summary>A coin, medal, pin or badge. Group: its entry below its kind in the sidebar (an event, a year, a season), empty for none. Colour (1 to
/// 7) and Bars (1 to 5): a Premier medal's; Map: the name a CS2 map coin prints.</summary>
public sealed record Coin(int Id, string Name, string Shelf, string Group, string GroupName, string Top, string Label, string Model, string IconPath)
{
    public int Colour { get; init; }
    public int Bars { get; init; }
    public string Map { get; init; } = "";
    public string Key => "coin:" + Id;
    public string Part => Group.Length > 0 ? $"{Shelf}/{Group}" : "";
}

/// <summary>Reads them from the item list (coin_list.py in the add-on does the same).</summary>
public static partial class Coins
{
    public static readonly (string Key, string Name)[] Shelves =
    [
        ("majorcoins", "Major Coins"), ("medals", "Service Medals"), ("premier", "Premier Medals"), ("operations", "Operation Coins"), ("pins", "Pins"), ("mapcoins", "Map Coins"), ("badges", "Badges"),
    ];
    static readonly (string Key, string Name)[] Tiers = [("bronze", "Bronze"), ("silver", "Silver"), ("gold", "Gold"), ("crystal", "Diamond"), ("platinum", "Diamond")];
    /// <summary>The game's colours of a Premier rating (client.dll, sRGB); the last one shows gold instead.</summary>
    public static readonly (string Name, float R, float G, float B)[] Colours =
    [
        ("Gray", 0.7686f, 0.8157f, 0.8745f), ("Light Blue", 0.549f, 0.7765f, 1), ("Blue", 0.4157f, 0.4902f, 1), ("Purple", 0.7569f, 0.4f, 1), ("Pink", 0.9412f, 0.2353f, 1),
        ("Red", 0.9216f, 0.2941f, 0.2941f), ("Gold", 1, 0.8431f, 0),
    ];
    public static int IdOf(string key) => key.StartsWith("coin:") && int.TryParse(key.AsSpan(5), out var d) ? d : 0;

    [GeneratedRegex("^(?:Bronze|Silver|Gold|Diamond) | (?:Silver|Gold|Diamond)(?= Coin$)| Challenge(?= Coin$)")]
    private static partial Regex MadeOf();
    [GeneratedRegex("(Operation .+?)(?: Challenge)? Coin$")]
    private static partial Regex OperationOf();
    [GeneratedRegex(@"^season(\d+)_coin$")]
    private static partial Regex SeasonOf();
    [GeneratedRegex(@"_(?:lvl)?(\d)$")]
    private static partial Regex LevelOf();

    public static List<Coin> Read(GameFiles game, KvBlock items, Dictionary<string, string> tokens, List<Trophy> trophies)
    {
        string Loc(string token, string fallback) => token.Length > 0 && tokens.TryGetValue(token.TrimStart('#'), out var t) && t.Length > 0 ? t : token.StartsWith('#') || token.Length == 0 ? fallback : token;
        var prefabs = items.Block("prefabs");
        string Attr(KvBlock item, string name, int depth = 0)
        {
            var own = item.Block("attributes");
            if (own?[name] is { } v) return v as string ?? (v as KvBlock)?.Str("value") ?? "";
            // the last prefab that has it counts
            foreach (var n in item.Str("prefab").Split(' ', StringSplitOptions.RemoveEmptyEntries).Reverse())
                if (depth < 8 && prefabs?.Block(n) is { } p && Attr(p, name, depth + 1) is { Length: > 0 } found) return found;
            return "";
        }
        // a value of the item, or of the prefabs it is made from
        string Of(KvBlock item, string key, int depth = 0)
        {
            if (item.Str(key) is { Length: > 0 } own) return own;
            foreach (var n in item.Str("prefab").Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (depth < 8 && prefabs?.Block(n) is { } p && Of(p, key, depth + 1) is { Length: > 0 } found) return found;
            return "";
        }
        static int Int(string s) => int.TryParse(s, out var n) ? n : 0;
        var events = new Dictionary<int, string>();
        foreach (var t in trophies) events.TryAdd(t.Event, t.Label);
        var known = trophies.Select(t => t.Id).ToHashSet();
        var found = new List<(int Shelf, int[] Rank, string Text, Coin Coin)>();
        foreach (var (did, v) in items.Block("items")?.Entries ?? [])
        {
            if (v is not KvBlock item || !int.TryParse(did, out var id) || known.Contains(id)) continue;
            var model = Attr(item, "pedestal display model").Replace('\\', '/');
            var (prefab, image) = (item.Str("prefab"), Of(item, "image_inventory").Replace('\\', '/'));
            if (model.Length == 0 || model.Contains("/knife/") || image.Length == 0) continue;
            if (!game.Exists($"panorama/images/{image}_png.vtex_c")) continue;                 // a map that isn't out yet
            var name = Loc(Of(item, "item_name"), item.Str("name"));
            var file = Path.GetFileNameWithoutExtension(model);
            int tier = Array.FindIndex(Tiers, t => file.Contains("_" + t.Key));
            var c = new Coin(id, name, "", "", "", tier >= 0 ? Tiers[tier].Name : "", MadeOf().Replace(name, ""), model, $"panorama/images/{image}_png.vtex_c");
            int[] rank = [Math.Max(tier, 0)];
            var text = "";
            if (Attr(item, "tournament event id") is { Length: > 0 } ev)
            {
                c = c with { Shelf = "majorcoins", Group = ev, GroupName = events.GetValueOrDefault(Int(ev)) ?? Loc("#CSGO_Tournament_Event_NameShort_" + ev, ev), Top = c.Top.Length > 0 ? c.Top : "Tokens" };
                rank = [-Int(ev), file.Contains("fantasy") ? 1 : 0, tier < 0 ? 1 : 0, tier];
            }
            else if (prefab == "premier_season_coin")
            {
                int s = Int(Attr(item, "premier season")), colour = Int(Attr(item, "premier season clrs")), bars = Int(Attr(item, "premier season bars"));
                var look = colour > 0 && colour <= Colours.Length ? $"{Colours[colour - 1].Name}, {bars} bar{(bars == 1 ? "" : "s")}" : "";
                c = c with { Name = name + (look.Length > 0 ? $" ({look})" : ""), Shelf = "premier", Group = "" + s, GroupName = $"Season {s}", Top = look.Length > 0 ? look : "No bars", Label = name, Colour = colour, Bars = bars };
                rank = [-s, colour, bars];
            }
            else if (prefab == "prestige_coin")
            {
                var year = Attr(item, "prestige year");
                int level = LevelOf().Match(file) is { Success: true } m ? Int(m.Groups[1].Value) : 1;
                c = c with { Name = $"{name} (Level {level})", Shelf = "medals", Group = year, GroupName = year, Top = $"Level {level}", Label = name };
                rank = [-Int(year), level];
            }
            else if (SeasonOf().Match(prefab) is { Success: true } season)
            {
                c = c with { Shelf = "operations", Group = season.Groups[1].Value, GroupName = OperationOf().Match(name) is { Success: true } m ? m.Groups[1].Value : name };
                rank = [-Int(c.Group), tier];
            }
            else if (prefab is "attendance_pin" or "commodity_pin")
            {
                bool genuine = prefab == "attendance_pin";
                int g = file.Contains("_alyx_") ? 2 : genuine ? 1 : 0;
                var (key, title) = g switch { 2 => ("alyx", "Half-Life: Alyx"), 1 => ("genuine", "Genuine Pins"), _ => ("collectible", "Collectible Pins") };
                c = c with { Name = (genuine ? "Genuine " : "") + name, Shelf = "pins", Group = key, GroupName = title, Top = genuine ? "Genuine Pin" : "Pin", Label = name };
                rank = [g];
            }
            else if (prefab == "map_token")
            {
                bool now = model.Contains("/cs2_maptoken");
                c = c with { Shelf = "mapcoins", Group = now ? "cs2" : "csgo", GroupName = now ? "CS2 Maps" : "CS:GO Maps", Top = now ? "CS2 Map" : "CS:GO Map", Label = name,
                    Map = now ? Loc(item.Str("map_name"), name.Replace(" Map Coin", "")).ToUpperInvariant() : "" };
                (rank, text) = ([now ? 0 : 1], name);
            }
            else if (prefab.Contains("collectible_untradable_coin")) c = c with { Shelf = "badges", Top = "Badge", Label = name };
            else continue;                      // the chicken's egg and feed
            found.Add((Array.FindIndex(Shelves, x => x.Key == c.Shelf), rank, text, c));
        }
        found.Sort((a, b) =>
        {
            int d = a.Shelf.CompareTo(b.Shelf);
            for (int i = 0; d == 0 && i < Math.Min(a.Rank.Length, b.Rank.Length); i++) d = a.Rank[i].CompareTo(b.Rank[i]);
            if (d == 0) d = string.CompareOrdinal(a.Text, b.Text);
            return d != 0 ? d : a.Coin.Id.CompareTo(b.Coin.Id);
        });
        return found.ConvertAll(f => f.Coin);
    }
}
