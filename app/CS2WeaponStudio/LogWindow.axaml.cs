using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace CS2WeaponStudio;

/// <summary>The live log beside the program. It looks for new lines a few times a second, all at once: the 3D view doesn't notice it.</summary>
public partial class LogWindow : Window
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    long _seen;
    int _problems;
    string _said = "";
    long _saidUntil;

    public LogWindow()
    {
        InitializeComponent();
        Ui.UiScale.Attach(this);
        View.Use(Down, Across);
        ProblemsBox.IsCheckedChanged += (_, _) => { View.Clear(); _seen = 0; Look(); };
        CopyButton.Click += async (_, _) => await Copy(LiveLog.AllText(), "The whole log is in the clipboard");
        SaveButton.Click += async (_, _) => await Save();
        KeyDown += async (_, e) =>
        {
            if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || View.Picked() is not { Lines: > 0 } some) return;
            e.Handled = true;
            await Copy(some.Text, some.Lines == 1 ? "The line is in the clipboard" : $"{some.Lines} lines are in the clipboard");
        };
        _timer.Tick += (_, _) => Look();
        Opened += (_, _) => { Look(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    void Look()
    {
        if (LiveLog.Since(_seen) is { Fresh.Count: > 0 } news)
        {
            (_seen, _problems) = (news.Count, news.Problems);
            View.Add(news.Fresh.Where(l => l.Problem || ProblemsBox.IsChecked != true));
        }
        var note = Environment.TickCount64 < _saidUntil ? _said
            : $"{(_problems == 0 ? "No problems" : _problems == 1 ? "1 problem" : $"{_problems:N0} problems")} so far. Also written to {LiveLog.Clean(LiveLog.FilePath)}. Your name and Steam links are left out.";
        if (Note.Text != note) Note.Text = note;
    }

    void Say(string text) { (_said, _saidUntil) = (text, Environment.TickCount64 + 4000); Look(); }

    async Task Copy(string text, string done)
    {
        try
        {
            if (Clipboard is { } c) await c.SetTextAsync(text);
            Say(done);
        }
        catch (Exception e) { Say("The clipboard can't be used: " + e.Message); }
    }

    async Task Save()
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save the log", SuggestedFileName = $"cs2weaponstudio-log-{DateTime.Now:MM-dd-HHmm}.txt", DefaultExtension = "txt" });
            if (file == null) return;
            await using var s = await file.OpenWriteAsync();
            await using var w = new StreamWriter(s);
            await w.WriteAsync(LiveLog.AllText());
            Say("Saved as " + file.Name);
        }
        catch (Exception e) { Say("The log could not be saved: " + e.Message); }
    }
}
