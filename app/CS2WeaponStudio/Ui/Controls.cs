using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Globalization;

namespace CS2WeaponStudio.Ui;

/// <summary>Line icons on a 24 x 24 grid, drawn with round caps (stroke 2 at 24 px).</summary>
public static class Icons
{
    static Geometry G(string d) => StreamGeometry.Parse(d);

    public static readonly Geometry Search = G("M18,11 A7,7 0 1 1 4,11 A7,7 0 1 1 18,11 Z M20.5,20.5 L16,16");
    public static readonly Geometry Close = G("M6,6 L18,18 M18,6 L6,18");
    public static readonly Geometry Plus = G("M12,5 L12,19 M5,12 L19,12");
    public static readonly Geometry ChevronDown = G("M6,9 L12,15 L18,9");
    public static readonly Geometry ChevronUp = G("M6,15 L12,9 L18,15");
    public static readonly Geometry ChevronLeft = G("M15,6 L9,12 L15,18");
    public static readonly Geometry ChevronRight = G("M9,6 L15,12 L9,18");
    public static readonly Geometry Check = G("M5,12.5 L10,17.5 L19,7");
    public static readonly Geometry Lock = G("M7,11 L17,11 Q19,11 19,13 L19,19 Q19,21 17,21 L7,21 Q5,21 5,19 L5,13 Q5,11 7,11 Z M8,11 L8,7.5 A4,4 0 0 1 16,7.5 L16,11");
    public static readonly Geometry Unlock = G("M7,11 L17,11 Q19,11 19,13 L19,19 Q19,21 17,21 L7,21 Q5,21 5,19 L5,13 Q5,11 7,11 Z M8,11 L8,7.5 A4,4 0 0 1 15.6,5.8");
    public static readonly Geometry Link = G("M10,14 A4.5,4.5 0 0 0 16.4,14.4 L19.2,11.6 A4.5,4.5 0 0 0 12.8,5.2 L11.6,6.4 M14,10 A4.5,4.5 0 0 0 7.6,9.6 L4.8,12.4 A4.5,4.5 0 0 0 11.2,18.8 L12.4,17.6");
    public static readonly Geometry Settings = G("M4,7 L12,7 M16,7 L20,7 M16,7 A2,2 0 1 1 12,7 A2,2 0 1 1 16,7 M4,12 L6,12 M10,12 L20,12 M10,12 A2,2 0 1 1 6,12 A2,2 0 1 1 10,12 M4,17 L14,17 M18,17 L20,17 M18,17 A2,2 0 1 1 14,17 A2,2 0 1 1 18,17");
    public static readonly Geometry Send = G("M5,12 L19,12 M13,6 L19,12 L13,18");
    public static readonly Geometry Dice = G("M7,4 L17,4 Q20,4 20,7 L20,17 Q20,20 17,20 L7,20 Q4,20 4,17 L4,7 Q4,4 7,4 Z M8.5,8.5 L8.51,8.5 M15.5,8.5 L15.51,8.5 M12,12 L12.01,12 M8.5,15.5 L8.51,15.5 M15.5,15.5 L15.51,15.5");
    public static readonly Geometry Clock = G("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M12,7 L12,12 L15.5,14");
    public static readonly Geometry Alert = G("M12,3.5 L21.5,20 L2.5,20 Z M12,10 L12,14 M12,17 L12.01,17");
    public static readonly Geometry Info = G("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M12,11 L12,16.5 M12,7.8 L12.01,7.8");
    public static readonly Geometry Cube = G("M12,3 L20,7.5 L20,16.5 L12,21 L4,16.5 L4,7.5 Z M4,7.5 L12,12 L20,7.5 M12,12 L12,21");
    public static readonly Geometry Globe = G("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M3.5,12 L20.5,12 M12,3 Q16.5,7.5 16.5,12 Q16.5,16.5 12,21 Q7.5,16.5 7.5,12 Q7.5,7.5 12,3");
    public static readonly Geometry Folder = G("M3,7 Q3,5 5,5 L9,5 L11,7 L19,7 Q21,7 21,9 L21,17 Q21,19 19,19 L5,19 Q3,19 3,17 Z");
    public static readonly Geometry External = G("M14,4 L20,4 L20,10 M20,4 L11,13 M18,14 L18,18 Q18,20 16,20 L6,20 Q4,20 4,18 L4,8 Q4,6 6,6 L10,6");
    public static readonly Geometry Refresh = G("M20,12 A8,8 0 1 1 17.66,6.34 M20,4 L20,9 L15,9");
    public static readonly Geometry Grid = G("M4,4 L10,4 L10,10 L4,10 Z M14,4 L20,4 L20,10 L14,10 Z M4,14 L10,14 L10,20 L4,20 Z M14,14 L20,14 L20,20 L14,20 Z");
    public static readonly Geometry User = G("M16,8 A4,4 0 1 1 8,8 A4,4 0 1 1 16,8 Z M4.5,20 Q5.5,14.5 12,14.5 Q18.5,14.5 19.5,20");
    public static readonly Geometry Sticker = G("M5,4 L19,4 Q20,4 20,5 L20,13 L13,20 L5,20 Q4,20 4,19 L4,5 Q4,4 5,4 Z M20,13 L15,13 Q13,13 13,15 L13,20");
    public static readonly Geometry TriRight = G("M9,6 L17,12 L9,18 Z");
    public static readonly Geometry TriDown = G("M6,9 L18,9 L12,17 Z");
    public static readonly Geometry Play = G("M8,5 L19,12 L8,19 Z");
    public static readonly Geometry Pause = G("M8,5 L8,19 M16,5 L16,19");
    public static readonly Geometry Sliders = G("M6,4 L6,20 M12,4 L12,20 M18,4 L18,20 M4,15 L8,15 M10,8 L14,8 M16,13 L20,13");
}

