using System.Globalization;

namespace F1TelemetryOverlay.Core;

public enum DisplayTone { Normal, Muted, Good, Warning, Danger }
public sealed record DisplayLine(string Text, DisplayTone Tone = DisplayTone.Normal);
public sealed record WidgetDisplay(string Label, DisplayLine Main, DisplayLine Detail, DisplayLine Footer)
{
    public DisplayLine? Extra { get; init; }
}
public sealed record DrivingDisplay(SessionLayout? DetectedLayout, WidgetDisplay Timing, WidgetDisplay Fuel,
    WidgetDisplay Ers, WeatherDisplay Weather)
{
    public WidgetDisplay Get(DrivingWidget widget) => widget switch
    {
        DrivingWidget.Timing => Timing,
        DrivingWidget.Fuel => Fuel,
        DrivingWidget.Ers => Ers,
        _ => Weather.Text,
    };
}

/// <summary>Thread-safe session state, sampled by the UI rather than queueing every UDP packet.</summary>
public sealed class DrivingState
{
    private readonly object _gate = new();
    private readonly SessionBestTracker _tracker = new();
    private readonly Queue<ulong> _retired = new();
    private SessionIdentity? _identity;
    private SessionTelemetry? _session;
    private LapTelemetry? _laps;
    private FuelTelemetry? _fuel;
    private ParticipantsTelemetry? _participants;
    private LapTiming? _timing;
    private uint? _historyFrame;
    private FuelTelemetry? _previousFuel;
    private ErsUsage? _lastLapUsage;
    private long _lastLapUsageAt;
    private double? _fuelAtLapStart;
    private double? _lastLapFuelKg;
    private readonly WeatherTracker _weather = new();

    /// <summary>ERS store capacity in F1 Modern (4 MJ).</summary>
    public const double ErsStoreJoules = 4_000_000;

    public void Clear()
    {
        lock (_gate)
        {
            _identity = null;
            _retired.Clear();
            ClearData();
        }
    }

    private void ClearData()
    {
        _session = null; _laps = null; _fuel = null; _participants = null; _timing = null;
        _tracker.Reset();
        _tracker.SetTrackLength(0);
        _historyFrame = null;
        _previousFuel = null; _lastLapUsage = null; _lastLapUsageAt = 0;
        _fuelAtLapStart = null; _lastLapFuelKg = null;
        _weather.Reset();
    }

    private bool Accept(SessionIdentity identity)
    {
        if (_identity is not null && _identity.Uid != identity.Uid)
        {
            if (_retired.Contains(identity.Uid)) return false;
            _retired.Enqueue(_identity.Uid);
            if (_retired.Count > 16) _retired.Dequeue();
            ClearData();
        }
        else if (_identity is not null && _identity.Player != identity.Player) ClearData();
        _identity = identity;
        return true;
    }

    public void Receive(SessionTelemetry value)
    {
        lock (_gate)
        {
            if (!Accept(value.Identity) || (_session is not null && value.Identity.Frame < _session.Identity.Frame)) return;
            _session = value;
            _tracker.SetTrackLength(value.TrackLength);
            _weather.Receive(value);
        }
    }
    public void Receive(LapTelemetry value)
    {
        lock (_gate)
        {
            if (!Accept(value.Identity)) return;
            LapTiming? timing = _tracker.Update(value);
            if (timing is null) return;
            if (_laps is not null)
            {
                CarLap previous = _laps.Cars[_laps.Identity.Player], current = value.Cars[value.Identity.Player];
                if (value.Identity.Time < _laps.Identity.Time || current.Lap < previous.Lap)
                { _lastLapUsage = null; _previousFuel = null; _fuelAtLapStart = null; _lastLapFuelKg = null; }
                else if (current.Lap != previous.Lap)
                {
                    double? fuelNow = _fuel is not null && Fresh(_fuel.Timestamp, value.Timestamp) ? _fuel.FuelKg : null;
                    _lastLapFuelKg = current.Lap == previous.Lap + 1 && previous.PitStatus == 0 &&
                        _fuelAtLapStart - fuelNow is double used && used is > 0 and < 10 ? used : null;
                    _fuelAtLapStart = fuelNow;
                    FuelTelemetry? end = _fuel;
                    if (end?.DeployedJoules < _previousFuel?.DeployedJoules) end = _previousFuel;
                    _lastLapUsage = current.Lap == previous.Lap + 1 && previous.PitStatus == 0 &&
                        _session is not null && previous.Distance >= _session.TrackLength - 200 &&
                        end is not null && Fresh(end.Timestamp, value.Timestamp)
                        ? ErsUsage.From(end, _session.Formula) : null;
                    _lastLapUsageAt = value.Timestamp;
                }
            }
            _laps = value;
            _timing = timing;
            _weather.Receive(value);
        }
    }
    public void Receive(FuelTelemetry value)
    {
        lock (_gate)
        {
            if (Accept(value.Identity) && (_fuel is null || value.Identity.Frame >= _fuel.Identity.Frame))
            { _previousFuel = _fuel; _fuel = value; }
        }
    }
    public void Receive(TyreSetTelemetry value)
    {
        lock (_gate)
        {
            if (Accept(value.Identity)) _weather.Receive(value);
        }
    }

