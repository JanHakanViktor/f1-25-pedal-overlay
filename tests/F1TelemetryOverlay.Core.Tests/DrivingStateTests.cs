using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using F1TelemetryOverlay.Core;

namespace F1TelemetryOverlay.Core.Tests;

public sealed class DrivingStateTests
{
    private static readonly SessionIdentity Identity = new(12, 0, 10, 10);

    [Fact]
    public void RaceWarningsAndStaleDataAreExplicit()
    {
        DrivingState state = new();
        state.Receive(new SessionTelemetry(Identity, 15, 5000, 25, 600, false, false, 1000));
        state.Receive(new FuelTelemetry(Identity, 20, -0.8, 200000, 3, 1000));
        DrivingDisplay live = state.Snapshot(1100);
        Assert.Equal(SessionLayout.Race, live.DetectedLayout);
        Assert.Equal("-0.80 LAPS", live.Fuel.Main.Text);
        Assert.Equal(DisplayTone.Danger, live.Fuel.Main.Tone);
        Assert.Equal("20.0 kg in tank", live.Fuel.Detail.Text);
        Assert.Equal(DisplayTone.Normal, live.Fuel.Detail.Tone);
        Assert.Equal("FUEL DEFICIT", live.Fuel.Extra!.Text);
        // The deploy mode has its own widget, so an under-fuel warning cannot hide it.
        Assert.Equal("OVERTAKE", live.Ers.Main.Text);
        Assert.Equal("USED — / — MJ", live.Ers.Footer.Text);
        Assert.Equal("BATTERY 5% · 0.20 MJ", live.Ers.Detail.Text);
        Assert.Equal(DisplayTone.Danger, live.Ers.Detail.Tone);
        DrivingDisplay stale = state.Snapshot(2501);
        Assert.Equal("—", stale.Fuel.Main.Text);
        Assert.Equal("—", stale.Ers.Main.Text);
        Assert.Null(stale.DetectedLayout);
    }

    [Fact]
    public void PauseAndSpectatingSuppressPlayerReadings()
    {
        DrivingState state = new();
        state.Receive(new FuelTelemetry(Identity, 20, 1, 1000000, 1, 1000));
        state.Receive(new SessionTelemetry(Identity, 1, 5000, 0, 600, true, false, 1000));
        Assert.Equal("—", state.Snapshot(1000).Fuel.Main.Text);
        Assert.Equal("PAUSED", state.Snapshot(1000).Fuel.Footer.Text);
        state.Receive(new SessionTelemetry(Identity, 1, 5000, 0, 600, false, true, 1000));
        Assert.Equal("SPECTATING", state.Snapshot(1000).Timing.Footer.Text);
    }

    [Fact]
    public void NewSessionClearsFuelAndRejectsRetiredSessionPackets()
    {
        DrivingState state = new();
        state.Receive(new FuelTelemetry(Identity, 20, 1, 1000000, 1, 1000));
        SessionIdentity next = Identity with { Uid = 13 };
        state.Receive(new SessionTelemetry(next, 5, 5000, 0, 600, false, false, 1000));
        state.Receive(new FuelTelemetry(Identity, 20, 1, 1000000, 1, 1001));
        Assert.Equal("—", state.Snapshot(1001).Fuel.Main.Text);
        Assert.Equal(SessionLayout.Qualifying, state.Snapshot(1001).DetectedLayout);
    }

    [Fact]
    public void SessionLayoutsPersistAllWidgetSettingsAndPreserveOriginalLayout()
    {
        AppSettings original = AppSettings.Default with
        {
            PedalsOverlay = AppSettings.Default.PedalsOverlay with { Left = 420, Top = 210 },
            Driving = DrivingWidgets.Default with { Timing = DrivingWidgets.Default.Timing with { Scale = 1.5, Left = 80 } },
        };
        SessionLayouts layouts = SessionLayouts.Create(original);
        Assert.Equal(original.PedalsOverlay, layouts.Practice.Pedals);
        Assert.True(layouts.Qualifying.Driving.Timing.Enabled);
        Assert.True(layouts.Race.Driving.Fuel.Enabled);
        AppSettings race = layouts.Race.Apply(original) with { Layouts = layouts, ActiveLayout = SessionLayout.Race };
        JsonSerializerOptions options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        AppSettings restored = SettingsSanitizer.Sanitize(JsonSerializer.Serialize(race, options));
        Assert.Equal(race, restored);
        Assert.Equal(original.PedalsOverlay, restored.Layouts!.Practice.Pedals);
    }

