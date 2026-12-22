using D2RExtractor.Models;
using D2RExtractor.Services;

namespace D2RExtractor;

/// <summary>The three operations the app runs. Tests stand in for them; the app uses Core's.</summary>
public interface IExtractor
{
    /// <summary>Why this installation cannot be read at all, or null when it can.</summary>
    string? Problem(D2RInstallation install);

    void Extract(D2RInstallation install, ExtractionTarget target, AppPreferences preferences,
        IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel);

    UpdateSummary Update(D2RInstallation install, ExtractionTarget target, ExtractionManifest manifest,
        AppPreferences preferences, IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel);

    void Undo(ExtractionTarget target, IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel);
}

public sealed class CoreExtractor : IExtractor
{
    private readonly CascExtractorService _service = new();

    public string? Problem(D2RInstallation install)
    {
        if (!CascExtractorService.IsMissingCascLib(install.FolderPath)) return null;

        return OperatingSystem.IsWindows()
            ? "CascLib.dll is missing, and Battle.net installations cannot be read without it.\n\n" +
              "It comes with the app, so the simplest fix is to unzip the download again. It belongs here:\n" +
              Path.Combine(AppContext.BaseDirectory, "CascLib.dll")
            : "CascLib (libcasc.so) was not found, and Battle.net installations cannot be read without it. " +
              "Steam installations do not need it.\n\n" +
              "Put libcasc.so beside the app or on the library path. It belongs here:\n" +
              Path.Combine(AppContext.BaseDirectory, "libcasc.so");
    }

    public void Extract(D2RInstallation install, ExtractionTarget target, AppPreferences preferences,
        IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel) =>
        _service.Extract(install, target, preferences.ExtractInternationalFiles,
            preferences.InternationalLanguage, progress, log, cancel);

    public UpdateSummary Update(D2RInstallation install, ExtractionTarget target, ExtractionManifest manifest,
        AppPreferences preferences, IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel) =>
        _service.UpdateExtraction(install, target, manifest, preferences.ExtractInternationalFiles,
            preferences.InternationalLanguage, preferences.VerifyFileContents, progress, log, cancel);

    public void Undo(ExtractionTarget target, IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel) =>
        _service.UndoExtraction(target, progress, log, cancel);
}
