using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Editing.Style;
using Glasstake.Export;

namespace Glasstake.Editing.Cursor;

/// <summary>
/// Where a recording's cursor settings live: cursor.json next to its look's style.json (<see cref="StyleLocation"/>:
/// the shot list folder for filmed videos, the original hand recording's folder otherwise), and an optional per-video
/// override in the recording's own folder that wins over it.
/// </summary>
/// <param name="Folder">The shared folder (shot list or original recording).</param>
/// <param name="ShotList">The shot list's name, null for a hand recording.</param>
/// <param name="OwnFolder">The recording's own folder when it differs from <paramref name="Folder"/> (a take, a version,
/// an edit), else null: then the shared settings are the recording's own.</param>
public sealed record CursorLocation(string Folder, string? ShotList, string? OwnFolder)
{
    public static CursorLocation Of(Recording recording)
    {
        StyleLocation style;

        try
        {
            style = StyleLocation.Of(recording);
        }
        catch (ArgumentException)
        {
            style = new StyleLocation(recording.Folder, null);
        }

        var own = string.Equals(Path.GetFullPath(style.Folder).TrimEnd('\\', '/'), Path.GetFullPath(recording.Folder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) ? null : recording.Folder;
        return new CursorLocation(style.Folder, style.ShotList, own);
    }

    public static CursorLocation ForShotList(string name, Glasstake.Direct.ShotListStore? store = null)
    {
        var style = StyleLocation.ForShotList(name, store);
        return new CursorLocation(style.Folder, style.ShotList, null);
    }

    /// <summary>
    /// The settings the export uses: the recording's own override, else the shared ones, else null (no cursor).
    /// </summary>
    public CursorSettings? Effective() => (OwnFolder == null ? null : CursorSettings.Load(OwnFolder)) ?? CursorSettings.Load(Folder);

    /// <summary>
    /// True when the recording has its own settings.
    /// </summary>
    public bool HasOverride => OwnFolder != null && File.Exists(Path.Combine(OwnFolder, CursorSettings.FileName));
}

/// <summary>
/// The cursor's part of an export (A4): frames split where the cursor moves or a click effect plays, and the painter
/// that draws the cursor on each frame at its time (<see cref="ITimedPainter"/>). It paints on the frames as filmed,
/// before a zoom and before the look, so it zooms with the content and sits inside the window.
/// </summary>
public sealed record CursorStage(IReadOnlyList<ExportFrame> Frames, IFramePainter Painter, CursorMotion Motion)
{
    /// <summary>
    /// Shortest frame piece while the cursor moves, about 30 frames a second.
    /// </summary>
    public const int DefaultStepMs = 33;

    /// <summary>
    /// The stage for <paramref name="recording"/> with its own settings (<see cref="CursorLocation.Effective"/>) or
    /// <paramref name="settings"/>; null when the cursor is off or there is nothing to draw.
    /// </summary>
    /// <param name="frames">The frames to export, in the recording's time.</param>
    /// <param name="stepMs">Shortest piece of a split frame (1000 / the export's frame rate).</param>
    public static CursorStage? For(Recording recording, IReadOnlyList<ExportFrame> frames, int stepMs = DefaultStepMs, CursorSettings? settings = null)
    {
        settings ??= CursorLocation.Of(recording).Effective();

        if (settings is not { Enabled: true } || CursorSource.MotionFor(recording, settings.Smoothing) is not { } motion)
            return null;

        return new CursorStage(CursorFrames.Split(frames, motion.Busy(), stepMs), new CursorPainter(motion, settings), motion);
    }
}

/// <summary>
/// Draws the cursor at the time the exporter seeks to.
/// </summary>
public sealed class CursorPainter(CursorMotion motion, CursorSettings settings) : IFramePainter, ITimedPainter
{
    private int _time;

    public (int Width, int Height) OutputSize(int width, int height) => (width, height);

    public void Seek(int timeMs) => _time = timeMs;

    public void Paint(uint[] source, int width, int height, uint[] target)
    {
        if (!ReferenceEquals(source, target))
            Array.Copy(source, target, width * height);

        CursorDrawing.Paint(target, width, height, motion.At(_time), settings);
    }
}

/// <summary>
/// One frame with the cursor, for the agent (PNG) and Studio's inspector (bitmap): the moment just after a click, so
/// the click effect shows.
/// </summary>
public static class CursorPreview
{
    /// <summary>
    /// The frame at <paramref name="timeMs"/> (null: just after the first click, or the middle of the recording) with
    /// the cursor, scaled down to at most <paramref name="maxWidth"/> pixels wide. Null when the recording has no frames.
    /// The bitmap is frozen.
    /// </summary>
    public static (BitmapSource Image, int TimeMs, bool Drawn)? Render(Recording recording, CursorSettings? settings, int maxWidth, int? timeMs = null)
    {
        if (recording.Frames.Count == 0)
            return null;

        var motion = settings is { Enabled: true } ? CursorSource.MotionFor(recording, settings.Smoothing) : null;
        var time = Math.Clamp(timeMs ?? (motion?.Clicks.Count > 0 ? motion.Clicks[0].Ms + CursorMotion.EffectMs / 4 : recording.Duration / 2), 0, Math.Max(0, recording.Duration - 1));

        var (pixels, width, height) = Read(FrameAt(recording, time));
        IFramePainter? painter = motion == null ? null : new CursorPainter(motion, settings!);
        (painter as ITimedPainter)?.Seek(time);
        painter = painter.Then(new Resize(Math.Max(16, maxWidth), null));

        var (w, h) = painter!.OutputSize(width, height);
        var target = new uint[w * h];
        painter.Paint(pixels, width, height, target);

        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, target, w * 4);
        bitmap.Freeze();
        return (bitmap, time, motion != null);
    }

    public static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));

        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// The frame that shows at <paramref name="timeMs"/>.
    /// </summary>
    public static string FrameAt(Recording recording, int timeMs)
    {
        var elapsed = 0;

        foreach (var frame in recording.Frames)
        {
            elapsed += frame.Delay;

            if (timeMs < elapsed)
                return frame.Path;
        }

        return recording.Frames[^1].Path;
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
