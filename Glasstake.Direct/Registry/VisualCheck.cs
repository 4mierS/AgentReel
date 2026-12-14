using System.IO;
using System.Text.Json;
using Glasstake.Direct.Visual;

namespace Glasstake.Direct.Registry;

/// <summary>
/// Visual drift (B2) as a registry check: compares the per-step frames of this run with the baseline's
/// (<c>&lt;baseline&gt;/steps/</c>), with the video's <c>visualThreshold</c> and <c>masks</c>. A new icon, color or
/// text makes the video <see cref="VideoStatus.Changed"/> even when every element is still found where it was.
/// <para>It does not play the app itself: it reads the frames the <see cref="StructuralCheck"/> saved into the video's
/// output folder during its run, so the app plays once per video. Run it after the structural check.</para>
/// </summary>
public sealed class VisualCheck : IVideoCheck
{
    public const string Name = "visual";

    /// <summary>
    /// Threshold when the registry gives none (B2's default: 3 % of a 16×16 area).
    /// </summary>
    public const double DefaultThreshold = 3;

    public string Source => Name;

    public Task<VideoCheckOutcome> CheckAsync(VideoCheckContext context, CancellationToken token = default)
    {
        if (!StepFrames.Exist(context.BaselineFolder))
            return Task.FromResult(new VideoCheckOutcome([], null,
                "The baseline has no step frames, so only the structure was compared, not the look: run 'glasstake baseline' again to add them."));

        //The structural check did not get to play (no baseline, app did not start): it says why.
        if (!StepFrames.Exist(context.OutFolder))
            return Task.FromResult(new VideoCheckOutcome([]));

        var report = VisualDrift.Check(context.BaselineFolder, context.OutFolder, Options(context.Video, context.ShotList), context.ShotList.Steps.Select(s => s.Id));
        Annotate(context.ShotList, context.ShotListFolder, context.OutFolder, report);

        return Task.FromResult(new VideoCheckOutcome(Reasons(report), Path.Combine(context.OutFolder, VisualDriftReport.JsonFile), MaskWarning(report)));
    }

    /// <summary>
    /// The registry's <c>visualThreshold</c> and <c>masks</c> as compare options, plus the shot list's own masks.
    /// </summary>
    public static VisualOptions Options(RegisteredVideo video, ShotList? list = null) => new()
    {
        Threshold = video.VisualThreshold ?? DefaultThreshold,
        Masks = (list?.Masks ?? []).Concat((video.Masks ?? []).Select(s => s.ToVisual())).Distinct().ToList()
    };

    /// <summary>
    /// The shot list with the registry's masks for the video added to its own, so element masks are located while it
    /// plays.
    /// </summary>
    public static ShotList WithMasks(ShotList list, RegisteredVideo video) => video.Masks is not { Count: > 0 } ? list : list with
    {
        Masks = (list.Masks ?? []).Concat(video.Masks.Select(s => s.ToVisual())).Distinct().ToList()
    };

    /// <summary>
    /// One warning for the check result when element masks missed their element; null when all were found.
    /// </summary>
    public static string? MaskWarning(VisualDriftReport report)
    {
        var warnings = report.MaskWarnings;

        return warnings.Count == 0 ? null
            : $"{warnings.Count} element {(warnings.Count == 1 ? "mask" : "masks")} could not follow {(warnings.Count == 1 ? "its" : "their")} element: " +
              string.Join(" ", warnings.Take(3)) + (warnings.Count > 3 ? " …" : "");
    }

    /// <summary>
    /// What each step's look means for the video. A different look or window size changes it; a step that played but
    /// has no baseline frame (a new step) changes it too. Steps without a frame in this run are left to the
    /// structural check (they failed or did not play).
    /// </summary>
    public static IReadOnlyList<CheckReason> Reasons(VisualDriftReport report)
    {
        var reasons = new List<CheckReason>();

        foreach (var step in report.Steps)
        {
            var reason = step.Status switch
            {
                VisualStatus.Changed => ("looks-different", Sentence(step.Note)),
                VisualStatus.SizeChanged => ("window-size", Sentence(step.Note)),
                VisualStatus.NoBaseline when step.After != null => ("no-baseline-frame", "The step played but the baseline has no frame of it (a new step?): its look was not compared."),
                _ => ((string, string)?)null
            };

            if (reason is var (kind, note))
                reasons.Add(new CheckReason(Name, VideoStatus.Changed, kind, note, step.StepId, step.Status == VisualStatus.Changed ? step.Regions : null));
        }

        return reasons;
    }

    private static string Sentence(string note) => note.Length == 0 ? note : char.ToUpperInvariant(note[0]) + note[1..].TrimEnd('.') + ".";

    /// <summary>
    /// Adds the look of every step to the drift report of the same run (drift.json/html/png in
    /// <paramref name="output"/>), so drift.html shows the diff pictures next to the element crops. Needs the run.json
    /// the structural run wrote; returns the new report, or null when there is none to add to.
    /// </summary>
    public static DriftReport? Annotate(ShotList list, string shotListFolder, string output, VisualDriftReport visual)
    {
        var file = Path.Combine(output, StructuralCheck.RunFile);

        if (!File.Exists(file))
            return null;

        ShotRun? run;

        try
        {
            run = JsonSerializer.Deserialize<ShotRun>(File.ReadAllText(file), ShotList.Json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (run == null)
            return null;

        var relative = Path.GetRelativePath(shotListFolder, output).Replace('\\', '/');
        var report = DriftReport.Build(list, run, relative, visual);
        report.Save(output, shotListFolder);
        return report;
    }
}
