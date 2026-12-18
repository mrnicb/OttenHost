using System.Security.Cryptography;
using System.Text;

namespace OttenHost.Services.Storage;

/// <summary>
/// Encrypts and decrypts local secrets on Windows using DPAPI (CurrentUser scope).
/// Values use the <c>dpapi1:</c> prefix followed by Base64 ciphertext.
/// </summary>
public static class SecretProtector
{
    public const string Prefix = "dpapi1:";

    public static bool IsProtected(string? value)
        => !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return string.Empty;

        if (IsProtected(plainText))
            return plainText;

        if (!OperatingSystem.IsWindows())
            return plainText;

        var rawBytes = Encoding.UTF8.GetBytes(plainText);
        var encrypted = ProtectedData.Protect(rawBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(encrypted);
    }

    public static bool TryUnprotect(string? storedValue, out string plainText)
    {
        if (string.IsNullOrEmpty(storedValue))
        {
            plainText = string.Empty;
            return true;
        }

        if (!IsProtected(storedValue))
        {
            plainText = storedValue;
            return true;
        }

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                plainText = string.Empty;
                return false;
            }

            var base64 = storedValue[Prefix.Length..];
            var encrypted = Convert.FromBase64String(base64);
            var decrypted = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
            plainText = Encoding.UTF8.GetString(decrypted);
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException)
        {
            plainText = string.Empty;
            return false;
        }
    }
}
