using System.Globalization;
using System.IO;
using Glasstake.Direct.Inspect;

namespace Glasstake.Cli;

/// <summary>
/// glasstake inspect: prints an app's UI Automation tree exactly as Glasstake's matcher sees it, with a suggested
/// locator per element, so locators for a real app are not guesswork (dogfood P3). The same report as MCP inspect_app.
/// </summary>
internal static class InspectCommand
{
    public const string Usage = """
        glasstake inspect <exe> [--args <arguments>] [options]
        glasstake inspect --attach <process id | process name | window title> [options]

        Launches the app (or attaches to a running one), optionally clicks through a path first, and prints every
        element of its windows the way a shot list run sees them: control type, "name", #automationId, .class,
        [x,y w×h] relative to its window, indented by its place in the tree, and → the locator to write in the shot
        list. Notes (!) warn about duplicated or empty names and ids, ids that are only positions, locators that would
        pick another element, and disabled or offscreen elements. Windows other than the main window (dialogs) put
        their title into the locator's "window".

        Options:
          --args <arguments>   The app's command line.
          --attach <what>      Inspect a running app instead of launching one (left open afterwards).
          --click <path>       Click through this path first, like "View>Word wrap" or "Tools>Options…" (segments are
                               names, menu items first; "#Id" is an automation id). Repeat for more paths.
          --depth <n>          Show only n levels below each window (default: all).
          --json               Write JSON instead of text (the same fields, plus each element's full path).
          --out <file>         Write the report to a file instead of the console.
          --keep-open          Leave a launched app running.

        Exit codes: 0 printed, 1 the app did not start, a click path was not found, or no element was there.
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "-h" or "--help"))
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? Program.Error : Program.Ok;
        }

        var (request, json, output, keepOpen) = Parse(args);
        InspectReport report;

        try
        {
            report = await AppInspector.RunAsync(request, keepOpen);
        }
        catch (TimeoutException ex)
        {
            Console.Error.WriteLine("glasstake inspect: " + ex.Message);
            return Program.Error;
        }

        var text = json ? InspectFormat.ToJson(report) : InspectFormat.ToText(report);

        if (output != null)
        {
            File.WriteAllText(output, text);
            Console.WriteLine($"Wrote {report.Elements.Count} elements of process {report.ProcessId} to {output}.");
        }
        else
        {
            Console.Write(text);
        }

        return Program.Ok;
    }

    internal static (InspectRequest Request, bool Json, string? Output, bool KeepOpen) Parse(string[] args)
    {
        string? app = null, arguments = null, attach = null, output = null;
        int? depth = null;
        var clicks = new List<string>();
        bool json = false, keepOpen = false;

        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");

            switch (args[i])
            {
                case "--args": arguments = Value(); break;
                case "--attach": attach = Value(); break;
                case "--click": clicks.Add(Value()); break;
                case "--json": json = true; break;
                case "--keep-open": keepOpen = true; break;
                case "--out": output = Path.GetFullPath(Value()); break;
                case "--depth":
                    var text = Value();
                    depth = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException($"--depth needs a number of levels (0 or more), not '{text}'.");
                    break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException($"Unknown option '{args[i]}' (see glasstake inspect --help).");

                    if (app != null)
                        throw new ArgumentException($"Only one app can be inspected ('{app}' and '{args[i]}'); put its arguments into --args.");

                    app = args[i];
                    break;
            }
        }

        if ((app == null) == (attach == null))
            throw new ArgumentException("Give either the app to launch (glasstake inspect <exe>) or --attach <process>.");

        if (attach != null && arguments != null)
            throw new ArgumentException("--args belongs to a launched app, not to --attach.");

        foreach (var click in clicks)
            Inspector.ParsePath(click);

        return (new InspectRequest(app, arguments, attach, clicks, depth), json, output, keepOpen);
    }
}
