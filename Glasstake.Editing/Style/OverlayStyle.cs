using System.Globalization;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Glasstake.Editing.Style;

/// <summary>
/// What sits behind a caption's text.
/// </summary>
public enum CaptionBackdrop
{
    /// <summary>A rounded box (the default).</summary>
    Box,
    /// <summary>No box; a soft dark shadow under the letters keeps them readable.</summary>
    Shadow,
    /// <summary>Only the text.</summary>
    None
}

/// <summary>
/// How an overlay looks. Every value is optional: a missing one comes from the brand (see <see cref="Brand"/>), else
/// from Glasstake's default, so an edit without a style looks exactly as before A3. Sizes are pixels of the recording.
/// </summary>
/// <param name="Font">Caption font family, like "Segoe UI" or "Arial".</param>
/// <param name="FontSize">Caption text size in pixels; default about 1/22 of the height.</param>
/// <param name="TextColor">Caption text color (#RRGGBB or #AARRGGBB).</param>
/// <param name="BoxColor">Color of the caption box (#AARRGGBB for a see-through box).</param>
/// <param name="Backdrop">Box (default), shadow or none behind the caption text.</param>
/// <param name="X">Free position: the center of a caption, or the tail of an arrow, as a fraction of the frame width (0 left, 1 right). Null uses the caption's top/center/bottom position.</param>
/// <param name="Y">Like <paramref name="X"/>, as a fraction of the frame height (0 top, 1 bottom).</param>
/// <param name="Color">Color of highlights, arrows and number badges.</param>
/// <param name="Thickness">Outline of highlights and the line of arrows, in pixels; default about 1/270 of the height.</param>
/// <param name="Dim">How dark the area outside a highlight gets when it dims, 0 to 1; default 0.5.</param>
/// <param name="FadeInMs">Fade-in time in milliseconds; 0 or null appears at once.</param>
/// <param name="FadeOutMs">Fade-out time in milliseconds; 0 or null disappears at once.</param>
public sealed record OverlayStyle(
    string? Font = null,
    double? FontSize = null,
    string? TextColor = null,
    string? BoxColor = null,
    CaptionBackdrop? Backdrop = null,
    double? X = null,
    double? Y = null,
    string? Color = null,
    double? Thickness = null,
    double? Dim = null,
    int? FadeInMs = null,
    int? FadeOutMs = null)
{
    public const int MaxFadeMs = 5000;

    public static readonly OverlayStyle Empty = new();

    /// <summary>
    /// Built-in defaults (what overlays looked like before A3).
    /// </summary>
    public const string DefaultFont = "Segoe UI";
    public static readonly Color DefaultTextColor = Colors.White;
    public static readonly Color DefaultBoxColor = System.Windows.Media.Color.FromArgb(0xB4, 0, 0, 0);
    public static readonly Color DefaultColor = System.Windows.Media.Color.FromRgb(0xE5, 0x48, 0x4D);
    public const double DefaultDim = 128 / 255.0;

    [JsonIgnore]
    public bool IsEmpty => this == Empty;

    /// <summary>
    /// This style on top of <paramref name="under"/>: every value this style leaves empty comes from there.
    /// </summary>
    public OverlayStyle Over(OverlayStyle? under) => under == null ? this : new OverlayStyle(
        Font ?? under.Font,
        FontSize ?? under.FontSize,
        TextColor ?? under.TextColor,
        BoxColor ?? under.BoxColor,
        Backdrop ?? under.Backdrop,
        X ?? under.X,
        Y ?? under.Y,
        Color ?? under.Color,
        Thickness ?? under.Thickness,
        Dim ?? under.Dim,
        FadeInMs ?? under.FadeInMs,
        FadeOutMs ?? under.FadeOutMs);

    /// <summary>
    /// <paramref name="over"/> on top of <paramref name="under"/>; null when both are null.
    /// </summary>
    public static OverlayStyle? Merge(OverlayStyle? over, OverlayStyle? under) => over == null ? under : over.Over(under);

    /// <summary>
    /// Checks every value and returns the style with normalized colors (#RRGGBB, or #AARRGGBB when not opaque); null
    /// when nothing is set. Throws <see cref="ArgumentException"/> with a message for the user or agent.
    /// </summary>
    public OverlayStyle? Validate()
    {
        if (FontSize is { } size && (double.IsNaN(size) || size is <= 0 or > 500))
            throw new ArgumentException("fontSize must be between 0 and 500 pixels.");

        if (Thickness is { } thickness && (double.IsNaN(thickness) || thickness is < 0 or > 100))
            throw new ArgumentException("thickness must be between 0 and 100 pixels.");

        if (Dim is { } dim && (double.IsNaN(dim) || dim is < 0 or > 1))
            throw new ArgumentException("dim must be between 0 and 1.");

        if (X is { } x && (double.IsNaN(x) || x is < 0 or > 1))
            throw new ArgumentException("x must be a fraction of the frame width between 0 and 1.");

        if (Y is { } y && (double.IsNaN(y) || y is < 0 or > 1))
            throw new ArgumentException("y must be a fraction of the frame height between 0 and 1.");

        if (FadeInMs is < 0 or > MaxFadeMs || FadeOutMs is < 0 or > MaxFadeMs)
            throw new ArgumentException($"fadeInMs and fadeOutMs must be between 0 and {MaxFadeMs} ms.");

        if (Font != null && (Font.Trim().Length is 0 or > 100 || Font.Any(char.IsControl)))
            throw new ArgumentException("font must be the name of a font family, like Segoe UI.");

        if (Backdrop is { } backdrop && !Enum.IsDefined(backdrop))
            throw new ArgumentException("backdrop must be one of: box, shadow, none.");

        var style = this with
        {
            Font = Font?.Trim(),
            TextColor = Normalize(TextColor, "textColor"),
            BoxColor = Normalize(BoxColor, "boxColor"),
            Color = Normalize(Color, "color")
        };

        return style.IsEmpty ? null : style;
    }

    /// <summary>
    /// A color as #RRGGBB, #AARRGGBB (also without '#') or a WPF name like white, to a <see cref="System.Windows.Media.Color"/>.
    /// </summary>
    public static Color ParseColor(string value, string name = "color")
    {
        var text = value.Trim();
        var hex = text.TrimStart('#');

        if ((hex.Length == 6 || hex.Length == 8) && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number))
        {
            var alpha = hex.Length == 8 ? (byte)(number >> 24) : (byte)0xFF;
            return System.Windows.Media.Color.FromArgb(alpha, (byte)(number >> 16), (byte)(number >> 8), (byte)number);
        }

        if (text.Length > 0 && text.All(char.IsAsciiLetter))
        {
            var property = typeof(Colors).GetProperty(text, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.IgnoreCase);

            if (property?.GetValue(null) is Color named)
                return named;
        }

        throw new ArgumentException($"{name} '{value}' is not a color. Use #RRGGBB, #AARRGGBB or a name like white.");
    }

    public static string Hex(Color color) => color.A == 0xFF
        ? string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}");

    private static string? Normalize(string? value, string name) => value == null ? null : Hex(ParseColor(value, name));

    // Resolved values, each with Glasstake's default. Computed, never stored: brand files, edits.json and the MCP
    // answers hold only the values above (FIX1; a WPF Color is no JSON value for anyone).

    [JsonIgnore]
    public string FontOrDefault => string.IsNullOrWhiteSpace(Font) ? DefaultFont : Font;

    [JsonIgnore]
    public Color TextColorOrDefault => TextColor == null ? DefaultTextColor : ParseColor(TextColor);

    [JsonIgnore]
    public Color BoxColorOrDefault => BoxColor == null ? DefaultBoxColor : ParseColor(BoxColor);

    [JsonIgnore]
    public Color ColorOrDefault => Color == null ? DefaultColor : ParseColor(Color);

    [JsonIgnore]
    public CaptionBackdrop BackdropOrDefault => Backdrop ?? CaptionBackdrop.Box;

    /// <summary>
    /// The overlay values in effect with Glasstake's defaults filled in, as plain text for the agent and logs:
    /// <c>font Segoe UI, textColor #FFFFFF, boxColor #B4000000, backdrop box, color #E5484D, dim 0.5, fade 0/0 ms</c>.
    /// Sizes that depend on the frame height (fontSize, thickness) say "auto" when not set.
    /// </summary>
    public string DescribeEffective() => string.Create(CultureInfo.InvariantCulture,
        $"font {FontOrDefault}, fontSize {(FontSize is { } size ? size.ToString("0.##", CultureInfo.InvariantCulture) : "auto")}, " +
        $"textColor {Hex(TextColorOrDefault)}, boxColor {Hex(BoxColorOrDefault)}, backdrop {BackdropOrDefault.ToString().ToLowerInvariant()}, " +
        $"color {Hex(ColorOrDefault)}, thickness {(Thickness is { } thickness ? thickness.ToString("0.##", CultureInfo.InvariantCulture) : "auto")}, " +
        $"dim {(Dim ?? DefaultDim).ToString("0.##", CultureInfo.InvariantCulture)}, fade {FadeInMs ?? 0}/{FadeOutMs ?? 0} ms");

    public static double DefaultFontSize(int height) => Math.Max(12, height / 22.0);

    public static double DefaultThickness(int height) => Math.Max(2, Math.Round(height / 270.0));

    /// <summary>
    /// How visible an overlay shown from <paramref name="startMs"/> to <paramref name="endMs"/> is at
    /// <paramref name="atMs"/>: 0 to 1, from the fade-in and fade-out times (each at most half the overlay).
    /// </summary>
    public static double Opacity(int startMs, int endMs, double atMs, int fadeInMs, int fadeOutMs)
    {
        var length = Math.Max(1, endMs - startMs);
        var fadeIn = Math.Min(Math.Max(0, fadeInMs), length / 2);
        var fadeOut = Math.Min(Math.Max(0, fadeOutMs), length / 2);
        var opacity = 1.0;

        if (fadeIn > 0)
            opacity = Math.Min(opacity, (atMs - startMs) / fadeIn);

        if (fadeOut > 0)
            opacity = Math.Min(opacity, (endMs - atMs) / fadeOut);

        return Math.Clamp(opacity, 0, 1);
    }
}
