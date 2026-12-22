using CommunityToolkit.Mvvm.ComponentModel;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>
/// Choices that apply to every export. The window creates one and hands the same object to each tab, so ticking the
/// box once covers the report, recordings and scans.
/// </summary>
public sealed partial class ExportOptions : ObservableObject
{
    /// <summary>Replace the machine name and user name everywhere in the file, including paths and log messages.</summary>
    [ObservableProperty]
    public partial bool HideNames { get; set; }

    /// <summary>What a finished export says about the names in it.</summary>
    public static string Describe(bool namesHidden) => namesHidden
        ? "Machine and user names were replaced with [redacted]."
        : "It can contain your machine name, user name and file paths.";
}
