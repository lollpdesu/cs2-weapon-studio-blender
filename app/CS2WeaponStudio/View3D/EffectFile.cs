using System.Numerics;
using CS2WeaponStudio.Game;
using ValveKeyValue;

namespace CS2WeaponStudio.View3D;

/// <summary>One particle of an effect. The numbers are the game's names for its fields.</summary>
public struct Grain
{
    public Vector3 At, Speed, Color, Normal, Spare;
    public float Life, Age, Radius, Roll, RollSpeed, Alpha, Alpha2, Trail, Yaw, Pitch, Picture, Spare1, Spare2, Spare3, Force, Extra1, Extra2;
    public int Id, Sequence, Sequence2;

    public readonly float Part => Life > 0 ? Age / Life : 1;

    public readonly float Get(int field) => field switch
    {
        1 => Life, 3 => Radius, 4 => Roll, 5 => RollSpeed, 7 => Alpha, 8 => Age, 9 => Sequence, 10 => Trail, 11 => Id, 12 => Yaw, 13 => Sequence2, 16 => Alpha2,
        18 => Spare1, 20 => Pitch, 26 => Spare2, 27 => Spare3, 34 => Force, 38 => Picture, 39 => Extra1, 40 => Extra2, _ => 0,
    };

    public void Set(int field, float v)
    {
        switch (field)
        {
            case 1: Life = v; break;
            case 3: Radius = v; break;
            case 4: Roll = v; break;
            case 5: RollSpeed = v; break;
            case 7: Alpha = Math.Clamp(v, 0, 1); break;
            case 9: Sequence = (int)v; break;
            case 10: Trail = v; break;
            case 12: Yaw = v; break;
            case 13: Sequence2 = (int)v; break;
            case 16: Alpha2 = Math.Clamp(v, 0, 1); break;
            case 18: Spare1 = v; break;
            case 20: Pitch = v; break;
            case 26: Spare2 = v; break;
            case 27: Spare3 = v; break;
            case 34: Force = v; break;
            case 38: Picture = v; break;
            case 39: Extra1 = v; break;
            case 40: Extra2 = v; break;
        }
    }

    public readonly Vector3 Vector(int field) => field switch { 0 => At, 6 => Color, 17 => Spare, 21 => Normal, _ => default };
}

/// <summary>A number in an effect file: fixed, random, a curve over the age, or taken from a control point.</summary>
public sealed class Amount
{
    enum From { Fixed, Random, Age, AgePart, EffectAge, Point, Field, Index, Speed }

    static int _made;
    readonly int _id = Interlocked.Increment(ref _made);
    From _from;
    float _value, _min, _max, _bias, _times = 1, _in0, _in1 = 1, _out0, _out1 = 1;
    bool _flip, _biased, _power, _direct = true, _remap;
    int _point, _part, _field = 3;
    Vector3[] _curve = [];

    public static readonly Amount Zero = new(), One = Of(1);
    public static Amount Of(float v) => new() { _value = v };
    public bool Always => _from == From.Fixed;
    public float Value => _value;

    public static Amount Read(KVObject? o, string key, float dflt)
    {
        var v = o.Get(key);
        if (v == null) return Of(dflt);
        if (!v.IsCollection || v.IsArray) return Of((float)Kv.AsNum(v, dflt));
        var a = new Amount { _value = (float)v.Num("m_flLiteralValue", dflt) };
        switch (v.Str("m_nType"))
        {
            case "PF_TYPE_RANDOM_UNIFORM" or "PF_TYPE_RANDOM_BIASED":
                a._from = From.Random;
                (a._min, a._max, a._flip) = ((float)v.Num("m_flRandomMin"), (float)v.Num("m_flRandomMax"), v.Bool("m_bHasRandomSignFlip"));
                a._biased = v.Str("m_nType").EndsWith("BIASED");
                a._bias = (float)v.Num("m_flBiasParameter");
                a._power = v.Str("m_nBiasType").EndsWith("EXPONENTIAL");
                break;
            case "PF_TYPE_PARTICLE_AGE": a._from = From.Age; break;
            case "PF_TYPE_PARTICLE_AGE_NORMALIZED": a._from = From.AgePart; break;
            case "PF_TYPE_COLLECTION_AGE": a._from = From.EffectAge; break;
            case "PF_TYPE_CONTROL_POINT_COMPONENT": (a._from, a._point, a._part) = (From.Point, (int)v.Num("m_nControlPoint"), (int)v.Num("m_nVectorComponent")); break;
            case "PF_TYPE_PARTICLE_FLOAT": (a._from, a._field) = (From.Field, (int)v.Num("m_nScalarAttribute", 3)); break;
            case "PF_TYPE_PARTICLE_NUMBER": a._from = From.Index; break;
            case "PF_TYPE_PARTICLE_SPEED": a._from = From.Speed; break;
            default: return a;
        }
        switch (v.Str("m_nMapType"))
        {
            case "PF_MAP_TYPE_MULT": a._times = (float)v.Num("m_flMultFactor", 1); break;
            case "PF_MAP_TYPE_CURVE":
                a._curve = v.Get("m_Curve").List("m_spline").Select(p => new Vector3((float)p.Num("x"), (float)p.Num("y"), (float)p.Num("m_flSlopeOutgoing"))).ToArray();
                break;
            case "PF_MAP_TYPE_REMAP" or "PF_MAP_TYPE_REMAP_BIASED":
                a._direct = false;
                a._remap = v.Str("m_nMapType").EndsWith("BIASED");
                (a._in0, a._in1, a._out0, a._out1) = ((float)v.Num("m_flInput0"), (float)v.Num("m_flInput1", 1), (float)v.Num("m_flOutput0"), (float)v.Num("m_flOutput1", 1));
                if (a._remap) (a._bias, a._power) = ((float)v.Num("m_flBiasParameter"), v.Str("m_nBiasType").EndsWith("EXPONENTIAL"));
                break;
        }
        return a;
    }

    static float Curve(Vector3[] p, float x)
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

    static float Biased(float x, float by, bool power)
    {
        x = Math.Clamp(x, 0, 1);
        if (power)
        {
            float e = by >= 0 ? 1 - Math.Min(by, 1) : 20 - Math.Clamp(by + 1, 0, 1) * 19;
            return e <= 0 ? 1 : MathF.Pow(x, Math.Min(e, 20));
        }
        float b = Math.Clamp((by + 1) * 0.5f, 0, 1);
        return b <= 0 ? 0 : b >= 1 ? 1 : x / ((1 - x) * (1 / b - 2) + 1);
    }

    /// <summary>The same number for the same particle every time, another for the next one.</summary>
    static float Chance(int seed, int id, int grain)
    {
        uint h = (uint)(seed * 73856093 ^ id * 19349663 ^ grain * 83492791);
        h = (h ^ h >> 16) * 0x7feb352d;
        h = (h ^ h >> 15) * 0x846ca68b;
        h ^= h >> 16;
        return (h & 0xffffff) / 16777216f;
    }

