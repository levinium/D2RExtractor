using Avalonia.Headless.XUnit;
using D2RExtractor.Models;
using D2RExtractor.Services;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

/// <summary>
/// A short run against a real installation, for checking a new platform or a new game build. Set
/// D2REXTRACTOR_GAME to the installation folder. The game is only read: everything is written to
/// a temporary folder, and stopped long before it is 45 GB.
/// </summary>
public class RealGameTests
{
    [AvaloniaFact]
    public async Task Extract_stop_resume_and_undo()
    {
        string? game = Environment.GetEnvironmentVariable("D2REXTRACTOR_GAME");
        Assert.SkipWhen(string.IsNullOrEmpty(game), "D2REXTRACTOR_GAME is not set.");

        string output = Path.Combine(Setup.Root, "real");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "mine.txt"), "not the app's");

        var log = new List<string>();
        var model = new MainModel(new CoreExtractor(), new FakeDialogs());
        model.Logged += line => { lock (log) log.Add(line); };
        var target = new ExtractionTarget { FolderPath = output, Label = "test" };
        var install = new D2RInstallation { Name = "real", FolderPath = game!, Targets = [target] };
        CascExtractorService.ValidateInstallationFolder(game!).ShouldBeNull();
        model.Installations.Add(install);
        model.Refresh(install);

        await RunUntil(200);
        int first = Files();
        first.ShouldBeGreaterThan(200);
        install.StatusText.ShouldBe("Cancelled");
        install.PrimaryActionLabel.ShouldBe("Resume");

        await RunUntil(200);
        Files().ShouldBeGreaterThan(first);

        await model.UndoAsync(install);
        await model.Idle;
        foreach (string line in log) TestContext.Current.TestOutputHelper?.WriteLine(line);
        Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).ShouldHaveSingleItem().ShouldEndWith("mine.txt");

        int Files() => Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Count();

        async Task RunUntil(int files)
        {
            int before = Files();
            await model.PrimaryActionAsync(install);
            install.IsBusy.ShouldBeTrue();
            for (int i = 0; i < 3000 && install.IsBusy && Files() < before + files; i++) await Task.Delay(50);
            model.CancelAll();
            await model.Idle;
        }
    }
}
