using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OttenHost.Core.Config;

/// <summary>
/// Parses and serializes PalWorldSettings.ini using strict CultureInfo.InvariantCulture for numbers
/// and safe quoting for strings containing commas or special characters:
/// [/Script/Pal.PalGameWorldSettings]
/// OptionSettings=(Difficulty=None,DayTimeSpeedRate=1.000000,...,ServerName="My Server")
/// </summary>
public sealed partial class PalWorldIniConfigAdapter : IConfigFormatAdapter
{
    private const string SectionHeader = "[/Script/Pal.PalGameWorldSettings]";

    private static readonly HashSet<string> StringKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ServerName",
        "ServerDescription",
        "AdminPassword",
        "ServerPassword",
        "PublicIP",
        "BanListURL",
        "Region"
    };

    private static readonly HashSet<string> FloatKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "DayTimeSpeedRate",
        "NightTimeSpeedRate",
        "ExpRate",
        "PalCaptureRate",
        "PalSpawnNumRate",
        "PalDamageRateAttack",
        "PalDamageRateDefense",
        "PlayerDamageRateAttack",
        "PlayerDamageRateDefense",
        "PlayerStomachDecreaceRate",
        "PlayerStaminaDecreaceRate",
        "PlayerAutoHPRegeneRate",
        "PlayerAutoHpRegeneRateInSleep",
        "PalStomachDecreaceRate",
        "PalStaminaDecreaceRate",
        "PalAutoHPRegeneRate",
        "PalAutoHpRegeneRateInSleep",
        "BuildObjectDamageRate",
        "BuildObjectDeteriorationDamageRate",
        "CollectionDropRate",
        "CollectionObjectHpRate",
        "CollectionObjectRespawnSpeedRate",
        "EnemyDropItemRate",
        "PalEggDefaultHatchingTime",
        "WorkSpeedRate",
        "SupplyDropSpan",
        "AutoSaveSpan"
    };

    [GeneratedRegex(@"OptionSettings\s*=\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex OptionSettingsPrefixRegex();

    public static bool TryParseInvariantDouble(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        // Accept user decimal comma gracefully when no dot is present, then parse strictly via InvariantCulture
        if (!trimmed.Contains('.', StringComparison.Ordinal) && trimmed.Contains(',', StringComparison.Ordinal))
            trimmed = trimmed.Replace(',', '.');

        return double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public static string FormatNumberInvariant(string raw, bool isFloat)
    {
        var trimmed = raw.Trim();
        if (!isFloat && long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
            return intVal.ToString(CultureInfo.InvariantCulture);

        if (TryParseInvariantDouble(trimmed, out var dblVal))
        {
            return isFloat
                ? dblVal.ToString("0.000000", CultureInfo.InvariantCulture)
                : dblVal.ToString(CultureInfo.InvariantCulture);
        }

        return trimmed.Replace(',', '.');
    }

    public Dictionary<string, string> Parse(string rawContent)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawContent))
            return result;

        if (!TryExtractOptionSettings(rawContent, out _, out _, out var inner))
            return result;

        foreach (var token in SplitTopLevelEntries(inner))
        {
            var eqIdx = token.IndexOf('=');
            if (eqIdx <= 0)
                continue;

            var key = token[..eqIdx].Trim();
            var value = token[(eqIdx + 1)..].Trim();
            result[key] = Unquote(value);
        }

        return result;
    }

    public string ApplyChanges(string existingRawContent, IDictionary<string, string> values)
    {
        var ordered = ParseOrdered(existingRawContent);
        var existingMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count; i++)
            existingMap[ordered[i].Key] = i;

        foreach (var kv in values)
        {
            var hasExisting = existingMap.TryGetValue(kv.Key, out var idx);
            var existingWasQuoted = hasExisting ? ordered[idx].WasQuoted : (bool?)null;
            var existingHadDecimal = hasExisting && ordered[idx].RawValue.Contains('.', StringComparison.Ordinal);
            var formattedVal = FormatValue(kv.Key, kv.Value, existingWasQuoted, existingHadDecimal);

            if (hasExisting)
            {
                ordered[idx] = (kv.Key, formattedVal, formattedVal.StartsWith('"'));
            }
            else
            {
                ordered.Add((kv.Key, formattedVal, formattedVal.StartsWith('"')));
                existingMap[kv.Key] = ordered.Count - 1;
            }
        }

        var serializedInner = string.Join(",", ordered.Select(e => $"{e.Key}={e.RawValue}"));
        var optionLine = $"OptionSettings=({serializedInner})";

        if (string.IsNullOrWhiteSpace(existingRawContent))
        {
            return $"{SectionHeader}\r\n{optionLine}\r\n";
        }

        if (TryExtractOptionSettings(existingRawContent, out var matchIndex, out var matchLength, out _))
        {
            return string.Concat(
                existingRawContent.AsSpan(0, matchIndex),
                optionLine,
                existingRawContent.AsSpan(matchIndex + matchLength));
        }

        var nl = existingRawContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (existingRawContent.Contains(SectionHeader, StringComparison.OrdinalIgnoreCase))
            return existingRawContent.TrimEnd() + nl + optionLine + nl;

        return existingRawContent.TrimEnd() + nl + SectionHeader + nl + optionLine + nl;
    }

    public bool TryValidate(string rawContent, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(rawContent))
            return true;

        var prefixMatch = OptionSettingsPrefixRegex().Match(rawContent);
        if (!prefixMatch.Success)
        {
            error = "PalWorldSettings.ini muss eine gültige Zeile 'OptionSettings=(...)' enthalten.";
            return false;
        }

        var innerStart = prefixMatch.Index + prefixMatch.Length;
        var inQuotes = false;
        var parenDepth = 1;
        for (var i = innerStart; i < rawContent.Length; i++)
        {
            var c = rawContent[i];
            if (c == '"' && (i == innerStart || rawContent[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes)
            {
                if (c == '(')
                    parenDepth++;
                else if (c == ')')
                {
                    parenDepth--;
                    if (parenDepth == 0)
                        break;
                }
            }
        }

        if (inQuotes)
        {
            error = "Nicht geschlossenes Anführungszeichen in OptionSettings gefunden.";
            return false;
        }

        if (parenDepth > 0)
        {
            error = "Nicht geschlossene Klammer in OptionSettings gefunden.";
            return false;
        }

        return true;
    }

    private static List<(string Key, string RawValue, bool WasQuoted)> ParseOrdered(string rawContent)
    {
        var list = new List<(string Key, string RawValue, bool WasQuoted)>();
        if (string.IsNullOrWhiteSpace(rawContent))
            return list;

        if (!TryExtractOptionSettings(rawContent, out _, out _, out var inner))
            return list;

        foreach (var token in SplitTopLevelEntries(inner))
        {
            var eqIdx = token.IndexOf('=');
            if (eqIdx <= 0)
                continue;

            var key = token[..eqIdx].Trim();
            var rawVal = token[(eqIdx + 1)..].Trim();
            var wasQuoted = rawVal.Length >= 2 && rawVal.StartsWith('"') && rawVal.EndsWith('"');
            list.Add((key, rawVal, wasQuoted));
        }

        return list;
    }

    private static bool TryExtractOptionSettings(
        string rawContent,
        out int matchStart,
        out int matchLength,
        out string inner)
    {
        matchStart = 0;
        matchLength = 0;
        inner = string.Empty;

        var prefixMatch = OptionSettingsPrefixRegex().Match(rawContent);
        if (!prefixMatch.Success)
            return false;

        var innerStart = prefixMatch.Index + prefixMatch.Length;
        var inQuotes = false;
        var parenDepth = 1;

        for (var i = innerStart; i < rawContent.Length; i++)
        {
            var c = rawContent[i];
            if (c == '"' && (i == innerStart || rawContent[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (inQuotes)
                continue;

            if (c == '(')
            {
                parenDepth++;
            }
            else if (c == ')')
            {
                parenDepth--;
                if (parenDepth == 0)
                {
                    matchStart = prefixMatch.Index;
                    matchLength = (i - prefixMatch.Index) + 1;
                    inner = rawContent[innerStart..i];
                    return true;
                }
            }
        }

        return false;
    }

    private static List<string> SplitTopLevelEntries(string inner)
    {
        var entries = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var parenDepth = 0;

        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (c == '"' && (i == 0 || inner[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
                current.Append(c);
            }
            else if (!inQuotes && c == '(')
            {
                parenDepth++;
                current.Append(c);
            }
            else if (!inQuotes && c == ')' && parenDepth > 0)
            {
                parenDepth--;
                current.Append(c);
            }
            else if (c == ',' && !inQuotes && parenDepth == 0)
            {
                var item = current.ToString().Trim();
                if (!string.IsNullOrEmpty(item))
                    entries.Add(item);
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        var last = current.ToString().Trim();
        if (!string.IsNullOrEmpty(last))
            entries.Add(last);

        return entries;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"'))
            return value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal);

        return value;
    }

    private static bool IsBalancedParenthesizedList(string value)
    {
        if (value.Length < 2 || value[0] != '(' || value[^1] != ')')
            return false;

        var depth = 0;
        var inQuotes = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '"' && (i == 0 || value[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (inQuotes)
                continue;

            if (c == '(')
                depth++;
            else if (c == ')')
            {
                depth--;
                if (depth < 0 || (depth == 0 && i < value.Length - 1))
                    return false;
            }
        }

        return depth == 0 && !inQuotes;
    }

    private static string FormatValue(string key, string value, bool? wasQuoted, bool existingHadDecimal)
    {
        var trimmed = value.Trim();
        if (wasQuoted != true && !StringKeys.Contains(key) && IsBalancedParenthesizedList(trimmed))
            return trimmed;

        var shouldQuote = wasQuoted ?? StringKeys.Contains(key);
        var isNumeric = TryParseInvariantDouble(value, out _);

        if (!shouldQuote && !isNumeric && !bool.TryParse(value, out _) &&
            (value.Contains(',') || value.Contains(' ') || value.Contains('(') || value.Contains(')') || value.Contains('"')))
        {
            shouldQuote = true;
        }

        if (shouldQuote)
        {
            var escaped = value.Replace("\"", "\\\"", StringComparison.Ordinal);
            return $"\"{escaped}\"";
        }

        if (bool.TryParse(value, out var b))
            return b ? "True" : "False";

        if (isNumeric)
        {
            var isFloat = FloatKeys.Contains(key) || existingHadDecimal || value.Contains('.') || value.Contains(',');
            return FormatNumberInvariant(value, isFloat);
        }

        return value;
    }
}
