using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio;

/// <summary>The textures in the user's folder, day by day: opened by the weekly question or from the menu. Whatever isn't deleted here stays.</summary>
public partial class TexturesWindow : Window
{
    readonly MainWindow? _main;
    readonly List<(CheckBox Box, TextureDay Day)> _rows = [];

    public TexturesWindow() : this(null, [], false) { }

    public TexturesWindow(MainWindow? main, List<TextureDay> days, bool asked)
    {
        _main = main;
        InitializeComponent();
        Ui.UiScale.Attach(this);
        KeepButton.Content = asked ? "Keep All" : "Close";
        AskBox.IsChecked = main?.AskTextures != false;
        AskBox.IsCheckedChanged += (_, _) => { if (_main != null) _main.AskTextures = AskBox.IsChecked == true; };
        KeepButton.Click += (_, _) => Close();
        OpenButton.Click += async (_, _) => { if (_main != null) await _main.OpenTextureFolder(); };
        DeleteButton.Click += async (_, _) => await DeleteSelected();
        Fill(days, asked);
    }

    void Fill(List<TextureDay> days, bool asked)
    {
        _rows.Clear();
        Days.Children.Clear();
        Question.Text = days.Count == 0 ? "No saved textures" : asked ? "Do you want to keep these textures?" : "Saved textures";
        Summary.Text = days.Count == 0 ? "Textures of the next items you send to Blender are saved here."
            : $"{SavedTextures.Size(days.Sum(d => d.Bytes))} in {_main?.TextureFolder}";
        foreach (var d in days)
        {
            var box = new CheckBox { Content = d.Day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center };
            var what = new TextBlock { Text = string.Join(", ", d.Items), Classes = { "muted" }, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0) };
            var size = new TextBlock { Text = $"{d.Files.Count:N0} files, {SavedTextures.Size(d.Bytes)}", Classes = { "soft" }, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(what, 1);
            Grid.SetColumn(size, 2);
            var row = new Grid { ColumnDefinitions = new("150,*,Auto"), Margin = new(10, 5), Background = Brushes.Transparent, Children = { box, what, size } };
            if (d.Items.Count > 0) ToolTip.SetTip(row, string.Join("\n", d.Items.Take(20)) + (d.Items.Count > 20 ? $"\nand {d.Items.Count - 20} more" : ""));
            box.IsCheckedChanged += (_, _) => Selected();
            Days.Children.Add(row);
            _rows.Add((box, d));
        }
        AskBox.IsVisible = DayList.IsVisible = days.Count > 0;
        Selected();
    }

    List<TextureDay> Chosen => _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Day).ToList();

    void Selected()
    {
        var chosen = Chosen;
        DeleteButton.IsEnabled = chosen.Count > 0;
        var projects = chosen.SelectMany(d => d.Projects).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => Path.GetFileName(p)).ToList();
        Warning.IsVisible = projects.Count > 0;
        Warning.Text = projects.Count == 0 ? ""
            : $"{string.Join(", ", projects.Take(4))}{(projects.Count > 4 ? $" and {projects.Count - 4} more" : "")} {(projects.Count == 1 ? "uses" : "use")} these textures. "
              + $"Without them {(projects.Count == 1 ? "it turns" : "they turn")} pink until you click Repair Textures in the add-on.";
    }

    async Task DeleteSelected()
    {
        if (_main == null || Chosen is not { Count: > 0 } chosen) return;
        DeleteButton.IsEnabled = false;
        Fill(await _main.DeleteTextures(chosen), false);
        KeepButton.Content = "Close";
    }

    // for the self-test
    public void TestTick(int row, bool on = true) => _rows[row].Box.IsChecked = on;
    public Task TestDelete() => DeleteSelected();
    public int TestRows => _rows.Count;
}
