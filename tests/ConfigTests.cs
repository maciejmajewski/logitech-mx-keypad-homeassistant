namespace Loupedeck.HomeAssistantPlugin.Tests;

public class ConfigTests
{
    [Fact]
    public void EntitiesAcceptObjectsAndBareIdsDropMalformedAndDuplicateOnesAndCapTheCount()
    {
        Assert.Empty(Config.NormalizeEntities(null));
        Assert.Empty(Config.NormalizeEntities(J.Parse("\"light.k\"")));
        var specs = Config.NormalizeEntities(J.Parse("""
            [
              { "entity": "Light.Kitchen", "label": " Kitchen ", "icon": "mdi:ceiling-light", "service": "light.turn_on", "data": { "brightness": 10 } },
              "switch.desk",
              { "entity": "not an id" },
              { "entity": "light.x", "service": "bogus", "data": [1] },
              { "label": "no entity" },
              42,
              null,
              { "entity": "light.kitchen", "label": "Duplicate" }
            ]
            """));
        Assert.Equal(["light.kitchen", "switch.desk", "light.x"], specs.Select(s => s.Entity));
        Assert.Equal("Kitchen", specs[0].Label);
        Assert.Equal("mdi:ceiling-light", specs[0].Icon);
        Assert.Equal("light.turn_on", specs[0].Service);
        Assert.Equal(10, specs[0].Data!.Value.GetProperty("brightness").GetInt32());
        Assert.Equal(new EntitySpec("switch.desk"), specs[1]);
        Assert.Equal(new EntitySpec("light.x"), specs[2]);

        var many = "[" + string.Join(",", Enumerable.Range(0, 100).Select(i => $"\"light.l{i}\"")) + "]";
        Assert.Equal(Config.MaxEntities, Config.NormalizeEntities(J.Parse(many)).Count);
    }

    [Fact]
    public void ConnectionSettingsComeFromTheFileThenTheEnvironment()
    {
        var fromFile = J.Config("""{ "url": "https://ha.example/", "token": "abc", "reconnectMs": 100 }""");
        Assert.Equal("https://ha.example/", fromFile.Url);
        Assert.Equal("abc", fromFile.Token);
        Assert.Equal(3000, fromFile.ReconnectMs); // too small a reconnect falls back to the default

        var env = new Dictionary<string, string> { ["HOME_ASSISTANT_URL"] = "http://env:8123", ["HOME_ASSISTANT_TOKEN"] = "env-token" };
        var fromEnv = Config.Normalize(J.Parse("{}"), env.GetValueOrDefault);
        Assert.Equal("http://env:8123", fromEnv.Url);
        Assert.Equal("env-token", fromEnv.Token);
        Assert.Equal("abc", Config.Normalize(J.Parse("""{ "token": "abc" }"""), env.GetValueOrDefault).Token);

        Assert.Equal(5000, J.Config("""{ "reconnectMs": 5000 }""").ReconnectMs);
        Assert.Null(J.Config("""{ "token": "PASTE_YOUR_LONG_LIVED_ACCESS_TOKEN_HERE" }""").Token); // the placeholder is not a token
        Assert.Equal(Config.Empty.ReconnectMs, Config.Normalize(null).ReconnectMs);
        Assert.Empty(Config.Normalize(null).Entities);
    }

    [Fact]
    public void TokenFileIsReadWhenNoTokenIsGiven()
    {
        var dir = J.TempDir();
        var file = Path.Combine(dir, "token");
        File.WriteAllText(file, "file-token\n");
        var path = System.Text.Json.JsonSerializer.Serialize(file);
        Assert.Equal("file-token", J.Config($$"""{ "tokenFile": {{path}} }""").Token);
        Assert.Equal("inline", J.Config($$"""{ "token": "inline", "tokenFile": {{path}} }""").Token);
        Assert.Null(J.Config($$"""{ "tokenFile": {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(dir, "missing"))}} }""").Token);
    }

    [Fact]
    public void ABrokenFileIsIgnored()
    {
        var path = Path.Combine(J.TempDir(), "config.json");
        File.WriteAllText(path, "{ not json");
        Assert.Empty(Config.Load(path).Entities);
        File.WriteAllText(path, "[1, 2]");
        Assert.Empty(Config.Load(path).Entities);
    }

    [Fact]
    public void ConfigSourceRereadsTheFileOnlyWhenItChangesAndReportsChangesAfterTheFirstLoad()
    {
        var path = Path.Combine(J.TempDir(), "config.json");
        var changes = new List<string>();
        var source = new ConfigSource(path, (next, previous) => changes.Add($"{string.Join(",", previous.Entities.Select(e => e.Entity))}>{string.Join(",", next.Entities.Select(e => e.Entity))}"));
        Assert.Same(Config.Empty, source.Current()); // no file: empty
        var t0 = new DateTime(2023, 11, 14, 22, 13, 20, DateTimeKind.Utc);

        File.WriteAllText(path, """{ "entities": ["light.a"] }""");
        File.SetLastWriteTimeUtc(path, t0);
        Assert.Equal(["light.a"], source.Current().Entities.Select(e => e.Entity));

        File.WriteAllText(path, """{ "entities": ["light.b"] }""");
        File.SetLastWriteTimeUtc(path, t0); // same time: cached
        Assert.Equal(["light.a"], source.Current().Entities.Select(e => e.Entity));

        File.SetLastWriteTimeUtc(path, t0.AddSeconds(1));
        Assert.Equal(["light.b"], source.Current().Entities.Select(e => e.Entity));
        Assert.Equal([">light.a", "light.a>light.b"], changes);
    }

    [Fact]
    public void TheKeySetChangesWhenAnEntityIsAddedRemovedOrRelabelledNotWhenReordered()
    {
        var a = J.Config("""{ "entities": [{ "entity": "light.a", "label": "A" }, "light.b"] }""");
        Assert.False(Config.KeysChanged(a, J.Config("""{ "entities": [{ "entity": "light.a", "label": "A" }, "light.b"], "token": "x" }""")));
        Assert.False(Config.KeysChanged(a, J.Config("""{ "entities": ["light.b", { "entity": "light.a", "label": "A" }] }"""))); // reordered
        Assert.True(Config.KeysChanged(a, J.Config("""{ "entities": [{ "entity": "light.a", "label": "B" }, "light.b"] }"""))); // relabelled
        Assert.True(Config.KeysChanged(a, J.Config("""{ "entities": [{ "entity": "light.a", "label": "A" }] }"""))); // removed
        Assert.True(Config.KeysChanged(a, J.Config("""{ "entities": [{ "entity": "light.a", "label": "A" }, "light.b", "light.c"] }"""))); // added
    }
}
