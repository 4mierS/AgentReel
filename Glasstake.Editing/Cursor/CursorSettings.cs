using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Glasstake.Editing.Cursor;

/// <summary>
/// How exports show the mouse cursor (A4): a cursor drawn by Glasstake (larger than the system's, moving smoothly to
/// every click) with an effect at each click. Saved as cursor.json next to the look's style.json (the shot list folder
/// for filmed videos, so every re-shoot keeps it; the original hand recording's folder otherwise), and as a per-video
/// override in a recording's own folder. Painted on export, never baked into a take.
/// </summary>
/// <param name="Enabled">False exports the frames as filmed (an override can switch the shot list's cursor off).</param>
/// <param name="Scale">Size of the cursor: 1 is the size of the Windows cursor at 100 %, 1 to 4.</param>
/// <param name="Smoothing">0 to 100. Filmed videos: how calmly the cursor moves to the next click (longer, softer moves).
/// Hand recordings: how much the recorded path is smoothed (jitter removed).</param>
/// <param name="ClickEffect">"ripple" (a ring that grows and fades), "ring" (a ring that stays while the button is down
/// and fades) or "none".</param>
/// <param name="ClickColor">Color of the click effect as #RRGGBB.</param>
public sealed record CursorSettings(bool Enabled = true, double Scale = 1.5, int Smoothing = 50, string ClickEffect = CursorSettings.Ripple, string ClickColor = "#FFB020")
{
    public const string FileName = "cursor.json";

    public const string Ripple = "ripple";
    public const string Ring = "ring";
    public const string None = "none";

    public const double MinScale = 1;
    public const double MaxScale = 4;

    public static readonly IReadOnlyList<string> Effects = [Ripple, Ring, None];

    public static readonly CursorSettings Default = new();

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    /// <summary>
    /// Checks every value and returns the settings with a normalized effect name and color. Throws
    /// <see cref="ArgumentException"/> with a message for the user or agent.
    /// </summary>
    public CursorSettings Validate()
    {
        if (double.IsNaN(Scale) || Scale is < MinScale or > MaxScale)
            throw new ArgumentException($"scale must be between {MinScale.ToString(CultureInfo.InvariantCulture)} and {MaxScale.ToString(CultureInfo.InvariantCulture)}.");

        if (Smoothing is < 0 or > 100)
            throw new ArgumentException("smoothing must be between 0 and 100.");

        var effect = (ClickEffect ?? "").Trim().ToLowerInvariant();

        if (!Effects.Contains(effect))
            throw new ArgumentException($"clickEffect '{ClickEffect}' is unknown. Use one of: {string.Join(", ", Effects)}.");

        return this with { Scale = Math.Round(Scale, 2), ClickEffect = effect, ClickColor = "#" + (ParseColor(ClickColor) & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture) };
    }

    /// <summary>
    /// #RRGGBB or #AARRGGBB (also without '#') to 0xFFRRGGBB; alpha is dropped.
    /// </summary>
    public static uint ParseColor(string? value)
    {
        var text = (value ?? "").Trim().TrimStart('#');

        if ((text.Length == 6 || text.Length == 8) && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var color))
            return 0xFF000000 | (color & 0xFFFFFF);

        throw new ArgumentException($"clickColor '{value}' is not a color. Use #RRGGBB.");
    }

    /// <summary>
    /// The settings in a folder, null if there are none or they cannot be read (a broken file counts as none, so it
    /// never breaks an export).
    /// </summary>
    public static CursorSettings? Load(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<CursorSettings>(File.ReadAllText(path), Json)?.Validate() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public void Save(string folder)
    {
        var json = ToJson();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, true);
    }

    public string ToJson() => JsonSerializer.Serialize(Validate(), Json);

    public static bool Delete(string folder)
    {
        var path = Path.Combine(folder, FileName);

        if (!File.Exists(path))
            return false;

        File.Delete(path);
        return true;
    }
}
