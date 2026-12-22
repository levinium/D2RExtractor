using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using D2RExtractor.Models;
using D2RExtractor.Services;
using D2RExtractor.Services.Updates;

namespace D2RExtractor.Views;

public partial class MainWindow : Window
{
    private const int MaxLogLines = 2000;

    private readonly Queue<string> _logLines = new();
    private UpdateVerdict? _lastVerdict;
    private bool _closing;

    // The XAML previewer needs this one; the app and the tests pass an extractor.
    public MainWindow() : this(new CoreExtractor()) { }

    public MainWindow(IExtractor extractor)
    {
        InitializeComponent();
        Model = new MainModel(extractor, new MessageDialogs(this));
        Model.Logged += message => Dispatcher.UIThread.Post(() => AppendLog(message));
        DataContext = Model;

        VersionLabel.Text = $"v{UpdateService.CurrentVersion}";
        SponsorButton.IsVisible = SponsorLink.IsOffered;
        Model.Load();

        // Once the window is up, so a slow or hanging network cannot delay it.
        Opened += (_, _) => CheckForUpdatesInBackground();
    }

    public MainModel Model { get; }

    // ---- Installations ----

    private static D2RInstallation Row(object? sender) => (D2RInstallation)((Control)sender!).DataContext!;

    private async void Add_Click(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your D2R folder (the one containing the Data folder)",
        });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } folder) await Model.AddAsync(folder);
    }

    private async void Remove_Click(object? sender, RoutedEventArgs e) => await Model.RemoveAsync(InstallList.SelectedItem as D2RInstallation);
    private async void Primary_Click(object? sender, RoutedEventArgs e) => await Model.PrimaryActionAsync(Row(sender));
    private async void Undo_Click(object? sender, RoutedEventArgs e) => await Model.UndoAsync(Row(sender));
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Model.Cancel(Row(sender));
    private async void ExtractAll_Click(object? sender, RoutedEventArgs e) => await Model.ExtractAllAsync();
    private async void UpdateAll_Click(object? sender, RoutedEventArgs e) => await Model.UpdateAllAsync();
    private async void UndoAll_Click(object? sender, RoutedEventArgs e) => await Model.UndoAllAsync();
    private void CancelAll_Click(object? sender, RoutedEventArgs e) => Model.CancelAll();

    private async void Destinations_Click(object? sender, RoutedEventArgs e)
    {
        var install = Row(sender);
        var window = new DestinationsWindow(install);
        // On every edit rather than on close, so a crash cannot lose a destination already in use.
        window.Saved += () => { Model.Save(); Model.Refresh(install); };
        await window.ShowDialog(this);

        if (window.RequestTarget is not { } target) return;
        if (window.Request == DestinationRequest.Undo) Model.UndoOne(install, target);
        else await Model.ApplyOneAsync(install, target);
    }

    // ---- Menu ----

    private void Menu_Opening(object? sender, EventArgs e) => SettingsItem.IsEnabled = !Model.IsAnyBusy;

    private async void Settings_Click(object? sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(Model.Preferences);
        if (await window.ShowDialog<AppPreferences?>(this) is { } preferences) Model.ApplyPreferences(preferences);
    }

    private async void ChangeLog_Click(object? sender, RoutedEventArgs e) => await new ChangeLogWindow().ShowDialog(this);

    private async void Sponsor_Click(object? sender, RoutedEventArgs e)
    {
        if (SponsorLink.Template is { } template) await new SponsorWindow(template).ShowDialog(this);
    }

    // ---- App updates ----

    private async void CheckForUpdatesInBackground()
    {
        if (!UpdateService.IsAvailable || !Model.Preferences.CheckForUpdatesAutomatically) return;
        if (!UpdateSchedule.IsDue(Model.Preferences.LastUpdateCheckUtc, DateTimeOffset.UtcNow)) return;

        var verdict = await new UpdateService().CheckAsync();
        // Only an answered check counts, or a laptop that is offline each morning would never check.
        if (verdict.Outcome != UpdateOutcome.Unknown)
        {
            Model.Preferences.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            ManifestService.SavePreferences(Model.Preferences);
        }
        ShowVerdict(verdict);
    }

    private void ShowVerdict(UpdateVerdict verdict)
    {
        _lastVerdict = verdict;
        if (!verdict.IsAvailable) return;
        UpdateNoticeText.Text = $"Version {verdict.Version} is out";
        UpdateNotice.IsVisible = true;
        Model.Log($"Version {verdict.Version} is available.");
    }

    private async void UpdateNotice_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastVerdict is { } verdict) await ShowUpdateAsync(verdict);
    }

    private Task ShowUpdateAsync(UpdateVerdict verdict) =>
        new UpdateWindow(verdict, new VelopackUpdater(), () => Model.IsAnyBusy, Model.Save).ShowDialog(this);

    private async void CheckUpdates_Click(object? sender, RoutedEventArgs e)
    {
        CheckUpdatesItem.IsEnabled = false;
        try
        {
            var verdict = await new UpdateService().CheckAsync();
            ShowVerdict(verdict);
            await ShowUpdateAsync(verdict);
        }
        finally
        {
            CheckUpdatesItem.IsEnabled = true;
        }
    }

    // ---- Log ----

    private void ClearLog_Click(object? sender, RoutedEventArgs e)
    {
        _logLines.Clear();
        LogText.Text = string.Empty;
    }

    private void AppendLog(string message)
    {
        _logLines.Enqueue($"[{DateTime.Now:HH:mm:ss}] {message}");
        while (_logLines.Count > MaxLogLines) _logLines.Dequeue();
        LogText.Text = string.Join("\n", _logLines);
        // After layout, or it scrolls to where the end was before this line.
        Dispatcher.UIThread.Post(LogScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    // ---- Closing ----

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || !Model.IsAnyBusy)
        {
            Model.Save();
            return;
        }

        // The question cannot be waited for here, so stay open and close again once it is answered.
        e.Cancel = true;
        if (!await new MessageDialogs(this).ConfirmAsync("Still working",
                "An operation is in progress. Stop it and exit?\n\nFiles already written are kept, and you can resume later.",
                "Stop and exit"))
            return;

        // Let the run stop between files, so its record matches what is on disk.
        Model.CancelAll();
        await Task.WhenAny(Model.Idle, Task.Delay(TimeSpan.FromSeconds(15)));
        _closing = true;
        Close();
    }
}
