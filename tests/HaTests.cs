namespace Loupedeck.HomeAssistantPlugin.Tests;

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

public class HaTests
{
    private const string Light = """{"entity_id":"light.k","state":"on","attributes":{}}""";
    private const string LightOff = """{"entity_id":"light.k","state":"off","attributes":{}}""";

    [Fact]
    public void WebSocketUrlFromTheBaseUrl()
    {
        Assert.Equal("wss://homeassistant.example.pl/api/websocket", HaClient.WebSocketUrl("https://homeassistant.example.pl/").AbsoluteUri);
        Assert.Equal("ws://192.168.1.2:8123/api/websocket", HaClient.WebSocketUrl("http://192.168.1.2:8123").AbsoluteUri);
        Assert.Equal("wss://ha.example/prefix/api/websocket", HaClient.WebSocketUrl("https://ha.example/prefix/?x=1#y").AbsoluteUri);
        Assert.Equal("wss://ha.example:8443/api/websocket", HaClient.WebSocketUrl("https://ha.example:8443/").AbsoluteUri);
        Assert.Throws<UriFormatException>(() => HaClient.WebSocketUrl("not a url"));
    }

    [Fact]
    public async Task SessionAuthenticatesFetchesStatesSubscribesRoutesEventsAnswersCommands()
    {
        var sent = new List<string>();
        var log = new List<string>();
        var session = new HaSession(text => Add(sent, text), "tok", Handlers(log), 1000);

        session.Receive("""{"type":"auth_required","ha_version":"2026.9.1"}""");
        Assert.Equal("""{"type":"auth","access_token":"tok"}""", sent[0]);
        session.Receive("""{"type":"auth_ok","ha_version":"2026.9.1"}""");
        Assert.Equal("""{"id":1,"type":"get_states"}""", sent[1]);
        session.Receive($$"""{"id":1,"type":"result","success":true,"result":[{{Light}},{"no":"entity"}]}""");
        await Until(() => sent.Count == 3);
        Assert.Equal("""{"id":2,"type":"subscribe_events","event_type":"state_changed"}""", sent[2]);
        Assert.False(session.Ready);
        session.Receive("""{"id":2,"type":"result","success":true,"result":null}""");

        // The session is ready a moment before it says so.
        await Until(() => log.Count == 2);
        Assert.True(session.Ready);
        Assert.Equal(["states light.k=on", "ready 2026.9.1"], log);

        session.Receive(Changed(2, "light.k", Light, LightOff));
        session.Receive(Changed(99, "light.other", "null", Light));
        session.Receive("""{"id":2,"type":"event","event":{"event_type":"state_changed","data":{"entity_id":"light.gone","old_state":null,"new_state":null}}}""");
        session.Receive("not json");
        Assert.Equal(["changed light.k=off", "changed light.gone="], log.Skip(2)); // events from other subscriptions are ignored

        var call = session.CallService("light", "toggle", "light.k", J.Parse("""{"brightness":1}"""));
        Assert.Equal("""{"id":3,"type":"call_service","domain":"light","service":"toggle","service_data":{"brightness":1},"target":{"entity_id":"light.k"}}""", sent[3]);
        session.Receive("""{"id":3,"type":"result","success":true,"result":{"context":{}}}""");
        Assert.Equal("""{"context":{}}""", (await call)!.Value.GetRawText());

        var failing = session.CallService("light", "nope", "light.k");
        Assert.Contains("\"service_data\":{}", sent[4]);
        session.Receive("""{"id":4,"type":"result","success":false,"error":{"code":"not_found","message":"Service light.nope not found"}}""");
        var error = await Assert.ThrowsAsync<HaException>(() => failing);
        Assert.Equal(("not_found", "Service light.nope not found"), (error.Code, error.Message));

        var ping = session.Ping();
        Assert.Equal("""{"id":5,"type":"ping"}""", sent[5]);
        session.Receive("""{"id":5,"type":"pong"}""");
        await ping;

        var dropped = session.Ping();
        session.Close("gone");
        Assert.Equal("gone", (await Assert.ThrowsAsync<HaException>(() => dropped)).Message);
        Assert.False(session.Ready);
    }

