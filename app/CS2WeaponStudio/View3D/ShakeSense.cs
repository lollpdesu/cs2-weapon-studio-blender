namespace CS2WeaponStudio.View3D;

/// <summary>Notices when something is shaken, as the game does for the 8 Ball charm: it looks at the last 32 ticks in which the view turned and
/// counts how often it went the other way, by more than a degree in a tick. The game wants more than 5 of them, with the mouse of a player
/// who looks around; here more than 3 are enough. For 3 seconds after a shake nothing counts.</summary>
public sealed class ShakeSense
{
    const int Ticks = 32, Often = 3;
    const float Tick = 1 / 64f, Turned = 1, Pause = 3;
    readonly float[] _x = new float[Ticks], _y = new float[Ticks];
    int _count;
    float _left, _dx, _dy;

    /// <summary>Seconds since the last shake; at the start as if it was long ago.</summary>
    public float Since { get; private set; } = 99;

    /// <summary>x, y: how far it turned to the side and up since the last call, in degrees. True: that was a shake.</summary>
    public bool Feel(float x, float y, float seconds)
    {
        Since = Math.Min(99, Since + seconds);
        (_dx, _dy, _left) = (_dx + x, _dy + y, _left + seconds);
        if (_left < Tick) return false;
        _left %= Tick;
        var (dx, dy) = (_dx, _dy);
        (_dx, _dy) = (0, 0);
        if (dx == 0 && dy == 0) return false;
        (_x[_count % Ticks], _y[_count % Ticks]) = (dx, dy);
        _count++;
        if (Since < Pause || Math.Max(Changes(_x), Changes(_y)) <= Often) return false;
        Since = 0;
        return true;
    }

    int Changes(float[] of)
    {
        int n = 0, last = 0;
        for (int i = Math.Max(0, _count - Ticks); i < _count; i++)
            if (of[i % Ticks] is var d && MathF.Abs(d) > Turned && Math.Sign(d) != last) (last, n) = (Math.Sign(d), n + 1);
        return n;
    }

    /// <summary>What was shown long ago is complete.</summary>
    public void Rest() => Since = 99;
    /// <summary>As if it was shaken now.</summary>
    public void Shake() => Since = 0;
}
