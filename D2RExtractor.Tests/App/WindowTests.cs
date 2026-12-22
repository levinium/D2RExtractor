using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using D2RExtractor.Views;
using D2RExtractor.Models;
using D2RExtractor.Services;
using D2RExtractor.Services.Updates;
using Shouldly;

namespace D2RExtractor.Tests;

/// <summary>
/// Opens every window for real, without a screen. Set D2REXTRACTOR_SHOTS to a folder to keep
/// a picture of each one.
/// </summary>
public class WindowTests
{
    private static void Shot(Window window, string name)
    {
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        var frame = window.CaptureRenderedFrame().ShouldNotBeNull();
        if (Environment.GetEnvironmentVariable("D2REXTRACTOR_SHOTS") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
#pragma warning disable CS0618
        frame.Save(Path.Combine(folder, name + ".png"));
#pragma warning restore CS0618
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name).ShouldNotBeNull();

    private static Button Labelled(Window window, string text) =>
        window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Content as string == text);

    private static void Click(Button button)
    {
        button.IsEffectivelyEnabled.ShouldBeTrue();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static MainWindow Open(FakeExtractor extractor, params D2RInstallation[] installs)
    {
        ManifestService.SavePreferences(new AppPreferences { CheckForUpdatesAutomatically = false });
        ManifestService.SaveInstallations(installs);
        var window = new MainWindow(extractor);
        window.Show();
        return window;
    }

    [AvaloniaFact]
    public void Empty_window()
    {
        var window = Open(new FakeExtractor());
        Shot(window, "main-empty");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Main_window_with_every_kind_of_row()
    {
        D2RInstallation done = Setup.Install("Battle.net"), partial = Setup.Install("Steam"),
            running = Setup.Install("Offline copy"), queued = Setup.Install("Test realm"), fresh = Setup.Install("New install");
        Setup.Mark(done.EffectiveTargets[0]);
        Setup.Mark(partial.EffectiveTargets[0], complete: false);
        var extractor = new FakeExtractor { Report = new(64210, 152480, "", 0, 0) };
        var window = Open(extractor, done, partial, running, queued, fresh);
        extractor.Gate.Reset();

        var rows = window.Model.Installations;
        rows.Count.ShouldBe(5);
        await window.Model.ApplyOneAsync(rows[2], rows[2].EffectiveTargets[0]);
        await window.Model.ApplyOneAsync(rows[3], rows[3].EffectiveTargets[0]);
        for (int i = 0; i < 300 && rows[2].Progress == 0; i++) await Task.Delay(10);
        rows[2].Progress.ShouldBeGreaterThan(0);
        Shot(window, "main");

        window.Width = 820; window.Height = 520;
        Shot(window, "main-smallest");
        foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
        {
            var corner = button.TranslatePoint(new(button.Bounds.Width, 0), window)!.Value;
            corner.X.ShouldBeLessThanOrEqualTo(window.Width, $"{button.Content} is cut off");
        }

        window.Model.CancelAll();
        await window.Model.Idle;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Pressing_extract_asks_first_and_then_runs()
    {
        var extractor = new FakeExtractor();
        var window = Open(extractor, Setup.Install());
        Dispatcher.UIThread.RunJobs();
        Click(Labelled(window, "Extract"));

        // A nearly full test machine asks about the disk first.
        for (int i = 0; i < 3 && extractor.Calls.Count == 0 && window.OwnedWindows.Count > 0; i++)
        {
            var question = window.OwnedWindows[0].ShouldBeOfType<MessageWindow>();
            Shot(question, question.Title == "Extract game files" ? "confirm-extract" : "confirm-other");
            question.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            for (int j = 0; j < 20; j++) { await Task.Delay(5); Dispatcher.UIThread.RunJobs(); }
        }

        await window.Model.Idle;
        extractor.Calls.ShouldHaveSingleItem().ShouldStartWith("extract");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_does_not_confirm_a_deletion()
    {
        var install = Setup.Install();
        Setup.Mark(install.EffectiveTargets[0]);
        var extractor = new FakeExtractor();
        var window = Open(extractor, install);
        Dispatcher.UIThread.RunJobs();
        Click(Labelled(window, "Undo extraction"));

        var question = window.OwnedWindows.ShouldHaveSingleItem().ShouldBeOfType<MessageWindow>();
        Shot(question, "confirm-undo");
        question.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Task.Delay(50);
        window.OwnedWindows.ShouldBeEmpty();
        extractor.Calls.ShouldBeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Closing_while_busy_asks_then_stops_the_work()
    {
        var extractor = new FakeExtractor();
        extractor.Gate.Reset();
        var window = Open(extractor, Setup.Install());
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        var row = window.Model.Installations[0];
        await window.Model.ApplyOneAsync(row, row.EffectiveTargets[0]);
        for (int i = 0; i < 300 && extractor.Calls.Count == 0; i++) await Task.Delay(10);

        window.Close();
        var question = window.OwnedWindows.ShouldHaveSingleItem().ShouldBeOfType<MessageWindow>();
        Click(Named<Button>(question, "NoButton"));
        await Task.Delay(50);
        closed.ShouldBeFalse();
        row.IsBusy.ShouldBeTrue();

        window.Close();
        Click(Named<Button>((MessageWindow)window.OwnedWindows[0], "YesButton"));
        for (int i = 0; i < 300 && !closed; i++) await Task.Delay(10);
        closed.ShouldBeTrue();
        row.IsBusy.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Destinations_window()
    {
        var install = Setup.Install();
        string mods = Path.Combine(Setup.Root, Guid.NewGuid().ToString("N")[..8], "mods");
        Directory.CreateDirectory(Path.Combine(mods, "inner"));
        var window = new DestinationsWindow(install);
        int saves = 0;
        window.Saved += () => saves++;
        window.Show();

        await window.AddAsync(mods);
        install.Targets.Count.ShouldBe(2);
        saves.ShouldBe(1);
        window.Problem(mods).ShouldNotBeNull();
        window.Problem(Path.Combine(mods, "inner")).ShouldNotBeNull().ShouldContain("overlap");
        window.Problem(Path.Combine(mods, "missing")).ShouldNotBeNull();
        Named<Border>(window, "GameFolderWarning").IsVisible.ShouldBeFalse();

        Setup.Mark(install.Targets[0]);
        install.Targets[0].RefreshState(true, false, false, null, null);
        Shot(window, "destinations");

        window.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        saves.ShouldBe(2);
        install.Targets[0].Enabled.ShouldBeFalse();
        Named<Border>(window, "GameFolderWarning").IsVisible.ShouldBeTrue();
        Shot(window, "destinations-warning");

        Click(Labelled(window, "Extract"));
        window.RequestTarget.ShouldBe(install.Targets[1]);
        window.Request.ShouldBe(DestinationRequest.Apply);
    }

    [AvaloniaFact]
    public void Changes_window_filters_the_last_update()
    {
        var target = Setup.Install().EffectiveTargets[0];
        ManifestService.SaveRunRecord(target, new ExtractionRunRecord
        {
            Kind = RunKind.Update, FilesAdded = 1, FilesUpdated = 2, FilesRemoved = 1, FilesUnchanged = 152476,
            BytesWritten = 345_000_000, HasChangeList = true,
        });
        ManifestService.WriteChanges(target,
        [
            new ExtractionChange(ChangeKind.Added, @"data\hd\items\new_helm.model", 1_240_000),
            new ExtractionChange(ChangeKind.Updated, @"data\global\excel\skills.txt", 402_100),
            new ExtractionChange(ChangeKind.Updated, @"data\hd\character\sorceress.texture", 9_900_000),
            new ExtractionChange(ChangeKind.Removed, @"data\local\old.tbl", 8_100),
        ]);

        var window = new ChangesWindow(target);
        window.Show();
        var files = Named<ListBox>(window, "Files");
        files.ItemCount.ShouldBe(4);
        Shot(window, "changes");

        Named<CheckBox>(window, "ShowAdded").IsChecked = false;
        files.ItemCount.ShouldBe(3);
        Named<TextBox>(window, "Search").Text = "EXCEL";
        Dispatcher.UIThread.RunJobs();
        files.ItemCount.ShouldBe(1);
        window.ExportText().ShouldContain("new_helm.model");
        window.Close();

        var none = new ChangesWindow(Setup.Install().EffectiveTargets[0]);
        none.Show();
        Shot(none, "changes-none");
        none.Close();
    }

    [AvaloniaFact]
    public void Settings_keep_what_is_not_shown()
    {
        var last = DateTimeOffset.UtcNow.AddHours(-3);
        var owner = new Window();
        owner.Show();
        var window = new SettingsWindow(new AppPreferences { ExtractInternationalFiles = true, InternationalLanguage = "frFR", LastUpdateCheckUtc = last });
        var result = window.ShowDialog<AppPreferences?>(owner);
        Shot(window, "settings");
        Named<CheckBox>(window, "Verify").IsChecked = true;
        Click(Labelled(window, "Save"));

        var saved = result.Result.ShouldNotBeNull();
        saved.InternationalLanguage.ShouldBe("frFR");
        saved.VerifyFileContents.ShouldBeTrue();
        saved.LastUpdateCheckUtc.ShouldBe(last);
        owner.Close();
    }

    [AvaloniaFact]
    public void The_smaller_windows()
    {
        var log = new ChangeLogWindow();
        log.Show();
        Shot(log, "change-log");
        log.Close();
        ChangeLog.Entries[0].Version.ShouldBe(typeof(App).Assembly.GetName().Version!.ToString(3));

        var sponsor = new SponsorWindow("https://example.com/?amount={amount}");
        sponsor.Show();
        Shot(sponsor, "sponsor");
        Click(Labelled(sponsor, "Other"));
        Named<Button>(sponsor, "GoButton").IsEnabled.ShouldBeFalse();
        Named<TextBox>(sponsor, "Other").Text = "12";
        Dispatcher.UIThread.RunJobs();
        Named<Button>(sponsor, "GoButton").Content.ShouldBe("Sponsor $12");
        sponsor.Close();

        var prompt = new TextPromptWindow("Rename destination", "Name:", "mods");
        prompt.Show();
        Shot(prompt, "rename");
        prompt.Close();
    }

    private sealed class FakeUpdater : IUpdater
    {
        public bool CanInstall { get; init; } = true;
        public string? Problem { get; init; }
        public Action WhileDownloading { get; init; } = () => { };
        public int Downloads { get; private set; }
        public int Restarts { get; private set; }

        public Task<string?> DownloadAsync(ReleaseVersion wanted, Action<int> progress, CancellationToken cancel)
        {
            Downloads++;
            progress(60);
            WhileDownloading();
            return Task.FromResult(Problem);
        }

        public void Restart() => Restarts++;
    }

    private static UpdateVerdict Newer => UpdateDecision.For("2.0.0", UpdateService.ParseRelease(
        """{"tag_name":"D2RExtractor_v2.1.0","html_url":"https://example.com/","body":"- One thing\n- Another thing"}"""));

    [AvaloniaFact]
    public void Updating_saves_then_restarts()
    {
        var updater = new FakeUpdater();
        int saved = 0;
        var window = new UpdateWindow(Newer, updater, () => false, () => { updater.Restarts.ShouldBe(0); saved++; });
        window.Show();
        Shot(window, "update");
        Click(Named<Button>(window, "InstallButton"));
        updater.Restarts.ShouldBe(1);
        saved.ShouldBe(1);
        window.Close();
    }

    [AvaloniaFact]
    public void Nothing_is_installed_while_an_extraction_runs()
    {
        bool busy = true;
        var updater = new FakeUpdater { WhileDownloading = () => busy = true };
        var window = new UpdateWindow(Newer, updater, () => busy, () => { });
        window.Show();
        Click(Named<Button>(window, "InstallButton"));
        updater.Downloads.ShouldBe(0);

        busy = false; // and one that starts during the download is not cut off either
        Click(Named<Button>(window, "InstallButton"));
        updater.Downloads.ShouldBe(1);
        updater.Restarts.ShouldBe(0);
        Named<Button>(window, "InstallButton").IsEnabled.ShouldBeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void A_failed_download_says_why_and_can_be_tried_again()
    {
        var updater = new FakeUpdater { Problem = "No connection." };
        var window = new UpdateWindow(Newer, updater, () => false, () => { });
        window.Show();
        Click(Named<Button>(window, "InstallButton"));
        Named<TextBlock>(window, "Message").Text.ShouldBe("No connection.");
        Shot(window, "update-failed");
        updater.Restarts.ShouldBe(0);
        Named<Button>(window, "InstallButton").IsEnabled.ShouldBeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void A_copy_that_cannot_update_itself_offers_the_download_page()
    {
        new VelopackUpdater().CanInstall.ShouldBeFalse(); // this is a build, not an installed copy
        var window = new UpdateWindow(Newer, new VelopackUpdater(), () => false, () => { });
        window.Show();
        Named<Button>(window, "InstallButton").IsVisible.ShouldBeFalse();
        Named<Button>(window, "PageButton").IsVisible.ShouldBeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void The_app_carries_its_update_address()
    {
        // Read from the running program, so this checks the project file rather than the service.
        var metadata = typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);
        metadata["UpdatePackagesUrl"].ShouldBe("https://github.com/levinium/D2RExtractor");
        metadata["UpdateFeedUrl"].ShouldNotBeNull().ShouldStartWith("https://api.github.com/");
        metadata.ShouldNotContainKey("SponsorUrl");
    }
}
