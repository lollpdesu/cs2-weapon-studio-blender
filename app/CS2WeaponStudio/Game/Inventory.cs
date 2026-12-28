using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CS2WeaponStudio.Game;

/// <summary>An item of an inventory. Code: its "Item Certificate", the same code an inspect link carries.</summary>
public sealed record InventoryItem(string AssetId, string Code)
{
    LinkItem? _item;
    /// <summary>The finish, wear, pattern, stickers, charm, name tag and kills.</summary>
    [JsonIgnore] public LinkItem Item => _item ??= InspectLink.Decode(Code);
}

/// <summary>A CS2 inventory as Steam shows it, newest item first. It is kept in the data folder, so the next start needs no internet.</summary>
public sealed record Inventory(string SteamId, string Owner, DateTime Read, List<InventoryItem> Items)
{
    static string File => Path.Combine(AppPaths.DataFolder, "inventory.json");
    /// <summary>False: Steam didn't show what was traded within the last days.</summary>
    [JsonIgnore] public bool All { get; init; } = true;

    public void Save()
    {
        try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, InventoryJson.Default.Inventory)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("inventory: " + e.Message); }
    }

    public static Inventory? Load()
    {
        try { return System.IO.File.Exists(File) ? JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), InventoryJson.Default.Inventory) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Forget()
    {
        try { System.IO.File.Delete(File); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSerializable(typeof(Inventory))]
internal partial class InventoryJson : JsonSerializerContext { }

/// <summary>Why an inventory can't be shown, in words for the user.</summary>
public sealed class InventoryException(string message) : Exception(message);

/// <summary>Reads public CS2 inventories from steamcommunity.com: the same pages a browser gets, without signing in. Steam allows few of
/// these questions in a row, so there are as few as possible, and a refusal is waited out.</summary>
public sealed class InventoryReader
{
    /// <summary>Asks for an address: the status and the text. The tests put their own in here.</summary>
    public Func<string, CancellationToken, Task<(int Status, string Text)>> Ask { get; init; } = AskSteam;
    /// <summary>The seconds to wait after each refusal.</summary>
    public int[] Waits { get; init; } = [20, 40, 60, 90];
    /// <summary>What it does right now, for the window.</summary>
    public Action<string>? Progress { get; init; }

    const string Site = "https://steamcommunity.com";
    const int Page = 1000;
    const ulong FirstAccount = 76561197960265728;       // an account's number starts here
    static readonly Lazy<HttpClient> Http = new(() =>
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(15), UseCookies = false }) { Timeout = TimeSpan.FromSeconds(40) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CS2WeaponStudio/" + Link.BlenderLink.ProgramVersion);
        return c;
    });

    static async Task<(int, string)> AskSteam(string address, CancellationToken ct)
    {
        using var r = await Http.Value.GetAsync(address, ct);
        return ((int)r.StatusCode, await r.Content.ReadAsStringAsync(ct));
    }

    // ------------------------------------------------------------------ links

    /// <summary>Whose inventory a text means: ("profiles", number) or ("id", name). Links to a profile, its inventory or a trade offer, and
    /// the bare number.</summary>
    public static (string Kind, string Who)? Find(string? text)
    {
        var t = (text ?? "").Trim();
        if (Regex.Match(t, @"steamcommunity\.com/(profiles|id)/([^/?#\s]+)", RegexOptions.IgnoreCase) is { Success: true } m)
        {
            var kind = m.Groups[1].Value.ToLowerInvariant();
            var who = Uri.UnescapeDataString(m.Groups[2].Value);
            return kind == "id" ? (kind, who) : IsNumber(who) ? (kind, who) : null;
        }
        if (Regex.Match(t, @"steamcommunity\.com/tradeoffer/new/?\?(?:.*&)?partner=(\d{1,10})\b", RegexOptions.IgnoreCase) is { Success: true } p && ulong.TryParse(p.Groups[1].Value, out var account))
            return ("profiles", (FirstAccount + account).ToString(CultureInfo.InvariantCulture));
        return IsNumber(t) ? ("profiles", t) : null;
    }

    static bool IsNumber(string t) => t.Length == 17 && ulong.TryParse(t, out var n) && n > FirstAccount;

    // ------------------------------------------------------------------ reading

    public async Task<Inventory> Read(string text, CancellationToken ct = default)
    {
        if (Find(text) is not { } at) throw new InventoryException("This is no link to a Steam inventory. It looks like steamcommunity.com/id/name/inventory");
        Progress?.Invoke("Looking for the profile");
        var (id, owner) = await Profile(at.Kind, at.Who, ct);
        var items = new List<InventoryItem>();
        Progress?.Invoke($"Reading the inventory of {owner}");
        bool any = await Part(id, 2, items, ct);
        // what was traded within the last days lies in a part of its own. Not every profile has it. When Steam wants a pause just for this
        // one, nobody has to wait for it: the inventory opens without
        bool all = true;
        try { await Part(id, 16, items, ct, waits: any ? 0 : Waits.Length); }
        catch (InventoryException) when (any) { all = false; }
        return new Inventory(id, owner, DateTime.Now, items) { All = all };
    }

    async Task<(string Id, string Name)> Profile(string kind, string who, CancellationToken ct)
    {
        var (status, text) = await Patient($"{Site}/{kind}/{Uri.EscapeDataString(who)}/?xml=1", ct);
        XElement? x = null;
        try { x = XDocument.Parse(text).Root; }
        catch (System.Xml.XmlException) { }
        var id = x?.Element("steamID64")?.Value ?? "";
        if (IsNumber(id)) return (id, x!.Element("steamID")?.Value.Trim() is { Length: > 0 } n ? n : id);
        if (x?.Element("error") != null || status == 404) throw new InventoryException("There is no Steam profile with this link");
        // the number is all that is needed: the name can be missing
        return kind == "profiles" ? (who, who) : throw new InventoryException($"Steam didn't show this profile ({status})");
    }

    /// <summary>One part of the inventory, page by page. False: there is nothing in it.</summary>
    async Task<bool> Part(string id, int context, List<InventoryItem> items, CancellationToken ct, int waits = int.MaxValue)
    {
        string from = "";
        int seen = 0;
        for (int page = 0; page < 50; page++)
        {
            var (status, text) = await Patient($"{Site}/inventory/{id}/730/{context}?l=english&count={Page}{(from.Length > 0 ? "&start_assetid=" + from : "")}", ct, waits);
            if (status is 401 or 403) throw new InventoryException("This inventory is private. Its owner can open it in Steam under Edit Profile > Privacy Settings > Inventory");
            if (status != 200) throw new InventoryException($"Steam didn't show this inventory ({status})");
            JsonDocument doc;
            try { doc = JsonDocument.Parse(text); }
            catch (JsonException) { throw new InventoryException("Steam sent something that isn't an inventory"); }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return seen > 0;
                var codes = new Dictionary<string, string>();
                if (root.TryGetProperty("asset_properties", out var all) && all.ValueKind == JsonValueKind.Array)
                    foreach (var a in all.EnumerateArray())
                        if (Text(a, "assetid") is { } asset && Certificate(a) is { } code) codes[asset] = code;
                foreach (var a in assets.EnumerateArray())
                {
                    seen++;
                    if (Text(a, "assetid") is { } asset && codes.TryGetValue(asset, out var code) && Good(asset, code) is { } item) items.Add(item);
                }
                int total = root.TryGetProperty("total_inventory_count", out var t) && t.TryGetInt32(out var count) ? count : seen;
                if (Number(root, "more_items") != 1 || Text(root, "last_assetid") is not { Length: > 0 } last || last == from) return seen > 0;
                from = last;
                Progress?.Invoke($"Read {seen:N0} of {total:N0} items");
            }
        }
        return true;
    }

    static InventoryItem? Good(string asset, string code)
    {
        var i = new InventoryItem(asset, code);
        try { return i.Item.DefIndex > 0 ? i : null; }
        catch (Exception e) when (e is LinkException or FormatException or ArgumentException or OverflowException) { return null; }
    }

    static string? Text(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? null : v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null };
    static int Number(JsonElement e, string name) => int.TryParse(Text(e, name), out var n) ? n : 0;

    /// <summary>Property 6 of an item: its certificate.</summary>
    static string? Certificate(JsonElement asset)
    {
        if (!asset.TryGetProperty("asset_properties", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        foreach (var p in list.EnumerateArray())
            if (Number(p, "propertyid") == 6 && Text(p, "string_value") is { Length: > 10 } s) return s;
        return null;
    }

    /// <summary>Asks, and waits and asks again when Steam says "too many requests".</summary>
    async Task<(int Status, string Text)> Patient(string address, CancellationToken ct, int waits = int.MaxValue)
    {
        for (int n = 0; ; n++)
        {
            (int Status, string Text) r;
            try { r = await Ask(address, ct); }
            catch (HttpRequestException) { throw new InventoryException("Steam can't be reached. Is there an internet connection?"); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new InventoryException("Steam didn't answer in time"); }
            if (r.Status != 429) return r;
            if (n >= Math.Min(waits, Waits.Length)) throw new InventoryException("Steam refuses for now: too many questions from this internet connection. Try again in some minutes");
            for (int s = Waits[n]; s > 0; s--)
            {
                Progress?.Invoke($"Steam wants a pause: trying again in {s} s");
                await Task.Delay(1000, ct);
            }
        }
    }
}
