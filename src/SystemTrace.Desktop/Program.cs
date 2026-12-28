using Avalonia;
using SystemTrace.Services;

namespace SystemTrace.Desktop;

internal static class Program
{
    // Avalonia must be initialized on the thread that runs Main, before anything touches the UI.
    [STAThread]
    public static int Main(string[] args)
    {
        // Started with a UAC prompt only to copy crash dumps: do that and exit without showing any window.
        if (DumpAnalysisService.TryRunElevatedHelper(args, out var exitCode))
        {
            return exitCode;
        }

        using var inPlace = ProgramFile.KeepInPlace();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the XAML previewer in IDEs, which is why it is a separate public method.
    // No bundled font on purpose: Inter turns "0x1A" into "0×1A" (a typographic multiplication sign),
    // and stop codes must appear exactly as Windows reports them. The system font has no such substitution.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
