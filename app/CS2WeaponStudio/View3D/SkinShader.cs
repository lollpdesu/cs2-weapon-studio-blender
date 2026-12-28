using System.Globalization;
using System.Numerics;
using System.Text;

namespace CS2WeaponStudio.View3D;

/// <summary>CS2's skin compositor (csgo_customweapon) as a shader that bakes a finish into two textures: colour, and roughness /
/// metalness / effect mask. A translation of the add-on's skin_nodes.py; every paint style is its own program, the wear and
/// the pattern are uniforms, so dragging the wear only bakes again.</summary>
static class SkinShader
{
    public static readonly string[] Samplers =
    [
        "tAO", "tMasks", "tColor", "tMetal", "tWear", "tGrunge", "tPattern", "tPaintRough",
        "tPaintMetal", "tPearl", "tOverlay", "tOverlayMask", "tPosition", "tSurface", "tNormalRaw", "tRamp",
    ];

    /// <summary>The texture behind each sampler: its parameter, colour (sRGB) or data, from the roughness pass first.</summary>
    public static (string Param, bool Srgb, bool Metal)[] Textures(int style, bool caseHardening) =>
    [
        ("g_tAmbientOcclusion", true, false), ("g_tMasks", false, false), ("g_tColor", true, false), ("g_tMetalness", false, true),
        ("g_tWear", false, false), ("g_tGrunge", true, false),
        // colour patterns are read as colours, mask patterns as they are
        ("g_tPattern", style is 6 or 7 or 8 && !caseHardening, false),
        ("g_tPaintRoughness", false, true), ("g_tPaintMetalness", false, false), ("g_tPearlescenceMask", false, true),
        ("g_tOverlay", true, false), ("g_tOverlayMask", true, false), ("g_tPosition", false, false), ("g_tSurface", false, false),
        ("g_tNormal", false, false), ("g_tCaseHardeningColorRamp", true, false),
    ];

    // the shader's own values for parameters a material leaves out
    static readonly Dictionary<string, float[]> Defaults = new()
    {
        ["g_vCaseHardening"] = [0, 1, 0, 0], ["g_bPearlescenceMaskUsesPatternUVs"] = [1], ["g_bRoughnessUsesPatternUVs"] = [1],
        ["g_nColorAdjustmentMode"] = [1], ["g_flPaintRoughness"] = [0.6f], ["g_vPaintRoughness"] = [0.6f, 0.6f, 0.6f, 0.6f],
        ["g_vSprayBlend"] = [1, 1, 0, 0], ["g_flCaseHardeningGeometricInfluence"] = [1], ["g_flCaseHardeningPatternInfluence"] = [0.5f],
        ["g_flColorBrightness"] = [1], ["g_bHalftoneInCavity"] = [1], ["g_fHalftoneCavityCutoff"] = [1],
        ["g_vHalftonePatternLevels"] = [0, 0.5f, 1, 0], ["g_vHalftoneThresholds"] = [0, 1, 0, 0], ["g_fOverlayBrightness"] = [1],
        ["g_fOverlayStrength"] = [1], ["g_fOverlayMaterialStrength"] = [1],
        ["g_vColor0"] = [0.5f, 0.5f, 0.5f, 0], ["g_vColor1"] = [0.59f, 0.59f, 0.59f, 0], ["g_vColor2"] = [0.38f, 0.38f, 0.38f, 0], ["g_vColor3"] = [0.42f, 0.42f, 0.42f, 0],
    };

    // scalars (name in the shader = parameter) and vectors, from the colour pass; "M:" from the roughness pass
    static readonly string[] Scalars =
    [
        "F_SEPARATE_CHANNEL_INPUTS", "g_fWearSoftness", "g_flColorBrightness", "F_CASE_HARDENING", "F_CASE_HARDENING_TRILINEAR",
        "g_flCaseHardeningGeometricInfluence", "g_flCaseHardeningPatternInfluence", "g_flCaseHardeningRampOffset", "g_nColorAdjustmentMode",
        "F_OVERLAY_TEXTURE", "F_OVERLAY_MASK", "F_OVERLAY_BLEND_MODE", "g_bOverlayUsesPatternUVs", "g_bOverlayUsesUniqueUVs",
        "g_fOverlayBrightness", "g_fOverlayStrength", "g_fOverlayDurability", "g_fOverlayMaterialStrength", "g_fOverlayMetalness",
        "g_fOverlayRoughness", "g_fOverlayPearlescentMask", "F_SPRAYPAINT_HALFTONE", "F_USE_ALL_MASKS", "g_bBiasSpray", "g_bHalftoneInCavity",
        "g_fHalftoneCavityCutoff", "g_bPearlescentOnMetallicOnly", "g_nPatternTextureHorizontalSampling", "g_nPatternTextureVerticalSampling",
        "M:F_ROUGHNESS_TEXTURE", "M:F_METALNESS_TEXTURE", "M:F_PEARLESCENCE_MASK", "M:F_ROUGHNESS_PER_COLOR", "M:g_bRoughnessPerColor",
        "M:g_bRoughnessUsesPatternUVs", "M:g_bMetalnessUsesPatternUVs", "M:g_bPearlescenceMaskUsesPatternUVs", "M:g_flPaintRoughness", "M:g_flPaintMetalness",
    ];
    static readonly string[] Vectors =
    [
        "g_vPaintDurability", "g_vPaintMetalness", "g_vCaseHardening", "g_vSprayBlend", "g_vHalftonePatternLevels", "g_vHalftoneThresholds", "M:g_vPaintRoughness",
    ];
    public static readonly int ParamCount = (Scalars.Length + 3) / 4 + Vectors.Length;

