using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio.Ui;

/// <summary>An inventory's item as the list shows it. Small: the pictures of its stickers and its charm.</summary>
public sealed record InventoryRow(InventoryItem Item, Card Skin, string Under, IReadOnlyList<string> Small, string Tag, string Search, string Tip);

/// <summary>The items of an inventory under the categories: picture, name, wear, stickers, charm and name tag. It draws itself, as the
/// other lists do.</summary>
public sealed class InventoryList : DrawnList
{
    const double High = 60, PictureWidth = 74, PictureHeight = 50, SmallSize = 17, BoxSize = 16, BoxRoom = 24;
    static readonly IBrush BoxBack = B("#1d1d1d"), BoxOn = B("#d4d4d4");
    static readonly IPen BoxEdge = new Pen(B("#555555"), 1).ToImmutable(), BoxMark = new Pen(B("#1a1a1a"), 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round).ToImmutable();
    static readonly Geometry Mark = Geometry.Parse("M3.2,7.2 L5.9,9.9 L10.8,4.3");
    static readonly IBrush Hover = B("#323232"), Chosen = B("#4a4a4a"), Name = B("#e6e6e6"), White = B("#ffffff"), Soft = B("#a2a2a2"), TagText = B("#c4c4c4"), Line0 = B("#222222");
    static readonly IPen Ring = new Pen(B("#8a8a8a"), 1).ToImmutable();

    IReadOnlyList<InventoryRow> _rows = [];
    readonly Dictionary<(string, bool), Bitmap?> _pictures = new();
    int _hover = -1, _cursor = -1;
    string _current = "";

    // ------------------------------------------------------------------ several items

    readonly HashSet<string> _ticked = new();
    bool _selecting;
    int _anchor = -1;

    /// <summary>Boxes before the items: a click ticks instead of opening. Ctrl or Shift and a click start it, too.</summary>
    public bool Selecting
    {
        get => _selecting;
        set
        {
            if (_selecting == value) return;
            _selecting = value;
            if (!value) _ticked.Clear();
            _anchor = -1;
            InvalidateVisual();
            TicksChanged?.Invoke();
        }
    }

    /// <summary>The numbers of the ticked items, also of those the search hides.</summary>
    public IReadOnlyCollection<string> Ticked => _ticked;
    public event Action? TicksChanged;

    public void Tick(IEnumerable<string> items, bool on)
    {
        foreach (var i in items) if (on) _ticked.Add(i); else _ticked.Remove(i);
        InvalidateVisual();
        TicksChanged?.Invoke();
    }

    void TickAt(int i, bool range)
    {
        if (range && _anchor >= 0 && _anchor < _rows.Count)
            Tick(_rows.Skip(Math.Min(i, _anchor)).Take(Math.Abs(i - _anchor) + 1).Select(r => r.Item.AssetId), true);
        else
        {
            Tick([_rows[i].Item.AssetId], !_ticked.Contains(_rows[i].Item.AssetId));
            _anchor = i;
        }
    }

    /// <summary>An item was clicked.</summary>
    public event Action<InventoryRow>? Picked;
    /// <summary>Reads a picture in a box of this many pixels.</summary>
    public Func<string, int, int, Task<Bitmap?>>? Picture { get; set; }

    public IReadOnlyList<InventoryRow> Rows
    {
        get => _rows;
        set
        {
            _rows = value;
            _hover = _cursor = _anchor = -1;
            InvalidateMeasure();
            InvalidateVisual();
            ScrollTop = 0;
        }
    }

    /// <summary>The item in the editor, by its number; empty: it is none of these.</summary>
    public string Current
    {
        get => _current;
        set { if (_current == value) return; _current = value; InvalidateVisual(); }
    }

    public void ForgetPictures() { _pictures.Clear(); InvalidateVisual(); }
    protected override void Rescaled() => ForgetPictures();

    protected override Size MeasureOverride(Size availableSize) => new(0, _rows.Count * High);

    int At(Point p) => p.X >= 0 && p.X < Bounds.Width && p.Y >= 0 && (int)(p.Y / High) is var i && i < _rows.Count ? i : -1;

