using Avalonia.Controls;
using Avalonia.Platform.Storage;
using SystemTrace.Desktop.ViewModels;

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
            dashboard.ChooseSavePath = name => ChooseSavePathAsync("Save SystemTrace export", name);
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
