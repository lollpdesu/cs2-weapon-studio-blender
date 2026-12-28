using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.Ui;

/// <summary>A long list in a ScrollViewer that draws itself, only the part that shows: thousands of entries cost no more than the
/// ones on the screen.</summary>
public abstract class DrawnList : Control, Avalonia.Rendering.ICustomHitTest
{
    readonly Dictionary<(string, double, double, IBrush), TextLayout> _texts = new();
    Typeface _face;
    ScrollViewer? _scroll;
    /// <summary>The part of the list that is in view, and the part the last drawing covered.</summary>
    protected Rect Seen { get; private set; }
    Rect _drawn;

    protected DrawnList()
    {
        Focusable = true;
        ClipToBounds = true;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Top;
        EffectiveViewportChanged += (_, e) =>
        {
            Seen = e.EffectiveViewport;
            if (Seen.Top < _drawn.Top - 0.5 || Seen.Bottom > _drawn.Bottom + 0.5) InvalidateVisual();
            // another entry lies under the pointer now
            if (_pointer is { } p) Point(p + new Point(0, ScrollTop));
        };
    }

    Point? _pointer;            // where the pointer is, from the top of what is in view
    protected static readonly Cursor Hand = new(StandardCursorType.Hand), Arrow = new(StandardCursorType.Arrow);

    /// <summary>The pointer is over this place of the list (null: elsewhere).</summary>
    protected abstract void Point(Point? p);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        _pointer = p - new Point(0, ScrollTop);
        Point(p);
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; Point(null); }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroll = this.FindAncestorOfType<ScrollViewer>();
        UiScale.Changed += Rescaled;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UiScale.Changed -= Rescaled;
    }

    protected static IBrush B(string c) => new SolidColorBrush(Color.Parse(c)).ToImmutable();
    /// <summary>Pixels of the screen for one unit of the list.</summary>
    protected double Scale => (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * UiScale.Value;
    /// <summary>The size of the program changed: pictures are read again, as sharp as they are shown now.</summary>
    protected virtual void Rescaled() => InvalidateVisual();

    /// <summary>How far the list is scrolled.</summary>
    public double ScrollTop
    {
        get => _scroll?.Offset.Y ?? 0;
        set
        {
            if (_scroll == null) return;
            _scroll.UpdateLayout();             // the list may just have grown
            _scroll.Offset = new Vector(0, Math.Clamp(value, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
        }
    }

    protected double ViewHeight => _scroll?.Viewport.Height ?? Bounds.Height;

    /// <summary>Scrolls just as far as needed to show these heights.</summary>
    protected void Show(double top, double bottom)
    {
        if (top < ScrollTop) ScrollTop = top;
        else if (bottom > ScrollTop + ViewHeight) ScrollTop = bottom - ViewHeight;
    }

    /// <summary>The heights to draw: what is in view and a little more, so that small steps of the wheel need no new drawing.</summary>
    protected (double From, double To) Range(double more)
    {
        var (from, to) = (Math.Max(0, Seen.Top - more), Math.Min(Bounds.Height, Seen.Bottom + more));
        _drawn = new Rect(0, from <= 0 ? -1e9 : from, 1, (to >= Bounds.Height ? 1e9 : to) - (from <= 0 ? -1e9 : from));
        return (from, to);
    }

    /// <summary>One line of text, cut with dots where it doesn't fit. It is laid out once.</summary>
    protected TextLayout Line(string text, double size, IBrush brush, double width, FontWeight weight = FontWeight.Normal)
    {
        width = Math.Floor(Math.Max(1, width));
        var key = (text, weight == FontWeight.Normal ? size : -size, width, brush);
        if (_texts.TryGetValue(key, out var t)) return t;
        if (_texts.Count > 900) { foreach (var x in _texts.Values) x.Dispose(); _texts.Clear(); }
        if (_face == default) _face = new Typeface(GetValue(TextElement.FontFamilyProperty));
        return _texts[key] = new TextLayout(text, weight == FontWeight.Normal ? _face : new Typeface(_face.FontFamily, FontStyle.Normal, weight), size, brush,
            textTrimming: TextTrimming.CharacterEllipsis, maxWidth: width, maxLines: 1);
    }

    protected static bool Cut(TextLayout t) => t.TextLines.Count > 0 && t.TextLines[0].HasCollapsed;

    /// <summary>The full text of a line that is cut, as a tip. The tip belongs to the entry, not to the whole list: on another
    /// entry the old one closes.</summary>
    protected void Tip(string? text)
    {
        if (Equals(ToolTip.GetTip(this), text)) return;
        if (ToolTip.GetIsOpen(this)) ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, text);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsFocusedProperty) InvalidateVisual();
    }
}

