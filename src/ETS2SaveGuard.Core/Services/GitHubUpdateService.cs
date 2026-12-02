using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ETS2SaveGuard.Core.Services;

public sealed class GitHubReleaseAsset
{
    public string Name { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
}

public sealed class GitHubUpdateCheckResult
{
    public bool Succeeded { get; init; }
    public bool IsUpdateAvailable { get; init; }
    public Version CurrentVersion { get; init; } = new(1, 0, 0);
    public Version? LatestVersion { get; init; }
    public string TagName { get; init; } = string.Empty;
    public string ReleaseTitle { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string HtmlUrl { get; init; } = string.Empty;
    public GitHubReleaseAsset? BinaryAsset { get; init; }
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Checks GitHub Releases for newer versions and applies standalone executable updates.
/// </summary>
public sealed class GitHubUpdateService : IDisposable
{
    public const string DefaultRepository = "theGodspeed1999/ETS2SaveGuard";

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public GitHubUpdateService(HttpClient? httpClient = null)
    {
        if (httpClient != null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            _ownsHttpClient = true;
        }
    }

    public async Task<GitHubUpdateCheckResult> CheckForUpdatesAsync(
        Version currentVersion,
        string? repository = null,
        CancellationToken cancellationToken = default)
    {
        string repo = string.IsNullOrWhiteSpace(repository)
            ? DefaultRepository
            : repository.Trim();

        if (!IsValidRepositorySlug(repo))
        {
            return new GitHubUpdateCheckResult
            {
                Succeeded = false,
                CurrentVersion = currentVersion,
                Message = $"Invalid GitHub repository format '{repo}'. Expected 'owner/repository'."
            };
        }

        string apiUrl = $"https://api.github.com/repos/{repo}/releases/latest";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ETS2SaveGuard", currentVersion.ToString(3)));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new GitHubUpdateCheckResult
                {
                    Succeeded = true,
                    IsUpdateAvailable = false,
                    CurrentVersion = currentVersion,
                    LatestVersion = currentVersion,
                    HtmlUrl = $"https://github.com/{repo}/releases",
                    Message = $"No published releases found on GitHub yet. You are on v{FormatVersion(currentVersion)}."
                };
            }

            if (!response.IsSuccessStatusCode)
            {
                return new GitHubUpdateCheckResult
                {
                    Succeeded = false,
                    CurrentVersion = currentVersion,
                    Message = $"GitHub API returned {(int)response.StatusCode} ({response.ReasonPhrase})."
                };
            }

            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseLatestReleaseJson(json, currentVersion, repo);
        }
        catch (OperationCanceledException)
        {
            return new GitHubUpdateCheckResult
            {
                Succeeded = false,
                CurrentVersion = currentVersion,
                Message = "Update check was cancelled or timed out."
            };
        }
        catch (Exception ex)
        {
            return new GitHubUpdateCheckResult
            {
                Succeeded = false,
                CurrentVersion = currentVersion,
                Message = $"Could not reach GitHub: {ex.Message}"
            };
        }
    }

    public static GitHubUpdateCheckResult ParseLatestReleaseJson(
        string json,
        Version currentVersion,
        string repository = DefaultRepository)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out JsonElement tagEl)
            ? tagEl.GetString() ?? string.Empty
            : string.Empty;

        string releaseName = root.TryGetProperty("name", out JsonElement nameEl)
            ? nameEl.GetString() ?? tagName
            : tagName;

        string body = root.TryGetProperty("body", out JsonElement bodyEl)
            ? bodyEl.GetString() ?? string.Empty
            : string.Empty;

        string htmlUrl = root.TryGetProperty("html_url", out JsonElement urlEl)
            ? urlEl.GetString() ?? $"https://github.com/{repository}/releases"
            : $"https://github.com/{repository}/releases";

        Version? parsedLatest = ParseVersionTag(tagName);
        if (parsedLatest == null)
        {
            return new GitHubUpdateCheckResult
            {
                Succeeded = false,
                CurrentVersion = currentVersion,
                TagName = tagName,
                HtmlUrl = htmlUrl,
                Message = $"Could not parse release version tag '{tagName}'."
            };
        }

        GitHubReleaseAsset? exeAsset = null;
        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string assetName = asset.TryGetProperty("name", out JsonElement an)
                    ? an.GetString() ?? string.Empty
                    : string.Empty;

                string downloadUrl = asset.TryGetProperty("browser_download_url", out JsonElement du)
                    ? du.GetString() ?? string.Empty
                    : string.Empty;

                long size = asset.TryGetProperty("size", out JsonElement sz) && sz.TryGetInt64(out long s)
                    ? s
                    : 0;

