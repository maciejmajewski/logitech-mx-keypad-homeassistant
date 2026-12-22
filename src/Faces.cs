namespace Loupedeck.HomeAssistantPlugin;

using System.Text.Json;

internal enum Mode
{
    Lit, // on, open, playing, heating: coloured background
    Dim, // off, closed, idle: dark background
    Unavailable, // entity exists but reports unavailable / unknown
    Missing, // configured, but Home Assistant has no such entity
    Offline, // not connected to Home Assistant
    Unset, // no entity configured for this key
}

// What an entity key shows: which glyph, on which colour, with which caption.
internal sealed record Face(string Icon, Mode Mode, Rgb Colour, string Caption);

internal sealed record ServiceCall(string Domain, string Service, JsonElement? Data);

internal static class Colour
{
    public static readonly Rgb Light = new(240, 184, 64); // warm amber
    public static readonly Rgb On = new(79, 169, 117); // green
    public static readonly Rgb Fan = new(90, 160, 220); // sky blue
    public static readonly Rgb Cover = new(38, 166, 154); // teal
    public static readonly Rgb Media = new(160, 90, 210); // purple
    public static readonly Rgb Heat = new(226, 120, 55); // orange
    public static readonly Rgb Cool = new(90, 160, 220);
    public static readonly Rgb Alert = new(218, 61, 41); // red
    public static readonly Rgb Run = new(38, 166, 154); // stateless keys: scene, script, button
    public static readonly Rgb Dim = new(52, 52, 58);
    public static readonly Rgb DimInk = new(150, 150, 156);
    public static readonly Rgb Unavailable = new(70, 36, 36);
    public static readonly Rgb UnavailableInk = new(190, 90, 90);
    public static readonly Rgb Ink = new(20, 20, 24);
    public static readonly Rgb White = new(255, 255, 255);
}

// From an entity's state to what its key should show and what a press calls:
// the glyph, the colour, whether it reads as "on", and a short caption for
// states that are not simply on or off (cover OPEN, climate HEAT, lock LOCKED...).
internal static class Faces
{
    public static readonly Face OfflineFace = new("house", Mode.Offline, Colour.Dim, "OFFLINE");
    public static readonly Face UnsetFace = new("question", Mode.Unset, Colour.Dim, string.Empty);

    // States Home Assistant uses for "active" per domain. Anything else is off.
    private static readonly HashSet<string> OnStates =
    [
        "on", "open", "opening", "closing", "playing", "paused", "buffering", "cleaning", "returning",
        "heat", "cool", "heat_cool", "auto", "dry", "fan_only", "streaming", "recording",
        "armed_home", "armed_away", "armed_night", "armed_vacation", "armed_custom_bypass", "triggered", "arming", "pending",
        "eco", "electric", "performance", "high_demand", "heat_pump", "gas",
    ];

    // Domains whose press runs something rather than toggling a state. Their
    // keys stay lit so they read as pressable.
    private static readonly HashSet<string> Stateless = ["scene", "script", "button", "input_button"];

    private static readonly HashSet<string> Toggles =
    [
        "cover", "media_player", "fan", "light", "switch", "climate", "humidifier", "vacuum", "siren",
        "water_heater", "input_boolean", "remote", "valve",
    ];

    private static readonly Dictionary<string, Dictionary<string, string>> Captions = new()
    {
        ["cover"] = new() { ["open"] = "OPEN", ["opening"] = "OPENING", ["closed"] = "CLOSED", ["closing"] = "CLOSING" },
        ["lock"] = new() { ["locked"] = "LOCKED", ["unlocked"] = "UNLOCKED", ["locking"] = "LOCKING", ["unlocking"] = "OPENING", ["jammed"] = "JAMMED", ["open"] = "OPEN" },
        ["climate"] = new() { ["heat"] = "HEAT", ["cool"] = "COOL", ["heat_cool"] = "AUTO", ["auto"] = "AUTO", ["dry"] = "DRY", ["fan_only"] = "FAN", ["off"] = "OFF" },
        ["media_player"] = new() { ["playing"] = "PLAYING", ["paused"] = "PAUSED", ["idle"] = "IDLE", ["standby"] = "STANDBY", ["off"] = "OFF", ["on"] = "ON", ["buffering"] = "LOADING" },
        ["vacuum"] = new() { ["cleaning"] = "CLEANING", ["docked"] = "DOCKED", ["idle"] = "IDLE", ["paused"] = "PAUSED", ["returning"] = "RETURN", ["error"] = "ERROR" },
        ["alarm_control_panel"] = new() { ["disarmed"] = "OFF", ["armed_home"] = "HOME", ["armed_away"] = "AWAY", ["armed_night"] = "NIGHT", ["triggered"] = "ALARM", ["arming"] = "ARMING", ["pending"] = "PENDING" },
        ["water_heater"] = new() { ["off"] = "OFF", ["eco"] = "ECO", ["electric"] = "ELECTRIC", ["performance"] = "PERF", ["high_demand"] = "HIGH", ["heat_pump"] = "PUMP", ["gas"] = "GAS" },
    };

