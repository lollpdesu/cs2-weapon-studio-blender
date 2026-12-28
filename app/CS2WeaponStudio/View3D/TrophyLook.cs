using System.Numerics;
using CS2WeaponStudio.Game;
using SkiaSharp;
using ValveResourceFormat.ValveFont;

namespace CS2WeaponStudio.View3D;

/// <summary>The text the game prints on the trophies since 2024: a panel of 2048 pixels (panorama/layout/composite/trophy_cs2_champions.vxml and
/// _finalists.vxml) in Stratum2 Regular, its digits from the font's monodigit companion, with one pixel between letters (trophy.py in the add-on).</summary>
static class TrophyText
{
    const int Size = 2048;
    static readonly (float Size, float Above, float Below)[] Champions = [(80, 16, 0), (100, 0, 16), (40, 0, 0), (40, 10, 0), (40, 10, 0), (40, 10, 0), (40, 10, 0)],
        Finalists = [(80, 20, 0), (100, 10, 16), (60, 0, 16), (50, 10, 20), (40, 10, 0)];
    static readonly Lock Gate = new();
    static (string Folder, SKTypeface Main, SKTypeface Digits)? _fonts;

    /// <summary>The colour of the letters as the layout has it (#f5dd2a, white).</summary>
    public static Vector3 Colour(bool champions) => champions ? new(0xf5 / 255f, 0xdd / 255f, 0x2a / 255f) : Vector3.One;

    static (SKTypeface Main, SKTypeface Digits) Fonts(string gameFolder)
    {
        lock (Gate)
        {
            if (_fonts is { } f && f.Folder == gameFolder) return (f.Main, f.Digits);
            var pack = new UIFontFilePackage();
            pack.Read(Path.Combine(gameFolder, "panorama", "fonts", "stratum2.uifont"));
            SKTypeface Face(string name) => SKTypeface.FromStream(new MemoryStream(pack.FontFiles.First(x => Path.GetFileName(x.FileName).Equals(name, StringComparison.OrdinalIgnoreCase)).OpenTypeFontData));
            _fonts = (gameFolder, Face("stratum2-regular.otf"), Face("stratum2regular_monodigit.ttf"));
            return (_fonts.Value.Main, _fonts.Value.Digits);
        }
    }

    /// <summary>A line of text in the middle of a panel; returns where the next one begins.</summary>
    public static float Line(SKCanvas c, string text, float size, float top, float wide, string gameFolder)
    {
        var (main, digits) = Fonts(gameFolder);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        var hhea = main.GetTableData(0x68686561);
        float em = main.UnitsPerEm, asc = (short)(hhea[4] << 8 | hhea[5]) / em, desc = -(short)(hhea[6] << 8 | hhea[7]) / em, line = top + asc * size;
        using var letters = new SKFont(main, size) { Hinting = SKFontHinting.None, Edging = SKFontEdging.Antialias, Subpixel = true };
        using var numbers = new SKFont(digits, size) { Hinting = SKFontHinting.None, Edging = SKFontEdging.Antialias, Subpixel = true };
        var set = new List<(string Text, SKFont Font, float Wide)>();
        foreach (var rune in text.EnumerateRunes())
        {
            var font = rune.Value is >= '0' and <= '9' && digits.GetGlyph(rune.Value) != 0 ? numbers : letters;
            // a letter the game's font doesn't have: from the system
            if (font.Typeface.GetGlyph(rune.Value) == 0 && SKFontManager.Default.MatchCharacter(rune.Value) is { } other)
                font = new SKFont(other, size) { Hinting = SKFontHinting.None, Edging = SKFontEdging.Antialias, Subpixel = true };
            set.Add((rune.ToString(), font, font.MeasureText(rune.ToString()) + 1));
        }
        float x = (wide - (set.Sum(s => s.Wide) - 1)) / 2;
        foreach (var (letter, font, w) in set)
        {
            c.DrawText(letter, x, line, font, paint);
            x += w;
            if (font != letters && font != numbers) font.Dispose();
        }
        return top + (asc + desc) * size;
    }

