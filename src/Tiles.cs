namespace Loupedeck.HomeAssistantPlugin;

using System.Collections.Concurrent;

internal enum ConnectionStatus
{
    Connected,
    Connecting,
    Offline,
    Auth,
    Unconfigured,
}

// Renders the 80x80 key faces. The keypad insets the image inside the key and
// writes the action text underneath, so the image carries the glyph, the
// state colour and a short caption, and the text carries the name. Every face
// is returned as a base64 PNG and cached by what it shows, so an unchanged
// key yields the very same string and change detection is a string comparison.
internal static class Tiles
{
    public const int ImageSize = 80;

    // The Plugin Service falls back to the action's display name when the text is
    // empty or whitespace; a zero-width space gives a genuinely blank label.
    public const string Blank = "\u200B";

    private const int MaxLabelChars = 10;
    private const int Scale = 3; // 16 px glyph -> 48 px
    private const int Inset = 2;
    private const int Inner = ImageSize - (2 * Inset);

    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public static string FaceImage(Face face, bool flash = false) =>
        Cache.GetOrAdd(
            $"face|{face.Icon}|{face.Mode}|{face.Colour.R},{face.Colour.G},{face.Colour.B}|{face.Caption}|{(flash ? 1 : 0)}",
            _ => Convert.ToBase64String(RenderFace(face, flash)));

    public static string ConnectionImage(ConnectionStatus status, string caption) =>
        Cache.GetOrAdd($"conn|{status}|{caption}", _ => Convert.ToBase64String(RenderConnection(status, caption)));

    // Rounded square in the state colour with the glyph on it and, when the
    // state has a word, a one-line caption underneath. `flash` is the brief
    // white-out after a press on a stateless key.
    public static byte[] RenderFace(Face face, bool flash = false)
    {
        var c = new Canvas(ImageSize, ImageSize);
        var (background, ink) = face.Mode switch
        {
            Mode.Dim => (face.Colour, Colour.DimInk),
            Mode.Unavailable or Mode.Missing => (face.Colour, Colour.UnavailableInk),
            Mode.Offline => (Colour.Dim, new Rgb(110, 110, 116)),
            Mode.Unset => (new Rgb(36, 36, 40), new Rgb(80, 80, 86)),
            _ => (face.Colour, Colour.Ink),
        };
        if (flash)
        {
            background = Colour.White;
            ink = Colour.Ink;
        }

        c.FillRoundedRect(Inset, Inset, Inner, Inner, 14, background);
        if (face.Mode == Mode.Unset)
        {
            // Dotted frame marks a key without an entity.
            for (var i = 8; i < ImageSize - 8; i += 6)
            {
                c.FillRect(i, 6, 3, 2, ink);
                c.FillRect(i, ImageSize - 8, 3, 2, ink);
                c.FillRect(6, i, 2, 3, ink);
                c.FillRect(ImageSize - 8, i, 2, 3, ink);
            }
        }

        const int glyphSize = Icons.Size * Scale;
        var captionHeight = face.Caption.Length > 0 ? 7 + 6 : 0;

        // Centre the glyph in the space above the caption.
        var top = Canvas.Round((ImageSize - captionHeight - glyphSize) / 2.0);
        c.Bitmap(Icons.Glyphs[face.Icon], (ImageSize - glyphSize) / 2, top, Scale, ink);
        if (face.Caption.Length > 0)
        {
            var gap = Canvas.TextWidth(face.Caption, 1) <= Inner - 8 ? 1 : 0;
            c.TextCentered(Cut(face.Caption, 12), ImageSize / 2, ImageSize - 8 - 7, 1, ink, gap);
        }

        return c.ToPng();
    }

    // Connection key: the Home Assistant logomark, green when subscribed, red
    // when the token is rejected, grey while connecting or down.
    public static byte[] RenderConnection(ConnectionStatus status, string caption)
    {
        var c = new Canvas(ImageSize, ImageSize);
        var background = status switch
        {
            ConnectionStatus.Connected => Colour.On,
            ConnectionStatus.Auth => Colour.Alert,
            ConnectionStatus.Connecting => new Rgb(84, 96, 120),
            _ => Colour.Dim,
        };
        var ink = status switch
        {
            ConnectionStatus.Connected => Colour.Ink,
            ConnectionStatus.Offline or ConnectionStatus.Unconfigured => Colour.DimInk,
            _ => Colour.White,
        };
        c.FillRoundedRect(Inset, Inset, Inner, Inner, 14, background);
        c.Mask(Logo.Alpha, Logo.Size, (ImageSize - Logo.Size) / 2, 8, ink);
        if (caption.Length > 0)
        {
            c.TextCentered(Cut(caption, 12), ImageSize / 2, ImageSize - 15, 1, ink, 1);
        }

        return c.ToPng();
    }

    public static string LabelText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Blank;
        }

        var runes = text.EnumerateRunes().ToList();
        return runes.Count > MaxLabelChars ? string.Concat(runes.Take(MaxLabelChars - 1)) + "…" : text;
    }

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
}
