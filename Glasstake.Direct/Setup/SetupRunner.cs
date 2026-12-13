using System.Diagnostics;
using System.IO;
using System.Text;

namespace Glasstake.Direct.Setup;

/// <summary>
/// Runs the commands of a shot list's setup (<see cref="ShotSetup.Commands"/>) before the app starts. Programs run
/// without a window and with their own stdin and output (never the MCP server's pipe); their output is kept only for
/// the error of a failed command, masked.
/// </summary>
public static class SetupRunner
{
    /// <summary>
    /// How much of a failed program's output is kept in its error.
    /// </summary>
    private const int OutputTail = 600;

    /// <summary>
    /// Runs every command in order and stops at the first failure.
    /// </summary>
    /// <param name="folder">The shot list folder: relative program paths and the default working directory.</param>
    /// <param name="clock">Milliseconds since the run started, for the results.</param>
    public static async Task<List<SetupResult>> RunAsync(IReadOnlyList<SetupCommand> commands, Secrets secrets, string? folder, Func<long> clock, CancellationToken token = default)
    {
        var results = new List<SetupResult>();

        for (var i = 0; i < commands.Count; i++)
        {
            var command = commands[i];
            var result = await RunAsync(command, command.NameAt(i), secrets, folder, clock, token);
            results.Add(result);

            if (result.Status != StepStatus.Done)
                break;
        }

        return results;
    }

    public static async Task<SetupResult> RunAsync(SetupCommand command, string id, Secrets secrets, string? folder, Func<long> clock, CancellationToken token = default)
    {
        var start = clock();
        var kind = command.Delete != null ? SetupKind.Delete : SetupKind.Run;
        var what = command.Describe();

        try
        {
            if (SetupRules.Problem(command) is { } problem)
                throw new SetupException($"The setup command {id} {problem}.");

            if (kind == SetupKind.Delete)
            {
                Delete(Environment.ExpandEnvironmentVariables(secrets.Resolve(command.Delete!)));
                return new SetupResult(id, kind, StepStatus.Done, start, clock(), what);
            }

            var exit = await StartAsync(command, secrets, folder, token);

            if (exit.Code != 0 && !command.IgnoreExitCode)
                return new SetupResult(id, kind, StepStatus.Failed, start, clock(), what, exit.Code, secrets.Mask($"Exited with code {exit.Code}." + (exit.Output.Length == 0 ? "" : " Output: " + exit.Output)));

            return new SetupResult(id, kind, StepStatus.Done, start, clock(), what, exit.Code);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException or ArgumentException)
        {
            return new SetupResult(id, kind, StepStatus.Failed, start, clock(), what, Error: secrets.Mask(ex.Message));
        }
    }

    /// <summary>
    /// Deletes a file or folder (a missing one is fine). Refuses drive roots, system and user folders.
    /// </summary>
    internal static void Delete(string path)
    {
        if (SetupRules.CannotDelete(path, SetupRules.Protected()) is { } reason)
            throw new SetupException("Not deleted: " + reason + ".");

        if (Directory.Exists(path))
            Directory.Delete(path, true);
        else if (File.Exists(path))
            File.Delete(path);
    }

    private static async Task<(int Code, string Output)> StartAsync(SetupCommand command, Secrets secrets, string? folder, CancellationToken token)
    {
        var run = secrets.Resolve(command.Run!);
        var working = command.WorkingDirectory == null ? folder : Path.Combine(folder ?? Environment.CurrentDirectory, secrets.Resolve(command.WorkingDirectory));

        //A program next to the shot list (seed.cmd) is found there; a bare name (cmd.exe) is looked up on PATH.
        if (!Path.IsPathRooted(run) && folder != null && File.Exists(Path.Combine(folder, run)))
            run = Path.Combine(folder, run);

        var info = new ProcessStartInfo(run, command.Arguments == null ? "" : secrets.Resolve(command.Arguments))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = working ?? Environment.CurrentDirectory
        };

        using var process = Process.Start(info) ?? throw new SetupException($"{command.Run} did not start.");
        process.StandardInput.Close();

        var output = new StringBuilder();
        var gate = new object();

        void Keep(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null)
                return;

            lock (gate)
            {
                output.AppendLine(e.Data);

                if (output.Length > OutputTail * 4)
                    output.Remove(0, output.Length - OutputTail * 2);
            }
        }

        process.OutputDataReceived += Keep;
        process.ErrorDataReceived += Keep;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(command.TimeoutMs);

        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(true);

                //Killing is asynchronous: wait until it is gone, so its files and working folder are free for the
                //next command (a child of it may still need a moment; Kill(true) has signalled it too).
                process.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
                //Exited meanwhile.
            }

            token.ThrowIfCancellationRequested();
            throw new TimeoutException($"{command.Run} did not finish within {command.TimeoutMs / 1000.0:0.#} s and was stopped.");
        }

        //Drains the last lines of output.
        process.WaitForExit();

        string text;

        lock (gate)
            text = output.ToString().Trim();

        return (process.ExitCode, text.Length > OutputTail ? "…" + text[^OutputTail..] : text);
    }
}
