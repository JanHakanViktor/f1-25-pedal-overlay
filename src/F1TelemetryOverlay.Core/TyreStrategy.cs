namespace F1TelemetryOverlay.Core;

/// <summary>
/// Estimated track wetness, 0 (dry) to 1 (standing water). F1 25 does not send
/// wetness over UDP, so it is integrated from the observed weather and calibrated
/// against the tyres the rest of the field is using.
/// </summary>
/// <remarks>
/// Crossover points follow Pirelli's published guidance: intermediates beat slicks
/// at roughly 110-112% of a dry lap and full wets only pay off with standing water
/// (about 118%). The time constants are estimates tuned for that behaviour; the
/// game's own model is not published.
/// </remarks>
public static class WetnessModel
{
    /// <summary>Below this the track is dry for practical purposes.</summary>
    public const double DryLimit = 0.08;

    /// <summary>Approximate wetness at which intermediates overtake slicks.</summary>
    public const double InterCrossover = 0.12;

    /// <summary>Approximate wetness at which full wets overtake intermediates.</summary>
    public const double WetCrossover = 0.68;

    public static double Target(WeatherKind weather) => weather switch
    {
        WeatherKind.LightRain => 0.45,
        WeatherKind.HeavyRain => 0.8,
        WeatherKind.Storm => 1,
        _ => 0,
    };

    public static double Step(double wetness, WeatherKind weather, int trackTemperature, double seconds)
    {
        if (!(seconds > 0)) return wetness;
        double target = Target(weather);
        double minutes = target > wetness
            ? weather switch { WeatherKind.Storm => 1.5, WeatherKind.HeavyRain => 2.5, _ => 5 }
            : weather.IsRain() ? 6 : DryingMinutes(weather, trackTemperature);
        double k = 1 - Math.Exp(-seconds / (minutes * 60));
        return Math.Clamp(wetness + (target - wetness) * k, 0, 1);
    }

    /// <summary>Drying time constant: a hot track under clear sky dries fastest.</summary>
    public static double DryingMinutes(WeatherKind weather, int trackTemperature) =>
        8 * Math.Clamp(25d / Math.Max(trackTemperature, 5), 0.5, 2) * (weather == WeatherKind.Overcast ? 1.25 : 1);

    public static string Label(double wetness) => wetness switch
    {
        < DryLimit => "DRY",
        < 0.2 => "DAMP",
        < 0.6 => "WET",
        _ => "VERY WET",
    };

    /// <summary>Lap-time loss, as a fraction of a dry lap, compared with the ideal tyre.</summary>
    public static double TyreLoss(TyreCategory tyre, double w) => tyre switch
    {
        TyreCategory.Slick => w <= DryLimit ? 0
            : w <= 0.25 ? (w - DryLimit) / (0.25 - DryLimit) * 0.08
            : Math.Min(0.45, 0.08 + (w - 0.25) * 0.9),
        TyreCategory.Intermediate => w < 0.2 ? 0.05 * (1 - w / 0.2) : w <= 0.65 ? 0 : (w - 0.65) * 0.3,
        _ => w <= 0.6 ? 0.1 - w * (0.08 / 0.6) : w < 0.72 ? 0.02 * (0.72 - w) / 0.12 : 0,
    };

    /// <summary>Wet-weather tyres overheat and wear quickly on a drying surface.</summary>
    public static double WearMultiplier(TyreCategory tyre, double w) => tyre switch
    {
        TyreCategory.Intermediate when w < InterCrossover => 2.5,
        TyreCategory.Wet when w < 0.4 => 3,
        _ => 1,
    };

    /// <summary>Grip loss from tyre wear: gentle after 55% and steep past 75%.</summary>
    public static double WearLoss(double wear) =>
        wear <= 55 ? 0 : 0.0015 * (wear - 55) + (wear > 75 ? 0.004 * (wear - 75) : 0);

    public static TyreCategory Best(double w) =>
        Enum.GetValues<TyreCategory>().MinBy(t => TyreLoss(t, w));
}

