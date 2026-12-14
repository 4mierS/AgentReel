using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Glasstake.Direct;
using Glasstake.Direct.Inspect;
using Glasstake.Direct.Setup;
using Glasstake.Direct.Visual;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Glasstake.Mcp;

/// <summary>
/// Shot lists: the agent writes a walkthrough of a Windows app as steps on UI elements, plays it, and checks it again
/// on a newer build of the app to see what drifted. This is the base for videos that are re-shot automatically when the
/// app changes.
/// TODO(recording): run_shot_list with record=true starts the capture service in IShotHooks.OnRunStart on the app's main
/// window and stores ShotRun.Timeline (step id → time range) with the recording; edits then anchor to step ids instead
/// of milliseconds and are re-placed after a re-shoot. Waits for the new recording model (step 1 of the plan).
/// </summary>
[McpServerToolType]
public sealed class DirectTools(ILogger<DirectTools> logger)
{
    private readonly ShotListStore _store = new();

    [McpServerTool(Name = "inspect_app", ReadOnly = true), Description("Lists the UI elements of a Windows app exactly as Glasstake's shot list matcher sees them (UI Automation, same windows and providers as a run): control type, \"name\", #automationId, .class and [x,y w×h] in its window, indented by tree depth, each with → the locator to write in a shot list step and ! notes (duplicated or empty names/ids, positional ids, a locator that would pick another element, disabled, offscreen). Grouped by window; locators of dialogs name their window. Attach to a running app (windowTitle or processId) or launch one (path); a launched app is started like a shot list run starts it (medium integrity also when Glasstake runs elevated, so no \"[Administrator]\" titles), and the report says how. click opens menus or dialogs first, like \"View>Word wrap\" – only windows open at the end are listed. The same report as the CLI's glasstake inspect.")]
    public async Task<string> InspectApp(
        [Description("Part of the app's window title, like \"Invoices\", or its process name. Either this, processId or path.")] string? windowTitle = null,
        [Description("Process id of the app.")] int? processId = null,
        [Description("An app to launch instead (full path of the exe); it stays open afterwards so you can draft against it.")] string? path = null,
        [Description("Command line of the launched app.")] string? arguments = null,
        [Description("Click paths played first, in order, like [\"File>Export…\"] or [\"Tools>Options…\"]: segments are element names (menu items first), \"#Id\" an automation id.")] string[]? click = null,
        [Description("Show only this many levels below each window.")] int? depth = null,
        [Description("Answer as JSON (all fields, full ancestor paths) instead of text.")] bool json = false,
        [Description("At most this many element lines (text only).")] int maxLines = 300,
        [Description("Also suggest element masks for visual drift: shown values that look like they change between runs or machines (clocks, dates, numbers with units like KB/s, MIPS or %, CPU and Windows build lines), each as a shot list \"masks\" entry {\"element\":{…},\"padding\":0,\"name\":…}. Values of option lists and combo boxes (fixed choices like \"256 KB\") and labels and version strings are left out; labels whose text follows a value next to them (\"Password Quality: Excellent\") and progress bars come as optional suggestions. Show them to the user to confirm before adding any (with the \"step\" that shows the element) via save_shot_list or check_drift.")] bool masks = false,
        [Description("Keep a launched app elevated when Glasstake runs elevated (like a shot list's app.elevated). Default: GLASSTAKE_ELEVATED, else started at medium integrity as a user would.")] bool? elevated = null,
        CancellationToken cancellationToken = default)
    {
        string? attach = processId?.ToString(CultureInfo.InvariantCulture) ?? (string.IsNullOrWhiteSpace(windowTitle) ? null : windowTitle);

        if ((attach == null) == string.IsNullOrWhiteSpace(path))
            throw new McpException("Give windowTitle or processId of a running app, or the path of an app to launch.");

        if (depth is < 0)
            throw new McpException("depth must be 0 or more.");

        InspectReport report;

        try
        {
            report = await AppInspector.RunAsync(new InspectRequest(path, arguments, attach, click, depth, Masks: masks, Elevated: elevated), keepOpen: true, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or TimeoutException)
        {
            throw new McpException(ex.Message);
        }

        logger.LogInformation("Inspected process {Id}: {Count} elements", report.ProcessId, report.Total);
        return json ? InspectFormat.ToJson(report) : InspectFormat.ToText(report, Math.Clamp(maxLines, 20, 4000));
    }

    [McpServerTool(Name = "save_shot_list"), Description("Saves a shot list: a walkthrough of a Windows app as steps on UI elements, so it can be played, filmed and re-shot when the app changes. JSON shape: {\"name\":\"export-pdf\",\"description\":\"…\",\"app\":{\"path\":\"C:\\\\…\\\\App.exe\",\"arguments\":\"\",\"windowTitle\":\"Invoices\"},\"steps\":[{\"id\":\"open\",\"action\":\"launch\"},{\"id\":\"export\",\"action\":\"click\",\"target\":{\"automationId\":\"ExportButton\",\"controlType\":\"Button\"},\"caption\":\"Click Export…\",\"expect\":{\"windowTitle\":\"Export\"}},{\"id\":\"format\",\"action\":\"select\",\"target\":{\"automationId\":\"FormatBox\"},\"text\":\"PDF\"},{\"id\":\"name\",\"action\":\"type\",\"target\":{\"name\":\"File name\",\"controlType\":\"Edit\"},\"text\":\"invoice\"},{\"id\":\"save\",\"action\":\"click\",\"target\":{\"name\":\"Save\",\"controlType\":\"Button\",\"window\":\"Export\"}}]}. Actions: launch, click, doubleClick, type, keys (\"Ctrl+S\"), select, waitFor, scroll, pause (ms), close. Step ids must be unique and stay the same when you reword a step: video edits are anchored to them. Without a launch step, app.windowTitle names the running window to attach to. Optional \"setup\" brings the app into a known state before step 1 and is not filmed: {\"commands\":[{\"delete\":\"%APPDATA%\\\\Invoices\"},{\"run\":\"cmd.exe\",\"arguments\":\"/c seed.cmd\",\"timeoutMs\":60000}],\"steps\":[{\"id\":\"sign-in-user\",\"action\":\"type\",\"target\":{\"automationId\":\"UserBox\"},\"text\":\"${env:APP_TEST_USER}\"},{\"id\":\"sign-in-password\",\"action\":\"type\",\"target\":{\"automationId\":\"PasswordBox\"},\"text\":\"${env:APP_TEST_PASSWORD}\"}]} – commands run before the app starts (relative paths from the shot list folder), setup steps after it started. Secrets only as ${env:NAME} references, never the value; they are masked in results. Optional \"window\":{\"width\":1280,\"height\":800} is the client size the app window gets before step 1; a baseline run records it by itself. Saving keeps the baseline of steps whose target did not change; then run_shot_list with baseline=true.")]
    public string SaveShotList(
        [Description("The shot list as JSON (see the tool description).")] string shotList,
        [Description("Name (a plain folder name like \"export-pdf\"); overrides the name in the JSON.")] string? name = null)
    {
        ShotList list;

        try
        {
            list = ShotList.FromJson(shotList);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            throw new McpException("The shot list is not valid: " + ex.Message);
        }

        if (!string.IsNullOrWhiteSpace(name))
            list = list with { Name = name.Trim() };

        string folder;

        try
        {
            folder = _store.FolderOf(list.Name);
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }

        //Steps the agent only reworded keep their baseline, so a re-save does not force a new baseline run.
        var kept = _store.SaveKeepingBaselines(list);
        logger.LogInformation("Shot list {Name} saved: {Count} steps, {Kept} baselines kept", list.Name, list.Steps.Count, kept);

        return $"Saved \"{list.Name}\" with {list.Steps.Count} steps to {folder}." +
               (kept > 0 ? $" Kept the baseline of {kept} unchanged steps." : "") +
               " Next: run_shot_list with baseline=true to play it once and record where every element is.";
    }

    [McpServerTool(Name = "list_shot_lists", ReadOnly = true), Description("Lists the saved shot lists with their step count and whether they have a baseline.")]
    public string ListShotLists()
    {
        var names = _store.List();

        if (names.Count == 0)
            return $"No shot lists yet (folder: {_store.Root}).";

        var text = new StringBuilder();

        foreach (var name in names)
        {
            try
            {
                var list = _store.Load(name);
                var baseline = list.Steps.Count(c => c.Target?.Snapshot != null);
                var targets = list.Steps.Count(c => c.Target != null);
                text.AppendLine(CultureInfo.InvariantCulture, $"{name}: {list.Steps.Count} steps, baseline {baseline}/{targets}{(list.Description == null ? "" : " – " + list.Description)}");
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
            {
                text.AppendLine($"{name}: unreadable ({ex.Message})");
            }
        }

        return text.ToString();
    }

    [McpServerTool(Name = "run_shot_list"), Description("Plays a saved shot list against the app (no recording yet): launches or attaches to it, performs every step through UI Automation and reports per step: done/failed, how the element was matched, drift against the baseline, and timing. With baseline=true it also records where each element is and saves a crop of it as the baseline that check_drift compares with – do this once the steps play cleanly. Real mouse/keyboard input is only used when no automation pattern fits, and only on the app's own windows.")]
    public async Task<string> RunShotList(
        [Description("Shot list name.")] string name,
        [Description("Store the found elements as the new baseline.")] bool baseline = false,
        [Description("Pause after each step in milliseconds.")] int stepDelayMs = 300,
        [Description("Leave the app open at the end (when the run launched it).")] bool keepAppOpen = false,
        [Description("Resize the app window to the shot list's window size (recorded by the baseline) before step 1, so frames compare with the baseline. A baseline run records the size the window has.")] bool fitWindow = true,
        CancellationToken cancellationToken = default)
    {
        var list = Load(name);
        var (relative, runFolder) = _store.NewRunFolder(list.Name);
        //A baseline is recorded next to the current one first, which stays when this run records nothing.
        var cropFolder = baseline ? BaselineCoverage.NewFolder(_store.FolderOf(list.Name)) : runFolder;

        //A baseline also keeps one frame of the window per step (baseline/steps/), for check_drift's visual compare.
        var player = new ShotPlayer(new ShotRunOptions { StepDelayMs = Math.Clamp(stepDelayMs, 0, 5000), CropFolder = cropFolder, CloseAppAtEnd = !keepAppOpen, ShotListFolder = baseline ? null : _store.FolderOf(list.Name), StepFramesFolder = baseline ? cropFolder : null, FitWindow = fitWindow });
        var run = await player.RunAsync(list, token: cancellationToken);

        var coverage = baseline ? BaselineCoverage.Of(list, run) : null;

        if (coverage != null)
        {
            BaselineCoverage.Finish(_store.FolderOf(list.Name), cropFolder, keep: !coverage.None);

            if (!coverage.None)
                _store.Save(ShotAuthor.WithBaseline(list, run, ShotListStore.BaselineFolder));

            Directory.Delete(runFolder, true);
        }
        else
        {
            File.WriteAllText(Path.Combine(runFolder, "run.json"), JsonSerializer.Serialize(run, ShotList.Json));
        }

        logger.LogInformation("Shot list {Name} played: {Done}/{Count} steps in {Ms} ms{Baseline}", list.Name, run.Steps.Count(c => c.Status == StepStatus.Done), run.Steps.Count, run.DurationMs, baseline ? " (baseline)" : "");

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"\"{list.Name}\": {(run.Succeeded ? "all steps played" : "stopped at a failed step")} in {run.DurationMs / 1000.0:0.0} s.");

        if (coverage != null)
            text.Append(' ').Append(coverage.Describe()).Append(coverage.None ? "" : " check_drift compares new builds with it.");
        else
            text.Append(CultureInfo.InvariantCulture, $" Crops in {Path.Combine(_store.FolderOf(list.Name), relative)}.");

        if (run.Warning != null)
            text.Append("\n⚠ ").Append(run.Warning);

        AppendSetupAndWindow(text, run, baseline);

        foreach (var step in run.Steps)
            text.Append('\n').Append(Line(step));

        return text.ToString();
    }

    [McpServerTool(Name = "check_drift"), Description("Plays a shot list against the current build of the app and compares every step's element with the baseline: unchanged, moved (same element, new place), changed (renamed, only found by a similar name, or only found by its baseline picture when UI Automation lost it – captions may be wrong), missing. With visual=true (default) it also compares a frame of the window after every step with the baseline's frame: a new icon, color or text makes the step 'changed' even when its element is found where it was; masks hide parts that always differ (clock, user name). Keeps going after failures so every step gets a status. Returns the report, an image with baseline and current crops side by side, and the diff pictures of the first visually changed steps (baseline left, changes in magenta right); drift.json/drift.html/visual.json are saved in the shot list's runs folder. Unchanged and moved steps can be re-shot as is; changed and missing ones need the user's review.")]
    public async Task<IEnumerable<ContentBlock>> CheckDrift(
        [Description("Shot list name. It needs a baseline (run_shot_list with baseline=true).")] string name,
        [Description("Pause after each step in milliseconds.")] int stepDelayMs = 200,
        [Description("Leave the app open at the end (when the run launched it).")] bool keepAppOpen = false,
        [Description("Also compare how every step looks (a window frame per step) with the baseline's frames. Needs a baseline taken with step frames (run_shot_list with baseline=true).")] bool visual = true,
        [Description("Visual threshold in percent: a step looks changed when this share of the pixels in some 16×16 px area differs (beyond anti-aliasing noise). Lower = stricter.")] double visualThreshold = 3,
        [Description("Parts of the window to ignore, as JSON: [{\"x\":1200,\"y\":8,\"width\":90,\"height\":20,\"name\":\"clock\"}] in window pixels from the top-left corner; or by element, which follows layout moves: [{\"element\":{\"controlType\":\"List\",\"automationId\":\"files\"},\"padding\":2}] (same shape as a step target; negative padding masks only the inside). Add \"step\":\"<step id>\" to mask only that step's frame. The shot list's own masks always apply.")] string? masks = null,
        [Description("Resize the app window to the baseline's window size before step 1 (needed when this screen differs from the baseline's, or frames show as size changes).")] bool fitWindow = true,
        CancellationToken cancellationToken = default)
    {
        var list = Load(name);

        if (!list.Steps.Any(a => a.Target?.Snapshot != null))
            throw new McpException($"\"{list.Name}\" has no baseline yet. Run run_shot_list with baseline=true on the build to compare against.");

        var options = visual ? VisualOptionsOf(visualThreshold, masks) : null;

        //Element masks are located while the app plays; the shot list's masks apply as well.
        if (options != null)
        {
            options = options with { Masks = (list.Masks ?? []).Concat(options.Masks).Distinct().ToList() };
            list = list with { Masks = options.Masks };
        }

        var baselineFolder = Path.Combine(_store.FolderOf(list.Name), ShotListStore.BaselineFolder);
        var compareLooks = options != null && StepFrames.Exist(baselineFolder);

        var (relative, runFolder) = _store.NewRunFolder(list.Name);
        var player = new ShotPlayer(new ShotRunOptions { StepDelayMs = Math.Clamp(stepDelayMs, 0, 5000), CropFolder = runFolder, CloseAppAtEnd = !keepAppOpen, ContinueOnError = true, ShotListFolder = _store.FolderOf(list.Name), StepFramesFolder = compareLooks ? runFolder : null, FitWindow = fitWindow });
        var run = await player.RunAsync(list, token: cancellationToken);

        var looks = compareLooks ? VisualDrift.Check(baselineFolder, runFolder, options, list.Steps.Select(s => s.Id)) : null;
        var report = DriftReport.Build(list, run, relative, looks);
        report.Save(runFolder, _store.FolderOf(list.Name));
        File.WriteAllText(Path.Combine(runFolder, "run.json"), JsonSerializer.Serialize(run, ShotList.Json));

        logger.LogInformation("Drift check of {Name}: {Summary}", list.Name, report.Summary);

        var text = new StringBuilder();
        text.Append($"\"{list.Name}\": {report.Summary} ");
        text.Append(report.CanReshootAsIs ? "The video can be re-shot as is." : "Review the changed and missing steps before re-shooting (update their targets or captions, then save_shot_list).");
        if (report.Warning != null)
            text.Append("\n⚠ ").Append(report.Warning);

        AppendSetupAndWindow(text, run, false);

        if (looks != null)
            text.Append('\n').Append(looks.Summary);
        else if (visual)
            text.Append("\nLooks were not compared: the baseline has no step frames yet. Run run_shot_list with baseline=true on the build to compare against.");

        text.Append($"\nReport: {Path.Combine(runFolder, DriftReport.HtmlFile)}");

        foreach (var item in report.Items)
            text.Append($"\n{item.StepId} ({item.Action}): {LabelOf(item)} – {item.Note}");

        var blocks = new List<ContentBlock> { new TextContentBlock { Text = text.ToString() } };
        blocks.Add(ImageContentBlock.FromBytes(File.ReadAllBytes(Path.Combine(runFolder, DriftReport.SummaryFile)), "image/png"));

        //The diff pictures of the first changed steps, so the agent sees what looks different without opening files.
        foreach (var step in looks?.Steps.Where(w => w.Diff != null).Take(MaxDiffPictures) ?? [])
        {
            blocks.Add(new TextContentBlock { Text = $"{step.StepId}: {step.Note} (baseline left, now right)" });
            blocks.Add(ImageContentBlock.FromBytes(File.ReadAllBytes(Path.Combine(runFolder, step.Diff!)), "image/png"));
        }

        return blocks;
    }

    private const int MaxDiffPictures = 3;

    /// <summary>
    /// One line for the setup and one for the window size, when there is something to say. Setup texts are masked.
    /// </summary>
    internal static void AppendSetupAndWindow(StringBuilder text, ShotRun run, bool baseline)
    {
        if (run.Setup is { Count: > 0 } setup && run.SetupFailure == null)
            text.Append(CultureInfo.InvariantCulture, $"\nSetup: {setup.Count} {(setup.Count == 1 ? "command or step" : "commands and steps")} done before step 1 (not filmed).");

        switch (run.Window)
        {
            case { Status: FitStatus.Fitted, Actual: { } actual }:
                text.Append(CultureInfo.InvariantCulture, $"\nWindow: fitted to {actual}.");
                break;
            case { Status: FitStatus.Measured, Actual: { } actual } when baseline:
                text.Append(CultureInfo.InvariantCulture, $"\nWindow: {actual}, saved with the baseline; later runs resize the window to it.");
                break;
        }
    }

    internal static VisualOptions VisualOptionsOf(double threshold, string? masks)
    {
        if (double.IsNaN(threshold) || threshold <= 0 || threshold > 100)
            throw new McpException("visualThreshold must be a percentage above 0 and at most 100.");

        IReadOnlyList<VisualMask> parsed = [];

        if (!string.IsNullOrWhiteSpace(masks))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<List<VisualMask>>(masks, ShotList.Json) ?? [];
            }
            catch (JsonException ex)
            {
                throw new McpException("masks is not valid JSON: " + ex.Message);
            }

            if (parsed.Select(s => s?.Problem() ?? "must be an object").FirstOrDefault(f => f != null) is { } problem)
                throw new McpException($"A mask is not valid: {problem}.");
        }

