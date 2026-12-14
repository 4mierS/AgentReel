namespace Glasstake.Editing.Shots;

/// <summary>
/// Thrown where a take whose steps failed would be used as a good one: a re-shoot that stopped at a failed step, a
/// guide of a failed take (unless forced). The CLI turns it into exit code 2 (a person has to look), the MCP server into
/// an error result. The message lists the failed steps.
/// </summary>
public sealed class FailedTakeException(string message, ShotTake take, string? recordingId = null) : InvalidOperationException(message)
{
    public ShotTake Take { get; } = take;

    /// <summary>
    /// The failed take's recording, when it was saved.
    /// </summary>
    public string? RecordingId { get; } = recordingId;

    /// <summary>
    /// One line per step that did not play.
    /// </summary>
    public IReadOnlyList<string> Steps => Take.DescribeFailures();

    /// <summary>
    /// "&lt;what&gt;: the take of "list" has failed steps (step "a" failed: …; step "b" was not played)."
    /// </summary>
    public static string Describe(string what, ShotTake take) =>
        $"{what}: the take of \"{take.ShotList}\" has steps that did not play ({string.Join("; ", take.DescribeFailures())}).";
}
