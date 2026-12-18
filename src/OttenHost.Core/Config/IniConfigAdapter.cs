namespace OttenHost.Core.Config;

public sealed class IniParseResult
{
    public Dictionary<string, string> SingleValues { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> MultiValues { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> RepeatedKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Line-preserving, round-trip-safe INI parser/writer keyed by "Section/Key" (or "Key" when outside a section).
/// Preserves comments, blank lines, unknown/mod sections, ordering, and repeated keys (e.g. Game.ini overrides).
/// </summary>
public sealed class IniConfigAdapter : IConfigFormatAdapter
{
    public static string MakeCompositeKey(string? section, string key)
        => string.IsNullOrWhiteSpace(section) ? key : $"{section}/{key}";

    public static (string? Section, string Key) SplitCompositeKey(string compositeKey)
    {
        var slashIndex = compositeKey.LastIndexOf('/');
        if (slashIndex <= 0)
            return (null, compositeKey);

        return (compositeKey[..slashIndex], compositeKey[(slashIndex + 1)..]);
    }

    public IniParseResult ParseDetailed(string rawContent)
    {
        var result = new IniParseResult();
        if (string.IsNullOrEmpty(rawContent))
            return result;

        var occurrences = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? currentSection = null;

        foreach (var rawLine in SplitLines(rawContent))
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
                continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 2)
            {
                currentSection = trimmed[1..^1].Trim();
                continue;
            }

            var eqIndex = trimmed.IndexOf('=');
            if (eqIndex <= 0)
                continue;

            var key = trimmed[..eqIndex].Trim();
            var value = trimmed[(eqIndex + 1)..].Trim();
            var composite = MakeCompositeKey(currentSection, key);

            if (!occurrences.TryGetValue(composite, out var list))
            {
                list = [];
                occurrences[composite] = list;
            }
            list.Add(value);
        }

        foreach (var kv in occurrences)
        {
            if (kv.Value.Count > 1)
            {
                result.RepeatedKeys.Add(kv.Key);
                result.MultiValues[kv.Key] = kv.Value;
                result.SingleValues[kv.Key] = kv.Value[^1];
            }
            else if (kv.Value.Count == 1)
            {
                result.SingleValues[kv.Key] = kv.Value[0];
            }
        }

        return result;
    }

    public Dictionary<string, string> Parse(string rawContent)
        => ParseDetailed(rawContent).SingleValues;

    public string ApplyChanges(string existingRawContent, IDictionary<string, string> values)
        => ApplyChanges(existingRawContent, values, null);

    public string ApplyChanges(
        string existingRawContent,
        IDictionary<string, string> singleValues,
        IDictionary<string, IReadOnlyList<string>>? multiValues)
    {
        var lineEnding = existingRawContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = string.IsNullOrEmpty(existingRawContent)
            ? new List<string>()
            : SplitLines(existingRawContent).ToList();

        var remainingSingles = new Dictionary<string, string>(singleValues, StringComparer.OrdinalIgnoreCase);
        var remainingMultis = multiValues is null
            ? new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, IReadOnlyList<string>>(multiValues, StringComparer.OrdinalIgnoreCase);

        // If a key is handled as multi-value, do not also treat it as a single-value override.
        foreach (var mk in remainingMultis.Keys)
            remainingSingles.Remove(mk);

        var detailed = ParseDetailed(existingRawContent);
        var sectionLastLine = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var multiHandled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var newLines = new List<string>(lines.Count + 16);
        string? currentSection = null;

        for (var i = 0; i < lines.Count; i++)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();

            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                newLines.Add(rawLine);
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 2)
            {
                currentSection = trimmed[1..^1].Trim();
                newLines.Add(rawLine);
                sectionLastLine[currentSection] = newLines.Count - 1;
                continue;
            }

            var eqIndex = trimmed.IndexOf('=');
            if (eqIndex <= 0)
            {
                newLines.Add(rawLine);
                continue;
            }

            var key = trimmed[..eqIndex].Trim();
            var composite = MakeCompositeKey(currentSection, key);

            if (remainingMultis.TryGetValue(composite, out var updatedMulti))
            {
                if (multiHandled.Add(composite))
                {
                    foreach (var v in updatedMulti)
                    {
                        newLines.Add($"{key}={v}");
                    }
                    if (currentSection is not null)
                        sectionLastLine[currentSection] = newLines.Count - 1;
                }
                // Skip remaining old occurrences of this repeated key because all updated occurrences were emitted above.
                continue;
            }

            // Never overwrite an untouched repeated key via singleValues unless it had only 1 occurrence.
            if (!detailed.RepeatedKeys.Contains(composite) &&
                remainingSingles.TryGetValue(composite, out var newValue))
            {
                newLines.Add($"{key}={newValue}");
                remainingSingles.Remove(composite);
            }
            else
            {
                newLines.Add(rawLine);
            }

            if (currentSection is not null)
                sectionLastLine[currentSection] = newLines.Count - 1;
        }

