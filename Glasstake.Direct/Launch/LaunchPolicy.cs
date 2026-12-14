using System.Text;

namespace Glasstake.Direct.Launch;

/// <summary>
/// How the app of a shot list was started.
/// </summary>
public enum LaunchMode
{
    /// <summary>Glasstake is not elevated: the app is started as a plain child process with Glasstake's token.</summary>
    Normal,

    /// <summary>Glasstake is elevated: the app got a copy of the shell's (explorer's) token, like a user's double-click.</summary>
    ShellToken,

    /// <summary>Glasstake is elevated: the app was started with the shell as its parent and inherited its token.</summary>
    ShellParent,

    /// <summary>Glasstake is elevated and no shell could be used: the app got Glasstake's own token without the
    /// administrator group and with a medium integrity label (a basic-user token).</summary>
    RestrictedToken,

    /// <summary>The app runs elevated: asked for (<see cref="AppTarget.Elevated"/>, <c>--elevated</c>,
    /// <c>GLASSTAKE_ELEVATED</c>), or no medium-integrity start worked.</summary>
    Elevated
}

/// <summary>
/// The decision before a launch, and the facts it is based on. Pure, so it is testable without Windows.
/// </summary>
public static class LaunchPolicy
{
    /// <summary>
    /// Set (to 1, true or yes) to keep apps elevated when Glasstake is; the CLI's <c>--elevated</c> sets it.
    /// </summary>
    public const string ElevatedVariable = "GLASSTAKE_ELEVATED";

    /// <summary>
    /// True when the app should be started with a medium-integrity token: Glasstake is elevated and neither the shot
    /// list (<c>app.elevated: true</c>) nor the environment asks to keep it elevated.
    /// </summary>
    public static bool ShouldLower(bool glasstakeElevated, bool? listElevated, string? variable) =>
        glasstakeElevated && listElevated != true && !IsSet(variable);

    /// <summary>
    /// True for 1, true, yes or on (any case).
    /// </summary>
    public static bool IsSet(string? value) =>
        value?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";

    /// <summary>
    /// The command line of a launch: the exe in quotes, then its arguments as written.
    /// </summary>
    public static string CommandLine(string path, string? arguments) =>
        string.IsNullOrWhiteSpace(arguments) ? $"\"{path}\"" : $"\"{path}\" {arguments}";

    /// <summary>
    /// A Unicode environment block (<c>NAME=value\0…\0\0</c>, sorted by name, ignoring case, as Windows expects):
    /// the app gets Glasstake's environment, not one made from the user's profile (setup and CI variables stay).
    /// </summary>
    public static string EnvironmentBlock(IEnumerable<KeyValuePair<string, string>> variables)
    {
        var text = new StringBuilder();

        foreach (var (name, value) in variables.Where(w => !string.IsNullOrEmpty(w.Key) && !w.Key.Contains('=', StringComparison.Ordinal) && !w.Key.Contains('\0', StringComparison.Ordinal))
                     .OrderBy(o => o.Key, StringComparer.OrdinalIgnoreCase))
            text.Append(name).Append('=').Append(value.Replace("\0", "", StringComparison.Ordinal)).Append('\0');

        //An empty block still needs two terminators.
        if (text.Length == 0)
            text.Append('\0');

        return text.Append('\0').ToString();
    }

    /// <summary>
    /// A Win32 error for a log line: "error 1314, A required privilege is not held by the client." (the system's text
    /// when given), "no Win32 error" for 0.
    /// </summary>
    public static string ErrorText(int code, string? system = null)
    {
        if (code == 0)
            return "no Win32 error";

        var text = system?.Trim();
        return string.IsNullOrEmpty(text) ? $"error {code}" : $"error {code}, {text}";
    }

    /// <summary>
    /// One way that did not work: "ShellToken: CreateProcessWithTokenW failed (error 5, Access is denied.)".
    /// </summary>
    public static string Failure(LaunchMode mode, string what, int code, string? system = null) =>
        $"{mode}: {what} ({ErrorText(code, system)})";

    /// <summary>
    /// The line for a launch that worked through a later way: which way it used and why each earlier way did not work
    /// (dogfood P26: inspect said "basic-user token" without a reason). Null when the first way worked, nothing was
    /// lowered, or the app stayed elevated (<see cref="Warning"/> covers that).
    /// </summary>
    public static string? FallbackNote(LaunchMode mode, IReadOnlyList<string> failures) =>
        failures.Count == 0 || mode is LaunchMode.Normal or LaunchMode.Elevated
            ? null
            : $"Started the app through {mode}; earlier ways did not work: {string.Join("; ", failures)}.";

    /// <summary>
    /// The warning for a run whose app stays elevated although Glasstake tried to lower it; null when nothing is wrong.
    /// </summary>
    public static string? Warning(bool lowered, LaunchMode mode, IReadOnlyList<string> failures) =>
        lowered && mode == LaunchMode.Elevated
            ? "The app runs elevated like Glasstake (its title may show \"[Administrator]\"): no medium-integrity start worked (" + string.Join("; ", failures) + ")."
            : null;
}
