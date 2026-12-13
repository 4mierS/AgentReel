using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glasstake.Direct.Registry;

/// <summary>
/// What a release did to a published video. Ordered: a video takes the worst status of its reasons.
/// </summary>
public enum VideoStatus
{
    /// <summary>Looks the same: the published video stays.</summary>
    Unchanged,
    /// <summary>Every step still plays, but the video would look different: re-shoot, then approve.</summary>
    Changed,
    /// <summary>A step is missing or failed (or the check could not run): a person has to fix the shot list.</summary>
    Broken
}

/// <summary>
/// One finding of one check about one video.
/// </summary>
/// <param name="Source">The check that found it: <c>structure</c> (UI Automation drift), later <c>visual</c>, …</param>
/// <param name="Effect">What it makes of the video on its own.</param>
/// <param name="Kind">Short machine-readable kind: <c>moved</c>, <c>changed</c>, <c>missing</c>, <c>failed</c>, <c>not-played</c>, <c>no-baseline</c>, <c>error</c>, …</param>
/// <param name="Note">What happened, in words.</param>
/// <param name="StepId">The step it is about, if any.</param>
/// <param name="Areas">The changed areas in window pixels (visual reasons): reasons of several steps with the same
/// areas are one change (<see cref="ReasonGroup"/>).</param>
public sealed record CheckReason(string Source, VideoStatus Effect, string Kind, string Note, string? StepId = null, IReadOnlyList<Box>? Areas = null);

/// <summary>
/// One change as people read it: the reasons of several steps that found the same thing (the same changed areas, the
/// same note) together. A new toolbar changes the look of every step that shows the main window; that is one change,
/// not one per step. check.json keeps every step's reason in <c>reasons</c> and lists these as <c>changes</c>.
/// </summary>
/// <param name="Steps">The steps it was found on, in the order of the reasons (empty for a video-wide reason).</param>
/// <param name="Note">The note of the first reason; equal reasons say the same about each step.</param>
public sealed record ReasonGroup(string Source, VideoStatus Effect, string Kind, string Note, IReadOnlyList<string> Steps, IReadOnlyList<Box>? Areas = null)
{
    /// <summary>
    /// Groups reasons that differ only in their step: the same source, effect and kind, and the same changed areas
    /// (visual reasons) or the same note (all others). Order: by the first reason of each group.
    /// </summary>
    public static IReadOnlyList<ReasonGroup> Of(IEnumerable<CheckReason> reasons)
    {
        var groups = new List<(string Key, CheckReason First, List<string> Steps)>();

        foreach (var reason in reasons)
        {
            var key = Key(reason);
            var index = groups.FindIndex(f => f.Key == key);

            if (index < 0)
                groups.Add((key, reason, reason.StepId == null ? [] : [reason.StepId]));
            else if (reason.StepId != null && !groups[index].Steps.Contains(reason.StepId, StringComparer.Ordinal))
                groups[index].Steps.Add(reason.StepId);
        }

        return groups.Select(s => new ReasonGroup(s.First.Source, s.First.Effect, s.First.Kind, s.First.Note, s.Steps, s.First.Areas)).ToList();
    }

    private static string Key(CheckReason reason)
    {
        var what = reason.Areas is { Count: > 0 } areas
            ? "areas:" + string.Join(";", areas.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.X},{s.Y},{s.Width},{s.Height}")))
            : "note:" + reason.Note;

        //Reasons without a step are never merged with step reasons: "the app did not start" is not a step's finding.
        return $"{reason.Source}\u0001{reason.Effect}\u0001{reason.Kind}\u0001{(reason.StepId == null ? "video" : "step")}\u0001{what}";
    }

    /// <summary>
    /// One line for people, as a single step's reason always read: "`open`, `save` and `saved` looks-different: Looks
    /// different in …" ("`export` moved: …" for one step, "error: …" for none).
    /// </summary>
    /// <param name="code">Wrap step ids in backticks (Markdown).</param>
    public string Describe(bool code = true)
    {
        string Id(string id) => code ? $"`{id}`" : id;

        var steps = Steps.Count switch
        {
            0 => "",
            1 => $"{Id(Steps[0])} ",
            _ => $"{string.Join(", ", Steps.Take(Steps.Count - 1).Select(Id))} and {Id(Steps[^1])} "
        };

        return $"{steps}{Kind}: {Note}";
    }
}

