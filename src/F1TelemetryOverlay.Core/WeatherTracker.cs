using System.Globalization;

namespace F1TelemetryOverlay.Core;

public sealed record ForecastSlot(string Label, WeatherKind Weather, int RainPercentage, double Probability, bool HiddenRisk);

public sealed record WeatherDisplay(WidgetDisplay Text, IReadOnlyList<ForecastSlot> Slots)
{
    public StrategyAdvice? Advice { get; init; }
}

/// <summary>
/// Tracks weather, estimated track wetness, the player's tyres and the field's tyre
/// choices for one session, and turns them into tyre advice. Not thread-safe:
/// <see cref="DrivingState"/> serialises access.
/// </summary>
public sealed class WeatherTracker
{
    public const double DefaultPitLossSeconds = 22;
    private const int MaxSlots = 7;
    private SessionTelemetry? _session;
    private LapTelemetry? _laps;
    private TyreSetTelemetry? _tyres;
    private TyreWearTelemetry? _wear;
    private double _wetness;
    private bool _initialised;
    private float _lastTime;
    private bool _missedRain;
    private bool _wasRaining;
    private float _weatherSince;
    private readonly List<(double At, double Probability)> _predictions = [];
    private readonly List<double> _lapSeconds = [];
    private (long At, WeatherDisplay Display)? _cache;

    public double Wetness => _wetness;

    /// <summary>Rain fell when the forecast a few minutes earlier gave it little chance.</summary>
    public bool ForecastMissedRain => _missedRain;

    public void Reset()
    {
        _session = null; _laps = null; _tyres = null; _wear = null;
        _wetness = 0; _initialised = false; _lastTime = 0; _missedRain = false;
        _wasRaining = false; _weatherSince = 0;
        _predictions.Clear(); _lapSeconds.Clear(); _cache = null;
    }

    public void Receive(SessionTelemetry session)
    {
        float time = session.Identity.Time;
        bool raining = session.Weather.IsRain();
        if (!_initialised)
        {
            // Joining mid-session: assume the current weather has been settled for a while.
            _wetness = WetnessModel.Target(session.Weather);
            _initialised = true;
            _wasRaining = raining;
            _weatherSince = time;
        }
        else
        {
            double elapsed = time - _lastTime;
            // Paused sessions do not advance; flashbacks rewind and are not replayed.
            if (elapsed is > 0 and <= 10)
                _wetness = WetnessModel.Step(_wetness, session.Weather, session.TrackTemperature, elapsed);
            _wetness += (Calibrate(_wetness, session.Weather, session.Identity.Player) - _wetness) * 0.05;
        }
        if (raining != _wasRaining) { _wasRaining = raining; _weatherSince = time; }
        CheckPredictions(time, raining);
        RecordPredictions(session, time);
        _lastTime = time;
        _session = session;
        _cache = null;
    }

    public void Receive(LapTelemetry laps)
    {
        int player = laps.Identity.Player;
        if (_laps is not null && player < laps.Cars.Count && player < _laps.Cars.Count)
        {
            CarLap previous = _laps.Cars[player], current = laps.Cars[player];
            if (current.Lap < previous.Lap) _lapSeconds.Clear();
            else if (current.Lap == previous.Lap + 1 && current.LastMs > 0 && previous.PitStatus == 0 &&
                current.PitStatus == 0 && (_session?.SafetyCar ?? 0) == 0)
            {
                // Store a dry-equivalent lap so wet laps do not inflate the estimate.
                double seconds = current.LastMs / 1000d / (1 + 0.15 * _wetness);
                if (seconds is > 30 and < 300)
                {
                    _lapSeconds.Add(seconds);
                    if (_lapSeconds.Count > 5) _lapSeconds.RemoveAt(0);
                }
            }
        }
        _laps = laps;
        _cache = null;
    }

    public void Receive(TyreSetTelemetry tyres) { _tyres = tyres; _cache = null; }

    public void Receive(TyreWearTelemetry wear) { _wear = wear; _cache = null; }

    /// <summary>Estimated dry lap time: median of recent clean laps, or a track-length estimate.</summary>
    public double LapSeconds()
    {
        if (_lapSeconds.Count > 0)
        {
            double[] recent = _lapSeconds.TakeLast(3).Order().ToArray();
            return recent[recent.Length / 2];
        }
        return _session is { TrackLength: > 0 } s ? s.TrackLength / 55d : 90;
    }

