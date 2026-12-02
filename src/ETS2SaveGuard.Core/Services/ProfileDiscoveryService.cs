using ETS2SaveGuard.Core.Models;

namespace ETS2SaveGuard.Core.Services;

/// <summary>
/// Discovers local and Steam Cloud ETS2 profiles from disk and known backup states.
/// </summary>
public sealed class ProfileDiscoveryService
{
    public static string GetDefaultEts2RootPath()
    {
        string userDocs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Documents",
            "Euro Truck Simulator 2");

        if (Directory.Exists(userDocs))
        {
            return userDocs;
        }

        string myDocs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Euro Truck Simulator 2");

        return Directory.Exists(myDocs) ? myDocs : userDocs;
    }

    public static string ResolveEts2RootPath(string? customEts2RootPath)
    {
        return string.IsNullOrWhiteSpace(customEts2RootPath)
            ? GetDefaultEts2RootPath()
            : customEts2RootPath.Trim();
    }

    public List<ProfileInfo> DiscoverProfiles(
        string? customEts2RootPath,
        IReadOnlyCollection<string>? disabledWatchProfiles = null,
        IEnumerable<ProfileBackupState>? knownStates = null)
    {
        var results = new List<ProfileInfo>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disabled = disabledWatchProfiles ?? Array.Empty<string>();
        string rootPath = ResolveEts2RootPath(customEts2RootPath);

        ScanDirectory(Path.Combine(rootPath, "profiles"), isSteamCloud: false, results, seenKeys, disabled);
        ScanDirectory(Path.Combine(rootPath, "steam_profiles"), isSteamCloud: true, results, seenKeys, disabled);

        if (knownStates != null)
        {
            foreach (var state in knownStates)
            {
                if (string.IsNullOrWhiteSpace(state.ProfileHexId) || string.IsNullOrWhiteSpace(state.SourcePath))
                {
                    continue;
                }

                string uniqueKey = BuildKey(state.ProfileHexId, state.SourcePath);
                if (seenKeys.Contains(uniqueKey))
                {
                    continue;
                }

                // Also skip if the same hex ID was already found in the current root directory.
                if (results.Any(p => p.ProfileHexId.Equals(state.ProfileHexId, StringComparison.OrdinalIgnoreCase)
                                     && p.IsSteamCloud == state.IsSteamCloud))
                {
                    continue;
                }

                bool exists = Directory.Exists(state.SourcePath);
                results.Add(new ProfileInfo
                {
                    ProfileHexId = state.ProfileHexId,
                    DecodedName = string.IsNullOrWhiteSpace(state.DecodedName)
                        ? ProfileNameDecoder.DecodeProfileName(state.ProfileHexId)
                        : state.DecodedName,
                    SourcePath = state.SourcePath,
                    IsSteamCloud = state.IsSteamCloud,
                    LastModifiedUtc = state.LatestSourceWriteUtc,
                    AutoWatchEnabled = !disabled.Contains(state.ProfileHexId),
                    ExistsOnDisk = exists
                });
            }
        }

        return results
            .OrderBy(p => p.IsSteamCloud)
            .ThenBy(p => p.DecodedName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void ScanDirectory(
        string containerPath,
        bool isSteamCloud,
        List<ProfileInfo> results,
        HashSet<string> seenKeys,
        IReadOnlyCollection<string> disabledWatchProfiles)
    {
        if (!Directory.Exists(containerPath))
        {
            return;
        }

        try
        {
            foreach (string dir in Directory.EnumerateDirectories(containerPath))
            {
                string folderName = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith('.'))
                {
                    continue;
                }

                string key = BuildKey(folderName, dir);
                if (!seenKeys.Add(key))
                {
                    continue;
                }

                DateTime? lastWriteUtc = GetQuickLastModifiedUtc(dir);

                results.Add(new ProfileInfo
                {
                    ProfileHexId = folderName,
                    DecodedName = ProfileNameDecoder.DecodeProfileName(folderName),
                    SourcePath = dir,
                    IsSteamCloud = isSteamCloud,
                    LastModifiedUtc = lastWriteUtc,
                    AutoWatchEnabled = !disabledWatchProfiles.Contains(folderName),
                    ExistsOnDisk = true
                });
            }
        }
        catch
        {
            // Ignore unreadable directories so discovery remains resilient.
        }
    }

    private static DateTime? GetQuickLastModifiedUtc(string profileDir)
    {
        try
        {
            string profileSii = Path.Combine(profileDir, "profile.sii");
            if (File.Exists(profileSii))
            {
                return File.GetLastWriteTimeUtc(profileSii);
            }

            return Directory.GetLastWriteTimeUtc(profileDir);
        }
        catch
        {
            return null;
        }
    }

    private static string BuildKey(string hexId, string sourcePath)
    {
        return $"{hexId}|{Path.GetFullPath(sourcePath)}";
    }
}
