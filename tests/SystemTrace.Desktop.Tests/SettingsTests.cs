using SystemTrace.Desktop.ViewModels;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.Tests;

/// <summary>What the user chose must still be there the next time the app opens. Uses a temporary history.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("systemtrace-settings-").FullName;

    private string DatabasePath => Path.Combine(_folder, "history.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public Task ChoicesSurviveEveryRestart() => UiThread.RunAsync(async () =>
    {
        using (var app = new DashboardViewModel(DatabasePath))
        {
            app.SelectedRefresh = app.RefreshOptions.Single(o => o.Seconds == 10);
            app.ThemeIndex = (int)AppTheme.Dark;
            app.ShowCrashFiles = true;
            await UiThread.UntilAsync(() => Saved("ui.refresh_seconds") == "10" && Saved("ui.theme") == "Dark" && Saved("ui.crash_files_on_dashboard") == "1", "the choices being saved");
        }

        // Twice: opening the app must not save its defaults over them.
        for (var launch = 0; launch < 2; launch++)
        {
            using var app = new DashboardViewModel(DatabasePath);
            Assert.Equal(10, app.SelectedRefresh.Seconds);
            Assert.Equal(TimeSpan.FromSeconds(10), app.Recordings.LiveInterval);
            Assert.Equal(AppTheme.Dark, app.Theme);
            Assert.True(app.ShowCrashFiles);
            await Task.Delay(300);
            Assert.Equal(("10", "Dark", "1"), (Saved("ui.refresh_seconds"), Saved("ui.theme"), Saved("ui.crash_files_on_dashboard")));
        }
    });

    [Fact]
    public Task AFirstLaunchUsesTheDefaultsWithoutSavingThem() => UiThread.RunAsync(async () =>
    {
        using var app = new DashboardViewModel(DatabasePath);
        await Task.Delay(300);

        Assert.Equal(0, app.SelectedRefresh.Seconds);
        Assert.Null(app.Recordings.LiveInterval);
        Assert.Equal(AppTheme.System, app.Theme);
        Assert.Null(Saved("ui.refresh_seconds"));
        Assert.Null(Saved("ui.theme"));
    });

    [Fact]
    public Task DeletingAllRecordingsSaysHowManyAndKeepMeansKeep() => UiThread.RunAsync(async () =>
    {
        using (var store = HistoryStore.Open(DatabasePath))
        {
            store.FinishRecordingSession(store.StartRecordingSession(DateTimeOffset.Now, TimeSpan.FromSeconds(1)), DateTimeOffset.Now);
        }

        using var app = new DashboardViewModel(DatabasePath);
        await app.Recordings.LoadSessionsAsync();

        app.AskDeleteRecordingsCommand.Execute(null);
        Assert.Contains("1 recording?", app.CleanupQuestion, StringComparison.Ordinal);

        app.CancelCleanupCommand.Execute(null);
        await app.ConfirmCleanupCommand.ExecuteAsync(null); // Nothing is waiting for a yes any more.
        using var check = HistoryStore.Open(DatabasePath);
        Assert.Single(check.GetRecordingSessions());
    });

    private string? Saved(string key)
    {
        using var store = HistoryStore.Open(DatabasePath);
        return store.GetSetting(key);
    }
}
