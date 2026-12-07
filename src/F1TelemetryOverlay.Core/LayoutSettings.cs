namespace F1TelemetryOverlay.Core;

public enum LayoutMode { Automatic, Practice, Qualifying, Race }
public enum DrivingWidget { Timing, Fuel, Ers, Weather }

/// <summary>
/// Session widgets. Fuel and ERS are separate so the deploy mode stays visible
/// while the fuel widget is busy warning about a deliberate under-fuel.
/// </summary>
public sealed record DrivingWidgets(OverlayWidgetSettings Timing, OverlayWidgetSettings Fuel,
    OverlayWidgetSettings Ers, OverlayWidgetSettings Weather)
{
    public static DrivingWidgets Default { get; } = new(Widget(true), Widget(false), Widget(false), Widget(false));
    private static OverlayWidgetSettings Widget(bool enabled) => new(enabled, true, 0.9, 1, null, null);
    public OverlayWidgetSettings Get(DrivingWidget id) => id switch
    {
        DrivingWidget.Timing => Timing,
        DrivingWidget.Fuel => Fuel,
        DrivingWidget.Ers => Ers,
        _ => Weather,
    };
    public DrivingWidgets Set(DrivingWidget id, OverlayWidgetSettings value) => id switch
    {
        DrivingWidget.Timing => this with { Timing = value },
        DrivingWidget.Fuel => this with { Fuel = value },
        DrivingWidget.Ers => this with { Ers = value },
        _ => this with { Weather = value },
    };
    public DrivingWidgets Map(Func<OverlayWidgetSettings, OverlayWidgetSettings> change) =>
        new(change(Timing), change(Fuel), change(Ers), change(Weather));
}

public sealed record LayoutPreset(OverlayWidgetSettings Pedals, OverlayWidgetSettings TyreWear,
    OverlayWidgetSettings Temperature, DrivingWidgets Driving)
{
    public static LayoutPreset Capture(AppSettings settings) => new(settings.PedalsOverlay,
        settings.TyreWearOverlay, settings.TemperatureOverlay, settings.Driving);
    public AppSettings Apply(AppSettings settings) => settings with
    {
        PedalsOverlay = Pedals, TyreWearOverlay = TyreWear, TemperatureOverlay = Temperature,
        Driving = Driving, OverlayTransparency = Pedals.Opacity,
    };
}

public sealed record SessionLayouts(LayoutPreset Practice, LayoutPreset Qualifying, LayoutPreset Race)
{
    public LayoutPreset Get(SessionLayout id) => id switch
    {
        SessionLayout.Practice => Practice, SessionLayout.Qualifying => Qualifying, _ => Race,
    };
    public SessionLayouts Set(SessionLayout id, LayoutPreset preset) => id switch
    {
        SessionLayout.Practice => this with { Practice = preset },
        SessionLayout.Qualifying => this with { Qualifying = preset },
        _ => this with { Race = preset },
    };
    public static SessionLayouts Create(AppSettings settings)
    {
        LayoutPreset practice = LayoutPreset.Capture(settings);
        LayoutPreset qualifying = practice with
        {
            Pedals = practice.Pedals with { Enabled = false },
            Temperature = practice.Temperature with { Enabled = true },
            TyreWear = practice.TyreWear with { Enabled = false },
            // Rain decides qualifying and race strategy, so both start with the forecast.
            Driving = practice.Driving with { Weather = practice.Driving.Weather with { Enabled = true } },
        };
        LayoutPreset race = qualifying with
        {
            Temperature = practice.Temperature with { Enabled = false },
            TyreWear = practice.TyreWear with { Enabled = true },
            Driving = qualifying.Driving with
            {
                Timing = practice.Driving.Timing with { Enabled = false },
                Fuel = practice.Driving.Fuel with { Enabled = true },
                Ers = practice.Driving.Ers with { Enabled = true },
            },
        };
        return new(practice, qualifying, race);
    }
}
