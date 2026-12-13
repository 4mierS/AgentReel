using System.IO;
using System.Text.Json;
using Glasstake.Direct.Registry;
using Glasstake.Publish;

namespace Glasstake.Cli;

/// <summary>
/// glasstake approve|reject &lt;video&gt;… and glasstake status: the approval step between a re-shoot and publishing.
/// The state is glasstake.state.json next to the registry (or --state). Schema and flow: docs/approval.md.
/// </summary>
internal static class ApprovalCommand
{
    public const string Usage = """
        glasstake approve <video>... [options]
        glasstake reject <video>... [options]
        glasstake status [<registry>] [options]

        Every version that "glasstake check --reshoot" makes waits for approval in glasstake.state.json next to the
        registry. Review it first: Studio's review window (the command is in the state and in "status"), or the MP4 and
        guide in the check folder. "approve" lets "glasstake publish" publish it; "reject" keeps it out for good (the
        next re-shoot makes a new version). "status" lists every video with its check result and approval.

        Options:
          --registry <path>    approve/reject: the registry (file or folder; default: the current folder).
          --state <file>       The approval state (default: glasstake.state.json next to the registry).
          --note <text>        approve/reject: why (shown in status and kept in the state).
          --by <name>          approve/reject: who decides (default: GLASSTAKE_APPROVER, GITHUB_ACTOR or the user name).
          --accept-privacy     approve: Privacy Shield found something (or could not scan) and you looked: publish anyway.
          --check <folder>     status: the check run whose results to show (default: the newest in glasstake-runs).

        Exit codes: approve/reject 0 done, 1 error. status: 0 nothing waits for a person, 2 something does, 3 a video
        with "blockRelease" does (the release should wait), 1 error.
        """;

    public static int Run(string command, string[] args)
    {
        try
        {
            if (args.Any(a => a is "-h" or "--help"))
            {
                Console.WriteLine(Usage);
                return Program.Ok;
            }

            var options = ApprovalOptions.Parse(command, args);
            return command == "status" ? Status(options) : Decide(command, options, DateTime.Now);
        }
        catch (Exception ex) when (ex is ApprovalException or ArgumentException or RegistryException or FileNotFoundException or IOException or JsonException)
        {
            Console.Error.WriteLine($"glasstake {command}: {ex.Message}");
            return Program.Error;
        }
    }

    private static int Decide(string command, ApprovalOptions options, DateTime now)
    {
        if (options.Videos.Count == 0)
            throw new ArgumentException($"Name the video to {command}: glasstake {command} <video id>.");

        var registry = VideoRegistry.Load(options.Registry ?? Directory.GetCurrentDirectory());
        var path = StatePath(registry, options.State);
        var state = ApprovalFile.Load(path);
        var by = options.By ?? Approvals.CurrentUser();

        foreach (var id in options.Videos)
        {
            if (!registry.Videos.Any(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"The registry has no video '{id}'.");

            state = command == "approve"
                ? Approvals.Approve(state, id, by, now, options.Note, options.AcceptPrivacy)
                : Approvals.Reject(state, id, by, now, options.Note);

            var entry = state[id]!;
            Console.WriteLine($"{entry.Id}: {entry.Describe()} (version '{entry.Version}').");
        }

        state.Save(path);
        Console.WriteLine(command == "approve" ? "Publish it with: glasstake publish" : $"State: {path}");
        return Program.Ok;
    }

    private static int Status(ApprovalOptions options)
    {
        var registry = VideoRegistry.Load(options.Registry ?? Directory.GetCurrentDirectory());
        var state = ApprovalFile.Load(StatePath(registry, options.State));
        var check = options.Check != null ? Path.GetFullPath(options.Check) : PublishPlanner.LatestCheck(Path.Combine(registry.Folder, Program.CheckRunsFolder));
        var items = Approvals.Release(registry, state, check);

        if (check != null)
            Console.WriteLine($"Check: {check}");

        foreach (var item in items)
        {
            Console.WriteLine($"  {item.Id}: {item.Describe()}{(item.Blocks ? " (blocks release)" : "")}");

            if (item.Entry is { State: ApprovalState.Pending } entry)
            {
                if (entry.Review.Studio != null)
                    Console.WriteLine("    Review: " + entry.Review.Studio);

                if (entry.Export != null)
                    Console.WriteLine("    Video:  " + entry.Export);

                if (entry.Guide != null)
                    Console.WriteLine("    Guide:  " + entry.Guide);

                Console.WriteLine("    Privacy: " + entry.Privacy);
            }
        }

        Program.Summary(Approvals.ToMarkdown(items));
        return Approvals.ExitCode(items);
    }

    /// <summary>
    /// --state, else glasstake.state.json next to the registry.
    /// </summary>
    internal static string StatePath(VideoRegistry registry, string? state) => state != null ? Path.GetFullPath(state) : ApprovalFile.DefaultPath(registry);
}

internal sealed record ApprovalOptions(string? Registry, string? State, string? Note, string? By, bool AcceptPrivacy, string? Check)
{
    public IReadOnlyList<string> Videos { get; init; } = [];

    /// <summary>
    /// approve/reject take video ids as plain arguments; status takes the registry as its first plain argument.
    /// </summary>
    public static ApprovalOptions Parse(string command, string[] args)
    {
        var options = new ApprovalOptions(null, null, null, null, false, null);

        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (command == "status")
                    options = options.Registry == null ? options with { Registry = args[i] } : throw new ArgumentException($"status takes one registry, not also '{args[i]}'.");
                else
                    options = options with { Videos = [.. options.Videos, args[i]] };

                continue;
            }

            if (args[i] == "--accept-privacy")
            {
                options = command == "approve" ? options with { AcceptPrivacy = true } : throw new ArgumentException("--accept-privacy belongs to approve.");
                continue;
            }

            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{args[i]} needs a value.");

            options = (args[i], command) switch
            {
                ("--registry", _) => options with { Registry = value },
                ("--state", _) => options with { State = value },
                ("--note", not "status") => options with { Note = value },
                ("--by", not "status") => options with { By = value },
                ("--check", "status") => options with { Check = value },
                _ => throw new ArgumentException($"Unknown option '{args[i]}' for {command}.")
            };

            i++;
        }

        return options;
    }
}
