namespace OttenHost.Core.Games;

public enum RemoteAdminProtocol
{
    None,
    SourceRcon,
    Telnet,
    PalworldRestApi,
    SatisfactoryHttpsApi
}

public enum ConfigFormat
{
    Ini,
    PalworldIni,
    XmlServerConfig,
    JavaProperties,
    PlainText
}

public enum ConfigFieldType
{
    String,
    Int,
    Float,
    Bool,
    Enum,
    Password,
    Multiline
}

public sealed class ConfigFileDefinition
{
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public ConfigFormat Format { get; set; } = ConfigFormat.Ini;
    public string SyntaxName { get; set; } = "INI";
    public string? FallbackTemplateRelativePath { get; set; }
}

public sealed class ConfigFieldSchema
{
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Category { get; set; } = "Allgemein";
    public string Description { get; set; } = string.Empty;
    public ConfigFieldType FieldType { get; set; } = ConfigFieldType.String;
    public string DefaultValue { get; set; } = string.Empty;
    public List<string> Options { get; set; } = [];
    public string? Section { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public double? Step { get; set; }
    public string? DirectionHint { get; set; }
}

public sealed class QuickCommandDefinition
{
    public string Label { get; set; } = string.Empty;
    public string CommandTemplate { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool RequiresArgument { get; set; }
    public string? ArgumentPrompt { get; set; }
    public bool IsDestructive { get; set; }
}

public enum ProfileMirroredField
{
    Name,
    MapName,
    MaxPlayers,
    GamePort,
    QueryPort,
    RconPort,
    WebAdminPort,
    RestApiPort,
    RconEnabled,
    TelnetEnabled,
    RestApiEnabled,
    AdminPassword,
    ServerPassword,
    Mods,
    ClusterId
}

public sealed record ProfileConfigBinding(
    string ConfigFileKey,
    string ConfigKey,
    ProfileMirroredField ProfileField,
    bool OmitWhenEmpty = false,
    bool IsCriticalOnRunning = false);
