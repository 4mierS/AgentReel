using System.Diagnostics;
using System.IO;
using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// U1 against the WinForms sample's "--menus" window, which uses native Win32 menus like Notepad++ and 7-Zip:
/// items of a popup menu (a top-level <c>#32768</c> window, P10), a dialog in a child process and its cleanup (P9), and
/// the menu proxy's positional automation ids (P5).
/// </summary>
[Collection("Desktop")]
public class MenusSampleTests
{
    private const string ExeName = "Glasstake.Direct.SampleApp.WinForms";
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, ExeName + ".exe");

    private static AppTarget App(bool v2 = false) => new(SampleApp, v2 ? "--menus --v2" : "--menus", "Glasstake Sample – Menus");

    private static string Describe(ShotRun run) =>
        string.Join("\n", run.Steps.Select(s => $"{s.StepId}: {s.Status} {s.Match} id={s.Element?.AutomationId} name={s.Element?.Name} path={string.Join(" / ", s.Element?.Path ?? [])} {s.Error}"));

    [DesktopFact]
    public async Task An_item_of_a_popup_menu_is_found_and_clicked()
    {
        var list = new ShotList
        {
            Name = "menus-popup",
            App = App(),
            Steps =
            [
                new ShotStep("open", ShotAction.Launch),
                new ShotStep("menu", ShotAction.Click, new Locator("EditMenuButton", ControlType: "Button")),
                new ShotStep("copy", ShotAction.Click, new Locator(Name: "Copy", ControlType: "MenuItem")),
                new ShotStep("picked", ShotAction.WaitFor, new Locator(Name: "Picked: Copy", ControlType: "Text"), Ms: 5000)
            ]
        };

        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 100 }).RunAsync(list);

        Assert.True(run.Succeeded, Describe(run));

        //A locator naming the main window still finds the item: the popup belongs to the window it was opened from.
        var copy = run.Steps.Single(s => s.StepId == "copy").Element!;
        Assert.Contains("Menus", copy.WindowTitle);
    }

    [DesktopFact]
    public async Task A_dialog_in_a_child_process_is_found_and_the_child_is_closed_after_the_run()
    {
        var started = DateTime.Now.AddSeconds(-1);
        var list = new ShotList
        {
            Name = "menus-benchmark",
            App = App(),
            Steps =
            [
                new ShotStep("open", ShotAction.Launch),
                new ShotStep("tools", ShotAction.Click, new Locator(Name: "Tools", ControlType: "MenuItem")),
                new ShotStep("benchmark", ShotAction.Click, new Locator(Name: "Benchmark", ControlType: "MenuItem"), Expect: new Expectation(WindowTitle: "Benchmark")),
                new ShotStep("start", ShotAction.Click, new Locator("StartButton", ControlType: "Button", Window: "Benchmark")),
                new ShotStep("done", ShotAction.WaitFor, new Locator(Name: "Done: 4242 MIPS", ControlType: "Text"), Ms: 5000)
            ]
        };

        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 100 }).RunAsync(list);

        Assert.True(run.Succeeded, Describe(run));

        //The app closed its main window; the Benchmark process would stay without the family cleanup (7-Zip, F10).
        //A killed process may still be listed for a moment.
        List<Process> left;
        var watch = Stopwatch.StartNew();

        while ((left = Process.GetProcessesByName(ExeName).Where(w => StartedAfter(w, started) && !HasExited(w)).ToList()).Count > 0 && watch.ElapsedMilliseconds < 3000)
            await Task.Delay(200);

        try
        {
            Assert.True(left.Count == 0, $"{left.Count} sample process(es) left running: {string.Join(", ", left.Select(s => s.Id))}");
        }
        finally
        {
            foreach (var process in left)
            {
                process.Kill();
                process.Dispose();
            }
        }
    }

    [DesktopFact]
    public async Task The_process_family_finds_a_helper_process_its_window_and_closes_it()
    {
        using var root = Process.Start(new ProcessStartInfo(SampleApp, "--with-helper") { UseShellExecute = false })!;
        var startedAt = root.StartTime;
        var family = new Glasstake.Direct.Processes.ProcessFamily(root.Id);
        var uia = new Uia(root.Id);
        var watch = Stopwatch.StartNew();

        try
        {
            while ((family.Ids().Count < 2 || !uia.WindowTitles().Any(a => a == "Benchmark")) && watch.ElapsedMilliseconds < 10_000)
                await Task.Delay(200);

            var ids = family.Ids();
            var children = Process.GetProcessesByName(ExeName).Where(w => w.Id != root.Id && StartedAfter(w, startedAt)).Select(s => s.Id).ToList();
            var detail = $"root {root.Id}, family [{string.Join(", ", ids)}], sample processes started since [{string.Join(", ", children)}], windows [{string.Join(", ", uia.WindowTitles())}]";

            Assert.True(ids.Count == 2, detail);
            Assert.True(uia.WindowTitles().Contains("Benchmark"), detail);

            root.Kill();
            root.WaitForExit(5000);

            var killed = family.CloseLeftovers(500);
            Assert.True(killed.Count == 1 && killed[0].Contains(ExeName), $"killed [{string.Join(", ", killed)}]; {detail}");
        }
        finally
        {
            foreach (var left in Process.GetProcessesByName(ExeName).Where(w => StartedAfter(w, startedAt)))
            {
                left.Kill();
                left.Dispose();
            }
        }
    }

    [DesktopFact]
    public async Task Win32_menu_ids_are_positions_for_submenus_and_the_name_finds_them_after_a_shift()
    {
        static ShotList Recent(AppTarget app) => new()
        {
            Name = "menus-recent",
            App = app,
            Steps =
            [
                new ShotStep("open", ShotAction.Launch),
                new ShotStep("tools", ShotAction.Click, new Locator(Name: "Tools", ControlType: "MenuItem")),
                new ShotStep("recent", ShotAction.Click, new Locator(Name: "Recent", ControlType: "MenuItem")),
                new ShotStep("first", ShotAction.Click, new Locator(Name: "first.txt", ControlType: "MenuItem")),
                new ShotStep("opened", ShotAction.WaitFor, new Locator(Name: "Opened first.txt", ControlType: "Text"), Ms: 5000)
            ]
        };

        var folder = Path.Combine(Path.GetTempPath(), "glasstake-menus-" + Guid.NewGuid().ToString("N"));

        try
        {
            var v1 = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 100, CropFolder = Path.Combine(folder, "v1") }).RunAsync(Recent(App()));
            Assert.True(v1.Succeeded, Describe(v1));

            ElementInfo Seen(ShotRun run, string id) => run.Steps.Single(s => s.StepId == id).Element!;

            //The evidence for P5, from the real proxy: items that open a submenu are numbered by position, an item
            //with a command is named after its command id (301).
            Assert.True(Seen(v1, "tools").AutomationId == "Item 1", Describe(v1));
            Assert.True(Seen(v1, "recent").AutomationId == "Item 1", Describe(v1));
            Assert.True(Seen(v1, "first").AutomationId == "Item 301", Describe(v1));

            //v2 adds File in front of Tools and Export above Recent: "Item 1" is now File and Export.
            var baseline = ShotAuthor.WithBaseline(Recent(App()), v1, "v1");
            var next = baseline with { App = App(v2: true) };
            var v2 = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 100, CropFolder = Path.Combine(folder, "v2"), ContinueOnError = true, FindTimeoutMs = 3000 }).RunAsync(next);

            Assert.True(v2.Succeeded, Describe(v2));
            Assert.True(Seen(v2, "tools").AutomationId == "Item 2" && Seen(v2, "tools").Name == "Tools", Describe(v2));
            Assert.True(Seen(v2, "recent").AutomationId == "Item 2" && Seen(v2, "recent").Name == "Recent", Describe(v2));
            Assert.Equal(MatchKind.Name, v2.Steps.Single(s => s.StepId == "recent").Match);
        }
        finally
        {
            if (Directory.Exists(folder) && Environment.GetEnvironmentVariable("GLASSTAKE_KEEP_TEST_OUTPUT") == null)
                Directory.Delete(folder, true);
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return true;
        }
    }

    private static bool StartedAfter(Process process, DateTime time)
    {
        try
        {
            return process.StartTime >= time;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
