using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using D2RExtractor.Models;
using D2RExtractor.Services;

namespace D2RExtractor.Views;

/// <summary>One changed file. "Replaced" rather than "updated", since the run itself was an update.</summary>
public sealed record ChangeRow(ChangeKind Kind, string RelPath, long Size)
{
    public bool IsAdded => Kind == ChangeKind.Added;
    public bool IsRemoved => Kind == ChangeKind.Removed;
    public string Label => IsAdded ? "Added" : IsRemoved ? "Removed" : "Replaced";
    public string SizeLabel => Bytes(Size);

    internal static string Bytes(long bytes)
    {
        if (bytes <= 0) return "—";
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes:N0} B" : $"{value:0.#} {units[unit]}";
    }
}

/// <summary>What the last run did to one destination.</summary>
public partial class ChangesWindow : Window
{
    private readonly ExtractionTarget _target = new();
    private readonly List<ChangeRow> _all = [];

    public ChangesWindow() => InitializeComponent();

    public ChangesWindow(ExtractionTarget target) : this()
    {
        _target = target;
        Heading.Text = $"Last run — {target.DisplayName}";
        Load();
    }

    private void Load()
    {
        if (ManifestService.LoadRunRecord(_target) is not { } record)
        {
            Summary.Text = "Nothing has been extracted to this destination yet, or it was extracted by a version older than 1.1.8, " +
                           "which kept no record of what it changed.";
            ShowEmpty("No run has been recorded here.\n\nRun an update and this will show what it changed.");
            return;
        }

        string when = record.RanAt.ToLocalTime().ToString("d MMM yyyy, HH:mm");
        Summary.Text = record.Kind == RunKind.Extract
            ? $"Full extraction on {when}: {record.FilesAdded:N0} files written ({ChangeRow.Bytes(record.BytesWritten)})."
            : $"Update on {when}: {record.FilesAdded:N0} added, {record.FilesUpdated:N0} replaced, {record.FilesRemoved:N0} removed, " +
              $"{record.FilesUnchanged:N0} unchanged " +
              $"({(record.BytesWritten > 0 ? ChangeRow.Bytes(record.BytesWritten) + " written" : "nothing written")}).";

        if (!record.HasChangeList)
        {
            ShowEmpty($"This was a full extraction, so all {record.FilesAdded:N0} files were written.\n\n" +
                      "Lists are kept for updates, where the point is which few files a patch touched.");
            return;
        }

        _all.AddRange(ManifestService.EnumerateChanges(_target).Select(c => new ChangeRow(c.Kind, c.RelPath, c.Size)));
        if (_all.Count == 0) ShowEmpty("That run found nothing to change. The extraction already matched the archives.");
        else ApplyFilter();
    }

    private void ShowEmpty(string message)
    {
        Empty.Text = message;
        Empty.IsVisible = true;
        Files.IsVisible = Filters.IsVisible = ExportButton.IsEnabled = false;
    }

    private void Filter_Changed(object? sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_all.Count == 0) return; // also while the window is still being built
        string text = Search.Text?.Trim() ?? "";
        var shown = _all.Where(r =>
            (r.IsAdded ? ShowAdded : r.IsRemoved ? ShowRemoved : ShowReplaced).IsChecked == true &&
            r.RelPath.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        Files.ItemsSource = shown;
        Count.Text = shown.Count == _all.Count ? $"{_all.Count:N0} file(s)" : $"{shown.Count:N0} of {_all.Count:N0} file(s)";
    }

    private async void Export_Click(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the last run's changes",
            SuggestedFileName = $"d2r-changes-{DateTime.Now:yyyy-MM-dd}.txt",
            DefaultExtension = "txt",
            FileTypeChoices = [FilePickerFileTypes.TextPlain],
        });
        if (file is null) return;

        try
        {
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(ExportText());
        }
        catch (Exception ex)
        {
            await new MessageDialogs(this).AlertAsync("Save failed", $"Could not save the file: {ex.Message}");
        }
    }

    /// <summary>Everything, not only what the filter shows: nobody will remember the filter later.</summary>
    internal string ExportText() => string.Join(Environment.NewLine,
        [Heading.Text, Summary.Text, _target.FolderPath, "", .. _all.Select(r => $"{r.Label,-9}{r.RelPath}\t{r.Size}"), ""]);

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
