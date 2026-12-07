using System.Buffers.Binary;
using F1TelemetryOverlay.Core;

namespace F1TelemetryOverlay.Core.Tests;

public sealed class WeatherStrategyTests
{
    private static readonly SessionIdentity Identity = new(7, 0, 0, 1);

    [Fact]
    public void ParsesWeatherForecastAndFiltersToCurrentSession()
    {
        byte[] p = Packet(1, 753);
        p[35] = 15; // race
        p[29] = 3;
        p[30] = 31;
        p[31] = unchecked((byte)(sbyte)-2);
        p[155] = 4;
        WriteSample(p, 0, 15, 0, 2, 30, 20, 40);
        WriteSample(p, 1, 15, 5, 3, 29, 19, 70);
        WriteSample(p, 2, 5, 0, 0, 25, 18, 0); // a qualifying sample: another session
        WriteSample(p, 3, 15, 10, 9, 29, 19, 70); // unknown weather value is dropped
        p[668] = 1;
        p[682] = 12;
        p[683] = 15;
        SessionTelemetry session = SessionPacketParser.ParseSession(p, 5)!;
        Assert.Equal(WeatherKind.LightRain, session.Weather);
        Assert.Equal(31, session.TrackTemperature);
        Assert.Equal(-2, session.AirTemperature);
        Assert.Equal(3, session.Forecast.Count);
        Assert.Equal([0, 5], session.CurrentForecast.Select(f => f.OffsetMinutes));
        Assert.Equal(new ForecastSample(15, 5, WeatherKind.LightRain, 29, 19, 70), session.CurrentForecast[1]);
        Assert.True(session.ApproximateForecast);
        Assert.Equal(12, session.PitWindowIdealLap);
        Assert.Equal(15, session.PitWindowLatestLap);
        p[155] = 200; // a corrupt count never reads past the 64-sample array
        SessionTelemetry corrupt = SessionPacketParser.ParseSession(p, 5)!;
        Assert.InRange(corrupt.Forecast.Count, 3, 64);
        Assert.Equal([0, 5], corrupt.CurrentForecast.Select(f => f.OffsetMinutes));
    }

    [Fact]
    public void ParsesTyreSetsForEveryCar()
    {
        byte[] p = Packet(7, 1239);
        p[29 + 0 * 55 + 26] = 17;
        p[29 + 0 * 55 + 27] = 9;
        p[29 + 4 * 55 + 26] = 7;
        p[29 + 5 * 55 + 26] = 8;
        TyreSetTelemetry tyres = SessionPacketParser.ParseTyreSets(p, 1)!;
        Assert.Equal(22, tyres.Cars.Count);
        Assert.Equal(TyreCategory.Slick, tyres.Cars[0].Category);
        Assert.Equal(9, tyres.Cars[0].AgeLaps);
        Assert.Equal("MEDIUM", TyreCompounds.Name(tyres.Cars[0].VisualCompound));
        Assert.Equal(TyreCategory.Intermediate, tyres.Cars[4].Category);
        Assert.Equal(TyreCategory.Wet, tyres.Cars[5].Category);
        Assert.Null(tyres.Cars[6].Category);
    }

    [Fact]
    public void OldSettingsKeepErsVisibleAndGainWeatherInRaceLayouts()
    {
        AppSettings settings = SettingsSanitizer.Sanitize("""
            {"activeLayout":"race",
             "driving":{"timing":{"enabled":false},"fuel":{"enabled":true,"scale":1.3,"left":40,"top":90}},
             "layouts":{"practice":{"driving":{"fuel":{"enabled":false}}},
                        "race":{"driving":{"fuel":{"enabled":true,"scale":1.3}}}}}
            """);
        Assert.True(settings.Driving.Ers.Enabled);
        Assert.Equal(1.3, settings.Driving.Ers.Scale);
        Assert.Null(settings.Driving.Ers.Left);
        Assert.True(settings.Driving.Weather.Enabled);
        Assert.True(settings.Layouts!.Race.Driving.Ers.Enabled);
        Assert.True(settings.Layouts.Race.Driving.Weather.Enabled);
        Assert.True(settings.Layouts.Qualifying.Driving.Weather.Enabled);
        Assert.False(settings.Layouts.Practice.Driving.Ers.Enabled);
        Assert.False(settings.Layouts.Practice.Driving.Weather.Enabled);
        Assert.False(AppSettings.Default.Driving.Weather.Enabled);
    }

