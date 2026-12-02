using System.Text;
using ETS2SaveGuard.Core.Services;

namespace ETS2SaveGuard.Tests;

public sealed class BackupManagerTests : IDisposable
{
    private const string ProfileHexId = "547275636B6572"; // "Trucker"

    private readonly string _tempRoot;
    private readonly string _liveProfileDir;
    private readonly string _backupRootDir;
    private readonly BackupManager _backupManager;

    public BackupManagerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ETS2SaveGuardTests_Backup_" + Guid.NewGuid().ToString("N"));
        _liveProfileDir = Path.Combine(_tempRoot, "live", "profiles", ProfileHexId);
        _backupRootDir = Path.Combine(_tempRoot, "backups");
        Directory.CreateDirectory(Path.Combine(_liveProfileDir, "save", "autosave"));
        _backupManager = new BackupManager(_backupRootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void SetMasterCopy_CreatesMasterAndNeverOverwrittenByTryUpdateLatestCopy()
    {
        WriteHealthyProfile(_liveProfileDir, "MASTER_MARKER", DateTime.UtcNow.AddMinutes(-10));

        _backupManager.SetMasterCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);

        string masterGamePath = Path.Combine(_backupManager.GetMasterPath(ProfileHexId), "save", "autosave", "game.sii");
        Assert.True(File.Exists(masterGamePath));
        Assert.Contains("MASTER_MARKER", File.ReadAllText(masterGamePath));

        // Now update live save with newer marker & timestamp
        WriteHealthyProfile(_liveProfileDir, "UPDATED_MARKER", DateTime.UtcNow);
        BackupUpdateResult updateResult = _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);

        Assert.Equal(BackupUpdateOutcome.Updated, updateResult.Outcome);
        Assert.Contains("MASTER_MARKER", File.ReadAllText(masterGamePath));

        string latestGamePath = Path.Combine(_backupManager.GetLatestPath(ProfileHexId), "save", "autosave", "game.sii");
        Assert.Contains("UPDATED_MARKER", File.ReadAllText(latestGamePath));

