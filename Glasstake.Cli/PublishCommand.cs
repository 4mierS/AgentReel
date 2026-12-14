using System.IO;
using System.Text;
using System.Text.Json;
using Glasstake.Direct.Registry;
using Glasstake.Publish;

namespace Glasstake.Cli;

/// <summary>
/// glasstake publish [&lt;registry&gt;]: puts the re-shot versions of <c>glasstake check --reshoot</c> (video, GIF,
/// guide) into the docs repository on a branch per video and opens a pull request; merging it is the approval.
/// Settings: the registry's <c>publish</c> entry (docs/publish.md). Tokens only from the environment.
/// </summary>
internal static class PublishCommand
{
    public const string Usage = """
        glasstake publish [<registry>] [options]

        Publishes the approved re-shot videos into the docs repository: copies the MP4, GIF and guide to the places the
        registry's "publish" entry names, commits them on glasstake/<id>, pushes and opens a pull request. Only versions
        approved in the approval state (glasstake approve, or a video's auto-below-threshold rule) are published; pending
        ones wait, rejected ones never go out (docs/approval.md). Nothing happens for a video whose files the docs
        repository already has. Running it again updates the same branch and pull request. The token comes from GLASSTAKE_GITHUB_TOKEN, GITHUB_TOKEN or GH_TOKEN
        (or the variable named by publish.tokenVariable); without one the branch is pushed and no pull request opened.

        Options:
          --check <folder>     The output folder of "glasstake check --reshoot" (check.json). Default: the newest run in
                               <registry folder>/glasstake-runs. Approved versions always come from their own run.
          --state <file>       The approval state (default: glasstake.state.json next to the registry).
          --pending <mode>     What happens to versions that wait for approval: skip (default) or draft (propose each
                               as a draft pull request; reviewing and merging it in the docs repository approves it).
          --video <id>         Only this video (repeat for more). Default: every video with a "publish" entry.
          --file <mp4>         Publish this video file instead of the check's (one --video only).
          --gif <file>         Publish this GIF (one --video only).
          --guide <folder>     Publish this guide folder (guide.md and images/; one --video only).
          --accept-privacy     Publish although Privacy Shield found something or did not scan (files by hand are never
                               scanned). Look at the video first.
          --allow-failed       Publish a guide that was forced from a take whose steps failed (glasstake guide
                               --allow-failed; it shows a warning). Without it such a guide is refused (exit 2).
          --dry-run            Show what would change; commit, push and open nothing.

        Exit codes: 0 published or nothing to publish, 1 error, 2 a video needs a person (waits for approval, privacy,
        broken, failed, a guide of a failed take).
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            return await PublishAsync(args);
        }
        catch (Exception ex) when (ex is PublishException or ArgumentException or RegistryException or FileNotFoundException or IOException or JsonException or ApprovalException)
        {
            Console.Error.WriteLine("glasstake publish: " + ex.Message);
            return Program.Error;
        }
    }

    private static async Task<int> PublishAsync(string[] args)
    {
        if (args.Any(a => a is "-h" or "--help"))
        {
            Console.WriteLine(Usage);
            return Program.Ok;
        }

        var registryPath = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0] : null;
        var options = PublishOptions.Parse(args.Skip(registryPath == null ? 0 : 1).ToArray());
        var registry = VideoRegistry.Load(registryPath ?? Directory.GetCurrentDirectory());
        var videos = Videos(registry, options.Videos);
        var sources = new PublishSources(options.File, options.Gif, options.Guide);

        if (sources.Any && videos.Count != 1)
            throw new ArgumentException("--file, --gif and --guide need exactly one --video.");

        var statePath = ApprovalCommand.StatePath(registry, options.State);
        var state = ApprovalFile.Load(statePath);

        //Approved versions are published from the check run they came from; the rest are looked up in --check or the
        //newest run (for the check's own reasons: unchanged, broken, not re-shot).
        var check = options.Check != null
            ? Path.GetFullPath(options.Check)
            : sources.Any ? null : PublishPlanner.LatestCheck(Path.Combine(registry.Folder, Program.CheckRunsFolder));

        if (check == null && !sources.Any && videos.All(a => state[a.Id] == null))
            throw new ArgumentException("There is no check run to publish from. Run glasstake check --reshoot, or pass --check <folder>.");

        if (check != null)
            Console.WriteLine($"Publishing from {check}{(options.DryRun ? " (dry run)" : "")}…");

        var outcomes = new List<PublishOutcome>();

        foreach (var video in videos)
        {
            //Files given by hand: the person running the command chose them (C1's path; privacy needs --accept-privacy).
            if (sources.Any)
            {
                outcomes.AddRange(await Publisher.PublishAsync([video], registry.Folder, check, sources, options.AcceptPrivacy, options.DryRun, allowFailed: options.AllowFailed));
                continue;
            }

            var entry = state[video.Id];
            var plan = Plan(video, entry, check, options);

            if (plan.Skip != null)
            {
                outcomes.Add(new PublishOutcome(video.Id, null, plan.Skip, [], NeedsPerson: plan.NeedsPerson));
                continue;
            }

            var outcome = (await Publisher.PublishAsync([plan.Video], registry.Folder, plan.Check, null, plan.AcceptPrivacy, options.DryRun, allowFailed: options.AllowFailed)).Single();
            outcomes.Add(entry?.State == ApprovalState.Pending && outcome.Result != null ? outcome with { NeedsPerson = true } : outcome);

            if (entry != null && outcome.Result is { State: not (PublishState.DryRun or PublishState.Skipped) } result)
                state = state.With(Approvals.Published(entry, result.State.ToString().ToLowerInvariant(), DateTime.Now, result.PullRequest, result.Branch));
        }

        foreach (var outcome in outcomes)
        {
            Console.WriteLine(outcome.Describe());

            foreach (var warning in outcome.Warnings)
                Console.WriteLine("  warning: " + warning);
        }

        if (!options.DryRun)
        {
            if (check != null && Directory.Exists(check))
                File.WriteAllText(Path.Combine(check, "publish.json"), JsonSerializer.Serialize(outcomes, CheckResult.Json));

            if (state.Videos.Count > 0)
                state.Save(statePath);
        }

        Summary(outcomes, options.DryRun);
        return Publisher.ExitCode(outcomes);
    }

    /// <summary>
    /// What publish does with one video, by its approval: an approved version is published from its own check run; a
    /// pending one waits (or, with --pending draft, is proposed as a draft pull request: the docs repository's review
    /// is then the approval); a rejected one never goes out. Without an entry the check result decides, as before.
    /// </summary>
    internal static (PublishVideo Video, string? Check, bool AcceptPrivacy, string? Skip, bool NeedsPerson) Plan(PublishVideo video, ApprovalEntry? entry, string? check, PublishOptions options)
    {
        switch (Approvals.GateOf(entry))
        {
            case Approvals.Gate.Publish:
                if (options.Check != null && !SameFolder(options.Check, entry!.Check))
                    return (video, null, false, $"the approved version comes from another check run ({entry.Check}); publish without --check, or approve the newer version.", true);

                return (video, entry!.Check, options.AcceptPrivacy || entry.Decision?.AcceptPrivacy == true, null, false);

            case Approvals.Gate.Rejected:
                return (video, null, false, $"{entry!.Describe()}. The next glasstake check --reshoot makes a new version.", false);

            case Approvals.Gate.Pending when options.Pending == PendingMode.Draft:
                //A proposal only: a draft pull request a person reviews in the docs repository. Privacy is never accepted here.
                return (Draft(video), entry!.Check, false, null, false);

            case Approvals.Gate.Pending:
                return (video, null, false, $"waits for approval: review it ({entry!.Review.Studio ?? entry.Export ?? entry.Check}), then glasstake approve {entry.Id}.", true);

            default:
                //No entry: a version the check made (pending-approval) still needs a decision; anything else the planner explains.
                if (check != null && PublishPlanner.ReadCheck(check).FirstOrDefault(f => f.Id.Equals(video.Id, StringComparison.OrdinalIgnoreCase)) is { ReshootState: "pending-approval" })
                    return (video, null, false, "waits for approval, but has no entry in the approval state: run glasstake check --reshoot with the same --state, then glasstake approve.", true);

                return (video, check, options.AcceptPrivacy, null, false);
        }
    }

    /// <summary>
    /// The video with its publish settings asking for a draft pull request.
    /// </summary>
    internal static PublishVideo Draft(PublishVideo video)
    {
        var settings = new Dictionary<string, JsonElement>(video.Settings ?? new Dictionary<string, JsonElement>(), StringComparer.Ordinal)
        {
            ["draft"] = JsonSerializer.SerializeToElement(true)
        };

        return video with { Settings = settings };
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// The registry's videos that have a publish entry (or the asked ones, which must have one).
    /// </summary>
    internal static IReadOnlyList<PublishVideo> Videos(VideoRegistry registry, IReadOnlyList<string> ids)
    {
        foreach (var id in ids.Where(w => !registry.Videos.Any(a => a.Id.Equals(w, StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException($"The registry has no video '{id}'.");

        var chosen = ids.Count == 0 ? registry.Videos.Where(w => w.Publish != null).ToList()
            : registry.Videos.Where(w => ids.Contains(w.Id, StringComparer.OrdinalIgnoreCase)).ToList();

        if (chosen.FirstOrDefault(f => f.Publish == null) is { } missing)
            throw new ArgumentException($"'{missing.Id}' has no \"publish\" entry in the registry (see docs/publish.md).");

        return chosen.Count > 0 ? chosen.Select(ToPublish).ToList() : throw new ArgumentException("No video in the registry has a \"publish\" entry (see docs/publish.md).");
    }

    internal static PublishVideo ToPublish(RegisteredVideo video) =>
        new(video.Id, video.DisplayName, video.AppVersion, video.Publish!.Target, video.Publish.Path, video.Publish.Settings);

    /// <summary>
    /// A table in the GitHub Actions job summary, when running there.
    /// </summary>
    private static void Summary(IReadOnlyList<PublishOutcome> outcomes, bool dryRun)
    {
        var path = Program.WriteJobSummary ? Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") : null;

        if (string.IsNullOrEmpty(path))
            return;

        var text = new StringBuilder($"### Glasstake publish{(dryRun ? " (dry run)" : "")}\n\n| Video | Result |\n|---|---|\n");

        foreach (var outcome in outcomes)
            text.Append($"| {outcome.VideoId} | {outcome.Describe()[(outcome.VideoId.Length + 2)..].Replace("|", "\\|")} |\n");

        File.AppendAllText(path, text + "\n");
    }
}

/// <summary>
/// What publish does with a version that still waits for approval.
/// </summary>
internal enum PendingMode
{
    /// <summary>Nothing: it waits for glasstake approve (default).</summary>
    Skip,

    /// <summary>Propose it as a draft pull request; merging it in the docs repository is the approval (CI).</summary>
    Draft
}

internal sealed record PublishOptions(string? Check, string? File, string? Gif, string? Guide, bool AcceptPrivacy, bool DryRun)
{
    public IReadOnlyList<string> Videos { get; init; } = [];

    public string? State { get; init; }

    public PendingMode Pending { get; init; }

    /// <summary>
    /// Publish guides forced from a failed take.
    /// </summary>
    public bool AllowFailed { get; init; }

    public static PublishOptions Parse(string[] args)
    {
        var options = new PublishOptions(null, null, null, null, false, false);

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--accept-privacy" or "--dry-run" or "--allow-failed")
            {
                options = args[i] switch
                {
                    "--dry-run" => options with { DryRun = true },
                    "--allow-failed" => options with { AllowFailed = true },
                    _ => options with { AcceptPrivacy = true }
                };
                continue;
            }

            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{args[i]} needs a value.");

            options = args[i] switch
            {
                "--check" => options with { Check = value },
                "--video" => options with { Videos = [.. options.Videos, value] },
                "--file" => options with { File = value },
                "--gif" => options with { Gif = value },
                "--guide" => options with { Guide = value },
                "--state" => options with { State = value },
                "--pending" => options with
                {
                    Pending = value.ToLowerInvariant() switch
                    {
                        "skip" => PendingMode.Skip,
                        "draft" => PendingMode.Draft,
                        _ => throw new ArgumentException("--pending must be skip or draft.")
                    }
                },
                _ => throw new ArgumentException($"Unknown option '{args[i]}' for publish.")
            };

            i++;
        }

        return options;
    }
}
