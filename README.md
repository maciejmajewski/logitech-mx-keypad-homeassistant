# Home Assistant for the Logitech MX Creative Console

A Logi Options+ plugin that exposes Home Assistant entities as live toggle buttons on the
keys of the MX Creative Console. Built with the C#
[Logi Actions SDK](https://logitech.github.io/actions-sdk-docs/).

## Disclaimer

This plugin was vibe-coded with Claude for personal use. Every effort was made to review,
check, test and verify that it works properly, but nothing is guaranteed; use it at your own
risk.

It was developed and tested on macOS only.

## Features

- One key per [Home Assistant](https://www.home-assistant.io/) entity: lights, switches, fans,
  covers, locks, media players, climate, scenes, scripts, automations and more.
- Pressing button toggles the entity. Scenes, scripts and buttons run, automations trigger, locks
  lock or unlock. Any service with any data can be configured per key instead.
- Live state on the key: an icon matching the entity's type (from its domain, device class or
  `mdi:` icon) on a colour matching its state, with a caption for states such as OPEN, LOCKED
  or HEAT.
- Push, not polling: the plugin subscribes to state changes over the Home Assistant WebSocket
  API, so a light switched from the wall repaints its key within a few hundred milliseconds.
- A connection key that shows whether the plugin is subscribed and reconnects on press.
- Configured in one JSON file; edits apply within seconds without restarting Options+.
- One small .NET assembly without dependencies; it renders the key faces itself.

## Examples

The plugin in Logi Options+: four lights placed on the keypad, and the action picker on the
right with one entry per configured entity, grouped by domain.

![Home Assistant keys in Logi Options+](docs/logitech-options-plus.png)

More key faces, rendered by the plugin's own renderer with the label as Options+ draws it:

![Example keys](docs/examples.png)

These come from this config. Each entry is one key; a bare entity id is enough, the
object form adds a label, an icon or a custom service.

```json
{
  "url": "https://homeassistant.example.pl/",
  "token": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
  "entities": [
    { "entity": "light.the_office_c1", "label": "Office C1" },
    { "entity": "light.xmas_the_office_olas_desk", "label": "Xmas desk", "icon": "mdi:string-lights" },
    "switch.desk_outlet",
    { "entity": "cover.office_blinds", "label": "Blinds" },
    { "entity": "lock.front_door", "label": "Front door" },
    { "entity": "climate.living_room", "label": "Living" },
    { "entity": "media_player.tv", "label": "TV" },
    { "entity": "scene.movie_night", "label": "Movie" },
    { "entity": "light.desk", "label": "Desk 40%", "service": "light.turn_on", "data": { "brightness_pct": 40 } }
  ]
}
```

- **Office C1** is on: amber bulb. A press calls `light.toggle`.
- **Xmas desk** is off: dark key. The `icon` override picks the string-lights glyph; without
  it a light shows a bulb.
- **Desk outlet** has no label in the config, so the key shows the entity's friendly name from
  Home Assistant, and its `device_class: outlet` picks the socket glyph.
- **Blinds** shows OPEN under the glyph; a press calls `cover.toggle`.
- **Front door** is unlocked: red, open padlock. A press locks it; locked, a press unlocks it.
- **Living** is heating: orange thermometer with HEAT. `climate.toggle` switches it off and
  back on.
- **TV** is playing: purple, with the screen glyph from `device_class: tv`.
- **Movie** is a scene, always lit teal; a press runs `scene.turn_on` and flashes the key.
- **Desk 40%** replaces the toggle with `light.turn_on` and `brightness_pct: 40`, so every
  press sets that brightness.
- The last key is the connection key, green while subscribed, with the Home Assistant
  version as its label.

## Requirements

- macOS and Logi Options+ with Logi Plugin Service 6.4 or newer.
- The [.NET SDK](https://dotnet.microsoft.com/download) 10 or newer, to build the plugin.
- A Home Assistant instance reachable from this computer and a long-lived access token for it.

## Installation

The plugin is not in Logitech's marketplace, so it runs as a locally built, unsigned plugin.
The Plugin Service only loads those in developer mode.

1. **Get a HA token.** In Home Assistant open your profile (bottom of the sidebar), the
   **Security** tab, **Long-lived access tokens**, **Create token**. Copy it; it is shown once.
2. **Write the config** at `~/.config/logitech-options-plus-home-assistant/config.json`
   (create the folder). The minimum is the URL, the token and the entities you want keys for:

   ```json
   {
     "url": "https://homeassistant.example.pl/",
     "token": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
     "entities": ["light.the_office_c1", "light.the_office_c4"]
   }
   ```

   Entity ids are listed in Home Assistant under **Settings**, **Devices & services**,
   **Entities**. See [Configuration](#configuration) for labels, icons and custom services.
3. **Turn on developer mode** with Logitech's plugin tool:

   ```sh
   dotnet tool install --global LogiPluginTool
   logiplugintool devmode set true
   ```

   The tool targets .NET 10; with only a newer runtime installed, prefix its commands with
   `DOTNET_ROLL_FORWARD=Major`. Options+ shows a red DEVELOPER MODE badge while the mode is
   on. Without it the service rejects the plugin with "Plugin package verification failed"
   and Options+ reports "Plugin was not loaded". (The same log line appears in developer mode
   too; there it is harmless.)
4. **Build and link the plugin:**

   ```sh
   git clone https://github.com/maciejmajewski/logitech-mx-keypad-homeassistant.git
   cd logitech-mx-keypad-homeassistant
   dotnet build src -p:Link=true
   ```

   This builds into `bin/Debug/`, writes
   `~/Library/Application Support/Logi/LogiPluginService/Plugins/HomeAssistantPlugin.link`
   pointing at it, and asks the Plugin Service to reload the plugin.
5. **Restart the Plugin Service**, the first time only, so it notices the new link:

   ```sh
   killall LogiPluginService; sleep 2; open /Applications/Utilities/LogiPluginService.app
   ```

   The keypad goes blank for a few seconds while every plugin reloads. Later builds reload
   the plugin by themselves.
6. **Place the keys.** In Logi Options+ open your keypad, pick a profile and a page, and add
   actions from the **Home Assistant** groups: one group per domain ("Home Assistant lights"),
   one action per configured entity, plus **Home Assistant connection** under "Home Assistant
   status". Keys light up as soon as the plugin is subscribed.

Check the connection key or the log if nothing lights up. On macOS the log is
`~/Library/Application Support/Logi/LogiPluginService/Logs/plugin_logs/HomeAssistant.log`.
"bad token" under a key means Home Assistant rejected the token; "HA offline" means the URL
is unreachable; "no config" means the file is missing or has no url or token.

The Options+ action picker caches the contents of a group once it has shown it (observed with
Options+ 2.8). An entity added to a domain whose group the picker has already shown may not
appear until the Plugin Service is restarted, while an entity in a new domain appears at once
because it creates a new group.

## Configuration

`~/.config/logitech-options-plus-home-assistant/config.json`:

```json
{
  "url": "https://homeassistant.example.pl/",
  "token": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
  "entities": [
    { "entity": "light.the_office_c1", "label": "Office C1" },
    { "entity": "light.the_office_c4", "label": "Office C4" },
    { "entity": "light.the_office_c5", "label": "Office C5" },
    { "entity": "light.xmas_the_office_olas_desk", "label": "Xmas desk", "icon": "mdi:string-lights" },
    "switch.desk_outlet",
    { "entity": "scene.movie_night", "label": "Movie" },
    { "entity": "light.desk", "label": "Desk 40%", "service": "light.turn_on", "data": { "brightness_pct": 40 } }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `url` | Base URL of Home Assistant, with the port if it is not the default. `http` and `https` both work; the plugin talks to `/api/websocket`. Also `HOME_ASSISTANT_URL` in the environment. |
| `token` | A long-lived access token: in Home Assistant open your profile, **Security**, **Long-lived access tokens**, **Create token**. Also `HOME_ASSISTANT_TOKEN`, or `tokenFile` with a path to a file holding just the token. |
| `reconnectMs` | Delay before the first reconnect after a drop (default 3000); it doubles per failed attempt up to 30 s. |
| `entities` | One key each (up to 64; duplicates are dropped). An entry is an entity id, or an object with: |
| `entity` | The entity id (`domain.object_id`). |
| `label` | Shown under the key and in the picker. Defaults to the entity's friendly name. |
| `icon` | Glyph override: a glyph name or an `mdi:` name (see Icons). |
| `service` | Service to call instead of the default, as `domain.service`. |
| `data` | Service data merged into the call. |

Edits to the file apply within two seconds: a changed `url` or `token` reconnects, and when
an entity is added, removed or relabelled the plugin reloads itself once so the new set of
keys registers and the Options+ picker follows (Options+ may need to be reopened to refresh
its list).

A rejected token is reported on the connection key and in the log and is not retried, because
Home Assistant counts failed logins per IP address and can ban the address. Fix the token in
the file, or press the connection key to try again.

Set `HOME_ASSISTANT_CONFIG` in the Plugin Service environment to use another config file.

## Keys

The plugin has no application binding, so a page of keys keeps working while you type
elsewhere. Keys are named by entity id (`light.the_office_c1` is the action
`ha_light__the_office_c1`), so a key placed on a profile survives reordering or relabelling the
config and disappears only when its entity is removed.

What an entity key shows:

- The entity's glyph (see [Icons](#icons)) on a coloured square while on: amber for lights,
  green for switches, blue for fans, teal for covers, purple for playing media, orange or blue
  for heating or cooling.
- Dark grey while off; dark red with N/A while unavailable; MISSING when Home Assistant has no
  such entity; greyed out with "HA offline" or "bad token" underneath while not connected.
- A caption for states that are not just on or off: OPEN, CLOSED, LOCKED, UNLOCKED, HEAT,
  COOL, PLAYING, DOCKED and so on.
- Its label: the configured one, else the entity's friendly name.

What a press does:

- Toggles the entity. Scenes, scripts and buttons run; automations trigger; locks lock or
  unlock depending on their state. `service` in the config replaces the default.
- Flashes the key white for a moment, so a press on a scene or script is visible too.

The **Home Assistant connection** key shows the Home Assistant logo: green ONLINE while
subscribed, red TOKEN when the token is rejected, slate WAIT while connecting, grey OFFLINE or
CONFIG. Its label is the Home Assistant version. Pressing it reconnects.

## Icons

The glyph is chosen the way the Home Assistant frontend chooses its icon, in this order:

1. `icon` in the config entry: a glyph name from the table below or an `mdi:` name;
2. the entity's `icon` attribute (set in Home Assistant under the entity's settings), if it
   maps to a glyph;
3. the entity's `device_class` (outlet, garage, blind, tv, speaker…);
4. the domain.

| Glyph | Domains and classes | Some `mdi:` names |
| --- | --- | --- |
| `bulb` | light | lightbulb, led-* |
| `lamp` | | ceiling-light, floor-lamp, desk-lamp, lamp, wall-sconce |
| `strip` | | led-strip |
| `lights` | | string-lights |
| `tree` | | pine-tree |
| `power` | switch | power |
| `outlet` | switch with device_class outlet | power-socket-*, power-plug |
| `toggle` | input_boolean, switch with device_class switch | toggle-switch, light-switch |
| `fan` | fan | fan |
| `blinds` | cover (blind, shade, shutter, curtain, window, awning) | blinds, roller-shade, window-shutter, curtains |
| `garage` | cover with device_class garage, gate or door | garage, gate, door |
| `lock` / `unlock` | lock (open padlock while unlocked) | lock, lock-open |
| `play` | media_player | play |
| `tv` | media_player with device_class tv | television, monitor, cast |
| `speaker` | media_player with device_class speaker or receiver | speaker, music |
| `thermometer` | climate, water_heater | thermostat, thermometer |
| `flame` | | fire, radiator |
| `snowflake` | | air-conditioner, snowflake |
| `sparkle` | scene | palette, star, creation |
| `script` | script | script, file |
| `robot` | automation | robot |
| `vacuum` | vacuum | robot-vacuum, vacuum |
| `drop` | humidifier, valve | water, air-humidifier |
| `bell` | siren, alarm_control_panel | bell, siren, alarm, bullhorn |
| `camera` | camera | camera, cctv, video |
| `remote` | remote | remote |
| `button` | button, input_button | gesture-tap, button |
| `house` | group | home |
| `question` | anything else | |

## How it works

- On start the plugin opens one WebSocket to `/api/websocket`, authenticates with the token,
  calls `get_states` and keeps the configured entities, then `subscribe_events` for
  `state_changed`. Every event for a configured entity repaints just that key. A ping every
  30 s detects a dead connection; the plugin reconnects with backoff.
- Key presses map to `call_service`: `light.toggle`, `switch.toggle`, `cover.toggle`,
  `scene.turn_on`, `script.turn_on`, `button.press`, `automation.trigger`, `lock.lock` /
  `lock.unlock`, and `homeassistant.toggle` for anything else, always targeted at the one
  entity. The new state arrives back over the subscription.
- On load the plugin writes an icon and a picker symbol SVG per configured entity into its
  own package folder (`actionicons/`, `actionsymbols/`), named after the action, because
  Options+ finds them by name on disk.
- Key faces are 80x80 PNGs rendered in-process from 16x16 pixel glyphs (`src/Icons.cs`); the
  connection key draws the Home Assistant logomark from a 48x48 mask (`src/Logo.cs`). The
  service asks each key for its image and text, and the plugin tells it which key changed.
- The plugin runs inside the Plugin Service and registers one action per configured entity,
  under the entity's action name.

## Development

```sh
dotnet test                      # xUnit tests in tests/
dotnet build src -p:Link=true    # rebuild and reload the plugin
bash scripts/release.sh --dry-run   # test, build Release and pack HomeAssistant-<version>.lplug4
bash scripts/release.sh          # the same, then tag v<version> and publish a GitHub release
```

The logic lives in plain classes that know nothing of the SDK (`src/Ha.cs` for the protocol,
`src/Faces.cs` and `src/Tiles.cs` for what a key shows, `src/Keys.cs` for the keys);
`src/HaKey.cs` is the one adapter to the SDK and `src/HomeAssistantPlugin.cs` wires
everything up. The tests include a fake Home Assistant (a local WebSocket server) that drives
the full authenticate, subscribe, toggle and reconnect flow.

Two things the Plugin Service requires of the assembly, neither documented: a
`ClientApplication` subclass (`src/HomeAssistantApplication.cs`, empty here because the plugin
is tied to no app), and a parameterless constructor on every command class, because the
service creates one instance of each itself (`HaKey` has a hidden, inert one).

A package built by the release script is unsigned too, so it still needs developer mode on
the machine that installs it. A linked build and an installed package cannot coexist under
the same plugin name: remove
`~/Library/Application Support/Logi/LogiPluginService/Plugins/HomeAssistantPlugin.link`
before installing a package.

The plugin was first written in TypeScript on Logitech's Node.js SDK. Logitech ended support
for that SDK and Plugin Service 6.5 no longer loads Node.js plugins, so it was ported to C#.
Keys keep their action names, so keys placed with the Node.js version keep working.

## Licence

MIT, except the Home Assistant logo. See [NOTICE.md](NOTICE.md) for third-party attributions.
