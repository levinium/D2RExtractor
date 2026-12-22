using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using D2RExtractor.Services;
using D2RExtractor.Services.Updates;

namespace D2RExtractor.Views;

/// <summary>What a check for updates found, and the button that installs it.</summary>
public partial class UpdateWindow : Window
{
    private readonly UpdateVerdict _verdict;
    private readonly IUpdater? _updater;
    private readonly Func<bool> _isBusy = () => false;
    private readonly Action _beforeRestart = () => { };
    private readonly string? _url;
    private CancellationTokenSource? _download;

    public UpdateWindow() => InitializeComponent();

    /// <param name="isBusy">Whether an extraction is running, which an update would cut off halfway.</param>
    /// <param name="beforeRestart">Saves what needs saving. Restarting does not close the main window normally.</param>
    public UpdateWindow(UpdateVerdict verdict, IUpdater updater, Func<bool> isBusy, Action beforeRestart) : this()
    {
        _verdict = verdict;
        _updater = updater;
        _isBusy = isBusy;
        _beforeRestart = beforeRestart;
        _url = verdict.Url ?? UpdateService.PageUrl;
        PageButton.IsVisible = Uri.TryCreate(_url, UriKind.Absolute, out _);
        InstallButton.IsVisible = verdict.IsAvailable && updater.CanInstall;
        NotesPanel.IsVisible = verdict.IsAvailable;

        switch (verdict.Outcome)
        {
            case UpdateOutcome.Available:
                Heading.Text = $"Version {verdict.Version} is available";
                Subheading.Text = $"You are running {UpdateService.CurrentVersion}." +
                    (updater.CanInstall ? "" : " This copy cannot update itself, so get the new one from the download page.");
                var notes = ReleaseNotes.ToPlainText(verdict.Notes);
                Notes.Text = notes.Length > 0 ? notes : "No release notes were published for this version.";
                if (!updater.CanInstall) PageButton.Classes.Add("primary");
                break;
            case UpdateOutcome.UpToDate:
                Heading.Text = "You are up to date";
                Subheading.Text = $"Version {UpdateService.CurrentVersion} is the latest release.";
                break;
            default:
                Heading.Text = "Could not check for updates";
                Subheading.Text = "The releases page could not be reached, or gave an answer this version does not understand. " +
                                  $"You are still running {UpdateService.CurrentVersion}.";
                break;
        }
        Closed += (_, _) => _download?.Cancel();
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        if (_updater is null || RefuseWhileBusy()) return;

        InstallButton.IsEnabled = PageButton.IsEnabled = false;
        Progress.IsVisible = true;
        CloseButton.Content = "Cancel";
        ShowMessage("Downloading…");

        _download = new CancellationTokenSource();
        var token = _download.Token;
        string? problem = await _updater.DownloadAsync(_verdict.Version,
            percent => Dispatcher.UIThread.Post(() => Progress.Value = percent), token);
        if (token.IsCancellationRequested) return; // the window was closed
        _download = null;

        // Asked again: a download takes long enough for a queued extraction to have started.
        if (problem is null && !RefuseWhileBusy())
        {
            ShowMessage("Restarting…");
            _beforeRestart();
            _updater.Restart();
            return;
        }

        if (problem is not null) ShowMessage(problem);
        Progress.IsVisible = false;
        CloseButton.Content = "Close";
        InstallButton.IsEnabled = PageButton.IsEnabled = true;
    }

    private bool RefuseWhileBusy()
    {
        if (!_isBusy()) return false;
        ShowMessage("An extraction is running. Let it finish or cancel it, then update.");
        return true;
    }

    private void ShowMessage(string text)
    {
        Message.Text = text;
        Message.IsVisible = true;
    }

    private async void Page_Click(object? sender, RoutedEventArgs e)
    {
        if (Uri.TryCreate(_url, UriKind.Absolute, out var uri)) await Launcher.LaunchUriAsync(uri);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
