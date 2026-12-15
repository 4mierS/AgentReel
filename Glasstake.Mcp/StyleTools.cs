using System.ComponentModel;
using System.Text;
using System.Windows.Media;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Style;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Glasstake.Mcp;

/// <summary>
/// The look of a video (background, padding, rounded corners, shadow). Kept with the shot list or the hand recording
/// and applied on export, so a re-shoot keeps it and the takes stay as filmed. Studio's editor has the same controls.
/// </summary>
[McpServerToolType]
public sealed class StyleTools(RecordingSession session)
{
    [McpServerTool(Name = "get_style", ReadOnly = true), Description("Shows the look of a video (background, padding, rounded corners, shadow, aspect) and a preview frame with it. The look belongs to the shot list for filmed videos (every take and re-shoot shares it) and to the recording for hand recordings. No look: exports show the frames as filmed.")]
    public IEnumerable<ContentBlock> GetStyle(
        [Description("Recording id. Default: the newest recording. Ignored with shotList.")] string? recordingId = null,
        [Description("Shot list name, for the look of every take of it.")] string? shotList = null,
        [Description("Width of the preview image in pixels, 160 to 1280.")] int previewWidth = 640)
    {
        var (location, frame) = Target(recordingId, shotList);
        return Describe(location, location.Load(), frame, previewWidth, null);
    }

    #region A3: brand

