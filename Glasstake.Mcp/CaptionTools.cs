using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Glasstake.Mcp;

/// <summary>
/// Caption proposals, review before apply: the agent proposes new captions for steps (after a re-shoot found a renamed
/// element, say), the user reviews the take with them in Studio, and only a kept review changes edits.json and the
/// shot list.
/// </summary>
[McpServerToolType]
public sealed class CaptionTools(RecordingSession session, ILogger<CaptionTools> logger)
{
    private readonly ShotListStore _store = new();

    [McpServerTool(Name = "propose_captions"), Description("Proposes new captions for steps of a filmed shot list, for example when reshoot or glasstake check reports \"step … changed (renamed …): check that the caption still fits\". Nothing changes yet: the server renders the shot list's take with the proposed captions (all other anchored edits as they are) as an edit and opens it in Glasstake Studio for review next to the take. edits.json and the shot list change only when the user keeps it: call get_caption_proposal for the answer, which applies a kept proposal.")]
    public async Task<CaptionProposalInfo> ProposeCaptions(
        McpServer server,
        [Description("Step id → new caption, e.g. {\"customer\": \"Enter the client\"}. Steps without a caption get one in the shot list.")] Dictionary<string, string> captions,
        [Description("Why, in one short sentence for the user (e.g. \"The Customer box is called Client in 1.1.0.\").")] string summary,
        [Description("A take filmed from the shot list, or an edit of it (a re-shot version). Default: the newest recording.")] string? recordingId = null)
    {
        var (review, proposal) = await ProposeAsync(session.Get(recordingId), captions, summary, _store);

        //Same as request_review: Review.json with the summary, then Studio's review window.
        new ReviewTools(session).RequestReview(server, proposal.Summary(summary), review.Id);
        logger.LogInformation("Caption proposal for {ShotList} as {Id}: {Count} change(s)", proposal.ShotList, review.Id, proposal.Changes.Count);

        return Info(review.Id, proposal, "pending", null);
    }

    [McpServerTool(Name = "get_caption_proposal"), Description("The user's answer to propose_captions: pending, applied (the user kept the review: the new captions are now in edits.json and the shot list, so every later reshoot, guide and add_step_captions uses them), rejected (nothing changed) or feedback (nothing changed; propose again following it). Waits up to waitSeconds for an answer.")]
    public async Task<CaptionProposalInfo> GetCaptionProposal(
        [Description("Recording id that propose_captions returned. Default: the newest recording.")] string? recordingId = null,
        [Description("Seconds to wait for the user's answer, 0 to 300. 0 returns at once.")] int waitSeconds = 60,
        CancellationToken cancellationToken = default)
    {
        var project = session.Get(recordingId);
        var id = RecordingSession.IdOf(project);
        var proposal = CaptionProposal.Load(project.Folder) ?? throw new McpException($"'{id}' is not a caption proposal. Call propose_captions first.");

        //get_review waits, and deletes the edit when the user rejected it and asked for that.
        var review = await new ReviewTools(session).GetReview(id, waitSeconds, cancellationToken);
        var decided = Decide(proposal, review.Verdict, project.Folder, _store);

        return Info(id, decided, decided.State == ProposalState.Applied ? "applied" : review.Verdict, review.Feedback);
    }

    /// <summary>
    /// Builds the proposal for <paramref name="project"/>'s take and renders the review edit (no Studio). The edit's
    /// folder holds the proposal.
    /// </summary>
    internal static async Task<(Recording Review, CaptionProposal Proposal)> ProposeAsync(Recording project, IReadOnlyDictionary<string, string>? captions, string summary, ShotListStore store)
    {
        if (string.IsNullOrWhiteSpace(summary))
            throw new McpException("summary must not be empty.");

        var (take, shots) = ShotTools.TakeOf(project);
        var (list, folder) = Load(store, shots);
        var edits = ShotEdits.Load(folder);
        CaptionProposal proposal;

        try
        {
            proposal = CaptionProposal.Build(list, edits, captions ?? new Dictionary<string, string>(), RecordingSession.IdOf(take));
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message, ex);
        }

        Recording review;

        try
        {
            review = await Task.Run(() => CaptionProposal.Render(take, shots, proposal.ApplyTo(edits)));
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }

        proposal.Save(review.Folder);
        return (review, proposal);
    }

    /// <summary>
    /// Applies a kept proposal once (edits.json and the shot list) and marks it; a rejected one or feedback is marked
    /// rejected; a pending one stays. Returns the proposal as saved.
    /// </summary>
    internal static CaptionProposal Decide(CaptionProposal proposal, string verdict, string reviewFolder, ShotListStore store)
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

        //The take the review was made on knows its shot list folder (also outside the store); else by name.
        var take = Recording.Load(reviewFolder) is { } review && Takes.Of(review) is { } found && string.Equals(found.Take.ShotList, proposal.ShotList, StringComparison.Ordinal) ? found.Take : null;
        var (list, folder) = take != null ? Load(store, take) : Load(store, proposal.ShotList);
        proposal.ApplyTo(ShotEdits.Load(folder)).Save(folder);
        proposal.ApplyTo(list).Save(folder);

        var applied = proposal with { State = ProposalState.Applied, Decided = DateTime.Now };
        applied.Save(reviewFolder);
        return applied;
    }

    private static (ShotList List, string Folder) Load(ShotListStore store, ShotTake take)
    {
        try
        {
            var folder = take.FolderIn(store);
            return (ShotList.Load(folder), folder);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException or JsonException or ArgumentException)
        {
            throw new McpException($"The shot list \"{take.ShotList}\" cannot be read: {ex.Message}");
        }
    }

    private static (ShotList List, string Folder) Load(ShotListStore store, string name)
    {
        try
        {
            return (store.Load(name), store.FolderOf(name));
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or JsonException or ArgumentException)
        {
            throw new McpException($"The shot list \"{name}\" cannot be read: {ex.Message}");
        }
    }

    private static CaptionProposalInfo Info(string id, CaptionProposal proposal, string state, string? feedback) =>
        new(id, proposal.ShotList, state, proposal.Changes.Select(s => s.Describe()).ToList(), feedback);
}

/// <param name="RecordingId">The review edit: the take with the proposed captions.</param>
/// <param name="State">pending, applied, rejected or feedback.</param>
/// <param name="Changes">One line per proposed caption: before → after.</param>
public sealed record CaptionProposalInfo(string RecordingId, string ShotList, string State, IReadOnlyList<string> Changes, string? Feedback = null);
