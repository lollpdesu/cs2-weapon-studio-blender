namespace CS2WeaponStudio.View3D;

/// <summary>The shaders that draw the scene. Space: model axes in inches (X forward, Y left, Z up), V pointing down, normal maps
/// hemi-octahedral as the game stores them: world normal = T * x - cross(N, T) * sign * y + N * z.</summary>
static class Shaders
{
    public static string Header(bool es) => (es ? "#version 300 es\n" : "#version 330 core\n")
        + "precision highp float;\nprecision highp int;\nprecision highp sampler2D;\nprecision highp samplerCube;\nprecision highp sampler3D;\n";


    /// <summary>A triangle that covers the target; vUv runs 0..1 with the target's first row at v = 0.</summary>
    public const string FullscreenVertex = """
out vec2 vUv;
void main()
{
    vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
    vUv = p;
    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
}
""";
    public const string FireLayerVertex = """
out vec2 vUv;
uniform float uDepth;
void main()
{
    vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
    vUv = p;
    gl_Position = vec4(p * 2.0 - 1.0, uDepth, 1.0);
}
""";

    public const string MeshVertex = """
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec4 aTangent;
layout(location = 3) in vec2 aUv0;
layout(location = 4) in vec2 aUv1;
layout(location = 5) in uvec4 aBones;
layout(location = 6) in vec4 aWeights;
layout(std140) uniform Bones { vec4 uBones[600]; };     // three rows per bone
uniform mat4 uModel, uViewProj;
uniform bool uSkinned, uFlat;         // uFlat: laid out as the first UV map has it, for texture files
uniform vec2 uShift;                // moved by this much there
uniform vec3 uCentre;               // of a charm's liquid, on the resting model
out vec3 vPos, vNormal, vRest, vRestNormal;
centroid out vec3 vInside;          // the normal again, always taken inside the triangle
flat out vec3 vCentre, vBoneUp;
out vec4 vTangent;
out vec2 vUv0, vUv1;
invariant gl_Position;
vec3 bone(uint b, vec4 v) { int i = int(b) * 3; return vec3(dot(uBones[i], v), dot(uBones[i + 1], v), dot(uBones[i + 2], v)); }
vec3 blend(vec4 v) { return bone(aBones.x, v) * aWeights.x + bone(aBones.y, v) * aWeights.y + bone(aBones.z, v) * aWeights.z + bone(aBones.w, v) * aWeights.w; }
void main()
{
    vec3 p = aPos, n = aNormal, t = aTangent.xyz;
    if (uSkinned) { p = blend(vec4(p, 1.0)); n = blend(vec4(n, 0.0)); t = blend(vec4(t, 0.0)); }
    vec4 w = uModel * vec4(p, 1.0);
    vPos = w.xyz;
    vNormal = mat3(uModel) * n;
    vNormal *= inversesqrt(max(dot(vNormal, vNormal), 1e-12));
    vInside = vNormal;
    vTangent = vec4(mat3(uModel) * t, aTangent.w);
    vUv0 = aUv0;
    vUv1 = aUv1;
    vRest = aPos;
    vRestNormal = aNormal;
    vCentre = (uModel * vec4(uSkinned ? bone(aBones.x, vec4(uCentre, 1.0)) : uCentre, 1.0)).xyz;
    vBoneUp = mat3(uModel) * (uSkinned ? bone(aBones.x, vec4(0.0, 0.0, 1.0, 0.0)) : vec3(0.0, 0.0, 1.0));
    gl_Position = uFlat ? vec4(aUv0 * 2.0 - 1.0 + uShift, 0.0, 1.0) : uViewProj * w;
}
""";

    /// <summary>Lighting shared by the weapon and the stickers: a studio environment, prefiltered by roughness.</summary>
    const string Lighting = """
in vec3 vPos, vNormal, vRest, vRestNormal;
centroid in vec3 vInside;
in vec4 vTangent;
in vec2 vUv0, vUv1;
uniform samplerCube uEnv;
uniform mat4 uEnvRot;               // model axes -> the studio's (the studio stands still, the item turns)
uniform float uEnvMips;
uniform vec4 uSh[9];
uniform vec3 uEye, uKey;            // the camera, and the direction to the key light
uniform float uMirror;              // -1 when the view is mirrored (left hand)
uniform int uMap;                   // 0: lit, else one map as it is: 1 base colour, 2 roughness, 3 metalness, 4 normal map, 5 occlusion
uniform bool uFile;                 // the map is for a file: its numbers as they are
layout(location = 0) out vec4 oColor;

const vec3 LUM = vec3(0.2125, 0.7154, 0.0721);
float lum(vec3 c) { return dot(c, LUM); }
float sat(float x) { return clamp(x, 0.0, 1.0); }
vec3 sat(vec3 x) { return clamp(x, 0.0, 1.0); }
float pw(float a, float b) { return pow(max(a, 0.0), b); }
float max3(vec3 c) { return max(c.x, max(c.y, c.z)); }
float ss(float a, float b, float x) { float t = clamp((x - a) / (b - a), 0.0, 1.0); return t * t * (3.0 - 2.0 * t); }

vec3 irradiance(vec3 n)
{
    n = mat3(uEnvRot) * n;
    return max(vec3(0.0), uSh[0].rgb + uSh[1].rgb * n.y + uSh[2].rgb * n.z + uSh[3].rgb * n.x + uSh[4].rgb * n.x * n.y + uSh[5].rgb * n.y * n.z
        + uSh[6].rgb * (3.0 * n.z * n.z - 1.0) + uSh[7].rgb * n.x * n.z + uSh[8].rgb * (n.x * n.x - n.y * n.y));
}
vec3 reflection(vec3 r, float rough) { return textureLod(uEnv, mat3(uEnvRot) * r, rough * uEnvMips).rgb; }
vec2 envBrdf(float rough, float nv)
{
    vec4 r = rough * vec4(-1.0, -0.0275, -0.572, 0.022) + vec4(1.0, 0.0425, 1.04, -0.04);
    float a = min(r.x * r.x, exp2(-9.28 * nv)) * r.x + r.y;
    return vec2(-1.04, 1.04) * a + r.zw;
}
// diffuse and specular colour apart, as the weather leaves them; f90: the reflection at grazing angles
vec3 light(vec3 diffuse, vec3 f0, float f90, float rough, vec3 n, vec3 v)
{
    // normals that lean away from the camera reflect what is just above the horizon
    float nv = dot(n, v);
    if (nv < 0.02) { n = normalize(n + v * (0.02 - nv)); nv = 0.02; }
    rough = clamp(rough, 0.03, 1.0);
    vec2 ab = envBrdf(rough, nv);
    vec3 fss = f0 * ab.x + ab.y * f90;
    // what rough metal scatters more than once
    vec3 ms = 1.0 + f0 * (1.0 / max(ab.x + ab.y, 0.1) - 1.0);
    return diffuse * irradiance(n) + reflection(reflect(-v, n), rough) * fss * ms;
}
vec3 hemi(vec2 c)
{
    float x = c.x + c.y - 1.00392162799835, y = c.x - c.y;
    return normalize(vec3(x, y, 1.0 - abs(x) - abs(y)));
}
struct Frame { vec3 t, b, n; };
Frame frame(bool flip)
{
    Frame f;
    // a triangle that only touches the pixel: the normal at the pixel's centre lies outside of it and may point anywhere
    f.n = normalize(dot(vNormal, vNormal) >= 1.01 ? vInside : vNormal);
    if (flip && gl_FrontFacing != (uMirror > 0.0)) f.n = -f.n;
    f.t = vTangent.xyz - f.n * dot(f.n, vTangent.xyz);
    f.t = dot(f.t, f.t) > 1e-8 ? normalize(f.t) : normalize(cross(f.n, vec3(0.3, 0.8, 0.5)));
    f.b = cross(f.n, f.t) * (vTangent.w < 0.0 ? -1.0 : 1.0);
    return f;
}
// w: x along the tangent, y against V, z along the normal
vec3 toWorld(Frame f, vec3 w) { return normalize(f.t * w.x - f.b * w.y + f.n * w.z); }
// tight curves reflect as if they were rougher: so thin edges shine evenly instead of sparkling
float curved(vec3 n) { vec3 a = dFdx(n), b = dFdy(n); return pow(sat(max(dot(a, a), dot(b, b))), 0.333); }
// the screen shows the stored number: 0.5 is the middle grey of the texture, not of the light
vec3 raw(vec3 v) { v = clamp(v, 0.0, 1.0); return uFile ? v : mix(v / 12.92, pow((v + 0.055) / 1.055, vec3(2.4)), step(0.04045, v)); }
// n: tangent space, green up as Blender has it
vec3 showMap(vec3 color, float rough, float metal, vec3 n, float ao) { return uMap == 1 ? sat(color) : uMap == 2 ? raw(vec3(rough)) : uMap == 3 ? raw(vec3(metal)) : uMap == 5 ? raw(vec3(ao)) : raw(n * 0.5 + 0.5); }
// what is brighter than the screen can show rolls off instead of clipping
// the picture keeps bright light: up to 0.7 as it is, everything above between 0.7 and 1 (so smooth edges stay smooth); see OPENED
vec3 expose(vec3 c) { vec3 x = max(c, 0.0); vec3 h = max(x - 0.7, 0.0); return min(x, 0.7) + 0.3 * h / (h + 0.3); }

// ---- rain and frost, step by step as the game's weapon and character shaders do them: the rain wets the item itself, stickers lie
// on top of it, the frost comes last and covers both
uniform sampler2D tDrops, tFrost;
uniform vec4 uWeather;              // wetness, frost, seconds, kind: 0 weapon, 1 gloves and sleeves, 2 the same with bare skin in it
struct Rain { float w, phase, drop, mask, density; vec2 n, uv, dx, dy; };
struct Wet { float dark, porous, shine; vec3 n; };
struct Look { vec3 diffuse, f0; float f90, rough, cloth; vec3 n, sheen; float white, fd; };

// the drops at a place of the first UV map, and where that map is read under them
Rain rainAt(vec2 uv, vec3 ng)
{
    Rain r = Rain(uWeather.w > 0.5 ? sat(uWeather.x) * 1.1 : uWeather.x, 0.0, 0.0, 0.0, 0.25, vec2(0.0), uv, dFdx(uv), dFdy(uv));
    if (uWeather.x <= 0.0 && uWeather.y <= 0.0) return r;
    // UV area for an area of the surface: how finely the triangle is textured
    float ratio = abs(r.dx.x * r.dy.y - r.dx.y * r.dy.x) / max(length(cross(dFdx(vPos), dFdy(vPos))), 1e-9);
    r.density = max(sqrt(ratio), 1e-6);
    if (r.w <= 0.0) return r;
    vec4 d = texture(tDrops, uv * (ratio < 0.002 ? 7.5 : 2.5));
    r.n = vec2(d.x * 2.0 - 1.0, 1.0 - d.y * 2.0);
    r.mask = d.a;
    r.phase = d.z + vRest.x * 0.01;
    r.drop = sat((r.w * 0.25 - fract(r.phase + uWeather.z * 0.1)) * 4.995) * sat((ng.z + 0.75) * 4.0);
    r.uv = uv + r.n * (-0.02 * r.drop * r.mask);
    return r;
}

// what the water does to a surface: porous ones drink it and get darker, others get glossy and show the drops' shape
Wet wetAt(Rain r, Frame f, vec3 nmap, float rough, float cloth, float ao)
{
    float ws = sat(r.w), porous = mix(sat((rough - 0.75) * 4.0), 1.0, cloth), lens = r.drop * (1.0 - porous);
    float dark = sat(r.drop * r.mask + ws * 0.5) * (porous * 0.75 + 0.25) * ws;
    float wave = (cos((r.phase + uWeather.z * 0.2) * 6.2831853) * 0.5 + 0.5) * ws * 0.2;
    vec3 n1 = normalize(f.n + (nmap - f.n) * (1.0 + dark * 1.5));
    vec3 nd = normalize(f.t * r.n.x + f.b * r.n.y + f.n * sqrt(1.0 - sat(dot(r.n, r.n))));
    return Wet(dark, porous, ao * sat(lens * r.mask * 4.0 + wave + r.w * 0.4), normalize(mix(n1, nd, lens)));
}
vec3 soaked(vec3 c, float dark) { return mix(c, pow(max(c, 0.0), vec3(1.6)) * 0.6, dark); }

vec3 bumped(vec3 n, float h)
{
    vec3 sx = dFdx(vPos), sy = dFdy(vPos), r1 = cross(sy, n), r2 = cross(n, sx);
    float det = dot(sx, r1);
    vec3 g = sign(det) * (dFdx(h) * r1 + dFdy(h) * r2);
    return normalize(abs(det) * n - g);
}

// how much a place of the item's colour texture differs from its surroundings: there the frost takes hold
float detailOf(sampler2D t, Rain r)
{
    vec2 size = vec2(textureSize(t, 0));
    float lod = log2(max(max(length(r.dx * size), length(r.dy * size)), 1e-6));
    float around = lum(textureLod(t, r.uv, max(log2(max(size.x, size.y) / 64.0), lod + 2.0)).rgb), here = lum(textureLod(t, r.uv, lod).rgb);
    return sat(abs(around - here) / max(around, 0.001) * 2.0);
}

// nmap: the surface's normal without water; detail: see above; skin: how much of it is bare skin, which gets cold instead of white
void frost(inout Look k, Rain r, Frame f, vec3 v, vec3 nmap, float metal, float ao, float detail, float skin)
{
    bool character = uWeather.w > 0.5;
    float amount = character && r.w > 0.0 ? 0.0 : uWeather.y * 0.85;
    if (amount <= 0.0) return;
    const float C = 0.7986355, S = 0.601815;
    float scale = exp2(floor(log2(0.25 / r.density) + 0.5)), coarse = scale * 0.125;
    float far = textureGrad(tFrost, r.uv * coarse + 0.37, r.dx * coarse, r.dy * coarse).b;
    float p2 = sat(max((k.rough - 0.75) * 4.0, k.cloth)), p1 = 1.0 - p2;
    mat2 turn = mat2(C, S, -S, C);
    vec2 q = (r.uv + vec2(dot(v, f.t), dot(v, f.b)) / max(dot(v, f.n), 0.25) * (-0.01 * r.density)) * scale;
    vec4 ft = textureGrad(tFrost, turn * q, turn * r.dx * (scale * 0.8408964), turn * r.dy * (scale * 0.8408964));
    vec2 fn = ft.xy * 2.0 - 1.0;
    fn = vec2(fn.x * C + fn.y * S, fn.y * C - fn.x * S);
    // it grows where the surface is open (no occlusion), bumpy and on top
    float curv = sat(length(nmap - f.n));
    float e = sat(mix(1.0, curv, 0.4) * pw(ao, 16.0) * mix(1.0, sat(normalize(vRestNormal).z), 0.2) + 0.2);
    if (character) e = mix(e, 1.0, 1.0 - ss(0.0, 24.0, vRest.z));
    float ao2 = ao * ao * (1.0 - curv);
    float smoothed = sat(mix(e, e * ft.b, 0.6) + (far - 0.5) * 0.3), rough = sat(e * mix(1.0, far, 0.2) * mix(0.7, 1.0, ao2));
    float lag = mix(smoothed, rough, p2) - 1.0 + amount * 0.46;
    float s0 = sat(lag * mix(8.0, 2.5, p2)), lw = sat(lag * 2.5), white0 = mix(s0, max(s0, lw), p2);
    float g = (mix(mix(0.8, 1.0, metal), 1.0, k.cloth) * (1.0 - skin) + skin * detail * 0.9) * 0.5 + detail * 1.8;
    if (skin > 0.0)
    {
        float bent = length(fwidth(vNormal)) / max(length(fwidth(vPos)), 1e-6);
        vec3 cold = sat(mix(k.diffuse, vec3(0.8, 0.9, 1.1) * lum(k.diffuse), 0.5) * mix(vec3(1.0), vec3(1.35, 0.98, 1.1), sat(bent * 2.0)));
        k.diffuse = mix(k.diffuse, cold, sat(amount * skin * (1.0 - detail)));
    }
    float glint = mix(mix(0.02, 0.0, p2), 1.0, max(lw * lw, mix(sat(length(fn) * 3.0), ft.a, p2)));
    float white = sat(white0 * glint * mix(0.3, 2.7 * mix(0.5, 1.0, ao2), p2) * (0.75 + pw(1.0 - sat(dot(nmap, v)), 3.0)) * mix(1.0, sat(ft.a * 0.5 + 0.5), p2) * g);
    vec3 nb = bumped(nmap, white * mix(0.01, 0.05, p2)), fc = normalize(vec3(fn, 1.0));
    if (r.w <= 0.0) k.n = normalize(mix(nb, normalize(f.t * fc.x + f.b * fc.y + nb * fc.z), white0 * g * (1.0 - p2 * 0.9)));
    k.rough = max(mix(k.rough, 0.4, white0 * g * mix(0.5, 1.0, lw)), 0.0);
    k.diffuse = mix(k.diffuse, vec3(0.8, 0.86, 0.92), white);
    k.f0 = mix(k.f0, vec3(0.02), white * 0.6);
    k.fd = mix(k.fd, 0.02, white * 0.6);
    k.cloth *= 1.0 - white * 0.5 * p1;
    k.sheen = mix(mix(k.sheen * (1.0 - white * 0.5 * p1), vec3(0.02), white * 0.6), vec3(0.48, 0.516, 0.552), white * p2 * k.cloth);
    k.white = white;
}

// diffuse and specular colour back into a base colour and a metalness, for the maps
void unmix(Look k, float metal, out vec3 base, out float m)
{
    float d = lum(k.diffuse), s = lum(k.f0), b = max(min(k.fd, s), 1e-5), p = d + s - 2.0 * b, q = sqrt(max(p * p - 4.0 * b * (b - s), 0.0));
    float r1 = (q - p) / (2.0 * b), r2 = (-q - p) / (2.0 * b);
    m = sat(abs(r1 - metal) < abs(r2 - metal) ? r1 : r2);
    base = max(k.diffuse + k.f0 - (1.0 - m) * b, 0.0);
}

""";

