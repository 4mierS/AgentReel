using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Direct.Registry;
using Glasstake.Direct.Visual;
using Glasstake.Editing;
using Glasstake.Editing.Guides;
using Glasstake.Editing.Privacy;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Style;
using Glasstake.Export;

namespace Glasstake.Cli;

/// <summary>
/// glasstake &lt;command&gt; &lt;shot list folder&gt; [options]: shot lists in CI. The folder holds shotlist.json (and
/// edits.json, baseline/ once taken), as saved by the MCP server or checked into the app's repository.
/// glasstake check [&lt;registry&gt;]: the same drift check (structure and look) for every video listed in glasstake.json.
/// glasstake guide &lt;shot list folder&gt;: the text guide of the newest take.
/// Exit codes: 0 fine, 1 error, 2 needs a person (drift that changes the video, missing steps, dropped edits).
/// </summary>
public static class Program
{
    public const int Ok = 0;
    public const int Error = 1;
    public const int NeedsReview = 2;

    private const string Usage = """
        glasstake <command> <shot list folder> [options]
        glasstake check [<registry>] [options]
        glasstake approve|reject <video>... [options]   (decide on a re-shot version; see approve --help)
        glasstake status [<registry>] [options]          (check results and approvals; see status --help)
        glasstake connect [--server <exe>]               (register the MCP server with Claude Code and Claude Desktop)
        glasstake publish [<registry>] [options]   (approved videos into the docs repository; see publish --help)

        Commands:
          baseline   Play the shot list and store where each element is (and a picture of it) as the baseline, plus a
                     frame of the window per step (baseline/steps/) for the visual compare.
          drift      Play it against the current build and compare every step with the baseline (drift.json/html/png):
                     the elements and, when the baseline has step frames, the look (visual.json, visual/).
          film       Play and record it (a take with shots.json). Stops at the first failed step (nothing more is
                     clicked); the take is kept, marked failed, and not exported (exit code 2).
          reshoot    Film it again and place the anchored edits (edits.json) on the new take; saves a version for review
                     and writes the text guide of the new take (guide.md and images/). Stops at the first failed step:
                     no version and no guide (exit code 2).
          guide      Write the text guide (guide.md, one screenshot per step) of the shot list's newest take. Refuses a
                     take whose steps failed (exit code 2) unless --allow-failed.
          check      Check every video in the registry (glasstake.json, default: in the current folder) against the
                     current build: unchanged, changed or broken, by structure and by look (visualThreshold and masks
                     from the registry). Writes check.json and check.md.

        Options:
          --app <exe>          The app to launch (overrides app.path; relative paths are taken from the current folder).
          --args <arguments>   Its command line (overrides app.arguments).
          --out <folder>       Where reports go (default: <shot list folder>/runs/<time>). guide: where the guide goes
                               (default: <shot list folder>/guide).
          --export <file>      reshoot/film: also export the result (.gif, .png for APNG, .mp4).
          --fps <n>            film/reshoot: frames per second, 1 to 30 (default 15).
          --step-delay <ms>    Pause after each step (default 300; film/reshoot 700).
          --recordings <dir>   Where takes are stored (default %LOCALAPPDATA%\Glasstake\Recordings).
          --guide <folder>     reshoot: where the guide goes (default: <out>/guide).
          --language <en|de>   guide, reshoot, check --reshoot: language of the guide's step texts (captions stay).
          --allow-failed       guide: write the guide of a take whose steps failed anyway. It starts with a warning
                               listing them, and publish refuses it unless forced too.
          --video <id>         check: only this video (repeat for more).
          --reshoot            check: re-shoot the changed videos; the new versions wait for approval (nothing is
                               published). Each is exported to <out>/<id>/<id>.mp4, its guide to <out>/<id>/guide/.
          --preset <name>      film/reshoot --export, check --reshoot: export preset youtube, help-center, email or
                               gif-docs (check: an MP4 preset sets <id>.mp4; gif-docs adds <id>.gif for publish.gif).
                               The look (style.json) is always applied.
          --state <file>       check --reshoot: the approval state the new versions are added to (default:
                               glasstake.state.json next to the registry; see docs/approval.md).
          --app-version <v>    check: the version of the build being checked, shown as "<appVersion> → <v>" in
                               check.md and the pull request (default: GLASSTAKE_APP_VERSION, else the app's file
                               version).

          --elevated           Keep launched apps elevated when glasstake runs elevated (also GLASSTAKE_ELEVATED=1 or
                               app.elevated: true in the shot list). By default an elevated glasstake starts the app
                               with a medium-integrity token, as a user would, so titles show no "[Administrator]".

        Exit codes: 0 fine, 1 error (baseline: no step got a snapshot), 2 needs review (drift, missing steps, dropped
        edits, a failed step while filming, a guide of a failed take, an incomplete baseline; check: any video not
        unchanged).
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            //The work is async; the STA main thread only waits (WPF imaging in the editing code needs no dispatcher).
            return RunAsync(args).GetAwaiter().GetResult();
        }
        //A take whose steps failed, where a good one was needed (reshoot, guide): a person has to look.
        catch (FailedTakeException ex)
        {
            Console.Error.WriteLine("glasstake: " + ex.Message);

            foreach (var step in ex.Steps)
                Console.Error.WriteLine("  " + step);

            Summary($"> ⚠ {ex.Message}");
            return NeedsReview;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or InvalidDataException or JsonException or RegistryException)
        {
            Console.Error.WriteLine("glasstake: " + ex.Message);
            return Error;
        }
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        //Any command: apps it launches keep Glasstake's elevation (default: started with a medium-integrity token).
        if (args.Contains("--elevated"))
        {
            Environment.SetEnvironmentVariable(Glasstake.Direct.Launch.LaunchPolicy.ElevatedVariable, "1");
            args = args.Where(w => w != "--elevated").ToArray();
        }

        if (args.Length >= 1 && args[0].Equals("publish", StringComparison.OrdinalIgnoreCase)) return await PublishCommand.RunAsync(args[1..]);
        if (args.Length >= 1 && args[0].Equals("connect", StringComparison.OrdinalIgnoreCase)) return ConnectCommand.Run(args[1..]);
        if (args.Length >= 1 && args[0].Equals("inspect", StringComparison.OrdinalIgnoreCase)) return await InspectCommand.RunAsync(args[1..]);
        if (args.Length >= 1 && args[0].ToLowerInvariant() is "approve" or "reject" or "status") return ApprovalCommand.Run(args[0].ToLowerInvariant(), args[1..]);
        if (args.Length >= 1 && args[0].Equals("check", StringComparison.OrdinalIgnoreCase))
        {
            //The registry is optional: glasstake.json in the current folder.
            var registry = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : null;
            var checkOptions = Options.Parse(args.Skip(registry == null ? 1 : 2).ToArray());

            if (checkOptions.Recordings != null)
                Environment.SetEnvironmentVariable(RecordingStore.FolderVariable, Path.GetFullPath(checkOptions.Recordings));

            return await CheckAsync(registry, checkOptions);
        }

        if (args.Length < 2 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 || args[0] is "-h" or "--help" or "help" ? Ok : Error;
        }

        var command = args[0].ToLowerInvariant();
        var folder = Path.GetFullPath(args[1]);
        var options = Options.Parse(args.Skip(2).ToArray());

        if (options.Reshoot || options.Videos.Count > 0 || options.State != null || options.AppVersion != null)
            throw new ArgumentException("--reshoot, --video, --state and --app-version belong to 'glasstake check'.");

        Culture(options.Language);

        CheckPreset(options, command is "film" or "reshoot" && options.Export != null);

        if (options.Guide != null && command != "reshoot")
            throw new ArgumentException("--guide belongs to 'glasstake reshoot'; 'glasstake guide' takes --out.");

        if (options.AllowFailed && command != "guide")
            throw new ArgumentException("--allow-failed belongs to 'glasstake guide' (and publish): film and reshoot always stop at a failed step.");

        if (options.Recordings != null)
            Environment.SetEnvironmentVariable(RecordingStore.FolderVariable, Path.GetFullPath(options.Recordings));

        var list = options.Apply(ShotList.Load(folder));

        return command switch
        {
            "baseline" => await BaselineAsync(list, folder, options),
            "drift" => await DriftAsync(list, folder, options),
            "film" => await FilmAsync(list, folder, options),
            "reshoot" => await ReshootAsync(list, folder, options),
            "guide" => await GuideAsync(list, folder, options),
            _ => throw new ArgumentException($"Unknown command '{args[0]}'. Use baseline, drift, film, reshoot, guide or check.")
        };
    }

    private static async Task<int> BaselineAsync(ShotList list, string folder, Options options)
    {
        //Recorded next to the baseline first: the current one stays when this run records nothing.
        var crops = BaselineCoverage.NewFolder(folder);

        //Step frames go to baseline/steps/: what visual drift compares later runs with.
        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = options.StepDelayMs ?? 300, CropFolder = crops, StepFramesFolder = crops }).RunAsync(list);
        var coverage = BaselineCoverage.Of(list, run);

        BaselineCoverage.Finish(folder, crops, keep: !coverage.None);

        //What the author wrote (paths included) stays; only the snapshots are new. --app/--args are not saved.
        if (!coverage.None)
            ShotAuthor.WithBaseline(ShotList.Load(folder), run, ShotListStore.BaselineFolder).Save(folder);

        Print(run);
        Console.WriteLine(coverage.Describe());
        Summary($"### Baseline of `{list.Name}`\n\n{coverage.Describe().Replace(Environment.NewLine, "\n\n", StringComparison.Ordinal)}{Warn(run.Warning)}");

        return BaselineExitCode(run, coverage);
    }

    /// <summary>
    /// 0 when every step played and every step with an element got a snapshot, 1 when none did (no baseline), 2 when
    /// some did (a baseline with gaps: a person fixes the shot list).
    /// </summary>
    internal static int BaselineExitCode(ShotRun run, BaselineCoverage coverage) =>
        coverage.None ? Error : coverage.Complete && run.Succeeded ? Ok : NeedsReview;

    private static async Task<int> DriftAsync(ShotList list, string folder, Options options)
    {
        if (!list.Steps.Any(a => a.Target?.Snapshot != null))
            throw new InvalidOperationException($"\"{list.Name}\" has no baseline yet: run 'glasstake baseline' on the build to compare with.");

        var (_, output) = OutFolder(folder, options);
        var baseline = Path.Combine(folder, ShotListStore.BaselineFolder);

        //The look is compared only when the baseline has step frames (taken by 'glasstake baseline' since B3).
        var visual = StepFrames.Exist(baseline) ? (baseline, new VisualOptions { Masks = list.Masks ?? [] }) : ((string, VisualOptions)?)null;
        var report = await StructuralCheck.RunDriftAsync(list, folder, output, options.StepDelayMs ?? 300, visual: visual);

        if (visual == null)
            Console.WriteLine("The baseline has no step frames: only the structure was compared. Run 'glasstake baseline' again to compare the look too.");

        Console.WriteLine(report.Summary);

        foreach (var item in report.Items)
            Console.WriteLine($"  {item.StepId} ({item.Action}): {item.Drift?.ToString() ?? item.Status.ToString()} – {item.Note}");

        if (report.Warning != null)
            Console.WriteLine("Warning: " + report.Warning);

        Console.WriteLine($"Report: {Path.Combine(output, DriftReport.HtmlFile)}");

        var markdown = new StringBuilder($"### Drift of `{list.Name}`\n\n{report.Summary}{Warn(report.Warning)}\n\n| Step | Result | Note |\n|---|---|---|\n");

        foreach (var item in report.Items)
            markdown.Append(CultureInfo.InvariantCulture, $"| {item.StepId} | {item.Drift?.ToString() ?? item.Status.ToString()} | {item.Note.Replace("|", "\\|")} |\n");

        Summary(markdown.ToString());
        return report.CanReshootAsIs ? Ok : NeedsReview;
    }

    private static async Task<int> FilmAsync(ShotList list, string folder, Options options)
    {
        await using var capture = new WgcCaptureService();
        var film = await ShotFilm.FilmAsync(capture, list, options.Film(folder));

        Console.WriteLine($"Filmed \"{list.Name}\" as '{film.Recording.Id}': {film.Recording.Frames.Count} frames, {film.Recording.Duration / 1000.0:0.0} s, {film.Recording.Width}x{film.Recording.Height}.");
        Console.WriteLine($"Take: {film.Recording.Folder}");
        Print(film.Run);

        if (film.Take.Failed)
        {
            //Not exported: a failed take is no video for anyone.
            Console.WriteLine(FilmFailure(film));
            Summary($"### Filming `{list.Name}` failed\n\n{FilmFailure(film)}{Warn(film.Run.Warning)}");
            return NeedsReview;
        }

        await ExportAsync(film.Recording, options);
        Summary($"### Filmed `{list.Name}`\n\n{film.Take.Steps.Count} steps played, {film.Recording.Duration / 1000.0:0.0} s.{Warn(film.Run.Warning)}");

        return Ok;
    }

    /// <summary>
    /// What a failed film says: where it stopped, that the take is kept but marked failed, and that it is not exported.
    /// </summary>
    internal static string FilmFailure(FilmResult film) =>
        $"{film.Take.Failure ?? FailedTakeException.Describe("Filming failed", film.Take)} The take '{film.Recording.Id}' is kept, marked failed: " +
        "it is not exported, and guide, reshoot and publish do not use it. Fix the shot list and film again.";

    private static async Task<int> ReshootAsync(ShotList list, string folder, Options options)
    {
        var edits = ShotEdits.Load(folder);

        await using var capture = new WgcCaptureService();
        var result = await ShotFilm.ReshootAsync(capture, list, edits, options.Film(folder), "CI");

        Console.WriteLine($"New take '{result.Film.Recording.Id}', version for review '{result.Version.Id}' ({result.Version.Duration / 1000.0:0.0} s).");
        Console.WriteLine($"Version: {result.Version.Folder}");
        Console.WriteLine(result.Summary);

        var (_, output) = OutFolder(folder, options);
        File.WriteAllText(Path.Combine(output, "reshoot.txt"), result.Summary);

        await ExportAsync(result.Version, options);

        //The guide comes from the raw take (no burned-in captions); the captions are text in it.
        var guide = await WriteGuideAsync(list, folder, result.Film.Recording, result.Film.Take, options.Guide == null ? Path.Combine(output, GuideFolder) : Path.GetFullPath(options.Guide), options);
        Print(guide);

        Summary($"### Re-shot `{list.Name}`\n\n```\n{result.Summary}\n```\n\nGuide: {guide.Describe()}");

        var clean = result.Film.Take.Steps.All(a => a.Played) && result.Edits.Dropped.Count == 0 && guide.PrivacyWarning == null && guide.Error == null;
        return clean ? Ok : NeedsReview;
    }

    /// <summary>
    /// The guide's folder next to a re-shot video (reshoot: in --out; check: in the video's folder).
    /// </summary>
    public const string GuideFolder = "guide";

    private static async Task<int> GuideAsync(ShotList list, string folder, Options options)
    {
        var latest = Takes.Latest(list.Name) ?? throw new InvalidOperationException($"\"{list.Name}\" was never filmed here: run 'glasstake film' or 'glasstake reshoot' first (and pass the same --recordings).");
        var output = options.Out == null ? Path.Combine(folder, GuideFolder) : Path.GetFullPath(options.Out);

        Console.WriteLine($"Guide of take '{latest.Recording.Id}'.");

        if (latest.Take.Failed && options.AllowFailed)
            Console.WriteLine($"Warning: forced guide of a failed take ({string.Join("; ", latest.Take.DescribeFailures())}). It starts with a warning; publish refuses it unless forced.");

        //A failed take throws FailedTakeException (exit 2) unless --allow-failed.
        var guide = await WriteGuideAsync(list, folder, latest.Recording, latest.Take, output, options);
        Print(guide);
        Summary($"### Guide of `{list.Name}`\n\n{guide.Describe()}");

        return guide.Error != null ? Error : guide.PrivacyWarning != null ? NeedsReview : Ok;
    }

    /// <summary>
    /// Writes the text guide of a take into <paramref name="output"/> (guide.md, images/). Unchanged files are not
    /// touched, so a docs repository only sees what the new build changed. Screenshots are scanned for private data and
    /// medium/high findings covered. A guide that cannot be written is reported, not thrown: the video is still there.
    /// </summary>
    internal static async Task<PendingGuide> WriteGuideAsync(ShotList list, string folder, Recording recording, ShotTake take, string output, Options options, string? relativeTo = null)
    {
        try
        {
            var source = new GuideSource(list, take, recording.Frames, null, ShotEdits.Load(folder), ShotDraft.Load(folder)?.Goal);
            var result = await GuideExport.ExportAsync(source, output, new GuideOptions(Culture(options.Language), AllowFailed: options.AllowFailed));
            var path = relativeTo == null ? result.Path : Path.GetRelativePath(relativeTo, result.Path).Replace('\\', '/');

            return new PendingGuide(path, result.Guide.Steps.Count, result.Images.Count, result.Changed.Count, result.Redacted.Count, result.PrivacyWarning);
        }
        //A failed take is no guide error: it goes up (guide: exit 2).
        catch (Exception ex) when (ex is not FailedTakeException && ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or JsonException or ArgumentException)
        {
            return new PendingGuide(null, 0, 0, 0, 0, null, ex.Message);
        }
    }

    internal static CultureInfo? Culture(string? language) => (language ?? "en").Trim().ToLowerInvariant() switch
    {
        "" or "en" => null,
        "de" => CultureInfo.GetCultureInfo("de"),
        _ => throw new ArgumentException("--language must be en or de.")
    };

    private static void Print(PendingGuide guide) =>
        Console.WriteLine(guide.Path == null ? guide.Describe() : $"Guide: {guide.Path} ({guide.Describe()})");

    private static async Task<int> CheckAsync(string? path, Options options)
    {
        if (options.Export != null || options.Guide != null)
            throw new ArgumentException("check writes each re-shot version and its guide itself (<out>/<id>/<id>.mp4, <out>/<id>/guide/); --export and --guide are for reshoot.");

        //Fails early on a bad --language rather than after the re-shoots.
        Culture(options.Language);

        if (options.State != null && !options.Reshoot)
            throw new ArgumentException("--state needs --reshoot: only re-shot versions wait for approval.");

        CheckPreset(options, options.Reshoot);

        var registry = VideoRegistry.Load(path ?? Directory.GetCurrentDirectory());
        var output = CheckFolder(registry, options);

        //The structural run saves a frame per step; the visual check compares them with baseline/steps/.
        var check = new RegistryCheck([new StructuralCheck(stepDelayMs: options.StepDelayMs ?? 300), new VisualCheck()])
        {
            Prepare = options.Apply,
            Version = list => options.AppVersion ?? AppVersions.Of(list),
            Starting = video => Console.WriteLine($"Checking '{video.Id}'…")
        };

        var result = await check.RunAsync(registry, output, options.Videos);

        if (options.Reshoot)
            result = await ReshootChangedAsync(registry, check, result, output, options);

        result.Save(output);

        Console.WriteLine(result.Summary);

        foreach (var video in result.Videos)
        {
            Console.WriteLine($"  {video.Id}: {video.Status.ToString().ToLowerInvariant()}{(video.BlocksRelease ? " (blocks release)" : "")}{(video.VersionChange == null ? "" : $" (app {video.VersionChange})")}");

            foreach (var change in video.Changes)
                Console.WriteLine("    " + change.Describe(false));

            foreach (var warning in video.Warnings)
                Console.WriteLine("    Warning: " + warning);

            if (video.Reshoot is { } shot)
                Console.WriteLine(shot.State == PendingVersion.Pending
                    ? $"    Re-shot: version '{shot.Version}' is pending approval{(shot.Export == null ? "" : $" ({Path.Combine(output, shot.Export)})")}."
                    : $"    Re-shoot failed: {shot.Summary}");

            if (video.Reshoot?.Privacy is { } privacy)
                Console.WriteLine("    Privacy: " + privacy.Describe());

            if (video.Reshoot?.Guide is { } guide)
                Console.WriteLine($"    Guide: {(guide.Path == null ? "" : Path.Combine(output, guide.Path) + " – ")}{guide.Describe()}");
        }

        Console.WriteLine($"Result: {Path.Combine(output, CheckResult.MarkdownFile)}");
        Summary(result.ToMarkdown());

        if (options.Reshoot)
            AddApprovals(registry, result, output, options);

        return result.ExitCode;
    }

    /// <summary>
    /// Adds the re-shot versions to the approval state (pending, or approved by a video's auto rule) and shows what
    /// waits for whom.
    /// </summary>
    internal static void AddApprovals(VideoRegistry registry, CheckResult result, string output, Options options)
    {
        var path = ApprovalCommand.StatePath(registry, options.State);
        var state = Approvals.Add(ApprovalFile.Load(path), registry, result, output, DateTime.Now);
        state.Save(path);

        var items = Approvals.Release(registry, state, output);

        foreach (var entry in result.Videos.Where(w => w.Reshoot?.State == PendingVersion.Pending).Select(s => state[s.Id]!))
            Console.WriteLine(entry.State == ApprovalState.Approved
                ? $"  {entry.Id}: {entry.Describe()}."
                : $"  {entry.Id}: waits for approval{(entry.Auto == null ? "" : $" ({entry.Auto})")}. Review it ({entry.Review.Studio ?? entry.Export}), then: glasstake approve {entry.Id}");

        Console.WriteLine($"Approval state: {path}");
        Summary(Approvals.ToMarkdown(items));
    }

    /// <summary>
    /// Re-shoots the changed videos with their anchored edits. Each new version waits for approval; nothing is
    /// published. A failed re-shoot is noted on its video and the others go on.
    /// </summary>
    private static async Task<CheckResult> ReshootChangedAsync(VideoRegistry registry, RegistryCheck check, CheckResult result, string output, Options options)
    {
        var videos = new List<VideoResult>();

        foreach (var video in result.Videos)
        {
            if (video.Status != VideoStatus.Changed)
            {
                videos.Add(video);
                continue;
            }

            Console.WriteLine($"Re-shooting '{video.Id}'…");
            PendingVersion pending;

            try
            {
                var folder = registry.ShotListFolder(registry.Videos.First(f => f.Id == video.Id));
                var list = check.Load(registry, folder);
                var edits = ShotEdits.Load(folder);

                await using var capture = new WgcCaptureService();
                var shot = await ShotFilm.ReshootAsync(capture, list, edits, options.Film(folder), "CI");

                var videoOut = Path.Combine(output, video.Id);
                Directory.CreateDirectory(videoOut);
                File.WriteAllText(Path.Combine(videoOut, "reshoot.txt"), shot.Summary);

                //The MP4 always; a GIF preset (gif-docs) adds <id>.gif, which publish puts at publish.gif.
                var export = Path.Combine(videoOut, video.Id + ".mp4");
                var preset = ExportPresets.Find(options.Preset);
                await ExportFileAsync(shot.Version, export, preset?.Settings.Format == ExportFormat.Mp4 ? preset.Id : null);

                if (preset?.Settings.Format == ExportFormat.Gif)
                    await ExportFileAsync(shot.Version, Path.Combine(videoOut, video.Id + ".gif"), preset.Id);

                var clean = shot.Film.Take.Steps.All(a => a.Played) && shot.Edits.Dropped.Count == 0;
                var privacy = await ScanPrivacyAsync(shot.Version);
                var guide = await WriteGuideAsync(list, folder, shot.Film.Recording, shot.Film.Take, Path.Combine(videoOut, GuideFolder), options, output);
                pending = new PendingVersion(PendingVersion.Pending, shot.Film.Recording.Id, shot.Version.Id, shot.Version.Folder,
                    Path.GetRelativePath(output, export).Replace('\\', '/'), clean, shot.Summary, privacy, guide);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                pending = new PendingVersion(PendingVersion.Failed, null, null, null, null, false, ex.Message);
            }

            videos.Add(video with { Reshoot = pending });
        }

        return result with { Videos = videos };
    }

    /// <summary>
    /// Privacy Shield on a re-shot version, as scan_privacy does: local OCR, findings saved as Privacy.json next to the
    /// version (so Studio and export warn too). A scan that cannot run is reported, not fatal.
    /// </summary>
    private static async Task<PrivacyCheck> ScanPrivacyAsync(Recording version)
    {
        try
        {
            var scan = await Task.Run(() => PrivacyScanner.ScanAsync(version.Frames));
            PrivacyFiles.Write(version.Folder, new PrivacyRecord(DateTime.Now, scan.Language, scan.Frames, scan.FramesOcr, scan.Findings));
            return Privacy(scan.Findings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PrivacyCheck(false, 0, 0, [], ex.Message);
        }
    }

    /// <summary>
    /// The findings for check.json: masked values only, open = medium and high (what export warns about).
    /// </summary>
    internal static PrivacyCheck Privacy(IReadOnlyList<PrivacyFinding> findings) => new(true, findings.Count,
        findings.Count(c => c.Severity >= PrivacySeverity.Medium),
        findings.OrderByDescending(o => o.Severity).Select(s => string.Create(CultureInfo.InvariantCulture,
            $"{s.Id} {RedactionPlan.Name(s.Kind)} ({s.Severity.ToString().ToLowerInvariant()}, {s.Masked}, {s.StartMs}–{s.EndMs} ms)")).ToList());

    private static string CheckFolder(VideoRegistry registry, Options options)
    {
        if (options.Out != null)
            return Path.GetFullPath(options.Out);

        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        return Path.Combine(registry.Folder, CheckRunsFolder, stamp);
    }

    /// <summary>
    /// Default home of check results, next to the registry.
    /// </summary>
    public const string CheckRunsFolder = "glasstake-runs";

    private static async Task ExportAsync(Recording recording, Options options)
    {
        if (options.Export == null)
            return;

        var path = Path.GetFullPath(options.Export);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        await ExportFileAsync(recording, path, options.Preset);
        Console.WriteLine($"Exported: {path}");
    }

    /// <summary>
    /// Exports with the recording's look (style.json) and an export preset (youtube, help-center, email, gif-docs) or
    /// the defaults. The file's extension decides the format.
    /// </summary>
    internal static Task ExportFileAsync(Recording recording, string path, string? preset) =>
        RecordingExport.ExportAsync(recording, ExportChoices.Resolve(preset, RecordingExport.Parse(Path.GetExtension(path))), StyleLocation.Of(recording).Load(), path);

    /// <summary>
    /// The preset's id, after checking it exists; refused where nothing is exported.
    /// </summary>
    internal static void CheckPreset(Options options, bool exports)
    {
        if (options.Preset == null)
            return;

        if (!exports)
            throw new ArgumentException("--preset belongs to film/reshoot with --export, and check --reshoot.");

        _ = ExportChoices.Resolve(options.Preset);
    }

    private static (string Relative, string Full) OutFolder(string folder, Options options)
    {
        if (options.Out == null)
        {
            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            var relative = $"{ShotListStore.RunsFolder}/{stamp}";
            var full = Path.Combine(folder, ShotListStore.RunsFolder, stamp);
            Directory.CreateDirectory(full);
            return (relative, full);
        }

        var output = Path.GetFullPath(options.Out);
        Directory.CreateDirectory(output);

        //Crop paths in the report are relative to the shot list folder.
        return (Path.GetRelativePath(folder, output).Replace('\\', '/'), output);
    }

    private static void Print(ShotRun run)
    {
        foreach (var step in run.Steps)
            Console.WriteLine($"  {step.StepId} ({step.Action}): {step.Status}{(step.Match == null ? "" : $" via {step.Match}")}{(step.Via == null ? "" : $", clicked by {step.Via}")}{(step.Error == null ? "" : " – " + step.Error)}");

        if (run.Warning != null)
            Console.WriteLine("Warning: " + run.Warning);
    }

    private static string Warn(string? warning) => warning == null ? "" : $"\n\n> ⚠ {warning}";

    /// <summary>
    /// Off in tests, which run inside a GitHub job but should not report into its summary.
    /// </summary>
    internal static bool WriteJobSummary { get; set; } = true;

    /// <summary>
    /// Appends Markdown to the GitHub Actions job summary, when running there.
    /// </summary>
    internal static void Summary(string markdown)
    {
        var path = WriteJobSummary ? Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") : null;

        if (!string.IsNullOrEmpty(path))
            File.AppendAllText(path, markdown + "\n\n");
    }
}

internal sealed record Options(string? App, string? Arguments, string? Out, string? Export, int? Fps, int? StepDelayMs, string? Recordings)
{
    /// <summary>
    /// reshoot: the guide's folder.
    /// </summary>
    public string? Guide { get; init; }

    /// <summary>
    /// The guide's language (en, de).
    /// </summary>
    public string? Language { get; init; }

    /// <summary>
    /// check: re-shoot the changed videos.
    /// </summary>
    public bool Reshoot { get; init; }

    /// <summary>
    /// guide: write the guide of a failed take anyway (with a warning).
    /// </summary>
    public bool AllowFailed { get; init; }

    /// <summary>
    /// film/reshoot --export, check --reshoot: the export preset.
    /// </summary>
    public string? Preset { get; init; }

    /// <summary>
    /// check --reshoot: the approval state file.
    /// </summary>
    public string? State { get; init; }

    /// <summary>
    /// check: the version of the build being checked (default: GLASSTAKE_APP_VERSION, else the app's file version).
    /// </summary>
    public string? AppVersion { get; init; }

    /// <summary>
    /// check: only these video ids.
    /// </summary>
    public IReadOnlyList<string> Videos { get; init; } = [];

    public static Options Parse(string[] args)
    {
        var options = new Options(null, null, null, null, null, null, null);

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--reshoot")
            {
                options = options with { Reshoot = true };
                continue;
            }

            if (args[i] == "--allow-failed")
            {
                options = options with { AllowFailed = true };
                continue;
            }

            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{args[i]} needs a value.");

            options = args[i] switch
            {
                "--app" => options with { App = value },
                "--args" => options with { Arguments = value },
                "--out" => options with { Out = value },
                "--export" => options with { Export = value },
                "--fps" => options with { Fps = Number(args[i], value, 1, 30) },
                "--step-delay" => options with { StepDelayMs = Number(args[i], value, 0, 5000) },
                "--recordings" => options with { Recordings = value },
                "--video" => options with { Videos = [.. options.Videos, value] },
                "--guide" => options with { Guide = value },
                "--language" => options with { Language = value },
                "--state" => options with { State = value },
                "--preset" => options with { Preset = value },
                "--app-version" => options with { AppVersion = string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("--app-version needs a version.") : value.Trim() },
                _ => throw new ArgumentException($"Unknown option '{args[i]}'.")
            };

            i++;
        }

        return options;
    }

    private static int Number(string name, string value, int min, int max) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max
            ? number
            : throw new ArgumentException($"{name} must be a number from {min} to {max}.");

    public ShotList Apply(ShotList list) => App == null && Arguments == null ? list : list with
    {
        App = list.App with
        {
            Path = App == null ? list.App.Path : System.IO.Path.GetFullPath(App),
            Arguments = Arguments ?? list.App.Arguments
        }
    };

    public FilmOptions Film(string folder) => new(Fps ?? 15, StepDelayMs ?? 700, ShotListFolder: folder);
}
