using System.Windows.Threading;
using F1TelemetryOverlay.Core;

namespace F1TelemetryOverlay.Wpf;

public partial class App
{
    private readonly DrivingState _drivingState = new();
    private readonly Dictionary<DrivingWidget, DrivingWindow> _drivingWindows = [];
    private DispatcherTimer? _drivingTimer;

    private void InitializeDriving()
    {
        _settings = _settings with { Layouts = _settings.Layouts ?? SessionLayouts.Create(_settings) };
        foreach (DrivingWidget kind in Enum.GetValues<DrivingWidget>())
        {
            DrivingWindow window = new(kind, ShowControlMenu);
            window.ApplySettings(_settings.Driving.Get(kind));
            window.DragCompleted += (left, top) => PersistPosition(_settings with
            {
                Driving = _settings.Driving.Set(kind, _settings.Driving.Get(kind) with { Left = left, Top = top }),
            });
            _drivingWindows.Add(kind, window);
        }
        _drivingTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _drivingTimer.Tick += (_, _) => RefreshDriving();
        _drivingTimer.Start();
        RefreshDriving();
    }

    private void ConnectDriving(TelemetryReceiver receiver)
    {
        receiver.SessionReceived += value => { if (!_demoEnabled) _drivingState.Receive(value); };
        receiver.LapsReceived += value => { if (!_demoEnabled) _drivingState.Receive(value); };
        receiver.FuelReceived += value => { if (!_demoEnabled) _drivingState.Receive(value); };
        receiver.ParticipantsReceived += value => { if (!_demoEnabled) _drivingState.Receive(value); };
        receiver.HistoryReceived += value => { if (!_demoEnabled) _drivingState.Receive(value); };
        receiver.TyreSetsReceived += value => { if (!_demoEnabled) _drivingState.Receive(value); };
    }

    private void RefreshDriving()
    {
        DrivingDisplay display = _drivingState.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (_demoEnabled) display = DemoDisplay();
        if (_settings.LayoutMode == LayoutMode.Automatic && display.DetectedLayout is SessionLayout layout &&
            layout != _settings.ActiveLayout && _settingsWindow is null && !_isArranging)
            SwitchLayout(layout);
        foreach ((DrivingWidget kind, DrivingWindow window) in _drivingWindows) window.Update(display.Get(kind));
        _drivingWindows[DrivingWidget.Weather].UpdateForecast(display.Weather.Slots);
    }

    private static DrivingDisplay DemoDisplay()
    {
        DisplayLine demo = new("DEMO · SAMPLE DATA", DisplayTone.Muted);
        return new(null,
            new("SESSION BEST", new("−0.25", DisplayTone.Good), new("S1 −0.12   S2 −0.13"), demo),
            new("FUEL · DEMO", new("-0.40 LAPS", DisplayTone.Danger), new("31.2 kg · LAST 1.64 kg/lap"),
                new("TARGET 1.58 kg/lap · 19.7 laps left", DisplayTone.Warning)) { Extra = new("FUEL DEFICIT · SAVE 0.06 kg/lap", DisplayTone.Danger) },
            new("ERS MODE", new("OVERTAKE", DisplayTone.Warning), new("BATTERY 62% · 2.48 MJ"),
                new("USED 2.30 / 4.00 · GEN 1.20 MJ", DisplayTone.Muted)) { Extra = demo },
            new(new WidgetDisplay("LIGHT CLOUD · TRACK 31° · AIR 22°", new("BOX IN 2 LAPS → INTERS", DisplayTone.Warning),
                new("Light rain likely from +10 min (74%) · ~35 min"), new("TRACK DRY (EST) · FIELD 0% INT/WET · CONF MED", DisplayTone.Muted))
                { Extra = demo }, WeatherTimeline.DemoSlots));
    }

    private void ApplyDrivingSettings()
    {
        foreach ((DrivingWidget kind, DrivingWindow window) in _drivingWindows)
            window.ApplySettings(_settings.Driving.Get(kind));
    }

    private static AppSettings CaptureLayout(AppSettings settings) => settings with
    {
        Layouts = (settings.Layouts ?? SessionLayouts.Create(settings)).Set(settings.ActiveLayout, LayoutPreset.Capture(settings)),
    };

    internal bool SelectLayoutMode(LayoutMode mode)
    {
        AppSettings candidate = CaptureLayout(_settings) with { LayoutMode = mode };
        SessionLayout target = mode switch
        {
            LayoutMode.Practice => SessionLayout.Practice,
            LayoutMode.Qualifying => SessionLayout.Qualifying,
            LayoutMode.Race => SessionLayout.Race,
            _ => _drivingState.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).DetectedLayout ?? candidate.ActiveLayout,
        };
        candidate = candidate.Layouts!.Get(target).Apply(candidate) with { ActiveLayout = target };
        return TrySaveSettings(candidate, out _);
    }

    private void SwitchLayout(SessionLayout target)
    {
        if (_isArranging) return;
        AppSettings saved = CaptureLayout(_settings);
        TrySaveSettings(saved.Layouts!.Get(target).Apply(saved) with { ActiveLayout = target }, out _);
    }
}
