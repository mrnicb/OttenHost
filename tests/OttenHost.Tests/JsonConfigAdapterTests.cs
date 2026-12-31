using System.Text.Json;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.Config;
using OttenHost.Services.SteamCmd;
using Xunit;

namespace OttenHost.Tests;

public sealed class JsonConfigAdapterTests
{
    private readonly JsonConfigAdapter _adapter = new();

    [Fact]
    public void Parse_FlattensFlatAndNestedKeys_AndFormatsPrimitiveArrays()
    {
        const string json = """
        {
          "host": "0.0.0.0",
          "port": 27015,
          "maxplayers": 32,
          "name": "ArcaneMP Realm",
          "password": "secret",
          "server-token": "tok_abc123",
          "pvp": true,
          "mod": {
            "curseforge": {
              "mods": [12345, 67890]
            }
          }
        }
        """;

        var parsed = _adapter.Parse(json);

        Assert.Equal("0.0.0.0", parsed["host"]);
        Assert.Equal("27015", parsed["port"]);
        Assert.Equal("32", parsed["maxplayers"]);
        Assert.Equal("ArcaneMP Realm", parsed["name"]);
        Assert.Equal("secret", parsed["password"]);
        Assert.Equal("tok_abc123", parsed["server-token"]);
        Assert.Equal("true", parsed["pvp"]);
        Assert.Equal("12345,67890", parsed["mod.curseforge.mods"]);
    }

    [Fact]
    public void ApplyChanges_UpdatesNestedModArray_PreservesUnknownKeysAndTypes()
    {
        const string existing = """
        {
          "host": "0.0.0.0",
          "port": 27015,
          "maxplayers": 16,
          "pvp": false,
          "server-token": "old-token",
          "customBlock": {
            "keepMe": "untouched",
            "threshold": 42
          },
          "mod": {
            "curseforge": {
              "mods": [11111]
            }
          }
        }
        """;

        var updated = _adapter.ApplyChanges(existing, new Dictionary<string, string>
        {
            ["port"] = "27020",
            ["maxplayers"] = "64",
            ["pvp"] = "true",
            ["server-token"] = "999888777",
            ["mod.curseforge.mods"] = "12345, 67890, 54321"
        });

        using var doc = JsonDocument.Parse(updated);
        var root = doc.RootElement;

        Assert.Equal("0.0.0.0", root.GetProperty("host").GetString());
        Assert.Equal(JsonValueKind.Number, root.GetProperty("port").ValueKind);
        Assert.Equal(27020, root.GetProperty("port").GetInt32());
        Assert.Equal(64, root.GetProperty("maxplayers").GetInt32());
        Assert.Equal(JsonValueKind.True, root.GetProperty("pvp").ValueKind);
        Assert.Equal(JsonValueKind.String, root.GetProperty("server-token").ValueKind);
        Assert.Equal("999888777", root.GetProperty("server-token").GetString());

        // Unknown nested keys preserved
        Assert.Equal("untouched", root.GetProperty("customBlock").GetProperty("keepMe").GetString());
        Assert.Equal(42, root.GetProperty("customBlock").GetProperty("threshold").GetInt32());

        // Nested mod array written as JSON numbers
        var mods = root.GetProperty("mod").GetProperty("curseforge").GetProperty("mods");
        Assert.Equal(JsonValueKind.Array, mods.ValueKind);
        Assert.Equal([12345L, 67890L, 54321L], mods.EnumerateArray().Select(e => e.GetInt64()).ToArray());
    }

    [Fact]
    public void ApplyChanges_CreatesMissingNestedObjects_AndHandlesEmptyModArray()
    {
        var updated = _adapter.ApplyChanges("{}", new Dictionary<string, string>
        {
            ["name"] = "Fresh Server",
            ["port"] = "27015",
            ["password"] = "12345",
            ["server-token"] = "000123",
            ["mod.curseforge.mods"] = ""
        });

        using var doc = JsonDocument.Parse(updated);
        var root = doc.RootElement;

        Assert.Equal("Fresh Server", root.GetProperty("name").GetString());
        Assert.Equal(27015, root.GetProperty("port").GetInt32());
        Assert.Equal(JsonValueKind.String, root.GetProperty("password").ValueKind);
        Assert.Equal("12345", root.GetProperty("password").GetString());
        Assert.Equal(JsonValueKind.String, root.GetProperty("server-token").ValueKind);
        Assert.Equal("000123", root.GetProperty("server-token").GetString());

        var mods = root.GetProperty("mod").GetProperty("curseforge").GetProperty("mods");
        Assert.Equal(JsonValueKind.Array, mods.ValueKind);
        Assert.Equal(0, mods.GetArrayLength());
    }

    [Fact]
    public void TryValidate_ValidatesJsonSyntaxAndRootType()
    {
        Assert.True(_adapter.TryValidate("""{"host":"0.0.0.0","port":27015}""", out var okErr));
        Assert.Null(okErr);

        Assert.False(_adapter.TryValidate("", out var emptyErr));
        Assert.False(string.IsNullOrWhiteSpace(emptyErr));

        Assert.False(_adapter.TryValidate("{ invalid json", out var badErr));
        Assert.False(string.IsNullOrWhiteSpace(badErr));

        Assert.False(_adapter.TryValidate("[1, 2, 3]", out var arrErr));
        Assert.False(string.IsNullOrWhiteSpace(arrErr));
    }

    [Fact]
    public void ConfigFileService_ReturnsJsonConfigAdapter_AndStagingProtectsArcaneMpPaths()
    {
        Assert.IsType<JsonConfigAdapter>(ConfigFileService.GetAdapter(ConfigFormat.Json));

        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("server.json"));
        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("hmp-mysql.json"));
        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("data/world.db"));
        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("resources/pack.zip"));
        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("savegame/slot1.dat"));
        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("Zomboid/Server/servertest.ini"));
        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("cfg/server.cfg"));
        Assert.True(SteamCmdStagingService.IsProtectedUserRelativePath("oxide/config/Plugin.json"));
    }

    [Fact]
    public void ProfileConfigSync_MirrorsServerTokenInJsonConfig()
    {
        var profile = new ServerProfile { ServerToken = "initial-token" };
        Assert.Equal("initial-token", ProfileConfigSyncService.ReadValueFromProfile(profile, ProfileMirroredField.ServerToken));
    }
}
