using System.Diagnostics;
using System.Net.Http.Headers;
using Microsoft.Win32;

namespace ETS2SaveGuard.Core.Services;

public sealed class DependencyItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool IsInstalled { get; init; }
    public bool IsRequired { get; init; }
    public bool CanAutoInstall { get; init; }
    public string StatusDetails { get; init; } = string.Empty;
    public string? DownloadUrl { get; init; }
}

public sealed class DependencyReport
{
    public required IReadOnlyList<DependencyItem> Items { get; init; }
    public bool HasMissingAutoInstallable => Items.Any(i => !i.IsInstalled && i.CanAutoInstall);
    public bool HasAnyMissing => Items.Any(i => !i.IsInstalled && i.IsRequired);
}

/// <summary>
/// Checks local Windows runtime and game prerequisites and supports one-click installation.
/// </summary>
public sealed class DependencyCheckService
{
    public const string DotNet8DesktopRuntimeDownloadUrl =
        "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe";

    public DependencyReport CheckAll(string? customEts2RootPath = null, string? customGameExePath = null)
    {
        var items = new List<DependencyItem>
        {
            CheckDotNet8DesktopRuntime(),
            CheckEts2SaveFolder(customEts2RootPath),
            CheckSteamOrGameExecutable(customGameExePath)
        };

        return new DependencyReport { Items = items };
    }

    public static DependencyItem CheckDotNet8DesktopRuntime(string? customSharedRoot = null)
    {
        string? detectedVersion = FindInstalledDotNet8DesktopVersion(customSharedRoot);
        bool installed = !string.IsNullOrEmpty(detectedVersion);

        return new DependencyItem
        {
            Id = "dotnet8-desktop",
            Name = ".NET 8 Desktop Runtime (x64)",
            Description = "Required for lightweight framework-dependent builds and Windows Desktop components.",
            IsInstalled = installed,
            IsRequired = true,
            CanAutoInstall = true,
            StatusDetails = installed
                ? $"Installed (v{detectedVersion})"
                : "Not installed on this PC",
            DownloadUrl = DotNet8DesktopRuntimeDownloadUrl
        };
    }

    public static DependencyItem CheckEts2SaveFolder(string? customEts2RootPath)
    {
        string rootPath = ProfileDiscoveryService.ResolveEts2RootPath(customEts2RootPath);
        bool rootExists = Directory.Exists(rootPath);
        bool hasProfiles = rootExists &&
            (Directory.Exists(Path.Combine(rootPath, "profiles")) ||
             Directory.Exists(Path.Combine(rootPath, "steam_profiles")));

        string details = hasProfiles
            ? $"Found at {rootPath}"
            : (rootExists
                ? $"Folder exists ({rootPath}), waiting for first ETS2 profile"
                : $"Not found ({rootPath})");

        return new DependencyItem
        {
            Id = "ets2-saves",
            Name = "ETS2 Save Folder",
            Description = "Euro Truck Simulator 2 profile directory (Documents\\Euro Truck Simulator 2).",
            IsInstalled = rootExists,
            IsRequired = true,
            CanAutoInstall = false,
            StatusDetails = details
        };
    }

    public static DependencyItem CheckSteamOrGameExecutable(string? customGameExePath)
    {
        if (!string.IsNullOrWhiteSpace(customGameExePath))
        {
            bool exeExists = File.Exists(customGameExePath.Trim());
            return new DependencyItem
            {
                Id = "ets2-game",
                Name = "ETS2 / Steam Launcher",
                Description = "Used by 'Quick Scan & Launch ETS2'.",
                IsInstalled = exeExists,
                IsRequired = false,
                CanAutoInstall = false,
                StatusDetails = exeExists
                    ? $"Custom exe found ({customGameExePath.Trim()})"
                    : $"Configured exe missing ({customGameExePath.Trim()})"
            };
        }

        string? steamExe = FindSteamExecutablePath();
        bool steamFound = !string.IsNullOrEmpty(steamExe);
        return new DependencyItem
        {
            Id = "ets2-game",
            Name = "ETS2 / Steam Launcher",
            Description = "Used by 'Quick Scan & Launch ETS2'.",
            IsInstalled = steamFound,
            IsRequired = false,
            CanAutoInstall = false,
            StatusDetails = steamFound
                ? $"Steam detected ({steamExe})"
                : "Steam path not detected (or set custom eurotrucks2.exe in Settings)"
        };
    }

