using ETS2SaveGuard.Core.Services;

namespace ETS2SaveGuard.Tests;

public sealed class GitHubUpdateAndDependencyTests : IDisposable
{
    private readonly string _tempRoot;

    public GitHubUpdateAndDependencyTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ETS2SaveGuardTests_DepUpd_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData("v1.2.3", 1, 2, 3)]
    [InlineData("V2.0", 2, 0, 0)]
    [InlineData("1.4.5-beta1", 1, 4, 5)]
    public void ParseVersionTag_ValidTags_ReturnsExpectedVersion(string tag, int major, int minor, int build)
    {
        Version? parsed = GitHubUpdateService.ParseVersionTag(tag);
        Assert.NotNull(parsed);
        Assert.Equal(new Version(major, minor, build), parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v-invalid")]
    public void ParseVersionTag_InvalidTags_ReturnsNull(string tag)
    {
        Assert.Null(GitHubUpdateService.ParseVersionTag(tag));
    }

    [Fact]
    public void ParseLatestReleaseJson_NewerReleaseWithExeAsset_ReportsUpdateAvailable()
    {
        const string json = """
        {
          "tag_name": "v1.2.0",
          "name": "Version 1.2.0",
          "body": "Bug fixes and improvements.",
          "html_url": "https://github.com/theGodspeed1999/ETS2SaveGuard/releases/tag/v1.2.0",
          "assets": [
            {
              "name": "ETS2SaveGuard.exe",
              "browser_download_url": "https://github.com/theGodspeed1999/ETS2SaveGuard/releases/download/v1.2.0/ETS2SaveGuard.exe",
              "size": 123456
            }
          ]
        }
        """;

        GitHubUpdateCheckResult result = GitHubUpdateService.ParseLatestReleaseJson(json, new Version(1, 0, 0));

        Assert.True(result.Succeeded);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal(new Version(1, 2, 0), result.LatestVersion);
        Assert.NotNull(result.BinaryAsset);
        Assert.Equal("ETS2SaveGuard.exe", result.BinaryAsset!.Name);
    }

    [Fact]
    public void ParseLatestReleaseJson_SameVersion_ReportsUpToDate()
    {
        const string json = """
        {
          "tag_name": "v1.0.0",
          "name": "Initial Release",
          "html_url": "https://github.com/theGodspeed1999/ETS2SaveGuard/releases/tag/v1.0.0",
          "assets": []
        }
        """;

        GitHubUpdateCheckResult result = GitHubUpdateService.ParseLatestReleaseJson(json, new Version(1, 0, 0));

        Assert.True(result.Succeeded);
        Assert.False(result.IsUpdateAvailable);
    }

    [Fact]
    public void CheckDotNet8DesktopRuntime_DetectsInstalledAndMissingSharedDirectories()
    {
        string sharedRoot = Path.Combine(_tempRoot, "shared", "Microsoft.WindowsDesktop.App");
        Directory.CreateDirectory(sharedRoot);

        DependencyItem missing = DependencyCheckService.CheckDotNet8DesktopRuntime(sharedRoot);
        Assert.False(missing.IsInstalled);
        Assert.True(missing.CanAutoInstall);

        Directory.CreateDirectory(Path.Combine(sharedRoot, "8.0.19"));
        DependencyItem installed = DependencyCheckService.CheckDotNet8DesktopRuntime(sharedRoot);
        Assert.True(installed.IsInstalled);
        Assert.Contains("8.0.19", installed.StatusDetails);
    }
}
