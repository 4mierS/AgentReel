using System.IO;
using System.Text.Json.Serialization;

namespace Glasstake.Direct.Setup;

/// <summary>
/// Brings the app into a known state before step 1, so a re-shoot in a pipeline sees the same app as the baseline did.
/// Nothing of it is filmed or part of the guide. <see cref="Commands"/> run first, before the app starts (reset a data
/// folder, seed a database, delete settings); then <see cref="Steps"/> play like shot steps (sign in a test account).
/// When the shot list launches the app and the setup steps do not, the app is started for the setup steps and the
/// shot list's launch step then only starts filming.
/// </summary>
/// <param name="Commands">Process commands or deletions, in order.</param>
/// <param name="Steps">Shot steps played before step 1; their ids must differ from the shot list's.</param>
public sealed record ShotSetup(IReadOnlyList<SetupCommand>? Commands = null, IReadOnlyList<ShotStep>? Steps = null)
{
    [JsonIgnore]
    public bool IsEmpty => (Commands == null || Commands.Count == 0) && (Steps == null || Steps.Count == 0);
}

/// <summary>
/// One setup command: either <see cref="Run"/> a program or <see cref="Delete"/> a file or folder. Paths and arguments
/// may reference secrets as <c>${env:NAME}</c>; <see cref="Delete"/> also expands <c>%APPDATA%</c>-style variables.
/// The program's own environment is inherited, so a script can read its secrets itself.
/// </summary>
/// <param name="Id">Optional name in results; else "command 1", "command 2"….</param>
/// <param name="Run">Program to start (a path relative to the shot list folder, or a name on PATH such as cmd.exe).</param>
/// <param name="Arguments">Its command line.</param>
/// <param name="WorkingDirectory">Where it runs; default the shot list folder.</param>
/// <param name="Delete">A file or folder to delete (absolute after expansion); a missing one is fine.</param>
/// <param name="TimeoutMs">How long <see cref="Run"/> may take before it is stopped and the setup fails.</param>
/// <param name="IgnoreExitCode">Accept a non-zero exit code.</param>
public sealed record SetupCommand(string? Id = null, string? Run = null, string? Arguments = null, string? WorkingDirectory = null, string? Delete = null, int TimeoutMs = 60_000, bool IgnoreExitCode = false)
{
    public const int MaxTimeoutMs = 600_000;

    /// <summary>
    /// The command as written (secret references stay references), for results and logs.
    /// </summary>
    public string Describe() => Delete != null ? $"delete {Delete}" : string.IsNullOrWhiteSpace(Arguments) ? $"run {Run}" : $"run {Run} {Arguments}";

    public string NameAt(int index) => string.IsNullOrWhiteSpace(Id) ? $"command {index + 1}" : Id;
}

/// <summary>
/// The client area the app window gets before the shot list plays, in physical pixels, and the screen scale it was
/// taken at. The baseline run records it; later runs resize the window to it so step frames compare pixel for pixel.
/// </summary>
/// <param name="Width">Client width in pixels.</param>
/// <param name="Height">Client height in pixels.</param>
/// <param name="Dpi">Screen DPI of the window (96 = 100 %); null when unknown.</param>
public sealed record WindowSize(int Width, int Height, int? Dpi = null)
{
    public const int Max = 16_384;

    public override string ToString() => Dpi == null ? $"{Width}×{Height}" : $"{Width}×{Height} at {Dpi * 100 / 96} %";
}

public enum SetupKind
{
    Run,
    Delete,
    Step
}

/// <summary>
/// How one setup command or step went. Texts are masked: no secret value ever appears here.
/// </summary>
/// <param name="What">The command as written, or the step in plain words.</param>
/// <param name="Error">Why it failed (masked; the tail of the program's output for a failed command).</param>
public sealed record SetupResult(string Id, SetupKind Kind, StepStatus Status, long StartMs, long EndMs, string What, int? ExitCode = null, string? Error = null);

