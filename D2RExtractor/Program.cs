using Avalonia;
using D2RExtractor.Native;
using D2RExtractor.Services;
using Velopack;

namespace D2RExtractor;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First: Velopack starts the app briefly with its own arguments while installing.
        VelopackApp.Build().Run();

        LoggingService.Initialize();
        if (!CascLib.IsDllPresent()) LoggingService.Write("CascLib was not found. Steam installations work without it; Battle.net ones do not.");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LoggingService.Write($"CRASH: {e.ExceptionObject}");
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Named exactly this because Avalonia's XAML previewer looks it up by convention.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