/// <summary>
/// Everything a check needs to know about the video it looks at.
/// </summary>
/// <param name="ShotList">The shot list, with the app from the registry and the command line in place.</param>
/// <param name="OutFolder">This video's own report folder (exists).</param>
public sealed record VideoCheckContext(VideoRegistry Registry, RegisteredVideo Video, ShotList ShotList, string ShotListFolder, string BaselineFolder, string OutFolder);

/// <param name="Report">The check's report file (full path), if it wrote one.</param>
/// <param name="Warning">Something that makes the result less trustworthy (e.g. real input during the run).</param>
public sealed record VideoCheckOutcome(IReadOnlyList<CheckReason> Reasons, string? Report = null, string? Warning = null);

/// <summary>
/// One way of comparing a video's shot list, played against the new build, with its baseline. <c>glasstake check</c>
/// runs every check on every video and classifies the video by all reasons together, so a new kind of drift (visual
/// drift per step) is one more implementation.
/// </summary>
public interface IVideoCheck
{
    /// <summary>
    /// Names the check in reasons and reports (<c>structure</c>, <c>visual</c>).
    /// </summary>
    string Source { get; }

    /// <summary>
    /// Compares the video. Throwing marks just this video as broken; the others are still checked.
    /// </summary>
    Task<VideoCheckOutcome> CheckAsync(VideoCheckContext context, CancellationToken token = default);
}

/// <summary>
/// A re-shot version waiting for a person (only with <c>--reshoot</c>). Nothing is published.
/// </summary>
/// <param name="State"><c>pending-approval</c>, or <c>failed</c> when the re-shoot itself failed.</param>
/// <param name="Take">The new raw take's recording id.</param>
/// <param name="Version">The edited version for review (anchored edits placed).</param>
/// <param name="Folder">The version's recording folder.</param>
/// <param name="Export">The exported video, if any.</param>
/// <param name="Clean">All steps played and no edit was dropped.</param>
/// <param name="Summary">The re-shoot summary (which edits moved or were dropped), or the error.</param>
/// <param name="Privacy">The Privacy Shield scan of the version (null when the re-shoot failed).</param>
/// <param name="Guide">The text guide made from the new take (null when the re-shoot failed).</param>
public sealed record PendingVersion(string State, string? Take, string? Version, string? Folder, string? Export, bool Clean, string Summary, PrivacyCheck? Privacy = null, PendingGuide? Guide = null)
{
    public const string Pending = "pending-approval";
    public const string Failed = "failed";
}

/// <summary>
/// The text guide (guide.md and one screenshot per step) made again from a re-shot take, next to its video. Like the
/// video it waits for approval.
/// </summary>
/// <param name="Path">guide.md, relative to the check's output folder; null when it could not be written.</param>
/// <param name="Changed">Files that differ from the guide in that folder before (all of them for a new folder).</param>
/// <param name="Redacted">Private findings covered in the screenshots.</param>
/// <param name="PrivacyWarning">Set when the screenshots were not scanned or private data is still visible.</param>
/// <param name="Error">Why the guide could not be written.</param>
public sealed record PendingGuide(string? Path, int Steps, int Images, int Changed, int Redacted, string? PrivacyWarning = null, string? Error = null)
{
    /// <summary>
    /// One line for people.
    /// </summary>
    public string Describe() => Error != null
        ? "Guide not written: " + Error
        : $"{Steps} steps, {Images} screenshots, {Changed} files changed" + (Redacted > 0 ? $", {Redacted} findings covered" : "") + (PrivacyWarning == null ? "." : ". ⚠ " + PrivacyWarning);
}

/// <summary>
/// The Privacy Shield scan of a re-shot version (local OCR and secret detectors). Values are masked; nothing in here
/// shows a found secret. A version with open findings stays pending and must be redacted or explicitly accepted.
/// </summary>
/// <param name="Scanned">False when the scan could not run (<paramref name="Error"/> says why): the version counts as unchecked.</param>
/// <param name="Findings">Every finding, low ones included.</param>
/// <param name="Open">Medium and high findings: what export warns about.</param>
/// <param name="Items">One line per finding: id, kind, severity, masked value, time range.</param>
public sealed record PrivacyCheck(bool Scanned, int Findings, int Open, IReadOnlyList<string> Items, string? Error = null)
{
    public bool Clean => Scanned && Open == 0;