                if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(downloadUrl))
                {
                    var candidate = new GitHubReleaseAsset
                    {
                        Name = assetName,
                        DownloadUrl = downloadUrl,
                        SizeBytes = size
                    };

                    if (assetName.Equals("ETS2SaveGuard.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeAsset = candidate;
                        break;
                    }

                    exeAsset ??= candidate;
                }
            }
        }

        Version normalizedCurrent = NormalizeVersion(currentVersion);
        Version normalizedLatest = NormalizeVersion(parsedLatest);
        bool updateAvailable = normalizedLatest > normalizedCurrent;

        string message = updateAvailable
            ? $"Update available: v{FormatVersion(normalizedLatest)} (current: v{FormatVersion(normalizedCurrent)})."
            : $"You are running the latest version (v{FormatVersion(normalizedCurrent)}).";

        return new GitHubUpdateCheckResult
        {
            Succeeded = true,
            IsUpdateAvailable = updateAvailable,
            CurrentVersion = normalizedCurrent,
            LatestVersion = normalizedLatest,
            TagName = tagName,
            ReleaseTitle = releaseName,
            ReleaseNotes = body,
            HtmlUrl = htmlUrl,
            BinaryAsset = exeAsset,
            Message = message
        };
    }

    public static Version? ParseVersionTag(string? tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return null;
        }

        string cleaned = tagName.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        int suffixIndex = cleaned.IndexOfAny(new[] { '-', '+' });
        if (suffixIndex >= 0)
        {
            cleaned = cleaned[..suffixIndex];
        }

        if (!Version.TryParse(cleaned, out Version? version))
        {
            return null;
        }

        return NormalizeVersion(version);
    }

    public async Task<string> DownloadUpdateAssetAsync(
        GitHubReleaseAsset asset,
        IProgress<int>? progressPercent = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(asset.DownloadUrl))
        {
            throw new ArgumentException("Asset download URL is empty.", nameof(asset));
        }

        string updateDir = Path.Combine(Path.GetTempPath(), "ETS2SaveGuard_Update");
        Directory.CreateDirectory(updateDir);

        string tempFile = Path.Combine(updateDir, "ETS2SaveGuard.exe.download");
        if (File.Exists(tempFile))
        {
            File.Delete(tempFile);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ETS2SaveGuard", "1.0.0"));

        using HttpResponseMessage response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        long totalBytes = response.Content.Headers.ContentLength ?? asset.SizeBytes;
        await using (Stream contentStream = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int lastReported = -1;

            while (true)
            {
                int read = await contentStream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                totalRead += read;

                if (totalBytes > 0 && progressPercent != null)
                {
                    int pct = (int)Math.Clamp(totalRead * 100L / totalBytes, 0, 100);
                    if (pct != lastReported)
                    {
                        lastReported = pct;
                        progressPercent.Report(pct);
                    }
                }
            }

            await fileStream.FlushAsync(cancellationToken);
        }

        ValidateWindowsPeHeader(tempFile);
        return tempFile;
    }

    public static void LaunchSelfReplaceScript(string downloadedExePath, string targetExePath, int currentProcessId)
    {
        if (!File.Exists(downloadedExePath))
        {
            throw new FileNotFoundException("Downloaded update file not found.", downloadedExePath);
        }

        string updateDir = Path.GetDirectoryName(downloadedExePath)
            ?? Path.Combine(Path.GetTempPath(), "ETS2SaveGuard_Update");
        string scriptPath = Path.Combine(updateDir, "apply_update.cmd");

        string scriptContent =
            $"""
            @echo off
            setlocal
            set "PID={currentProcessId}"
            set "SRC={downloadedExePath}"
            set "DST={targetExePath}"

            :waitloop
            tasklist /FI "PID eq %PID%" 2>NUL | find /I "%PID%" >NUL
            if not errorlevel 1 (
                timeout /t 1 /nobreak >NUL
                goto waitloop
            )

            move /Y "%SRC%" "%DST%" >NUL 2>&1
            if errorlevel 1 (
                copy /Y "%SRC%" "%DST%" >NUL 2>&1
                del /F /Q "%SRC%" >NUL 2>&1
            )

            start "" "%DST%"
            del /F /Q "%~f0" >NUL 2>&1
            """;

        File.WriteAllText(scriptPath, scriptContent);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }

    private static void ValidateWindowsPeHeader(string exePath)
    {
        byte[] header = new byte[2];
        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Read(header, 0, 2) < 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
        {
            throw new InvalidDataException("Downloaded file is not a valid Windows executable.");
        }
    }

    private static bool IsValidRepositorySlug(string repo)
    {
        string[] parts = repo.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && !parts[0].Contains(' ')
            && !parts[1].Contains(' ');
    }

    private static Version NormalizeVersion(Version v)
    {
        int major = Math.Max(0, v.Major);
        int minor = Math.Max(0, v.Minor);
        int build = Math.Max(0, v.Build);
        return new Version(major, minor, build);
    }

    private static string FormatVersion(Version v)
    {
        Version n = NormalizeVersion(v);
        return $"{n.Major}.{n.Minor}.{n.Build}";
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
