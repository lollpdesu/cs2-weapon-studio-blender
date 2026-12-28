using System.Numerics;
using System.Runtime.InteropServices;
using CS2WeaponStudio.Game;
using ValveResourceFormat.ResourceTypes;

namespace CS2WeaponStudio.View3D;

[StructLayout(LayoutKind.Sequential)]
public struct FireVertex
{
    public Vector3 Pos;
    public Vector2 Now, Next;           // this picture of the strip and the one after it
    public float Mix;
    public Vector4 Color;               // linear; w: how much it covers
    public const int Size = 48;
}

/// <summary>A texture with moving pictures: the frames of every sequence as (left, top, right, bottom).</summary>
public sealed record FireStrip(string Texture, Vector4[][] Frames)
{
    public static FireStrip? Read(GameFiles game, string path, Func<string, string> want)
    {
        using var r = Kv.Open(game, path);
        if (r?.DataBlock is not Texture t || t.GetSpriteSheetData() is not { } sheet) return null;
        var f = sheet.Sequences.Select(s => s.Frames.Select(q => new Vector4(q.Images[0].UncroppedMin, q.Images[0].UncroppedMax.X, q.Images[0].UncroppedMax.Y)).ToArray()).Where(s => s.Length > 0).ToArray();
        return f.Length == 0 ? null : new(want(path), f);
    }
}

/// <summary>The burning cloth of the molotov in first person: the game's effect weapon_molotov_held with its blue part
/// weapon_molotov_fp_fire_blue. Every flame lives for less than a second, starts blue, turns orange, rises and grows. Numbers and curves are the
/// effect's own; the add-on has the same ones (molotov.py). The game draws it as a part of the world: behind the hands and the bottle, and
/// through the world's wider lens (90 degrees), so it looks smaller than the bottle it burns on.</summary>
public sealed class Fire(FireStrip flames, FireStrip blue)
{
    /// <summary>Long after it was lit: the fire burns evenly.</summary>
    public const float Steady = 20;

    struct Flame
    {
        public Vector3 At, Speed;
        public Vector4 Color;           // sRGB, w: opacity
        public float Age, Life, Radius, Roll, HoldTo, HoldEnd;
        public int Sequence;
        public bool Mirrored, Blue;
    }

    readonly Flame[] _all = new Flame[72];
    readonly FireVertex[] _corners = new FireVertex[72 * 6];
    readonly Random _random = new(7355608);
    int _count;
    float _lit = -1, _due, _blueDue;
    Vector3 _tip;

    public FireStrip Flames => flames;
    public FireStrip Blue => blue;
    /// <summary>How much smaller an inch of the world is on the screen than an inch of the hands.</summary>
    public float Scale { get; set; } = 1;
    public static float ScaleFor(float viewmodelFov) => MathF.Tan(viewmodelFov * MathF.PI / 360);
    public Vector3 Tip => _tip * Scale;
    /// <summary>How brightly it burns, about 1 when steady.</summary>
    public float Glow { get; private set; }
    public int Count => _count;
    /// <summary>For the tests: how high the flames are over the cloth on average, how high the highest, and how much they cover together.</summary>
    public (float Mean, float Top, float Cover) Spread => _count == 0 ? default : (_all.Take(_count).Average(f => f.At.Z - _tip.Z), _all.Take(_count).Max(f => f.At.Z - _tip.Z), _all.Take(_count).Sum(f => f.Color.W * Shown(f)));

    float Between(float a, float b) => a + (b - a) * _random.NextSingle();
    float Sign() => _random.Next(2) == 0 ? -1 : 1;
    static float Part(float x, float a, float b) => Math.Clamp((x - a) / (b - a), 0, 1);
    static float Ease(float x) => x * x * (3 - 2 * x);
    static float Bias(float x, float b) => x / ((1 / b - 2) * (1 - x) + 1);

    /// <summary>The effect's curves: smooth from point to point with the slopes given at them.</summary>
    static float Curve(ReadOnlySpan<Vector3> p, float x)
    {
        if (x <= p[0].X) return p[0].Y;
        for (int i = 1; i < p.Length; i++)
        {
            if (x >= p[i].X) continue;
            float w = p[i].X - p[i - 1].X, t = (x - p[i - 1].X) / w, t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * p[i - 1].Y + (t3 - 2 * t2 + t) * w * p[i - 1].Z + (3 * t2 - 2 * t3) * p[i].Y + (t3 - t2) * w * p[i].Z;
        }
        return p[^1].Y;
    }

