using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Guides;
using Glasstake.Editing.Shots;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Glasstake.Mcp;

/// <summary>
/// Text guides: the how-to of a filmed shot list as Markdown with one screenshot per step, for a docs team to publish
/// next to the video (or instead of it). Made again after every re-shoot; unchanged steps give identical files.
/// </summary>
[McpServerToolType]
public sealed class GuideTools(RecordingSession session, ILogger<GuideTools> logger)
{
    private readonly ShotListStore _store = new();

    [McpServerTool(Name = "export_guide"), Description("Writes a Markdown how-to of a filmed shot list: guide.md plus images/<nn>-<step id>.png, one screenshot per step from the take (clicks show the element before the click with a highlight box, other steps show their result). Each step has its caption (anchored captions from add_caption/add_step_captions, else the shot list's) and the step in plain words. No dates or ids in the files: exporting the same take again gives identical files, so after a reshoot a git diff shows only what changed. The screenshots are scanned for private data on this machine and medium/high findings are covered; the result has a privacyWarning when something is still visible or the scan was off. A take whose steps failed is refused (error listing the steps) unless allowFailed. Show the guide to the user before it is published.")]
    public async Task<GuideInfo> ExportGuide(
        [Description("Shot list name. Default: the shot list of recordingId.")] string? name = null,
        [Description("Recording id of a take filmed with film_shot_list or reshoot, or a version of it (a redacted or trimmed one). Default: the newest raw take of the shot list. Use an unedited take or a redacted version, not one with burned-in captions.")] string? recordingId = null,
        [Description("Folder to write guide.md and images/ into, for example a folder of the customer's docs repository. Default: Videos\\Glasstake\\Guides\\<shot list>. Screenshots of an earlier export that are not used anymore are deleted there; other files stay.")] string? outputFolder = null,
        [Description("Language of the step texts: en or de. Captions stay as written.")] string language = "en",
        [Description("One of: complement (caption as the heading, the step in plain words below it), replace (caption only).")] string captions = "complement",
        [Description("Draw a box around the step's element on its screenshot.")] bool highlight = true,
        [Description("The guide's title. Default: the goal of the shot list's draft, else its description, else its name.")] string? title = null,
        [Description("Scan the screenshots for private data (Windows OCR, on this machine). Turn off only for a test app without real data.")] bool scanPrivacy = true,
        [Description("Cover medium and high findings with a solid box. Off: they stay and the result warns.")] bool redact = true,
        [Description("Write the guide even though steps of the take failed (it then starts with a visible warning listing them, and publish refuses it unless forced). Only when the user asked for it; normally fix the shot list and film again.")] bool allowFailed = false,
        CancellationToken cancellationToken = default)
    {
        var culture = Culture(language);

        if (!Enum.TryParse<GuideCaptions>(captions, true, out var captionMode) || !Enum.IsDefined(captionMode))
            throw new McpException("captions must be one of: complement, replace.");

        var (recording, take, sources) = Take(name, recordingId);
        var folder = take.FolderIn(_store);
        var list = LoadList(take.ShotList, folder);

        ShotEdits edits;
        string? goal;

        try
        {
            edits = ShotEdits.Load(folder);
            goal = ShotDraft.Load(folder)?.Goal;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            throw new McpException($"The edits or the draft of \"{list.Name}\" cannot be read: {ex.Message}");
        }

        var output = string.IsNullOrWhiteSpace(outputFolder) ? DefaultFolder(list.Name) : Path.GetFullPath(outputFolder);
        var source = new GuideSource(list, take, recording.Frames, sources, edits, goal);
        GuideResult result;

        try
        {
            result = await GuideExport.ExportAsync(source, output, new GuideOptions(culture, captionMode, highlight, Title: title, AllowFailed: allowFailed), new GuidePrivacy(scanPrivacy, redact), cancellationToken);
        }
        catch (FailedTakeException ex)
        {
            throw new McpException($"{ex.Message} Take '{RecordingSession.IdOf(recording)}'.", ex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new McpException("The guide could not be written: " + ex.Message, ex);
        }

        logger.LogInformation("Guide of {Name} from {Id} written to {Path}: {Steps} steps, {Images} screenshots, {Changed} files changed, {Redacted} findings covered",
            list.Name, RecordingSession.IdOf(recording), result.Path, result.Guide.Steps.Count, result.Images.Count, result.Changed.Count, result.Redacted.Count);

        return Describe(result, RecordingSession.IdOf(recording));
    }

    internal static GuideInfo Describe(GuideResult result, string recordingId) => new(
        result.Path,
        recordingId,
        result.Guide.Title,
        result.Guide.Steps.Select(s => new GuideStepInfo(s.Number, s.StepId, s.Heading, s.Image, s.Note)).ToList(),
        result.Changed,
        result.Removed,
        result.Redacted.Select(s => $"{s.Image}: {Editing.Privacy.RedactionPlan.Name(s.Kind)} {s.Masked}").ToList(),
        result.PrivacyWarning,
        result.Guide.Failure?.Lines);

    internal static CultureInfo? Culture(string? language) => (language ?? "en").Trim().ToLowerInvariant() switch
    {
        "" or "en" or "english" => null,
        "de" or "german" or "deutsch" => CultureInfo.GetCultureInfo("de"),
        _ => throw new McpException("language must be en or de.")
    };

    /// <summary>
    /// Videos\Glasstake\Guides\&lt;shot list&gt;.
    /// </summary>
    internal static string DefaultFolder(string shotList) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Glasstake", "Guides", string.Concat(shotList.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)));

    private (Recording Recording, ShotTake Take, IReadOnlyList<SourceSpan>? Sources) Take(string? name, string? recordingId)
    {
        if (string.IsNullOrWhiteSpace(recordingId))
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new McpException("Give the shot list name or the recording id of a take.");

            var latest = Takes.Latest(name) ?? throw new McpException($"\"{name}\" was never filmed. Call film_shot_list first.");
            return (latest.Recording, latest.Take, null);
        }

        var recording = session.Get(recordingId);
        var (original, take) = ShotTools.TakeOf(recording);

        if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, take.ShotList, StringComparison.OrdinalIgnoreCase))
            throw new McpException($"'{recording.Id}' is a take of \"{take.ShotList}\", not of \"{name}\".");

        if (string.Equals(recording.Folder, original.Folder, StringComparison.OrdinalIgnoreCase))
            return (recording, take, null);

        var edit = ReviewFiles.ReadEdit(recording.Folder);

        if (edit == null || edit.Sources.Count != recording.Frames.Count)
            throw new McpException($"'{recording.Id}' cannot be mapped to its take (its Edit.json is missing or does not match its frames). Use the raw take.");

        return (recording, take, edit.Sources);
    }

    private static ShotList LoadList(string name, string folder)
    {
        try
        {
            //The folder the take was filmed from (FIX1), which may be outside the shot list store.
            return ShotList.Load(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or DirectoryNotFoundException or InvalidDataException or JsonException)
        {
            throw new McpException($"The shot list \"{name}\" cannot be read: {ex.Message}");
        }
    }
}

/// <param name="Image">Relative to guide.md; null when the step has no screenshot (see Note).</param>
public sealed record GuideStepInfo(int Number, string StepId, string Heading, string? Image, string? Note);

/// <param name="Changed">Files that are new or differ from the last export in this folder; empty when nothing changed.</param>
/// <param name="Removed">Screenshots of the last export that are not used anymore, deleted.</param>
/// <param name="Redacted">What was covered in which screenshot (masked values only).</param>
/// <param name="PrivacyWarning">Set when the screenshots were not scanned, or private data is still visible. Tell the user before the guide is published.</param>
/// <param name="FailedSteps">Set when the guide was forced from a failed take (allowFailed): the steps that did not play.</param>
public sealed record GuideInfo(string Path, string RecordingId, string Title, IReadOnlyList<GuideStepInfo> Steps, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed, IReadOnlyList<string> Redacted, string? PrivacyWarning, IReadOnlyList<string>? FailedSteps = null);
