using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio.Ui;

/// <summary>The sequencer's timeline under the 3D view. Every clip is a block as long as it plays; where two fade into each other the
/// later one rises over the earlier one. Drag the ruler to move through the time, a block to change the order, its ends to cut it
/// (past the clip's end: hold the last frame), and the dot on its upper edge for the fade.</summary>
public sealed class SequenceBar : Control, Avalonia.Rendering.ICustomHitTest
{
    const double Ruler = 16, Pad = 8, Edge = 6;
    static readonly IBrush Back = B("#1f1f1f"), RulerBack = B("#272727"), Block = B("#484848"), BlockAlt = B("#414141"), BlockOn = B("#626262"), HoldBrush = B("#333333"),
        Text = B("#f0f0f0"), Soft = B("#b4b4b4"), Tick = B("#5c5c5c"), Head = B("#ffffff"), Dot = B("#e8e8e8");
    static readonly IPen Line = new Pen(B("#1a1a1a"), 1), On = new Pen(B("#ffffff"), 1.2), TickPen = new Pen(Tick, 1), HeadPen = new Pen(Head, 1.4), Loop = new Pen(B("#2c2c2c"), 1, new DashStyle([2, 2], 0)),
        Fade = new Pen(B("#8a8a8a"), 1);
    static readonly Cursor Arrow = new(StandardCursorType.Arrow), Sides = new(StandardCursorType.SizeWestEast), Hand = new(StandardCursorType.Hand);
    static IBrush B(string c) => new SolidColorBrush(Color.Parse(c)).ToImmutable();

    SeqPlan? _plan;
    double _time;
    int _selected;
    // the part of the timeline in view: how far zoomed in, and the second at the left end
    double _zoom = 1, _left;

    enum Grab { None, Seek, Body, Start, End, Blend }
    Grab _grab;
    int _index;
    Point _from;
    bool _moved;
    double _frozen;                     // the length the scale is for, while something is dragged
    SeqEntry? _before;

    public SequenceBar()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>A moment was chosen on the ruler.</summary>
    public event Action<double>? Seek;
    public event Action<int>? SelectedChanged;
    /// <summary>An entry was changed with the mouse.</summary>
    public event Action<int, SeqEntry>? Edited;
    /// <summary>An entry goes to another place: from, to.</summary>
    public event Action<int, int>? Moved;
    public event Action<int>? MenuWanted;

    public SeqPlan? Plan { get => _plan; set { _plan = value; Fit(); InvalidateVisual(); } }
    public double Time
    {
        get => _time;
        set
        {
            if (Math.Abs(value - _time) < 1e-6) return;
            _time = value;
            InvalidateVisual();
        }
    }
    public int Selected { get => _selected; set { if (_selected == value) return; _selected = value; InvalidateVisual(); } }
    /// <summary>Something is dragged: the program must not change the timeline now.</summary>
    public bool Busy => _grab != Grab.None;

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    double Length => Math.Max(_frozen > 0 ? _frozen : _plan?.Length ?? 0, 0.1);
    double PerSecond => Math.Max(1, Bounds.Width - 2 * Pad) / Length * _zoom;
    double X(double t) => Pad + (t - _left) * PerSecond;
    double T(double x) => _left + (x - Pad) / PerSecond;

