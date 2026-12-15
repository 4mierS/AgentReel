using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using Glasstake.Direct.Setup;
using Glasstake.Direct.Visual;

namespace Glasstake.Direct;

/// <summary>
/// Called while a shot list plays, so a recorder can follow it. This is the seam for recording: a capture service
/// starts at <see cref="OnRunStart"/> on the app's main window, and the step times of <see cref="ShotRun.Timeline"/>
/// map every step id to a time range of the recording. Edits anchored to step ids (captions, highlights, cuts,
/// redactions) are then placed by that mapping, so they follow a re-shoot even when steps take longer or shorter.
/// </summary>
public interface IShotHooks
{
    Task OnRunStart(int processId, IntPtr mainWindow, CancellationToken token) => Task.CompletedTask;

    Task OnStepStart(ShotStep step, long elapsedMs, CancellationToken token) => Task.CompletedTask;

    Task OnStepEnd(ShotStep step, StepResult result, CancellationToken token) => Task.CompletedTask;

    Task OnRunEnd(ShotRun run, CancellationToken token) => Task.CompletedTask;
}

public sealed record ShotRunOptions
{
    /// <summary>
    /// How long a step waits for its element to appear.
    /// </summary>
    public int FindTimeoutMs { get; init; } = 5000;

    /// <summary>
    /// Pause after every step, so the UI settles (and, when recording, the viewer can follow).
    /// </summary>
    public int StepDelayMs { get; init; } = 300;

    /// <summary>
    /// Saves a PNG crop of every step's element into this folder (relative names end up in the results).
    /// </summary>
    public string? CropFolder { get; init; }

    /// <summary>
    /// The shot list's folder: baseline crop paths are relative to it. When set, an element UI Automation does not find
    /// is looked for by its baseline picture (<see cref="Vision"/>).
    /// </summary>
    public string? ShotListFolder { get; init; }

    /// <summary>
    /// Closes the app at the end if this run started it.
    /// </summary>
    public bool CloseAppAtEnd { get; init; } = true;

    /// <summary>
    /// Watches the real keyboard and mouse during the run and reports input per step (<see cref="ShotRun.StrayInput"/>).
    /// </summary>
    public bool WatchInput { get; init; } = true;

    /// <summary>
    /// Keeps going after a failed step (drift checks want every step's status). Off (the default, and always when
    /// filming): the run stops at the first failed step, the rest is skipped and the app is not touched any further.
    /// </summary>
    public bool ContinueOnError { get; init; }

    /// <summary>
    /// Saves one frame of the app's frontmost window per step, right after the step's action once the UI settled, into
    /// <c>&lt;this folder&gt;/steps/</c> (<see cref="StepFrames"/>; cleared at the start). <see cref="VisualDrift"/> compares
    /// these frames with the baseline's.
    /// </summary>
    public string? StepFramesFolder { get; init; }

    /// <summary>
    /// Resizes the app window to the shot list's <see cref="ShotList.Window"/> before step 1 (when it has one), so
    /// frames compare with the baseline's on a screen of another size. The window is measured either way
    /// (<see cref="ShotRun.Window"/>), which is what a baseline records.
    /// </summary>
    public bool FitWindow { get; init; } = true;

    /// <summary>
    /// When fitting, prefers a screen other than the primary one if one is big enough (the primary screen of a desk
    /// machine is not filmed). A machine with one screen uses that one.
    /// </summary>
    public bool AvoidPrimaryScreen { get; init; } = true;

    /// <summary>
    /// Runs the shot list's <see cref="ShotList.Setup"/> before step 1. Off only for tests and tools that play steps of
    /// an app that is already in shape.
    /// </summary>
    public bool RunSetup { get; init; } = true;

    /// <summary>
    /// Checks after each step that the app's windows can be filmed (display affinity, black frames; see
    /// <see cref="Capture.CaptureExclusion"/>). Auto fails the step when the run stops at a failed step (film, baseline)
    /// and warns when it keeps going (drift).
    /// </summary>
    public Capture.CaptureCheck CaptureCheck { get; init; } = Capture.CaptureCheck.Auto;
}

public enum StepStatus
{
    Done,
    Failed,
    Skipped
}

