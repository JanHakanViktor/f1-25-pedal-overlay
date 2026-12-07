using System.Buffers.Binary;
using F1TelemetryOverlay.Core;

namespace F1TelemetryOverlay.Core.Tests;

public sealed class ErsUsageTests
{
    [Fact]
    public void ParsesUsedAndBothRecoverySourcesForSelectedPlayer()
    {
        byte[] packet = new byte[1239];
        BinaryPrimitives.WriteUInt16LittleEndian(packet, 2025);
        packet[5] = 1; packet[6] = 7; packet[27] = 2;
        int offset = 29 + 2 * 55;
        foreach ((int field, float value) in new[] { (37, 2_000_000f), (42, 800_000f), (46, 400_000f), (50, 2_300_000f) })
            BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(offset + field), value);
        FuelTelemetry fuel = SessionPacketParser.ParseFuel(packet, 0)!;
        ErsUsage usage = ErsUsage.From(fuel, 0)!;
        Assert.Equal(2.3, usage.UsedMj);
        Assert.Equal(1.2, usage.GeneratedMj);
        Assert.Equal(1.7, usage.ExtraAvailableMj!.Value, 6);
        Assert.Equal(4, usage.AllowanceMj);
        BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(offset + 42), float.NaN);
        Assert.Null(ErsUsage.From(SessionPacketParser.ParseFuel(packet, 0)!, 0));
    }

    [Fact]
    public void ExtraIsLimitedByEnergyAndRulesAndUnsupportedFormulaDoesNotInventAllowance()
    {
        FuelTelemetry fuel = new(new(1, 0, 0, 1), 10, 1, 300_000, 1, 0)
        { DeployedJoules = 2_000_000, RecoveredKJoules = 500_000, RecoveredHJoules = 800_000 };
        Assert.Equal(0.3, ErsUsage.From(fuel, 0)!.ExtraAvailableMj);
        Assert.Null(ErsUsage.From(fuel, 2)!.ExtraAvailableMj);
        Assert.Equal(0, ErsUsage.From(fuel with { DeployedJoules = 4_000_000 }, 0)!.ExtraAvailableMj);
        Assert.Null(ErsUsage.From(fuel with { DeployedJoules = 5_000_000 }, 0)!.AllowanceMj);
    }

    [Fact]
    public void LapTransitionShowsBriefPriorUsageAndNewSessionClearsIt()
    {
        DrivingState state = new();
        SessionIdentity identity = new(1, 0, 1, 1);
        state.Receive(new SessionTelemetry(identity, 15, 1000, 10, 1000, false, false, 1000) { Formula = 0 });
        CarLap car = new(0, 0, 90000, 0, 0, 0, 0, 990, 990, 1, 1, 0, 2, false, 4, 2);
        state.Receive(new LapTelemetry(identity, [car], 1000));
        state.Receive(new FuelTelemetry(identity, 10, 1, 1e6, 1, 1000)
        { DeployedJoules = 3e6, RecoveredKJoules = 1e6, RecoveredHJoules = 0.5e6 });
        identity = identity with { Frame = 2, Time = 2 };
        state.Receive(new LapTelemetry(identity, [car with { Lap = 2, Distance = 0, CurrentMs = 0 }], 1100));
        Assert.StartsWith("LAST", state.Snapshot(1100).Ers.Extra!.Text);
        identity = identity with { Uid = 2 };
        state.Receive(new SessionTelemetry(identity, 15, 1000, 10, 1000, false, false, 1200));
        Assert.Equal("—", state.Snapshot(1200).Fuel.Main.Text);
    }
}