/// <summary>Forecast sample after uncertainty handling. Probability is the chance of rain.</summary>
public sealed record ForecastPoint(int OffsetMinutes, WeatherKind Weather, int RainPercentage, double Probability)
{
    /// <summary>The weather used for the most likely scenario.</summary>
    public WeatherKind Likely => Probability >= 0.5
        ? Weather.IsRain() ? Weather : WeatherKind.LightRain
        : Weather.IsRain() ? WeatherKind.Overcast : Weather;

    /// <summary>The weather if the rain risk materialises.</summary>
    public WeatherKind IfRain => Weather.IsRain() ? Weather : WeatherKind.LightRain;

    /// <summary>Rain was not forecast, but the risk model gives it a meaningful chance.</summary>
    public bool HiddenRisk => !Weather.IsRain() && Probability >= 0.3;
}

public static class ForecastRisk
{
    /// <summary>Ceiling for risk the model adds on top of the forecast: shown as a risk, never planned as rain.</summary>
    public const double RiskCeiling = 0.49;

    /// <summary>
    /// Turns raw samples into rain probabilities. Observed weather dominates the next
    /// few minutes; approximate forecasts are smeared in time and their overcast slots
    /// carry a real rain risk; a forecast that has already missed rain this session is
    /// trusted less. Added risk stays below 50% unless the forecast has already missed
    /// rain, so it drives warnings and contingency plans rather than pit stops.
    /// </summary>
    public static IReadOnlyList<ForecastPoint> Evaluate(IReadOnlyList<ForecastSample> samples,
        WeatherKind observed, bool approximate, bool forecastMissedRain)
    {
        List<ForecastPoint> points = [];
        foreach (ForecastSample sample in samples.OrderBy(s => s.OffsetMinutes))
        {
            double p = sample.RainPercentage / 100d;
            if (sample.Weather.IsRain()) p = Math.Max(p, 0.5);
            else if (approximate && sample.Weather == WeatherKind.Overcast && sample.RainPercentage >= 10)
                p = Math.Max(p, Math.Min(RiskCeiling, p * 1.25 + 0.1));
            if (forecastMissedRain && !sample.Weather.IsRain())
                p = Math.Max(p, Math.Min(0.75, p + (sample.Weather == WeatherKind.Overcast ? 0.25 : 0.12)));
            points.Add(new(sample.OffsetMinutes, sample.Weather, sample.RainPercentage, p));
        }
        if (approximate)
        {
            // An approximate forecast gets the timing wrong more often than the
            // event itself, so nearby rain spills into neighbouring slots as risk.
            double[] raw = points.Select(p => p.Probability).ToArray();
            for (int i = 0; i < points.Count; i++)
            {
                int window = points[i].OffsetMinutes <= 15 ? 5 : 15;
                double near = 0;
                for (int j = 0; j < points.Count; j++)
                    if (j != i && Math.Abs(points[j].OffsetMinutes - points[i].OffsetMinutes) <= window)
                        near = Math.Max(near, raw[j]);
                points[i] = points[i] with { Probability = Math.Max(raw[i], Math.Min(RiskCeiling, near * 0.7)) };
            }
        }
        // Weather persists: rain that is already falling is the best predictor of the
        // next minutes. A dry sky only slightly tempers rain forecast for soon after.
        double persistence = approximate ? 8 : 3;
        for (int i = 0; i < points.Count; i++)
        {
            double weight = Math.Exp(-points[i].OffsetMinutes / persistence);
            double p = points[i].Probability;
            p = observed.IsRain() ? p + (1 - p) * weight : p * (1 - 0.4 * weight);
            WeatherKind weather = points[i].OffsetMinutes == 0 ? observed : points[i].Weather;
            points[i] = points[i] with { Probability = Math.Clamp(p, 0, 1), Weather = weather };
        }
        return points;
    }
}

public enum StrategyAction { StayOut, BoxThisLap, BoxLater, UseTyre }