    /// <summary>Share of other running cars on intermediates or wets, and on wets alone.</summary>
    public (double Wet, double FullWet)? FieldShares(byte player)
    {
        if (_laps is null || _tyres is null) return null;
        int count = 0, wet = 0, full = 0;
        for (int i = 0; i < Math.Min(_laps.Cars.Count, _tyres.Cars.Count); i++)
        {
            CarLap car = _laps.Cars[i];
            if (i == player || car.ResultStatus != 2 || car.DriverStatus == 0) continue;
            if (_tyres.Cars[i].Category is not TyreCategory category) continue;
            count++;
            if (category != TyreCategory.Slick) wet++;
            if (category == TyreCategory.Wet) full++;
        }
        return count >= 3 ? ((double)wet / count, (double)full / count) : null;
    }

    /// <summary>
    /// The AI pits for wet-weather tyres around the crossover, so the field is a check
    /// on the wetness estimate: it catches rain the model missed (for example after
    /// joining mid-session) and a track that has dried faster than estimated.
    /// </summary>
    private double Calibrate(double wetness, WeatherKind weather, byte player)
    {
        if (FieldShares(player) is not (double wet, double full)) return wetness;
        bool raining = weather.IsRain();
        if (wet >= 0.5 && (raining || wetness < WetnessModel.DryLimit)) wetness = Math.Max(wetness, 0.2);
        if (full >= 0.5 && raining) wetness = Math.Max(wetness, 0.7);
        if (wet <= 0.25 && !raining) wetness = Math.Min(wetness, 0.11);
        return wetness;
    }

    private void CheckPredictions(float time, bool raining)
    {
        for (int i = _predictions.Count - 1; i >= 0; i--)
        {
            (double at, double probability) = _predictions[i];
            if (at > time) continue;
            if (raining && time - at <= 60 && probability < 0.4) _missedRain = true;
            _predictions.RemoveAt(i);
        }
    }

    private void RecordPredictions(SessionTelemetry session, float time)
    {
        foreach (ForecastSample sample in session.CurrentForecast)
        {
            if (sample.OffsetMinutes is not (5 or 10)) continue;
            double at = time + sample.OffsetMinutes * 60d;
            if (_predictions.Any(p => Math.Abs(p.At - at) < 45)) continue;
            double probability = sample.RainPercentage / 100d;
            if (sample.Weather.IsRain()) probability = Math.Max(probability, 0.5);
            _predictions.Add((at, probability));
            if (_predictions.Count > 32) _predictions.RemoveAt(0);
        }
    }

    public WeatherDisplay Snapshot(long now, bool blocked, DisplayLine footer)
    {
        if (_session is null || blocked || !Fresh(_session.Timestamp, now))
            return new(new("WEATHER", new("—", DisplayTone.Muted), new("Waiting for session", DisplayTone.Muted), footer), []);
        if (_cache is { } cached && now >= cached.At && now - cached.At < 500) return cached.Display;
        WeatherDisplay display = Build(now);
        _cache = (now, display);
        return display;
    }

