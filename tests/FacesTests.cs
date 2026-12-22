namespace Loupedeck.HomeAssistantPlugin.Tests;

public class FacesTests
{
    [Fact]
    public void IconsFollowTheOverrideThenTheMdiAttributeThenTheDeviceClassThenTheDomain()
    {
        Assert.Equal("bulb", Icons.For("light.kitchen"));
        Assert.Equal("power", Icons.For("switch.desk"));
        Assert.Equal("outlet", Icons.For("switch.desk", J.Parse("""{ "device_class": "outlet" }""")));
        Assert.Equal("fan", Icons.For("switch.desk", J.Parse("""{ "device_class": "outlet", "icon": "mdi:fan" }""")));
        Assert.Equal("lock", Icons.For("switch.desk", J.Parse("""{ "icon": "mdi:fan" }"""), "lock"));
        Assert.Equal("lights", Icons.For("switch.desk", null, "mdi:string-lights"));
        Assert.Equal("power", Icons.For("switch.desk", null, "mdi:no-such-icon")); // unknown override falls through
        Assert.Equal("garage", Icons.For("cover.garage", J.Parse("""{ "device_class": "garage" }""")));
        Assert.Equal("tv", Icons.For("media_player.tv", J.Parse("""{ "device_class": "tv" }""")));
        Assert.Equal("power", Icons.For("switch.desk", J.Parse("""{ "device_class": 7, "icon": null }"""))); // mistyped attributes are ignored
        Assert.Equal("lock", Icons.For("lock.front"));
        Assert.Equal("sparkle", Icons.For("scene.movie"));
        Assert.Equal("question", Icons.For("weird.thing"));
    }

    [Fact]
    public void MdiNamesMapByPrefix()
    {
        Assert.Equal("bulb", Icons.ForMdi("mdi:lightbulb-outline"));
        Assert.Equal("unlock", Icons.ForMdi("mdi:lock-open-variant"));
        Assert.Equal("lock", Icons.ForMdi("mdi:lock"));
        Assert.Equal("vacuum", Icons.ForMdi("mdi:robot-vacuum"));
        Assert.Equal("robot", Icons.ForMdi("mdi:robot"));
        Assert.Equal("outlet", Icons.ForMdi("mdi:power-socket-eu"));
        Assert.Equal("power", Icons.ForMdi("mdi:power"));
        Assert.Equal("fan", Icons.ForMdi("mdi:Fan-Off"));
        Assert.Null(Icons.ForMdi(null));
        Assert.Null(Icons.ForMdi("mdi:xyz"));
    }

    [Fact]
    public void EveryGlyphTheRulesCanPickExists()
    {
        string[] domains = ["light", "switch", "input_boolean", "fan", "cover", "lock", "media_player", "climate", "water_heater", "scene", "script", "automation", "vacuum", "humidifier", "valve", "siren", "alarm_control_panel", "camera", "remote", "button", "input_button", "group", "other"];
        foreach (var domain in domains)
        {
            Assert.True(Icons.IsIconName(Icons.For($"{domain}.x")), domain);
        }

        string[] classes = ["outlet", "switch", "garage", "gate", "door", "blind", "shade", "shutter", "curtain", "window", "awning", "tv", "speaker", "receiver", "water"];
        foreach (var deviceClass in classes)
        {
            Assert.True(Icons.IsIconName(Icons.For("x.y", J.Parse($$"""{ "device_class": "{{deviceClass}}" }"""))), deviceClass);
        }

        Assert.True(Icons.IsIconName(Faces.OfflineFace.Icon));
        Assert.True(Icons.IsIconName(Faces.UnsetFace.Icon));
        Assert.True(Icons.IsIconName("unlock"));
    }

    [Fact]
    public void OnNessAndCaptionsPerDomain()
    {
        Assert.True(Faces.IsOn("light", "on"));
        Assert.False(Faces.IsOn("light", "off"));
        Assert.True(Faces.IsOn("cover", "open"));
        Assert.True(Faces.IsOn("lock", "locked"));
        Assert.False(Faces.IsOn("lock", "unlocked"));
        Assert.False(Faces.IsOn("lock", "open"));
        Assert.True(Faces.IsOn("climate", "heat"));
        Assert.False(Faces.IsOn("media_player", "idle"));
        Assert.Equal("OPEN", Faces.CaptionFor("cover", "open"));
        Assert.Equal(string.Empty, Faces.CaptionFor("light", "on"));
        Assert.Equal("AUTO", Faces.CaptionFor("climate", "heat_cool"));
    }

