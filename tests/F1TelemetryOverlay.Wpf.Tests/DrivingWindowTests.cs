using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using F1TelemetryOverlay.Core;
using F1TelemetryOverlay.Wpf;
using Xunit;

namespace F1TelemetryOverlay.Wpf.Tests;

public sealed class DrivingWindowTests
{
    [Fact]
    public void DrivingWidgetsRenderAndKeepNativeClickThroughDuringLocking()
    {
        Sta(() =>
        {
            var samples = new[]
            {
                new WidgetDisplay("SESSION BEST · 1:05.340", new("−0.25", DisplayTone.Good), new("S1 −0.12  S2 −0.13  S3 —", DisplayTone.Muted), new("BEST 1:28.452", DisplayTone.Muted)),
                new WidgetDisplay("FUEL · RACE", new("-0.80 LAPS", DisplayTone.Danger), new("20.0 kg · LAST 1.64 kg/lap"),
                    new("TARGET 1.58 kg/lap · 12.7 laps left", DisplayTone.Warning)) { Extra = new("FUEL DEFICIT · SAVE 0.06 kg/lap", DisplayTone.Danger) },
                new WidgetDisplay("ERS MODE", new("OVERTAKE", DisplayTone.Warning), new("BATTERY 62% · 2.48 MJ"),
                    new("USED 2.30 / 4.00 · GEN 1.20 MJ", DisplayTone.Muted)) { Extra = new("EXTRA ≤1.70 MJ deployable", DisplayTone.Muted) },
                new WidgetDisplay("LIGHT CLOUD · TRACK 31° · AIR 22°", new("BOX IN 2 LAPS → INTERS", DisplayTone.Warning),
                    new("Light rain likely from +10 min (74%) · ~35 min"), new("TRACK DRY (EST) · FIELD 0% INT/WET · CONF MED", DisplayTone.Muted))
                    { Extra = new("IF IT RAINS: BOX FOR INTERS ≈ LAP 14", DisplayTone.Warning) },
            };
            DrawingVisual composite = new();
            double x = 20;
            using (DrawingContext drawing = composite.RenderOpen())
            {
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(30, 38, 47)), null, new Rect(0, 0, 1240, 226));
                foreach (DrivingWidget kind in Enum.GetValues<DrivingWidget>())
                {
                    DrivingWindow window = new(kind, () => { });
                    try
                    {
                        Size size = DrivingWindow.BaseSize(kind);
                        window.ApplySettings(DrivingWidgets.Default.Get(kind) with { Opacity = 1 });
                        window.Update(samples[(int)kind]);
                        window.UpdateForecast(WeatherTimeline.DemoSlots);
                        Assert.Equal(kind == DrivingWidget.Weather ? 7 : 0, window.ForecastSlots.Count);
                        window.ShowInactive();
                        window.UpdateLayout();
                        IntPtr handle = new WindowInteropHelper(window).Handle;
                        Assert.NotEqual(0, TyreWearNativeMethods.GetWindowLongPtr(handle, -20).ToInt64() & 0x20);
                        window.SetArrangeMode(true);
                        Assert.Equal(0, TyreWearNativeMethods.GetWindowLongPtr(handle, -20).ToInt64() & 0x20);
                        window.SetArrangeMode(false);
                        Assert.NotEqual(0, TyreWearNativeMethods.GetWindowLongPtr(handle, -20).ToInt64() & 0x20);
                        RenderTargetBitmap image = new((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                        image.Render((Visual)window.Content);
                        Assert.True(HasInk(image), $"{kind} rendered nothing visible.");
                        drawing.DrawImage(image, new Rect(x, 20, size.Width, size.Height));
                        x += size.Width + 16;
                        window.ApplySettings(DrivingWidgets.Default.Get(kind) with { Scale = 1.5, Opacity = 0.7 });
                        // Native placement snaps to physical pixels on scaled displays.
                        Assert.InRange(window.Width, size.Width * 1.5 - 1, size.Width * 1.5 + 1);
                        Assert.InRange(window.Height, size.Height * 1.5 - 1, size.Height * 1.5 + 1);
                        Assert.Equal(0.7, window.Opacity);
                    }
                    finally { window.Close(); }
                }
            }
            RenderTargetBitmap bitmap = new(1240, 226, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(composite);
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream file = File.Create(Path.Combine(Path.GetTempPath(), "telemetry-driving-widgets.png"));
            encoder.Save(file);
        });
    }

    [Fact]
    public void HubSavesNewWidgetsPreservesDraggedPositionAndSwitchesLayoutsAfterSave()
    {
        Sta(() =>
        {
            AppSettings current = AppSettings.Default;
            int saves = 0;
            SettingsWindow window = new(current, candidate => { current = candidate; saves++; return (true, ""); },
                currentSettings: () => current, selectLayout: mode =>
                {
                    Assert.True(saves > 0);
                    Assert.True(current.Driving.Fuel.Enabled);
                    SessionLayouts layouts = SessionLayouts.Create(current);
                    current = layouts.Race.Apply(current) with { ActiveLayout = SessionLayout.Race, LayoutMode = mode, Layouts = layouts };
                    return true;
                });
            try
            {
                ((CheckBox)window.FindName("FuelEnabledToggle")).IsChecked = true;
                ((Slider)window.FindName("FuelScaleSlider")).Value = 1.3;
                current = current with { Driving = current.Driving with { Fuel = current.Driving.Fuel with { Left = 300, Top = 200 } } };
                ((Button)window.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(300, current.Driving.Fuel.Left);
                Assert.Equal(1.3, current.Driving.Fuel.Scale);
                ((ComboBox)window.FindName("LayoutModeSelector")).SelectedIndex = (int)LayoutMode.Race;
                Assert.Equal(SessionLayout.Race, current.ActiveLayout);
                Assert.Equal(LayoutMode.Race, current.LayoutMode);
                Assert.Null(window.FindName("RelativeEnabledToggle"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void HubOffersSeparateErsAndWeatherWidgets()
    {
        Sta(() =>
        {
            AppSettings current = AppSettings.Default;
            SettingsWindow window = new(current, candidate => { current = candidate; return (true, ""); }, currentSettings: () => current);
            try
            {
                ((CheckBox)window.FindName("ErsEnabledToggle")).IsChecked = true;
                Assert.True(current.Driving.Ers.Enabled);
                Assert.False(current.Driving.Fuel.Enabled);
                ((CheckBox)window.FindName("WeatherEnabledToggle")).IsChecked = true;
                ((Slider)window.FindName("WeatherScaleSlider")).Value = 1.2;
                Assert.True(current.Driving.Weather.Enabled);
                Assert.Equal(1.2, current.Driving.Weather.Scale);
                Assert.NotNull(window.FindName("WeatherResetPositionButton"));
            }
            finally { window.Close(); }
        });
    }

    private static bool HasInk(BitmapSource image)
    {
        int stride = image.PixelWidth * 4;
        byte[] pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        int bright = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i + 3] > 200 && pixels[i] + pixels[i + 1] + pixels[i + 2] > 300) bright++;
        return bright > 50;
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