    public static readonly string MeshFragment = Mesh(false), CharmFragment = Mesh(true);

    const string CharmInputs = """
uniform sampler2D tTintMask, tDetail, tRefractMask, tBehind;
vec3 opened(vec3 e) { e = clamp(e, 0.0, 0.995); vec3 y = max(e - 0.7, 0.0); return min(e, 0.7) + 0.3 * y / (0.3 - y); }
uniform vec4 uRefract;              // clear plastic: how far it bends what is behind it, blur, how steep a look still goes through, opacity
uniform vec4 uRefractLook;          // its contrast and brightness; the size of a pixel
uniform vec3 uForward, uUp;         // of the camera
uniform vec4 uCh[6];                // tint and detail factor; contrast, brightness, hue in radians, saturation; the roughness' contrast and
                                    // brightness, adjust, by tint mask; detail by tint mask, detail replaces, metalness range; detail rows

""";
    /// <summary>What charms do with their textures before the weapon effects (charm_mats.py in the add-on).</summary>
    const string CharmColor = """
    float tm = textureGrad(tTintMask, uv, dx, dy).r;
    c = mix(c, c * uCh[0].rgb, tm);
    if (uCh[0].a > 0.0)
    {
        vec2 du = vec2(dot(uCh[4].xy, uv) + uCh[4].z, dot(uCh[5].xy, uv) + uCh[5].z);
        vec3 det = texture(tDetail, du).rgb;
        c = mix(c, mix(c * det, det, uCh[3].y), uCh[0].a * mix(1.0, tm, uCh[3].x));
    }
    if (uCh[2].z > 0.5)
    {
        vec3 c2 = sat(mix(vec3(0.5), c, uCh[1].x) * uCh[1].y);
        const vec3 k = vec3(0.57735002);
        vec3 rot = c2 * cos(uCh[1].z) + cross(k, c2) * sin(uCh[1].z) + k * dot(k, c2) * (1.0 - cos(uCh[1].z));
        float mx = max3(c2), st = (mx - min(c2.x, min(c2.y, c2.z))) / max(mx, 1e-6);
        c2 = mix(vec3(lum(c2)), rot, pw(st, 0.125));
        c = mix(c, sat(mix(vec3(lum(c2)), c2, uCh[1].w)), tm);
        float rt = mix(1.0, tm, uCh[2].w);
        rough = sat(((rough - 0.5) * mix(1.0, uCh[2].x, rt) + 0.5) * mix(1.0, uCh[2].y, rt));
    }
    metal = mix(uCh[3].z, uCh[3].w, metal);

""";

    /// <summary>Clear parts (the frame of a sticker slab) show the picture behind them, bent and blurred, as the colour of their
    /// reflection (csgo_weapon with F_OPAQUE_REFRACT).</summary>
    const string CharmRefract = """
    if (uRefract.w > 0.0)
    {
        vec2 px = uRefractLook.zw, at = gl_FragCoord.xy * px + vec2(dot(cross(uForward, uUp), n), -dot(uUp, n)) * uRefract.x, b = px * uRefract.y * 4.0;
        vec3 behind = opened((texture(tBehind, at).rgb + texture(tBehind, at + b).rgb + texture(tBehind, at - b).rgb
            + texture(tBehind, at + vec2(b.x, -b.y)).rgb + texture(tBehind, at + vec2(-b.x, b.y)).rgb) * 0.2);
        float facing = 1.0 - sat((dot(uForward, n) + 1.0) / (1.0 - uRefract.z));
        c = mix(c, mix(vec3(0.5), behind, 1.0 + uRefractLook.x) * uRefractLook.y, facing * textureGrad(tRefractMask, uv, dx, dy).r * uRefract.w);
    }

""";