    [Fact]
    public void FacesLitAndDimColoursPerDomainUnavailableMissingOfflineUnset()
    {
        Assert.Equal(new Face("bulb", Mode.Lit, Colour.Light, string.Empty), Faces.FaceFor(J.Spec("light.k"), J.State("light.k", "on"), true));
        Assert.Equal(Mode.Dim, Faces.FaceFor(J.Spec("light.k"), J.State("light.k", "off"), true).Mode);
        Assert.Equal(Colour.Fan, Faces.FaceFor(J.Spec("fan.f"), J.State("fan.f", "on"), true).Colour);
        Assert.Equal(Colour.Cool, Faces.FaceFor(J.Spec("climate.c"), J.State("climate.c", "cool"), true).Colour);
        Assert.Equal(Colour.Heat, Faces.FaceFor(J.Spec("climate.c"), J.State("climate.c", "heat"), true).Colour);
        Assert.Equal(Colour.On, Faces.FaceFor(J.Spec("switch.s"), J.State("switch.s", "on"), true).Colour);
        Assert.Equal(Colour.Light, Faces.FaceFor(J.Spec("switch.s", icon: "mdi:lamp"), J.State("switch.s", "on"), true).Colour); // a switch that drives a lamp
        Assert.Equal(Colour.Alert, Faces.FaceFor(J.Spec("alarm_control_panel.a"), J.State("alarm_control_panel.a", "triggered"), true).Colour);
        Assert.Equal(new Face("blinds", Mode.Dim, Colour.Dim, "CLOSED"), Faces.FaceFor(J.Spec("cover.b"), J.State("cover.b", "closed"), true));

        var unlocked = Faces.FaceFor(J.Spec("lock.d"), J.State("lock.d", "unlocked"), true);
        Assert.Equal("unlock", unlocked.Icon);
        Assert.Equal(Colour.Alert, unlocked.Colour);
        Assert.Equal(new Face("lock", Mode.Lit, Colour.On, "LOCKED"), Faces.FaceFor(J.Spec("lock.d"), J.State("lock.d", "locked"), true));

        Assert.Equal(new Face("sparkle", Mode.Lit, Colour.Run, string.Empty), Faces.FaceFor(J.Spec("scene.s"), J.State("scene.s", "2024-01-01T00:00:00"), true)); // stateless keys stay lit
        Assert.Equal(new Face("bulb", Mode.Unavailable, Colour.Unavailable, "N/A"), Faces.FaceFor(J.Spec("light.k"), J.State("light.k", "unavailable"), true));
        Assert.Equal("UNKNOWN", Faces.FaceFor(J.Spec("light.k"), J.State("light.k", "unknown"), true).Caption);
        Assert.Equal(new Face("bulb", Mode.Missing, Colour.Unavailable, "MISSING"), Faces.FaceFor(J.Spec("light.k"), null, true));

        // Offline keeps the glyph so the key is still recognisable.
        Assert.Equal(new Face("bulb", Mode.Offline, Colour.Dim, "OFFLINE"), Faces.FaceFor(J.Spec("light.k"), J.State("light.k", "on"), false));
        Assert.Equal(Mode.Unset, Faces.FaceFor(null, null, true).Mode);
    }

    [Fact]
    public void LabelsConfigThenFriendlyNameThenTheObjectId()
    {
        var named = J.State("light.the_office_c1", "on", """{ "friendly_name": " Office C1 " }""");
        Assert.Equal("C1", Faces.LabelFor(J.Spec("light.the_office_c1", label: "C1"), named));
        Assert.Equal("Office C1", Faces.LabelFor(J.Spec("light.the_office_c1"), named));
        Assert.Equal("the office c1", Faces.LabelFor(J.Spec("light.the_office_c1"), null));
        Assert.Equal("the office c1", Faces.LabelFor(J.Spec("light.the_office_c1"), J.State("light.the_office_c1", "on", """{ "friendly_name": "  " }""")));
        Assert.Equal(string.Empty, Faces.LabelFor(null, null));
    }

    [Fact]
    public void ServicePerDomainLockByStateOverrideFromConfig()
    {
        static string Call(EntitySpec spec, EntityState? state = null)
        {
            var call = Faces.ServiceFor(spec, state);
            return $"{call.Domain}.{call.Service}";
        }

        Assert.Equal("light.toggle", Call(J.Spec("light.k")));
        Assert.Equal("input_boolean.toggle", Call(J.Spec("input_boolean.k")));
        Assert.Equal("homeassistant.toggle", Call(J.Spec("sensor.odd")));
        Assert.Equal("scene.turn_on", Call(J.Spec("scene.s")));
        Assert.Equal("script.turn_on", Call(J.Spec("script.s")));
        Assert.Equal("button.press", Call(J.Spec("button.b")));
        Assert.Equal("input_button.press", Call(J.Spec("input_button.b")));
        Assert.Equal("automation.trigger", Call(J.Spec("automation.a")));
        Assert.Equal("lock.unlock", Call(J.Spec("lock.d"), J.State("lock.d", "locked")));
        Assert.Equal("lock.lock", Call(J.Spec("lock.d"), J.State("lock.d", "unlocked")));
        Assert.Equal("lock.lock", Call(J.Spec("lock.d")));
        Assert.Null(Faces.ServiceFor(J.Spec("light.k"), null).Data);

        var custom = Faces.ServiceFor(J.Spec("light.k", service: "light.turn_on", data: """{ "brightness_pct": 40 }"""), null);
        Assert.Equal(("light", "turn_on"), (custom.Domain, custom.Service));
        Assert.Equal(40, custom.Data!.Value.GetProperty("brightness_pct").GetInt32());
    }
}
