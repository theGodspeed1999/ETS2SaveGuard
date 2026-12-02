namespace ETS2SaveGuard.Core.Models;

/// <summary>
/// Persisted backup metadata stored in each profile's state.json file.
/// </summary>
public sealed class ProfileBackupState
{
    public string ProfileHexId { get; set; } = string.Empty;
    public string DecodedName { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public bool IsSteamCloud { get; set; }
    public bool HasMaster { get; set; }
    public DateTime? MasterCreatedUtc { get; set; }
    public DateTime? LatestUpdatedUtc { get; set; }
    public DateTime? LatestSourceWriteUtc { get; set; }
    public long LatestProfileSiiBytes { get; set; }
    public long LatestGameSiiBytes { get; set; }
}
