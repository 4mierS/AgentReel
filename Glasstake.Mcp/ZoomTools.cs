using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Zoom;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Glasstake.Mcp;

/// <summary>
/// Zoom and pan anchored to steps (A2), review before apply: the agent proposes a zoom ("zoom on the element of step
/// customer, hold until export"), the user reviews an edit with it painted in, and only a kept review saves it in
/// edits.json (shot lists) or zooms.json (hand recordings). Saved zooms are painted at export and follow the element
/// after a re-shoot. Studio's ZOOM panel edits the same files.
/// </summary>
[McpServerToolType]
public sealed class ZoomTools(RecordingSession session, ILogger<ZoomTools> logger)
{
    private readonly ShotListStore _store = new();

    [McpServerTool(Name = "add_zoom"), Description("Proposes a zoom: for a recording filmed from a shot list, on the element of a step (stepId), held until the end of endStepId, eased in and out; after a reshoot it follows the element of the new take. For a hand recording, on an area (x, y, width, height) from startMs to endMs. Nothing changes yet: the server renders an edit with the zoom painted in and opens it in Glasstake Studio for review. The zoom is saved (and used by every export and reshoot) only when the user keeps it: call get_zoom_proposal for the answer. Two zooms in a row pan from one element to the next.")]
    public async Task<ZoomProposalInfo> AddZoom(
        McpServer server,
        [Description("Step to zoom on (the zoom starts with it). Needs a recording filmed from a shot list.")] string? stepId = null,
        [Description("With stepId: hold the zoom until the end of this later step. Default: the end of stepId.")] string? endStepId = null,
        [Description("With stepId: zoom on the step's element (default). false zooms on x/y/width/height instead, at the step's time.")] bool followElement = true,
        [Description("Left edge of the area, in pixels of the recording (hand recordings, or followElement false).")] int? x = null,
        [Description("Top edge of the area, in pixels of the recording.")] int? y = null,
        [Description("Width of the area in pixels.")] int? width = null,
        [Description("Height of the area in pixels.")] int? height = null,
        [Description("Hand recordings: start of the zoom in milliseconds of this recording.")] int? startMs = null,
        [Description("Hand recordings: end of the zoom (it eases out after it), in milliseconds of this recording.")] int? endMs = null,
        [Description("Zoom level 1 to 8 (2 shows half the width). Omit or 0 to fit the element or area with its padding (at most 3x).")] double? zoom = null,
        [Description("Pixels of space around the element or area when fitting.")] int padding = ZoomGeometry.DefaultPadding,
        [Description("How long the zoom moves in and out, 0 to 5000 ms. 0 cuts.")] int easeMs = ZoomGeometry.DefaultEaseMs,
        [Description("Why, in one short sentence for the user. Default: a description of the zoom.")] string? summary = null,
        [Description("A take filmed from a shot list, an edit of it, or a hand recording. Default: the newest recording.")] string? recordingId = null)
    {
        var project = session.Get(recordingId);
        var proposal = Build(project, _store, stepId, endStepId, followElement, x, y, width, height, startMs, endMs, zoom, padding, easeMs);
        return await ProposeAsync(server, project, proposal, summary);
    }

    [McpServerTool(Name = "remove_zoom"), Description("Proposes removing a saved zoom (ids from list_zooms). Like add_zoom it goes through the user's review first: the server renders an edit without that zoom and opens it in Glasstake Studio; call get_zoom_proposal for the answer.")]
    public async Task<ZoomProposalInfo> RemoveZoom(
        McpServer server,
        [Description("The zoom's id, from list_zooms.")] string zoomId,
        [Description("Why, in one short sentence for the user.")] string? summary = null,
        [Description("The recording the zoom belongs to (a take, an edit of it, or a hand recording). Default: the newest recording.")] string? recordingId = null)
    {
        if (string.IsNullOrWhiteSpace(zoomId))
            throw new McpException("zoomId must not be empty.");

        var project = session.Get(recordingId);
        var source = ZoomPlan.Locate(project, _store);
        var proposal = new ZoomProposal(source.ShotList, source.Original.Id, [], [], [zoomId.Trim()]);
        return await ProposeAsync(server, project, proposal, summary);
    }

