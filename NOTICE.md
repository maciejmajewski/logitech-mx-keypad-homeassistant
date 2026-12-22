# Third-party notices

## Code adapted from MIT-licensed projects

### herdr-logi-plugin

[herdr-logi-plugin](https://github.com/niklasberglund/herdr-logi-plugin) by Niklas Berglund,
MIT License. This plugin was first written in TypeScript and adapted code from it; the C#
port keeps what was adapted:

- `src/Png.cs`: the dependency-free PNG encoder (CRC table, chunk writer, RGBA rows).
- `src/Keys.cs`: the single press queue, so rapid key presses run one at a time.
- The zero-width-space blank label and the 10-character label cut in `src/Tiles.cs`.

### LogiPluginTool project template

`src/HomeAssistantPlugin.csproj` and the `package/` layout follow the C# project that
Logitech's `logiplugintool generate` produces.

## Home Assistant logo (not MIT)

`assets/ha-logomark-*.svg`, and everything generated from them
(`package/metadata/Icon256x256.png`, `package/action*/ha_connection.svg`, `src/Logo.cs`),
are the Home Assistant logomark from [home-assistant/assets](https://github.com/home-assistant/assets),
licensed [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/). The logo is a
trademark of the Open Home Foundation and is not available for commercial use without its
written permission; this plugin is free and non-commercial. The MIT licence of this repository
does not extend to these files.

## Documentation

The [Logitech Actions SDK documentation](https://logitech.github.io/actions-sdk-docs/) and the
[Home Assistant WebSocket API](https://developers.home-assistant.io/docs/api/websocket/)
were the API references.

## Pixel glyphs

The 16x16 glyphs in `src/Icons.cs` were drawn for this plugin as bitmaps. They show the same
subjects as the [Material Design Icons](https://pictogrammers.com/library/mdi/) Home Assistant
uses per domain (bulb, padlock, fan, and so on) so that keys read the same way as the Home
Assistant UI, but no MDI artwork was traced or converted. The 5x7 pixel font in `src/Png.cs`
is a plain bitmap font.
