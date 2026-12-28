using ValveKeyValue;
using ValveResourceFormat.ResourceTypes;

namespace CS2WeaponStudio.Game;

/// <summary>How the game finishes its picture on a map: exposure, tone curve, bloom and colour table, from the map's settings file (.vpost).
/// The add-on has the same list (look.py).</summary>
public sealed record GameLook(string Name, string Path)
{
    const string P = "lighting/postprocessing/";
    public const string Neutral = "Neutral", Standard = "CS2 Default";

    public static readonly GameLook[] All =
    [
        new(Neutral, ""),
        new(Standard, P + "basepostprocess.vpost"),
        new("Ancient", P + "de_ancient_prefab/de_ancient_postprocess_v1.vpost"),
        new("Ancient (Night)", P + "de_ancient_prefab/de_ancient_postprocess_v2.vpost"),
        new("Anubis", P + "de_anubis_prefab/de_anubis_prefab.vpost"),
        new("Baggage", P + "ar_baggage_prefab/ar_baggage_postprocess.vpost"),
        new("Cache", P + "de_cache_prefab/de_cache_prefab.vpost"),
        new("Cobblestone", P + "de_cbble_prefab/de_cbble_prefab.vpost"),
        new("Dust II", P + "de_dust2_prefab/de_dust2_prefab.vpost"),
        new("Inferno", P + "de_inferno_prefab/de_inferno_prefab.vpost"),
        new("Italy", P + "cs_italy_s2_prefab/cs_italy_s2_postprocess.vpost"),
        new("Mirage", P + "de_mirage_prefab/de_mirage.vpost"),
        new("Nuke", P + "de_nuke_prefab/de_nuke_post.vpost"),
        new("Office", P + "cs_office_prefab/cs_office_postprocess.vpost"),
        new("Overpass", P + "basepostprocess.vpost"),
        new("Shoots", P + "ar_shoots_prefab/ar_shoots_postprocess_v1.vpost"),
        new("Shoots (Night)", P + "ar_shoots_prefab/ar_shoots_postprocess_v2.vpost"),
        new("Train", P + "de_train_prefab/de_train_postprocess.vpost"),
        new("Vertigo", P + "de_vertigo_prefab/de_vertigo_prefab.vpost"),
    ];

    public static GameLook Find(string? name) => All.FirstOrDefault(l => l.Name == name) ?? All[1];
    /// <summary>The looks this installation has: an update may rename a file.</summary>
    public static GameLook[] In(GameFiles game) => All.Where(l => l.Path.Length == 0 || game.Exists(l.Path + "_c")).ToArray();
}

/// <summary>The numbers of a look, as the game's last shader takes them.</summary>
public sealed class LookData
{
    /// <summary>The scene is made this much brighter before the curve (a constant of the game's shader).</summary>
    public const float Scale = 2.8f;

    public string Name = "";
    public float Bias = 1;                              // exposure, already as a factor
    public float Shoulder = 0.15f, Linear = 0.5f, Angle = 0.1f, Toe = 0.2f, ToeNum = 0.02f, ToeDenom = 0.3f, White = 16;
    public float Add, Screen, Blur;                     // how strongly the bloom goes in, by its three ways
    public float Threshold = 1, Width = 1;
    public float[] Weights = [0.2f, 0.2f, 0.2f, 0.2f, 0.2f];
    public float[][] Tints = [[1, 1, 1], [1, 1, 1], [1, 1, 1], [1, 1, 1], [1, 1, 1]];
    public byte[]? Table;                               // 32 x 32 x 32 RGBA, red fastest; null: none

    public float Strongest => Math.Max(Add, Math.Max(Screen, Blur));

    /// <summary>The film curve before it is scaled to white.</summary>
    public float Curve(float x) => (x * (Shoulder * x + Angle * Linear) + Toe * ToeNum) / (x * (Shoulder * x + Linear) + Toe * ToeDenom) - ToeNum / ToeDenom;