        // Attempting SetMasterCopy again without explicit confirmation must throw
        Assert.Throws<InvalidOperationException>(() =>
            _backupManager.SetMasterCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false));
    }

    [Fact]
    public void TryUpdateLatestCopy_NewerTimestampUpdatesAndCleansOldSnapshots()
    {
        DateTime t1 = DateTime.UtcNow.AddMinutes(-5);
        WriteHealthyProfile(_liveProfileDir, "SAVE_V1", t1);

        BackupUpdateResult r1 = _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);
        Assert.Equal(BackupUpdateOutcome.Updated, r1.Outcome);

        // Same timestamp should skip
        BackupUpdateResult rSkip = _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);
        Assert.Equal(BackupUpdateOutcome.SkippedNotNewer, rSkip.Outcome);

        // Newer timestamp should update Latest and leave no staging/old folders
        DateTime t2 = DateTime.UtcNow;
        WriteHealthyProfile(_liveProfileDir, "SAVE_V2", t2);
        BackupUpdateResult r2 = _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);

        Assert.Equal(BackupUpdateOutcome.Updated, r2.Outcome);
        string profileBackupDir = _backupManager.GetProfileBackupDirectory(ProfileHexId);
        string[] subdirs = Directory.GetDirectories(profileBackupDir).Select(Path.GetFileName).ToArray()!;
        Assert.Equal(new[] { "Latest" }, subdirs);

        string latestGamePath = Path.Combine(_backupManager.GetLatestPath(ProfileHexId), "save", "autosave", "game.sii");
        Assert.Contains("SAVE_V2", File.ReadAllText(latestGamePath));
    }

    [Fact]
    public void TryUpdateLatestCopy_CorruptedLiveSave_RefusesOverwriteAndFiresOnCorruptionDetected()
    {
        DateTime t1 = DateTime.UtcNow.AddMinutes(-5);
        WriteHealthyProfile(_liveProfileDir, "GOOD_BACKUP", t1);
        Assert.Equal(BackupUpdateOutcome.Updated,
            _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false).Outcome);

        CorruptionDetectedEventArgs? firedEvent = null;
        _backupManager.OnCorruptionDetected += (_, args) => firedEvent = args;

        // Corrupt live save with 0-byte game.sii and newer timestamp
        string liveGamePath = Path.Combine(_liveProfileDir, "save", "autosave", "game.sii");
        File.WriteAllBytes(liveGamePath, Array.Empty<byte>());
        File.SetLastWriteTimeUtc(liveGamePath, DateTime.UtcNow);

        BackupUpdateResult corruptedResult = _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);

        Assert.Equal(BackupUpdateOutcome.CorruptedDetected, corruptedResult.Outcome);
        Assert.NotNull(firedEvent);
        Assert.Equal(ProfileHexId, firedEvent!.ProfileHexId);

        // Latest backup must still hold GOOD_BACKUP
        string latestGamePath = Path.Combine(_backupManager.GetLatestPath(ProfileHexId), "save", "autosave", "game.sii");
        Assert.Contains("GOOD_BACKUP", File.ReadAllText(latestGamePath));

        // Also test null-byte corruption
        File.WriteAllBytes(liveGamePath, new byte[128]);
        File.SetLastWriteTimeUtc(liveGamePath, DateTime.UtcNow.AddSeconds(5));
        firedEvent = null;

        BackupUpdateResult nullByteResult = _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);
        Assert.Equal(BackupUpdateOutcome.CorruptedDetected, nullByteResult.Outcome);
        Assert.NotNull(firedEvent);
        Assert.Contains("GOOD_BACKUP", File.ReadAllText(latestGamePath));
    }

    [Fact]
    public void RestoreFromBackup_RestoresLatestAndMasterAndCreatesQuarantine()
    {
        DateTime tMaster = DateTime.UtcNow.AddMinutes(-10);
        WriteHealthyProfile(_liveProfileDir, "MASTER_STATE", tMaster);
        _backupManager.SetMasterCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);

        DateTime tLatest = DateTime.UtcNow.AddMinutes(-5);
        WriteHealthyProfile(_liveProfileDir, "LATEST_STATE", tLatest);
        _backupManager.TryUpdateLatestCopy(ProfileHexId, _liveProfileDir, isSteamCloud: false);

        // Wipe/corrupt live save
        string liveProfileSii = Path.Combine(_liveProfileDir, "profile.sii");
        string liveGameSii = Path.Combine(_liveProfileDir, "save", "autosave", "game.sii");
        File.WriteAllBytes(liveProfileSii, new byte[128]); // Null-byte corruption
        File.WriteAllBytes(liveGameSii, Array.Empty<byte>());

        // Restore Latest
        var latestReport = _backupManager.RestoreFromBackup(ProfileHexId, BackupTier.Latest, _liveProfileDir);
        Assert.True(latestReport.IsHealthy);
        Assert.Contains("LATEST_STATE", File.ReadAllText(liveGameSii));

        // Quarantine must hold the broken live profile
        string quarantineProfileSii = Path.Combine(_backupManager.GetQuarantinePath(ProfileHexId), "profile.sii");
        Assert.True(File.Exists(quarantineProfileSii));
        Assert.Equal(128, new FileInfo(quarantineProfileSii).Length);

        // Wipe again and restore Master
        File.WriteAllBytes(liveGameSii, Array.Empty<byte>());
        var masterReport = _backupManager.RestoreFromBackup(ProfileHexId, BackupTier.Master, _liveProfileDir);
        Assert.True(masterReport.IsHealthy);
        Assert.Contains("MASTER_STATE", File.ReadAllText(liveGameSii));
    }

    private static void WriteHealthyProfile(string profileDir, string marker, DateTime timestampUtc)
    {
        Directory.CreateDirectory(Path.Combine(profileDir, "save", "autosave"));

        string profilePath = Path.Combine(profileDir, "profile.sii");
        string gamePath = Path.Combine(profileDir, "save", "autosave", "game.sii");
        string infoPath = Path.Combine(profileDir, "save", "autosave", "info.sii");

        string profileBody = "ScsC" + marker + new string('P', 256);
        string gameBody = "ScsC" + marker + new string('G', 512);
        string infoBody = "ScsC" + marker + new string('I', 128);

        File.WriteAllText(profilePath, profileBody, Encoding.ASCII);
        File.WriteAllText(gamePath, gameBody, Encoding.ASCII);
        File.WriteAllText(infoPath, infoBody, Encoding.ASCII);

        File.SetLastWriteTimeUtc(profilePath, timestampUtc);
        File.SetLastWriteTimeUtc(gamePath, timestampUtc);
        File.SetLastWriteTimeUtc(infoPath, timestampUtc);
    }
}
