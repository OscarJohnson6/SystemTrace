using CommunityToolkit.Mvvm.ComponentModel;
using SystemTrace.Core.Reporting;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>
/// Choices that apply to every export. The window creates one and hands the same object to each tab, so ticking the
/// box once covers the report, recordings and scans.
/// </summary>
public sealed partial class ExportOptions : ObservableObject
{
    /// <summary>Replace names, account IDs, addresses and serial numbers everywhere in the file; see <see cref="ReportRedactor"/>.
    /// On each time the app starts, and never saved: a choice made for one file must not expose a later one.</summary>
    [ObservableProperty]
    public partial bool HidePersonalDetails { get; set; } = true;

    /// <summary>What a finished export says about the personal details in it.</summary>
    public static string Describe(bool hidden) => hidden
        ? $"{ReportRedactor.Hidden} were replaced with {ReportRedactor.Placeholder}."
        : "It can contain your machine name, user name and file paths.";
}