    private WeatherDisplay Build(long now)
    {
        SessionTelemetry s = _session!;
        byte player = s.Identity.Player;
        IReadOnlyList<ForecastPoint> forecast = ForecastRisk.Evaluate(s.CurrentForecast, s.Weather, s.ApproximateForecast, _missedRain);
        double wetness = Calibrate(_wetness, s.Weather, player);
        CarLap? lap = _laps is not null && Fresh(_laps.Timestamp, now) && player < _laps.Cars.Count ? _laps.Cars[player] : null;
        CarTyreSet? tyre = _tyres is not null && Fresh(_tyres.Timestamp, now) && player < _tyres.Cars.Count ? _tyres.Cars[player] : null;
        double? wear = _wear is not null && Fresh(_wear.Timestamp, now) ? _wear.WheelWearPercentage.Max() : null;
        bool race = s.Layout == SessionLayout.Race;
        double progress = lap is not null && s.TrackLength > 0 ? Math.Clamp(lap.Distance / s.TrackLength, 0, 1) : 0;
        int lapsRemaining = race && lap is not null && s.TotalLaps > 0 ? Math.Max(0, s.TotalLaps - lap.Lap + 1) : 0;
        double pitLoss = DefaultPitLossSeconds * s.SafetyCar switch { 1 => 0.55, 2 => 0.65, _ => 1 };
        StrategyInput input = new()
        {
            Layout = s.Layout ?? SessionLayout.Practice,
            Wetness = wetness,
            Weather = s.Weather,
            TrackTemperature = s.TrackTemperature,
            Forecast = forecast,
            Tyre = tyre?.Category,
            WearPercent = wear ?? 0,
            WearPerLap = tyre is { AgeLaps: >= 2 } && wear > 0 ? wear / (tyre.AgeLaps + progress) : null,
            LapsRemaining = lapsRemaining,
            TotalLaps = s.TotalLaps,
            CurrentLap = lap?.Lap ?? 0,
            LapProgress = progress,
            LapSeconds = LapSeconds(),
            SecondsLeft = s.SecondsLeft,
            PitLossSeconds = pitLoss,
        };
        StrategyAdvice advice = TyreStrategy.Recommend(input);
        (double, double)? shares = FieldShares(player);

        string label = $"{s.Weather.Label()} · TRACK {s.TrackTemperature}° · AIR {s.AirTemperature}°";
        DisplayLine main, detail;
        if (race && lapsRemaining > 0) (main, detail) = RaceLines(input, advice, forecast, s, tyre);
        else (main, detail) = TimedLines(input, advice, forecast, s, tyre);

        string field = shares is (double wetShare, _) ? $" · FIELD {Percent(wetShare)} INT/WET" : "";
        DisplayLine footerLine = new($"TRACK {WetnessModel.Label(wetness)} (EST){field} · {Confidence(forecast, s.ApproximateForecast)}", DisplayTone.Muted);

        DisplayLine extra;
        if (advice.ContingencyTarget is TyreCategory contingency)
            extra = new($"IF IT RAINS: BOX FOR {TyreCompounds.Name(contingency)} ≈ LAP {input.CurrentLap + advice.ContingencyInLaps}", DisplayTone.Warning);
        else if (advice.ThenTarget is TyreCategory then)
            extra = new($"THEN {TyreCompounds.Name(then)} AT END OF LAP {input.CurrentLap + advice.ThenInLaps}", DisplayTone.Muted);
        else if (_missedRain)
            extra = new("FORECAST MISSED RAIN · CLOUD = RAIN RISK", DisplayTone.Warning);
        else if (tyre is not null && tyre.Category is not null)
            extra = new($"ON {TyreCompounds.Name(tyre.VisualCompound)} · {tyre.AgeLaps} LAPS{(wear is double w ? $" · {w:0}% WEAR" : "")}", DisplayTone.Muted);
        else extra = new(s.ApproximateForecast ? "APPROXIMATE FORECAST" : "PERFECT FORECAST", DisplayTone.Muted);

        ForecastSlot[] slots = forecast.Take(MaxSlots).Select(p => new ForecastSlot(
            p.OffsetMinutes == 0 ? "NOW" : $"+{p.OffsetMinutes}", p.Weather, p.RainPercentage, p.Probability, p.HiddenRisk)).ToArray();
        return new(new WidgetDisplay(label, main, detail, footerLine) { Extra = extra }, slots) { Advice = advice };
    }

    private (DisplayLine, DisplayLine) RaceLines(StrategyInput input, StrategyAdvice advice,
        IReadOnlyList<ForecastPoint> forecast, SessionTelemetry s, CarTyreSet? tyre)
    {
        TyreCategory current = tyre?.Category ?? advice.BestNow;
        string target = advice.Target is TyreCategory t ? advice.SlickCompound ?? TyreCompounds.Name(t) : "";
        // A distant stop that is only about wear is routine dry strategy: keep the
        // headline on the weather call and show the stop, with the game's window, below.
        if (advice.Target == current && advice.Action == StrategyAction.BoxLater && advice.InLaps > 1)
        {
            string window = s.PitWindowIdealLap > 0
                ? $" · game window L{s.PitWindowIdealLap}–{Math.Max(s.PitWindowIdealLap, s.PitWindowLatestLap)}" : "";
            return (new($"STAY OUT · {TyreCompounds.Name(current)}", DisplayTone.Good),
                new($"Wear {input.WearPercent:0}% · {target} ≈ lap {input.CurrentLap + advice.InLaps}{window}", DisplayTone.Muted));
        }
        DisplayLine main = advice.Action switch
        {
            StrategyAction.BoxThisLap => new($"BOX THIS LAP → {target}", DisplayTone.Danger),
            StrategyAction.BoxLater when advice.InLaps == 1 => new($"BOX NEXT LAP → {target}", DisplayTone.Warning),
            StrategyAction.BoxLater => new($"BOX IN {advice.InLaps} LAPS → {target}", DisplayTone.Warning),
            _ => new($"STAY OUT · {TyreCompounds.Name(current)}", current == advice.BestNow || tyre is null ? DisplayTone.Good : DisplayTone.Warning),
        };

        ForecastPoint? rain = forecast.FirstOrDefault(p => p.OffsetMinutes > 0 && p.Likely.IsRain());
        string detail;
        if (advice.Target is TyreCategory to && to > current)
            detail = s.Weather.IsRain()
                ? $"{s.Weather.Label()} for {Minutes(_lastTime - _weatherSince)} · track {WetnessModel.Label(input.Wetness).ToLowerInvariant()}"
                : rain is not null ? $"{rain.Likely.Label()} likely from +{rain.OffsetMinutes} min ({Percent(rain.Probability)}){RainDuration(forecast, rain)}"
                : "Track wetter than ideal for your tyres";
        else if (advice.Target is TyreCategory dry && dry < current)
            detail = s.Weather.IsRain() ? "Rain easing · track drying" : $"Dry for {Minutes(_lastTime - _weatherSince)} · {DryingNote(advice)}";
        else if (advice.Target is not null)
            detail = $"Tyres {input.WearPercent:0}% worn · fresh set";
        else if (input.LapsRemaining <= 3 && rain is not null)
            detail = $"Rain at +{rain.OffsetMinutes} min · too few laps left to stop";
        else if (rain is not null)
            detail = $"Rain +{rain.OffsetMinutes} min{RainDuration(forecast, rain)} · not worth a stop yet";
        else if (current != advice.BestNow)
            detail = $"Best now: {TyreCompounds.Name(advice.BestNow)} · a stop would not pay back";
        else
        {
            ForecastPoint? risk = forecast.Where(p => p.OffsetMinutes > 0).MaxBy(p => p.Probability);
            detail = risk is { Probability: >= 0.2 }
                ? $"Rain risk {Percent(risk.Probability)} at +{risk.OffsetMinutes} min"
                : $"No rain expected{Horizon(forecast)}";
        }
        DisplayTone tone = advice.Target is TyreCategory a && a > current ? DisplayTone.Normal : DisplayTone.Muted;
        return (main, new(detail, tone));
    }

