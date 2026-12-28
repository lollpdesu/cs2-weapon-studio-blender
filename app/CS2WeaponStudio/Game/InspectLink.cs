using System.IO.Hashing;
using System.Text;
using System.Text.RegularExpressions;

namespace CS2WeaponStudio.Game;

public sealed record LinkSticker(int Slot, int StickerId, double Wear, double Rotation, double OffsetX, double OffsetY,
    double OffsetZ, int Pattern, int WrappedSticker);

/// <summary>An item read from a console (inspect) link.</summary>
public sealed record LinkItem(int DefIndex, int PaintIndex, double Wear, int Seed, bool StatTrak, int Kills, string NameTag,
    List<LinkSticker> Stickers, List<LinkSticker> Charms);

public sealed class LinkException(string message) : Exception(message);

/// <summary>CS2 console links, decoded offline (as the add-on's inspect_link.py). The hex string is a key byte, the item
/// (protobuf CEconItemPreviewDataBlock) XOR'ed with it, and a 4-byte checksum. Old S…A…D… links carry no item data.</summary>
public static class InspectLink
{
    /// <summary>True for text that is an inspect link rather than a search: the console command, a steam:// link with it,
    /// or the long hex string alone.</summary>
    public static bool LooksLikeLink(string text)
    {
        var t = text.Trim();
        if (t.Contains("csgo_econ_action_preview", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) && t.Contains("+csgo_econ", StringComparison.OrdinalIgnoreCase)) return true;
        return t.Length >= 30 && t.All(Uri.IsHexDigit);
    }

    public static LinkItem Decode(string text)
    {
        var hx = ExtractHex(text);
        if (hx.Length % 2 == 1) throw new LinkException("The link's hex code has an odd length (cut off?)");
        var raw = Convert.FromHexString(hx);
        if (raw.Length < 6) throw new LinkException("The link's hex code is too short");
        byte key = raw[0];
        var body = raw.Select(b => (byte)(b ^ key)).ToArray();
        var payload = body[1..^4];
        // the checksum covers the key byte as it is and the decoded item
        var crcInput = new byte[payload.Length + 1];
        crcInput[0] = key;
        payload.CopyTo(crcInput, 1);
        uint c = Crc32.HashToUInt32(crcInput);
        uint folded = (c & 0xFFFF) ^ (uint)(payload.Length * (long)c);
        uint stored = (uint)(body[^4] << 24 | body[^3] << 16 | body[^2] << 8 | body[^1]);
        if (folded != stored) throw new LinkException("The link's checksum doesn't match (incomplete or changed link)");

        int def = 0, paint = 0, seed = 0, quality = 0;
        double wear = 0;
        bool killScore = false, killValue = false;
        int kills = 0;
        string name = "";
        var stickers = new List<LinkSticker>();
        var charms = new List<LinkSticker>();
        foreach (var (field, v) in Fields(payload))
        {
            switch (field)
            {
                case 3: def = (int)v.Int; break;
                case 4: paint = (int)v.Int; break;
                case 6: quality = (int)v.Int; break;
                case 7: wear = v.Bytes == null && v.Float == null ? BitConverter.Int32BitsToSingle((int)(uint)v.Int) : v.Float ?? 0; break;
                case 8: seed = (int)v.Int; break;
                case 9: killScore = true; break;
                case 10: killValue = true; kills = (int)v.Int; break;
                case 11: name = v.Bytes != null ? Encoding.UTF8.GetString(v.Bytes) : ""; break;
                case 12 or 20 when v.Bytes != null:
                    int slot = 0, id = 0, pattern = 0, wrapped = 0;
                    double sw = 0, rot = 0, ox = 0, oy = 0, oz = 0;
                    foreach (var (sf, sv) in Fields(v.Bytes))
                        switch (sf)
                        {
                            case 1: slot = (int)sv.Int; break;
                            case 2: id = (int)sv.Int; break;
                            case 3: sw = sv.Float ?? 0; break;
                            case 5: rot = sv.Float ?? 0; break;
                            case 7: ox = sv.Float ?? 0; break;
                            case 8: oy = sv.Float ?? 0; break;
                            case 9: oz = sv.Float ?? 0; break;
                            case 10: pattern = (int)sv.Int; break;
                            case 12: wrapped = (int)sv.Int; break;
                        }
                    (field == 12 ? stickers : charms).Add(new LinkSticker(slot, id, sw, rot, ox, oy, oz, pattern, wrapped));
                    break;
            }
        }
        return new LinkItem(def, paint, wear, seed, killScore || killValue || quality == 9, kills, name, stickers, charms);
    }