    static readonly Vector3[] Wild = [new(0.0518f, 0, 0.2633f), new(1.0951f, 0.2747f, 0.5133f), new(2, 1, 0.8015f)];
    static readonly Vector3[] Big = [new(0.5f, 0.8969f, -0.5242f), new(1.0549f, 0.606f, 0.7182f), new(1.3398f, 1.5f, 0.3268f), new(1.5f, 0.7514f, -4.6731f)];
    static readonly Vector3[] Falls = [new(0, 1, -1.9588f), new(0.4033f, 0.2101f, -1), new(1, 0, -0.352f)];
    static readonly Vector3[] Pictures = [new(0, 0, 1.9952f), new(0.243f, 0.4848f, 1.4079f), new(0.5797f, 0.8161f, 0.6806f), new(1, 1, -0.0135f)];
    static readonly Vector3[] BlueLife = [new(2, 0.5f, 0.0861f), new(3.8761f, 0.6616f, 0.1667f), new(5, 1, 0.3011f)];

    /// <summary>On by the time that passed. lit: seconds since it was lit, below 0: it doesn't burn. tip: the end of the cloth.</summary>
    public void Move(Vector3 tip, float lit, float seconds)
    {
        tip /= Scale;               // everything here is in inches of the world
        if (lit < 0) { (_count, _lit, Glow) = (0, -1, 0); return; }
        // it goes on burning into the next clip
        if (_lit is >= 0 and < 3 && lit > _lit + Math.Max(0.25f, seconds * 3)) lit = _lit + seconds;
        bool jumped = _lit < 0 || lit < _lit - 0.02f;
        if (jumped)
        {
            // it has been burning since then
            _count = 0;
            _tip = tip;
            (_due, _blueDue) = (0, 0);
            float from = Math.Max(0, lit - 1.2f);
            for (float t = from; t < lit; t += 1 / 60f) One(tip, t, 1 / 60f);
        }
        _lit = lit;
        for (float left = Math.Min(seconds, 0.1f); left > 1e-5f; left -= 1 / 60f) One(tip, lit, Math.Min(left, 1 / 60f));
        float glow = 0;
        for (int i = 0; i < _count; i++) glow += _all[i].Color.W * Shown(_all[i]);
        glow = Math.Min(glow / 7f, 1.6f);
        Glow = jumped ? glow : Glow + (glow - Glow) * (1 - MathF.Exp(-seconds * 14));
    }

    static float Shown(in Flame f)
    {
        float left = f.Life - f.Age;
        return f.Blue ? Part(f.Age, 0, 0.1f) * Part(left, 0, 0.15f * f.Life) : Part(left, 0, 0.25f);
    }

    void One(Vector3 tip, float lit, float h)
    {
        var moved = tip - _tip;
        _tip = tip;
        float keep = MathF.Pow(0.9f, 30 * h), falls = Curve(Falls, lit);
        int flamesNow = 0, bluesNow = 0;
        for (int i = 0; i < _count; i++)
        {
            ref var f = ref _all[i];
            f.Age += h;
            if (f.Age >= f.Life) { _all[i--] = _all[--_count]; continue; }
            f.Speed = (f.Speed + new Vector3(0, 0, f.Blue ? 65 : 45 - 50 * falls) * h) * keep;
            // the first half of its life a flame goes along with the cloth, then it stays behind
            f.At += f.Speed * h + moved * (1 - Part(f.Age / f.Life, f.HoldTo, f.HoldEnd));
            if (f.Blue) bluesNow++; else flamesNow++;
        }
        // the big flames only while it catches fire; the small ones with the blue foot stay
        if (lit is >= 0.4f and < 1.65f)
        {
            if (lit - h < 0.4f) _due += 4;
            _due += 100 * h;
            for (; _due >= 1; _due--) if (flamesNow < 32) { Add(false, lit); flamesNow++; }
        }
        if (lit >= 1.4f)
        {
            _blueDue += 45 * h;
            for (; _blueDue >= 1; _blueDue--) if (bluesNow < 35) { Add(true, lit); bluesNow++; }
        }
    }

