namespace Loupedeck.HomeAssistantPlugin;

using System.Diagnostics;

// Home Assistant entities as live keys. Loaded by the Logi Plugin Service;
// wires the tiles to the service and keeps one connection to Home Assistant.
public class HomeAssistantPlugin : Plugin
{
    private const string PluginName = "HomeAssistant";
    private const int ConfigPollMs = 2000;

    private readonly object _gate = new();
    private readonly Dictionary<string, (string Image, string Text)> _shown = [];
    private string _configPath = string.Empty;
    private Store? _store;
    private IReadOnlyList<Tile> _tiles = [];
    private Dictionary<string, HaKey> _keys = [];
    private HaClient? _client;
    private Timer? _configTimer;

    public override bool UsesApplicationApiOnly => true;

    public override bool HasNoApplication => true;

    public override void Load()
    {
        Logger.InfoSink = message => this.Log.Info(message);
        Logger.WarnSink = message => this.Log.Warning(message);
        Logger.ErrorSink = message => this.Log.Error(message);

        this._configPath = Config.DefaultPath;
        var source = new ConfigSource(this._configPath, this.OnConfigChange);
        var store = this._store = new Store(source.Current());
        Logger.Info($"Home Assistant starting; config: {this._configPath}; url: {store.Config.Url ?? "unset"}");

        // Options+ looks for a key's icon and picker symbol by action name, so
        // the files for the configured entities are written before the keys register.
        var packageDir = PackageDirectory();
        try
        {
            Assets.Write(packageDir, store.Config.Entities);
        }
        catch (Exception ex)
        {
            Logger.Warn($"could not write key icons into {packageDir}: {ex.Message}");
        }

        lock (this._shown)
        {
            this._shown.Clear();
        }

        this._tiles = Tile.CreateAll(store);
        this._keys = [];
        foreach (var tile in this._tiles)
        {
            var key = new HaKey(tile);
            if (this.AddDynamicAction(key))
            {
                this._keys[tile.Name] = key;
            }
            else
            {
                Logger.Warn($"key '{tile.Name}' could not be registered");
            }
        }

        store.Repaint = name =>
        {
            if (this._keys.TryGetValue(name, out var key))
            {
                key.Repaint();
            }
        };
        Logger.Info($"{this._keys.Count} keys registered");

        this.Connect(store.Config);

        // Poll the config file's modification time; cheap, and it also catches
        // editors that replace the file rather than write into it.
        this._configTimer = new Timer(
            _ =>
            {
                try
                {
                    source.Current();
                }
                catch (Exception ex)
                {
                    Logger.Warn($"could not read config: {ex.Message}");
                }
            },
            null,
            ConfigPollMs,
            ConfigPollMs);
    }

    public override void Unload()
    {
        this._configTimer?.Dispose();
        this._configTimer = null;
        lock (this._gate)
        {
            this._client?.Stop();
            this._client = null;
        }
    }

    // The package folder: the plugin assembly sits in its bin/ subfolder.
    private static string PackageDirectory()
    {
        var assembly = Path.GetDirectoryName(typeof(HomeAssistantPlugin).Assembly.Location);
        return string.IsNullOrEmpty(assembly) ? AppContext.BaseDirectory : Path.GetFullPath(Path.Combine(assembly, ".."));
    }

    // Asks the Plugin Service to unload and load this plugin again.
    private static void RequestReload(string reason)
    {
        Logger.Info(reason);
        try
        {
            using var process = Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { $"loupedeck://plugin/{PluginName}/reload" }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Logger.Warn($"could not request a plugin reload: {ex.Message}");
        }
    }

    private void Connect(Config config)
    {
        var store = this._store!;
        lock (this._gate)
        {
            this._client?.Stop();
            this._client = null;
            if (config.Url == null || config.Token == null)
            {
                store.Status = ConnectionStatus.Unconfigured;
                store.Caller = null;
                Logger.Warn($"no Home Assistant {(config.Url == null ? "url" : "token")} in {this._configPath}; keys stay offline");
            }
            else
            {
                HaClient? next = null;
                try
                {
                    next = new HaClient(config.Url, config.Token, this.Handlers(store, () => next), config.ReconnectMs);
                }
                catch (UriFormatException ex)
                {
                    store.Status = ConnectionStatus.Unconfigured;
                    store.Caller = null;
                    Logger.Error($"the url in {this._configPath} is not a URL: {ex.Message}");
                }

                if (next != null)
                {
                    store.Status = ConnectionStatus.Connecting;
                    this._client = next;
                    store.Caller = next;
                    next.Start();
                }
            }
        }

        this.Repaint();
    }

    // `current` yields the client these handlers belong to; events from a
    // client that has since been replaced are ignored.
    private ClientHandlers Handlers(Store store, Func<HaClient?> current)
    {
        bool Stale() => !ReferenceEquals(this._client, current());
        return new ClientHandlers
        {
            OnStates = states =>
            {
                if (!Stale())
                {
                    store.SetStates(states);
                }
            },
            OnStateChanged = change =>
            {
                if (!Stale() && store.ApplyChange(change))
                {
                    var name = Tile.EntityActionName(change.EntityId);
                    this.Repaint(this._tiles.Where(tile => tile.Name == name));
                }
            },
            OnReady = version =>
            {
                if (Stale())
                {
                    return;
                }

                store.Status = ConnectionStatus.Connected;
                store.HaVersion = version;
                Logger.Info($"subscribed to Home Assistant {version} at {current()?.Url}");
                this.Repaint();
            },
            OnAuthInvalid = message =>
            {
                if (Stale())
                {
                    return;
                }

                store.Status = ConnectionStatus.Auth;
                Logger.Error($"Home Assistant rejected the token: {message}. Create a long-lived access token under Profile > Security and put it in {this._configPath}");
                this.Repaint();
            },
            OnDisconnect = reason =>
            {
                if (Stale())
                {
                    return;
                }

                if (store.Status != ConnectionStatus.Auth)
                {
                    store.Status = ConnectionStatus.Offline;
                }

                Logger.Warn($"Home Assistant connection lost: {reason}; reconnecting");
                this.Repaint();
            },
        };
    }

    private void OnConfigChange(Config next, Config previous)
    {
        var store = this._store!;
        store.Config = next;
        if (next.Url != previous.Url || next.Token != previous.Token || next.ReconnectMs != previous.ReconnectMs)
        {
            this.Connect(next);
        }
        else if (this._client is { Ready: true } client)
        {
            // New entities need their current state: the cheapest way is a
            // fresh get_states, which a reconnect gives us.
            client.Reconnect();
        }

        if (Config.KeysChanged(next, previous))
        {
            RequestReload("entity config changed; reloading the plugin so Options+ shows the new names");
        }

        this.Repaint();
    }

    // Repaints only the tiles whose face or text differs from what was last shown.
    private void Repaint(IEnumerable<Tile>? subset = null)
    {
        foreach (var tile in subset ?? this._tiles)
        {
            (string Image, string Text) now;
            try
            {
                now = (tile.Image(), tile.Text());
            }
            catch (Exception ex)
            {
                Logger.Error($"tile '{tile.Name}' could not be rendered: {ex.Message}");
                continue;
            }

            bool changed;
            lock (this._shown)
            {
                changed = !this._shown.TryGetValue(tile.Name, out var before) || before != now;
                this._shown[tile.Name] = now;
            }

            if (changed)
            {
                this._store?.Repaint?.Invoke(tile.Name);
            }
        }
    }
}