        return new VisualOptions { Threshold = threshold, Masks = parsed };
    }

    private ShotList Load(string name)
    {
        try
        {
            return _store.Load(name);
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidDataException or JsonException)
        {
            throw new McpException(ex.Message);
        }
    }

    private static string Line(StepResult step)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{step.StepId} ({step.Action}): {step.Status.ToString().ToLowerInvariant()}, {step.StartMs}–{step.EndMs} ms");

        if (step.Element != null)
            text.Append(CultureInfo.InvariantCulture, $", {step.Element.ControlType} \"{step.Element.Name}\"{(step.Element.AutomationId == null ? "" : " #" + step.Element.AutomationId)} via {step.Match}{(step.Via == null ? "" : $", clicked by {step.Via}")}");

        if (step.Drift != null)
            text.Append($", {step.Drift.ToString()!.ToLowerInvariant()}");

        if (step.Error != null)
            text.Append($" – {step.Error}");

        return text.ToString();
    }

    private static string LabelOf(DriftItem item) => item.Status switch
    {
        StepStatus.Skipped => "skipped",
        StepStatus.Failed when item.Drift == Drift.Missing => "missing",
        StepStatus.Failed => "failed",
        _ => item.Drift?.ToString().ToLowerInvariant() ?? "done"
    };
}
