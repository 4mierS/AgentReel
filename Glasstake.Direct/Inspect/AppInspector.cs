using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Automation;

namespace Glasstake.Direct.Inspect;

/// <summary>
/// What to inspect: an app to launch, or a running one to attach to; optionally a click path played first.
/// </summary>
/// <param name="Attach">A process id, a process name ("notepad++" or "notepad++.exe") or part of a window title.</param>
/// <param name="Clicks">Click paths played in order before the walk, each like "View>Word wrap" (segments are element
/// names; "#Id" names an automation id).</param>
/// <param name="Depth">Levels below each window to show; null shows all.</param>
/// <param name="Masks">Also suggest element masks for changing-looking values (<see cref="InspectReport.Masks"/>).</param>
/// <param name="Elevated">True keeps a launched app elevated when Glasstake is (like a shot list's <c>app.elevated</c>);
/// null follows <c>GLASSTAKE_ELEVATED</c> (the CLI's <c>--elevated</c> sets it).</param>
public sealed record InspectRequest(string? App = null, string? Arguments = null, string? Attach = null, IReadOnlyList<string>? Clicks = null, int? Depth = null, int TimeoutMs = 20_000, bool Masks = false,
    bool? Elevated = null);

/// <summary>
/// Launches or attaches to an app, plays a click path and walks its UI Automation tree through <see cref="Uia"/>,
/// the same code a shot list run uses to find elements, so the report shows exactly what the matcher sees.
/// </summary>
public sealed class AppInspector : IDisposable
{
    /// <summary>
    /// How long one segment of a click path may take to appear (menus open, dialogs show up).
    /// </summary>
    private const int ClickTimeoutMs = 5000;

    private readonly Process? _launched;

    public Uia Uia { get; }

    /// <summary>
    /// How a launched app was started (<see cref="Launch.AppLauncher"/>), for the report; null when attached.
    /// </summary>
    public string? LaunchNote { get; private init; }

    /// <summary>
    /// The way <see cref="Launch.AppLauncher"/> started a launched app; null when attached.
    /// </summary>
    public Launch.LaunchMode? LaunchMode { get; private init; }

    public int ProcessId => Uia.ProcessId;

    /// <summary>
    /// True when the inspector started the app itself.
    /// </summary>
    public bool Launched => _launched != null;

    private AppInspector(Uia uia, Process? launched)
    {
        Uia = uia;
        _launched = launched;
    }

    public static async Task<AppInspector> OpenAsync(InspectRequest request, CancellationToken token = default)
    {
        if (!string.IsNullOrWhiteSpace(request.Attach))
            return new AppInspector(new Uia(FindProcess(request.Attach)), null);

        if (string.IsNullOrWhiteSpace(request.App))
            throw new ArgumentException("Give the app to launch or a running app to attach to.");

        var path = Path.GetFullPath(request.App);

        if (!File.Exists(path))
            throw new FileNotFoundException($"The app was not found: '{path}'.", path);

        //Started the way a shot list run starts it (P17, F31): medium integrity also when Glasstake runs elevated, so the
        //dump shows the same titles ("[Administrator]" only when asked for) and the same startup behaviour (updaters).
        //The warning of a launch that stayed elevated goes into the report, not to the console or the JSON-RPC pipe.
        //Same call and target as ShotPlayer.LaunchAsync, so both take the same way on the same machine (P26); the line on
        //earlier ways that failed goes into the report as well.
        string? warning = null;
        var launched = Launch.AppLauncher.Start(new AppTarget(path, request.Arguments, Elevated: request.Elevated), text => warning = text, _ => { });
        var process = launched.Process;

        //The Uia follows the app's own child processes (7zG.exe), as in a run.
        var inspector = new AppInspector(new Uia(process.Id), process)
        {
            LaunchMode = launched.Mode,
            LaunchNote = InspectLaunch.Describe(launched.Mode, launched.Integrity, warning ?? launched.Warning, launched.FallbackNote)
        };

        try
        {
            var watch = Stopwatch.StartNew();

            while (inspector.Uia.TopWindows().Count == 0)
            {
                if (process.HasExited)
                    throw new InvalidOperationException($"'{Path.GetFileName(path)}' exited during startup (code {process.ExitCode}). If it hands over to another process, start it and use --attach.");

                if (watch.ElapsedMilliseconds > request.TimeoutMs)
                    throw new TimeoutException($"'{Path.GetFileName(path)}' showed no window within {request.TimeoutMs / 1000} s.");

                await Task.Delay(200, token);
            }

            try
            {
                process.WaitForInputIdle(5000);
            }
            catch (InvalidOperationException)
            {
                //No message loop; the window is enough.
            }

            await inspector.Uia.WaitForWebContentAsync(token);
            return inspector;
        }
        catch
        {
            inspector.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A process id, a process name with or without ".exe", or part of a window title, in that order.
    /// </summary>
    public static int FindProcess(string what)
    {
        what = what.Trim();

        if (int.TryParse(what, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return process.Id;
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException($"No process with id {id} is running.");
            }
        }

        var name = what.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? what[..^4] : what;
        var byName = Process.GetProcessesByName(name);

        try
        {
            //The one with a window: apps with helper processes of the same name (browsers, Electron) have several.
            var withWindow = byName.FirstOrDefault(f => new Uia(f.Id).TopWindows().Count > 0);

            if (withWindow != null)
                return withWindow.Id;
        }
        finally
        {
            foreach (var process in byName)
                process.Dispose();
        }

        return Uia.FindProcessByTitle(what) ?? throw new InvalidOperationException($"No running process or window is called \"{what}\".");
    }

    /// <summary>
    /// Clicks each segment of <paramref name="path"/> ("View>Word wrap") in turn, waiting for it to appear: menu items
    /// first, then any element with that name; "#Id" names an automation id. Returns the segments clicked.
    /// </summary>
    public async Task<IReadOnlyList<string>> ClickPathAsync(string path, CancellationToken token = default)
    {
        var segments = Inspector.ParsePath(path);

        foreach (var segment in segments)
        {
            var live = await FindSegmentAsync(segment, token)
                ?? throw new InvalidOperationException($"\"{segment}\" of the click path \"{path}\" was not found. Windows open now: {string.Join(", ", Uia.WindowTitles().Select(s => $"\"{s}\""))}.");

            Uia.Click(live);
            await Task.Delay(400, token);
        }

        return segments;
    }

