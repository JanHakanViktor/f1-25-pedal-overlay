namespace F1TelemetryOverlay.Core;

/// <summary>Energy accounting, not a lap-time optimality score. Standard 2025 F1 allowance model.</summary>
public sealed record ErsUsage(double UsedMj, double GeneratedMj, double? AllowanceMj, double? ExtraAvailableMj)
{
    public static ErsUsage? From(FuelTelemetry fuel, byte? formula)
    {
        if (fuel.DeployedJoules is not double used || fuel.RecoveredKJoules is not double k ||
            fuel.RecoveredHJoules is not double h || !double.IsFinite(used + k + h) || Math.Min(used, Math.Min(k, h)) < 0)
            return null;
        // A rules-based allowance is only applied to F1 Modern, not F2 or unknown formulas.
        double? allowance = formula == 0 && used <= 4_050_000 ? 4d : null;
        double? extra = allowance.HasValue ? Math.Max(0, Math.Min(allowance.Value - used / 1e6, fuel.EnergyJoules / 1e6)) : null;
        return new(used / 1e6, (k + h) / 1e6, allowance, extra);
    }
}
