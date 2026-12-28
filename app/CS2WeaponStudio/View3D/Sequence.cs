namespace CS2WeaponStudio.View3D;

/// <summary>A clip of a sequence, with the settings of the add-on's sequencer: how often and how fast it plays, the seconds it
/// fades in over the clip before, the seconds it stays on its last frame, and the frames cut off its ends.</summary>
public sealed record SeqEntry(string Clip, string Path)
{
    public const double DefaultBlend = 0.1;
    public int Repeat { get; init; } = 1;
    public double Speed { get; init; } = 1;
    public double Blend { get; init; } = DefaultBlend;
    public double Hold { get; init; }
    public int CutStart { get; init; }
    public int CutEnd { get; init; }
    /// <summary>Plays just as the game has it (the fade doesn't count: a single clip has none).</summary>
    public bool IsPlain => Repeat == 1 && Speed == 1 && Hold == 0 && CutStart == 0 && CutEnd == 0;
}

/// <summary>An entry on the timeline; times in seconds.</summary>
public sealed class SeqPart
{
    public required SeqEntry Entry { get; init; }
    public required ClipData Clip { get; init; }
    public double Start, Source, Length, Total, Duration, Blend;
    public double End => Start + Duration;
    /// <summary>Where the clip itself ends and the hold begins.</summary>
    public double PlayEnd => Start + Total / Entry.Speed;

    /// <summary>The moment of the clip that shows at a time of the sequence: looped, then held on the last frame.</summary>
    public float At(double time)
    {
        double u = Math.Clamp((time - Start) * Entry.Speed, 0, Total);
        return (float)(u >= Total ? Source + Length : Source + u % Length);
    }
}

/// <summary>Clips one after another, each starting its fade before the last one ends: the layout of the add-on's sequence.py.</summary>
public sealed class SeqPlan
{
    public List<SeqPart> Parts { get; } = new();
    public double Fps { get; private init; } = 30;
    public double Length => Parts.Count > 0 ? Parts[^1].End : 0;

    public static SeqPlan Make(IEnumerable<(SeqEntry Entry, ClipData Clip)> entries, double fps)
    {
        var plan = new SeqPlan { Fps = fps };
        foreach (var (e, clip) in entries)
        {
            double all = Math.Max(clip.Duration, 1 / fps), frame = 1 / fps;
            double from = Math.Max(0, Math.Min(e.CutStart / fps, all - frame)), to = Math.Max(all - e.CutEnd / fps, from + frame);
            var p = new SeqPart { Entry = e, Clip = clip, Source = from, Length = to - from };
            p.Total = p.Length * e.Repeat;
            p.Duration = p.Total / e.Speed + e.Hold;
            if (plan.Parts.Count > 0)
            {
                // never more than two clips at once
                var last = plan.Parts[^1];
                p.Blend = Math.Max(0, Math.Min(e.Blend, Math.Min(p.Duration, last.Duration - last.Blend)));
                p.Start = last.End - p.Blend;
            }
            plan.Parts.Add(p);
            // what the clip does, every time it plays
            for (int r = 0; r < e.Repeat; r++)
                foreach (var q in clip.Cues)
                    if (q.At >= from - 1e-4 && q.At < to - 1e-4 || clip.Duration <= 0) plan.Cues.Add((p.Start + (r * p.Length + q.At - from) / e.Speed, q));
        }
        plan.Cues.Sort((a, b) => a.Time.CompareTo(b.Time));
        return plan;
    }

    /// <summary>What happens in the sequence, in order.</summary>
    public List<(double Time, Cue Cue)> Cues { get; } = new();

    /// <summary>What happens from one moment up to (without) another.</summary>
    public void Between(double from, double to, List<Cue> into)
    {
        foreach (var (t, q) in Cues) if (t >= from && t < to) into.Add(q);
    }

    /// <summary>The part that shows at a time, how far it has faded in, and the one it fades from.</summary>
    public (SeqPart Now, SeqPart? Before, float Weight) At(double time)
    {
        int i = Parts.Count - 1;
        while (i > 0 && Parts[i].Start > time) i--;
        var p = Parts[i];
        return i > 0 && p.Blend > 0 && time < p.Start + p.Blend ? (p, Parts[i - 1], (float)((time - p.Start) / p.Blend)) : (p, null, 1);
    }
}
