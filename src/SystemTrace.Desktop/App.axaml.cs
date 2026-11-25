using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SystemTrace.Desktop.ViewModels;
using SystemTrace.Desktop.Views;
using SystemTrace.Storage;

namespace SystemTrace.Desktop;

// partial: the XAML compiler generates the other half of this class from App.axaml.
public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The View gets its ViewModel here; neither creates the other, which keeps them independent.
            var dashboard = new DashboardViewModel(HistoryPath(desktop.Args ?? []));
            desktop.MainWindow = new MainWindow { DataContext = dashboard };
            _ = dashboard.RefreshCommand.ExecuteAsync(null);

            // Closing the window while recording must still save the samples buffered since the last save.
            desktop.Exit += (_, _) => dashboard.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }

    // Same option as the CLI, so experiments can use a scratch database: SystemTrace --history-db test.db
    private static string HistoryPath(string[] args)
    {
        var index = Array.IndexOf(args, "--history-db");
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : HistoryStore.DefaultPath;
    }
}