/// <param name="Element">The element the step worked on, as seen now.</param>
/// <param name="Crop">File name of the crop, relative to the crop folder.</param>
/// <param name="Via">How a click was done: the UIA pattern ("Invoke", "SelectionItem", …), "mouse", or a pattern
/// followed by the mouse when the pattern changed nothing (<see cref="ClickWays"/>, docs/dogfood.md P25).</param>
public sealed record StepResult(string StepId, ShotAction Action, StepStatus Status, long StartMs, long EndMs, Drift? Drift = null, MatchKind? Match = null, double? Score = null, ElementInfo? Element = null, string? Crop = null, string? Error = null, string? Via = null)
{
    /// <summary>
    /// When a click or double click was done (run time, like <see cref="StartMs"/>); null for other actions. The
    /// presentable cursor (A4) ripples there.
    /// </summary>
    public long? ActedMs { get; init; }
}

/// <summary>
/// One step's place in time: what a recording made during the run shows between these two points.
/// </summary>
public sealed record StepSpan(string StepId, long StartMs, long EndMs);

/// <param name="StrayInput">Real keyboard and mouse input during the run, per step (empty when nobody touched anything).</param>
/// <param name="Setup">How the setup commands and steps went (none when the list has no setup).</param>
/// <param name="Window">The app window's size when step 1 started, and whether it was fitted to the list's size.</param>
public sealed record ShotRun(string ShotList, DateTime Started, int ProcessId, IReadOnlyList<StepResult> Steps, IReadOnlyList<StrayInput>? StrayInput = null, IReadOnlyList<SetupResult>? Setup = null, WindowFit? Window = null)
{
    /// <summary>
    /// Set when the run (and a video of it) may not show what the shot list says: someone used the keyboard or mouse,
    /// the setup failed, or the window does not have the baseline's size or scale.
    /// </summary>
    public string? Warning
    {
        get
        {
            var parts = new[] { SetupFailure, Direct.StrayInput.Warning(StrayInput), Window?.Note, CaptureWarning }.Where(w => w != null).ToList();
            return parts.Count == 0 ? null : string.Join(" ", parts);
        }
    }

    /// <summary>
    /// The failed setup command or step, in a sentence; null when the setup went through (or there was none).
    /// </summary>
    public string? SetupFailure => Setup?.FirstOrDefault(f => f.Status == StepStatus.Failed) is { } failed
        ? $"The setup failed at \"{failed.Id}\" ({failed.What}): {failed.Error ?? "it did not finish"}. No step was played."
        : null;

    /// <summary>
    /// Windows of the app a recording cannot show (excluded from capture, or black), when the run only warns about it.
    /// </summary>
    public string? CaptureWarning { get; init; }

    public bool Succeeded => Steps.All(a => a.Status == StepStatus.Done) && (Setup?.All(a => a.Status == StepStatus.Done) ?? true);

    public long DurationMs => Steps.Count == 0 ? 0 : Steps.Max(m => m.EndMs);

    public IReadOnlyList<StepSpan> Timeline => Steps.Where(w => w.Status == StepStatus.Done).Select(s => new StepSpan(s.StepId, s.StartMs, s.EndMs)).ToList();
}

/// <summary>
/// Plays a shot list against the live app through UI Automation.
/// </summary>
public sealed class ShotPlayer(ShotRunOptions? options = null)
{
    private readonly ShotRunOptions _options = options ?? new ShotRunOptions();

