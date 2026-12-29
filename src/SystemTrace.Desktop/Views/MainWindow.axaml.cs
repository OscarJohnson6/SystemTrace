using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SystemTrace.Desktop.ViewModels;
using SystemTrace.Services;

namespace SystemTrace.Desktop.Views;

// Code-behind holds only what needs the window itself; behavior lives in the ViewModel, layout in the .axaml.
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    // Gives the ViewModel a way to ask for a save location without knowing about windows or dialogs.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is DashboardViewModel dashboard)
        {
            dashboard.SystemTab.ItemsShown += (_, _) => HideEmptyColumns(dashboard.SystemTab.Items);
            dashboard.ChooseSavePath = name => ChooseSavePathAsync("Save SystemTrace export", name);
        }
    }

    // Windows highlights the taskbar button red when a window opens while the user is busy elsewhere. Posted, so it runs
    // after the window asked for the focus, which is what starts the highlight.
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (TryGetPlatformHandle() is { } handle)
        {
            Dispatcher.UIThread.Post(() => PlatformServices.Current.StopTaskbarFlash(handle.Handle), DispatcherPriority.Background);
        }
    }

    private async Task<string?> ChooseSavePathAsync(string title, string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON file") { Patterns = ["*.json"] }],
        });

        return file?.TryGetLocalPath();
    }

    /// <summary>
    /// Leaves out columns that have nothing in them for the shown category, such as the publisher of a Linux driver, so the
    /// names get the space. Here because grid columns can't bind to the ViewModel.
    /// </summary>
    private void HideEmptyColumns(ObservableCollection<InventoryRow> rows)
    {
        if (rows.Count == 0)
        {
            return; // Nothing matches the filter; the columns stay as they were.
        }

        foreach (var column in InventoryTable.Columns)
        {
            column.IsVisible = column.Header switch
            {
                "State" => rows.Any(r => r.State is not null),
                "Version" => rows.Any(r => r.Version is not null),
                "Publisher" => rows.Any(r => r.Publisher is not null),
                "Date" => rows.Any(r => r.Date is not null),
                "Size" => rows.Any(r => r.SizeBytes is not null),
                "Start" => rows.Any(r => r.StartMode is not null),
                "File" => rows.Any(r => r.Path is not null),
                _ => true,
            };
        }
    }

    /// <summary>Gives a scrolling side the window's height, so its table can fill it, but never less than it needs.</summary>
    private void FillOrScroll(object? sender, SizeChangedEventArgs e)
    {
        const double Needed = 620;
        if (sender is ScrollViewer { Content: Control content })
        {
            content.Height = Math.Max(Needed, e.NewSize.Height);
        }
    }
}
