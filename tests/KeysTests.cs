namespace Loupedeck.HomeAssistantPlugin.Tests;

public class KeysTests
{
    private static readonly Config Config = J.Config("""{ "entities": [{ "entity": "light.k", "label": "Kitchen" }, "scene.movie"] }""");

    [Fact]
    public async Task AnEntityKeyShowsItsStateAndTogglesOnPress()
    {
        var store = new Store(Config);
        var caller = new FakeCaller();
        store.Caller = caller;
        var key = new EntityTile(store, Config.Entities[0]);
        Assert.Equal("ha_light__k", key.Name);
        Assert.Equal("Kitchen", key.DisplayName);
        Assert.Equal("Home Assistant lights", key.GroupName);
        Assert.Equal("Toggle light.k; the key shows its current state", key.Description);

        // Not connected yet: offline face, nothing sent.
        Assert.Equal("HA offline", key.Text());
        await key.Press();
        Assert.Empty(caller.Calls);
        store.Status = ConnectionStatus.Auth;
        Assert.Equal("bad token", key.Text());

        store.Status = ConnectionStatus.Connected;
        store.SetStates(
        [
            J.State("light.k", "on", """{ "friendly_name": "Kitchen light" }"""),
            J.State("light.other", "on"),
        ]);
        Assert.Null(store.State("light.other")); // unconfigured entities are not kept
        Assert.Equal("Kitchen", key.Text());
        Assert.Equal(Tiles.FaceImage(new Face("bulb", Mode.Lit, Colour.Light, string.Empty)), key.Image());
        await key.Press();
        Assert.Equal(["light.toggle light.k {}"], caller.Calls);
        await Task.Delay(350); // let the press flash end

        Assert.True(store.ApplyChange(new StateChanged("light.k", J.State("light.k", "off"))));
        Assert.False(store.ApplyChange(new StateChanged("light.other", null)));
        Assert.Equal(Tiles.FaceImage(new Face("bulb", Mode.Dim, Colour.Dim, string.Empty)), key.Image());
    }

    [Fact]
    public async Task AStatelessKeyFlashesOnPressAndAsksForARepaint()
    {
        var store = new Store(Config);
        var caller = new FakeCaller();
        store.Caller = caller;
        store.Status = ConnectionStatus.Connected;
        store.SetStates([J.State("scene.movie", "2024-01-01T00:00:00+00:00", """{ "friendly_name": "Movie time" }""")]);
        var repaints = new List<string>();
        store.Repaint = name =>
        {
            lock (repaints)
            {
                repaints.Add(name);
            }
        };
        var key = new EntityTile(store, Config.Entities[1]);
        Assert.Equal("movie", key.DisplayName);
        Assert.Equal("Home Assistant scenes", key.GroupName);
        Assert.Equal("Movie time", key.Text());
        var lit = key.Image();
        await key.Press();
        Assert.Equal(["scene.turn_on scene.movie {}"], caller.Calls);
        Assert.NotEqual(lit, key.Image()); // flashing right after the press
        Assert.Equal(["ha_scene__movie"], repaints);
        await Task.Delay(400);
        Assert.Equal(lit, key.Image());
        Assert.Equal(["ha_scene__movie", "ha_scene__movie"], repaints);
    }

    [Fact]
    public async Task AKeyWhoseEntityWasRemovedFromTheConfigGoesBlankAndDoesNothing()
    {
        var store = new Store(Config);
        var caller = new FakeCaller();
        store.Caller = caller;
        store.Status = ConnectionStatus.Connected;
        var key = new EntityTile(store, Config.Entities[0]);
        store.Config = J.Config("""{ "entities": ["scene.movie"] }""");
        Assert.Equal("\u200B", key.Text());
        Assert.Equal(Tiles.FaceImage(Faces.UnsetFace), key.Image());
        await key.Press();
        Assert.Empty(caller.Calls);
    }

    [Fact]
    public async Task ACustomServiceAndItsDataAreSent()
    {
        var config = J.Config("""{ "entities": [{ "entity": "light.desk", "service": "light.turn_on", "data": { "brightness_pct": 40 } }] }""");
        var store = new Store(config) { Status = ConnectionStatus.Connected };
        var caller = new FakeCaller();
        store.Caller = caller;
        var key = new EntityTile(store, config.Entities[0]);
        Assert.Equal("Call light.turn_on on light.desk; the key shows its current state", key.Description);
        await key.Press();
        Assert.Equal(["""light.turn_on light.desk { "brightness_pct": 40 }"""], caller.Calls);
    }

    [Fact]
    public async Task PressesRunOneAtATimeAndAFailedOneDoesNotStopTheQueue()
    {
        var store = new Store(Config);
        var order = new List<string>();
        var first = store.Enqueue(async () =>
        {
            await Task.Delay(40);
            order.Add("first");
            throw new HaException("failed", "boom");
        });
        var second = store.Enqueue(() =>
        {
            order.Add("second");
            return Task.CompletedTask;
        });
        await second;
        await first;
        Assert.Equal(["first", "second"], order);
    }

    [Fact]
    public void ActionNamesAndGroupsDeriveFromTheEntityId()
    {
        Assert.Equal("ha_light__the_office_c1", Tile.EntityActionName("light.the_office_c1"));
        Assert.Equal("ha_input_boolean__guest_mode", Tile.EntityActionName("input_boolean.guest_mode"));
        Assert.Equal("Home Assistant lights", Tile.GroupFor("light.x"));
        Assert.Equal("Home Assistant switches", Tile.GroupFor("switch.x"));
        Assert.Equal("Home Assistant media players", Tile.GroupFor("media_player.x"));
        Assert.Equal("Home Assistant input booleans", Tile.GroupFor("input_boolean.x"));
    }

    [Fact]
    public async Task TheConnectionKeyReflectsTheStatusAndReconnectsOnPress()
    {
        var store = new Store(Config);
        var caller = new FakeCaller();
        var key = new ConnectionTile(store);
        Assert.Equal("ha_connection", key.Name);
        Assert.Equal("no config", key.Text());
        await key.Press();
        Assert.Empty(caller.Calls);
        store.Caller = caller;
        store.Status = ConnectionStatus.Auth;
        Assert.Equal("bad token", key.Text());
        var red = key.Image();
        store.Status = ConnectionStatus.Connected;
        store.HaVersion = "2026.9.1";
        Assert.Equal("HA 2026.9…", key.Text());
        Assert.NotEqual(red, key.Image());
        await key.Press();
        Assert.Equal(["reconnect"], caller.Calls);
    }

    [Fact]
    public void OneKeyPerConfiguredEntityPlusTheConnectionKey()
    {
        Assert.Equal(["ha_light__k", "ha_scene__movie", "ha_connection"], Tile.CreateAll(new Store(Config)).Select(t => t.Name));
        Assert.Equal(["ha_connection"], Tile.CreateAll(new Store(J.Config("{}"))).Select(t => t.Name));
    }
}