    static string Mesh(bool charm) => Lighting + (charm ? CharmInputs : "") + """
uniform sampler2D tColor, tSurface, tNormal, tAO, tGlitter, tText;
uniform vec4 uTint;                 // rgb; a: how much of the colour's alpha is opacity
uniform vec4 uSfx;                  // pearlescence, glitter intensity, rainbow spread, rainbow balance
uniform vec4 uIrid;                 // strength, scale, hue shift; w: glitter tiling
uniform float uFlakes;              // how often the glitter repeats: 1.75, in first person 2.5
uniform vec4 uMode;                 // x: agents' cloth shading, y: alpha test below this, z: glow, w: 1: normal map blue is the roughness, 2 to 3: that and how much metal, 4: the metal is the colour's alpha
uniform vec4 uSheen;                // colour of cloth at grazing angles; w: what a part that isn't metal reflects straight on
uniform bool uTwoSided, uBakedAO;
uniform int uSpecial;               // 1: the StatTrak digits, 2: the name tag with its text, 3: the sticker slab with its label, 4: the bomb's lamp, 5: a flame,
                                    // 6: only the side that faces the viewer (the molotov's rag has a layer for each side in the same place)
                                    // 7: glowing text over the colour, only added, 8: solid glass, 9: a clear coat, 10: light of its own by a mask,
                                    // 11: what it reflects is added to what is behind it, 12: a glow that is added, 13: a hologram (tText: cover, hue and row, tGlitter: the rainbow)
uniform float uLamp;                // how bright the lamp, the flame, the text or the mask is
uniform vec4 uGlow;                 // the colour of the text or of the light; a: how much of the surface's colour is in the light
uniform int uKills;
uniform vec4 uTextBox;              // where the text lies on the first UV map

""" + (charm ? """
vec4 added(vec3 light) { return vec4(expose(light), 0.0); }         // no charm has such a part
""" : """
uniform sampler2D tPatch0, tBack0, tPatch1, tBack1, tPatch2, tBack2;
uniform int uPatches;
""" + Opened + """
// light that is only added to what is behind it. The picture keeps bright light pressed together, so two of its numbers must not
// be added up: what is there (tBack2, the picture so far) is unpacked first
vec4 added(vec3 light)
{
    vec3 there = texelFetch(tBack2, ivec2(gl_FragCoord.xy), 0).rgb;
    return vec4(max(expose(opened(there) + max(light, 0.0)) - there, 0.0), 0.0);
}
uniform vec4 uTile;                 // the textures repeat this often and begin here
uniform vec4 uPart;                 // x: the tint is only where tPatch0 says, y: how strong the pattern in tBack0 is, zw: its scale
uniform bool uEyes, uGloss;         // eyes in the face; the roughness along and across is in tGlitter
uniform bool uPlume;                // a chicken: tPatch0 is the mask of its colours, tBack0 its face, tPatch1 the shimmer
uniform vec4 uPlumage, uFace, uFaceTile, uShimmer;      // hue, saturation, contrast, brightness (twice); the face's place; shimmer: strength, change, hue, how much face
uniform int uFaceWhere;
// the character shader's F_ENABLE_ADJUSTMENTS
vec3 adjusted(vec3 c, vec4 a)
{
    const vec3 grey = vec3(0.2125, 0.7154, 0.0721), axis = vec3(0.57735002);
    c = sat(mix(vec3(0.5), c, a.z) * a.w);
    float most = max3(c), full = most <= 0.0 ? 0.0 : (most - min(c.r, min(c.g, c.b))) / most;
    float s = sin(a.x), k = cos(a.x);
    vec3 turned = c * k + cross(axis, c) * s + axis * dot(axis, c) * (1.0 - k);
    c = mix(vec3(dot(c, grey)), turned, full > 0.0 ? pow(full, 0.125) : 0.0);
    return sat(mix(vec3(dot(c, grey)), c, a.y));
}
uniform vec4 uBall[8];              // left, right: forward, left, up, middle
uniform vec4 uBallLook;              // radius, iris, pupil, hue
uniform float uBallSaturation;
uniform vec4 uPatch[6];             // each: offset, scale, squash; turn (cosine, sine), size of the backing, -
// one patch of an agent: its picture over the cloth it is sewn on, a = how much it covers (the game's character shader)
vec4 sewn(sampler2D picture, sampler2D backing, vec4 a, vec4 b, vec2 uv, vec2 dx, vec2 dy)
{
    float s = abs(a.z);
    vec2 q = (uv - 0.5 - a.xy) * s;
    mat2 turn = mat2(b.x, b.y, -b.y, b.x);
    vec2 at = turn * vec2(q.x, q.y * a.w) + 0.5;
    if (at.x < 0.0 || at.y < 0.0 || at.x > 1.0 || at.y > 1.0) return vec4(0.0);
    vec2 gx = turn * (vec2(dx.x, dx.y * a.w) * s), gy = turn * (vec2(dy.x, dy.y * a.w) * s);
    if (b.z == 0.0) return textureGrad(picture, at, gx, gy);
    float k = abs(b.z) < 1.0 && b.z < 1.0 ? 1.0 / abs(b.z) : abs(b.z);
    vec2 other = (at - 0.5) * k + 0.5;
    bool smaller = b.z < 1.0;           // the backing is smaller than the patch, else larger
    vec2 po = clamp(smaller ? at : other, 0.0, 1.0), bo = clamp(smaller ? other : at, 0.0, 1.0);
    vec4 t = textureGrad(picture, po, smaller ? gx : gx * k, smaller ? gy : gy * k), u = textureGrad(backing, bo, smaller ? gx * k : gx, smaller ? gy * k : gy);
    return vec4(mix(u.rgb, t.rgb, t.a), max(t.a, u.a));
}

""") + """

vec3 hue(float h)
{
    float s = floor(h), f = h - s, g = 1.0 - f;
    return s < 0.5 ? vec3(1.0, f, 0.0) : s < 1.5 ? vec3(g, 1.0, 0.0) : s < 2.5 ? vec3(0.0, 1.0, f) : s < 3.5 ? vec3(0.0, g, 1.0) : s < 4.5 ? vec3(f, 0.0, 1.0) : vec3(1.0, 0.0, g);
}
// U is the display's slot (1 to 6, the most significant digit first) plus its place on the atlas; its first row holds a dim zero and 0 to 9
vec2 digitAt(vec2 uv)
{
    int slot = int(floor(uv.x)), place = 1;
    for (int i = slot; i < 6; i++) place *= 10;
    int q = uKills / place, cell = q < 1 && slot < 6 ? 0 : q % 10 + 1;
    return vec2(uv.x - float(slot) - float(slot - 1) / 16.0 + float(cell) / 16.0, fract(uv.y));
}

void main()
{
    if (uSpecial == 6 && gl_FrontFacing != (uMirror > 0.0)) discard;
    Frame f = frame(uTwoSided);
    Rain drops = rainAt(vUv0, f.n);
    vec2 uv = drops.uv, dx = drops.dx, dy = drops.dy;
    if (uSpecial == 1) uv = digitAt(vUv0);
""" + (charm ? "" : """
    uv = uv * uTile.xy + uTile.zw;
    dx *= uTile.xy;
    dy *= uTile.xy;
""") + """
    vec4 base = textureGrad(tColor, uv, dx, dy);
    float alpha = mix(1.0, base.a, uTint.a);
    if (uMode.y > 0.0 && base.a < uMode.y) discard;
    // light that is only added to what is behind it
    if (uSpecial == 5) { oColor = uMap > 0 ? vec4(0.0) : added(base.rgb * uTint.rgb * base.a * uLamp); return; }
    vec3 c = base.rgb * uTint.rgb;
""" + (charm ? "" : """
    if (uPart.x > 0.5) c = base.rgb * mix(vec3(1.0), uTint.rgb, textureGrad(tPatch0, uv, dx, dy).r);
    if (uPart.y > 0.0) c *= mix(vec3(1.0), textureGrad(tBack0, uv * uPart.zw, dx * uPart.zw, dy * uPart.zw).rgb * 1.9921569, uPart.y);
    if (uPlume)
    {
        float where = textureGrad(tPatch0, uv, dx, dy).r;
        c = mix(c, adjusted(c, uPlumage), where);
        vec3 face = adjusted(textureGrad(tBack0, uv * uFaceTile.xy + uFaceTile.zw, dx * uFaceTile.xy, dy * uFaceTile.xy).rgb, uFace);
        c *= mix(vec3(1.0), face, uShimmer.w * (uFaceWhere == 1 ? where : uFaceWhere == 2 ? 1.0 - where : 1.0));
    }
""") + """
    if (uSpecial == 12) { oColor = uMap > 1 ? vec4(0.0) : added(c * base.a * uLamp); return; }
    if (uSpecial == 7)
    {
        c = mix(c, uGlow.rgb, textureGrad(tText, uv, dx, dy).r);
        oColor = uMap > 1 ? vec4(0.0) : uMap == 1 ? vec4(sat(c), 0.0) : added(c * uLamp);
        return;
    }
    vec4 sf = textureGrad(tSurface, uv, dx, dy);
    vec4 nt = textureGrad(tNormal, uv, dx, dy);
    vec3 n = toWorld(f, hemi(nt.rg)), v = normalize(uEye - vPos);
    float rough = sf.r, metal = sf.g, mask = sf.b, ao = textureGrad(tAO, uv, dx, dy).r, spec = 1.0;
    vec3 glow = vec3(0.0);
    if (uMode.w > 0.5) { rough = nt.b; mask = 0.0; }
    if (uMode.w > 4.5) { metal = sf.a; ao = sf.g; }
    else if (uMode.w > 3.5) metal = base.a;
    else if (uMode.w > 1.5) metal = uMode.w - 2.0;
    if (uSpecial == 13)
    {
        vec3 e = textureGrad(tText, uv, dx, dy).rgb;
        c = mix(c, texture(tGlitter, vec2(e.y + dot(v, f.n) + dot(v, uKey), e.z)).rgb, e.x);
        metal *= 1.0 - e.x;
    }

""" + (charm ? "" : """
    if (uGloss) { vec2 g2 = textureGrad(tGlitter, uv, dx, dy).rg; rough = (g2.x + g2.y) * 0.5; }
    if (uEyes)
    {
        // the ball behind the lids, looked at through this point of the face (the game's character shader)
        float lid = texture(tBack0, uv, -0.5).r;
        int e = distance(vPos, uBall[3].xyz) < distance(vPos, uBall[7].xyz) ? 0 : 4;
        vec3 way = -v, to = uEye - uBall[e + 3].xyz;
        float b = dot(to, way), q = b * b - dot(to, to) + uBallLook.x * uBallLook.x;
        if (lid > 0.0 && q > 0.0)
        {
            vec3 on = normalize(to + way * (-b - sqrt(q)));
            vec2 at = vec2(dot(on, uBall[e + 1].xyz), -dot(on, uBall[e + 2].xyz));
            float r = length(at);
            vec2 iris = mix(at * (2.0 - uBallLook.y), at, r);
            vec4 t = texture(tPatch0, iris * 0.5 + 0.5, -0.5);
            const vec3 k3 = vec3(0.57735002);
            float hc = cos(uBallLook.w);
            vec3 col = mix(t.rgb, t.rgb * hc + cross(k3, t.rgb) * sin(uBallLook.w) + k3 * dot(k3, t.rgb) * (1.0 - hc), t.a);
            col = mix(col, mix(vec3(lum(col)), col, uBallSaturation), t.a) * smoothstep(uBallLook.z, uBallLook.z + 0.03, r);
            float w = lid * smoothstep(0.1, 0.3, sat(dot(uBall[e].xyz, on)));
            c = mix(c, col, w);
            // the cornea bulges over the iris
            n = normalize(mix(n, normalize(mix(on, normalize(on - uBall[e].xyz * 0.5), t.a)), sqrt(w)));
            rough = mix(rough, 0.1, w);
            metal *= 1.0 - w;
        }
    }
    if (uPatches > 0)
    {
        vec3 flat_ = hemi(nt.rg);
        for (int i = 0; i < uPatches; i++)
        {
            vec4 t = i == 0 ? sewn(tPatch0, tBack0, uPatch[0], uPatch[1], uv, dx, dy) : i == 1 ? sewn(tPatch1, tBack1, uPatch[2], uPatch[3], uv, dx, dy) : sewn(tPatch2, tBack2, uPatch[4], uPatch[5], uv, dx, dy);
            c = mix(c, t.rgb, t.a);
            ao = mix(ao, 1.0, t.a);
            rough = mix(rough, 0.7, t.a);
            metal = mix(metal, 0.3, t.a);
            flat_ = mix(flat_, vec3(0.0, 0.0, 1.0), t.a);
        }
        n = toWorld(f, normalize(flat_));
    }

""") + """
    if (uBakedAO) { ao = base.a; mask = 0.0; }
    if (uSpecial == 2) c = mix(c, vec3(0.8796), textureGrad(tText, uv, dx, dy).r);
    if (uSpecial == 4) glow += c * textureGrad(tText, uv, dx, dy).r * uLamp;
    if (uSpecial == 10) glow += mix(uGlow.rgb, uGlow.rgb * c, uGlow.a) * textureGrad(tText, uv, dx, dy).rgb * uLamp;
""" + (charm ? CharmColor : "") + """
    if (uSpecial == 3)
    {
        vec2 t = (uv - uTextBox.xy) / (uTextBox.zw - uTextBox.xy);
        if (t.x > 0.0 && t.y > 0.0 && t.x < 1.0 && t.y < 1.0) c *= 1.0 - textureGrad(tText, t, dx / (uTextBox.zw - uTextBox.xy), dy / (uTextBox.zw - uTextBox.xy)).r;
    }

    // water on the item's own surface, before anything is laid on it
    Wet wet = Wet(0.0, 0.0, 0.0, n);
    bool rainy = uWeather.x > 0.0, character = uWeather.w > 0.5;
    if (rainy)
    {
        wet = wetAt(drops, f, n, rough, character ? (uMode.x > 0.5 ? sf.b * (1.0 - metal) : 0.0) : 0.0, ao);
        if (!character) { c = soaked(c, wet.dark); rough = mix(rough, 0.1, wet.shine); }
    }

    // pearlescence: the hue turns towards grazing angles
    if (uSfx.x != 0.0)
    {
        float ang = uSfx.x * (1.0 - dot(v, n)) * mask;
        const vec3 k = vec3(0.57735027);
        vec3 rot = c * cos(ang) + cross(k, c) * sin(ang) + k * dot(k, c) * (1.0 - cos(ang));
        float mx = max3(c), s = (mx - min(c.x, min(c.y, c.z))) / max(mx, 1e-6);
        c = max(vec3(0.0), mix(vec3(lum(c)), rot, pw(s, 0.125)));
    }
    // glitter: flakes with their own normals, which are added to the surface's bumps
    if (uSfx.y != 0.0)
    {
        vec4 gt = texture(tGlitter, vUv0 * uIrid.w * uFlakes);
        vec3 g = hemi(gt.rg);
        vec3 n4 = g * g.z, nf = toWorld(f, n4 + hemi(nt.rg));
        float gi = uSfx.y, gm = mask * min(1.0, gi), spread = uSfx.z, bal = uSfx.w;
        vec3 r = sin(reflect(v, nf) * mix(12.0, 5.6, spread));
        float th = mix(0.99, 0.8, spread), inv = 1.0 / (1.0 - th), p = 4.0 - 3.5 * max(0.0, spread);
        vec3 a = max(r - th, 0.0) * inv, b = max(-r - th, 0.0) * inv;
        vec3 spark = vec3(pw(lum(sat(-r)), 4.0) + lum(sat(0.15 - r)) * max(0.0, bal)) + (a + pow(max(a.yzx + b * max(0.0, -bal), 0.0), vec3(p))) * 4.0 * max(0.0, 1.0 - bal);
        vec3 tint = normalize(max(c, vec3(0.0003))) * 1.06;
        glow += (spark * 0.05 + spark * tint * 0.95) * gt.a * max(dot(v, n), 0.0) * gi * mask;
        float k5 = gm * gt.a * abs(1.0 - n4.z);
        rough *= 1.0 - k5 * 0.25;
        c *= mix(1.0 + k5 * 2.5, 1.0, ss(0.0, 0.8, lum(c)));
        metal = max(metal, k5 * 0.5 * gm);
    }
    // iridescence: the reflection takes a hue by the angle
    if (uIrid.x != 0.0)
    {
        vec3 f0 = mix(vec3(0.02), c, metal);
        float h = fract((dot(v, f.n) + dot(v, uKey)) * uIrid.y + uIrid.z) * 6.0, lf = lum(f0);
        vec3 hc = hue(h), nh = normalize(max(hc, vec3(0.001)));
        c = mix(c, sat(mix(f0, nh * min(lf / lum(nh), 3.0 * lf * max3(hc)), uIrid.x * mask)), metal);
    }
    c = sat(c);
    metal = sat(metal);
""" + (charm ? CharmRefract : "") + """
    float cloth = uMode.x > 0.5 ? sf.b * (1.0 - metal) : 0.0;
    spec = 1.0 - cloth;             // cloth has no regular highlight, a soft sheen instead
    Look k = Look(c * (1.0 - metal), mix(vec3(uSheen.w * spec), c, metal), mix(spec, 1.0, metal), rough, cloth, rainy ? wet.n : n, sqrt(c) * uSheen.rgb, 0.0, uSheen.w * spec);
""" + (charm ? "" : """
    if (uPlume && uShimmer.x > 0.0)
    {
        // what is reflected takes the hue of a thin layer
        vec2 thin = textureGrad(tPatch1, uv, dx, dy).rg;
        float h = fract(sat(1.0 - dot(v, n)) * uShimmer.y + thin.x + uShimmer.z), much = uShimmer.x * thin.y;
        k.f0 *= max(mix(vec3(1.0), hue(h * 6.0), much), 0.0);
    }
""") + """
    if (rainy && character)
    {
        float less = mix(1.0, 0.15, wet.porous * drops.w);
        k.diffuse = soaked(k.diffuse, wet.dark);
        k.f0 *= less;
        k.fd *= less;
        k.sheen *= less * (1.0 - wet.dark);
        k.rough = mix(rough, mix(0.1, 0.5, cloth), wet.shine);
        k.cloth *= 1.0 - wet.dark;
    }
    if (uWeather.y > 0.0) frost(k, drops, f, v, n, metal, ao, uSpecial == 1 ? 0.0 : detailOf(tColor, drops), uWeather.w > 1.5 ? sat(textureGrad(tText, uv, dx, dy).g) : 0.0);
    // the maps with pearlescence, glitter, iridescence and the weather in them
    if (uMap > 0 && uSpecial == 11) { oColor = vec4(0.0); return; }      // the maps show the surface under the glitter
    if (uMap > 0)
    {
        vec3 mc = c;
        float mm = metal;
        if (uWeather.x > 0.0 || uWeather.y > 0.0) unmix(k, metal, mc, mm);
        vec3 local = vec3(dot(k.n, f.t), -dot(k.n, f.b), dot(k.n, f.n));
        oColor = vec4(showMap(mc + glow, k.rough, mm, uWeather.x > 0.0 || uWeather.y > 0.0 ? local : hemi(nt.rg), ao) * alpha, alpha);
        return;
    }
    vec3 sheen = vec3(0.0);
    if (cloth > 0.0)
    {
        float nv = max(dot(k.n, v), 0.02);
        sheen = k.cloth * k.sheen * irradiance(k.n) * pw(1.0 - nv, mix(4.0, 1.5, k.rough)) * 0.35;
    }
    glow = (glow + c * uMode.z) * (1.0 - k.white);
    if (uSpecial == 8 || uSpecial == 9)
    {
        // csgo_glass: dust lies on it, the rest shines through in the glass's colour, deeper where the way through is longer
        vec4 dust = textureGrad(tText, uv, dx, dy);
        float nv = max(dot(k.n, v), 0.0), n0 = max(dot(f.n, v), 0.0);
        vec3 through = (1.0 - mix(0.04, 1.0, pw(1.0 - nv, 5.0))) * pow(max(c, 1e-4), vec3(1.0 / sqrt(1.0 - 0.4444444 * (1.0 - n0 * n0)))) * (1.0 - dust.a);
        vec3 on = light(dust.rgb * dust.a, vec3(0.04), 1.0, max(k.rough, curved(f.n)), k.n, v);
        if (uSpecial == 8) on += through * reflection(refract(-v, k.n, 0.66), k.rough);
        float a = uSpecial == 8 ? 1.0 : 1.0 - lum(through);
        // the frost covers it
        vec3 ice = light(k.diffuse, k.f0, k.f90, max(k.rough, curved(f.n)), k.n, v) * ao;
        oColor = vec4(expose(mix(on, ice, k.white)), mix(a, 1.0, k.white));
        return;
    }
    vec3 col = (light(k.diffuse, k.f0, k.f90, max(k.rough, curved(f.n)), k.n, v) + sheen) * ao + glow;
    // glitter: what it reflects, until the frost lies over it
    if (uSpecial == 11) { oColor = added(light(vec3(0.0), c, 1.0, max(rough, curved(f.n)), n, v) * base.a * (1.0 - k.white)); return; }
    oColor = vec4(expose(col) * alpha, alpha);
}
""";

