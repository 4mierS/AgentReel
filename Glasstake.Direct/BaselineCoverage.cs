using System.IO;

namespace Glasstake.Direct;

/// <summary>
/// What a baseline run recorded: which steps with an element got a snapshot (where the element is, and a picture of
/// it), and why the others did not. A baseline where no step got one is no baseline: drift and check have nothing to
/// compare with, so it is reported as "no baseline recorded" and the earlier baseline (if any) is kept.
/// </summary>
/// <param name="Recorded">Steps that got a snapshot, in shot list order.</param>
/// <param name="Missing">Steps with an element that got none, with the reason.</param>
/// <param name="WithoutElement">Steps that have no element to snapshot (launch, pause, a key press without a target).</param>
public sealed record BaselineCoverage(IReadOnlyList<string> Recorded, IReadOnlyList<(string StepId, string Why)> Missing, IReadOnlyList<string> WithoutElement)
{
    /// <summary>
    /// True when no step got a snapshot.
    /// </summary>
    public bool None => Recorded.Count == 0;

    /// <summary>
    /// True when every step with an element got a snapshot.
    /// </summary>
    public bool Complete => Recorded.Count > 0 && Missing.Count == 0;

    public static BaselineCoverage Of(ShotList list, ShotRun run)
    {
        var results = run.Steps.GroupBy(g => g.StepId, StringComparer.Ordinal).ToDictionary(k => k.Key, v => v.First(), StringComparer.Ordinal);
        var recorded = new List<string>();
        var missing = new List<(string, string)>();
        var without = new List<string>();

        foreach (var step in list.Steps)
        {
            if (step.Target == null)
            {
                without.Add(step.Id);
                continue;
            }

            //The same condition ShotAuthor.WithBaseline uses to write a snapshot.
            if (results.TryGetValue(step.Id, out var result) && result.Status == StepStatus.Done && result.Element != null)
            {
                recorded.Add(step.Id);
                continue;
            }

            missing.Add((step.Id, result switch
            {
                null => "it was not played",
                { Status: StepStatus.Failed } => "it failed" + (result.Error == null ? "" : ": " + result.Error),
                { Status: StepStatus.Skipped } => result.Error ?? "it was not played",
                _ => "its element was not found"
            }));
        }

        return new BaselineCoverage(recorded, missing, without);
    }

    /// <summary>
    /// The result in a few lines, for the CLI and the MCP tool.
    /// </summary>
    public string Describe()
    {
        var targets = Recorded.Count + Missing.Count;
        var lines = new List<string>();

        if (targets == 0)
            lines.Add("No baseline recorded: no step of the shot list has an element to compare; the earlier baseline, if any, is unchanged.");
        else if (None)
            lines.Add($"No baseline recorded: none of the {targets} steps with an element played. Fix the first failed step and run the baseline again; the earlier baseline, if any, is unchanged.");
        else if (Complete)
            lines.Add($"Baseline saved: snapshots of all {targets} steps with an element ({string.Join(", ", Recorded)}).");
        else
            lines.Add($"Baseline saved for {Recorded.Count} of {targets} steps with an element ({string.Join(", ", Recorded)}). Fix the failed step and run it again: drift and check only compare the steps that have a snapshot.");

        lines.AddRange(Missing.Select(s => $"  no snapshot: {s.StepId} – {s.Why}"));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// A fresh folder next to the baseline (<c>baseline.new</c>) for a baseline run, so the current baseline stays until
    /// the new one recorded something.
    /// </summary>
    public static string NewFolder(string shotListFolder)
    {
        var folder = Path.Combine(shotListFolder, ShotListStore.BaselineFolder + ".new");

        if (Directory.Exists(folder))
            Directory.Delete(folder, true);

        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Puts the run's folder in place of the baseline (<paramref name="keep"/>), or deletes it and leaves the earlier
    /// baseline as it was.
    /// </summary>
    public static void Finish(string shotListFolder, string newFolder, bool keep)
    {
        if (!keep)
        {
            if (Directory.Exists(newFolder))
                Directory.Delete(newFolder, true);

            return;
        }

        var baseline = Path.Combine(shotListFolder, ShotListStore.BaselineFolder);

        if (Directory.Exists(baseline))
            Directory.Delete(baseline, true);

        Directory.Move(newFolder, baseline);
    }
}
