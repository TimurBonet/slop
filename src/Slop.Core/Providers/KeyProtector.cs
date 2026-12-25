using System.Security.Cryptography;
using System.Text;

namespace Slop.Core.Providers;

/// <summary>Encrypts keys so that only the same Windows user on the same computer can read them.</summary>
internal static class KeyProtector
{
    public static string Protect(string key) =>
        key.Length == 0
            ? ""
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));

    /// <returns>An empty string when the settings came from another computer or user.</returns>
    public static string Unprotect(string protectedKey)
    {
        if (protectedKey.Length == 0)
        {
            return "";
        }

        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(protectedKey), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return "";
        }
    }
}
