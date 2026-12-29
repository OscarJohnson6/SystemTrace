using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>Saved by name in the history's settings, so the order can change.</summary>
public enum AppTheme
{
    System,
    Light,
    Dark,
}

// The Settings window's choices. Its data section is in DashboardViewModel.Maintenance.cs.
public sealed partial class DashboardViewModel
{
    private const string ThemeSetting = "ui.theme";
    private const string CrashFilesSetting = "ui.crash_files_on_dashboard";

    // Null until the user chooses: then it follows whether a debugger is installed.
    private bool? _crashFilesChoice;

    // Set while a saved or default value is shown, so showing it doesn't save it as the user's choice.
    private bool _loadingSettings;

    /// <summary>"Version 1.4.0 (7c0dc1b)": the commit tells two builds of the same version apart.</summary>
    public string VersionText { get; } = ReadVersion();

    public IReadOnlyList<string> ThemeOptions { get; } = ["Same as the system", "Light", "Dark"];

    /// <summary>Index in <see cref="ThemeOptions"/>. The App class applies it, because colours are the view's business.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Theme))]
    public partial int ThemeIndex { get; set; }

    public AppTheme Theme => (AppTheme)Math.Clamp(ThemeIndex, 0, ThemeOptions.Count - 1);

    /// <summary>The "Crash files" section in the dashboard's side list.</summary>
    [ObservableProperty]
    public partial bool ShowCrashFiles { get; set; }

    partial void OnThemeIndexChanged(int value)
    {
        if (!_loadingSettings)
        {
            var theme = Theme.ToString();
            _ = TryWriteAsync(store => store.SetSetting(ThemeSetting, theme));
        }
    }

    partial void OnShowCrashFilesChanged(bool value)
    {
        if (!_loadingSettings)
        {
            _crashFilesChoice = value;
            _ = TryWriteAsync(store => store.SetSetting(CrashFilesSetting, value ? "1" : "0"));
        }
    }

    // Before the window opens, so it doesn't start in one theme and flash to the other.
    private void LoadSettings()
    {
        _loadingSettings = true;
        SelectedRefresh = RefreshOptions[0]; // Only here: set anywhere else, the default would be saved over the user's choice.
        try
        {
            using var store = HistoryStore.OpenForReading(_historyPath);
            ThemeIndex = Enum.TryParse<AppTheme>(store.GetSetting(ThemeSetting), out var theme) ? (int)theme : 0;
            _crashFilesChoice = store.GetSetting(CrashFilesSetting) switch { "1" => true, "0" => false, _ => null };
            ShowCrashFiles = _crashFilesChoice ?? false;
            SelectedRefresh = RefreshOptions.FirstOrDefault(o => o.Seconds.ToString(CultureInfo.InvariantCulture) == store.GetSetting(AutoRefreshSetting)) ?? RefreshOptions[0];
        }
#pragma warning disable CA1031 // Settings that can't be read mean the defaults; the first refresh reports the problem.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    // Every refresh, so the section appears once WinDbg is installed.
    private void ApplyCrashFilesDefault(bool debuggerInstalled)
    {
        _loadingSettings = true;
        ShowCrashFiles = _crashFilesChoice ?? debuggerInstalled;
        _loadingSettings = false;
    }

    private static string ReadVersion()
    {
        var full = typeof(DashboardViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var parts = full?.Split('+', 2);
        return parts switch
        {
            [var version, { Length: >= 7 } commit] => $"Version {version} ({commit[..7]})",
            [var version] => $"Version {version}",
            _ => "Version unavailable",
        };
    }
}
