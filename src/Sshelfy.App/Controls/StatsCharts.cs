using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Sshelfy.App.Controls;

/// <summary>A ring filled clockwise from the top to <see cref="Value"/> percent; warning and danger colors near full.</summary>
public sealed class RingGauge : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<RingGauge, double>(nameof(Value));
    public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<RingGauge, double>(nameof(Thickness), 5);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> WarningProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Warning));
    public static readonly StyledProperty<IBrush?> DangerProperty = AvaloniaProperty.Register<RingGauge, IBrush?>(nameof(Danger));

    static RingGauge() =>
        AffectsRender<RingGauge>(ValueProperty, ThicknessProperty, ForegroundProperty, TrackProperty, WarningProperty, DangerProperty);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Warning { get => GetValue(WarningProperty); set => SetValue(WarningProperty, value); }
    public IBrush? Danger { get => GetValue(DangerProperty); set => SetValue(DangerProperty, value); }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= Thickness * 2)
            return;

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = (size - Thickness) / 2;
        if (Track is { } track)
            context.DrawEllipse(null, new Pen(track, Thickness), center, radius, radius);

        var value = Math.Clamp(Value, 0, 100);
        if (value <= 0)
            return;

        var brush = value >= 90 && Danger is not null ? Danger : value >= 80 && Warning is not null ? Warning : Foreground;
        var pen = new Pen(brush, Thickness, lineCap: PenLineCap.Round);
        if (value >= 99.99)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        var angle = value / 100 * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(start, false);
            g.ArcTo(end, new Size(radius, radius), 0, value > 50, SweepDirection.Clockwise);
            g.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);
    }
}

/// <summary>
/// A line of the latest <see cref="Capacity"/> values, newest on the right, with the area under it lightly filled.
/// <see cref="Maximum"/> of zero scales to the largest value shown.
/// </summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty = AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(Values));
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<Sparkline, double>(nameof(Maximum));
    public static readonly StyledProperty<double> ScaleProperty = AvaloniaProperty.Register<Sparkline, double>(nameof(Scale));
    public static readonly StyledProperty<int> CapacityProperty = AvaloniaProperty.Register<Sparkline, int>(nameof(Capacity), 60);
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<bool> IsDashedProperty = AvaloniaProperty.Register<Sparkline, bool>(nameof(IsDashed));

    static Sparkline() =>
        AffectsRender<Sparkline>(ValuesProperty, MaximumProperty, ScaleProperty, CapacityProperty, StrokeProperty, FillProperty, IsDashedProperty);

    public IReadOnlyList<double>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    /// <summary>Shared top of the scale when several lines are drawn over each other (overrides <see cref="Maximum"/>).</summary>
    public double Scale { get => GetValue(ScaleProperty); set => SetValue(ScaleProperty, value); }

    public int Capacity { get => GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public bool IsDashed { get => GetValue(IsDashedProperty); set => SetValue(IsDashedProperty, value); }

    public override void Render(DrawingContext context)
    {
        var values = Values;
        if (values is null || values.Count < 2 || Bounds.Width <= 0 || Bounds.Height <= 2)
            return;

        var top = Scale > 0 ? Scale : Maximum > 0 ? Maximum : values.Max();
        if (top <= 0)
            top = 1;

        var step = Bounds.Width / Math.Max(1, Capacity - 1);
        var height = Bounds.Height - 1;
        var first = Bounds.Width - step * (values.Count - 1);
        var points = values.Select((v, i) => new Point(first + step * i, 0.5 + height - height * Math.Clamp(v / top, 0, 1))).ToList();

        if (Fill is { } fill)
        {
            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new Point(points[0].X, Bounds.Height), true);
                foreach (var point in points)
                    g.LineTo(point);
                g.LineTo(new Point(points[^1].X, Bounds.Height));
                g.EndFigure(true);
            }

            context.DrawGeometry(fill, null, area);
        }

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(points[0], false);
            foreach (var point in points.Skip(1))
                g.LineTo(point);
            g.EndFigure(false);
        }

        var pen = new Pen(Stroke, 1.5, IsDashed ? new DashStyle([3, 2], 0) : null, PenLineCap.Round, PenLineJoin.Round);
        context.DrawGeometry(null, pen, line);
    }
}

