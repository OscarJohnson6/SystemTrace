using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SystemTrace.Desktop.ViewModels;

/// <summary>
/// A progress bar for work made of a known number of items (dumps to analyze, inventory parts to collect): how far
/// along it is, what it's doing, and roughly how long is left.
/// </summary>
/// <remarks>
/// The bar fills by items done and also creeps forward within the current item, based on how long items have
/// taken so far, so a slow item doesn't look frozen. The estimate starts from <c>defaultSecondsPerItem</c> and
/// switches to the measured average once an item finishes. It's an estimate and says so; a one-second timer
/// keeps the countdown moving so it's always visible that work continues.
/// </remarks>
public sealed partial class ProgressTracker(double defaultSecondsPerItem) : ObservableObject
{
    // Never show a finished bar for an unfinished item, however long it takes.
    private const double MaxWithinItem = 0.95;

    private readonly Stopwatch _sinceStart = new();
    private readonly Stopwatch _sinceItem = new();
    private DispatcherTimer? _timer;
    private int _done;
    private int _total;

    // Time spent on finished items only, so a waiting period before the first item (a UAC prompt) doesn't skew it.
    private TimeSpan _itemsTime;

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial double Percent { get; set; }

    [ObservableProperty]
    public partial string Step { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Remaining { get; set; } = string.Empty;

    public void Start(string step)
    {
        _done = 0;
        _total = 0;
        _itemsTime = TimeSpan.Zero;
        _sinceStart.Restart();
        _sinceItem.Restart();
        Step = step;
        Percent = 0;
        Remaining = string.Empty;
        IsActive = true;

        _timer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Update());
        _timer.Start();
    }

    /// <param name="total">0 while preparing (nothing countable has started yet).</param>
    public void Report(string step, int done, int total)
    {
        if (done > _done)
        {
            _itemsTime += _sinceItem.Elapsed;
            _sinceItem.Restart();
        }
        else if (total > 0 && _total == 0)
        {
            _sinceItem.Restart(); // The first item starts now, after any preparation.
        }

        _done = done;
        _total = total;
        Step = step;
        Update();
    }

    public void Stop()
    {
        _timer?.Stop();
        IsActive = false;
    }

    private void Update()
    {
        if (_total == 0)
        {
            Percent = 0;
            Remaining = $"{Format(_sinceStart.Elapsed.TotalSeconds)} elapsed";
            return;
        }

        var perItem = _done > 0 ? _itemsTime.TotalSeconds / _done : defaultSecondsPerItem;
        var within = Math.Min(_sinceItem.Elapsed.TotalSeconds / Math.Max(perItem, 1), MaxWithinItem);
        Percent = Math.Min(100, (_done + (_done < _total ? within : 0)) / _total * 100);

        var left = (perItem * (_total - _done)) - _sinceItem.Elapsed.TotalSeconds;
        // The estimate can jump as real timings replace the guess; the elapsed time beside it always moves forward,
        // which shows the work is still going.
        var estimate = _done >= _total
            ? "finishing"
            : left > 1
                ? $"about {Format(left)} left (estimate)"
                : "taking longer than estimated";
        Remaining = $"{Format(_sinceStart.Elapsed.TotalSeconds)} elapsed  ·  {estimate}";
    }

    private static string Format(double seconds) =>
        seconds >= 90
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)(seconds / 60)} min {(int)(seconds % 60):00} s")
            : string.Create(CultureInfo.InvariantCulture, $"{seconds:0} s");
}