    public async Task<ShotRun> RunAsync(ShotList list, IShotHooks? hooks = null, CancellationToken token = default)
    {
        list.Validate();

        var watch = Stopwatch.StartNew();
        var started = DateTime.Now;
        var results = new List<StepResult>();
        var secrets = new Secrets();
        Process? launched = null;
        Uia? uia = null;
        WindowFit? fit = null;
        using var input = _options.WatchInput ? InputWatch.Start() : null;
        var frames = _options.StepFramesFolder == null ? null : new StepFrames(_options.StepFramesFolder);
        frames?.Reset();
        var capture = Capture.CaptureGuard.For(_options);
        ShotRun run;

        try
        {
            run = capture.Annotate(await PlayAllAsync());
        }
        finally
        {
            if (launched != null && _options.CloseAppAtEnd)
                Close(launched, uia);
        }

        if (hooks != null)
            await hooks.OnRunEnd(run, token);

        return run;

        async Task<ShotRun> PlayAllAsync()
        {
            List<SetupResult>? setup = null;

            if (_options.RunSetup && list.Setup is { IsEmpty: false })
            {
                (setup, launched, uia) = await SetupAsync(list, secrets, input, watch, token);

                if (setup.Any(a => a.Status != StepStatus.Done))
                {
                    //The app is not in the known state: playing would film (or compare) something else.
                    var failure = setup.First(f => f.Status != StepStatus.Done);

                    for (var i = 0; i < list.Steps.Count; i++)
                        results.Add(new StepResult(list.Steps[i].Id, list.Steps[i].Action, i == 0 ? StepStatus.Failed : StepStatus.Skipped, watch.ElapsedMilliseconds, watch.ElapsedMilliseconds,
                            Error: i == 0 ? $"The setup failed at \"{failure.Id}\": {failure.Error}" : null));

                    return new ShotRun(list.Name, started, uia?.ProcessId ?? 0, results, input?.Counts() ?? [], setup);
                }
            }

            //Attach right away when the list does not start the app itself.
            if (uia == null && list.Steps[0].Action != ShotAction.Launch)
                uia = Attach(list.App);

            //An app that is up before step 1 (attached, or started for the setup) gets its size now.
            if (uia != null)
                fit = Fit(list, uia);

            string? failed = null;

            foreach (var step in list.Steps)
            {
                //Stopped: the app is in a state the list never expected, so nothing more is clicked or typed.
                if (failed != null && !_options.ContinueOnError)
                {
                    results.Add(new StepResult(step.Id, step.Action, StepStatus.Skipped, watch.ElapsedMilliseconds, watch.ElapsedMilliseconds, Error: $"not played: step \"{failed}\" failed before it"));
                    continue;
                }

                var start = watch.ElapsedMilliseconds;

                if (input != null)
                    input.Step = step.Id;

                if (hooks != null && step.Action != ShotAction.Launch)
                    await hooks.OnStepStart(step, start, token);

                StepResult result;

                try
                {
                    if (step.Action == ShotAction.Launch)
                    {
                        //Started for the setup already: this step only starts filming.
                        if (uia == null)
                            (launched, uia) = await LaunchAsync(list.App, token);

                        //Before the camera starts, so the whole take has the baseline's size.
                        fit ??= Fit(list, uia);

                        if (hooks != null)
                        {
                            await hooks.OnRunStart(uia.ProcessId, MainWindowOf(uia), token);
                            await hooks.OnStepStart(step, watch.ElapsedMilliseconds, token);
                        }

                        result = new StepResult(step.Id, step.Action, StepStatus.Done, start, watch.ElapsedMilliseconds);
                    }
                    else
                    {
                        if (uia == null)
                            throw new InvalidOperationException("The app is not running: the shot list neither launches it nor finds its window.");

                        result = await PlayAsync(uia, Resolve(step, secrets), start, watch, token, secret: Secrets.HasReference(step.Text));
                    }

                    if (step.Expect != null && result.Status == StepStatus.Done)
                        await CheckAsync(uia!, step.Expect, token);

                    if (_options.StepDelayMs > 0 && result.Status == StepStatus.Done)
                        await Task.Delay(step.Action == ShotAction.Pause ? 0 : _options.StepDelayMs, token);

                    if (uia != null)
                        result = capture.Check(uia, result);

                    if (frames != null && uia != null && result.Status == StepStatus.Done)
                        SaveFrame(frames, uia, step, watch.ElapsedMilliseconds, ElementMasks.For(list.Masks, step.Id));

                    result = result with { EndMs = watch.ElapsedMilliseconds };
                }
                //COMException: a UI Automation call timed out (the app hangs, or a modal call still blocks it).
                catch (Exception ex) when (IsStepFailure(ex))
                {
                    result = new StepResult(step.Id, step.Action, StepStatus.Failed, start, watch.ElapsedMilliseconds, Error: secrets.Mask(ex.Message));
                }

                if (result.Status == StepStatus.Failed)
                    failed ??= step.Id;

                results.Add(result);

                if (hooks != null)
                    await hooks.OnStepEnd(step, result, token);
            }

            return new ShotRun(list.Name, started, uia?.ProcessId ?? 0, results, input?.Counts() ?? [], setup, fit);
        }
    }