    /// <summary>What the screen shows (0 to 1, sRGB) for a scene of one colour, its bloom included: the shaders' formulas on the processor,
    /// for the tests.</summary>
    public float[] Show(float r, float g, float b)
    {
        float lets = Math.Clamp((0.3f * r + 0.59f * g + 0.11f * b - Threshold) / Math.Max(Width, 1e-4f), 0, 1);
        float One(float c, int k)
        {
            float bloom = 0;
            for (int i = 0; i < Weights.Length && i < Tints.Length; i++) bloom += Weights[i] * Tints[i][k];
            bloom *= c * lets;                  // times each way's strength
            c = c * Bias * (1 - Blur) + bloom * Blur * Bias + bloom * Add;
            c = Curve(Math.Min(c * Scale, White)) / Curve(White);
            c = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
            // the picture of the bloom carries the strongest way's strength already
            float over = bloom * Strongest * Bias;
            over = Strongest > 0 ? Math.Clamp(over / (over + 0.187f) * 1.035f, 0, 1) * Screen / Strongest : 0;
            return c + over - c * over;
        }
        float[] o = [One(r, 0), One(g, 1), One(b, 2)];
        if (Table == null) return o;
        var at = o.Select(c => Math.Clamp(c, 0, 1) * 31).ToArray();
        var res = new float[3];
        for (int corner = 0; corner < 8; corner++)
        {
            float w = 1;
            int i = 0;
            for (int a = 0, step = 1; a < 3; a++, step *= 32)
            {
                int low = Math.Min((int)at[a], 30), up = corner >> a & 1;
                w *= up == 1 ? at[a] - low : 1 - (at[a] - low);
                i += (low + up) * step;
            }
            for (int k = 0; k < 3; k++) res[k] += w * Table[i * 4 + k] / 255f;
        }
        return res;
    }

    public static LookData? Read(GameFiles game, GameLook look)
    {
        if (look.Path.Length == 0) return null;
        using var r = View3D.Kv.Open(game, look.Path);
        if (r?.DataBlock is not PostProcessing d) return null;
        var o = new LookData { Name = look.Name };
        float F(KVObject k, string n, float dflt) => k.TryGetValue(n, out var v) && v != null ? (float)View3D.Kv.AsNum(v, dflt) : dflt;
        if (d.GetTonemapParams() is { } t)
        {
            (o.Bias, o.Shoulder, o.Linear, o.Angle) = (MathF.Pow(2, F(t, "m_flExposureBias", 0)), F(t, "m_flShoulderStrength", 0.15f), F(t, "m_flLinearStrength", 0.5f), F(t, "m_flLinearAngle", 0.1f));
            (o.Toe, o.ToeNum, o.ToeDenom, o.White) = (F(t, "m_flToeStrength", 0.2f), F(t, "m_flToeNum", 0.02f), F(t, "m_flToeDenom", 0.3f), MathF.Pow(2, F(t, "m_flWhitePoint", 4)));
        }
        if (d.GetBloomParams() is { } b)
        {
            // the mode picks one of the three strengths; the files keep the others at 0
            (o.Add, o.Screen, o.Blur) = (F(b, "m_flBloomStrength", 0), F(b, "m_flScreenBloomStrength", 0), F(b, "m_flBlurBloomStrength", 0));
            var mode = b.TryGetValue("m_blendMode", out var m) ? m?.ToString() ?? "" : "";
            if (mode.EndsWith("ADD")) (o.Screen, o.Blur) = (0, 0);
            else if (mode.EndsWith("SCREEN")) (o.Add, o.Blur) = (0, 0);
            else if (mode.EndsWith("BLUR")) (o.Add, o.Screen) = (0, 0);
            (o.Threshold, o.Width) = (F(b, "m_flBloomThreshold", 1), F(b, "m_flBloomThresholdWidth", 1));
            if (b.TryGetValue("m_flBlurWeight", out var w) && w is { IsArray: true }) o.Weights = View3D.Kv.Items(w).Select(x => (float)View3D.Kv.AsNum(x, 0.2)).ToArray();
            if (b.TryGetValue("m_vBlurTint", out var c) && c is { IsArray: true }) o.Tints = View3D.Kv.Items(c).Select(x => View3D.Kv.Items(x).Select(y => (float)View3D.Kv.AsNum(y, 1)).ToArray()).ToArray();
        }
        if (d.HasColorCorrection() && d.GetColorCorrectionLUTDimension() == 32 && d.GetColorCorrectionLUT() is { Length: 32 * 32 * 32 * 4 } table) o.Table = table;
        return o;
    }
}
