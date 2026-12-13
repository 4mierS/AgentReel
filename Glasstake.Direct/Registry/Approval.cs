using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glasstake.Direct.Registry;

/// <summary>
/// Where a re-shot version of a registered video stands. Every new version starts <see cref="Pending"/>; only an
/// approved one is published (a video with <c>approval: auto-below-threshold</c> may be approved by the rule).
/// </summary>
public enum ApprovalState
{
    /// <summary>Re-shot and waiting for a person (review it, then <c>glasstake approve</c> or <c>reject</c>).</summary>
    Pending,

    /// <summary>A person (or the auto rule) approved it: <c>glasstake publish</c> publishes it.</summary>
    Approved,

    /// <summary>A person rejected it: never published; the next re-shoot makes a new pending version.</summary>
    Rejected,

    /// <summary>Approved and handed to the publish target (a pull request in the docs repository).</summary>
    Published
}

/// <summary>
/// Who decided and why.
/// </summary>
/// <param name="By">The person (or <c>auto</c> for the rule).</param>
/// <param name="AcceptPrivacy">The person looked at the Privacy Shield findings and lets the version be published anyway.</param>
public sealed record ApprovalDecision(string By, DateTime At, string? Note = null, bool AcceptPrivacy = false)
{
    public const string Auto = "auto";
}

/// <summary>
/// How to look at a pending version before deciding.
/// </summary>
/// <param name="Studio">The command that opens Studio's review window on the version (local runs).</param>
/// <param name="Report">The drift report of the check (elements and look, step by step).</param>
/// <param name="Run">The CI run that made the version (its artifacts hold the MP4, guide and reports).</param>
public sealed record ApprovalReview(string? Studio, string? Report, string? Run);

/// <summary>
/// What publishing did with the version.
/// </summary>
/// <param name="State">The publish target's state (opened, updated, unchanged, pushed).</param>
/// <param name="Proposal">True when a pending version was only proposed (a draft pull request), not approved.</param>
public sealed record ApprovalPublish(string State, DateTime At, string? PullRequest = null, string? Branch = null, bool Proposal = false);

/// <summary>
/// One video's newest re-shot version and its approval.
/// </summary>
/// <param name="Id">The registry id.</param>
/// <param name="Check">The check run folder the version came from (check.json, MP4, guide). Absolute: the state is
/// a file of this machine or CI job, not of the repository.</param>
/// <param name="Version">The edited version for review (recording id).</param>
/// <param name="VersionFolder">Its recording folder (what Studio reviews).</param>
/// <param name="Export">The MP4 (absolute).</param>
/// <param name="Guide">The guide.md (absolute), when written.</param>
/// <param name="Changes">What changed in the app (the check's reasons), one line each.</param>
/// <param name="VisualScore">The worst step's visual score (percent of the worst area that changed); null when the
/// look could not be compared.</param>
/// <param name="VisualThreshold">The video's threshold when it was checked.</param>
/// <param name="Clean">All steps played and every edit was placed.</param>
/// <param name="PrivacyClean">Privacy Shield found nothing medium or high in the video and the guide.</param>
/// <param name="Privacy">The Privacy Shield result in words.</param>
/// <param name="Auto">For <c>auto-below-threshold</c> videos: why the rule approved, or why it left the version to a person.</param>
public sealed record ApprovalEntry(
    string Id,
    ApprovalState State,
    string Check,
    DateTime CheckedAt,
    string? Take,
    string? Version,
    string? VersionFolder,
    string? Export,
    string? Guide,
    IReadOnlyList<string> Changes,
    double? VisualScore,
    double? VisualThreshold,
    bool Clean,
    bool PrivacyClean,
    string? Privacy,
    ApprovalMode Approval,
    string? Auto,
    ApprovalReview Review,
    ApprovalDecision? Decision = null,
    ApprovalPublish? Publish = null)
{
    /// <summary>
    /// One line for people.
    /// </summary>
    public string Describe() => State switch
    {
        ApprovalState.Pending => "pending approval" + (Publish is { Proposal: true, PullRequest: { } pr } ? $" (proposed in {pr})" : ""),
        ApprovalState.Approved => Decision?.By == ApprovalDecision.Auto ? $"approved by the rule ({Auto})" : $"approved by {Decision?.By ?? "?"}",
        ApprovalState.Rejected => $"rejected by {Decision?.By ?? "?"}" + (string.IsNullOrWhiteSpace(Decision?.Note) ? "" : $": {Decision.Note}"),
        _ => "published" + (Publish?.PullRequest is { } link ? $" ({link})" : "")
    };
}