    private static bool IsStepFailure(Exception ex) =>
        ex is InvalidOperationException or ElementNotAvailableException or ArgumentException or TimeoutException or ElementNotEnabledException or IOException or System.Runtime.InteropServices.COMException;

    /// <summary>
    /// The step with its secret references replaced by the environment's values (only for playing; results and files
    /// keep the reference, and errors are masked).
    /// </summary>
    private static ShotStep Resolve(ShotStep step, Secrets secrets) => Secrets.HasReference(step.Text) ? step with { Text = secrets.Resolve(step.Text!) } : step;

    /// <summary>
    /// Runs the setup: commands first (before the app starts), then the setup steps, unfilmed. When the steps need
    /// the app and do not start it themselves, it is started (the list launches it) or attached to.
    /// </summary>
    private async Task<(List<SetupResult> Results, Process? Launched, Uia? Uia)> SetupAsync(ShotList list, Secrets secrets, InputWatch? input, Stopwatch watch, CancellationToken token)
    {
        var setup = list.Setup!;
        var results = await SetupRunner.RunAsync(setup.Commands ?? [], secrets, list.Folder, () => watch.ElapsedMilliseconds, token);
        Process? launched = null;
        Uia? uia = null;

        if (results.Any(a => a.Status != StepStatus.Done) || setup.Steps is not { Count: > 0 } steps)
            return (results, launched, uia);

        foreach (var step in steps)
        {
            var start = watch.ElapsedMilliseconds;
            var what = Secrets.Hide(StepText.Describe(step))!;

            if (input != null)
                input.Step = "setup " + step.Id;

            try
            {
                if (step.Action == ShotAction.Launch)
                {
                    if (uia == null)
                        (launched, uia) = await LaunchAsync(list.App, token);
                }
                else
                {
                    if (uia == null)
                    {
                        if (list.Steps[0].Action == ShotAction.Launch)
                            (launched, uia) = await LaunchAsync(list.App, token);
                        else
                            uia = Attach(list.App);
                    }

                    var played = await PlayAsync(uia, Resolve(step, secrets), start, watch, token, setup: true);

                    if (played.Status != StepStatus.Done)
                    {
                        results.Add(new SetupResult(step.Id, SetupKind.Step, StepStatus.Failed, start, watch.ElapsedMilliseconds, what, Error: secrets.Mask(played.Error)));
                        break;
                    }
                }

                if (step.Expect != null)
                    await CheckAsync(uia, step.Expect, token);

                if (_options.StepDelayMs > 0 && step.Action != ShotAction.Pause)
                    await Task.Delay(_options.StepDelayMs, token);

                results.Add(new SetupResult(step.Id, SetupKind.Step, StepStatus.Done, start, watch.ElapsedMilliseconds, what));
            }
            catch (Exception ex) when (IsStepFailure(ex))
            {
                results.Add(new SetupResult(step.Id, SetupKind.Step, StepStatus.Failed, start, watch.ElapsedMilliseconds, what, Error: secrets.Mask(ex.Message)));
                break;
            }
        }

        return (results, launched, uia);
    }

    /// <summary>
    /// Measures the app's main window and, when the list asks for a size and fitting is on, fits it. A window that
    /// cannot be measured (gone, no access) leaves the run without a fit rather than failing it.
    /// </summary>
    private WindowFit? Fit(ShotList list, Uia uia)
    {
        try
        {
            return WindowFitter.Fit(MainWindowOf(uia), _options.FitWindow ? list.Window : null, _options.AvoidPrimaryScreen);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            return list.Window == null || !_options.FitWindow ? null : new WindowFit(FitStatus.Failed, list.Window, null, "The app window could not be resized: " + ex.Message);
        }
    }

