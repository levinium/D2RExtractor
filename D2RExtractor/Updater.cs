using D2RExtractor.Services;
using D2RExtractor.Services.Updates;
using Velopack;
using Velopack.Sources;

namespace D2RExtractor;

/// <summary>Installs a newer version. Finding out that there is one is <see cref="UpdateService"/>'s job.</summary>
public interface IUpdater
{
    /// <summary>
    /// Whether this copy can replace itself. A build straight from source cannot, and is sent to
    /// the download page instead.
    /// </summary>
    bool CanInstall { get; }

    /// <summary>Downloads and checks the new version. Returns what went wrong, or null.</summary>
    /// <param name="wanted">The version that was offered, so nothing older is installed in its place.</param>
    /// <param name="progress">Percent downloaded.</param>
    Task<string?> DownloadAsync(ReleaseVersion wanted, Action<int> progress, CancellationToken cancel);

    /// <summary>Closes the app at once, installs what was downloaded and starts it again.</summary>
    void Restart();
}

/// <summary>
/// Updates through Velopack, which works the same for a Windows install, an unzipped Windows copy
/// and a Linux AppImage. It fetches only the parts that changed when it can, checks what it
/// downloaded, and swaps the files after the app has closed.
/// </summary>
public sealed class VelopackUpdater : IUpdater
{
    private readonly UpdateManager? _manager;
    private VelopackAsset? _ready;

    public VelopackUpdater()
    {
        if (UpdateService.PackagesUrl is not { Length: > 0 } url) return;
        try
        {
            _manager = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host == "github.com"
                ? new UpdateManager(new GithubSource(url, null, prerelease: false))
                : new UpdateManager(url);
        }
        catch (Exception ex)
        {
            LoggingService.Write($"Self-updating is unavailable: {ex.Message}");
        }
    }

    public bool CanInstall => _manager?.IsInstalled == true;

    public async Task<string?> DownloadAsync(ReleaseVersion wanted, Action<int> progress, CancellationToken cancel)
    {
        if (_manager is null || !CanInstall) return "This copy cannot update itself.";
        try
        {
            var update = await _manager.CheckForUpdatesAsync();
            if (update is null
                || !ReleaseVersion.TryParse(update.TargetFullRelease.Version.ToString(), out var found)
                || wanted.IsNewerThan(found))
                return $"Version {wanted} is published, but its files for this system are not available yet. Try again later.";

            await _manager.DownloadUpdatesAsync(update, progress, cancel);
            _ready = update.TargetFullRelease;
            return null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return "Cancelled. Nothing has been changed.";
        }
        catch (Exception ex)
        {
            LoggingService.Write($"Update failed: {ex}");
            return $"The update could not be downloaded: {ex.Message}\n\nNothing has been changed.";
        }
    }

    public void Restart()
    {
        if (_ready is not null) _manager!.ApplyUpdatesAndRestart(_ready);
    }
}