    public async Task<bool> DownloadAndInstallDotNet8RuntimeAsync(
        IProgress<int>? progressPercent = null,
        Action<string>? statusCallback = null,
        CancellationToken cancellationToken = default)
    {
        string setupDir = Path.Combine(Path.GetTempPath(), "ETS2SaveGuard_Setup");
        Directory.CreateDirectory(setupDir);

        string installerPath = Path.Combine(setupDir, "windowsdesktop-runtime-8-win-x64.exe");
        if (File.Exists(installerPath))
        {
            File.Delete(installerPath);
        }

        statusCallback?.Invoke("Downloading .NET 8 Desktop Runtime (x64) from Microsoft...");
        using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, DotNet8DesktopRuntimeDownloadUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ETS2SaveGuard", "1.0.0"));

            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            long totalBytes = response.Content.Headers.ContentLength ?? -1;
            await using Stream networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var fileStream = new FileStream(installerPath, FileMode.Create, FileAccess.Write, FileShare.None);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int lastPercent = -1;

            while (true)
            {
                int read = await networkStream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                totalRead += read;

                if (totalBytes > 0 && progressPercent != null)
                {
                    int pct = (int)Math.Clamp(totalRead * 100L / totalBytes, 0, 100);
                    if (pct != lastPercent)
                    {
                        lastPercent = pct;
                        progressPercent.Report(pct);
                    }
                }
            }

            await fileStream.FlushAsync(cancellationToken);
        }

        ValidateWindowsPeHeader(installerPath);

        statusCallback?.Invoke("Running installer (accept Windows UAC prompt if asked)...");
        using Process? process = Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/install /passive /norestart",
            UseShellExecute = true
        });

        if (process == null)
        {
            throw new InvalidOperationException("Failed to start .NET 8 Desktop Runtime installer.");
        }

        await process.WaitForExitAsync(cancellationToken);
        return CheckDotNet8DesktopRuntime().IsInstalled;
    }

    private static string? FindInstalledDotNet8DesktopVersion(string? customSharedRoot)
    {
        var candidateRoots = new List<string>();
        if (!string.IsNullOrWhiteSpace(customSharedRoot))
        {
            candidateRoots.Add(customSharedRoot);
        }
        else
        {
            string? dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrWhiteSpace(dotnetRoot))
            {
                candidateRoots.Add(Path.Combine(dotnetRoot, "shared", "Microsoft.WindowsDesktop.App"));
            }

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                candidateRoots.Add(Path.Combine(programFiles, "dotnet", "shared", "Microsoft.WindowsDesktop.App"));
            }
        }

        foreach (string sharedDir in candidateRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(sharedDir))
            {
                continue;
            }

            string? best = Directory.EnumerateDirectories(sharedDir, "8.*")
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            if (!string.IsNullOrEmpty(best))
            {
                return best;
            }
        }

        return null;
    }

    private static string? FindSteamExecutablePath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            string? steamPath = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                string exe = Path.Combine(steamPath.Replace('/', Path.DirectorySeparatorChar), "steam.exe");
                if (File.Exists(exe))
                {
                    return exe;
                }
            }
        }
        catch
        {
            // Ignore registry access issues.
        }

        return null;
    }

    private static void ValidateWindowsPeHeader(string exePath)
    {
        byte[] header = new byte[2];
        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Read(header, 0, 2) < 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
        {
            throw new InvalidDataException("Downloaded installer is not a valid Windows executable.");
        }
    }
}