    /// <summary>One sticker, drawn over the weapon's own surface: csgo_weapon_sticker as in the add-on's nodes_build.py.</summary>
    public static readonly string StickerFragment = Lighting + """
uniform sampler2D tSticker, tStickerNormal, tSfx, tSpectrum, tGlitter, tScratches, tNormal, tMask, tAO, tColor, tSurface;
uniform vec4 uPlace;                // centre (u, v down), scale, rotation in radians
uniform vec4 uCamRight, uCamUp;
uniform float uMetalBias;           // of the weapon's material: how fast the matt colour goes towards metal
uniform vec4 uS[5];
uniform vec4 uLevels;               // the weapon's normal map and occlusion: levels of the file that were left out, the file's last level
uniform float uDim, uFlakes;
#define TINT uS[0].rgb
#define TINT_SAT uS[0].a
#define AUTO_FIT uS[1].x
#define LEGACY_TINT uS[1].y
#define BOOST uS[1].z
#define METALLIC uS[1].w
#define HOLO uS[2].x
#define CLAMP_V uS[2].y
#define SFX_BOOST uS[2].z
#define FOIL_MASK uS[2].w
#define GLITTER uS[3].x
#define GLITTER_SCALE uS[3].y
#define SELF_ILLUM uS[3].z
#define WEAR uS[3].w
#define BIAS uS[4].xy
#define SCRATCHES uS[4].z
#define PAPER (mod(uS[4].w, 2.0) > 0.5 ? 1.0 : 0.0)
#define KEEP_ROUGH (uS[4].w > 1.5 ? 1.0 : 0.0)

const vec3 ALBEDO = vec3(0.045, 0.7369592, 0.85), DARK_METAL = vec3(0.1, 0.7369592, 0.92), HOLOL = vec3(0.05, 0.6214799, 0.85), METAL = vec3(0.45, 0.7369592, 0.92);

// the light that is left for the matt colour and the glitter: what the surface reflects is taken off
vec3 kept(vec3 f0, float rough, vec3 n, vec3 v)
{
    vec2 ab = envBrdf(clamp(rough, 0.03, 1.0), max(dot(n, v), 0.02));
    return max(1.0 - (f0 * ab.x + ab.y) * (1.0 + f0 * (1.0 / max(ab.x + ab.y, 0.1) - 1.0)), 0.0);
}
// where the light around the surface comes from, as the holograms see it: the light along each axis, weighted by the normal. The game
// weighs the light from above and below with the sideways parts of the normal, so a surface that only tilts up or down doesn't change it
vec3 around(vec3 n, vec3 v) { return normalize(vec3(n.xy, 0.0) + v * 0.001); }
vec3 sparkle(vec3 s)
{
    float t1 = pw(lum(sat(-s)), 4.0), t2 = lum(sat(0.15 - s)) * 0.25;
    vec3 q = max(s - 0.99, 0.0) * 100.0;
    return t1 + t2 + (q + pow(q.yzx, vec3(4.0))) * 3.0;
}
vec3 fitc(vec3 nIn, vec3 cMax, float L, vec3 lv, float lx, float boost, float add)
{
    vec3 n = normalize(max(nIn, vec3(0.0003))) * 1.06;
    vec3 a = max(n * (lx * 1.732 / (length(n) * lum(n))), n * mix(lv.x, lv.z, sat(pw(max3(cMax) * boost, lv.y))));
    vec3 b = mix(a, min(vec3(lv.z), a + L * add), max(boost - 1.0, 0.0) / 63.0);
    return mix(vec3(lx), b, pw(ss(0.0003, lx, L), 0.5));
}

// four places of the pixel, each read as sharp as the game does it: small stickers are crisp and don't sparkle
// the level the game reads the weapon's textures at under a sticker: the sticker's own, never sharper than the third
float under(float lod, vec2 levels) { return max(min(max(lod, 3.0), levels.y) - levels.x, 0.0); }
#define FOUR(t) (textureGrad(t, s - oa, gx, gy) + textureGrad(t, s + oa, gx, gy) + textureGrad(t, s - ob, gx, gy) + textureGrad(t, s + ob, gx, gy)) * 0.25

// the effect map at one place: cover, hue and row of the rainbow; where its alpha is 0 every texel keeps its own hue
vec3 effect(vec2 p, vec2 gx, vec2 gy, vec2 cells, float level)
{
    vec4 e = textureLod(tSfx, (floor(p * cells) + 0.5) / cells, level);
    return mix(e.xyz, textureGrad(tSfx, p, gx, gy).xyz, e.w);
}
vec4 rainbow(vec3 e, float turn, vec2 spread)
{
    float tv = 0.5 / float(textureSize(tSpectrum, 0).y), row = clamp(mix(fract(e.z), sat(e.z), CLAMP_V), tv, 1.0 - tv);
    vec3 c = textureGrad(tSpectrum, vec2(e.y + turn, row), vec2(spread.x, 0.0), vec2(0.0, spread.y)).rgb;
    return vec4(fitc(c, c, lum(sat(c * SFX_BOOST)), HOLOL, HOLOL.x, SFX_BOOST, SFX_BOOST), 1.0) * e.x;
}

void main()
{
    // the sticker's place on the second UV map
    vec2 d = vUv1 - uPlace.xy;
    float cs = cos(uPlace.w), sn = sin(uPlace.w);
    vec2 s = vec2(d.x * cs - d.y * sn, d.y * cs + d.x * sn) * uPlace.z + 0.5;
    vec2 dx = dFdx(s), dy = dFdy(s), gx = dx * 0.5, gy = dy * 0.5, oa = dx * 0.125 + dy * 0.375, ob = dx * 0.375 - dy * 0.125;
    if (s.x < 0.0 || s.y < 0.0 || s.x > 1.0 || s.y > 1.0) discard;
    vec2 inputs = texture(tMask, vUv0).rg;          // where stickers may be; the weapon's cavity: grooves dark, raised parts bright
    float weapon = inputs.r;
    Frame f = frame(false);
    vec3 v = normalize(uEye - vPos);

    vec4 s0 = textureGrad(tSticker, s - oa, gx, gy), s1 = textureGrad(tSticker, s + oa, gx, gy), s2 = textureGrad(tSticker, s - ob, gx, gy), s3 = textureGrad(tSticker, s + ob, gx, gy);
    vec4 S = (s0 + s1 + s2 + s3) * 0.25;
    float a = dot(clamp(vec4(s0.a, s1.a, s2.a, s3.a) * 12.75, 0.0, 1.0), vec4(0.25));
    vec2 size = vec2(textureSize(tSticker, 0));
    // the level the card reads the sticker at, as textureQueryLod gives it: by the short side of a pixel's place on the picture
    vec2 px = dx * size, py = dy * size;
    float both = dot(px, px) + dot(py, py), area = abs(px.x * py.y - px.y * py.x), longest = sqrt((both + sqrt(max(both * both - 4.0 * area * area, 0.0))) * 0.5);
    float lod = log2(max(max(area / max(longest, 1e-6), longest / 16.0), 1e-6));
    // the weapon's bumps under a sticker: its normal map at that level, never sharper than the third
    vec3 wn = hemi(textureLod(tNormal, vUv0, under(lod, uLevels.xy)).rg);
    vec3 wBase = vec3(wn.x, -wn.y, wn.z);
    // the picture has a thickness: its edge is shifted to where the surface leans, seen from the camera, turned with the sticker
    vec3 nGun = toWorld(f, hemi(texture(tNormal, vUv0).rg));
    vec2 lean = vec2(-dot(nGun, uCamRight.xyz), dot(nGun, uCamUp.xyz)) * 0.01, off = vec2(lean.x * cs - lean.y * sn, lean.x * sn + lean.y * cs);
    float aEdge = textureGrad(tSticker, clamp(s - off, 0.0, 1.0), dx * 2.0, dy * 2.0).a;
    float a2 = max(a, sat(aEdge * 12.75) * 0.7 * (1.0 - sat(lod - 3.0)));
    if (a2 <= 0.0 || weapon <= 0.0) discard;
    vec4 nr = FOUR(tStickerNormal);
    float roughS = nr.b;
    vec3 ns = hemi(nr.rg);
    vec3 n1 = normalize(wBase + vec3(ns.x, -ns.y, ns.z) * (a2 * 2.0));
    vec4 sfx = FOUR(tSfx);

    // glitter
    float gm = 1.0 - sfx.a, mg = METALLIC;
    vec3 glit = vec3(0.0);
    if (GLITTER > 0.5)
    {
        float gs = uFlakes * GLITTER_SCALE;
        // one layer of hard flakes that merge with distance, one of fine ones
        size = vec2(textureSize(tGlitter, 0));
        float level = floor(max(log2(max(max(length(dx * size), length(dy * size)) * gs, 1e-6)), 0.0) + 0.5);
        vec2 cells = max(floor(size / exp2(level)), 1.0), step = max(dx, dy) * gs;
        vec4 g1t = textureLod(tGlitter, (floor(s * gs * cells) + 0.5) / cells, level);
        vec4 g2t = textureLod(tGlitter, (s + 0.5) * gs, 0.0);
        vec3 g1 = hemi(g1t.rg) , g2 = hemi(g2t.rg);
        g1 *= g1.z;
        vec3 sp1 = sparkle(sin(reflect(v, toWorld(f, vec3(g1.x, -g1.y, g1.z))) * 12.0)) * g1t.a;
        vec3 sp2 = sparkle(sin(reflect(v, toWorld(f, vec3(g2.x, -g2.y, g2.z))) * 12.0)) * g2t.a;
        float fg = 0.04 * gm * sat(1.0 - min(step.x, step.y) * 40.0);
        n1 += vec3(g1.xy * fg + g2.xy * fg * g2t.a, 0.0);
        vec3 fc = mix(S.rgb, fitc(S.rgb, S.rgb, lum(sat(S.rgb)), ALBEDO, ALBEDO.x, 1.0, 1.0), AUTO_FIT);
        glit = max(sp1, sp2) * fc * SFX_BOOST * gm;
        mg = max(METALLIC, gm * 0.5);
    }
    float m = mix(mg, max(mg, gm), FOIL_MASK);

    // colour
    vec3 c = S.rgb;
    float satS = 1.0 - TINT_SAT, satM = m * satS, lc = lum(c);
    vec3 tintM = mix(vec3(1.0), TINT, m);
    vec3 c2 = sat(mix(c, vec3(lc), satM) * tintM);
    vec3 nIn = mix(mix(tintM * c, tintM, satM), c2, LEGACY_TINT), cc = mix(c, c2, LEGACY_TINT);
    float l = lum(sat(cc * BOOST));
    vec3 lv = mix(ALBEDO, mix(METAL, DARK_METAL, ss(0.55, 0.0156, l)), m);
    vec3 fitted = fitc(nIn, cc, l, lv, mix(ALBEDO.x, DARK_METAL.x, m), BOOST, 1.0);
    vec3 metalOut = mix(c, vec3(lc), satS) * TINT * mix(1.0, BOOST, LEGACY_TINT);
    vec3 col = mix(mix(c, metalOut, METALLIC), fitted, AUTO_FIT);
    vec3 glow = col * nr.a * 2.0 * SELF_ILLUM;

    // holographic
    float hx = 0.0;
    if (HOLO > 0.5)
    {
        size = vec2(textureSize(tSfx, 0));
        float level = floor(max(log2(max(max(length(gx * size), length(gy * size)), 1e-6)), 0.0) + 0.5), turn = dot(v, f.n) + dot(v, around(toWorld(f, vec3(n1.x, -n1.y, n1.z)), v));
        vec2 cells = max(floor(size / exp2(level)), 1.0);
        vec3 e0 = effect(s - oa, gx, gy, cells, level), e1 = effect(s + oa, gx, gy, cells, level), e2 = effect(s - ob, gx, gy, cells, level), e3 = effect(s + ob, gx, gy, cells, level);
        // the hue jumps at the edges of a design: a thin line gets the mean of its colours, not a random one in between
        vec2 spread = (max(max(e0.yz, e1.yz), max(e2.yz, e3.yz)) - min(min(e0.yz, e1.yz), min(e2.yz, e3.yz))) * 0.5;
        vec4 r = (rainbow(e0, turn, spread) + rainbow(e1, turn, spread) + rainbow(e2, turn, spread) + rainbow(e3, turn, spread)) * 0.25;
        hx = r.a;
        col = col * (1.0 - hx) + r.rgb;
    }
    float mh = m * (1.0 - hx);

    // wear: scratches, and the paper that shows underneath
    float rough = roughS, alpha = a2;
    if (WEAR > 0.0)
    {
        // raised parts of the gun wear the sticker off first, in its grooves it stays
        float w = WEAR, ws = sat(w + w * 2.0 * (inputs.g - 0.5) * ss(1.0, 0.85, w)), sc = 1.0 - min(SCRATCHES, (FOUR(tScratches)).r), s2 = mix(sc, sc * 0.5, w);
        float by = BIAS.y, bx = BIAS.x;
        float t09 = mix((by * (0.25 + 0.25 * (by > 0.0 ? 1.0 : 0.0)) + 0.5) * 0.5, 0.5, PAPER);
        float k81 = sat(ws - pw(sat((S.a - 0.0784313753) * 1.0851063728), bx * bx)), k05 = sat(k81 * 2.0) + by * ws;
        vec3 paper = mix(vec3(mix(0.7, 0.2 + 0.4 * s2, ws)), col, ss(k05, k05 + 0.1, s2));
        vec3 c05 = mix(col, paper, PAPER);
        float k53 = sat(k81 * (1.0 + t09) - t09);
        float rn = mix(roughS, 0.8, ss(0.0, 0.35, ws) < s2 ? 0.0 : 1.0);
        rough = mix(rn, roughS, max(METALLIC, KEEP_ROUGH));
        col = mix(c05, c05 * s2, ws * 0.3);
        alpha = a2 * ss(k53, k53 + 0.1, s2);
    }
    vec3 nw = normalize(vec3(mix(s.x - 0.5, n1.x, alpha), mix(s.y - 0.5, n1.y, alpha), n1.z));
    float cover = a * alpha * weapon;
    // the gun's baked shadows are softer under a sticker, and its edge throws a thin one on the gun next to it
    float own = texture(tAO, vUv0).r, soft = min(pow(textureLod(tAO, vUv0, under(lod, uLevels.zw)).r, 0.75), (lod < 4.0 ? a : 1.0) * 0.5 + 0.5);
    float ao = mix(own, soft, alpha * weapon), beside = min(ao / max(own, 0.001), 1.0);
    if (cover <= 0.002 && beside >= 0.998) discard;
    vec3 N = toWorld(f, vec3(nw.x, -nw.y, nw.z));
    col = sat(col);
    mh = sat(mh);
    Look k = Look(col * pw(1.0 - mh, uMetalBias), mix(vec3(0.04), col, mh), 1.0, rough, 0.0, N, vec3(0.0), 0.0, 0.04);
    Rain drops = rainAt(vUv0, f.n);
    // a wet sticker keeps its colour and gloss: the water on the gun only gives it its shape
    if (uWeather.x > 0.0) k.n = wetAt(drops, f, toWorld(f, hemi(textureGrad(tNormal, drops.uv, drops.dx, drops.dy).rg)), textureGrad(tSurface, drops.uv, drops.dx, drops.dy).r, 0.0, ao).n;
    // the frost grows over it by the colours of the gun below and a softer occlusion
    if (uWeather.y > 0.0) frost(k, drops, f, v, N, mh, min(pow(textureLod(tAO, drops.uv, under(lod, uLevels.zw)).r, 0.75), a * 0.5 + 0.5), detailOf(tColor, drops), 0.0);
    float shine = max(k.rough, curved(f.n));
    vec3 left = kept(k.f0, shine, k.n, v);
    vec3 o = (light(k.diffuse * left, k.f0, 1.0, shine, k.n, v) + glit * left * irradiance(k.n)) * ao + glow * (1.0 - k.white);
    cover *= uDim;
    if (uMap > 0)
    {
        vec3 mc = col;
        float mm = mh;
        if (uWeather.x > 0.0 || uWeather.y > 0.0) unmix(k, mh, mc, mm);
        oColor = vec4(showMap(mc + glit, k.rough, mm, vec3(nw.x, -nw.y, nw.z), ao) * cover, cover);
        return;
    }
    oColor = vec4(expose(o) * cover, 1.0 - (1.0 - cover) * mix(1.0, beside, uDim));
}
""";

