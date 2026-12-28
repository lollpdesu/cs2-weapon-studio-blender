using System.Collections.Concurrent;
using CS2WeaponStudio.Game;
using SkiaSharp;
using ValveKeyValue;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;

namespace CS2WeaponStudio.View3D;

/// <summary>What looks different in the Perfect World version. The pictures alone don't tell: the game never made new ones for some (the
/// Dust II pin has knives instead of its skull, its picture still shows the skull). Many of its files are only packed again and look the same.</summary>
public sealed partial class SceneLoader
{
    readonly ConcurrentDictionary<string, bool> _ownVersion = new();

    /// <summary>What was already found out; null: HasOwnVersion has to look first, which can take a second.</summary>
    public bool? KnownVersion(object? item) => !game.HasPerfectWorld || Look(item) is not { } look ? false : _ownVersion.TryGetValue(look.Key, out var own) ? own : null;

    public bool HasOwnVersion(object? item) => game.HasPerfectWorld && Look(item) is { } look && _ownVersion.GetOrAdd(look.Key, _ =>
    {
        try { return look.At(); }
        catch (Exception e) when (e is IOException or InvalidDataException or KeyNotFoundException or ArgumentException or NotSupportedException) { return false; }
    });

    (string Key, Func<bool> At)? Look(object? item) => item switch
    {
        Sticker s => ("sticker:" + s.Material, () => OtherMaterial($"stickers/{s.Material}.vmat")),
        Patch p => ("patch:" + p.Material, () => OtherMaterial(p.Vmat)),
        Skin { IsKept: true } s when (catalog.Coins.GetValueOrDefault(Coins.IdOf(s.WeaponKey))?.Model ?? catalog.Trophies.GetValueOrDefault(Trophies.IdOf(s.WeaponKey))?.Model) is { } model => (model, () => OtherModel(model)),
        Skin { PaintIndex: > 0 } s when catalog.Kits.TryGetValue(s.PaintIndex, out var kit) => ("kit:" + kit.Name, () => !s.IsGloves ? CompositePath(kit) is { } path && OtherFinish(path, 0)
            : GloveShader.Find(game, kit) is { } f && (f.Vmat.Length > 0 && OtherMaterial(f.Vmat) || f.CompMat.Length > 0 && OtherFinish(f.CompMat, 0))),
        _ => null,
    };

    /// <summary>The model, or one of the materials it names; its meshes don't have to be read for that.</summary>
    bool OtherModel(string path)
    {
        if (game.HasPerfectWorldVersion(Kv.Compiled(path))) return true;
        using var r = Kv.Open(game, path);
        return r?.ExternalReferences?.ResourceRefInfoList.Select(x => x.Name).Where(n => n.EndsWith(".vmat")).Any(OtherMaterial) == true;
    }

    bool OtherMaterial(string path)
    {
        if (Params.Read(game, path, false) is not { } a) return false;
        if (!game.HasPerfectWorldVersion(Kv.Compiled(path))) return a.Values.OfType<string>().Any(OtherPixels);
        if (Params.Read(game, path, true) is not { } b) return false;
        foreach (var (name, was) in a)
        {
            if (!b.TryGetValue(name, out var now)) continue;            // made with another version of the game: only what both have counts
            if (was is string x && now is string y && (x != y ? !(Common(x) && Common(y)) : OtherPixels(x))) return true;
            if (was is float[] c && now is float[] d && name.Contains("olor") && c.Zip(d).Any(v => MathF.Abs(v.First - v.Second) > 0.02f)) return true;
        }
        return false;
    }

    static bool Common(string path) => path.StartsWith("materials/default/");

    /// <summary>The composite material with everything it names, also in the ones it includes.</summary>
    bool OtherFinish(string path, int depth)
    {
        if (Kv.Data(game, path) is not { } data) return false;
        var names = new HashSet<string>();
        Names(data, names);
        return names.Any(n => n.EndsWith(".vmat") ? OtherMaterial(n) : n.EndsWith(".vtex") ? OtherPixels(n) : depth < 8 && OtherFinish(n, depth + 1));
    }

    static void Names(KVObject o, HashSet<string> names)
    {
        foreach (var (_, v) in o)
            if (v.IsArray || v.IsCollection) Names(v, names);
            else if (Kv.Path(v.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } s && (s.EndsWith(".vmat") || s.EndsWith(".vtex") || s.EndsWith(".vcompmat"))) names.Add(s);
    }

    /// <summary>Do the two pictures look different? Looked at in a small size: the files alone often differ although the picture is the same.</summary>
    bool OtherPixels(string path)
    {
        var name = Kv.Compiled(Kv.Path(path));
        if (Common(name) || !name.EndsWith(".vtex_c") || !game.HasPerfectWorldVersion(name) || !game.Exists(name)) return false;
        return _ownVersion.GetOrAdd(name, n =>
        {
            byte[] a = Small(n, false), b = Small(n, true);
            int other = 0;
            for (int i = 0; i < a.Length; i += 4)
                if (Math.Max(Math.Max(Math.Abs(a[i] - b[i]), Math.Abs(a[i + 1] - b[i + 1])), Math.Max(Math.Abs(a[i + 2] - b[i + 2]), Math.Abs(a[i + 3] - b[i + 3]))) > 20) other++;
            return other > a.Length / 4 / 500;
        });
    }

    byte[] Small(string name, bool perfectWorld)
    {
        const int Side = 64;
        using var file = game.Lend(name, perfectWorld)!.Value;
        using var r = new Resource();
        r.Read(file.Open());
        if (r.DataBlock is not Texture t) throw new InvalidDataException(name);
        int level = 0;
        while (level + 1 < t.NumMipLevels && Math.Max(t.Width, t.Height) >> (level + 1) >= Side * 2) level++;
        using var bmp = t.GenerateBitmap(0, Texture.CubemapFace.PositiveX, (uint)level, TextureCodec.None);
        using var plain = new SKBitmap(new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        // the alpha is often a mask: the colours stay as they are
        if (bmp.ColorType == SKColorType.Bgra8888) bmp.GetPixelSpan().CopyTo(plain.GetPixelSpan()); else bmp.CopyTo(plain, SKColorType.Bgra8888);
        var o = new byte[Side * Side * 4];
        var px = plain.GetPixelSpan();
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                int x0 = x * plain.Width / Side, x1 = Math.Max(x0 + 1, (x + 1) * plain.Width / Side), y0 = y * plain.Height / Side, y1 = Math.Max(y0 + 1, (y + 1) * plain.Height / Side);
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int v = y0; v < y1; v++) for (int u = x0; u < x1; u++) sum += px[v * plain.RowBytes + u * 4 + c];
                    o[(y * Side + x) * 4 + c] = (byte)(sum / ((x1 - x0) * (y1 - y0)));
                }
            }
        return o;
    }
}
