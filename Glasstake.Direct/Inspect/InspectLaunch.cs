using Glasstake.Direct.Launch;

namespace Glasstake.Direct.Inspect;

/// <summary>
/// The report line on how <c>glasstake inspect</c> / MCP <c>inspect_app</c> started the app (dogfood P17, F31): through
/// <see cref="AppLauncher"/> like a shot list run, so a dump taken from an elevated console matches what the player
/// sees. Pure, so it is testable without Windows.
/// </summary>
public static class InspectLaunch
{
    /// <param name="fallback">AppLauncher's line on the earlier ways that did not work (<see cref="LaunchedApp.FallbackNote"/>),
    /// so the dump says why, for example, the basic-user token was used instead of the shell's (dogfood P26).</param>
    public static string Describe(LaunchMode mode, IntegrityLevel? integrity, string? warning, string? fallback = null)
    {
        var level = integrity == null ? "" : $", {integrity} integrity";

        var text = mode switch
        {
            LaunchMode.Normal => $"Launched as a child of Glasstake (not elevated{level}), as a shot list run starts it.",
            LaunchMode.ShellToken => $"Launched with the shell's token (as a user would{level}), as a shot list run starts it.",
            LaunchMode.ShellParent => $"Launched with the shell as its parent (as a user would{level}), as a shot list run starts it.",
            LaunchMode.RestrictedToken => $"Launched with a basic-user token (administrators denied{level}), as a shot list run starts it.",
            _ => $"Launched elevated like Glasstake{level}: titles may show \"[Administrator]\" and the app may behave differently than for a user."
        };

        if (fallback != null)
            text = $"{text} {fallback}";

        return warning == null ? text : $"{text} {warning}";
    }

    /// <summary>
    /// True when the note says the app runs elevated (both the elevated line and AppLauncher's warning name
    /// "[Administrator]"): the text report marks it with "!".
    /// </summary>
    public static bool IsWarning(string note) => note.Contains("[Administrator]", StringComparison.Ordinal);
}