    public static TextureData Draw(string[] lines, bool champions, string gameFolder)
    {
        using var bmp = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Alpha8, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Transparent);
            float y = 0;
            foreach (var ((size, above, below), text) in (champions ? Champions : Finalists).Zip(lines)) y = Line(c, text, size, y + above, Size, gameFolder) + below;
        }
        var d = new TextureData { Key = $"trophy|{champions}|{string.Join('\n', lines)}", Mips = { new(Size, Size, 0, Size * Size) }, Format = Gl.R8, PixelFormat = Gl.RED, MakeMips = true };
        d.Take(Size * Size);
        bmp.GetPixelSpan()[..(Size * Size)].CopyTo(d.Data);
        return d;
    }
}

/// <summary>The text on the coins for the makers of CS2 maps (cs2_maptoken.vcompmat with layout/composite/cs2_maptoken.vxml): white letters with a
/// dark edge, 110 pixels tall on a panel of 1024, raised from the coin.</summary>
static class MapCoinText
{
    const int Size = 1024;

    public static (TextureData Colour, TextureData Normal) Draw(string map, string gameFolder)
    {
        float[] letters = Letters(["CS2 CONTRIBUTOR", map], 110, Size * 0.01f, gameFolder), edge = Blur(letters, 2);
        letters = Blur(letters, 1);
        var colour = Picture("map coin|" + map);
        var normal = Picture("map coin normal|" + map);
        var cover = new float[Size * Size];
        for (int i = 0; i < cover.Length; i++)
        {
            cover[i] = 1 - (1 - letters[i]) * (1 - Math.Min(1, edge[i] * 3));
            byte white = Byte(cover[i] > 0 ? letters[i] / cover[i] : 1);
            (colour.Data[i * 4], colour.Data[i * 4 + 1], colour.Data[i * 4 + 2], colour.Data[i * 4 + 3]) = (white, white, white, Byte(cover[i]));
        }
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                float At(int px, int py) => cover[Math.Clamp(py, 0, Size - 1) * Size + Math.Clamp(px, 0, Size - 1)];
                float nx = (At(x - 1, y) - At(x + 1, y)) * 5, ny = (At(x, y + 1) - At(x, y - 1)) * 5, sum = MathF.Abs(nx) + MathF.Abs(ny) + 1;
                // the game's way to keep a normal in two channels; the third one is the roughness
                int o = (y * Size + x) * 4;
                (nx, ny) = (nx / sum, ny / sum);
                (normal.Data[o], normal.Data[o + 1], normal.Data[o + 2], normal.Data[o + 3]) = (Byte((nx + ny + 1.0039216f) / 2), Byte((nx - ny + 1.0039216f) / 2), 19, 255);
            }
        return (colour, normal);
    }

    static byte Byte(float v) => (byte)Math.Clamp(v * 255 + 0.5f, 0, 255);

    static TextureData Picture(string key)
    {
        var t = new TextureData { Key = key, Mips = { new(Size, Size, 0, Size * Size * 4) }, Format = Gl.RGBA8, MakeMips = true };
        t.Take(Size * Size * 4);
        return t;
    }

    static float[] Letters(string[] lines, float size, float top, string gameFolder)
    {
        using var bmp = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Alpha8, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Transparent);
            float y = top;
            foreach (var line in lines) y = TrophyText.Line(c, line, size, y, Size, gameFolder);
        }
        var r = new float[Size * Size];
        var px = bmp.GetPixelSpan();
        for (int i = 0; i < r.Length; i++) r[i] = px[i] / 255f;
        return r;
    }

    /// <summary>A Gaussian blur of this many pixels.</summary>
    static float[] Blur(float[] a, float sigma)
    {
        int n = (int)MathF.Ceiling(sigma * 3);
        var k = Enumerable.Range(-n, 2 * n + 1).Select(i => MathF.Exp(-i * i / (2 * sigma * sigma))).ToArray();
        float sum = k.Sum();
        for (int pass = 0; pass < 2; pass++)
        {
            var from = a;
            var to = new float[a.Length];
            int step = pass == 0 ? 1 : Size;
            Parallel.For(0, Size, line =>
            {
                int start = pass == 0 ? line * Size : line;
                for (int i = 0; i < Size; i++)
                {
                    float v = 0;
                    for (int j = -n; j <= n; j++) if (i + j >= 0 && i + j < Size) v += from[start + (i + j) * step] * k[j + n];
                    to[start + i * step] = v / sum;
                }
            });
            a = to;
        }
        return a;
    }
}