    public float At(EffectRun s, in Grain g)
    {
        float x;
        switch (_from)
        {
            case From.Fixed: return _value;
            case From.Random:
                x = Chance(s.Seed, _id, g.Id);
                if (_biased) x = Biased(x, _bias, _power);
                x = _min + (_max - _min) * x;
                if (_flip && Chance(s.Seed, _id + 7919, g.Id) < 0.5f) x = -x;
                break;
            case From.Age: x = g.Age; break;
            case From.AgePart: x = g.Part; break;
            case From.EffectAge: x = s.Age; break;
            case From.Point: { var p = s.Points[Math.Clamp(_point, 0, s.Points.Length - 1)]; x = _part == 0 ? p.X : _part == 1 ? p.Y : p.Z; break; }
            case From.Field: x = g.Get(_field); break;
            case From.Index: x = g.Id; break;
            default: x = g.Speed.Length(); break;
        }
        if (_curve.Length > 0) return Curve(_curve, x);
        if (_direct) return x * _times;
        float k = _in1 == _in0 ? x >= _in1 ? 1 : 0 : Math.Clamp((x - _in0) / (_in1 - _in0), 0, 1);
        if (_remap) k = Biased(k, _bias, _power);
        return _out0 + (_out1 - _out0) * k;
    }
}

/// <summary>A vector in an effect file.</summary>
public sealed class Triple
{
    enum From { Fixed, Parts, Between, Field, Random }

    From _from;
    Vector3 _a, _b;
    Amount[] _parts = [];
    float _in0, _in1 = 1;
    int _field = 6;

    public static Triple Of(Vector3 v) => new() { _a = v };
    static Vector3 V(float[] f, Vector3 d) => f.Length >= 3 ? new(f[0], f[1], f[2]) : d;

    public static Triple Read(KVObject? o, string key, Vector3 dflt)
    {
        var v = o.Get(key);
        if (v == null) return Of(dflt);
        if (v.IsArray) return Of(V(Kv.Floats(v), dflt));
        if (!v.IsCollection) return Of(dflt);
        switch (v.Str("m_nType"))
        {
            case "PVEC_TYPE_LITERAL_COLOR": return Of(Effects.Linear(V(v.Floats("m_LiteralColor"), new(255)) / 255));
            case "PVEC_TYPE_FLOAT_COMPONENTS": return new() { _from = From.Parts, _parts = [Amount.Read(v, "m_FloatComponentX", 0), Amount.Read(v, "m_FloatComponentY", 0), Amount.Read(v, "m_FloatComponentZ", 0)] };
            case "PVEC_TYPE_FLOAT_INTERP_CLAMPED":
                return new()
                {
                    _from = From.Between, _parts = [Amount.Read(v, "m_FloatInterp", 0)], _in0 = (float)v.Num("m_flInterpInput0"), _in1 = (float)v.Num("m_flInterpInput1", 1),
                    _a = V(v.Floats("m_vInterpOutput0"), default), _b = V(v.Floats("m_vInterpOutput1"), Vector3.One),
                };
            case "PVEC_TYPE_PARTICLE_VECTOR": return new() { _from = From.Field, _field = (int)v.Num("m_nVectorAttribute", 6), _a = V(v.Floats("m_vVectorAttributeScale"), Vector3.One) };
            case "PVEC_TYPE_RANDOM_UNIFORM": return new() { _from = From.Random, _a = V(v.Floats("m_vRandomMin"), default), _b = V(v.Floats("m_vRandomMax"), default) };
            default: return Of(V(v.Floats("m_vLiteralValue"), dflt));
        }
    }

    public Vector3 At(EffectRun s, in Grain g)
    {
        switch (_from)
        {
            case From.Parts: return new(_parts[0].At(s, g), _parts[1].At(s, g), _parts[2].At(s, g));
            case From.Between: return Vector3.Lerp(_a, _b, _in1 == _in0 ? 0 : Math.Clamp((_parts[0].At(s, g) - _in0) / (_in1 - _in0), 0, 1));
            case From.Field: return g.Vector(_field) * _a;
            case From.Random: return s.Between(_a, _b);
            default: return _a;
        }
    }
}

public enum EffectBlend { Alpha, Add, BlendAdd, HalfBlendAdd, Lighten }
public enum EffectShape { Sprites, Trails, Ropes }

/// <summary>One of the pictures on a card, laid over the ones before it.</summary>
public sealed class EffectLayer
{
    public string Texture = "", Key = "";      // the file, and its name among the textures on the card
    public Vector4[][] Frames = [[new(0, 0, 1, 1)]];
    public Amount Blend = Amount.One, ScaleU = Amount.One, ScaleV = Amount.One, OffsetU = Amount.Zero, OffsetV = Amount.Zero;
    public int Mix, Mode;               // which channels it gives, how it goes onto the ones before
    public bool Clamp, Sheet;           // Sheet: the texture holds several pictures

    /// <summary>Where a corner of the card (0 to 1) lies in the picture. Without a sheet the scale works from the middle.</summary>
    public Vector2 Place(EffectRun s, in Grain g, float x, float y)
    {
        float u = ScaleU.At(s, g), v = ScaleV.At(s, g), a = OffsetU.At(s, g), b = OffsetV.At(s, g);
        if (Sheet) return new(x / u + a, y / v + b);
        (a, b) = (a + 0.5f, b + 0.5f);
        return new((x - 0.5f) / u + a - MathF.Floor(a), (y - 0.5f) / v + b - MathF.Floor(b));
    }
}

/// <summary>How the particles of a system are drawn: cards, streaks along their way, or a band through all of them.</summary>
public sealed class EffectDraw
{
    public EffectShape Shape;
    public EffectBlend Blend;
    public bool Glow;                   // only for the bloom
    public bool Flat;                   // turned along the particle's own direction instead of to the camera
    public List<EffectLayer> Layers = new();
    public Vector4[] Ramp = [];         // linear colour and place: replaces the picture's colours by its brightness
    public Amount Over = Amount.One, Self = Amount.Zero, Lit = Amount.One, Own = Amount.Zero, Radius = Amount.One, Alpha = Amount.One;
    public Amount HeadWide = Amount.One, TailWide = Amount.One, HeadAlpha = Amount.One, TailAlpha = Amount.One;
    public Triple Color = Triple.Of(Vector3.One), HeadColor = Triple.Of(Vector3.One), TailColor = Triple.Of(Vector3.One);
    public float Rate = 0.1f;
    public int Timing;                  // 0: pictures by the clock, 1: over the particle's life, 2: by its own number
    public float MinLength, MaxLength = 2000, LengthScale = 1, LengthFade, Ratio = 1, MinSize, MaxSize = 5000;
    public float FadeFrom = 1, FadeTo = 2;          // looking along it: how it goes away (the cosine)
    public Amount WorldSize = Amount.Of(10), Scroll = Amount.Zero, Offset = Amount.Zero;
}

