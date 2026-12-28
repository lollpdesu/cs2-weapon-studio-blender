using System.Runtime.InteropServices;
using SkiaSharp;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>One stored mip level of a texture.</summary>
public readonly record struct MipLevel(int Width, int Height, int Offset, int Length);

/// <summary>A game texture on the CPU, in the form the graphics card takes it. Block compressed textures stay compressed (as in the
/// game: a quarter of the memory, with Valve's own mip levels), others are RGBA8 or half floats.</summary>
public sealed class TextureData
{
    public string Key = "";
    public byte[] Data = [];                // empty once the card has it
    public List<MipLevel> Mips = new();     // empty: the card has it already
    bool _lent;

    /// <summary>Room for this many bytes; Release gives it back.</summary>
    public void Take(int bytes) { Release(); (Data, _lent) = (Blocks.Take(bytes), true); }

    /// <summary>The data isn't needed any more.</summary>
    public void Release()
    {
        var was = Data;
        Data = [];
        if (_lent) Blocks.Return(was);
        _lent = false;
    }

    public int Format;                  // the GL internal format
    public bool Compressed;
    public int PixelFormat = Gl.RGBA, PixelType = Gl.UNSIGNED_BYTE;
    public bool MakeMips;               // the file has one level only: the card makes the rest
    public int Skip, Stored = 1;        // the file's level that Mips starts with, and how many levels the file has
    public int Width => Mips[0].Width;
    public int Height => Mips[0].Height;

    /// <summary>A plain colour.</summary>
    public static TextureData Solid(string key, byte r, byte g, byte b, byte a) =>
        new() { Key = key, Data = [r, g, b, a], Mips = { new(1, 1, 0, 4) }, Format = Gl.RGBA8 };
}

/// <summary>Reads textures from the game files for the 3D view (on a worker thread).</summary>
public sealed class TextureSource(GameFiles game, Func<int, bool> supports)
{
    /// <summary>The largest side a texture is uploaded with; bigger ones start at a smaller stored mip level.</summary>
    public int MaxSize { get; set; } = 2048;

    public static string KeyOf(string path, bool srgb, bool perfectWorld) => $"{path}|{(srgb ? "s" : "l")}{(perfectWorld ? "p" : "")}";

    public TextureData? Load(string path, bool srgb, bool perfectWorld)
    {
        var name = Kv.Compiled(Kv.Path(path));
        if (game.Lend(name, perfectWorld) is not { } file) return null;
        using var back = file;
        using var r = new Resource { FileName = name };
        r.Read(file.Open());
        if (r.DataBlock is not Texture t) return null;
        var d = new TextureData { Key = KeyOf(path, srgb, perfectWorld) };
        int skip = 0;
        while (skip < t.NumMipLevels - 1 && Math.Max(t.Width >> skip, t.Height >> skip) > MaxSize) skip++;
        (d.Skip, d.Stored) = (skip, t.NumMipLevels);

        int bc = t.Format switch
        {
            VTexFormat.DXT1 => srgb ? Gl.BC1_SRGB : Gl.BC1,
            VTexFormat.DXT5 => srgb ? Gl.BC3_SRGB : Gl.BC3,
            VTexFormat.ATI1N => Gl.BC4,
            VTexFormat.ATI2N => Gl.BC5,
            VTexFormat.BC7 => srgb ? Gl.BC7_SRGB : Gl.BC7,
            _ => 0,
        };
        // BC4 / BC5 have no sRGB form; YCoCg colours in DXT5 need their own decoding
        bool raw = bc != 0 && supports(bc) && !(srgb && bc is Gl.BC4 or Gl.BC5)
                   && !(t.Format == VTexFormat.DXT5 && t.RetrieveCodecFromResourceEditInfo().HasFlag(TextureCodec.YCoCg));
        if (raw || t.Format is VTexFormat.RGBA8888 or VTexFormat.RGBA16161616F or VTexFormat.R16F or VTexFormat.RG1616F)
        {
            d.Compressed = raw;
            d.Format = raw ? bc : t.Format switch
            {
                VTexFormat.RGBA8888 => srgb ? Gl.SRGB8_ALPHA8 : Gl.RGBA8,
                VTexFormat.RGBA16161616F => Gl.RGBA16F,
                VTexFormat.R16F => Gl.R16F,
                _ => Gl.RG16F,
            };
            (d.PixelFormat, d.PixelType) = t.Format switch
            {
                VTexFormat.RGBA16161616F => (Gl.RGBA, Gl.HALF_FLOAT),
                VTexFormat.R16F => (Gl.RED, Gl.HALF_FLOAT),
                VTexFormat.RG1616F => (Gl.RG, Gl.HALF_FLOAT),
                _ => (Gl.RGBA, Gl.UNSIGNED_BYTE),
            };
            int total = 0;
            for (int m = skip; m < t.NumMipLevels; m++)
            {
                int len = t.CalculateBufferSizeForMipLevel((uint)m);
                d.Mips.Add(new(Math.Max(1, t.Width >> m), Math.Max(1, t.Height >> m), total, len));
                total += len;
            }
            d.Take(total);
            for (int i = 0; i < d.Mips.Count; i++)
                t.ReadTextureMipLevel(d.Data.AsSpan(d.Mips[i].Offset, d.Mips[i].Length), (uint)(skip + i));
            // compressed levels need whole 4 x 4 blocks to be tiled up to the next level: drop what isn't a power-of-two chain
            if (raw && (d.Width % 4 != 0 || d.Height % 4 != 0)) return Decode(t, d, srgb, skip);
            d.MakeMips = d.Mips.Count == 1 && !raw && Math.Max(d.Width, d.Height) > 1;
            return d;
        }
        return Decode(t, d, srgb, skip);
    }

    /// <summary>The red channel of a texture as numbers the program itself can look up (0..1, V down, tiling), about 256 pixels wide.</summary>
    public Func<System.Numerics.Vector2, float>? Red(string path, bool perfectWorld)
    {
        using var r = Kv.Open(game, path, perfectWorld);
        if (r?.DataBlock is not Texture t) return null;
        int skip = 0;
        while (skip < t.NumMipLevels - 1 && Math.Max(t.Width >> skip, t.Height >> skip) > 256) skip++;
        var d = Decode(t, new TextureData(), false, skip);
        int w = d.Width, h = d.Height;
        return uv => d.Data[(Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * h), 0, h - 1) * w + Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * w), 0, w - 1)) * 4] / 255f;
    }

    static TextureData Decode(Texture t, TextureData d, bool srgb, int skip)
    {
        using var bmp = t.GenerateBitmap(0, Texture.CubemapFace.PositiveX, (uint)skip, TextureCodec.None);
        var info = new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        d.Take(info.BytesSize);
        var h = GCHandle.Alloc(d.Data, GCHandleType.Pinned);
        try
        {
            using var src = bmp.PeekPixels();
            src.WithAlphaType(SKAlphaType.Unpremul).ReadPixels(info, h.AddrOfPinnedObject(), info.RowBytes);
        }
        finally { h.Free(); }
        d.Compressed = false;
        d.Format = srgb ? Gl.SRGB8_ALPHA8 : Gl.RGBA8;
        (d.PixelFormat, d.PixelType) = (Gl.RGBA, Gl.UNSIGNED_BYTE);
        d.Mips.Clear();
        d.Mips.Add(new(bmp.Width, bmp.Height, 0, info.BytesSize));
        d.MakeMips = true;
        return d;
    }
}