/// <summary>A row of the sidebar. Click null: a heading.</summary>
public sealed record NavRow(string Text, Action? Click)
{
    public int Count { get; init; } = -1;
    public string Icon { get; init; } = "";
    /// <summary>null: it has nothing to open.</summary>
    public bool? Expanded { get; init; }
    public bool Sub { get; init; }
    /// <summary>One level below Sub.</summary>
    public bool Deep { get; init; }
    /// <summary>One level below a group without a picture: closer to it than Deep.</summary>
    public bool Inner { get; init; }
    public bool On { get; init; }
    internal double Left => Deep ? Inner ? 46 : 48 : Inner ? 28 : Sub ? 18 : 8;
}

/// <summary>The sidebar's rows: text, count, a picture and a triangle where the row opens.</summary>
public sealed class NavList : DrawnList
{
    static readonly IBrush Hover = B("#323232"), Chosen = B("#4a4a4a"), Text = B("#cccccc"), SubText = B("#b0b0b0"), White = B("#ffffff"), Number = B("#8a8a8a"),
        Heading = B("#939393"), Triangle = B("#8a8a8a"), Ring = B("#8a8a8a");
    const double PictureWidth = 58, PictureHeight = 34;
    IReadOnlyList<NavRow> _rows = [];
    double[] _tops = [0];
    int _hover = -1, _cursor = -1;
    readonly Dictionary<string, Bitmap?> _pictures = new();

    /// <summary>Reads a row's picture in a box of this many pixels.</summary>
    public Func<string, int, int, Task<Bitmap?>>? Picture { get; set; }