    [Fact]
    public async Task SessionAuthInvalidIsReportedAndCommandsTimeOut()
    {
        var log = new List<string>();
        var session = new HaSession(_ => { }, "bad", Handlers(log), 20);
        session.Receive("""{"type":"auth_invalid","message":"Invalid access token"}""");
        Assert.Equal(["auth_invalid Invalid access token"], log);
        var error = await Assert.ThrowsAsync<HaException>(session.Ping);
        Assert.Equal("Home Assistant did not answer ping within 20ms", error.Message);
    }

    [Fact]
    public async Task ClientConnectsTogglesReceivesTheChangeAndReconnectsAfterADrop()
    {
        await using var ha = new FakeHomeAssistant("secret");
        var events = new ConcurrentQueue<string>();
        using var client = new HaClient(
            ha.Url,
            "secret",
            new ClientHandlers
            {
                OnStates = states => events.Enqueue($"states {states.Count}"),
                OnStateChanged = change => events.Enqueue($"changed {change.NewState?.State}"),
                OnReady = version => events.Enqueue($"ready {version}"),
                OnAuthInvalid = message => events.Enqueue($"auth {message}"),
                OnDisconnect = reason => events.Enqueue($"down {reason.Split(" (")[0]}"),
            },
            reconnectMs: 50,
            pingMs: 20);
        Assert.False(client.Ready);
        await Assert.ThrowsAsync<HaException>(() => client.CallService("light", "toggle", "light.k"));

        client.Start();
        await Until(() => client.Ready);
        await client.CallService("light", "toggle", "light.k", J.Parse("""{"transition":2}"""));
        await Until(() => events.Count == 3);
        Assert.Equal(["states 1", "ready 2026.9.1", "changed off"], events);
        Assert.Equal("""{"transition":2}""", Assert.Single(ha.Calls).GetProperty("service_data").GetRawText());
        await Task.Delay(80); // a few pings are answered without consequence
        Assert.Equal(1, ha.Connections);

        ha.DropAll();
        await Until(() => ha.Connections == 2 && events.Count == 6);
        Assert.Equal(["down socket closed", "states 1", "ready 2026.9.1"], events.Skip(3));
        await client.CallService("light", "toggle", "light.k");
        Assert.Equal(2, ha.Calls.Count);

        client.Stop();
        Assert.False(client.Ready);
        await Task.Delay(120);
        Assert.Equal(2, ha.Connections); // a stopped client stays down
    }

    [Fact]
    public async Task ClientARejectedTokenIsReportedAndNotRetriedUntilAsked()
    {
        await using var ha = new FakeHomeAssistant("secret");
        var events = new ConcurrentQueue<string>();
        using var client = new HaClient(
            ha.Url,
            "wrong",
            new ClientHandlers
            {
                OnStates = _ => events.Enqueue("states"),
                OnReady = _ => events.Enqueue("ready"),
                OnAuthInvalid = message => events.Enqueue($"auth {message}"),
                OnDisconnect = reason => events.Enqueue($"down {reason}"),
            },
            reconnectMs: 10);
        client.Start();
        await Until(() => !events.IsEmpty);
        await Task.Delay(100);
        Assert.Equal(["auth Invalid access token"], events);
        Assert.Equal(1, ha.Connections); // no automatic retry after auth_invalid
        Assert.False(client.Ready);
        Assert.Equal("not connected to Home Assistant", (await Assert.ThrowsAsync<HaException>(() => client.CallService("light", "toggle", "light.k"))).Message);

        // A manual reconnect (the connection key, or a config change) tries again once.
        client.Reconnect();
        await Until(() => events.Count == 2);
        Assert.Equal(2, ha.Connections);
    }

    [Fact]
    public async Task ClientKeepsTryingWhileHomeAssistantIsDown()
    {
        var port = FakeHomeAssistant.FreePort();
        var downs = new ConcurrentQueue<string>();
        using var client = new HaClient($"http://127.0.0.1:{port}", "secret", new ClientHandlers { OnDisconnect = downs.Enqueue }, reconnectMs: 20);
        client.Start();
        await Until(() => downs.Count >= 2);
        Assert.StartsWith($"cannot open ws://127.0.0.1:{port}/api/websocket: ", downs.First());

        await using var ha = new FakeHomeAssistant("secret", port);
        await Until(() => client.Ready);
    }

    // A state_changed event frame for subscription `id`.
    private static string Changed(int id, string entity, string oldState, string newState) =>
        "{\"id\":" + id + ",\"type\":\"event\",\"event\":{\"event_type\":\"state_changed\",\"data\":{\"entity_id\":\"" + entity + "\",\"old_state\":" + oldState + ",\"new_state\":" + newState + "}}}";

    private static SessionHandlers Handlers(List<string> log) => new()
    {
        OnStates = states => Add(log, "states " + string.Join(",", states.Select(s => $"{s.EntityId}={s.State}"))),
        OnStateChanged = change => Add(log, $"changed {change.EntityId}={change.NewState?.State}"),
        OnReady = version => Add(log, $"ready {version}"),
        OnAuthInvalid = message => Add(log, $"auth_invalid {message}"),
    };

    // The session calls back from the thread pool as well as from the test.
    private static void Add(List<string> list, string item)
    {
        lock (list)
        {
            list.Add(item);
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "timed out waiting for a condition");
    }

    // A tiny Home Assistant: the auth flow, get_states, subscribe, ping, call_service.
    private sealed class FakeHomeAssistant : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly ConcurrentBag<WebSocket> _sockets = [];
        private readonly string _token;
        private int _connections;

        public FakeHomeAssistant(string token, int? port = null)
        {
            this._token = token;
            port ??= FreePort();
            this.Url = $"http://127.0.0.1:{port}";
            this._listener.Prefixes.Add($"{this.Url}/");
            this._listener.Start();
            _ = this.Accept();
        }

        public string Url { get; }

        public ConcurrentQueue<JsonElement> Calls { get; } = [];

        public int Connections => this._connections;

        public static int FreePort()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        public void DropAll()
        {
            while (this._sockets.TryTake(out var socket))
            {
                socket.Abort();
            }
        }

        public ValueTask DisposeAsync()
        {
            this._listener.Close();
            this.DropAll();
            return ValueTask.CompletedTask;
        }

        private static Task Send(WebSocket socket, string text) =>
            socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

        private async Task Accept()
        {
            try
            {
                while (true)
                {
                    var context = await this._listener.GetContextAsync();
                    Assert.Equal("/api/websocket", context.Request.Url!.AbsolutePath);
                    var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                    Interlocked.Increment(ref this._connections);
                    this._sockets.Add(socket);
                    _ = this.Serve(socket);
                }
            }
            catch (Exception)
            {
                // listener closed
            }
        }

        private async Task Serve(WebSocket socket)
        {
            try
            {
                await Send(socket, """{"type":"auth_required","ha_version":"2026.9.1"}""");
                var buffer = new byte[8192];
                while (true)
                {
                    var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    var msg = J.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count));
                    var id = msg.TryGetProperty("id", out var number) ? number.GetInt32() : 0;
                    switch (msg.GetProperty("type").GetString())
                    {
                        case "auth":
                            await Send(socket, msg.GetProperty("access_token").GetString() == this._token
                                ? """{"type":"auth_ok","ha_version":"2026.9.1"}"""
                                : """{"type":"auth_invalid","message":"Invalid access token"}""");
                            break;
                        case "get_states":
                            await Send(socket, $$"""{"id":{{id}},"type":"result","success":true,"result":[{{Light}}]}""");
                            break;
                        case "subscribe_events":
                            await Send(socket, $$"""{"id":{{id}},"type":"result","success":true,"result":null}""");
                            break;
                        case "ping":
                            await Send(socket, $$"""{"id":{{id}},"type":"pong"}""");
                            break;
                        case "call_service":
                            this.Calls.Enqueue(msg);
                            await Send(socket, "{\"id\":" + id + ",\"type\":\"result\",\"success\":true,\"result\":{}}");
                            await Send(socket, Changed(2, "light.k", Light, LightOff));
                            break;
                    }
                }
            }
            catch (Exception)
            {
                // socket dropped
            }
        }
    }
}
