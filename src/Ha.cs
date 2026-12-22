namespace Loupedeck.HomeAssistantPlugin;

using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

// Home Assistant WebSocket API client.
//
// One socket per plugin: authenticate with the long-lived token, fetch the
// current states, subscribe to `state_changed` and keep the connection alive
// with pings. Everything about the protocol lives in `HaSession`, which only
// knows how to send and receive text frames, so tests drive it without a
// socket; `HaClient` adds the real socket and reconnection.
//
// Protocol: https://developers.home-assistant.io/docs/api/websocket/
internal sealed record EntityState(string EntityId, string State, JsonElement? Attributes = null)
{
    public static EntityState? Parse(JsonElement? json) =>
        json.Prop("entity_id").AsString() is { } id && json.Prop("state").AsString() is { } state
            ? new EntityState(id, state, json.Prop("attributes"))
            : null;
}

// One `state_changed` event; `NewState` is null when the entity was removed.
internal sealed record StateChanged(string EntityId, EntityState? NewState);

internal class SessionHandlers
{
    // All states after (re)connecting, before any event.
    public Action<IReadOnlyList<EntityState>> OnStates { get; init; } = _ => { };

    public Action<StateChanged> OnStateChanged { get; init; } = _ => { };

    // The session is authenticated and subscribed; the argument is the Home Assistant version.
    public Action<string> OnReady { get; init; } = _ => { };

    // The token was rejected; the caller should not retry quickly.
    public Action<string> OnAuthInvalid { get; init; } = _ => { };
}

internal sealed class ClientHandlers : SessionHandlers
{
    // Fires when the socket is lost (after having been up or while connecting).
    public Action<string> OnDisconnect { get; init; } = _ => { };
}

internal sealed class HaException : Exception
{
    public HaException(string code, string message)
        : base(message) => this.Code = code;

    public string Code { get; }
}

internal sealed class HaSession
{
    private readonly Action<string> _send;
    private readonly string _token;
    private readonly SessionHandlers _handlers;
    private readonly int _timeoutMs;
    private readonly object _gate = new();
    private readonly Dictionary<int, TaskCompletionSource<JsonElement?>> _pending = [];
    private int _nextId = 1;
    private int? _subscriptionId;
    private string _version = string.Empty;
    private volatile bool _ready;

    public HaSession(Action<string> send, string token, SessionHandlers handlers, int timeoutMs = 10_000)
    {
        this._send = send;
        this._token = token;
        this._handlers = handlers;
        this._timeoutMs = timeoutMs;
    }

    public bool Ready => this._ready;

    // Feed every text frame from the socket here.
    public void Receive(string text)
    {
        if (Json.Parse(text) is not { } msg)
        {
            Logger.Warn($"Home Assistant sent a non-JSON frame: {(text.Length > 80 ? text[..80] : text)}");
            return;
        }

        var id = msg.Num("id") is { } number ? (int)number : -1;
        switch (msg.Str("type"))
        {
            case "auth_required":
                this._version = msg.Str("ha_version") ?? string.Empty;
                this._send(Message(w => w.WriteString("access_token", this._token), "auth"));
                return;
            case "auth_ok":
                this._version = msg.Str("ha_version") is { Length: > 0 } version ? version : this._version;
                _ = this.Bootstrap();
                return;
            case "auth_invalid":
                this._handlers.OnAuthInvalid(msg.Str("message") ?? "invalid authentication");
                return;
            case "result":
                if (this.Take(id) is { } result)
                {
                    if (msg.Bool("success"))
                    {
                        result.TrySetResult(msg.Prop("result"));
                    }
                    else
                    {
                        var error = msg.Prop("error");
                        result.TrySetException(new HaException(error.Prop("code").AsString() ?? "failed", error.Prop("message").AsString() ?? "Home Assistant reported failure"));
                    }
                }

                return;
            case "event":
                var payload = msg.Prop("event");
                if (id == this._subscriptionId && payload.Prop("event_type").AsString() == "state_changed"
                    && payload.Prop("data") is { } data && data.Str("entity_id") is { } entityId)
                {
                    this._handlers.OnStateChanged(new StateChanged(entityId, EntityState.Parse(data.Prop("new_state"))));
                }

                return;
            case "pong":
                this.Take(id)?.TrySetResult(null);
                return;
        }
    }

    public Task<JsonElement?> CallService(string domain, string service, string entityId, JsonElement? data = null) =>
        this.Command("call_service", w =>
        {
            w.WriteString("domain", domain);
            w.WriteString("service", service);
            w.WritePropertyName("service_data");
            if (data?.ValueKind == JsonValueKind.Object)
            {
                data.Value.WriteTo(w);
            }
            else
            {
                w.WriteStartObject();
                w.WriteEndObject();
            }

            w.WriteStartObject("target");
            w.WriteString("entity_id", entityId);
            w.WriteEndObject();
        }).Task;

    public Task Ping() => this.Command("ping").Task;

