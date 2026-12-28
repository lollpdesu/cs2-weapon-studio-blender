using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Threading;

namespace CS2WeaponStudio.Ui;

/// <summary>How large everything in the program's windows is (File > Settings), on top of the system's own scaling. A window hands its
/// content to Attach; menus, lists that drop down and tips take the size from what they belong to; the 3D view stays as sharp as the screen (RealSize).</summary>
public static class UiScale
{
    public static readonly int[] Steps = [70, 80, 90, 100, 110, 120, 130, 140, 150, 175, 200];
    public static double Value { get; private set; } = 1;
    public static event Action? Changed;

    // every popup, also the ones the framework makes for menus and tips: they have their content before they open
    static UiScale() => Popup.ChildProperty.Changed.AddClassHandler<Popup>((p, _) => p.InheritsTransform = true);

    public static void Set(int percent)
    {
        double v = Math.Clamp(percent, Steps[0], Steps[^1]) / 100.0;
        if (v == Value) return;
        Value = v;
        Changed?.Invoke();
    }

    /// <summary>The largest step with which a window of this size still fits the screen.</summary>
    public static int Largest(Screen? screen, double width, double height)
    {
        if (screen is not { Scaling: > 0, WorkingArea: { Width: > 0, Height: > 0 } area }) return Steps[^1];
        const double titleBar = 32;
        double most = Math.Min(area.Width / screen.Scaling / width, (area.Height / screen.Scaling - titleBar) / height) * 100;
        return Steps.LastOrDefault(s => s <= Math.Max(100, most), 100);
    }

    /// <summary>A window that grew over the right or lower edge of its screen moves back.</summary>
    static void KeepOnScreen(Window w)
    {
        if (!w.IsVisible || w.WindowState != WindowState.Normal || w.FrameSize is not { } size || w.Screens.ScreenFromWindow(w) is not { } screen) return;
        var (area, at) = (screen.WorkingArea, w.Position);
        int x = Math.Max(area.X, Math.Min(at.X, area.Right - (int)(size.Width * screen.Scaling))), y = Math.Max(area.Y, Math.Min(at.Y, area.Bottom - (int)(size.Height * screen.Scaling)));
        if (at.X + (int)(size.Width * screen.Scaling) > area.Right && x != at.X || at.Y + (int)(size.Height * screen.Scaling) > area.Bottom && y != at.Y) w.Position = new PixelPoint(x, y);
    }

    /// <summary>The window's content follows the size, and so do the sizes the window was made with. free: the user makes it as large as they
    /// like, only the smallest size follows.</summary>
    public static void Attach(Window w, bool free = false)
    {
        var inner = (Control)w.Content!;
        w.Content = null;
        var hold = new LayoutTransformControl { Child = inner };
        w.Content = hold;
        double width = w.Width, height = w.Height, minWidth = w.MinWidth, minHeight = w.MinHeight;
        void Fit()
        {
            hold.LayoutTransform = Value == 1 ? null : new ImmutableTransform(Matrix.CreateScale(Value, Value));
            (w.MinWidth, w.MinHeight) = (minWidth * Value, minHeight * Value);
            if (!free)
            {
                w.Width = width * Value;
                if (w.SizeToContent == SizeToContent.Manual) w.Height = height * Value;
            }
            else if (w.WindowState == WindowState.Normal) (w.Width, w.Height) = (Math.Max(w.Width, w.MinWidth), Math.Max(w.Height, w.MinHeight));
            if (w.IsVisible) Dispatcher.UIThread.Post(() => KeepOnScreen(w), DispatcherPriority.Background);
        }
        Fit();
        Changed += Fit;
        w.Closed += (_, _) => Changed -= Fit;
    }
}

/// <summary>Keeps the 3D view at the screen's own size inside a scaled window: it would be drawn small and then blown up otherwise.
/// The view also starts on a whole pixel, as a scaled neighbour may end between two.</summary>
public sealed class RealSize : Decorator
{
    double _scale = 1;
    Vector _shift;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UiScale.Changed += Rescaled;
        LayoutUpdated += Align;
        Rescaled();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UiScale.Changed -= Rescaled;
        LayoutUpdated -= Align;
    }

    void Rescaled()
    {
        (_scale, _shift) = (UiScale.Value, default);
        Place();
        InvalidateMeasure();
        InvalidateArrange();
    }

    void Place()
    {
        if (Child is not { } c) return;
        c.RenderTransformOrigin = RelativePoint.TopLeft;
        c.RenderTransform = _scale == 1 ? null : new ImmutableTransform(Matrix.CreateScale(1 / _scale, 1 / _scale) * Matrix.CreateTranslation(_shift));
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Child is not { } c) return default;
        c.Measure(available * _scale);
        return c.DesiredSize / _scale;
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(new Rect(size * _scale));
        return size;
    }

    void Align(object? sender, EventArgs e)
    {
        if (_scale == 1 || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } top || this.TranslatePoint(default, top) is not { } at) return;
        double s = top.RenderScaling;
        var shift = new Vector(Math.Round(at.X * s) / s - at.X, Math.Round(at.Y * s) / s - at.Y) / _scale;
        if (Math.Abs(shift.X - _shift.X) + Math.Abs(shift.Y - _shift.Y) < 1e-4) return;
        _shift = shift;
        Place();
    }
}
