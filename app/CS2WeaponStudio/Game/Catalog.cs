using System.Text.RegularExpressions;

namespace CS2WeaponStudio.Game;

public sealed record Weapon(string Key, string Name, string ClassName, string Category);

/// <summary>A weapon, knife or glove type in the sidebar, with the picture of its default look.</summary>
public sealed record WeaponEntry(string Category, string Key, string Name, string IconPath)
{
    /// <summary>The group it stands in, below its category (Catalog.Sets); empty for none.</summary>
    public string Set { get; init; } = "";
}

/// <summary>What a rarity is called depends on the kind of item (Mil-Spec Grade, High Grade, Distinguished ...).</summary>
public enum ItemKind { Weapon, Knife, Gloves, Sticker, Charm, Agent }

public sealed record Sticker(int Id, string Name, string Material, string Type, string Collection, string Rarity, bool Tournament)
{
    public string IconPath => $"panorama/images/econ/stickers/{Material}_png.vtex_c";
    public string Search { get; } = $"{Name} {Collection} {Type}".ToLowerInvariant();
}

public sealed record Charm(int Id, string Name, string IconPath, string Rarity, string Model, string Group, string Material = "")
{
    public string Search { get; } = $"{Name} {Group}".ToLowerInvariant();
    /// <summary>The 8 Ball: it gives another answer when it was shaken.</summary>
    public bool Answers => Model.Contains("8ball", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A patch for an agent's clothes.</summary>
public sealed record Patch(int Id, string Name, string Material, string Collection, string Rarity, bool Tournament)
{
    public string Vmat => $"patches/{Material}.vmat";
    public string IconPath => $"panorama/images/econ/patches/{Material}_png.vtex_c";
    public string Search { get; } = $"{Name} {Collection}".ToLowerInvariant();
}

/// <summary>An agent: whose arms, sleeves and skin hold the weapon in first person (Team "ct" or "t").</summary>
public sealed record Agent(string Id, string Name, string Model, string IconPath, string Team, string Rarity)
{
    public string Search { get; } = $"{Name} {(Team == "ct" ? "ct counter-terrorist" : "t terrorist")}".ToLowerInvariant();
    /// <summary>The name without the group (Special Agent Ava | FBI), and the side with it.</summary>
    public string Short => Name.IndexOf(" | ", StringComparison.Ordinal) is > 0 and var i ? Name[..i] : Name;
    public string Group => Name.Length > Short.Length ? $"{(Team == "ct" ? "CT" : "T")}, {Name[(Short.Length + 3)..]}" : Team == "ct" ? "Counter-Terrorist" : "Terrorist";
}

/// <summary>A paint kit: its name, its composite material (empty: found by the name) and whether it shows on the legacy model.</summary>
public sealed record PaintKit(string Name, string CompMat, bool Legacy, string VmtName);

/// <summary>A sticker collection (a tournament or a capsule) or a charm collection, newest first in the lists.</summary>
public sealed record Collection(string Label, bool Tournament, int Newest);

/// <summary>One card: a weapon, knife or pair of gloves with one finish.</summary>
public sealed record Skin(
    string WeaponKey, string WeaponName, string Category, int DefIndex, int PaintIndex,
    string Name, string Rarity, int RarityRank, string IconPath, double WearMin, double WearMax)
{
    public bool IsGloves => Category == "Gloves";
    public bool IsKnife => Category == "Knives";
    public bool IsVanilla => PaintIndex == 0;
    /// <summary>A grenade, the bomb or the healthshot: there is only the one look of it.</summary>
    public bool IsUtility => Category == "Misc";
    /// <summary>An agent can have it in the hands.</summary>
    public bool IsHeld => WeaponModels.IsHeld(WeaponKey);
    public bool TakesStickers => WeaponModels.TakesStickers(WeaponKey);
    public bool TakesCharm => WeaponModels.TakesCharm(WeaponKey);
    /// <summary>The card of a loose sticker.</summary>
    public bool IsBacking => WeaponKey == WeaponModels.Backing;
    public bool TakesStatTrak => !IsGloves && !IsUtility;
    public bool TakesNameTag => !IsGloves && (!IsUtility || WeaponKey == "c4");
    public bool IsTrophy => WeaponKey.StartsWith("trophy:");
    /// <summary>A trophy, coin, medal or pin. Shelf and Part: its entries in the sidebar, Top: the small line on its card.</summary>
    public bool IsKept => WeaponModels.IsKept(WeaponKey);
    public string Shelf { get; init; } = "";
    public string Part { get; init; } = "";
    /// <summary>The group its entry in the sidebar stands in (Catalog.Sets).</summary>
    public string Set { get; init; } = "";
    /// <summary>A chicken, a chick, an egg or their feed.</summary>
    public bool IsPet => Pets.Is(WeaponKey);
    public string Top { get; init; } = "";
    public string FullName => IsUtility ? WeaponName : $"{WeaponName} | {Name}";
    /// <summary>Trophies stay in the order of their events, behind everything else; 0 for all others.</summary>
    public int Order { get; init; }
    public string Search { get; init; } = $"{WeaponName} {Name} {WeaponKey} {Catalog.OtherNames.GetValueOrDefault(WeaponKey)}".ToLowerInvariant();
}

/// <summary>The skins the game has inventory icons for, read from items_game.txt and the English localization.
/// Follows the add-on's catalog (studio_browser._catalog) so both list the same cards.</summary>
public sealed class Catalog
{
    public const string IconFolder = "panorama/images/econ/default_generated";
    public const string BaseIcon = "panorama/images/econ/weapons/base_weapons/{0}_png.vtex_c";

    public static readonly string[] RaritySteps = ["default", "common", "uncommon", "rare", "mythical", "legendary", "ancient", "immortal"];

    // (items_game rarity, CS2 name, colour if items_game has none), lowest first
    public static readonly (string Key, string Label, string Color)[] Rarities =
    [
        ("common", "Consumer", "#b0c3d9"), ("uncommon", "Industrial", "#5e98d9"), ("rare", "Mil-Spec", "#4b69ff"),
        ("mythical", "Restricted", "#8847ff"), ("legendary", "Classified", "#d32ce6"), ("ancient", "Covert", "#eb4b4b"),
        ("immortal", "Contraband", "#e4ae39"), ("unusual", "Rare Special", "#ffd700"),
    ];

    static readonly Dictionary<string, string> PatchSets = new()
    {
        ["case01"] = "CS:GO Patch Pack", ["case_skillgroups"] = "Metal Skill Group", ["casehlalyx"] = "Half-Life: Alyx", ["case_op11"] = "Operation Riptide",
    };

    public static readonly string[] Categories = ["Pistols", "SMGs", "Rifles", "Heavy", "Knives", "Gloves", "Misc"];

    /// <summary>What Misc opens first: its entries in four groups. (The add-on's studio_browser.py has the same.)</summary>
    public static readonly (string Key, string Name)[] Sets = [("equipment", "Equipment"), ("chickens", "Chickens"), ("tournaments", "Tournaments"), ("medals", "Medals and Coins")];
    /// <summary>The group of an entry of Misc.</summary>
    static string SetOf(string shelf) => shelf.StartsWith(Pets.Shelf + "/") ? "chickens" : shelf is "trophies" or "majorcoins" ? "tournaments" : Game.Coins.Shelves.Any(s => s.Key == shelf) ? "medals" : "equipment";

    /// <summary>The T side's smoke is the same item in the game: here it has this much added to its number (weapon_list.py in the add-on).</summary>
    public const int SecondLook = 100000;

    /// <summary>What players call them.</summary>
    public static readonly Dictionary<string, string> OtherNames = new()
    {
        ["hegrenade"] = "he frag nade", ["flashbang"] = "flash nade", ["smokegrenade"] = "smoke nade silver blue", ["smokegrenade_t"] = "smoke nade orange", ["decoy"] = "nade", ["molotov"] = "molly fire nade",
        ["incgrenade"] = "incendiary inc molly fire nade", ["c4"] = "bomb", [WeaponModels.Backing] = "loose sticker card paper square", ["healthshot"] = "medishot health shot syringe", ["defuser"] = "defuser bomb pliers", ["multimeter"] = "defuse kit bomb wires cable meter",
    };

    /// <summary>The game's class of a weapon: weapon_ak47.</summary>
    public string? ClassOf(string key) => WeaponTable.FirstOrDefault(w => w.Key == key).Class;

    // key, class name, category (names come from the localization)
    internal static readonly (string Key, string Class, string Category)[] WeaponTable =
    [
        ("cz75a", "weapon_cz75a", "Pistols"), ("deagle", "weapon_deagle", "Pistols"), ("elite", "weapon_elite", "Pistols"),
        ("fiveseven", "weapon_fiveseven", "Pistols"), ("glock", "weapon_glock", "Pistols"), ("hkp2000", "weapon_hkp2000", "Pistols"),
        ("p250", "weapon_p250", "Pistols"), ("revolver", "weapon_revolver", "Pistols"), ("tec9", "weapon_tec9", "Pistols"),
        ("usp_silencer", "weapon_usp_silencer", "Pistols"), ("taser", "weapon_taser", "Pistols"),
        ("mac10", "weapon_mac10", "SMGs"), ("mp5sd", "weapon_mp5sd", "SMGs"), ("mp7", "weapon_mp7", "SMGs"),
        ("mp9", "weapon_mp9", "SMGs"), ("bizon", "weapon_bizon", "SMGs"), ("p90", "weapon_p90", "SMGs"), ("ump45", "weapon_ump45", "SMGs"),
        ("ak47", "weapon_ak47", "Rifles"), ("aug", "weapon_aug", "Rifles"), ("awp", "weapon_awp", "Rifles"),
        ("famas", "weapon_famas", "Rifles"), ("g3sg1", "weapon_g3sg1", "Rifles"), ("galilar", "weapon_galilar", "Rifles"),
        ("m4a1_silencer", "weapon_m4a1_silencer", "Rifles"), ("m4a4", "weapon_m4a1", "Rifles"), ("scar20", "weapon_scar20", "Rifles"),
        ("sg556", "weapon_sg556", "Rifles"), ("ssg08", "weapon_ssg08", "Rifles"),
        ("m249", "weapon_m249", "Heavy"), ("mag7", "weapon_mag7", "Heavy"), ("negev", "weapon_negev", "Heavy"),
        ("nova", "weapon_nova", "Heavy"), ("sawedoff", "weapon_sawedoff", "Heavy"), ("xm1014", "weapon_xm1014", "Heavy"),
        ("knife", "weapon_knife", "Knives"), ("knife_t", "weapon_knife_t", "Knives"), ("bayonet", "weapon_bayonet", "Knives"), ("knife_survival_bowie", "weapon_knife_survival_bowie", "Knives"),
        ("knife_butterfly", "weapon_knife_butterfly", "Knives"), ("knife_css", "weapon_knife_css", "Knives"),
        ("knife_falchion", "weapon_knife_falchion", "Knives"), ("knife_flip", "weapon_knife_flip", "Knives"),
        ("knife_gut", "weapon_knife_gut", "Knives"), ("knife_tactical", "weapon_knife_tactical", "Knives"),
        ("knife_karambit", "weapon_knife_karambit", "Knives"), ("knife_kukri", "weapon_knife_kukri", "Knives"),
        ("knife_m9_bayonet", "weapon_knife_m9_bayonet", "Knives"), ("knife_gypsy_jackknife", "weapon_knife_gypsy_jackknife", "Knives"),
        ("knife_outdoor", "weapon_knife_outdoor", "Knives"), ("knife_cord", "weapon_knife_cord", "Knives"),
        ("knife_push", "weapon_knife_push", "Knives"), ("knife_skeleton", "weapon_knife_skeleton", "Knives"),
        ("knife_stiletto", "weapon_knife_stiletto", "Knives"), ("knife_canis", "weapon_knife_canis", "Knives"),
        ("knife_widowmaker", "weapon_knife_widowmaker", "Knives"), ("knife_ursus", "weapon_knife_ursus", "Knives"),
        ("hegrenade", "weapon_hegrenade", "Misc"), ("flashbang", "weapon_flashbang", "Misc"), ("smokegrenade", "weapon_smokegrenade", "Misc"),
        ("smokegrenade_t", "weapon_smokegrenade_t", "Misc"),
        ("decoy", "weapon_decoy", "Misc"), ("molotov", "weapon_molotov", "Misc"), ("incgrenade", "weapon_incgrenade", "Misc"),
        ("c4", "weapon_c4", "Misc"), ("healthshot", "weapon_healthshot", "Misc"), ("defuser", "item_defuser", "Misc"), ("multimeter", "item_multimeter", "Misc"),
        (WeaponModels.Backing, "item_sticker_backing", "Misc"),
    ];

    static readonly (string Key, string Label)[] Gems = [("blackpearl", "Black Pearl"), ("sapphire", "Sapphire"), ("ruby", "Ruby"), ("emerald", "Emerald")];

    public List<Skin> Skins { get; } = new();
    /// <summary>Every paint kit by id: what the 3D view needs to build a finish.</summary>
    public Dictionary<int, PaintKit> Kits { get; } = new();
    /// <summary>The model of every glove type, by its item number.</summary>
    public Dictionary<int, string> GloveModels { get; } = new();
    /// <summary>Every weapon, knife and glove type with skins, in buy-menu order: (category, key, name).</summary>
    public List<WeaponEntry> Weapons { get; } = new();
    /// <summary>What the sidebar lists: the same, but with one entry for things that belong together (WeaponModels.Shelf).</summary>
    public List<WeaponEntry> Shelves { get; } = new();
    readonly Dictionary<string, string> _rarityText = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The trophies of the Majors by item number.</summary>
    public Dictionary<int, Trophy> Trophies { get; } = new();
    /// <summary>The coins, medals, pins and badges by item number.</summary>
    public Dictionary<int, Coin> Coins { get; } = new();
    /// <summary>What opens below an entry of the sidebar: the events of the trophies, the years of the medals ...</summary>
    public Dictionary<string, List<(string Part, string Name)>> Parts { get; } = new();
    public List<Sticker> Stickers { get; } = new();
    public List<Charm> Charms { get; } = new();
    public List<Agent> Agents { get; } = new();
    public List<Patch> Patches { get; } = new();
    public List<Collection> PatchCollections { get; } = new();
    public List<Collection> StickerCollections { get; } = new();
    public List<Collection> CharmCollections { get; } = new();
    /// <summary>Charms that look exactly like another one (every highlight of an event): their number, and the one that is listed for them.</summary>
    public Dictionary<int, int> CharmTwins { get; } = new();

    public static readonly string[] StickerTypes = ["Paper", "Holo", "Foil", "Glitter", "Gold", "Lenticular", "Embroidered"];
    static readonly Dictionary<string, string> TypeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["holo"] = "Holo", ["foil"] = "Foil", ["gold"] = "Gold", ["glitter"] = "Glitter", ["lenticular"] = "Lenticular", ["embroidered"] = "Embroidered",
    };

    /// <summary>The finish in the sticker's name, e.g. "Aleksib (Gold, Champion)"; else from the material (as cs2data.sticker_type).</summary>
    static string StickerType(string material, string name)
    {
        foreach (Match m in Regex.Matches(name, @"\(([^)]*)\)"))
            foreach (var word in Regex.Split(m.Groups[1].Value, @"[,/]\s*"))
                if (TypeWords.TryGetValue(word.Trim(), out var t)) return t;
        if (name.Length > 0 && (name.Contains(' ') || !name.Contains('_')) && !name.Contains('#')) return "Paper";
        var b = material[(material.LastIndexOf('/') + 1)..].ToLowerInvariant();
        if (TypeWords.TryGetValue(b[(b.LastIndexOf('_') + 1)..], out var s1)) return s1;
        var u = b.IndexOf('_');
        if (u > 0 && TypeWords.TryGetValue(b[..u], out var s2)) return s2;
        return "Paper";
    }

    /// <summary>The game's name for a sticker capsule folder (as cs2data.capsule_label), else the folder made readable.</summary>
    static string CapsuleLabel(string folder, Dictionary<string, string> tokens)
    {
        foreach (var t in new[] { "csgo_crate_sticker_pack_{0}_capsule", "coupon_{0}_sticker_capsule", "csgo_crate_sticker_pack_{0}_short",
                                  "csgo_crate_sticker_pack_{0}" })
            if (tokens.TryGetValue(string.Format(t, folder.ToLowerInvariant()), out var text) && text.Length > 0) return text;
        return Pretty(folder);
    }

    static string Pretty(string folder) =>
        string.Join(' ', folder.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    public Dictionary<string, string> RarityColor { get; } = new();

    public static string RarityLabel(string rarity) => rarity == "default" ? "Stock" : Rarities.FirstOrDefault(r => r.Key == rarity).Label ?? "";

    // items_game rarity -> the stem of the game's names for it (Rarity_Rare_Weapon, Rarity_Rare, Rarity_Rare_Character)
    static readonly Dictionary<string, string> RarityStems = new()
    {
        ["default"] = "Default", ["common"] = "Common", ["uncommon"] = "Uncommon", ["rare"] = "Rare", ["mythical"] = "Mythical",
        ["legendary"] = "Legendary", ["ancient"] = "Ancient", ["immortal"] = "Contraband",
    };

    /// <summary>The game's name for a rarity on this kind of item: knives are "★ Covert", gloves "★ Extraordinary".</summary>
    public string RarityName(string rarity, ItemKind kind)
    {
        if (rarity == "unusual")
            return kind == ItemKind.Gloves ? "★ " + Token("Rarity_Ancient", "Extraordinary") : "★ " + Token("Rarity_Ancient_Weapon", "Covert");
        if (!RarityStems.TryGetValue(rarity, out var stem)) return RarityLabel(rarity);
        return kind switch
        {
            ItemKind.Weapon or ItemKind.Knife => Token($"Rarity_{stem}_Weapon", RarityLabel(rarity)),
            ItemKind.Agent => Token($"Rarity_{stem}_Character", Token($"Rarity_{stem}", RarityLabel(rarity))),
            _ => Token($"Rarity_{stem}", RarityLabel(rarity)),
        };
    }

    string Token(string key, string fallback) => _rarityText.TryGetValue(key, out var t) && t.Length > 0 && t != "UNNAMED" ? t : fallback;

    public static Catalog Build(GameFiles game)
    {
        var cat = new Catalog();
        var itemsText = Kv1.Decode(game.Read("scripts/items/items_game.txt") ?? []);
        // the two big files at the same time
        var readItems = Task.Run(() => Kv1.Parse(itemsText).Block("items_game") ?? new KvBlock());
        // the finishes that exist as items: every skin is in a collection or a drop list as "[paint kit]weapon_class". The game also
        // has inventory pictures for some finishes on weapons that never got them (AWP | Full Stop, Glock-18 | Case Hardened ...)
        var readReleased = Task.Run(() => new HashSet<string>(Regex.Matches(itemsText, @"""\[([A-Za-z0-9_\-]+)\](weapon_[a-z0-9_]+)""")
            .Select(m => m.Groups[1].Value.ToLowerInvariant() + "|" + m.Groups[2].Value.ToLowerInvariant())));
        var lang = Kv1.Parse(Kv1.Decode(game.Read("resource/csgo_english.txt") ?? [])).First ?? new KvBlock();
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in (lang.Block("Tokens") ?? lang.Block("tokens"))?.Entries ?? [])
            if (v is string s) tokens.TryAdd(k, s);
        foreach (var (k, v) in tokens)
            if (k.StartsWith("Rarity_", StringComparison.OrdinalIgnoreCase)) cat._rarityText[k] = v;
        var (items, released) = (readItems.GetAwaiter().GetResult(), readReleased.GetAwaiter().GetResult());
        var readKept = Task.Run(() => { var t = Game.Trophies.Read(items, tokens); return (t, Game.Coins.Read(game, items, tokens, t)); });
        var readPets = Task.Run(() => Pets.Read(game, tokens));
        string Loc(string token, string fallback = "")
        {
            if (string.IsNullOrEmpty(token)) return fallback;
            if (tokens.TryGetValue(token.TrimStart('#'), out var t) && t.Length > 0) return t;
            return token.StartsWith('#') ? fallback : token;
        }

        // rarity colours: rarities -> colour name -> colors -> hex
        var colors = items.Block("colors");
        foreach (var (k, v) in items.Block("rarities")?.Entries ?? [])
            if (v is KvBlock r && colors?.Block(r.Str("color"))?.Str("hex_color") is { Length: > 0 } hex)
                cat.RarityColor[k] = hex;
        foreach (var r in Rarities)
            cat.RarityColor.TryAdd(r.Key, r.Color);
        cat.RarityColor["default"] = "#6a6a6a";

        // weapons: class name -> (defindex, rarity, English name)
        var prefabs = items.Block("prefabs");
        string PrefabRarity(string names, int depth = 0)
        {
            foreach (var n in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (prefabs?.Block(n) is { } p && depth < 8)
                {
                    var r = p.Str("item_rarity");
                    if (r.Length == 0) r = PrefabRarity(p.Str("prefab"), depth + 1);
                    if (r.Length > 0) return r;
                }
            return "";
        }
        string PrefabName(string names, int depth = 0)
        {
            foreach (var n in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (prefabs?.Block(n) is { } p && depth < 8)
                {
                    var r = p.Str("item_name");
                    if (r.Length == 0) r = PrefabName(p.Str("prefab"), depth + 1);
                    if (r.Length > 0) return r;
                }
            return "";
        }
        var weaponDef = new Dictionary<string, (int Def, string Rarity, string Name)>(StringComparer.OrdinalIgnoreCase);
        var gloveDef = new List<(int Def, string Class, string Name)>();
        foreach (var (did, v) in items.Block("items")?.Entries ?? [])
        {
            if (v is not KvBlock item || !int.TryParse(did, out var def)) continue;
            var name = item.Str("name");
            if ((name.StartsWith("weapon_") || name == "item_defuser") && !weaponDef.ContainsKey(name))
            {
                var rarity = item.Str("item_rarity");
                if (rarity.Length == 0) rarity = PrefabRarity(item.Str("prefab"));
                var label = item.Str("item_name");
                if (label.Length == 0) label = PrefabName(item.Str("prefab"));
                // both default knives are called "Knife" in the game: tell them apart as the add-on does
                var shown = name switch { "weapon_knife" => "Knife (CT)", "weapon_knife_t" => "Knife (T)", "weapon_smokegrenade" => Loc(label, name) + " (CT)", _ => Loc(label, name) };
                weaponDef[name] = (def, rarity.Length > 0 ? rarity : "common", shown);
                // no item in the game: it belongs to the bomb while somebody defuses it
                if (name == "item_defuser") weaponDef["item_multimeter"] = (def + SecondLook, weaponDef[name].Rarity, "Multimeter");
                if (name == "weapon_smokegrenade") weaponDef[name + "_t"] = (def + SecondLook, weaponDef[name].Rarity, Loc(label, name) + " (T)");
            }
            // a loose sticker: the game shows it on its backing
            else if (name == "sticker" && item.Str("prefab") == "csgo_tool") weaponDef["item_sticker_backing"] = (def, "common", "Sticker Backing");
            else if (item.Str("prefab") == "hands_paintable")
            {
                gloveDef.Add((def, name, Loc(item.Str("item_name"), name)));
                cat.GloveModels[def] = item.Str("model_player").Replace('\\', '/');
            }
        }

        // agents (as cs2data's index): one per model, the tradable item first (the map-based default agents share models with them)
        var agentModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tradable in new[] { true, false })
            foreach (var (did, v) in items.Block("items")?.Entries ?? [])
            {
                if (v is not KvBlock item || !did.All(char.IsDigit)) continue;
                var model = item.Str("model_player").Replace('\\', '/');
                var prefab = item.Str("prefab");
                if (!model.StartsWith("agents/models/") || prefab is not ("customplayer" or "customplayertradable")) continue;
                if ((prefab == "customplayertradable") != tradable || agentModels.Contains(model) || !game.Exists(model + "_c")) continue;
                var team = item.Block("used_by_classes")?.Entries.Any(e => e.Key == "counter-terrorists") == true ? "ct" : "t";
                var image = item.Str("image_inventory").Replace('\\', '/');
                var rarity = item.Str("item_rarity");
                cat.Agents.Add(new Agent(did, Loc(item.Str("item_name"), item.Str("name")), model,
                    image.Length > 0 ? $"panorama/images/{image}_png.vtex_c" : "", team, rarity.Length > 0 ? rarity : "default"));
                agentModels.Add(model);
            }
        cat.Agents.Sort((a, b) => a.Team != b.Team ? string.CompareOrdinal(a.Team, b.Team)
            : Rank(b.Rarity) != Rank(a.Rarity) ? Rank(b.Rarity).CompareTo(Rank(a.Rarity)) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        // paint kits: id -> (name, has CS2 material, wear range, rarity, English name, glove kit)
        var kits = new Dictionary<int, (string Name, bool Material, double Min, double Max, string Rarity, string Label, bool Glove, string CompMat)>();
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var all = items.Block("paint_kits");
        var dflt = all?.Block("0");
        var kitRarity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in items.Block("paint_kits_rarity")?.Entries ?? [])
            if (v is string s) kitRarity.TryAdd(k, s);
        double Wear(KvBlock kit, string key, double fallback) =>
            double.TryParse(kit.Str(key, dflt?.Str(key) ?? ""), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;
        foreach (var (pidStr, v) in all?.Entries ?? [])
        {
            if (v is not KvBlock kit || !int.TryParse(pidStr, out var pid)) continue;
            var name = kit.Str("name");
            kits[pid] = (name, kit.Str("composite_material_path").Length > 0, Wear(kit, "wear_remap_min", 0.06), Wear(kit, "wear_remap_max", 0.8),
                kitRarity.GetValueOrDefault(name, ""), Loc(kit.Str("description_tag"), ""), kit.Str("vmt_path").Contains("paints_gloves"),
                kit.Str("composite_material_path").Replace('\\', '/'));
            cat.Kits[pid] = new PaintKit(name, kit.Str("composite_material_path").Replace('\\', '/'), kit.Str("use_legacy_model") == "1",
                Path.GetFileNameWithoutExtension(kit.Str("vmt_path").Replace('\\', '/')));
            if (name.Length > 0) byName.TryAdd(name, pid);
        }

        string SkinRarity(string cls, string paint)
        {
            int p = Array.IndexOf(RaritySteps, paint);
            if (p < 0) return paint;
            var weapon = weaponDef.TryGetValue(cls, out var w) ? w.Rarity : "common";
            int wi = Array.IndexOf(RaritySteps, weapon);
            int n = p + (wi >= 0 ? wi : 1) - 1;
            return RaritySteps[Math.Clamp(n, 0, p == 7 ? 7 : 6)];
        }

        var icons = game.Names("vtex_c", IconFolder)
            .Where(n => n.EndsWith("_light_png", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[..^"_light_png".Length].ToLowerInvariant()).ToList();
        var classes = WeaponTable.OrderByDescending(w => w.Class.Length).ToArray();
        var skins = new List<Skin>();
        // each weapon's own look; knives are the gold Rare Special tier, apart from the default CT and T knives
        foreach (var w in WeaponTable)
        {
            if (!weaponDef.TryGetValue(w.Class, out var wd)) continue;
            var rarity = w.Category == "Knives" && w.Key is not ("knife" or "knife_t") ? "unusual" : "default";
            skins.Add(new Skin(w.Key, wd.Name, w.Category, wd.Def, 0, "Vanilla", rarity, Rank(rarity),
                string.Format(BaseIcon, w.Class), 0.0, 1.0));
        }
        foreach (var b in icons)
        {
            foreach (var w in classes)
            {
                if (!b.StartsWith(w.Class + "_") || w.Key is "knife" or "knife_t") continue;
                var kitName = b[(w.Class.Length + 1)..];
                if (!byName.TryGetValue(kitName, out var pid) || !weaponDef.TryGetValue(w.Class, out var wd)) break;
                // guns only: knife finishes come from the knife lists, which name them differently
                if (w.Category != "Knives" && !released.Contains(kitName.ToLowerInvariant() + "|" + w.Class.ToLowerInvariant())) break;
                var kit = kits[pid];
                var knife = w.Category == "Knives";
                var rarity = knife ? "unusual" : SkinRarity(w.Class, kit.Rarity);
                skins.Add(new Skin(w.Key, wd.Name, w.Category, wd.Def, pid, FinishLabel(kit.Label.Length > 0 ? kit.Label : kitName, kitName),
                    rarity, Rank(rarity), $"{IconFolder}/{b}_light_png.vtex_c", kit.Min, kit.Max));
                break;
            }
        }
        foreach (var g in gloveDef)
        {
            var prefix = g.Class.ToLowerInvariant() + "_";
            foreach (var b in icons)
            {
                if (!b.StartsWith(prefix) || !byName.TryGetValue(b[prefix.Length..], out var pid)) continue;
                // the classic glove shader, a newer composite finish, or a composite wrapping a classic material (gloves.glove_finish)
                var k = kits[pid];
                if (!k.Glove && !(k.CompMat.Length > 0 && game.Exists(k.CompMat.EndsWith("_c") ? k.CompMat : k.CompMat + "_c"))
                    && !game.Exists($"gloves/paints/{k.Name}.vcompmat_c")) continue;
                var kit = kits[pid];
                skins.Add(new Skin("glove:" + g.Def, g.Name, "Gloves", g.Def, pid, kit.Label.Length > 0 ? kit.Label : b[prefix.Length..],
                    "unusual", Rank("unusual"), $"{IconFolder}/{b}_light_png.vtex_c", kit.Min, kit.Max));
            }
        }
        var eventByFolder = new Dictionary<string, string>();
        // stickers that can go on a weapon (graffiti left out), newest first
        foreach (var (kid, v) in items.Block("sticker_kits")?.Entries ?? [])
        {
            if (v is not KvBlock kit || !int.TryParse(kid, out var sid)) continue;
            var sewn = kit.Str("patch_material").Trim().Replace('\\', '/');
            if (sewn.Length > 0 && game.Exists($"patches/{sewn}.vmat_c"))
            {
                var cup = kit.Str("tournament_event_id");
                string set = cup.Length > 0 && (tokens.TryGetValue($"csgo_tournament_event_nameshort_{cup}", out var cupName) || tokens.TryGetValue($"csgo_tournament_event_name_{cup}", out cupName)) ? cupName
                    : PatchSets.GetValueOrDefault(sewn.Split('/')[0], "Other Patches");
                cat.Patches.Add(new Patch(sid, Loc(kit.Str("item_name"), kit.Str("name", sewn)), sewn, set, kit.Str("item_rarity"), cup.Length > 0));
            }
            var mat = kit.Str("sticker_material").Trim().Replace('\\', '/');
            if (mat.Length == 0) continue;
            var desc = kit.Str("description_string").ToLowerInvariant();
            if (mat.EndsWith("_graffiti") || desc.Contains("graffiti") || desc.Contains("spray")) continue;
            if (!game.Exists($"stickers/{mat}.vmat_c")) continue;
            var name = Loc(kit.Str("item_name"), kit.Str("name", mat));
            var parts = mat.Split('/');
            var folder = parts.Length > 1 ? parts[0] : "misc";
            if (folder == "community" && parts.Length > 2) folder = parts[1];
            var ev = kit.Str("tournament_event_id");
            string coll = ev.Length > 0 && (tokens.TryGetValue($"csgo_tournament_event_nameshort_{ev}", out var evName)
                                            || tokens.TryGetValue($"csgo_tournament_event_name_{ev}", out evName)) ? evName
                : CapsuleLabel(folder, tokens);
            cat.Stickers.Add(new Sticker(sid, name, mat, StickerType(mat, name), coll, kit.Str("item_rarity"), ev.Length > 0));
            if (ev.Length > 0) eventByFolder.TryAdd(folder.ToLowerInvariant(), coll);
        }
        cat.Stickers.Sort((a, b) => b.Id.CompareTo(a.Id));
        cat.Patches.Sort((a, b) => b.Id.CompareTo(a.Id));
        foreach (var g in cat.Patches.GroupBy(p => p.Collection)) cat.PatchCollections.Add(new Collection(g.Key, g.Any(p => p.Tournament), g.Max(p => p.Id)));
        foreach (var g in cat.Stickers.GroupBy(s => s.Collection))
            cat.StickerCollections.Add(new Collection(g.Key, g.Any(s => s.Tournament), g.Max(s => s.Id)));
        cat.StickerCollections.Sort((a, b) => b.Newest.CompareTo(a.Newest));

        // charms (souvenir highlight charms use their base charm's model); sticker slabs come later
        var kdefs = items.Block("keychain_definitions");
        var kByName = new Dictionary<string, KvBlock>();
        foreach (var (_, v) in kdefs?.Entries ?? [])
            if (v is KvBlock k && k.Str("name").Length > 0) kByName.TryAdd(k.Str("name"), k);
        foreach (var (kid, v) in kdefs?.Entries ?? [])
        {
            if (v is not KvBlock kc || !int.TryParse(kid, out var id)) continue;
            var bse = kByName.GetValueOrDefault(kc.Str("base")) ?? new KvBlock();
            string Get(string key) { var x = kc.Str(key); return (x.Length > 0 ? x : bse.Str(key)).Replace('\\', '/'); }
            var model = Get("pedestal_display_model");
            if (model.Length == 0) continue;
            var rarity = kc.Str("item_rarity");
            if (rarity.Length == 0) rarity = bse.Str("item_rarity");
            var image = Get("image_inventory");
            cat.Charms.Add(new Charm(id, Loc(kc.Str("loc_name"), kc.Str("name")), $"panorama/images/{image}_png.vtex_c", rarity, model,
                model.EndsWith("kc_sticker_display_case.vmdl") ? SlabGroup : CharmGroup(model, image, eventByFolder), Get("keychain_material")));
        }
        foreach (var same in cat.Charms.GroupBy(c => (c.Model, c.Material, c.IconPath)).Where(g => g.Count() > 1).ToList())
        {
            var first = same.MinBy(c => c.Id)!;
            foreach (var c in same.Where(c => c.Id != first.Id)) cat.CharmTwins[c.Id] = first.Id;
        }
        cat.Charms.RemoveAll(c => cat.CharmTwins.ContainsKey(c.Id));
        cat.Charms.Sort((a, b) => b.Id.CompareTo(a.Id));
        foreach (var g in cat.Charms.GroupBy(x => x.Group))
            cat.CharmCollections.Add(new Collection(g.Key, false, g.Max(x => x.Id)));
        cat.CharmCollections.Sort((a, b) => b.Newest.CompareTo(a.Newest));

        // knife finishes exist twice (the old CS:GO kit and the knife's own kit): keep the one with a CS2 material
        foreach (var grp in skins.GroupBy(s => (s.WeaponKey, s.Name)))
            cat.Skins.Add(grp.OrderByDescending(s => kits[s.PaintIndex].Material).ThenByDescending(s => s.PaintIndex).First());
        foreach (var w in WeaponTable)
            if (cat.Skins.FirstOrDefault(s => s.WeaponKey == w.Key) is { } first)
                cat.Weapons.Add(new WeaponEntry(w.Category, w.Key, first.WeaponName, string.Format(BaseIcon, w.Class)));
        foreach (var g in cat.Skins.Where(s => s.IsGloves).GroupBy(s => s.WeaponKey).OrderBy(g => g.First().WeaponName))
            cat.Weapons.Add(new WeaponEntry("Gloves", g.Key, g.First().WeaponName, g.OrderBy(s => s.PaintIndex).First().IconPath));
        foreach (var shelf in cat.Weapons.GroupBy(w => WeaponModels.Shelf(w.Key)))
            cat.Shelves.Add(shelf.First() with { Key = shelf.Key, Name = shelf.Key == WeaponModels.Grenades ? "Grenades" : shelf.First().Name });
        void Keep(string shelf, string part, string partName)
        {
            if (part.Length == 0) return;
            var list = cat.Parts.TryGetValue(shelf, out var l) ? l : cat.Parts[shelf] = [];
            if (!list.Contains((part, partName))) list.Add((part, partName));
        }
        var pets = readPets.GetAwaiter().GetResult();
        foreach (var (n, p) in pets.Index())
        {
            var shelf = p.Part;
            var title = Pets.Breeds.First(b => shelf.EndsWith("/" + b.Key)).Name;
            cat.Skins.Add(new Skin(p.Key, p.Name, "Misc", p.Id, 0, p.Label, "default", 0, p.Picture, 0, 1)
                { Order = n + 1, Shelf = shelf, Top = p.Label, Search = $"{p.Name} {title} chicken hen pullet animal bird pet {(shelf.EndsWith("young") ? "baby chick egg" : "young")}".ToLowerInvariant() });
            if (cat.Shelves.All(s => s.Key != shelf)) cat.Shelves.Add(new WeaponEntry("Misc", shelf, title, p.Picture));
        }
        var (trophies, coins) = readKept.GetAwaiter().GetResult();
        foreach (var (n, t) in trophies.Index())
        {
            cat.Trophies[t.Id] = t;
            Keep(Game.Trophies.Shelf, t.Part, t.Label);
            cat.Skins.Add(new Skin(t.Key, t.Name, "Misc", t.Id, 0, t.Label, "default", 0, t.IconPath, 0, 1)
                { Order = pets.Count + n + 1, Shelf = Game.Trophies.Shelf, Part = t.Part, Top = t.Place, Search = $"{t.Name} trophy major cup {t.About} {string.Join(' ', t.Lines)}".ToLowerInvariant() });
            if (n == 0) cat.Shelves.Add(new WeaponEntry("Misc", Game.Trophies.Shelf, "Tournament Trophies", t.IconPath));
        }
        foreach (var (n, c) in coins.Index())
        {
            cat.Coins[c.Id] = c;
            Keep(c.Shelf, c.Part, c.GroupName);
            var shelf = Game.Coins.Shelves.First(s => s.Key == c.Shelf).Name;
            cat.Skins.Add(new Skin(c.Key, c.Name, "Misc", c.Id, 0, c.Label, "default", 0, c.IconPath, 0, 1)
                { Order = pets.Count + trophies.Count + n + 1, Shelf = c.Shelf, Part = c.Part, Top = c.Top, Search = $"{c.Name} {c.Top} {c.GroupName} {shelf} coin".ToLowerInvariant() });
            if (cat.Shelves.All(s => s.Key != c.Shelf)) cat.Shelves.Add(new WeaponEntry("Misc", c.Shelf, shelf, c.IconPath));
        }
        for (int i = 0; i < cat.Skins.Count; i++)
            if (cat.Skins[i] is { Category: "Misc" } k) cat.Skins[i] = k with { Set = SetOf(k.Shelf.Length > 0 ? k.Shelf : WeaponModels.Shelf(k.WeaponKey)) };
        for (int i = 0; i < cat.Shelves.Count; i++)
            if (cat.Shelves[i].Category == "Misc") cat.Shelves[i] = cat.Shelves[i] with { Set = SetOf(cat.Shelves[i].Key) };
        cat.Skins.Sort((a, b) => b.RarityRank != a.RarityRank ? b.RarityRank.CompareTo(a.RarityRank) : a.Order != b.Order ? a.Order.CompareTo(b.Order)
            : string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase));
        return cat;
    }

    /// <summary>Sticker slabs hold a sticker, picked after the slab.</summary>
    public const string SlabGroup = "Sticker Slab";

    // short event folders of the souvenir highlight charms that differ from the sticker folders
    static readonly Dictionary<string, string> CharmEventFolders = new() { ["bud2025"] = "budapest2025", ["aus2025"] = "austin2025" };

    /// <summary>The charm's collection, from the folder of its model: an event's highlights, Dr. Boom, the weapon charms or Missing Link.</summary>
    static string CharmGroup(string model, string image, Dictionary<string, string> eventByFolder)
    {
        var parts = model.ToLowerInvariant().Split('/');
        var folder = parts.Length > 2 ? parts[2] : "";
        switch (folder)
        {
            case "drboom": return "Dr. Boom";
            case "weapon_1": return "Weapon Charms";
            case "missinglink": return "Missing Link";
            case "workshop_blanks": return image.Contains("community") ? "Missing Link Community" : "Missing Link";
        }
        var key = CharmEventFolders.GetValueOrDefault(folder, folder);
        foreach (var f in new[] { folder, key })
            if (eventByFolder.TryGetValue(f, out var ev)) return ev + " Highlights";
        var m = Regex.Match(folder, @"^([a-z]+)(\d{4})$");
        return m.Success ? $"{char.ToUpperInvariant(m.Groups[1].Value[0])}{m.Groups[1].Value[1..]} {m.Groups[2].Value} Highlights" : Pretty(folder);
    }

    static int Rank(string rarity) => Array.FindIndex(Rarities, r => r.Key == rarity) + 1;

    static string FinishLabel(string name, string kit)
    {
        var k = kit.ToLowerInvariant();
        var m = Regex.Match(k, @"phase_?(\d)");
        if (m.Success) return $"{name} (Phase {m.Groups[1].Value})";
        if (name.Contains("Doppler", StringComparison.OrdinalIgnoreCase))
            foreach (var (key, label) in Gems)
                if (k.Contains(key)) return $"{name} ({label})";
        return name;
    }
}
