using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Glasstake.Editing.Guides;

/// <summary>
/// A picture as Bgra32 pixels.
/// </summary>
public sealed class GuidePixels(int width, int height, byte[] pixels)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels;

    public static GuidePixels Load(string path)
    {
        BitmapSource source;

        using (var stream = new MemoryStream(File.ReadAllBytes(path)))
            source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        if (source.Format != PixelFormats.Bgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var pixels = new byte[source.PixelWidth * 4 * source.PixelHeight];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return new GuidePixels(source.PixelWidth, source.PixelHeight, pixels);
    }

    public GuidePixels Copy() => new(Width, Height, (byte[])Pixels.Clone());

    /// <summary>
    /// The part of the picture inside the rectangle (clipped to the picture), with <paramref name="margin"/> pixels of
    /// <paramref name="background"/> around it. Only the rectangle's own pixels are kept, so what is around it in this
    /// picture never shows.
    /// </summary>
    public GuidePixels Crop(int x, int y, int width, int height, int margin, Color background)
    {
        var left = Math.Clamp(x, 0, Width);
        var top = Math.Clamp(y, 0, Height);
        var right = Math.Clamp(x + width, left, Width);
        var bottom = Math.Clamp(y + height, top, Height);
        margin = Math.Max(0, margin);

        var result = new GuidePixels(right - left + 2 * margin, bottom - top + 2 * margin, new byte[(right - left + 2 * margin) * (bottom - top + 2 * margin) * 4]);
        result.Fill(0, 0, result.Width, result.Height, background);

        for (var row = top; row < bottom; row++)
            Array.Copy(Pixels, (row * Width + left) * 4, result.Pixels, ((row - top + margin) * result.Width + margin) * 4, (right - left) * 4);

        return result;
    }

    /// <summary>
    /// An outline of <paramref name="thickness"/> pixels drawn outside the rectangle (so the element itself stays
    /// visible), clipped to the picture.
    /// </summary>
    public void Outline(int x, int y, int width, int height, int thickness, Color color)
    {
        Fill(x - thickness, y - thickness, width + 2 * thickness, thickness, color);
        Fill(x - thickness, y + height, width + 2 * thickness, thickness, color);
        Fill(x - thickness, y, thickness, height, color);
        Fill(x + width, y, thickness, height, color);
    }

    public void Fill(int x, int y, int width, int height, Color color)
    {
        var left = Math.Max(0, x);
        var top = Math.Max(0, y);
        var right = Math.Min(Width, x + width);
        var bottom = Math.Min(Height, y + height);

        for (var row = top; row < bottom; row++)
        {
            for (var column = left; column < right; column++)
            {
                var i = (row * Width + column) * 4;
                Pixels[i] = color.B;
                Pixels[i + 1] = color.G;
                Pixels[i + 2] = color.R;
                Pixels[i + 3] = 255;
            }
        }
    }

    /// <summary>
    /// The color at a pixel, for tests and checks.
    /// </summary>
    public Color At(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return Color.FromArgb(Pixels[i + 3], Pixels[i + 2], Pixels[i + 1], Pixels[i]);
    }
}

/// <summary>
/// Writes PNG files that depend only on their pixels: no time, no software name, no color profile, a fixed compression.
/// A guide's screenshots are committed to a docs repository, so a screenshot that did not change must not show up in a
/// diff. Screenshots are opaque, so they are stored as RGB.
/// </summary>
public static class GuidePng
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Encode(GuidePixels picture)
    {
        var width = picture.Width;
        var height = picture.Height;
        var rowLength = width * 3;
        var raw = new byte[rowLength];
        var prior = new byte[rowLength];
        var filtered = new byte[4][];

        for (var f = 0; f < filtered.Length; f++)
            filtered[f] = new byte[rowLength];

        using var compressed = new MemoryStream();

        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
        {
            for (var y = 0; y < height; y++)
            {
                var source = y * width * 4;

                for (var x = 0; x < width; x++)
                {
                    raw[x * 3] = picture.Pixels[source + x * 4 + 2];
                    raw[x * 3 + 1] = picture.Pixels[source + x * 4 + 1];
                    raw[x * 3 + 2] = picture.Pixels[source + x * 4];
                }

                var best = Filter(raw, prior, filtered);
                zlib.WriteByte((byte)(best + 1));
                zlib.Write(filtered[best]);

                (raw, prior) = (prior, raw);
            }
        }

        using var output = new MemoryStream();
        output.Write(Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; //Bits per channel.
        header[9] = 2; //RGB.
        Chunk(output, "IHDR", header);
        Chunk(output, "IDAT", compressed.ToArray());
        Chunk(output, "IEND", []);

        return output.ToArray();
    }

    /// <summary>
    /// Writes the file only when its bytes differ, so an unchanged screenshot keeps its file (and its time stamp).
    /// </summary>
    /// <returns>True if the file was written.</returns>
    public static bool Write(string path, byte[] png)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(png))
            return false;

        var temp = path + ".tmp";
        File.WriteAllBytes(temp, png);
        File.Move(temp, path, true);
        return true;
    }

    /// <summary>
    /// Filters Sub, Up, Average and Paeth (types 1 to 4) into <paramref name="filtered"/> and returns the index of the one
    /// with the smallest sum of absolute values, the usual guess for what compresses best.
    /// </summary>
    private static int Filter(byte[] raw, byte[] prior, byte[][] filtered)
    {
        var best = 0;
        var bestSum = long.MaxValue;

        for (var type = 0; type < 4; type++)
        {
            var target = filtered[type];
            long sum = 0;

            for (var i = 0; i < raw.Length; i++)
            {
                int left = i >= 3 ? raw[i - 3] : 0;
                int up = prior[i];
                int upLeft = i >= 3 ? prior[i - 3] : 0;

                var predicted = type switch
                {
                    0 => left,
                    1 => up,
                    2 => (left + up) / 2,
                    _ => Paeth(left, up, upLeft)
                };

                var value = (byte)(raw[i] - predicted);
                target[i] = value;
                sum += value < 128 ? value : 256 - value;
            }

            if (sum < bestSum)
            {
                bestSum = sum;
                best = type;
            }
        }

        return best;
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);

        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);

        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);

        var crc = Crc(Crc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;

        for (var k = 0; k < 8; k++)
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;

        return c;
    }).ToArray();

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);

        return crc;
    }
}
