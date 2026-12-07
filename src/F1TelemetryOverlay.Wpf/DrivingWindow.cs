using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using F1TelemetryOverlay.Core;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;

namespace F1TelemetryOverlay.Wpf;

internal sealed class DrivingWindow : Window
{
    private readonly DrivingWidget _kind;
    private readonly TextBlock _label = Text(10);
    private readonly TextBlock _main;
    private readonly TextBlock _detail = Text(13);
    private readonly TextBlock _footer = Text(11);
    private readonly TextBlock _extra = Text(11);
    private bool _locked = true;
    private bool _arranging;
    private readonly Border _border;
    private readonly WeatherTimeline? _timeline;
    private OverlayWidgetSettings _settings = DrivingWidgets.Default.Timing;
    internal event Action<double, double>? DragCompleted;

    /// <summary>Unscaled size: the weather widget is taller to fit its forecast strip.</summary>
    internal static Size BaseSize(DrivingWidget kind) => kind == DrivingWidget.Weather ? new(310, 168) : new(280, 116);

    internal Size UnscaledSize { get; }

    internal DrivingWindow(DrivingWidget kind, Action menu)
    {
        _kind = kind;
        UnscaledSize = BaseSize(kind);
        _main = Text(kind switch { DrivingWidget.Timing => 27, DrivingWidget.Weather => 19, _ => 23 });
        Title = $"F1 25 — {kind}";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Width = UnscaledSize.Width;
        Height = UnscaledSize.Height;
        StackPanel panel = new() { Margin = new Thickness(12, 9, 12, 9) };
        panel.Children.Add(_label);
        if (kind == DrivingWidget.Weather)
        {
            _timeline = new WeatherTimeline { Margin = new Thickness(-2, 1, -2, 3) };
            panel.Children.Add(_timeline);
            _detail.FontSize = 12;
        }
        foreach (TextBlock line in new[] { _main, _detail, _footer, _extra }) panel.Children.Add(line);
        _label.Foreground = Brushes.LightSlateGray;
        _label.Margin = new Thickness(0, 0, 0, 3);
        _main.FontWeight = FontWeights.SemiBold;
        _footer.Margin = new Thickness(0, 4, 0, 0);
        _border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(220, 13, 18, 25)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 80)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
            Child = new Viewbox { Child = new Border { Width = UnscaledSize.Width, Height = UnscaledSize.Height, Child = panel } },
        };
        Content = _border;
        SourceInitialized += (_, _) => UpdateNative();
        MouseRightButtonUp += (_, _) => menu();
        MouseLeftButtonDown += (_, e) =>
        {
            if ((_locked && !_arranging) || e.ButtonState != MouseButtonState.Pressed) return;
            DragMove();
            DragCompleted?.Invoke(Left, Top);
        };
    }

    internal void ApplySettings(OverlayWidgetSettings settings)
    {
        _settings = settings;
        _locked = settings.Locked;
        Width = UnscaledSize.Width * settings.Scale;
        Height = UnscaledSize.Height * settings.Scale;
        Opacity = settings.Opacity;
        Rect area = SystemParameters.WorkArea;
        Left = settings.Left ?? area.Left + 36;
        Top = settings.Top ?? area.Top + 80 + (int)_kind * 132;
        EnsureVisible();
        UpdateNative();
    }

    internal void SetArrangeMode(bool arranging)
    {
        _arranging = arranging;
        _border.BorderBrush = arranging ? Brushes.DeepSkyBlue : new SolidColorBrush(Color.FromRgb(51, 65, 80));
        UpdateNative();
    }

    internal void SetLocked(bool locked)
    {
        _locked = locked;
        _settings = _settings with { Locked = locked };
        UpdateNative();
    }

    private void UpdateNative()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        long style = TyreWearNativeMethods.GetWindowLongPtr(hwnd, -20).ToInt64();
        style |= TyreWearNativeMethods.WsExNoActivate | TyreWearNativeMethods.WsExToolWindow;
        style = _locked && !_arranging ? style | 0x20L : style & ~0x20L;
        TyreWearNativeMethods.SetWindowLongPtr(hwnd, -20, new IntPtr(style));
    }

    internal void ShowInactive()
    {
        EnsureVisible();
        if (!IsVisible) Show();
        NativeMethods.ShowWindow(new WindowInteropHelper(this).Handle, 4);
    }

    private void EnsureVisible()
    {
        Rect screen = new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (double.IsFinite(Left) && double.IsFinite(Top) && screen.IntersectsWith(new Rect(Left, Top, Width, Height))) return;
        Left = SystemParameters.WorkArea.Left + 36;
        Top = SystemParameters.WorkArea.Top + 80 + (int)_kind * 132;
    }

    internal void Update(WidgetDisplay display)
    {
        _label.Text = display.Label;
        _label.Foreground = display.Label.Contains("FLAG") || display.Label.Contains("SAFETY") ? Brushes.Gold : Brushes.LightSlateGray;
        Set(_main, display.Main);
        Set(_detail, display.Detail);
        Set(_footer, display.Footer);
        _extra.Visibility = display.Extra is null ? Visibility.Collapsed : Visibility.Visible;
        if (display.Extra is not null) Set(_extra, display.Extra);
    }

    internal void UpdateForecast(IReadOnlyList<ForecastSlot> slots) => _timeline?.SetSlots(slots);

    internal IReadOnlyList<ForecastSlot> ForecastSlots => _timeline?.Slots ?? [];

    private static TextBlock Text(double size) => new()
    {
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = size,
        Foreground = Brushes.WhiteSmoke, TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private static void Set(TextBlock text, DisplayLine line)
    {
        text.Text = line.Text;
        text.Foreground = line.Tone switch
        {
            DisplayTone.Good => Brushes.MediumSpringGreen,
            DisplayTone.Warning => Brushes.Gold,
            DisplayTone.Danger => Brushes.Salmon,
            DisplayTone.Muted => Brushes.LightSlateGray,
            _ => Brushes.WhiteSmoke,
        };
    }
}
