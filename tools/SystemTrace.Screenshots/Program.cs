using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SystemTrace.Desktop;
using SystemTrace.Desktop.ViewModels;
using SystemTrace.Desktop.Views;
using SystemTrace.Screenshots;
using SystemTrace.Services;
using SystemTrace.Storage;

// Usage: dotnet run --project tools/SystemTrace.Screenshots [folder]     (default: docs/images)
var output = Directory.CreateDirectory(args.Length > 0 ? args[0] : Path.Combine("docs", "images")).FullName;
var folder = Directory.CreateTempSubdirectory("systemtrace-screenshots");
var history = Path.Combine(folder.FullName, "history.db");

// Before anything else: from here on nothing in the app reads this computer.
var pc = new SamplePc();
PlatformServices.Sample = new SampleSources(pc, pc);
using (var store = HistoryStore.Open(history))
{
    pc.FillHistory(store);
}

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHarfBuzz()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .With(new FontManagerOptions { DefaultFamilyName = "Segoe UI" })
    .SetupWithoutStarting();

var work = Dispatcher.UIThread.InvokeAsync(DrawAsync);
while (!work.IsCompleted)
{
    Dispatcher.UIThread.RunJobs();
    Thread.Sleep(5);
}

await work;
folder.Delete(recursive: true);

async Task DrawAsync()
{
    Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
    using var dashboard = new DashboardViewModel(history);
    var window = new MainWindow { DataContext = dashboard, Width = 1320, Height = 880 };
    window.Show();
    window.SetRenderScaling(1.5);
    await dashboard.RefreshCommand.ExecuteAsync(null);
    if (!dashboard.Status.StartsWith("Updated", StringComparison.Ordinal))
    {
        throw new InvalidOperationException(dashboard.Status);
    }

    dashboard.ShowCrashFiles = false; // Otherwise it depends on whether this computer has WinDbg.

    // Readers would see these with their own history, not a temporary one.
    dashboard.Status = "Updated. History: %LOCALAPPDATA%\\SystemTrace\\history.db";
    window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Test database").FindAncestorOfType<Border>()!.IsVisible = false;

    await SaveAsync(window, dashboard, AppTab.Dashboard, "dashboard");

    dashboard.Problems.Problems[0].IsExpanded = true;
    await SaveAsync(window, dashboard, AppTab.Problems, "problems");

    dashboard.Recordings.SelectedSession = dashboard.Recordings.Sessions[0];
    await SaveAsync(window, dashboard, AppTab.Recordings, "recordings");

    dashboard.SystemTab.RunningOnly = false;
    await SaveAsync(window, dashboard, AppTab.System, "deep-scan");
    window.Close();
}

async Task SaveAsync(MainWindow window, DashboardViewModel dashboard, AppTab tab, string name)
{
    dashboard.SelectedTab = (int)tab;
    await Task.Delay(1500); // Loading runs in the background, and sections open with a short animation.
    window.MouseMove(new Point(1, 1));
    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was drawn.");
    var path = Path.Combine(output, $"{name}.png");
    frame.Save(path, new PngBitmapEncoderOptions());
    Console.WriteLine($"{name}.png  {frame.PixelSize}  {new FileInfo(path).Length / 1024} KB");
}
