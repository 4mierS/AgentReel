using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Glasstake.Direct.Visual;

/// <summary>
/// A picture as plain BGRA bytes (row by row, 4 bytes per pixel, no padding): what step frames are stored and
/// compared as. Pure data, so <see cref="VisualDrift"/> runs without a desktop.
/// </summary>
public sealed class Picture
{
    public int Width { get; }

    public int Height { get; }

    /// <summary>
    /// B, G, R, A per pixel.
    /// </summary>
    public byte[] Pixels { get; }

    public Picture(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0 || pixels.Length != width * height * 4)
            throw new ArgumentException("The pixels do not fit the size.", nameof(pixels));

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    /// <summary>
    /// A frame of one color (tests, backgrounds).
    /// </summary>
    public static Picture Filled(int width, int height, byte r, byte g, byte b)
    {
        var pixels = new byte[width * height * 4];

        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new Picture(width, height, pixels);
    }

    public (byte R, byte G, byte B) this[int x, int y]
    {
        get
        {
            var i = (y * Width + x) * 4;
            return (Pixels[i + 2], Pixels[i + 1], Pixels[i]);
        }
    }

    public void Set(int x, int y, byte r, byte g, byte b)
    {
        var i = (y * Width + x) * 4;
        Pixels[i] = b;
        Pixels[i + 1] = g;
        Pixels[i + 2] = r;
        Pixels[i + 3] = 255;
    }

    /// <summary>
    /// Paints a rectangle (clipped to the frame).
    /// </summary>
    public void Fill(int x, int y, int width, int height, byte r, byte g, byte b)
    {
        for (var yy = Math.Max(0, y); yy < Math.Min(Height, y + height); yy++)
        for (var xx = Math.Max(0, x); xx < Math.Min(Width, x + width); xx++)
            Set(xx, yy, r, g, b);
    }

    public Picture Clone() => new(Width, Height, (byte[])Pixels.Clone());

    public static Picture From(BitmapSource source)
    {
        var bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);

        //Windows rendered by PrintWindow come without alpha (Bgr32 → 0 or garbage); a frame is always opaque.
        for (var i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;

        return new Picture(bgra.PixelWidth, bgra.PixelHeight, pixels);
    }

    public BitmapSource ToBitmap()
    {
        var bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, Pixels, Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public static Picture Load(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return From(decoder.Frames[0]);
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(ToBitmap()));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
