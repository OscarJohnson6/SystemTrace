using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SystemTrace.Desktop.ViewModels;

namespace SystemTrace.Desktop.Views;

public sealed partial class ProblemsView : UserControl
{
    private DashboardViewModel? _dashboard;

    public ProblemsView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_dashboard is not null)
        {
            _dashboard.CrashFilesRequested -= ScrollToCrashFiles;
        }

        _dashboard = DataContext as DashboardViewModel;
        if (_dashboard is not null)
        {
            _dashboard.CrashFilesRequested += ScrollToCrashFiles;
        }
    }

    // Scrolling is about where controls are on screen, so it's the view's job. Posted, because the section
    // has no size to scroll to until it has opened.
    private void ScrollToCrashFiles(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => CrashFiles.BringIntoView(), DispatcherPriority.Background);

    private void ShowCrashFiles(object? sender, RoutedEventArgs e) => _dashboard?.OpenCrashFilesCommand.Execute(null);
}
