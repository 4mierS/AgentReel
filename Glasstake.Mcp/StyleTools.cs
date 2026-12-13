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
        [Description("Remove the look: exports show the frames as filmed.")] bool remove = false,
        [Description("Width of the preview image in pixels, 160 to 1280.")] int previewWidth = 640)
    {
        var (location, frame) = Target(recordingId, shotList);

        if (remove)
        {
            var removed = location.Delete();
            return Describe(location, null, frame, previewWidth, removed ? "Look removed: exports show the frames as filmed." : "There was no look to remove.");
        }

        var style = location.Load() ?? VideoStyle.Default;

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

        try
        {
            style = style.Validate();
            location.Save(style);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }

        return Describe(location, style, frame, previewWidth, "Look saved; every export applies it (export with applyStyle=false for the frames as filmed).");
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
