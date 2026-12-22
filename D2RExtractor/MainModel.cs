using System.Collections.ObjectModel;
using System.ComponentModel;
using D2RExtractor.Models;
using D2RExtractor.Services;

namespace D2RExtractor;

/// <summary>
/// What the main window shows and does, without the window: the installations, the confirmations
/// before each operation, and the queues that run them.
/// </summary>
public sealed class MainModel : INotifyPropertyChanged
{
    private enum Work { Apply, Undo }

    /// <param name="Only">Restricts the run to one destination; null means every enabled one.</param>
    private sealed record Job(D2RInstallation Install, Work Kind, ExtractionTarget? Only, TaskCompletionSource<bool> Done);

    private readonly IExtractor _extractor;
    private readonly IDialogs _dialogs;
    private readonly Dictionary<D2RInstallation, CancellationTokenSource> _running = [];

    // Extractions run one at a time: two 45 GB writes at once finish no sooner than one after the
    // other. Undoing only deletes, so it has a queue of its own and need not wait for them.
    private readonly List<Job> _applyQueue = [];
    private readonly List<Job> _undoQueue = [];
    private bool _applying, _undoing;

    public MainModel(IExtractor extractor, IDialogs dialogs)
    {
        _extractor = extractor;
        _dialogs = dialogs;
        Installations.CollectionChanged += (_, e) =>
        {
            foreach (D2RInstallation i in e.NewItems ?? Array.Empty<object>()) i.PropertyChanged += OnInstallChanged;
            foreach (D2RInstallation i in e.OldItems ?? Array.Empty<object>()) i.PropertyChanged -= OnInstallChanged;
            RefreshToolbar();
        };
    }

    public ObservableCollection<D2RInstallation> Installations { get; } = [];
    public AppPreferences Preferences { get; private set; } = new();

    /// <summary>A line for the activity log. May be raised from a background thread.</summary>
    public event Action<string>? Logged;

    // ---- Toolbar state ----

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsEmpty => Installations.Count == 0;
    public bool CanExtractAll => Installations.Any(i => i.CanExtract);
    public bool CanUpdateAll => Installations.Any(i => i.CanUpdate);
    public bool CanUndoAll => Installations.Any(i => i.CanUndo);
    public bool IsAnyBusy => Installations.Any(i => i.IsBusy);

