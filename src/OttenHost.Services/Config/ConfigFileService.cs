using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.Config;

public sealed record LoadedConfigFile(
    string FullPath,
    string RawContent,
    bool FileExists,
    bool LoadedFromTemplate,
    Dictionary<string, string> ParsedValues,
    Dictionary<string, List<string>> MultiValues,
    Dictionary<string, string> DefaultTemplateValues,
    string? BackupFilePath);

public sealed class ConfigFileService
{
    public static IConfigFormatAdapter GetAdapter(ConfigFormat format) => format switch
    {
        ConfigFormat.Ini => new IniConfigAdapter(),
        ConfigFormat.PalworldIni => new PalWorldIniConfigAdapter(),
        ConfigFormat.XmlServerConfig => new XmlServerConfigAdapter(),
        ConfigFormat.JavaProperties => new JavaPropertiesConfigAdapter(),
        ConfigFormat.Json => new JsonConfigAdapter(),
        _ => new IniConfigAdapter()
    };

    public LoadedConfigFile Load(ServerProfile profile, ConfigFileDefinition definition)
    {
        var fullPath = Path.Combine(profile.InstallDirectory, definition.RelativePath);
        var adapter = GetAdapter(definition.Format);
        var backupPath = File.Exists(fullPath + ".bak") ? fullPath + ".bak" : null;

        var templateValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(definition.FallbackTemplateRelativePath))
        {
            var templatePath = Path.Combine(profile.InstallDirectory, definition.FallbackTemplateRelativePath);
            if (File.Exists(templatePath))
            {
                var templateRaw = File.ReadAllText(templatePath);
                templateValues = ParseSafe(adapter, templateRaw);

                if (!File.Exists(fullPath))
                {
                    var (tplSingles, tplMultis) = ParseDetailedSafe(definition.Format, adapter, templateRaw);
                    return new LoadedConfigFile(fullPath, templateRaw, false, true, tplSingles, tplMultis, templateValues, backupPath);
                }
            }
        }

        if (File.Exists(fullPath))
        {
            var raw = File.ReadAllText(fullPath);
            var (singles, multis) = ParseDetailedSafe(definition.Format, adapter, raw);
            return new LoadedConfigFile(fullPath, raw, true, false, singles, multis, templateValues, backupPath);
        }

        return new LoadedConfigFile(
            fullPath,
            string.Empty,
            false,
            false,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase),
            templateValues,
            backupPath);
    }

    public string? ReadBackupContent(string fullPath)
    {
        var bak = fullPath + ".bak";
        return File.Exists(bak) ? File.ReadAllText(bak) : null;
    }

    public string? SaveWithBackup(string fullPath, string rawContent, ConfigFormat format)
    {
        var adapter = GetAdapter(format);
        if (!adapter.TryValidate(rawContent, out var error))
            throw new InvalidOperationException(error ?? "Ungültige Konfigurationssyntax.");

        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        string? backupPath = null;
        if (File.Exists(fullPath))
        {
            backupPath = fullPath + ".bak";
            File.Copy(fullPath, backupPath, overwrite: true);
        }

        var tmpPath = fullPath + ".tmp";
        File.WriteAllText(tmpPath, rawContent);
        File.Move(tmpPath, fullPath, overwrite: true);
        return backupPath;
    }

    private static (Dictionary<string, string> Singles, Dictionary<string, List<string>> Multis) ParseDetailedSafe(
        ConfigFormat format,
        IConfigFormatAdapter adapter,
        string raw)
    {
        try
        {
            if (format == ConfigFormat.Ini && adapter is IniConfigAdapter ini)
            {
                var detailed = ini.ParseDetailed(raw);
                return (detailed.SingleValues, detailed.MultiValues);
            }

            return (adapter.Parse(raw), new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase));
        }
        catch
        {
            return (
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static Dictionary<string, string> ParseSafe(IConfigFormatAdapter adapter, string raw)
    {
        try
        {
            return adapter.Parse(raw);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