    /// <summary>The link for an item: the game shows it when the link is opened, and Decode reads it back. rarity and quality are the
    /// game's numbers (1 Consumer to 7 Contraband; 3 a star item, 4 normal, 9 StatTrak).</summary>
    public static string Encode(LinkItem item, int rarity, int quality)
    {
        var p = new Writer();
        p.Int(3, (ulong)item.DefIndex).Int(4, (ulong)item.PaintIndex).Int(5, (ulong)rarity).Int(6, (ulong)quality);
        p.Int(7, (uint)BitConverter.SingleToInt32Bits((float)item.Wear)).Int(8, (ulong)item.Seed);
        if (item.StatTrak) p.Int(9, 0).Int(10, (ulong)Math.Max(0, item.Kills));
        if (item.NameTag.Length > 0) p.Bytes(11, Encoding.UTF8.GetBytes(item.NameTag));
        foreach (var (field, list) in new[] { (12, item.Stickers), (20, item.Charms) })
            foreach (var s in list)
            {
                var m = new Writer().Int(1, (ulong)s.Slot).Int(2, (ulong)s.StickerId);
                if (s.Wear != 0) m.Float(3, s.Wear);
                if (s.Rotation != 0) m.Float(5, s.Rotation);
                if (s.OffsetX != 0) m.Float(7, s.OffsetX);
                if (s.OffsetY != 0) m.Float(8, s.OffsetY);
                if (s.OffsetZ != 0) m.Float(9, s.OffsetZ);
                if (s.Pattern != 0) m.Int(10, (ulong)s.Pattern);
                if (s.WrappedSticker != 0) m.Int(12, (ulong)s.WrappedSticker);
                p.Bytes(field, m.Data.ToArray());
            }
        return "steam://rungame/730/76561202255233023/+csgo_econ_action_preview%20" + Seal(p.Data);
    }

    /// <summary>The item's bytes with the key (0: not hidden) before and the checksum behind them.</summary>
    public static string Seal(List<byte> payload)
    {
        byte[] all = [0, .. payload];
        uint c = Crc32.HashToUInt32(all), folded = (c & 0xFFFF) ^ (uint)(payload.Count * (long)c);
        return Convert.ToHexString([.. all, (byte)(folded >> 24), (byte)(folded >> 16), (byte)(folded >> 8), (byte)folded]);
    }

    sealed class Writer
    {
        public readonly List<byte> Data = new();
        void Var(ulong v) { while (v >= 0x80) { Data.Add((byte)(v | 0x80)); v >>= 7; } Data.Add((byte)v); }
        public Writer Int(int field, ulong v) { Var((ulong)field << 3); Var(v); return this; }
        public Writer Float(int field, double v) { Var((ulong)field << 3 | 5); Data.AddRange(BitConverter.GetBytes((float)v)); return this; }
        public Writer Bytes(int field, byte[] v) { Var((ulong)field << 3 | 2); Var((ulong)v.Length); Data.AddRange(v); return this; }
    }

    static string ExtractHex(string text)
    {
        var t = (text ?? "").Trim();
        for (int i = 0; i < 3; i++) t = Uri.UnescapeDataString(t.Replace('+', ' '));   // some sites encode the link twice
        var m = Regex.Match(t, @"csgo_econ_action_preview[\s+]+([0-9A-Fa-f]+)\b");
        if (m.Success) return m.Groups[1].Value;
        if (Regex.IsMatch(t, @"^[0-9A-Fa-f]{20,}$")) return t;
        if (Regex.IsMatch(t, @"csgo_econ_action_preview[\s+]*[SM]\d+A\d+D\d+") || Regex.IsMatch(t, @"\b[SM]\d{5,}A\d+D\d+\b"))
            throw new LinkException("This is an old-style inspect link (S…A…D…). It only points at the item on Valve's servers and "
                                    + "contains no item data. Use a console link with a long hex code");
        throw new LinkException("No console link found. Paste the whole 'csgo_econ_action_preview …' line");
    }

    readonly record struct Value(ulong Int, float? Float, byte[]? Bytes);

    static IEnumerable<(int Field, Value V)> Fields(byte[] d)
    {
        int i = 0;
        var list = new List<(int, Value)>();
        while (i < d.Length)
        {
            ulong tag = Varint(d, ref i);
            int field = (int)(tag >> 3), wire = (int)(tag & 7);
            switch (wire)
            {
                case 0: list.Add((field, new Value(Varint(d, ref i), null, null))); break;
                case 5:
                    if (i + 4 > d.Length) throw new LinkException("The link data is cut off");
                    list.Add((field, new Value(0, BitConverter.ToSingle(d, i), null)));
                    i += 4;
                    break;
                case 1:
                    if (i + 8 > d.Length) throw new LinkException("The link data is cut off");
                    list.Add((field, new Value(0, (float)BitConverter.ToDouble(d, i), null)));
                    i += 8;
                    break;
                case 2:
                    ulong size = Varint(d, ref i);
                    if (size > (ulong)(d.Length - i)) throw new LinkException("The link data is cut off");
                    int n = (int)size;
                    if (i + n > d.Length) throw new LinkException("The link data is cut off");
                    list.Add((field, new Value(0, null, d[i..(i + n)])));
                    i += n;
                    break;
                default: throw new LinkException($"Unknown data in the link (wire type {wire})");
            }
        }
        return list;
    }

    static ulong Varint(byte[] d, ref int i)
    {
        ulong v = 0;
        int shift = 0;
        while (true)
        {
            if (i >= d.Length) throw new LinkException("The link data is cut off");
            byte b = d[i++];
            if (shift > 63) throw new LinkException("The link data is damaged");
            v |= (ulong)(b & 0x7F) << shift;
            shift += 7;
            if (b < 0x80) return v;
        }
    }
}