    private async Task<LiveElement?> FindSegmentAsync(string segment, CancellationToken token)
    {
        var locators = Inspector.SegmentLocators(segment);
        var watch = Stopwatch.StartNew();

        while (true)
        {
            var elements = Uia.Elements();

            foreach (var locator in locators)
            {
                if (LocatorMatcher.Best(locator, elements.Select(s => s.Info)) is { } match)
                    return elements.First(f => ReferenceEquals(f.Info, match.Element));
            }

            if (watch.ElapsedMilliseconds >= ClickTimeoutMs)
                return null;

            await Task.Delay(150, token);
        }
    }

    /// <summary>
    /// Walks the app's windows now, as a shot list run would, and builds the report.
    /// </summary>
    public InspectReport Inspect(IReadOnlyList<string>? clicked = null, int? depth = null, bool masks = false)
    {
        var elements = Uia.Elements();

        if (elements.Count == 0)
            throw new InvalidOperationException($"Process {ProcessId} has no windows with UI Automation elements.");

        //The popup windows Win32 shows and the stray copies of their items (docs/dogfood.md F61, P30).
        elements = InspectPopups.Apply(Uia, elements, clicked is { Count: > 0 }, out var popups);

        var inspected = elements.Select(s => new InspectedElement(s.Info, State(s.Element, true), State(s.Element, false))).ToList();
        return Inspector.Build(ProcessId, ProcessName(), inspected, clicked, depth, masks) with { Popups = popups.Count == 0 ? null : popups };
    }

    /// <summary>
    /// Opens the app, plays the click paths and returns the report: what <c>glasstake inspect</c> and MCP
    /// <c>inspect_app</c> do. A launched app stays open when <paramref name="keepOpen"/> is set.
    /// </summary>
    public static async Task<InspectReport> RunAsync(InspectRequest request, bool keepOpen = false, CancellationToken token = default)
    {
        var inspector = await OpenAsync(request, token);

        try
        {
            var clicked = new List<string>();

            foreach (var path in request.Clicks ?? [])
                clicked.AddRange(await inspector.ClickPathAsync(path, token));

            return inspector.Inspect(clicked, request.Depth, request.Masks) with { CaptureNote = Capture.CaptureExclusion.Note(inspector.ProcessId), Launch = inspector.LaunchNote };
        }
        finally
        {
            if (keepOpen)
                inspector.Detach();
            else
                inspector.Dispose();
        }
    }

    private static bool? State(AutomationElement element, bool enabled)
    {
        try
        {
            //Offscreen came with the walk's cache; enabled is asked now (the walk does not cache it).
            return enabled ? element.Current.IsEnabled : element.Cached.IsOffscreen;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private string? ProcessName()
    {
        try
        {
            using var process = Process.GetProcessById(ProcessId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private bool _detached;

    /// <summary>
    /// Leaves a launched app running.
    /// </summary>
    public void Detach()
    {
        _detached = true;
        _launched?.Dispose();
    }

    /// <summary>
    /// Closes a launched app (its windows first, then the process); an attached app is left alone.
    /// </summary>
    public void Dispose()
    {
        if (_launched == null || _detached)
            return;

        _detached = true;

        try
        {
            if (_launched.HasExited)
                return;

            foreach (var window in Uia.TopWindows())
                Uia.CloseWindow(window);

            if (!_launched.WaitForExit(3000))
                _launched.Kill(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            try
            {
                if (!_launched.HasExited)
                    _launched.Kill(true);
            }
            catch (Exception inner) when (inner is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                //Gone meanwhile.
            }
        }
        finally
        {
            //Helper processes the app started (7-Zip's 7zG.exe) would outlive it, as after a run.
            try
            {
                Uia.Family?.CloseLeftovers();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                //Gone meanwhile.
            }

            _launched.Dispose();
        }
    }
}