/// <summary>Vertical bars from 0 to 100 percent, one per value (CPU cores).</summary>
public sealed class BarStrip : Control
{
    private const double Gap = 3;

    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty = AvaloniaProperty.Register<BarStrip, IReadOnlyList<double>?>(nameof(Values));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<BarStrip, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<BarStrip, IBrush?>(nameof(Track));

    static BarStrip() => AffectsRender<BarStrip>(ValuesProperty, ForegroundProperty, TrackProperty);

    public IReadOnlyList<double>? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public override void Render(DrawingContext context)
    {
        var values = Values;
        if (values is null || values.Count == 0 || Bounds.Width <= 0)
            return;

        var gap = values.Count > 32 ? 1 : Gap;
        var width = Math.Max(1, (Bounds.Width - gap * (values.Count - 1)) / values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            var x = i * (width + gap);
            var column = new Rect(x, 0, width, Bounds.Height);
            if (Track is { } track)
                context.FillRectangle(track, column, 2);
            var filled = Bounds.Height * Math.Clamp(values[i] / 100, 0, 1);
            if (filled > 0.5 && Foreground is { } fill)
                context.FillRectangle(fill, new Rect(x, Bounds.Height - filled, width, filled), 2);
        }
    }
}

/// <summary>One bar of a <see cref="StackedBars"/> chart, with the text shown while the pointer is on it.</summary>
public sealed record StackedBar(int Errors, int Warnings, int Other, string Tip)
{
    public int Total => Errors + Warnings + Other;
}

/// <summary>Bars of log entries over time: other entries at the bottom, warnings and errors on top of them.</summary>
public sealed class StackedBars : Control
{
    private const double Gap = 2;

    public static readonly StyledProperty<IReadOnlyList<StackedBar>?> BarsProperty = AvaloniaProperty.Register<StackedBars, IReadOnlyList<StackedBar>?>(nameof(Bars));
    public static readonly StyledProperty<IBrush?> ErrorProperty = AvaloniaProperty.Register<StackedBars, IBrush?>(nameof(Error));
    public static readonly StyledProperty<IBrush?> WarningProperty = AvaloniaProperty.Register<StackedBars, IBrush?>(nameof(Warning));
    public static readonly StyledProperty<IBrush?> OtherProperty = AvaloniaProperty.Register<StackedBars, IBrush?>(nameof(Other));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<StackedBars, IBrush?>(nameof(Track));

    static StackedBars() => AffectsRender<StackedBars>(BarsProperty, ErrorProperty, WarningProperty, OtherProperty, TrackProperty);

    public IReadOnlyList<StackedBar>? Bars { get => GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    public IBrush? Error { get => GetValue(ErrorProperty); set => SetValue(ErrorProperty, value); }
    public IBrush? Warning { get => GetValue(WarningProperty); set => SetValue(WarningProperty, value); }
    public IBrush? Other { get => GetValue(OtherProperty); set => SetValue(OtherProperty, value); }

    /// <summary>A line under every bar, so quiet times are visible as such.</summary>
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public override void Render(DrawingContext context)
    {
        // Nothing drawn means no pointer events either; the tips need them over the whole area.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Bars is not { Count: > 0 } bars || Bounds.Width <= 0 || Bounds.Height <= 2)
            return;

        var top = Math.Max(1, bars.Max(b => b.Total));
        var step = Bounds.Width / bars.Count;
        var width = Math.Max(1, step - Gap);
        for (var i = 0; i < bars.Count; i++)
        {
            var x = i * step;
            if (Track is { } track)
                context.FillRectangle(track, new Rect(x, Bounds.Height - 1, width, 1));

            var y = Bounds.Height;
            Draw(bars[i].Other, Other);
            Draw(bars[i].Warnings, Warning);
            Draw(bars[i].Errors, Error);

            void Draw(int count, IBrush? brush)
            {
                if (count == 0 || brush is null)
                    return;
                // A single error among thousands of entries must still be seen.
                var height = Math.Min(y, Math.Max(2, Bounds.Height * count / top));
                y -= height;
                context.FillRectangle(brush, new Rect(x, y, width, height), 1);
            }
        }
    }

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Bars is not { Count: > 0 } bars || Bounds.Width <= 0)
            return;
        var index = Math.Clamp((int)(e.GetPosition(this).X / Bounds.Width * bars.Count), 0, bars.Count - 1);
        if (!Equals(ToolTip.GetTip(this), bars[index].Tip))
            ToolTip.SetTip(this, bars[index].Tip);
    }
}