    /// <summary>The liquid in a glass charm, after the game's csgo_simple_liquid: there is no liquid mesh. Every pixel of the glass
    /// compares its height above the liquid's centre with a level that depends on how the charm is tilted; front, surface seen from
    /// above and water line make the amount of liquid, which colours and bends the light the glass lets through.</summary>
    public static readonly string LiquidFragment = Lighting + """
flat in vec3 vCentre, vBoneUp;
uniform sampler2D tColor, tNormal, tMask;
uniform mat4 uView;
uniform vec3 uGravity, uCentre;
uniform vec4 uL[12];
#define AGITATION uL[0].x
#define SECONDS uL[0].y
#define REFRACTS uL[0].z
#define LEVEL_HEIGHT uL[0].w
#define LEVEL_UP uL[1].xyz
#define LEVEL_SIDE uL[2].xyz
#define LEVEL_DOWN uL[3].xyz
#define MASK_MIN uL[1].w
#define MASK_MAX uL[2].w
#define THICKNESS uL[3].w
#define LIQUID uL[4].rgb
#define BRIGHTNESS uL[4].w
#define BUBBLE_IN uL[5].rgb
#define HUE uL[5].w
#define BUBBLE_OUT uL[6].rgb
#define INNER_GLOW uL[6].w
#define TENSION uL[7].x
#define SHARPNESS uL[7].y
#define WATER_LINE uL[7].z
#define EMPTY_GLOW uL[7].w
#define BACK_OFFSET uL[8].x
#define BACK_SPHERE uL[8].y
#define BACK_FADE uL[8].z
#define LIQUID_ROUGH uL[8].w
#define WOBBLE_SPEED uL[9].x
#define WOBBLE_SCALE uL[9].y
#define WOBBLE_LENGTH uL[9].z
#define ROUGH_SCALE uL[9].w
#define SEE_GLASS uL[10].x
#define SEE_LIQUID uL[10].y
#define REFRACT_BRIGHT uL[10].z
#define BUBBLE_STRENGTH uL[10].w
#define IOR_GLASS uL[11].x
#define IOR_LIQUID uL[11].y
#define IOR_SURFACE uL[11].z
#define BUBBLE_OPACITY uL[11].w
uniform vec4 uB[3];                 // bubbles: scale, spacing, fewest, most; depth falloff, speed, the liquid's highlight, its surface's; light from behind
#define T_WAVE(k, rate) exp(sin(dot(vec2 k * L, p) + T * rate) - 1.0)
#define T_RIPPLE(k, rate, s) exp(sin(dot(vec2 k * L, p) + T * rate) * side * s)

// one layer of rising bubbles: colour and cover, and how far it bends the light
void bubbles(vec2 p, vec2 off, float scale, vec2 dir, float rate, float freq, float t, float inv, float soft, inout vec4 sum, inout vec2 bend)
{
    vec2 c = (fract(((p + off) * scale + dir * t * rate * uB[1].y) * freq) * 2.0 - 1.0) * inv;
    float far = length(c), a = sat(soft * (1.0 - far));
    vec2 l = c * far * far;
    sum += vec4(mix(BUBBLE_IN, BUBBLE_OUT, length(l)) * a, a);
    bend += l * a;
}

void main()
{
    Frame f = frame(false);
    // rain and frost lie on the molotov's bottle as on any weapon; charms stay dry

    Rain drops = rainAt(vUv0, f.n);
    vec4 ct = textureGrad(tColor, drops.uv, drops.dx, drops.dy), nt = textureGrad(tNormal, drops.uv, drops.dx, drops.dy);
    vec3 n = toWorld(f, hemi(nt.rg)), v = normalize(uEye - vPos), up = -normalize(uGravity);
    float mask = sat((textureGrad(tMask, drops.uv, drops.dx, drops.dy).r - MASK_MIN) / (MASK_MAX + 0.001));
    float fres = sat(1.0 - dot(v, n)), glass = sat(2.0 * (fres - THICKNESS)), f1 = 1.0 - fres, f2 = f1 * f1;
    vec3 base = ct.rgb * mix(1.0, 0.2, glass * mask);

    // the pixel's place on the screen plane through the liquid's centre, y along its gravity
    vec3 from = vPos - vCentre, dv = mat3(uView) * from;
    vec2 g2 = normalize((mat3(uView) * -up).xy + vec2(0.0, 1e-5)), p = vec2(dot(dv.xy, vec2(g2.y, -g2.x)), dot(dv.xy, g2));
    float T = 3.0 * SECONDS * floor(WOBBLE_SPEED * 200.0), a5 = AGITATION * AGITATION + 0.01;

    // the level for this tilt
    float tilt = dot(normalize(vBoneUp), up), h = dot(from, up), vz = dot(v, up);
    vec3 lv = mix(mix(LEVEL_DOWN, LEVEL_SIDE, sat(tilt + 1.0)), LEVEL_UP, sat(tilt));
    float level = mix(mix(lv.x, lv.y, sat(LEVEL_HEIGHT * 2.0)), lv.z, sat((LEVEL_HEIGHT - 0.5) * 2.0));
    float nu = length(n * up), side = 1.0 - nu, upright = mix(0.5, 1.0, abs(tilt));
    float tension = (fres * mix(0.25, 1.0, nu) + pw(fres, 5.0) * 0.8) * TENSION;
    // waves
    float L = WOBBLE_LENGTH * upright * mix(0.2, 0.6, a5);
    float wave = a5 * T_WAVE((-1.24211, 1.142074), 0.034) * 0.125 + T_WAVE((2.8211, 2.92074), 0.044) / 3.0
        + a5 * T_WAVE((-3.24211, -3.642074), 0.024) / 9.0 + a5 * T_WAVE((3.74211, -3.642074), 0.029) / 9.0;
    wave *= T_RIPPLE((-8.74211, 13.642074), 0.104, 0.14) * T_RIPPLE((13.74211, 14.642074), -0.104, 0.13)
        * T_RIPPLE((-23.74211, -13.642074), 0.104, 0.10) * T_RIPPLE((31.74211, -20.642075), -0.104, 0.08);
    float wobble = wave * WOBBLE_SCALE * a5 * a5 * upright * 15.0 * (1.5 - fres) - a5 * 0.25;

    // bubbles, more of them the more the liquid is stirred. Not beyond 1 (nor in Blender): the material goes up to 1.5, and there a single
    // bubble gets larger than the whole charm and turns it black
    vec2 b = p * uB[0].y + (nt.xy - 0.5) * 0.25;
    float size = 1.5 * uB[0].x * mix(uB[0].z, uB[0].w, pw(min(AGITATION, 1.0), 9.0) + 0.25) / (1.0 + abs((level + tension + wobble - h) * uB[1].x));
    b.y += 0.4 * wobble * size;
    float sy = sin(b.y) * 0.25 + sin(b.y * 23.1984) * 0.02, sx = sin(b.x * 1.294) * 0.25 + sin(b.x * 18.1984) * 0.04;
    float soft = 4.0 * (1.0 - nt.b), inv = 1.0 / max(size, 0.001), t = T * 0.005;
    vec4 bs = vec4(0.0);
    vec2 bend = vec2(0.0);
    bubbles(b, vec2(0.2 - sy, 0.356 + sx), 0.6, vec2(0.1, 1.0), 0.25, 1.74, t, inv, soft, bs, bend);
    bubbles(b, vec2(-0.2 + sy, -0.56 - sx), 0.55, vec2(-0.1, 1.0), 0.3, 2.74, t, inv, soft, bs, bend);
    bubbles(b, vec2(0.35 - sy * 0.5, 0.6 - sx * 0.5), 0.5, vec2(0.13, 1.0), 0.35, 4.74, t, inv, soft, bs, bend);
    bubbles(b, vec2(-0.42 + sy * 0.5, -0.76 + sx * 0.5), 0.45, vec2(-0.14, 1.0), 0.4, 5.34, t, inv, soft, bs, bend);
    float amount = bs.a * size;

    // above or below the level, and the surface seen from above
    float level2 = level + wobble + amount * 0.025 - abs(vz) * 0.05, sharp = SHARPNESS * mask * mix(1.0, 0.2, pw(nt.b, 1.5));
    float d = h - (level2 + tension + 1.5 * min(0.3, sat(1.0 - abs(up.z))) * (fres - 0.2));
    float line = (1.0 - sat(abs(d - 0.05) * f2 * sharp)) * f2 * WATER_LINE;
    float above = sat(d * sharp * 0.25), front = 1.0 - above;
    vec3 m = vRest - uCentre;
    m.z *= BACK_SPHERE;
    float back = 1.5 * BACK_OFFSET * sat(vz) * sat(vz) * f1 * length(m), d2 = d - back, beyond = sat(d2 * sharp * 0.125);
    float fade = 1.0 - sat(sat(d / max(back, 1e-4)) * BACK_FADE * 0.5), behind = (1.0 - beyond) * fade;
    float cover = sat(line + front + behind), surface = sat((behind - front) * mask), liquid = sat(cover * mask);
    bend *= size * front;

    // its colour
    vec3 lc = LIQUID * BRIGHTNESS * sat(1.0 - line);
    const vec3 k = vec3(0.57735002);
    vec3 rot = lc * cos(HUE) + cross(k, lc) * sin(HUE) + k * dot(k, lc) * (1.0 - cos(HUE));
    float mx = max3(lc), st = mx > 0.0 ? (mx - min(lc.x, min(lc.y, lc.z))) / mx : 0.0;
    lc = mix(vec3(lum(lc)), rot, pw(st, 0.125)) * mix(vec3(1.0), bs.rgb * 4.0, sat(BUBBLE_OPACITY * amount * front));
    vec3 c = base * mix(vec3(1.0), lc, liquid);
    c += lc * BRIGHTNESS * f1 * f2 * liquid / (1.0 + max(level2 - h, 0.0)) * INNER_GLOW;
    c = max(c * (1.0 + EMPTY_GLOW * mask * sat(1.0 - cover)), 0.0);

    // what is seen through it: the surroundings, bent
    vec3 cu = vec3(uView[0][1], uView[1][1], uView[2][1]);
    vec3 lens = normalize(normalize(mix(n, v, -0.3)) + (cu * bend.y + cross(cu, -v) * bend.x) * BUBBLE_STRENGTH);
    float flatness = sat(1.0 - (sat(d) - sat(d2)) * 0.5) * cover * surface * (0.25 + fade * 0.6666667);
    vec3 bent = normalize(mix(lens, normalize(vec3(wobble * 0.5, 0.0, 0.0) + up), flatness));
    float ior = mix(mix(IOR_GLASS, IOR_LIQUID, cover), IOR_SURFACE, surface);
    vec3 rn = mix(n, mix(n, bent, 0.75), cover), rd = refract(-v, rn, ior);
    rd = normalize(mix(reflect(-v, rn), rd, length(rd)));
    float see = mix(SEE_GLASS, SEE_LIQUID, cover), share = sat(see * mask) * REFRACTS;
    vec3 through = mix(c * mix(1.25, 0.75, fres), vec3(1.0), sat(see - 1.0)) * reflection(rd, mix(0.1, 1.0, sat(nt.b * ROUGH_SCALE))) * REFRACT_BRIGHT;

    float metal = ct.a;
    if (uMap > 0) { oColor = vec4(showMap(c, nt.b, metal, hemi(nt.rg), 1.0), 1.0); return; }
    float edge = curved(f.n), rough = nt.b, seen = 1.0;
    vec3 ns = n;
    if (uWeather.x > 0.0)
    {
        Wet wet = wetAt(drops, f, n, rough, 0.0, 1.0);
        c = soaked(c, wet.dark);
        rough = mix(rough, 0.1, wet.shine);
        ns = wet.n;
    }
    vec3 f0 = mix(vec3(0.04), c, metal), diffuse = mix(c * (1.0 - metal), through, share);
    if (uWeather.y > 0.0)
    {
        Look k = Look(diffuse, f0, 1.0, rough, 0.0, ns, vec3(0.0), 0.0, 0.04);
        frost(k, drops, f, v, n, metal, 1.0, detailOf(tColor, drops), 0.0);
        diffuse = k.diffuse;
        f0 = k.f0;
        rough = k.rough;
        ns = k.n;
        seen = 1.0 - k.white;           // the liquid is behind the frost
    }
    vec3 o = light(diffuse, f0, 1.0, max(rough, edge), ns, v) + through * share;
    // a little light comes through from behind
    o += seen * irradiance(-n) * mix(normalize(c + 1e-5), c, 0.95) * (mask * f1 * (1.0 - glass) * 0.1 * uB[2].x);
    // the liquid's own reflection
    float rim = (1.0 - sat(abs(d - 0.09) * f2 * sharp)) * f2 * WATER_LINE * 2.0;
    float lr = mix(mix(nt.b, sat(LIQUID_ROUGH), sat((above - beyond) * 2.0)), 0.75, sat(rim));
    vec3 shine = light(vec3(0.0), f0, 1.0, max(lr, edge), bent, v);
    o += seen * shine * mix(ct.rgb, o, 0.5) * (mix(uB[1].z, uB[1].w * sat(vz * 4.0), above) * liquid * (1.0 - line) * (1.0 - glass));
    oColor = vec4(expose(o), 1.0);
}
""";

