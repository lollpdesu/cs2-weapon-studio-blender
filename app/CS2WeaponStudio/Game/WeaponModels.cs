namespace CS2WeaponStudio.Game;

/// <summary>Where each weapon's model lies in the game files and the order its sticker slots are shown in (the add-on's
/// weapon_list.py and weapon_slots.py).</summary>
public static class WeaponModels
{
    public static IEnumerable<string> Keys => Folders.Keys;
    static readonly Dictionary<string, string> Folders = new()
    {
        ["cz75a"] = "cz75a", ["deagle"] = "deagle", ["elite"] = "elite", ["fiveseven"] = "fiveseven", ["glock"] = "glock18", ["hkp2000"] = "hkp2000",
        ["p250"] = "p250", ["revolver"] = "revolver", ["tec9"] = "tec9", ["usp_silencer"] = "usp_silencer", ["taser"] = "taser", ["mac10"] = "mac10",
        ["mp5sd"] = "mp5sd", ["mp7"] = "mp7", ["mp9"] = "mp9", ["bizon"] = "bizon", ["p90"] = "p90", ["ump45"] = "ump45", ["ak47"] = "ak47",
        ["aug"] = "aug", ["awp"] = "awp", ["famas"] = "famas", ["g3sg1"] = "g3sg1", ["galilar"] = "galilar", ["m4a1_silencer"] = "m4a1_silencer",
        ["m4a4"] = "m4a4", ["scar20"] = "scar20", ["sg556"] = "sg556", ["ssg08"] = "ssg08", ["m249"] = "m249", ["mag7"] = "mag7", ["negev"] = "negev",
        ["nova"] = "nova", ["sawedoff"] = "sawedoff", ["xm1014"] = "xm1014", ["knife"] = "knife/knife_default_ct",
        ["knife_t"] = "knife/knife_default_t", ["bayonet"] = "knife/knife_bayonet", ["knife_survival_bowie"] = "knife/knife_bowie",
        ["knife_butterfly"] = "knife/knife_butterfly", ["knife_css"] = "knife/knife_css", ["knife_falchion"] = "knife/knife_falchion",
        ["knife_flip"] = "knife/knife_flip", ["knife_gut"] = "knife/knife_gut", ["knife_tactical"] = "knife/knife_tactical",
        ["knife_karambit"] = "knife/knife_karambit", ["knife_kukri"] = "knife/knife_kukri", ["knife_m9_bayonet"] = "knife/knife_m9",
        ["knife_gypsy_jackknife"] = "knife/knife_navaja", ["knife_outdoor"] = "knife/knife_outdoor", ["knife_cord"] = "knife/knife_cord",
        ["knife_push"] = "knife/knife_push", ["knife_skeleton"] = "knife/knife_skeleton", ["knife_stiletto"] = "knife/knife_stiletto",
        ["knife_canis"] = "knife/knife_canis", ["knife_widowmaker"] = "knife/knife_talon", ["knife_ursus"] = "knife/knife_ursus",
        ["hegrenade"] = "grenade/hegrenade", ["flashbang"] = "grenade/flashbang", ["smokegrenade"] = "grenade/smokegrenade", ["smokegrenade_t"] = "grenade/smokegrenade", ["decoy"] = "grenade/decoy",
        ["molotov"] = "grenade/molotov", ["incgrenade"] = "grenade/incendiary", ["c4"] = "c4", ["healthshot"] = "healthshot", ["defuser"] = "defuser", ["multimeter"] = "multimeter",
        [Backing] = Backing,
    };

    /// <summary>Reload parts that lie next to the gun in the rest pose, by the bones they hang on.</summary>
    static readonly Dictionary<string, string[]> LooseParts = new()
    {
        ["revolver"] = ["loader_handle", "loader_holder"],
        ["nova"] = ["shell"],
        ["xm1014"] = ["shell1", "shell2", "shell3", "shell4"],
        ["molotov"] = ["lighter", "lighter_flame", "lighter_hinge", "lighter_lever"],           // the other hand holds it in first person
    };

