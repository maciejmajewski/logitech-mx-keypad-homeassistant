namespace Loupedeck.HomeAssistantPlugin;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

internal readonly record struct Rgb(byte R, byte G, byte B);

// Dependency-free RGBA canvas, 5x7 pixel font and PNG encoder.
// The encoder is adapted from herdr-logi-plugin (MIT, Niklas Berglund); see NOTICE.md.
internal sealed class Canvas
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public Canvas(int width, int height)
    {
        this.Width = width;
        this.Height = height;
        this.Data = new byte[width * height * 4];
    }

    public int Width { get; }

    public int Height { get; }

    // RGBA, row by row.
    public byte[] Data { get; }

    // JavaScript's Math.round: halves round up. Kept so faces match the
    // pixel positions of the original TypeScript renderer.
    public static int Round(double value) => (int)Math.Floor(value + 0.5);

    public static int TextWidth(string text, int scale, int? gap = null)
    {
        var n = text.EnumerateRunes().Count();
        return n == 0 ? 0 : (n * 5 * scale) + ((n - 1) * (gap ?? scale));
    }

    public void Set(int x, int y, Rgb rgb, byte alpha = 255)
    {
        if (x < 0 || y < 0 || x >= this.Width || y >= this.Height)
        {
            return;
        }

        var o = ((y * this.Width) + x) * 4;
        this.Data[o] = rgb.R;
        this.Data[o + 1] = rgb.G;
        this.Data[o + 2] = rgb.B;
        this.Data[o + 3] = alpha;
    }

    public (Rgb Rgb, byte Alpha) Get(int x, int y)
    {
        var o = ((y * this.Width) + x) * 4;
        return (new Rgb(this.Data[o], this.Data[o + 1], this.Data[o + 2]), this.Data[o + 3]);
    }

    public void FillRect(int x0, int y0, int w, int h, Rgb rgb)
    {
        for (var y = y0; y < y0 + h; y++)
        {
            for (var x = x0; x < x0 + w; x++)
            {
                this.Set(x, y, rgb);
            }
        }
    }

    // Filled rounded rectangle; `radius` rounds the corners.
    public void FillRoundedRect(int x0, int y0, int w, int h, int radius, Rgb rgb)
    {
        for (var y = y0; y < y0 + h; y++)
        {
            for (var x = x0; x < x0 + w; x++)
            {
                var cx = x < x0 + radius ? x0 + radius : x >= x0 + w - radius ? x0 + w - radius - 1 : x;
                var cy = y < y0 + radius ? y0 + radius : y >= y0 + h - radius ? y0 + h - radius - 1 : y;
                if (Math.Sqrt(((x - cx) * (x - cx)) + ((y - cy) * (y - cy))) <= radius)
                {
                    this.Set(x, y, rgb);
                }
            }
        }
    }

    // Draws `text` in the 5x7 font at integer `scale`, left-aligned at (x, y).
    // `gap` is the space between glyphs in pixels (default one scaled pixel).
    public void Text(string text, int x, int y, int scale, Rgb rgb, int? gap = null)
    {
        var cx = x;
        foreach (var rune in text.ToUpperInvariant().EnumerateRunes())
        {
            var glyph = Font.Glyphs.TryGetValue(rune.ToString(), out var known) ? known : Font.Glyphs["?"];
            for (var row = 0; row < 7; row++)
            {
                for (var col = 0; col < 5; col++)
                {
                    if (glyph[row][col] == '#')
                    {
                        this.FillRect(cx + (col * scale), y + (row * scale), scale, scale, rgb);
                    }
                }
            }

            cx += (5 * scale) + (gap ?? scale);
        }
    }

    // Draws `text` centred horizontally around `centerX`.
    public void TextCentered(string text, double centerX, int y, int scale, Rgb rgb, int? gap = null)
    {
        var width = TextWidth(text, scale, gap);
        this.Text(text, Round(centerX - (width / 2.0)), y, scale, rgb, gap);
    }

    // Draws a bitmap (rows of '#' lit / '.' off, as in the font) at integer
    // `scale`, top-left at (x, y).
    public void Bitmap(IReadOnlyList<string> rows, int x, int y, int scale, Rgb rgb)
    {
        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                if (rows[r][c] == '#')
                {
                    this.FillRect(x + (c * scale), y + (r * scale), scale, scale, rgb);
                }
            }
        }
    }

    // Draws an alpha mask (one byte per pixel, row by row, `size` wide and
    // high) in `rgb`, blending over whatever is already on the canvas.
    public void Mask(ReadOnlySpan<byte> alpha, int size, int x0, int y0, Rgb rgb)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var a = alpha[(y * size) + x];
                var px = x0 + x;
                var py = y0 + y;
                if (a == 0 || px < 0 || py < 0 || px >= this.Width || py >= this.Height)
                {
                    continue;
                }

                var o = ((py * this.Width) + px) * 4;
                var under = this.Data[o + 3];
                if (a == 255 || under == 0)
                {
                    this.Set(px, py, rgb, under == 0 ? a : (byte)255);
                    continue;
                }

                var t = a / 255.0;
                this.Data[o] = (byte)Round((rgb.R * t) + (this.Data[o] * (1 - t)));
                this.Data[o + 1] = (byte)Round((rgb.G * t) + (this.Data[o + 1] * (1 - t)));
                this.Data[o + 2] = (byte)Round((rgb.B * t) + (this.Data[o + 2] * (1 - t)));
            }
        }
    }

    public byte[] ToPng()
    {
        var stride = (this.Width * 4) + 1;
        var raw = new byte[stride * this.Height];
        for (var y = 0; y < this.Height; y++)
        {
            // Filter byte 0 (None) then the row.
            Array.Copy(this.Data, y * this.Width * 4, raw, (y * stride) + 1, this.Width * 4);
        }

        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), (uint)this.Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)this.Height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA

        using var png = new MemoryStream();
        png.Write(Signature);
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", Deflate(raw));
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static byte[] Deflate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, true))
        {
            zlib.Write(raw);
        }

        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        stream.Write(number);
        var body = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, body);
        data.CopyTo(body, 4);
        stream.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(body));
        stream.Write(number);
    }

    private static uint Crc32(byte[] buffer)
    {
        var c = 0xffffffffu;
        foreach (var b in buffer)
        {
            c = CrcTable[(c ^ b) & 0xff] ^ (c >> 8);
        }

        return c ^ 0xffffffffu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}

