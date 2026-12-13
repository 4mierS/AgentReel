namespace Glasstake.Publish;

/// <summary>
/// A place approved videos and guides go: a docs repository today (<see cref="DocsRepoTarget"/>), upload adapters
/// (help centers, video sites) later. One call publishes one video: files in, result out. A target must be
/// idempotent (publishing the same files again changes nothing) and must not publish when nothing changed.
/// </summary>
public interface IPublishTarget
{
    /// <summary>
    /// The registry's <c>publish.target</c> value this adapter handles, e.g. <c>docs-repo</c>.
    /// </summary>
    string Name { get; }

    Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// One file to publish.
/// </summary>
/// <param name="Source">Full path of the file on this machine.</param>
/// <param name="Destination">Where it goes in the target, relative to its root, with forward slashes.</param>
public sealed record PublishFile(string Source, string Destination);

/// <summary>
/// One video's files and what to tell the reviewer about them.
/// </summary>
/// <param name="VideoId">The registry id (names the branch).</param>
/// <param name="Title">For people (commit, pull request).</param>
/// <param name="Files">Video, GIF, guide.md and its images.</param>
/// <param name="Owned">Destination folders that only Glasstake writes (the guide's images): files in them that are not
/// in <paramref name="Files"/> are removed, so screenshots of dropped steps do not linger.</param>
/// <param name="Notes">What changed and the privacy result, for the pull request.</param>
/// <param name="DryRun">Work out what would change, but commit, push and open nothing.</param>
public sealed record PublishRequest(string VideoId, string Title, IReadOnlyList<PublishFile> Files, IReadOnlyList<string> Owned, PublishNotes Notes, bool DryRun = false);

/// <param name="Changes">What changed in the app and the video (check reasons, re-shoot summary), one line each.</param>
/// <param name="Privacy">The Privacy Shield result in one line; null when unknown.</param>
/// <param name="PrivacyClean">False when private data may still be visible or the video was not scanned.</param>
/// <param name="AppVersion">The app version the new take shows.</param>
/// <param name="PreviousAppVersion">The version the published take showed, when it differs (shown as "1.0.0 → 1.1.0").</param>
/// <param name="RunUrl">The CI run that made the take (reports, artifacts).</param>
/// <param name="Build">The build the take was made from (GLASSTAKE_BUILD, else GITHUB_SHA). A new take of a build whose
/// take already waits for approval is not committed again: re-filming gives new bytes (capture timing, the desktop
/// behind the window's frame) but shows the same thing. Null = compare bytes only.</param>
public sealed record PublishNotes(IReadOnlyList<string> Changes, string? Privacy, bool PrivacyClean, string? AppVersion = null, string? RunUrl = null, string? Build = null, string? PreviousAppVersion = null)
{
    /// <summary>
    /// "1.0.0 → 1.1.0" when the published take showed another version, else the version; null when unknown.
    /// </summary>
    public string? VersionText => AppVersion == null ? null : PreviousAppVersion != null && PreviousAppVersion != AppVersion ? $"{PreviousAppVersion} → {AppVersion}" : AppVersion;
}

public enum PublishState
{
    /// <summary>The target already has these exact files: nothing was committed or opened.</summary>
    Unchanged,

    /// <summary>A new branch and pull request.</summary>
    Opened,

    /// <summary>The existing Glasstake branch got a new commit, or its pull request was refreshed.</summary>
    Updated,

    /// <summary>Changes were pushed, but no pull request could be opened (no API for this remote, or no token).</summary>
    Pushed,

    /// <summary>Dry run: <see cref="PublishResult.Changed"/> lists what would change.</summary>
    DryRun,

    /// <summary>Not published (see the message): nothing approved to publish, or open privacy findings.</summary>
    Skipped
}

/// <param name="Changed">Destination paths that are new, changed or removed compared with the target's base.</param>
/// <param name="PullRequest">The pull request's web address, when one was opened or found.</param>
public sealed record PublishResult(
    string VideoId,
    PublishState State,
    string Message,
    IReadOnlyList<string> Changed,
    string? Branch = null,
    string? Commit = null,
    string? PullRequest = null,
    int? PullRequestNumber = null);