    public IReadOnlyList<NavRow> Rows
    {
        get => _rows;
        set
        {
            _rows = value;
            _tops = new double[value.Count + 1];
            for (int i = 0; i < value.Count; i++) _tops[i + 1] = _tops[i] + High(value[i]);
            _hover = -1;
            _cursor = Math.Min(_cursor, value.Count - 1);
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>The pictures change (the Perfect World switch).</summary>
    public void ForgetPictures() { _pictures.Clear(); InvalidateVisual(); }
    protected override void Rescaled() => ForgetPictures();

    static double High(NavRow r) => r.Click == null ? 34 : r.Icon.Length > 0 ? 42 : 30;

    protected override Size MeasureOverride(Size availableSize) => new(0, _tops[^1]);

    int At(Point p)
    {
        if (p.X < 0 || p.X >= Bounds.Width) return -1;
        int i = Array.BinarySearch(_tops, p.Y);
        if (i < 0) i = ~i - 1;
        return i >= 0 && i < _rows.Count && _rows[i].Click != null ? i : -1;
    }

    public override void Render(DrawingContext ctx)
    {
        var (from, to) = Range(200);
        double w = Bounds.Width;
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            double y = _tops[i], h = _tops[i + 1] - y;
            if (y + h < from || y > to) continue;
            if (r.Click == null)
            {
                var t = Line(r.Text, 12.5, Heading, w - 20);
                t.Draw(ctx, new Point(10, y + h - t.Height - 5));
                continue;
            }
            bool hot = i == _hover;
            if (r.On || hot) ctx.FillRectangle(r.On ? Chosen : Hover, new Rect(0, y, w, h));
            if (IsFocused && i == _cursor) ctx.DrawRectangle(null, new Pen(Ring, 1), new Rect(0.5, y + 0.5, w - 1, h - 1));
            double x = r.Left;
            if (r.Expanded is { } open)
            {
                double s = 11 / 24.0;
                using (ctx.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateTranslation(x, y + (h - 11) / 2)))
                    ctx.DrawGeometry(Triangle, null, open ? Icons.TriDown : Icons.TriRight);
            }
            x += 14;
            if (r.Icon.Length > 0)
            {
                if (Find(r.Icon) is { } b)
                {
                    double k = Math.Min(PictureWidth / b.Size.Width, PictureHeight / b.Size.Height), pw = b.Size.Width * k, ph = b.Size.Height * k;
                    ctx.DrawImage(b, new Rect(b.Size), new Rect(x + (PictureWidth - pw) / 2, y + (h - ph) / 2, pw, ph));
                }
                x += PictureWidth + 10;
            }
            double right = w - 12;
            if (r.Count >= 0)
            {
                var n = Line(r.Count.ToString("N0", CultureInfo.InvariantCulture), 12, Number, 80);
                right -= n.Width;
                n.Draw(ctx, new Point(right, y + (h - n.Height) / 2));
                right -= 8;
            }
            var label = Line(r.Text, r.Icon.Length > 0 ? 13.5 : 13, r.On || hot ? White : r.Sub || r.Deep || r.Inner ? SubText : Text, right - x);
            label.Draw(ctx, new Point(x, y + (h - label.Height) / 2));
        }
    }

    Bitmap? Find(string path)
    {
        if (_pictures.TryGetValue(path, out var b)) return b;
        _pictures[path] = null;
        _ = Load();
        return _pictures[path];         // it may have been there at once

        async Task Load()
        {
            if (Picture == null) return;
            var s = Scale;
            var reading = Picture(path, (int)Math.Ceiling(PictureWidth * s), (int)Math.Ceiling(PictureHeight * s));
            bool later = !reading.IsCompleted;
            if (await reading is not { } p) return;
            _pictures[path] = p;
            if (later) InvalidateVisual();          // there at once: this drawing shows it, and nothing may ask for another one meanwhile
        }
    }

    protected override void Point(Point? p)
    {
        int i = p is { } at ? At(at) : -1;
        if (i == _hover) return;
        _hover = i;
        Cursor = i >= 0 ? Hand : Arrow;
        Tip(i >= 0 && _rows[i] is var r && Cut(Line(r.Text, r.Icon.Length > 0 ? 13.5 : 13, White, LabelWidth(r))) ? r.Text : null);
        InvalidateVisual();
    }

