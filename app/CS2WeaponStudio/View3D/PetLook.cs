using System.Numerics;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>What the character shader does to the colours of a chicken (F_ENABLE_ADJUSTMENTS): hue, saturation, contrast and brightness where the tint mask is, a face drawn
/// over it, and a shimmer by the angle (F_IRIDESCENCE).</summary>
public sealed class PlumeLook
{
    /// <summary>Hue shift (radians), saturation, contrast, brightness: of the colour, and of the face.</summary>
    public Vector4 Colour = new(0, 1, 1, 1), Face = new(0, 1, 1, 1);
    public Vector4 FaceTile = new(1, 1, 0, 0);
    /// <summary>How much of the face, and where: 0 everywhere, 1 in the mask, 2 outside of it.</summary>
    public float FaceAmount;
    public int FaceWhere;
    public string Mask = "", FaceTexture = "", Shimmer = "";
    /// <summary>The shimmer: how strong, how fast it changes with the angle, its first hue.</summary>
    public Vector3 Irid;
}

public sealed partial class SceneLoader
{
    /// <summary>A chicken, a chick or an egg, by itself or in the agent's hands.</summary>
    void Animal(SceneData scene, SceneRequest r, CancellationToken ct)
    {
        var path = Pets.Model(r.WeaponKey) ?? throw new FileNotFoundException("no model for " + r.WeaponKey);
        var model = Model(path);
        bool alone = r.IsPetAlone;
        var shape = new PetShape(game, model, r.Age, r.Seed);
        var body = new DrawData { Mesh = Kept(model, Pets.MeshOf(r.WeaponKey) ?? "", 0, () => (Pets.MeshOf(r.WeaponKey) is { } one && model.MeshNames.Contains(one) ? model.Mesh(one) : MeshData.Merge(model.MeshNames.Select(model.Mesh).ToList()), null)).Mesh, Group = alone ? DrawGroup.Arms : DrawGroup.Weapon };
        // another colour: the same place in another group of materials
        var looks = model.Looks;
        var own = looks.FirstOrDefault(l => l.Name == Pets.LookOf(r.WeaponKey).ToString(System.Globalization.CultureInfo.InvariantCulture)).Materials;
        foreach (var p in body.Mesh.Parts)
        {
            int at = looks.Count > 0 ? Array.IndexOf(looks[0].Materials, p.Material) : -1;
            body.Materials.Add(PetMaterial(scene, own != null && at >= 0 && at < own.Length ? own[at] : p.Material, shape));
        }
        float size = alone && r.Viewmodel != null ? shape.Size : 1;
        (scene.Min, scene.Max) = (body.Mesh.Min * size, body.Mesh.Max * size);
        if (r.Hat > 0 && r.Hat <= Pets.Hats.Length && Pets.Wears(r.WeaponKey)) PutOn(scene, body, model, Pets.Hats[r.Hat - 1].Key, shape, size);
        scene.Draws.Add(body);
        // the chick that hatches is much smaller than its egg before it stands beside it: room for both
        if (Pets.BreedOf(r.WeaponKey) == "hatch") (scene.Min, scene.Max) = (new(-3.5f, -3.5f, 0), new(7, 6, 4.4f));
        if (r.Viewmodel is { } vm) Viewmodel.Build(this, game, scene, body, model, r, vm, ct);
    }

    // the birds, and birds with a hat on (then with the hat's own part): the same mesh for every number of theirs, so that it stays on the graphics card
    readonly Dictionary<(object Of, string Part, int Stage), (MeshData Mesh, MeshData? Hat)> _birds = new();

    (MeshData Mesh, MeshData? Hat) Kept(object of, string part, int stage, Func<(MeshData, MeshData?)> make)
    {
        lock (_birds)
        {
            if (_birds.TryGetValue((of, part, stage), out var m)) return m;
            if (_birds.Count > 8) _birds.Clear();
            return _birds[(of, part, stage)] = make();
        }
    }

