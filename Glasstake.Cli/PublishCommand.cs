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

        Publishes the re-shot videos of a check run into the docs repository: copies the MP4, GIF and guide to the
        places the registry's "publish" entry names, commits them on glasstake/<id>, pushes and opens a pull request
        (the approval step). Nothing happens for a video whose files the docs repository already has. Running it again
        updates the same branch and pull request. The token comes from GLASSTAKE_GITHUB_TOKEN, GITHUB_TOKEN or GH_TOKEN
        (or the variable named by publish.tokenVariable); without one the branch is pushed and no pull request opened.

        Options:
          --check <folder>     The output folder of "glasstake check --reshoot" (check.json). Default: the newest run in
                               <registry folder>/glasstake-runs.
          --video <id>         Only this video (repeat for more). Default: every video with a "publish" entry.
          --file <mp4>         Publish this video file instead of the check's (one --video only).
          --gif <file>         Publish this GIF (one --video only).
          --guide <folder>     Publish this guide folder (guide.md and images/; one --video only).
          --accept-privacy     Publish although Privacy Shield found something or did not scan (files by hand are never
                               scanned). Look at the video first.
          --dry-run            Show what would change; commit, push and open nothing.

        Exit codes: 0 published or nothing to publish, 1 error, 2 a video needs a person (privacy, broken, failed).
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            return await PublishAsync(args);
        }
        catch (Exception ex) when (ex is PublishException or ArgumentException or RegistryException or FileNotFoundException or IOException or JsonException)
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

        var check = options.Check != null
            ? Path.GetFullPath(options.Check)
            : sources.Any ? null : PublishPlanner.LatestCheck(Path.Combine(registry.Folder, "glasstake-runs"))
                                   ?? throw new ArgumentException("There is no check run to publish from. Run glasstake check --reshoot, or pass --check <folder>.");

        if (check != null)
            Console.WriteLine($"Publishing from {check}{(options.DryRun ? " (dry run)" : "")}…");

        var outcomes = await Publisher.PublishAsync(videos, registry.Folder, check, sources, options.AcceptPrivacy, options.DryRun);

        foreach (var outcome in outcomes)
        {
            Console.WriteLine(outcome.Describe());

            foreach (var warning in outcome.Warnings)
                Console.WriteLine("  warning: " + warning);
        }

        if (check != null && !options.DryRun)
            File.WriteAllText(Path.Combine(check, "publish.json"), JsonSerializer.Serialize(outcomes, CheckResult.Json));

        Summary(outcomes, options.DryRun);
        return Publisher.ExitCode(outcomes);
    }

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

internal sealed record PublishOptions(string? Check, string? File, string? Gif, string? Guide, bool AcceptPrivacy, bool DryRun)
{
    public IReadOnlyList<string> Videos { get; init; } = [];

    public static PublishOptions Parse(string[] args)
    {
        var options = new PublishOptions(null, null, null, null, false, false);

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--accept-privacy" or "--dry-run")
            {
                options = args[i] == "--dry-run" ? options with { DryRun = true } : options with { AcceptPrivacy = true };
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
                _ => throw new ArgumentException($"Unknown option '{args[i]}' for publish.")
            };

            i++;
        }

        return options;
    }
}
