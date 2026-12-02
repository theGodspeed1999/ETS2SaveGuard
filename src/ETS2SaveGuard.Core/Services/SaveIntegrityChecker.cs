using System.Text;
using System.Text.RegularExpressions;
using ETS2SaveGuard.Core.Models;

namespace ETS2SaveGuard.Core.Services;

/// <summary>
/// Validates ETS2 profile and save files against power-loss corruption and reset-to-zero failures.
/// </summary>
public sealed class SaveIntegrityChecker
{
    private const int MinimumValidBytes = 64;
    private const long PlaintextZeroCheckThresholdBytes = 10_000;
    private const long SizeCollapseThresholdBytes = 10_240;
    private const double MinimumRetainedSizeRatio = 0.35;

    private static readonly byte[] SigScsC = "ScsC"u8.ToArray();
    private static readonly byte[] SigBsii = "BSII"u8.ToArray();
    private static readonly byte[] Sig3nK = "3nK"u8.ToArray();
    private static readonly byte[] SigSiiNunit = "SiiNunit"u8.ToArray();

    private static readonly Regex ZeroProgressRegex = new(
        @"(?:^|[\r\n])\s*(?:experience_points|trucks)\s*:\s*0\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public IntegrityReport CheckProfile(string profileFolderPath, ProfileBackupState? lastKnownGoodState)
    {
        if (string.IsNullOrWhiteSpace(profileFolderPath) || !Directory.Exists(profileFolderPath))
        {
            return new IntegrityReport
            {
                Status = IntegrityStatus.Missing,
                Reason = "Profile folder is missing.",
                AffectedFile = profileFolderPath
            };
        }

        string profileSiiPath = Path.Combine(profileFolderPath, "profile.sii");
        if (!File.Exists(profileSiiPath))
        {
            return new IntegrityReport
            {
                Status = IntegrityStatus.Missing,
                Reason = "profile.sii is missing.",
                AffectedFile = profileSiiPath
            };
        }

        var profileInfo = new FileInfo(profileSiiPath);
        long profileBytes = profileInfo.Length;
        DateTime profileWriteUtc = profileInfo.LastWriteTimeUtc;

        var profileHeaderCheck = ValidateSiiFile(profileSiiPath, profileBytes, out bool profileIsPlaintext);
        if (profileHeaderCheck is not null)
        {
            return new IntegrityReport
            {
                Status = profileHeaderCheck.Value.Status,
                Reason = profileHeaderCheck.Value.Reason,
                AffectedFile = profileSiiPath,
                NewestSaveTimestampUtc = profileWriteUtc,
                ProfileSiiBytes = profileBytes,
                NewestGameSiiBytes = 0
            };
        }

        string saveRoot = Path.Combine(profileFolderPath, "save");
        string[] saveSlotDirs = Directory.Exists(saveRoot)
            ? Directory.GetDirectories(saveRoot)
            : Array.Empty<string>();

        if (saveSlotDirs.Length == 0)
        {
            if (lastKnownGoodState != null && lastKnownGoodState.LatestGameSiiBytes > SizeCollapseThresholdBytes)
            {
                return new IntegrityReport
                {
                    Status = IntegrityStatus.ResetToZero,
                    Reason = $"ProfileResetToZero: All save slots in save/ disappeared (previous save was {lastKnownGoodState.LatestGameSiiBytes:N0} bytes).",
                    AffectedFile = saveRoot,
                    NewestSaveTimestampUtc = profileWriteUtc,
                    ProfileSiiBytes = profileBytes,
                    NewestGameSiiBytes = 0
                };
            }

            return new IntegrityReport
            {
                Status = IntegrityStatus.Healthy,
                Reason = "Profile is healthy.",
                NewestSaveTimestampUtc = profileWriteUtc,
                ProfileSiiBytes = profileBytes,
                NewestGameSiiBytes = 0
            };
        }

        FileInfo? newestGameSii = FindNewestGameSii(saveSlotDirs);
        if (newestGameSii == null)
        {
            return new IntegrityReport
            {
                Status = IntegrityStatus.Corrupted,
                Reason = "Save slot directories exist in save/, but no game.sii file was found.",
                AffectedFile = saveRoot,
                NewestSaveTimestampUtc = profileWriteUtc,
                ProfileSiiBytes = profileBytes,
                NewestGameSiiBytes = 0
            };
        }

        long gameBytes = newestGameSii.Length;
        DateTime newestTimestampUtc = newestGameSii.LastWriteTimeUtc > profileWriteUtc
            ? newestGameSii.LastWriteTimeUtc
            : profileWriteUtc;

        var gameHeaderCheck = ValidateSiiFile(newestGameSii.FullName, gameBytes, out bool gameIsPlaintext);
        if (gameHeaderCheck is not null)
        {
            return new IntegrityReport
            {
                Status = gameHeaderCheck.Value.Status,
                Reason = gameHeaderCheck.Value.Reason,
                AffectedFile = newestGameSii.FullName,
                NewestSaveTimestampUtc = newestTimestampUtc,
                ProfileSiiBytes = profileBytes,
                NewestGameSiiBytes = gameBytes
            };
        }

        // Plaintext zero-progress check
        if (lastKnownGoodState != null && lastKnownGoodState.LatestGameSiiBytes > PlaintextZeroCheckThresholdBytes)
        {
            if (profileIsPlaintext && ContainsZeroProgress(profileSiiPath))
            {
                return new IntegrityReport
                {
                    Status = IntegrityStatus.ResetToZero,
                    Reason = "ProfileResetToZero: profile.sii shows zero progress (experience_points: 0 or trucks: 0) compared to previous backup.",
                    AffectedFile = profileSiiPath,
                    NewestSaveTimestampUtc = newestTimestampUtc,
                    ProfileSiiBytes = profileBytes,
                    NewestGameSiiBytes = gameBytes
                };
            }

            if (gameIsPlaintext && ContainsZeroProgress(newestGameSii.FullName))
            {
                return new IntegrityReport
                {
                    Status = IntegrityStatus.ResetToZero,
                    Reason = "ProfileResetToZero: game.sii shows zero progress (experience_points: 0 or trucks: 0) compared to previous backup.",
                    AffectedFile = newestGameSii.FullName,
                    NewestSaveTimestampUtc = newestTimestampUtc,
                    ProfileSiiBytes = profileBytes,
                    NewestGameSiiBytes = gameBytes
                };
            }
        }

        // Sudden file-size collapse check (works on encrypted & binary saves too)
        if (lastKnownGoodState != null && lastKnownGoodState.LatestGameSiiBytes > SizeCollapseThresholdBytes)
        {
            double minimumAllowedBytes = lastKnownGoodState.LatestGameSiiBytes * MinimumRetainedSizeRatio;
            if (gameBytes < minimumAllowedBytes)
            {
                return new IntegrityReport
                {
                    Status = IntegrityStatus.ResetToZero,
                    Reason = $"ProfileResetToZero: game.sii collapsed from {lastKnownGoodState.LatestGameSiiBytes:N0} bytes to {gameBytes:N0} bytes (>65% drop).",
                    AffectedFile = newestGameSii.FullName,
                    NewestSaveTimestampUtc = newestTimestampUtc,
                    ProfileSiiBytes = profileBytes,
                    NewestGameSiiBytes = gameBytes
                };
            }
        }

        return new IntegrityReport
        {
            Status = IntegrityStatus.Healthy,
            Reason = "Profile and newest save are healthy.",
            NewestSaveTimestampUtc = newestTimestampUtc,
            ProfileSiiBytes = profileBytes,
            NewestGameSiiBytes = gameBytes
        };
    }

    public DateTime? GetNewestSaveTimestampUtc(string profileFolderPath)
    {
        if (string.IsNullOrWhiteSpace(profileFolderPath) || !Directory.Exists(profileFolderPath))
        {
            return null;
        }

        string profileSiiPath = Path.Combine(profileFolderPath, "profile.sii");
        if (!File.Exists(profileSiiPath))
        {
            return null;
        }

        DateTime newest = File.GetLastWriteTimeUtc(profileSiiPath);
        string saveRoot = Path.Combine(profileFolderPath, "save");
        if (Directory.Exists(saveRoot))
        {
            foreach (string slotDir in Directory.EnumerateDirectories(saveRoot))
            {
                string gameSiiPath = Path.Combine(slotDir, "game.sii");
                if (File.Exists(gameSiiPath))
                {
                    DateTime gameWrite = File.GetLastWriteTimeUtc(gameSiiPath);
                    if (gameWrite > newest)
                    {
                        newest = gameWrite;
                    }
                }
            }
        }

        return newest;
    }

    private static FileInfo? FindNewestGameSii(string[] saveSlotDirs)
    {
        FileInfo? newest = null;
        foreach (string slotDir in saveSlotDirs)
        {
            string gameSiiPath = Path.Combine(slotDir, "game.sii");
            if (!File.Exists(gameSiiPath))
            {
                continue;
            }

            var info = new FileInfo(gameSiiPath);
            if (newest == null || info.LastWriteTimeUtc > newest.LastWriteTimeUtc)
            {
                newest = info;
            }
        }

        return newest;
    }

    private static (IntegrityStatus Status, string Reason)? ValidateSiiFile(
        string filePath,
        long fileLength,
        out bool isPlaintextSii)
    {
        isPlaintextSii = false;

        if (fileLength < MinimumValidBytes)
        {
            return (
                IntegrityStatus.Corrupted,
                $"File '{Path.GetFileName(filePath)}' is truncated or empty ({fileLength} bytes; minimum {MinimumValidBytes} bytes required).");
        }

        byte[] header = ReadHeaderBytesWithRetry(filePath, MinimumValidBytes);
        if (header.Length < MinimumValidBytes)
        {
            return (
                IntegrityStatus.Corrupted,
                $"File '{Path.GetFileName(filePath)}' could not be read completely ({header.Length} bytes).");
        }

        if (AreAllZeroBytes(header))
        {
            return (
                IntegrityStatus.Corrupted,
                $"NullByteCorruption: '{Path.GetFileName(filePath)}' begins with 64 zero bytes (0x00), indicating power-loss file corruption.");
        }

        ReadOnlySpan<byte> span = header;
        if (span.StartsWith(SigSiiNunit))
        {
            isPlaintextSii = true;
            return null;
        }

        if (span.StartsWith(SigScsC) || span.StartsWith(SigBsii) || span.StartsWith(Sig3nK))
        {
            return null;
        }

        return (
            IntegrityStatus.Corrupted,
            $"InvalidHeader: '{Path.GetFileName(filePath)}' does not begin with a valid SII signature (ScsC, BSII, 3nK, SiiNunit).");
    }

    private static bool AreAllZeroBytes(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            if (b != 0x00)
            {
                return false;
            }
        }

        return true;
    }

    private static byte[] ReadHeaderBytesWithRetry(string filePath, int count)
    {
        const int maxAttempts = 4;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var fs = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                byte[] buffer = new byte[count];
                int totalRead = 0;
                while (totalRead < count)
                {
                    int read = fs.Read(buffer, totalRead, count - totalRead);
                    if (read == 0)
                    {
                        break;
                    }

                    totalRead += read;
                }

                if (totalRead == count)
                {
                    return buffer;
                }

                return buffer[..totalRead];
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(150);
            }
        }

        return Array.Empty<byte>();
    }

    private static bool ContainsZeroProgress(string filePath)
    {
        try
        {
            using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string content = reader.ReadToEnd();
            return ZeroProgressRegex.IsMatch(content);
        }
        catch
        {
            return false;
        }
    }
}