    /// <summary>A hat or glasses on its head: the game hangs the model on a place of the head's bone, so it goes wherever the head goes.</summary>
    void PutOn(SceneData scene, DrawData body, GameModel bird, string hat, PetShape shape, float size)
    {
        if (!game.Exists(Pets.HatModel(hat) + "_c") || !bird.Attachments().TryGetValue(Pets.HatPlace(hat), out var at)) return;
        var (both, on) = Kept(body.Mesh, hat, shape.Stage, () =>
        {
            var model = Model(Pets.HatModel(hat));
            var worn = MeshData.Merge(model.MeshNames.Select(model.Mesh).ToList()).At(Matrix4x4.CreateScale(Pets.HatSizes[shape.Stage]) * at.Place, at.Bone);
            return (MeshData.Merge([body.Mesh, worn]), worn);
        });
        var mesh = on!;
        foreach (var p in mesh.Parts)
        {
            var m = PetMaterial(scene, p.Material, shape);
            m.Weather = Math.Max(1, m.Weather);           // wet and frost as on clothes, also on the one of metal
            body.Materials.Add(m);
        }
        // a young one's head is much larger than the model's
        float grown = 1;
        for (int b = Array.IndexOf(bird.BoneNames, at.Bone); b >= 0; b = bird.BoneParents[b]) if (shape.Bones.TryGetValue(bird.BoneNames[b], out var built)) grown *= built.Scale;
        scene.Above = MathF.Max(0, mesh.Max.Z - body.Mesh.Max.Z) * grown * size;
        body.Mesh = both;
    }

    internal MaterialData PetMaterial(SceneData s, string path, PetShape shape)
    {
        var p = Params.Read(game, path, false) ?? new Params { Path = path };
        p.Derive(shape.Attributes);
        // the bag of feed: a plain material of a map, with numbers behind the names
        foreach (var (name, first) in new[] { ("g_tColor", "g_tColor1"), ("g_tNormal", "g_tNormal1") }) if (p.Tex(name) == null && p.Tex(first) is { } t) p[name] = t;
        var m = Material(s, p, false);
        if (p.Shader.StartsWith("csgo_environment"))
        {
            // the roughness is in the blue of the normal map; one texture has the height, the occlusion (green) and the metal (alpha)
            bool more = p.Tex("g_tHeight1") != null;
            m.Mode.W = more ? 5 : 1;
            if (more) m.Surface = Want(s, p.Tex("g_tHeight1"), false, false, Plain);
        }
        var (often, begin) = (p.V("g_vTexCoordScale", 1, 1), p.V("g_vTexCoordOffset", 0, 0));
        // around the middle of the texture
        m.Tile = new(often[0], often[1], 0.5f - 0.5f * often[0] + begin[0], 0.5f - 0.5f * often[1] + begin[1]);
        if (!p.On("F_ENABLE_ADJUSTMENTS")) return m;
        var look = m.Plume = new PlumeLook
        {
            Colour = new(p.F("g_fHueShift") * MathF.PI / 180, p.F("g_fSaturation", 1), p.F("g_fContrast", 1), p.F("g_fBrightness", 1)),
            Face = new(p.F("g_fDetailHueShift") * MathF.PI / 180, p.F("g_fDetailSaturation", 1), p.F("g_fDetailContrast", 1), p.F("g_fDetailBrightness", 1)),
            Mask = p.On("F_TINT_MASK") ? Want(s, p.Tex("g_tTintMask"), false, false, White) : White,
        };
        if (Own(p.Tex("g_tDetail"), "default_detail"))
        {
            look.FaceTexture = Want(s, p.Tex("g_tDetail"), true, false, White);
            (look.FaceAmount, look.FaceWhere) = (p.F("g_fDetailBlendFactor", 1), p.I("g_nMaskDetailTextureByTintMask"));
            var (scale, offset) = (p.V("g_vDetailTexCoordScale", 1, 1), p.V("g_vDetailTexCoordOffset"));
            // around the middle of the texture
            look.FaceTile = new(scale[0], scale[1], 0.5f - 0.5f * scale[0] + offset[0], 0.5f - 0.5f * scale[1] + offset[1]);
        }
        if (p.On("F_IRIDESCENCE") && p.Tex("g_tIridescentThickness_Mask") is { } shimmer)
        {
            look.Shimmer = Want(s, shimmer, false, false, Black);
            look.Irid = new(p.F("g_flIridescentStrength", 0.75f), p.F("g_flIridescentFresnelStrength", 2), p.F("g_flIridescentHueShift", 0.5f));
        }
        return m;
    }
}
