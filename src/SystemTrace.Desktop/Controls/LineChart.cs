using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SystemTrace.Desktop.Controls;

/// <summary>
/// A minimal line chart that draws itself. Unlike the bar charts (built from XAML Borders), a recording
/// can have hundreds of points, so drawing one geometry is far cheaper than creating a control per point.
/// </summary>
/// <remarks>
/// Avalonia calls <see cref="Render"/> whenever a property registered with AffectsRender changes, or the
/// control is resized. Values are plotted left to right at equal spacing; NaN leaves a gap.
/// </remarks>
public sealed class LineChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<LineChart, IReadOnlyList<double>?>(nameof(Values));

    /// <summary>The value at the top of the chart (100 for percentages).</summary>
    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<LineChart, double>(nameof(Maximum), 100);

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<LineChart, IBrush?>(nameof(Stroke), Brushes.DodgerBlue);

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<LineChart, IBrush?>(nameof(GridBrush), Brushes.Gray);

    static LineChart()
    {
        AffectsRender<LineChart>(ValuesProperty, MaximumProperty, StrokeProperty, GridBrushProperty);
    }

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;

        // Faint guide lines at 0%, 50% and 100% of the scale, drawn first so the line sits on top.
        var grid = new Pen(GridBrush, 1) { DashStyle = DashStyle.Dash };
        using (context.PushOpacity(0.35))
        {
            foreach (var fraction in new[] { 0.0, 0.5, 1.0 })
            {
                var y = Math.Round(height * (1 - fraction)) - 0.5;
                context.DrawLine(grid, new Point(0, y), new Point(width, y));
            }
        }

        var values = Values;
        if (values is null || values.Count < 2 || Maximum <= 0)
        {
            return;
        }

        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            var drawing = false;
            for (var i = 0; i < values.Count; i++)
            {
                if (double.IsNaN(values[i]))
                {
                    drawing = false; // A missing sample breaks the line rather than inventing a value.
                    continue;
                }

                var point = new Point(
                    width * i / (values.Count - 1),
                    height * (1 - (Math.Clamp(values[i], 0, Maximum) / Maximum)));
                if (!drawing)
                {
                    if (i > 0)
                    {
                        figure.EndFigure(false);
                    }

                    figure.BeginFigure(point, false);
                    drawing = true;
                }
                else
                {
                    figure.LineTo(point);
                }
            }

            figure.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(Stroke, 1.5, lineJoin: PenLineJoin.Round), geometry);
    }
}
