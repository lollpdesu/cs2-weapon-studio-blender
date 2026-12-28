using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>The game's glove finishes as shaders: the classic csgo_customglove pass and the newer layered one (translations of the
/// add-on's glove_comp.py and glove2_comp.py). They read more textures than a graphics card takes at once, so the layers are
/// blended into intermediate textures first. In the sources $name is a parameter, $L(name) its value on the four layers (x),
/// $Ly(name) the same for y, $T(name) and $M(name) the place of a list of colours or of four colour matrices.</summary>
static class GloveShader
{
    const string Common = """
uniform int uHas;
uniform float uSize, uW;
in vec2 vUv;
layout(location = 0) out vec4 o0;
layout(location = 1) out vec4 o1;
const vec3 LUM = vec3(0.2125, 0.7154, 0.0721);
const float TEXEL = 0.0009765625;
float lum(vec3 c) { return dot(c, LUM); }
float sat(float x) { return clamp(x, 0.0, 1.0); }
vec2 sat(vec2 x) { return clamp(x, 0.0, 1.0); }
vec3 sat(vec3 x) { return clamp(x, 0.0, 1.0); }
float pw(float a, float b) { return pow(max(a, 0.0), b); }
float max3(vec3 c) { return max(c.x, max(c.y, c.z)); }
float ss(float a, float b, float x) { float d = b - a; float t = clamp((x - a) / (abs(d) < 1e-12 ? 1e-12 : d), 0.0, 1.0); return t * t * (3.0 - 2.0 * t); }
vec3 nrm(vec3 v) { return v / max(length(v), 1e-20); }
vec3 hemi(vec2 c) { float x = c.x + c.y - 1.00392162799835, y = c.x - c.y; return nrm(vec3(x, y, 1.0 - abs(x) - abs(y))); }
vec2 unhemi(vec3 n) { n /= abs(n.x) + abs(n.y) + abs(n.z); return vec2(n.x + n.y + 1.00392162799835, n.x - n.y + 1.00392162799835) * 0.5; }
vec3 toLin(vec3 c) { return mix(c * 0.0773993805, pow(max(c * 0.9478673339 + 0.0521327034, 0.0), vec3(2.4)), step(0.04045, c)); }
vec4 at(sampler2D t, vec2 uv, float scale) { return textureLod(t, uv, max(0.0, log2(float(textureSize(t, 0).x) * scale / uSize))); }
vec4 point(sampler2D t, vec2 uv) { vec2 s = vec2(textureSize(t, 0)); return texelFetch(t, ivec2(mod(floor(uv * s), s)), 0); }

""";

    // ------------------------------------------------------------------ the classic pass

    const string ClassicHead = """
uniform sampler2D tMask;
vec4 m;
float L(vec4 p) { return mix(mix(mix(p.x, p.y, m.x), p.z, m.y), p.w, m.z); }
vec4 L(vec4 a, vec4 b, vec4 c, vec4 d) { return mix(mix(mix(a, b, m.x), c, m.y), d, m.z); }
vec2 xf(vec4 r0, vec4 r1, vec2 p) { return vec2(p.x * r0.x + p.y * r0.y + r0.w, p.x * r1.x + p.y * r1.y + r1.w); }

""";

    const string Classic1 = Common + ClassicHead + """
uniform sampler2D tD1, tD2, tD3, tD4, tN1, tN2, tN3, tN4, tM1, tM2, tM3, tM4;
vec4 det(sampler2D t, vec2 uv, float s, float bp, float comp) { vec4 d = at(t, uv, s); d.xy = bp + d.xy * comp; return d; }
void main()
{
    m = at(tMask, vUv, 1.0);
    float s = L($L(g_fDetailScale));
    vec2 d = vUv * s;
    o0 = L(det(tD1, d, s, $g_fDetailBlackPoint1.x, $g_fDetailBlackPointCompensation1.x), det(tD2, d, s, $g_fDetailBlackPoint2.x, $g_fDetailBlackPointCompensation2.x),
           det(tD3, d, s, $g_fDetailBlackPoint3.x, $g_fDetailBlackPointCompensation3.x), det(tD4, d, s, $g_fDetailBlackPoint4.x, $g_fDetailBlackPointCompensation4.x));
    vec4 n = L(at(tN1, d, s), at(tN2, d, s), at(tN3, d, s), at(tN4, d, s)), g = L(at(tM1, d, s), at(tM2, d, s), at(tM3, d, s), at(tM4, d, s));
    o1 = vec4(n.rg, g.rg);
}
""";

    const string ClassicPattern = """
uniform sampler2D tDet, tPattern;
float dx_, dy_;
vec2 patternUv()
{
    vec2 p = vec2(vUv.x * $g_fFlipFixup.x, vUv.y);
    return xf($g_vPatternTexCoordXform0, $g_vPatternTexCoordXform1, p) + (dy_ * 2.0 - 1.0) * TEXEL * $g_fPatternDetailInfluence.x;
}
void detail(vec4 d) { dx_ = $g_fDetailBlackPoint1.x + d.x * $g_fDetailBlackPointCompensation1.x; dy_ = $g_fDetailBlackPoint1.x + d.y * $g_fDetailBlackPointCompensation1.x; }

""";

    const string Classic2 = Common + ClassicHead + ClassicPattern + """
uniform sampler2D tG1, tG2, tG3, tG4;
vec4 grunge(vec2 uv, float s) { return L(at(tG1, uv, s), at(tG2, uv, s), at(tG3, uv, s), at(tG4, uv, s)); }
void main()
{
    m = at(tMask, vUv, 1.0);
    detail(at(tDet, vUv, 1.0));
    float thick = 1.0;
    if ($g_bPattern.x != 0.0 && $g_nPatternMode.x < 1.5) { vec3 p = at(tPattern, patternUv(), length($g_vPatternTexCoordXform0.xy)).rgb; thick = (p.r + p.g + p.b) * $g_fPaintThickness.x; }
    vec2 g = xf($g_vGrungeTexCoordXform0, $g_vGrungeTexCoordXform1, vUv);
    float s = length($g_vGrungeTexCoordXform0.xy), k = TEXEL * L($L(g_fDamageNormalEdgeWidth)) * (1.0 + thick);
    o0 = grunge(g, s);
    o1 = vec4(grunge(g + vec2(-k, -k), s).a, grunge(g + vec2(-k, k), s).a, grunge(g + vec2(k, k), s).a, grunge(g + vec2(k, -k), s).a);
}
""";