    /// <summary>The flames of the burning cloth, each a small moving picture that faces the camera.</summary>
    public const string FireVertex = """
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec2 aNow;
layout(location = 2) in vec2 aNext;
layout(location = 3) in float aMix;
layout(location = 4) in vec4 aColor;
uniform mat4 uViewProj;
out vec2 vNow, vNext;
out float vMix;
out vec4 vColor;
void main() { vNow = aNow; vNext = aNext; vMix = aMix; vColor = aColor; gl_Position = uViewProj * vec4(aPos, 1.0); }
""";
    public const string FireFragment = """
in vec2 vNow, vNext;
in float vMix;
in vec4 vColor;
uniform sampler2D tFire;
layout(location = 0) out vec4 oColor;
void main()
{
    vec4 t = mix(texture(tFire, vNow), texture(tFire, vNext), vMix);
    float cover = t.a * vColor.a;
    // the effect's own numbers: 2.75 times as bright, and added to itself three times. Many flames on top of each other get far brighter
    // than white: that is what glows
    oColor = vec4(t.rgb * vColor.rgb * (2.75 * 4.0 * cover), cover);
}
""";

    public const string EffectVertex = """
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec2 aNow;
layout(location = 2) in vec2 aNext;
layout(location = 3) in float aMix;
layout(location = 4) in vec4 aColor;
layout(location = 5) in vec2 aSecond;
layout(location = 6) in vec2 aThird;
uniform mat4 uViewProj;
out vec2 vNow, vNext, vSecond, vThird;
out float vMix;
out vec4 vColor;
void main() { vNow = aNow; vNext = aNext; vSecond = aSecond; vThird = aThird; vMix = aMix; vColor = aColor; gl_Position = uViewProj * vec4(aPos, 1.0); gl_Position.z = min(gl_Position.z, gl_Position.w * 0.999); }
""";