    [Fact]
    public void WetnessModelOrdersTyresByCrossover()
    {
        Assert.Equal(TyreCategory.Slick, WetnessModel.Best(0));
        Assert.Equal(TyreCategory.Slick, WetnessModel.Best(0.1));
        Assert.Equal(TyreCategory.Intermediate, WetnessModel.Best(0.14));
        Assert.Equal(TyreCategory.Intermediate, WetnessModel.Best(WetnessModel.Target(WeatherKind.LightRain)));
        Assert.Equal(TyreCategory.Wet, WetnessModel.Best(WetnessModel.Target(WeatherKind.HeavyRain)));
        Assert.Equal(TyreCategory.Wet, WetnessModel.Best(1));
        double wet = WetnessModel.Step(0, WeatherKind.LightRain, 25, 120);
        Assert.InRange(wet, 0.13, 0.17);
        double hot = WetnessModel.Step(0.4, WeatherKind.Clear, 40, 300);
        double cold = WetnessModel.Step(0.4, WeatherKind.Overcast, 15, 300);
        Assert.True(hot < cold);
        Assert.Equal(0.3, WetnessModel.Step(0.3, WeatherKind.Clear, 30, 0));
    }

    [Fact]
    public void ApproximateCloudsBecomeRiskButNotPlannedRain()
    {
        ForecastSample[] samples =
        [
            new(15, 0, WeatherKind.LightCloud, 30, 20, 5),
            new(15, 5, WeatherKind.LightCloud, 30, 20, 5),
            new(15, 15, WeatherKind.Overcast, 29, 19, 35),
            new(15, 30, WeatherKind.LightRain, 28, 18, 65),
        ];
        IReadOnlyList<ForecastPoint> perfect = ForecastRisk.Evaluate(samples, WeatherKind.LightCloud, false, false);
        IReadOnlyList<ForecastPoint> approximate = ForecastRisk.Evaluate(samples, WeatherKind.LightCloud, true, false);
        Assert.Equal(0.35, perfect[2].Probability, 2);
        Assert.InRange(approximate[2].Probability, 0.45, ForecastRisk.RiskCeiling);
        Assert.True(approximate[2].HiddenRisk);
        Assert.False(approximate[2].Likely.IsRain());
        Assert.Equal(WeatherKind.LightRain, approximate[2].IfRain);
        Assert.True(approximate[3].Likely.IsRain());

        IReadOnlyList<ForecastPoint> missed = ForecastRisk.Evaluate(samples, WeatherKind.LightCloud, true, true);
        Assert.True(missed[2].Likely.IsRain());

        // Rain that is already falling carries on into an approximate forecast's next
        // slot, while a perfect forecast that shows it stopping is trusted.
        IReadOnlyList<ForecastPoint> raining = ForecastRisk.Evaluate(samples, WeatherKind.HeavyRain, true, false);
        Assert.Equal(WeatherKind.HeavyRain, raining[0].Weather);
        Assert.Equal(1, raining[0].Probability);
        Assert.True(raining[1].Probability > 0.5);
        Assert.True(ForecastRisk.Evaluate(samples, WeatherKind.HeavyRain, false, false)[1].Probability < 0.5);
    }