    double LabelWidth(NavRow r) => Bounds.Width - 12 - (r.Count >= 0 ? Line(r.Count.ToString("N0", CultureInfo.InvariantCulture), 12, Number, 80).Width + 8 : 0)
        - r.Left - 14 - (r.Icon.Length > 0 ? PictureWidth + 10 : 0);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || At(e.GetPosition(this)) is not (>= 0 and var i)) return;
        Focus();
        _cursor = i;
        e.Handled = true;
        _rows[i].Click!();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_cursor < 0) _cursor = Math.Max(0, _rows.ToList().FindIndex(r => r.On));
        switch (e.Key)
        {
            case Key.Down: Step(1); break;
            case Key.Up: Step(-1); break;
            case Key.Enter or Key.Space when _cursor < _rows.Count && _rows[_cursor].Click is { } go: go(); break;
            // the triangle: right opens, left closes
            case Key.Right when _cursor < _rows.Count && _rows[_cursor] is { Expanded: false, Click: { } open }: open(); break;
            case Key.Left when _cursor < _rows.Count && _rows[_cursor] is { Expanded: true, On: true, Click: { } close }: close(); break;
            default: return;
        }
        e.Handled = true;

        void Step(int by)
        {
            int i = _cursor + by;
            while (i >= 0 && i < _rows.Count && _rows[i].Click == null) i += by;
            if (i < 0 || i >= _rows.Count) return;
            _cursor = i;
            Show(_tops[i], _tops[i + 1]);
            InvalidateVisual();
        }
    }

    // ------------------------------------------------------------------ for the self-test

    /// <summary>The rows whose name doesn't fit.</summary>
    public List<string> TestCut() => _rows.Where(r => r.Click != null && Cut(Line(r.Text, r.Icon.Length > 0 ? 13.5 : 13, White, LabelWidth(r)))).Select(r => r.Text).ToList();
    public Point TestPoint(string text) => _rows.ToList().FindIndex(r => r.Text == text) is >= 0 and var i ? new Point(100, (_tops[i] + _tops[i + 1]) / 2) : default;
}

/// <summary>The cards. The mouse picks them, the arrow keys walk over them.</summary>
public sealed class CardGrid : DrawnList
{
    const double MinWidth0 = 176, Gap = 6, High = 164, PadX = 8, PadTop = 7, PadBottom = 8;
    static readonly IBrush Back = B("#2e2e2e"), BackHot = B("#363636"), BackOn = B("#3a3a3a"), ThumbBack = B("#262626"), ThumbHot = B("#2a2a2a"), TopText = B("#969696"), NameText = B("#ececec");
    static readonly IPen Edge = new Pen(B("#1c1c1c"), 1).ToImmutable(), EdgeHot = new Pen(B("#4c4c4c"), 1).ToImmutable(), EdgeOn = new Pen(B("#dcdcdc"), 1).ToImmutable(), Ring = new Pen(B("#a8a8a8"), 1, new DashStyle([2, 2], 0)).ToImmutable();

    IReadOnlyList<Card> _cards = [];
    Card? _current;
    int _columns = 1, _hover = -1, _cursor = -1;
    double _width;
    IconLoader? _icons;

    /// <summary>A card was chosen.</summary>
    public event Action<Card>? Picked;

    public IconLoader? Icons
    {
        get => _icons;
        set
        {
            if (_icons != null) _icons.Arrived -= InvalidateVisual;
            _icons = value;
            if (value != null) value.Arrived += InvalidateVisual;
            InvalidateVisual();
        }
    }

    /// <summary>The cards it shows. It scrolls to the top.</summary>
    public IReadOnlyList<Card> Cards
    {
        get => _cards;
        set
        {
            _cards = value;
            _hover = _cursor = -1;
            InvalidateMeasure();
            InvalidateVisual();
            ScrollTop = 0;
        }
    }

    /// <summary>The card that is in use: the item of the editor, or what is in the tile being filled.</summary>
    public Card? Current
    {
        get => _current;
        set { if (_current == value) return; _current = value; InvalidateVisual(); }
    }