    // Slot 1 = the best place, by the community guide of pinkxzy; the numbers are the game's slot indices (CS2 model, legacy model)
    static readonly Dictionary<string, (int[] Hd, int[] Legacy)> SlotOrder = new()
    {
        ["ak47"] = ([3, 0, 1, 2], [3, 0, 1, 2]),
        ["aug"] = ([2, 4, 1, 0], [2, 4, 1, 0]),
        ["awp"] = ([3, 2, 1, 0], [3, 2, 4, 0]),
        ["bizon"] = ([0, 2, 1, 3], [0, 2, 1, 3]),
        ["cz75a"] = ([4, 0, 1, 3], [2, 5, 4, 3]),
        ["deagle"] = ([1, 3, 2, 4], [1, 3, 2, 0]),
        ["elite"] = ([1, 2, 3, 0], [1, 2, 3, 0]),
        ["famas"] = ([2, 3, 0, 4], [2, 3, 5, 4]),
        ["fiveseven"] = ([0, 4, 5, 3], [4, 5, 6, 3]),
        ["g3sg1"] = ([4, 1, 3, 2, 0], [4, 1, 3, 2, 0]),
        ["galilar"] = ([0, 1, 2, 3], [0, 1, 2, 3]),
        ["glock"] = ([0, 2, 1, 3], [4, 2, 1, 3]),
        ["hkp2000"] = ([0, 5, 4, 3], [4, 2, 1, 3]),
        ["m249"] = ([1, 2, 0, 3], [1, 2, 0, 3]),
        ["m4a1_silencer"] = ([1, 2, 0, 3, 4], [1, 2, 0, 3, 4]),
        ["m4a4"] = ([2, 0, 1, 3], [6, 4, 5, 3]),
        ["mac10"] = ([0, 2, 3, 4], [0, 2, 3, 1]),
        ["mag7"] = ([1, 0, 2, 3], [1, 0, 2, 3]),
        ["mp5sd"] = ([4, 3, 2, 1, 0, 5], [4, 5, 6, 1, 0, 7]),
        ["mp7"] = ([0, 4, 1, 5], [1, 4, 0, 5]),
        ["mp9"] = ([0, 2, 1, 3], [0, 2, 1, 4]),
        ["negev"] = ([0, 1, 2, 3], [0, 1, 2, 3]),
        ["nova"] = ([1, 2, 3, 4], [1, 2, 3, 4]),
        ["p250"] = ([0, 5, 4, 3], [4, 6, 5, 3]),
        ["p90"] = ([1, 4, 0, 2], [1, 4, 0, 2]),
        ["revolver"] = ([1, 2, 0, 3, 4], [1, 2, 0, 3, 4]),
        ["sawedoff"] = ([0, 1, 2, 4], [0, 1, 2, 4]),
        ["scar20"] = ([2, 3, 1, 0], [2, 3, 1, 0]),
        ["sg556"] = ([2, 1, 0, 3], [2, 1, 0, 3]),
        ["ssg08"] = ([2, 3, 1, 0], [2, 3, 1, 0]),
        ["tec9"] = ([0, 1, 2, 3], [0, 1, 4, 3]),
        ["ump45"] = ([3, 2, 1, 0], [3, 2, 1, 0]),
        ["usp_silencer"] = ([1, 3, 2, 4, 0], [1, 3, 2, 4, 0]),
        ["xm1014"] = ([0, 1, 2, 4], [0, 1, 2, 4]),
        // the guide leaves these two out: the game's own order
        ["taser"] = ([0, 1, 2, 3, 4], []),
        ["c4"] = ([0, 1, 2, 3], []),
        [Backing] = ([0], []),
    };

