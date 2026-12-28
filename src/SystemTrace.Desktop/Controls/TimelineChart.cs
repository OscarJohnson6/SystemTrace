using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace SystemTrace.Desktop.Controls;

/// <summary>One column of the <see cref="TimelineChart"/>: a day, or a week or month for longer periods.</summary>
/// <param name="Label">The number under the column, e.g. the day of the month.</param>
/// <param name="GroupLabel">Shown below it where a new month or year begins; null elsewhere.</param>
/// <param name="CrashesUnknown">The crash log doesn't cover it, so no crashes means "not known", not "none".</param>
public sealed record TimelineColumn(
    DateTimeOffset Start, DateTimeOffset End, string Label, string? GroupLabel, int Crashes, int Errors, int Installed, bool CrashesUnknown, string Tooltip)
{
    /// <summary>Stands for a longer time that nothing is known about; drawn as a shaded band.</summary>
    public bool NoRecords { get; init; }
}

/// <summary>
/// Crashes, errors and installs over time in three rows sharing one time axis, so what happened close together lines up.
/// It draws itself, like <see cref="LineChart"/>. A click or the arrow keys select a column.
/// </summary>
public sealed class TimelineChart : Control
{
    private const double LabelWidth = 66;
    private const double CrashRow = 34;
    private const double InstalledRow = 26;
    private const double AxisHeight = 36;

    public static readonly StyledProperty<IReadOnlyList<TimelineColumn>?> ColumnsProperty =
        AvaloniaProperty.Register<TimelineChart, IReadOnlyList<TimelineColumn>?>(nameof(Columns));

