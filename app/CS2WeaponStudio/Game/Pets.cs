using System.Text.RegularExpressions;

namespace CS2WeaponStudio.Game;

/// <summary>A chicken, a chick, an egg or what belongs to them. Breed: its entry below "Chickens" in the sidebar; Look: the model's material group.</summary>
public sealed record Pet(string Breed, int Look, int Id, string Name, string Label, string Model)
{
    public string Key => $"pet:{Breed}:{Look}";
    public string Part => $"{Pets.Shelf}/{(Pets.Grows(Key) ? Breed : "young")}";
    /// <summary>Its picture: one of our own, the game only has some of the feed.</summary>
    public string Picture => Breed == "feed" ? $"panorama/images/econ/pets/chicken_feed_bag_{Look}_png.vtex_c" : $"previews/pet_{Breed}_{Look}|";
}

/// <summary>The chickens of the game: those that walk around on some maps, and the breeds one can raise (pets.py in the add-on does the same).</summary>
public static partial class Pets
{
    public const string Shelf = "chickens";
    /// <summary>The numbers of the game's life stages.</summary>
    public const int Egg = 0, Chick = 1, Pullet = 2, Hen = 3;
    /// <summary>How large each of them is; all animations are made for a hen (client.dll).</summary>
    public static readonly float[] Sizes = [1, 0.25f, 0.6f, 1];
    /// <summary>Their numbers in our lists; the egg and the feed are items of the game.</summary>
    const int First = 200000, EggItem = 4948, FeedItem = 4949;

    public static readonly (string Key, string Name)[] Breeds = [("map", "Map Chickens"), ("catalana", "Catalana"), ("silkie", "Silkie"), ("polish", "Polish"), ("young", "Eggs and Chicks")];

    public static bool Is(string key) => key.StartsWith("pet:");
    public static string BreedOf(string key) => key.Split(':') is [_, var b, ..] ? b : "";
    public static int LookOf(string key) => key.Split(':') is [_, _, var n] && int.TryParse(n, out var i) ? i : 0;
    /// <summary>It is there as a young and as a grown-up chicken.</summary>
    public static bool Grows(string key) => BreedOf(key) is "map" or "catalana" or "silkie" or "polish";
    /// <summary>An agent can have it in the hands; the hatching egg and the feed have no such animations.</summary>
    public static bool IsHeld(string key) => Grows(key) || BreedOf(key) is "chick" or "egg";
    /// <summary>It moves: everything but the bag of feed.</summary>
    public static bool Moves(string key) => Is(key) && BreedOf(key) != "feed";
    /// <summary>No two of them look the same: the game rolls the build and the shade of the colours for each.</summary>
    public static bool Varies(string key) => Moves(key);
    public static int StageOf(string key, bool young) => Grows(key) ? young ? Pullet : Hen : BreedOf(key) == "egg" ? Egg : Chick;

    /// <summary>What a chicken can wear in the game's photo booth, in its order (pet_photo_tag.vts); a hat is counted from 1 in our settings.</summary>
    public static readonly (string Key, string Name)[] Hats =
    [
        ("helmet", "Helmet"), ("armor_helmet", "Armor Helmet"), ("alien", "Alien"), ("banana", "Banana"), ("glasses", "Glasses"), ("nose_glasses", "Nose Glasses"), ("party", "Party Hat"), ("sprout", "Sprout"),
        ("top_hat", "Top Hat"), ("wizard_hat", "Wizard Hat"),
    ];
    public static string HatModel(string hat) => $"models/photobooth/silly_hats/{hat}.vmdl";
    /// <summary>The place on the head it hangs on (popup_pet_photobooth.vts).</summary>
    public static string HatPlace(string hat) => hat.Contains("glasses") ? "eyewear_attach" : "head_attach";
    /// <summary>How large it is on a bird of each age, on top of the bird's own size.</summary>
    public static readonly float[] HatSizes = [1, 1, 0.43f, 0.55f];
    public static bool Wears(string key) => Grows(key) || BreedOf(key) == "chick";

    /// <summary>The sound the game's code plays with the clips that have none of their own.</summary>
    public static string Sound(string kind, int stage) => (kind, stage) switch
    {
        ("idle", Chick) => "Chicken.Idle.Chick", ("idle", Pullet) => "Chicken.Idle.Pullet", ("idle", Hen) => "Chicken.Idle",
        ("panic", Chick) => "Chicken.Panic.Chick", ("panic", _) => "Chicken.Panic", ("fly", _) => "Chicken.FlapWings", _ => "",
    };

    static readonly Dictionary<string, string> Models = new()
    {
        ["map"] = "models/chicken/chicken.vmdl", ["catalana"] = "models/chicken/chicken.vmdl", ["silkie"] = "models/chicken/chicken_silkie.vmdl", ["polish"] = "models/chicken/chicken_polish.vmdl",
        ["chick"] = "models/chicken/chick.vmdl", ["egg"] = "models/chicken/egg_pristine.vmdl", ["hatch"] = "models/chicken/chick.vmdl", ["feed"] = "models/chicken_feed/chicken_feed_bag.vmdl",
    };
    public const string Shell = "models/chicken/chicknegg.vmdl";
    public static string? Model(string key) => Models.GetValueOrDefault(BreedOf(key));