    static string Glsl(string n) => n.Replace("M:", "M_");

    /// <summary>The parameters packed as the shader reads them.</summary>
    public static Vector4[] Pack(Params color, Params metal)
    {
        var r = new Vector4[ParamCount];
        float[] V(string n)
        {
            bool m = n.StartsWith("M:");
            if (m) n = n[2..];
            var d = Defaults.GetValueOrDefault(n, [n is "g_flPaintRoughness" ? 0.3f : 0f]);
            // the metalness switch counts from either pass
            if (n == "F_METALNESS_TEXTURE") return [metal.On(n) || color.On(n) ? 1 : 0, 0, 0, 0];
            return (m ? metal : color).V(n, d);
        }
        for (int i = 0; i < Scalars.Length; i++) r[i / 4][i % 4] = V(Scalars[i])[0];
        int at = (Scalars.Length + 3) / 4;
        for (int i = 0; i < Vectors.Length; i++) { var v = V(Vectors[i]); r[at + i] = new(v[0], v[1], v[2], v[3]); }
        // the shader uses 1 - durability
        int d0 = at + Array.IndexOf(Vectors, "g_vPaintDurability");
        r[d0] = Vector4.One - r[d0];
        int hl = at + Array.IndexOf(Vectors, "g_vHalftonePatternLevels");
        r[hl] = Levels(r[hl].X, r[hl].Y, r[hl].Z);
        return r;
    }

    static Vector4 Levels(float x, float y, float z) => new(-x, (float)(-1.4427 * Math.Log(Math.Max(0.0001, 1.0 - y))), 2f - z, 0);

    static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    /// <summary>The four paint colours, linear.</summary>
    public static Vector4[] Colors(Params color) => Enumerable.Range(0, 4).Select(i =>
    {
        var v = color.V("g_vColor" + i, 0.5f, 0.5f, 0.5f, 1);
        return new Vector4(Linear(v[0]), Linear(v[1]), Linear(v[2]), 1);
    }).ToArray();

    static string V3(Vector4 v) => string.Format(CultureInfo.InvariantCulture, "vec3({0:0.0######}, {1:0.0######}, {2:0.0######})", v.X, v.Y, v.Z);

    public static string Fragment(int style)
    {
        var sb = new StringBuilder();
        sb.Append($"#define STYLE {style}\n");
        for (int i = 0; i < Scalars.Length; i++) sb.Append($"#define {Glsl(Scalars[i])} uP[{i / 4}].{"xyzw"[i % 4]}\n");
        int at = (Scalars.Length + 3) / 4;
        for (int i = 0; i < Vectors.Length; i++) sb.Append($"#define {Glsl(Vectors[i])} uP[{at + i}]\n");
        sb.Append($"uniform vec4 uP[{ParamCount}];\n");
        sb.Append($"const vec3 PAINT_LEVELS = {V3(Levels(-0.045f, 0.6f, 1f))};\nconst vec3 ALBEDO_LEVELS = {V3(Levels(-0.045f, 0.4f, 1.15f))};\nconst vec3 METALLIC_LEVELS = {V3(Levels(-0.08f, 0.6f, 1f))};\n");
        for (int i = 0; i < Samplers.Length; i++) sb.Append($"uniform sampler2D {Samplers[i]};\n#define HAS_{Samplers[i]} ((uHas & {1 << i}) != 0)\n");
        sb.Append(Body);
        return sb.ToString();
    }