    public static string? Folder(string key) => Folders.GetValueOrDefault(key);
    /// <summary>The parts a model leaves out. held: in first person, where some of them have their hand.</summary>
    public static string[] Loose(string key, bool held = false) => held && key == "molotov" ? [] : LooseParts.GetValueOrDefault(key) ?? [];
    /// <summary>The smoke has a look for each side: the material it shows instead of the model's plain one.</summary>
    public static string Look(string key, string material) => !key.StartsWith("smokegrenade") ? material
        : material.Replace("/weapon_smokegrenade.vmat", key == "smokegrenade_t" ? "/weapon_smokegrenade_t.vmat" : "/weapon_smokegrenade_ct.vmat");
    public static bool IsGrenade(string key) => Folders.GetValueOrDefault(key, "").StartsWith("grenade/");
    public static bool IsUtility(string key) => key is "c4" or "healthshot" or "defuser" or "multimeter" or Backing || IsGrenade(key) || IsKept(key) || Pets.Is(key);
    /// <summary>A trophy, coin, medal or pin: something for the shelf, not for the hands.</summary>
    public static bool IsKept(string key) => key.StartsWith("trophy:") || key.StartsWith("coin:");
    /// <summary>The entry of the sidebar an item is found under: the grenades share one, and the multimeter is with the defuse kit (trophies and coins: Skin.Shelf).</summary>
    public static string Shelf(string key) => IsGrenade(key) ? Grenades : key == "multimeter" ? "defuser" : key;
    public const string Grenades = "grenades";
    /// <summary>The card the game shows a loose sticker on. Its material is that of a gun, with one sticker over all of it.</summary>
    public const string Backing = "sticker_backing";
    /// <summary>What defuses the bomb is no weapon: there are no animations with it, it comes along with those that defuse. Nobody carries a trophy.</summary>
    public static bool IsHeld(string key) => Pets.Is(key) ? Pets.IsHeld(key) : key is not ("defuser" or "multimeter" or Backing) && !IsKept(key) && !KeptShelves.Contains(key.Split('/')[0]);
    static readonly HashSet<string> KeptShelves = [Trophies.Shelf, .. Coins.Shelves.Select(s => s.Key)];
    public static bool OneModel(string key) => key == "taser" || IsUtility(key) || Folders.GetValueOrDefault(key, "").StartsWith("knife/");
    public static bool TakesStickers(string key) => SlotOrder.ContainsKey(key);
    /// <summary>What takes stickers takes a charm: every gun, the Zeus and the bomb, but not the backing of a loose sticker.</summary>
    public static bool TakesCharm(string key) => TakesStickers(key) && key != Backing;

    /// <summary>The weapon's model file (not its magazine).</summary>
    public static string? ModelPath(GameFiles game, string key)
    {
        if (Pets.Is(key)) return Pets.Model(key);
        if (Folder(key) is not { } folder) return null;
        var dir = "weapons/models/" + folder;
        if (key == "defuser") return dir + "/defuser.vmdl";
        if (key == "multimeter") return View3D.Defusing.Meter;
        if (key == Backing) return "models/inventory_items/sticker_inspect_2.vmdl";
        var name = game.Names("vmdl_c", dir).Where(n => n.StartsWith("weapon_") && !n.EndsWith("_mag")).Order(StringComparer.Ordinal).FirstOrDefault();
        return name == null ? null : $"{dir}/{name}.vmdl";
    }

    /// <summary>The slots the game offers on a model, Slot 1 (the best place) first; slots it adds later follow in its order.</summary>
    public static List<T> Ordered<T>(string key, bool legacy, IEnumerable<T> slots, Func<T, int> index)
    {
        var order = SlotOrder.TryGetValue(key, out var o) ? legacy ? o.Legacy : o.Hd : [];
        return slots.OrderBy(s => Array.IndexOf(order, index(s)) is >= 0 and var i ? i : 1000 + index(s)).ToList();
    }
}
