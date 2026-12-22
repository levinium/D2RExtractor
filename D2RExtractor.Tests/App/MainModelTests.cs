using Avalonia.Headless.XUnit;
using D2RExtractor.Models;
using D2RExtractor.Services;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

public class MainModelTests
{
    private readonly FakeExtractor _extractor = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly MainModel _model;

    public MainModelTests() => _model = new MainModel(_extractor, _dialogs);

    private D2RInstallation Add(string name = "Game", bool? extracted = null)
    {
        var install = Setup.Install(name);
        if (extracted is { } complete) Setup.Mark(install.EffectiveTargets[0], complete);
        _model.Refresh(install);
        _model.Installations.Add(install);
        return install;
    }

    private static ExtractionTarget Folder(string name, bool enabled = true)
    {
        string folder = Path.Combine(Setup.Root, Guid.NewGuid().ToString("N")[..8], name);
        Directory.CreateDirectory(folder);
        return new ExtractionTarget { FolderPath = folder, Label = name, Enabled = enabled };
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        condition().ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_new_installation_is_extracted_then_offers_an_update()
    {
        var install = Add();
        install.PrimaryActionLabel.ShouldBe("Extract");

        await _model.PrimaryActionAsync(install);
        await _model.Idle;

        _extractor.Calls.ShouldBe([$"extract {install.FolderPath}"]);
        install.PrimaryActionLabel.ShouldBe("Update");
        install.StatusText.ShouldBe("Extracted");
        install.IsBusy.ShouldBeFalse();
        _model.CanUpdateAll.ShouldBeTrue();
        _model.CanExtractAll.ShouldBeFalse();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)] // interrupted: the button says Resume
    public async Task An_existing_extraction_is_updated_and_never_extracted_again(bool complete)
    {
        var install = Add(extracted: complete);
        install.PrimaryActionLabel.ShouldBe(complete ? "Update" : "Resume");

        await _model.PrimaryActionAsync(install);
        await _model.Idle;

        _extractor.Calls.ShouldBe([$"update {install.FolderPath}"]);
        install.StatusText.ShouldBe("Up to date");
    }

    [AvaloniaFact]
    public async Task Each_destination_gets_the_operation_it_needs_and_disabled_ones_get_none()
    {
        var install = Add();
        var game = new ExtractionTarget { FolderPath = install.FolderPath };
        ExtractionTarget fresh = Folder("mods"), off = Folder("off", enabled: false);
        Setup.Mark(game);
        install.Targets = [game, fresh, off];
        _model.Refresh(install);

        await _model.PrimaryActionAsync(install);
        await _model.Idle;

        _extractor.Calls.ShouldBe([$"update {game.FolderPath}", $"extract {fresh.FolderPath}"]);
        install.StatusText.ShouldBe("Extracted (2 of 2)");
    }

    [AvaloniaFact]
    public async Task One_destination_can_be_run_alone_even_when_it_is_off()
    {
        var install = Add();
        var off = Folder("off", enabled: false);
        install.Targets = [new ExtractionTarget { FolderPath = install.FolderPath }, off];
        _model.Refresh(install);

        await _model.ApplyOneAsync(install, off);
        await _model.Idle;
        off.HasManifest.ShouldBeTrue();

        _model.UndoOne(install, off);
        await _model.Idle;
        off.HasManifest.ShouldBeFalse();

        _extractor.Calls.ShouldBe([$"extract {off.FolderPath}", $"undo {off.FolderPath}"]);
    }

