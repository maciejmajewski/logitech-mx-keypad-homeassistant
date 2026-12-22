namespace Loupedeck.HomeAssistantPlugin;

// Shared between keys: the entity states, the connection and the config.
internal sealed class Store
{
    private readonly object _gate = new();
    private readonly Dictionary<string, EntityState> _states = [];
    private Task _queue = Task.CompletedTask;
    private volatile Config _config;
    private volatile ICaller? _caller;
    private volatile string _haVersion = string.Empty;
    private volatile int _status = (int)ConnectionStatus.Unconfigured;

    public Store(Config config) => this._config = config;

    public Config Config
    {
        get => this._config;
        set => this._config = value;
    }

    public ICaller? Caller
    {
        get => this._caller;
        set => this._caller = value;
    }

    public ConnectionStatus Status
    {
        get => (ConnectionStatus)this._status;
        set => this._status = (int)value;
    }

    public string HaVersion
    {
        get => this._haVersion;
        set => this._haVersion = value;
    }

    // Set by the plugin: asks the service to fetch a key's face and text again now.
    public Action<string>? Repaint { get; set; }

    public bool Online => this.Status == ConnectionStatus.Connected;

    public EntitySpec? Spec(string entityId) => this.Config.Entities.FirstOrDefault(e => e.Entity == entityId);

    public EntityState? State(string entityId)
    {
        lock (this._gate)
        {
            return this._states.GetValueOrDefault(entityId);
        }
    }

    // Keeps only the configured entities; the rest of a get_states is noise.
    public void SetStates(IEnumerable<EntityState> all)
    {
        var wanted = this.Config.Entities.Select(e => e.Entity).ToHashSet();
        List<string> unknown;
        lock (this._gate)
        {
            this._states.Clear();
            foreach (var state in all)
            {
                if (wanted.Contains(state.EntityId))
                {
                    this._states[state.EntityId] = state;
                }
            }

            unknown = wanted.Where(id => !this._states.ContainsKey(id)).ToList();
        }

        foreach (var id in unknown)
        {
            Logger.Warn($"entity {id} is configured but Home Assistant does not know it");
        }
    }

    // Applies one state_changed event; returns whether a configured entity changed.
    public bool ApplyChange(StateChanged change)
    {
        if (this.Spec(change.EntityId) == null)
        {
            return false;
        }

        lock (this._gate)
        {
            if (change.NewState != null)
            {
                var before = this._states.GetValueOrDefault(change.EntityId);
                this._states[change.EntityId] = change.NewState;
                if (before?.State != change.NewState.State)
                {
                    Logger.Info($"{change.EntityId}: {before?.State ?? "new"} -> {change.NewState.State}");
                }
            }
            else
            {
                this._states.Remove(change.EntityId);
                Logger.Info($"{change.EntityId}: removed from Home Assistant");
            }
        }

        return true;
    }

    // Presses run one at a time so rapid taps see the state left by the previous one.
    public Task Enqueue(Func<Task> task)
    {
        async Task Run(Task previous)
        {
            await previous.ConfigureAwait(false);
            try
            {
                await task().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.Error($"key action failed: {ex.Message}");
            }
        }

        lock (this._gate)
        {
            return this._queue = Run(this._queue);
        }
    }
}

// A key: a face (image and text) and a reaction to a press.
internal abstract class Tile
{
    public const string GroupStatus = "Home Assistant status";

    protected Tile(Store store) => this.Store = store;

    // Action name: identifies the key in saved profiles and names its icon files.
    public abstract string Name { get; }

    // What the Options+ action picker shows. Reported once, when the plugin loads.
    public abstract string DisplayName { get; }

    public abstract string Description { get; }

    public abstract string GroupName { get; }

    protected Store Store { get; }

    // Action name for an entity: "light.the_office_c1" -> "ha_light__the_office_c1".
    // Profiles reference keys by this name, so a key survives reordering the
    // config and only disappears when its entity is removed.
    public static string EntityActionName(string entityId)
    {
        var dot = entityId.IndexOf('.');
        return dot < 0 ? $"ha_{entityId}" : $"ha_{entityId[..dot]}__{entityId[(dot + 1)..]}";
    }

    // Keys are grouped by domain in the Options+ picker: "Home Assistant lights",
    // "Home Assistant switches", and so on.
    public static string GroupFor(string entityId)
    {
        var domain = Icons.DomainOf(entityId).Replace('_', ' ');
        var plural = domain.EndsWith('s') ? domain
            : domain.EndsWith("ch", StringComparison.Ordinal) || domain.EndsWith("sh", StringComparison.Ordinal) || domain.EndsWith('x') ? domain + "es"
            : domain + "s";
        return $"Home Assistant {plural}";
    }

    public static IReadOnlyList<Tile> CreateAll(Store store) =>
        [.. store.Config.Entities.Select(spec => new EntityTile(store, spec)), new ConnectionTile(store)];

    // Base64 PNG.
    public abstract string Image();