/// <summary>
/// Checks of setup commands that need no desktop.
/// </summary>
public static class SetupRules
{
    /// <summary>
    /// Null when the command is complete; else what is wrong with it.
    /// </summary>
    public static string? Problem(SetupCommand command)
    {
        var run = !string.IsNullOrWhiteSpace(command.Run);
        var delete = !string.IsNullOrWhiteSpace(command.Delete);

        if (run == delete)
            return "needs either \"run\" (a program) or \"delete\" (a path), not both";

        if (delete && (command.Arguments != null || command.WorkingDirectory != null))
            return "a delete command takes no arguments or working directory";

        if (command.TimeoutMs is <= 0 or > SetupCommand.MaxTimeoutMs)
            return $"timeoutMs must be between 1 and {SetupCommand.MaxTimeoutMs}";

        return new[] { command.Run, command.Arguments, command.WorkingDirectory, command.Delete }.Select(Secrets.Malformed).FirstOrDefault(f => f != null);
    }

    /// <summary>
    /// Folders a setup may never delete, nor anything above them: drive roots, the user profile and the system's own
    /// folders. Deleting <c>%APPDATA%\Invoices</c> is fine; <c>%APPDATA%</c> is not.
    /// </summary>
    public static IReadOnlyList<string> Protected()
    {
        var folders = new[]
        {
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos
        };

        return folders.Select(Environment.GetFolderPath).Append(Path.GetTempPath()).Where(w => !string.IsNullOrEmpty(w)).ToList();
    }

    /// <summary>
    /// Null when <paramref name="path"/> may be deleted; else why not. The path must be absolute, not a drive root, and
    /// neither one of <paramref name="protectedFolders"/> nor a folder that contains one.
    /// </summary>
    public static string? CannotDelete(string path, IReadOnlyList<string> protectedFolders)
    {
        if (!Path.IsPathFullyQualified(path))
            return "the path to delete must be absolute (use %APPDATA%\\… or %LOCALAPPDATA%\\…)";

        var full = Trim(Path.GetFullPath(path));

        if (Path.GetPathRoot(Path.GetFullPath(path)) is { Length: > 0 } root && string.Equals(Trim(root), full, StringComparison.OrdinalIgnoreCase))
            return "a drive root cannot be deleted";

        foreach (var folder in protectedFolders.Select(s => Trim(Path.GetFullPath(s))))
        {
            if (string.Equals(folder, full, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return $"{path} is (or contains) a system or user folder; delete the app's own folder inside it instead";
        }

        return null;
    }

    //"C:\" → "C:", "C:\Data\" → "C:\Data"; "/" stays.
    private static string Trim(string path) => path.Length > 1 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;

    /// <summary>
    /// Words in an element's name or automation id that mark a field for secrets: typing a literal into it from a
    /// shot list would store the secret in the file.
    /// </summary>
    private static readonly HashSet<string> SecretWords = new(StringComparer.OrdinalIgnoreCase) { "password", "passwort", "kennwort", "passphrase", "pwd", "secret", "token", "apikey", "pin" };

    /// <summary>
    /// True when a setup step types plain text (no <c>${env:…}</c>) into a field that looks like a password box.
    /// </summary>
    public static bool TypesLiteralSecret(ShotStep step)
    {
        if (step.Action != ShotAction.Type || step.Target == null || string.IsNullOrEmpty(step.Text) || Secrets.HasReference(step.Text))
            return false;

        var words = Words(step.Target.AutomationId).Concat(Words(step.Target.Name)).ToList();
        return words.Any(SecretWords.Contains) || words.Zip(words.Skip(1)).Any(a => SecretWords.Contains(a.First + a.Second));
    }

    /// <summary>
    /// "PasswordBox" → password, box; "api_key" → api, key; "PIN:" → pin.
    /// </summary>
    internal static IEnumerable<string> Words(string? text)
    {
        if (string.IsNullOrEmpty(text))
            yield break;

        var word = new System.Text.StringBuilder();

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var boundary = !char.IsLetterOrDigit(c) || (word.Length > 0 && char.IsUpper(c) && char.IsLower(text[i - 1]));

            if (boundary && word.Length > 0)
            {
                yield return word.ToString().ToLowerInvariant();
                word.Clear();
            }

            if (char.IsLetterOrDigit(c))
                word.Append(c);
        }

        if (word.Length > 0)
            yield return word.ToString().ToLowerInvariant();
    }
}
