using System.Text.Json;

namespace Glasstake.Publish;

/// <summary>
/// A registered video as publishing sees it (the registry's entry, without depending on the registry's code).
/// </summary>
/// <param name="Target">The registry's <c>publish.target</c>.</param>
/// <param name="Path">The registry's <c>publish.path</c>.</param>
/// <param name="Settings">The other keys of the registry's <c>publish</c> entry.</param>
public sealed record PublishVideo(string Id, string Title, string? AppVersion, string Target, string? Path, IReadOnlyDictionary<string, JsonElement>? Settings);

/// <summary>
/// Files given by hand instead of (or on top of) the check result. Null = take it from the check folder.
/// </summary>
/// <param name="Guide">A folder with guide.md and images/ (as export_guide writes it).</param>
public sealed record PublishSources(string? Video = null, string? Gif = null, string? Guide = null)
{
    public bool Any => Video != null || Gif != null || Guide != null;
}

/// <summary>
/// What to publish for one video, or why not.
/// </summary>
/// <param name="Request">Null when the video is skipped.</param>
/// <param name="Skipped">Why nothing is published (not approved for publishing, privacy, no files).</param>
/// <param name="Warnings">Files that exist but have no place in the docs repository (set gif or guide in the registry).</param>
/// <param name="NeedsPerson">Skipped for a reason a person has to act on (broken, failed re-shoot, privacy, no files),
/// not just because the video did not change.</param>
public sealed record PublishPlan(string VideoId, PublishRequest? Request, string? Skipped, IReadOnlyList<string> Warnings, bool NeedsPerson = false);

/// <summary>
/// Turns a registry entry and the result of <c>glasstake check --reshoot</c> (check.json) into a publish request.
/// Only re-shot versions are published, never a video that is unchanged, broken or failed to re-shoot; a version with
/// open privacy findings (or never scanned) needs <c>acceptPrivacy</c>. The pull request is the approval.
/// </summary>
public static class PublishPlanner
{
    public const string CheckFile = "check.json";
    public const string GuideFile = "guide.md";
    public const string GuideImages = "images";

    /// <summary>
    /// The comment line that marks a guide.md written from a take whose steps failed (forced with --allow-failed), as
    /// Glasstake.Editing's <c>Guide.FailedTakeMarker</c> writes it; the failed step ids follow it.
    /// </summary>
    public const string FailedTakeMarker = "<!-- Glasstake: failed take; steps that did not play: ";

    /// <summary>
    /// The start of the reason a video is skipped for, when its guide was made from a failed take.
    /// </summary>
    public const string FailedTakeSkip = "the guide was made from a take whose steps failed";

    /// <summary>
    /// One video's entry in check.json (only what publishing needs).
    /// </summary>
    /// <param name="Guide">reshoot.guide.path: the guide.md the check wrote, relative to the check folder.</param>
    /// <param name="GuideError">reshoot.guide.error: the guide could not be written.</param>
    /// <param name="AppVersion">appVersion: the version of the build that was checked (and re-shot).</param>
    /// <param name="PublishedVersion">publishedVersion: the registry's appVersion, the version of the published take.</param>
    public sealed record CheckEntry(string Id, string Status, IReadOnlyList<string> Reasons, string? ReshootState, string? Export, string? Summary, bool PrivacyClean, string? Privacy,
        string? Guide = null, string? GuideError = null, string? AppVersion = null, string? PublishedVersion = null);

    /// <summary>
    /// The adapter for a video's <c>publish.target</c>.
    /// </summary>
    /// <exception cref="PublishException">Unknown target or invalid settings.</exception>
    public static IPublishTarget Target(PublishVideo video, string registryFolder, IPullRequestApi? api = null, Func<string, string?>? environment = null) =>
        video.Target switch
        {
            DocsRepoSettings.TargetName => new DocsRepoTarget(Settings(video), registryFolder, api, environment),
            _ => throw new PublishException($"\"{video.Id}\": publish.target \"{video.Target}\" is not supported; use \"{DocsRepoSettings.TargetName}\".")
        };

    public static DocsRepoSettings Settings(PublishVideo video) => DocsRepoSettings.Parse(video.Path, video.Settings, $"videos \"{video.Id}\".publish");