    // Fails every outstanding command; called when the socket drops.
    public void Close(string reason)
    {
        this._ready = false;
        List<TaskCompletionSource<JsonElement?>> pending;
        lock (this._gate)
        {
            pending = [.. this._pending.Values];
            this._pending.Clear();
        }

        foreach (var command in pending)
        {
            command.TrySetException(new HaException("disconnected", reason));
        }
    }

    private static string Message(Action<Utf8JsonWriter>? fields, string type, int? id = null)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (id != null)
            {
                writer.WriteNumber("id", id.Value);
            }

            writer.WriteString("type", type);
            fields?.Invoke(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // Sends a command; the task completes with its result. Home Assistant
    // requires ids to arrive in increasing order, so the id is taken and the
    // frame handed over under one lock.
    private (int Id, Task<JsonElement?> Task) Command(string type, Action<Utf8JsonWriter>? fields = null)
    {
        var pending = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock (this._gate)
        {
            id = this._nextId++;
            this._pending[id] = pending;
            this._send(Message(fields, type, id));
        }

        _ = Task.Delay(this._timeoutMs).ContinueWith(
            _ =>
            {
                if (this.Take(id) is { } late)
                {
                    late.TrySetException(new HaException("timeout", $"Home Assistant did not answer {type} within {this._timeoutMs}ms"));
                }
            },
            TaskScheduler.Default);
        return (id, pending.Task);
    }

    private TaskCompletionSource<JsonElement?>? Take(int id)
    {
        lock (this._gate)
        {
            return this._pending.Remove(id, out var pending) ? pending : null;
        }
    }

    private async Task Bootstrap()
    {
        try
        {
            var states = await this.Command("get_states").Task.ConfigureAwait(false);
            this._handlers.OnStates(states.Items().Select(item => EntityState.Parse(item)).OfType<EntityState>().ToList());
            var (id, subscribed) = this.Command("subscribe_events", w => w.WriteString("event_type", "state_changed"));
            await subscribed.ConfigureAwait(false);
            this._subscriptionId = id;
            this._ready = true;
            this._handlers.OnReady(this._version);
        }
        catch (Exception ex)
        {
            Logger.Error($"Home Assistant session setup failed: {ex.Message}");
        }
    }
}

// What the keys need from the connection.
internal interface ICaller
{
    Task CallService(string domain, string service, string entityId, JsonElement? data = null);

    void Reconnect();
}

// Owns the socket: connects, hands frames to the session, pings, reconnects.
internal sealed class HaClient : ICaller, IDisposable
{
    private const int ConnectTimeoutMs = 10_000;

    private readonly string _token;
    private readonly ClientHandlers _handlers;
    private readonly int _reconnectMs;
    private readonly int _pingMs;
    private readonly object _gate = new();
    private Link? _link;
    private Timer? _reconnectTimer;
    private Timer? _pingTimer;
    private bool _stopped = true;
    private int _attempt;

    public HaClient(string url, string token, ClientHandlers handlers, int reconnectMs = 3000, int pingMs = 30_000)
    {
        this.Url = WebSocketUrl(url);
        this._token = token;
        this._handlers = handlers;
        this._reconnectMs = reconnectMs;
        this._pingMs = pingMs;
    }

    public Uri Url { get; }

    public bool Ready => this.Session?.Ready ?? false;

    private HaSession? Session
    {
        get
        {
            lock (this._gate)
            {
                return this._link?.Session;
            }
        }
    }

    public static Uri WebSocketUrl(string baseUrl)
    {
        var url = new UriBuilder(baseUrl);
        url.Scheme = url.Scheme is "https" or "wss" ? "wss" : "ws";
        url.Path = url.Path.TrimEnd('/') + "/api/websocket";
        url.Query = string.Empty;
        url.Fragment = string.Empty;
        return url.Uri;
    }

    public void Start()
    {
        lock (this._gate)
        {
            this._stopped = false;
        }

        this.Connect();
    }

    public void Stop()
    {
        lock (this._gate)
        {
            this._stopped = true;
            this.ClearTimers();
        }

        this.Teardown("stopped");
    }

    public void Dispose() => this.Stop();

    // Drop the socket and connect again right away.
    public void Reconnect()
    {
        lock (this._gate)
        {
            this.ClearTimers();
        }

        this.Teardown("reconnect requested");
        this.Connect();
    }

    public Task CallService(string domain, string service, string entityId, JsonElement? data = null) =>
        this.Session is { Ready: true } session
            ? session.CallService(domain, service, entityId, data)
            : Task.FromException(new HaException("offline", "not connected to Home Assistant"));

    private void Connect()
    {
        Link link;
        lock (this._gate)
        {
            if (this._stopped || this._link != null)
            {
                return;
            }

            this._attempt += 1;
            link = this._link = new Link();
        }

        link.Session = new HaSession(link.Send, this._token, new SessionHandlers
        {
            OnStates = states => this._handlers.OnStates(states),
            OnStateChanged = change => this._handlers.OnStateChanged(change),
            OnReady = version =>
            {
                lock (this._gate)
                {
                    if (this._link != link)
                    {
                        return;
                    }

                    this._attempt = 0;
                    this._pingTimer?.Dispose();
                    this._pingTimer = new Timer(_ => this.PingOnce(), null, this._pingMs, this._pingMs);
                }

                this._handlers.OnReady(version);
            },
            OnAuthInvalid = message =>
            {
                // No automatic retry: Home Assistant counts failed logins per
                // IP and can ban the address. The plugin reconnects when the
                // config changes or the connection key is pressed.
                this._handlers.OnAuthInvalid(message);
                this.Teardown("auth invalid");
            },
        });
        _ = Task.Run(() => this.Run(link));
    }