    const string Classic3 = Common + ClassicHead + ClassicPattern + """
uniform sampler2D tNormals, tGrunge, tGrungeNear, tSurface, tNoise, tNormal;
layout(location = 2) out vec4 o2;
vec3 resat(vec3 base, vec3 dir, float l, float amount)
{
    if (amount <= 0.0) return mix(base, vec3(l), -amount);
    vec3 v = nrm(dir * lum(dir)) - 0.577, s = sat(nrm(v) * 2.0 + 1.0);
    float strength = sat(amount * pw(abs(dot(v, vec3(0.577))), 0.2));
    return mix(base, s * (l / max(lum(s), 1e-20)), strength);
}
vec3 tintOf(float i) { return uP[$T(g_vColorTint) + int(clamp(i + 0.5, 1.0, 8.0)) - 1].rgb; }
void main()
{
    m = at(tMask, vUv, 1.0);
    float W = pw(uW, $g_fWearExponent.x), flip = $g_fFlipFixup.x;
    vec4 det = at(tDet, vUv, 1.0), nn = at(tNormals, vUv, 1.0), grunge = at(tGrunge, vUv, 1.0), nearG = at(tGrungeNear, vUv, 1.0), surf = at(tSurface, vUv, 1.0);
    detail(det);
    float d_x = dx_, d_y = dy_, d_z = det.z;
    float lo = L($L(g_vDamageLevels)), hi = L($Ly(g_vDamageLevels)), edgeW = L($L(g_fDamageNormalEdgeWidth)), detGrunge = L($L(g_fDetailGrunge));
    float curv = pw(surf.r, L($L(g_fCurvaturePower)));
    float t = 1.0 - det.a;
    float roughD = sat((L($L(g_fDetailRoughnessContrast)) * (t * t * 0.85 - 0.35) + 0.5) * L($L(g_fDetailRoughnessBrightness)));
    float invDx = 1.0 - d_x;
    vec3 grgb = grunge.rgb;
    float glum = lum(grgb);
    vec4 noise = at(tNoise, vUv * 2.0, 2.0);
    vec3 nb = hemi(at(tNormal, vUv, 1.0).rg), nd = hemi(nn.rg);

    // the tint colour: eight steps of the mask's alpha, softened over nine taps
    vec3 tint = vec3(0.0);
    float pwt = 0.0, rep = clamp(floor($g_nPatternReplaceIndex.x + 0.5), 0.0, 7.0);
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            float w = x == 0 && y == 0 ? 0.319727898 : x == 0 || y == 0 ? 0.119047619 : 0.0510204062;
            float i = floor(point(tMask, vUv + vec2(x, y) * TEXEL * $g_fColorMaskBlur.x).a * 8.0);
            if (i > 7.5) continue;
            tint += w * uP[$T(g_vColorTint) + int(i)].rgb;
            if (i == rep) pwt += w;
        }

    bool patternOn = $g_bPattern.x != 0.0;
    int mode = int($g_nPatternMode.x + 0.5);
    float metalD = L($L(g_fDetailMetalness)), metal = metalD, sA2 = surf.a, dy2 = d_y, thick = 1.0, shadow = 1.0, rough2 = roughD, thickP = $g_fPaintThickness.x;
    vec3 nd2 = nd, pcol = vec3(0.0);
    vec2 puv = patternUv();
    float ps = length($g_vPatternTexCoordXform0.xy);
    if (mode == 1 || mode == 3 || !patternOn) pwt = 1.0;
    if (patternOn)
    {
        vec4 pat = at(tPattern, puv, ps);
        if (mode < 2)
        {
            float s = pat.r + pat.g + pat.b;
            if (thickP > 0.0)
            {
                vec3 pb = at(tPattern, puv, ps * 3.0).rgb;
                float sp = $g_fPaintShadowPower.x;
                float prod = mix(pw(1.0 - pb.r, sp), 1.0, pat.r) * mix(pw(1.0 - pb.g, sp), 1.0, pat.g) * mix(pw(1.0 - pb.b, sp), 1.0, pat.b);
                shadow = pw(mix(1.0, prod, pwt), 0.2);
            }
            float paint = sat(s) * pwt * sat(thickP - d_z * W * W * W * W), paint2 = paint * min(1.0, thickP);
            sA2 = surf.a - paint2 * $g_fPaintDurability.x;
            dy2 = mix(d_y, 0.5, paint);
            nd2 = mix(nd, vec3(0.0, 0.0, 1.0), paint2);
            thick = s * thickP;
            vec4 pal = $g_vPatternPaletteIndices;
            pcol = mix(mix(mix(tintOf(pal.x), tintOf(pal.y), pat.r), tintOf(pal.z), pat.g), tintOf(pal.w), pat.b);
            rough2 = roughD * mix(1.0, $g_fPatternRoughnessBrightness.x, paint2);
        }
        else pcol = pat.rgb;
        metal = mix(metalD, $g_fPatternMetalness.x, pwt);
    }
    vec3 tintLin = toLin(tint), pcolLin = toLin(pcol);
    float w1 = curv * sA2, cboost = L($L(g_fCurvatureWearBoost)) * curv, wm = sat(w1 * grunge.a + cboost);
    float dmg = ss(lo, hi, wm * W), ndmg = 1.0 - dmg, dmg2 = sat(dmg + sat(ss(lo, hi, wm * (W * 4.0))) * ndmg * d_z);
    vec3 albedo0 = patternOn ? mix(tintLin, mix(pcolLin, tintLin, dmg2), pwt) : tintLin;
    float alum = lum(albedo0);

    float per = uSize / 1024.0, q1 = dy2 * curv, q2 = d_x * curv, q3 = surf.r + surf.g + surf.b;
    vec2 e1 = abs(vec2(dFdx(q1), dFdy(q1))) * per, e2 = abs(vec2(dFdx(q2), dFdy(q2))) * per, e3 = abs(vec2(dFdx(q3), dFdy(q3))) * per;
    vec3 a18 = max(albedo0, albedo0 * (1.0 + curv * 0.5));
    float edge1 = (1.0 - e1.x) * (1.0 - e1.y) * sat(e1.x + e1.y), edge2 = (1.0 - e2.x) * (1.0 - e2.y) * sat(e2.x + e2.y);
    float r19 = min(1.0, mix(dy2, d_x, dmg2) + mix(edge1, edge2, dmg) * (1.0 - sat(e3.x)) * (1.0 - sat(e3.y)));
    vec3 n95 = nrm(max(a18, vec3(0.001)));
    vec3 a10 = sat(n95 * min(r19 / lum(n95), 3.0 * r19 * max3(a18)));
    float bleach = mix(W * surf.b * L($L(g_fWearBleaching)) * mix(d_z, 0.0, sat(thick - 1.0)), L($L(g_fDamageBleaching)), dmg);
    vec3 grime = resat(grgb, grgb, glum, L($L(g_fGrimeSaturation)));
    vec3 a23 = a10 * grgb * 2.0;
    vec3 c16 = mix(mix(a10, a23, detGrunge * (1.0 + W * detGrunge) * ndmg), grime * (1.0 + L($L(g_fGrimeBrightness))) * r19, bleach);
    vec3 c10 = resat(c16, albedo0, lum(c16), L($L(g_fDamageSaturation)));
    vec3 c69 = mix(c16, c10 * (1.0 + L($L(g_fDamageBrightness))), dmg);
    float gfac = ss(0.45, 0.75, (1.0 - surf.r * surf.g * surf.g) * W) * (1.0 - alum * 0.5) * L($L(g_fGrungeMax));
    vec3 c12 = mix(c69, grgb * c69, gfac);

    // small shifts of the hue over the noise
    float half_ = lum(c12) * 0.5;
    bool red = c12.r > c12.g && c12.r > c12.b, green = !red && c12.g > c12.r && c12.g > c12.b;
    vec3 k1 = vec3(0.6, 1.0, 0.0), k2 = vec3(0.2, 0.6, 1.0);
    vec3 v109 = red || green ? k1 + c12.zxy : k1, v125 = red ? k2 + c12.zyx : green ? k2 + c12.yzx : k2;
    float amt = pw(1.0 - alum, 3.5) * 0.3 + length(c12 - half_) * 0.15 + 0.05, g8 = pw(surf.g, 8.0);
    vec3 c17 = sat(mix(mix(resat(c12, v125, half_, amt), resat(c12, v109, half_, amt), sat(g8 * noise.r)), c12, sat(noise.b * (0.5 + g8 * 0.5))));

    // worn edges
    vec4 x4 = vec4(dmg);
    for (int i = 0; i < 4; i++) x4[i] -= ss(lo, hi, sat(nearG[i] * w1 + cboost) * W);
    vec2 acc = -(vec2(-1.0, -1.0) * x4.x + vec2(-1.0, 1.0) * x4.y + vec2(1.0, 1.0) * x4.z + vec2(1.0, -1.0) * x4.w);
    float sumabs = dot(abs(x4), vec4(1.0)), edge = sumabs * 0.25;
    vec2 off = acc * edgeW * 0.25, pn = vec2(0.0);
    if (patternOn && mode < 2)
    {
        float tt = TEXEL * thickP * (1.0 - edge) * 2.0;
        vec2 pacc = vec2(0.0);
        for (int i = 0; i < 4; i++)
        {
            vec2 c = vec2(i < 2 ? -1.0 : 1.0, i == 1 || i == 2 ? 1.0 : -1.0);
            vec3 q = at(tPattern, puv + c * tt, ps).rgb;
            float amount = (thick - (q.r + q.g + q.b) * thickP) * (sat(ndmg) * pwt);
            float keep = 1.0 - min(min(q.r, q.b - min(q.r, q.g)), q.g - q.r);
            pacc -= c * amount * keep * 0.5;
        }
        pn = vec2(dot(pacc, $g_vPatternTexRotationXform0.xy) * flip * -1.0, dot(pacc, $g_vPatternTexRotationXform1.xy));
    }
    vec3 ndam = hemi(nn.ba), n24 = mix(nd2, ndam, dmg);
    float con = L($L(g_fDetailNormalContrast));
    vec2 o = vec2(-dot(off, $g_vGrungeTexRotationXform0.xy), dot(off, $g_vGrungeTexRotationXform1.xy));
    vec3 normal = nrm(vec3(nb.xy + n24.xy * con - o + pn, nb.z));

    float metalF = mix(mix(metal, L($L(g_fDamageMetalness)), dmg), L($L(g_fDamageEdgeMetalness)), edge);
    float cloth = mix(L($L(g_fDetailCloth)), L($L(g_fDamageCloth)), max(dmg2, edge)) * (1.0 - metalF);
    float rough = mix(mix(mix(min(1.0, rough2), (1.0 - glum) + L($L(g_fGrungeRoughnessBrightness)), bleach),
        sat((L($L(g_fDamageRoughnessContrast)) * (invDx * invDx * 0.85 - 0.35) + 0.5) * L($L(g_fDamageRoughnessBrightness))), dmg), L($L(g_fDamageEdgeRoughness)), edge);
    vec3 levels = mix($g_vTextileAlbedoLevels.xyz, $g_vMetallicTextileAlbedoLevels.xyz, metalF), n79 = nrm(max(vec3(0.0003), c17));
    float target = mix(min(levels.x, lum(mix(a10, a23, detGrunge))), levels.z, sat(pw(max3(c17), levels.y)));
    vec3 albedo = mix(c17, n79 * target / max3(n79), W);
    float ao = surf.g * pw(n24.z, 0.2) * (1.0 - sumabs * 0.05) * mix(shadow, 1.0, dmg);
    o0 = vec4(sat(albedo), sat(ao));
    o1 = vec4(sat(rough), sat(metalF), sat(cloth), 1.0);
    o2 = vec4(unhemi(normal), 1.0, 1.0);
}
""";

