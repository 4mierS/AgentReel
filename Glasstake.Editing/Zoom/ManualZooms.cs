using System.Globalization;
using System.IO;
using System.Text.Json;
using Glasstake.Direct;

namespace Glasstake.Editing.Zoom;

/// <summary>
/// A zoom on a fixed area at fixed times, for hand recordings (they have no steps to anchor to).
/// </summary>
/// <param name="StartMs">Start in the original recording's time (the first take of the edit chain).</param>
/// <param name="EndMs">End in the original recording's time; the zoom eases out after it.</param>
/// <param name="Area">What to show, in recording pixels.</param>
/// <param name="Level">2 shows half the frame's width; null fits the area.</param>
/// <param name="EaseMs">How long the zoom moves in and out; null for the default.</param>
/// <param name="Padding">Pixels of space around the area when it is fitted.</param>
public sealed record ManualZoom(string Id, int StartMs, int EndMs, Box Area, double? Level = null, int? EaseMs = null, int Padding = 0)
{
    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"Zoom ({(Level is { } level ? level.ToString("0.##", CultureInfo.InvariantCulture) + "x" : "fit")}) on {Area.X}, {Area.Y}, {Area.Width}x{Area.Height} from {StartMs} to {EndMs} ms");
}

/// <summary>
/// The manual zooms of a hand recording, saved as zooms.json in the folder of its original recording, so every edit of
/// it (trimmed, shortened …) gets them, mapped to its own time.
/// </summary>
public sealed record ManualZooms(IReadOnlyList<ManualZoom> Zooms)
{
    public const string FileName = "zooms.json";

    public static readonly ManualZooms Empty = new([]);

    public static ManualZooms Load(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ManualZooms>(File.ReadAllText(path), ShotList.Json) ?? Empty : Empty;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    public void Save(string folder)
    {
        var path = Path.Combine(folder, FileName);

        if (Zooms.Count == 0)
        {
            File.Delete(path);
            return;
        }

        Directory.CreateDirectory(folder);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, ShotList.Json));
        File.Move(temp, path, true);
    }

    public ManualZooms Add(ManualZoom zoom) => new([.. Zooms, zoom]);

    public ManualZooms Remove(string id) => new(Zooms.Where(w => w.Id != id).ToList());
}
