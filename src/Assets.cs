namespace Loupedeck.HomeAssistantPlugin;

// Static SVG assets for the entity keys, written into the plugin package when
// the plugin loads so Options+ finds them by action name:
//   actionicons/<action>.svg    key face shown before the live face arrives
//   actionsymbols/<action>.svg  monochrome symbol next to the name in the action picker
// The connection key's files ship in package/.
internal static class Assets
{
    public static string IconSvg(EntitySpec spec) =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 80 80\"><path d=\"{Icons.PixelPath(Glyph(spec), 3, 16, 16)}\" fill=\"#ffffff\"/></svg>\n";

    public static string SymbolSvg(EntitySpec spec) =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"{Icons.PixelPath(Glyph(spec), 1.25, 2, 2)}\" fill=\"#e3e3e3\"/></svg>\n";

    // Writes one icon and one symbol per entity and removes those of entities
    // no longer configured. Files that already have the right content are left alone.
    public static void Write(string packageDir, IReadOnlyList<EntitySpec> entities)
    {
        var folders = new (string Name, Func<EntitySpec, string> Render)[] { ("actionicons", IconSvg), ("actionsymbols", SymbolSvg) };
        foreach (var (name, render) in folders)
        {
            var folder = Path.Combine(packageDir, name);
            Directory.CreateDirectory(folder);
            var wanted = entities.ToDictionary(spec => $"{Tile.EntityActionName(spec.Entity)}.svg", render);
            foreach (var path in Directory.GetFiles(folder, "ha_*.svg"))
            {
                var file = Path.GetFileName(path);
                if (file != $"{ConnectionTile.ActionName}.svg" && !wanted.ContainsKey(file))
                {
                    File.Delete(path);
                }
            }

            foreach (var (file, content) in wanted)
            {
                var target = Path.Combine(folder, file);
                if (!File.Exists(target) || File.ReadAllText(target) != content)
                {
                    File.WriteAllText(target, content);
                }
            }
        }
    }

    private static string[] Glyph(EntitySpec spec) => Icons.Glyphs[Icons.For(spec.Entity, null, spec.Icon)];
}
