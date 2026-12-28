using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>How a part of the scene looks. Textures are named by their key in the scene's texture list ("" = the default).</summary>
public sealed class MaterialData
{
    public string Path = "";
    public string Color = "", Surface = "", Normal = "", Occlusion = "", Glitter = "", Mask = "";
    public int Bake = -1;                       // the skin baked for it (colour and surface come from there)
    public Vector4 Tint = new(1, 1, 1, 0);
    public Vector4 Sfx, Irid = new(0, 1, 0, 1), Mode, Sheen;
    public bool Translucent, TwoSided, Hidden, TakesStickers, BakedOcclusion;
    public int Special;                         // 1: the StatTrak digits, 2: the name tag with its text, 3: the sticker slab with its label, 4: the bomb's lamp, 5: a flame, 6: only its front, 7: printed text that glows, 8: solid glass, 9: a clear coat of glass, 10: light of its own where the mask is, 11: only its light is added, 12: a glow that is added, 13: a hologram
    public int Weather;                         // 0 weapon, 1 gloves and sleeves, 2 with bare skin in it (Text is where)
    public string Text = "";                    // the printed text (Special 3), the lamp's mask (Special 4), an agent's bare skin (Weather 2)
    public float[] Lamp = [];                   // Special 4: how bright the bomb's lamp is for its attribute from 0 to 1; 7 and 10: how bright it is
    /// <summary>What a part that isn't metal reflects straight on: 2 % on weapons (IOR 1.33), 4 % on everything else.</summary>
    public float Reflects = 0.04f;
    /// <summary>g_flMetalnessTransitionBias: how fast the matt colour goes where a sticker is partly metal.</summary>
    public float MetalBias = 1;
    public string TintMask = "", Detail = "";   // where the tint is, and a brushed pattern over the colour (Part: how strong, its scale)
    public Vector3 Part = new(0, 1, 1);
    /// <summary>Its light is only added to what is behind it: glitter, flames, glowing text.</summary>
    public bool Adds => Special is 5 or 7 or 11 or 12;
    public Vector4 Tile = new(1, 1, 0, 0);      // how often the textures repeat, and where they begin
    public Vector4 Glow;                        // Special 7: the colour of the text, 10: that of the light and how much of the surface's colour is in it
    public CharmLook? Charm;                    // a charm's own material
    public PatchPlace[] Patches = [];           // where patches go on an agent's clothes
    public string Gloss = "";                   // roughness along and across, for hair, skin and shiny cloth of agents
    public EyeLook? Eyes;
    public PlumeLook? Plume;                    // a chicken's feathers

    /// <summary>The same surface without what changes with the view: pearlescence, glitter, iridescence.</summary>
    public MaterialData WithoutEffects()
    {
        var m = (MaterialData)MemberwiseClone();
        (m.Sfx, m.Irid, m.Glitter) = (default, new(0, 1, 0, 1), "");
        return m;
    }
}

/// <summary>A place for a patch on an agent's clothes (the material's g_vPatch0Offset and the values beside it). Picture and Backing are the
/// textures once a patch is on it.</summary>
public sealed record PatchPlace(int Slot, Vector2 Offset, float Scale, float Squash, float Rotation, float BackScale, string BackPath)
{
    public string Picture { get; init; } = "";
    public string Backing { get; init; } = "";
}

/// <summary>An agent's eyes: balls the character shader draws into the face where the mask is. Angles in radians.</summary>
public sealed record EyeLook(string Picture, string Mask, float Radius, float Iris, float Pupil, float Hue, float Saturation, float OutLeft, float OutRight);

/// <summary>One drawing of a bake: a program, what it reads and how many textures it fills.</summary>
public sealed class BakeStage
{
    public string Program = "", Fragment = "";
    public string[] Samplers = [];
    public string[] Textures = [];              // one key per sampler, "" if the finish has none, "@0.1": output 1 of stage 0
    public Vector4[] Params = [], Xf = [], Colors = [];
    public Vector2 Remap = new(0, 1);
    public bool[] Outputs = [true, false];      // colour (sRGB) or data
    public int Size = 2048;
}

/// <summary>A finish on one material: the compositor's inputs. The last stage fills colour, surface and, for gloves, the normals.</summary>
public sealed class BakeData
{
    public List<BakeStage> Stages = new();
    public bool Glove;                          // wears with the gloves' float, not with the weapon's
}

public enum DrawGroup { Weapon, Arms, Gloves, StatTrak, NameTag, Charm, Shell, Kit, Tool, WireBlue, WireGreen1, WireYellow, WireGreen2 }

/// <summary>A mesh with its materials. Bones: the pose bones its vertices follow (none: it stands still).</summary>
public sealed class DrawData
{
    public MeshData Mesh = new();
    public List<MaterialData> Materials = new();        // one per mesh part
    public DrawGroup Group;
    public bool Skinned;
    /// <summary>For skinned meshes: the pose bone of every mesh bone and the inverse of its rest place.</summary>
    public int[] PoseBones = [];
    public Matrix4x4[] InverseBind = [];
}

/// <summary>Everything the renderer needs for one item, made on a worker thread.</summary>
public sealed class SceneData
{
    public string Key = "";
    public List<DrawData> Draws = new();
    public List<BakeData> Bakes = new();
    public Dictionary<string, TextureData> Textures = new();
    public Vector3 Min, Max;
    /// <summary>How far a chicken's hat goes above its head.</summary>
    public float Above;
    public GunSide? Side;                       // what a charm rests on
    public CharmPlaces Charms = new();          // where a charm can hang
    public Viewmodel? Viewmodel;
    public (FireStrip Flames, FireStrip Blue)? Fire;        // the molotov's, in first person
    public EffectSet? Effects;                  // what firing it sets off, in first person
    /// <summary>The weapon mesh stickers are placed on, for picking.</summary>
    public StickerSurface? Surface;
    public DrawData? StickerMesh => Draws.FirstOrDefault(d => d.Materials.Any(m => m.TakesStickers));
}

/// <summary>A sticker's look: its textures and material values (see StickerFragment).</summary>
public sealed class StickerData
{
    public int Id;
    public string[] Textures = [];              // sticker, normal, sfx, spectrum, glitter, scratches
    public Vector4[] Values = [];
    public Dictionary<string, TextureData> Data = new();
    public bool Glitters => Values.Length > 3 && Values[3].X > 0.5f;
}

/// <summary>A sticker on the weapon: centre on the second UV map (V down), scale, rotation in degrees.</summary>
public readonly record struct StickerPlace(int Id, float X, float Y, float Scale, float Rotation, float Wear);

/// <summary>An outline on the weapon: look 1 free slot, 2 pointed at, 3 selected; handle 1 shown, 2 pointed at.</summary>
public readonly record struct OutlinePlace(float X, float Y, float Scale, float Rotation, int Look, int Handle);
