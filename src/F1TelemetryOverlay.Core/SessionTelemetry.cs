using System.Buffers.Binary;
using System.Text;

namespace F1TelemetryOverlay.Core;

public enum SessionLayout { Practice, Qualifying, Race }

public sealed record SessionIdentity(ulong Uid, byte Player, float Time, uint Frame);
public sealed record SessionTelemetry(SessionIdentity Identity, byte Type, int TrackLength,
    int TotalLaps, int SecondsLeft, bool Paused, bool Spectating, long Timestamp)
{
    public byte SafetyCar { get; init; }
    public byte? Formula { get; init; }
    public WeatherKind Weather { get; init; }
    public int TrackTemperature { get; init; }
    public int AirTemperature { get; init; }
    /// <summary>Every forecast sample in the packet, including later sessions of the weekend.</summary>
    public IReadOnlyList<ForecastSample> Forecast { get; init; } = [];
    /// <summary>0 = perfect, 1 = approximate.</summary>
    public byte ForecastAccuracy { get; init; }
    public byte PitWindowIdealLap { get; init; }
    public byte PitWindowLatestLap { get; init; }
    public bool ApproximateForecast => ForecastAccuracy != 0;

    /// <summary>Forecast samples for this session only, ordered by time offset.</summary>
    public IReadOnlyList<ForecastSample> CurrentForecast => Forecast
        .Where(f => f.SessionType == Type)
        .GroupBy(f => f.OffsetMinutes)
        .Select(g => g.First())
        .OrderBy(f => f.OffsetMinutes)
        .ToArray();
    public SessionLayout? Layout => Type switch
    {
        >= 1 and <= 4 or 18 => SessionLayout.Practice,
        >= 5 and <= 14 => SessionLayout.Qualifying,
        >= 15 and <= 17 => SessionLayout.Race,
        _ => null,
    };
}

public sealed record CarLap(int Index, uint LastMs, uint CurrentMs, int Sector1Ms, int Sector2Ms,
    int GapAheadMs, int GapLeaderMs, float Distance, float TotalDistance, byte Position,
    byte Lap, byte PitStatus, byte Sector, bool Invalid, byte DriverStatus, byte ResultStatus);
public sealed record LapTelemetry(SessionIdentity Identity, IReadOnlyList<CarLap> Cars, long Timestamp);
public sealed record FuelTelemetry(SessionIdentity Identity, double FuelKg, double FuelDeltaLaps,
    double EnergyJoules, byte DeployMode, long Timestamp)
{
    public sbyte Flag { get; init; }
    public double? DeployedJoules { get; init; }
    public double? RecoveredKJoules { get; init; }
    public double? RecoveredHJoules { get; init; }
}
public sealed record ParticipantsTelemetry(SessionIdentity Identity, IReadOnlyList<string> Names, long Timestamp);
public sealed record CompletedLap(int Number, uint TimeMs, int Sector1Ms, int Sector2Ms, bool Valid);
public sealed record HistoryTelemetry(SessionIdentity Identity, IReadOnlyList<CompletedLap> Laps, long Timestamp);

/// <summary>2025 version 1 packets, using EA's packed, little-endian wire layout.</summary>
public static class SessionPacketParser
{
    public static HistoryTelemetry? ParseHistory(ReadOnlySpan<byte> p, long timestamp)
    {
        if (!Valid(p, 11, 1460) || p[29] != p[27] || p[30] > 100) return null;
        List<CompletedLap> laps = [];
        for (int i = 0; i < p[30]; i++)
        {
            int o = 36 + i * 14;
            uint time = U32(p, o);
            if (time > 0) laps.Add(new(i + 1, time, Time(p, o + 4), Time(p, o + 7), (p[o + 13] & 1) != 0));
        }
        return new(Identity(p), laps.AsReadOnly(), timestamp);
    }
    public static SessionTelemetry? ParseSession(ReadOnlySpan<byte> p, long timestamp)
    {
        if (!Valid(p, 1, 753)) return null;
        // Forecast samples start at byte 156: 64 packed 8-byte records follow the
        // 21 five-byte marshal zones, safety car, network game, and sample count.
        int count = Math.Min((int)p[155], 64);
        List<ForecastSample> forecast = new(count);
        for (int i = 0; i < count; i++)
        {
            int o = 156 + i * 8;
            if (p[o + 2] > (byte)WeatherKind.Storm) continue;
            forecast.Add(new(p[o], p[o + 1], (WeatherKind)p[o + 2], unchecked((sbyte)p[o + 3]),
                unchecked((sbyte)p[o + 5]), Math.Min((int)p[o + 7], 100)));
        }
        return new(Identity(p), p[35], U16(p, 33), p[32], U16(p, 38), p[43] != 0, p[44] != 0, timestamp)
        {
            SafetyCar = p[153], Formula = p[37],
            Weather = p[29] <= (byte)WeatherKind.Storm ? (WeatherKind)p[29] : WeatherKind.Clear,
            TrackTemperature = unchecked((sbyte)p[30]), AirTemperature = unchecked((sbyte)p[31]),
            Forecast = forecast.AsReadOnly(), ForecastAccuracy = p[668],
            PitWindowIdealLap = p[682], PitWindowLatestLap = p[683],
        };
    }

