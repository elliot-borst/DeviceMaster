using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DeviceMaster.Control;

namespace DeviceMaster.Ui;

/// <summary>
/// CPU and GPU temperature over the last few minutes (#113): two polylines in the same colours
/// as the curve editor's CPU and GPU markers, a °C axis with gridlines, a time axis ending at
/// "now", and a legend with the current readings. A null reading or a pause in sampling leaves a
/// gap in the line. Same grid and type style as <see cref="CurveEditor"/>. Pointing at the chart, or the arrow keys
/// once it has the focus, shows both readings at that moment in one tooltip (design guide); the legend has the
/// current ones without it.
/// </summary>
public sealed class TemperatureChart : Canvas
{
    private const double PadLeft = 44, PadRight = 24, PadTop = 10, PadBottom = 28;

    /// <summary>A pause longer than this between samples breaks the line.</summary>
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);

    private IReadOnlyList<TemperatureHistory.Sample> _samples = [];
    private DateTimeOffset _now = DateTimeOffset.Now;
    private TimeSpan _window = TimeSpan.FromMinutes(10);

    /// <summary>How long before "now" the tooltip points; null when it is hidden.</summary>
    private TimeSpan? _hoverAgo;

    public TemperatureChart()
    {
        MinHeight = 200; // fills its card
        ClipToBounds = true;
        Focusable = true;
        Background = Brushes.Transparent; // so the pointer is seen between the lines
        AutomationProperties.SetName(this, "Temperature history; arrow keys read the values");
        SizeChanged += (_, _) => Redraw();
        MouseMove += (_, e) => PointAt(_now - TimeAt(e.GetPosition(this).X));
        MouseLeave += (_, _) => PointAt(IsKeyboardFocused ? _hoverAgo : null);
        LostKeyboardFocus += (_, _) => PointAt(null);
        KeyDown += OnKeyDown;
    }

    public TimeSpan Window => _window;

    /// <summary>CPU/GPU legend with the current readings, for the card header (#115); kept up to date on redraw.</summary>
    public StackPanel Legend { get; } = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };

    /// <summary>Shows the history's last <paramref name="window"/> ending at <paramref name="now"/>.</summary>
    public void Show(TemperatureHistory history, DateTimeOffset now, TimeSpan window)
    {
        _now = now;
        _window = window;
        _samples = history.Window(now, window);
        Redraw();
    }

    private double PlotWidth => Math.Max(ActualWidth - PadLeft - PadRight, 10);
    private double PlotHeight => Math.Max(ActualHeight - PadTop - PadBottom, 10);

    private double X(DateTimeOffset t) => PadLeft + (1 - (_now - t).TotalSeconds / _window.TotalSeconds) * PlotWidth;

    private DateTimeOffset TimeAt(double x) =>
        _now - TimeSpan.FromSeconds(Math.Clamp(1 - (x - PadLeft) / PlotWidth, 0, 1) * _window.TotalSeconds);

    private void PointAt(TimeSpan? ago)
    {
        var clamped = ago is { } a ? TimeSpan.FromTicks(Math.Clamp(a.Ticks, 0, _window.Ticks)) : (TimeSpan?)null;
        if (clamped != _hoverAgo)
        {
            _hoverAgo = clamped;
            Redraw();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var step = TimeSpan.FromTicks(_window.Ticks / 60); // 60 steps across the chart
        TimeSpan? ago = e.Key switch
        {
            Key.Left => (_hoverAgo ?? TimeSpan.Zero) + step,
            Key.Right => (_hoverAgo ?? TimeSpan.Zero) - step,
            Key.Home => _window,
            Key.End => TimeSpan.Zero,
            _ => null,
        };
        if (ago is not null)
        {
            PointAt(ago);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _hoverAgo is not null)
        {
            PointAt(null);
            e.Handled = true;
        }
    }

    private void Redraw()
    {
        Children.Clear();
        if (ActualWidth < 60)
        {
            return;
        }

        // y range (#115): a fixed 20–100 °C so the scale never moves (wider only when a reading is outside it)
        var values = _samples.SelectMany(s => new[] { s.CpuC, s.GpuC }).OfType<double>().ToList();
        var (lo, hi, yStep) = Scale(values.Count > 0 ? values.Min() : null, values.Count > 0 ? values.Max() : null);

        double Y(double c) => PadTop + (1 - (c - lo) / (hi - lo)) * PlotHeight;

        for (var c = lo; c <= hi + 0.01; c += yStep)
        {
            Add(new Line { X1 = PadLeft, X2 = PadLeft + PlotWidth, Y1 = Y(c), Y2 = Y(c), Stroke = Theme.Line, StrokeThickness = 1 });
            AddText($"{c:0}°", 0, Y(c) - 8, 38, TextAlignment.Right);
        }

        // time axis: -10m … now, labels only (the grid lines are the scale's)
        var totalSeconds = _window.TotalSeconds;
        var xStep = totalSeconds switch { <= 60 => 10, <= 300 => 60, <= 600 => 120, <= 900 => 180, <= 1800 => 300, _ => 600 };
        for (var ago = 0; ago <= totalSeconds + 0.01; ago += xStep)
        {
            var x = X(_now.AddSeconds(-ago));
            var label = ago == 0 ? "now" : xStep < 60 ? $"-{ago}s" : ago >= 3600 ? $"-{ago / 3600}h" : $"-{ago / 60}m";
            var left = Math.Clamp(x - 20, PadLeft - 20, PadLeft + PlotWidth - 30);
            AddText(label, left, PadTop + PlotHeight + 6, 40, ago == 0 ? TextAlignment.Right : TextAlignment.Center);
        }

        DrawSeries(s => s.CpuC, CurveEditor.CpuBrush, Y);
        DrawSeries(s => s.GpuC, CurveEditor.GpuBrush, Y);

        // legend with current readings, shown in the card header (#115)
        var latest = _samples.Count > 0 ? _samples[^1] : (TemperatureHistory.Sample?)null;
        Legend.Children.Clear();
        Legend.Children.Add(LegendItem("CPU", latest?.CpuC, CurveEditor.CpuBrush));
        Legend.Children.Add(LegendItem("GPU", latest?.GpuC, CurveEditor.GpuBrush));

        if (values.Count == 0)
        {
            AddText("waiting for temperature readings…", PadLeft, PadTop + PlotHeight / 2 - 8, PlotWidth, TextAlignment.Center);
        }
        else if (_hoverAgo is { } hoverAgo)
        {
            DrawTooltip(_now - hoverAgo, Y);
        }
    }

    /// <summary>
    /// The °C scale: 20–100 in steps of 20 (five grid lines) unless a reading falls outside it, then the first of
    /// 20, 25 or 50 that keeps it to five lines or fewer (design guide: three to five, on round numbers).
    /// </summary>
    private static (double Lo, double Hi, double Step) Scale(double? min, double? max)
    {
        var low = Math.Max(0, Math.Min(20, (min ?? 20) - 3));
        var high = Math.Max(100, (max ?? 100) + 3);
        foreach (var step in new double[] { 20, 25, 50, 100 })
        {
            var (lo, hi) = (Math.Floor(low / step) * step, Math.Ceiling(high / step) * step);
            if ((hi - lo) / step <= 4)
            {
                return (lo, hi, step);
            }
        }

        var top = Math.Ceiling(high / 100) * 100;
        return (0, top, top / 4);
    }

    /// <summary>A line at the moment pointed at, a dot on each reading, and both readings in one box beside it.</summary>
    private void DrawTooltip(DateTimeOffset at, Func<double, double> y)
    {
        var sample = Nearest(at);
        if (sample is not { } s || (s.Time - at).Duration() > MaxGap + TimeSpan.FromTicks(_window.Ticks / 120))
        {
            return; // nothing recorded near there: a gap
        }

        var x = X(s.Time);
        Add(new Line { X1 = x, X2 = x, Y1 = PadTop, Y2 = PadTop + PlotHeight, Stroke = Theme.Line2, StrokeThickness = 1 });
        var rows = new StackPanel();
        var ago = _now - s.Time;
        rows.Children.Add(new TextBlock
        {
            Text = ago < TimeSpan.FromSeconds(1) ? "now" : ago < TimeSpan.FromMinutes(1) ? $"{ago.Seconds}s ago" : $"{(int)ago.TotalMinutes}m {ago.Seconds:00}s ago",
            FontSize = Theme.NoteSize, Foreground = Theme.Dim, Margin = new Thickness(0, 0, 0, 2),
        });
        foreach (var (name, value, brush) in new[] { ("CPU", s.CpuC, CurveEditor.CpuBrush), ("GPU", s.GpuC, CurveEditor.GpuBrush) })
        {
            if (value is { } v)
            {
                Place(new Ellipse { Width = 8, Height = 8, Fill = brush }, x - 4, y(v) - 4);
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border { Width = 10, Height = 3, CornerRadius = new CornerRadius(1.5), Background = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            row.Children.Add(new TextBlock { Text = $"{name} {(value is { } t ? $"{t:0.0} °C" : "—")}", FontSize = Theme.NoteSize, Foreground = Theme.Text });
            rows.Children.Add(row);
        }

        var box = new Border
        {
            Background = Theme.Raised, BorderBrush = Theme.Line2, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 8, 6), Child = rows, IsHitTestVisible = false,
        };
        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = box.DesiredSize.Width;
        var left = x + 10 + width > PadLeft + PlotWidth ? x - 10 - width : x + 10;
        Place(box, Math.Max(0, left), PadTop + 4);
    }

    private TemperatureHistory.Sample? Nearest(DateTimeOffset at)
    {
        TemperatureHistory.Sample? best = null;
        foreach (var s in _samples)
        {
            if (best is not { } b || (s.Time - at).Duration() < (b.Time - at).Duration())
            {
                best = s;
            }
        }

        return best;
    }

    private void DrawSeries(Func<TemperatureHistory.Sample, double?> select, Brush brush, Func<double, double> y)
    {
        foreach (var run in TemperatureHistory.Segments(_samples, select, MaxGap))
        {
            if (run.Count == 1)
            {
                var (t, v) = run[0];
                Place(new Ellipse { Width = 4, Height = 4, Fill = brush }, X(t) - 2, y(v) - 2);
                continue;
            }

            var points = new PointCollection(run.Count);
            foreach (var (t, v) in run)
            {
                points.Add(new Point(X(t), y(v)));
            }

            Add(new Polyline { Points = points, Stroke = brush, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
        }
    }

    private static StackPanel LegendItem(string name, double? value, Brush brush)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0) };
        item.Children.Add(new Border { Width = 14, Height = 3, CornerRadius = new CornerRadius(1.5), Background = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        item.Children.Add(new TextBlock { Text = name, FontSize = Theme.DetailSize, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        item.Children.Add(new TextBlock { Text = value is { } v ? $"{v:0.0} °C" : "—", FontSize = Theme.DetailSize, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
        return item;
    }

    private void Add(UIElement element) => Children.Add(element);

    private void Place(UIElement element, double left, double top)
    {
        SetLeft(element, left);
        SetTop(element, top);
        Children.Add(element);
    }

    private void AddText(string text, double left, double top, double width, TextAlignment align) =>
        Place(new TextBlock { Text = text, Width = width, TextAlignment = align, FontSize = Theme.NoteSize, Foreground = Theme.Dim }, left, top);
}
