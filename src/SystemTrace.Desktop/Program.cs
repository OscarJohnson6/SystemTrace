using Avalonia;

namespace SystemTrace.Desktop;

internal static class Program
{
    // Avalonia must be initialized on the thread that runs Main, before anything touches the UI.
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Also used by the XAML previewer in IDEs, which is why it is a separate public method.
    // No bundled font on purpose: Inter turns "0x1A" into "0×1A" (a typographic multiplication sign),
    // and stop codes must appear exactly as Windows reports them. The system font has no such substitution.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
