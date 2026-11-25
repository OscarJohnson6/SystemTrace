using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SystemTrace.Desktop.ViewModels;
using SystemTrace.Desktop.Views;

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
            var dashboard = new DashboardViewModel();
            desktop.MainWindow = new MainWindow { DataContext = dashboard };
            _ = dashboard.RefreshCommand.ExecuteAsync(null);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
