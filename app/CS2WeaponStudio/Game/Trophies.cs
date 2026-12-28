using System.Text.RegularExpressions;

namespace CS2WeaponStudio.Game;

/// <summary>A trophy of a Major. Lines: the text it prints, for those since 2024 (the older ones have it in their textures); About: who won it,
/// for the search.</summary>
public sealed record Trophy(int Id, string Name, string Place, int Event, string Label, string Model, string Icon, string[] Lines, string About)
{
    public static readonly string[] Places = ["Champion", "Finalist", "Semifinalist", "Quarterfinalist"];
    public static readonly string[] ChampionFields = ["Event", "Team", "Player 1", "Player 2", "Player 3", "Player 4", "Player 5"];
    public static readonly string[] FinalistFields = ["Event", "1st", "2nd", "3rd - 4th", "5th - 8th"];

    public bool Won => Place == Places[0];
    public string[] Fields => Lines.Length == 0 ? [] : Won ? ChampionFields : FinalistFields;
    public string Key => "trophy:" + Id;
    /// <summary>Its event's entry in the sidebar.</summary>
    public string Part => $"{Trophies.Shelf}/{Event}";

    /// <summary>Our own picture, one for each model and for each event where the text differs; behind it the game's, for what comes later.</summary>
    public string IconPath
    {
        get
        {
            var name = Path.GetFileNameWithoutExtension(Model);
            if (name.StartsWith("trophy_cs2")) name = $"trophy_{Event}_{(Won ? "champion" : "finalists")}";
            return $"previews/{name}|panorama/images/{Icon}_png.vtex_c";
        }
    }
}

/// <summary>Reads the trophies from the item list (trophy_list.py in the add-on does the same).</summary>
public static partial class Trophies
{
    public const string Shelf = "trophies";
    public static int IdOf(string key) => key.StartsWith("trophy:") && int.TryParse(key.AsSpan(7), out var d) ? d : 0;

    [GeneratedRegex("^(Champion|Finalist|Semifinalist|Quarterfinalist) at (.+)$")]
    private static partial Regex NameOf();
    [GeneratedRegex(@"^stickerkit_desc_\w+?_signature_([a-z0-9_\-]+?)(?:_foil|_gold|_holo|_glitter|_embroidered|_champion)*$", RegexOptions.IgnoreCase)]
    private static partial Regex SignedBy();
    [GeneratedRegex("sticker was autographed by professional player (.+?) playing for", RegexOptions.IgnoreCase)]
    private static partial Regex Who();

    // the one name the autograph texts (and the trophy in the game) have the wrong way round: "Golubenko Danil"
    static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase) { ["molodoy"] = "Danil Golubenko" };
    // the trophy in the game carries the players who really won; the item list has another one for Falcons in Cologne
    static readonly Dictionary<(int, string), string> Played = new() { [(26, "kyxsan")] = "karrigan" };

    public static List<Trophy> Read(KvBlock items, Dictionary<string, string> tokens)
    {
        string Loc(string token, string fallback) => tokens.TryGetValue(token.TrimStart('#'), out var t) && t.Length > 0 ? t : fallback;
        var found = new List<(int Id, string Name, string Place, int Event, string Label, string Model, string Icon)>();
        foreach (var (did, v) in items.Block("items")?.Entries ?? [])
        {
            if (v is not KvBlock item || !int.TryParse(did, out var id) || item.Block("attributes") is not { } attrs || attrs.Str("pedestal display model") is not { Length: > 0 } model) continue;
            var name = Loc(item.Str("item_name"), "");
            if (NameOf().Match(name) is not { Success: true } m) continue;             // coins, pins and Pick'Em trophies
            _ = int.TryParse(attrs.Block("tournament event id")?.Str("value") ?? attrs.Str("tournament event id"), out var ev);
            found.Add((id, name, m.Groups[1].Value, ev, m.Groups[2].Value, model.Replace('\\', '/'), item.Str("image_inventory").Replace('\\', '/')));
        }
        if (found.Count == 0) return [];

        var full = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, text) in tokens)
            if (k.Contains("_signature_", StringComparison.OrdinalIgnoreCase) && Who().Match(text) is { Success: true } who && SignedBy().Match(k) is { Success: true } by)
                full.TryAdd(by.Groups[1].Value, who.Groups[1].Value.Trim());
        var (results, players) = (items.Block("pro_event_results"), items.Block("pro_players"));

        string Player(int ev, KvBlock p)
        {
            var nick = p.Str("name");
            var code = p.Str("code", nick);
            if (Played.TryGetValue((ev, nick), out var other)) nick = code = other;
            var name = Names.GetValueOrDefault(nick) ?? full.GetValueOrDefault(code) ?? "";
            int cut = name.IndexOf(' ');
            return cut < 0 ? nick : $"{name[..cut]} '{nick}' {name[(cut + 1)..]}";
        }

        var events = new Dictionary<int, (List<string[]> Teams, string[] Players)>();
        foreach (var ev in found.Select(f => f.Event).Distinct())
        {
            var places = new SortedDictionary<int, List<int>>();
            foreach (var (team, place) in results?.Block("" + ev)?.Block("team_places")?.Entries ?? [])
                if (int.TryParse(team, out var t) && place is string ps && int.TryParse(ps, out var pn))
                    (places.TryGetValue(pn, out var l) ? l : places[pn] = []).Add(t);
            int won = places.Count > 0 ? places.First().Value[0] : -1;
            var roster = (players?.Entries ?? []).Select(p => p.Value).OfType<KvBlock>()
                .Where(p => won >= 0 && int.TryParse(p.Block("events")?.Block("" + ev)?.Str("team"), out var t) && t == won).Select(p => Player(ev, p)).ToArray();
            events[ev] = (places.Values.Select(x => x.Select(t => Loc("CSGO_TeamID_" + t, "" + t)).ToArray()).ToList(), roster);
        }

        return found.Select(f =>
        {
            var (teams, roster) = events[f.Event];
            string[] At(int i) => i < teams.Count ? teams[i] : [];
            string First(int i) => At(i).FirstOrDefault() ?? "";
            bool champion = f.Place == Trophy.Places[0];
            string[] lines = !f.Model.Contains("/trophy_cs2") ? []
                : [Loc("CSGO_Tournament_Event_NameShort_" + f.Event, f.Label), First(0),
                   .. champion ? roster.Concat(["", "", "", "", ""]).Take(5) : [First(1), string.Join(" • ", At(2)), string.Join(" • ", At(3))]];
            var about = string.Join(' ', At(Array.IndexOf(Trophy.Places, f.Place)).Concat(champion ? roster : []));
            return new Trophy(f.Id, f.Name, f.Place, f.Event, f.Label, f.Model, f.Icon, lines, about);
        }).OrderByDescending(t => t.Event).ThenBy(t => Array.IndexOf(Trophy.Places, t.Place)).ToList();
    }
}