    // colours whose file name reads badly
    static readonly Dictionary<string, string> Colours = new()
    {
        ["black_white_head"] = "Black with White Head", ["yellow_and_red"] = "Yellow and Red", ["light_blue_and_red"] = "Light Blue and Red", ["black_with_red_head"] = "Black with Red Head",
        ["blue_and_light_orange"] = "Blue and Light Orange", ["orange_blue_neck"] = "Orange with Blue Neck", ["yellow_red_gradient"] = "Yellow to Red", ["blue_with_red_beard"] = "Blue with Red Beard",
        ["aqua_with_yellow"] = "Aqua with Yellow", ["black_with_white_head"] = "Black with White Head", ["white_with_black_wing_tips"] = "White with Black Wing Tips",
        ["brown_with_black_wing_tips"] = "Brown with Black Wing Tips", ["white_black_head_color"] = "White with Black Head", ["green_with_red_head"] = "Green with Red Head",
        ["blue_yellow"] = "Blue and Yellow", ["orange_white_blue"] = "Orange, White and Blue", ["orange_with_black_stripes"] = "Orange with Black Stripes",
    };

    [GeneratedRegex("^chicken_(catalana?|silkie|polish)_")]
    private static partial Regex Stem();

    /// <summary>The number with which each looks most like it was painted (--pet-looks finds them); with others the game shifts the colours, so that a pink one can be blue.</summary>
    public static int OwnLook(string key) => OwnLooks.GetValueOrDefault(key.Length > 4 ? key[4..] : "");
    static readonly Dictionary<string, int> OwnLooks = new()
    {
        ["catalana:4"] = 712, ["catalana:5"] = 683, ["catalana:6"] = 496, ["catalana:7"] = 490, ["catalana:8"] = 184, ["catalana:9"] = 434, ["catalana:10"] = 160, ["catalana:11"] = 184, ["catalana:12"] = 836, ["catalana:13"] = 836,
        ["chick:0"] = 931, ["egg:0"] = 104, ["hatch:0"] = 931, ["map:1"] = 434, ["map:2"] = 771, ["map:3"] = 431,
        ["polish:1"] = 287, ["polish:2"] = 176, ["polish:3"] = 426, ["polish:4"] = 103, ["polish:5"] = 440, ["polish:6"] = 67, ["polish:7"] = 839, ["polish:8"] = 708, ["polish:9"] = 103, ["polish:10"] = 363, ["polish:11"] = 718, ["polish:12"] = 206,
        ["silkie:1"] = 403, ["silkie:2"] = 842, ["silkie:3"] = 1000, ["silkie:4"] = 591, ["silkie:5"] = 82, ["silkie:6"] = 631, ["silkie:7"] = 743, ["silkie:8"] = 753, ["silkie:9"] = 303,
    };

    /// <summary>The mesh of a bag: the model has all three.</summary>
    public static string? MeshOf(string key) => BreedOf(key) == "feed" ? LookOf(key) switch { 1 => "chick_feed_bag", 2 => "poult_feed_bag", _ => "chicken_feed_bag" } : null;

    static string Colour(string material)
    {
        var s = Stem().Replace(Path.GetFileNameWithoutExtension(material), "");
        return Colours.TryGetValue(s, out var known) ? known : string.Join(' ', s.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    /// <summary>Everything the game has of them, in the order of the list. The colours are the material groups of the models: "default" is one of them again. A
    /// chicken of a map only gets the first three, a raised Catalana only the others.</summary>
    public static List<Pet> Read(GameFiles game, Dictionary<string, string> tokens)
    {
        var o = new List<Pet>();
        if (!game.Exists("models/chicken/chicken_silkie.vmdl_c")) return o;            // a game from before the chickens
        string Loc(string token, string fallback) => tokens.TryGetValue(token, out var t) && t.Length > 0 ? t : fallback;
        for (int b = 0; b < 4; b++)
        {
            var (breed, title) = Breeds[b];
            foreach (var (group, materials) in View3D.GameModel.Groups(game, Models[breed]))
            {
                if (!int.TryParse(group, out var n) || materials.Length == 0 || breed == "map" && n > 3 || breed == "catalana" && n <= 3) continue;
                var colour = Colour(materials[0]);
                o.Add(new Pet(breed, n, First + b * 100 + n, $"{(breed == "map" ? "Map Chicken" : title)} ({colour})", colour, Models[breed]));
            }
        }
        o.Add(new Pet("egg", 0, EggItem, Loc("CSGO_Tool_Chicken_Egg", "Chicken Egg"), "Egg", Models["egg"]));
        o.Add(new Pet("hatch", 0, First + 401, "Hatching Egg", "Egg and chick", Models["hatch"]));
        o.Add(new Pet("chick", 0, First + 400, "Chick", "Baby chicken", Models["chick"]));
        // three sizes in one model, each for one age
        if (game.Exists(Models["feed"] + "_c"))
            foreach (var (n, who) in new[] { (1, "Chicks"), (2, "Pullets"), (3, "Hens") }) o.Add(new Pet("feed", n, n == 1 ? FeedItem : First + 400 + n, $"Chicken Feed (for {who})", $"For {who.ToLowerInvariant()}", Models["feed"]));
        return o;
    }
}