    /// <summary>The selected column's index, or -1.</summary>
    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<TimelineChart, int>(nameof(SelectedIndex), -1, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<IBrush?> CrashBrushProperty = AvaloniaProperty.Register<TimelineChart, IBrush?>(nameof(CrashBrush));
    public static readonly StyledProperty<IBrush?> ErrorBrushProperty = AvaloniaProperty.Register<TimelineChart, IBrush?>(nameof(ErrorBrush));
    public static readonly StyledProperty<IBrush?> InstalledBrushProperty = AvaloniaProperty.Register<TimelineChart, IBrush?>(nameof(InstalledBrush));
    public static readonly StyledProperty<IBrush?> TextBrushProperty = AvaloniaProperty.Register<TimelineChart, IBrush?>(nameof(TextBrush));

    /// <summary>Written in the crash row over the columns marked <see cref="TimelineColumn.CrashesUnknown"/>.</summary>
    public static readonly StyledProperty<string?> CrashNoteProperty = AvaloniaProperty.Register<TimelineChart, string?>(nameof(CrashNote));

    private int _hovered = -1;

    static TimelineChart()
    {
        AffectsRender<TimelineChart>(ColumnsProperty, SelectedIndexProperty, CrashBrushProperty, ErrorBrushProperty, InstalledBrushProperty, TextBrushProperty, CrashNoteProperty);
        FocusableProperty.OverrideDefaultValue<TimelineChart>(true);
    }

    public IReadOnlyList<TimelineColumn>? Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public int SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public string? CrashNote
    {
        get => GetValue(CrashNoteProperty);
        set => SetValue(CrashNoteProperty, value);
    }

    public IBrush? CrashBrush
    {
        get => GetValue(CrashBrushProperty);
        set => SetValue(CrashBrushProperty, value);
    }

    public IBrush? ErrorBrush
    {
        get => GetValue(ErrorBrushProperty);
        set => SetValue(ErrorBrushProperty, value);
    }

    public IBrush? InstalledBrush
    {
        get => GetValue(InstalledBrushProperty);
        set => SetValue(InstalledBrushProperty, value);
    }

    public IBrush? TextBrush
    {
        get => GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        // A control only receives the mouse where it has drawn something.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Columns is not { Count: > 0 } columns || Bounds.Width <= LabelWidth)
        {
            return;
        }

        var step = (Bounds.Width - LabelWidth) / columns.Count;
        var axisTop = Bounds.Height - AxisHeight;
        var installedTop = axisTop - InstalledRow;
        var errorsTop = CrashRow + 18; // Room above the tallest bar for its count.
        var errorsHeight = Math.Max(1, installedTop - errorsTop - 4);
        var peak = Math.Max(1, columns.Max(c => c.Errors));

        Draw(context, "Crashes", 0, (CrashRow - 16) / 2, 12);
        Draw(context, "Errors", 0, errorsTop, 12);
        Draw(context, "Installed", 0, installedTop + 5, 12);

        var widestLabel = columns.Max(c => Text(c.Label, 10).Width);
        var widestCount = Text(peak.ToString(CultureInfo.InvariantCulture), 10).Width;
        var labelEvery = Math.Max(1, (int)Math.Ceiling((widestLabel + 3) / step));
        var groupFreeFrom = 0.0;

        for (var i = 0; i < columns.Count; i++)
        {
            var column = columns[i];
            var left = LabelWidth + (i * step);
            var middle = left + (step / 2);

            if (i == SelectedIndex || i == _hovered)
            {
                context.FillRectangle(new SolidColorBrush(Colors.Gray, i == SelectedIndex ? 0.28 : 0.12), new Rect(left, 0, step, Bounds.Height));
            }

            // One line per column, stronger where a new month begins, so a mark can be followed down to its date.
            using (context.PushOpacity(column.GroupLabel is null ? 0.18 : 0.55))
            {
                var x = Math.Round(left) + 0.5;
                context.DrawLine(new Pen(TextBrush, 1), new Point(x, 0), new Point(x, axisTop));
            }

            if (column.NoRecords)
            {
                context.FillRectangle(new SolidColorBrush(Colors.Gray, 0.16), new Rect(left + 1, 0, step - 1, axisTop));
                if (Text("records", 11).Width + 4 <= step)
                {
                    DrawCentered(context, "No", middle, (axisTop / 2) - 14, 11);
                    DrawCentered(context, "records", middle, axisTop / 2, 11);
                }
            }

            if (column.Crashes > 0)
            {
                var size = Math.Clamp(step * 0.32, 4, 7);
                var center = new Point(middle, CrashRow / 2);
                var pen = new Pen(CrashBrush, 3, lineCap: PenLineCap.Round);
                context.DrawLine(pen, center + new Point(-size, -size), center + new Point(size, size));
                context.DrawLine(pen, center + new Point(-size, size), center + new Point(size, -size));
                if (column.Crashes > 1)
                {
                    DrawCentered(context, $"{column.Crashes}", middle, CrashRow / 2 + size + 1, 10);
                }
            }

            if (column.Errors > 0)
            {
                var height = Math.Max(2, column.Errors / (double)peak * errorsHeight);
                var width = Math.Max(2, step * 0.6);
                var top = errorsTop + errorsHeight - height;
                context.DrawRectangle(ErrorBrush, null, new RoundedRect(new Rect(middle - (width / 2), top, width, height), 2, 2, 0, 0));
                if (widestCount <= step)
                {
                    DrawCentered(context, column.Errors.ToString(CultureInfo.InvariantCulture), middle, top - 14, 10);
                }
            }

            if (column.Installed > 0)
            {
                var y = installedTop + (InstalledRow / 2);
                var size = Math.Clamp(step * 0.2, 3, 4.5);
                var diamond = new StreamGeometry();
                using (var figure = diamond.Open())
                {
                    figure.BeginFigure(new Point(middle, y - size), true);
                    figure.LineTo(new Point(middle + size, y));
                    figure.LineTo(new Point(middle, y + size));
                    figure.LineTo(new Point(middle - size, y));
                    figure.EndFigure(true);
                }

                context.DrawGeometry(InstalledBrush, null, diamond);
            }

            if (i % labelEvery == 0)
            {
                DrawCentered(context, column.Label, middle, axisTop + 3, 10);
            }

            if (column.GroupLabel is { } group && left >= groupFreeFrom)
            {
                Draw(context, group, left + 1, axisTop + 18, 11);
                groupFreeFrom = left + Text(group, 11).Width + 8;
            }
        }

        for (var i = 0; i < columns.Count; i++)
        {
            var run = columns.Skip(i).TakeWhile(c => c is { CrashesUnknown: true, NoRecords: false }).Count();
            if (run > 0)
            {
                DrawCrashNote(context, LabelWidth + (i * step), run * step, i == 0 ? CrashNote : "No crash records");
                i += run;
            }
        }

        if (IsFocused && SelectedIndex < 0)
        {
            context.DrawRectangle(null, new Pen(TextBrush, 1) { DashStyle = DashStyle.Dot }, new Rect(Bounds.Size).Deflate(0.5));
        }
    }

    // A dashed line over the columns without crash records, with the reason above it when there's room; the tooltip always has it.
    private void DrawCrashNote(DrawingContext context, double left, double width, string? note)
    {
        var y = Math.Round(CrashRow / 2) + 0.5;
        var end = left + width;
        using (context.PushOpacity(0.7))
        {
            context.DrawLine(new Pen(TextBrush, 1) { DashStyle = DashStyle.Dash }, new Point(left + 4, y), new Point(end - 1, y));
            context.DrawLine(new Pen(TextBrush, 1), new Point(end - 0.5, y - 6), new Point(end - 0.5, y + 6));
        }

        if (note is not null && Text(note, 11).Width + 12 <= width)
        {
            Draw(context, note, left + 6, y - 16, 11);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Hover(ColumnAt(e.GetPosition(this).X));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover(-1);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (ColumnAt(e.GetPosition(this).X) is >= 0 and var index)
        {
            // Clicking the selected day again closes its details.
            SetCurrentValue(SelectedIndexProperty, index == SelectedIndex ? -1 : index);
            Focus();
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Columns is not { Count: > 0 } columns || e.Key is not (Key.Left or Key.Right or Key.Escape))
        {
            return;
        }

        var next = e.Key switch
        {
            Key.Escape => -1,
            Key.Left => SelectedIndex < 0 ? columns.Count - 1 : Math.Max(0, SelectedIndex - 1),
            _ => SelectedIndex < 0 ? 0 : Math.Min(columns.Count - 1, SelectedIndex + 1),
        };
        SetCurrentValue(SelectedIndexProperty, next);
        e.Handled = true;
    }

    private int ColumnAt(double x)
    {
        if (Columns is not { Count: > 0 } columns || x < LabelWidth || x >= Bounds.Width)
        {
            return -1;
        }

        return Math.Min(columns.Count - 1, (int)((x - LabelWidth) / ((Bounds.Width - LabelWidth) / columns.Count)));
    }

    private void Hover(int index)
    {
        if (index == _hovered)
        {
            return;
        }

        _hovered = index;
        ToolTip.SetTip(this, index >= 0 && Columns is { } columns && index < columns.Count ? columns[index].Tooltip : null);
        Cursor = index >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        InvalidateVisual();
    }

    private FormattedText Text(string text, double size) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, TextBrush);

    private void Draw(DrawingContext context, string text, double x, double y, double size) => context.DrawText(Text(text, size), new Point(x, y));

    private void DrawCentered(DrawingContext context, string text, double middle, double y, double size)
    {
        var formatted = Text(text, size);
        context.DrawText(formatted, new Point(middle - (formatted.Width / 2), y));
    }
}
