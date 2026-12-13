using System.IO;
using System.Text.Json;

namespace Glasstake.Direct.Registry;

/// <summary>
/// The UI Automation drift check (the same run as <c>glasstake drift</c>): plays the shot list against the current
/// build and compares every step's element with the baseline snapshot.
/// </summary>
public sealed class StructuralCheck : IVideoCheck
{
    public const string Name = "structure";

    /// <summary>
    /// Plays a shot list and builds its drift report: (list, shot list folder, output folder, token) → report.
    /// </summary>
    public delegate Task<DriftReport> DriftRunner(ShotList list, string shotListFolder, string output, CancellationToken token);

    /// <summary>
    /// The run itself (step results), next to the drift report.
    /// </summary>
    public const string RunFile = "run.json";

    private readonly DriftRunner _runner;

    /// <param name="runner">How to play the list; default <see cref="RunDriftAsync"/> (real app, real desktop), which
    /// also saves a frame per step into the output folder's <c>steps/</c> for the <see cref="VisualCheck"/>.</param>
    public StructuralCheck(DriftRunner? runner = null, int stepDelayMs = 300)
    {
        _runner = runner ?? ((list, folder, output, token) => RunDriftAsync(list, folder, output, stepDelayMs, token, stepFrames: true));
    }

    public string Source => Name;

    public async Task<VideoCheckOutcome> CheckAsync(VideoCheckContext context, CancellationToken token = default)
    {
        if (!HasBaseline(context.ShotList))
            return new VideoCheckOutcome([new CheckReason(Name, VideoStatus.Broken, "no-baseline",
                "The shot list has no baseline yet: run 'glasstake baseline' on the published build.")]);

        var report = await _runner(context.ShotList, context.ShotListFolder, context.OutFolder, token);
        return new VideoCheckOutcome(Reasons(report, context.ShotList), Path.Combine(context.OutFolder, DriftReport.HtmlFile), report.Warning);
    }

    public static bool HasBaseline(ShotList list) => list.Steps.Any(a => a.Target?.Snapshot != null);

    /// <summary>
    /// What each step's drift means for the video. Missing, failed or unplayed steps break it; moved or changed
    /// elements, and steps that have no baseline yet, change it; everything else leaves it as it is.
    /// </summary>
    /// <param name="list">The shot list that was played: tells which steps have a target but no baseline yet.</param>
    public static IReadOnlyList<CheckReason> Reasons(DriftReport report, ShotList list)
    {
        var reasons = new List<CheckReason>();
        var unbased = list.Steps.Where(w => w.Target is { Snapshot: null }).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var item in report.Items)
        {
            var reason = item switch
            {
                { Status: StepStatus.Skipped } => (VideoStatus.Broken, "not-played"),
                { Status: StepStatus.Failed, Drift: Drift.Missing } => (VideoStatus.Broken, "missing"),
                { Status: StepStatus.Failed } => (VideoStatus.Broken, "failed"),
                { Drift: Drift.Missing } => (VideoStatus.Broken, "missing"),
                { Drift: Drift.Changed } => (VideoStatus.Changed, "changed"),
                { Drift: Drift.Moved } => (VideoStatus.Changed, "moved"),
                _ when unbased.Contains(item.StepId) => (VideoStatus.Changed, "no-baseline"),
                _ => ((VideoStatus, string)?)null
            };

            if (reason is var (effect, kind))
                reasons.Add(new CheckReason(Name, effect, kind, item.Note, item.StepId));
        }

        return reasons;
    }

    /// <summary>
    /// Plays <paramref name="list"/> against the running build and writes drift.json/html/png and run.json into
    /// <paramref name="output"/>, exactly as <c>glasstake drift</c> does. Needs a desktop.
    /// </summary>
    /// <param name="stepFrames">Also save a frame of the app's window per step into <c>&lt;output&gt;/steps/</c> (for
    /// visual drift).</param>
    /// <param name="visual">Compare those frames with the ones in this folder's <c>steps/</c> (usually the shot list's
    /// <c>baseline/</c>) and put the look of every step into the report (saves the frames too).</param>
    public static async Task<DriftReport> RunDriftAsync(ShotList list, string shotListFolder, string output, int stepDelayMs = 300, CancellationToken token = default,
        bool stepFrames = false, (string BaselineFolder, Visual.VisualOptions Options)? visual = null)
    {
        Directory.CreateDirectory(output);

        //Crop paths in the report are relative to the shot list folder.
        var relative = Path.GetRelativePath(shotListFolder, output).Replace('\\', '/');
        var options = new ShotRunOptions
        {
            StepDelayMs = stepDelayMs, CropFolder = output, ContinueOnError = true, ShotListFolder = shotListFolder,
            StepFramesFolder = stepFrames || visual != null ? output : null
        };
        var run = await new ShotPlayer(options).RunAsync(list, token: token);

        var looks = visual is var (baseline, compare) ? Visual.VisualDrift.Check(baseline, output, compare, list.Steps.Select(s => s.Id)) : null;
        var report = DriftReport.Build(list, run, relative, looks);
        report.Save(output, shotListFolder);
        File.WriteAllText(Path.Combine(output, RunFile), JsonSerializer.Serialize(run, ShotList.Json));

        return report;
    }
}