/// <summary>
/// The approval state of a registry's videos: <c>glasstake.state.json</c> next to the registry (or where
/// <c>--state</c> points). <c>glasstake check --reshoot</c> adds every new version as pending; <c>glasstake approve</c>
/// and <c>reject</c> decide; <c>glasstake publish</c> publishes approved versions. It holds absolute paths of this
/// machine (takes, check runs), so it is not committed: locally it stays next to the registry (git-ignored), in CI it
/// is written into the check folder and uploaded with the artifacts. Schema: docs/approval.md.
/// </summary>
public sealed record ApprovalFile
{
    public const string FileName = "glasstake.state.json";
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public IReadOnlyList<ApprovalEntry> Videos { get; init; } = [];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) }
    };

    /// <summary>
    /// The default place: next to the registry.
    /// </summary>
    public static string DefaultPath(VideoRegistry registry) => Path.Combine(registry.Folder, FileName);

    public ApprovalEntry? this[string id] => Videos.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads the state; an empty state when the file does not exist yet.
    /// </summary>
    /// <exception cref="ApprovalException">The file is not valid.</exception>
    public static ApprovalFile Load(string path)
    {
        if (!File.Exists(path))
            return new ApprovalFile();

        try
        {
            var file = JsonSerializer.Deserialize<ApprovalFile>(File.ReadAllText(path), Json) ?? new ApprovalFile();

            return file.Version == CurrentVersion
                ? file with { Videos = file.Videos ?? [] }
                : throw new ApprovalException($"'{path}' has version {file.Version}; this Glasstake reads version {CurrentVersion}.");
        }
        catch (JsonException ex)
        {
            throw new ApprovalException($"'{path}' is not a valid approval state: {ex.Message}");
        }
    }

    /// <summary>
    /// Writes the state atomically.
    /// </summary>
    public void Save(string path)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        File.WriteAllText(temp, ToJson());
        File.Move(temp, full, true);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>
    /// The state with <paramref name="entry"/> in place of the video's old entry (kept in registry order of first appearance).
    /// </summary>
    public ApprovalFile With(ApprovalEntry entry)
    {
        var videos = Videos.ToList();
        var index = videos.FindIndex(f => string.Equals(f.Id, entry.Id, StringComparison.OrdinalIgnoreCase));

        if (index < 0)
            videos.Add(entry);
        else
            videos[index] = entry;

        return this with { Videos = videos };
    }
}

/// <summary>
/// A decision that cannot be made (no pending version, already published, privacy not accepted) or an unreadable
/// state file.
/// </summary>
public sealed class ApprovalException(string message) : Exception(message);