    [McpServerTool(Name = "list_zooms", ReadOnly = true), Description("Lists the saved zooms of a recording (anchored to steps in the shot list's edits.json, or manual in the hand recording's zooms.json): id, what it zooms on, where it plays in this recording and how far it zooms, or why it does not play (a missing step, a cut part). With previewMs, also returns the frame at that time as exported (with the zoom).")]
    public IEnumerable<ContentBlock> ListZooms(
        [Description("Recording id. Default: the newest recording.")] string? recordingId = null,
        [Description("Also return the frame shown at this time (milliseconds of the recording), zoomed as exported.")] int? previewMs = null,
        [Description("Width of the preview in pixels, 80 to 1280.")] int previewWidth = 640)
    {
        var project = session.Get(recordingId);
        var source = ZoomPlan.Locate(project, _store);
        var entries = ZoomPlan.List(project, store: _store);
        var info = new ZoomListInfo(RecordingSession.IdOf(project), source.ShotList, source.ShotList != null ? Path.Combine(source.ShotListFolder!, ShotEdits.FileName) : null,
            Path.Combine(source.ManualFolder, ManualZooms.FileName), ZoomPlan.IsBaked(project),
            entries.Select(s => new ZoomItem(s.Id, s.Anchored ? "anchored" : "manual", s.Description, s.StartMs, s.EndMs,
                s.View is { } v ? Math.Round(ZoomGeometry.Level(v, project.Width), 2) : null,
                s.View is { } r ? new ZoomArea((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height)) : null, s.EaseMs, s.Note)).ToList());

        var blocks = new List<ContentBlock> { new TextContentBlock { Text = JsonSerializer.Serialize(info, ShotList.Json) } };

        if (previewMs is { } ms)
        {
            if (ms < 0 || ms >= Math.Max(1, project.Duration))
                throw new McpException($"previewMs must lie inside 0 to {project.Duration} ms.");

            var track = ZoomPlan.IsBaked(project) ? null : ZoomPlan.For(project, null, null, _store);
            blocks.Add(ImageContentBlock.FromBytes(ZoomStage.PreviewPng(project, ms, Math.Clamp(previewWidth, 80, 1280), track is { IsEmpty: false } ? track : null), "image/png"));
        }

        return blocks;
    }

    [McpServerTool(Name = "get_zoom_proposal"), Description("The user's answer to add_zoom or remove_zoom: pending, applied (the user kept the review: the zoom is saved, so every export and reshoot uses it), rejected (nothing changed) or feedback (nothing changed; propose again following it). Waits up to waitSeconds for an answer.")]
    public async Task<ZoomProposalInfo> GetZoomProposal(
        [Description("Recording id that add_zoom or remove_zoom returned. Default: the newest recording.")] string? recordingId = null,
        [Description("Seconds to wait for the user's answer, 0 to 300. 0 returns at once.")] int waitSeconds = 60,
        CancellationToken cancellationToken = default)
    {
        var project = session.Get(recordingId);
        var id = RecordingSession.IdOf(project);
        var proposal = ZoomProposal.Load(project.Folder) ?? throw new McpException($"'{id}' is not a zoom proposal. Call add_zoom or remove_zoom first.");
        var source = SourceOf(proposal, project);
        var changes = proposal.Changes(source);

        var review = await new ReviewTools(session).GetReview(id, waitSeconds, cancellationToken);
        var decided = Decide(proposal, review.Verdict, project.Folder, source);

        return new ZoomProposalInfo(id, proposal.ShotList, decided.State == ProposalState.Applied ? "applied" : review.Verdict, changes, Ids(proposal), review.Feedback);
    }