    public static bool IsOn(string domain, string state) =>
        domain == "lock" ? state is "locked" or "locking" : OnStates.Contains(state);

    // The caption for a state, or "" when the colour says it all (plain on/off).
    public static string CaptionFor(string domain, string state) =>
        Captions.TryGetValue(domain, out var byState) && byState.TryGetValue(state, out var caption) ? caption : string.Empty;

    public static Face FaceFor(EntitySpec? spec, EntityState? state, bool online)
    {
        if (spec == null)
        {
            return UnsetFace;
        }

        var domain = Icons.DomainOf(spec.Entity);
        var icon = Icons.For(spec.Entity, state?.Attributes, spec.Icon);
        if (!online)
        {
            return OfflineFace with { Icon = icon };
        }

        if (state == null)
        {
            return new Face(icon, Mode.Missing, Colour.Unavailable, "MISSING");
        }

        if (state.State is "unavailable" or "unknown")
        {
            return new Face(icon, Mode.Unavailable, Colour.Unavailable, state.State == "unknown" ? "UNKNOWN" : "N/A");
        }

        var on = IsOn(domain, state.State);

        // Locks show the open padlock while unlocked, whatever the config says.
        var shown = domain == "lock" && icon == "lock" && !on ? "unlock" : icon;
        var caption = CaptionFor(domain, state.State);
        if (Stateless.Contains(domain))
        {
            return new Face(shown, Mode.Lit, Colour.Run, caption);
        }

        if (domain == "lock" && !on)
        {
            return new Face(shown, Mode.Lit, Colour.Alert, caption);
        }

        return on
            ? new Face(shown, Mode.Lit, ColourFor(domain, state.State, icon), caption)
            : new Face(shown, Mode.Dim, Colour.Dim, caption);
    }

    // Label under the key: config label, else Home Assistant's friendly name,
    // else the object id with underscores as spaces.
    public static string LabelFor(EntitySpec? spec, EntityState? state)
    {
        if (spec == null)
        {
            return string.Empty;
        }

        if (spec.Label != null)
        {
            return spec.Label;
        }

        var friendly = state?.Attributes.Prop("friendly_name").AsString();
        return !string.IsNullOrWhiteSpace(friendly) ? friendly.Trim() : ObjectName(spec.Entity);
    }

    // "light.the_office_c1" -> "the office c1".
    public static string ObjectName(string entityId)
    {
        var parts = entityId.Split('.');
        return parts.Length > 1 ? parts[1].Replace('_', ' ') : entityId;
    }

    // What a press calls. Toggle for anything that has a state; run for the
    // stateless domains; lock/unlock by current state. `spec.Service` overrides.
    public static ServiceCall ServiceFor(EntitySpec spec, EntityState? state)
    {
        if (spec.Service != null)
        {
            var parts = spec.Service.Split('.');
            return new ServiceCall(parts[0], parts[1], spec.Data);
        }

        var domain = Icons.DomainOf(spec.Entity);
        return domain switch
        {
            "button" or "input_button" => new ServiceCall(domain, "press", spec.Data),
            "scene" or "script" => new ServiceCall(domain, "turn_on", spec.Data),
            "automation" => new ServiceCall(domain, "trigger", spec.Data),
            "lock" => new ServiceCall(domain, state != null && IsOn(domain, state.State) ? "unlock" : "lock", spec.Data),
            _ when Toggles.Contains(domain) => new ServiceCall(domain, "toggle", spec.Data),
            _ => new ServiceCall("homeassistant", "toggle", spec.Data),
        };
    }

    private static Rgb ColourFor(string domain, string state, string icon) => domain switch
    {
        "light" => Colour.Light,
        "fan" or "vacuum" => Colour.Fan,
        "cover" => Colour.Cover,
        "media_player" => Colour.Media,
        "climate" => state == "cool" ? Colour.Cool : state == "heat" ? Colour.Heat : Colour.On,
        "water_heater" => Colour.Heat,
        "lock" => Colour.On,
        "siren" or "alarm_control_panel" => state == "triggered" ? Colour.Alert : Colour.On,
        "humidifier" or "valve" => Colour.Cool,
        "camera" => Colour.Alert,
        _ => icon is "bulb" or "lamp" or "lights" or "strip" ? Colour.Light : Colour.On,
    };
}