    // ------------------------------------------------------------------ the layered pass

    /// <summary>Blends four textures A and four textures B by the layer weights, each with its own placement.</summary>
    const string Blend = Common + """
uniform sampler2D tId, tA1, tA2, tA3, tA4, tB1, tB2, tB3, tB4;
vec4 one(sampler2D t, int i) { vec3 p = vec3(vUv, 1.0); return at(t, vec2(dot(p, uP[i * 2].xyz), dot(p, uP[i * 2 + 1].xyz)), length(uP[i * 2].xy)); }
void main()
{
    vec4 w = at(tId, vUv, 1.0);
    float s3 = w.x + w.y + w.z;
    w.w = max(0.0, 1.0 - s3);
    w /= max(s3 + w.w, 1e-8);
    o0 = one(tA1, 0) * w.x + one(tA2, 1) * w.y + one(tA3, 2) * w.z + one(tA4, 3) * w.w;
    o1 = one(tB1, 4) * w.x + one(tB2, 5) * w.y + one(tB3, 6) * w.z + one(tB4, 7) * w.w;
}
""";

    const string Layered = Common + """
uniform sampler2D tId, tSN, tSubN, tSurfP, tSubP, tSurf, tSub, tGrime, tDamage, tPattern, tPatternProps, tTint, tObject, tNormal;
layout(location = 2) out vec4 o2;
vec4 w;
float L(vec4 p) { return dot(p, w); }
float last(vec4 p) { float o = 0.0; for (int i = 0; i < 4; i++) if (w[i] > 0.0) o = p[i] * w[i]; return o; }
float lastOn(vec4 p) { float o = 0.0; for (int i = 0; i < 4; i++) if (w[i] > 0.0) o = p[i] != 0.0 ? 1.0 : 0.0; return o; }
vec2 xf(vec4 r0, vec4 r1, vec2 p) { return vec2(p.x * r0.x + p.y * r0.y + r0.w, p.x * r1.x + p.y * r1.y + r1.w); }
vec3 adjust(int at_, vec3 c)
{
    vec4 c4 = vec4(c, 1.0);
    vec3 o = vec3(0.0);
    for (int i = 0; i < 4; i++) o += vec3(dot(c4, uP[at_ + i * 3]), dot(c4, uP[at_ + i * 3 + 1]), dot(c4, uP[at_ + i * 3 + 2])) * w[i];
    return o;
}
vec3 colorize(vec3 base, vec3 t, float a, float py)
{
    float mx = max3(t), mn = min(t.x, min(t.y, t.z)), satur = mx == 0.0 ? 0.0 : (mx - mn) / mx, l = lum(t);
    if (l <= 0.0) return base;
    float lb = max(dot(base, vec3(0.3, 0.59, 0.11)), 0.001);
    vec3 d = nrm(t) - 0.577, s = sat(nrm(d) * 2.0 + 1.0);
    float mul = mix(1.0, min(max(1.0 + 4.0 * (l - 0.5), mix(0.03, 0.134, py) / lb), mix(0.9, 0.98, py) / lb), a);
    return mix(base * mul, s * (l / max(lum(s), 1e-8)), sat(satur * pw(abs(dot(d, vec3(0.577))), 0.2)) * a);
}
void main()
{
    float W = pw(uW, $g_fWearExponent.x), texel = 1.0 / uSize, k5625 = 0.00048828125 / texel;
    w = at(tId, vUv, 1.0);
    float s3 = w.x + w.y + w.z;
    w.w = max(0.0, 1.0 - s3);
    w /= max(s3 + w.w, 1e-8);
    vec2 pu0 = xf($g_vPatternTexCoordXform0, $g_vPatternTexCoordXform1, vec2($g_bFlipFixup.x != 0.0 ? -vUv.x : vUv.x, vUv.y));
    vec2 pdist = $g_fPatternNormalDistortion.x * $g_vPatternTexCoordScale.xy;
    float ps = length($g_vPatternTexCoordXform0.xy);

    // the eight colours of the tint map, each edge smoothed over its neighbours
    float tw[8];
    vec4 acc = vec4(0.0);
    float patcov = 0.0;
    if (HAS_tTint)
    {
        vec2 ts = vec2(textureSize(tTint, 0));
        float id[9];
        for (int i = 0; i < 9; i++) id[i] = ceil(point(tTint, vUv + vec2(i % 3 - 1, i / 3 - 1) / ts).r * 7.0);
        for (int k = 0; k < 8; k++)
        {
            float n[9];
            for (int i = 0; i < 9; i++) n[i] = id[i] == float(k) ? 1.0 : 0.0;
            float c = n[4];
            bool keep = (c == n[1] && c == n[7]) || (c == n[3] && c == n[5]);
            float b = keep ? c : 0.03125 * (n[0] + n[2] + n[6] + n[8]) + 0.09375 * (n[2] + n[3] + n[5] + n[7]) + 0.5 * c;
            vec4 col = uP[$I(Color) + k];
            acc += vec4(col.rgb * col.a, col.a) * b;
            patcov += (uP[$I(Pattern) + k].x != 0.0 ? 1.0 : 0.0) * b;
        }
    }
    vec4 SN = at(tSN, vUv, 1.0), SubN = at(tSubN, vUv, 1.0), SurfP = at(tSurfP, vUv, 1.0), SubP = at(tSubP, vUv, 1.0), Surf = at(tSurf, vUv, 1.0), Sub = at(tSub, vUv, 1.0);
    vec3 nS = hemi(SN.ag), nSub = hemi(SubN.ag);
    vec4 pat = at(tPattern, pu0 - pdist * nS.xy, ps), pprops = at(tPatternProps, pu0 - pdist * nS.xy, ps), psub = at(tPattern, pu0 - pdist * nSub.xy, ps);
    float T = $g_fPatternTranslucencyThreshold.x, pa = pat.a, h97 = pa;
    bool embossOn = $g_bPatternPaintEmboss.x != 0.0;
    if (embossOn) { pat.a = ss(T, T + 0.04, pa); h97 = sat(pa * (1.0 + T) - T); }
    vec3 tint = acc.a > 0.0 ? acc.rgb / max(acc.a, 1e-8) : vec3(1.0);
    float tintA = acc.a;
    bool patternOn = $g_bPattern.x != 0.0, paintLayer = $g_bPatternPaintLayer.x != 0.0, branchA = patternOn && !paintLayer, respects = $g_fPatternPaintRespectsTintMask.x != 0.0;

    vec3 grimeRgb = at(tGrime, vUv, 1.0).rgb;
    float grimeA = L($L(g_fGrimeTranslucency)), dmgTex = at(tDamage, vUv, 1.0).r;
    float bevelEmboss = L($L(g_fDamageBevelEmboss)), heightSoft = L($L(g_fDamageHeightBlendSoftness)), bevelSoft = L($L(g_fDamageBevelBlendSoftness));
    float bevelMetal = L($L(g_fDamageBevelMetalness));
    vec4 ts4 = $L(g_bDamageBevelBlendToSubstrate);
    float toSub = L(vec4(notEqual(ts4, vec4(0.0))));
    vec2 dmgMM = vec2(L($L(g_vDamageMinMax)), L($Ly(g_vDamageMinMax)));

    float cov = 0.0, subA = tintA, surfA = tintA;
    vec3 subT = tint, surfT = tint;
    if (branchA)
    {
        cov = patcov * pat.a;
        float z = tintA == 0.0 ? 1.0 : 0.0, sp = psub.a, r196 = tintA > 0.0 ? sat(pat.a / max(tintA, 1e-8)) : z;
        subT = mix(tint, psub.rgb, max(z, sp) * cov);
        subA = max(tintA, sp * cov);
        surfT = mix(tint, pat.rgb, r196 * cov);
        surfA = max(tintA, pat.a * cov);
    }
    float surfMask = respects ? Surf.a : max(Surf.a, cov), subMask = respects ? Sub.a : max(Sub.a, cov), aSub = subA * L($L(g_fSubstrateCompositeColorTranslucency));
    vec3 cSurf = mix(Surf.rgb, colorize(adjust($M(g_mSurfaceColorAdjust), Surf.rgb), surfT, surfA, SurfP.y), surfMask);
    vec3 cSub = mix(Sub.rgb, colorize(adjust($M(g_mSubstrateColorAdjust), Sub.rgb), subT, aSub, SubP.y), subMask);
    vec3 cDmg = colorize(adjust($M(g_mDamageColorAdjust), Surf.rgb), subT, aSub, bevelMetal);
    vec3 cBevel = mix(cSurf, cDmg, lastOn($L(g_bDamageBevelUseTintMask)) > 0.5 ? surfMask : 1.0);
    vec3 cSurfBurn = adjust($M(g_mSurfaceBurnishingColorAdjust), Surf.rgb), cBevelBurn = adjust($M(g_mSurfaceBurnishingColorAdjust), cBevel);
    vec3 cSubBurn = adjust($M(g_mSubstrateBurnishingColorAdjust), Sub.rgb);
    vec2 rBevel = SN.rb * L($L(g_fDamageBevelRoughnessBrightness));
    rBevel.y = mix(rBevel.x, rBevel.y, L($L(g_fDamageBevelAnisotropy)));

    vec3 baseCol = cSurf;
    float height = SurfP.a, metalS = SurfP.y, clothS = SurfP.z * (1.0 - SurfP.y);
    vec2 nSurf = nS.xy, roughS = SN.rb;
    float hdx = dFdx(h97), hdy = dFdy(h97);
    if (branchA)
    {
        vec2 cb = $g_vPatternRoughnessContrastBrightness.xy;
        roughS = mix(roughS, sat(((roughS - 0.5) + cb.y) * cb.x + 0.5), cov * surfMask);
    }
    else if (patternOn && paintLayer)
    {
        float k = patcov * pat.a * (respects ? surfMask : 1.0);
        vec3 c105 = mix(cSurf, pat.rgb, k);
        if (embossOn)
        {
            float h98 = sat(h97 - T) * k, em = $g_fPatternEmboss.x;
            vec3 slope = nrm(cross(vec3(0.0, -texel, hdy), vec3(texel, 0.0, hdx)));
            vec3 nE = nrm(mix(vec3(0.0, 0.0, 1.0), vec3(0.0, 0.0, 1.0) + slope, em * k * k5625));
            nSurf = nS.xy + nE.xy;
            height = SurfP.a + (em < 0.0 ? 0.0 : h98);
            cBevel = mix(c105, pat.rgb, k);
            heightSoft = mix(heightSoft, 0.0, h98);
            bevelSoft = mix(bevelSoft, 0.01, h98);
            bevelEmboss = mix(bevelEmboss, max(0.0, em), h98);
        }
        baseCol = c105;
        metalS = mix(SurfP.y, pprops.x, k);
        clothS = mix(SurfP.z * (1.0 - SurfP.y), $g_fPatternCloth.x, k);
        roughS = mix(roughS, vec2(pprops.y), k);
    }

    // wear: the surface sinks into the substrate along the damage height
    vec4 op = HAS_tObject ? at(tObject, vUv, 1.0) : vec4(1.0, 0.0, 0.0, 0.0);
    float subH = SubP.a, hdiff = height - subH, hs = abs(heightSoft) < 1e-8 ? 1e-8 : heightSoft, bs = abs(bevelSoft) < 1e-8 ? 1e-8 : bevelSoft;
    float d = (((2.0 - (W * (dmgMM.y - dmgMM.x) + dmgMM.x)) - dmgTex) - op.y) - height + hdiff;
    float bevel = ss(-hs, hs, d * hdiff / hs), hh = max(min(height, sat(d)), subH), t = d / bs, e108 = ss(1.0 + bs, 1.0 - bs, t), e224 = sat(t);
    float burn = sat((W - 1.0) + op.z) * (hh + W), b100 = ss(L($L(g_vSubstrateBurnishingMinMax)), L($Ly(g_vSubstrateBurnishingMinMax)), burn), b77 = sat(burn);
    float ao = op.x * mix(mix(SubP.x, SurfP.x, bevel) * sat(1.0 - (((sat((hh + 0.01) / hs) * (1.0 - sat((hh - 0.01) / hs))) * bevel) * height) * 0.75), 1.0, b100);
    vec3 c98 = mix(cSub, cSubBurn, b100);
    float c129 = ss(L($L(g_vSurfaceBurnishingMinMax)), L($Ly(g_vSurfaceBurnishingMinMax)), burn);

    vec3 gN = HAS_tNormal ? hemi(at(tNormal, vUv, 1.0).rg) : vec3(0.0, 0.0, 1.0);
    float ns = mix(1.0, last($L(g_fBurnishingNormalScale)), b77);
    vec3 n237 = nrm(vec3(gN.xy + mix(nSub.xy, nSurf, bevel) * ns, gN.z));
    float bend = ss(-bs, bs, t) * e108 * ns * bevelEmboss * k5625 * hdiff;
    vec3 normal = nrm(mix(n237, n237 + nrm(cross(vec3(0.0, -texel, dFdy(t)), vec3(texel, 0.0, dFdx(t)))), bend));

    vec2 rough = mix(SubN.rb, mix(roughS, rBevel, e108), bevel) * mix(1.0, mix(last($L(g_fSubstrateBurnishingRoughnessBrightness)), last($L(g_fSurfaceBurnishingRoughnessBrightness)), e224), b77);
    float g112 = hh * ao * (W * 2.0);
    float grime = mix(ss(L($L(g_vSubstrateGrimeMinMax)), L($Ly(g_vSubstrateGrimeMinMax)), g112), ss(L($L(g_vSurfaceGrimeMinMax)), L($Ly(g_vSurfaceGrimeMinMax)), g112),
        mix(bevel, 1.0 - e108, toSub)) * (1.0 - min(rough.x, rough.y));
    float g134 = mix(grime, max(grime, L($L(g_fBurnishingGrime))), b77) * grimeA;
    rough = mix(rough, vec2(rough.x * L($L(g_fGrimeRoughnessBrightness))), g134);
    float metal = mix(mix(SubP.y, mix(metalS, bevelMetal, e108), bevel), L($L(g_fBurnishingMetalness)), b77) * (1.0 - g134);
    float cloth = mix(mix(SubP.z * (1.0 - SubP.y), mix(clothS, L($L(g_fDamageBevelCloth)), e108), bevel), L($L(g_fBurnishingCloth)), b77) * (1.0 - metal);
    vec3 albedo = mix(mix(c98, mix(mix(baseCol, cSurfBurn, c129), mix(mix(cBevel, cBevelBurn, c129), c98, toSub * (1.0 - e224)), e108), bevel), grimeRgb, g134);
    o0 = vec4(sat(albedo), sat(ao));
    o1 = vec4(sat(rough.x), sat(metal), sat(cloth), 1.0);
    o2 = vec4(unhemi(normal), 1.0, 1.0);
}
""";

