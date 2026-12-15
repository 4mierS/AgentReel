using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glasstake.Direct;

namespace Glasstake.Editing.Shots;

/// <summary>
/// How a recording was filmed from a shot list, saved as shots.json next to its recording.json: which step plays when
/// (in recording time) and where its element was (in recording pixels). Edits anchored to steps are placed with it, so
/// they land on the same steps after a re-shoot even when steps take longer, or buttons moved.
/// </summary>
/// <param name="ShotList">The shot list's name.</param>
/// <param name="Region">The filmed screen area in physical screen pixels (left, top, width, height).</param>
/// <param name="Failure">Set when filming stopped at a failed step: which step and why, in a sentence. A failed take is
/// kept (to look at), but guides, re-shoots and publishing do not treat it as a good take.</param>
/// <param name="ShotListFolder">The full path of the shot list folder the take was filmed from (the folder the CLI or
/// MCP server was given, which may be outside the shot list store, e.g. a docs repository). Its edits.json, style.json,
/// cursor.json and brand are read from there (<see cref="FolderIn"/>). Null for takes filmed before it was recorded.</param>
public sealed record ShotTake(string ShotList, DateTime Filmed, Box Region, IReadOnlyList<TakeStep> Steps, string? Failure = null, string? ShotListFolder = null)
{
    public const string FileName = "shots.json";

    /// <summary>
    /// The folder of the take's shot list: the folder it was filmed from while that folder still exists, else the
    /// shot list of the same name in <paramref name="store"/> (default: the user's shot list store). Throws
    /// <see cref="ArgumentException"/> when the name is no valid shot list name and no folder was recorded.
    /// </summary>
    public string FolderIn(ShotListStore? store = null) =>
        ShotListFolder is { Length: > 0 } folder && Directory.Exists(folder) ? folder : (store ?? new ShotListStore()).FolderOf(ShotList);

    public TakeStep? Find(string stepId) => Steps.FirstOrDefault(f => string.Equals(f.StepId, stepId, StringComparison.Ordinal));

    /// <summary>
    /// True when a step did not play (failed, or skipped after a failure), or filming was marked failed. Takes filmed
    /// before filming stopped at failures (they played on) count as failed too when a step did not play.
    /// </summary>
    [JsonIgnore]
    public bool Failed => Failure != null || Steps.Any(a => !a.Played);

    /// <summary>
    /// The steps that did not play, in shot list order.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<TakeStep> FailedSteps => Steps.Where(w => !w.Played).ToList();

    /// <summary>
    /// The failed steps in one line each: <c>step "name" failed: Element not found</c>, <c>step "save" was not played</c>.
    /// </summary>
    public IReadOnlyList<string> DescribeFailures() => FailedSteps.Select(Describe).ToList();

    /// <summary>
    /// Why filming stopped, from the run's results: the first failed step and its error, and how many steps were not
    /// played after it. Null when every step played.
    /// </summary>
    public static string? FailureOf(IReadOnlyList<TakeStep> steps)
    {
        var failed = steps.FirstOrDefault(f => f.Status == StepStatus.Failed) ?? steps.FirstOrDefault(f => !f.Played);

        if (failed == null)
            return null;

        var rest = steps.SkipWhile(s => !ReferenceEquals(s, failed)).Skip(1).Count(c => !c.Played);
        //Errors are sentences already ("… was not found."): one full stop.
        var why = (failed.Error ?? "it did not play").TrimEnd();
        return $"Filming stopped at step \"{failed.StepId}\" ({failed.Action.ToString().ToLowerInvariant()}): {why}{(why.EndsWith('.') || why.EndsWith('!') || why.EndsWith('?') ? "" : ".")}" +
               (rest == 0 ? "" : $" {rest} later {(rest == 1 ? "step was" : "steps were")} not played.");
    }

    private static string Describe(TakeStep step) => step.Status == StepStatus.Failed
        ? $"step \"{step.StepId}\" failed: {step.Error ?? "no reason given"}"
        : $"step \"{step.StepId}\" was not played{(step.Error == null ? "" : $" ({step.Error})")}";

    public static ShotTake? Load(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ShotTake>(File.ReadAllText(path), Direct.ShotList.Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string folder)
    {
        var path = Path.Combine(folder, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Direct.ShotList.Json));
        File.Move(temp, path, true);
    }
}

/// <summary>
/// One step of a take.
/// </summary>
/// <param name="StartMs">When the step starts, in recording time.</param>
/// <param name="EndMs">When it ends (after its settle pause), in recording time.</param>
/// <param name="Element">The step's element in recording pixels, null for steps without one or when it was not found.</param>
/// <param name="Drift">How the element compares with the shot list's baseline.</param>
/// <param name="Dialog">The visible frame of the dialog the step's element is in, in recording pixels, at the moment
/// its guide screenshot shows (before a click, after anything else); null for the main window, or when the dialog was
/// not open at that moment. Guides crop the step's screenshot to it.</param>
/// <param name="Click">Where and when a click or double click step clicked (the presentable cursor ripples there); null
/// for other steps and for takes filmed before it was recorded.</param>
public sealed record TakeStep(string StepId, ShotAction Action, StepStatus Status, int StartMs, int EndMs, Box? Element = null, Drift? Drift = null, string? Caption = null, string? Error = null, Box? Dialog = null, TakeClick? Click = null)
{
    public bool Played => Status == StepStatus.Done;
}

/// <summary>
/// A click of a take step: the centre of the clicked element in recording pixels (where the guarded mouse click lands,
/// and where a pattern click is shown), and when it happened in recording time.
/// </summary>
public sealed record TakeClick(int X, int Y, int Ms);