    const string Body = """
uniform int uHas;
uniform float uSize, uW;
uniform vec4 uXf[14];
uniform vec4 uC[4];
uniform vec2 uRemap;
in vec2 vUv;
layout(location = 0) out vec4 oColor;
layout(location = 1) out vec4 oSurface;

const vec3 LUM = vec3(0.2125, 0.7154, 0.0721);
float lum(vec3 c) { return dot(c, LUM); }
float sat(float x) { return clamp(x, 0.0, 1.0); }
vec3 sat(vec3 x) { return clamp(x, 0.0, 1.0); }
float pw(float a, float b) { return pow(max(a, 0.0), b); }
float max3(vec3 c) { return max(c.x, max(c.y, c.z)); }
float ss(float a, float b, float x) { float d = b - a; float t = clamp((x - a) / (abs(d) < 1e-12 ? 1e-12 : d), 0.0, 1.0); return t * t * (3.0 - 2.0 * t); }

vec2 gUv;                       // the game composites into a 0..1 texture: every lookup works on the wrapped UV
vec4 gAO; vec3 gM; vec3 gWCol; vec3 gWMet; float gCav, gWearX;

vec2 xf(int k, vec3 s) { return vec2(dot(s, uXf[k * 2].xyz), dot(s, uXf[k * 2 + 1].xyz)); }
float lodOf(sampler2D t, float scale) { return max(0.0, log2(float(textureSize(t, 0).x) * scale / uSize)); }
vec4 at(sampler2D t, vec2 uv) { return textureLod(t, uv, lodOf(t, 1.0)); }
vec4 atXf(sampler2D t, int k) { return textureLod(t, xf(k, vec3(gUv, 1.0)), lodOf(t, length(uXf[k * 2].xy))); }

float addr(float t, float mode, float texel)
{
    if (mode < 0.5) return t;
    float r = mode < 1.5 ? 1.0 - abs(fract(t * 0.5) * 2.0 - 1.0) : mode > 3.5 ? min(abs(t), 1.0) : sat(t);
    return clamp(r, texel, 1.0 - texel);
}

vec4 patternAt(vec2 st, float scale)
{
    float texel = 0.5 / float(textureSize(tPattern, 0).x);
    st = vec2(addr(st.x, g_nPatternTextureHorizontalSampling, texel), addr(st.y, g_nPatternTextureVerticalSampling, texel));
    return textureLod(tPattern, st, lodOf(tPattern, scale));
}
vec4 pattern() { return HAS_tPattern ? patternAt(xf(0, vec3(gUv, 1.0)), length(uXf[0].xy)) : vec4(0.5, 0.5, 0.5, 1.0); }

vec4 grungeRaw() { return HAS_tGrunge ? atXf(tGrunge, 2) : vec4(1.0); }
vec4 grunge()
{
    float k = pw(1.0 - gCav, 4.0) * 0.25 + uW * 0.75;
    return mix(vec4(1.0), grungeRaw(), k);
}
bool sep() { return F_SEPARATE_CHANNEL_INPUTS > 0.5; }
float wearTerm(bool spray)
{
    if (!sep()) return gWearX * gCav;
    float k = spray ? mix(ss(0.0, 0.68, pw(gCav, 1.1)), ss(0.0, 0.51, pw(gCav, 0.8)), pw(uW, 0.3))
                    : mix(ss(0.0, 0.72, pw(gCav, 1.3)), ss(0.0, 0.4, gCav), pw(uW, 1.2));
    return gWearX * k;
}
float wmul() { return uW * 6.0 + 1.0; }
float wornSs(float x, float soft) { return sep() ? ss(0.56 - soft, 0.74 + soft, x) : ss(0.58 - soft, 0.68 + soft, x); }
float brightSs(float x, float soft) { return sep() ? ss(0.53 - soft, 0.72 + soft, x) : ss(0.0, 0.01, wornSs(x, soft)); }
float edgeBand(float a) { return ss(0.5, 0.6, a) * ss(1.0, 0.9, a); }
vec3 bands(vec3 c, float x, float soft)
{
    float t1 = 0.56 - uW * 0.06, t2 = 0.54 - uW * 0.12, t3 = 0.52 - uW * 0.18;
    return c * vec3(ss(0.58 + soft, t1 - soft, x), ss(t1 + soft, t2 - soft, x), ss(t2 + soft, t3 - soft, x));
}
vec3 levels(vec3 c, float refLum, vec3 l)
{
    vec3 n = normalize(max(c, vec3(0.0003)));
    float L = mix(min(l.x, refLum), l.z, sat(pw(max3(c), l.y)));
    return mix(c, n * (L / max3(n)), uW);
}
vec3 lvlMix(float metal) { return mix(PAINT_LEVELS, METALLIC_LEVELS, metal); }
float chain(vec4 v, vec3 w) { return mix(mix(mix(v.x, v.y, w.x), v.z, w.y), v.w, w.z); }
vec3 chainC(vec3 w) { return mix(mix(mix(uC[0].rgb, uC[1].rgb, w.x), uC[2].rgb, w.y), uC[3].rgb, w.z); }

vec4 paintTex(sampler2D t, bool patternUv) { return patternUv ? atXf(t, 0) : at(t, gUv); }
bool hasRough() { return M_F_ROUGHNESS_TEXTURE > 0.5 && HAS_tPaintRough; }
float paintRough() { return hasRough() ? paintTex(tPaintRough, M_g_bRoughnessUsesPatternUVs > 0.5).r : M_g_flPaintRoughness; }
bool hasMetal() { return M_F_METALNESS_TEXTURE > 0.5 && HAS_tPaintMetal; }
float paintMetal() { return paintTex(tPaintMetal, M_g_bMetalnessUsesPatternUVs > 0.5).r; }
float pearl(float keep)
{
    if (M_F_PEARLESCENCE_MASK < 0.5 || !HAS_tPearl) return keep;
    bool pat = M_g_bPearlescenceMaskUsesPatternUVs > 0.5;
    float v = keep * paintTex(tPearl, pat).r;
    return pat ? v : v * v;
}
bool perColorRough() { return M_F_ROUGHNESS_PER_COLOR > 0.5 || M_g_bRoughnessPerColor > 0.5; }

// ---- overlay of newer skins
struct Overlay { bool on; vec3 rgb; float raw, a; };
Overlay overlay(vec3 m, vec3 p, int kind)       // kind 0: no masks, 1: weapon masks, 2: pattern and masks
{
    Overlay o;
    o.on = F_OVERLAY_TEXTURE > 0.5 && HAS_tOverlay;
    o.rgb = vec3(0.0); o.raw = 0.0; o.a = 0.0;
    if (!o.on) return o;
    vec4 t = g_bOverlayUsesUniqueUVs > 0.5 ? atXf(tOverlay, 3) : g_bOverlayUsesPatternUVs > 0.5 ? atXf(tOverlay, 0) : at(tOverlay, gUv);
    int mode = int(F_OVERLAY_MASK + 0.5);
    float a = t.a;
    if (mode == 8) { if (HAS_tOverlayMask) a *= at(tOverlayMask, gUv).r; }
    else if (kind > 0 && mode > 0 && mode != 6)
    {
        float f = 1.0;
        if (kind == 1)
            f = mode == 1 ? 1.0 - max3(m) : mode == 2 ? m.x * (1.0 - max(m.y, m.z)) : mode == 3 ? m.y * (1.0 - m.z) : mode == 4 ? m.z : mode == 5 ? max3(m) : 1.0;
        else
        {
            float yz = 1.0 - max(m.y, m.z);
            f = mode == 1 ? (1.0 - max3(p)) * yz : mode == 2 ? p.x * (1.0 - max(p.y, p.z)) * yz : mode == 3 ? max(p.y * (1.0 - p.z), m.y) * (1.0 - m.z)
              : mode == 4 ? max(p.z * (1.0 - m.y), m.z) : mode == 5 ? max(max3(p), max(m.y, m.z)) : yz;
        }
        a *= f;
    }
    o.rgb = t.rgb * g_fOverlayBrightness;
    o.raw = a;
    o.a = a * g_fOverlayStrength;
    return o;
}
float ovDm(Overlay o) { return o.on ? mix(1.0, 1.0 - g_fOverlayDurability, o.raw) : 1.0; }
float ovWear(Overlay o, float wt, float soft) { return o.on ? wornSs(wt * wmul() * (1.0 - g_fOverlayDurability), soft) : 0.0; }
float ovWorn(Overlay o, float worn, float ow) { return o.on && F_OVERLAY_MASK < 0.5 ? max(0.0, mix(worn, min(worn, ow), o.a)) : worn; }
float ovAlpha(Overlay o, float ow) { return !o.on ? 0.0 : F_OVERLAY_BLEND_MODE > 3.5 ? o.a * sat(1.0 - ow) : o.a; }
float ovMat(Overlay o, float ow, float ba) { return o.on ? (1.0 - ow) * ba * g_fOverlayMaterialStrength : 0.0; }
vec3 fit(vec3 t, float refmax)
{
    vec3 n = normalize(max(t, vec3(0.0003))) * 1.06;
    vec3 a = n * (ALBEDO_LEVELS.x * 1.732) / (length(n) * lum(n));
    return max(a, n * mix(ALBEDO_LEVELS.x, ALBEDO_LEVELS.z, sat(pw(refmax, ALBEDO_LEVELS.y))));
}
vec3 ovBlend(vec3 base, Overlay o, float alpha)
{
    if (!o.on) return base;
    int mode = int(F_OVERLAY_BLEND_MODE + 0.5);
    vec3 ax = vec3(ALBEDO_LEVELS.x), res = o.rgb;
    if (mode == 1) res = mix(ax, fit(o.rgb * base, max3(base)), pw(ss(0.0003, ax.x, lum(sat(base))), 0.5));
    else if (mode == 2) { vec3 t = base * o.rgb; res = mix(ax, fit(t, max3(t)), pw(ss(0.0003, ax.x, lum(sat(t))), 0.5)); }
    else if (mode == 3)
    {
        vec3 t = base + o.rgb;
        float l2 = lum(sat(t * 2.0));
        vec3 f = fit(t, max3(t) * 2.0);
        f = mix(f, min(vec3(ALBEDO_LEVELS.z), f + l2 * 2.0), 1.0 / 63.0);
        res = mix(ax, f, pw(ss(0.0003, ax.x, l2), 0.5));
    }
    return mix(base, res, alpha);
}

// ---- case hardening
bool hasCase() { return F_CASE_HARDENING > 0.5 && HAS_tRamp; }
vec4 caseRamp(vec3 p)
{
    float ay = gAO.y, edge = 1.0;
    if (HAS_tNormalRaw)
    {
        vec2 n = at(tNormalRaw, gUv).rg;
        edge = min(ss(0.85, 0.2, min(n.x, 1.0 - n.x)), ss(0.85, 0.2, min(n.y, 1.0 - n.y))) * 2.0;
    }
    float gi = g_flCaseHardeningGeometricInfluence, pi = g_flCaseHardeningPatternInfluence;
    float g = mix(0.5, pw(gCav, 0.85), gi) * mix(1.0, ay * edge, gi);
    float u = mix(g * 2.0, g + p.x, pi), v = max(p.y * pi, (1.0 - ay) * 0.2 * gi) + g_flCaseHardeningRampOffset;
    vec2 t = 0.5 / vec2(textureSize(tRamp, 0));
    return textureLod(tRamp, clamp(vec2(u, v), t, 1.0 - t), 0.0);
}

// ---- pattern projected from the position map
vec4 tri(int k, vec3 p, float wy, float wz)
{
    float sc = length(uXf[k * 2].xy);
    vec4 a = patternAt(xf(k, vec3(p.y, p.z, 1.0)), sc), b = patternAt(xf(k, vec3(p.x, p.z, 1.0)), sc), c = patternAt(xf(k, vec3(p.y, p.x, 1.0)), sc);
    return mix(mix(a, b, wy), c, wz);
}
float toSrgb(float c) { return c < 0.0031308 ? c * 12.92 : pw(c, 1.0 / 2.4) * 1.055 - 0.055; }
vec4 projection()
{
    if (!HAS_tPattern) return vec4(0.0, 0.0, 0.0, 1.0);
    if (!HAS_tPosition) return pattern();
    vec3 p = clamp(at(tPosition, gUv).xyz, 0.0, 1.0) * 2.0;
    bool half_ = F_SPRAYPAINT_HALFTONE > 0.5;
    if (half_) p.z = -p.z;
    vec3 s = HAS_tSurface ? at(tSurface, gUv).rgb : vec3(0.5, 0.5, 1.0);
    if (g_bBiasSpray > 0.5) s = vec3(toSrgb(s.x), toSrgb(s.y), toSrgb(s.z));
    vec3 n = normalize(s * 2.0 - 1.0);
    float wy = g_vSprayBlend.x * pw(abs(n.y), 7.0), wz = g_vSprayBlend.y * pw(abs(n.z), 7.0);
    vec4 r = tri(0, p, wy, wz);
    if (half_)
    {
        float cav = gCav;
        bool inCav = g_bHalftoneInCavity > 0.5;
        if (inCav) cav = min(cav, g_fHalftoneCavityCutoff);
        vec4 th = g_vHalftoneThresholds;
        float lev = ss(g_vHalftonePatternLevels.x, g_vHalftonePatternLevels.z, pw(max(cav * gAO.y * 2.0, 0.0), g_vHalftonePatternLevels.y));
        bool inverted = th.x > th.y;
        r.rgb *= inCav == inverted ? lev : 1.0 - lev;
        vec3 d = r.rgb * vec3(tri(4, p, wy, wz).a, tri(5, p, wy, wz).a, tri(6, p, wy, wz).a);
        r.rgb = vec3(ss(th.x, th.y, d.x), ss(th.x, th.y, d.y), ss(th.x, th.y, d.z));
    }
    return r;
}

// ---- anodized
vec3 anodized(vec3 c, float band, float worn)
{
    vec3 g = grunge().rgb;
    float bf = mix(g_flColorBrightness, 1.0, band);
    c = sat(sat(mix(c, vec3(0.38, 0.37, 0.35), band) * bf) * bf);
    g = mix(g, vec3(1.0), band);
    return mix(levels(c * g, lum(c), METALLIC_LEVELS), gWCol, worn);
}
float anodizedRough(float pr, float band, float worn)
{
    return mix(gWMet.x, min(1.0, mix(pr, 0.35, band) + (1.0 - lum(grunge().rgb)) * 0.2), max(0.0, 1.0 - worn));
}

// ---- patina and gunsmith
struct Aged { float e, q, ga; vec3 g; };
Aged aged()
{
    Aged r;
    float ay = gAO.y, cavp = pw(gAO.x, 1.5), cav = cavp * 0.96;
    vec4 gr = grungeRaw();
    r.e = ss(0.2, 0.6, (gWearX * ay) * (gWearX * ss(0.2, 0.3, cav)) * uW);
    r.q = ss(uW * 0.5, 0.0, sat(cavp * 11.52 * ay - uW * sat(gr.x * gr.y * gr.z) * 2.0)) * uW;
    float k = pw(1.0 - cav, 4.0) * 0.25 + uW * 0.75, lift = sat(r.e * 2.0);
    r.g = max(mix(vec3(1.0), gr.rgb, k), vec3(lift));
    r.ga = max(mix(1.0, gr.a, k), lift);
    return r;
}
vec3 agedRough(float pr, Aged a)        // roughness, extra, metalness
{
    float L = lum(a.g), r = (1.0 - a.ga) * uW;
    return vec3(sat(pr * mix(1.0, 0.9, a.e) + (1.0 - L) * uW * 0.05 + a.q * 0.15 * uW + r * 0.15), r,
                mix(mix(1.0, pw((1.0 - a.q) * a.ga * L, 0.5), uW), 1.0, a.e));
}
vec3 agedColor(vec3 pc, Aged a)
{
    vec3 tone = mix(mix(uC[1].rgb, uC[3].rgb, pw(uW, 0.5)), mix(uC[1].rgb, uC[2].rgb, uW), 1.0 - a.q);
    return mix(tone * pc, uC[0].rgb * lum(pc), a.e);
}

void main()
{
    gUv = fract(vUv);
    gAO = HAS_tAO ? at(tAO, gUv) : vec4(1.0, 1.0, 1.0, 0.0);
    gM = HAS_tMasks ? at(tMasks, gUv).rgb : vec3(0.0);
    gWCol = HAS_tColor ? at(tColor, gUv).rgb : vec3(0.5);
    gWMet = HAS_tMetal ? at(tMetal, gUv).rgb : vec3(0.5, 0.0, 0.0);
    gCav = sep() ? pw(gAO.x, 1.5) * 0.96 : gAO.x;
    gWearX = HAS_tWear ? atXf(tWear, 1).r : 0.0;
    float aw = gAO.a, WS = g_fWearSoftness, W = uW;
    vec3 col; float rough, metal, prl;

#if STYLE == 0
    float pd = chain(g_vPaintDurability, gM), soft = WS * pd, wt = wearTerm(false);
    Overlay ov = overlay(gM, vec3(0.0), 1);
    float ow = ovWear(ov, wt, soft), x = (aw + wt) * wmul() * ovDm(ov) * pd, worn = ovWorn(ov, wornSs(x, soft), ow), ba = ovAlpha(ov, ow), k = ovMat(ov, ow, ba);
    vec4 g = grunge();
    float pm = hasMetal() ? paintMetal() : chain(g_vPaintMetalness, gM);
    float pr = perColorRough() ? chain(M_g_vPaintRoughness, gM) : paintRough();
    pm = mix(pm, g_fOverlayMetalness, k);
    pr = mix(pr, g_fOverlayRoughness, k);
    rough = mix(min(1.0, pr + (1.0 - g.a) * W * W * 0.5), gWMet.x, worn);
    metal = mix(pm, gWMet.y, worn);
    prl = mix(pearl(1.0 - worn), g_fOverlayPearlescentMask - worn, k);
    vec3 c0 = uC[0].rgb, c1 = uC[1].rgb, c2 = uC[2].rgb, c3 = uC[3].rgb;
    if (hasCase() && HAS_tPattern)
    {
        vec3 r = caseRamp(F_CASE_HARDENING_TRILINEAR > 0.5 ? projection().rgb : pattern().rgb).rgb;
        c0 = mix(c0, r, g_vCaseHardening.x); c1 = mix(c1, r, g_vCaseHardening.y); c2 = mix(c2, r, g_vCaseHardening.z); c3 = mix(c3, r, g_vCaseHardening.w);
    }
    vec3 c = ovBlend(mix(mix(mix(c0, c1, gM.x), c2, gM.y), c3, gM.z), ov, ba);
    col = mix(levels(c * g.rgb, lum(c), lvlMix(pm)), gWCol, worn);

#elif STYLE == 1 || STYLE == 2
    // hydrographic and spraypaint: three pattern colours that wear away one after another
    bool hydro = STYLE == 1, allm = hydro || F_USE_ALL_MASKS > 0.5;
    vec4 p = hydro ? pattern() : projection();
    float pd = chain(g_vPaintDurability, p.rgb);
    if (allm) pd = mix(mix(pd, g_vPaintDurability.z, gM.y), g_vPaintDurability.w, gM.z);
    float eb = edgeBand(p.a), soft = WS * pd, wt = wearTerm(!hydro);
    Overlay ov = overlay(gM, p.rgb, 2);
    float ow = ovWear(ov, wt, soft);
    float x = hydro ? ((aw + wt) * wmul() + eb) * max(sat(gM.y + gM.z), ss(0.0, 0.5, p.a)) * ovDm(ov) * pd : (aw + wt) * wmul() * ovDm(ov) * pd;
    vec3 b = bands(p.rgb, x, soft);
    float worn = ovWorn(ov, wornSs(x, soft), ow), ba = ovAlpha(ov, ow), k = ovMat(ov, ow, ba);
    vec4 g = grunge();
    float pm = paintMetal();
    if (!hasMetal()) { pm = chain(g_vPaintMetalness, b); if (hydro) pm = mix(mix(pm, g_vPaintMetalness.z, gM.y), g_vPaintMetalness.w, gM.z); }
    float pr = paintRough();
    if (perColorRough()) { pr = chain(M_g_vPaintRoughness, b); if (allm) pr = mix(mix(pr, M_g_vPaintRoughness.z, gM.y), M_g_vPaintRoughness.w, gM.z); }
    pm = mix(pm, g_fOverlayMetalness, k);
    pr = mix(pr, g_fOverlayRoughness, k);
    rough = mix(min(1.0, pr + (1.0 - g.a) * W * W * 0.5), gWMet.x, worn);
    metal = mix(pm, gWMet.y, worn);
    prl = mix(pearl(1.0 - worn) * (allm ? 1.0 - max(gM.y, gM.z) : 1.0), g_fOverlayPearlescentMask - worn, k);
    vec3 c = chainC(b);
    if (allm) c = mix(mix(c, uC[2].rgb, gM.y), uC[3].rgb, gM.z);
    if (hydro && sep()) c = mix(c, gWCol, worn);
    c = ovBlend(c, ov, ba);
    c = sat(c * mix(g_flColorBrightness, 1.0, brightSs(x, soft) * (1.0 - eb)));
    col = mix(levels(c * g.rgb, lum(c), lvlMix(pm)), gWCol, worn);

#elif STYLE == 3
    float x = (aw + wearTerm(false)) * wmul(), worn = max(1.0 - gM.x, wornSs(x, WS)), band = brightSs(x, WS) * gM.x;
    rough = anodizedRough(paintRough(), band, worn);
    metal = mix(gM.x, gWMet.y, worn);
    prl = 1.0 - worn;
    if (M_F_PEARLESCENCE_MASK > 0.5 && HAS_tPearl) prl *= at(tPearl, gUv).r;
    col = anodized(mix(gWCol, uC[0].rgb, gM.x), band, worn);

#elif STYLE == 4 || STYLE == 5
    vec4 p = STYLE == 4 ? pattern() : projection();
    float pd = mix(mix(chain(g_vPaintDurability, p.rgb), g_vPaintDurability.z, gM.y), g_vPaintDurability.w, gM.z);
    float eb = edgeBand(p.a), soft = WS * pd;
    float x = STYLE == 4 ? ((aw + wearTerm(false)) * wmul() + eb) * pd : (aw + wearTerm(false)) * wmul() * pd;
    float worn = max(1.0 - gM.x, wornSs(x, soft)), band = brightSs(x, soft) * (1.0 - eb) * gM.x, keep = max(max(gM.y, gM.z), worn);
    float r0 = paintRough();
    if (STYLE == 4) { float e = 1.0 - min(1.0, p.a * 2.0); r0 = p.a >= 0.5 ? r0 : e * e * 0.85 + 0.15; }
    rough = anodizedRough(mix(r0, M_g_flPaintRoughness, keep), band, worn);
    metal = mix(gM.x, gWMet.y, worn);
    prl = pearl(1.0 - worn) * (1.0 - max(gM.y, gM.z));
    vec3 c = mix(mix(chainC(STYLE == 4 ? p.rgb * gM.x : p.rgb), uC[2].rgb, gM.y), uC[3].rgb, gM.z);
    col = anodized(mix(gWCol, c, gM.x), band, worn);

#elif STYLE == 7
    Aged a = aged();
    float mx = gM.x, pr = paintRough();
    bool ch = hasCase();
    vec4 p = pattern();
    vec4 r = ch ? caseRamp(p.rgb) : p;
    if (ch) pr *= 1.0 - 0.25 * lum(r.rgb);
    vec3 rr = agedRough(pr, a);
    float mp = ch ? mix(r.a * mix(1.0, pw((1.0 - a.q) * a.ga * lum(a.g), 0.5), W), 1.0, a.e) : rr.z;
    rough = mix(gWMet.x, mix(min(1.0, rr.x + rr.y * W * 0.5), rr.x, mx), (0.996 >= aw ? 1.0 : 0.0) * mx);
    metal = mix(gWMet.y, mp, mx);
    prl = pearl(1.0 - aw);
    vec3 pc = mix(r.rgb, r.rgb * g_flColorBrightness, max(mx, g_nColorAdjustmentMode));
    vec3 c = agedColor(pc, a) * a.g;
    col = mix(levels(c, lum(pc * uC[1].rgb), lvlMix(ch ? r.a : 1.0)), gWCol, 1.0 - mx);

#elif STYLE == 8
    float mx = gM.x, nmx = 1.0 - mx, chm = 1.0;
    vec4 p = pattern();
    bool ch = hasCase();
    if (ch) { p = mix(p, caseRamp(p.rgb), gM.y); chm = mix(1.0, p.a, gM.y); }
    float dur = max(0.0, ss(0.0, 0.5, p.a)), soft = WS * dur, wt = wearTerm(false);
    Overlay ov = overlay(gM, vec3(0.0), 0);
    float ow = ovWear(ov, wt, soft), x = ((min(aw, nmx) + wt) * wmul() + edgeBand(p.a)) * dur * ovDm(ov), full = mx > 0.99 ? 1.0 : 0.0;
    float worn = ovWorn(ov, mix(ss(0.58 - soft, 0.68 + soft, x), x, full), ow), ba = ovAlpha(ov, ow), k = ovMat(ov, ow, ba);
    Aged a = aged();
    float pm = hasMetal() ? paintMetal() : M_g_flPaintMetalness, rt;
    if (hasRough()) rt = paintRough();
    else { float e = 1.0 - min(1.0, p.a * 2.0); rt = mix(M_g_flPaintRoughness, p.a >= 0.5 ? M_g_flPaintRoughness : e * e * 0.85 + 0.15, mx); }
    if (ch) rt = mix(rt, rt * (1.0 - 0.25 * lum(p.rgb)), gM.y);
    vec3 rr = agedRough(rt, a);
    float mp = ch ? mix(chm * mix(1.0, pw((1.0 - a.q) * a.ga * lum(a.g), 0.5), W), 1.0, a.e) : rr.z;
    rough = mix(gWMet.x, mix(min(1.0, rr.x + rr.y * W * 0.5), rr.x, mx), mix(max(0.0, 1.0 - worn), 1.0, full));
    metal = mix(mix(pm, gWMet.y, worn), mp, mx);
    rough = mix(rough, g_fOverlayRoughness, k);
    metal = mix(metal, g_fOverlayMetalness, k);
    prl = pearl(1.0 - worn) * (g_bPearlescentOnMetallicOnly > 0.5 ? mx : 1.0);
    prl = mix(prl, g_fOverlayPearlescentMask - worn, k);
    vec3 pc = mix(p.rgb, p.rgb * g_flColorBrightness, max(mx, g_nColorAdjustmentMode)), c;
    if (!ov.on) c = mix(pc, agedColor(pc, a), mx) * a.g;
    else c = mix(ovBlend(mix(sat(pc), gWCol, worn), ov, ba), ovBlend(agedColor(pc, a), ov, (1.0 - ow) * ba), mx) * a.g;
    col = mix(levels(c, lum(mix(pc, pc * uC[1].rgb, mx)), lvlMix(mix(pm, chm, mx))), gWCol, worn * nmx);

#else
    // custom paint job
    vec4 p = pattern();
    float dur = max(0.0, ss(0.0, 0.5, p.a)), soft = WS * dur, wt = wearTerm(false);
    Overlay ov = overlay(gM, vec3(0.0), 0);
    float ow = ovWear(ov, wt, soft), x = ((aw + wt) * wmul() + edgeBand(p.a)) * dur * ovDm(ov);
    float worn = ovWorn(ov, wornSs(x, soft), ow), ba = ovAlpha(ov, ow), k = ovMat(ov, ow, ba);
    vec4 g = grunge();
    float pm = mix(hasMetal() ? paintMetal() : M_g_flPaintMetalness, g_fOverlayMetalness, k), pr = mix(paintRough(), g_fOverlayRoughness, k);
    rough = mix(min(1.0, pr + (1.0 - g.a) * W * W * 0.5), gWMet.x, worn);
    metal = mix(pm, gWMet.y, worn);
    prl = mix(pearl(1.0 - worn), g_fOverlayPearlescentMask - worn, k);
    vec3 c = sat(p.rgb * g_flColorBrightness);
    if (ov.on) c = ovBlend(mix(c, gWCol, worn), ov, ba);
    col = mix(levels(c * g.rgb, lum(c), lvlMix(pm)), gWCol, worn);
#endif
    oColor = vec4(sat(col), 1.0);
    oSurface = vec4(sat(rough), sat(mix(uRemap.x, uRemap.y, metal)), sat(prl), 1.0);
}
""";
}