    /// <param name="setup">A setup step: no crop (it is not part of the video or its baseline).</param>
    /// <param name="secret">The step's text came from a secret reference: a filmed step types it only into a password
    /// field (checked on the live element, after the shot list's own check of the locator).</param>
    private async Task<StepResult> PlayAsync(Uia uia, ShotStep step, long start, Stopwatch watch, CancellationToken token, bool setup = false, bool secret = false)
    {
        switch (step.Action)
        {
            case ShotAction.Pause:
                await Task.Delay(step.Ms ?? 1000, token);
                return new StepResult(step.Id, step.Action, StepStatus.Done, start, watch.ElapsedMilliseconds);

            case ShotAction.Close:
            {
                var window = step.Target == null ? uia.TopWindows().FirstOrDefault() : (await uia.FindAsync(step.Target, _options.FindTimeoutMs, token)).Element?.TopWindow;

                if (window == null)
                    throw new InvalidOperationException("There is no window to close.");

                uia.CloseWindow(window);
                return new StepResult(step.Id, step.Action, StepStatus.Done, start, watch.ElapsedMilliseconds);
            }
        }

        var locator = step.Target!;
        var timeout = step.Action == ShotAction.WaitFor ? step.Ms ?? _options.FindTimeoutMs : _options.FindTimeoutMs;
        //A waitFor checks that something happened: only a (near-)exact name counts (docs/dogfood.md F40, P23).
        var exactName = step.Action == ShotAction.WaitFor;
        var (live, match) = await uia.FindAsync(locator, timeout, token, _options.ShotListFolder, exactName);

        //Which windows are open says why: a popup menu that closed, one of another process, a dialog in front.
        if (live == null || match == null)
            return new StepResult(step.Id, step.Action, StepStatus.Failed, start, watch.ElapsedMilliseconds, Drift.Missing,
                Error: $"{locator} was not found. {(exactName ? NearMissOf(uia, locator) : "")}{uia.DescribeWindows()}");

        var drift = LocatorMatcher.Classify(locator, match);
        string? crop = null;

        //The crop shows the element before the action changes it (a clicked menu item disappears).
        if (_options.CropFolder != null && !setup)
        {
            var name = SafeFileName(step.Id) + ".png";

            if (Crops.Save(live, Path.Combine(_options.CropFolder, name)))
                crop = name;
        }

        string? via = null;

        switch (step.Action)
        {
            case ShotAction.Click:
                via = uia.Click(live);
                break;
            case ShotAction.DoubleClick:
                uia.DoubleClick(live);
                via = ClickWays.Mouse;
                break;
            case ShotAction.Type:
                if (secret && !setup && SecretRules.CannotType(live.Element.Current.IsPassword, $"{live.Info.ControlType} \"{live.Info.Name}\"") is { } refused)
                    throw new InvalidOperationException(refused);

                uia.Type(live, step.Text!);
                break;
            case ShotAction.Keys:
                uia.Keys(live, step.Text!);
                break;
            case ShotAction.Select:
                uia.Select(live, step.Text!);
                break;
            case ShotAction.Scroll:
                uia.ScrollIntoView(live);
                break;
            case ShotAction.WaitFor:
                break;
        }

        return new StepResult(step.Id, step.Action, StepStatus.Done, start, watch.ElapsedMilliseconds, drift, match.Kind, Math.Round(match.Score, 1), match.Element, crop, Via: via)
        {
            ActedMs = step.Action is ShotAction.Click or ShotAction.DoubleClick ? watch.ElapsedMilliseconds : null
        };
    }

    /// <summary>
    /// A step frame is a by-product: a window that cannot be rendered (closed meanwhile, the app gone) leaves the step
    /// without one, and visual drift reports it as such. The bounds of the step's element masks are saved with it.
    /// </summary>
    private static void SaveFrame(StepFrames frames, Uia uia, ShotStep step, long elapsedMs, IReadOnlyList<VisualMask> masks)
    {
        try
        {
            if (WindowFrames.CaptureStep(uia, masks) is var (frame, elements))
                frames.Add(step.Id, frame, elapsedMs, elements);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            //No frame for this step.
        }
    }