    /// <summary>Car-damage packets carry no session identity; freshness limits their use.</summary>
    public void Receive(TyreWearTelemetry value)
    {
        lock (_gate) _weather.Receive(value);
    }

    public void Receive(ParticipantsTelemetry value)
    {
        lock (_gate)
        {
            if (Accept(value.Identity) && (_participants is null || value.Identity.Frame >= _participants.Identity.Frame)) _participants = value;
        }
    }

    public void Receive(HistoryTelemetry value)
    {
        lock (_gate)
        {
            if (!Accept(value.Identity) || (_historyFrame.HasValue && value.Identity.Frame < _historyFrame)) return;
            // After a flashback, ignore history from the abandoned future until the stream catches up.
            if (_laps is not null && value.Identity.Time > _laps.Identity.Time + 2) return;
            _historyFrame = value.Identity.Frame;
            _tracker.UpdateHistory(value);
        }
    }

    public DrivingDisplay Snapshot(long now)
    {
        lock (_gate)
        {
            bool sessionFresh = Fresh(_session?.Timestamp, now);
            bool blocked = sessionFresh && (_session!.Paused || _session.Spectating);
            bool lapsFresh = Fresh(_laps?.Timestamp, now) && !blocked;
            bool fuelFresh = Fresh(_fuel?.Timestamp, now) && !blocked;
            string situation = !sessionFresh ? "Waiting for session" : _session!.Spectating ? "SPECTATING" :
                _session.Paused ? "PAUSED" : _session.SafetyCar switch
                { 1 => "SAFETY CAR", 2 => "VIRTUAL SAFETY CAR", 3 => "FORMATION LAP", _ => "" };
            if (situation == "" && fuelFresh) situation = _fuel!.Flag switch { 2 => "BLUE FLAG", 3 => "YELLOW FLAG", _ => "" };
            if (situation == "" && sessionFresh)
                situation = $"{_session!.Layout?.ToString().ToUpperInvariant() ?? "SESSION"}  ·  {_session.SecondsLeft / 60}:{_session.SecondsLeft % 60:00}";
            DisplayLine footer = new(situation, situation.Contains("FLAG") || situation.Contains("SAFETY") ? DisplayTone.Warning : DisplayTone.Muted);
            WidgetDisplay timing = Empty("SESSION BEST", footer);
            WidgetDisplay fuel = Empty("FUEL", footer);
            WidgetDisplay ers = Empty("ERS", footer);
            if (lapsFresh && _timing is not null && _laps is not null)
            {
                CarLap player = _laps.Cars[_laps.Identity.Player];
                DisplayLine delta = _timing.DeltaSeconds is double d
                    ? new(Signed(d), d <= 0 ? DisplayTone.Good : DisplayTone.Warning) : new("—", DisplayTone.Muted);
                if (player.Invalid) delta = new(delta.Text + "  INVALID", DisplayTone.Danger);
                else if (player.PitStatus != 0) delta = new("PIT", DisplayTone.Warning);
                else if (player.DriverStatus == 3) delta = new("OUT LAP", DisplayTone.Muted);
                else if (player.DriverStatus == 0) delta = new("GARAGE", DisplayTone.Muted);
                string sectors = $"S1 {Sector(_timing.Sector1DeltaMs)}  S2 {Sector(_timing.Sector2DeltaMs)}  S3 {Sector(_timing.Sector3DeltaMs)}";
                string best = _timing.BestMs is uint ms ? $"BEST {LapTime(ms)}" : "Complete a valid lap";
                timing = new($"SESSION BEST · {LapTime(_timing.CurrentMs)}", delta, new(sectors, DisplayTone.Muted), new(best, DisplayTone.Muted));
                if (situation.Contains("FLAG") || situation.Contains("SAFETY"))
                    timing = timing with { Footer = footer };
            }
            if (fuelFresh)
            {
                bool race = sessionFresh && _session!.Layout == SessionLayout.Race;
                bool flagged = situation.Contains("FLAG") || situation.Contains("SAFETY");
                fuel = BuildFuel(_fuel!, race, lapsFresh ? _laps : null, flagged ? footer : null);
                ers = BuildErs(_fuel!, sessionFresh ? _session?.Formula : null, now, flagged ? footer : null);
            }
            WeatherDisplay weather = _weather.Snapshot(now, blocked, footer);
            return new(sessionFresh ? _session?.Layout : null, timing, fuel, ers, weather);
        }
    }

