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
            dashboard.ChooseSavePath = ChooseSavePathAsync;
        }
    }

    private async Task<string?> ChooseSavePathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save SystemTrace report",
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON report") { Patterns = ["*.json"] }],
        });

        return file?.TryGetLocalPath();
    }
}
