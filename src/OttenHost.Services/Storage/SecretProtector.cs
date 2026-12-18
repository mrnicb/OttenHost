using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OttenHost.Services.Storage;

/// <summary>
/// Encrypts and decrypts local secrets on Windows using DPAPI (CurrentUser scope).
/// Values use the <c>dpapi1:</c> prefix followed by Base64 ciphertext.
/// </summary>
public static partial class SecretProtector
{
    public const string Prefix = "dpapi1:";

    private static readonly HashSet<string> ExactSecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "passwd",
        "pwd",
        "token",
        "secret",
        "apikey",
        "api_key",
        "credential",
        "credentials",
        "webhookurl",
        "webhook_url",
        "accesskey",
        "privatekey",
        "authkey"
    };

    private static readonly string[] SecretSuffixes =
    [
        "password",
        "passwd",
        "pwd",
        "token",
        "secret",
        "apikey",
        "api_key",
        "credential",
        "credentials",
        "webhookurl",
        "webhook_url",
        "accesskey",
        "privatekey",
        "authkey"
    ];

    public static bool IsSecretPropertyKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        var trimmed = key.Trim();
        if (ExactSecretKeys.Contains(trimmed))
            return true;

        var normalized = NonAlphaNumRegex().Replace(trimmed, "_").Trim('_');
        if (ExactSecretKeys.Contains(normalized))
            return true;

        var segments = normalized.Split('_', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (ExactSecretKeys.Contains(segment))
                return true;
        }

        // Check CamelCase/PascalCase trailing word (e.g., DbPassword, ClientSecret, SteamApiKey)
        var lower = normalized.ToLowerInvariant();
        foreach (var suffix in SecretSuffixes)
        {
            if (lower.EndsWith(suffix, StringComparison.Ordinal) && lower.Length > suffix.Length)
            {
                var boundaryChar = normalized[lower.Length - suffix.Length];
                var prevChar = normalized[lower.Length - suffix.Length - 1];
                if (prevChar == '_' || (char.IsUpper(boundaryChar) && !char.IsUpper(prevChar)))
                    return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"[^A-Za-z0-9_]+")]
    private static partial Regex NonAlphaNumRegex();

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
