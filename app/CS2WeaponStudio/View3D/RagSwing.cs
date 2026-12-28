using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>How a moving place feels to what hangs on it: its speed, limited and a little late, so a clip that starts again or a jump on its
/// timeline can't throw things far.</summary>
public struct Felt
{
    const float Fastest = 120, Delay = 0.02f;          // inches a second; how long a change of speed takes to arrive
    Vector3 _at, _speed;

    public void Reset(Vector3 at) => (_at, _speed) = (at, default);

    /// <summary>What pushes the hanging things back while the place gets faster, inches a second each second.</summary>
    public Vector3 Push(Vector3 at, float seconds)
    {
        var speed = (at - _at) / Math.Max(seconds, 1e-3f);
        _at = at;
        speed *= Fastest / (Fastest + speed.Length());
        var felt = _speed + (speed - _speed) * (1 - MathF.Exp(-seconds / Delay));
        var push = (_speed - felt) / Math.Max(seconds, 1e-3f);
        _speed = felt;
        return push;
    }
}

/// <summary>The cloth in the molotov's neck. The game moves it as one bone (molotov_rag_jiggle) that hangs on the bottle, turned by two points
/// of its cloth: the cloth's end and one that keeps it from twisting. The three keep their distances, the end lies on the bottle, and both
/// stay near their place on the resting model. Lengths, limits and gravity are the model's; the add-on does the same (utility.py).</summary>
public sealed class RagSwing
{
    // on the bottle's model, inches
    static readonly Vector3 Hung = new(0, 0.0129f, 8.0129f), End = new Vector3(0, 2.2812f, 4.0777f) - Hung, Side = new Vector3(-0.009f, -2.7371f, 3.9235f) - Hung;
    /// <summary>Where the fire sits: the model's attachment molotov_particle.</summary>
    public static readonly Vector3 Tip = Hung + Vector3.Transform(new Vector3(3.817f, 0.223f, 2.222f), new Quaternion(-0.5f, 0.5f, 0.5f, 0.5f));
    const float EndGravity = 720, SideGravity = 360, EndStray = 4, SideStray = 2.5935f, SidePull = 0.008f, Step = 1 / 120f, Drag = 3.5f;
    static readonly float EndLength = End.Length(), SideLength = Side.Length(), Apart = (End - Side).Length();
    static readonly Matrix4x4 RestInverse = Matrix4x4.Transpose(Axes(End, Side));

    Vector3 _end, _endWas, _side, _sideWas;             // from where it hangs, with the world's axes
    Felt _felt;
    float _left;
    bool _started;

    /// <summary>What the cloth does to the resting model, before the bottle moves it.</summary>
    public Matrix4x4 Turn { get; private set; } = Matrix4x4.Identity;
    /// <summary>How fast its end moves, inches a second.</summary>
    public float Speed { get; private set; }

    static Matrix4x4 Axes(Vector3 end, Vector3 side)
    {
        var x = Vector3.Normalize(end - side);
        var z = Vector3.Normalize(Vector3.Cross(side, end));
        var y = Vector3.Cross(z, x);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }

    static Vector3 Near(Vector3 p, Vector3 to, float most) => Vector3.Distance(p, to) is var d && d > most ? to + (p - to) * (most / d) : p;

    /// <summary>The bottle's round body, as the game's cloth sees it: the end stays outside.</summary>
    static Vector3 Outside(Vector3 end)
    {
        var p = Hung + end;
        float k = Math.Clamp((7 - p.Z) / 11, 0, 1), r = 0.7748f + (2.7195f - 0.7748f) * k + 0.874f, d = MathF.Sqrt(p.X * p.X + p.Y * p.Y);
        if (d >= r || p.Z > 7.8f) return end;
        return d < 1e-4f ? end + new Vector3(0, r, 0) : new Vector3(p.X * r / d, p.Y * r / d, p.Z) - Hung;
    }

    /// <summary>On by the time that passed. bottle: from the resting model into the world.</summary>
    public void Move(in Matrix4x4 bottle, float seconds)
    {
        var turn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(bottle));
        var back = Quaternion.Conjugate(turn);
        var at = Vector3.Transform(Hung, bottle);
        if (!_started)
        {
            (_started, _left, Speed, Turn) = (true, 0, 0, Matrix4x4.Identity);
            _felt.Reset(at);
            _end = _endWas = Vector3.Transform(End, turn);
            _side = _sideWas = Vector3.Transform(Side, turn);
            // it hangs already, however the bottle is held
            for (int i = 0; i < 120; i++) One(default, turn, back);
            (_endWas, _sideWas) = (_end, _side);
        }
        else if (seconds > 0)
        {
            seconds = Math.Min(seconds, 0.1f);
            var push = _felt.Push(at, seconds);
            _left += seconds;
            int steps = (int)(_left / Step + 1e-4f);
            _left = Math.Max(0, _left - steps * Step);
            for (int i = 0; i < steps; i++) One(push, turn, back);
            if (steps > 0) Speed = (_end - _endWas).Length() / Step;
        }
        var now = RestInverse * Axes(Vector3.Transform(_end, back), Vector3.Transform(_side, back));
        Turn = Matrix4x4.CreateTranslation(-Hung) * now * Matrix4x4.CreateTranslation(Hung);
    }

    void One(Vector3 push, Quaternion turn, Quaternion back)
    {
        const float H = Step * Step;
        float keep = MathF.Exp(-Drag * Step);
        var end = _end + (_end - _endWas) * keep + (push - new Vector3(0, 0, EndGravity)) * H;
        var side = _side + (_side - _sideWas) * keep + (push - new Vector3(0, 0, SideGravity)) * H;
        (_endWas, _sideWas) = (_end, _side);
        // the rest with the bottle's axes: its body and the resting places stand still there
        end = Vector3.Transform(end, back);
        side = Vector3.Transform(side, back);
        side += (Side - side) * SidePull;
        for (int i = 0; i < 4; i++)
        {
            end = Outside(Near(end, End, EndStray));
            side = Near(side, Side, SideStray);
            var d = end - side;
            float far = Math.Max(d.Length(), 1e-4f), off = (far - Apart) / far;
            end -= d * (off * 0.561f);
            side += d * (off * 0.439f);
            end *= EndLength / Math.Max(end.Length(), 1e-4f);
            side *= SideLength / Math.Max(side.Length(), 1e-4f);
        }
        _end = Vector3.Transform(end, turn);
        _side = Vector3.Transform(side, turn);
    }
}