    /// <summary>
    /// The newest folder under <paramref name="runs"/> (glasstake-runs) that has a check.json, or null.
    /// </summary>
    public static string? LatestCheck(string runs) =>
        Directory.Exists(runs)
            ? Directory.EnumerateDirectories(runs).Where(w => File.Exists(Path.Combine(w, CheckFile))).OrderByDescending(o => File.GetLastWriteTimeUtc(Path.Combine(o, CheckFile))).ThenByDescending(o => o, StringComparer.Ordinal).FirstOrDefault()
            : null;

    /// <summary>
    /// Reads every video of a check.json.
    /// </summary>
    public static IReadOnlyList<CheckEntry> ReadCheck(string checkFolder)
    {
        var file = Path.Combine(checkFolder, CheckFile);

        if (!File.Exists(file))
            throw new PublishException($"There is no {CheckFile} in '{checkFolder}'. Run glasstake check --reshoot first, or pass the files.");

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var entries = new List<CheckEntry>();

            if (!doc.RootElement.TryGetProperty("videos", out var videos) || videos.ValueKind != JsonValueKind.Array)
                return entries;

            foreach (var video in videos.EnumerateArray())
            {
                var reasons = new List<string>();

                //"changes" (Q1): equal findings on several steps as one line. Older check.json files only have "reasons".
                if (video.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array)
                {
                    foreach (var change in changes.EnumerateArray())
                    {
                        if (Text(change, "effect") == "unchanged")
                            continue;

                        var steps = change.TryGetProperty("steps", out var ids) && ids.ValueKind == JsonValueKind.Array
                            ? ids.EnumerateArray().Select(e => e.GetString()).OfType<string>().ToList()
                            : [];

                        reasons.Add($"{Text(change, "kind") ?? "changed"}{Steps(steps)}: {Text(change, "note")}");
                    }
                }
                else if (video.TryGetProperty("reasons", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var reason in list.EnumerateArray())
                    {
                        var effect = Text(reason, "effect");

                        if (effect == "unchanged")
                            continue;

                        var step = Text(reason, "stepId");
                        reasons.Add($"{Text(reason, "kind") ?? "changed"}{(step != null ? $" (step {step})" : "")}: {Text(reason, "note")}");
                    }
                }

                string? state = null, export = null, summary = null, privacy = null, guide = null, guideError = null;
                var clean = false;

                if (video.TryGetProperty("reshoot", out var reshoot) && reshoot.ValueKind == JsonValueKind.Object)
                {
                    state = Text(reshoot, "state");
                    export = Text(reshoot, "export");
                    summary = Text(reshoot, "summary");
                    (clean, privacy) = Privacy(reshoot);

                    //The guide's own Privacy Shield result (B3): a warning means private data may still be visible.
                    if (reshoot.TryGetProperty("guide", out var written) && written.ValueKind == JsonValueKind.Object)
                    {
                        guide = Text(written, "path");
                        guideError = Text(written, "error");

                        if (Text(written, "privacyWarning") is { } warning)
                        {
                            clean = false;
                            privacy = $"{privacy} Guide: {warning}";
                        }
                    }
                }

                entries.Add(new CheckEntry(Text(video, "id") ?? "", Text(video, "status") ?? "", reasons, state, export, summary, clean, privacy, guide, guideError,
                    Text(video, "appVersion"), Text(video, "publishedVersion")));
            }

            return entries;
        }
        catch (JsonException ex)
        {
            throw new PublishException($"'{file}' is not valid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// The plan for one video. <paramref name="check"/> is its check.json entry (null when there is none) and
    /// <paramref name="checkFolder"/> the folder relative export paths are taken from.
    /// </summary>
    /// <param name="allowFailed">Publish a guide that was forced from a failed take (it shows a warning).</param>
    public static PublishPlan Plan(PublishVideo video, CheckEntry? check, string? checkFolder, PublishSources? sources = null, bool acceptPrivacy = false, bool dryRun = false, Func<string, string?>? environment = null, bool allowFailed = false)
    {
        sources ??= new PublishSources();
        var settings = Settings(video);
        var warnings = new List<string>();

        PublishPlan Skip(string why, bool needsPerson = true) => new(video.Id, null, why, warnings, needsPerson);

        //Files from the check are only published when the check re-shot the video and the re-shoot worked.
        if (!sources.Any)
        {
            if (check == null)
                return Skip(checkFolder == null
                    ? "no check result and no files given: run glasstake check --reshoot, or pass the files."
                    : $"not in the check result in '{checkFolder}'.", false);

            if (check.Status == "unchanged")
                return Skip("unchanged in the check: the published video still matches the app.", false);

            if (check.Status == "broken")
                return Skip("broken in the check: fix the shot list, re-shoot, then publish.");

            if (check.ReshootState == null)
                return Skip("changed, but not re-shot: run glasstake check --reshoot.");

            if (check.ReshootState != "pending-approval")
                return Skip($"the re-shoot {check.ReshootState}: {check.Summary}");
        }

        var privacyClean = !sources.Any && check is { PrivacyClean: true };
        var privacy = sources.Any ? null : check?.Privacy;

        if (!privacyClean && !acceptPrivacy)
            return Skip((privacy ?? "Not scanned by Glasstake.") + " Redact it, or accept the privacy result (--accept-privacy / acceptPrivacy) after looking at it.");

        var folder = checkFolder != null && check != null ? Path.Combine(checkFolder, check.Id) : null;

        var mp4 = Full(sources.Video)
                  ?? (sources.Any ? null : Existing(check?.Export is { } export && checkFolder != null ? Path.Combine(checkFolder, export) : null)
                                          ?? Existing(folder == null ? null : Path.Combine(folder, video.Id + ".mp4")));
        var gif = Full(sources.Gif) ?? (sources.Any ? null : Existing(folder == null ? null : Path.Combine(folder, video.Id + ".gif")));
        var guide = Full(sources.Guide) ?? (sources.Any ? null : CheckGuide(check, checkFolder) ?? GuideFolder(folder));

        if (!sources.Any && check?.GuideError != null)
            warnings.Add($"The guide was not written by the check ({check.GuideError}); only the video is published.");

        if (guide != null && !File.Exists(Path.Combine(guide, GuideFile)))
            return Skip($"'{guide}' has no {GuideFile}.");

        //A guide of a broken take (written only when forced) shows something else than the shot list says.
        if (guide != null && FailedSteps(File.ReadAllText(Path.Combine(guide, GuideFile))) is { } failed)
        {
            var steps = $"step{(failed.Count == 1 ? "" : "s")} {string.Join(", ", failed.Select(s => $"\"{s}\""))}";

            if (!allowFailed)
                return Skip($"{FailedTakeSkip} ({steps} did not play; '{Path.Combine(guide, GuideFile)}'). Fix the shot list and film it again, or publish it anyway with --allow-failed / allowFailed.");

            warnings.Add($"The guide was made from a take whose {steps} did not play; it is published with its warning (allowed).");
        }

