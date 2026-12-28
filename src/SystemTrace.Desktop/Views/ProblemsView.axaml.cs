using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SystemTrace.Desktop.ViewModels;

namespace SystemTrace.Desktop.Views;

public sealed partial class ProblemsView : UserControl
{
    public ProblemsView() => InitializeComponent();

    // Scrolling is about where controls are on screen, so it's the view's job. Posted, because the section
    // has no size to scroll to until it has opened.
    private void ShowCrashFiles(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DashboardViewModel dashboard)
        {
            dashboard.DumpsExpanded = true;
            Dispatcher.UIThread.Post(() => CrashFiles.BringIntoView(), DispatcherPriority.Background);
        }
    }
}
