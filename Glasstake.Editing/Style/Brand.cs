using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glasstake.Core;

namespace Glasstake.Editing.Style;

/// <summary>
/// A brand template: one saved set of the look (background, padding, corners, shadow; see <see cref="VideoStyle"/>)
/// and the overlay style (caption font, colors, highlight color …), applied to every video that uses it. A video's own
/// values win: style.json keeps only what differs from the brand, and an overlay's own style wins over the brand's.
/// <para>
/// Where brands live: per user in <c>%APPDATA%\Glasstake\Brands\&lt;name&gt;.json</c> (env <c>GLASSTAKE_BRANDS</c>),
/// or as any .json file named by a path relative to the style.json that uses it (e.g. <c>../brand.json</c> in a docs
/// repository). The user brand named <see cref="Brands.DefaultName"/> applies to every video whose style.json names
/// no other brand; a style.json with <c>"brand": "none"</c> opts out.
/// </para>
/// </summary>
/// <param name="Name">Display name.</param>
/// <param name="Look">The look a video gets when its look is switched on (null: Glasstake's default look).</param>
/// <param name="Overlays">Defaults for captions, highlights, arrows and badges.</param>
public sealed record Brand(string? Name = null, VideoStyle? Look = null, OverlayStyle? Overlays = null)
{
    /// <summary>
    /// Nulls are written, as in style.json: a missing value of the look reads as its default (a flat background must
    /// say "backgroundTo": null), and an overlay value that is null means "Glasstake's default".
    /// </summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>
    /// Checks the look and the overlay style; the brand's own look never names a brand.
    /// </summary>
    public Brand Validate() => this with
    {
        Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(),
        Look = Look == null ? null : Look.Validate() with { Brand = null },
        Overlays = Overlays?.Validate()
    };

    public string ToJson() => JsonSerializer.Serialize(Validate(), Json);

    public static Brand FromJson(string json) => (JsonSerializer.Deserialize<Brand>(json, Json) ?? new Brand()).Validate();
}

/// <summary>
/// The saved brands.
/// </summary>
public static class Brands
{
    /// <summary>
    /// The user brand every video gets unless its style.json names another one (or "none").
    /// </summary>
    public const string DefaultName = "default";

    /// <summary>
    /// In style.json: use no brand, not even the default one.
    /// </summary>
    public const string NoneName = "none";

    public static string Folder => DataFolders.Variable("GLASSTAKE_BRANDS") is { Length: > 0 } folder ? folder : Path.Combine(DataFolders.Roaming, "Brands");

    /// <summary>
    /// The file of a brand: a name (letters, digits, '-', '_' and spaces) is a user brand; a path ending in .json is
    /// taken relative to <paramref name="relativeTo"/> (the folder of the style.json that names it).
    /// Throws <see cref="ArgumentException"/> for anything else.
    /// </summary>
    public static string PathOf(string reference, string? relativeTo = null)
    {
        var text = reference.Trim();

        if (text.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return Path.GetFullPath(Path.Combine(relativeTo ?? Folder, text));

        if (text.Length is 0 or > 64 || !text.All(a => char.IsLetterOrDigit(a) || a is '-' or '_' or ' ') || text.Equals(NoneName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{reference}' is not a brand name (letters, digits, '-', '_') or a path to a .json file.");

        return Path.Combine(Folder, text + ".json");
    }

    /// <summary>
    /// The brand, null when there is none, it is "none", or it cannot be read.
    /// </summary>
    public static Brand? Load(string? reference, string? relativeTo = null)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.Trim().Equals(NoneName, StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var path = PathOf(reference, relativeTo);
            return File.Exists(path) ? Brand.FromJson(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves the brand (validated first) and returns its file.
    /// </summary>
    public static string Save(Brand brand, string reference, string? relativeTo = null)
    {
        var json = brand.ToJson();
        var path = PathOf(reference, relativeTo);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, true);
        return path;
    }

    public static bool Delete(string reference, string? relativeTo = null)
    {
        var path = PathOf(reference, relativeTo);

        if (!File.Exists(path))
            return false;

        File.Delete(path);
        return true;
    }

    /// <summary>
    /// The names of the user brands.
    /// </summary>
    public static IReadOnlyList<string> List() => Directory.Exists(Folder)
        ? Directory.EnumerateFiles(Folder, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList()
        : [];
}
