namespace ETS2SaveGuard.Core.Models;

/// <summary>
/// Represents a discovered Euro Truck Simulator 2 user profile on disk.
/// </summary>
public sealed class ProfileInfo
{
    public required string ProfileHexId { get; init; }
    public required string DecodedName { get; init; }
    public required string SourcePath { get; init; }
    public bool IsSteamCloud { get; init; }
    public DateTime? LastModifiedUtc { get; set; }
    public bool AutoWatchEnabled { get; set; } = true;
    public bool ExistsOnDisk { get; set; } = true;

    public string TypeLabel => IsSteamCloud ? "Steam Cloud" : "Local";
}
