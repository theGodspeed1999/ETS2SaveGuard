using System.Text;
using ETS2SaveGuard.Core.Models;
using ETS2SaveGuard.Core.Services;

namespace ETS2SaveGuard.Tests;

public sealed class SaveIntegrityCheckerTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SaveIntegrityChecker _checker = new();

    public SaveIntegrityCheckerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ETS2SaveGuardTests_Integrity_" + Guid.NewGuid().ToString("N"));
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
    [InlineData("ScsC")]
    [InlineData("BSII")]
    [InlineData("3nK")]
    [InlineData("SiiNunit")]
    public void CheckProfile_ValidSignatures_ReturnsHealthy(string signature)
    {
        string profileDir = CreateProfileDir("valid_" + signature);
        WriteSignatureFile(Path.Combine(profileDir, "profile.sii"), signature, 256);
        WriteSignatureFile(Path.Combine(profileDir, "save", "autosave", "game.sii"), signature, 256);

        IntegrityReport report = _checker.CheckProfile(profileDir, lastKnownGoodState: null);

        Assert.Equal(IntegrityStatus.Healthy, report.Status);
        Assert.True(report.IsHealthy);
        Assert.Equal(256, report.ProfileSiiBytes);
        Assert.Equal(256, report.NewestGameSiiBytes);
    }

    [Fact]
    public void CheckProfile_ZeroByteProfileSii_ReturnsCorrupted()
    {
        string profileDir = CreateProfileDir("zero_profile");
        File.WriteAllBytes(Path.Combine(profileDir, "profile.sii"), Array.Empty<byte>());
        WriteSignatureFile(Path.Combine(profileDir, "save", "autosave", "game.sii"), "ScsC", 256);

        IntegrityReport report = _checker.CheckProfile(profileDir, lastKnownGoodState: null);

        Assert.Equal(IntegrityStatus.Corrupted, report.Status);
        Assert.EndsWith("profile.sii", report.AffectedFile);
    }

    [Fact]
    public void CheckProfile_ZeroByteGameSii_ReturnsCorrupted()
    {
        string profileDir = CreateProfileDir("zero_game");
        WriteSignatureFile(Path.Combine(profileDir, "profile.sii"), "ScsC", 256);
        string gamePath = Path.Combine(profileDir, "save", "autosave", "game.sii");
        Directory.CreateDirectory(Path.GetDirectoryName(gamePath)!);
        File.WriteAllBytes(gamePath, Array.Empty<byte>());

        IntegrityReport report = _checker.CheckProfile(profileDir, lastKnownGoodState: null);

        Assert.Equal(IntegrityStatus.Corrupted, report.Status);
        Assert.Equal(gamePath, report.AffectedFile);
    }

    [Fact]
    public void CheckProfile_NullByteHeader_ReturnsCorrupted()
    {
        string profileDir = CreateProfileDir("null_bytes");
        WriteSignatureFile(Path.Combine(profileDir, "profile.sii"), "ScsC", 256);
        string gamePath = Path.Combine(profileDir, "save", "autosave", "game.sii");
        Directory.CreateDirectory(Path.GetDirectoryName(gamePath)!);
        File.WriteAllBytes(gamePath, new byte[128]); // All 0x00

        IntegrityReport report = _checker.CheckProfile(profileDir, lastKnownGoodState: null);

        Assert.Equal(IntegrityStatus.Corrupted, report.Status);
        Assert.Contains("NullByteCorruption", report.Reason);
    }

    [Fact]
    public void CheckProfile_InvalidMagicHeader_ReturnsCorrupted()
    {
        string profileDir = CreateProfileDir("garbage_header");
        byte[] garbage = new byte[128];
        new Random(42).NextBytes(garbage);
        garbage[0] = 0x7F;
        File.WriteAllBytes(Path.Combine(profileDir, "profile.sii"), garbage);
        WriteSignatureFile(Path.Combine(profileDir, "save", "autosave", "game.sii"), "ScsC", 256);

        IntegrityReport report = _checker.CheckProfile(profileDir, lastKnownGoodState: null);

        Assert.Equal(IntegrityStatus.Corrupted, report.Status);
        Assert.Contains("InvalidHeader", report.Reason);
    }

    [Fact]
    public void CheckProfile_SuddenSizeCollapseGreaterThan65Percent_ReturnsResetToZero()
    {
        string profileDir = CreateProfileDir("size_collapse");
        WriteSignatureFile(Path.Combine(profileDir, "profile.sii"), "ScsC", 512);
        WriteSignatureFile(Path.Combine(profileDir, "save", "autosave", "game.sii"), "ScsC", 10_000);

        var lastGood = new ProfileBackupState
        {
            ProfileHexId = "547275636B6572",
            LatestProfileSiiBytes = 512,
            LatestGameSiiBytes = 100_000 // Current 10,000 is 10% (<35%)
        };

        IntegrityReport report = _checker.CheckProfile(profileDir, lastGood);

        Assert.Equal(IntegrityStatus.ResetToZero, report.Status);
        Assert.Contains("ProfileResetToZero", report.Reason);
    }

    [Fact]
    public void CheckProfile_PlaintextZeroProgressWithPreviousLargeSave_ReturnsResetToZero()
    {
        string profileDir = CreateProfileDir("plaintext_reset");
        WriteSignatureFile(Path.Combine(profileDir, "profile.sii"), "SiiNunit", 256);
        string gamePath = Path.Combine(profileDir, "save", "autosave", "game.sii");
        Directory.CreateDirectory(Path.GetDirectoryName(gamePath)!);
        File.WriteAllText(
            gamePath,
            "SiiNunit\n{\n economy : _nameless.1 {\n  experience_points: 0\n  trucks: 0\n }\n}\n" + new string(' ', 6000),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var lastGood = new ProfileBackupState
        {
            ProfileHexId = "547275636B6572",
            LatestProfileSiiBytes = 256,
            LatestGameSiiBytes = 15_000
        };

        IntegrityReport report = _checker.CheckProfile(profileDir, lastGood);

        Assert.Equal(IntegrityStatus.ResetToZero, report.Status);
        Assert.Contains("ProfileResetToZero", report.Reason);
    }

    [Fact]
    public void CheckProfile_MissingProfileSii_ReturnsMissing()
    {
        string profileDir = CreateProfileDir("missing_profile");

        IntegrityReport report = _checker.CheckProfile(profileDir, lastKnownGoodState: null);

        Assert.Equal(IntegrityStatus.Missing, report.Status);
    }

    private string CreateProfileDir(string name)
    {
        string dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(Path.Combine(dir, "save", "autosave"));
        return dir;
    }

    private static void WriteSignatureFile(string path, string signature, int totalBytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] data = new byte[totalBytes];
        byte[] sigBytes = Encoding.ASCII.GetBytes(signature);
        Array.Copy(sigBytes, data, sigBytes.Length);
        for (int i = sigBytes.Length; i < totalBytes; i++)
        {
            data[i] = (byte)'A';
        }

        File.WriteAllBytes(path, data);
    }
}
