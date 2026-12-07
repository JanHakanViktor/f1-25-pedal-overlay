namespace F1TelemetryOverlay.Core;

/// <summary>Session packet weather values: 0 = clear ... 5 = storm.</summary>
public enum WeatherKind : byte { Clear, LightCloud, Overcast, LightRain, HeavyRain, Storm }

public enum TyreCategory { Slick, Intermediate, Wet }

/// <summary>One 8-byte forecast sample from the session packet. The offset is minutes from now.</summary>
public sealed record ForecastSample(byte SessionType, int OffsetMinutes, WeatherKind Weather,
    int TrackTemperature, int AirTemperature, int RainPercentage);

/// <summary>Tyre fields from one car-status record (packet 7).</summary>
public sealed record CarTyreSet(byte ActualCompound, byte VisualCompound, byte AgeLaps)
{
    public TyreCategory? Category => TyreCompounds.Category(VisualCompound);
}

public sealed record TyreSetTelemetry(SessionIdentity Identity, IReadOnlyList<CarTyreSet> Cars, long Timestamp);

public static class WeatherKinds
{
    public static bool IsRain(this WeatherKind kind) => kind >= WeatherKind.LightRain;

    public static string Label(this WeatherKind kind) => kind switch
    {
        WeatherKind.Clear => "CLEAR",
        WeatherKind.LightCloud => "LIGHT CLOUD",
        WeatherKind.Overcast => "OVERCAST",
        WeatherKind.LightRain => "LIGHT RAIN",
        WeatherKind.HeavyRain => "HEAVY RAIN",
        _ => "STORM",
    };
}

public static class TyreCompounds
{
    /// <summary>
    /// Maps the visual compound. F1 Modern: 16-18 soft/medium/hard, 7 inter, 8 wet.
    /// F1 Classic: 9 dry, 10 wet. F2: 11-14 and 19-22 dry, 15 wet.
    /// </summary>
    public static TyreCategory? Category(byte visual) => visual switch
    {
        7 => TyreCategory.Intermediate,
        8 or 10 or 15 => TyreCategory.Wet,
        9 or (>= 11 and <= 14) or (>= 16 and <= 22) => TyreCategory.Slick,
        _ => null,
    };

    public static string Name(TyreCategory category) => category switch
    {
        TyreCategory.Slick => "SLICKS",
        TyreCategory.Intermediate => "INTERS",
        _ => "WETS",
    };

    public static string Name(byte visual) => visual switch
    {
        16 => "SOFT",
        17 => "MEDIUM",
        18 => "HARD",
        _ => Category(visual) is TyreCategory category ? Name(category) : "—",
    };
}