public sealed record StrategyInput
{
    public required SessionLayout Layout { get; init; }
    public required double Wetness { get; init; }
    public required WeatherKind Weather { get; init; }
    public int TrackTemperature { get; init; } = 30;
    public IReadOnlyList<ForecastPoint> Forecast { get; init; } = [];
    public TyreCategory? Tyre { get; init; }
    public double WearPercent { get; init; }
    public double? WearPerLap { get; init; }
    /// <summary>Race laps still to start, counting the current lap.</summary>
    public int LapsRemaining { get; init; }
    public int TotalLaps { get; init; }
    public int CurrentLap { get; init; }
    /// <summary>Fraction of the current lap already driven.</summary>
    public double LapProgress { get; init; }
    public double LapSeconds { get; init; } = 90;
    public double SecondsLeft { get; init; }
    public double PitLossSeconds { get; init; } = 22;
}

public sealed record StrategyAdvice(TyreCategory BestNow, StrategyAction Action, TyreCategory? Target,
    int? InLaps, double SavingSeconds)
{
    /// <summary>Minutes until the ideal tyre changes, when the forecast predicts one.</summary>
    public double? ChangeInMinutes { get; init; }
    public TyreCategory? ChangeTo { get; init; }
    /// <summary>Suggested dry compound for the stint after a stop onto slicks.</summary>
    public string? SlickCompound { get; init; }
    /// <summary>The stop to make if the rain risk materialises (race, when staying out).</summary>
    public TyreCategory? ContingencyTarget { get; init; }
    public int? ContingencyInLaps { get; init; }
    /// <summary>A later second stop in the chosen plan, such as back to slicks after a shower.</summary>
    public TyreCategory? ThenTarget { get; init; }
    public int? ThenInLaps { get; init; }
    public bool RainBeforeSessionEnd { get; init; }
}

/// <summary>
/// Chooses tyres and stop laps by simulating the next laps of track wetness from the
/// forecast and comparing the time cost of every no-stop, one-stop and two-stop plan,
/// including pit loss, wrong-tyre pace, overheating and wear. It is re-run as the
/// race unfolds, so only the first stop of the chosen plan is ever acted on.
/// </summary>
public static class TyreStrategy
{
    private const int MaxLaps = 40;
    private const double StopThresholdSeconds = 2;

    public static StrategyAdvice Recommend(StrategyInput input)
    {
        TyreCategory best = WetnessModel.Best(input.Wetness);
        return input.Layout == SessionLayout.Race && input.LapsRemaining > 0
            ? PlanRace(input, best)
            : PlanTimed(input, best);
    }

    /// <summary>Weather at a time from now. The observed weather holds until the next forecast slot.</summary>
    public static WeatherKind WeatherAt(StrategyInput input, double minutes, bool assumeRain)
    {
        ForecastPoint? slot = null;
        foreach (ForecastPoint point in input.Forecast)
            if (point.OffsetMinutes <= minutes + 1e-9) slot = point;
        if (slot is null || slot.OffsetMinutes == 0) return input.Weather;
        return assumeRain && slot.Probability >= 0.2 ? slot.IfRain : slot.Likely;
    }

    private static StrategyAdvice PlanTimed(StrategyInput input, TyreCategory best)
    {
        double horizon = Math.Min(Math.Max(input.SecondsLeft / 60, 0), 90);
        double w = input.Wetness;
        double? change = null;
        TyreCategory? changeTo = null;
        bool rainBeforeEnd = false;
        int run = 0;
        TyreCategory candidate = best;
        for (int minute = 1; minute <= horizon; minute++)
        {
            WeatherKind weather = WeatherAt(input, minute - 0.5, false);
            rainBeforeEnd |= weather.IsRain() && !input.Weather.IsRain();
            for (int s = 0; s < 4; s++) w = WetnessModel.Step(w, weather, input.TrackTemperature, 15);
            TyreCategory now = WetnessModel.Best(w);
            if (now == best) { run = 0; continue; }
            if (run == 0 || now != candidate) { candidate = now; run = 0; }
            // Require the change to hold for two minutes before announcing it.
            if (++run >= 2) { change = minute - 1; changeTo = candidate; break; }
        }
        return new StrategyAdvice(best, StrategyAction.UseTyre, best, null, 0)
        {
            ChangeInMinutes = change, ChangeTo = changeTo, RainBeforeSessionEnd = rainBeforeEnd,
            SlickCompound = best == TyreCategory.Slick ? "SOFT" : null,
        };
    }