    /// <summary>
    /// One line for people: clean, the findings, or why it was not scanned.
    /// </summary>
    public string Describe() => !Scanned
        ? $"Not scanned for private data ({Error ?? "unknown error"}): check the video before approving."
        : Open == 0
            ? Findings == 0 ? "No private data found." : $"No private data found ({Findings} low finding(s) only)."
            : $"{Open} private finding(s): {string.Join("; ", Items.Take(3))}{(Items.Count > 3 ? "; …" : "")}. Redact before approving.";
}

/// <param name="Reports">Report file per check source, relative to the check's output folder.</param>
/// <param name="BlockRelease">From the registry: whether this video asked to block the release.</param>
/// <param name="Reshoot">The re-shot version, with <c>--reshoot</c> and only for changed videos.</param>
/// <param name="AppVersion">The version of the build that was checked (<see cref="AppVersions"/>), null when unknown.</param>
/// <param name="PublishedVersion">The registry's <c>appVersion</c>: the version the published take shows.</param>
public sealed record VideoResult(
    string Id,
    string? Title,
    VideoStatus Status,
    IReadOnlyList<CheckReason> Reasons,
    IReadOnlyDictionary<string, string> Reports,
    IReadOnlyList<string> Warnings,
    bool BlockRelease = false,
    PendingVersion? Reshoot = null,
    string? AppVersion = null,
    string? PublishedVersion = null)
{
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Title) ? Id : Title;

    /// <summary>
    /// A person should look, and the video asked to hold the release meanwhile.
    /// </summary>
    public bool BlocksRelease => BlockRelease && Status != VideoStatus.Unchanged;

    /// <summary>
    /// The reasons that matter (not unchanged), worst first, with equal findings on several steps as one change.
    /// <see cref="Reasons"/> keeps every step's own reason.
    /// </summary>
    public IReadOnlyList<ReasonGroup> Changes => ReasonGroup.Of(Reasons.Where(w => w.Effect != VideoStatus.Unchanged).OrderByDescending(o => o.Effect));

    /// <summary>
    /// "1.0.0 → 1.1.0", or whichever of the two is known; null when neither is.
    /// </summary>
    [JsonIgnore]
    public string? VersionChange => AppVersion switch
    {
        null => PublishedVersion,
        _ when PublishedVersion == null || PublishedVersion == AppVersion => AppVersion,
        _ => $"{PublishedVersion} → {AppVersion}"
    };
}

/// <summary>
/// The result of <c>glasstake check</c>: one entry per registered video. Saved as check.json (for tools) and
/// check.md (for people, also the GitHub job summary).
/// </summary>
public sealed record CheckResult(string Registry, DateTime Created, IReadOnlyList<VideoResult> Videos)
{
    public const string JsonFile = "check.json";
    public const string MarkdownFile = "check.md";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>
    /// The worst effect among the reasons; unchanged when there are none.
    /// </summary>
    public static VideoStatus Classify(IEnumerable<CheckReason> reasons) =>
        reasons.Select(s => s.Effect).DefaultIfEmpty(VideoStatus.Unchanged).Max();

    public int Count(VideoStatus status) => Videos.Count(c => c.Status == status);

    /// <summary>
    /// Ids of the videos to re-shoot: the changed ones. Broken ones need a fixed shot list first.
    /// </summary>
    public IReadOnlyList<string> ToReshoot => Videos.Where(w => w.Status == VideoStatus.Changed).Select(s => s.Id).ToList();

    public bool NeedsPerson => Videos.Any(a => a.Status != VideoStatus.Unchanged);

    public bool BlocksRelease => Videos.Any(a => a.BlocksRelease);

    /// <summary>
    /// 0 when every video is unchanged, 2 when anything needs a person (as the other glasstake commands).
    /// </summary>
    public int ExitCode => NeedsPerson ? 2 : 0;

    public string Summary =>
        $"{Videos.Count} {(Videos.Count == 1 ? "video" : "videos")}: {Count(VideoStatus.Unchanged)} unchanged, {Count(VideoStatus.Changed)} changed, {Count(VideoStatus.Broken)} broken.";

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>
    /// How many reasons per video the Markdown lists before "and n more" (check.json has all).
    /// </summary>
    public const int ReasonsShown = 5;

