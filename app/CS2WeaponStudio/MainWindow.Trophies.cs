using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using CS2WeaponStudio.Game;

namespace CS2WeaponStudio;

/// <summary>The text on a trophy: the game prints the event, the teams and the champions' players on those since 2024. Each line can be changed.</summary>
public partial class MainWindow
{
    readonly List<TextBox> _trophyLines = [];
    Button? _trophyReset;
    int _trophyOf;                      // the trophy whose lines the fields show
    string[] _trophyShown = [];         // what the view and Blender get
    bool _fillingTrophy;

    Trophy? TrophyHere => _selected?.Skin is { IsTrophy: true } s ? _catalog?.Trophies.GetValueOrDefault(s.DefIndex) : null;

    /// <summary>The changed text of the trophy in the editor; empty when it is the trophy's own.</summary>
    string[] TrophyWords => TrophyHere is { Lines.Length: > 0 } t && _trophyOf == t.Id && !_trophyShown.SequenceEqual(t.Lines) ? _trophyShown : [];

    void ShowTrophyRows()
    {
        var t = TrophyHere;
        TrophyRows.IsVisible = t is { Lines.Length: > 0 };
        if (!TrophyRows.IsVisible || _trophyOf == t!.Id) return;
        _trophyOf = t.Id;
        TrophyRows.Children.Clear();
        _trophyLines.Clear();
        foreach (var name in t.Fields)
        {
            var row = new Grid { Classes = { "field" }, ColumnDefinitions = new("80,*") };
            var box = new TextBox { Width = 172, MaxLength = 100, HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetColumn(box, 1);
            row.Children.Add(new TextBlock { Text = name, Classes = { "label" } });
            row.Children.Add(box);
            box.LostFocus += (_, _) => TrophyEdited();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TrophyEdited(); e.Handled = true; } };
            _trophyLines.Add(box);
            TrophyRows.Children.Add(row);
        }
        _trophyReset = new Button { Content = "Reset text" };
        ToolTip.SetTip(_trophyReset, "The text this trophy has in the game");
        _trophyReset.Click += (_, _) => SetTrophyText([]);
        var last = new Grid { Classes = { "field" }, ColumnDefinitions = new("80,*") };
        Grid.SetColumn(_trophyReset, 1);
        last.Children.Add(_trophyReset);
        TrophyRows.Children.Add(last);
        SetTrophyText([]);
    }

    /// <summary>Puts lines into the fields and on the trophy; none: its own.</summary>
    void SetTrophyText(string[] lines)
    {
        if (TrophyHere is not { Lines.Length: > 0 } t || _trophyOf != t.Id) return;
        _fillingTrophy = true;
        for (int i = 0; i < _trophyLines.Count; i++) _trophyLines[i].Text = i < lines.Length ? lines[i] : lines.Length > 0 ? "" : t.Lines[i];
        _fillingTrophy = false;
        TrophyEdited(true);
    }

    /// <summary>A line was finished (Enter, or a click somewhere else): the trophy prints it.</summary>
    void TrophyEdited(bool always = false)
    {
        if (_fillingTrophy || TrophyHere is not { } t || _trophyOf != t.Id) return;
        var now = _trophyLines.Select(b => (b.Text ?? "").Trim()).ToArray();
        if (!always && now.SequenceEqual(_trophyShown)) return;
        _trophyShown = now;
        _trophyReset!.IsEnabled = !now.SequenceEqual(t.Lines);
        RefreshSummary();
        SyncStage();
    }

    // for the self-tests
    public string[] TestTrophyFields => _trophyLines.Select(b => b.Text ?? "").ToArray();
    public void TestTrophyLine(int i, string text) { _trophyLines[i].Text = text; TrophyEdited(); }
}
