using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OttenHost.Services.Java;

public sealed record MinecraftWhitelistEntry(
    [property: JsonPropertyName("uuid")] string Uuid,
    [property: JsonPropertyName("name")] string Name);

public sealed record MinecraftOpEntry(
    [property: JsonPropertyName("uuid")] string Uuid,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("level")] int Level = 4,
    [property: JsonPropertyName("bypassesPlayerLimit")] bool BypassesPlayerLimit = false);

public sealed record MinecraftBannedPlayerEntry(
    [property: JsonPropertyName("uuid")] string Uuid,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("created")] string Created,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("expires")] string Expires,
    [property: JsonPropertyName("reason")] string Reason);

/// <summary>
/// Manages Minecraft access control JSON files (whitelist.json, ops.json, banned-players.json)
/// with atomic writes, case-insensitive deduplication, Mojang UUID lookup, and Java-compatible offline UUID v3 fallback.
/// </summary>
public sealed class MinecraftAccessListService : IDisposable
{
    public const string WhitelistFileName = "whitelist.json";
    public const string OpsFileName = "ops.json";
    public const string BannedPlayersFileName = "banned-players.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private bool _disposed;

    public MinecraftAccessListService(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OttenHost", "0.5.0"));
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
                _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OttenHost", "0.5.0"));
            _ownsHttpClient = false;
        }
    }

    public List<MinecraftWhitelistEntry> ReadWhitelist(string installDir)
        => ReadList<MinecraftWhitelistEntry>(Path.Combine(installDir, WhitelistFileName));

    public void WriteWhitelist(string installDir, IEnumerable<MinecraftWhitelistEntry> entries)
        => WriteListAtomic(
            Path.Combine(installDir, WhitelistFileName),
            Deduplicate(entries, e => e.Name, e => e.Uuid));

    public List<MinecraftOpEntry> ReadOps(string installDir)
        => ReadList<MinecraftOpEntry>(Path.Combine(installDir, OpsFileName));

    public void WriteOps(string installDir, IEnumerable<MinecraftOpEntry> entries)
        => WriteListAtomic(
            Path.Combine(installDir, OpsFileName),
            Deduplicate(entries, e => e.Name, e => e.Uuid));

    public List<MinecraftBannedPlayerEntry> ReadBannedPlayers(string installDir)
        => ReadList<MinecraftBannedPlayerEntry>(Path.Combine(installDir, BannedPlayersFileName));

    public void WriteBannedPlayers(string installDir, IEnumerable<MinecraftBannedPlayerEntry> entries)
        => WriteListAtomic(
            Path.Combine(installDir, BannedPlayersFileName),
            Deduplicate(entries, e => e.Name, e => e.Uuid));

    public async Task<MinecraftWhitelistEntry> AddWhitelistAsync(
        string installDir,
        string playerName,
        CancellationToken ct = default)
    {
        var name = ValidatePlayerName(playerName);
        var uuid = await ResolvePlayerUuidAsync(name, ct).ConfigureAwait(false);
        var entry = new MinecraftWhitelistEntry(uuid, name);

        var list = ReadWhitelist(installDir);
        list.Add(entry);
        WriteWhitelist(installDir, list);
        return entry;
    }

    public bool RemoveWhitelist(string installDir, string nameOrUuid)
    {
        if (string.IsNullOrWhiteSpace(nameOrUuid))
            return false;

        var key = nameOrUuid.Trim();
        var list = ReadWhitelist(installDir);
        var removed = list.RemoveAll(e =>
            string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Uuid, key, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
            WriteWhitelist(installDir, list);
        return removed > 0;
    }

    public async Task<MinecraftOpEntry> AddOpAsync(
        string installDir,
        string playerName,
        int level = 4,
        bool bypassesPlayerLimit = false,
        CancellationToken ct = default)
    {
        var name = ValidatePlayerName(playerName);
        var clampedLevel = Math.Clamp(level, 1, 4);
        var uuid = await ResolvePlayerUuidAsync(name, ct).ConfigureAwait(false);
        var entry = new MinecraftOpEntry(uuid, name, clampedLevel, bypassesPlayerLimit);

        var list = ReadOps(installDir);
        list.Add(entry);
        WriteOps(installDir, list);
        return entry;
    }

    public bool RemoveOp(string installDir, string nameOrUuid)
    {
        if (string.IsNullOrWhiteSpace(nameOrUuid))
            return false;

        var key = nameOrUuid.Trim();
        var list = ReadOps(installDir);
        var removed = list.RemoveAll(e =>
            string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Uuid, key, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
            WriteOps(installDir, list);
        return removed > 0;
    }

    public async Task<MinecraftBannedPlayerEntry> AddBanAsync(
        string installDir,
        string playerName,
        string reason = "Banned by an operator.",
        string source = "OttenHost",
        string expires = "forever",
        CancellationToken ct = default)
    {
        var name = ValidatePlayerName(playerName);
        var uuid = await ResolvePlayerUuidAsync(name, ct).ConfigureAwait(false);
        var created = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss '+0000'", CultureInfo.InvariantCulture);
        var entry = new MinecraftBannedPlayerEntry(
            Uuid: uuid,
            Name: name,
            Created: created,
            Source: string.IsNullOrWhiteSpace(source) ? "OttenHost" : source.Trim(),
            Expires: string.IsNullOrWhiteSpace(expires) ? "forever" : expires.Trim(),
            Reason: string.IsNullOrWhiteSpace(reason) ? "Banned by an operator." : reason.Trim());

        var list = ReadBannedPlayers(installDir);
        list.Add(entry);
        WriteBannedPlayers(installDir, list);
        return entry;
    }

    public bool RemoveBan(string installDir, string nameOrUuid)
    {
        if (string.IsNullOrWhiteSpace(nameOrUuid))
            return false;

        var key = nameOrUuid.Trim();
        var list = ReadBannedPlayers(installDir);
        var removed = list.RemoveAll(e =>
            string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Uuid, key, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
            WriteBannedPlayers(installDir, list);
        return removed > 0;
    }

    /// <summary>
    /// Resolves a player's dashed UUID from Mojang's API, falling back to deterministic Java offline UUID v3
    /// on 404, offline mode, invalid payload, or network failure.
    /// </summary>
    public async Task<string> ResolvePlayerUuidAsync(string playerName, CancellationToken ct = default)
    {
        var name = ValidatePlayerName(playerName);
        try
        {
            var url = $"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(name)}";
            using var response = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return CreateOfflineUuid(name);

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            {
                var formatted = FormatMojangUuid(idEl.GetString());
                if (formatted is not null)
                    return formatted;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fall back to deterministic offline UUID v3
        }

        return CreateOfflineUuid(name);
    }

    /// <summary>
    /// Computes the exact Java-compatible offline player UUID v3 matching UUID.nameUUIDFromBytes("OfflinePlayer:" + playerName).
    /// </summary>
    public static string CreateOfflineUuid(string playerName)
    {
        var bytes = Encoding.UTF8.GetBytes($"OfflinePlayer:{playerName}");
        var hash = MD5.HashData(bytes);

        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // Version 3 (name-based MD5)
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // RFC 4122 variant

        var hex = Convert.ToHexStringLower(hash);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    public static string GetReloadCommand(string action, string? playerName = null, string? reason = null)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        var name = playerName?.Trim() ?? string.Empty;
        var cleanReason = reason?.Trim() ?? string.Empty;

        return normalized switch
        {
            "whitelist" or "whitelist-add" or "whitelist-remove" or "whitelist-reload" => "whitelist reload",
            "op" when name.Length > 0 => $"op {name}",
            "deop" when name.Length > 0 => $"deop {name}",
            "ban" when name.Length > 0 && cleanReason.Length > 0 => $"ban {name} {cleanReason}",
            "ban" when name.Length > 0 => $"ban {name}",
            "pardon" or "unban" when name.Length > 0 => $"pardon {name}",
            _ => "whitelist reload"
        };
    }

    private static string? FormatMojangUuid(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var hex = raw.Replace("-", string.Empty, StringComparison.Ordinal).Trim().ToLowerInvariant();
        if (hex.Length != 32)
            return null;

        foreach (var c in hex)
        {
            if (!Uri.IsHexDigit(c))
                return null;
        }

        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    private static List<T> ReadList<T>(string filePath)
    {
        if (!File.Exists(filePath))
            return [];

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            return JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void WriteListAtomic<T>(string filePath, List<T> entries)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(entries, JsonOptions);
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch { }
            throw;
        }
    }

    /// <summary>
    /// Deduplicates entries case-insensitively by Name or Uuid, keeping the latest occurrence while preserving order.
    /// </summary>
    private static List<T> Deduplicate<T>(
        IEnumerable<T> entries,
        Func<T, string> nameSelector,
        Func<T, string> uuidSelector)
    {
        var result = new List<T>();
        foreach (var entry in entries)
        {
            var name = nameSelector(entry)?.Trim() ?? string.Empty;
            var uuid = uuidSelector(entry)?.Trim() ?? string.Empty;

            var existingIndex = result.FindIndex(existing =>
                (name.Length > 0 && string.Equals(nameSelector(existing)?.Trim(), name, StringComparison.OrdinalIgnoreCase)) ||
                (uuid.Length > 0 && string.Equals(uuidSelector(existing)?.Trim(), uuid, StringComparison.OrdinalIgnoreCase)));

            if (existingIndex >= 0)
                result[existingIndex] = entry;
            else
                result.Add(entry);
        }

        return result;
    }

    private static string ValidatePlayerName(string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
            throw new ArgumentException("Player name must not be empty.", nameof(playerName));
        return playerName.Trim();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }
}