    private (DisplayLine, DisplayLine) TimedLines(StrategyInput input, StrategyAdvice advice,
        IReadOnlyList<ForecastPoint> forecast, SessionTelemetry s, CarTyreSet? tyre)
    {
        string best = TyreCompounds.Name(advice.BestNow);
        DisplayLine main = tyre?.Category is TyreCategory current && current != advice.BestNow
            ? new($"SWITCH TO {best}", DisplayTone.Warning)
            : new($"{best} NOW", DisplayTone.Good);
        string detail;
        DisplayTone tone = DisplayTone.Muted;
        if (s.Layout == SessionLayout.Qualifying && advice.RainBeforeSessionEnd && advice.BestNow == TyreCategory.Slick)
        { detail = "Rain before the end · set your lap early"; tone = DisplayTone.Warning; }
        else if (advice.ChangeTo is TyreCategory next && advice.ChangeInMinutes is double minutes)
        {
            detail = $"{TyreCompounds.Name(next)} from ≈ +{minutes:0} min";
            if (s.Layout == SessionLayout.Qualifying && next < advice.BestNow) detail += " · track improving";
            tone = DisplayTone.Normal;
        }
        else detail = s.SecondsLeft > 0 ? "No tyre change expected before the end" : $"No change expected{Horizon(forecast)}";
        return (main, new(detail, tone));
    }

    private static string DryingNote(StrategyAdvice advice) =>
        advice.ChangeInMinutes is double minutes && minutes > 0.5 ? $"slicks faster in ≈ {minutes:0} min" : "slicks faster now";

    private static string RainDuration(IReadOnlyList<ForecastPoint> forecast, ForecastPoint start)
    {
        ForecastPoint? end = forecast.FirstOrDefault(p => p.OffsetMinutes > start.OffsetMinutes && !p.Likely.IsRain());
        return end is null ? " · lasting" : $" · ~{end.OffsetMinutes - start.OffsetMinutes} min";
    }

    private static string Horizon(IReadOnlyList<ForecastPoint> forecast) =>
        forecast.Count > 1 ? $" for {forecast[^1].OffsetMinutes} min" : "";

    /// <summary>Lower when the forecast is approximate, a decisive slot is near 50/50, or it already missed rain.</summary>
    private string Confidence(IReadOnlyList<ForecastPoint> forecast, bool approximate)
    {
        double uncertainty = forecast.Where(p => p.OffsetMinutes is > 0 and <= 30)
            .Select(p => 1 - Math.Abs(2 * p.Probability - 1)).DefaultIfEmpty(0).Max();
        double score = (approximate ? 0.75 : 0.95) * (1 - 0.5 * uncertainty) * (_missedRain ? 0.8 : 1);
        return score >= 0.74 ? "CONF HIGH" : score >= 0.5 ? "CONF MED" : "CONF LOW";
    }

    private static string Minutes(double seconds) => $"{Math.Max(0, seconds) / 60:0} min";
    private static string Percent(double value) => (value * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
    private static bool Fresh(long timestamp, long now) => now >= timestamp && now - timestamp <= 1500;
}
