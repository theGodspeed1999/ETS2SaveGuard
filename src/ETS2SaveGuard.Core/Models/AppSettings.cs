using System.Text.Json;

namespace ETS2SaveGuard.Core.Models;

public enum LaunchPlatform
{
    Steam,
    TruckersMP,
    CustomExe
}

/// <summary>
/// User-configurable application settings persisted locally in JSON.
/// </summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string? CustomEts2RootPath { get; set; }
    public string? CustomGameExePath { get; set; }
    public string? CustomTruckersMpExePath { get; set; }
    public LaunchPlatform PreferredLaunchPlatform { get; set; } = LaunchPlatform.Steam;
    public bool ContinuousFileWatch { get; set; }
    public string BackupStoragePath { get; set; } = GetDefaultBackupStoragePath();
    public string UpdateRepository { get; set; } = Services.GitHubUpdateService.DefaultRepository;
    public bool CheckUpdatesOnStartup { get; set; }
    public bool DismissedDependencyPrompt { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public HashSet<string> DisabledWatchProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string GetDefaultAppDataRoot()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ETS2SaveGuard");
    }

    public static string GetDefaultBackupStoragePath()
    {
        return Path.Combine(GetDefaultAppDataRoot(), "Backups");
    }

    public static string GetSettingsFilePath()
    {
        return Path.Combine(GetDefaultAppDataRoot(), "settings.json");
    }

    public string GetEffectiveBackupStoragePath()
    {
        return string.IsNullOrWhiteSpace(BackupStoragePath)
            ? GetDefaultBackupStoragePath()
            : BackupStoragePath;
    }

    public static AppSettings Load(string? filePath = null)
    {
        var path = filePath ?? GetSettingsFilePath();
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            var json = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            settings.DisabledWatchProfiles = new HashSet<string>(
                settings.DisabledWatchProfiles ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(settings.BackupStoragePath))
            {
                settings.BackupStoragePath = GetDefaultBackupStoragePath();
            }

            if (string.IsNullOrWhiteSpace(settings.UpdateRepository))
            {
                settings.UpdateRepository = Services.GitHubUpdateService.DefaultRepository;
            }

            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(string? filePath = null)
    {
        var path = filePath ?? GetSettingsFilePath();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = path + ".tmp";
        var json = JsonSerializer.Serialize(this, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
