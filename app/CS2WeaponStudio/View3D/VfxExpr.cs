using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>Runs the small programs Source 2 materials compute parameters with (the add-on's vfx_expr.py; opcodes and function
/// numbers follow ValveResourceFormat's VfxEval, MIT). Values are four floats; a matrix is four values, its rows.</summary>
public static class VfxExpr
{
    sealed class Val
    {
        public Vector4 V;
        public string? Texture;
        public static implicit operator Val(Vector4 v) => new() { V = v };
        public static implicit operator Val(float f) => new() { V = new(f) };
    }

    /// <summary>The engine's hash of a lower-cased name (MurmurHash2).</summary>
    public static uint Hash(string name)
    {
        var d = System.Text.Encoding.UTF8.GetBytes(name.ToLowerInvariant());
        const uint m = 0x5bd1e995;
        uint h = 0x31415926 ^ (uint)d.Length;
        int i = 0, n = d.Length;
        for (; n - i >= 4; i += 4)
        {
            uint k = BitConverter.ToUInt32(d, i) * m;
            k ^= k >> 24;
            h = h * m ^ k * m;
        }
        int rem = n - i;
        if (rem == 3) h ^= (uint)d[i + 2] << 16;
        if (rem >= 2) h ^= (uint)d[i + 1] << 8;
        if (rem >= 1) { h ^= d[i]; h *= m; }
        h ^= h >> 13;
        h *= m;
        return h ^ h >> 15;
    }

    static Vector4 Map(Vector4 a, Func<double, double> f) => new((float)f(a.X), (float)f(a.Y), (float)f(a.Z), (float)f(a.W));
    static Vector4 Map(Vector4 a, Vector4 b, Func<double, double, double> f) => new((float)f(a.X, b.X), (float)f(a.Y, b.Y), (float)f(a.Z, b.Z), (float)f(a.W, b.W));
    static Vector4 Map(Vector4 a, Vector4 b, Vector4 c, Func<double, double, double, double> f) =>
        new((float)f(a.X, b.X, c.X), (float)f(a.Y, b.Y, c.Y), (float)f(a.Z, b.Z, c.Z), (float)f(a.W, b.W, c.W));
    static double Lin(double x) => x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
    static double Srgb(double x) => Math.Max(x, 0) is var y && y <= 0.0031308 ? y * 12.92 : 1.055 * Math.Pow(y, 1 / 2.4) - 0.055;

    static readonly Dictionary<int, int> Counts = new()
    {
        [0] = 1, [1] = 1, [2] = 1, [3] = 1, [4] = 1, [5] = 1, [6] = 1, [7] = 3, [8] = 3, [9] = 2, [10] = 2, [11] = 2, [12] = 1, [13] = 1, [14] = 1, [15] = 1, [16] = 1,
        [17] = 1, [18] = 1, [19] = 1, [20] = 1, [21] = 2, [22] = 2, [23] = 3, [24] = 4, [25] = 3, [26] = 2, [27] = 0, [28] = 2, [29] = 2, [30] = 1, [31] = 1, [33] = 1,
        [34] = 1, [35] = 1, [36] = 1, [37] = 2, [38] = 1, [40] = 1, [50] = 1, [51] = 1, [52] = 1, [53] = 1, [56] = 5, [57] = 5,
    };

    static Vector4 Call(int id, Val[] args, Func<string, Vector3>? average)
    {
        if (id == 40) return args[0].Texture is { } t && average != null ? new Vector4(average(t), 1) : Vector4.One;
        var a = args.Select(x => x.V).ToArray();
        switch (id)
        {
            case 0: return Map(a[0], Math.Sin);
            case 1: return Map(a[0], Math.Cos);
            case 2: return Map(a[0], Math.Tan);
            case 3: return Map(a[0], x => x - Math.Floor(x));
            case 4: return Map(a[0], Math.Floor);
            case 5: return Map(a[0], Math.Ceiling);
            case 6: return Map(a[0], x => Math.Clamp(x, 0, 1));
            case 7: return Map(a[0], a[1], a[2], (x, lo, hi) => Math.Min(Math.Max(x, lo), hi));
            case 8: return Map(a[0], a[1], a[2], (x, y, k) => x + (y - x) * k);
            case 9: return new(Vector4.Dot(a[0], a[1]));
            case 10: return new(a[0].X * a[1].X + a[0].Y * a[1].Y + a[0].Z * a[1].Z);
            case 11: return new(a[0].X * a[1].X + a[0].Y * a[1].Y);
            case 12: return Map(a[0], x => x > 0 ? Math.Log(x) : 0);
            case 13: return Map(a[0], x => x > 0 ? Math.Log2(x) : 0);
            case 14: return Map(a[0], x => x > 0 ? Math.Log10(x) : 0);
            case 15: return Map(a[0], Math.Exp);
            case 16: return Map(a[0], x => Math.Pow(2, x));
            case 17: return Map(a[0], x => Math.Sqrt(Math.Max(x, 0)));
            case 18: return Map(a[0], x => x > 0 ? 1 / Math.Sqrt(x) : 0);
            case 19: return Map(a[0], x => Math.Sign(x));
            case 20: return Map(a[0], Math.Abs);
            case 21: return Map(a[0], a[1], (x, y) => x >= 0 || y == Math.Floor(y) ? Math.Pow(Math.Abs(x), y) : 0);
            case 22: return Map(a[0], a[1], (e, x) => x >= e ? 1 : 0);
            case 23: return Map(a[0], a[1], a[2], (e0, e1, x) => { var k = e1 != e0 ? Math.Clamp((x - e0) / (e1 - e0), 0, 1) : x >= e1 ? 1 : 0; return k * k * (3 - 2 * k); });
            case 24: return new(a[0].X, a[1].X, a[2].X, a[3].X);
            case 25: return new(a[0].X, a[1].X, a[2].X, 0);
            case 26: return new(a[0].X, a[1].X, 0, 0);
            case 27: return default;
            case 28: return Vector4.Min(a[0], a[1]);
            case 29: return Vector4.Max(a[0], a[1]);
            case 30: return Map(a[0], Srgb) with { W = a[0].W };
            case 31: return Map(a[0], Lin) with { W = a[0].W };
            case 33 or 50:
            {
                var v = new Vector3(a[0].X, a[0].Y, a[0].Z);
                var l = v.Length();
                return new Vector4(l > 0 ? v / l : default, a[0].W);
            }
            case 34: return new(new Vector3(a[0].X, a[0].Y, a[0].Z).Length());
            case 35: return a[0] * a[0];
            case 36: { var (s, c) = MathF.SinCos(a[0].X); return new(c, -s, s, c); }
            case 37: { var (s, c) = MathF.SinCos(a[1].X); return new(a[0].X * c - a[0].Y * s, a[0].X * s + a[0].Y * c, a[0].Z, a[0].W); }
            case 38: { var (s, c) = MathF.SinCos(a[0].X); return new(s, c, -s, -c); }
            case 51: return new(a[0].Y - a[0].X, a[0].X, a[0].Z, a[0].W);
            case 52: return a[0] * (MathF.PI / 180);
            case 53: return a[0] * (180 / MathF.PI);
            case 56 or 57:
            {
                var r = new Vector4();
                for (int i = 0; i < 4; i++)
                {
                    float o = a[2][i] != a[1][i] ? a[3][i] + (a[0][i] - a[1][i]) / (a[2][i] - a[1][i]) * (a[4][i] - a[3][i]) : a[3][i];
                    r[i] = id == 57 ? Math.Min(Math.Max(o, Math.Min(a[3][i], a[4][i])), Math.Max(a[3][i], a[4][i])) : o;
                }
                return r;
            }
        }
        throw new NotSupportedException("function " + id);
    }

    // ------------------------------------------------------------------ matrices

    static readonly Vector3 LumN = Vector3.Normalize(new(0.2125f, 0.7154f, 0.0721f));
    static readonly Matrix4x4 Rot = LumRotation();

    static Matrix4x4 LumRotation()
    {
        var c = new Vector3(LumN.Y, -LumN.X, 0);
        return Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(c), MathF.Atan2(c.Length(), LumN.Z));
    }

    static Matrix4x4 ColorCorrect(Vector4 csb, Vector4 o)
    {
        var r = Matrix4x4.CreateTranslation(-o.X, -o.Y, -o.Z) * Matrix4x4.CreateScale(csb.X) * Matrix4x4.CreateTranslation(o.X, o.Y, o.Z) * Matrix4x4.CreateScale(csb.Z)
                * Matrix4x4.CreateScale(LumN) * Rot * Matrix4x4.CreateScale(csb.Y, csb.Y, 1) * Matrix4x4.Transpose(Rot) * Matrix4x4.CreateScale(1 / LumN.X, 1 / LumN.Y, 1 / LumN.Z);
        return Matrix4x4.Transpose(r);
    }

    static Matrix4x4 ColorTint(Vector4 rgb, float strength)
    {
        float mx = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z)), mn = Math.Min(rgb.X, Math.Min(rgb.Y, rgb.Z)), sat = mx == 0 ? 0 : (mx - mn) / mx;
        var lr = Matrix4x4.CreateScale(LumN) * Rot;
        var gray = Vector3.Transform(new Vector3(rgb.X, rgb.Y, rgb.Z), lr);
        float desat = 1 - sat, satf = 1 - sat * sat * strength;
        var r = lr * Matrix4x4.CreateTranslation(-gray.X, -gray.Y, 0) * Matrix4x4.CreateScale(desat, desat, satf) * Matrix4x4.CreateTranslation(gray.X, gray.Y, (1 - satf) * gray.Z)
                * Matrix4x4.Transpose(Rot) * Matrix4x4.CreateScale(1 / LumN.X, 1 / LumN.Y, 1 / LumN.Z);
        return Matrix4x4.Transpose(r);
    }

    static Vector4 Row(Matrix4x4 m, int i) => i switch { 0 => new(m.M11, m.M12, m.M13, m.M14), 1 => new(m.M21, m.M22, m.M23, m.M24), 2 => new(m.M31, m.M32, m.M33, m.M34), _ => new(m.M41, m.M42, m.M43, m.M44) };
    static Matrix4x4 Rows(Vector4 a, Vector4 b, Vector4 c, Vector4 d) => new(a.X, a.Y, a.Z, a.W, b.X, b.Y, b.Z, b.W, c.X, c.Y, c.Z, c.W, d.X, d.Y, d.Z, d.W);

    /// <summary>True if an expression asks for this value.</summary>
    public static bool Uses(byte[] code, string name) => code.AsSpan().IndexOf(BitConverter.GetBytes(Hash(name))) >= 0;

    // ------------------------------------------------------------------ the machine

    /// <summary>Runs an expression. vars: values by the hash of their name (Vector4 or a texture path). Returns one value, or the
    /// four rows of a matrix.</summary>
    public static Vector4[] Run(byte[] code, Dictionary<uint, object> vars, bool matrix = false, Func<string, Vector3>? average = null)
    {
        var st = new List<Val>();
        var local = new Dictionary<int, Val>();
        Val Pop() { var v = st[^1]; st.RemoveAt(st.Count - 1); return v; }
        int i = 0;
        for (int guard = 0; guard < 10000 && i < code.Length; guard++)
        {
            int op = code[i++];
            if (op == 0) break;
            switch (op)
            {
                case 0x07: st.Add(BitConverter.ToSingle(code, i)); i += 4; break;
                case 0x19 or 0x1D:
                    st.Add(vars.TryGetValue(BitConverter.ToUInt32(code, i), out var x) ? x is string s ? new Val { Texture = s } : (Vector4)x : 0f);
                    i += 4;
                    break;
                case 0x1F: st.Add(vars.ContainsKey(BitConverter.ToUInt32(code, i)) ? 1f : 0f); i += 4; break;
                case 0x06:
                    int id = BitConverter.ToUInt16(code, i);
                    i += 2;
                    if (id is >= 41 and <= 49 or 54 or 55) { Matrix(id, st, Pop); break; }
                    if (!Counts.TryGetValue(id, out var n)) throw new NotSupportedException("function " + id);
                    var args = st.GetRange(st.Count - n, n).ToArray();
                    st.RemoveRange(st.Count - n, n);
                    st.Add(Call(id, args, average));
                    break;
                case 0x08: local[code[i++]] = Pop(); break;
                case 0x09: st.Add(local.GetValueOrDefault(code[i++]) ?? 0f); break;
                case >= 0x0D and <= 0x17:
                    var b = Pop().V;
                    var a = Pop().V;
                    st.Add(Map(a, b, op switch
                    {
                        0x0D => (p, q) => p == q ? 1 : 0, 0x0E => (p, q) => p != q ? 1 : 0, 0x0F => (p, q) => p > q ? 1 : 0, 0x10 => (p, q) => p >= q ? 1 : 0,
                        0x11 => (p, q) => p < q ? 1 : 0, 0x12 => (p, q) => p <= q ? 1 : 0, 0x13 => (p, q) => p + q, 0x14 => (p, q) => p - q, 0x15 => (p, q) => p * q,
                        0x16 => (p, q) => q != 0 ? p / q : 0, _ => (p, q) => q != 0 ? p % q : 0,
                    }));
                    break;
                case 0x18: st.Add(-Pop().V); break;
                case 0x0C: st.Add(Map(Pop().V, p => p == 0 ? 1 : 0)); break;
                case 0x1E:
                    int sw = code[i++];
                    var v = Pop().V;
                    st.Add(new Vector4(v[sw & 3], v[sw >> 2 & 3], v[sw >> 4 & 3], v[sw >> 6 & 3]));
                    break;
                case 0x02: i = BitConverter.ToUInt16(code, i); break;
                case 0x04: i = Pop().V.X != 0 ? BitConverter.ToUInt16(code, i) : BitConverter.ToUInt16(code, i + 2); break;
                default: throw new NotSupportedException("opcode " + op);
            }
        }
        if (matrix) return st.Count >= 4 ? st.GetRange(st.Count - 4, 4).Select(x => x.V).ToArray() : throw new InvalidDataException("no matrix");
        return [st.Count > 0 && st[^1].Texture == null ? st[^1].V : default];
    }

    static void Matrix(int id, List<Val> st, Func<Val> pop)
    {
        Matrix4x4 M() { var d = pop().V; var c = pop().V; var b = pop().V; var a = pop().V; return Rows(a, b, c, d); }
        Matrix4x4 r;
        switch (id)
        {
            case 41: r = Matrix4x4.Identity; break;
            case 42: { var v = pop().V; r = Matrix4x4.CreateScale(v.X, v.Y, v.Z); break; }
            case 43: { var v = pop().V; r = Matrix4x4.Transpose(Matrix4x4.CreateTranslation(v.X, v.Y, v.Z)); break; }
            case 46: { var b = M(); var a = M(); r = a * b; break; }
            case 47: r = ColorCorrect(pop().V, new(0.5f)); break;
            case 48: { var o = pop().V; r = ColorCorrect(pop().V, o); break; }
            case 49: r = ColorTint(pop().V, 1); break;
            case 54: { var s = pop().V.X; r = ColorTint(pop().V, s); break; }
            case 55:
            {
                int mode = (int)pop().V.X;
                var s = pop().V.X;
                var c = pop().V;
                float k = mode == 2 ? 2 : 1;
                r = mode == 1 ? ColorTint(c, s) : Matrix4x4.CreateScale(c.X * k, c.Y * k, c.Z * k);
                break;
            }
            default: throw new NotSupportedException("matrix function " + id);
        }
        for (int i = 0; i < 4; i++) st.Add(Row(r, i));
    }
}
