namespace F1TelemetryOverlay.Core;

public sealed record LapTiming(uint CurrentMs, uint? BestMs, double? DeltaSeconds,
    bool Invalid, int Sector, int? Sector1DeltaMs, int? Sector2DeltaMs, long Timestamp)
{
    public int? Sector3DeltaMs { get; init; }
}

/// <summary>Records distance/time traces locally. Never extrapolates through missing telemetry.</summary>
public sealed class SessionBestTracker
{
    private readonly List<Sample> _current = [];
    private Sample[] _best = [];
    private SessionIdentity? _identity;
    private CarLap? _previous;
    private bool _eligible;
    private int _bestS1, _bestS2;
    private int _trackLength;
    private readonly Dictionary<int, (uint Time, Sample[] Trace)> _completed = [];
    public uint? BestMs { get; private set; }

    public void Reset()
    {
        _current.Clear();
        _best = [];
        _identity = null;
        _previous = null;
        _eligible = false;
        BestMs = null;
        _bestS1 = _bestS2 = 0;
        _completed.Clear();
    }

    public void SetTrackLength(int metres) => _trackLength = metres;

    public void UpdateHistory(HistoryTelemetry history)
    {
        CompletedLap? best = history.Laps.Where(l => l.Valid && l.TimeMs > 0).MinBy(l => l.TimeMs);
        BestMs = best?.TimeMs;
        _bestS1 = best?.Sector1Ms ?? 0;
        _bestS2 = best?.Sector2Ms ?? 0;
        if (best is null) { _best = []; return; }
        _best = _completed.TryGetValue(best.Number, out var completed) && completed.Time == best.TimeMs
            ? completed.Trace : [];
    }

    public LapTiming? Update(LapTelemetry packet)
    {
        if (packet.Identity.Player >= packet.Cars.Count) return null;
        CarLap car = packet.Cars[packet.Identity.Player];
        if (_identity is not null && (_identity.Uid != packet.Identity.Uid || _identity.Player != packet.Identity.Player))
            Reset();
        // Overall frame is monotonic even through flashbacks. Ignore reordered datagrams.
        if (_identity is not null && packet.Identity.Frame <= _identity.Frame) return null;
        bool rewind = _identity is not null && packet.Identity.Time < _identity.Time;
        if (rewind)
        {
            // A previously completed best may lie in the abandoned timeline.
            Reset();
        }
        _identity = packet.Identity;

        if (_previous is not null && car.Lap != _previous.Lap)
        {
            if (car.Lap == _previous.Lap + 1 && _eligible && _current.Count >= 2 &&
                car.LastMs > 0 && car.LastMs >= _previous.CurrentMs &&
                _trackLength > 0 && _previous.Distance >= _trackLength - 200)
            {
                _current.Add(new Sample(_trackLength, car.LastMs));
                // History confirms final validity; a lap can be invalidated at the finish line.
                _completed[_previous.Lap] = (car.LastMs, _current.ToArray());
                if (_completed.Count > 100) _completed.Remove(_completed.Keys.Min());
            }
            _current.Clear();
            _eligible = car.Distance is >= 0 and <= 100 && car.CurrentMs <= 3000;
            if (_eligible) _current.Add(new Sample(0, 0));
        }
        else if (_previous is null)
        {
            _eligible = car.Distance is >= 0 and <= 100 && car.CurrentMs <= 3000;
            if (_eligible) _current.Add(new Sample(0, 0));
        }

        if (car.Invalid || car.PitStatus != 0 || car.DriverStatus is 0 or 2 or 3 || car.ResultStatus != 2)
            _eligible = false;
        if (_previous is not null && car.Lap == _previous.Lap &&
            (car.Distance < _previous.Distance - 2 || car.CurrentMs < _previous.CurrentMs))
            _eligible = false;
        if (_current.Count > 0 && car.Distance - _current[^1].Distance > 200) _eligible = false;
        if (_eligible && car.Distance >= 0 && (_current.Count == 0 || car.Distance >= _current[^1].Distance + 2))
            _current.Add(new Sample(car.Distance, car.CurrentMs));

        double? delta = null;
        if (car.PitStatus == 0 && car.ResultStatus == 2 && car.DriverStatus is 1 or 4 && _best.Length > 1)
        {
            int index = Array.BinarySearch(_best, new Sample(car.Distance, 0), DistanceComparer.Instance);
            if (index >= 0) delta = (car.CurrentMs - _best[index].TimeMs) / 1000d;
            else
            {
                int next = ~index;
                if (next > 0 && next < _best.Length)
                {
                    Sample a = _best[next - 1], b = _best[next];
                    if (b.Distance - a.Distance <= 200)
                    {
                        double reference = a.TimeMs + (b.TimeMs - a.TimeMs) *
                            (car.Distance - a.Distance) / (b.Distance - a.Distance);
                        delta = (car.CurrentMs - reference) / 1000d;
                    }
                }
            }
        }
        _previous = car;
        return new(car.CurrentMs, BestMs, delta, car.Invalid, car.Sector,
            BestMs.HasValue && car.Sector >= 1 && car.Sector1Ms > 0 ? car.Sector1Ms - _bestS1 : null,
            BestMs.HasValue && car.Sector >= 2 && car.Sector2Ms > 0 ? car.Sector2Ms - _bestS2 : null,
            packet.Timestamp)
        {
            Sector3DeltaMs = car.Sector == 2 && delta.HasValue && BestMs.HasValue
                ? (int)Math.Round(delta.Value * 1000) - (car.Sector1Ms - _bestS1) - (car.Sector2Ms - _bestS2) : null,
        };
    }

    private readonly record struct Sample(float Distance, double TimeMs);
    private sealed class DistanceComparer : IComparer<Sample>
    {
        public static readonly DistanceComparer Instance = new();
        public int Compare(Sample a, Sample b) => a.Distance.CompareTo(b.Distance);
    }
}
