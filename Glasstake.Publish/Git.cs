using System.Diagnostics;
using System.Text;

namespace Glasstake.Publish;

/// <summary>
/// Runs the git command line in one folder. Arguments are passed one by one (no shell, no quoting). Extra
/// configuration (a token header) goes through GIT_CONFIG_* variables, so it never shows on a command line or in a
/// file.
/// </summary>
internal sealed class Git(string folder, IReadOnlyDictionary<string, string>? config = null)
{
    public string Folder { get; } = folder;

    public sealed record Output(int ExitCode, string Text, string Error)
    {
        public bool Ok => ExitCode == 0;
    }

    public Git In(string other) => new(other, config);

    public async Task<Output> TryAsync(params string[] args) => await TryAsync(args, CancellationToken.None);

    public async Task<Output> TryAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = Folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
            info.ArgumentList.Add(arg);

        //Never wait for a password prompt in CI; fail instead.
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GCM_INTERACTIVE"] = "never";

        if (config is { Count: > 0 })
        {
            var i = 0;

            foreach (var (key, value) in config)
            {
                info.Environment[$"GIT_CONFIG_KEY_{i}"] = key;
                info.Environment[$"GIT_CONFIG_VALUE_{i}"] = value;
                i++;
            }

            info.Environment["GIT_CONFIG_COUNT"] = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        Process process;

        try
        {
            process = Process.Start(info) ?? throw new PublishException("git could not be started.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new PublishException("git is not installed or not on PATH: " + ex.Message);
        }

        using (process)
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            return new Output(process.ExitCode, (await output).TrimEnd('\r', '\n'), (await error).Trim());
        }
    }

    /// <summary>
    /// Runs git and returns its output; throws with git's message when it fails.
    /// </summary>
    public async Task<string> RunAsync(params string[] args)
    {
        var result = await TryAsync(args, CancellationToken.None);

        if (!result.Ok)
            throw new PublishException($"git {args[0]} failed: {Redact(string.IsNullOrEmpty(result.Error) ? result.Text : result.Error)}");

        return result.Text;
    }

    /// <summary>
    /// Removes anything that looks like credentials from git's messages (user:token@host in URLs).
    /// </summary>
    internal static string Redact(string message) =>
        System.Text.RegularExpressions.Regex.Replace(message, @"(?<=://)[^/@\s]+@", "***@");
}

/// <summary>
/// Publishing failed for a reason the user can fix (no git, not a git repository, push rejected, API error).
/// </summary>
public sealed class PublishException(string message, Exception? inner = null) : Exception(message, inner);
