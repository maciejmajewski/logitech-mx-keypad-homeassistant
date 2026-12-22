namespace Loupedeck.HomeAssistantPlugin;

// Presents one tile to the Plugin Service as a command.
//
// The action name is set to the tile's name (for example
// "ha_light__kitchen") instead of the default class name: it matches the icon
// files in actionicons and the names the earlier Node.js version of this
// plugin registered, so keys placed with that version keep working.
internal sealed class HaKey : PluginDynamicCommand
{
    private readonly Tile? _tile;

    // The service creates one instance of every command class it finds in
    // the assembly, through a parameterless constructor. That instance stands
    // for no tile: it is hidden from the action picker and does nothing.
    // The real keys are the ones the plugin adds itself, one per tile.
    public HaKey()
    {
        this.SetHidden();
    }

    public HaKey(Tile tile)
        : base(tile.DisplayName, tile.Description, tile.GroupName)
    {
        this._tile = tile;
        this.Name = tile.Name;
    }

    // Tells the service to fetch the key's image and text again.
    public void Repaint() => this.ActionImageChanged();

    protected override void RunCommand(string actionParameter) => _ = this._tile?.Press();

    protected override BitmapImage? GetCommandImage(string actionParameter, PluginImageSize imageSize)
    {
        if (this._tile == null)
        {
            return null;
        }

        try
        {
            return BitmapImage.TryCreateFromBase64String(this._tile.Image(), out var image) ? image : null;
        }
        catch (Exception ex)
        {
            Logger.Error($"face render failed for '{this.Name}': {ex.Message}");
            return null;
        }
    }

    protected override string GetCommandDisplayName(string actionParameter, PluginImageSize imageSize)
    {
        if (this._tile == null)
        {
            return this.DisplayName;
        }

        try
        {
            return this._tile.Text();
        }
        catch (Exception ex)
        {
            Logger.Error($"label failed for '{this.Name}': {ex.Message}");
            return this.DisplayName;
        }
    }
}
