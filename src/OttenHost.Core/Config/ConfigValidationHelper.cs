using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using OttenHost.Core.Games;

namespace OttenHost.Core.Config;

/// <summary>
/// Live validation helpers for structured fields and raw config documents before saving.
/// </summary>
public static class ConfigValidationHelper
{
    public static string? ValidateFieldValue(ConfigFieldSchema schema, string? rawValue)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var value = rawValue?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(value))
            return null;

        switch (schema.FieldType)
        {
            case ConfigFieldType.Int:
                {
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                        return "Bitte eine gültige Ganzzahl eingeben.";

                    var isPortField = schema.Key.Contains("Port", StringComparison.OrdinalIgnoreCase) ||
                                      schema.DisplayName.Contains("Port", StringComparison.OrdinalIgnoreCase);
                    if (isPortField && (parsed < 0 || parsed > 65535))
                        return "Port muss zwischen 0 und 65535 liegen.";

                    if (schema.Min.HasValue && parsed < schema.Min.Value)
                        return $"Wert darf nicht kleiner als {schema.Min.Value:0} sein.";

                    if (schema.Max.HasValue && parsed > schema.Max.Value)
                        return $"Wert darf nicht größer als {schema.Max.Value:0} sein.";

                    return null;
                }

            case ConfigFieldType.Float:
                {
                    if (value.Contains(',', StringComparison.Ordinal))
                        return "Bitte Dezimalpunkt statt Komma verwenden (z. B. 1.5).";

                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed))
                        return "Bitte eine gültige Dezimalzahl mit Punkt eingeben.";

                    if (schema.Min.HasValue && parsed < schema.Min.Value)
                        return $"Wert darf nicht kleiner als {schema.Min.Value.ToString(CultureInfo.InvariantCulture)} sein.";

                    if (schema.Max.HasValue && parsed > schema.Max.Value)
                        return $"Wert darf nicht größer als {schema.Max.Value.ToString(CultureInfo.InvariantCulture)} sein.";

                    return null;
                }

            case ConfigFieldType.Bool:
                {
                    if (!bool.TryParse(value, out _) && value != "0" && value != "1")
                        return "Bitte True oder False angeben.";
                    return null;
                }

            default:
                return null;
        }
    }

    public static string? ValidateRawDocument(ConfigFormat format, string? rawText)
    {
        var text = rawText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return null;

        switch (format)
        {
            case ConfigFormat.XmlServerConfig:
                try
                {
                    XDocument.Parse(text);
                    return null;
                }
                catch (XmlException ex)
                {
                    return $"XML-Syntaxfehler in Zeile {ex.LineNumber}, Spalte {ex.LinePosition}: {ex.Message}";
                }

            case ConfigFormat.PalworldIni:
                {
                    var idx = text.IndexOf("OptionSettings=(", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0)
                        return null;

                    var depth = 0;
                    var inQuotes = false;
                    var closed = false;
                    for (var i = idx + "OptionSettings=(".Length - 1; i < text.Length; i++)
                    {
                        var c = text[i];
                        if (c == '"' && (i == 0 || text[i - 1] != '\\'))
                        {
                            inQuotes = !inQuotes;
                            continue;
                        }
                        if (inQuotes) continue;

                        if (c == '(') depth++;
                        else if (c == ')')
                        {
                            depth--;
                            if (depth == 0)
                            {
                                closed = true;
                                break;
                            }
                        }
                    }

                    if (inQuotes)
                        return "Palworld OptionSettings enthält nicht geschlossene Anführungszeichen (\").";

                    return closed
                        ? null
                        : "Palworld OptionSettings=(...) hat unausgeglichene Klammern – bitte schließende ')' prüfen.";
                }

            case ConfigFormat.Ini:
                {
                    var lineNo = 0;
                    foreach (var rawLine in text.Split('\n'))
                    {
                        lineNo++;
                        var line = rawLine.Trim();
                        if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                            continue;

                        if (line.StartsWith('[') && !line.EndsWith(']'))
                            return $"INI-Sektion in Zeile {lineNo} ist nicht geschlossen (fehlende ']').";
                    }
                    return null;
                }

            default:
                return null;
        }
    }
}