    private static StrategyAdvice PlanRace(StrategyInput input, TyreCategory best)
    {
        Lap[] laps = Simulate(input, assumeRain: false);
        Plan plan = Optimise(input, laps);
        StrategyAdvice advice = Describe(input, best, plan, laps);

        // Do not pre-emptively fit wet-weather tyres on a dry track because of a
        // forecast alone: wait for the rain, which the next laps will confirm.
        if (advice.Action == StrategyAction.BoxThisLap && advice.Target is TyreCategory target &&
            target > (input.Tyre ?? TyreCategory.Slick) && !input.Weather.IsRain() && input.Wetness < 0.1)
            advice = advice with { Action = StrategyAction.BoxLater, InLaps = 1 };

        if (advice.Action == StrategyAction.StayOut &&
            input.Forecast.Any(p => p.OffsetMinutes > 0 && p.Probability is >= 0.2 and < 0.5))
        {
            Lap[] wet = Simulate(input, assumeRain: true);
            Plan contingency = Optimise(input, wet);
            if (contingency.Stops.Count > 0 && contingency.Stops[0].Tyre > (input.Tyre ?? TyreCategory.Slick))
                advice = advice with
                {
                    ContingencyTarget = contingency.Stops[0].Tyre,
                    ContingencyInLaps = contingency.Stops[0].AfterLap,
                };
        }
        return advice;
    }

    private static StrategyAdvice Describe(StrategyInput input, TyreCategory best, Plan plan, Lap[] laps)
    {
        double? change = null;
        TyreCategory? changeTo = null;
        double elapsed = 0;
        foreach (Lap lap in laps)
        {
            TyreCategory ideal = WetnessModel.Best(lap.Wetness);
            if (ideal != best) { change = elapsed / 60; changeTo = ideal; break; }
            elapsed += lap.Seconds;
        }
        if (plan.Stops.Count == 0)
            return new StrategyAdvice(best, StrategyAction.StayOut, null, null, plan.Saving)
            { ChangeInMinutes = change, ChangeTo = changeTo };
        Stop first = plan.Stops[0];
        int stintLaps = (plan.Stops.Count > 1 ? plan.Stops[1].AfterLap : input.LapsRemaining - 1) - first.AfterLap;
        return new StrategyAdvice(best, first.AfterLap == 0 ? StrategyAction.BoxThisLap : StrategyAction.BoxLater,
            first.Tyre, first.AfterLap, plan.Saving)
        {
            ChangeInMinutes = change, ChangeTo = changeTo,
            SlickCompound = first.Tyre == TyreCategory.Slick ? SlickCompound(stintLaps, input.TotalLaps) : null,
            ThenTarget = plan.Stops.Count > 1 ? plan.Stops[1].Tyre : null,
            ThenInLaps = plan.Stops.Count > 1 ? plan.Stops[1].AfterLap : null,
        };
    }

    /// <summary>The game scales wear with race length, so the stint's share of the race picks the compound.</summary>
    public static string SlickCompound(int stintLaps, int totalLaps)
    {
        double share = totalLaps > 0 ? (double)stintLaps / totalLaps : 0.3;
        return share <= 0.3 ? "SOFT" : share <= 0.55 ? "MEDIUM" : "HARD";
    }

    internal readonly record struct Lap(double Seconds, double Wetness, double Fraction);
    private readonly record struct Stop(int AfterLap, TyreCategory Tyre);
    private sealed record Plan(IReadOnlyList<Stop> Stops, double Cost, double Saving);

