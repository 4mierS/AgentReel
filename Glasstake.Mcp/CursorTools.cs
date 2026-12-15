using System.ComponentModel;
using System.Globalization;
using System.Text;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Cursor;
using Glasstake.Editing.Shots;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Glasstake.Mcp;

/// <summary>
/// The presentable cursor (A4): a larger cursor drawn by Glasstake that glides to every click, with a click effect.
/// Kept with the shot list (or the hand recording) next to the look and painted on export, so a re-shoot keeps it and
/// the takes stay as filmed. Studio's editor has the same controls (CURSOR panel).
/// </summary>
[McpServerToolType]
public sealed class CursorTools(RecordingSession session)
{
    [McpServerTool(Name = "get_cursor", ReadOnly = true), Description("Shows how exports draw the mouse cursor of a video (on/off, scale, smoothing, click effect) and a preview frame just after the first click. Filmed videos use the clicks of their take; hand recordings need start_recording with recordCursor=true. No settings: exports show the frames as filmed (takes have no cursor).")]
    public IEnumerable<ContentBlock> GetCursor(
        [Description("Recording id. Default: the newest recording. Ignored with shotList.")] string? recordingId = null,
        [Description("Shot list name, for the cursor of every take of it.")] string? shotList = null,
        [Description("Width of the preview image in pixels, 160 to 1280.")] int previewWidth = 640)
    {
        var (location, recording) = Target(recordingId, shotList);
        return Describe(location, recording, previewWidth, null);
    }

    [McpServerTool(Name = "set_cursor"), Description("Sets how exports draw the mouse cursor: a larger cursor that glides smoothly to each click (filmed videos) or follows the recorded path smoothed (hand recordings recorded with recordCursor=true), with a ripple or ring at every click. Painted on export, before zoom and look; the takes stay unchanged. Saved with the shot list for filmed videos (every re-shoot keeps it), or for one recording only with onlyThisVideo=true. Values not given keep their current value (defaults: on, scale 1.5, smoothing 50, ripple, #FFB020). Returns a preview frame just after the first click: show it to the user. remove=true removes the settings (or the override).")]
    public IEnumerable<ContentBlock> SetCursor(
        [Description("Recording id. Default: the newest recording. Ignored with shotList.")] string? recordingId = null,
        [Description("Shot list name: sets the cursor of every take of it.")] string? shotList = null,
        [Description("Draw the cursor (false keeps the settings but exports the frames as filmed; as an override it switches one video off).")] bool? enabled = null,
        [Description("Cursor size: 1 is the Windows cursor at 100 %, up to 4.")] double? scale = null,
        [Description("0 to 100: filmed videos move more calmly to each click, hand recordings get a smoother path.")] int? smoothing = null,
        [Description("Click effect: ripple (a growing, fading ring), ring (a ring that fades) or none.")] string? clickEffect = null,
        [Description("Color of the click effect as #RRGGBB.")] string? clickColor = null,
        [Description("Save for this recording only (an override of the shot list's or hand recording's settings).")] bool onlyThisVideo = false,
        [Description("Remove the settings (with onlyThisVideo: only the override).")] bool remove = false,
        [Description("Width of the preview image in pixels, 160 to 1280.")] int previewWidth = 640)
    {
        var (location, recording) = Target(recordingId, shotList);

        if (onlyThisVideo && location.OwnFolder == null)
        {
            if (shotList != null || recording == null)
                throw new McpException("onlyThisVideo needs a recording (a take, a version or an edit), not a shot list.");

            //A hand recording without edits: its own settings are the shared ones.
            onlyThisVideo = false;
        }

        var folder = onlyThisVideo ? location.OwnFolder! : location.Folder;

        if (remove)
        {
            var removed = CursorSettings.Delete(folder);
            return Describe(location, recording, previewWidth, removed ? (onlyThisVideo ? "Override removed: this video uses the shared cursor settings again." : "Cursor settings removed: exports show the frames as filmed.") : "There were no cursor settings to remove.");
        }

        var settings = CursorSettings.Load(folder) ?? (onlyThisVideo ? location.Effective() : null) ?? CursorSettings.Default;

        settings = settings with
        {
            Enabled = enabled ?? settings.Enabled,
            Scale = scale ?? settings.Scale,
            Smoothing = smoothing ?? settings.Smoothing,
            ClickEffect = clickEffect ?? settings.ClickEffect,
            ClickColor = clickColor ?? settings.ClickColor
        };

        try
        {
            settings = settings.Validate();
            settings.Save(folder);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }

        var note = (onlyThisVideo ? "Cursor saved for this video only" : "Cursor saved") + (settings.Enabled ? "; every export draws it." : " but switched off; exports show the frames as filmed.");
        return Describe(location, recording, previewWidth, note);
    }

