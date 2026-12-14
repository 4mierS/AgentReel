namespace Glasstake.Publish;

/// <summary>
/// What happened to one video.
/// </summary>
/// <param name="Result">Set when the target was called (opened, updated, unchanged, pushed, dry run).</param>
/// <param name="Skipped">Why the target was not called.</param>
/// <param name="Error">Why publishing failed (git, API, settings).</param>
public sealed record PublishOutcome(string VideoId, PublishResult? Result, string? Skipped, IReadOnlyList<string> Warnings, string? Error = null, bool NeedsPerson = false)
{
    /// <summary>
    /// One line for people.
    /// </summary>
    public string Describe() => Error != null ? $"{VideoId}: failed: {Error}"
        : Skipped != null ? $"{VideoId}: skipped: {Skipped}"
        : $"{VideoId}: {Result!.State.ToString().ToLowerInvariant()}: {Result.Message}{(Result.PullRequest != null ? " " + Result.PullRequest : "")}";
}

/// <summary>
/// Publishes registered videos one after the other: the shared path of <c>glasstake publish</c> and the MCP tool. A
/// failing video does not stop the others.
/// </summary>
public static class Publisher
{
    /// <param name="checkFolder">The output of <c>glasstake check --reshoot</c> (check.json); null when the files are given by hand.</param>
    /// <param name="sources">Files given by hand; only for a single video.</param>
    /// <param name="allowFailed">Publish guides that were forced from a failed take (they carry a warning).</param>
    public static async Task<IReadOnlyList<PublishOutcome>> PublishAsync(
        IReadOnlyList<PublishVideo> videos,
        string registryFolder,
        string? checkFolder,
        PublishSources? sources = null,
        bool acceptPrivacy = false,
        bool dryRun = false,
        IPullRequestApi? api = null,
        Func<string, string?>? environment = null,
        CancellationToken cancellationToken = default,
        bool allowFailed = false)
    {
        if (sources is { Any: true } && videos.Count != 1)
            throw new PublishException("Files given by hand (video, gif, guide) need exactly one video.");

        var entries = checkFolder == null ? [] : PublishPlanner.ReadCheck(checkFolder);
        var outcomes = new List<PublishOutcome>();

        foreach (var video in videos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var check = entries.FirstOrDefault(f => string.Equals(f.Id, video.Id, StringComparison.OrdinalIgnoreCase));
                var plan = PublishPlanner.Plan(video, check, checkFolder, sources, acceptPrivacy, dryRun, environment, allowFailed);

                if (plan.Request == null)
                {
                    outcomes.Add(new PublishOutcome(video.Id, null, plan.Skipped, plan.Warnings, NeedsPerson: plan.NeedsPerson));
                    continue;
                }

                var target = PublishPlanner.Target(video, registryFolder, api, environment);
                var result = await target.PublishAsync(plan.Request, cancellationToken);
                outcomes.Add(new PublishOutcome(video.Id, result, null, plan.Warnings));
            }
            catch (PublishException ex)
            {
                outcomes.Add(new PublishOutcome(video.Id, null, null, [], ex.Message, true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                outcomes.Add(new PublishOutcome(video.Id, null, null, [], ex.Message, true));
            }
        }

        return outcomes;
    }

    /// <summary>
    /// 0 when everything was published or had nothing to publish, 2 when a video needs a person (skipped for privacy,
    /// a broken or failed re-shoot), 1 when publishing failed.
    /// </summary>
    public static int ExitCode(IReadOnlyList<PublishOutcome> outcomes) =>
        outcomes.Any(a => a.Error != null) ? 1 : outcomes.Any(a => a.NeedsPerson) ? 2 : 0;
}
