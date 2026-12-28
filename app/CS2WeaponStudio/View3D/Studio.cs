using System.Numerics;
using System.Runtime.InteropServices;

namespace CS2WeaponStudio.View3D;

/// <summary>The light in the 3D view: a neutral photo studio with soft boxes, calculated once on the processor. It stands still in
/// front of the camera (X right, Y up, Z towards the viewer), so every side of the item is lit when it is turned.</summary>
public sealed class Studio
{
    public const int Size = 256, Levels = 7;
    /// <summary>Half float RGBA faces: [level][face].</summary>
    public byte[][][] Faces { get; private init; } = [];
    public Vector4[] Sh { get; private init; } = [];
    public static readonly Vector3 Key = Vector3.Normalize(new(-0.5f, 0.75f, 0.62f));

    static float Ss(float a, float b, float x) { float t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }

    readonly record struct Box(Vector3 Dir, Vector3 U, Vector3 V, float W, float H, float Soft, Vector3 Color)
    {
        public static Box At(Vector3 dir, float w, float h, float soft, float power, float r = 1, float g = 1, float b = 1)
        {
            dir = Vector3.Normalize(dir);
            var u = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, dir));
            return new(dir, u, Vector3.Cross(dir, u), w, h, soft, new Vector3(r, g, b) * power);
        }

        public Vector3 Shine(Vector3 d)
        {
            float z = Vector3.Dot(d, Dir);
            if (z <= 0.02f) return default;
            float x = MathF.Abs(Vector3.Dot(d, U) / z), y = MathF.Abs(Vector3.Dot(d, V) / z);
            return Color * (Ss(W + Soft, W - Soft, x) * Ss(H + Soft, H - Soft, y));
        }
    }

    static readonly Box[] Boxes =
    [
        Box.At(Key, 0.70f, 0.42f, 0.12f, 5.6f, 1f, 0.985f, 0.96f),                 // key, front left above
        Box.At(new(0.95f, 0.22f, 0.30f), 0.28f, 0.75f, 0.10f, 2.0f, 0.95f, 0.98f, 1f),       // tall fill on the right
        Box.At(new(0.15f, 0.80f, -0.65f), 1.2f, 0.22f, 0.08f, 4.2f),                     // strip behind, for the upper edges
        Box.At(new(-0.95f, -0.05f, -0.35f), 0.16f, 0.8f, 0.07f, 2.0f),                 // edge light on the left
        Box.At(new(0.05f, -0.75f, 0.65f), 0.9f, 0.25f, 0.2f, 0.35f),                   // weak light from below
    ];

    /// <summary>The light that comes from a direction.</summary>
    public static Vector3 Radiance(Vector3 d)
    {
        float up = Ss(-0.75f, 0.95f, d.Y);
        var c = new Vector3(0.03f + 0.17f * up);
        c += new Vector3(0.12f * MathF.Pow(Math.Max(0, d.Z), 2));       // the room behind the camera
        foreach (var b in Boxes) c += b.Shine(d);
        return c;
    }

    static Vector3 FaceDir(int face, float u, float v) => Vector3.Normalize(face switch
    {
        0 => new(1, -v, -u), 1 => new(-1, -v, u), 2 => new(u, 1, v), 3 => new(u, -1, -v), 4 => new(u, -v, 1), _ => new(-u, -v, -1),
    });

    public static Studio Build()
    {
        var faces = new byte[Levels][][];
        for (int l = 0; l < Levels; l++)
        {
            int n = Size >> l;
            float rough = l / (float)(Levels - 1), alpha = rough * rough;
            // the lobe around +Z, the same for every texel
            var lobe = new List<(Vector3 H, float W)>();
            int samples = l == 0 ? 1 : 96;
            for (int i = 0; i < samples; i++)
            {
                float e1 = (i + 0.5f) / samples, phi = 2 * MathF.PI * Radical(i);
                float ct = MathF.Sqrt((1 - e1) / (1 + (alpha * alpha - 1) * e1)), st = MathF.Sqrt(MathF.Max(0, 1 - ct * ct));
                var h = l == 0 ? Vector3.UnitZ : new Vector3(st * MathF.Cos(phi), st * MathF.Sin(phi), ct);
                var dir = 2 * h.Z * h - Vector3.UnitZ;
                if (dir.Z > 0) lobe.Add((dir, dir.Z));
            }
            float total = lobe.Sum(x => x.W);
            faces[l] = new byte[6][];
            for (int f = 0; f < 6; f++)
            {
                var px = new Half[n * n * 4];
                int face = f;
                Parallel.For(0, n, y =>
                {
                    using var behind = Worker.Lower();
                    for (int x = 0; x < n; x++)
                    {
                        var d = FaceDir(face, (x + 0.5f) / n * 2 - 1, (y + 0.5f) / n * 2 - 1);
                        var t = Vector3.Normalize(Vector3.Cross(MathF.Abs(d.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, d));
                        var b = Vector3.Cross(d, t);
                        var c = Vector3.Zero;
                        foreach (var (s, w) in lobe) c += Radiance(t * s.X + b * s.Y + d * s.Z) * w;
                        c /= total;
                        int o = (y * n + x) * 4;
                        px[o] = (Half)c.X; px[o + 1] = (Half)c.Y; px[o + 2] = (Half)c.Z; px[o + 3] = Half.One;
                    }
                });
                faces[l][f] = MemoryMarshal.AsBytes(px.AsSpan()).ToArray();
            }
        }
        return new Studio { Faces = faces, Sh = Harmonics() };
    }

    static float Radical(int i)
    {
        uint b = (uint)i;
        b = b << 16 | b >> 16;
        b = (b & 0x55555555) << 1 | (b & 0xAAAAAAAA) >> 1;
        b = (b & 0x33333333) << 2 | (b & 0xCCCCCCCC) >> 2;
        b = (b & 0x0F0F0F0F) << 4 | (b & 0xF0F0F0F0) >> 4;
        b = (b & 0x00FF00FF) << 8 | (b & 0xFF00FF00) >> 8;
        return b * 2.3283064365386963e-10f;
    }

    /// <summary>The diffuse light as nine spherical harmonics, with all constants folded in (see irradiance() in the shaders).</summary>
    static Vector4[] Harmonics()
    {
        var c = new Vector3[9];
        const int N = 20000;
        for (int i = 0; i < N; i++)
        {
            float y = 1 - 2 * (i + 0.5f) / N, r = MathF.Sqrt(1 - y * y), phi = i * 2.399963f;
            var d = new Vector3(r * MathF.Cos(phi), y, r * MathF.Sin(phi));
            var l = Radiance(d);
            c[0] += l; c[1] += l * d.Y; c[2] += l * d.Z; c[3] += l * d.X;
            c[4] += l * d.X * d.Y; c[5] += l * d.Y * d.Z; c[6] += l * (3 * d.Z * d.Z - 1); c[7] += l * d.X * d.Z; c[8] += l * (d.X * d.X - d.Y * d.Y);
        }
        float[] y2 = [0.282095f, 0.488603f, 0.488603f, 0.488603f, 1.092548f, 1.092548f, 0.315392f, 1.092548f, 0.546274f];
        float[] a = [1, 2f / 3, 2f / 3, 2f / 3, 0.25f, 0.25f, 0.25f, 0.25f, 0.25f];
        return c.Select((v, i) => new Vector4(v * (4 * MathF.PI / N) * y2[i] * y2[i] * a[i], 0)).ToArray();
    }
}
