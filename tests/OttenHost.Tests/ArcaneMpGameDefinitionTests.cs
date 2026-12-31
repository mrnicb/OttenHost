using System.Text.Json;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Diagnostics;
using Xunit;

namespace OttenHost.Tests;

public sealed class ArcaneMpGameDefinitionTests
{
    private readonly ArcaneMpGameDefinition _game = new();

    [Fact]
    public void Schema_ContainsExpectedFieldsAndMarksSecretsAsPassword()
    {
        var schema = _game.GetConfigSchema("server.json");
        Assert.NotEmpty(schema);
        Assert.Empty(_game.GetConfigSchema("unknown.json"));

        var byKey = schema.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);

        Assert.True(byKey.TryGetValue("host", out var host));
        Assert.Equal("0.0.0.0", host!.DefaultValue);

        Assert.True(byKey.TryGetValue("port", out var port));
        Assert.Equal(ConfigFieldType.Int, port!.FieldType);
        Assert.Equal("27015", port.DefaultValue);

        Assert.True(byKey.TryGetValue("maxplayers", out var maxPlayers));
        Assert.Equal(ConfigFieldType.Int, maxPlayers!.FieldType);
        Assert.Equal("128", maxPlayers.DefaultValue);
        Assert.Equal(1, maxPlayers.Min);
        Assert.Equal(1024, maxPlayers.Max);

        Assert.True(byKey.TryGetValue("name", out var name));
        Assert.Equal(ConfigFieldType.String, name!.FieldType);

        Assert.True(byKey.TryGetValue("password", out var password));
        Assert.Equal(ConfigFieldType.Password, password!.FieldType);

        Assert.True(byKey.TryGetValue("server-token", out var token));
        Assert.Equal(ConfigFieldType.Password, token!.FieldType);

        Assert.True(byKey.TryGetValue("mod.curseforge.mods", out var mods));
        Assert.Equal(ConfigFieldType.String, mods!.FieldType);