public sealed partial class SceneLoader
{
    /// <summary>A trophy, coin, medal or pin: its front is the side that is looked at first. r.Text: what a trophy prints instead of its own lines.</summary>
    void Kept(SceneData scene, SceneRequest r)
    {
        var trophy = catalog.Trophies.GetValueOrDefault(Trophies.IdOf(r.WeaponKey));
        var coin = catalog.Coins.GetValueOrDefault(Coins.IdOf(r.WeaponKey));
        var model = Model(trophy?.Model ?? coin?.Model ?? throw new FileNotFoundException("no item " + r.WeaponKey), r.PerfectWorld);
        MeshData? mesh;
        lock (_bodies)
            if (!_bodies.TryGetValue((model, "kept", false, false), out mesh))
            {
                if (_bodies.Count > 6) _bodies.Clear();
                mesh = _bodies[(model, "kept", false, false)] = MeshData.Merge(model.MeshNames.Select(model.Mesh).ToList());
            }
        var folder = Path.Combine(game.Root, "game", "csgo");
        string words = "";
        (TextureData Colour, TextureData Normal)? map = null;
        if (trophy is { Lines.Length: > 0 })
        {
            var picture = TrophyText.Draw(r.Text.Length > 0 ? r.Text.Split('\n') : trophy.Lines, trophy.Won, folder);
            scene.Textures[picture.Key] = picture;
            words = picture.Key;
        }
        else if (coin is { Map.Length: > 0 })
        {
            map = MapCoinText.Draw(coin.Map, folder);
            scene.Textures[map.Value.Colour.Key] = map.Value.Colour;
            scene.Textures[map.Value.Normal.Key] = map.Value.Normal;
        }
        var draw = new DrawData { Mesh = mesh, Group = DrawGroup.Weapon };
        foreach (var part in mesh.Parts)
        {
            var p = Params.Read(game, part.Material, r.PerfectWorld) ?? new Params { Path = part.Material };
            // a composite material prints on the material called "_text"
            bool printed = part.Material.EndsWith("_text.vmat");
            if (coin is { Shelf: "premier" }) Bars(p, coin);
            var m = KeptPart(scene, p, printed ? words : "", trophy?.Won == true, r.PerfectWorld);
            if (printed && map is { } t) (m.Color, m.Normal, m.Tint) = (t.Colour.Key, t.Normal.Key, new(1, 1, 1, 0));
            draw.Materials.Add(m);
        }
        scene.Draws.Add(draw);
        (scene.Min, scene.Max) = (mesh.Min, mesh.Max);
    }

    /// <summary>The bars of a Premier medal: as many as it has are there, in its colour or as gold.</summary>
    static void Bars(Params p, Coin coin)
    {
        var (_, r, g, b) = Coins.Colours[Math.Clamp(coin.Colour, 1, Coins.Colours.Length) - 1];
        var given = new List<(string, Vector4)> { ("$PremierSeasonGold", new(coin.Colour == Coins.Colours.Length ? 1 : 0)) };
        for (int i = 1; i <= coin.Bars; i++) given.Add(($"$PremierSeasonBand{i}Color", new(r, g, b, 1)));
        p.Derive([.. given]);
    }

    static Vector3 Linear(float[] c) => new(Lin(c[0]), Lin(c[1]), Lin(c[2]));