    // One connection, from the handshake until the socket ends.
    private async Task Run(Link link)
    {
        string why;
        var connected = false;
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(link.Cancel.Token))
            {
                timeout.CancelAfter(ConnectTimeoutMs);
                await link.Socket.ConnectAsync(this.Url, timeout.Token).ConfigureAwait(false);
            }

            connected = true;
            _ = link.PumpOutgoing();
            var buffer = new byte[16 * 1024];
            using var frame = new MemoryStream();
            while (true)
            {
                var received = await link.Socket.ReceiveAsync(buffer.AsMemory(), link.Cancel.Token).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    var description = link.Socket.CloseStatusDescription;
                    why = $"socket closed ({(int?)link.Socket.CloseStatus ?? 1005}{(string.IsNullOrEmpty(description) ? string.Empty : " " + description)})";
                    break;
                }

                frame.Write(buffer, 0, received.Count);
                if (!received.EndOfMessage)
                {
                    continue;
                }

                var text = Encoding.UTF8.GetString(frame.GetBuffer(), 0, (int)frame.Length);
                frame.SetLength(0);
                link.Session!.Receive(text);
            }
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? "timed out" : Innermost(ex).Message;
            why = connected ? $"socket closed ({message})" : $"cannot open {this.Url}: {message}";
        }

        if (!this.Owns(link))
        {
            // Torn down on purpose (stop, reconnect, rejected token).
            link.Dispose();
            return;
        }

        this.Teardown(why);
        this.ScheduleReconnect(why);
    }

    private bool Owns(Link link)
    {
        lock (this._gate)
        {
            return this._link == link;
        }
    }

    private void PingOnce()
    {
        if (this.Session is not { Ready: true } session)
        {
            return;
        }

        session.Ping().ContinueWith(
            ping =>
            {
                // A ping that failed because the socket went away has been dealt with already.
                if (ping.Exception != null && this.Session == session)
                {
                    Logger.Warn($"Home Assistant ping failed: {Innermost(ping.Exception).Message}; reconnecting");
                    this.Reconnect();
                }
            },
            TaskScheduler.Default);
    }

    private void ScheduleReconnect(string reason)
    {
        lock (this._gate)
        {
            if (this._stopped || this._reconnectTimer != null)
            {
                return;
            }

            // 1x, 2x, 4x ... the base delay, capped at 30 s.
            var delay = (int)Math.Min(this._reconnectMs * Math.Pow(2, Math.Max(0, this._attempt - 1)), 30_000);
            this._reconnectTimer = new Timer(
                _ =>
                {
                    lock (this._gate)
                    {
                        this._reconnectTimer?.Dispose();
                        this._reconnectTimer = null;
                    }

                    this.Connect();
                },
                null,
                delay,
                Timeout.Infinite);
        }

        this._handlers.OnDisconnect(reason);
    }

    // Call with the gate held.
    private void ClearTimers()
    {
        this._reconnectTimer?.Dispose();
        this._reconnectTimer = null;
        this._pingTimer?.Dispose();
        this._pingTimer = null;
    }

    private void Teardown(string reason)
    {
        Link? link;
        lock (this._gate)
        {
            this._pingTimer?.Dispose();
            this._pingTimer = null;
            link = this._link;
            this._link = null;
        }

        if (link != null)
        {
            link.Session?.Close(reason);
            link.Dispose();
        }
    }

    private static Exception Innermost(Exception ex)
    {
        while (ex.InnerException != null)
        {
            ex = ex.InnerException;
        }

        return ex;
    }

    // A socket with its session and its queue of outgoing frames. Frames are
    // written by one loop, in the order the session produced them.
    private sealed class Link : IDisposable
    {
        private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        private int _disposed;

        public ClientWebSocket Socket { get; } = new();

        public CancellationTokenSource Cancel { get; } = new();

        public HaSession? Session { get; set; }

        public void Send(string text) => this._outgoing.Writer.TryWrite(text);

        public async Task PumpOutgoing()
        {
            try
            {
                await foreach (var text in this._outgoing.Reader.ReadAllAsync(this.Cancel.Token).ConfigureAwait(false))
                {
                    await this.Socket.SendAsync(Encoding.UTF8.GetBytes(text).AsMemory(), WebSocketMessageType.Text, true, this.Cancel.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // The receive loop sees the same failure and reports it.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref this._disposed, 1) != 0)
            {
                return;
            }

            this._outgoing.Writer.TryComplete();
            try
            {
                this.Cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // already gone
            }

            this.Socket.Abort();
            this.Socket.Dispose();
        }
    }
}