        // Remove already-handled multi-keys before inserting genuinely new ones.
        foreach (var handled in multiHandled)
            remainingMultis.Remove(handled);

        // Combine remaining new singles & multis by section to insert cleanly into existing sections or append new sections.
        var pendingLinesBySection = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in remainingSingles)
        {
            var (sec, k) = SplitCompositeKey(kv.Key);
            var secKey = sec ?? string.Empty;
            if (!pendingLinesBySection.TryGetValue(secKey, out var list))
            {
                list = [];
                pendingLinesBySection[secKey] = list;
            }
            list.Add($"{k}={kv.Value}");
        }

        foreach (var kv in remainingMultis)
        {
            var (sec, k) = SplitCompositeKey(kv.Key);
            var secKey = sec ?? string.Empty;
            if (!pendingLinesBySection.TryGetValue(secKey, out var list))
            {
                list = [];
                pendingLinesBySection[secKey] = list;
            }
            foreach (var v in kv.Value)
                list.Add($"{k}={v}");
        }

        var existingInserts = new List<(int InsertAfterIndex, List<string> LinesToInsert)>();
        var newSections = new List<(string Section, List<string> LinesToInsert)>();

        foreach (var group in pendingLinesBySection)
        {
            if (string.IsNullOrEmpty(group.Key))
                existingInserts.Add((-1, group.Value));
            else if (sectionLastLine.TryGetValue(group.Key, out var lastIdx))
                existingInserts.Add((lastIdx, group.Value));
            else
                newSections.Add((group.Key, group.Value));
        }

        foreach (var insert in existingInserts.OrderByDescending(x => x.InsertAfterIndex))
        {
            newLines.InsertRange(insert.InsertAfterIndex + 1, insert.LinesToInsert);
        }

        foreach (var newSec in newSections)
        {
            if (newLines.Count > 0 && !string.IsNullOrWhiteSpace(newLines[^1]))
                newLines.Add(string.Empty);

            newLines.Add($"[{newSec.Section}]");
            newLines.AddRange(newSec.LinesToInsert);
        }

        return string.Join(lineEnding, newLines);
    }

    public bool TryValidate(string rawContent, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(rawContent))
            return true;

        var lineNumber = 0;
        foreach (var rawLine in SplitLines(rawContent))
        {
            lineNumber++;
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
                continue;

            if (trimmed.StartsWith('['))
            {
                if (!trimmed.EndsWith(']') || trimmed.Length < 3)
                {
                    error = $"Ungültige Sektionszeile in Zeile {lineNumber}: {trimmed}";
                    return false;
                }
                continue;
            }

            if (!trimmed.Contains('='))
            {
                error = $"Fehlendes '=' in Zeile {lineNumber}: {trimmed}";
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<string> SplitLines(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
}