    [AvaloniaFact]
    public async Task Extractions_run_one_at_a_time_in_order_while_undo_does_not_wait()
    {
        D2RInstallation a = Add("A"), b = Add("B"), done = Add("C", extracted: true);
        _extractor.Gate.Reset();

        await _model.ExtractAllAsync();
        await _model.UndoAsync(done);
        await Until(() => _extractor.Calls.Count == 2);

        a.IsExtracting.ShouldBeTrue();
        b.IsQueued.ShouldBeTrue();
        b.StatusText.ShouldBe("Queued");
        done.IsExtracting.ShouldBeTrue();
        _model.IsAnyBusy.ShouldBeTrue();

        _extractor.Gate.Set();
        await _model.Idle;
        _extractor.Calls.Where(c => c.StartsWith("extract")).ShouldBe([$"extract {a.FolderPath}", $"extract {b.FolderPath}"]);
        _extractor.MostAtOnce.ShouldBe(2); // the undo and one extraction
        _model.IsAnyBusy.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Cancel_all_stops_the_running_one_and_empties_the_queue()
    {
        D2RInstallation a = Add("A"), b = Add("B");
        _extractor.Gate.Reset();
        await _model.ExtractAllAsync();
        await Until(() => _extractor.Calls.Count == 1);

        _model.CancelAll();
        await _model.Idle;

        _extractor.Calls.Count.ShouldBe(1);
        a.StatusText.ShouldBe("Cancelled");
        b.StatusText.ShouldBe("Ready");
        _model.IsAnyBusy.ShouldBeFalse();
        a.CanPrimaryAction.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_failure_is_shown_and_the_queue_carries_on()
    {
        D2RInstallation a = Add("A"), b = Add("B");
        _extractor.Failure = new IOException("disk went away");
        var log = new List<string>();
        _model.Logged += line => { lock (log) log.Add(line); };

        await _model.ExtractAllAsync();
        await _model.Idle;

        a.StatusText.ShouldStartWith("Error");
        b.StatusText.ShouldStartWith("Error");
        log.ShouldContain(l => l.Contains("disk went away"));
        _model.IsAnyBusy.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Saying_no_does_nothing()
    {
        D2RInstallation fresh = Add("A"), done = Add("B", extracted: true);
        _dialogs.Answer = false;

        await _model.PrimaryActionAsync(fresh);
        await _model.PrimaryActionAsync(done);
        await _model.UndoAsync(done);
        await _model.ExtractAllAsync();
        await _model.UpdateAllAsync();
        await _model.UndoAllAsync();
        await _model.RemoveAsync(done);

        _extractor.Calls.ShouldBeEmpty();
        _model.Installations.Count.ShouldBe(2);
        _model.IsAnyBusy.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_undo_question_names_the_folders_that_will_be_emptied()
    {
        var install = Add();
        ExtractionTarget full = Folder("full"), empty = Folder("empty");
        Setup.Mark(full);
        install.Targets = [full, empty];
        _model.Refresh(install);

        await _model.UndoAsync(install);
        await _model.Idle;

        var (_, message) = _dialogs.Shown.ShouldHaveSingleItem();
        message.ShouldContain(full.FolderPath);
        message.ShouldNotContain(empty.FolderPath);
        message.ShouldNotContain(install.FolderPath);
        _extractor.Calls.ShouldBe([$"undo {full.FolderPath}"]);
    }

    [AvaloniaFact]
    public async Task Warns_when_the_game_would_never_see_the_files()
    {
        var install = Add();
        install.Targets = [Folder("mods")];
        _model.Refresh(install);
        await _model.PrimaryActionAsync(install);
        _dialogs.Shown.ShouldContain(s => s.Title == "No game-folder destination");
        await _model.Idle;
    }

    [AvaloniaFact]
    public async Task Without_CascLib_it_explains_and_does_not_start()
    {
        var install = Add();
        _extractor.MissingLibrary = "no library";
        await _model.PrimaryActionAsync(install);
        await _model.ExtractAllAsync();
        _extractor.Calls.ShouldBeEmpty();
        _dialogs.Shown.ShouldContain(s => s.Message == "no library");
    }

    [AvaloniaFact]
    public async Task Listing_shows_a_moving_bar_and_writing_shows_a_percentage()
    {
        var install = Add();
        _extractor.Gate.Reset();
        _extractor.Report = new ExtractionProgress(1200, 0, "data:x.dc6", 0, 0, ExtractionPhase.Enumerating);
        await _model.PrimaryActionAsync(install);
        await Until(() => install.IsEnumerating);
        install.StatusText.ShouldStartWith("Listing");
        install.EnumeratingFile.ShouldBe("data:x.dc6");
        _extractor.Gate.Set();
        await _model.Idle;
        install.IsEnumerating.ShouldBeFalse();

        _extractor.Gate.Reset();
        _extractor.Report = new ExtractionProgress(50, 200, "", 0, 0, ExtractionPhase.Comparing);
        await _model.PrimaryActionAsync(install);
        await Until(() => install.Progress > 0);
        install.Progress.ShouldBe(25);
        install.StatusText.ShouldStartWith("Comparing");
        _extractor.Gate.Set();
        await _model.Idle;
    }

    [AvaloniaFact]
    public async Task Adding_checks_the_folder_and_survives_a_restart()
    {
        await _model.AddAsync(Setup.Root);
        _dialogs.Shown.ShouldContain(s => s.Title == "Invalid folder");

        string game = Setup.FakeGame("Diablo II Resurrected");
        await _model.AddAsync(game);
        await _model.AddAsync(game + Path.DirectorySeparatorChar);
        _dialogs.Shown.ShouldContain(s => s.Title == "Already added");
        _model.Installations.ShouldHaveSingleItem().Name.ShouldBe("Diablo II Resurrected");

        var again = new MainModel(_extractor, _dialogs);
        again.Load();
        again.Installations.ShouldContain(i => i.FolderPath == game);

        await _model.RemoveAsync(_model.Installations[0]);
        Directory.Exists(game).ShouldBeTrue();
        again = new MainModel(_extractor, _dialogs);
        again.Load();
        again.Installations.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void Turning_on_a_language_marks_extracted_installations_as_partial()
    {
        var install = Add(extracted: true);
        _model.ApplyPreferences(new AppPreferences { ExtractInternationalFiles = true, InternationalLanguage = "deDE" });
        install.IsPartiallyExtracted.ShouldBeTrue();
        ManifestService.LoadPreferences().InternationalLanguage.ShouldBe("deDE");
        _model.ApplyPreferences(new AppPreferences());
        install.IsPartiallyExtracted.ShouldBeFalse();
    }
}
