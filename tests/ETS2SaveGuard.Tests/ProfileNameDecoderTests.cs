using ETS2SaveGuard.Core.Services;

namespace ETS2SaveGuard.Tests;

public sealed class ProfileNameDecoderTests
{
    [Fact]
    public void DecodeProfileName_StandardAsciiHex_ReturnsDecodedName()
    {
        string decoded = ProfileNameDecoder.DecodeProfileName("547275636B6572");
        Assert.Equal("Trucker", decoded);
    }

    [Fact]
    public void DecodeProfileName_SpacesAndSymbolsUtf8Hex_ReturnsDecodedName()
    {
        string decoded = ProfileNameDecoder.DecodeProfileName("4D7920547275636B2031");
        Assert.Equal("My Truck 1", decoded);
    }

    [Fact]
    public void DecodeProfileName_MultiByteUtf8LowercaseHex_ReturnsDecodedName()
    {
        // "Truck #1 €"
        string hex = Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes("Truck #1 €")).ToLowerInvariant();
        string decoded = ProfileNameDecoder.DecodeProfileName(hex);
        Assert.Equal("Truck #1 €", decoded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("547275636B657")] // Odd length
    [InlineData("ZZZZZZ")]        // Invalid hex
    [InlineData("5472-7563")]     // Hyphen / non-hex
    [InlineData("00010203")]      // Control characters
    [InlineData("FFFF")]          // Invalid UTF-8 bytes
    public void DecodeProfileName_InvalidOrOddLength_FallsBackToRawFolderName(string rawFolderName)
    {
        string decoded = ProfileNameDecoder.DecodeProfileName(rawFolderName);
        Assert.Equal(rawFolderName, decoded);
    }
}
