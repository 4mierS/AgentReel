using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Export;

namespace Glasstake.Editing.Style;

/// <summary>
/// One frame with a look, for the agent (PNG) and Studio's inspector (bitmap). Uses the same renderer as the export.
/// </summary>
public static class StylePreview
{
    /// <summary>
    /// The frame at <paramref name="framePath"/> with <paramref name="style"/> (null: as filmed), scaled down to at most
    /// <paramref name="maxWidth"/> pixels wide. The bitmap is frozen, so any thread may use it.
    /// </summary>
    public static BitmapSource Render(string framePath, VideoStyle? style, int maxWidth)
    {
        var (pixels, width, height) = Read(framePath);
        IFramePainter? painter = style == null ? null : new StyleRenderer(style);
        painter = painter.Then(new Resize(Math.Max(16, maxWidth), null));

        var (w, h) = painter!.OutputSize(width, height);
        var target = new uint[w * h];
        painter.Paint(pixels, width, height, target);

        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, target, w * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public static byte[] RenderPng(string framePath, VideoStyle? style, int maxWidth)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(framePath, style, maxWidth)));

        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static (uint[] Pixels, int Width, int Height) Read(string path)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource source = decoder.Frames[0];

        if (source.Format != PixelFormats.Bgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var pixels = new uint[source.PixelWidth * source.PixelHeight];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return (pixels, source.PixelWidth, source.PixelHeight);
    }
}