    internal static Lap[] Simulate(StrategyInput input, bool assumeRain)
    {
        int count = Math.Clamp(input.LapsRemaining, 0, MaxLaps);
        Lap[] laps = new Lap[count];
        double w = input.Wetness, minutes = 0;
        for (int i = 0; i < count; i++)
        {
            double fraction = i == 0 ? Math.Clamp(1 - input.LapProgress, 0.05, 1) : 1;
            double seconds = input.LapSeconds * fraction * (1 + 0.15 * w);
            int steps = Math.Max(1, (int)Math.Ceiling(seconds / 15));
            double sum = 0;
            for (int s = 0; s < steps; s++)
            {
                WeatherKind weather = WeatherAt(input, minutes + seconds / steps * (s + 0.5) / 60, assumeRain);
                w = WetnessModel.Step(w, weather, input.TrackTemperature, seconds / steps);
                sum += w;
            }
            laps[i] = new(seconds, sum / steps, fraction);
            minutes += seconds / 60;
        }
        return laps;
    }

    private static Plan Optimise(StrategyInput input, Lap[] laps)
    {
        int n = laps.Length;
        TyreCategory current = input.Tyre ?? WetnessModel.Best(input.Wetness);
        if (n == 0) return new([], 0, 0);
        double freshRate = DefaultWearPerLap(input.TotalLaps);
        double currentRate = input.WearPerLap is double r && r > 0 ? r : freshRate;
        double pitLoss = input.PitLossSeconds;
        TyreCategory[] tyres = Enum.GetValues<TyreCategory>();

        // stay[b]: cost of laps 0..b on the current set.
        double[] stay = Stint(laps, current, input.WearPercent, currentRate, 0);
        // fresh[t][a][b]: cost of laps a..b on a new set of tyre t fitted before lap a.
        double[][][] fresh = new double[tyres.Length][][];
        foreach (TyreCategory t in tyres)
        {
            fresh[(int)t] = new double[n][];
            for (int a = 1; a < n; a++) fresh[(int)t][a] = Stint(laps, t, 0, freshRate, a);
        }

        double baseline = stay[n - 1];
        Plan best = new([], baseline, 0);
        for (int k = 0; k < n - 1; k++)
        {
            foreach (TyreCategory x in tyres)
            {
                double one = stay[k] + pitLoss + fresh[(int)x][k + 1][n - 1];
                if (one < best.Cost) best = new([new(k, x)], one, baseline - one);
                for (int k2 = k + 1; k2 < n - 1; k2++)
                {
                    double head = stay[k] + pitLoss + fresh[(int)x][k + 1][k2] + pitLoss;
                    if (head >= best.Cost) continue;
                    // A second stop onto the same tyre is a wear stop, as in a long wet stint.
                    foreach (TyreCategory y in tyres)
                    {
                        double two = head + fresh[(int)y][k2 + 1][n - 1];
                        if (two < best.Cost) best = new([new(k, x), new(k2, y)], two, baseline - two);
                    }
                }
            }
        }
        // Small gains are inside the model's error: keep the current tyres.
        return best.Saving < StopThresholdSeconds ? new([], baseline, 0) : best;
    }

    /// <summary>Running cost by end lap for one set, where index b holds laps start..b.</summary>
    private static double[] Stint(Lap[] laps, TyreCategory tyre, double wear, double rate, int start)
    {
        double[] cost = new double[laps.Length];
        double total = 0;
        for (int i = start; i < laps.Length; i++)
        {
            wear += rate * laps[i].Fraction * WetnessModel.WearMultiplier(tyre, laps[i].Wetness);
            total += laps[i].Seconds * (WetnessModel.TyreLoss(tyre, laps[i].Wetness) + WetnessModel.WearLoss(wear));
            cost[i] = total;
        }
        return cost;
    }

    /// <summary>
    /// A typical dry set lasting about 45% of the race reaches 65% wear. Used until the
    /// current set has run long enough to measure its own rate.
    /// </summary>
    public static double DefaultWearPerLap(int totalLaps) =>
        totalLaps > 0 ? Math.Clamp(65 / (0.45 * totalLaps), 1, 10) : 3;
}
