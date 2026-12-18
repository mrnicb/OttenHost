using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OttenHost.Core;
using OttenHost.Core.Models;

namespace OttenHost.Services.Mods;

/// <summary>
/// Manages structured ASA mod lists (offline catalog + optional CurseForge API metadata caching)
/// and Minecraft mods/*.jar files (.jar <-> .jar.disabled).
/// </summary>
public sealed partial class ModManagerService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Dictionary<string, AsaModMetadata> BuiltInAsaCatalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["928597"] = new() { ModId = "928597", Name = "Automated Ark", Summary = "Automatisierte Crafting-, Lager- und Verteilungsstrukturen.", Source = "Offline-Katalog" },
        ["928793"] = new() { ModId = "928793", Name = "Pelayori's Cryo Storage", Summary = "Kompakte Cryo-Kapseln & Terminal-Verwaltung.", Source = "Offline-Katalog" },
        ["929420"] = new() { ModId = "929420", Name = "Super Spyglass Plus", Summary = "Erweitertes Fernglas mit Dino-Stats und Zuchtdaten.", Source = "Offline-Katalog" },
        ["928621"] = new() { ModId = "928621", Name = "Utilities Plus", Summary = "Wiederverwendbare Werkzeuge (Greifhaken, Bola, Fallschirm).", Source = "Offline-Katalog" },
        ["942024"] = new() { ModId = "942024", Name = "Dino Depot", Summary = "Alternatives Cryopod-System mit Automatisierung.", Source = "Offline-Katalog" },
        ["935408"] = new() { ModId = "935408", Name = "Der Dino Finder", Summary = "Wilde Dinos nach Level und Art auf der Karte aufspüren.", Source = "Offline-Katalog" },
        ["940975"] = new() { ModId = "940975", Name = "Cybers Structures QoL+", Summary = "Verbesserte S+-ähnliche Baustrukturen und Pull-System.", Source = "Offline-Katalog" },
        ["928988"] = new() { ModId = "928988", Name = "Custom Dino Levels", Summary = "Gleichmäßigere Levelverteilung wilder Kreaturen.", Source = "Offline-Katalog" },
        ["929110"] = new() { ModId = "929110", Name = "TG Stacking Mod 1000-50", Summary = "Größere Stapelgrößen und reduziertes Gewicht.", Source = "Offline-Katalog" },
        ["930494"] = new() { ModId = "930494", Name = "Upgrade Station", Summary = "Werkbank zum Aufwerten und Zerlegen von Items & Blaupausen.", Source = "Offline-Katalog" },
        ["940022"] = new() { ModId = "940022", Name = "Pull It!", Summary = "Ressourcen direkt aus nahen Kisten ins Inventar ziehen.", Source = "Offline-Katalog" },
        ["928548"] = new() { ModId = "928548", Name = "Net Projectile", Summary = "Netz-Munition für die Harpune zurückgebracht.", Source = "Offline-Katalog" },
        ["928603"] = new() { ModId = "928603", Name = "Solo Farm Mod", Summary = "Automatisches Ernten für getragene Farm-Dinos.", Source = "Offline-Katalog" },
        ["933099"] = new() { ModId = "933099", Name = "Awesome Teleporters!", Summary = "Schnellreise-Pads und Dino-Wiederherstellung.", Source = "Offline-Katalog" },
        ["930170"] = new() { ModId = "930170", Name = "Nanoh's Reusables", Summary = "Unzerstörbare Werkzeuge und Hilfsmittel.", Source = "Offline-Katalog" },
        ["929785"] = new() { ModId = "929785", Name = "Awesome Spyglass!", Summary = "Kompaktes Dino- und Container-Overlay.", Source = "Offline-Katalog" },
        ["931874"] = new() { ModId = "931874", Name = "Death Inventory Keeper", Summary = "Behält Inventargegenstände nach dem Tod.", Source = "Offline-Katalog" }
    };

    private readonly AppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly object _cacheLock = new();

    public ModManagerService(AppPaths paths, HttpClient? httpClient = null)
    {
        _paths = paths;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
    }

    public static IReadOnlyDictionary<string, AsaModMetadata> GetBuiltInCatalog() => BuiltInAsaCatalog;

    public Dictionary<string, AsaModMetadata> LoadMetadataCache()
    {
        lock (_cacheLock)
        {
            if (!File.Exists(_paths.ModCacheFile))
                return new Dictionary<string, AsaModMetadata>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var json = File.ReadAllText(_paths.ModCacheFile, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, AsaModMetadata>>(json, JsonOptions);
                return loaded is null
                    ? new Dictionary<string, AsaModMetadata>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, AsaModMetadata>(loaded, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new Dictionary<string, AsaModMetadata>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    private void SaveMetadataCache(Dictionary<string, AsaModMetadata> cache)
    {
        lock (_cacheLock)
        {
            _paths.EnsureDirectoriesExist();
            var tmp = _paths.ModCacheFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cache, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, _paths.ModCacheFile, overwrite: true);
        }
    }

    public List<AsaModEntry> SyncAsaModsFromProfile(ServerProfile profile)
    {
        var cache = LoadMetadataCache();
        var rawIds = ParseBulkModIds(profile.Mods);
        var list = new List<AsaModEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (profile.AsaMods is { Count: > 0 })
        {
            foreach (var existing in profile.AsaMods)
            {
                var cleanId = NormalizeModId(existing.ModId);
                if (string.IsNullOrEmpty(cleanId) || !seen.Add(cleanId))
                    continue;

                var meta = ResolveOfflineMetadata(cleanId, cache);
                list.Add(new AsaModEntry
                {
                    ModId = cleanId,
                    Name = !string.IsNullOrWhiteSpace(existing.Name) ? existing.Name : meta?.Name ?? $"Mod {cleanId}",
                    Note = !string.IsNullOrWhiteSpace(existing.Note) ? existing.Note : meta?.Summary ?? string.Empty,
                    IconUrl = !string.IsNullOrWhiteSpace(existing.IconUrl) ? existing.IconUrl : meta?.IconUrl ?? string.Empty,
                    Enabled = existing.Enabled && (rawIds.Count == 0 || rawIds.Contains(cleanId, StringComparer.OrdinalIgnoreCase))
                });
            }
        }

        // Ensure every active ID present in profile.Mods is represented and enabled
        foreach (var id in rawIds)
        {
            var match = list.FirstOrDefault(x => string.Equals(x.ModId, id, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                match.Enabled = true;
                continue;
            }

            if (!seen.Add(id))
                continue;

            var meta = ResolveOfflineMetadata(id, cache);
            list.Add(new AsaModEntry
            {
                ModId = id,
                Name = meta?.Name ?? $"Mod {id}",
                Note = meta?.Summary ?? string.Empty,
                IconUrl = meta?.IconUrl ?? string.Empty,
                Enabled = true
            });
        }

        profile.AsaMods = list;
        return list;
    }

    public static string BuildModsString(IEnumerable<AsaModEntry> entries)
    {
        return string.Join(",", entries
            .Where(e => e.Enabled)
            .Select(e => NormalizeModId(e.ModId))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    public static void ApplyAsaModsToProfile(ServerProfile profile, IEnumerable<AsaModEntry> entries)
    {
        var materialized = entries
            .Select(e => new AsaModEntry
            {
                ModId = NormalizeModId(e.ModId),
                Name = e.Name.Trim(),
                Note = e.Note.Trim(),
                IconUrl = e.IconUrl.Trim(),
                Enabled = e.Enabled
            })
            .Where(e => !string.IsNullOrWhiteSpace(e.ModId))
            .ToList();

        profile.AsaMods = materialized;
        profile.Mods = BuildModsString(materialized);
    }

    public static List<string> ParseBulkModIds(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return [];

        var matches = NumericModIdRegex().Matches(rawText);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in matches)
        {
            var id = match.Value;
            if (id.Length >= 3 && seen.Add(id))
                result.Add(id);
        }

        return result;
    }

    public static bool MoveModUp(IList<AsaModEntry> entries, int index)
    {
        if (index <= 0 || index >= entries.Count)
            return false;

        (entries[index - 1], entries[index]) = (entries[index], entries[index - 1]);
        return true;
    }

    public static bool MoveModDown(IList<AsaModEntry> entries, int index)
    {
        if (index < 0 || index >= entries.Count - 1)
            return false;

        (entries[index], entries[index + 1]) = (entries[index + 1], entries[index]);
        return true;
    }

    public async Task<int> RefreshAsaMetadataAsync(
        IEnumerable<AsaModEntry> entries,
        string? curseForgeApiKey,
        CancellationToken cancellationToken = default)
    {
        var entryList = entries.ToList();
        if (entryList.Count == 0)
            return 0;

        var cache = LoadMetadataCache();
        var updatedCount = 0;

        // First apply local cache & built-in catalog offline
        foreach (var entry in entryList)
        {
            var meta = ResolveOfflineMetadata(entry.ModId, cache);
            if (meta is null)
                continue;

            if (string.IsNullOrWhiteSpace(entry.Name) || entry.Name.StartsWith("Mod ", StringComparison.OrdinalIgnoreCase))
            {
                entry.Name = meta.Name;
                updatedCount++;
            }

            if (string.IsNullOrWhiteSpace(entry.Note) && !string.IsNullOrWhiteSpace(meta.Summary))
                entry.Note = meta.Summary;

            if (string.IsNullOrWhiteSpace(entry.IconUrl) && !string.IsNullOrWhiteSpace(meta.IconUrl))
                entry.IconUrl = meta.IconUrl;
        }

        if (string.IsNullOrWhiteSpace(curseForgeApiKey))
            return updatedCount;

        var numericIds = entryList
            .Select(e => int.TryParse(e.ModId, out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToArray();

        if (numericIds.Length == 0)
            return updatedCount;

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.curseforge.com/v1/mods");
        req.Headers.Add("x-api-key", curseForgeApiKey.Trim());
        req.Content = new StringContent(JsonSerializer.Serialize(new { modIds = numericIds }), Encoding.UTF8, "application/json");

        using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return updatedCount;

        foreach (var modJson in data.EnumerateArray())
        {
            if (!modJson.TryGetProperty("id", out var idProp))
                continue;

            var idStr = idProp.ToString();
            var name = modJson.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var summary = modJson.TryGetProperty("summary", out var s) ? s.GetString() ?? string.Empty : string.Empty;
            var iconUrl = string.Empty;
            if (modJson.TryGetProperty("logo", out var logo) && logo.ValueKind == JsonValueKind.Object &&
                logo.TryGetProperty("thumbnailUrl", out var thumb))
            {
                iconUrl = thumb.GetString() ?? string.Empty;
            }

            if (string.IsNullOrWhiteSpace(name))
                continue;

            var meta = new AsaModMetadata
            {
                ModId = idStr,
                Name = name,
                Summary = summary,
                IconUrl = iconUrl,
                Source = "CurseForge",
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            cache[idStr] = meta;

            foreach (var entry in entryList.Where(e => string.Equals(e.ModId, idStr, StringComparison.OrdinalIgnoreCase)))
            {
                entry.Name = meta.Name;
                if (string.IsNullOrWhiteSpace(entry.Note))
                    entry.Note = meta.Summary;
                entry.IconUrl = meta.IconUrl;
                updatedCount++;
            }
        }

        SaveMetadataCache(cache);
        return updatedCount;
    }

    public static string GetMinecraftModsDirectory(string installDirectory)
        => string.IsNullOrWhiteSpace(installDirectory)
            ? string.Empty
            : Path.Combine(installDirectory, "mods");

    public static List<MinecraftModFile> ListMinecraftMods(string installDirectory)
    {
        var modsDir = GetMinecraftModsDirectory(installDirectory);
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
            return [];

        var list = new List<MinecraftModFile>();
        foreach (var file in Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            bool isEnabled;
            string displayName;

            if (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                isEnabled = true;
                displayName = name[..^4];
            }
            else if (name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            {
                isEnabled = false;
                displayName = name[..^13];
            }
            else
            {
                continue;
            }

            var info = new FileInfo(file);
            list.Add(new MinecraftModFile
            {
                FileName = name,
                FullPath = file,
                DisplayName = displayName,
                IsEnabled = isEnabled,
                SizeBytes = info.Length,
                LastModified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)
            });
        }

        return list.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static MinecraftModFile ToggleMinecraftMod(MinecraftModFile mod)
    {
        ArgumentNullException.ThrowIfNull(mod);
        if (!File.Exists(mod.FullPath))
            throw new FileNotFoundException($"Mod-Datei nicht gefunden: {mod.FullPath}");

        var dir = Path.GetDirectoryName(mod.FullPath) ?? string.Empty;
        string targetPath;
        bool newEnabled;

        if (mod.IsEnabled)
        {
            newEnabled = false;
            targetPath = mod.FullPath.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)
                ? mod.FullPath
                : mod.FullPath + ".disabled";
        }
        else
        {
            newEnabled = true;
            targetPath = mod.FullPath.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)
                ? mod.FullPath[..^9]
                : Path.Combine(dir, mod.DisplayName + ".jar");
        }

        File.Move(mod.FullPath, targetPath, overwrite: true);
        var info = new FileInfo(targetPath);

        return new MinecraftModFile
        {
            FileName = Path.GetFileName(targetPath),
            FullPath = targetPath,
            DisplayName = mod.DisplayName,
            IsEnabled = newEnabled,
            SizeBytes = info.Length,
            LastModified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)
        };
    }

    public static int AddMinecraftModFiles(string installDirectory, IEnumerable<string> sourceFiles)
    {
        var modsDir = GetMinecraftModsDirectory(installDirectory);
        if (string.IsNullOrWhiteSpace(modsDir))
            throw new InvalidOperationException("Installationsordner ist nicht gesetzt.");

        Directory.CreateDirectory(modsDir);
        var copied = 0;

        foreach (var src in sourceFiles)
        {
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
                continue;

            var name = Path.GetFileName(src);
            if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                !name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var dst = Path.Combine(modsDir, name);
            File.Copy(src, dst, overwrite: true);
            copied++;
        }

        return copied;
    }

    public static void DeleteMinecraftMod(MinecraftModFile mod)
    {
        ArgumentNullException.ThrowIfNull(mod);
        if (string.IsNullOrWhiteSpace(mod.FullPath) || !File.Exists(mod.FullPath))
            return;

        File.Delete(mod.FullPath);
    }

    private static AsaModMetadata? ResolveOfflineMetadata(string modId, Dictionary<string, AsaModMetadata> cache)
    {
        if (cache.TryGetValue(modId, out var cached))
            return cached;

        return BuiltInAsaCatalog.TryGetValue(modId, out var builtIn) ? builtIn : null;
    }

    private static string NormalizeModId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return string.Empty;

        var m = NumericModIdRegex().Match(id.Trim());
        return m.Success ? m.Value : id.Trim();
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumericModIdRegex();
}
