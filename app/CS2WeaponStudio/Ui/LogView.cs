using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace CS2WeaponStudio.Ui;

/// <summary>The lines of the log, drawn by itself: a list of controls took the 3D view several pictures for every few new lines.</summary>
public sealed class LogView : Control
{
    const double High = 16, Left = 8;
    const int Most = 6000;                              // rows; an error with its places has several
    static readonly IBrush Ground = Of("#1d1d1d"), Marked = Of("#3a3a3a"), Chosen = Of("#4a4a4a"), Plain = Of("#a8a8a8"), Bright = Brushes.White;
    static readonly FontFamily Mono = new("Consolas,DejaVu Sans Mono,Liberation Mono,Noto Sans Mono,Ubuntu Mono,Hack,monospace");
    static readonly Typeface Usual = new(Mono), Bold = new(Mono, FontStyle.Normal, FontWeight.SemiBold);
    static IBrush Of(string c) => new SolidColorBrush(Color.Parse(c)).ToImmutable();

    readonly record struct Row(string Text, bool Problem);
    readonly List<Row> _rows = new();
    readonly Dictionary<long, TextLayout> _texts = new();
    long _gone;                                         // rows taken away at the front: a row keeps its number
    double _top, _left, _wide;
    long _from = -1, _to = -1;                          // chosen, by number
    bool _choosing, _syncing;
    ScrollBar? _down, _across;

    public int Rows => _rows.Count;
    public double Top { get => _top; set => Scroll(value, _left); }
    public double Lowest => Math.Max(0, _rows.Count * High + 6 - Bounds.Height);
    /// <summary>The last line is in sight: new ones pull the list along.</summary>
    public bool AtEnd => _top >= Lowest - High * 1.5;

    public LogView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
    }

    public void Use(ScrollBar down, ScrollBar across)
    {
        (_down, _across) = (down, across);
        down.ValueChanged += (_, e) => { if (!_syncing) Scroll(e.NewValue, _left); };
        across.ValueChanged += (_, e) => { if (!_syncing) Scroll(_top, e.NewValue); };
    }

    public void Clear()
    {
        Forget();
        _rows.Clear();
        (_top, _left, _wide, _gone, _from, _to) = (0, 0, 0, 0, -1, -1);
        Scroll(0, 0);
    }

    void Forget()
    {
        foreach (var t in _texts.Values) t.Dispose();
        _texts.Clear();
    }

    public void Add(IEnumerable<LogLine> lines)
    {
        bool end = AtEnd;
        foreach (var l in lines)
            foreach (var part in l.ToString().Split('\n')) _rows.Add(new(part.TrimEnd('\r').Replace("\t", "    "), l.Problem));
        if (_rows.Count > Most)
        {
            int n = _rows.Count - Most;
            _rows.RemoveRange(0, n);
            _gone += n;
            _top = Math.Max(0, _top - n * High);
            foreach (var k in _texts.Keys.Where(k => k < _gone).ToList()) { _texts[k].Dispose(); _texts.Remove(k); }
        }
        Scroll(end ? double.MaxValue : _top, _left);
    }

    void Scroll(double top, double left)
    {
        _top = Math.Clamp(top, 0, Lowest);
        _left = Math.Clamp(left, 0, Math.Max(0, _wide + 2 * Left - Bounds.Width));
        if (_down != null && _across != null)
        {
            _syncing = true;
            (_down.Maximum, _down.ViewportSize, _down.LargeChange, _down.SmallChange, _down.Value) = (Lowest, Bounds.Height, Bounds.Height * 0.9, High * 3, _top);
            double most = Math.Max(0, _wide + 2 * Left - Bounds.Width);
            (_across.Maximum, _across.ViewportSize, _across.LargeChange, _across.SmallChange, _across.Value) = (most, Bounds.Width, Bounds.Width * 0.9, 40, _left);
            _syncing = false;
        }
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        bool end = _top >= Math.Max(0, _rows.Count * High + 6 - e.PreviousSize.Height) - High * 1.5;
        Scroll(end ? double.MaxValue : _top, _left);
    }

    public override void Render(DrawingContext c)
    {
        c.FillRectangle(Ground, new Rect(Bounds.Size));
        int first = Math.Max(0, (int)(_top / High)), last = Math.Min(_rows.Count - 1, (int)((_top + Bounds.Height) / High));
        var (lo, hi) = (Math.Min(_from, _to), Math.Max(_from, _to));
        double wide = _wide;
        for (int i = first; i <= last; i++)
        {
            var (row, y, id) = (_rows[i], Math.Round(i * High - _top) + 3, i + _gone);
            if (lo >= 0 && id >= lo && id <= hi) c.FillRectangle(Chosen, new Rect(0, y, Bounds.Width, High));
            else if (row.Problem) c.FillRectangle(Marked, new Rect(0, y, Bounds.Width, High));
            if (!_texts.TryGetValue(id, out var t))
                _texts[id] = t = new TextLayout(row.Text, row.Problem ? Bold : Usual, 11.5, row.Problem ? Bright : Plain);
            wide = Math.Max(wide, t.Width);
            t.Draw(c, new Point(Left - _left, y + (High - t.Height) / 2));
        }
        if (_texts.Count > 400) foreach (var k in _texts.Keys.Where(k => k < first + _gone - 60 || k > last + _gone + 60).ToList()) { _texts[k].Dispose(); _texts.Remove(k); }
        // a longer line came into sight: the bar below learns of it
        if (wide > _wide + 0.5) { _wide = wide; Avalonia.Threading.Dispatcher.UIThread.Post(() => Scroll(_top, _left)); }
    }

    // ------------------------------------------------------------------ mouse and keys

    long At(Point p) => _rows.Count == 0 ? -1 : Math.Clamp((int)((p.Y - 3 + _top) / High), 0, _rows.Count - 1) + _gone;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        bool across = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0;
        Scroll(_top - (across ? 0 : e.Delta.Y * High * 3), _left - (across ? e.Delta.Y : e.Delta.X) * 60);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        _to = At(e.GetPosition(this));
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) || _from < 0) _from = _to;
        _choosing = true;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_choosing) return;
        var p = e.GetPosition(this);
        _to = At(p);
        if (p.Y < 0) Scroll(_top - High, _left); else if (p.Y > Bounds.Height) Scroll(_top + High, _left);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _choosing = false; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double page = Math.Max(High, Bounds.Height - High);
        if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Control)) (_from, _to) = _rows.Count > 0 ? (_gone, _gone + _rows.Count - 1) : (-1, -1);
        else if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            Scroll(e.Key switch { Key.Up => _top - High, Key.Down => _top + High, Key.PageUp => _top - page, Key.PageDown => _top + page, Key.Home => 0, _ => double.MaxValue }, _left);
        else return;
        e.Handled = true;
        InvalidateVisual();
    }

    /// <summary>The chosen lines, or "".</summary>
    public (string Text, int Lines) Picked()
    {
        if (_from < 0) return ("", 0);
        long lo = Math.Max(_gone, Math.Min(_from, _to)), hi = Math.Max(_from, _to);
        var some = _rows.Skip((int)(lo - _gone)).Take((int)(hi - lo + 1)).Select(r => r.Text).ToList();
        return (string.Join(Environment.NewLine, some), some.Count);
    }
}