    [Fact]
    public void DryRaceStaysOut()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast((0, WeatherKind.Clear, 0), (30, WeatherKind.LightCloud, 5))));
        Assert.Equal(StrategyAction.StayOut, advice.Action);
        Assert.Equal(TyreCategory.Slick, advice.BestNow);
        Assert.Null(advice.ContingencyTarget);
    }

    [Fact]
    public void HeavyRainOnSlicksBoxesThisLapForWets()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast((0, WeatherKind.HeavyRain, 90), (60, WeatherKind.HeavyRain, 90)),
            WeatherKind.HeavyRain) with { Wetness = 0.8 });
        Assert.Equal(StrategyAction.BoxThisLap, advice.Action);
        Assert.Equal(TyreCategory.Wet, advice.Target);
    }

    [Fact]
    public void ForecastRainSchedulesStopAfterItArrivesNotBefore()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast(
            (0, WeatherKind.LightCloud, 0), (5, WeatherKind.Overcast, 10), (10, WeatherKind.LightRain, 80),
            (30, WeatherKind.LightRain, 70), (60, WeatherKind.LightRain, 60))));
        Assert.Equal(StrategyAction.BoxLater, advice.Action);
        Assert.Equal(TyreCategory.Intermediate, advice.Target);
        // Rain starts about 10 minutes (6-7 laps) away; the stop follows the crossover.
        Assert.InRange(advice.InLaps!.Value, 6, 9);
        Assert.Equal(TyreCategory.Intermediate, advice.ChangeTo);
    }

    [Fact]
    public void ShortShowerIsNotWorthTwoStops()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast(
            (0, WeatherKind.Clear, 0), (10, WeatherKind.LightRain, 70), (15, WeatherKind.LightCloud, 10),
            (30, WeatherKind.Clear, 0), (60, WeatherKind.Clear, 0))));
        Assert.Equal(StrategyAction.StayOut, advice.Action);
    }

    [Fact]
    public void RainInTheLastLapsDoesNotJustifyAStop()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast((0, WeatherKind.LightRain, 80), (60, WeatherKind.LightRain, 80)),
            WeatherKind.LightRain) with { Wetness = 0.1, LapsRemaining = 2, LapProgress = 0.5 });
        Assert.Equal(StrategyAction.StayOut, advice.Action);
    }

    [Fact]
    public void DryingTrackMovesIntersBackToSlicksWithCompoundForStint()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast((0, WeatherKind.Clear, 0), (60, WeatherKind.Clear, 0))) with
        {
            Tyre = TyreCategory.Intermediate, Wetness = 0.15, TrackTemperature = 35, LapsRemaining = 15,
        });
        Assert.Equal(TyreCategory.Slick, advice.Target);
        Assert.InRange(advice.InLaps!.Value, 0, 2);
        Assert.Equal("MEDIUM", advice.SlickCompound);
    }

    [Fact]
    public void ApproximateOvercastGivesStayOutWithRainContingency()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast(
            (0, WeatherKind.LightCloud, 5), (5, WeatherKind.LightCloud, 5), (10, WeatherKind.LightCloud, 10),
            (15, WeatherKind.Overcast, 35), (30, WeatherKind.Overcast, 35), (45, WeatherKind.LightCloud, 10),
            (60, WeatherKind.LightCloud, 5)), approximate: true));
        Assert.Equal(StrategyAction.StayOut, advice.Action);
        Assert.Equal(TyreCategory.Intermediate, advice.ContingencyTarget);
        Assert.NotNull(advice.ContingencyInLaps);
    }

    [Fact]
    public void WornSlicksAreExtendedToTheRainInsteadOfStoppingTwice()
    {
        StrategyAdvice advice = TyreStrategy.Recommend(Race(Forecast(
            (0, WeatherKind.Overcast, 30), (5, WeatherKind.LightRain, 80), (60, WeatherKind.LightRain, 80))) with
        {
            WearPercent = 60, WearPerLap = 3, LapsRemaining = 15,
        });
        Assert.Equal(TyreCategory.Intermediate, advice.Target);
        Assert.Null(advice.ThenTarget);
        Assert.InRange(advice.InLaps!.Value, 1, 6);
    }

    [Fact]
    public void QualifyingWarnsWhenRainArrivesBeforeTheEnd()
    {
        StrategyInput input = new()
        {
            Layout = SessionLayout.Qualifying, Wetness = 0, Weather = WeatherKind.Overcast, SecondsLeft = 18 * 60,
            Forecast = ForecastRisk.Evaluate(Forecast((0, WeatherKind.Overcast, 20), (10, WeatherKind.LightRain, 80),
                (15, WeatherKind.LightRain, 80)), WeatherKind.Overcast, false, false),
        };
        StrategyAdvice advice = TyreStrategy.Recommend(input);
        Assert.Equal(TyreCategory.Slick, advice.BestNow);
        Assert.True(advice.RainBeforeSessionEnd);
        Assert.Equal(TyreCategory.Intermediate, advice.ChangeTo);
        Assert.InRange(advice.ChangeInMinutes!.Value, 10, 14);
    }

    [Fact]
    public void TrackerIntegratesRainAndDetectsAMissedForecast()
    {
        WeatherTracker tracker = new();
        tracker.Receive(Session(0, WeatherKind.Clear, (0, WeatherKind.Clear, 0), (5, WeatherKind.Overcast, 10)));
        Assert.Equal(0, tracker.Wetness);
        for (float t = 0.5f; t <= 300; t += 0.5f)
            tracker.Receive(Session(t, t < 180 ? WeatherKind.Clear : WeatherKind.LightRain, (0, WeatherKind.Clear, 0)));
        Assert.InRange(tracker.Wetness, 0.13, 0.17);
        Assert.True(tracker.ForecastMissedRain);

        WeatherTracker accurate = new();
        accurate.Receive(Session(0, WeatherKind.Overcast, (5, WeatherKind.LightRain, 80)));
        accurate.Receive(Session(300, WeatherKind.LightRain, (0, WeatherKind.LightRain, 80)));
        Assert.False(accurate.ForecastMissedRain);
    }

    [Fact]
    public void TrackerUsesTheFieldToCatchRainItDidNotSee()
    {
        WeatherTracker tracker = new();
        tracker.Receive(Session(0, WeatherKind.Clear, (0, WeatherKind.LightRain, 80), (60, WeatherKind.LightRain, 80)));
        tracker.Receive(Session(0.5f, WeatherKind.LightRain, (0, WeatherKind.LightRain, 80), (60, WeatherKind.LightRain, 80)));
        Assert.True(tracker.Wetness < WetnessModel.DryLimit); // The rain has only just been seen.
        tracker.Receive(Laps(1000, lap: 5));
        tracker.Receive(Tyres(1000, player: 16, others: 7));
        WeatherDisplay display = tracker.Snapshot(1000, false, new("", DisplayTone.Muted));
        Assert.Equal(TyreCategory.Intermediate, display.Advice!.BestNow);
        Assert.Contains("FIELD 100% INT/WET", display.Text.Footer.Text);
        Assert.StartsWith("BOX THIS LAP → INTERS", display.Text.Main.Text);
        Assert.Equal("NOW", display.Slots[0].Label);
    }

    [Fact]
    public void TrackerTextForAStableDryRace()
    {
        WeatherTracker tracker = new();
        tracker.Receive(Session(0, WeatherKind.Clear, (0, WeatherKind.Clear, 0), (5, WeatherKind.Clear, 0),
            (10, WeatherKind.LightCloud, 5), (30, WeatherKind.LightCloud, 5)));
        tracker.Receive(Laps(1000, lap: 3));
        tracker.Receive(Tyres(1000, player: 17, others: 17));
        tracker.Receive(new TyreWearTelemetry(3, 4, 2, 3, 1000));
        WeatherDisplay display = tracker.Snapshot(1000, false, new("", DisplayTone.Muted));
        Assert.Equal("STAY OUT · SLICKS", display.Text.Main.Text);
        Assert.Equal(DisplayTone.Good, display.Text.Main.Tone);
        Assert.Equal("No rain expected for 30 min", display.Text.Detail.Text);
        Assert.StartsWith("CLEAR · TRACK 30°", display.Text.Label);
        Assert.Equal("ON MEDIUM · 3 LAPS · 4% WEAR", display.Text.Extra!.Text);
        Assert.Equal(["NOW", "+5", "+10", "+30"], display.Slots.Select(s => s.Label));
        Assert.Equal("—", tracker.Snapshot(5000, false, new("", DisplayTone.Muted)).Text.Main.Text);
    }

    [Fact]
    public void DistantWearStopKeepsTheWeatherHeadlineAndShowsTheGameWindow()
    {
        WeatherTracker tracker = new();
        tracker.Receive(Session(0, WeatherKind.Clear, (0, WeatherKind.Clear, 0), (30, WeatherKind.Clear, 0)) with
            { PitWindowIdealLap = 16, PitWindowLatestLap = 19 });
        tracker.Receive(Laps(1000, lap: 3));
        tracker.Receive(Tyres(1000, player: 16, others: 16));
        tracker.Receive(new TyreWearTelemetry(14, 14, 12, 12, 1000));
        WeatherDisplay display = tracker.Snapshot(1000, false, new("", DisplayTone.Muted));
        Assert.Equal(TyreCategory.Slick, display.Advice!.Target);
        Assert.Equal("STAY OUT · SLICKS", display.Text.Main.Text);
        Assert.StartsWith("Wear 14% · ", display.Text.Detail.Text);
        Assert.EndsWith("game window L16–19", display.Text.Detail.Text);
    }

    [Fact]
    public void DrivingStateFeedsWeatherWidgetAndClearsOnNewSession()
    {
        DrivingState state = new();
        state.Receive(Session(0, WeatherKind.HeavyRain, (0, WeatherKind.HeavyRain, 90)));
        state.Receive(Tyres(1000, player: 16, others: 16));
        state.Receive(Laps(1000, lap: 4));
        DrivingDisplay display = state.Snapshot(1000);
        Assert.Equal("HEAVY RAIN · TRACK 30° · AIR 20°", display.Weather.Text.Label);
        Assert.Same(display.Weather.Text, display.Get(DrivingWidget.Weather));
        Assert.StartsWith("BOX THIS LAP → WETS", display.Weather.Text.Main.Text);
        state.Receive(Session(0, WeatherKind.Clear, (0, WeatherKind.Clear, 0)) with { Identity = Identity with { Uid = 99 } });
        Assert.Equal(TyreCategory.Slick, state.Snapshot(1000).Weather.Advice!.BestNow);
    }

    private static StrategyInput Race(IReadOnlyList<ForecastSample> samples, WeatherKind weather = WeatherKind.LightCloud,
        bool approximate = false) => new()
    {
        Layout = SessionLayout.Race,
        Wetness = WetnessModel.Target(weather),
        Weather = weather,
        TrackTemperature = 30,
        Forecast = ForecastRisk.Evaluate(samples, weather, approximate, false),
        Tyre = TyreCategory.Slick,
        WearPercent = 20,
        WearPerLap = 2,
        LapsRemaining = 20,
        TotalLaps = 30,
        CurrentLap = 11,
        LapSeconds = 90,
    };

    private static ForecastSample[] Forecast(params (int Offset, WeatherKind Weather, int Rain)[] slots) =>
        slots.Select(s => new ForecastSample(15, s.Offset, s.Weather, 30, 20, s.Rain)).ToArray();

    private static SessionTelemetry Session(float time, WeatherKind weather, params (int Offset, WeatherKind Weather, int Rain)[] slots) =>
        new(Identity with { Time = time, Frame = (uint)(time * 2) + 1 }, 15, 5000, 30, 3600, false, false, 1000)
        {
            Weather = weather, TrackTemperature = 30, AirTemperature = 20, Forecast = Forecast(slots),
        };

    private static LapTelemetry Laps(long timestamp, byte lap) => new(Identity,
        Enumerable.Range(0, 22).Select(i => new CarLap(i, 90000, 30000, 0, 0, 0, 0, 2500, 2500, (byte)(i + 1),
            lap, 0, 1, false, 4, (byte)(i < 12 ? 2 : 0))).ToArray(), timestamp);

    private static TyreSetTelemetry Tyres(long timestamp, byte player, byte others) => new(Identity,
        Enumerable.Range(0, 22).Select(i => new CarTyreSet(0, i == 0 ? player : others, 3)).ToArray(), timestamp);

    private static byte[] Packet(byte id, int size)
    {
        byte[] packet = new byte[size];
        BinaryPrimitives.WriteUInt16LittleEndian(packet, 2025);
        packet[5] = 1;
        packet[6] = id;
        return packet;
    }

    private static void WriteSample(byte[] p, int index, byte session, byte offset, byte weather, sbyte track, sbyte air, byte rain)
    {
        int o = 156 + index * 8;
        p[o] = session; p[o + 1] = offset; p[o + 2] = weather; p[o + 3] = unchecked((byte)track);
        p[o + 4] = 2; p[o + 5] = unchecked((byte)air); p[o + 6] = 2; p[o + 7] = rain;
    }
}