    void Fit() => _left = Math.Clamp(_left, 0, Math.Max(0, Length - Length / _zoom));

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        ctx.DrawRectangle(Back, null, new RoundedRect(new Rect(0, 0, w, h), 3));
        ctx.DrawRectangle(RulerBack, null, new Rect(0, 0, w, Ruler));
        if (_plan is not { Parts.Count: > 0 } plan || w < 20) return;
        var face = new Typeface(GetValue(TextElement.FontFamilyProperty));
        FormattedText Label(string s, double size, IBrush b) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, b);

        // seconds, as far apart as there is room for their numbers
        double step = new[] { 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60 }.FirstOrDefault(s => s * PerSecond >= 46, 60);
        for (double t = Math.Ceiling(_left / step) * step; X(t) < w; t += step)
        {
            var x = Math.Round(X(t)) + 0.5;
            ctx.DrawLine(TickPen, new Point(x, Ruler - 5), new Point(x, Ruler));
            var l = Label(t.ToString(step < 0.1 ? "0.00" : step < 1 ? "0.0#" : "0", CultureInfo.InvariantCulture) + " s", 9.5, Soft);
            if (x + 3 + l.Width < w) ctx.DrawText(l, new Point(x + 3, 1));
        }

        double top = Ruler + 4, bottom = h - 4;
        for (int i = 0; i < plan.Parts.Count; i++)
        {
            var p = plan.Parts[i];
            double x0 = X(p.Start), x1 = X(p.End), xb = X(p.Start + p.Blend), xh = X(p.PlayEnd);
            if (x1 < 0 || x0 > w) continue;
            // the fade: a slope from the lower left to the upper edge
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x0, bottom), true);
                c.LineTo(new Point(xb, top));
                c.LineTo(new Point(x1, top));
                c.LineTo(new Point(x1, bottom));
                c.EndFigure(true);
            }
            ctx.DrawGeometry(i == _selected ? BlockOn : i % 2 == 0 ? Block : BlockAlt, Line, g);
            using (ctx.PushGeometryClip(g))
            {
                if (xh < x1 - 1) ctx.DrawRectangle(HoldBrush, null, new Rect(xh, top, x1 - xh, bottom - top));
                for (int k = 1; k < p.Entry.Repeat; k++)
                {
                    var x = Math.Round(X(p.Start + k * p.Length / p.Entry.Speed)) + 0.5;
                    if (x > 0 && x < w) ctx.DrawLine(Loop, new Point(x, top), new Point(x, bottom));
                }
            }
            if (p.Blend > 0) ctx.DrawLine(Fade, new Point(x0, bottom), new Point(xb, top));
            if (i == _selected) ctx.DrawGeometry(null, On, g);
            // the next clip rises over the end of this one: the name keeps out of its way
            double from = Math.Max(xb, 0) + 7, to = Math.Min(i + 1 < plan.Parts.Count ? X(plan.Parts[i + 1].Start) : x1, w) - 5;
            if (to - from > 14)
                using (ctx.PushClip(new Rect(from, top, to - from, bottom - top)))
                {
                    var extra = string.Join("  ", Extras(p.Entry));
                    bool two = extra.Length > 0 && bottom - top >= 27;
                    var name = Label(p.Entry.Clip, 11.5, Text);
                    ctx.DrawText(name, new Point(from, two ? top + 1.5 : (top + bottom - name.Height) / 2));
                    if (two) ctx.DrawText(Label(extra, 9.5, Soft), new Point(from, bottom - 13.5));
                }
            if (i > 0 && (i == _selected || i == _index && _grab == Grab.Blend)) ctx.DrawEllipse(Dot, Line, new Point(xb, top + 1), 3.6, 3.6);
        }

        double hx = Math.Round(X(Math.Clamp(_time, 0, plan.Length))) + 0.5;
        if (hx >= 0 && hx <= w)
        {
            ctx.DrawLine(HeadPen, new Point(hx, 4), new Point(hx, h));
            var tri = new StreamGeometry();
            using (var c = tri.Open())
            {
                c.BeginFigure(new Point(hx - 4.5, 0), true);
                c.LineTo(new Point(hx + 4.5, 0));
                c.LineTo(new Point(hx, 7));
                c.EndFigure(true);
            }
            ctx.DrawGeometry(Head, null, tri);
        }
    }

    static IEnumerable<string> Extras(SeqEntry e)
    {
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        if (e.Repeat > 1) yield return $"{e.Repeat}×";
        if (Math.Abs(e.Speed - 1) > 1e-3) yield return $"speed {N(e.Speed)}";
        if (e.Hold > 0) yield return $"hold {N(e.Hold)} s";
        if (e.CutStart + e.CutEnd > 0) yield return "cut";
    }

    // ------------------------------------------------------------------ mouse

    (Grab What, int Index) Under(Point p)
    {
        if (_plan is not { Parts.Count: > 0 } plan) return default;
        if (p.Y < Ruler) return (Grab.Seek, -1);
        if (_selected > 0 && _selected < plan.Parts.Count && plan.Parts[_selected] is var s && Math.Abs(p.X - X(s.Start + s.Blend)) < 7 && p.Y < Ruler + 13) return (Grab.Blend, _selected);
        for (int i = plan.Parts.Count - 1; i >= 0; i--)
        {
            var q = plan.Parts[i];
            double x0 = X(q.Start), x1 = X(q.End);
            if (p.X < x0 - (i == 0 ? Edge : 0) || p.X > x1 + (i == plan.Parts.Count - 1 ? Edge : 0)) continue;
            // above the slope of a fade lies the clip before
            double rise = X(q.Start + q.Blend) - x0, top = Ruler + 4, high = Bounds.Height - 4 - top;
            if (i > 0 && rise > 1 && p.X < x0 + rise && (Bounds.Height - 4 - p.Y) / high > (p.X - x0) / rise && p.X > x0 + Edge) continue;
            double edge = Math.Min(Edge, (x1 - x0) / 4);
            return p.X < x0 + edge ? (Grab.Start, i) : p.X > x1 - edge ? (Grab.End, i) : (Grab.Body, i);
        }
        return default;
    }

    void Hover(Point p)
    {
        var (g, i) = Under(p);
        Cursor = g switch { Grab.Body => Hand, Grab.None => Arrow, _ => Sides };
        ToolTip.SetTip(this, g switch
        {
            Grab.Seek => "Drag to move through the time; the wheel zooms",
            Grab.Start => "Drag to cut frames off the start",
            Grab.End => "Drag to cut frames off the end, or past the end to hold the last frame",
            Grab.Blend => "Drag to set how long the clip fades in",
            Grab.Body => $"{_plan!.Parts[i].Entry.Clip}. Drag to move it, right-click for more",
            _ => null,
        });
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pt = e.GetCurrentPoint(this);
        _from = pt.Position;
        _moved = false;
        (_grab, _index) = Under(_from);
        e.Handled = true;
        if (_grab == Grab.None) return;
        if (_index >= 0 && _index != _selected) { Selected = _index; SelectedChanged?.Invoke(_index); }
        if (pt.Properties.IsRightButtonPressed)
        {
            if (_index >= 0) MenuWanted?.Invoke(_index);
            _grab = Grab.None;
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) { _grab = Grab.None; return; }
        if (_grab == Grab.Body && e.ClickCount == 2) { Seek?.Invoke(_plan!.Parts[_index].Start + _plan.Parts[_index].Blend); _grab = Grab.None; return; }
        _before = _index >= 0 ? _plan!.Parts[_index].Entry : null;
        _frozen = _plan!.Length;
        e.Pointer.Capture(this);
        if (_grab == Grab.Seek) Seek?.Invoke(Math.Clamp(T(_from.X), 0, _plan.Length));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_grab == Grab.None || _plan is not { } plan) { Hover(p); return; }
        if (_grab == Grab.Seek) { Seek?.Invoke(Math.Clamp(T(p.X), 0, plan.Length)); return; }
        double dx = p.X - _from.X;
        if (!_moved && Math.Abs(dx) < 4) return;
        _moved = true;
        if (_index >= plan.Parts.Count || _before is not { } was) return;
        double d = dx / PerSecond, frames = d * was.Speed * plan.Fps / was.Repeat;
        var part = plan.Parts[_index];
        switch (_grab)
        {
            case Grab.Body:
                // past the middle of a neighbour it changes places with it
                double t = T(p.X);
                if (_index + 1 < plan.Parts.Count && plan.Parts[_index + 1] is var next && t > (next.Start + next.End) / 2) Move(_index + 1);
                else if (_index > 0 && plan.Parts[_index - 1] is var prev && t < (prev.Start + prev.End) / 2) Move(_index - 1);
                break;
            case Grab.Start:
                int most = (int)(part.Clip.Duration * plan.Fps) - was.CutEnd - 1;
                Edit(was with { CutStart = Math.Clamp(was.CutStart + (int)Math.Round(frames), 0, Math.Max(0, most)) });
                break;
            case Grab.End:
                Edit(Stretch(was, d, part.Clip.Duration * plan.Fps, plan.Fps));
                break;
            case Grab.Blend:
                Edit(was with { Blend = Math.Round(Math.Clamp(was.Blend + d, 0, 2), 2) });
                break;
        }
    }

    /// <summary>The right end moved by d seconds: first the hold gives way, then the clip is cut; outwards the other way round.</summary>
    public static SeqEntry Stretch(SeqEntry e, double d, double clipFrames, double fps)
    {
        double perFrame = e.Repeat / (e.Speed * fps);          // seconds on the timeline
        if (d < 0)
        {
            double hold = Math.Max(0, e.Hold + d), rest = Math.Min(0, e.Hold + d);
            int cut = e.CutEnd + (int)Math.Round(-rest / perFrame);
            return e with { Hold = Math.Round(hold, 2), CutEnd = Math.Clamp(cut, 0, Math.Max(0, (int)clipFrames - e.CutStart - 1)) };
        }
        if (e.Hold > 0) return e with { Hold = Math.Round(Math.Min(60, e.Hold + d), 2) };
        int back = Math.Min(e.CutEnd, (int)Math.Round(d / perFrame));
        return e with { CutEnd = e.CutEnd - back, Hold = back < e.CutEnd ? 0 : Math.Round(Math.Clamp(d - e.CutEnd * perFrame, 0, 60), 2) };
    }

    void Edit(SeqEntry e) { if (_plan != null && e != _plan.Parts[_index].Entry) Edited?.Invoke(_index, e); }

    void Move(int to)
    {
        int from = _index;
        _index = to;
        _selected = to;
        Moved?.Invoke(from, to);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        End();
        Hover(e.GetPosition(this));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); End(); }

    void End()
    {
        _grab = Grab.None;
        _frozen = 0;
        Fit();
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        if (_plan == null) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _left -= (e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X) * Length / _zoom * 0.1;
        else
        {
            // the second under the pointer stays where it is
            var x = e.GetPosition(this).X;
            var t = T(x);
            _zoom = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta.Y), 1, 40);
            _left = t - (x - Pad) / PerSecond;
        }
        Fit();
        InvalidateVisual();
    }
}
