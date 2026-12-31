using System.Text.Json;
using System.Text.Json.Serialization;
using OttenHost.Core.Games;

namespace OttenHost.GameDefinitions;

/// <summary>
/// Central registry holding built-in game providers plus JSON-manifest-defined games.
/// </summary>
public sealed class GameDefinitionRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true) }
    };

    private readonly Dictionary<string, IGameDefinition> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _manifestFolders = [];
    private readonly List<string> _loadErrors = [];

    public GameDefinitionRegistry(params string[] manifestFolders)
    {
        RegisterBuiltIn();
        foreach (var folder in manifestFolders)
        {
            if (!string.IsNullOrWhiteSpace(folder))
                _manifestFolders.Add(folder);
        }
        ReloadCustomManifests();
    }

    public IReadOnlyList<string> LoadErrors => _loadErrors;

    public void RegisterBuiltIn()
    {
        Register(new ArkAscendedGameDefinition());
        Register(new SevenDaysToDieGameDefinition());
        Register(new PalworldGameDefinition());
        Register(new MinecraftGameDefinition());
        Register(new SatisfactoryGameDefinition());
        Register(new ArcaneMpGameDefinition());
        Register(new ValheimGameDefinition());
        Register(new VRisingGameDefinition());
        Register(new ProjectZomboidGameDefinition());
        Register(new EnshroudedGameDefinition());
        Register(new RustGameDefinition());
    }

    public void Register(IGameDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definitions[definition.Id] = definition;
    }

    public IReadOnlyList<IGameDefinition> GetAll()
        => _definitions.Values.OrderBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

    public IGameDefinition? GetById(string? id)
        => string.IsNullOrWhiteSpace(id) ? null : _definitions.GetValueOrDefault(id);

    public void ReloadCustomManifests()
    {
        _loadErrors.Clear();
        _definitions.Clear();
        RegisterBuiltIn();

        foreach (var folder in _manifestFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder))
                continue;

            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var manifest = JsonSerializer.Deserialize<GameManifest>(json, JsonOptions);
                    if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
                    {
                        _loadErrors.Add($"{Path.GetFileName(file)}: Manifest besitzt keine gültige 'id'.");
                        continue;
                    }

                    Register(new ManifestGameDefinition(manifest));
                }
                catch (Exception ex)
                {
                    _loadErrors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }
    }
}