    public string ToMarkdown()
    {
        var md = new StringBuilder();
        md.Append("### Glasstake check\n\n").Append(Summary);

        if (BlocksRelease)
            md.Append(" **A video that blocks the release needs a person.**");

        var versions = Videos.Any(a => a.VersionChange != null);
        md.Append(versions ? "\n\n| Video | App version | Result | Why |\n|---|---|---|---|\n" : "\n\n| Video | Result | Why |\n|---|---|---|\n");

        foreach (var video in Videos)
        {
            var name = video.Title == null ? $"`{Cell(video.Id)}`" : $"{Cell(video.Title)} (`{Cell(video.Id)}`)";
            md.Append("| ").Append(name).Append(" | ");

            if (versions)
                md.Append(Cell(video.VersionChange ?? "–")).Append(" | ");

            md.Append(Badge(video.Status)).Append(video.BlocksRelease ? " (blocks release)" : "").Append(" | ").Append(Why(video)).Append(" |\n");
        }

        var reshoot = ToReshoot;

        if (reshoot.Count > 0)
            md.Append("\n**To re-shoot:** ").Append(string.Join(", ", reshoot.Select(s => $"`{Cell(s)}`"))).Append('\n');

        var broken = Videos.Where(w => w.Status == VideoStatus.Broken).ToList();

        if (broken.Count > 0)
            md.Append("\n**Needs a fixed shot list:** ").Append(string.Join(", ", broken.Select(s => $"`{Cell(s.Id)}`"))).Append('\n');

        var pending = Videos.Where(w => w.Reshoot != null).ToList();

        if (pending.Count > 0)
        {
            md.Append("\n#### Re-shot, pending approval\n\nNothing was published. Review each version, then approve it.\n\n| Video | Version | Note | Privacy | Guide |\n|---|---|---|---|---|\n");

            foreach (var video in pending)
            {
                var shot = video.Reshoot!;
                var version = shot.State == PendingVersion.Pending ? $"`{Cell(shot.Version ?? "?")}`" : "re-shoot failed";
                var note = shot.State == PendingVersion.Pending && shot.Clean ? "All steps played, all edits placed." : FirstLine(shot.Summary);
                var privacy = shot.Privacy == null ? "–" : (shot.Privacy.Clean ? "✅ " : "⚠ ") + shot.Privacy.Describe();
                var guide = shot.Guide == null ? "–" : (shot.Guide.Path == null ? "" : $"`{Cell(shot.Guide.Path)}`: ") + Cell(shot.Guide.Describe());
                md.Append("| `").Append(Cell(video.Id)).Append("` | ").Append(version).Append(" | ").Append(Cell(note)).Append(" | ").Append(Cell(privacy)).Append(" | ").Append(guide).Append(" |\n");
            }

            var exposed = pending.Where(w => w.Reshoot!.Privacy is { Clean: false }).Select(s => $"`{Cell(s.Id)}`").ToList();

            if (exposed.Count > 0)
                md.Append("\n**Private data may be visible in ").Append(string.Join(", ", exposed))
                    .Append(":** redact it (Studio's R tool or the `redact` tool) or confirm it may stay before approving.\n");
        }

        foreach (var warning in Videos.SelectMany(s => s.Warnings.Select(w => (s.Id, w))))
            md.Append("\n> ⚠ `").Append(Cell(warning.Id)).Append("`: ").Append(Cell(warning.w)).Append('\n');

        return md.ToString();
    }

    private static string Badge(VideoStatus status) => status switch
    {
        VideoStatus.Unchanged => "✅ unchanged",
        VideoStatus.Changed => "🔄 changed",
        _ => "❌ broken"
    };

    private static string Why(VideoResult video)
    {
        var reasons = video.Changes;

        if (reasons.Count == 0)
            return "–";

        var shown = reasons.Take(ReasonsShown).Select(s => Cell(s.Describe()));
        var text = string.Join("<br>", shown);

        return reasons.Count > ReasonsShown ? text + string.Create(CultureInfo.InvariantCulture, $"<br>… and {reasons.Count - ReasonsShown} more") : text;
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 160 ? line[..157] + "…" : line;
    }

    /// <summary>
    /// Text safe for a Markdown table cell: no pipes or line breaks.
    /// </summary>
    internal static string Cell(string text) => text.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");

    /// <summary>
    /// Writes check.json and check.md into <paramref name="folder"/>.
    /// </summary>
    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, JsonFile), ToJson());
        File.WriteAllText(Path.Combine(folder, MarkdownFile), ToMarkdown());
    }
}