/// <summary>
/// The approval rules: what a check run adds to the state, the <c>auto-below-threshold</c> rule, approve/reject, what
/// may be published and what blocks the release. Pure functions over files: no desktop.
/// </summary>
public static class Approvals
{
    /// <summary>
    /// Adds every re-shot version of <paramref name="result"/> (reshoot state <c>pending-approval</c>) as a new entry:
    /// pending, or approved when the video's rule allows it. A newer version replaces the video's older entry, whatever
    /// its state. Failed re-shoots and videos that were not re-shot leave their entry as it is.
    /// </summary>
    /// <param name="checkFolder">Where check.json and the version's files are.</param>
    /// <param name="environment">For the CI run link (GITHUB_SERVER_URL, GITHUB_REPOSITORY, GITHUB_RUN_ID).</param>
    public static ApprovalFile Add(ApprovalFile state, VideoRegistry registry, CheckResult result, string checkFolder, DateTime now, Func<string, string?>? environment = null)
    {
        checkFolder = Path.GetFullPath(checkFolder);
        var run = RunUrl(environment ?? Environment.GetEnvironmentVariable);

        foreach (var video in result.Videos)
        {
            if (video.Reshoot is not { State: PendingVersion.Pending } shot)
                continue;

            var registered = registry.Videos.FirstOrDefault(f => string.Equals(f.Id, video.Id, StringComparison.OrdinalIgnoreCase));
            var threshold = registered?.VisualThreshold ?? VisualCheck.DefaultThreshold;
            var score = VisualScore(checkFolder, video);
            var privacyClean = shot.Privacy is { Clean: true } && shot.Guide?.PrivacyWarning == null;
            var privacy = (shot.Privacy?.Describe() ?? "Not scanned for private data.") + (shot.Guide?.PrivacyWarning is { } warning ? " Guide: " + warning : "");
            var mode = registered?.Approval ?? ApprovalMode.Always;
            var auto = mode == ApprovalMode.AutoBelowThreshold ? AutoRule(score, threshold, shot.Clean, privacyClean) : (Approve: false, Why: (string?)null);
            var report = video.Reports.TryGetValue(StructuralCheck.Name, out var structure) ? Path.GetFullPath(Path.Combine(checkFolder, structure)) : null;

            var entry = new ApprovalEntry(
                video.Id,
                auto.Approve ? ApprovalState.Approved : ApprovalState.Pending,
                checkFolder,
                now,
                shot.Take,
                shot.Version,
                shot.Folder,
                shot.Export == null ? null : Path.GetFullPath(Path.Combine(checkFolder, shot.Export)),
                shot.Guide?.Path == null ? null : Path.GetFullPath(Path.Combine(checkFolder, shot.Guide.Path)),
                video.Reasons.Where(w => w.Effect != VideoStatus.Unchanged).Select(s => (s.StepId == null ? "" : $"{s.StepId} ") + $"{s.Kind}: {s.Note}").ToList(),
                score.Score,
                threshold,
                shot.Clean,
                privacyClean,
                privacy,
                mode,
                auto.Why,
                new ApprovalReview(shot.Folder == null ? null : $"Glasstake.Studio.exe review \"{shot.Folder}\"", report, run),
                auto.Approve ? new ApprovalDecision(ApprovalDecision.Auto, now, auto.Why) : null);

            state = state.With(entry);
        }

        return state;
    }

    /// <summary>
    /// The <c>auto-below-threshold</c> rule: approve without a person only when the look of every step could be
    /// compared and stays below the threshold, every step played and every edit was placed, and Privacy Shield found
    /// nothing in the video or the guide. Anything else goes to a person.
    /// </summary>
    public static (bool Approve, string Why) AutoRule((double? Score, string? Unknown) visual, double threshold, bool clean, bool privacyClean)
    {
        if (visual.Score is not { } score)
            return (false, $"needs a person: {visual.Unknown ?? "the look could not be compared"}");

        if (score >= threshold)
            return (false, $"needs a person: visual score {Percent(score)} is not below the threshold {Percent(threshold)}");

        if (!clean)
            return (false, "needs a person: a step did not play or an edit was dropped in the re-shoot");

        if (!privacyClean)
            return (false, "needs a person: Privacy Shield found something (or could not scan)");

        return (true, $"visual score {Percent(score)} below the threshold {Percent(threshold)}, privacy clean");
    }