        var bindings = _game.GetProfileConfigBindings();
        Assert.Contains(bindings, b => b.ConfigKey == "name" && b.ProfileField == ProfileMirroredField.Name);
        Assert.Contains(bindings, b => b.ConfigKey == "port" && b.ProfileField == ProfileMirroredField.GamePort);
        Assert.Contains(bindings, b => b.ConfigKey == "maxplayers" && b.ProfileField == ProfileMirroredField.MaxPlayers);
        Assert.Contains(bindings, b => b.ConfigKey == "password" && b.ProfileField == ProfileMirroredField.ServerPassword);
        Assert.Contains(bindings, b => b.ConfigKey == "server-token" && b.ProfileField == ProfileMirroredField.ServerToken);
        Assert.Contains(bindings, b => b.ConfigKey == "mod.curseforge.mods" && b.ProfileField == ProfileMirroredField.Mods);
    }

    [Fact]
    public void ServerJson_RoundTripsViaJsonConfigAdapter()
    {
        var adapter = new JsonConfigAdapter();
        const string initialJson = """
        {
          "host": "0.0.0.0",
          "port": 27015,
          "maxplayers": 128,
          "name": "Initial ArcaneMP",
          "password": "",
          "server-token": "old-tok",
          "extraFlag": true,
          "mod": {
            "curseforge": {
              "mods": [1001, 2002]
            }
          }
        }
        """;

        Assert.True(adapter.TryValidate(initialJson, out var err));
        Assert.Null(err);

        var parsed = adapter.Parse(initialJson);
        Assert.Equal("0.0.0.0", parsed["host"]);
        Assert.Equal("27015", parsed["port"]);
        Assert.Equal("128", parsed["maxplayers"]);
        Assert.Equal("Initial ArcaneMP", parsed["name"]);
        Assert.Equal("old-tok", parsed["server-token"]);
        Assert.Equal("1001,2002", parsed["mod.curseforge.mods"]);

        var updated = adapter.ApplyChanges(initialJson, new Dictionary<string, string>
        {
            ["name"] = "Updated ArcaneMP",
            ["port"] = "27025",
            ["maxplayers"] = "64",
            ["password"] = "realmPass",
            ["server-token"] = "ARCANE_NEW_TOKEN",
            ["mod.curseforge.mods"] = "123456, 789012"
        });

        Assert.True(adapter.TryValidate(updated, out var updatedErr));
        Assert.Null(updatedErr);

        using var doc = JsonDocument.Parse(updated);
        var root = doc.RootElement;
        Assert.Equal("Updated ArcaneMP", root.GetProperty("name").GetString());
        Assert.Equal(27025, root.GetProperty("port").GetInt32());
        Assert.Equal(64, root.GetProperty("maxplayers").GetInt32());
        Assert.Equal("realmPass", root.GetProperty("password").GetString());
        Assert.Equal("ARCANE_NEW_TOKEN", root.GetProperty("server-token").GetString());
        Assert.True(root.GetProperty("extraFlag").GetBoolean());

        var mods = root.GetProperty("mod").GetProperty("curseforge").GetProperty("mods");
        Assert.Equal([123456L, 789012L], mods.EnumerateArray().Select(e => e.GetInt64()).ToArray());
    }

    [Fact]
    public void PortsAndDirectories_MatchArcaneMpSpecification()
    {
        var profile = new ServerProfile
        {
            GameId = "arcanemp",
            InstallDirectory = @"C:\Servers\ArcaneMP",
            GamePort = 27015,
            HttpStatusPort = 0
        };

        var rules = _game.GetFirewallPortRules(profile);
        Assert.Contains(rules, r => r.Port == 27015 && r.Protocol == "UDP");
        Assert.Contains(rules, r => r.Port == 27015 && r.Protocol == "TCP");
        Assert.Contains(rules, r => r.Port == 27016 && r.Protocol == "TCP");
        Assert.Equal(3, rules.Count);

        profile.HttpStatusPort = 27099;
        var customRules = _game.GetFirewallPortRules(profile);
        Assert.Contains(customRules, r => r.Port == 27099 && r.Protocol == "TCP");
        Assert.DoesNotContain(customRules, r => r.Port == 27016);

        var saveDirs = _game.GetSaveDirectories(profile);
        Assert.Equal(
            [Path.Combine(@"C:\Servers\ArcaneMP", "data"), Path.Combine(@"C:\Servers\ArcaneMP", "resources")],
            saveDirs);

        var logPaths = _game.GetLogFilePaths(profile);
        Assert.Equal([Path.Combine(@"C:\Servers\ArcaneMP", "logs")], logPaths);
    }

    [Fact]
    public void DiagnosticsExportService_RedactsArcaneMpServerTokenAndMysqlCredentials()
    {
        var profile = new ServerProfile
        {
            Name = "ArcaneMP Live",
            GameId = "arcanemp",
            ServerPassword = "JoinSecretPassword",
            ServerToken = "ARCANE_SECRET_TOKEN_XYZ"
        };

        var sanitizedProfile = DiagnosticsExportService.SanitizeProfile(profile);
        Assert.Equal("***REDACTED***", sanitizedProfile.ServerPassword);
        Assert.Equal("***REDACTED***", sanitizedProfile.ServerToken);

        const string hmpMysqlJson = """
        {
          "host": "127.0.0.1",
          "port": 3306,
          "user": "arcanemp",
          "password": "SuperSecretMysqlPassword!",
          "database": "arcanemp_db",
          "server-token": "ARCANE_JSON_TOKEN_987"
        }
        """;

        var sanitizedText = DiagnosticsExportService.SanitizeText(hmpMysqlJson);
        Assert.DoesNotContain("SuperSecretMysqlPassword!", sanitizedText);
        Assert.DoesNotContain("ARCANE_JSON_TOKEN_987", sanitizedText);
        Assert.Contains("***REDACTED***", sanitizedText);
    }
}