    private WidgetDisplay BuildFuel(FuelTelemetry f, bool race, LapTelemetry? laps, DisplayLine? flag)
    {
        string kg = f.FuelKg.ToString("0.0", CultureInfo.InvariantCulture);
        string? last = _lastLapFuelKg is double lastUsed ? $"LAST {lastUsed.ToString("0.00", CultureInfo.InvariantCulture)} kg/lap" : null;
        if (!race)
            return new("FUEL", new($"{kg} kg"), new(last ?? "Usage after a full lap", DisplayTone.Muted),
                new($"MFD {Signed(f.FuelDeltaLaps)} laps", DisplayTone.Muted)) { Extra = flag };

        bool deficit = f.FuelDeltaLaps < 0;
        DisplayLine footer = new("TARGET — kg/lap", DisplayTone.Muted);
        DisplayLine? extra = deficit ? new("FUEL DEFICIT", DisplayTone.Danger) : null;
        if (laps is not null && _session is { TotalLaps: > 0, TrackLength: > 0 } session &&
            laps.Identity.Player < laps.Cars.Count)
        {
            CarLap player = laps.Cars[laps.Identity.Player];
            double left = session.TotalLaps - (player.Lap - 1) - Math.Clamp(player.Distance / session.TrackLength, 0, 1);
            if (left > 0.05)
            {
                double target = f.FuelKg / left;
                bool over = _lastLapFuelKg > target;
                footer = new($"TARGET {target.ToString("0.00", CultureInfo.InvariantCulture)} kg/lap · {left.ToString("0.0", CultureInfo.InvariantCulture)} laps left",
                    over ? DisplayTone.Warning : DisplayTone.Muted);
                // Lift-and-coast target: how much less than last lap to use on each remaining lap.
                if (deficit && _lastLapFuelKg is double lastLap && lastLap > target)
                    extra = new($"FUEL DEFICIT · SAVE {(lastLap - target).ToString("0.00", CultureInfo.InvariantCulture)} kg/lap", DisplayTone.Danger);
            }
        }
        return new("FUEL · RACE", new($"{Signed(f.FuelDeltaLaps)} LAPS", deficit ? DisplayTone.Danger : DisplayTone.Normal),
            new(last is null ? $"{kg} kg in tank" : $"{kg} kg · {last}"), footer) { Extra = extra ?? flag };
    }

    private WidgetDisplay BuildErs(FuelTelemetry f, byte? formula, long now, DisplayLine? flag)
    {
        DisplayLine mode = f.DeployMode switch
        {
            0 => new("NONE", DisplayTone.Muted),
            1 => new("MEDIUM"),
            2 => new("HOTLAP", DisplayTone.Good),
            3 => new("OVERTAKE", DisplayTone.Warning),
            _ => new("—", DisplayTone.Muted),
        };
        double battery = Math.Clamp(f.EnergyJoules / ErsStoreJoules, 0, 1);
        DisplayLine store = new($"BATTERY {battery * 100:0}% · {(f.EnergyJoules / 1e6).ToString("0.00", CultureInfo.InvariantCulture)} MJ",
            battery < 0.15 ? DisplayTone.Danger : battery < 0.35 ? DisplayTone.Warning : DisplayTone.Normal);
        ErsUsage? usage = ErsUsage.From(f, formula);
        string used = usage is null ? "USED — / — MJ"
            : $"USED {usage.UsedMj.ToString("0.00", CultureInfo.InvariantCulture)} / {(usage.AllowanceMj is double cap ? cap.ToString("0.00", CultureInfo.InvariantCulture) : "—")} · GEN {usage.GeneratedMj.ToString("0.00", CultureInfo.InvariantCulture)} MJ";
        DisplayLine extra = new(usage?.ExtraAvailableMj is double more
            ? $"EXTRA ≤{more.ToString("0.00", CultureInfo.InvariantCulture)} MJ deployable" : "EXTRA — MJ", DisplayTone.Muted);
        if (_lastLapUsage is not null && now - _lastLapUsageAt is >= 0 and < 10000)
            extra = new($"LAST ≈ {_lastLapUsage.UsedMj.ToString("0.00", CultureInfo.InvariantCulture)} used · {_lastLapUsage.GeneratedMj.ToString("0.00", CultureInfo.InvariantCulture)} gen MJ", DisplayTone.Muted);
        if (flag is not null) extra = flag;
        return new("ERS MODE", mode, store, new(used, DisplayTone.Muted)) { Extra = extra };
    }

    private static WidgetDisplay Empty(string label, DisplayLine footer) => new(label, new("—", DisplayTone.Muted), new("Waiting for telemetry", DisplayTone.Muted), footer);
    private static bool Fresh(long? timestamp, long now) => timestamp.HasValue && now >= timestamp && now - timestamp <= 1500;
    private static string Signed(double value) => value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
    private static string Sector(int? ms) => ms.HasValue ? Signed(ms.Value / 1000d) : "—";
    private static string LapTime(uint ms) => $"{ms / 60000}:{ms / 1000 % 60:00}.{ms % 1000:000}";
}