    /// <summary>
    /// Changes (or with <paramref name="remove"/> deletes) a brand: its look and its overlay defaults.
    /// </summary>
    private static IEnumerable<ContentBlock> EditBrand(StyleLocation location, string? frame, int previewWidth, string reference, bool remove, Func<VideoStyle, VideoStyle> look, OverlayStyle? overlays, bool lookGiven)
    {
        try
        {
            if (remove)
            {
                var removed = Brands.Delete(reference, location.Folder);
                return Describe(location, location.Load(), frame, previewWidth, removed ? $"Brand \"{reference}\" removed." : $"There is no brand \"{reference}\".");
            }

            var brand = Brands.Load(reference, location.Folder) ?? new Brand(reference.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? null : reference);
            brand = brand with
            {
                Look = lookGiven ? look(brand.Look ?? VideoStyle.Default).Validate() with { Brand = null } : brand.Look,
                Overlays = OverlayStyle.Merge(overlays, brand.Overlays)
            };

            var path = Brands.Save(brand, reference, location.Folder);
            var uses = string.Equals(reference, Brands.DefaultName, StringComparison.OrdinalIgnoreCase)
                ? "It is the default brand: every video that names no other brand uses it."
                : $"Videos use it with set_style brand=\"{reference}\".";

            return Describe(location, location.Load(), frame, previewWidth, $"Brand saved ({path}). {uses} Its look fills the values a video does not set; its overlay style applies to new captions, highlights, arrows and badges and to every reshoot.");
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    private static string BrandText(StyleLocation location)
    {
        var text = new StringBuilder();
        var named = VideoStyle.BrandOf(location.Folder);
        var brand = location.Brand();

        if (brand == null)
            text.Append(named != null && !named.Equals(Brands.NoneName, StringComparison.OrdinalIgnoreCase) ? $"\nBrand \"{named}\" is named but cannot be read." : "\nBrand: none.");
        else
            text.Append($"\nBrand \"{named ?? Brands.DefaultName}\"{(named == null ? " (the default brand)" : "")}:\n{brand.ToJson()}");

        //What new overlays look like when they set nothing themselves (brand values, else Glasstake's defaults).
        text.Append("\nOverlay style in effect: ").Append((brand?.Overlays ?? OverlayStyle.Empty).DescribeEffective()).Append('.');

        var all = Brands.List();
        text.Append(all.Count == 0 ? $"\nNo user brands in {Brands.Folder}." : $"\nUser brands: {string.Join(", ", all)}.");
        return text.ToString();
    }

    #endregion

    [McpServerTool(Name = "set_style"), Description("Sets the look of a video: the filmed window on a background with padding, rounded corners and a drop shadow, applied whenever it is exported (the takes stay unchanged). Values not given keep their current value (or the default look: indigo gradient, padding 48, corners 12, shadow 45). Saved with the shot list for filmed videos, so every re-shoot gets it. Returns a preview frame: show it to the user. remove=true exports the frames as filmed again.")]
    public IEnumerable<ContentBlock> SetStyle(
        [Description("Recording id. Default: the newest recording. Ignored with shotList.")] string? recordingId = null,
        [Description("Shot list name: sets the look of every take of it.")] string? shotList = null,
        [Description("Background: a named one (indigo, ocean, sunset, mint, light, dark, white, black; gradients except white and black) or a color as #RRGGBB or a name like navy. A color alone gives one flat color unless backgroundTo is given.")] string? background = null,
        [Description("Second color for a linear gradient (#RRGGBB or a name), or none for one flat color.")] string? backgroundTo = null,
        [Description("Direction of the gradient in degrees: 0 left to right, 45 top left to bottom right, 90 top to bottom.")] int? gradientAngle = null,
        [Description("Space around the window in pixels of the recording, 0 to 1000.")] int? padding = null,
        [Description("Corner radius of the window in pixels, 0 to 500. 0 for square corners.")] int? cornerRadius = null,
        [Description("Shadow strength in percent, 0 (none) to 100.")] int? shadow = null,
        [Description("Shadow softness in pixels, 0 to 200.")] int? shadowBlur = null,
        [Description("How far the shadow falls below the window, in pixels.")] int? shadowOffset = null,
        [Description("Widen the padding to a fixed shape: 16:9, 4:3, 1:1 …, or none to keep the window's shape.")] string? aspect = null,
        [Description("Remove the look: exports show the frames as filmed. With editBrand: delete that brand.")] bool remove = false,
        [Description("Width of the preview image in pixels, 160 to 1280.")] int previewWidth = 640,
        [Description("The brand template this video uses: a user brand's name, a path to a brand .json relative to the video's style.json (e.g. ../brand.json in a docs repository), or none. The brand's look fills every value this video does not set itself, and its overlay style applies to captions, highlights, arrows and badges.")] string? brand = null,
        [Description("Change this brand (name or path as for brand) instead of the video: the look values above and the overlay values below go into the brand. The brand named default applies to every video that names no other brand.")] string? editBrand = null,
        [Description("With editBrand: caption font family, like Segoe UI.")] string? captionFont = null,
        [Description("With editBrand: caption size in pixels of the recording.")] double? captionSize = null,
        [Description("With editBrand: caption text color (#RRGGBB or a name).")] string? captionTextColor = null,
        [Description("With editBrand: caption box color (#AARRGGBB for see-through).")] string? captionBoxColor = null,
        [Description("With editBrand: what is behind caption text: box, shadow or none.")] string? captionBackdrop = null,
        [Description("With editBrand: color of highlights, arrows and number badges.")] string? accentColor = null,
        [Description("With editBrand: outline thickness of highlights and arrows in pixels.")] double? thickness = null,
        [Description("With editBrand: how dark a highlight's dimmed outside gets, 0 to 1.")] double? dim = null,
        [Description("With editBrand: fade-in time of overlays in milliseconds.")] int? fadeInMs = null,
        [Description("With editBrand: fade-out time of overlays in milliseconds.")] int? fadeOutMs = null)
    {
        var (location, frame) = Target(recordingId, shotList);
        var overlays = EditTools.StyleOf(font: captionFont, fontSize: captionSize, textColor: captionTextColor, boxColor: captionBoxColor, backdrop: captionBackdrop,
            color: accentColor, thickness: thickness, dim: dim, fadeInMs: fadeInMs, fadeOutMs: fadeOutMs);
        var lookGiven = background != null || backgroundTo != null || gradientAngle != null || padding != null || cornerRadius != null || shadow != null || shadowBlur != null || shadowOffset != null || aspect != null;

        if (!string.IsNullOrWhiteSpace(editBrand))
            return EditBrand(location, frame, previewWidth, editBrand.Trim(), remove, look => Change(look, background, backgroundTo, gradientAngle, padding, cornerRadius, shadow, shadowBlur, shadowOffset, aspect), overlays, lookGiven);

        if (overlays != null)
            throw new McpException("captionFont, captionSize, captionTextColor, captionBoxColor, captionBackdrop, accentColor, thickness, dim, fadeInMs and fadeOutMs change a brand: give editBrand (default for every video). A single overlay takes them on add_caption, add_highlight, add_arrow and add_badge.");

        if (remove)
        {
            var removed = location.Delete();
            return Describe(location, null, frame, previewWidth, removed ? "Look removed: exports show the frames as filmed." : "There was no look to remove.");
        }

        if (brand != null)
        {
            var reference = IsNone(brand) ? Brands.NoneName : brand.Trim();

            try
            {
                if (reference != Brands.NoneName && Brands.Load(reference, location.Folder) == null)
                    throw new McpException($"There is no brand \"{brand}\" ({Brands.PathOf(reference, location.Folder)}). Make one with set_style editBrand=\"{brand}\" first.");

                //With a look on, it starts over from the brand's look; else only the brand is kept (for the overlays).
                location.UseBrand(reference);
            }
            catch (ArgumentException ex)
            {
                throw new McpException(ex.Message);
            }

            if (!lookGiven)
                return Describe(location, location.Load(), frame, previewWidth, $"The video uses brand \"{reference}\" now.");
        }

        var style = location.Load() ?? location.NewStyle();

        style = Change(style, background, backgroundTo, gradientAngle, padding, cornerRadius, shadow, shadowBlur, shadowOffset, aspect);

        try
        {
            style = style.Validate();
            location.Save(style);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }

        return Describe(location, location.Load(), frame, previewWidth, "Look saved; every export applies it (export with applyStyle=false for the frames as filmed).");
    }

    private static VideoStyle Change(VideoStyle style, string? background, string? backgroundTo, int? gradientAngle, int? padding, int? cornerRadius, int? shadow, int? shadowBlur, int? shadowOffset, string? aspect)
    {
        if (background != null)
        {
            var named = VideoStyle.Backgrounds.FirstOrDefault(f => string.Equals(f.Id, background.Trim(), StringComparison.OrdinalIgnoreCase));
            style = named.Id != null ? style with { Background = named.Color, BackgroundTo = named.To } : style with { Background = Color(background, nameof(background)), BackgroundTo = null };
        }

        if (backgroundTo != null)
            style = style with { BackgroundTo = IsNone(backgroundTo) ? null : Color(backgroundTo, nameof(backgroundTo)) };

        if (aspect != null)
            style = style with { Aspect = IsNone(aspect) ? null : aspect };

        style = style with
        {
            GradientAngle = gradientAngle ?? style.GradientAngle,
            Padding = padding ?? style.Padding,
            CornerRadius = cornerRadius ?? style.CornerRadius,
            Shadow = shadow ?? style.Shadow,
            ShadowBlur = shadowBlur ?? style.ShadowBlur,
            ShadowOffset = shadowOffset ?? style.ShadowOffset
        };

        return style;
    }

    private (StyleLocation Location, string? Frame) Target(string? recordingId, string? shotList)
    {
        if (!string.IsNullOrWhiteSpace(shotList))
        {
            var store = new ShotListStore();

            try
            {
                if (!store.Exists(shotList.Trim()))
                    throw new McpException($"There is no shot list '{shotList}'. Save one with save_shot_list first.");

                var latest = Takes.Latest(shotList.Trim());
                return (StyleLocation.ForShotList(shotList.Trim(), store), latest is { } take ? Middle(take.Recording) : null);
            }
            catch (ArgumentException ex)
            {
                throw new McpException(ex.Message);
            }
        }

        var project = session.Get(recordingId);
        return (StyleLocation.Of(project), Middle(project));
    }

    private static string? Middle(Recording recording) => recording.Frames.Count == 0 ? null : recording.Frames[recording.Frames.Count / 2].Path;

    private static IEnumerable<ContentBlock> Describe(StyleLocation location, VideoStyle? style, string? frame, int previewWidth, string? note)
    {
        if (previewWidth is < 160 or > 1280)
            throw new McpException("previewWidth must be between 160 and 1280.");

        var text = new StringBuilder();

        if (note != null)
            text.AppendLine(note);

        text.Append(location.ShotList != null ? $"Look of shot list \"{location.ShotList}\"" : "Look of the recording");
        text.Append($" ({System.IO.Path.Combine(location.Folder, VideoStyle.FileName)}): ");
        text.Append(style == null ? "none, exports show the frames as filmed." : "\n" + style.ToJson());
        text.Append(BrandText(location));

        var blocks = new List<ContentBlock> { new TextContentBlock { Text = text.ToString() } };

        if (frame != null)
            blocks.Add(ImageContentBlock.FromBytes(StylePreview.RenderPng(frame, style, previewWidth), "image/png"));

        return blocks;
    }

    private static bool IsNone(string value) => value.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) || value.Trim().Length == 0;

    private static string Color(string value, string name)
    {
        try
        {
            if (ColorConverter.ConvertFromString(value.Trim()) is System.Windows.Media.Color color)
                return VideoStyle.Hex(((uint)color.R << 16) | ((uint)color.G << 8) | color.B);
        }
        catch (FormatException)
        {
        }

        throw new McpException($"{name} '{value}' is not a color. Use #RRGGBB or a name like navy.");
    }
}