    public abstract string Text();

    // Completes when the press has been carried out.
    public abstract Task Press();
}

// One key per configured entity: the face follows its state, a press calls
// the toggle (or run) service for it.
internal sealed class EntityTile : Tile
{
    private const int FlashMs = 250;
    private long _flashUntil;

    // The display name and description are what the Options+ action picker
    // shows; they are reported once at startup, so they come from the config
    // loaded before registration. The key face and label stay live.
    public EntityTile(Store store, EntitySpec spec)
        : base(store)
    {
        this.Entity = spec.Entity;
        this.Name = EntityActionName(spec.Entity);
        this.GroupName = GroupFor(spec.Entity);
        this.DisplayName = spec.Label ?? Faces.ObjectName(spec.Entity);
        this.Description = $"{(spec.Service != null ? $"Call {spec.Service} on" : "Toggle")} {spec.Entity}; the key shows its current state";
    }

    public string Entity { get; }

    public override string Name { get; }

    public override string DisplayName { get; }

    public override string Description { get; }

    public override string GroupName { get; }

    public Face Face()
    {
        var spec = this.Store.Spec(this.Entity);
        return spec == null ? Faces.UnsetFace : Faces.FaceFor(spec, this.Store.State(spec.Entity), this.Store.Online);
    }

    public override string Image() => Tiles.FaceImage(this.Face(), Clock.NowMs() < Interlocked.Read(ref this._flashUntil));

    public override string Text()
    {
        var spec = this.Store.Spec(this.Entity);
        if (spec == null)
        {
            return Tiles.Blank;
        }

        if (!this.Store.Online)
        {
            return Tiles.LabelText(this.Store.Status == ConnectionStatus.Auth ? "bad token" : "HA offline");
        }

        return Tiles.LabelText(Faces.LabelFor(spec, this.Store.State(spec.Entity)));
    }

    public override Task Press()
    {
        var spec = this.Store.Spec(this.Entity);
        var caller = this.Store.Caller;
        if (spec == null)
        {
            Logger.Info($"{this.Entity} pressed but it is no longer in the config; nothing sent");
            return Task.CompletedTask;
        }

        if (caller == null || !this.Store.Online)
        {
            Logger.Info($"{spec.Entity} pressed while not connected to Home Assistant; nothing sent");
            return Task.CompletedTask;
        }

        var call = Faces.ServiceFor(spec, this.Store.State(spec.Entity));
        var data = call.Data is { } json && json.EnumerateObject().Any() ? " " + json.GetRawText() : string.Empty;
        Logger.Info($"{spec.Entity}: {call.Domain}.{call.Service}{data}");
        this.Flash();
        return this.Store.Enqueue(() => caller.CallService(call.Domain, call.Service, spec.Entity, call.Data));
    }

    // Brief white-out so a press on a stateless key (scene, script) is visible.
    private void Flash()
    {
        Interlocked.Exchange(ref this._flashUntil, Clock.NowMs() + FlashMs);
        this.Store.Repaint?.Invoke(this.Name);
        _ = Task.Delay(FlashMs + 10).ContinueWith(
            _ =>
            {
                Interlocked.Exchange(ref this._flashUntil, 0);
                this.Store.Repaint?.Invoke(this.Name);
            },
            TaskScheduler.Default);
    }
}

// Connection key: shows whether the plugin is subscribed to Home Assistant.
// Press: reconnect now.
internal sealed class ConnectionTile : Tile
{
    public const string ActionName = "ha_connection";

    public ConnectionTile(Store store)
        : base(store)
    {
    }

    public override string Name => ActionName;

    public override string DisplayName => "Home Assistant connection";

    public override string Description => "Green while subscribed to Home Assistant, red when the token is rejected, grey while down; press to reconnect";

    public override string GroupName => GroupStatus;

    public override string Image()
    {
        var status = this.Store.Status;
        return Tiles.ConnectionImage(status, status switch
        {
            ConnectionStatus.Connected => "ONLINE",
            ConnectionStatus.Auth => "TOKEN",
            ConnectionStatus.Connecting => "WAIT",
            ConnectionStatus.Unconfigured => "CONFIG",
            _ => "OFFLINE",
        });
    }

    public override string Text() => Tiles.LabelText(this.Store.Status switch
    {
        ConnectionStatus.Connected => this.Store.HaVersion.Length > 0 ? $"HA {this.Store.HaVersion}" : "online",
        ConnectionStatus.Auth => "bad token",
        ConnectionStatus.Connecting => "connecting",
        ConnectionStatus.Unconfigured => "no config",
        _ => "offline",
    });

    public override Task Press()
    {
        if (this.Store.Caller is not { } caller)
        {
            Logger.Info("Connection key pressed but no Home Assistant URL/token is configured");
            return Task.CompletedTask;
        }

        Logger.Info("Connection key pressed: reconnecting to Home Assistant");
        caller.Reconnect();
        return Task.CompletedTask;
    }
}
