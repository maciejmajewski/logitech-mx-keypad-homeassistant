namespace Loupedeck.HomeAssistantPlugin;

using System.Text.Json;
using System.Text.RegularExpressions;

// One configured key.
internal sealed record EntitySpec(
    string Entity, // Home Assistant entity id, e.g. "light.kitchen"
    string? Label = null, // shown under the key and in the picker; defaults to the friendly name
    string? Icon = null, // glyph override: a glyph name from Icons.cs or an "mdi:" name
    string? Service = null, // service to call on press, "domain.service"; defaults per domain
    JsonElement? Data = null); // extra service data merged into the call

// Config file: Home Assistant connection and the entity keys.
//
// The plugin registers one action per entity listed in `entities`, named
// after the entity id. Changing the file takes effect within a couple of
// seconds; when the list of keys changes the plugin reloads itself once so
// the Options+ picker follows.
internal sealed record Config(
    string? Url, // base URL of Home Assistant, e.g. "https://homeassistant.local:8123"
    string? Token, // long-lived access token (Profile > Security in Home Assistant)
    int ReconnectMs, // delay before reconnecting after a drop
    IReadOnlyList<EntitySpec> Entities)
{
    // Sanity cap on configured entities (one action each).
    public const int MaxEntities = 64;

    // The token the example config ships with; treated as no token at all so
    // the plugin never logs in with it.
    public const string TokenPlaceholder = "PASTE_YOUR_LONG_LIVED_ACCESS_TOKEN_HERE";

    public static readonly Config Empty = new(null, null, 3000, []);

    private static readonly Regex Dotted = new("^[a-z0-9_]+\\.[a-z0-9_]+$", RegexOptions.CultureInvariant);

    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("HOME_ASSISTANT_CONFIG") is { Length: > 0 } path
            ? path
            : Path.Combine(Home, ".config/logitech-options-plus-home-assistant/config.json");

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static Config Load(string path) => Normalize(LoadRaw(path), Environment.GetEnvironmentVariable);

    public static JsonElement? LoadRaw(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Logger.Warn($"config {path} is not valid JSON and is ignored: {ex.Message}");
            return null;
        }
    }

    public static Config Normalize(JsonElement? raw, Func<string, string?>? env = null)
    {
        env ??= _ => null;
        var token = Text(raw.Prop("token")) ?? Text(env("HOME_ASSISTANT_TOKEN"));
        if (token == TokenPlaceholder)
        {
            token = null;
        }

        var tokenFile = Text(raw.Prop("tokenFile"));
        if (token == null && tokenFile != null)
        {
            try
            {
                var expanded = tokenFile == "~" || tokenFile.StartsWith("~/", StringComparison.Ordinal) ? Home + tokenFile[1..] : tokenFile;
                token = Text(File.ReadAllText(expanded));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn($"config: tokenFile {tokenFile} is unreadable: {ex.Message}");
            }
        }

        var reconnect = raw.Prop("reconnectMs").AsNumber() is { } ms && ms >= 500 && ms <= int.MaxValue ? (int)ms : 3000;
        return new Config(
            Text(raw.Prop("url")) ?? Text(env("HOME_ASSISTANT_URL")),
            token,
            reconnect,
            NormalizeEntities(raw.Prop("entities")));
    }

    public static IReadOnlyList<EntitySpec> NormalizeEntities(JsonElement? raw)
    {
        var specs = new List<EntitySpec>();
        var seen = new HashSet<string>();
        foreach (var item in raw.Items())
        {
            // A bare string is just the entity id.
            JsonElement? entity = item.ValueKind == JsonValueKind.String ? item : item.Prop("entity");
            var id = Text(entity)?.ToLowerInvariant();
            if (id == null || !Dotted.IsMatch(id))
            {
                if (entity != null)
                {
                    Logger.Warn($"config: \"{entity.Value}\" is not an entity id (domain.object_id); skipped");
                }

                continue;
            }

            if (!seen.Add(id))
            {
                Logger.Warn($"config: {id} is listed twice; the first entry wins");
                continue;
            }

            var service = Text(item.Prop("service"));
            if (service != null && !Dotted.IsMatch(service))
            {
                Logger.Warn($"config: service \"{service}\" for {id} is not domain.service; ignored");
                service = null;
            }

            var data = item.Prop("data");
            specs.Add(new EntitySpec(
                id,
                Text(item.Prop("label")),
                Text(item.Prop("icon")),
                service,
                data?.ValueKind == JsonValueKind.Object ? data : null));
        }

        if (specs.Count > MaxEntities)
        {
            Logger.Warn($"config: only the first {MaxEntities} entities get keys");
        }

        return specs.Take(MaxEntities).ToList();
    }

    // Whether the set of keys (entity ids and their picker names) differs
    // between two configs. Order does not matter: keys are named after the
    // entity, so a reordered file changes nothing in Options+.
    public static bool KeysChanged(Config a, Config b)
    {
        static string Key(Config c) => string.Join('\n', c.Entities.Select(e => $"{e.Entity}={e.Label}").Order(StringComparer.Ordinal));
        return Key(a) != Key(b);
    }

    private static string? Text(JsonElement? value) => Text(value.AsString());

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

// Re-reads the config only when the file changed. `onChange` fires for every
// change after the first load, with the new and the previous config.
internal sealed class ConfigSource
{
    private readonly string _path;
    private readonly Action<Config, Config>? _onChange;
    private readonly object _gate = new();
    private DateTime? _stamp;
    private bool _loaded;
    private Config _config = Config.Empty;

    public ConfigSource(string path, Action<Config, Config>? onChange = null)
    {
        this._path = path;
        this._onChange = onChange;
    }

    public Config Current()
    {
        Config next;
        Config previous;
        lock (this._gate)
        {
            // Null when there is no file.
            DateTime? stamp = File.Exists(this._path) ? File.GetLastWriteTimeUtc(this._path) : null;
            if (this._loaded && stamp == this._stamp)
            {
                return this._config;
            }

            var first = !this._loaded;
            this._loaded = true;
            this._stamp = stamp;
            previous = this._config;
            next = this._config = stamp == null ? Config.Empty : Config.Load(this._path);
            var names = string.Join(", ", next.Entities.Select(e => e.Label ?? e.Entity));
            Logger.Info($"entity keys: {(names.Length > 0 ? names : "none")}");
            if (first)
            {
                return next;
            }
        }

        this._onChange?.Invoke(next, previous);
        return next;
    }
}