public delegate void EffectStep(EffectRun s, float h);
public delegate void EffectStart(EffectRun s, ref Grain g);

/// <summary>An effect of the game (.vpcf) as far as firing a weapon uses it: what makes its particles, what gives them their start,
/// what moves them and how they are drawn.</summary>
public sealed class EffectFile
{
    public string Path = "";
    public bool? Own;                   // drawn as part of the hands and the weapon; not said: as its parent
    public int Most = 1000, Group, AtStart;
    public Grain Fresh = new() { Life = 1, Radius = 5, Alpha = 1, Alpha2 = 1, Trail = 0.1f, Normal = Vector3.UnitX, Spare2 = 1, Force = 1, Color = Vector3.One };
    public List<EffectStep> Before = new(), Emit = new(), Move = new();
    public List<EffectStart> Start = new();
    public List<EffectDraw> Draws = new();
    public List<(EffectFile File, float Delay)> Children = new();
    public List<(int Group, Amount Count)> Choices = new();
    public Dictionary<string, List<(int Point, string At, Vector3 Offset)>> Setups = new();
    public List<(string Path, Amount Scale)> Models = new();
    public Amount? StopAfter;
    /// <summary>Building blocks the program doesn't know, for the tests.</summary>
    public List<string> Unknown = new();

    static Vector3 V(KVObject o, string key, Vector3 d = default) => o.Floats(key) is { Length: >= 3 } f ? new(f[0], f[1], f[2]) : d;
    static float F(KVObject o, string key, float d = 0) => (float)(o.Get(key) is { IsCollection: true, IsArray: false } c ? c.Num("m_flLiteralValue", d) : o.Num(key, d));
    static float Part(float x, float a, float b) => a == b ? x >= b ? 1 : 0 : Math.Clamp((x - a) / (b - a), 0, 1);
    static float Smooth(float x) => x * x * (3 - 2 * x);
    static float Bend(float x, float b) => b <= 0 ? 0 : b >= 1 ? 1 : x / ((1 - x) * (1 / b - 2) + 1);

    /// <summary>Reads an effect with everything it starts. picture: gives a texture its key in the scene.</summary>
    public static EffectFile? Read(GameFiles game, string path, Dictionary<string, EffectFile?> known, int depth = 0)
    {
        path = Kv.Path(path);
        if (known.TryGetValue(path, out var f)) return f;
        if (depth > 6 || Kv.Data(game, path) is not { } d) return known[path] = null;
        known[path] = f = new EffectFile { Path = path };
        f.Own = d.Str("m_nViewModelEffect") switch { "INHERITABLE_BOOL_TRUE" => true, "INHERITABLE_BOOL_FALSE" => false, _ => null };
        f.Most = (int)d.Num("m_nMaxParticles", 1000);
        f.Group = (int)d.Num("m_nGroupID");
        f.AtStart = (int)d.Num("m_nInitialParticles");
        f.Fresh.Radius = F(d, "m_flConstantRadius", 5);
        f.Fresh.Life = F(d, "m_flConstantLifespan", 1);
        var c = d.Floats("m_ConstantColor");
        if (c.Length >= 3) f.Fresh.Color = Effects.Linear(new Vector3(c[0], c[1], c[2]) / 255);
        if (c.Length >= 4 && c[3] > 0) f.Fresh.Alpha = c[3] / 255;
        foreach (var o in d.List("m_controlPointConfigurations"))
            f.Setups[o.Str("m_name")] = o.List("m_drivers").Select(q => ((int)q.Num("m_iControlPoint"), q.Str("m_iAttachType").Contains("POINT") ? q.Str("m_attachmentName") : "", V(q, "m_vecOffset"))).ToList();
        foreach (var o in d.List("m_PreEmissionOperators")) f.AddMove(o, f.Before);
        foreach (var o in d.List("m_Emitters")) f.AddEmit(o);
        foreach (var o in d.List("m_Initializers")) f.AddStart(o);
        // forces first, then what moves the particles by them
        foreach (var o in d.List("m_ForceGenerators")) f.AddMove(o, f.Move);
        foreach (var o in d.List("m_Operators")) f.AddMove(o, f.Move);
        foreach (var o in d.List("m_Constraints")) f.AddMove(o, f.Move);
        foreach (var o in d.List("m_Renderers")) f.AddDraw(game, o);
        foreach (var o in d.List("m_Children"))
            if (!o.Bool("m_bDisableChild") && !o.Bool("m_bEndCap") && Read(game, o.Str("m_ChildRef"), known, depth + 1) is { } child) f.Children.Add((child, F(o, "m_flDelay")));
        return f;
    }

    /// <summary>This effect and all it starts.</summary>
    public IEnumerable<EffectFile> All()
    {
        yield return this;
        foreach (var (c, _) in Children) foreach (var x in c.All()) yield return x;
    }

    void AddEmit(KVObject o)
    {
        switch (o.Str("_class"))
        {
            case "C_OP_InstantaneousEmitter":
            {
                Amount count = Amount.Read(o, "m_nParticlesToEmit", 100), at = Amount.Read(o, "m_flStartTime", 0);
                Emit.Add((s, h) =>
                {
                    float t = at.At(s, default);
                    if (s.Age - h < t - 1e-6f && s.Age >= t - 1e-6f || s.Fresh && t <= s.Age) s.Add((int)MathF.Round(count.At(s, default)));
                });
                break;
            }
            case "C_OP_ContinuousEmitter":
            {
                Amount rate = Amount.Read(o, "m_flEmitRate", 100), lasts = Amount.Read(o, "m_flEmissionDuration", 0), from = Amount.Read(o, "m_flStartTime", 0), strength = Amount.Read(o, "m_flOpStrength", 1);
                Emit.Add((s, h) =>
                {
                    float a = from.At(s, default), l = lasts.At(s, default);
                    if (s.Age < a || l > 0 && s.Age > a + l) return;
                    s.Due += rate.At(s, default) * strength.At(s, default) * h;
                    int n = (int)s.Due;
                    s.Due -= n;
                    s.Add(n);
                });
                break;
            }
            case "C_OP_NoiseEmitter": Emit.Add((s, h) => { s.Due += 20 * h; int n = (int)s.Due; s.Due -= n; s.Add(n); }); break;
            case var x: Unknown.Add(x); break;
        }
    }

    static float Put(string how, float v, float now, float first) => how switch
    {
        "PARTICLE_SET_SCALE_INITIAL_VALUE" => first * v, "PARTICLE_SET_ADD_TO_INITIAL_VALUE" => first + v,
        "PARTICLE_SET_SCALE_CURRENT_VALUE" => now * v, "PARTICLE_SET_ADD_TO_CURRENT_VALUE" => now + v, _ => v,
    };

    static Vector3 Put(string how, Vector3 v, Vector3 now) => how.Contains("SCALE") ? now * v : how.Contains("ADD") ? now + v : v;

