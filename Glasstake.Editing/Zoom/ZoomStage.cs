using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Export;

namespace Glasstake.Editing.Zoom;

/// <summary>
/// The zoom stage of an export and the zoomed frames for previews: frames split where the view moves, each painted
/// with its view by <see cref="ZoomPainter"/>.
/// </summary>
public static class ZoomStage
{
    /// <summary>
    /// The longest sub-frame while a zoom moves, for a frame rate (30 fps → 33 ms).
    /// </summary>
    public static int StepFor(int fps) => Math.Max(10, 1000 / Math.Clamp(fps, 1, 100));

    /// <summary>
    /// The frames of an export with <paramref name="track"/>: split while the view moves (at most
    /// <paramref name="stepMs"/> each) and the painter that shows each one's view. The duration stays the same.
    /// </summary>
    public static (List<ExportFrame> Frames, ZoomPainter Painter) Apply(IReadOnlyList<ExportFrame> frames, ZoomTrack track, int stepMs)
    {
        var split = track.Split(frames.Select(s => s.DelayMs).ToList(), stepMs);
        var result = split.Select(s => frames[s.Index] with { DelayMs = s.DelayMs }).ToList();
        return (result, new ZoomPainter(split.Select(s => s.View).ToList(), track));
    }

    /// <summary>
    /// The frame at <paramref name="framePath"/> showing <paramref name="view"/> (null: as filmed), scaled down to at
    /// most <paramref name="maxWidth"/> pixels wide. Frozen, so any thread may use it.
    /// </summary>
    public static BitmapSource Preview(string framePath, ZoomRect? view, int maxWidth)
    {
        var (pixels, width, height) = Read(framePath);
        var zoomed = new uint[pixels.Length];
        ZoomRenderer.Render(pixels, width, height, view, zoomed);

        var resize = new Resize(Math.Max(16, maxWidth), null);
        var (w, h) = resize.OutputSize(width, height);
        var target = new uint[w * h];
        resize.Paint(zoomed, width, height, target);

        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, target, w * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// The frame of <paramref name="recording"/> shown at <paramref name="ms"/> with its saved zooms, as PNG.
    /// </summary>
    public static byte[] PreviewPng(Recording recording, int ms, int maxWidth, ZoomTrack? track = null)
    {
        track ??= ZoomPlan.For(recording);
        var index = Timeline.FrameAt(recording.Frames, ms);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Preview(recording.Frames[index].Path, track?.ViewAt(ms), maxWidth)));

        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Paints <paramref name="view"/> into the PNG at <paramref name="path"/> (same size).
    /// </summary>
    internal static void PaintFile(string path, ZoomRect view)
    {
        var (pixels, width, height) = Read(path);
        var zoomed = new uint[pixels.Length];
        ZoomRenderer.Render(pixels, width, height, view, zoomed);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, zoomed, width * 4)));

        using var stream = File.Create(path);
        encoder.Save(stream);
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