    /// <summary>
    /// The proposal for an add_zoom call, checked (no Studio, no files written). Throws <see cref="McpException"/>.
    /// </summary>
    internal static ZoomProposal Build(Recording project, ShotListStore store, string? stepId, string? endStepId, bool followElement, int? x, int? y, int? width, int? height,
        int? startMs, int? endMs, double? zoom, int padding, int easeMs)
    {
        if (zoom is { } level && level != 0 && (level < 1 || level > ZoomGeometry.MaxLevel))
            throw new McpException($"zoom must be between 1 and {ZoomGeometry.MaxLevel.ToString(CultureInfo.InvariantCulture)}, or 0 to fit.");

        if (padding is < 0 or > 1000)
            throw new McpException("padding must be between 0 and 1000.");

        if (easeMs < 0 || easeMs > ZoomGeometry.MaxEaseMs)
            throw new McpException($"easeMs must be between 0 and {ZoomGeometry.MaxEaseMs}.");

        double? zoomLevel = zoom is null or 0 ? null : zoom;
        var source = ZoomPlan.Locate(project, store);

        if (stepId != null)
        {
            if (source.Take == null)
                throw new McpException($"'{project.Id}' was not filmed from a shot list, so it has no steps. Give startMs, endMs and x/y/width/height instead.");

            if (string.IsNullOrWhiteSpace(stepId))
                throw new McpException("stepId must not be empty.");

            var hasArea = x != null || y != null || width != null || height != null;
            var follow = followElement && !hasArea;
            Box? area = follow ? null : Area(project, x, y, width, height);
            var edit = new AnchoredEdit(AnchoredEdit.NewId(), AnchorKind.Zoom, new StepAnchor(stepId.Trim(), EndStepId: string.IsNullOrWhiteSpace(endStepId) ? null : endStepId.Trim()),
                Area: area, FollowElement: follow, Padding: padding, ZoomLevel: zoomLevel, EaseMs: easeMs);

            var resolution = Anchors.Resolve([edit], source.Take, source.Original.Duration, source.Original.Width, source.Original.Height);

            if (resolution.Dropped.FirstOrDefault() is { } dropped)
                throw new McpException($"The zoom cannot be placed: {dropped.Reason}.");

            return new ZoomProposal(source.ShotList, source.Original.Id, [edit], [], []);
        }

        if (startMs is not { } start || endMs is not { } end)
            throw new McpException(source.Take != null
                ? "Give stepId (and endStepId) to anchor the zoom to steps, so it survives a reshoot."
                : "Give startMs and endMs (and x, y, width, height) for a zoom in a hand recording.");

        if (start < 0 || end > project.Duration || start >= end)
            throw new McpException($"The range {start} to {end} ms must lie inside 0 to {project.Duration} ms and must not be empty.");

        int from, to;

        try
        {
            from = ZoomPlan.ToOriginal(project, source, start);
            to = ZoomPlan.ToOriginal(project, source, end);
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }

        if (to <= from)
            to = Math.Min(source.Original.Duration, from + (end - start));

        var manual = new ManualZoom(AnchoredEdit.NewId(), from, to, Area(project, x, y, width, height), zoomLevel, easeMs, padding);
        return new ZoomProposal(source.ShotList, source.Original.Id, [], [manual], []);
    }

    /// <summary>
    /// Renders the review edit for <paramref name="proposal"/> and saves the proposal in it (no Studio).
    /// </summary>
    internal static async Task<(Recording Review, string Summary)> RenderAsync(Recording project, ZoomProposal proposal, string? why, ShotListStore store)
    {
        var source = ZoomPlan.Locate(project, store);

        try
        {
            proposal.Validate(source);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message, ex);
        }

        var summary = proposal.Summary(why, source);
        var description = proposal.Changes(source) is { Count: 1 } one ? one[0] : $"{proposal.Changes(source).Count} zoom changes";

