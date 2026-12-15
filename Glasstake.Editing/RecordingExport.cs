using System.IO;
using Glasstake.Core;
using Glasstake.Editing.Style;
using Glasstake.Editing.Zoom;
using Glasstake.Export;

namespace Glasstake.Editing;

/// <summary>
/// Exports a recording with Glasstake's own encoders (see <see cref="Exporter"/>), using the defaults from the settings,
/// an export preset or explicit settings, and the recording's look (<see cref="VideoStyle"/>).
/// </summary>
public static class RecordingExport
{
    public static readonly string[] Formats = ["gif", "apng", "mp4"];

    /// <summary>
    /// The format for a name like "gif" or ".mp4". Throws <see cref="ArgumentException"/> for unsupported formats.
    /// </summary>
    public static ExportFormat Parse(string format) => format.Trim().TrimStart('.').ToLowerInvariant() switch
    {
        "gif" => ExportFormat.Gif,
        "apng" or "png" => ExportFormat.Apng,
        "mp4" => ExportFormat.Mp4,
        _ => throw new ArgumentException($"Unsupported format '{format}'. Use one of: {string.Join(", ", Formats)}.")
    };

    public static string ExtensionOf(ExportFormat format) => format switch
    {
        ExportFormat.Gif => ".gif",
        ExportFormat.Apng => ".png",
        ExportFormat.Mp4 => ".mp4",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>
    /// Videos\Glasstake\&lt;recording id&gt;.&lt;extension&gt;.
    /// </summary>
    public static string DefaultPath(Recording recording, ExportFormat format) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Glasstake", recording.Id + ExtensionOf(format));

    public static ExportRequest RequestFor(Recording recording, ExportFormat format, string outputPath) =>
        RequestFor(recording, new ExportSettings(format), StyleLocation.Of(recording).Load(), outputPath);

    /// <summary>
    /// The request for an export with <paramref name="settings"/> (a preset or explicit values) and a look
    /// (<paramref name="style"/>, null for the frames as filmed). The look is painted at the recording's size first, then
    /// the result is scaled down to fit the settings, so padding and corners keep their proportions in every preset.
    /// </summary>
    public static ExportRequest RequestFor(Recording recording, ExportSettings settings, VideoStyle? style, string outputPath) =>
        RequestFor(recording, settings, style, ZoomPlan.For(recording), outputPath);

    /// <summary>
    /// The request with an explicit zoom track (null: no zoom). Stages in order: zoom (crop and scale, same size; frames
    /// are split while a zoom moves), look, size of the settings.
    /// </summary>
    public static ExportRequest RequestFor(Recording recording, ExportSettings settings, VideoStyle? style, ZoomTrack? zoom, string outputPath)
    {
        var defaults = AppSettings.Current;
        var (width, height) = recording.Width > 0 && recording.Height > 0 ? (recording.Width, recording.Height) : SizeOf(recording.Frames[0].Path);
        IReadOnlyList<ExportFrame> frames = recording.Frames.Select(s => new ExportFrame(s.Path, s.Delay)).ToList();

        if (settings.Fps is { } fps && settings.Format != ExportFormat.Mp4)
            frames = FrameRates.Limit(frames, Math.Clamp(fps, 1, 100));

        IFramePainter? painter = style == null ? null : new StyleRenderer(style);

        #region Zoom (A2)
        //Before the look, so the framed window shows the zoomed picture; the frame size does not change. The zoom painter is
        //timed (seeked to each frame's start), so the cursor stage below may split the frames further. Chain: cursor → zoom → look.
        if (zoom is { IsEmpty: false } && zoom.Width == width && zoom.Height == height)
        {
            var step = ZoomStage.StepFor(settings.Fps ?? (settings.Format == ExportFormat.Mp4 ? defaults.Mp4Framerate : 25));
            var (split, zoomPainter) = ZoomStage.Apply(frames, zoom, step);
            frames = split;
            painter = ((IFramePainter)zoomPainter).Then(painter);
        }
        #endregion

        #region Cursor (A4)

        //The presentable cursor (cursor.json) paints on the frames as filmed, first in the chain: a zoom then magnifies it
        //with the content, and the look puts it inside the window. Frames are split where it moves.
        var cursorStep = settings.Format == ExportFormat.Mp4 ? 1000 / Math.Clamp(settings.Fps ?? defaults.Mp4Framerate, 1, 120) : settings.Fps is { } cursorFps ? 1000 / Math.Clamp(cursorFps, 1, 100) : 40;

        if (Cursor.CursorStage.For(recording, frames, Math.Max(cursorStep, 10)) is { } cursor)
        {
            frames = cursor.Frames;
            painter = cursor.Painter.Then(painter);
        }

        #endregion

        return new ExportRequest(frames, width, height, settings.Format, outputPath)
        {
            Painter = painter.Then(settings.Painter),
            Gif = new GifOptions(Dither: settings.Dither ?? defaults.GifDither),
            Mp4 = new Mp4Options(Fps: Math.Clamp(settings.Fps ?? defaults.Mp4Framerate, 1, 120), BitsPerSecond: settings.BitsPerSecond)
        };
    }

    private static (int Width, int Height) SizeOf(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(stream, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    /// <summary>
    /// Exports with the recording's look (its style.json, see <see cref="StyleLocation"/>) and the default settings.
    /// </summary>
    public static Task ExportAsync(Recording recording, ExportFormat format, string outputPath, IProgress<ExportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Exporter.ExportAsync(RequestFor(recording, format, outputPath), progress, cancellationToken);

    public static Task ExportAsync(Recording recording, ExportSettings settings, VideoStyle? style, string outputPath, IProgress<ExportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Exporter.ExportAsync(RequestFor(recording, settings, style, outputPath), progress, cancellationToken);
}