    /// <summary>A particle of the game: up to three pictures laid over each other, coloured, with light that may go far beyond white.</summary>
    public const string EffectFragment = """
in vec2 vNow, vNext, vSecond, vThird;
in float vMix;
in vec4 vColor;
uniform sampler2D tFirst, tSecond, tThird;
uniform vec4 uLook;                 // x: brightness, zw: how strongly the second and third picture go on
uniform vec2 uOut;                  // x: the colour counts by its opacity, y: how much it hides
uniform vec4 uMix;                  // xyz: the pictures' channels * 8 + how they go on, w: colours in the ramp
uniform vec4 uRamp[6];
uniform vec3 uClamp;                // a picture ends at its edge instead of starting again
layout(location = 0) out vec4 oColor;
const vec3 L = vec3(0.299, 0.587, 0.114);
vec2 at(vec2 uv, float ends) { return ends > 0.5 ? clamp(uv, 0.0, 1.0) : uv; }
vec4 channels(vec4 a, vec4 t, int k)
{
    if (k == 1) return vec4(t.rgb, a.a);
    if (k == 2) return vec4(a.rgb, t.a);
    if (k == 3) return vec4(t.rgb, a.a * t.a);
    if (k == 4) return vec4(t.rgb, dot(t.rgb, L));
    if (k == 5) return vec4(a.rgb, dot(t.rgb, L));
    return t;
}
vec4 over(vec4 a, vec4 t, float code, float strength)
{
    int c = int(code + 0.5), how = c - (c / 8) * 8;
    t = channels(a, t, c / 8);
    vec4 r = how == 1 ? a * t * 2.0 : how == 2 ? t : how == 3 ? a + t : how == 4 ? a - t : how == 5 ? (a + t) * 0.5 : a * t;
    return clamp(mix(a, r, strength), 0.0, 1.0);
}
void main()
{
    vec4 t = over(vec4(1.0), mix(texture(tFirst, at(vNow, uClamp.x)), texture(tFirst, at(vNext, uClamp.x)), vMix), uMix.x, 1.0);
    if (uLook.z > 0.0) t = over(t, texture(tSecond, at(vSecond, uClamp.y)), uMix.y, uLook.z);
    if (uLook.w > 0.0) t = over(t, texture(tThird, at(vThird, uClamp.z)), uMix.z, uLook.w);
    if (uMix.w > 0.5)
    {
        float x = dot(pow(max(t.rgb * t.a, 0.0), vec3(1.0 / 2.2)), L);
        vec3 c = uRamp[0].rgb;
        for (int i = 1; i < int(uMix.w + 0.5); i++) c = mix(c, uRamp[i].rgb, clamp((x - uRamp[i - 1].w) / max(uRamp[i].w - uRamp[i - 1].w, 1e-4), 0.0, 1.0));
        t.rgb *= c;
    }
    vec3 c = t.rgb * vColor.rgb * uLook.x;
    float a = clamp(t.a * vColor.a, 0.0, 1.0);
    oColor = vec4(c * mix(1.0, a, uOut.x), a * uOut.y);
}
""";