        var files = new List<PublishFile>();
        var owned = new List<string>();

        Place(mp4, settings.Path, "the MP4", "path");
        Place(gif, settings.Gif, "the GIF", "gif");

        if (guide != null)
        {
            if (settings.Guide == null)
                warnings.Add($"The guide in '{guide}' is not published: set publish.guide (a folder in the docs repository).");
            else
            {
                files.Add(new PublishFile(Path.Combine(guide, GuideFile), settings.Guide + "/" + GuideFile));
                var images = Path.Combine(guide, GuideImages);

                if (Directory.Exists(images))
                    files.AddRange(Directory.EnumerateFiles(images).Order(StringComparer.Ordinal).Select(s => new PublishFile(s, $"{settings.Guide}/{GuideImages}/{Path.GetFileName(s)}")));

                owned.Add(settings.Guide + "/" + GuideImages);
            }
        }

        if (files.Count == 0)
            return Skip("there is no file to publish (no MP4, GIF or guide that the registry has a place for).");

        var changes = sources.Any ? new List<string>() : [.. check?.Reasons ?? []];

        if (!sources.Any && !string.IsNullOrWhiteSpace(check?.Summary))
            changes.AddRange(check.Summary.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => "Re-shoot: " + s));

        environment ??= Environment.GetEnvironmentVariable;
        //The take shows the checked build: its version when the check knew it, else the registry's (by hand: the registry's).
        var appVersion = (sources.Any ? null : check?.AppVersion) ?? video.AppVersion;
        var previous = !sources.Any && check?.AppVersion != null ? check.PublishedVersion ?? video.AppVersion : null;
        var notes = new PublishNotes(changes, privacy, privacyClean, appVersion, RunUrl(environment), Build(environment), previous == appVersion ? null : previous);
        return new PublishPlan(video.Id, new PublishRequest(video.Id, video.Title, files, owned, notes, dryRun), null, warnings);

        void Place(string? source, string? destination, string what, string key)
        {
            if (source == null)
                return;

            if (destination == null)
                warnings.Add($"{what} '{source}' is not published: set publish.{key}.");
            else
                files.Add(new PublishFile(source, destination));
        }
    }

    /// <summary>
    /// The failed step ids of a guide.md made from a failed take (its <see cref="FailedTakeMarker"/> line), or null.
    /// </summary>
    public static IReadOnlyList<string>? FailedSteps(string markdown)
    {
        foreach (var line in markdown.Split('\n'))
        {
            if (!line.StartsWith(FailedTakeMarker, StringComparison.Ordinal))
                continue;

            var ids = line[FailedTakeMarker.Length..];
            var end = ids.IndexOf(" -->", StringComparison.Ordinal);
            return (end < 0 ? ids : ids[..end]).Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return null;
    }

    /// <summary>
    /// The folder of reshoot.guide.path in check.json, when that guide.md exists.
    /// </summary>
    private static string? CheckGuide(CheckEntry? check, string? checkFolder)
    {
        if (check?.Guide == null || checkFolder == null)
            return null;

        var file = Path.GetFullPath(Path.Combine(checkFolder, check.Guide));
        return File.Exists(file) ? Path.GetDirectoryName(file) : null;
    }

    /// <summary>
    /// The guide next to the re-shot video: &lt;id&gt;/guide/guide.md, else &lt;id&gt;/guide.md.
    /// </summary>
    private static string? GuideFolder(string? folder)
    {
        if (folder == null)
            return null;

        var nested = Path.Combine(folder, "guide");

        return File.Exists(Path.Combine(nested, GuideFile)) ? nested
            : File.Exists(Path.Combine(folder, GuideFile)) ? folder
            : null;
    }

    private static string? Full(string? path) => string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);

    private static string? Existing(string? path) => path != null && File.Exists(path) ? Path.GetFullPath(path) : null;

    /// <summary>
    /// The GitHub Actions run this publish happens in, if any.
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

    /// <summary>
    /// The build the take was made from: GLASSTAKE_BUILD, else the commit GitHub Actions runs on (GITHUB_SHA).
    /// </summary>
    internal static string? Build(Func<string, string?> environment)
    {
        var build = new[] { "GLASSTAKE_BUILD", "GITHUB_SHA" }.Select(environment).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
        return build?.Split('\n')[0].Trim();
    }

    /// <summary>
    /// " (step a)", " (steps a, b and c)", or nothing.
    /// </summary>
    internal static string Steps(IReadOnlyList<string> steps) => steps.Count switch
    {
        0 => "",
        1 => $" (step {steps[0]})",
        _ => $" (steps {string.Join(", ", steps.Take(steps.Count - 1))} and {steps[^1]})"
    };

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// The privacy part of a re-shoot entry, in the words check.md uses.
    /// </summary>
    private static (bool Clean, string Text) Privacy(JsonElement reshoot)
    {
        if (!reshoot.TryGetProperty("privacy", out var privacy) || privacy.ValueKind != JsonValueKind.Object)
            return (false, "Not scanned for private data: check the video before approving.");

        var scanned = privacy.TryGetProperty("scanned", out var s) && s.ValueKind == JsonValueKind.True;
        var findings = privacy.TryGetProperty("findings", out var f) && f.TryGetInt32(out var fv) ? fv : 0;
        var open = privacy.TryGetProperty("open", out var o) && o.TryGetInt32(out var ov) ? ov : 0;
        var items = privacy.TryGetProperty("items", out var i) && i.ValueKind == JsonValueKind.Array
            ? i.EnumerateArray().Select(e => e.GetString() ?? "").ToList()
            : [];

        if (!scanned)
            return (false, $"Not scanned for private data ({Text(privacy, "error") ?? "unknown error"}): check the video before approving.");

        if (open == 0)
            return (true, findings == 0 ? "No private data found." : $"No private data found ({findings} low finding(s) only).");

        return (false, $"{open} private finding(s): {string.Join("; ", items.Take(3))}{(items.Count > 3 ? "; …" : "")}.");
    }
}
