using System.Globalization;
using System.Windows;
using System.Windows.Media;
using F1TelemetryOverlay.Core;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace F1TelemetryOverlay.Wpf;

/// <summary>
/// Compact forecast strip: one column per forecast slot with its time offset, a
/// weather icon, and the rain chance. Blue marks likely rain; an amber outline marks
/// a slot the forecast shows as dry but the risk model treats as possible rain.
/// </summary>
internal sealed class WeatherTimeline : FrameworkElement
{
    internal const double PreferredHeight = 46;
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush Muted = Frozen(Color.FromRgb(127, 140, 154));
    private static readonly Brush Text = Frozen(Color.FromRgb(215, 222, 230));
    private static readonly Brush RainText = Frozen(Color.FromRgb(96, 176, 255));
    private static readonly Brush Amber = Frozen(Color.FromRgb(255, 194, 74));
    private static readonly Brush Cell = Frozen(Color.FromArgb(150, 27, 38, 51));
    private static readonly Brush RainCell = Frozen(Color.FromArgb(150, 24, 64, 112));
    private static readonly Brush Sun = Frozen(Color.FromRgb(255, 216, 74));
    private static readonly Brush LightCloud = Frozen(Color.FromRgb(201, 211, 221));
    private static readonly Brush DarkCloud = Frozen(Color.FromRgb(133, 146, 160));
    private static readonly Brush StormCloud = Frozen(Color.FromRgb(93, 104, 118));
    private static readonly Pen RainDrop = FrozenPen(Color.FromRgb(96, 176, 255), 1.4);
    private static readonly Pen Bolt = FrozenPen(Color.FromRgb(255, 216, 74), 1.4);
    private static readonly Pen RiskOutline = FrozenPen(Color.FromRgb(255, 194, 74), 1.2);
    private IReadOnlyList<ForecastSlot> _slots = [];

    internal WeatherTimeline()
    {
        Height = PreferredHeight;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    internal IReadOnlyList<ForecastSlot> Slots => _slots;

    internal void SetSlots(IReadOnlyList<ForecastSlot> slots)
    {
        if (ReferenceEquals(slots, _slots) || (slots.Count == _slots.Count && slots.SequenceEqual(_slots))) return;
        _slots = slots;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsFinite(availableSize.Width) ? availableSize.Width : 280, PreferredHeight);

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_slots.Count == 0)
        {
            Label(dc, "No forecast for this session", width / 2, 16, 10, Muted, dpi);
            return;
        }
        double slot = width / _slots.Count;
        for (int i = 0; i < _slots.Count; i++)
        {
            ForecastSlot s = _slots[i];
            double x = i * slot, cx = x + slot / 2;
            bool likely = s.Probability >= 0.5;
            Label(dc, s.Label, cx, 0, 9, i == 0 ? Text : Muted, dpi);
            Rect cell = new(x + 2, 13, Math.Max(0, slot - 4), 19);
            dc.DrawRoundedRectangle(likely ? RainCell : Cell, s.HiddenRisk && !likely ? RiskOutline : null, cell, 4, 4);
            Icon(dc, s.Weather, cx, 22.5);
            Brush percent = likely ? RainText : s.HiddenRisk ? Amber : Muted;
            Label(dc, s.RainPercentage.ToString(CultureInfo.InvariantCulture) + "%", cx, 33, 10, percent, dpi);
        }
    }

    private static void Icon(DrawingContext dc, WeatherKind weather, double cx, double cy)
    {
        switch (weather)
        {
            case WeatherKind.Clear:
                dc.DrawEllipse(Sun, null, new Point(cx, cy), 4.5, 4.5);
                break;
            case WeatherKind.LightCloud:
                dc.DrawEllipse(Sun, null, new Point(cx - 3, cy - 2.5), 3.5, 3.5);
                Cloud(dc, cx + 1.5, cy + 1, LightCloud, 0.8);
                break;
            case WeatherKind.Overcast:
                Cloud(dc, cx, cy, DarkCloud, 1);
                break;
            default:
                Cloud(dc, cx, cy - 2.5, weather == WeatherKind.LightRain ? DarkCloud : StormCloud, 0.9);
                if (weather == WeatherKind.Storm)
                {
                    StreamGeometry bolt = new();
                    using (StreamGeometryContext g = bolt.Open())
                    {
                        g.BeginFigure(new Point(cx + 1, cy + 0.5), false, false);
                        g.LineTo(new Point(cx - 1.5, cy + 4), true, false);
                        g.LineTo(new Point(cx + 1, cy + 4), true, false);
                        g.LineTo(new Point(cx - 1, cy + 7.5), true, false);
                    }
                    bolt.Freeze();
                    dc.DrawGeometry(null, Bolt, bolt);
                    break;
                }
                int drops = weather == WeatherKind.LightRain ? 2 : 3;
                for (int d = 0; d < drops; d++)
                {
                    double dx = cx + (d - (drops - 1) / 2d) * 3.5;
                    dc.DrawLine(RainDrop, new Point(dx + 0.8, cy + 1.5), new Point(dx - 0.8, cy + 5.5));
                }
                break;
        }
    }

    private static void Cloud(DrawingContext dc, double cx, double cy, Brush fill, double scale)
    {
        dc.DrawEllipse(fill, null, new Point(cx - 3 * scale, cy + 1 * scale), 3.8 * scale, 2.8 * scale);
        dc.DrawEllipse(fill, null, new Point(cx + 0.5 * scale, cy - 1 * scale), 3.8 * scale, 3.5 * scale);
        dc.DrawEllipse(fill, null, new Point(cx + 3.8 * scale, cy + 1.2 * scale), 3 * scale, 2.6 * scale);
    }

    private static void Label(DrawingContext dc, string text, double cx, double y, double size, Brush brush, double dpi)
    {
        FormattedText formatted = new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush, dpi);
        dc.DrawText(formatted, new Point(cx - formatted.Width / 2, y));
    }

    private static Brush Frozen(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double thickness)
    {
        Pen pen = new(Frozen(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    /// <summary>Sample forecast for demo mode and the Hub preview.</summary>
    internal static IReadOnlyList<ForecastSlot> DemoSlots { get; } =
    [
        new("NOW", WeatherKind.LightCloud, 5, 0.05, false),
        new("+5", WeatherKind.Overcast, 20, 0.28, false),
        new("+10", WeatherKind.LightRain, 70, 0.74, false),
        new("+15", WeatherKind.HeavyRain, 85, 0.88, false),
        new("+30", WeatherKind.LightRain, 60, 0.66, false),
        new("+45", WeatherKind.Overcast, 30, 0.47, true),
        new("+60", WeatherKind.LightCloud, 10, 0.12, false),
    ];
}