    /// <summary>
    /// The worst visual score among the video's steps in its visual.json, or why there is none: no visual compare
    /// (baseline without step frames), or a step whose look could not be compared (window size, no baseline frame, no
    /// frame).
    /// </summary>
    public static (double? Score, string? Unknown) VisualScore(string checkFolder, VideoResult video)
    {
        if (!video.Reports.TryGetValue(VisualCheck.Name, out var relative))
            return (null, "the look was not compared (the baseline has no step frames)");

        var file = Path.Combine(checkFolder, relative);

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));

            if (!doc.RootElement.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
                return (null, "the visual report has no steps");

            var worst = 0.0;

            foreach (var step in steps.EnumerateArray())
            {
                var status = step.TryGetProperty("status", out var s) ? s.GetString() : null;
                var id = step.TryGetProperty("stepId", out var i) ? i.GetString() : "?";

                if (status is not ("unchanged" or "changed"))
                    return (null, $"the look of step '{id}' could not be compared ({status})");

                if (step.TryGetProperty("score", out var value) && value.TryGetDouble(out var score))
                    worst = Math.Max(worst, score);
            }

            return (worst, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, $"the visual report cannot be read ({ex.Message})");
        }
    }

    /// <summary>
    /// A person approves the video's pending (or rejected, or auto-approved) version. A version whose privacy is not
    /// clean needs <paramref name="acceptPrivacy"/>.
    /// </summary>
    public static ApprovalFile Approve(ApprovalFile state, string id, string by, DateTime now, string? note = null, bool acceptPrivacy = false)
    {
        var entry = Entry(state, id);

        if (entry.State == ApprovalState.Published)
            throw new ApprovalException($"'{entry.Id}' is published already ({entry.Publish?.PullRequest ?? "see the docs repository"}). A newer version comes with the next glasstake check --reshoot.");

        if (!entry.PrivacyClean && !acceptPrivacy)
            throw new ApprovalException($"'{entry.Id}': {entry.Privacy} Look at the video (and the guide), redact what must not be seen, or approve with --accept-privacy.");

        return state.With(entry with { State = ApprovalState.Approved, Decision = new ApprovalDecision(By(by), now, Blank(note), acceptPrivacy && !entry.PrivacyClean) });
    }

    /// <summary>
    /// A person rejects the video's version: it is never published. The next check --reshoot makes a new one.
    /// </summary>
    public static ApprovalFile Reject(ApprovalFile state, string id, string by, DateTime now, string? note = null)
    {
        var entry = Entry(state, id);

        if (entry.State == ApprovalState.Published)
            throw new ApprovalException($"'{entry.Id}' is published already ({entry.Publish?.PullRequest ?? "see the docs repository"}): close or revert its pull request in the docs repository instead.");

        return state.With(entry with { State = ApprovalState.Rejected, Decision = new ApprovalDecision(By(by), now, Blank(note)) });
    }

    private static ApprovalEntry Entry(ApprovalFile state, string id) =>
        state[id] ?? throw new ApprovalException($"No version of '{id}' waits for approval. Run glasstake check --reshoot first (and pass the same --state).");

    private static string By(string by) => string.IsNullOrWhiteSpace(by) ? "unknown" : by.Trim();

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// Who runs the command, for decisions: GLASSTAKE_APPROVER, else the CI actor, else the user name.
    /// </summary>
    public static string CurrentUser(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return new[] { "GLASSTAKE_APPROVER", "GITHUB_ACTOR", "USERNAME", "USER" }.Select(environment).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f)) ?? Environment.UserName;
    }

    /// <summary>
    /// What publishing may do with a video's entry.
    /// </summary>
    public enum Gate
    {
        /// <summary>Approved (or published before): publish it.</summary>
        Publish,

        /// <summary>Pending: only a proposal (a draft pull request) when asked for, else wait.</summary>
        Pending,

        /// <summary>Rejected: never.</summary>
        Rejected,

        /// <summary>No entry: the check result decides (unchanged, broken, not re-shot).</summary>
        None
    }

    public static Gate GateOf(ApprovalEntry? entry) => entry?.State switch
    {
        ApprovalState.Approved or ApprovalState.Published => Gate.Publish,
        ApprovalState.Pending => Gate.Pending,
        ApprovalState.Rejected => Gate.Rejected,
        _ => Gate.None
    };

    /// <summary>
    /// The entry after publishing: approved → published with the pull request; a pending version that was proposed
    /// stays pending and remembers the proposal.
    /// </summary>
    public static ApprovalEntry Published(ApprovalEntry entry, string state, DateTime now, string? pullRequest, string? branch)
    {
        var proposal = entry.State == ApprovalState.Pending;
        return entry with { State = proposal ? ApprovalState.Pending : ApprovalState.Published, Publish = new ApprovalPublish(state, now, pullRequest ?? entry.Publish?.PullRequest, branch ?? entry.Publish?.Branch, proposal) };
    }

    /// <summary>
    /// One video's place in the release: needs a person or not, and whether it holds the release.
    /// </summary>
    /// <param name="Status">From check.json: unchanged, changed, broken (null when the check did not list it).</param>
    public sealed record ReleaseItem(string Id, string? Status, ApprovalEntry? Entry, bool BlockRelease)
    {
        /// <summary>
        /// A person still has to act: broken, changed without an approved version, or pending/rejected.
        /// </summary>
        public bool NeedsPerson => Status == "broken"
                                   || (Status == "changed" && GateOf(Entry) != Gate.Publish)
                                   || (Status == null && Entry?.State is ApprovalState.Pending or ApprovalState.Rejected);

        public bool Blocks => BlockRelease && NeedsPerson;

        public string Describe() => Status switch
        {
            "broken" => "broken: fix the shot list",
            "changed" when Entry == null => "changed, not re-shot",
            "unchanged" when Entry == null => "unchanged",
            _ => Entry?.Describe() ?? Status ?? "not checked"
        };
    }

    /// <summary>
    /// Every registry video with its check status (from check.json in <paramref name="checkFolder"/>, if any) and its
    /// approval entry. An entry from an older check run still counts.
    /// </summary>
    public static IReadOnlyList<ReleaseItem> Release(VideoRegistry registry, ApprovalFile state, string? checkFolder)
    {
        var statuses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (checkFolder != null && File.Exists(Path.Combine(checkFolder, CheckResult.JsonFile)))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(checkFolder, CheckResult.JsonFile)));

            if (doc.RootElement.TryGetProperty("videos", out var videos) && videos.ValueKind == JsonValueKind.Array)
                foreach (var video in videos.EnumerateArray())
                    if (video.TryGetProperty("id", out var id) && video.TryGetProperty("status", out var status))
                        statuses[id.GetString() ?? ""] = status.GetString() ?? "";
        }

        return registry.Videos.Select(s => new ReleaseItem(s.Id, statuses.GetValueOrDefault(s.Id), state[s.Id], s.BlockRelease)).ToList();
    }

    /// <summary>
    /// 0 nothing waits for a person, 2 something does, 3 a video with <c>blockRelease</c> does (the release should wait).
    /// </summary>
    public static int ExitCode(IReadOnlyList<ReleaseItem> items) => items.Any(a => a.Blocks) ? BlocksRelease : items.Any(a => a.NeedsPerson) ? 2 : 0;

    public const int BlocksRelease = 3;

    /// <summary>
    /// The approval table for the job summary and the terminal.
    /// </summary>
    public static string ToMarkdown(IReadOnlyList<ReleaseItem> items)
    {
        var md = new StringBuilder("### Glasstake approvals\n\n");
        var waiting = items.Count(c => c.NeedsPerson);

        md.Append(waiting == 0 ? "Nothing waits for a person." : $"{waiting} {(waiting == 1 ? "video needs" : "videos need")} a person.");

        if (items.Any(a => a.Blocks))
            md.Append(" **A video with blockRelease is not approved: the release waits.**");

        md.Append("\n\n| Video | State | Visual score | Privacy | Review |\n|---|---|---|---|---|\n");

        foreach (var item in items)
        {
            var entry = item.Entry;
            var score = entry?.VisualScore is { } s ? $"{Percent(s)} (threshold {Percent(entry.VisualThreshold ?? VisualCheck.DefaultThreshold)})" : "–";
            var privacy = entry == null ? "–" : (entry.PrivacyClean ? "✅ " : "⚠ ") + entry.Privacy;
            var review = entry == null ? "–" : string.Join("<br>", new[]
            {
                entry.Publish?.PullRequest is { } pr ? $"[pull request]({pr})" : null,
                entry.Review.Run is { } run ? $"[CI run and artifacts]({run})" : null,
                entry.Review.Studio is { } studio && entry.Review.Run == null ? $"`{CheckResult.Cell(studio)}`" : null
            }.Where(w => w != null));

            md.Append("| `").Append(CheckResult.Cell(item.Id)).Append("` | ").Append(CheckResult.Cell(item.Describe())).Append(item.Blocks ? " **(blocks release)**" : "")
                .Append(" | ").Append(score).Append(" | ").Append(CheckResult.Cell(privacy)).Append(" | ").Append(review.Length == 0 ? "–" : review).Append(" |\n");
        }

        var pending = items.Where(w => w.Entry?.State == ApprovalState.Pending).Select(s => s.Id).ToList();

        if (pending.Count > 0)
            md.Append("\nReview each version (Studio's review window, or the MP4 and guide in the artifacts / the draft pull request), then `glasstake approve <video>` or `glasstake reject <video> --note \"why\"`. ")
                .Append("Waiting: ").Append(string.Join(", ", pending.Select(s => $"`{CheckResult.Cell(s)}`"))).Append('\n');

        return md.ToString();
    }

    internal static string Percent(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + " %";

    /// <summary>
    /// The GitHub Actions run, if any.
    /// </summary>
    internal static string? RunUrl(Func<string, string?> environment)
    {
        var server = environment("GITHUB_SERVER_URL");
        var repository = environment("GITHUB_REPOSITORY");
        var run = environment("GITHUB_RUN_ID");

        return string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(repository) || string.IsNullOrWhiteSpace(run)
            ? null
            : $"{server.TrimEnd('/')}/{repository}/actions/runs/{run}";
    }
}
