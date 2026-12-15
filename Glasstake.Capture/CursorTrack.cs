using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glasstake.Capture;

/// <summary>
/// Where the mouse cursor was while a hand recording ran (A4), saved as cursor-track.json next to its frames when the
/// recording was started with <see cref="CaptureOptions.RecordCursor"/>. Exports draw a presentable cursor from it
/// (larger, smoothed, with click effects) instead of the system cursor, which such recordings leave out of the frames.
/// </summary>
/// <param name="Samples">Cursor positions in recording pixels (relative to the recorded area's top left corner; outside
/// it when the cursor left the area), in time order. A sample is taken when the position changes.</param>
/// <param name="Clicks">Left button presses inside or outside the area, in time order.</param>
public sealed record CursorTrack(IReadOnlyList<CursorSample> Samples, IReadOnlyList<CursorPress> Clicks)
{
    public const string FileName = "cursor-track.json";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static CursorTrack? Load(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<CursorTrack>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string folder)
    {
        var path = Path.Combine(folder, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, true);
    }

    /// <summary>
    /// The track with every time moved by <paramref name="shiftMs"/> (recording time starts at the first frame, the
    /// sampler at the capture's start); samples before time 0 collapse into one at 0, clicks before it are dropped.
    /// </summary>
    public CursorTrack Shift(int shiftMs)
    {
        var shifted = Samples.Select(s => s with { Ms = s.Ms + shiftMs }).ToList();
        var samples = shifted.Where(w => w.Ms >= 0).ToList();

        //Where the cursor was when the first frame came.
        if (shifted.LastOrDefault(l => l.Ms < 0) is { } before && (samples.Count == 0 || samples[0].Ms > 0))
            samples.Insert(0, before with { Ms = 0 });

        return new CursorTrack(samples, Clicks.Select(s => s with { Ms = s.Ms + shiftMs }).Where(w => w.Ms >= 0).ToList());
    }
}

/// <param name="Ms">Time in milliseconds.</param>
public sealed record CursorSample(int Ms, int X, int Y);

/// <param name="Ms">When the button went down, in milliseconds.</param>
/// <param name="Count">2 for the second press of a double click.</param>
public sealed record CursorPress(int Ms, int X, int Y, int Count = 1);