    void AddStart(KVObject o)
    {
        var how = o.Str("m_nSetMethod");
        switch (o.Str("_class"))
        {
            case "C_INIT_InitFloat":
            case "C_INIT_InitFloatCollection":
            {
                Amount v = Amount.Read(o, "m_InputValue", 0), strength = Amount.Read(o, "m_flOpStrength", 1);
                int field = (int)o.Num("m_nOutputField", 3);
                bool one = o.Str("_class").EndsWith("Collection");
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    float now = g.Get(field), k = strength.At(s, g), x = Put(how, v.At(s, one ? default : g), now, now);
                    g.Set(field, k >= 1 ? x : now + (x - now) * k);
                });
                break;
            }
            case "C_INIT_InitVec":
            {
                var v = Triple.Read(o, "m_InputValue", default);
                int field = (int)o.Num("m_nOutputField", 6);
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    var x = v.At(s, g);
                    if (field == 2) g.Speed = default;                  // where it was before: it stands still
                    else if (field == 6) g.Color = Put(how, x, g.Color);
                    else if (field == 17) g.Spare = Put(how, x, g.Spare);
                    else if (field == 21) g.Normal = Put(how, x, g.Normal);
                    else if (field == 0) g.At = Put(how, x, g.At);
                });
                break;
            }
            case "C_INIT_RandomColor":
            {
                Vector3 a = V(o, "m_ColorMin", new(255)) / 255, b = V(o, "m_ColorMax", new(255)) / 255;
                Start.Add((EffectRun s, ref Grain g) => g.Color = Effects.Linear(Vector3.Lerp(a, b, s.Next())));
                break;
            }
            case "C_INIT_RandomSequence":
            case "C_INIT_RandomSecondSequence":
            {
                int a = (int)o.Num("m_nSequenceMin"), b = (int)o.Num("m_nSequenceMax");
                bool second = o.Str("_class").Contains("Second"), each = o.Bool("m_bShuffle");
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    int n = each ? a + (g.Id + s.Seed) % (b - a + 1) : a + s.Pick(b - a + 1);
                    if (second) g.Sequence2 = n; else g.Sequence = n;
                });
                break;
            }
            case "C_INIT_CreateWithinSphereTransform":
            {
                Amount r0 = Amount.Read(o, "m_fRadiusMin", 0), r1 = Amount.Read(o, "m_fRadiusMax", 0), s0 = Amount.Read(o, "m_fSpeedMin", 0), s1 = Amount.Read(o, "m_fSpeedMax", 0);
                Triple bias = Triple.Read(o, "m_vecDistanceBias", Vector3.One), v0 = Triple.Read(o, "m_LocalCoordinateSystemSpeedMin", default), v1 = Triple.Read(o, "m_LocalCoordinateSystemSpeedMax", default);
                var abs = V(o, "m_vecDistanceBiasAbs");
                bool local = o.Bool("m_bLocalCoords");
                int cp = (int)o.Get("m_TransformInput").Num("m_nControlPoint");
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    var dir = s.Direction();
                    float a = r0.At(s, g), b = r1.At(s, g);
                    var p = dir * bias.At(s, g);
                    p = new(abs.X != 0 ? MathF.Abs(p.X) : p.X, abs.Y != 0 ? MathF.Abs(p.Y) : p.Y, abs.Z != 0 ? MathF.Abs(p.Z) : p.Z);
                    if (p.LengthSquared() > 1e-9f) p = Vector3.Normalize(p);
                    p *= a + (b - a) * MathF.Cbrt(s.Next());
                    var turn = s.Turn(cp);
                    g.At = s.Points[cp] + (local ? Vector3.Transform(p, turn) : p);
                    g.Speed = Vector3.Transform(s.Between(v0.At(s, g), v1.At(s, g)), turn) + dir * s.Between(s0.At(s, g), s1.At(s, g));
                });
                break;
            }
            case "C_INIT_CreateWithinBox":
            {
                Vector3 a = V(o, "m_vecMin"), b = V(o, "m_vecMax");
                Start.Add((EffectRun s, ref Grain g) => g.At = s.Points[0] + s.Between(a, b));
                break;
            }
            case "C_INIT_RingWave":
            {
                Amount round = Amount.Read(o, "m_flParticlesPerOrbit", -1), r = Amount.Read(o, "m_flInitialRadius", 0), s0 = Amount.Read(o, "m_flInitialSpeedMin", 0), s1 = Amount.Read(o, "m_flInitialSpeedMax", 0);
                Amount pitch = Amount.Read(o, "m_flPitch", 0), yaw = Amount.Read(o, "m_flYaw", 0), roll = Amount.Read(o, "m_flRoll", 0);
                bool even = o.Bool("m_bEvenDistribution");
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    float n = round.At(s, default), a = even ? (g.Id + 1) * MathF.Tau / Math.Max(1, n < 0 ? s.Count + 1 : n) : s.Next() * MathF.Tau;
                    var way = Vector3.TransformNormal(new(MathF.Cos(a), MathF.Sin(a), 0), Effects.Euler(pitch.At(s, g), yaw.At(s, g), roll.At(s, g)));
                    way = Vector3.Transform(way, s.Turn(0));
                    g.At = s.Points[0] + way * r.At(s, g);
                    g.Speed = way * s.Between(s0.At(s, g), s1.At(s, g));
                });
                break;
            }
            case "C_INIT_PositionOffset":
            {
                Triple a = Triple.Read(o, "m_OffsetMin", default), b = Triple.Read(o, "m_OffsetMax", default);
                bool local = o.Bool("m_bLocalCoords");
                Start.Add((EffectRun s, ref Grain g) => { var p = s.Between(a.At(s, g), b.At(s, g)); g.At += local ? Vector3.Transform(p, s.Turn(0)) : p; });
                break;
            }
            case "C_INIT_VelocityRandom":
            {
                Triple a = Triple.Read(o, "m_LocalCoordinateSystemSpeedMin", default), b = Triple.Read(o, "m_LocalCoordinateSystemSpeedMax", default);
                Amount s0 = Amount.Read(o, "m_fSpeedMin", 0), s1 = Amount.Read(o, "m_fSpeedMax", 0);
                Start.Add((EffectRun s, ref Grain g) => g.Speed += Vector3.Transform(s.Between(a.At(s, g), b.At(s, g)), s.Turn(0)) + s.Direction() * s.Between(s0.At(s, g), s1.At(s, g)));
                break;
            }
            case "C_INIT_InitialVelocityNoise":
            {
                Triple a = Triple.Read(o, "m_vecOutputMin", default), b = Triple.Read(o, "m_vecOutputMax", Vector3.One);
                Start.Add((EffectRun s, ref Grain g) => g.Speed += Vector3.Transform((s.Between(a.At(s, g), b.At(s, g)) + s.Between(a.At(s, g), b.At(s, g))) * 0.5f, s.Turn(0)));
                break;
            }
            case "C_INIT_VelocityFromNormal":
            {
                float a = F(o, "m_fSpeedMin"), b = F(o, "m_fSpeedMax");
                Start.Add((EffectRun s, ref Grain g) => g.Speed += g.Normal * s.Between(a, b));
                break;
            }
            case "C_INIT_RemapInitialDirectionToTransformToVector":
                Start.Add((EffectRun s, ref Grain g) => { var d = g.At - s.Points[0]; g.Normal = d.LengthSquared() > 1e-9f ? Vector3.Normalize(d) : Vector3.UnitX; });
                break;
            case "C_INIT_GlobalScale":
            {
                float k = F(o, "m_flScale", 1);
                int by = (int)o.Num("m_nScaleControlPointNumber", -1), cp = (int)o.Num("m_nControlPointNumber");
                bool r = o.Bool("m_bScaleRadius", true), p = o.Bool("m_bScalePosition", true), v = o.Bool("m_bScaleVelocity", true);
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    float x = k * (by >= 0 && s.Points[by].X is var q && q != 0 ? q : 1);
                    if (r) g.Radius *= x;
                    if (p) g.At = s.Points[cp] + (g.At - s.Points[cp]) * x;
                    if (v) g.Speed *= x;
                });
                break;
            }
            case "C_INIT_RemapScalarToVector":
            {
                int from = (int)o.Num("m_nFieldInput", 8), to = (int)o.Num("m_nFieldOutput", 0);
                float a = F(o, "m_flInputMin"), b = F(o, "m_flInputMax", 1);
                Vector3 x = V(o, "m_vecOutputMin"), y = V(o, "m_vecOutputMax", Vector3.One);
                bool local = o.Bool("m_bLocalCoords", true);
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    var v = Vector3.Lerp(x, y, Part(g.Get(from), a, b));
                    if (to == 0) (g.At, g.Speed) = (s.Points[0] + (local ? Vector3.Transform(v, s.Turn(0)) : v), default);
                    else if (to == 17) g.Spare = v;
                    else if (to == 21) g.Normal = v;
                    else if (to == 6) g.Color = v;
                });
                break;
            }
            case "C_INIT_CreationNoise":
            {
                int field = (int)o.Num("m_nFieldOutput", 3);
                float a = F(o, "m_flOutputMin"), b = F(o, "m_flOutputMax", 1);
                Start.Add((EffectRun s, ref Grain g) => g.Set(field, s.Between(a, b) * 0.5f + s.Between(a, b) * 0.5f));
                break;
            }
            case "C_INIT_AgeNoise":
            {
                float a = F(o, "m_flAgeMin"), b = F(o, "m_flAgeMax");
                Start.Add((EffectRun s, ref Grain g) => g.Age += s.Between(a, b) * g.Life);
                break;
            }
            case "C_INIT_PositionWarp":
            case "C_INIT_PositionWarpScalar":
            {
                Vector3 a = V(o, "m_vecWarpMin", Vector3.One), b = V(o, "m_vecWarpMax", Vector3.One);
                Start.Add((EffectRun s, ref Grain g) => g.At = s.Points[0] + (g.At - s.Points[0]) * s.Between(a, b));
                break;
            }
            case "C_INIT_NormalAlignToCP":
            {
                var axis = o.Str("m_nControlPointAxis") switch
                {
                    "PARTICLE_CP_AXIS_Y" => Vector3.UnitY, "PARTICLE_CP_AXIS_Z" => Vector3.UnitZ, "PARTICLE_CP_AXIS_NEGATIVE_X" => -Vector3.UnitX,
                    "PARTICLE_CP_AXIS_NEGATIVE_Y" => -Vector3.UnitY, "PARTICLE_CP_AXIS_NEGATIVE_Z" => -Vector3.UnitZ, _ => Vector3.UnitX,
                };
                Start.Add((EffectRun s, ref Grain g) => g.Normal = Vector3.Transform(axis, s.Turn(0)));
                break;
            }
            case "C_INIT_MoveBetweenPoints":
            {
                Amount a = Amount.Read(o, "m_flSpeedMin", 1), b = Amount.Read(o, "m_flSpeedMax", 1);
                int to = (int)o.Num("m_nEndControlPointNumber", 1);
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    var way = s.Points[to] - g.At;
                    float far = Math.Max(way.Length(), 1e-3f), speed = Math.Max(1, s.Between(a.At(s, g), b.At(s, g)));
                    g.Speed = way / far * speed;
                    g.Life = far / speed;
                });
                break;
            }
            case "C_INIT_DistanceToCPInit":
            {
                Amount a = Amount.Read(o, "m_flInputMin", 0), b = Amount.Read(o, "m_flInputMax", 128), x = Amount.Read(o, "m_flOutputMin", 0), y = Amount.Read(o, "m_flOutputMax", 1);
                int cp = (int)o.Num("m_nStartCP"), field = (int)o.Num("m_nFieldOutput", 3);
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    float k = Part(Vector3.Distance(g.At, s.Points[cp]), a.At(s, g), b.At(s, g)), now = g.Get(field);
                    g.Set(field, Put(how, x.At(s, g) + (y.At(s, g) - x.At(s, g)) * k, now, now));
                });
                break;
            }
            case "C_INIT_CreateSequentialPathV2":
            {
                var n = Amount.Read(o, "m_flNumToAssign", 100);
                var far = Amount.Read(o, "m_fMaxDistance", 0);
                int to = (int)o.Get("m_PathParams").Num("m_nEndControlPointNumber");
                Start.Add((EffectRun s, ref Grain g) =>
                {
                    float count = n.At(s, default), t = count > 1 ? Math.Min(1, g.Id / (count - 1)) : 0;
                    g.At = Vector3.Lerp(s.Points[0], s.Points[to], t) + s.Direction() * (far.At(s, g) * s.Next());
                    g.Speed = default;
                });
                break;
            }
            case "C_INIT_CreateFromParentParticles":
            {
                float keep = F(o, "m_flVelocityScale");
                Start.Add((EffectRun s, ref Grain g) => { if (s.Parent is { Count: > 0 } p) (g.At, g.Speed) = (p.Grains[g.Id % p.Count].At, p.Grains[g.Id % p.Count].Speed * keep); });
                break;
            }
            // the weapon stands as good as still, and there is no ground
            case "C_INIT_InheritVelocity" or "C_INIT_PositionPlaceOnGround": break;
            case var x: Unknown.Add(x); break;
        }
    }

    void AddMove(KVObject o, List<EffectStep> into)
    {
        float in0 = F(o, "m_flOpStartFadeInTime"), in1 = F(o, "m_flOpEndFadeInTime"), out0 = F(o, "m_flOpStartFadeOutTime"), out1 = F(o, "m_flOpEndFadeOutTime");
        var strength = Amount.Read(o, "m_flOpStrength", 1);
        bool always = strength.Always && strength.Value >= 1 && in1 <= 0 && in0 <= 0 && out1 <= 0 && out0 <= 0;
        // how strongly it works at a moment
        float K(EffectRun s, in Grain g) => always ? 1 : strength.At(s, g) * (in1 > 0 || in0 > 0 ? Part(s.Age, in0, in1) : 1) * (out1 > 0 || out0 > 0 ? 1 - Part(s.Age, out0, out1) : 1);
        var how = o.Str("m_nSetMethod");
        switch (o.Str("_class"))
        {
            case "C_OP_BasicMovement":
            {
                var pull = V(o, "m_Gravity");
                float drag = F(o, "m_fDrag");
                into.Add((s, h) =>
                {
                    float keep = MathF.Pow(1 - Math.Clamp(drag, 0, 1), 30 * h);
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        g.Speed = (g.Speed + (pull + s.Push[i]) * h) * keep;
                        s.Push[i] = default;
                        g.At += g.Speed * h;
                    }
                });
                break;
            }
            case "C_OP_Decay": into.Add((s, h) => { for (int i = 0; i < s.Count; i++) if (s.Grains[i].Age >= s.Grains[i].Life && K(s, s.Grains[i]) > 0) s.Grains[i].Life = -1; }); break;
            case "C_OP_FadeOut":
            {
                float a = F(o, "m_flFadeOutTimeMin", 0.25f), b = F(o, "m_flFadeOutTimeMax", 0.25f);
                bool part = o.Bool("m_bProportional", true), soft = o.Bool("m_bEaseInAndOut", true);
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        float last = a + (b - a) * Effects.Chance(s.Seed + 31, g.Id), x = part ? 1 - g.Part : g.Life - g.Age, k = last > 0 ? Math.Clamp(x / last, 0, 1) : 1;
                        g.Alpha = s.First[i].Alpha * (soft ? Smooth(k) : k);
                    }
                });
                break;
            }
            case "C_OP_FadeIn":
            {
                float a = F(o, "m_flFadeInTimeMin", 0.25f), b = F(o, "m_flFadeInTimeMax", 0.25f);
                bool part = o.Bool("m_bProportional", true);
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        float first = a + (b - a) * Effects.Chance(s.Seed + 17, g.Id), x = part ? g.Part : g.Age;
                        if (x < first) g.Alpha = s.First[i].Alpha * Smooth(x / first);
                    }
                });
                break;
            }
            case "C_OP_FadeAndKillForTracers":
            {
                float i0 = F(o, "m_flStartFadeInTime"), i1 = F(o, "m_flEndFadeInTime", 0.5f), o0 = F(o, "m_flStartFadeOutTime", 0.5f), o1 = F(o, "m_flEndFadeOutTime", 1), a = F(o, "m_flStartAlpha", 1), b = F(o, "m_flEndAlpha");
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        float x = g.Part;
                        float k = x < i0 ? a : x < i1 ? a + (1 - a) * Smooth(Part(x, i0, i1)) : x < o0 ? 1 : 1 + (b - 1) * Smooth(Part(x, o0, o1));
                        g.Alpha = s.First[i].Alpha * k;
                        if (x >= 1) g.Life = -1;
                    }
                });
                break;
            }
            case "C_OP_InterpolateRadius":
            {
                float t0 = F(o, "m_flStartTime"), t1 = F(o, "m_flEndTime", 1), a = F(o, "m_flStartScale", 1), b = F(o, "m_flEndScale", 1), bend = F(o, "m_flBias", 0.5f);
                bool soft = o.Bool("m_bEaseInAndOut");
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        if (g.Part < t0 || g.Part > t1 && t1 < 1) continue;
                        float k = Part(g.Part, t0, t1);
                        g.Radius = s.First[i].Radius * (a + (b - a) * (soft ? Smooth(k) : Bend(k, bend)));
                    }
                });
                break;
            }
            case "C_OP_RampScalarLinearSimple":
            {
                float rate = F(o, "m_Rate"), a = F(o, "m_flStartTime"), b = F(o, "m_flEndTime", 1);
                int field = (int)o.Num("m_nField", 3);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { ref var g = ref s.Grains[i]; if (g.Part >= a && g.Part < b) g.Set(field, g.Get(field) + rate * h * K(s, g)); } });
                break;
            }
            case "C_OP_LerpScalar":
            {
                int field = (int)o.Num("m_nFieldOutput", 3);
                var v = Amount.Read(o, "m_flOutput", 1);
                float a = F(o, "m_flStartTime"), b = F(o, "m_flEndTime", 1);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { ref var g = ref s.Grains[i]; float x = s.First[i].Get(field); g.Set(field, x + (v.At(s, g) - x) * Part(g.Part, a, b)); } });
                break;
            }
            case "C_OP_SetFloat":
            {
                var v = Amount.Read(o, "m_InputValue", 0);
                int field = (int)o.Num("m_nOutputField", 3);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { ref var g = ref s.Grains[i]; g.Set(field, Put(how, v.At(s, g), g.Get(field), s.First[i].Get(field))); } });
                break;
            }
            case "C_OP_RemapScalar":
            {
                int from = (int)o.Num("m_nFieldInput", 8), to = (int)o.Num("m_nFieldOutput", 3);
                float a = F(o, "m_flInputMin"), b = F(o, "m_flInputMax", 1), x = F(o, "m_flOutputMin"), y = F(o, "m_flOutputMax", 1);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { ref var g = ref s.Grains[i]; g.Set(to, x + (y - x) * Part(g.Get(from), a, b)); } });
                break;
            }
            case "C_OP_ColorInterpolate":
            {
                var to = Effects.Linear(V(o, "m_ColorFade", new(255)) / 255);
                float a = F(o, "m_flFadeStartTime"), b = F(o, "m_flFadeEndTime", 1);
                bool soft = o.Bool("m_bEaseInOut", true);
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        float k = Part(g.Part, a, b);
                        if (b < a) k = Math.Clamp((g.Part - a) / (b - a), 0, 1);
                        g.Color = Vector3.Lerp(s.First[i].Color, to, soft ? Smooth(k) : k);
                    }
                });
                break;
            }
            case "C_OP_PositionLock":
            {
                float a = F(o, "m_flStartTime_min", 1), b = F(o, "m_flEndTime_min", 1), range = F(o, "m_flRange");
                bool turn = o.Bool("m_bLockRot");
                int cp = (int)o.Get("m_TransformInput").Num("m_nControlPoint");
                into.Add((s, h) =>
                {
                    Vector3 now = s.Points[cp], was = s.Were[cp];
                    var by = cp == 0 && turn ? Quaternion.Normalize(s.Rotation * Quaternion.Inverse(s.WasRotation)) : Quaternion.Identity;
                    if (now == was && by == Quaternion.Identity) return;
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        float k = (a >= 1 ? 1 : 1 - Part(g.Part, a, Math.Max(a, b))) * K(s, g);
                        if (range > 0) k *= 1 - Math.Clamp(Vector3.Distance(g.At, now) / range, 0, 1);
                        if (k <= 0) continue;
                        g.At = Vector3.Lerp(g.At, now + Vector3.Transform(g.At - was, by), k);
                        if (turn) g.Speed = Vector3.Lerp(g.Speed, Vector3.Transform(g.Speed, by), k);
                    }
                });
                break;
            }
            case "C_OP_DampenToCP":
            {
                int cp = (int)o.Num("m_nControlPointNumber");
                float range = F(o, "m_flRange", 100), scale = F(o, "m_flScale", 1);
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        float d = Vector3.Distance(g.At, s.Points[cp]);
                        if (d >= range) continue;
                        float keep = 1 - (1 - d / range) * scale * K(s, g);
                        g.Speed *= MathF.Pow(Math.Clamp(keep, 0.001f, 1), 30 * h);
                    }
                });
                break;
            }
            case "C_OP_MaxVelocity":
            {
                var most = Amount.Read(o, "m_flMaxVelocity", 0);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { ref var g = ref s.Grains[i]; float l = g.Speed.Length(), m = most.At(s, g); if (m > 0 && l > m) g.Speed *= m / l; } });
                break;
            }
            case "C_OP_CurlNoiseForce":
            {
                Triple size = Triple.Read(o, "m_vecNoiseScale", Vector3.One), often = Triple.Read(o, "m_vecNoiseFreq", Vector3.One);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) s.Push[i] += Effects.Swirl(s.Grains[i].At * 0.05f * often.At(s, s.Grains[i]), s.Age, s.Seed) * size.At(s, s.Grains[i]) * K(s, s.Grains[i]); });
                break;
            }
            case "C_OP_TurbulenceForce":
            {
                Vector3 a = V(o, "m_vecNoiseAmount0", Vector3.One), b = V(o, "m_vecNoiseAmount1", new(0.5f));
                float x = F(o, "m_flNoiseCoordScale0", 1), y = F(o, "m_flNoiseCoordScale1");
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        var p = s.Grains[i].At * 0.1f;
                        s.Push[i] += (Effects.Swirl(p * x, s.Age, s.Seed) * a + Effects.Swirl(p * y, s.Age, s.Seed + 5) * b) * K(s, s.Grains[i]);
                    }
                });
                break;
            }
            case "C_OP_PerParticleForce":
            {
                var force = Triple.Read(o, "m_vForce", default);
                var by = Amount.Read(o, "m_flForceScale", 1);
                bool local = o.Num("m_nCP", -1) == 0;
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { var f = force.At(s, s.Grains[i]) * by.At(s, s.Grains[i]) * K(s, s.Grains[i]); s.Push[i] += local ? Vector3.Transform(f, s.Turn(0)) : f; } });
                break;
            }
            case "C_OP_LocalAccelerationForce":
            {
                var force = Triple.Read(o, "m_vecAccel", default);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) s.Push[i] += Vector3.Transform(force.At(s, s.Grains[i]), s.Turn(0)) * K(s, s.Grains[i]); });
                break;
            }
            case "C_OP_RotateVector":
            {
                Vector3 a = V(o, "m_vecRotAxisMin", Vector3.UnitZ), b = V(o, "m_vecRotAxisMax", Vector3.UnitZ);
                float x = F(o, "m_flRotRateMin", 180), y = F(o, "m_flRotRateMax", 180);
                into.Add((s, h) =>
                {
                    for (int i = 0; i < s.Count; i++)
                    {
                        ref var g = ref s.Grains[i];
                        float c = Effects.Chance(s.Seed + 53, g.Id);
                        var axis = Vector3.Lerp(a, b, c);
                        if (axis.LengthSquared() < 1e-6f) axis = Vector3.UnitZ;
                        g.Normal = Vector3.Transform(g.Normal, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), (x + (y - x) * c) * MathF.PI / 180 * h));
                    }
                });
                break;
            }
            case "C_OP_SpinUpdate": into.Add((s, h) => { for (int i = 0; i < s.Count; i++) s.Grains[i].Roll += s.Grains[i].RollSpeed * h; }); break;
            case "C_OP_Spin":
            {
                float rate = F(o, "m_nSpinRateDegrees");
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) s.Grains[i].Roll += rate * h; });
                break;
            }
            case "C_OP_Cull":
            {
                float share = F(o, "m_flCullPerc", 0.5f), from = F(o, "m_flCullStart");
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) if (s.Grains[i].Part >= from && Effects.Chance(s.Seed + 71, s.Grains[i].Id) < share) s.Grains[i].Life = -1; });
                break;
            }
            case "C_OP_DistanceToTransform":
            {
                float a = F(o, "m_flInputMin"), b = F(o, "m_flInputMax", 128), x = F(o, "m_flOutputMin"), y = F(o, "m_flOutputMax", 1);
                int field = (int)o.Num("m_nFieldOutput", 3);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { ref var g = ref s.Grains[i]; g.Set(field, Put(how, x + (y - x) * Part(Vector3.Distance(g.At, s.Points[0]), a, b), g.Get(field), s.First[i].Get(field))); } });
                break;
            }
            case "C_OP_SetVec":
            {
                var v = Triple.Read(o, "m_InputValue", default);
                int field = (int)o.Num("m_nOutputField", 6);
                into.Add((s, h) => { for (int i = 0; i < s.Count; i++) { ref var g = ref s.Grains[i]; if (field == 6) g.Color = Put(how, v.At(s, g), g.Color); else if (field == 17) g.Spare = Put(how, v.At(s, g), g.Spare); } });
                break;
            }
            case "C_OP_SetSingleControlPointPosition":
            {
                var v = Triple.Read(o, "m_vecCP1Pos", default);
                int cp = (int)o.Num("m_nCP1");
                if (cp is > 0 and < EffectRun.PointCount) Before.Add((s, h) => s.Points[cp] = v.At(s, default));
                break;
            }
            case "C_OP_DistanceBetweenCPsToCP":
            {
                int a = (int)o.Num("m_nStartCP"), b = (int)o.Num("m_nEndCP", 1), to = (int)o.Num("m_nOutputCP", 2), part = (int)o.Num("m_nOutputCPField");
                float in2 = F(o, "m_flInputMin"), in3 = F(o, "m_flInputMax", 128), x = F(o, "m_flOutputMin"), y = F(o, "m_flOutputMax", 1);
                if (to is > 0 and < EffectRun.PointCount) Before.Add((s, h) =>
                {
                    float v = x + (y - x) * Part(Vector3.Distance(s.Points[a], s.Points[b]), in2, in3);
                    ref var p = ref s.Points[to];
                    if (part == 0) p.X = v; else if (part == 1) p.Y = v; else p.Z = v;
                });
                break;
            }
            case "C_OP_InheritFromParentParticlesV2":
                if (o.Num("m_nFieldOutput", 3) == 0) into.Add((s, h) => { if (s.Parent is { Count: > 0 } p) for (int i = 0; i < s.Count; i++) s.Grains[i].At = p.Grains[Math.Min(i, p.Count - 1)].At; });
                break;
            case "C_OP_ChooseRandomChildrenInGroup": Choices.Add(((int)o.Num("m_nChildGroupID", 1), Amount.Read(o, "m_flNumberOfChildren", 1))); break;
            case "C_OP_StopAfterCPDuration": StopAfter = Amount.Read(o, "m_flDuration", 1); break;
            // no wind, no ground to bounce on, and values nothing here reads
            case "C_OP_ExternalWindForce" or "C_OP_WorldTraceConstraint" or "C_OP_RemapSpeed" or "C_OP_SetControlPointOrientation" or "C_OP_PointVectorAtNextParticle": break;
            case var x: Unknown.Add(x); break;
        }
    }

    void AddDraw(GameFiles game, KVObject o)
    {
        var kind = o.Str("_class");
        if (kind == "C_OP_RenderModels")
        {
            foreach (var m in o.List("m_ModelList")) if (Kv.Path(m.Str("m_model")) is { Length: > 0 } p) { Models.Add((p, Amount.Read(o, "m_flRadiusScale", 1))); break; }
            return;
        }
        if (kind is "C_OP_RenderStandardLight" or "C_OP_RenderOmni2Light") return;
        if (kind is not ("C_OP_RenderSprites" or "C_OP_RenderTrails" or "C_OP_RenderRopes")) { Unknown.Add(kind); return; }
        var d = new EffectDraw
        {
            Shape = kind.EndsWith("Sprites") ? EffectShape.Sprites : kind.EndsWith("Trails") ? EffectShape.Trails : EffectShape.Ropes,
            Blend = o.Str("m_nOutputBlendMode")["PARTICLE_OUTPUT_BLEND_MODE_".Length.Min(o.Str("m_nOutputBlendMode").Length)..] switch
            {
                "ADD" => EffectBlend.Add, "BLEND_ADD" => EffectBlend.BlendAdd, "HALF_BLEND_ADD" => EffectBlend.HalfBlendAdd, "LIGHTEN" => EffectBlend.Lighten, _ => EffectBlend.Alpha,
            },
            Glow = o.Bool("m_bOnlyRenderInEffectsBloomPass"), Flat = o.Str("m_nOrientationType").EndsWith("PARTICLE_NORMAL"),
            Over = Amount.Read(o, "m_flOverbrightFactor", 1), Self = Amount.Read(o, "m_flAddSelfAmount", 0), Lit = Amount.Read(o, "m_flDiffuseAmount", 1), Own = Amount.Read(o, "m_flSelfIllumAmount", 0),
            Radius = Amount.Read(o, "m_flRadiusScale", 1), Alpha = Amount.Read(o, "m_flAlphaScale", 1), Color = Triple.Read(o, "m_vecColorScale", Vector3.One),
            HeadWide = Amount.Read(o, "m_flRadiusHeadTaper", 1), TailWide = Amount.Read(o, "m_flRadiusTaper", 1), HeadAlpha = Amount.Read(o, "m_flHeadAlphaScale", 1), TailAlpha = Amount.Read(o, "m_flTailAlphaScale", 1),
            HeadColor = Triple.Read(o, "m_vecHeadColorScale", Vector3.One), TailColor = Triple.Read(o, "m_vecTailColorScale", Vector3.One),
            Rate = F(o, "m_flAnimationRate", 0.1f), Timing = o.Str("m_nAnimationType") switch { "ANIMATION_TYPE_FIT_LIFETIME" => 1, "ANIMATION_TYPE_MANUAL_FRAMES" => 2, _ => 0 },
            MinLength = F(o, "m_flMinLength"), MaxLength = F(o, "m_flMaxLength", 2000), LengthScale = F(o, "m_flLengthScale", 1), LengthFade = F(o, "m_flLengthFadeInTime"), Ratio = F(o, "m_flConstrainRadiusToLengthRatio", 1),
            MinSize = F(o, "m_flMinSize"), MaxSize = F(o, "m_flMaxSize", 5000), FadeFrom = F(o, "m_flStartFadeDot", 1), FadeTo = F(o, "m_flEndFadeDot", 2),
            WorldSize = Amount.Read(o, "m_flTextureVWorldSize", 10), Scroll = Amount.Read(o, "m_flTextureVScrollRate", 0), Offset = Amount.Read(o, "m_flTextureVOffset", 0),
        };
        foreach (var t in o.List("m_vecTexturesInput"))
        {
            if (!t.Bool("m_bEnabled", true)) continue;
            var type = t.Str("m_nTextureType");
            if (type == "SPRITECARD_TEXTURE_1D_COLOR_LOOKUP")
            {
                d.Ramp = t.Get("m_Gradient").List("m_Stops").Select(q => (q.Floats("m_Color"), (float)q.Num("m_flPosition"))).Where(q => q.Item1.Length >= 3).Take(6)
                    .Select(q => new Vector4(Effects.Linear(new Vector3(q.Item1[0], q.Item1[1], q.Item1[2]) / 255), q.Item2)).ToArray();
                continue;
            }
            // pictures that push others around: too fine to see in the moment a flash lasts
            if (type is "SPRITECARD_TEXTURE_ANIMMOTIONVEC" or "SPRITECARD_TEXTURE_UVDISTORTION" || d.Layers.Count >= 3 || Kv.Path(t.Str("m_hTexture")) is not { Length: > 0 } path) continue;
            if (!game.Exists(Kv.Compiled(path))) { Unknown.Add("the picture " + path); continue; }
            var c = t.Get("m_TextureControls");
            var layer = new EffectLayer
            {
                Texture = path, Blend = Amount.Read(t, "m_flTextureBlend", 1), Clamp = c.Bool("m_bClampUVs"),
                ScaleU = Amount.Read(c, "m_flFinalTextureScaleU", 1), ScaleV = Amount.Read(c, "m_flFinalTextureScaleV", 1), OffsetU = Amount.Read(c, "m_flFinalTextureOffsetU", 0), OffsetV = Amount.Read(c, "m_flFinalTextureOffsetV", 0),
                Mix = t.Str("m_nTextureChannels")["SPRITECARD_TEXTURE_CHANNEL_MIX_".Length.Min(t.Str("m_nTextureChannels").Length)..] switch { "RGB" => 1, "A" => 2, "RGB_A" => 3, "RGBA_RGBALPHA" => 4, "A_RGBALPHA" => 5, _ => 0 },
                Mode = t.Str("m_nTextureBlendMode")["SPRITECARD_TEXTURE_BLEND_".Length.Min(t.Str("m_nTextureBlendMode").Length)..] switch { "MOD2X" => 1, "REPLACE" => 2, "ADD" => 3, "SUBTRACT" => 4, "AVERAGE" => 5, _ => 0 },
            };
            if (FireStrip.Read(game, path, p => p) is { } strip) (layer.Frames, layer.Sheet) = (strip.Frames, true);
            d.Layers.Add(layer);
        }
        if (d.Layers.Count > 0) Draws.Add(d);
    }
}

static class IntMin { public static int Min(this int a, int b) => Math.Min(a, b); }
