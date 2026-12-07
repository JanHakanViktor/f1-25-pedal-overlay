using System.Windows;
using System.Windows.Controls;
using F1TelemetryOverlay.Core;
using F1TelemetryOverlay.Wpf;
using Xunit;

namespace F1TelemetryOverlay.Wpf.Tests;

public sealed class InstantSettingsTests
{
    [Fact]
    public void TogglesScaleResetAndInvalidTextApplyWithoutSaveOrClosing()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                AppSettings settings = AppSettings.Default;
                int writes = 0;
                SettingsWindow hub = new(settings, v => { settings = v; writes++; return (true, ""); }, currentSettings: () => settings);
                try
                {
                    Assert.Equal(0, writes);
                    Assert.Null(hub.FindName("RelativeEnabledToggle"));
                    Assert.Equal(Visibility.Collapsed, ((Button)hub.FindName("SaveButton")).Visibility);
                    ((CheckBox)hub.FindName("FuelEnabledToggle")).IsChecked = true;
                    Assert.True(settings.Driving.Fuel.Enabled);
                    ((Slider)hub.FindName("FuelScaleSlider")).Value = 1.6;
                    Assert.Equal(1.6, settings.Driving.Fuel.Scale);
                    ((CheckBox)hub.FindName("FuelEnabledToggle")).IsChecked = false;
                    Assert.False(settings.Driving.Fuel.Enabled);
                    settings = settings with { Driving = settings.Driving with { Fuel = settings.Driving.Fuel with { Left = 500, Top = 400 } } };
                    ((Button)hub.FindName("FuelResetPositionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Null(settings.Driving.Fuel.Left);
                    Assert.Null(settings.Driving.Fuel.Top);
                    var portField = typeof(SettingsWindow).GetField("_udpPort", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    ((TextBox)portField.GetValue(hub)!).Text = "invalid";
                    ((CheckBox)hub.FindName("TyreWearEnabledToggle")).IsChecked = true;
                    Assert.True(settings.TyreWearOverlay.Enabled);
                    Assert.Equal(20777, settings.UdpPort);
                }
                finally { hub.Close(); }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