// 5x7 glyphs. Rows top to bottom, '#' is lit.
internal static class Font
{
    public static readonly IReadOnlyDictionary<string, string[]> Glyphs = new Dictionary<string, string[]>
    {
        [" "] = [".....", ".....", ".....", ".....", ".....", ".....", "....."],
        ["0"] = [".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###."],
        ["1"] = ["..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###."],
        ["2"] = [".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####"],
        ["3"] = ["#####", "...#.", "..#..", "...#.", "....#", "#...#", ".###."],
        ["4"] = ["...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#."],
        ["5"] = ["#####", "#....", "####.", "....#", "....#", "#...#", ".###."],
        ["6"] = ["..##.", ".#...", "#....", "####.", "#...#", "#...#", ".###."],
        ["7"] = ["#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..."],
        ["8"] = [".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###."],
        ["9"] = [".###.", "#...#", "#...#", ".####", "....#", "...#.", ".##.."],
        ["A"] = [".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"],
        ["B"] = ["####.", "#...#", "#...#", "####.", "#...#", "#...#", "####."],
        ["C"] = [".###.", "#...#", "#....", "#....", "#....", "#...#", ".###."],
        ["D"] = ["###..", "#..#.", "#...#", "#...#", "#...#", "#..#.", "###.."],
        ["E"] = ["#####", "#....", "#....", "####.", "#....", "#....", "#####"],
        ["F"] = ["#####", "#....", "#....", "####.", "#....", "#....", "#...."],
        ["G"] = [".###.", "#...#", "#....", "#.###", "#...#", "#...#", ".####"],
        ["H"] = ["#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"],
        ["I"] = [".###.", "..#..", "..#..", "..#..", "..#..", "..#..", ".###."],
        ["J"] = ["..###", "...#.", "...#.", "...#.", "...#.", "#..#.", ".##.."],
        ["K"] = ["#...#", "#..#.", "#.#..", "##...", "#.#..", "#..#.", "#...#"],
        ["L"] = ["#....", "#....", "#....", "#....", "#....", "#....", "#####"],
        ["M"] = ["#...#", "##.##", "#.#.#", "#.#.#", "#...#", "#...#", "#...#"],
        ["N"] = ["#...#", "#...#", "##..#", "#.#.#", "#..##", "#...#", "#...#"],
        ["O"] = [".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
        ["P"] = ["####.", "#...#", "#...#", "####.", "#....", "#....", "#...."],
        ["Q"] = [".###.", "#...#", "#...#", "#...#", "#.#.#", "#..#.", ".##.#"],
        ["R"] = ["####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#"],
        ["S"] = [".####", "#....", "#....", ".###.", "....#", "....#", "####."],
        ["T"] = ["#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#.."],
        ["U"] = ["#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
        ["V"] = ["#...#", "#...#", "#...#", "#...#", "#...#", ".#.#.", "..#.."],
        ["W"] = ["#...#", "#...#", "#...#", "#.#.#", "#.#.#", "##.##", "#...#"],
        ["X"] = ["#...#", "#...#", ".#.#.", "..#..", ".#.#.", "#...#", "#...#"],
        ["Y"] = ["#...#", "#...#", ".#.#.", "..#..", "..#..", "..#..", "..#.."],
        ["Z"] = ["#####", "....#", "...#.", "..#..", ".#...", "#....", "#####"],
        ["-"] = [".....", ".....", ".....", "#####", ".....", ".....", "....."],
        ["+"] = [".....", "..#..", "..#..", "#####", "..#..", "..#..", "....."],
        ["."] = [".....", ".....", ".....", ".....", ".....", ".##..", ".##.."],
        [":"] = [".....", ".##..", ".##..", ".....", ".##..", ".##..", "....."],
        ["/"] = ["....#", "....#", "...#.", "..#..", ".#...", "#....", "#...."],
        ["!"] = ["..#..", "..#..", "..#..", "..#..", "..#..", ".....", "..#.."],
        ["?"] = [".###.", "#...#", "....#", "...#.", "..#..", ".....", "..#.."],
        [">"] = ["#....", ".#...", "..#..", "...#.", "..#..", ".#...", "#...."],
        ["<"] = ["....#", "...#.", "..#..", ".#...", "..#..", "...#.", "....#"],
        ["^"] = ["..#..", ".#.#.", "#...#", ".....", ".....", ".....", "....."],
        ["#"] = [".#.#.", ".#.#.", "#####", ".#.#.", "#####", ".#.#.", ".#.#."],
        ["%"] = ["##..#", "##.#.", "...#.", "..#..", ".#...", ".#.##", "#..##"],
    };
}
