using System.Collections.Concurrent;
using System.Text.Json;
using ETS2SaveGuard.Core.Models;

namespace ETS2SaveGuard.Core.Services;

public enum BackupTier
{
    Latest,
    Master
}

public enum BackupUpdateOutcome
{
    Updated,
    SkippedNotNewer,
    CorruptedDetected,
    Failed
}

public sealed class BackupUpdateResult
{
    public BackupUpdateOutcome Outcome { get; init; }
    public IntegrityReport? Report { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class CorruptionDetectedEventArgs : EventArgs
{
    public required string ProfileHexId { get; init; }
    public required string DecodedName { get; init; }
    public required string LiveProfilePath { get; init; }
    public required IntegrityReport Report { get; init; }
}

/// <summary>
/// Manages power-safe two-tier backups (Master + rolling Latest + Quarantine) per ETS2 profile.
/// </summary>
public sealed class BackupManager
{
    private const string MasterFolderName = "Master";
    private const string LatestFolderName = "Latest";
    private const string LatestStagingFolderName = "Latest_staging";
    private const string LatestOldFolderName = "Latest_old";
    private const string MasterStagingFolderName = "Master_staging";
    private const string MasterOldFolderName = "Master_old";
    private const string QuarantineFolderName = "Quarantine";
    private const string QuarantineStagingFolderName = "Quarantine_staging";
    private const string QuarantineOldFolderName = "Quarantine_old";
    private const string StateFileName = "state.json";

    private const int FileCopyMaxRetries = 5;
    private const int FileCopyRetryDelayMs = 500;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly SaveIntegrityChecker _integrityChecker;
    private readonly ConcurrentDictionary<string, object> _profileLocks = new(StringComparer.OrdinalIgnoreCase);

    private string _backupRootDirectory;

    public event EventHandler<CorruptionDetectedEventArgs>? OnCorruptionDetected;

    public BackupManager(string backupRootDirectory, SaveIntegrityChecker? integrityChecker = null)
    {
        if (string.IsNullOrWhiteSpace(backupRootDirectory))
        {
            throw new ArgumentException("Backup root directory cannot be empty.", nameof(backupRootDirectory));
        }

        _backupRootDirectory = backupRootDirectory;
        _integrityChecker = integrityChecker ?? new SaveIntegrityChecker();
        Directory.CreateDirectory(_backupRootDirectory);
    }

    public string BackupRootDirectory
    {
        get => _backupRootDirectory;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Backup root directory cannot be empty.", nameof(value));
            }

            _backupRootDirectory = value;
            Directory.CreateDirectory(_backupRootDirectory);
        }
    }

    public string GetProfileBackupDirectory(string profileHexId)
    {
        return Path.Combine(_backupRootDirectory, profileHexId);
    }

    public string GetMasterPath(string profileHexId)
    {
        return Path.Combine(GetProfileBackupDirectory(profileHexId), MasterFolderName);
    }

    public string GetLatestPath(string profileHexId)
    {
        return Path.Combine(GetProfileBackupDirectory(profileHexId), LatestFolderName);
    }

    public string GetQuarantinePath(string profileHexId)
    {
        return Path.Combine(GetProfileBackupDirectory(profileHexId), QuarantineFolderName);
    }

    public string GetStateFilePath(string profileHexId)
    {
        return Path.Combine(GetProfileBackupDirectory(profileHexId), StateFileName);
    }

    public bool HasMasterBackup(string profileHexId)
    {
        return Directory.Exists(GetMasterPath(profileHexId));
    }

    public bool HasLatestBackup(string profileHexId)
    {
        return Directory.Exists(GetLatestPath(profileHexId));
    }

