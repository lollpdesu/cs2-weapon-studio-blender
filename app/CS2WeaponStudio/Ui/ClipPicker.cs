using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CS2WeaponStudio.View3D;

namespace CS2WeaponStudio.Ui;

/// <summary>The list of an agent's animations: groups on the left, a search over all of them. It stays open while one tries them out.</summary>
public sealed class ClipPicker : Popup
{
    const string All = "All";
    static IBrush B(string c) => new SolidColorBrush(Color.Parse(c)).ToImmutable();
    static readonly IBrush Text = B("#e4e4e4"), Muted = B("#8f8f8f"), Edge = B("#161616");

    sealed record Group(string Name, int Count);

    readonly TextBox _search = new() { PlaceholderText = "Search animations", Classes = { "clearButton" }, Margin = new Thickness(8, 8, 8, 6) };
    readonly ListBox _groups = new() { Width = 148, Background = Brushes.Transparent, BorderThickness = default };
    readonly ListBox _list = new() { Background = Brushes.Transparent, BorderThickness = default };
    readonly CheckBox _others = new() { Content = "Also those made for other weapons", Margin = new Thickness(10, 4, 10, 6) };
    readonly TextBlock _none = new() { Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Text = "Nothing found", IsVisible = false };
    IReadOnlyList<WorldClip> _clips = [];
    string _group = All, _current = "";
    Action<WorldClip>? _chosen;
    bool _filling, _searching;

    public ClipPicker()
    {
        IsLightDismissEnabled = true;
        Placement = PlacementMode.TopEdgeAlignedLeft;
        ToolTip.SetTip(_others, "The menus' animations are made for one weapon each. With another one in the hands the fingers don't fit exactly");
        _groups.ItemTemplate = new FuncDataTemplate<Group>((g, _) => Row(g?.Name ?? "", g?.Count.ToString() ?? ""));
        _list.ItemTemplate = new FuncDataTemplate<WorldClip>((c, _) => Row(c?.Name ?? "", c?.Other ?? ""));
        foreach (var l in new[] { _groups, _list })
            l.ItemContainerTheme = new Avalonia.Styling.ControlTheme(typeof(ListBoxItem))
            {
                BasedOn = Application.Current!.TryGetResource(typeof(ListBoxItem), null, out var t) ? (Avalonia.Styling.ControlTheme)t! : null,
                Setters = { new Avalonia.Styling.Setter(TemplatedControl.PaddingProperty, new Thickness(10, 3)), new Avalonia.Styling.Setter(Layoutable.MinHeightProperty, 0.0) },
            };
        var body = new Grid { RowDefinitions = new("Auto,*,Auto"), ColumnDefinitions = new("Auto,*"), Width = 520, Height = 430 };
        Grid.SetColumnSpan(_search, 2);
        Grid.SetRow(_groups, 1);
        var right = new Panel { Children = { _list, _none } };
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 1);
        Grid.SetRow(_others, 2);
        Grid.SetColumnSpan(_others, 2);
        foreach (var c in new Control[] { _search, _groups, right, _others }) body.Children.Add(c);
        Child = new Border { Background = B("#2b2b2b"), BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = body, BoxShadow = BoxShadows.Parse("0 6 18 0 #80000000") };

        _search.TextChanged += (_, _) =>
        {
            // whoever begins to search means all animations, not just the group of the one that plays
            if (!_filling && !_searching && _search.Text?.Length > 0) _group = All;
            _searching = _search.Text?.Length > 0;
            Fill();
        };
        _others.IsCheckedChanged += (_, _) => Fill();
        _groups.SelectionChanged += (_, _) =>
        {
            if (_filling || _groups.SelectedItem is not Group g) return;
            _group = g.Name;
            Fill();
        };
        _list.SelectionChanged += (_, _) =>
        {
            if (_filling || _list.SelectedItem is not WorldClip c) return;
            _current = c.Name;
            _chosen?.Invoke(c);
        };
        _list.DoubleTapped += (_, _) => IsOpen = false;
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _search.Text?.Length > 0) { _search.Text = ""; e.Handled = true; }
            else if (e.Key == Key.Down && _list.ItemCount > 0) { _list.SelectedIndex = Math.Max(0, _list.SelectedIndex); _list.ContainerFromIndex(_list.SelectedIndex)?.Focus(); e.Handled = true; }
            else if (e.Key == Key.Enter && _list.ItemCount > 0) { if (_list.SelectedIndex < 0) _list.SelectedIndex = 0; IsOpen = false; e.Handled = true; }
        };
        body.KeyDown += (_, e) => { if (!e.Handled && e.Key == Key.Escape) { IsOpen = false; e.Handled = true; } };
    }

    static Control Row(string left, string right)
    {
        var g = new Grid { ColumnDefinitions = new("*,Auto") };
        g.Children.Add(new TextBlock { Text = left, Foreground = Text, TextTrimming = TextTrimming.CharacterEllipsis });
        var r = new TextBlock { Text = right, Foreground = Muted, FontSize = 11, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(r, 1);
        g.Children.Add(r);
        return g;
    }

    /// <summary>Opens at a button. current: the clip that plays, whose group is shown.</summary>
    public void Open(Control at, IReadOnlyList<WorldClip> clips, string current, bool above, Action<WorldClip> chosen)
    {
        if (IsOpen && PlacementTarget == at) { IsOpen = false; return; }
        IsOpen = false;
        PlacementTarget = at;
        Placement = above ? PlacementMode.TopEdgeAlignedLeft : PlacementMode.BottomEdgeAlignedRight;
        _chosen = null;
        _clips = clips;
        _current = current;
        var now = clips.FirstOrDefault(c => c.Name == current);
        _group = now?.Group ?? All;
        _filling = true;
        _search.Text = "";
        _searching = false;
        if (now?.Other.Length > 0) _others.IsChecked = true;
        _filling = false;
        Fill();
        _chosen = chosen;
        IsOpen = true;
        _search.Focus();
    }

    /// <summary>Other clips, for another weapon, while it is open.</summary>
    public void Update(IReadOnlyList<WorldClip> clips) { _clips = clips; if (IsOpen) Fill(); }

    void Fill()
    {
        if (_filling) return;
        _filling = true;
        var words = (_search.Text ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _others.IsVisible = _clips.Any(c => c.Other.Length > 0);
        var found = _clips.Where(c => (_others.IsChecked == true || c.Other.Length == 0) && words.All(w => c.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Group.Contains(w, StringComparison.OrdinalIgnoreCase)
            || c.Other.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var groups = new List<Group> { new(All, found.Count) };
        groups.AddRange(WorldClips.Groups.Concat(PetClips.Groups).Distinct().Select(g => new Group(g, found.Count(c => c.Group == g))).Where(g => g.Count > 0));
        // everything that fits, or a group of it
        if (groups.All(g => g.Name != _group)) _group = All;
        _groups.ItemsSource = groups;
        _groups.SelectedItem = groups.First(g => g.Name == _group);
        var shown = found.Where(c => _group == All || c.Group == _group).ToList();
        _list.ItemsSource = shown;
        var at = shown.FindIndex(c => c.Name == _current);
        _list.SelectedIndex = at;
        if (at >= 0) _list.ScrollIntoView(at);
        _none.IsVisible = shown.Count == 0;
        _filling = false;
    }

    // for the self-test
    public int TestShown => _list.ItemCount;
    public void TestSearch(string text) { _search.Text = text; Fill(); }
    public void TestOthers(bool on) { _others.IsChecked = on; Fill(); }
    public void TestPick(int i) => _list.SelectedIndex = i;
}