    /// <summary>The finished fire over the background, before the hands and the bottle.</summary>
    public const string FireLayerFragment = """
in vec2 vUv;
layout(location = 0) out vec4 oColor;
uniform sampler2D tFire;
void main()
{
    vec4 f = texture(tFire, vUv);
    vec3 x = max(f.rgb, 0.0), h = max(x - 0.7, 0.0);
    oColor = vec4(min(x, 0.7) + 0.3 * h / (h + 0.3), f.a);
}
""";

    /// <summary>Outlines of the sticker slots on the surface: the selected sticker with its turning handle, and free slots.</summary>
    public const string OutlineFragment = """
in vec3 vPos, vNormal;
in vec4 vTangent;
in vec2 vUv0, vUv1;
uniform vec4 uPlace[12];
uniform vec4 uLook[12];             // x: 0 nothing, 1 free slot, 2 pointed at, 3 selected; y: handle shown, z: fade
uniform int uCount;
uniform float uTime;
layout(location = 0) out vec4 oColor;
float line(float d, float w) { return 1.0 - smoothstep(w - 0.5, w + 0.5, d); }
void main()
{
    vec4 o = vec4(0.0);
    float step1 = 0.5 * (length(dFdx(vUv1)) + length(dFdy(vUv1)));        // the UV map across one pixel
    for (int i = 0; i < uCount; i++)
    {
        vec4 p = uPlace[i], k = uLook[i];
        vec2 d = vUv1 - p.xy;
        float cs = cos(p.w), sn = sin(p.w);
        vec2 s = vec2(d.x * cs - d.y * sn, d.y * cs + d.x * sn) * p.z;
        float px = step1 * p.z;
        if (k.x < 0.5 || abs(s.x) > 0.7 || abs(s.y) > 0.7 || px <= 0.0) continue;
        vec2 q = abs(s) - 0.5;
        float edge = abs(max(q.x, q.y)) / px;
        float along = abs(q.x) < abs(q.y) ? s.y : s.x;
        float a = 0.0, dark = 0.0;
        if (k.x < 1.5) a = line(edge, 1.0) * (fract(along * 9.0) < 0.55 ? 0.75 : 0.0);
        else
        {
            float w = k.x > 2.5 ? 1.3 : 1.0;
            a = line(edge, w) * (k.x > 2.5 ? 1.0 : 0.8);
            dark = line(edge, w + 1.2) * 0.55;
        }
        if (k.x < 1.5)
        {
            // a plus in the middle of a free slot
            float plus = min(max(abs(s.x) / px - 0.6, (abs(s.y) - 0.09) / px), max(abs(s.y) / px - 0.6, (abs(s.x) - 0.09) / px));
            a = max(a, line(plus, 0.6) * 0.9);
            dark = max(dark, line(plus, 2.0) * 0.5);
            dark = max(dark, line(edge, 2.0) * 0.25);
        }
        if (k.y > 0.5)
        {
            // a dot on every corner: drag one to turn the sticker
            float h = length(abs(s) - 0.5) / px, r = k.y > 1.5 ? 6.5 : 4.5;
            dark = max(dark, line(h, r + 1.5) * 0.6);
            a = max(a, line(h, r));
        }
        vec4 c = vec4(vec3(a), max(a, dark)) * k.z;
        o = c + o * (1.0 - c.a);
    }
    if (o.a <= 0.003) discard;
    oColor = o;
}
""";

    public const string BackgroundFragment = """
in vec2 vUv;
layout(location = 0) out vec4 oColor;
uniform vec4 uTop, uBottom;
void main()
{
    // the same dithering on every frame: no visible steps in the dark gradient
    float n = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))) - 0.5;
    oColor = vec4(mix(uBottom.rgb, uTop.rgb, vUv.y) + n / 600.0, 0.0);        // alpha: what is in front of the background
}
""";

    /// <summary>The picture's bright light back from between 0.7 and 1.</summary>
    const string Opened = """
vec3 opened(vec3 e) { e = clamp(e, 0.0, 0.995); vec3 y = max(e - 0.7, 0.0); return min(e, 0.7) + 0.3 * y / (0.3 - y); }

""";

    /// <summary>What blooms, as downsample_bloomthreshold of the game: 13 samples of the scene, weighted by how bright they are together.</summary>
    public const string BloomThresholdFragment = """
in vec2 vUv;
layout(location = 0) out vec4 oColor;
uniform sampler2D tScene, tFire;
uniform vec4 uStep;                 // xy: between two samples, z: exposure, w: strength
uniform float uGlow;                // how much brighter the fire is drawn for the bloom, 0: no fire
uniform vec2 uThreshold;            // -threshold / width, 1 / width

""" + Opened + """
vec3 at(float x, float y) { return opened(texture(tScene, vUv + vec2(x, y) * uStep.xy).rgb); }
void main()
{
    vec3 c = (at(-1.0, -1.0) + at(1.0, -1.0) + at(-1.0, 1.0) + at(1.0, 1.0) + at(0.0, 0.0)) * 0.125
        + (at(0.0, -2.0) + at(-2.0, 0.0) + at(2.0, 0.0) + at(0.0, 2.0)) * 0.0625
        + (at(-2.0, -2.0) + at(2.0, -2.0) + at(-2.0, 2.0) + at(2.0, 2.0)) * 0.03125;
    float bright = dot(c, vec3(0.3, 0.59, 0.11)) * uStep.z;
    c *= clamp(bright * uThreshold.y + uThreshold.x, 0.0, 1.0) * uStep.w;
    // the game draws its effects a second time for the bloom alone: all of them glow, as far as nothing is in front of them
    if (uGlow > 0.0)
        for (int i = 0; i < 4; i++)
        {
            vec2 at = vUv + vec2(i < 2 ? -1.0 : 1.0, (i & 1) == 0 ? -1.0 : 1.0) * uStep.xy;
            c += texture(tFire, at).rgb * (0.25 * uGlow * (1.0 - texture(tScene, at).a));
        }
    oColor = vec4(c, 1.0);
}
""";

    /// <summary>The blur of the game's bloom (gaussian_bloom_blur), one direction at a time.</summary>
    public const string BloomBlurFragment = """
in vec2 vUv;
layout(location = 0) out vec4 oColor;
uniform sampler2D tFrom;
uniform vec2 uStep;                 // one texel along the direction; 0: only makes it smaller
void main()
{
    if (uStep == vec2(0.0)) { oColor = vec4(texture(tFrom, vUv).rgb, 1.0); return; }
    oColor = vec4(texture(tFrom, vUv - uStep * 2.196197).rgb * 0.121597 + texture(tFrom, vUv - uStep * 0.430063).rgb * 0.529213
        + texture(tFrom, vUv + uStep).rgb * 0.227595 + texture(tFrom, vUv + uStep * 2.196197).rgb * 0.121597, 1.0);
}
""";

    /// <summary>A level of the bloom and the next smaller one together.</summary>
    public const string BloomJoinFragment = """
in vec2 vUv;
layout(location = 0) out vec4 oColor;
uniform sampler2D tSmaller, tLevel;
uniform vec2 uStep;
uniform vec3 uSmaller, uLevel;
void main()
{
    vec3 s = texture(tSmaller, vUv - uStep).rgb + texture(tSmaller, vUv + uStep).rgb
        + texture(tSmaller, vUv + vec2(uStep.x, -uStep.y)).rgb + texture(tSmaller, vUv + vec2(-uStep.x, uStep.y)).rgb;
    oColor = vec4(s * 0.25 * uSmaller + texture(tLevel, vUv).rgb * uLevel, 1.0);
}
""";

    /// <summary>The finished picture for the window (what the screen takes out). With a look it goes through the game's last steps
    /// (post_process): exposure, film curve, sRGB, bloom laid over it and the colour table.</summary>
    public const string PresentFragment = """
in vec2 vUv;
layout(location = 0) out vec4 oColor;
uniform sampler2D tScene, tBloom;
uniform sampler3D tTable;
uniform vec4 uPart;                 // the used part of the scene texture, z: flip, w: 1 with a look
uniform vec4 uCurve;                // shoulder, linear, linear * angle, white
uniform vec4 uToe;                  // toe * numerator, toe * denominator, numerator / denominator, 1 / the curve at white
uniform vec4 uBloom;                // how the bloom goes in: added, screened, blurred; w: the blurred part taken from the picture
uniform vec2 uLook;                 // exposure, 1 with a colour table

""" + Opened + """
vec3 srgb(vec3 c) { return mix(c * 12.92, 1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, step(0.0031308, c)); }
void main()
{
    vec2 uv = vec2(vUv.x, uPart.z > 0.5 ? 1.0 - vUv.y : vUv.y);
    vec3 c = opened(texture(tScene, uv * uPart.xy).rgb);
    if (uPart.w < 0.5)
    {
        c = min(c, 0.7) + 0.3 * (1.0 - exp(-max(c - 0.7, 0.0) / 0.3));
        oColor = vec4(srgb(c), 1.0);
        return;
    }
    vec3 b = texture(tBloom, uv).rgb;
    c = c * uLook.x * (1.0 - uBloom.w) + b * (uBloom.z * uLook.x) + b * uBloom.x;
    c = min(c * 2.8, uCurve.w);
    c = ((c * (uCurve.x * c + uCurve.z) + uToe.x) / (c * (uCurve.x * c + uCurve.y) + uToe.y) - uToe.z) * uToe.w;
    c = srgb(c);
    b *= uLook.x;
    b = clamp(b / (b + 0.187) * 1.035, 0.0, 1.0) * uBloom.y;
    c = c + b - c * b;
    if (uLook.y > 0.5) c = texture(tTable, clamp(c, 0.0, 1.0) * 0.96875 + 0.015625).rgb;
    oColor = vec4(c, 1.0);
}
""";
}