    private void RefreshToolbar()
    {
        foreach (string name in new[] { nameof(IsEmpty), nameof(CanExtractAll), nameof(CanUpdateAll), nameof(CanUndoAll), nameof(IsAnyBusy) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private void OnInstallChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(D2RInstallation.IsExtracting) or nameof(D2RInstallation.IsQueued)
            or nameof(D2RInstallation.IsExtracted) or nameof(D2RInstallation.IsPartiallyExtracted))
            RefreshToolbar();
    }

    // ---- Loading and saving ----

    public void Load()
    {
        Preferences = ManifestService.LoadPreferences();
        foreach (var install in ManifestService.LoadInstallations())
        {
            Refresh(install);
            Installations.Add(install);
        }
        Log($"D2R Extractor ready. Loaded {Installations.Count} installation(s).");
    }

    public void Save() => ManifestService.SaveInstallations(Installations);

    /// <summary>Re-reads every destination's manifest and rolls the result up into the row.</summary>
    public void Refresh(D2RInstallation install)
    {
        foreach (var target in install.EffectiveTargets)
        {
            var manifest = ManifestService.LoadManifest(target);
            target.RefreshState(manifest?.IsComplete, manifest?.InternationalExtracted,
                Preferences.ExtractInternationalFiles, manifest?.InternationalLanguage, Preferences.InternationalLanguage);
        }
        install.RefreshAggregateState();
        RefreshToolbar();
    }

    public void ApplyPreferences(AppPreferences preferences)
    {
        bool languageChanged = preferences.ExtractInternationalFiles != Preferences.ExtractInternationalFiles
            || !string.Equals(preferences.InternationalLanguage, Preferences.InternationalLanguage, StringComparison.OrdinalIgnoreCase);
        Preferences = preferences;
        ManifestService.SavePreferences(preferences);
        if (!languageChanged) return;

        foreach (var install in Installations) Refresh(install);
        Log("Settings saved. International extraction: " +
            (preferences.ExtractInternationalFiles ? $"enabled ({preferences.InternationalLanguage ?? "none"})." : "disabled."));
    }

    // ---- Adding and removing ----

    public async Task AddAsync(string folder)
    {
        if (CascExtractorService.ValidateInstallationFolder(folder) is { } problem)
        {
            await _dialogs.AlertAsync("Invalid folder", problem);
            return;
        }
        if (Installations.Any(i => DestinationPaths.AreSame(i.FolderPath, folder)))
        {
            await _dialogs.AlertAsync("Already added", "This folder is already in the list.");
            return;
        }

        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var install = new D2RInstallation { Name = name.Length > 0 ? name : folder, FolderPath = folder };
        Refresh(install);
        Installations.Add(install);
        Save();
        Log($"Added installation: {install.Name} → {folder}");
    }

    public async Task RemoveAsync(D2RInstallation? install)
    {
        if (install is null)
        {
            await _dialogs.AlertAsync("Nothing selected", "Select an installation from the list first.");
            return;
        }
        if (install.IsBusy)
        {
            await _dialogs.AlertAsync("Operation in progress", "This installation is busy. Cancel it or let it finish first.");
            return;
        }
        if (!await _dialogs.ConfirmAsync("Remove installation",
                $"Remove '{install.Name}' from the list?\n\nThis does not delete any files. It only removes the entry from this app.",
                "Remove") || install.IsBusy)
            return;

        Installations.Remove(install);
        Save();
        Log($"Removed installation: {install.Name}");
    }

    // ---- Extract, resume and update ----

    /// <summary>The row's main button: extracts, resumes or updates, whichever this one needs.</summary>
    public async Task PrimaryActionAsync(D2RInstallation install)
    {
        if (!install.CanPrimaryAction) return;
        if (_extractor.Problem(install) is { } problem)
        {
            await _dialogs.AlertAsync("Cannot read this installation", problem);
            return;
        }

        bool go = install.AnyTargetExtracted ? await ConfirmUpdateAsync(install) : await ConfirmExtractAsync(install);
        if (go) _ = Enqueue(install, Work.Apply);
    }

    private async Task<bool> ConfirmExtractAsync(D2RInstallation install)
    {
        foreach (string warning in DiskSpace.Warnings(install, Preferences))
            if (!await _dialogs.ConfirmAsync("Low disk space", $"{warning}\n\nContinue anyway?", "Continue"))
                return false;

        if (install.SkipsGameFolder && !await _dialogs.ConfirmAsync("No game-folder destination",
                "None of this installation's destinations is the game folder itself:\n" + install.FolderPath + "\n\n" +
                "D2R only loads extracted files from its own folder, so this will NOT make the game load faster, and the " +
                "-direct -txt launch options will find nothing.\n\n" +
                "That is fine if you are extracting for a mods folder or for manual patching.", "Continue"))
            return false;

        var targets = install.ActiveTargets;
        string size = targets.Count > 1
            ? "That is roughly 45–70 GB EACH, written one destination after another."
            : "This writes roughly 45–70 GB and may take 30–90 minutes.";
        string language = Preferences.ExtractInternationalFiles && !string.IsNullOrEmpty(Preferences.InternationalLanguage)
            ? $"\n\nInternational files for '{Preferences.InternationalLanguage}' are included, replacing the base English audio and text."
            : "";

        return await _dialogs.ConfirmAsync("Extract game files",
            $"Extract D2R's game files to:\n{Folders(targets)}\n\n{size}{language}\n\n" +
            "After a D2R patch, use Update to refresh only the files that changed.", "Extract");
    }

    private Task<bool> ConfirmUpdateAsync(D2RInstallation install)
    {
        var targets = install.ActiveTargets;
        int fresh = targets.Count(t => !t.HasManifest);
        string freshNote = fresh > 0
            ? $"\n\n{fresh} of these has not been extracted yet and will be written in full (45–70 GB), which takes considerably longer."
            : "";
        string verifyNote = Preferences.VerifyFileContents
            ? "\n\n'Verify extracted file contents' is on, so every extracted file is also checksummed. That takes noticeably " +
              "longer, but still only writes files that differ."
            : "";

        return _dialogs.ConfirmAsync(install.IsInterrupted ? "Resume extraction" : "Update extracted files",
            (install.IsInterrupted ? "Resume the interrupted extraction in:\n" : "Check for changed game files in:\n") +
            $"{Folders(targets)}\n\n" +
            "The game archives are compared with the extracted files. Only files that are new, changed, missing or damaged " +
            "are written, and files the game no longer ships are removed. Comparing takes a few minutes." +
            freshNote + verifyNote, install.IsInterrupted ? "Resume" : "Update");
    }

    public async Task ExtractAllAsync()
    {
        var installs = Installations.Where(i => i.CanExtract).ToList();
        if (installs.Count == 0 || !await _dialogs.ConfirmAsync("Extract all",
                $"Extract {installs.Count} installation(s), one after another?\n\n{Names(installs)}\n\n" +
                "Each one writes roughly 45–70 GB and may take 30–90 minutes.", "Extract all"))
            return;

        foreach (var install in installs)
        {
            if (_extractor.Problem(install) is { } problem)
            {
                await _dialogs.AlertAsync($"Skipping {install.Name}", problem);
                continue;
            }
            bool skip = false;
            foreach (string warning in DiskSpace.Warnings(install, Preferences))
                skip |= !await _dialogs.ConfirmAsync("Low disk space", $"{install.Name}: {warning}\n\nExtract it anyway?", "Extract anyway");
            if (!skip) _ = Enqueue(install, Work.Apply);
        }
    }

    public async Task UpdateAllAsync()
    {
        var installs = Installations.Where(i => i.CanUpdate).ToList();
        if (installs.Count == 0 || !await _dialogs.ConfirmAsync("Update all",
                $"Check {installs.Count} installation(s) against the game archives?\n\n{Names(installs)}\n\n" +
                "Only files that are new, changed, missing or damaged are written, and files the game no longer ships are " +
                "removed. Each one takes a few minutes to compare.", "Update all"))
            return;

        foreach (var install in installs)
        {
            if (_extractor.Problem(install) is { } problem)
                await _dialogs.AlertAsync($"Skipping {install.Name}", problem);
            else
                _ = Enqueue(install, Work.Apply);
        }
    }

    // ---- Undo ----

    public async Task UndoAsync(D2RInstallation install)
    {
        if (!install.CanUndo) return;

        // Names the folders that will be emptied. With extra destinations those are not the
        // installation's own folder, and a delete question about the wrong folder is worse than none.
        var affected = install.ActiveTargets.Where(t => t.HasManifest).ToList();
        if (affected.Count == 0) return;

        if (!await _dialogs.ConfirmAsync("Undo extraction",
                $"Permanently delete the extracted files from:\n{Folders(affected)}\n\n" +
                "Only files this app wrote are removed. Anything else in those folders is left alone, and the original game " +
                "archives are not touched, so you can extract again at any time.\n\n" +
                "You do not need to undo before a D2R patch: use Update afterwards instead.", "Delete extracted files", danger: true))
            return;

        _ = Enqueue(install, Work.Undo);
    }

    public async Task UndoAllAsync()
    {
        var installs = Installations.Where(i => i.CanUndo).ToList();
        if (installs.Count == 0) return;

        var folders = installs.SelectMany(i => i.ActiveTargets.Where(t => t.HasManifest)).ToList();
        if (!await _dialogs.ConfirmAsync("Undo all",
                $"Permanently delete the extracted files of {installs.Count} installation(s) from:\n{Folders(folders)}\n\n" +
                "Only files this app wrote are removed. The original game archives are not touched.",
                "Delete extracted files", danger: true))
            return;

        foreach (var install in installs) _ = Enqueue(install, Work.Undo);
    }

    // ---- One destination, from the Destinations window ----

    public async Task ApplyOneAsync(D2RInstallation install, ExtractionTarget target)
    {
        if (_extractor.Problem(install) is { } problem)
            await _dialogs.AlertAsync("Cannot read this installation", problem);
        else
            _ = Enqueue(install, Work.Apply, target);
    }

    public void UndoOne(D2RInstallation install, ExtractionTarget target) => _ = Enqueue(install, Work.Undo, target);

    // ---- Queues ----

    /// <summary>Queues an operation. The task finishes with it, true when it ran to the end.</summary>
    private Task<bool> Enqueue(D2RInstallation install, Work kind, ExtractionTarget? only = null)
    {
        // Checked here as well as by the buttons: a question may have stood open while things moved on.
        if (install.IsBusy || !Installations.Contains(install)) return Task.FromResult(false);

        var job = new Job(install, kind, only, new TaskCompletionSource<bool>());
        install.IsQueued = true;
        install.StatusText = "Queued";
        (kind == Work.Undo ? _undoQueue : _applyQueue).Add(job);
        Idle = Task.WhenAll(Idle, job.Done.Task);
        _ = kind == Work.Undo ? RunUndoQueueAsync() : RunApplyQueueAsync();
        return job.Done.Task;
    }

    /// <summary>Finishes when everything queued so far has.</summary>
    public Task Idle { get; private set; } = Task.CompletedTask;

    private async Task RunApplyQueueAsync()
    {
        if (_applying) return;
        _applying = true;
        try { await DrainAsync(_applyQueue); }
        finally { _applying = false; }
    }

    private async Task RunUndoQueueAsync()
    {
        if (_undoing) return;
        _undoing = true;
        try { await DrainAsync(_undoQueue); }
        finally { _undoing = false; }
    }

    private async Task DrainAsync(List<Job> queue)
    {
        while (queue.Count > 0)
        {
            var job = queue[0];
            queue.RemoveAt(0);
            job.Done.SetResult(await RunAsync(job));
        }
    }

    public void Cancel(D2RInstallation install)
    {
        if (_running.TryGetValue(install, out var cancel))
        {
            cancel.Cancel();
            Log($"[{install.Name}] Cancellation requested…");
        }
        else if (Dequeue(install))
        {
            Log($"[{install.Name}] Removed from the queue.");
        }
    }

    public void CancelAll()
    {
        foreach (var install in Installations.Where(i => i.IsBusy).ToList()) Cancel(install);
    }

    private bool Dequeue(D2RInstallation install)
    {
        var job = _applyQueue.Concat(_undoQueue).FirstOrDefault(j => j.Install == install);
        if (job is null) return false;

        _ = _applyQueue.Remove(job) || _undoQueue.Remove(job);
        install.IsQueued = false;
        Refresh(install);
        job.Done.SetResult(false);
        return true;
    }

    // ---- Running ----

    private async Task<bool> RunAsync(Job job)
    {
        var install = job.Install;
        using var cancel = new CancellationTokenSource();
        _running[install] = cancel;
        install.Progress = 0;
        install.IsExtracting = true;
        install.IsQueued = false;
        install.StatusText = job.Kind == Work.Undo ? "Undoing…" : "Starting…";

        string? status = null;
        bool finished = false;
        try
        {
            status = job.Kind == Work.Undo
                ? await UndoTargetsAsync(install, job.Only, cancel.Token)
                : await ApplyTargetsAsync(install, job.Only, cancel.Token);
            finished = true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Log($"[{install.Name}] Cancelled.");
            status = "Cancelled";
        }
        catch (Exception ex)
        {
            Log($"[{install.Name}] ERROR: {ex.Message}");
            LoggingService.Write(ex.ToString());
            status = "Error — see the log";
        }

        _running.Remove(install);
        install.IsExtracting = false;
        install.IsEnumerating = false;
        install.EnumeratingFile = string.Empty;
        install.Progress = 0;
        Refresh(install); // after IsExtracting, or the row would keep its last progress text
        if (status is not null) install.StatusText = status;
        return finished;
    }

    /// <summary>
    /// Brings each destination in line with the archives. One with nothing in it gets a full
    /// extraction and the rest an update, so adding a destination and pressing Update just works.
    ///
    /// <para>
    /// An existing extraction must never be sent down the Extract path: that starts its record
    /// over, and would leave files on disk that nothing remembers writing.
    /// </para>
    /// </summary>
    private async Task<string?> ApplyTargetsAsync(D2RInstallation install, ExtractionTarget? only, CancellationToken cancel)
    {
        // A destination asked for by name runs even when its checkbox is off.
        List<ExtractionTarget> targets = only is null ? [.. install.ActiveTargets] : [only];
        var preferences = Preferences;
        var progress = ProgressFor(install);
        bool changed = false;

        for (int i = 0; i < targets.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var target = targets[i];
            string tag = Tag(install, target, targets.Count);
            string of = targets.Count > 1 ? $" ({i + 1} of {targets.Count})" : "";
            var manifest = ManifestService.LoadManifest(target);

            if (manifest is null)
            {
                Log($"{tag} Extraction started{of}.");
                await Task.Run(() => _extractor.Extract(install, target, preferences, progress, m => Log($"{tag} {m}"), cancel), CancellationToken.None);
                changed = true;
                Log($"{tag} Extraction complete.");
                continue;
            }

            Log($"{tag} {(target.IsInterrupted ? "Resume" : "Update")} started{of}.");
            var done = await Task.Run(() => _extractor.Update(install, target, manifest, preferences, progress, m => Log($"{tag} {m}"), cancel), CancellationToken.None);
            changed |= done.FilesWritten > 0 || done.FilesRemoved > 0;
            Log(done.FilesWritten == 0 && done.FilesRemoved == 0
                ? $"{tag} Already up to date. Nothing written."
                : $"{tag} Update complete: {done.FilesWritten:N0} written, {done.FilesRemoved:N0} removed, {done.FilesUnchanged:N0} unchanged.");
        }

        return changed ? null : "Up to date";
    }

    private async Task<string?> UndoTargetsAsync(D2RInstallation install, ExtractionTarget? only, CancellationToken cancel)
    {
        var targets = (only is null ? install.ActiveTargets : [only]).Where(t => t.HasManifest).ToList();
        var progress = new Progress<ExtractionProgress>(p =>
        {
            if (!install.IsExtracting) return;
            install.Progress = Percent(p);
            install.StatusText = $"Removing {p.FilesProcessed:N0} / {p.TotalFiles:N0}";
        });

        Log($"[{install.Name}] Undo started.");
        foreach (var target in targets)
        {
            cancel.ThrowIfCancellationRequested();
            string tag = Tag(install, target, targets.Count);
            await Task.Run(() => _extractor.Undo(target, progress, m => Log($"{tag} {m}"), cancel), CancellationToken.None);
        }
        Log($"[{install.Name}] Undo complete.");
        return null;
    }

    private Progress<ExtractionProgress> ProgressFor(D2RInstallation install) => new(p =>
    {
        // Reports are posted, so the last few can arrive after the run has already ended.
        if (!install.IsExtracting) return;

        // Listing the archives writes nothing and can take minutes, with no total to measure
        // against, so it shows a moving bar and a file name rather than a percentage stuck at zero.
        install.IsEnumerating = p.Phase == ExtractionPhase.Enumerating;
        if (install.IsEnumerating)
        {
            install.StatusText = p.FilesProcessed > 0 ? $"Listing… {p.FilesProcessed:N0} found" : "Listing files…";
            install.EnumeratingFile = p.CurrentFile;
            return;
        }

        install.EnumeratingFile = string.Empty;
        install.Progress = Percent(p);
        string count = $"{p.FilesProcessed:N0} / {p.TotalFiles:N0}";
        install.StatusText = p.Phase switch
        {
            ExtractionPhase.Comparing => $"Comparing {count}",
            ExtractionPhase.Verifying => $"Verifying {count}",
            ExtractionPhase.Removing => $"Removing {count}",
            _ => count,
        };
    });

    private static double Percent(ExtractionProgress p) => p.TotalFiles > 0 ? p.FilesProcessed * 100.0 / p.TotalFiles : 0;

    private static string Tag(D2RInstallation install, ExtractionTarget target, int count) =>
        count > 1 ? $"[{install.Name} → {target.DisplayName}]" : $"[{install.Name}]";

    private static string Folders(IEnumerable<ExtractionTarget> targets) =>
        string.Join("\n", targets.Select(t => "  • " + t.FolderPath));

    private static string Names(IEnumerable<D2RInstallation> installs) =>
        string.Join("\n", installs.Select(i => $"  • {i.Name}{(i.IsInterrupted ? " (interrupted, will resume)" : "")}"));

    public void Log(string message)
    {
        LoggingService.Write(message);
        Logged?.Invoke(message);
    }
}
