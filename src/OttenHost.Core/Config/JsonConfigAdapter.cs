using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OttenHost.Core.Config;

/// <summary>
/// Round-trip-safe JSON configuration adapter supporting flat keys (e.g. <c>host</c>, <c>port</c>, <c>server-token</c>)
/// and nested dot-path keys (e.g. <c>mod.curseforge.mods</c>) while preserving unknown keys and JSON structure.
/// </summary>
public sealed class JsonConfigAdapter : IConfigFormatAdapter
{
    private static readonly JsonNodeOptions ParseNodeOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonDocumentOptions ParseDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> AlwaysStringKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "name",
        "servername",
        "hostname",
        "host",
        "password",
        "server-token",
        "servertoken",
        "token",
        "motd",
        "description",
        "world",
        "map",
        "mapname",
        "adminpassword",
        "serverpassword"
    };

    private static readonly char[] ArraySeparators = [',', ';', '\r', '\n', ' ', '\t'];

    public Dictionary<string, string> Parse(string rawContent)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawContent))
            return result;

        var root = JsonNode.Parse(rawContent, ParseNodeOptions, ParseDocumentOptions);
        if (root is JsonObject rootObj)
            FlattenObject(rootObj, string.Empty, result);

        return result;
    }

    public string ApplyChanges(string existingRawContent, IDictionary<string, string> values)
    {
        JsonObject rootObj;
        if (string.IsNullOrWhiteSpace(existingRawContent))
        {
            rootObj = new JsonObject();
        }
        else
        {
            var parsed = JsonNode.Parse(existingRawContent, ParseNodeOptions, ParseDocumentOptions);
            rootObj = parsed as JsonObject ?? new JsonObject();
        }

        foreach (var (rawKey, newValue) in values)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
                continue;

            var segments = rawKey.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length == 0)
                continue;

            var current = rootObj;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var seg = segments[i];
                var existingKey = FindPropertyKey(current, seg);
                if (existingKey is not null && current[existingKey] is JsonObject existingChild)
                {
                    current = existingChild;
                }
                else
                {
                    var child = new JsonObject();
                    current[existingKey ?? seg] = child;
                    current = child;
                }
            }

            var leaf = segments[^1];
            var existingLeafKey = FindPropertyKey(current, leaf);
            var targetKey = existingLeafKey ?? leaf;
            var existingNode = existingLeafKey is not null ? current[existingLeafKey] : null;

            current[targetKey] = CreateReplacementNode(rawKey, leaf, existingNode, newValue ?? string.Empty);
        }

        return rootObj.ToJsonString(WriteOptions);
    }

    public bool TryValidate(string rawContent, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            error = "JSON-Konfiguration ist leer.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawContent, ParseDocumentOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Das Root-Element der JSON-Konfiguration muss ein JSON-Objekt ({ ... }) sein.";
                return false;
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = $"Ungültiges JSON: {ex.Message}";
            return false;
        }
    }

    private static void FlattenObject(JsonObject obj, string prefix, Dictionary<string, string> target)
    {
        foreach (var kv in obj)
        {
            var fullKey = string.IsNullOrEmpty(prefix) ? kv.Key : $"{prefix}.{kv.Key}";
            switch (kv.Value)
            {
                case JsonObject childObj:
                    FlattenObject(childObj, fullKey, target);
                    break;

                case JsonArray arr:
                    if (TryFormatPrimitiveArray(arr, out var joined))
                        target[fullKey] = joined;
                    break;

                case JsonValue val:
                    target[fullKey] = FormatJsonValue(val);
                    break;

                case null:
                    target[fullKey] = string.Empty;
                    break;
            }
        }
    }

    private static bool TryFormatPrimitiveArray(JsonArray arr, out string formatted)
    {
        var items = new List<string>(arr.Count);
        foreach (var element in arr)
        {
            if (element is null)
                continue;

            if (element is not JsonValue val)
            {
                formatted = string.Empty;
                return false;
            }

            items.Add(FormatJsonValue(val));
        }

        formatted = string.Join(",", items);
        return true;
    }

    private static string FormatJsonValue(JsonValue val)
    {
        return val.GetValueKind() switch
        {
            JsonValueKind.String => val.GetValue<string>(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => val.ToJsonString(),
            JsonValueKind.Null => string.Empty,
            _ => val.ToJsonString()
        };
    }

    private static JsonNode CreateReplacementNode(string fullKey, string leafKey, JsonNode? existingNode, string newValue)
    {
        var isNumericModArrayKey = string.Equals(fullKey, "mod.curseforge.mods", StringComparison.OrdinalIgnoreCase);

        var existingArray = existingNode as JsonArray;
        if (existingArray is not null || isNumericModArrayKey)
        {
            var preferNumbers = isNumericModArrayKey || IsNumericArray(existingArray);
            return BuildJsonArray(newValue, preferNumbers);
        }

        if (existingNode is JsonValue existingVal)
        {
            return existingVal.GetValueKind() switch
            {
                JsonValueKind.True or JsonValueKind.False when bool.TryParse(newValue.Trim(), out var b)
                    => JsonValue.Create(b)!,
                JsonValueKind.Number when long.TryParse(newValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)
                    => JsonValue.Create(l)!,
                JsonValueKind.Number when double.TryParse(newValue.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    => JsonValue.Create(d)!,
                JsonValueKind.String => JsonValue.Create(newValue)!,
                _ => InferScalarNode(fullKey, leafKey, newValue)
            };
        }

        return InferScalarNode(fullKey, leafKey, newValue);
    }

    private static JsonArray BuildJsonArray(string rawValue, bool preferNumbers)
    {
        var arr = new JsonArray();
        if (string.IsNullOrWhiteSpace(rawValue))
            return arr;

        var tokens = rawValue.Split(ArraySeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (preferNumbers && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
            {
                arr.Add(JsonValue.Create(num));
            }
            else if (preferNumbers && double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec))
            {
                arr.Add(JsonValue.Create(dec));
            }
            else
            {
                arr.Add(JsonValue.Create(token));
            }
        }

        return arr;
    }

    private static bool IsNumericArray(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0)
            return false;

        foreach (var item in arr)
        {
            if (item is not JsonValue val || val.GetValueKind() != JsonValueKind.Number)
                return false;
        }

        return true;
    }

    private static JsonNode InferScalarNode(string fullKey, string leafKey, string newValue)
    {
        if (AlwaysStringKeys.Contains(fullKey) || AlwaysStringKeys.Contains(leafKey))
            return JsonValue.Create(newValue)!;

        var trimmed = newValue.Trim();
        if (trimmed.Length == 0)
            return JsonValue.Create(string.Empty)!;

        if (bool.TryParse(trimmed, out var boolVal))
            return JsonValue.Create(boolVal)!;

        var hasLeadingZero = trimmed.Length > 1 && trimmed[0] == '0' && char.IsDigit(trimmed[1]);
        if (!hasLeadingZero && long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longVal))
            return JsonValue.Create(longVal)!;

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleVal) &&
            !double.IsNaN(doubleVal) && !double.IsInfinity(doubleVal))
        {
            return JsonValue.Create(doubleVal)!;
        }

        return JsonValue.Create(newValue)!;
    }

    private static string? FindPropertyKey(JsonObject obj, string targetKey)
    {
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, targetKey, StringComparison.OrdinalIgnoreCase))
                return kv.Key;
        }

        return null;
    }
}
