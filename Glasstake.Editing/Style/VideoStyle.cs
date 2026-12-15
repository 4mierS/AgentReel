using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Glasstake.Editing.Style;

/// <summary>
/// The look of a video: the filmed window on a background (one color, or a gradient from <see cref="Background"/> to
/// <see cref="BackgroundTo"/>), with padding, rounded corners and a drop shadow. Saved as style.json next to a shot
/// list's shotlist.json (so it survives every re-shoot) or in a hand recording's folder, and applied when a video is
/// exported, never baked into the take. Sizes are pixels of the recording.
/// </summary>
/// <param name="Background">Background color as #RRGGBB or #AARRGGBB (alpha is ignored: videos are opaque).</param>
/// <param name="BackgroundTo">Second color for a linear gradient; null for one color.</param>
/// <param name="GradientAngle">Direction of the gradient in degrees: 0 left to right, 90 top to bottom.</param>
/// <param name="Padding">Space between the window and the edge of the video.</param>
/// <param name="CornerRadius">Radius of the window's rounded corners; 0 for square corners.</param>
/// <param name="Shadow">Strength of the drop shadow in percent; 0 for none.</param>
/// <param name="ShadowBlur">How soft the shadow is.</param>
/// <param name="ShadowOffset">How far the shadow falls below the window.</param>
/// <param name="Aspect">Widens the padding to a fixed shape like 16:9, 4:3 or 1:1; null keeps the window's shape.</param>
/// <param name="Brand">The brand template this look builds on (a user brand's name or a path to a brand .json relative
/// to style.json; "none" for no brand). style.json then keeps only the values that differ from the brand's look, so a
/// change of the brand reaches every video that uses it. See <see cref="Style.Brand"/>.</param>
public sealed record VideoStyle(
    string Background = "#5B6CF9",
    string? BackgroundTo = "#A855F7",
    int GradientAngle = 45,
    int Padding = 48,
    int CornerRadius = 12,
    int Shadow = 45,
    int ShadowBlur = 24,
    int ShadowOffset = 8,
    string? Aspect = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Brand = null)
{
    public const string FileName = "style.json";

    public const int MaxPadding = 1000;
    public const int MaxRadius = 500;
    public const int MaxBlur = 200;

    public static readonly VideoStyle Default = new();

    /// <summary>
    /// Nulls are written: a missing value reads as its default (the default gradient end, for example), so a flat
    /// background must say "backgroundTo": null.
    /// </summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    /// <summary>
    /// Named backgrounds for Studio's picker and the agent: id → (color, gradient end or null).
    /// </summary>
    public static readonly IReadOnlyList<(string Id, string Color, string? To)> Backgrounds =
    [
        ("indigo", "#5B6CF9", "#A855F7"),
        ("ocean", "#0EA5E9", "#2563EB"),
        ("sunset", "#F97316", "#DB2777"),
        ("mint", "#34D399", "#0D9488"),
        ("light", "#F3F4F6", "#E5E7EB"),
        ("dark", "#1F2937", "#111827"),
        ("white", "#FFFFFF", null),
        ("black", "#000000", null)
    ];

    /// <summary>
    /// Checks every value and returns the style with normalized colors (#RRGGBB) and aspect ("16:9").
    /// Throws <see cref="ArgumentException"/> with a message for the user or agent.
    /// </summary>
    public VideoStyle Validate()
    {
        if (Padding is < 0 or > MaxPadding)
            throw new ArgumentException($"padding must be between 0 and {MaxPadding} pixels.");

        if (CornerRadius is < 0 or > MaxRadius)
            throw new ArgumentException($"cornerRadius must be between 0 and {MaxRadius} pixels.");

        if (Shadow is < 0 or > 100)
            throw new ArgumentException("shadow must be between 0 and 100 percent.");

        if (ShadowBlur is < 0 or > MaxBlur)
            throw new ArgumentException($"shadowBlur must be between 0 and {MaxBlur} pixels.");

        if (ShadowOffset is < -MaxBlur or > MaxBlur)
            throw new ArgumentException($"shadowOffset must be between -{MaxBlur} and {MaxBlur} pixels.");

        return this with
        {
            Background = Hex(ParseColor(Background, "background")),
            BackgroundTo = BackgroundTo == null ? null : Hex(ParseColor(BackgroundTo, "backgroundTo")),
            GradientAngle = ((GradientAngle % 360) + 360) % 360,
            Aspect = Aspect == null ? null : $"{ParseAspect(Aspect).Width}:{ParseAspect(Aspect).Height}",
            Brand = string.IsNullOrWhiteSpace(Brand) ? null : Brand.Trim()
        };
    }

    /// <summary>
    /// A color as #RRGGBB or #AARRGGBB (also without '#') to 0xFFRRGGBB; alpha is dropped.
    /// </summary>
    public static uint ParseColor(string value, string name = "color")
    {
        var text = value.Trim().TrimStart('#');

        if ((text.Length == 6 || text.Length == 8) && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var color))
            return 0xFF000000 | (color & 0xFFFFFF);

        throw new ArgumentException($"{name} '{value}' is not a color. Use #RRGGBB.");
    }

    public static string Hex(uint color) => "#" + (color & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);

    /// <summary>
    /// "16:9", "16x9" or "16/9" to (16, 9), reduced. Throws for anything else.
    /// </summary>
    public static (int Width, int Height) ParseAspect(string value)
    {
        var parts = value.Trim().Split([':', 'x', 'X', '/'], StringSplitOptions.TrimEntries);

        if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var w) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            && w is > 0 and <= 100 && h is > 0 and <= 100)
        {
            var gcd = Gcd(w, h);
            return (w / gcd, h / gcd);
        }

        throw new ArgumentException($"aspect '{value}' is not a shape like 16:9, 4:3 or 1:1.");
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

    /// <summary>
    /// The style in a folder (a shot list's or a recording's), null if there is none or it cannot be read. When it
    /// names a brand, the brand's look fills every value style.json does not set.
    /// </summary>
    public static VideoStyle? Load(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            if (!File.Exists(path))
                return null;

            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject own)
                return null;

            //Only a brand for the overlays, the look is off (see SaveBrandOnly).
            if (own["look"] is JsonValue on && on.TryGetValue<bool>(out var isOn) && !isOn)
                return null;

            var brand = own["brand"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : null;
            var look = Style.Brands.Load(brand, folder)?.Look;

            if (look != null)
            {
                //The brand's look under the video's own values.
                var merged = JsonSerializer.SerializeToNode(look, Json)!.AsObject();

                foreach (var (key, node) in own)
                    merged[key] = node?.DeepClone();

                own = merged;
            }

            return own.Deserialize<VideoStyle>(Json)?.Validate();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The brand style.json in a folder names, null for none (the default brand then applies to overlays).
    /// </summary>
    public static string? BrandOf(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject own && own["brand"] is JsonValue value && value.TryGetValue<string>(out var name)
                ? name
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps only the brand in the folder's style.json: its overlay style applies, the look is off (exports show the
    /// frames as filmed).
    /// </summary>
    public static void SaveBrandOnly(string folder, string brand)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, new JsonObject { ["brand"] = brand.Trim(), ["look"] = false }.ToJsonString(Json));
        File.Move(temp, path, true);
    }

    /// <summary>
    /// Saves the style into the folder (validated first), replacing an earlier one. With a brand that has a look, only
    /// the values that differ from the brand's look are written.
    /// </summary>
    public void Save(string folder)
    {
        var json = ToJson();
        var style = Validate();

        if (style.Brand != null && Style.Brands.Load(style.Brand, folder)?.Look is { } look)
        {
            var own = JsonSerializer.SerializeToNode(style, Json)!.AsObject();
            var brand = JsonSerializer.SerializeToNode(look with { Brand = style.Brand }, Json)!.AsObject();
            var differs = new JsonObject();

            foreach (var (key, node) in own)
            {
                if (key == "brand" || !JsonNode.DeepEquals(node, brand[key]))
                    differs[key] = node?.DeepClone();
            }

            json = differs.ToJsonString(Json);
        }

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, true);
    }

    public string ToJson() => JsonSerializer.Serialize(Validate(), Json);

    /// <summary>
    /// Removes the style from the folder: videos are exported as filmed again.
    /// </summary>
    public static bool Delete(string folder)
    {
        var path = Path.Combine(folder, FileName);

        if (!File.Exists(path))
            return false;

        File.Delete(path);
        return true;
    }
}
