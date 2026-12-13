namespace Glasstake.Export;

/// <summary>
/// How a video is exported: format, the largest size, frame rate and quality. Null fields keep the defaults (the
/// recording's size, the settings' frame rate, a bitrate picked from the size). A preset is a named set of these;
/// explicit values given with a preset override its values.
/// </summary>
/// <param name="MaxWidth">Frames are scaled down to fit this width (never up); null keeps the width.</param>
/// <param name="MaxHeight">Frames are scaled down to fit this height (never up); null keeps the height.</param>
/// <param name="Fps">MP4: the constant frame rate. GIF/APNG: frames are merged so no frame shows shorter than 1/fps
/// seconds (fewer frames, smaller file); null keeps every frame.</param>
/// <param name="BitsPerSecond">MP4 only: the average bitrate; null picks one from the size and frame rate.</param>
/// <param name="Dither">GIF only: Floyd–Steinberg dithering; null keeps the setting.</param>
public sealed record ExportSettings(ExportFormat Format, int? MaxWidth = null, int? MaxHeight = null, int? Fps = null, int? BitsPerSecond = null, bool? Dither = null)
{
    /// <summary>
    /// The size a <paramref name="width"/> x <paramref name="height"/> frame is exported at: scaled down to fit, even
    /// numbers for MP4.
    /// </summary>
    public (int Width, int Height) SizeFor(int width, int height) => Resize.Fit(width, height, MaxWidth, MaxHeight, Format == ExportFormat.Mp4);

    /// <summary>
    /// The painter that scales frames to <see cref="SizeFor"/>, null without a size limit (the MP4 writer itself drops an
    /// odd last column or row).
    /// </summary>
    public IFramePainter? Painter => MaxWidth == null && MaxHeight == null ? null : new Resize(MaxWidth, MaxHeight, Format == ExportFormat.Mp4);
}

/// <param name="Id">Stable name for tools and files: youtube, help-center, email, gif-docs.</param>
/// <param name="Description">One line in English for the agent (Studio has its own texts).</param>
public sealed record ExportPreset(string Id, string Description, ExportSettings Settings);

public static class ExportPresets
{
    public static readonly ExportPreset YouTube = new("youtube", "MP4 up to 1920x1080, 30 fps, 8 Mbit/s: sharp enough for full screen.",
        new ExportSettings(ExportFormat.Mp4, 1920, 1080, 30, 8_000_000));

    public static readonly ExportPreset HelpCenter = new("help-center", "MP4 up to 1280x720, 30 fps, 2.5 Mbit/s: embedded in a help article.",
        new ExportSettings(ExportFormat.Mp4, 1280, 720, 30, 2_500_000));

    public static readonly ExportPreset Email = new("email", "Small MP4 up to 854x480, 15 fps, 0.6 Mbit/s: a few MB per minute, fits into an email.",
        new ExportSettings(ExportFormat.Mp4, 854, 480, 15, 600_000));

    public static readonly ExportPreset GifDocs = new("gif-docs", "GIF up to 800x600 at 10 fps: plays inline in Markdown docs and READMEs.",
        new ExportSettings(ExportFormat.Gif, 800, 600, 10, null, false));

    public static readonly IReadOnlyList<ExportPreset> All = [YouTube, HelpCenter, Email, GifDocs];

    /// <summary>
    /// The preset with this id (case and "_" or " " instead of "-" do not matter), null if there is none.
    /// </summary>
    public static ExportPreset? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        var key = id.Trim().Replace('_', '-').Replace(' ', '-');
        return All.FirstOrDefault(f => string.Equals(f.Id, key, StringComparison.OrdinalIgnoreCase));
    }
}

public static class ExportChoices
{
    /// <summary>
    /// The settings for a preset (or none) with explicit values on top. The format is the preset's unless
    /// <paramref name="format"/> is given (GIF without a preset). Throws <see cref="ArgumentException"/> with a message
    /// for the user or agent.
    /// </summary>
    public static ExportSettings Resolve(string? preset, ExportFormat? format = null, int? maxWidth = null, int? maxHeight = null, int? fps = null, int? bitrateKbps = null)
    {
        var found = ExportPresets.Find(preset);

        if (!string.IsNullOrWhiteSpace(preset) && found == null)
            throw new ArgumentException($"Unknown preset '{preset}'. Use one of: {string.Join(", ", ExportPresets.All.Select(s => s.Id))}.");

        if (maxWidth is < 16 or > 7680 || maxHeight is < 16 or > 4320)
            throw new ArgumentException("maxWidth must be between 16 and 7680 and maxHeight between 16 and 4320 pixels.");

        if (fps is < 1 or > 60)
            throw new ArgumentException("framerate must be between 1 and 60.");

        if (bitrateKbps is < 100 or > 100_000)
            throw new ArgumentException("bitrateKbps must be between 100 and 100000.");

        var settings = found?.Settings ?? new ExportSettings(format ?? ExportFormat.Gif);

        if (format is { } chosen && chosen != settings.Format)
            settings = settings with { Format = chosen, BitsPerSecond = chosen == ExportFormat.Mp4 ? settings.BitsPerSecond : null };

        if (bitrateKbps != null && settings.Format != ExportFormat.Mp4)
            throw new ArgumentException("bitrateKbps is for mp4 only.");

        return settings with
        {
            MaxWidth = maxWidth ?? settings.MaxWidth,
            MaxHeight = maxHeight ?? settings.MaxHeight,
            Fps = fps ?? settings.Fps,
            BitsPerSecond = bitrateKbps * 1000 ?? settings.BitsPerSecond
        };
    }
}

public static class FrameRates
{
    /// <summary>
    /// Merges frames so none shows shorter than one tick of <paramref name="fps"/>: frame boundaries are moved to the
    /// nearest tick and frames that end up empty are dropped (the frame showing at a tick wins, as in a video). The
    /// total duration stays exactly the same; a long last frame keeps its full length.
    /// </summary>
    public static IReadOnlyList<ExportFrame> Limit(IReadOnlyList<ExportFrame> frames, int fps)
    {
        if (fps < 1)
            throw new ArgumentOutOfRangeException(nameof(fps), "fps must be at least 1.");

        if (frames.Count == 0)
            return frames;

        var total = frames.Sum(s => (long)Math.Max(0, s.DelayMs));
        var result = new List<ExportFrame>(frames.Count);
        long end = 0, placed = 0;

        for (var i = 0; i < frames.Count; i++)
        {
            end += Math.Max(0, frames[i].DelayMs);

            //The boundary after this frame, on the tick grid (in ms, rounded); the last one is the exact end.
            var boundary = i == frames.Count - 1 ? total : Math.Min(total, (long)Math.Round(Math.Round(end * fps / 1000.0, MidpointRounding.AwayFromZero) * 1000.0 / fps, MidpointRounding.AwayFromZero));

            if (boundary <= placed)
                continue;

            result.Add(frames[i] with { DelayMs = (int)(boundary - placed) });
            placed = boundary;
        }

        //Everything fell before the first tick: keep the last frame for the whole time.
        if (result.Count == 0)
            result.Add(frames[^1] with { DelayMs = (int)total });

        return result;
    }
}
