namespace OttenHost.Core.Config;

public interface IConfigFormatAdapter
{
    Dictionary<string, string> Parse(string rawContent);
    string ApplyChanges(string existingRawContent, IDictionary<string, string> values);
    bool TryValidate(string rawContent, out string? error);
}