    /// <summary>
    /// The element a fuzzy name would have taken, as a sentence ending in a space; empty when there is none.
    /// </summary>
    private static string NearMissOf(Uia uia, Locator locator)
    {
        try
        {
            return LocatorMatcher.NearMiss(locator, uia.Elements().Select(s => s.Info)) is { } near ? LocatorMatcher.DescribeNearMiss(locator, near) + " " : "";
        }
        catch (Exception ex) when (ex is System.Windows.Automation.ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return "";
        }
    }

    private async Task CheckAsync(Uia uia, Expectation expect, CancellationToken token)
    {
        if (expect.Appears != null && (await uia.FindAsync(expect.Appears, expect.TimeoutMs, token, exactName: true)).Element == null)
            throw new TimeoutException($"Expected {expect.Appears} to appear. {NearMissOf(uia, expect.Appears)}".TrimEnd());

        if (!string.IsNullOrEmpty(expect.WindowTitle))
        {
            var watch = Stopwatch.StartNew();

            while (!uia.WindowTitles().Any(a => a.Contains(expect.WindowTitle, StringComparison.OrdinalIgnoreCase)))
            {
                if (watch.ElapsedMilliseconds >= expect.TimeoutMs)
                    throw new TimeoutException($"Expected a window titled \"{expect.WindowTitle}\".");

                await Task.Delay(150, token);
            }
        }
    }

    private static Uia Attach(AppTarget app)
    {
        if (string.IsNullOrWhiteSpace(app.WindowTitle))
            throw new InvalidOperationException("The shot list does not launch the app, so app.windowTitle must name its window.");

        var id = Uia.FindProcessByTitle(app.WindowTitle) ?? throw new InvalidOperationException($"No window titled \"{app.WindowTitle}\" is open.");
        return new Uia(id);
    }

    private async Task<(Process, Uia)> LaunchAsync(AppTarget app, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(app.Path) || !File.Exists(app.Path))
            throw new InvalidOperationException($"The app to launch was not found: '{app.Path}'.");

        //As a user would start it: medium integrity also when Glasstake runs elevated (opt-out: app.elevated, --elevated).
        var process = Launch.AppLauncher.Start(app).Process;

        var uia = new Uia(process.Id);
        var watch = Stopwatch.StartNew();

        //The main window shows up after startup work; a title, when given, says which window that is.
        while (true)
        {
            var windows = uia.TopWindows();

            if (windows.Any(a => string.IsNullOrEmpty(app.WindowTitle) || (a.Current.Name ?? "").Contains(app.WindowTitle, StringComparison.OrdinalIgnoreCase)))
                break;

            if (process.HasExited)
                throw new InvalidOperationException($"'{Path.GetFileName(app.Path)}' exited during startup (code {process.ExitCode}).");

            if (watch.ElapsedMilliseconds > 20_000)
                throw new TimeoutException($"'{Path.GetFileName(app.Path)}' showed no window within 20 s.");

            await Task.Delay(200, token);
        }

        try
        {
            process.WaitForInputIdle(5000);
        }
        catch (InvalidOperationException)
        {
            //No message loop (console host); the window check above is enough.
        }

        await uia.WaitForWebContentAsync(token);
        return (process, uia);
    }

    private static IntPtr MainWindowOf(Uia uia) => uia.TopWindows().FirstOrDefault() is { } window ? new IntPtr(window.Current.NativeWindowHandle) : IntPtr.Zero;

    private static void Close(Process process, Uia? uia)
    {
        try
        {
            if (process.HasExited)
                return;

            foreach (var window in uia?.TopWindows() ?? [])
                uia!.CloseWindow(window);

            if (!process.WaitForExit(3000))
                process.Kill(true);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            //UI Automation timed out: the app hangs (or waits in a modal call), so it cannot be closed politely.
            try
            {
                process.Kill(true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                //Gone meanwhile.
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or System.ComponentModel.Win32Exception)
        {
            //Gone already.
        }
        finally
        {
            //Helper processes the app started (7-Zip's 7zG.exe) outlive it and would lock its folder against an update.
            uia?.Family?.CloseLeftovers();
            process.Dispose();
        }
    }

    private static string SafeFileName(string id) => string.Concat(id.Select(s => Path.GetInvalidFileNameChars().Contains(s) ? '_' : s));
}
