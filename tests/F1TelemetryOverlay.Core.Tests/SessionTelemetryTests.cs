using System.Buffers.Binary;
using F1TelemetryOverlay.Core;
using Xunit;

namespace F1TelemetryOverlay.Core.Tests;

public sealed class SessionTelemetryTests
{
    [Fact]
    public void ParsesPlayerFuelFromPackedUnalignedFields()
    {
        byte[] p = Packet(7, 1239, 3);
        int o = 29 + 3 * 55;
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(o + 5), 23.5f);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(o + 13), -0.75f);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(o + 37), 2_000_000);
        p[o + 41] = 3;
        FuelTelemetry result = Assert.IsType<FuelTelemetry>(SessionPacketParser.ParseFuel(p, 42));
        Assert.Equal(23.5, result.FuelKg);
        Assert.Equal(-0.75, result.FuelDeltaLaps);
        Assert.Equal(2_000_000, result.EnergyJoules);
        Assert.Equal(3, result.DeployMode);
        Assert.Equal(42, result.Timestamp);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(o + 13), float.NaN);
        Assert.Null(SessionPacketParser.ParseFuel(p, 42));
    }

    [Fact]
    public void RejectsTruncationWrongVersionAndInvalidPlayer()
    {
        byte[] p = Packet(2, 1285, 21);
        Assert.NotNull(SessionPacketParser.ParseLaps(p, 0));
        for (int size = 0; size < p.Length; size++)
            Assert.Null(SessionPacketParser.ParseLaps(p.AsSpan(0, size), 0));
        p[5] = 2;
        Assert.Null(SessionPacketParser.ParseLaps(p, 0));
        p[5] = 1;
        p[27] = 255;
        Assert.Null(SessionPacketParser.ParseLaps(p, 0));
    }

    [Theory]
    [InlineData(1, SessionLayout.Practice)]
    [InlineData(18, SessionLayout.Practice)]
    [InlineData(10, SessionLayout.Qualifying)]
    [InlineData(15, SessionLayout.Race)]
    public void MapsSessionLayouts(byte type, SessionLayout expected)
    {
        byte[] p = Packet(1, 753, 0);
        p[35] = type;
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(33), 5000);
        Assert.Equal(expected, SessionPacketParser.ParseSession(p, 0)!.Layout);
        Assert.Equal(5000, SessionPacketParser.ParseSession(p, 0)!.TrackLength);
    }

    [Fact]
    public void ReadsLapMinutePartsAndLastCar()
    {
        byte[] p = Packet(2, 1285, 21);
        int o = 29 + 21 * 57;
        p[o + 10] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(o + 8), 1234);
        p[o + 32] = 7;
        p[o + 37] = 1;
        CarLap car = SessionPacketParser.ParseLaps(p, 0)!.Cars[21];
        Assert.Equal(61234, car.Sector1Ms);
        Assert.Equal(7, car.Position);
        Assert.True(car.Invalid);
    }

    [Fact]
    public void BestLapUsesDistanceInterpolationAndIgnoresInvalidLap()
    {
        SessionBestTracker tracker = new();
        tracker.SetTrackLength(1000);
        uint frame = 0;
        for (int d = 0; d <= 900; d += 100)
            tracker.Update(Lap(++frame, 1, d, (uint)d * 100));
        LapTiming first = tracker.Update(Lap(++frame, 2, 0, 0, last: 100000))!;
        Assert.Null(first.BestMs);
        tracker.UpdateHistory(History(100000));
        LapTiming midway = tracker.Update(Lap(++frame, 2, 150, 14000, invalid: true))!;
        Assert.Equal(-1d, midway.DeltaSeconds);
        for (int d = 200; d <= 900; d += 100)
            tracker.Update(Lap(++frame, 2, d, (uint)d * 90, invalid: true));
        Assert.Equal(100000u, tracker.Update(Lap(++frame, 3, 0, 0, last: 90000))!.BestMs);
    }

    [Fact]
    public void PartialLapDoesNotBecomeReferenceAndNewSessionResetsBest()
    {
        SessionBestTracker tracker = new();
        tracker.SetTrackLength(1000);
        tracker.Update(Lap(1, 1, 800, 80000));
        tracker.Update(Lap(2, 1, 900, 90000));
        Assert.Null(tracker.Update(Lap(3, 2, 0, 0, last: 100000))!.BestMs);
        for (uint i = 1; i <= 9; i++) tracker.Update(Lap(3 + i, 2, i * 100, i * 10000));
        tracker.UpdateHistory(History(100000));
        Assert.NotNull(tracker.Update(Lap(13, 3, 0, 0, last: 100000))!.BestMs);
        LapTelemetry changed = Lap(1, 1, 0, 0) with { Identity = new(99, 0, 0, 1) };
        Assert.Null(tracker.Update(changed)!.BestMs);
    }

    [Fact]
    public void ReorderedPacketsAreIgnoredAndFlashbackClearsAbandonedReference()
    {
        SessionBestTracker tracker = new();
        tracker.SetTrackLength(1000);
        for (uint i = 0; i <= 9; i++) tracker.Update(Lap(i + 1, 1, i * 100, i * 10000));
        tracker.UpdateHistory(History(100000));
        Assert.NotNull(tracker.Update(Lap(11, 2, 0, 0, last: 100000))!.BestMs);
        Assert.Null(tracker.Update(Lap(10, 1, 900, 90000)));
        LapTelemetry rewind = Lap(12, 1, 500, 50000) with { Identity = new(1, 0, 5, 12) };
        Assert.Null(tracker.Update(rewind)!.BestMs);
    }

    private static LapTelemetry Lap(uint frame, byte lap, float distance, uint ms, uint last = 0, bool invalid = false) =>
        new(new(1, 0, frame, frame),
            [new(0, last, ms, 30000, 30000, 0, 0, distance, distance, 1, lap, 0, 2, invalid, 1, 2)], frame);

    private static HistoryTelemetry History(uint ms) => new(new(1, 0, 0, 0), [new(1, ms, 30000, 30000, true)], 0);

    private static byte[] Packet(byte id, int size, byte player)
    {
        byte[] p = new byte[size];
        BinaryPrimitives.WriteUInt16LittleEndian(p, 2025);
        p[5] = 1;
        p[6] = id;
        p[27] = player;
        return p;
    }
}
