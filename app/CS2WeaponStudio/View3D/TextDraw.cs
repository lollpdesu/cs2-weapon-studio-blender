using System.Numerics;
using SkiaSharp;

namespace CS2WeaponStudio.View3D;

/// <summary>Text the game prints on models: the name tag's name and the sticker slab's label. One channel: how much text covers.</summary>
public static class TextDraw
{
    const int TagSize = 1024;

    static TextureData Data(string key, float[] cover, int w, int h)
    {
        var d = new byte[w * h];
        for (int i = 0; i < d.Length; i++) d[i] = (byte)Math.Clamp(cover[i] * 255 + 0.5f, 0, 255);
        return new TextureData { Key = key, Data = d, Mips = { new(w, h, 0, d.Length) }, Format = Gl.R8, PixelFormat = Gl.RED, MakeMips = true };
    }

    static float[] Alpha(SKBitmap b)
    {
        var r = new float[b.Width * b.Height];
        var px = b.GetPixelSpan();
        for (int i = 0; i < r.Length; i++) r[i] = px[i * 4 + 3] / 255f;
        return r;
    }

    /// <summary>The name on a name tag: Arial Narrow at (0.04, 0.038) of the texture, 0.09 of it tall (nametag_text.py in the add-on);
    /// a longer name is narrowed to fit the plate.</summary>
    public static TextureData NameTag(string text)
    {
        text = text.Trim();
        using var bmp = new SKBitmap(new SKImageInfo(TagSize, TagSize, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Transparent);
            if (text.Length > 0)
            {
                var narrow = SKTypeface.FromFamilyName("Arial Narrow");
                bool real = narrow.FamilyName.Contains("Narrow");
                using var face = real ? narrow : SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
                using var font = new SKFont(face, 0.09f * TagSize) { Subpixel = true, Edging = SKFontEdging.Antialias, Hinting = SKFontHinting.None };
                using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
                float w = font.MeasureText(text), k = Math.Min(real ? 1 : 0.82f, (0.92f - 0.04f) * TagSize / Math.Max(1, w));
                c.Translate(0.04f * TagSize, 0.038f * TagSize + 0.09f * TagSize * 0.905f);
                c.Scale(k, 1);
                c.DrawText(text, 0, 0, font, paint);
            }
        }
        var px = bmp.GetPixelSpan();
        var d = new TextureData { Key = "name tag|" + text, Mips = { new(TagSize, TagSize, 0, TagSize * TagSize) }, Format = Gl.R8, PixelFormat = Gl.RED, MakeMips = true };
        d.Take(TagSize * TagSize);
        for (int i = 0; i < TagSize * TagSize; i++) d.Data[i] = px[i * 4 + 3];
        return d;
    }

    /// <summary>Where the slab's label lies on its texture (slab_label.py in the add-on).</summary>
    public static readonly Vector4 SlabBox = new(12 / 1024f, 15 / 1024f, 498 / 1024f, 112 / 1024f);

    public static TextureData Slab(string name, int id, string gameFolder)
    {
        const int S = 4, L = 12, T = 15, W = (498 - L) * S, H = (112 - T) * S;
        var file = Path.Combine(gameFolder, "panorama", "fonts", "notosans-regular.ttf");
        using var face = (File.Exists(file) ? SKTypeface.FromStream(new MemoryStream(File.ReadAllBytes(file))) : null) ?? SKTypeface.Default;
        using var em = new SKFont(face, 2048) { Hinting = SKFontHinting.None };
        // whole pixels per letter, as the game sets it
        int Advance(char c, int size) => ((int)(em.MeasureText(c.ToString()) / 2048 * size * 64 + 0.5f) + 32) / 64;
        int Wide(string t, int size) => t.Sum(c => Advance(c, size));
        var all = new float[W * H];
        void Line(string text, int left, int top, int width, int height, int size, bool right, float strength, int bx, int by, float power)
        {
            while (size > 8 && (Math.Ceiling(2189 / 2048.0 * size) + Math.Ceiling(600 / 2048.0 * size) > height || Wide(text, size) > width)) size--;
            if (right) left += width - Wide(text, size);
            using var bmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(bmp))
            using (var font = new SKFont(face, size * S) { Hinting = SKFontHinting.None, Edging = SKFontEdging.Antialias })
            using (var paint = new SKPaint { Color = SKColors.White, IsAntialias = true })
            {
                c.Clear(SKColors.Transparent);
                float x = left, y = top + (int)(2189 / 2048.0 * size + 0.5);
                foreach (var ch in text) { c.DrawText(ch.ToString(), (x - L) * S, (y - T) * S, font, paint); x += Advance(ch, size); }
            }
            var a = Blur(Blur(Alpha(bmp), bx, 1, W, H), by, W, H, W);
            for (int i = 0; i < all.Length; i++) all[i] = Math.Max(all[i], strength * (1 - MathF.Pow(1 - Math.Clamp(a[i], 0, 1), power)));
        }
        Line("COUNTER-STRIKE 2", 25, 23, 465, 25, 20, false, 0.749f, 8, 6, 5);
        Line("MINT GRADED STICKER", 25, 23, 465, 25, 20, true, 0.749f, 8, 6, 5);
        Line(name, 25, 48, 470, 35, 30, false, 0.831f, 8, 6, 4);
        Line(id.ToString("D10"), 25, 85, 465, 25, 20, true, 0.48f, 4, 4, 2.5f);
        return Data($"slab|{id}|{name}", all, W, H);
    }

    /// <summary>The mean over n pixels along lines of the given step (count pixels long, other lines).</summary>
    static float[] Blur(float[] a, int n, int step, int count, int other)
    {
        var r = new float[a.Length];
        int line = step == 1 ? count : 1;
        for (int o = 0; o < other; o++)
            for (int i = 0; i < count; i++)
            {
                float sum = 0;
                for (int k = i - n / 2; k < i - n / 2 + n; k++) if (k >= 0 && k < count) sum += a[o * line + k * step];
                r[o * line + i * step] = sum / n;
            }
        return r;
    }
}