    MaterialData KeptPart(SceneData s, Params p, string words, bool won, bool pw)
    {
        // a black backing behind the picture, in the same place: only its front is there
        if (p.Shader.StartsWith("csgo_black_unlit")) return new MaterialData { Path = p.Path, Special = 6, Color = Black, Occlusion = Black, Normal = FlatNormal, Surface = Plain };
        if (p.Shader.StartsWith("csgo_glass"))
        {
            // opaque: it bends the surroundings; else a clear coat over what lies under it
            bool solid = p.On("F_OPAQUE_CUBEMAP_REFRACTION");
            return new MaterialData
            {
                Path = p.Path, Special = solid ? 8 : 9, Translucent = !solid, Color = Want(s, p.Tex("g_tGlassTintColor"), true, pw, White), Normal = Want(s, p.Tex("g_tNormal"), false, pw, FlatNormal),
                Text = Want(s, p.Tex("g_tGlassDust"), true, pw, Black), Surface = Plain, Mode = new(0, 0, 0, 2),
            };
        }
        if (p.Shader.StartsWith("csgo_weapon_sticker"))
            // the badge with a hologram in it: a sticker's material on the whole part
            return new MaterialData
            {
                Path = p.Path, Special = 13, Color = Want(s, p.Tex("g_tSticker0"), true, pw, White), Normal = Want(s, p.Tex("g_tNormalRoughnessSticker0"), false, pw, FlatNormal), Surface = Plain,
                Occlusion = Want(s, p.Tex("g_tAmbientOcclusion"), false, pw, White), Text = Want(s, p.Tex("g_tSfxMaskSticker0"), false, pw, Black), Glitter = Want(s, p.Tex("g_tHoloSpectrumSticker0"), true, pw, White),
                Mode = new(0, 0, 0, 2 + (p.F("g_bMetallicSticker0") > 0 ? 1 : 0)),
            };
        var m = Material(s, p, pw);
        if (p.Shader.StartsWith("csgo_character")) return m;
        var (often, begin) = (p.V("g_vTexCoordScale", 1, 1), p.V("g_vTexCoordOffset", 0, 0));
        m.Tile = new(often[0], often[1], begin[0], begin[1]);
        if (p.Shader.StartsWith("csgo_effects"))
        {
            (m.Special, m.Translucent, m.Hidden, m.Lamp) = (12, true, false, [p.F("g_flColorBoost", 1) * p.F("g_flOpacityScale", 1)]);
            return m;
        }
        // these shaders keep the roughness in the blue channel of the normal map; the metal is in the green one of a texture of its own, in the
        // colour's alpha, or one number
        bool own = Own(p.Tex("g_tMetalness"), "");
        m.Mode = new(0, m.Mode.Y, 0, own ? 1 : p.On("F_METALNESS_TEXTURE") ? 4 : 2 + Math.Clamp(p.F("g_flMetalness"), 0, 1));
        if (p.On("F_ALPHA_TEST") && p.F("g_flAlphaTestReference", 0.5f) >= 1) m.Hidden = true;            // a bar this medal doesn't have
        if (p.On("F_TINT_MASK")) m.TintMask = Want(s, p.Tex("g_tTintMask"), false, pw, White);
        if (p.On("F_DETAIL_TEXTURE") && Own(p.Tex("g_tDetail"), "default_detail") && p.V("TextureDetailMask", 1)[0] > 0)
        {
            var scale = p.V("g_vDetailTexCoordScale", 1, 1);
            (m.Detail, m.Part) = (Want(s, p.Tex("g_tDetail"), true, pw, White), new(p.F("g_flDetailBlendFactor", 1), scale[0], scale[1]));
        }
        if (p.On("F_SELF_ILLUM"))
        {
            m.Lamp = [MathF.Pow(2, p.F("g_flSelfIllumBrightness", 1)) * p.F("g_flSelfIllumScale", 1)];
            if (p.On("F_ADDITIVE_BLEND"))
                (m.Special, m.Translucent, m.Text, m.Glow) = (7, true, words.Length > 0 ? words : Black, new(Linear([TrophyText.Colour(won).X, TrophyText.Colour(won).Y, TrophyText.Colour(won).Z]), 1));
            else
                (m.Special, m.Text, m.Glow) = (10, Want(s, p.Tex("g_tSelfIllumMask"), false, pw, White), new(Linear(p.V("g_vSelfIllumTint", 1, 1, 1)), p.F("g_flSelfIllumAlbedoFactor", 1)));
        }
        else if (p.On("F_ADDITIVE_BLEND")) (m.Special, m.Translucent, m.Tint.W) = (11, true, 0);
        return m;
    }
}