    public ProfileBackupState? LoadState(string profileHexId)
    {
        string statePath = GetStateFilePath(profileHexId);
        if (!File.Exists(statePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(statePath);
            return JsonSerializer.Deserialize<ProfileBackupState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public List<ProfileBackupState> GetAllKnownStates()
    {
        var states = new List<ProfileBackupState>();
        if (!Directory.Exists(_backupRootDirectory))
        {
            return states;
        }

        foreach (string dir in Directory.EnumerateDirectories(_backupRootDirectory))
        {
            string stateFile = Path.Combine(dir, StateFileName);
            if (!File.Exists(stateFile))
            {
                continue;
            }

            try
            {
                string json = File.ReadAllText(stateFile);
                var state = JsonSerializer.Deserialize<ProfileBackupState>(json, JsonOptions);
                if (state != null)
                {
                    states.Add(state);
                }
            }
            catch
            {
                // Ignore corrupt metadata files during enumeration.
            }
        }

        return states;
    }

    public IntegrityReport ValidateFolderForMaster(string sourceProfilePath)
    {
        return _integrityChecker.CheckProfile(sourceProfilePath, lastKnownGoodState: null);
    }

    public ProfileBackupState SetMasterCopy(
        string profileHexId,
        string sourceProfilePath,
        bool isSteamCloud,
        string? liveProfilePath = null,
        bool overwriteExistingMaster = false,
        bool allowUnhealthy = false)
    {
        if (string.IsNullOrWhiteSpace(profileHexId))
        {
            throw new ArgumentException("Profile ID cannot be empty.", nameof(profileHexId));
        }

        if (string.IsNullOrWhiteSpace(sourceProfilePath) || !Directory.Exists(sourceProfilePath))
        {
            throw new DirectoryNotFoundException($"Source profile folder does not exist: {sourceProfilePath}");
        }

        lock (GetProfileLock(profileHexId))
        {
            string profileBackupDir = GetProfileBackupDirectory(profileHexId);
            Directory.CreateDirectory(profileBackupDir);

            string masterDir = Path.Combine(profileBackupDir, MasterFolderName);
            if (Directory.Exists(masterDir) && !overwriteExistingMaster)
            {
                throw new InvalidOperationException(
                    "Master copy already exists and cannot be overwritten without explicit user confirmation.");
            }

            IntegrityReport check = _integrityChecker.CheckProfile(sourceProfilePath, lastKnownGoodState: null);
            if (!check.IsHealthy && !allowUnhealthy)
            {
                throw new InvalidDataException($"Selected folder failed integrity validation: {check.Reason}");
            }

            string masterStaging = Path.Combine(profileBackupDir, MasterStagingFolderName);
            string masterOld = Path.Combine(profileBackupDir, MasterOldFolderName);

            DeleteDirectoryIfExists(masterStaging);
            DeleteDirectoryIfExists(masterOld);

            CopyDirectoryWithRetries(sourceProfilePath, masterStaging);

            try
            {
                if (Directory.Exists(masterDir))
                {
                    Directory.Move(masterDir, masterOld);
                }

                Directory.Move(masterStaging, masterDir);

                ProfileBackupState existing = LoadState(profileHexId) ?? new ProfileBackupState();
                var updatedState = new ProfileBackupState
                {
                    ProfileHexId = profileHexId,
                    DecodedName = ProfileNameDecoder.DecodeProfileName(profileHexId),
                    SourcePath = !string.IsNullOrWhiteSpace(liveProfilePath)
                        ? liveProfilePath
                        : (!string.IsNullOrWhiteSpace(existing.SourcePath) ? existing.SourcePath : sourceProfilePath),
                    IsSteamCloud = isSteamCloud,
                    HasMaster = true,
                    MasterCreatedUtc = DateTime.UtcNow,
                    LatestUpdatedUtc = existing.LatestUpdatedUtc,
                    LatestSourceWriteUtc = existing.LatestSourceWriteUtc,
                    LatestProfileSiiBytes = existing.LatestProfileSiiBytes,
                    LatestGameSiiBytes = existing.LatestGameSiiBytes
                };

                SaveStateAtomic(profileHexId, updatedState);
                DeleteDirectoryIfExists(masterOld);
                return updatedState;
            }
            catch
            {
                if (!Directory.Exists(masterDir) && Directory.Exists(masterOld))
                {
                    try
                    {
                        Directory.Move(masterOld, masterDir);
                    }
                    catch
                    {
                        // Best-effort rollback.
                    }
                }

                DeleteDirectoryIfExists(masterStaging);
                throw;
            }
        }
    }

    public BackupUpdateResult TryUpdateLatestCopy(
        string profileHexId,
        string liveProfilePath,
        bool isSteamCloud,
        bool force = false)
    {
        if (string.IsNullOrWhiteSpace(profileHexId))
        {
            throw new ArgumentException("Profile ID cannot be empty.", nameof(profileHexId));
        }

        lock (GetProfileLock(profileHexId))
        {
            string profileBackupDir = GetProfileBackupDirectory(profileHexId);
            Directory.CreateDirectory(profileBackupDir);

            string latestDir = Path.Combine(profileBackupDir, LatestFolderName);
            string latestStagingDir = Path.Combine(profileBackupDir, LatestStagingFolderName);
            string latestOldDir = Path.Combine(profileBackupDir, LatestOldFolderName);

            ProfileBackupState? existingState = LoadState(profileHexId);

            // Step 1: Skip unnecessary disk writes if live save is not strictly newer and Latest/ already exists.
            if (!force && existingState?.LatestSourceWriteUtc != null && Directory.Exists(latestDir))
            {
                DateTime? newestTimestamp = _integrityChecker.GetNewestSaveTimestampUtc(liveProfilePath);
                if (newestTimestamp != null && newestTimestamp.Value <= existingState.LatestSourceWriteUtc.Value)
                {
                    return new BackupUpdateResult
                    {
                        Outcome = BackupUpdateOutcome.SkippedNotNewer,
                        Message = "Live save has no newer changes; skipped backup."
                    };
                }
            }

            // Step 2: Run integrity check BEFORE touching any backups.
            IntegrityReport liveReport = _integrityChecker.CheckProfile(liveProfilePath, existingState);
            if (!liveReport.IsHealthy)
            {
                string decodedName = ProfileNameDecoder.DecodeProfileName(profileHexId);
                OnCorruptionDetected?.Invoke(this, new CorruptionDetectedEventArgs
                {
                    ProfileHexId = profileHexId,
                    DecodedName = decodedName,
                    LiveProfilePath = liveProfilePath,
                    Report = liveReport
                });

                return new BackupUpdateResult
                {
                    Outcome = BackupUpdateOutcome.CorruptedDetected,
                    Report = liveReport,
                    Message = liveReport.Reason
                };
            }

            // Step 3: Power-cut-safe atomic swap for Latest/
            DeleteDirectoryIfExists(latestStagingDir);
            DeleteDirectoryIfExists(latestOldDir);

            try
            {
                CopyDirectoryWithRetries(liveProfilePath, latestStagingDir);

                IntegrityReport stagingReport = _integrityChecker.CheckProfile(latestStagingDir, existingState);
                if (!stagingReport.IsHealthy)
                {
                    DeleteDirectoryIfExists(latestStagingDir);
                    return new BackupUpdateResult
                    {
                        Outcome = BackupUpdateOutcome.Failed,
                        Report = stagingReport,
                        Message = $"Staged backup verification failed: {stagingReport.Reason}"
                    };
                }

                if (Directory.Exists(latestDir))
                {
                    Directory.Move(latestDir, latestOldDir);
                }

                Directory.Move(latestStagingDir, latestDir);

                var newState = new ProfileBackupState
                {
                    ProfileHexId = profileHexId,
                    DecodedName = ProfileNameDecoder.DecodeProfileName(profileHexId),
                    SourcePath = liveProfilePath,
                    IsSteamCloud = isSteamCloud,
                    HasMaster = existingState?.HasMaster ?? Directory.Exists(GetMasterPath(profileHexId)),
                    MasterCreatedUtc = existingState?.MasterCreatedUtc,
                    LatestUpdatedUtc = DateTime.UtcNow,
                    LatestSourceWriteUtc = liveReport.NewestSaveTimestampUtc,
                    LatestProfileSiiBytes = liveReport.ProfileSiiBytes,
                    LatestGameSiiBytes = liveReport.NewestGameSiiBytes
                };

                SaveStateAtomic(profileHexId, newState);
                DeleteDirectoryIfExists(latestOldDir);

                return new BackupUpdateResult
                {
                    Outcome = BackupUpdateOutcome.Updated,
                    Report = liveReport,
                    Message = $"Updated Latest backup for {newState.DecodedName}."
                };
            }
            catch (Exception ex)
            {
                if (!Directory.Exists(latestDir) && Directory.Exists(latestOldDir))
                {
                    try
                    {
                        Directory.Move(latestOldDir, latestDir);
                    }
                    catch
                    {
                        // Best-effort rollback.
                    }
                }

                DeleteDirectoryIfExists(latestStagingDir);

                return new BackupUpdateResult
                {
                    Outcome = BackupUpdateOutcome.Failed,
                    Report = liveReport,
                    Message = $"Backup failed: {ex.Message}"
                };
            }
        }
    }

    public IntegrityReport RestoreFromBackup(string profileHexId, BackupTier tier, string? targetLivePath = null)
    {
        if (string.IsNullOrWhiteSpace(profileHexId))
        {
            throw new ArgumentException("Profile ID cannot be empty.", nameof(profileHexId));
        }

        lock (GetProfileLock(profileHexId))
        {
            string profileBackupDir = GetProfileBackupDirectory(profileHexId);
            ProfileBackupState? state = LoadState(profileHexId);

            string backupSourceDir = tier == BackupTier.Master
                ? Path.Combine(profileBackupDir, MasterFolderName)
                : Path.Combine(profileBackupDir, LatestFolderName);

            if (!Directory.Exists(backupSourceDir))
            {
                throw new DirectoryNotFoundException($"{tier} backup does not exist for profile '{profileHexId}'.");
            }

            IntegrityReport backupReport = _integrityChecker.CheckProfile(backupSourceDir, lastKnownGoodState: null);
            if (!backupReport.IsHealthy)
            {
                throw new InvalidOperationException(
                    $"{tier} backup failed integrity validation and cannot be restored: {backupReport.Reason}");
            }

            string? livePath = !string.IsNullOrWhiteSpace(targetLivePath) ? targetLivePath : state?.SourcePath;
            if (string.IsNullOrWhiteSpace(livePath))
            {
                throw new InvalidOperationException("Target live profile path is unknown.");
            }

            // Step 1: Quarantine current broken live profile first.
            if (Directory.Exists(livePath))
            {
                QuarantineLiveProfile(profileBackupDir, livePath);
            }

            // Step 2: Replace live profile directory cleanly with the chosen backup.
            ReplaceDirectoryContentsWithRetries(backupSourceDir, livePath);

            // Step 3: Update state.json timestamps and byte counts so watcher avoids infinite loops.
            IntegrityReport restoredReport = _integrityChecker.CheckProfile(livePath, lastKnownGoodState: null);
            var updatedState = new ProfileBackupState
            {
                ProfileHexId = profileHexId,
                DecodedName = ProfileNameDecoder.DecodeProfileName(profileHexId),
                SourcePath = livePath,
                IsSteamCloud = state?.IsSteamCloud ?? false,
                HasMaster = state?.HasMaster ?? Directory.Exists(GetMasterPath(profileHexId)),
                MasterCreatedUtc = state?.MasterCreatedUtc,
                LatestUpdatedUtc = state?.LatestUpdatedUtc,
                LatestSourceWriteUtc = restoredReport.NewestSaveTimestampUtc,
                LatestProfileSiiBytes = restoredReport.ProfileSiiBytes,
                LatestGameSiiBytes = restoredReport.NewestGameSiiBytes
            };

            SaveStateAtomic(profileHexId, updatedState);
            return restoredReport;
        }
    }

    private void QuarantineLiveProfile(string profileBackupDir, string livePath)
    {
        string quarantineDir = Path.Combine(profileBackupDir, QuarantineFolderName);
        string quarantineStaging = Path.Combine(profileBackupDir, QuarantineStagingFolderName);
        string quarantineOld = Path.Combine(profileBackupDir, QuarantineOldFolderName);

        DeleteDirectoryIfExists(quarantineStaging);
        DeleteDirectoryIfExists(quarantineOld);

        CopyDirectoryWithRetries(livePath, quarantineStaging);

        try
        {
            if (Directory.Exists(quarantineDir))
            {
                Directory.Move(quarantineDir, quarantineOld);
            }

            Directory.Move(quarantineStaging, quarantineDir);
            DeleteDirectoryIfExists(quarantineOld);
        }
        catch
        {
            if (!Directory.Exists(quarantineDir) && Directory.Exists(quarantineOld))
            {
                try
                {
                    Directory.Move(quarantineOld, quarantineDir);
                }
                catch
                {
                    // Best-effort rollback.
                }
            }

            DeleteDirectoryIfExists(quarantineStaging);
            throw;
        }
    }

    private void SaveStateAtomic(string profileHexId, ProfileBackupState state)
    {
        string profileBackupDir = GetProfileBackupDirectory(profileHexId);
        Directory.CreateDirectory(profileBackupDir);
        string statePath = Path.Combine(profileBackupDir, StateFileName);
        string tempPath = statePath + ".tmp";

        string json = JsonSerializer.Serialize(state, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, statePath, overwrite: true);
    }

    private object GetProfileLock(string profileHexId)
    {
        return _profileLocks.GetOrAdd(profileHexId, _ => new object());
    }

    private static void ReplaceDirectoryContentsWithRetries(string sourceDir, string destinationDir)
    {
        if (Directory.Exists(destinationDir))
        {
            foreach (string file in Directory.GetFiles(destinationDir))
            {
                DeleteFileWithRetries(file);
            }

            foreach (string subDir in Directory.GetDirectories(destinationDir))
            {
                DeleteDirectoryWithRetries(subDir);
            }
        }
        else
        {
            Directory.CreateDirectory(destinationDir);
        }

        CopyDirectoryWithRetries(sourceDir, destinationDir);
    }

    private static void CopyDirectoryWithRetries(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);

        foreach (string filePath in Directory.GetFiles(sourceDir))
        {
            string fileName = Path.GetFileName(filePath);
            string destFile = Path.Combine(destinationDir, fileName);
            CopyFileWithRetries(filePath, destFile);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string dirName = Path.GetFileName(subDir);
            string destSubDir = Path.Combine(destinationDir, dirName);
            CopyDirectoryWithRetries(subDir, destSubDir);
        }
    }

    private static void CopyFileWithRetries(string sourceFile, string destinationFile)
    {
        for (int attempt = 1; attempt <= FileCopyMaxRetries; attempt++)
        {
            try
            {
                using (var sourceStream = new FileStream(
                    sourceFile,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var destStream = new FileStream(
                    destinationFile,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None))
                {
                    sourceStream.CopyTo(destStream);
                    destStream.Flush(flushToDisk: true);
                }

                DateTime sourceWriteUtc = File.GetLastWriteTimeUtc(sourceFile);
                File.SetLastWriteTimeUtc(destinationFile, sourceWriteUtc);
                return;
            }
            catch (IOException) when (attempt < FileCopyMaxRetries)
            {
                Thread.Sleep(FileCopyRetryDelayMs);
            }
            catch (UnauthorizedAccessException) when (attempt < FileCopyMaxRetries)
            {
                Thread.Sleep(FileCopyRetryDelayMs);
            }
        }
    }

    private static void DeleteFileWithRetries(string filePath)
    {
        for (int attempt = 1; attempt <= FileCopyMaxRetries; attempt++)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    File.SetAttributes(filePath, FileAttributes.Normal);
                    File.Delete(filePath);
                }

                return;
            }
            catch (IOException) when (attempt < FileCopyMaxRetries)
            {
                Thread.Sleep(FileCopyRetryDelayMs);
            }
            catch (UnauthorizedAccessException) when (attempt < FileCopyMaxRetries)
            {
                Thread.Sleep(FileCopyRetryDelayMs);
            }
        }
    }

    private static void DeleteDirectoryWithRetries(string dirPath)
    {
        for (int attempt = 1; attempt <= FileCopyMaxRetries; attempt++)
        {
            try
            {
                if (Directory.Exists(dirPath))
                {
                    ClearReadOnlyAttributes(dirPath);
                    Directory.Delete(dirPath, recursive: true);
                }

                return;
            }
            catch (IOException) when (attempt < FileCopyMaxRetries)
            {
                Thread.Sleep(FileCopyRetryDelayMs);
            }
            catch (UnauthorizedAccessException) when (attempt < FileCopyMaxRetries)
            {
                Thread.Sleep(FileCopyRetryDelayMs);
            }
        }
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            ClearReadOnlyAttributes(path);
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore cleanup failure for leftover temp directories.
        }
    }

    private static void ClearReadOnlyAttributes(string dirPath)
    {
        foreach (string file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch
            {
                // Ignore attribute errors.
            }
        }
    }
}
