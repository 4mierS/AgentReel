using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Glasstake.Direct.Registry;
using Glasstake.Publish;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Glasstake.Mcp;

/// <summary>
/// Publishing approved videos and guides into the customer's docs repository (a branch and pull request per video;
/// merging it is the approval). Same path as <c>glasstake publish</c>.
/// </summary>
[McpServerToolType]
public sealed class PublishTools(ILogger<PublishTools> logger)
{
    [McpServerTool(Name = "publish"), Description("Publishes re-shot videos and their guides into the docs repository named by the video registry (glasstake.json, the video's \"publish\" entry, docs/publish.md): copies the MP4, GIF and guide.md with images/ to their places, commits on the branch glasstake/<id>, pushes and opens a pull request that lists what changed, the privacy result and before/after links. Merging the pull request is the approval. Nothing happens when the docs repository already has the same files; running it again updates the same branch and pull request. By default the files come from the newest check run (glasstake check --reshoot, check.json): only re-shot versions are published, never unchanged, broken or failed ones; a guide made from a take whose steps failed is refused (an error listing the steps) unless allowFailed. dryRun is on by default: show the user what would change and publish (dryRun false) only after they agree. A version with privacy findings, or files given by hand (never scanned), needs acceptPrivacy, which you set only after the user looked at the video. The GitHub token is read from the environment (GLASSTAKE_GITHUB_TOKEN, GITHUB_TOKEN or GH_TOKEN), never from a file or a parameter.")]
    public async Task<PublishInfo> Publish(
        [Description("The registry file or the folder that holds glasstake.json.")] string registry,
        [Description("Video ids to publish. Default: every video with a publish entry.")] string[]? videoIds = null,
        [Description("The output folder of glasstake check --reshoot (has check.json). Default: the newest run in <registry folder>/glasstake-runs. Ignored when files are given by hand.")] string? checkFolder = null,
        [Description("An MP4 to publish instead of the check's (exactly one video id). For example the result of export after the user approved it in review.")] string? videoFile = null,
        [Description("A GIF to publish (exactly one video id).")] string? gifFile = null,
        [Description("A guide folder (guide.md and images/, as export_guide writes it) to publish (exactly one video id).")] string? guideFolder = null,
        [Description("Publish although Privacy Shield found something, could not scan, or the files were given by hand. Only after the user looked at the video and agreed.")] bool acceptPrivacy = false,
        [Description("Only report what would change; commit, push and open nothing. Default true.")] bool dryRun = true,
        [Description("Publish a guide that was forced from a take whose steps failed (export_guide with allowFailed; it shows a warning). Without it such a video is refused with an error. Only when the user asked for it.")] bool allowFailed = false,
        CancellationToken cancellationToken = default)
    {
        VideoRegistry loaded;

        try
        {
            loaded = VideoRegistry.Load(registry);
        }
        catch (Exception ex) when (ex is FileNotFoundException or RegistryException or IOException)
        {
            throw new McpException(ex.Message);
        }

        var ids = videoIds ?? [];
        var unknown = ids.FirstOrDefault(f => !loaded.Videos.Any(a => a.Id.Equals(f, StringComparison.OrdinalIgnoreCase)));

        if (unknown != null)
            throw new McpException($"The registry has no video '{unknown}'.");

        var chosen = ids.Length == 0 ? loaded.Videos.Where(w => w.Publish != null).ToList()
            : loaded.Videos.Where(w => ids.Contains(w.Id, StringComparer.OrdinalIgnoreCase)).ToList();

        if (chosen.FirstOrDefault(f => f.Publish == null) is { } missing)
            throw new McpException($"'{missing.Id}' has no \"publish\" entry in the registry. Add one (target docs-repo, path, guide; see docs/publish.md).");

        if (chosen.Count == 0)
            throw new McpException("No video in the registry has a \"publish\" entry (see docs/publish.md).");

        var sources = new PublishSources(videoFile, gifFile, guideFolder);

        if (sources.Any && chosen.Count != 1)
            throw new McpException("videoFile, gifFile and guideFolder need exactly one video id.");

        var check = !string.IsNullOrWhiteSpace(checkFolder) ? Path.GetFullPath(checkFolder)
            : sources.Any ? null
            : PublishPlanner.LatestCheck(Path.Combine(loaded.Folder, "glasstake-runs"))
              ?? throw new McpException("There is no check run to publish from. Run glasstake check --reshoot, give checkFolder, or give the files by hand.");

        IReadOnlyList<PublishOutcome> outcomes;

        try
        {
            outcomes = await Publisher.PublishAsync(chosen.Select(ToPublish).ToList(), loaded.Folder, check, sources, acceptPrivacy, dryRun, cancellationToken: cancellationToken, allowFailed: allowFailed);
        }
        catch (Exception ex) when (ex is PublishException or IOException or JsonException)
        {
            throw new McpException(ex.Message, ex);
        }

        foreach (var outcome in outcomes)
            logger.LogInformation("Publish {Line}", outcome.Describe());

        //A guide of a failed take is an error, not a quiet skip: the agent must not report it as published or pending.
        if (outcomes.Any(a => a.Skipped?.StartsWith(PublishPlanner.FailedTakeSkip, StringComparison.Ordinal) == true))
            throw new McpException("Refused: " + string.Join("\n", outcomes.Select(s => s.Describe())));

        return new PublishInfo(check, dryRun, outcomes.Select(s => new PublishVideoInfo(
            s.VideoId,
            s.Error != null ? "failed" : s.Skipped != null ? "skipped" : s.Result!.State.ToString().ToLowerInvariant(),
            s.Error ?? s.Skipped ?? s.Result!.Message,
            s.Result?.Changed ?? [],
            s.Result?.Branch,
            s.Result?.PullRequest,
            s.Warnings)).ToList());
    }

    internal static PublishVideo ToPublish(RegisteredVideo video) =>
        new(video.Id, video.DisplayName, video.AppVersion, video.Publish!.Target, video.Publish.Path, video.Publish.Settings);
}

/// <param name="State">opened, updated, unchanged, pushed (no pull request: no token or not GitHub), dryrun, skipped or failed.</param>
/// <param name="Changed">Paths in the docs repository that are new, changed or removed.</param>
/// <param name="PullRequest">The pull request to show the user; merging it publishes.</param>
public sealed record PublishVideoInfo(string VideoId, string State, string Message, IReadOnlyList<string> Changed, string? Branch, string? PullRequest, IReadOnlyList<string> Warnings);

/// <param name="CheckFolder">The check run the files came from (null for files by hand).</param>
public sealed record PublishInfo(string? CheckFolder, bool DryRun, IReadOnlyList<PublishVideoInfo> Videos);
