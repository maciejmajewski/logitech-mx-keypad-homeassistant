namespace Loupedeck.HomeAssistantPlugin.Tests;

public class AssetsTests
{
    [Fact]
    public void EntityIconsAndSymbolsAreWrittenPerActionNameStaleOnesRemovedTheConnectionKeyKept()
    {
        var dir = J.TempDir();
        var icons = Path.Combine(dir, "actionicons");
        var symbols = Path.Combine(dir, "actionsymbols");
        Directory.CreateDirectory(icons);
        File.WriteAllText(Path.Combine(icons, "ha_connection.svg"), "<svg/>");
        File.WriteAllText(Path.Combine(icons, "ha_light__gone.svg"), "<svg/>");
        File.WriteAllText(Path.Combine(icons, "unrelated.svg"), "<svg/>");
        var entities = Config.NormalizeEntities(J.Parse("""["light.k", { "entity": "switch.s", "icon": "mdi:fan" }]"""));

        Assets.Write(dir, entities);
        Assert.Equal(["ha_connection.svg", "ha_light__k.svg", "ha_switch__s.svg", "unrelated.svg"], Names(icons));
        Assert.Equal(["ha_light__k.svg", "ha_switch__s.svg"], Names(symbols));
        Assert.Equal("<svg/>", File.ReadAllText(Path.Combine(icons, "ha_connection.svg")));
        Assert.Equal(Assets.IconSvg(entities[0]), File.ReadAllText(Path.Combine(icons, "ha_light__k.svg")));
        Assert.Equal(Assets.SymbolSvg(entities[1]), File.ReadAllText(Path.Combine(symbols, "ha_switch__s.svg")));
        Assert.NotEqual(Assets.SymbolSvg(entities[0]), Assets.SymbolSvg(entities[1])); // the icon override changes the symbol

        // Idempotent: a second run leaves the files untouched.
        var stamp = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(symbols, "ha_light__k.svg"), stamp);
        Assets.Write(dir, entities);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(symbols, "ha_light__k.svg")));
    }

    [Fact]
    public void TheSvgIsOneSquarePerLitPixel()
    {
        // The bulb's first lit pixel is column 6 of row 0.
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 80 80\"><path d=\"M34 16h3v3h-3z", Assets.IconSvg(J.Spec("light.k")));
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M9.5 2h1.25v1.25h-1.25z", Assets.SymbolSvg(J.Spec("light.k")));
        Assert.Equal("M1 2h2v2h-2zM5 4h2v2h-2z", Icons.PixelPath(["#.", "..#"], 2, 1, 2));
    }

    private static List<string> Names(string folder) => Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList()!;
}