    /// <summary>Tyre compound and age for all 22 car-status records (packet 7).</summary>
    public static TyreSetTelemetry? ParseTyreSets(ReadOnlySpan<byte> p, long timestamp)
    {
        if (!Valid(p, 7, 1239)) return null;
        CarTyreSet[] cars = new CarTyreSet[22];
        for (int i = 0; i < cars.Length; i++)
        {
            int o = 29 + i * 55;
            cars[i] = new(p[o + 25], p[o + 26], p[o + 27]);
        }
        return new(Identity(p), Array.AsReadOnly(cars), timestamp);
    }

    public static LapTelemetry? ParseLaps(ReadOnlySpan<byte> p, long timestamp)
    {
        if (!Valid(p, 2, 1285)) return null;
        CarLap[] cars = new CarLap[22];
        for (int i = 0; i < cars.Length; i++)
        {
            int o = 29 + i * 57;
            float distance = F32(p, o + 20), total = F32(p, o + 24);
            if (!float.IsFinite(distance) || !float.IsFinite(total)) return null;
            cars[i] = new(i, U32(p, o), U32(p, o + 4), Time(p, o + 8), Time(p, o + 11),
                Time(p, o + 14), Time(p, o + 17), distance, total, p[o + 32], p[o + 33],
                p[o + 34], p[o + 36], p[o + 37] != 0, p[o + 44], p[o + 45]);
        }
        return new(Identity(p), Array.AsReadOnly(cars), timestamp);
    }

    public static FuelTelemetry? ParseFuel(ReadOnlySpan<byte> p, long timestamp)
    {
        if (!Valid(p, 7, 1239)) return null;
        int o = 29 + p[27] * 55;
        float fuel = F32(p, o + 5), delta = F32(p, o + 13), energy = F32(p, o + 37);
        if (!float.IsFinite(fuel) || !float.IsFinite(delta) || !float.IsFinite(energy) || fuel < 0 || energy < 0)
            return null;
        return new(Identity(p), fuel, delta, energy, p[o + 41], timestamp)
        {
            Flag = unchecked((sbyte)p[o + 28]),
            DeployedJoules = Energy(F32(p, o + 50)),
            RecoveredKJoules = Energy(F32(p, o + 42)),
            RecoveredHJoules = Energy(F32(p, o + 46)),
        };
    }

    public static ParticipantsTelemetry? ParseParticipants(ReadOnlySpan<byte> p, long timestamp)
    {
        if (!Valid(p, 4, 1284) || p[29] > 22) return null;
        string[] names = new string[22];
        for (int i = 0; i < names.Length; i++)
        {
            ReadOnlySpan<byte> bytes = p.Slice(30 + i * 57 + 7, 32);
            int end = bytes.IndexOf((byte)0);
            string name = Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
            names[i] = i < p[29] ? new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim() : "";
        }
        return new(Identity(p), Array.AsReadOnly(names), timestamp);
    }

    private static bool Valid(ReadOnlySpan<byte> p, byte id, int size) =>
        p.Length == size && U16(p, 0) == 2025 && p[5] == 1 && p[6] == id && p[27] < 22
        && float.IsFinite(F32(p, 15));
    private static SessionIdentity Identity(ReadOnlySpan<byte> p) =>
        new(BinaryPrimitives.ReadUInt64LittleEndian(p[7..]), p[27], F32(p, 15), U32(p, 23));
    private static int Time(ReadOnlySpan<byte> p, int o) => U16(p, o) + 60000 * p[o + 2];
    private static ushort U16(ReadOnlySpan<byte> p, int o) => BinaryPrimitives.ReadUInt16LittleEndian(p[o..]);
    private static uint U32(ReadOnlySpan<byte> p, int o) => BinaryPrimitives.ReadUInt32LittleEndian(p[o..]);
    private static float F32(ReadOnlySpan<byte> p, int o) => BinaryPrimitives.ReadSingleLittleEndian(p[o..]);
    private static double? Energy(float value) => float.IsFinite(value) && value >= 0 ? value : null;
}
