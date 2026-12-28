using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace CS2WeaponStudio.Ui;

/// <summary>A tile of the editor: a sticker slot, the charm, the weapon, agent or gloves of a viewmodel. It is made once and then only
/// shows something else: new controls for every item would cost the 3D view several pictures.</summary>
public sealed class TileView : Border
{
    static IBrush B(string c) => new SolidColorBrush(Color.Parse(c)).ToImmutable();
    static readonly IBrush Bright = B("#f0f0f0"), Muted = B("#b2b2b2"), Dim = B("#7c7c7c"), NameText = B("#e4e4e4");

    protected override Type StyleKeyOverride => typeof(Border);

    readonly TextBlock _title = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _clear = new() { Classes = { "flat" }, Content = "×", FontSize = 13, Padding = new Thickness(5, 0), Height = 18, IsVisible = false };
    internal Avalonia.Media.IImage? Shown => _picture.IsVisible ? _picture.Source : null;
    readonly Image _picture = new() { Stretch = Stretch.Uniform, Margin = new Thickness(10, 2, 10, 0), IsVisible = false };
    readonly TextBlock _empty = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 110 };
    readonly TextBlock _name = new() { Foreground = NameText, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
    object? _shown;

    public event Action? Clicked;
    public event Action? Cleared;
    /// <summary>What a double click does. With one, a click waits a moment to see whether a second one follows (see Clicked).</summary>
    public Action? Doubled { get; set; }

    /// <param name="bottom">Fields under the name; their visibility is up to whoever shows the tile.</param>
    public TileView(Control? bottom = null)
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(7, 3, 2, 0), Height = 18 };
        head.Children.Add(_title);
        Grid.SetColumn(_clear, 1);
        head.Children.Add(_clear);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        body.Children.Add(head);
        Grid.SetRow(_picture, 1);
        Grid.SetRow(_empty, 1);
        Grid.SetRow(_name, 2);
        body.Children.Add(_picture);
        body.Children.Add(_empty);
        body.Children.Add(_name);
        if (bottom != null)
        {
            bottom.Margin = new Thickness(6, 0, 6, 6);
            Grid.SetRow(bottom, 3);
            body.Children.Add(bottom);
        }
        Bottom = bottom;
        Child = body;
        Classes.Add("tile");
        ToolTip.SetTip(_clear, "Remove");
        _clear.Click += (_, e) => { e.Handled = true; Cleared?.Invoke(); };
        Tapped += (_, e) => { if (!OnButton(e)) Clicked?.Invoke(); };
        DoubleTapped += (_, e) => { if (!OnButton(e)) Doubled?.Invoke(); };
    }

    public Control? Bottom { get; }

    bool OnButton(TappedEventArgs e) => e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is { } b && this.IsVisualAncestorOf(b);

    /// <summary>card null: the tile is empty and says so. picture: reads the card's picture; version: another one means another picture of
    /// the same card (Perfect World, another screen).</summary>
    public void Show(string title, Card? card, bool active, string empty, string tip, Func<Image, Card, Task> picture, object version)
    {
        bool full = card != null;
        _title.Text = title;
        _title.Foreground = active ? Bright : Muted;
        _clear.IsVisible = _picture.IsVisible = _name.IsVisible = full;
        _empty.IsVisible = !full;
        _empty.Text = empty;
        _empty.Foreground = active ? Bright : Dim;
        if (card != null)
        {
            _name.Text = card.Name;
            _name.Margin = new Thickness(7, 2, 7, Bottom is { IsVisible: true } ? 3 : 7);
        }
        Classes.Set("empty", !full);
        Classes.Set("active", active);
        ToolTip.SetTip(this, tip);
        var shows = (card, version);
        if (Equals(_shown, shows)) return;
        _shown = shows;
        if (card != null) _ = picture(_picture, card);
    }
}
