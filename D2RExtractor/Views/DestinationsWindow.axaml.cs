using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using D2RExtractor.Models;

namespace D2RExtractor.Views;

public enum DestinationRequest { Apply, Undo }

/// <summary>
/// Manages where one installation gets extracted to. Running an operation is left to the main
/// window: this one records the request and closes, so it goes through the same queue as the rest.
/// </summary>
public partial class DestinationsWindow : Window
{
    private readonly D2RInstallation _install = new();
    private readonly ObservableCollection<ExtractionTarget> _targets = [];
    private readonly MessageDialogs _dialogs;

    public DestinationsWindow()
    {
        InitializeComponent();
        _dialogs = new MessageDialogs(this);
    }

    public DestinationsWindow(D2RInstallation install) : this()
    {
        _install = install;
        Heading.Text = $"Destinations — {install.Name}";
        foreach (var target in install.EffectiveTargets) Watch(target);
        Targets.ItemsSource = _targets;
        RefreshWarning();
        Closed += (_, _) => { foreach (var target in _targets) target.PropertyChanged -= OnTargetChanged; };
    }

    public DestinationRequest Request { get; private set; }

    /// <summary>The destination to act on, or null when the window was only closed.</summary>
    public ExtractionTarget? RequestTarget { get; private set; }

    /// <summary>
    /// Raised after every change. The main window does the saving, because the settings file holds
    /// every installation and this window knows only one.
    /// </summary>
    public event Action? Saved;

    private void Watch(ExtractionTarget target)
    {
        target.PropertyChanged += OnTargetChanged;
        _targets.Add(target);
    }

    private void OnTargetChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExtractionTarget.Enabled)) Commit();
    }

    private void Commit()
    {
        _install.Targets = [.. _targets];
        RefreshWarning();
        Saved?.Invoke();
    }

    private void RefreshWarning() =>
        GameFolderWarning.IsVisible = !_targets.Any(t => t.Enabled && t.IsGameFolder(_install.FolderPath));

    private static ExtractionTarget Row(object? sender) => (ExtractionTarget)((Control)sender!).DataContext!;

    private async void Add_Click(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a folder to extract into (a data folder is created inside it)",
        });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } folder) await AddAsync(folder);
    }

    internal async Task AddAsync(string folder)
    {
        if (Problem(folder) is { } problem)
        {
            await _dialogs.AlertAsync("Cannot use that folder", problem);
            return;
        }
        Watch(new ExtractionTarget { FolderPath = folder, Label = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) });
        Commit();
    }

    /// <summary>
    /// Why a folder cannot be a destination, or null. Nesting matters most: the outer one would
    /// take the inner one's files for leftovers and delete them on its next update.
    /// </summary>
    internal string? Problem(string folder)
    {
        if (DestinationPaths.Normalize(folder) is not { } full) return "That path is not valid.";
        if (!Directory.Exists(full)) return "That folder does not exist.";
        foreach (var existing in _targets)
        {
            if (DestinationPaths.AreSame(full, existing.FolderPath))
                return "That folder is already a destination for this installation.";
            if (DestinationPaths.Overlap(full, existing.FolderPath))
                return $"Destinations cannot be inside one another.\n\nThis folder and '{existing.DisplayName}' overlap, so each " +
                       "would treat the other's files as leftovers and delete them on the next update.";
        }
        return null;
    }

    private async void Remove_Click(object? sender, RoutedEventArgs e)
    {
        var target = Row(sender);
        if (_targets.Count == 1)
        {
            await _dialogs.AlertAsync("Cannot remove", "An installation needs at least one destination. Add another one first, or " +
                                                       "remove the installation itself from the main window.");
            return;
        }
        string extra = target.HasManifest
            ? "\n\nThis destination still holds extracted files. Removing it here does NOT delete them, and nothing will keep track " +
              "of them. Use Undo first if you want them gone."
            : "";
        if (!await _dialogs.ConfirmAsync("Remove destination", $"Stop extracting to:\n{target.FolderPath}{extra}", "Remove")) return;

        target.PropertyChanged -= OnTargetChanged;
        _targets.Remove(target);
        Commit();
    }

    private async void Rename_Click(object? sender, RoutedEventArgs e)
    {
        if (Targets.SelectedItem is not ExtractionTarget target)
        {
            await _dialogs.AlertAsync("Nothing selected", "Select a destination first.");
            return;
        }
        if (await new TextPromptWindow("Rename destination", "Name:", target.Label ?? "").ShowDialog<string?>(this) is not { } name) return;
        target.Label = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        Commit();
    }

    private void Apply_Click(object? sender, RoutedEventArgs e) => Finish(DestinationRequest.Apply, Row(sender));

    private async void Undo_Click(object? sender, RoutedEventArgs e)
    {
        var target = Row(sender);
        if (await _dialogs.ConfirmAsync("Undo destination",
                $"Permanently delete every file this app extracted to:\n{target.FolderPath}\n\nAnything else in that folder is left alone.",
                "Delete extracted files", danger: true))
            Finish(DestinationRequest.Undo, target);
    }

    private void Finish(DestinationRequest request, ExtractionTarget target)
    {
        Request = request;
        RequestTarget = target;
        Close();
    }

    private async void Changes_Click(object? sender, RoutedEventArgs e) => await new ChangesWindow(Row(sender)).ShowDialog(this);
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
