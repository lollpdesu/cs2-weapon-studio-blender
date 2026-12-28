using System.Text;

namespace CS2WeaponStudio.Game;

/// <summary>A KeyValues1 block: keys keep their first value, blocks with the same key are merged
/// (items_game.txt splits sections such as paint_kits across several blocks).</summary>
public sealed class KvBlock
{
    readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    readonly List<string> _order = new();

    public IEnumerable<string> Keys => _order;
    public IEnumerable<KeyValuePair<string, object>> Entries => _order.Select(k => new KeyValuePair<string, object>(k, _values[k]));

    public object? this[string key] => _values.TryGetValue(key, out var v) ? v : null;
    public KvBlock? Block(string key) => this[key] as KvBlock;
    public string Str(string key, string fallback = "") => this[key] as string ?? fallback;

    public void Merge(string key, object value)
    {
        if (!_values.TryGetValue(key, out var old))
        {
            _values[key] = value;
            _order.Add(key);
        }
        else if (old is KvBlock ob && value is KvBlock nb)
        {
            foreach (var (k, v) in nb.Entries)
                ob.Merge(k, v);
        }
    }

    public KvBlock? First => _order.Count > 0 ? _values[_order[0]] as KvBlock : null;
}

/// <summary>Small, forgiving KeyValues1 text parser: comments and [$PLATFORM] conditionals are skipped.</summary>
public static class Kv1
{
    public static KvBlock Parse(string text)
    {
        var root = new KvBlock();
        var stack = new Stack<KvBlock>();
        stack.Push(root);
        string? key = null;
        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                while (i < n && text[i] != '\n') i++;
                continue;
            }
            if (c == '[')
            {
                while (i < n && text[i] != ']' && text[i] != '\n') i++;
                i++;
                continue;
            }
            if (c == '{')
            {
                i++;
                var block = new KvBlock();
                if (key != null)
                {
                    stack.Peek().Merge(key, block);
                    if (stack.Peek()[key] is KvBlock existing) block = existing;
                }
                stack.Push(block);
                key = null;
                continue;
            }
            if (c == '}')
            {
                i++;
                if (stack.Count > 1) stack.Pop();
                key = null;
                continue;
            }
            string tok;
            if (c == '"')
            {
                i++;
                int end = text.AsSpan(i).IndexOfAny('"', '\\');
                if (end < 0) end = n - i;
                if (i + end >= n || text[i + end] == '"')
                {
                    tok = text.Substring(i, end);       // nearly every one
                    i += end + 1;
                }
                else
                {
                    var sb = new StringBuilder();
                    while (i < n && text[i] != '"')
                    {
                        if (text[i] == '\\' && i + 1 < n)
                        {
                            char e = text[i + 1];
                            sb.Append(e switch { 'n' => '\n', 't' => '\t', _ => e });
                            i += 2;
                            continue;
                        }
                        sb.Append(text[i++]);
                    }
                    i++;
                    tok = sb.ToString();
                }
            }
            else
            {
                int s = i;
                while (i < n && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}' && text[i] != '"') i++;
                tok = text[s..i];
            }
            if (key == null) key = tok;
            else
            {
                stack.Peek().Merge(key, tok);
                key = null;
            }
        }
        return root;
    }

    public static string Decode(byte[] raw)
    {
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE) return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) return Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        return Encoding.UTF8.GetString(raw);
    }
}