        try
        {
            var review = await Task.Run(() => proposal.Render(project, source, description, store));
            return (review, summary);
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Applies a kept proposal once and marks it; a rejected one or feedback is marked rejected; a pending one stays.
    /// </summary>
    internal static ZoomProposal Decide(ZoomProposal proposal, string verdict, string reviewFolder, ZoomSource source)
    {
        if (proposal.State != ProposalState.Pending || verdict == "pending")
            return proposal;

        if (verdict != "accepted")
        {
            var rejected = proposal with { State = ProposalState.Rejected, Decided = DateTime.Now };

            if (Directory.Exists(reviewFolder))
                rejected.Save(reviewFolder);

            return rejected;
        }

        proposal.Apply(source);

        var applied = proposal with { State = ProposalState.Applied, Decided = DateTime.Now };
        applied.Save(reviewFolder);
        return applied;
    }

    private async Task<ZoomProposalInfo> ProposeAsync(McpServer server, Recording project, ZoomProposal proposal, string? why)
    {
        var (review, summary) = await RenderAsync(project, proposal, why, _store);
        var source = ZoomPlan.Locate(project, _store);

        //Same as request_review: Review.json with the summary, then Studio's review window.
        new ReviewTools(session).RequestReview(server, summary, review.Id);
        logger.LogInformation("Zoom proposal for {Recording} as {Id}", project.Id, review.Id);

        return new ZoomProposalInfo(review.Id, proposal.ShotList, "pending", proposal.Changes(source), Ids(proposal));
    }

    private ZoomSource SourceOf(ZoomProposal proposal, Recording review)
    {
        //The review edit's chain leads to the same original as the recording it was made from.
        try
        {
            return ZoomPlan.Locate(review, _store);
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException)
        {
            throw new McpException($"The recording of the proposal ('{proposal.OriginalId}') cannot be read: {ex.Message}");
        }
    }

    private static IReadOnlyList<string> Ids(ZoomProposal proposal) => [.. proposal.Add.Select(s => s.Id), .. proposal.AddManual.Select(s => s.Id), .. proposal.Remove];

    private static Box Area(Recording project, int? x, int? y, int? width, int? height)
    {
        if (x is not { } left || y is not { } top || width is not { } w || height is not { } h)
            throw new McpException("Give x, y, width and height of the area (or stepId with followElement).");

        if (w <= 0 || h <= 0)
            throw new McpException("width and height must be positive.");

        if (left >= project.Width || top >= project.Height || left + w <= 0 || top + h <= 0)
            throw new McpException($"The area lies outside the recording ({project.Width}x{project.Height} pixels).");

        return new Box(left, top, w, h);
    }
}

/// <param name="RecordingId">The review edit: the recording with the proposed zooms painted in.</param>
/// <param name="State">pending, applied, rejected or feedback.</param>
/// <param name="Changes">One line per change.</param>
/// <param name="ZoomIds">The ids of the added or removed zooms (for list_zooms and remove_zoom).</param>
public sealed record ZoomProposalInfo(string RecordingId, string? ShotList, string State, IReadOnlyList<string> Changes, IReadOnlyList<string> ZoomIds, string? Feedback = null);

/// <param name="EditsFile">The shot list's edits.json (anchored zooms), null for a hand recording.</param>
/// <param name="ManualFile">The original recording's zooms.json (manual zooms).</param>
/// <param name="Baked">True for a review edit with its zooms painted in (exports do not zoom it again).</param>
public sealed record ZoomListInfo(string RecordingId, string? ShotList, string? EditsFile, string ManualFile, bool Baked, IReadOnlyList<ZoomItem> Zooms);

/// <param name="Kind">anchored (edits.json, follows steps) or manual (zooms.json, fixed times).</param>
/// <param name="StartMs">Where it starts in this recording, null when it does not play in it.</param>
/// <param name="Level">How far it zooms (2 = half the width).</param>
/// <param name="View">The part of the frame it shows while it holds, in recording pixels.</param>
/// <param name="Note">Where it lands, or why it does not.</param>
public sealed record ZoomItem(string Id, string Kind, string Description, int? StartMs, int? EndMs, double? Level, ZoomArea? View, int EaseMs, string Note);

public sealed record ZoomArea(int X, int Y, int Width, int Height);
