using System.Collections.Concurrent;
using ETS2SaveGuard.Core.Models;

namespace ETS2SaveGuard.Core.Services;

public sealed class SaveBackupProcessedEventArgs : EventArgs
{
    public required ProfileInfo Profile { get; init; }
    public required BackupUpdateResult Result { get; init; }
}

/// <summary>
/// Watches monitored ETS2 profile directories for .sii changes and triggers debounced backups.
/// </summary>
public sealed class SaveWatcherService : IDisposable
{
    private const int DebounceMilliseconds = 3000;

    private readonly BackupManager _backupManager;
    private readonly object _sync = new();
    private readonly Dictionary<string, WatchedProfileEntry> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Timer> _debounceTimers = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event EventHandler<SaveBackupProcessedEventArgs>? OnBackupProcessed;
    public event EventHandler<string>? OnWatcherLog;

    public SaveWatcherService(BackupManager backupManager)
    {
        _backupManager = backupManager;
    }

    public void UpdateWatchedProfiles(IEnumerable<ProfileInfo> profiles)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            ClearWatchersLocked();

            foreach (ProfileInfo profile in profiles)
            {
                if (!profile.AutoWatchEnabled || !Directory.Exists(profile.SourcePath))
                {
                    continue;
                }

                try
                {
                    var fsw = new FileSystemWatcher(profile.SourcePath)
                    {
                        IncludeSubdirectories = true,
                        Filter = "*.sii",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                        InternalBufferSize = 32 * 1024
                    };

                    fsw.Changed += (_, _) => ScheduleDebouncedBackup(profile.ProfileHexId);
                    fsw.Created += (_, _) => ScheduleDebouncedBackup(profile.ProfileHexId);
                    fsw.Renamed += (_, _) => ScheduleDebouncedBackup(profile.ProfileHexId);
                    fsw.Error += (_, e) => HandleWatcherError(profile, e.GetException());

                    fsw.EnableRaisingEvents = true;
                    _watchers[profile.ProfileHexId] = new WatchedProfileEntry(profile, fsw);
                }
                catch (Exception ex)
                {
                    OnWatcherLog?.Invoke(
                        this,
                        $"Could not start watcher for '{profile.DecodedName}': {ex.Message}");
                }
            }
        }
    }

    private void ScheduleDebouncedBackup(string profileHexId)
    {
        if (_disposed)
        {
            return;
        }

        _debounceTimers.AddOrUpdate(
            profileHexId,
            id => new Timer(_ => ExecuteDebouncedBackup(id), null, DebounceMilliseconds, Timeout.Infinite),
            (_, existingTimer) =>
            {
                try
                {
                    existingTimer.Change(DebounceMilliseconds, Timeout.Infinite);
                }
                catch (ObjectDisposedException)
                {
                    return new Timer(_ => ExecuteDebouncedBackup(profileHexId), null, DebounceMilliseconds, Timeout.Infinite);
                }

                return existingTimer;
            });
    }

    private void ExecuteDebouncedBackup(string profileHexId)
    {
        if (_disposed)
        {
            return;
        }

        ProfileInfo? profile = null;
        lock (_sync)
        {
            if (_watchers.TryGetValue(profileHexId, out WatchedProfileEntry? entry))
            {
                profile = entry.Profile;
            }
        }

        if (profile == null)
        {
            return;
        }

        try
        {
            BackupUpdateResult result = _backupManager.TryUpdateLatestCopy(
                profile.ProfileHexId,
                profile.SourcePath,
                profile.IsSteamCloud);

            if (result.Outcome != BackupUpdateOutcome.SkippedNotNewer)
            {
                OnBackupProcessed?.Invoke(this, new SaveBackupProcessedEventArgs
                {
                    Profile = profile,
                    Result = result
                });
            }
        }
        catch (Exception ex)
        {
            OnWatcherLog?.Invoke(
                this,
                $"Auto-backup error for '{profile.DecodedName}': {ex.Message}");
        }
    }

    private void HandleWatcherError(ProfileInfo profile, Exception? exception)
    {
        string reason = exception is InternalBufferOverflowException
            ? "FileSystemWatcher buffer overflow; running recovery scan."
            : $"FileSystemWatcher error ({exception?.Message ?? "unknown"}); scheduling recovery check.";

        OnWatcherLog?.Invoke(this, $"[{profile.DecodedName}] {reason}");

        if (Directory.Exists(profile.SourcePath))
        {
            ScheduleDebouncedBackup(profile.ProfileHexId);
        }
    }

    private void ClearWatchersLocked()
    {
        foreach (WatchedProfileEntry entry in _watchers.Values)
        {
            try
            {
                entry.Watcher.EnableRaisingEvents = false;
                entry.Watcher.Dispose();
            }
            catch
            {
                // Ignore disposal issues.
            }
        }

        _watchers.Clear();

        foreach (Timer timer in _debounceTimers.Values)
        {
            try
            {
                timer.Dispose();
            }
            catch
            {
                // Ignore timer disposal issues.
            }
        }

        _debounceTimers.Clear();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ClearWatchersLocked();
        }
    }

    private sealed record WatchedProfileEntry(ProfileInfo Profile, FileSystemWatcher Watcher);
}
