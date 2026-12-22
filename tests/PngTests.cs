namespace Loupedeck.HomeAssistantPlugin.Tests;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

public class PngTests
{
    private static readonly Face Lit = new("bulb", Mode.Lit, Colour.Light, string.Empty);

    [Fact]
    public void EncodesAWellFormedRgbaPngOfTheRequestedSize()
    {
        var png = Tiles.RenderFace(Lit);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }, png[..8]);
        var chunks = Chunks(png);
        Assert.Equal(["IHDR", "IDAT", "IEND"], chunks.Select(c => c.Type));
        var ihdr = chunks[0].Data;
        Assert.Equal((uint)Tiles.ImageSize, BinaryPrimitives.ReadUInt32BigEndian(ihdr));
        Assert.Equal((uint)Tiles.ImageSize, BinaryPrimitives.ReadUInt32BigEndian(ihdr.AsSpan(4)));
        Assert.Equal(8, ihdr[8]);
        Assert.Equal(6, ihdr[9]); // colour type RGBA
        Assert.Equal(((Tiles.ImageSize * 4) + 1) * Tiles.ImageSize, Inflate(chunks[1].Data).Length);
    }

    [Fact]
    public void AFaceHasAnOpaqueCentreInItsColourAndTransparentCorners()
    {
        var raw = Inflate(Chunks(Tiles.RenderFace(Lit))[1].Data);
        const int stride = (Tiles.ImageSize * 4) + 1;
        Assert.Equal(0, raw[4]); // alpha of (0, 0)

        // (10, 40) is on the background, left of the glyph.
        var o = (40 * stride) + 1 + (10 * 4);
        Assert.Equal(new byte[] { Colour.Light.R, Colour.Light.G, Colour.Light.B, 255 }, raw[o..(o + 4)]);
    }

    [Fact]
    public void EveryGlyphIsA16X16Bitmap()
    {
        Assert.Equal(30, Icons.Glyphs.Count);
        foreach (var (name, rows) in Icons.Glyphs)
        {
            Assert.True(rows.Length == Icons.Size, $"{name} has {rows.Length} rows");
            Assert.All(rows, row => Assert.True(row.Length == Icons.Size && row.All(ch => ch is '#' or '.'), $"{name} row '{row}'"));
            Assert.True(rows.Any(row => row.Contains('#')), $"{name} is blank");
        }
    }

    [Fact]
    public void BitmapsAreDrawnScaled()
    {
        var c = new Canvas(12, 12);
        c.Bitmap(["#.", ".#"], 0, 0, 3, Colour.White);
        Assert.Equal(255, c.Get(0, 0).Alpha);
        Assert.Equal(255, c.Get(2, 2).Alpha);
        Assert.Equal(0, c.Get(3, 0).Alpha);
        Assert.Equal(255, c.Get(3, 3).Alpha);
        Assert.Equal(255, c.Get(5, 5).Alpha);
        Assert.Equal(0, c.Get(6, 6).Alpha);
        Assert.Equal(((3 * 6) - 1) * 2, Canvas.TextWidth("ABC", 2));
    }

    [Fact]
    public void AMaskIsBlendedOverWhatIsThereAndAloneOnTransparentPixels()
    {
        var c = new Canvas(3, 1);
        c.Set(0, 0, new Rgb(0, 0, 0));
        c.Set(1, 0, new Rgb(0, 0, 0));
        c.Mask([255, 128, 128, 255, 255, 255, 255, 255, 255], 3, 0, 0, Colour.White); // only the first row lands on the canvas
        Assert.Equal((Colour.White, (byte)255), c.Get(0, 0));
        Assert.Equal((new Rgb(128, 128, 128), (byte)255), c.Get(1, 0));
        Assert.Equal((Colour.White, (byte)128), c.Get(2, 0));
    }

    [Fact]
    public void TheLogoMaskIs48X48AndTheConnectionFaceDiffersPerStatus()
    {
        Assert.Equal(Logo.Size * Logo.Size, Logo.Alpha.Length);
        Assert.Contains(Logo.Alpha, a => a == 255);
        var faces = Enum.GetValues<ConnectionStatus>().Select(status => Tiles.ConnectionImage(status, "X")).ToList();
        Assert.Equal(faces.Count - 1, faces.Distinct().Count()); // offline and unconfigured share a look
        Assert.Equal(Tiles.ConnectionImage(ConnectionStatus.Offline, "X"), Tiles.ConnectionImage(ConnectionStatus.Unconfigured, "X"));
    }

    [Fact]
    public void FacesAreCachedPerGlyphModeColourCaptionAndFlash()
    {
        Assert.Same(Tiles.FaceImage(Lit), Tiles.FaceImage(Lit with { }));
        Assert.NotEqual(Tiles.FaceImage(Lit), Tiles.FaceImage(Lit with { Mode = Mode.Dim, Colour = Colour.Dim }));
        Assert.NotEqual(Tiles.FaceImage(Lit), Tiles.FaceImage(Lit with { Caption = "OPEN" }));
        Assert.NotEqual(Tiles.FaceImage(Lit), Tiles.FaceImage(Lit, true));
    }

    [Fact]
    public void EveryFaceVariantRenders()
    {
        foreach (var icon in Icons.Glyphs.Keys)
        {
            foreach (var mode in Enum.GetValues<Mode>())
            {
                Assert.NotEmpty(Tiles.RenderFace(new Face(icon, mode, Colour.Light, "A LONG CAPTION")));
            }
        }
    }

    [Fact]
    public void LabelsAreTruncatedAndBlankLabelsBecomeAZeroWidthSpace()
    {
        Assert.Equal("\u200B", Tiles.LabelText(string.Empty));
        Assert.Equal("short", Tiles.LabelText("short"));
        Assert.Equal("exactly-10", Tiles.LabelText("exactly-10"));
        Assert.Equal("a-very-lo…", Tiles.LabelText("a-very-long-entity-name"));
    }

    private static List<(string Type, byte[] Data)> Chunks(byte[] png)
    {
        var chunks = new List<(string, byte[])>();
        var o = 8;
        while (o < png.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(o));
            chunks.Add((Encoding.ASCII.GetString(png, o + 4, 4), png[(o + 8)..(o + 8 + length)]));
            o += 12 + length;
        }

        return chunks;
    }

    private static byte[] Inflate(byte[] data)
    {
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }
}
