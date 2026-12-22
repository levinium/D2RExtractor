using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using D2RExtractor;
using D2RExtractor.Tests;
using D2RExtractor.Models;
using D2RExtractor.Services;

[assembly: AvaloniaTestApplication(typeof(Setup))]
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace D2RExtractor.Tests;

public static class Setup
{
    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "d2rextractor-tests-" + Environment.ProcessId);

    /// <summary>Before anything else runs, so no test can reach the settings someone really uses.</summary>
    [ModuleInitializer]
    internal static void UseTemporarySettings()
    {
        Environment.SetEnvironmentVariable(AppPaths.OverrideVariable, Path.Combine(Root, "settings"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(Root, true); } catch { } };
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();

    /// <summary>A folder that passes for a Battle.net installation.</summary>
    public static string FakeGame(string name)
    {
        string folder = Path.Combine(Root, Guid.NewGuid().ToString("N")[..8], name);
        Directory.CreateDirectory(Path.Combine(folder, "Data", "indices"));
        return folder;
    }

    public static D2RInstallation Install(string name = "Diablo II Resurrected")
    {
        string folder = FakeGame(name);
        return new D2RInstallation { Name = name, FolderPath = folder };
    }

    public static void Mark(ExtractionTarget target, bool complete = true) =>
        ManifestService.SaveManifest(target, new ExtractionManifest { IsComplete = complete });
}

/// <summary>Answers every question the same way and remembers what was asked.</summary>
public sealed class FakeDialogs : IDialogs
{
    public bool Answer { get; set; } = true;
    public List<(string Title, string Message)> Shown { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message, string yes, bool danger = false)
    {
        Shown.Add((title, message));
        // The machine running this may have a nearly full disk, which is not what is being tested.
        return Task.FromResult(title == "Low disk space" || Answer);
    }

    public Task AlertAsync(string title, string message)
    {
        Shown.Add((title, message));
        return Task.CompletedTask;
    }
}

/// <summary>Records what it was told to do, and waits at a gate when a test wants it to.</summary>
public sealed class FakeExtractor : IExtractor
{
    private readonly object _lock = new();
    private int _now;

    public List<string> Calls { get; } = [];
    public int MostAtOnce { get; private set; }
    public ManualResetEventSlim Gate { get; } = new(true);
    public string? MissingLibrary { get; set; }
    public Exception? Failure { get; set; }
    public UpdateSummary Summary { get; set; } = new(0, 0, 0, 10);
    public ExtractionProgress? Report { get; set; }

    public string? Problem(D2RInstallation install) => MissingLibrary;

    private void Run(string call, IProgress<ExtractionProgress> progress, CancellationToken cancel)
    {
        lock (_lock) { Calls.Add(call); MostAtOnce = Math.Max(MostAtOnce, ++_now); }
        try
        {
            if (Report is not null) progress.Report(Report);
            Gate.Wait(cancel);
            if (Failure is not null) throw Failure;
        }
        finally { lock (_lock) _now--; }
    }

    public void Extract(D2RInstallation install, ExtractionTarget target, AppPreferences preferences,
        IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel)
    {
        Run($"extract {target.FolderPath}", progress, cancel);
        Setup.Mark(target);
    }

    public UpdateSummary Update(D2RInstallation install, ExtractionTarget target, ExtractionManifest manifest,
        AppPreferences preferences, IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel)
    {
        Run($"update {target.FolderPath}", progress, cancel);
        Setup.Mark(target);
        return Summary;
    }

    public void Undo(ExtractionTarget target, IProgress<ExtractionProgress> progress, Action<string> log, CancellationToken cancel)
    {
        Run($"undo {target.FolderPath}", progress, cancel);
        ManifestService.DeleteManifest(target);
    }
}
