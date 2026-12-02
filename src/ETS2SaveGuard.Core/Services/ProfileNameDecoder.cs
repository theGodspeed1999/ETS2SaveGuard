using System.Text;

namespace ETS2SaveGuard.Core.Services;

/// <summary>
/// Decodes ETS2 hex-encoded profile folder names into human-readable profile names.
/// </summary>
public static class ProfileNameDecoder
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string DecodeProfileName(string folderName)
    {
        if (string.IsNullOrEmpty(folderName) || folderName.Length % 2 != 0)
        {
            return folderName;
        }

        for (int i = 0; i < folderName.Length; i++)
        {
            if (!IsAsciiHexDigit(folderName[i]))
            {
                return folderName;
            }
        }

        try
        {
            byte[] bytes = Convert.FromHexString(folderName);
            string decoded = StrictUtf8.GetString(bytes);

            if (string.IsNullOrEmpty(decoded))
            {
                return folderName;
            }

            foreach (char c in decoded)
            {
                if (char.IsControl(c))
                {
                    return folderName;
                }
            }

            return decoded;
        }
        catch
        {
            return folderName;
        }
    }

    private static bool IsAsciiHexDigit(char c)
    {
        return (c >= '0' && c <= '9')
            || (c >= 'a' && c <= 'f')
            || (c >= 'A' && c <= 'F');
    }
}