/// <summary>A line icon (see <see cref="Icons"/>) in the current text colour.</summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();
    public static readonly StyledProperty<double> StrokeProperty = AvaloniaProperty.Register<Icon, double>(nameof(Stroke), 2.0);
    public static readonly StyledProperty<bool> FilledProperty = AvaloniaProperty.Register<Icon, bool>(nameof(Filled));

    static Icon()
    {
        AffectsRender<Icon>(DataProperty, ForegroundProperty, StrokeProperty, FilledProperty);
    }

    /// <summary>Filled shapes (the disclosure triangles) instead of lines.</summary>
    public bool Filled { get => GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    public Icon()
    {
        Width = 16;
        Height = 16;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        if (Data is null || Foreground is null) return;
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var s = size / 24.0;
        var m = Matrix.CreateScale(s, s) * Matrix.CreateTranslation((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
        using (ctx.PushTransform(m))
        {
            if (Filled) ctx.DrawGeometry(Foreground, null, Data);
            else ctx.DrawGeometry(null, new Pen(Foreground, Stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Data);
        }
    }
}

/// <summary>A row of options of which one is on, e.g. "Original,CS2,Legacy".</summary>
public sealed class Segmented : Border
{
    public static readonly StyledProperty<string> OptionsProperty = AvaloniaProperty.Register<Segmented, string>(nameof(Options), "");
    public static readonly StyledProperty<int> SelectedIndexProperty = AvaloniaProperty.Register<Segmented, int>(nameof(SelectedIndex));
    public static readonly StyledProperty<string> TipsProperty = AvaloniaProperty.Register<Segmented, string>(nameof(Tips), "");

    readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal };

    public Segmented()
    {
        Classes.Add("segmented");
        Child = _panel;
    }

    public string Options { get => GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    /// <summary>Tooltips, separated by "|" in the order of the options.</summary>
    public string Tips { get => GetValue(TipsProperty); set => SetValue(TipsProperty, value); }

    public event EventHandler? SelectionChanged;
    /// <summary>The option that is already on was clicked again.</summary>
    public event EventHandler? Reselected;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OptionsProperty || change.Property == TipsProperty) Rebuild();
        else if (change.Property == SelectedIndexProperty)
        {
            Sync();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    void Rebuild()
    {
        _panel.Children.Clear();
        var opts = Options.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var tips = Tips.Split('|');
        for (int i = 0; i < opts.Length; i++)
        {
            int idx = i;
            var b = new ToggleButton { Content = opts[i].Trim(), Classes = { "seg" } };
            if (!Classes.Contains("tabs"))
                b.CornerRadius = opts.Length == 1 ? new CornerRadius(3) : i == 0 ? new CornerRadius(3, 0, 0, 3)
                    : i == opts.Length - 1 ? new CornerRadius(0, 3, 3, 0) : new CornerRadius(0);
            if (i < tips.Length && tips[i].Length > 0) ToolTip.SetTip(b, tips[i]);
            b.Click += (_, _) =>
            {
                if (SelectedIndex == idx) { Sync(); Reselected?.Invoke(this, EventArgs.Empty); }
                else SelectedIndex = idx;
            };
            _panel.Children.Add(b);
        }
        Sync();
    }

    void Sync()
    {
        for (int i = 0; i < _panel.Children.Count; i++)
            ((ToggleButton)_panel.Children[i]).IsChecked = i == SelectedIndex;
    }
}

/// <summary>The wear scale under the wear slider: the five exteriors in grays from light (Factory New) to dark
/// (Battle-Scarred); outside the skin's float range the scale is dimmed.</summary>
public sealed class WearBar : Control
{
    public static readonly StyledProperty<double> RangeMinProperty = AvaloniaProperty.Register<WearBar, double>(nameof(RangeMin));
    public static readonly StyledProperty<double> RangeMaxProperty = AvaloniaProperty.Register<WearBar, double>(nameof(RangeMax), 1.0);

    public static readonly (double From, double To, string Name)[] Exteriors =
        [(0.0, 0.07, "FN"), (0.07, 0.15, "MW"), (0.15, 0.38, "FT"), (0.38, 0.45, "WW"), (0.45, 1.0, "BS")];
    static readonly Color[] Shades = [Color.Parse("#d9d9d9"), Color.Parse("#b3b3b3"), Color.Parse("#8a8a8a"), Color.Parse("#696969"), Color.Parse("#4d4d4d")];

    static WearBar()
    {
        AffectsRender<WearBar>(RangeMinProperty, RangeMaxProperty);
    }

    public double RangeMin { get => GetValue(RangeMinProperty); set => SetValue(RangeMinProperty, value); }
    public double RangeMax { get => GetValue(RangeMaxProperty); set => SetValue(RangeMaxProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Math.Min(6, Bounds.Height), y = (Bounds.Height - h) / 2;
        if (w <= 0) return;
        for (int i = 0; i < Exteriors.Length; i++)
        {
            var (a, b, _) = Exteriors[i];
            // split the exterior at the range's ends: inside full, outside dimmed
            foreach (var (from, to, inside) in Pieces(a, b))
            {
                double x0 = from * w + (from == a && i > 0 ? 1 : 0), x1 = to * w;
                if (x1 - x0 < 0.5) continue;
                var c = Shades[i];
                var brush = new SolidColorBrush(c, inside ? 1.0 : 0.18);
                ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(x0, y, x1 - x0, h),
                    i == 0 && from == a ? 3 : 0, i == Exteriors.Length - 1 && to == b ? 3 : 0,
                    i == Exteriors.Length - 1 && to == b ? 3 : 0, i == 0 && from == a ? 3 : 0));
            }
        }
    }

    IEnumerable<(double, double, bool)> Pieces(double a, double b)
    {
        double lo = RangeMin, hi = RangeMax;
        if (b <= lo || a >= hi) { yield return (a, b, false); yield break; }
        if (a < lo) yield return (a, lo, false);
        yield return (Math.Max(a, lo), Math.Min(b, hi), true);
        if (b > hi) yield return (hi, b, false);
    }

    public static string ExteriorOf(double wear) => wear < 0.07 ? "FN" : wear < 0.15 ? "MW" : wear < 0.38 ? "FT" : wear < 0.45 ? "WW" : "BS";
    public static string ExteriorName(double wear) => wear < 0.07 ? "Factory New" : wear < 0.15 ? "Minimal Wear"
        : wear < 0.38 ? "Field-Tested" : wear < 0.45 ? "Well-Worn" : "Battle-Scarred";
}

/// <summary>A number field as Blender draws them: the value fills the field from the left, the label sits on the left and the
/// number on the right. Drag to change it, double-click to type it. For the wear it shows the five exteriors and dims what lies
/// outside the skin's float range; Locked keeps the value inside that range.</summary>
public sealed class NumberField : Control, Avalonia.Rendering.ICustomHitTest
{
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<NumberField, double>(nameof(Minimum));
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<NumberField, double>(nameof(Maximum), 1.0);
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<NumberField, double>(nameof(Value));
    public static readonly StyledProperty<double> StepProperty = AvaloniaProperty.Register<NumberField, double>(nameof(Step));
    public static readonly StyledProperty<double> RangeMinProperty = AvaloniaProperty.Register<NumberField, double>(nameof(RangeMin));
    public static readonly StyledProperty<double> RangeMaxProperty = AvaloniaProperty.Register<NumberField, double>(nameof(RangeMax), 1.0);
    public static readonly StyledProperty<bool> LockedProperty = AvaloniaProperty.Register<NumberField, bool>(nameof(Locked));
    public static readonly StyledProperty<bool> BandsProperty = AvaloniaProperty.Register<NumberField, bool>(nameof(Bands));
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<NumberField, string>(nameof(Label), "");
    public static readonly StyledProperty<string> FormatProperty = AvaloniaProperty.Register<NumberField, string>(nameof(Format), "0.00");
    public static readonly StyledProperty<string> SuffixProperty = AvaloniaProperty.Register<NumberField, string>(nameof(Suffix), "");

    static readonly IBrush FieldBrush = new SolidColorBrush(Color.Parse("#1d1d1d"));
    static readonly IBrush FieldHover = new SolidColorBrush(Color.Parse("#232323"));
    static readonly IBrush FillBrush = new SolidColorBrush(Color.Parse("#585858"));
    static readonly IBrush OutsideBrush = new SolidColorBrush(Colors.Black, 0.32);
    static readonly IBrush TickBrush = new SolidColorBrush(Color.Parse("#8a8a8a"));
    static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#b8b8b8"));
    static readonly IBrush ValueBrush = new SolidColorBrush(Color.Parse("#f0f0f0"));

    readonly TextBox _edit = new() { IsVisible = false, MinHeight = 0, Padding = new Thickness(6, 0), VerticalContentAlignment = VerticalAlignment.Center };
    bool _dragging, _moved, _syncing;
    double _fromX, _fromValue;
    static NumberField? _typing;

    /// <summary>Dragging changes the value step by step (Shift: ten times finer) instead of jumping to the pointer, and one click types.</summary>
    public bool Relative { get; set; }
    /// <summary>The value is a multiple of this (0: any). 1 for whole numbers.</summary>
    public double Snap { get; set; }
    /// <summary>What is being typed in a field counts from now on.</summary>
    public static void Finish() => _typing?.Commit();
    /// <summary>A click beside the field that is being typed in ends the typing, also where nothing takes the focus.</summary>
    public static void ClickedOn(Visual? at) { if (_typing is { } f && (at == null || at != f && !f.IsVisualAncestorOf(at))) f.Commit(); }
    /// <summary>The value is being dragged or typed right now.</summary>
    public bool Busy => _dragging || _edit.IsVisible;

    static NumberField()
    {
        AffectsRender<NumberField>(MinimumProperty, MaximumProperty, ValueProperty, RangeMinProperty, RangeMaxProperty, BandsProperty,
            LabelProperty, FormatProperty, SuffixProperty, LockedProperty);
    }

    public NumberField()
    {
        Height = 22;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        LogicalChildren.Add(_edit);
        VisualChildren.Add(_edit);
        _edit.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndEdit(); e.Handled = true; }
            else if (e.Key == Key.Tab) { Commit(); Neighbour(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1)?.BeginEdit(); e.Handled = true; }
            else if (e.Key is Key.Up or Key.Down)
            {
                // up and down count: one unit of the last digit, ten with Shift
                int dot = Format.IndexOf('.');
                double unit = Math.Pow(10, dot < 0 ? 0 : dot + 1 - Format.Length) * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1);
                Value = Coerce((Read() ?? Value) + (e.Key == Key.Up ? unit : -unit));
                Write();
                e.Handled = true;
            }
        };
        _edit.LostFocus += (_, _) => { if (_edit.IsVisible) Commit(); };
    }

    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    /// <summary>Values snap to multiples of this (0: no snapping).</summary>
    public double Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public double RangeMin { get => GetValue(RangeMinProperty); set => SetValue(RangeMinProperty, value); }
    public double RangeMax { get => GetValue(RangeMaxProperty); set => SetValue(RangeMaxProperty, value); }
    /// <summary>The value stays between RangeMin and RangeMax.</summary>
    public bool Locked { get => GetValue(LockedProperty); set => SetValue(LockedProperty, value); }
    /// <summary>Draw the five wear exteriors and dim what lies outside RangeMin..RangeMax.</summary>
    public bool Bands { get => GetValue(BandsProperty); set => SetValue(BandsProperty, value); }
    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Format { get => GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    public string Suffix { get => GetValue(SuffixProperty); set => SetValue(SuffixProperty, value); }

    public event EventHandler? ValueChanged;

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    protected override Size MeasureOverride(Size availableSize)
    {
        _edit.Measure(availableSize);
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _edit.Arrange(new Rect(finalSize));
        return finalSize;
    }

    /// <summary>A value that was dragged: in steps. What is set or typed keeps all its digits (an item's exact wear).</summary>
    double Coerce(double v) => Limit(Step > 0 && !Relative && Snap <= 0 && !double.IsNaN(v) ? Math.Round(v / Step) * Step : v);

    double Limit(double v)
    {
        if (double.IsNaN(v)) v = Minimum;
        if (Snap > 0) v = Math.Round(v / Snap) * Snap;
        v = Math.Clamp(v, Minimum, Math.Max(Minimum, Maximum));
        if (Locked) v = Math.Clamp(v, RangeMin, Math.Max(RangeMin, RangeMax));
        return v;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_syncing) return;
        if (change.Property == ValueProperty)
        {
            var c = Limit(Value);
            if (Math.Abs(c - Value) > 1e-12)
            {
                _syncing = true;
                Value = c;
                _syncing = false;
            }
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (change.Property == LockedProperty || change.Property == RangeMinProperty || change.Property == RangeMaxProperty
                 || change.Property == MinimumProperty || change.Property == MaximumProperty)
        {
            var c = Limit(Value);
            if (Math.Abs(c - Value) > 1e-12) Value = c;       // goes through the branch above
        }
    }

    double Fraction(double v) => Maximum > Minimum ? Math.Clamp((v - Minimum) / (Maximum - Minimum), 0, 1) : 0;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_edit.IsVisible || !IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount >= 2)
        {
            // the first click of the two moved the value: typing starts from what it was
            if (_moved || !Relative) Value = _fromValue;
            BeginEdit();
            e.Handled = true;
            return;
        }
        (_dragging, _moved) = (true, false);
        e.Pointer.Capture(this);
        (_fromX, _fromValue) = (e.GetPosition(this).X, Value);
        if (!Relative) SetFromX(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        var x = e.GetPosition(this).X;
        if (!Relative) { _moved = true; SetFromX(x); return; }
        if (!_moved)
        {
            if (Math.Abs(x - _fromX) < 3) return;       // a click with a shaky hand
            (_moved, _fromX) = (true, x);
        }
        double by = (x - _fromX) * Step * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 1);
        Value = Math.Clamp(_fromValue + by, Minimum, Maximum);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        if (Relative && !_moved && e.InitialPressMouseButton == MouseButton.Left) BeginEdit();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _dragging = false; }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); InvalidateVisual(); }

    void SetFromX(double x) => Value = Coerce(Minimum + Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1) * (Maximum - Minimum));

    void BeginEdit()
    {
        _edit.IsVisible = true;
        _typing = this;
        _edit.Focus();
        Write();
    }

    void Write()
    {
        _edit.Text = Value.ToString(Format, CultureInfo.InvariantCulture);
        _edit.SelectAll();
    }

    double? Read()
    {
        var text = (_edit.Text ?? "").Trim();
        if (Suffix.Trim() is { Length: > 0 } unit && text.EndsWith(unit, StringComparison.Ordinal)) text = text[..^unit.Length];
        return double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    }

    void Commit()
    {
        // what wasn't touched keeps its digits behind the last one shown
        if (Read() is { } v && _edit.Text != Value.ToString(Format, CultureInfo.InvariantCulture)) Value = Limit(v);
        EndEdit();
    }

    void EndEdit()
    {
        if (_typing == this) _typing = null;
        _edit.IsVisible = false;
        InvalidateVisual();
    }

    /// <summary>The field before or after this one in the window, for Tab.</summary>
    NumberField? Neighbour(int by)
    {
        var all = (TopLevel.GetTopLevel(this) as Visual)?.GetVisualDescendants().OfType<NumberField>().Where(f => f.IsEffectivelyVisible && f.IsEffectivelyEnabled).ToList();
        return all is { Count: > 1 } && all.IndexOf(this) is >= 0 and var i ? all[(i + by + all.Count) % all.Count] : null;
    }

    public override void Render(DrawingContext ctx)
    {
        if (_edit.IsVisible) return;
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 4 || h < 8) return;
        var box = new RoundedRect(new Rect(0, 0, w, h), 3);
        ctx.DrawRectangle(IsPointerOver && IsEnabled ? FieldHover : FieldBrush, null, box);
        using (ctx.PushClip(box))
        {
            double fx = Relative ? 0 : Fraction(Value) * w;
            ctx.DrawRectangle(FillBrush, null, new Rect(0, 0, fx, h));
            if (Bands)
            {
                // outside the skin's float range the field is dimmed; short ticks mark where the exteriors change
                double lo = Fraction(RangeMin) * w, hi = Fraction(RangeMax) * w;
                if (lo > 0) ctx.DrawRectangle(OutsideBrush, null, new Rect(0, 0, lo, h));
                if (hi < w) ctx.DrawRectangle(OutsideBrush, null, new Rect(hi, 0, w - hi, h));
                for (int i = 1; i < WearBar.Exteriors.Length; i++)
                {
                    double x = Math.Round(Fraction(WearBar.Exteriors[i].From) * w);
                    ctx.DrawRectangle(TickBrush, null, new Rect(x, h - 5, 1, 5));
                }
            }
        }
        var family = GetValue(TextElement.FontFamilyProperty);
        var size = Math.Clamp(h - 8, 8, 12);
        var typeface = new Typeface(family);
        if (Label.Length > 0)
        {
            var label = new FormattedText(Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, IsEnabled ? LabelBrush : Brushes.Gray);
            ctx.DrawText(label, new Point(8, (h - label.Height) / 2));
        }
        var text = Value.ToString(Format, CultureInfo.InvariantCulture) + Suffix;
        var val = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(family, FontStyle.Normal, FontWeight.Medium),
            size, IsEnabled ? ValueBrush : Brushes.Gray);
        ctx.DrawText(val, new Point(Label.Length > 0 ? w - val.Width - 8 : (w - val.Width) / 2, (h - val.Height) / 2));
    }
}