    public override void Render(DrawingContext ctx)
    {
        var (from, to) = Range(2 * High);
        double w = Bounds.Width, shift = _selecting ? BoxRoom : 0, Left = 10 + PictureWidth + 10 + shift;
        for (int i = Math.Max(0, (int)(from / High)); i < _rows.Count && i * High < to; i++)
        {
            var r = _rows[i];
            double y = i * High;
            bool ticked = _selecting && _ticked.Contains(r.Item.AssetId), on = _selecting ? ticked : r.Item.AssetId == _current, hot = i == _hover;
            if (on || hot) ctx.FillRectangle(on ? Chosen : Hover, new Rect(0, y, w, High));
            else ctx.FillRectangle(Line0, new Rect(0, y + High - 1, w, 1));
            ctx.FillRectangle(r.Skin.RarityBrush, new Rect(0, y + 6, 3, High - 13));
            if (_selecting)
            {
                var box = new Rect(12.5, y + Math.Round((High - BoxSize) / 2) - 0.5, BoxSize - 1, BoxSize - 1);
                ctx.DrawRectangle(ticked ? BoxOn : BoxBack, ticked ? null : BoxEdge, box, 3, 3);
                if (ticked) using (ctx.PushTransform(Matrix.CreateTranslation(box.X + 0.5, box.Y + 0.5))) ctx.DrawGeometry(null, BoxMark, Mark);
            }
            if (Find(r.Skin.IconPath, false) is { } b) Put(ctx, b, new Rect(10 + shift, y + (High - PictureHeight) / 2 - 1, PictureWidth, PictureHeight));

            bool third = r.Small.Count > 0 || r.Tag.Length > 0;
            double top = y + (third ? 5 : 13), room = w - Left - 10;
            Line(r.Skin.Name, 13, on || hot ? White : Name, room).Draw(ctx, new Point(Left, top));
            Line(r.Under, 11, Soft, room).Draw(ctx, new Point(Left, top + 17));
            if (!third) continue;
            double x = Left;
            foreach (var s in r.Small)
            {
                if (Find(s, true) is { } small) Put(ctx, small, new Rect(x, y + High - SmallSize - 5, SmallSize * 4 / 3, SmallSize));
                x += SmallSize * 4 / 3 + 1;
            }
            if (r.Tag.Length > 0 && w - 10 - x > 24) Line($"“{r.Tag}”", 11, TagText, w - 10 - x - 4).Draw(ctx, new Point(x + (r.Small.Count > 0 ? 4 : 0), y + High - SmallSize - 4));
        }
        if (IsFocused && _cursor >= 0) ctx.DrawRectangle(null, Ring, new Rect(0.5, _cursor * High + 0.5, w - 1, High - 2));
    }

    static void Put(DrawingContext ctx, Bitmap b, Rect box)
    {
        double k = Math.Min(box.Width / b.Size.Width, box.Height / b.Size.Height), w = b.Size.Width * k, h = b.Size.Height * k;
        ctx.DrawImage(b, new Rect(b.Size), new Rect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h));
    }

    Bitmap? Find(string path, bool small)
    {
        if (_pictures.TryGetValue((path, small), out var b)) return b;
        _pictures[(path, small)] = null;
        _ = Load();
        return _pictures[(path, small)];

        async Task Load()
        {
            if (Picture == null) return;
            var (w, h) = small ? (SmallSize * 4 / 3, SmallSize) : (PictureWidth, PictureHeight);
            var reading = Picture(path, (int)Math.Ceiling(w * Scale), (int)Math.Ceiling(h * Scale));
            bool later = !reading.IsCompleted;
            if (await reading is not { } p) return;
            _pictures[(path, small)] = p;
            if (later) InvalidateVisual();          // (see NavList)
        }
    }

    // ------------------------------------------------------------------ mouse and keys

    protected override void Point(Point? p)
    {
        int i = p is { } at ? At(at) : -1;
        if (i == _hover) return;
        _hover = i;
        Cursor = i >= 0 ? Hand : Arrow;
        Tip(i >= 0 ? _rows[i].Tip : null);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || At(e.GetPosition(this)) is not (>= 0 and var i)) return;
        Focus();
        _cursor = i;
        e.Handled = true;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta), range = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_selecting || ctrl || range)
        {
            Selecting = true;
            TickAt(i, range);
        }
        else if (e.ClickCount == 1) Picked?.Invoke(_rows[i]);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_rows.Count == 0) return;
        if (e.Key == Key.A && (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta))
        {
            Selecting = e.Handled = true;
            Tick(_rows.Select(r => r.Item.AssetId), true);
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        int page = Math.Max(1, (int)(ViewHeight / High) - 1);
        switch (e.Key)
        {
            case Key.Down: Go(_cursor + 1); break;
            case Key.Up: Go(_cursor - 1); break;
            case Key.PageDown: Go(_cursor + page); break;
            case Key.PageUp: Go(_cursor - page); break;
            case Key.Home: Go(0); break;
            case Key.End: Go(_rows.Count - 1); break;
            case Key.Enter or Key.Space when _selecting && _cursor >= 0: TickAt(_cursor, false); break;
            case Key.Enter when _cursor >= 0: Picked?.Invoke(_rows[_cursor]); break;
            case Key.Escape when _selecting: Selecting = false; break;
            default: return;
        }
        e.Handled = true;

        void Go(int to)
        {
            _cursor = Math.Clamp(to, 0, _rows.Count - 1);
            Show(_cursor * High, (_cursor + 1) * High);
            InvalidateVisual();
        }
    }

    /// <summary>Puts the keyboard's place on the first item.</summary>
    public void Enter()
    {
        if (_rows.Count == 0) return;
        Focus(NavigationMethod.Directional);
        _cursor = 0;
        ScrollTop = 0;
        InvalidateVisual();
    }

    public Point TestPoint(int i) => new(150, (i + 0.5) * High);
}