    int Rows => (_cards.Count + _columns - 1) / _columns;
    static int ColumnsFor(double width) => Math.Max(1, (int)((width - 2 * PadX + Gap) / (MinWidth0 + Gap)));

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 1000 : availableSize.Width;
        int columns = ColumnsFor(w);
        if (columns != _columns)
        {
            // another width: the cards that were in view stay in view
            int first = (int)(Math.Max(0, ScrollTop - PadTop + High / 2) / (High + Gap)) * _columns;
            bool top = ScrollTop < High;
            _columns = columns;
            if (!top) Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollTop = PadTop + first / _columns * (High + Gap), Avalonia.Threading.DispatcherPriority.Loaded);
        }
        return new Size(0, _cards.Count == 0 ? 0 : PadTop + Rows * (High + Gap) - Gap + PadBottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (finalSize.Width != _width) { _width = finalSize.Width; InvalidateVisual(); }
        return finalSize;
    }

    Rect Place(int i)
    {
        double w = (Bounds.Width - 2 * PadX - (_columns - 1) * Gap) / _columns, s = Scale;
        double x0 = Math.Round((PadX + i % _columns * (w + Gap)) * s) / s, x1 = Math.Round((PadX + i % _columns * (w + Gap) + w) * s) / s;
        return new Rect(x0, PadTop + i / _columns * (High + Gap), x1 - x0, High);
    }

    int At(Point p)
    {
        int row = (int)Math.Floor((p.Y - PadTop + Gap / 2) / (High + Gap)), col = (int)Math.Floor((p.X - PadX + Gap / 2) / ((Bounds.Width - 2 * PadX + Gap) / _columns));
        if (row < 0 || col < 0 || col >= _columns) return -1;
        int i = row * _columns + col;
        return i < _cards.Count && Place(i).Contains(p) ? i : -1;
    }

    // ------------------------------------------------------------------ drawing

    static Rect Picture(Rect card) => new(card.X + 13, card.Y + 9, Math.Max(1, card.Width - 26), High - 2 - 42 - 12);

    public override void Render(DrawingContext ctx)
    {
        if (_cards.Count == 0 || Bounds.Width < 40) return;
        var (from, to) = Range(High);
        int first = Math.Max(0, (int)((from - PadTop) / (High + Gap))) * _columns, last = Math.Min(_cards.Count, ((int)((to - PadTop) / (High + Gap)) + 1) * _columns);
        double s = Scale;
        for (int i = first; i < last; i++) Draw(ctx, _cards[i], Place(i), i);
        if (_icons == null) return;
        // the cards in view first, then those around them, so scrolling finds the next ones ready
        // (a shorter list can still be scrolled to where the longer one was)
        int a = Math.Min(_cards.Count, Math.Max(0, (int)((Seen.Top - PadTop) / (High + Gap))) * _columns), b = Math.Min(_cards.Count, ((int)((Seen.Bottom - PadTop) / (High + Gap)) + 1) * _columns);
        int ahead = Math.Min(_cards.Count, b + 2 * _columns), behind = Math.Max(0, a - _columns);
        var box = Picture(new Rect(0, 0, MinWidth0, High));          // a wider card doesn't make the picture larger: it is as high as it can be
        _icons.Want(Enumerable.Range(a, Math.Max(0, b - a)).Concat(Enumerable.Range(b, Math.Max(0, ahead - b))).Concat(Enumerable.Range(behind, a - behind)).Select(i => _cards[i].IconPath),
            new PixelSize((int)Math.Ceiling(box.Height * 4 / 3 * s) + 1, (int)Math.Ceiling(box.Height * s)));
    }

    void Draw(DrawingContext ctx, Card c, Rect r, int i)
    {
        bool hot = i == _hover, on = c == _current;
        var edge = r.Deflate(0.5);
        var round = new RoundedRect(edge, 3);
        ctx.DrawRectangle(on ? BackOn : hot ? BackHot : Back, null, round);
        using (ctx.PushClip(round))
        {
            ctx.FillRectangle(hot ? ThumbHot : ThumbBack, new Rect(r.X, r.Y, r.Width, High - 2 - 42));
            if (_icons?.Get(c.IconPath) is { } b)
            {
                var box = Picture(r);
                double k = Math.Min(box.Width / b.Size.Width, box.Height / b.Size.Height), s = Scale;
                double w = b.Size.Width * k, h = b.Size.Height * k;
                // on whole pixels: the picture was made in just this size
                double x = Math.Round((box.X + (box.Width - w) / 2) * s) / s, y = Math.Round((box.Y + (box.Height - h) / 2) * s) / s;
                ctx.DrawImage(b, new Rect(b.Size), new Rect(x, y, w, h));
            }
            ctx.FillRectangle(c.RarityBrush, new Rect(r.X, r.Bottom - 2.5, r.Width, 2.5));
        }
        var top = Line(c.Top, 11, TopText, r.Width - 17);
        top.Draw(ctx, new Point(r.X + 9, r.Y + High - 2 - 37));
        var name = Line(c.Name, 12, NameText, r.Width - 17);
        name.Draw(ctx, new Point(r.X + 9, r.Y + High - 2 - 22));
        ctx.DrawRectangle(null, on ? EdgeOn : hot ? EdgeHot : Edge, round);
        if (IsFocused && i == _cursor && !on) ctx.DrawRectangle(null, Ring, new RoundedRect(edge.Deflate(1), 2));
    }

    // ------------------------------------------------------------------ mouse and keys

    protected override void Point(Point? p)
    {
        int i = p is { } at ? At(at) : -1;
        if (i == _hover) return;
        _hover = i;
        Cursor = i >= 0 ? Hand : Arrow;
        string? tip = null;
        if (i >= 0)
        {
            var (c, w) = (_cards[i], Place(i).Width - 17);
            if (c.FullName.Length > c.Name.Length && c.Payload is Sticker || Cut(Line(c.Name, 12, NameText, w)) || Cut(Line(c.Top, 11, TopText, w))) tip = c.Payload is Skin ? c.FullName : $"{c.Top}\n{c.FullName}";
        }
        Tip(tip);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        int i = At(e.GetPosition(this));
        e.Handled = true;
        if (i < 0) return;
        _cursor = i;
        var c = _cards[i];
        // the second click of a double click is not another pick: that would fill the next slot with the same sticker
        if (e.ClickCount == 1) Picked?.Invoke(c);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_cards.Count == 0 || e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        int page = Math.Max(1, (int)(ViewHeight / (High + Gap))) * _columns;
        switch (e.Key)
        {
            case Key.Right: Go(1); break;
            case Key.Left: Go(-1); break;
            case Key.Down: Go(_columns); break;
            case Key.Up: Go(-_columns); break;
            case Key.PageDown: Go(page); break;
            case Key.PageUp: Go(-page); break;
            case Key.Home: _cursor = 0; Go(0); break;
            case Key.End: _cursor = _cards.Count - 1; Go(0); break;
            case Key.Enter when _cursor >= 0 && _cursor < _cards.Count: Picked?.Invoke(_cards[_cursor]); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Moves the keyboard's place; the first key press puts it on the card in use or the first one in view.</summary>
    void Go(int by)
    {
        if (_cursor < 0 || _cursor >= _cards.Count)
        {
            int used = _current == null ? -1 : _cards.ToList().IndexOf(_current), seen = (int)Math.Ceiling(Math.Max(0, ScrollTop - PadTop) / (High + Gap)) * _columns;
            _cursor = used >= 0 ? used : Math.Min(seen, _cards.Count - 1);
        }
        else if (_cursor + by is var to && to >= 0 && to < _cards.Count) _cursor = to;
        else if (by == _columns && _cursor / _columns < Rows - 1) _cursor = _cards.Count - 1;        // the last row is shorter
        else if (Math.Abs(by) > _columns) _cursor = by > 0 ? _cards.Count - 1 : 0;
        Reveal(_cursor);
        InvalidateVisual();
    }

    void Reveal(int i) { var r = Place(i); Show(r.Top - PadTop, r.Bottom + PadBottom); }

    /// <summary>Puts the keyboard's place on the first card.</summary>
    public void Enter()
    {
        Focus(NavigationMethod.Directional);
        _cursor = _cards.Count > 0 ? 0 : -1;
        ScrollTop = 0;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ for the self-test

    public Point TestPoint(int i) => Place(i).Center;
    public (int Columns, int Cursor, int Hover) TestState => (_columns, _cursor, _hover);
}
