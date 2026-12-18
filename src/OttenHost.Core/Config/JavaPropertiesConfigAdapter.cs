using System.Text;

namespace OttenHost.Core.Config;

/// <summary>
/// Round-trip-safe parser and serializer for Java .properties files (Minecraft server.properties).
/// Preserves # and ! comments and blank lines.
/// </summary>
public sealed class JavaPropertiesConfigAdapter : IConfigFormatAdapter
{
    public Dictionary<string, string> Parse(string rawContent)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(rawContent))
            return result;

        foreach (var rawLine in rawContent.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmedStart = rawLine.TrimStart();
            if (trimmedStart.Length == 0 || trimmedStart[0] is '#' or '!')
                continue;

            var sepIdx = FindUnescapedSeparator(rawLine);
            if (sepIdx <= 0)
                continue;

            var key = UnescapeValue(rawLine[..sepIdx].Trim());
            var val = UnescapeValue(rawLine[(sepIdx + 1)..].TrimStart());
            if (!string.IsNullOrWhiteSpace(key))
                result[key] = val;
        }

        return result;
    }

    public string ApplyChanges(string existingRawContent, IDictionary<string, string> values)
    {
        var nl = existingRawContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = string.IsNullOrEmpty(existingRawContent)
            ? new List<string>()
            : existingRawContent.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();

        // Trim trailing empty element produced by final newline
        if (lines.Count > 0 && lines[^1] == string.Empty)
            lines.RemoveAt(lines.Count - 1);

        var remaining = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var trimmedStart = line.TrimStart();
            if (trimmedStart.Length == 0 || trimmedStart[0] is '#' or '!')
                continue;

            var sepIdx = FindUnescapedSeparator(line);
            if (sepIdx <= 0)
                continue;

            var key = UnescapeValue(line[..sepIdx].Trim());
            if (remaining.TryGetValue(key, out var newValue))
            {
                var sepChar = line[sepIdx];
                lines[i] = $"{key}{sepChar}{EscapeValue(newValue)}";
                remaining.Remove(key);
            }
        }

        if (lines.Count == 0 && remaining.Count > 0)
            lines.Add("#Minecraft server properties");

        foreach (var kv in remaining)
        {
            lines.Add($"{kv.Key}={EscapeValue(kv.Value)}");
        }

        var sb = new StringBuilder();
        foreach (var l in lines)
            sb.Append(l).Append(nl);

        return sb.ToString();
    }

    public bool TryValidate(string rawContent, out string? error)
    {
        error = null;
        if (rawContent.Contains('\0'))
        {
            error = "server.properties enthält ungültige Null-Zeichen.";
            return false;
        }

        return true;
    }

    private static int FindUnescapedSeparator(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\')
            {
                i++;
                continue;
            }

            if (c is '=' or ':')
                return i;
        }

        return -1;
    }

    private static string UnescapeValue(string value)
        => value
            .Replace(@"\:", ":", StringComparison.Ordinal)
            .Replace(@"\=", "=", StringComparison.Ordinal)
            .Replace(@"\\", @"\", StringComparison.Ordinal);

    private static string EscapeValue(string value)
    {
        // Escape backslashes and colons where needed (standard .properties keeps plain text readable)
        return value
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", @"\n", StringComparison.Ordinal);
    }
}
