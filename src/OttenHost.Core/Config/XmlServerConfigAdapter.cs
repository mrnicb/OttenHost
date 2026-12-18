using System.Xml;
using System.Xml.Linq;

namespace OttenHost.Core.Config;

/// <summary>
/// Reads and updates 7 Days to Die serverconfig.xml (&lt;ServerSettings&gt;&lt;property name="..." value="..."/&gt;&lt;/ServerSettings&gt;)
/// while preserving XML comments and formatting.
/// </summary>
public sealed class XmlServerConfigAdapter : IConfigFormatAdapter
{
    public Dictionary<string, string> Parse(string rawContent)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawContent))
            return result;

        var doc = XDocument.Parse(rawContent, LoadOptions.PreserveWhitespace);
        var root = doc.Root;
        if (root is null)
            return result;

        foreach (var prop in root.Elements("property"))
        {
            var name = prop.Attribute("name")?.Value;
            var value = prop.Attribute("value")?.Value;
            if (!string.IsNullOrWhiteSpace(name) && value is not null)
            {
                result[name] = value;
            }
        }

        return result;
    }

    public string ApplyChanges(string existingRawContent, IDictionary<string, string> values)
    {
        XDocument doc;
        if (string.IsNullOrWhiteSpace(existingRawContent))
        {
            doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement("ServerSettings"));
        }
        else
        {
            doc = XDocument.Parse(existingRawContent, LoadOptions.PreserveWhitespace);
        }

        var root = doc.Root ?? new XElement("ServerSettings");
        if (doc.Root is null)
            doc.Add(root);

        var remaining = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);

        foreach (var prop in root.Elements("property"))
        {
            var name = prop.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            if (remaining.TryGetValue(name, out var newValue))
            {
                var valueAttr = prop.Attribute("value");
                if (valueAttr is not null)
                    valueAttr.Value = newValue;
                else
                    prop.SetAttributeValue("value", newValue);

                remaining.Remove(name);
            }
        }

        foreach (var kv in remaining)
        {
            root.Add(new XText("\n\t"), new XElement("property",
                new XAttribute("name", kv.Key),
                new XAttribute("value", kv.Value)));
        }

        if (remaining.Count > 0)
            root.Add(new XText("\n"));

        return doc.Declaration is not null
            ? doc.Declaration + Environment.NewLine + doc.Root
            : doc.ToString(SaveOptions.DisableFormatting);
    }

    public bool TryValidate(string rawContent, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(rawContent))
            return true;

        try
        {
            var doc = XDocument.Parse(rawContent);
            if (doc.Root is null || !string.Equals(doc.Root.Name.LocalName, "ServerSettings", StringComparison.OrdinalIgnoreCase))
            {
                error = "Root-Element der XML-Konfiguration muss <ServerSettings> sein.";
                return false;
            }
            return true;
        }
        catch (XmlException ex)
        {
            error = $"Ungültiges XML (Zeile {ex.LineNumber}, Position {ex.LinePosition}): {ex.Message}";
            return false;
        }
    }
}