    private (CursorLocation Location, Recording? Recording) Target(string? recordingId, string? shotList)
    {
        if (!string.IsNullOrWhiteSpace(shotList))
        {
            var store = new ShotListStore();

            try
            {
                if (!store.Exists(shotList.Trim()))
                    throw new McpException($"There is no shot list '{shotList}'. Save one with save_shot_list first.");

                var latest = Takes.Latest(shotList.Trim(), good: true) ?? Takes.Latest(shotList.Trim());
                return (CursorLocation.ForShotList(shotList.Trim(), store), latest?.Recording);
            }
            catch (ArgumentException ex)
            {
                throw new McpException(ex.Message);
            }
        }

        var project = session.Get(recordingId);
        return (CursorLocation.Of(project), project);
    }

    private static IEnumerable<ContentBlock> Describe(CursorLocation location, Recording? recording, int previewWidth, string? note)
    {
        if (previewWidth is < 160 or > 1280)
            throw new McpException("previewWidth must be between 160 and 1280.");

        var shared = CursorSettings.Load(location.Folder);
        var own = location.OwnFolder == null ? null : CursorSettings.Load(location.OwnFolder);
        var effective = own ?? shared;
        var text = new StringBuilder();

        if (note != null)
            text.AppendLine(note);

        text.Append(location.ShotList != null ? $"Cursor of shot list \"{location.ShotList}\"" : "Cursor of the recording");
        text.Append(CultureInfo.InvariantCulture, $" ({System.IO.Path.Combine(location.Folder, CursorSettings.FileName)}): ");
        text.Append(shared == null ? "none." : "\n" + shared.ToJson());

        if (own != null)
            text.Append(CultureInfo.InvariantCulture, $"\nThis video's override ({System.IO.Path.Combine(location.OwnFolder!, CursorSettings.FileName)}):\n{own.ToJson()}");

        if (recording != null)
        {
            var kind = CursorSource.KindOf(recording);

            text.Append('\n').Append(kind switch
            {
                "clicks" => $"Recording '{recording.Id}' is a take: the cursor glides to its {CursorClicks(recording)} clicks.",
                "track" => $"Recording '{recording.Id}' has a recorded cursor path.",
                _ => $"Recording '{recording.Id}' has no cursor positions (record with start_recording recordCursor=true): nothing is drawn."
            });
        }
        else
        {
            text.Append("\nNo take of the shot list yet: film it to see the cursor.");
        }

        var blocks = new List<ContentBlock> { new TextContentBlock { Text = text.ToString() } };

        if (recording != null && CursorPreview.Render(recording, effective, previewWidth) is { } preview)
        {
            blocks[0] = new TextContentBlock { Text = text + string.Create(CultureInfo.InvariantCulture, $"\nPreview at {preview.TimeMs} ms{(preview.Drawn ? "" : " (no cursor drawn)")}.") };
            blocks.Add(ImageContentBlock.FromBytes(CursorPreview.Png(preview.Image), "image/png"));
        }

        return blocks;
    }

    private static int CursorClicks(Recording recording) => CursorSource.MotionFor(recording, 50)?.Clicks.Count ?? 0;
}
