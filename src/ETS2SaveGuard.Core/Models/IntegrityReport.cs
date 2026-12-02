namespace ETS2SaveGuard.Core.Models;

public enum IntegrityStatus
{
    Healthy,
    Corrupted,
    ResetToZero,
    Missing
}

/// <summary>
/// Result of validating an ETS2 profile folder for corruption or reset-to-zero failures.
/// </summary>
public sealed class IntegrityReport
{
    public IntegrityStatus Status { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string? AffectedFile { get; init; }
    public DateTime? NewestSaveTimestampUtc { get; init; }
    public long ProfileSiiBytes { get; init; }
    public long NewestGameSiiBytes { get; init; }

    public bool IsHealthy => Status == IntegrityStatus.Healthy;
}