    void Add(bool asBlue, float lit)
    {
        if (_count >= _all.Length) return;
        Vector3 dir;
        do dir = new(Between(-1, 1), Between(-1, 1), Between(-1, 1)); while (dir.LengthSquared() is > 1 or < 1e-3f);
        ref var f = ref _all[_count++];
        f = new Flame { Blue = asBlue, Mirrored = _random.Next(2) == 0, HoldTo = Between(0.5f, 0.6f), HoldEnd = Between(0.8f, 1) };
        float k = _random.NextSingle();
        if (asBlue)
        {
            f.Radius = Between(2, 5);
            f.Life = Curve(BlueLife, f.Radius);
            f.Roll = Between(-35, 35) * Sign();
            f.At = _tip + dir * 0.25f;
            f.Color = new(Vector3.Lerp(new(255, 143, 82), new(111, 86, 72), k) / 255, Between(0.2902f, 0.3686f));
            f.Sequence = _random.Next(blue.Frames.Length);
            return;
        }
        f.Radius = Between(1, 2) * Curve(Big, lit);
        f.Life = Between(0.25f, 0.75f);
        f.Roll = Between(-30, 30) * Sign();
        f.At = _tip + new Vector3(0, 0, Between(-1, 1));
        f.Speed = Vector3.Normalize(dir) * Between(4, 15) + new Vector3(Between(-6, 6), Between(-6, 6), Between(-24, 32)) * Curve(Wild, lit);
        f.Color = new(Vector3.Lerp(new(253, 235, 158), new(158, 115, 92), k) / 255, Between(0.2745f, 0.4706f));
        f.Sequence = _random.Next(flames.Frames.Length);
    }

    static Vector3 Linear(Vector3 c)
    {
        static float L(float x) => x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f);
        return new(L(c.X), L(c.Y), L(c.Z));
    }

    /// <summary>The flames' corners, facing the camera: first the blue part's, then the others'.</summary>
    public ReadOnlySpan<FireVertex> Corners(Vector3 right, Vector3 up, out int blues)
    {
        int n = 0;
        blues = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < _count; i++)
            {
                ref var f = ref _all[i];
                if (f.Blue != (pass == 0)) continue;
                float x = f.Age / f.Life, far = Vector3.Distance(f.At, _tip);
                float size = f.Blue ? 0.35f + 0.85f * Bias(x, 0.3f) : x < 0.5f ? 0.25f + 1.75f * (x * 2) : 2 + Bias(x * 2 - 1, 0.35f);
                float radius = f.Radius * size + 10 * Part(far, 3, 15), opacity = f.Color.W * Shown(f) * (1 - Part(far, 3, 15));
                if (opacity <= 0.002f) continue;
                var color = Linear(Vector3.Lerp(new(f.Color.X, f.Color.Y, f.Color.Z), new Vector3(63, 60, 252) / 255, Ease(Math.Clamp((x - 0.5f) / -0.15f, 0, 1))));
                var strip = (f.Blue ? blue : flames).Frames[f.Sequence];
                float at = Math.Min(1, Curve(Pictures, x) + 0.25f * Part(far, 5, 30)) * (strip.Length - 1);
                int a = (int)at, b = Math.Min(a + 1, strip.Length - 1);
                var (sin, cos) = MathF.SinCos(f.Roll * MathF.PI / 180);
                Vector3 r = (right * cos + up * sin) * (radius * Scale), u = (up * cos - right * sin) * (radius * Scale);
                FireVertex Corner(ref Flame g, float cx, float cy)
                {
                    float s = g.Mirrored ? 1 - cx : cx;
                    return new FireVertex
                    {
                        Pos = g.At * Scale + r * (cx * 2 - 1) + u * (1 - cy * 2), Mix = at - a, Color = new(color, opacity),
                        Now = new(strip[a].X + (strip[a].Z - strip[a].X) * s, strip[a].Y + (strip[a].W - strip[a].Y) * cy),
                        Next = new(strip[b].X + (strip[b].Z - strip[b].X) * s, strip[b].Y + (strip[b].W - strip[b].Y) * cy),
                    };
                }
                _corners[n++] = Corner(ref f, 0, 0);
                _corners[n++] = Corner(ref f, 0, 1);
                _corners[n++] = Corner(ref f, 1, 1);
                _corners[n++] = Corner(ref f, 0, 0);
                _corners[n++] = Corner(ref f, 1, 1);
                _corners[n++] = Corner(ref f, 1, 0);
            }
            if (pass == 0) blues = n;
        }
        return _corners.AsSpan(0, n);
    }
}