    // ------------------------------------------------------------------ parameters

    static readonly Lazy<Dictionary<string, Dictionary<string, (Vector4 Default, byte[]? Expr)>>> Tables = new(() =>
    {
        var r = new Dictionary<string, Dictionary<string, (Vector4, byte[]?)>>();
        using var s = typeof(GloveShader).Assembly.GetManifestResourceStream("glove_params.txt")!;
        using var rd = new StreamReader(s);
        Dictionary<string, (Vector4, byte[]?)> cur = new();
        while (rd.ReadLine() is { } l)
        {
            if (l.StartsWith('[')) { r[l.Trim('[', ']')] = cur = new(StringComparer.OrdinalIgnoreCase); continue; }
            var p = l.Split(';');
            if (p.Length < 3) continue;
            var d = p[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            cur[p[0]] = (new Vector4(d.Length > 0 ? d[0] : 0, d.Length > 1 ? d[1] : 0, d.Length > 2 ? d[2] : 0, d.Length > 3 ? d[3] : 0), p[2].Length > 0 ? Convert.FromHexString(p[2]) : null);
        }
        return r;
    });

    /// <summary>The finish's values: every one is a vector, matrices are four of them, textures a path.</summary>
    sealed class Values
    {
        public readonly Dictionary<string, object> D = new(StringComparer.OrdinalIgnoreCase);
        public Vector4 V(string n) => D.TryGetValue(n, out var v) ? v switch { Vector4 x => x, Vector4[] a => a[0], _ => default } : default;
        public Vector4[] M(string n) => D.TryGetValue(n, out var v) && v is Vector4[] { Length: 4 } a ? a : [Vector4.UnitX, Vector4.UnitY, Vector4.UnitZ, Vector4.UnitW];
        public string Tex(string n) => D.TryGetValue(n, out var v) && v is string s ? s : "";

        public void Put(IEnumerable<KeyValuePair<string, object>> src)
        {
            foreach (var (k, v) in src) D[k] = v switch { float f => new Vector4(f), float[] a => new Vector4(a[0], a[1], a[2], a[3]), _ => v };
        }

        public void Derive(Dictionary<string, (Vector4 Default, byte[]? Expr)> table, Func<string, bool> skip, Func<string, Vector3> average)
        {
            var vars = new Dictionary<uint, object>();
            foreach (var (k, v) in D) if (v is Vector4 or string) vars[VfxExpr.Hash(k)] = v;
            foreach (var (name, (_, expr)) in table)
            {
                // the wear stays what the slider says: the shader raises it to its exponent itself
                if (expr == null || skip(name) || name == "g_fWearProgress") continue;
                try
                {
                    var r = VfxExpr.Run(expr, vars, name.StartsWith("g_m"), average);
                    D[name] = r.Length == 4 ? r : r[0];
                }
                catch (Exception e) when (e is NotSupportedException or InvalidDataException or ArgumentException) { Console.Error.WriteLine($"gloves: {name}: {e.Message}"); }
            }
        }
    }

    /// <summary>Replaces the $ names in a source by places in the parameter array and lists what goes there.</summary>
    static (string Source, List<Func<Values, Vector4>> Fill) Compile(string src)
    {
        var fill = new List<Func<Values, Vector4>>();
        var seen = new Dictionary<string, int>();
        var body = Regex.Replace(src, @"\$(?:(L|Ly|T|M|I)\((\w+)\)|(\w+))", m =>
        {
            var kind = m.Groups[1].Value;
            var name = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            if (!seen.TryGetValue(kind + ":" + name, out var at))
            {
                seen[kind + ":" + name] = at = fill.Count;
                switch (kind)
                {
                    case "L": fill.Add(v => new(v.V(name + "1").X, v.V(name + "2").X, v.V(name + "3").X, v.V(name + "4").X)); break;
                    case "Ly": fill.Add(v => new(v.V(name + "1").Y, v.V(name + "2").Y, v.V(name + "3").Y, v.V(name + "4").Y)); break;
                    case "T": for (int i = 1; i <= 8; i++) { var n = name + i; fill.Add(v => v.V(n)); } break;
                    case "I": for (int i = 1; i <= 8; i++) { var n = (name == "Pattern" ? "g_bId" : "g_vId") + i + name; fill.Add(v => v.V(n)); } break;
                    case "M":
                        for (int i = 1; i <= 4; i++)
                            for (int r = 0; r < 3; r++) { var (n, row) = (name + i, r); fill.Add(v => v.M(n)[row]); }
                        break;
                    default: fill.Add(v => v.V(name)); break;
                }
            }
            return kind is "T" or "M" or "I" ? at.ToString() : $"uP[{at}]";
        });
        return ($"uniform vec4 uP[{(fill.Count > 0 ? fill.Count : 16)}];\n" + body, fill);
    }

    sealed record Pass(string Name, string Source, string[] Samplers, List<Func<Values, Vector4>> Fill, bool[] Outputs);

    static Pass Make(string name, string src, string samplers, params bool[] outputs)
    {
        var s = samplers.Split(' ');
        var (body, fill) = Compile(src);
        var has = string.Concat(s.Select((n, i) => $"#define HAS_{n} ((uHas & {1 << i}) != 0)\n"));
        return new Pass(name, has + body, s, fill, outputs);
    }

    static readonly Lazy<Pass[]> Passes = new(() =>
    [
        Make("glove1", Classic1, "tMask tD1 tD2 tD3 tD4 tN1 tN2 tN3 tN4 tM1 tM2 tM3 tM4", false, false),
        Make("glove2", Classic2, "tMask tDet tPattern tG1 tG2 tG3 tG4", false, false),
        Make("glove3", Classic3, "tMask tDet tPattern tNormals tGrunge tGrungeNear tSurface tNoise tNormal", true, false, false),
        Make("layers", Blend, "tId tA1 tA2 tA3 tA4 tB1 tB2 tB3 tB4", false, false),
        Make("layersColor", Blend, "tId tA1 tA2 tA3 tA4 tB1 tB2 tB3 tB4", true, true),
        Make("glove4", Layered, "tId tSN tSubN tSurfP tSubP tSurf tSub tGrime tDamage tPattern tPatternProps tTint tObject tNormal", true, false, false),
    ]);

    static BakeStage Stage(int pass, Vector4[] values, params string[] textures)
    {
        var p = Passes.Value[pass];
        return new BakeStage { Program = p.Name, Fragment = p.Source, Samplers = p.Samplers, Textures = textures, Params = values, Outputs = p.Outputs, Size = 1024 };
    }

    static Vector4[] Fill(int pass, Values v) => Passes.Value[pass].Fill.Select(f => f(v)).ToArray();

    /// <summary>How a glove finish is built: a classic glove material (with the composite material that rolls its placement), or a
    /// newer composite material.</summary>
    public sealed record Finish(string Vmat, string SeedMat, string CompMat);

    public static Finish? Find(GameFiles game, PaintKit kit)
    {
        var names = new[] { kit.VmtName, kit.Name }.Where(n => n.Length > 0).ToList();
        if (names.FirstOrDefault(n => game.Exists($"gloves/paints/{n}.vmat_c")) is { } vm)
            return new($"gloves/paints/{vm}.vmat", names.Prepend(vm).FirstOrDefault(n => game.Exists($"gloves/paints/{n}.vcompmat_c")) is { } sm ? $"gloves/paints/{sm}.vcompmat" : "", "");
        if (kit.CompMat.Length > 0 && game.Exists(Kv.Compiled(kit.CompMat))) return new("", "", kit.CompMat);
        foreach (var n in names)
        {
            // a composite material that wraps a classic one
            var path = $"gloves/paints/{n}.vcompmat";
            if (Kv.Data(game, path) is not { } kv) continue;
            foreach (var v in Strings(kv).Select(Kv.Path).Where(p => p.EndsWith(".vmat")))
                if (Params.Read(game, v, false)?.ContainsKey("g_vColorTint1") == true) return new(v, path, "");
        }
        return null;
    }

    static IEnumerable<string> Strings(ValveKeyValue.KVObject o)
    {
        if (o.IsCollection) return o.Values.SelectMany(Strings);
        if (o.IsArray) return Kv.Items(o).SelectMany(Strings);
        return o.ValueType == ValveKeyValue.KVValueType.String ? [o.ToString()] : [];
    }

    /// <summary>The bake of one hand: target is the hand's material on the glove model.</summary>
    public static (BakeData Bake, float Sheen) Build(GameFiles game, Finish f, Params target, int seed, float wear, bool pw, Func<string, bool, string> want)
    {
        Vector3 Average(string path)
        {
            using var r = Kv.Open(game, path, pw);
            return r?.DataBlock is ValveResourceFormat.ResourceTypes.Texture t ? new(t.Reflectivity.X, t.Reflectivity.Y, t.Reflectivity.Z) : Vector3.One;
        }
        var v = new Values();
        var bake = new BakeData { Glove = true };
        if (f.CompMat.Length == 0)
        {
            var table = Tables.Value["classic"];
            foreach (var (k, (d, _)) in table) v.D[k] = d;
            v.D["g_fFlipFixup"] = new Vector4(1);
            var mat = Params.Read(game, f.Vmat, pw) ?? throw new FileNotFoundException("glove material not found: " + f.Vmat);
            v.Put(mat);
            if (f.SeedMat.Length > 0)
                try
                {
                    var p = CompositeMaterial.Load(game, f.SeedMat, pw).Evaluate(game, target, seed, wear, pw).Passes.GetValueOrDefault("g_tColor");
                    foreach (var n in new[] { "g_fGrungeTexCoordOffset", "g_fGrungeTexCoordRotation", "g_fPatternTexCoordOffset", "g_fPatternTexCoordRotation", "g_bFlipFixup" })
                        if (p != null && p.TryGetValue(n, out var x)) v.Put([new(n, x)]);
                }
                catch (Exception e) when (e is FileNotFoundException or InvalidDataException) { Console.Error.WriteLine("gloves: " + e.Message); }
            v.D["g_fWearProgress"] = new Vector4(wear);
            v.Derive(table, n => n is "g_bPattern" or "g_nOutputMode", Average);
            v.D["g_bPattern"] = new Vector4(mat.On("F_PATTERN") ? 1 : 0);
            string T(string n) => want(v.Tex(n), false);
            string[] Four(string n) => [T(n + "1"), T(n + "2"), T(n + "3"), T(n + "4")];
            bake.Stages.Add(Stage(0, Fill(0, v), [T("g_tLayerMask"), .. Four("g_tDetail"), .. Four("g_tDetailNormal"), .. Four("g_tDamageNormal")]));
            bake.Stages.Add(Stage(1, Fill(1, v), [T("g_tLayerMask"), "@0.0", T("g_tPattern"), .. Four("g_tGrunge")]));
            bake.Stages.Add(Stage(2, Fill(2, v), T("g_tLayerMask"), "@0.0", T("g_tPattern"), "@0.1", "@1.0", "@1.1", T("g_tSurface"), T("g_tNoise"), T("g_tNormal")));
            return (bake, v.V("g_flSheenScale").X);
        }
        else
        {
            var table = Tables.Value["layered"];
            foreach (var (k, (d, _)) in table) v.D[k] = d;
            var ev = CompositeMaterial.Load(game, f.CompMat, pw).Evaluate(game, target, seed, wear, pw);
            var color = ev.Passes.GetValueOrDefault("g_tColor") ?? new Params();
            v.Put(color);
            if (ev.Values.TryGetValue("paint", out var paint)) v.Put(paint);
            v.D["g_fWearProgress"] = new Vector4(wear);
            if (ev.Values.TryGetValue("instance_params", out var inst)) v.Put(inst.Where(x => x.Value is not string));
            v.D["g_bFlipFixup"] = new Vector4(color.F("g_bFlipFixup"));
            v.Derive(table, n => n.StartsWith("F_") || n is "g_nOutputMode" or "g_bPattern" or "g_bPatternPaintLayer" or "g_bPatternPaintEmboss", Average);
            v.D["g_bPattern"] = new Vector4(v.V("F_PATTERN").X != 0 ? 1 : 0);
            v.D["g_bPatternPaintLayer"] = new Vector4(v.V("F_PATTERN_PAINT").X != 0 ? 1 : 0);
            v.D["g_bPatternPaintEmboss"] = new Vector4(v.V("F_PUFFY_PAINT").X != 0 ? 1 : 0);
            string T(string n, bool srgb = false) => want(v.Tex(n), srgb);
            string[] Four(string n, bool srgb = false) => [T(n + "1", srgb), T(n + "2", srgb), T(n + "3", srgb), T(n + "4", srgb)];
            var uv = new List<Vector4>();
            for (int i = 1; i <= 4; i++) { var (s, o) = (v.V("g_vUvScale" + i), v.V("g_vUvOffset" + i)); uv.Add(new(s.X, 0, o.X, 0)); uv.Add(new(0, s.Y, o.Y, 0)); }
            Vector4[] twice = [.. uv, .. uv];
            IEnumerable<Vector4> Scaled(string xform, string scale)
            {
                var (a, b) = (v.V(xform + "0"), v.V(xform + "1"));
                for (int i = 1; i <= 4; i++) { var s = v.V(scale + i).X; yield return new Vector4(a.X, a.Y, a.W, 0) * s; yield return new Vector4(b.X, b.Y, b.W, 0) * s; }
            }
            var id = T("g_tLayerId");
            bake.Stages.Add(Stage(3, twice, [id, .. Four("g_tSurfaceNormal"), .. Four("g_tSubstrateNormal")]));
            bake.Stages.Add(Stage(3, twice, [id, .. Four("g_tSurfaceProperties"), .. Four("g_tSubstrateProperties")]));
            bake.Stages.Add(Stage(4, twice, [id, .. Four("g_tSurface", true), .. Four("g_tSubstrate", true)]));
            bake.Stages.Add(Stage(4, [.. Scaled("g_vGrimeTexCoordXform", "g_fGrimeUvScale"), .. Scaled("g_vDamageTexCoordXform", "g_fDamageUvScale")], [id, .. Four("g_tGrime", true), .. Four("g_tDamage")]));
            bake.Stages.Add(Stage(5, Fill(5, v), id, "@0.0", "@0.1", "@1.0", "@1.1", "@2.0", "@2.1", "@3.0", "@3.1", T("g_tPattern", true), T("g_tPatternProperties"), T("g_tTintId"), T("g_tObjectProperties"), T("g_tNormal")));
            var sheen = v.V("g_flSheenScale").X;
            return (bake, sheen == 0 ? 0.667f : sheen);
        }
    }
}
