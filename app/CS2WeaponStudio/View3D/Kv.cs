using System.Numerics;
using ValveKeyValue;
using ValveResourceFormat;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.View3D;

/// <summary>Short readers for the game's KeyValues3 data and compiled resources.</summary>
static class Kv
{
    public static KVObject? Get(this KVObject? o, string key) => o != null && o.IsCollection && o.TryGetValue(key, out var v) && v is { IsNull: false } ? v : null;

    public static string Str(this KVObject? o, string key, string dflt = "")
    {
        var v = o.Get(key);
        return v == null || v.IsCollection || v.IsArray ? dflt : v.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static double Num(this KVObject? o, string key, double dflt = 0)
    {
        var v = o.Get(key);
        return v == null ? dflt : AsNum(v, dflt);
    }

    public static double AsNum(KVObject v, double dflt = 0)
    {
        if (v.IsCollection || v.IsArray) return dflt;
        try { return v.ToDouble(System.Globalization.CultureInfo.InvariantCulture); }
        catch (Exception) { return dflt; }
    }

    public static bool Bool(this KVObject? o, string key, bool dflt = false)
    {
        var v = o.Get(key);
        if (v == null) return dflt;
        try { return v.ToBoolean(System.Globalization.CultureInfo.InvariantCulture); }
        catch (Exception) { return AsNum(v) != 0; }
    }

    public static IEnumerable<KVObject> List(this KVObject? o, string key)
    {
        var v = o.Get(key);
        return v == null ? [] : Items(v);
    }

    public static IEnumerable<KVObject> Items(KVObject v)
    {
        if (!v.IsArray) yield break;
        for (int i = 0; i < v.Count; i++) yield return v[i];
    }

    public static float[] Floats(this KVObject? o, string key)
    {
        var v = o.Get(key);
        return v == null ? [] : Floats(v);
    }

    public static float[] Floats(KVObject v) => Items(v).SelectMany(x => x.IsArray ? Floats(x) : [(float)AsNum(x)]).ToArray();

    /// <summary>Binary data (a compiled expression).</summary>
    public static byte[]? Blob(KVObject v)
    {
        try { return v.IsArray ? Items(v).Select(x => (byte)AsNum(x)).ToArray() : v.AsBlob(); }
        catch (Exception) { return null; }
    }

    /// <summary>A resource path without the type prefix and quotes some values carry.</summary>
    public static string Path(string? p)
    {
        p ??= "";
        if (p.StartsWith("resource_name:")) p = p["resource_name:".Length..];
        return p.Trim('"').Replace('\\', '/');
    }

    public static string Compiled(string p) => p.EndsWith("_c") ? p : p + "_c";

    public static Resource? Open(GameFiles game, string path, bool perfectWorld = false)
    {
        var raw = game.Read(Compiled(Path(path)), perfectWorld);
        if (raw == null) return null;
        var r = new Resource { FileName = Compiled(Path(path)) };
        r.Read(new MemoryStream(raw));
        return r;
    }

    /// <summary>The main data of a compiled KV3 resource.</summary>
    public static KVObject? Data(GameFiles game, string path, bool perfectWorld = false)
    {
        using var r = Open(game, path, perfectWorld);
        return r == null ? null : Root(r);
    }

    public static KVObject? Root(Resource r) => r.DataBlock switch
    {
        ValveResourceFormat.ResourceTypes.BinaryKV3 k => k.Data,
        ValveResourceFormat.ResourceTypes.KeyValuesOrNTRO n => n.Data,
        _ => null,
    };
}
