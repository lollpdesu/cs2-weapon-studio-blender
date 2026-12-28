using System.Numerics;

namespace CS2WeaponStudio.View3D;

/// <summary>The liquid in the molotov's bottle. Its surface is a pendulum, as in the cloth of the game's model (bone liquid_surface and its
/// node C): hung up in the bottle, as long and pulled as hard as there. "Up" of the liquid is the way from its end to where it hangs. It is
/// worked out from the hanging point, with the world's axes, so a clip that starts again or a jump on its timeline can't throw it far.
/// The add-on does the same (utility.py).</summary>
public sealed class LiquidSwing
{
    public static readonly Vector3 Hung = new(0, 0, 2.82f);         // on the bottle's model, inches
    const float Length = 6.12f, Gravity = 1440, Step = 1 / 120f;
    /// <summary>What the liquid loses each second (the game pulls it back to the bottle a little instead).</summary>
    const float Drag = 1.7f;

    Vector3 _end = new(0, 0, -Length), _before = new(0, 0, -Length), _was = new(0, 0, -Length);
    Felt _felt;
    float _left;
    bool _started;

    /// <summary>"Up" of the surface, in the world.</summary>
    public Vector3 Up { get; private set; } = Vector3.UnitZ;
    /// <summary>How fast the surface turns, radians a second.</summary>
    public float Speed { get; private set; }

    public void Reset() => _started = false;

    /// <summary>On by the time that passed. at: where the liquid hangs now, in the world.</summary>
    public void Move(Vector3 at, float seconds)
    {
        if (!_started)
        {
            (_started, _left, Up, Speed) = (true, 0, Vector3.UnitZ, 0);
            _felt.Reset(at);
            _end = _before = _was = new(0, 0, -Length);
            return;
        }
        if (seconds <= 0) return;
        seconds = Math.Min(seconds, 0.1f);
        var push = _felt.Push(at, seconds);        // the bottle starts, the liquid stays behind
        _left += seconds;
        int steps = (int)(_left / Step + 1e-4f);
        _left = Math.Max(0, _left - steps * Step);
        float keep = MathF.Exp(-Drag * Step);
        for (int i = 0; i < steps; i++)
        {
            _was = _end;
            var next = _end + (_end - _before) * keep + (push - new Vector3(0, 0, Gravity)) * (Step * Step);
            _before = _end;
            _end = next * (Length / Math.Max(next.Length(), 1e-6f));
        }
        if (steps > 0) Speed = (_end - _was).Length() / (Length * Step);
        Up = Vector3.Normalize(-Vector3.Lerp(_was, _end, _left / Step));
    }
}