    [Fact]
    public void CorruptNewSettingsAreSanitized()
    {
        AppSettings result = SettingsSanitizer.Sanitize("""
            {"layoutMode":"unknown", "activeLayout":999, "driving":{"fuel":{"scale":99,"opacity":0}},
             "layouts":{"race":{"driving":{"fuel":{"scale":-4}}}}}
            """);
        Assert.Equal(LayoutMode.Automatic, result.LayoutMode);
        Assert.Equal(SessionLayout.Practice, result.ActiveLayout);
        Assert.InRange(result.Driving.Fuel.Scale, 0.5, 2);
        Assert.InRange(result.Layouts!.Race.Driving.Fuel.Scale, 0.5, 2);
    }

    [Fact]
    public async Task RealUdpDeliversNewPacketTypesToDisplayState()
    {
        using UdpClient reservation = new(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Close();
        await using TelemetryReceiver receiver = new(port);
        DrivingState state = new();
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.SessionReceived += state.Receive;
        receiver.FuelReceived += value => { state.Receive(value); done.TrySetResult(); };
        receiver.Start();
        using UdpClient sender = new();
        byte[] session = Packet(1, 753);
        session[35] = 15;
        await sender.SendAsync(session, new IPEndPoint(IPAddress.Loopback, port));
        byte[] fuel = Packet(7, 1239);
        BinaryPrimitives.WriteSingleLittleEndian(fuel.AsSpan(29 + 13), -0.5f);
        await sender.SendAsync(fuel, new IPEndPoint(IPAddress.Loopback, port));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("FUEL DEFICIT", state.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Fuel.Extra!.Text);
    }

    private static byte[] Packet(byte id, int size)
    {
        byte[] packet = new byte[size];
        BinaryPrimitives.WriteUInt16LittleEndian(packet, 2025);
        packet[5] = 1; packet[6] = id;
        return packet;
    }

    [Fact]
    public async Task UdpLapReplayValidatesHistoryThenProducesDistanceDeltaAndResetsSession()
    {
        using UdpClient reservation = new(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Close();
        await using TelemetryReceiver receiver = new(port);
        DrivingState state = new();
        TaskCompletionSource? pending = null;
        receiver.SessionReceived += v => { state.Receive(v); pending?.TrySetResult(); };
        receiver.LapsReceived += v => { state.Receive(v); pending?.TrySetResult(); };
        receiver.HistoryReceived += v => { state.Receive(v); pending?.TrySetResult(); };
        receiver.Start();
        using UdpClient sender = new();
        uint frame = 0;
        async Task Send(byte[] packet)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(23), ++frame);
            BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(15), frame);
            pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await sender.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, port));
            await pending.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        byte[] session = Packet(1, 753);
        session[35] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(session.AsSpan(33), 1000);
        await Send(session);
        for (int d = 0; d <= 900; d += 100) await Send(LapPacket(1, d, (uint)d * 100));
        await Send(LapPacket(2, 0, 0, 100000));
        Assert.Equal("—", state.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Timing.Main.Text);
        byte[] history = Packet(11, 1460);
        history[30] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(history.AsSpan(36), 100000);
        BinaryPrimitives.WriteUInt16LittleEndian(history.AsSpan(40), 30000);
        BinaryPrimitives.WriteUInt16LittleEndian(history.AsSpan(43), 30000);
        history[49] = 15;
        await Send(history);
        await Send(LapPacket(2, 150, 14000));
        DrivingDisplay live = state.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Assert.Equal("-1.00", live.Timing.Main.Text);
        Assert.Equal(DisplayTone.Good, live.Timing.Main.Tone);
        Assert.Contains("1:40.000", live.Timing.Footer.Text);
        byte[] invalid = LapPacket(2, 200, 19000);
        invalid[29 + 37] = 1;
        await Send(invalid);
        Assert.Contains("INVALID", state.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Timing.Main.Text);
        BinaryPrimitives.WriteUInt64LittleEndian(session.AsSpan(7), 99);
        await Send(session);
        Assert.Equal("—", state.Snapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Timing.Main.Text);
    }

    private static byte[] LapPacket(byte lap, float distance, uint ms, uint last = 0)
    {
        byte[] p = Packet(2, 1285);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(29), last);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(33), ms);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(49), distance);
        p[61] = 1; p[62] = lap; p[73] = 1; p[74] = 2;
        return p;
    }
    private static CarLap Car(int index, float distance, byte position) =>
        new(index, 0, 10000, 0, 0, 0, 0, distance, distance, position, 2, 0, 0, false, 4, 2);
}
