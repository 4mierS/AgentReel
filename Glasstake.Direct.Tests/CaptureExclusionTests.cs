using System.Diagnostics;
using System.IO;
using Glasstake.Direct.Capture;
using Glasstake.Direct.Inspect;
using Glasstake.Direct.Visual;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// X1 (dogfood F28/P15): windows excluded from screen capture. The rules (affinity values, black frames, the message)
/// without a desktop.
/// </summary>
public class CaptureRulesTests
{
    [Theory]
    [InlineData(0x0u, false, "WDA_NONE")]
    [InlineData(0x1u, true, "WDA_MONITOR")]
    [InlineData(0x11u, true, "WDA_EXCLUDEFROMCAPTURE")]
    [InlineData(0x20u, true, "0x20")]
    public void Every_affinity_but_none_excludes_the_window(uint affinity, bool excludes, string name)
    {
        Assert.Equal(excludes, CaptureRules.Excludes(affinity));
        Assert.Equal(name, CaptureRules.Name(affinity));
    }

    [Fact]
    public void A_black_frame_is_black()
    {
        Assert.True(CaptureRules.IsBlack(Picture.Filled(200, 120, 0, 0, 0)));
        Assert.True(CaptureRules.IsBlack(new Picture(200, 120, new byte[200 * 120 * 4])), "transparent black (all zero) counts too");
        Assert.True(CaptureRules.IsBlack(Picture.Filled(200, 120, 6, 8, 3)), "noise below the black level");
    }

    [Fact]
    public void A_few_stray_pixels_keep_a_frame_black()
    {
        var frame = Picture.Filled(200, 100, 0, 0, 0);

        //0.3 % of the pixels: a mouse cursor or a single glyph.
        frame.Fill(0, 0, 6, 10, 255, 255, 255);

        Assert.True(CaptureRules.IsBlack(frame));
    }

    [Fact]
    public void A_dark_theme_or_a_title_bar_is_not_black()
    {
        Assert.False(CaptureRules.IsBlack(Picture.Filled(200, 120, 30, 30, 30)), "dark theme background");

        var console = Picture.Filled(400, 300, 0, 0, 0);
        console.Fill(0, 0, 400, 30, 32, 32, 32);
        Assert.False(CaptureRules.IsBlack(console), "black console with its title bar");

        Assert.False(CaptureRules.IsBlack(Picture.Filled(200, 120, 255, 255, 255)), "a white splash screen is one color, not black");
    }

    [Fact]
    public void The_message_names_the_window_the_affinity_and_KeePassXCs_setting()
    {
        var message = CaptureRules.Message([new ExcludedWindow("Passwords.kdbx - KeePassXC", "KeePassXC.exe", CaptureRules.ExcludeFromCapture)]);

        Assert.NotNull(message);
        Assert.Contains("\"Passwords.kdbx - KeePassXC\" (KeePassXC.exe)", message);
        Assert.Contains("WDA_EXCLUDEFROMCAPTURE", message);
        Assert.Contains("black", message);
        //P20 (F37): the command-line option is what worked; the menu item does not survive the app's restart.
        Assert.Contains("--allow-screencapture", message);
        Assert.Contains("app.arguments", message);
        Assert.DoesNotContain("Settings > Security", message);
    }

    [Fact]
    public void Other_apps_get_a_general_hint_and_black_frames_say_so()
    {
        var message = CaptureRules.Message([new ExcludedWindow("Bank", "bank.exe", 0, Black: true), new ExcludedWindow("Login", "bank.exe", CaptureRules.Monitor)]);

        Assert.NotNull(message);
        Assert.Contains("\"Bank\" (bank.exe) came out black", message);
        Assert.Contains("\"Login\" (bank.exe) is excluded from screen capture (display affinity WDA_MONITOR)", message);
        Assert.Contains("setting that allows screen capture", message);
        Assert.DoesNotContain("KeePassXC", message);
    }

    [Fact]
    public void No_windows_no_message() => Assert.Null(CaptureRules.Message([]));

    [Theory]
    [InlineData(CaptureCheck.Auto, false, CaptureCheck.Fail)]
    [InlineData(CaptureCheck.Auto, true, CaptureCheck.Warn)]
    [InlineData(CaptureCheck.Fail, true, CaptureCheck.Fail)]
    [InlineData(CaptureCheck.Off, false, CaptureCheck.Off)]
    public void Filming_fails_and_drift_warns_by_default(CaptureCheck check, bool continueOnError, CaptureCheck mode) =>
        Assert.Equal(mode, CaptureGuard.For(new ShotRunOptions { CaptureCheck = check, ContinueOnError = continueOnError }).Mode);

    [Fact]
    public void The_run_carries_the_capture_warning()
    {
        var run = new ShotRun("list", DateTime.Now, 1, []) { CaptureWarning = "The window \"x\" came out black when captured." };

        Assert.Contains("came out black", run.Warning);
    }
}

/// <summary>
/// The capture check on a real desktop: the WinForms sample with "--no-capture" (WDA_EXCLUDEFROMCAPTURE) and "--black"
/// (a window that renders all black).
/// </summary>
[Collection("Desktop")]
public class CaptureExclusionTests
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.WinForms.exe");

    private static ShotList Attach(string title) => new()
    {
        Name = "capture-exclusion",
        App = new AppTarget(null, null, title),
        Steps = [new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", ControlType: "Edit"), "Acme Corp")]
    };

    [DesktopFact]
    public async Task A_window_excluded_from_capture_fails_filming_and_warns_a_drift_check()
    {
        using var process = Process.Start(new ProcessStartInfo(SampleApp, "--no-capture") { UseShellExecute = false })!;

        try
        {
            var hwnd = await MainWindow(process);
            var title = process.MainWindowTitle;

            //Windows can refuse the affinity (KeePassXC on the CI runner did, dogfood F28); the sample says so in its title.
            if (CaptureExclusion.AffinityOf(hwnd) is not CaptureRules.ExcludeFromCapture)
            {
                Assert.Contains("[capture not blocked]", title);
                Assert.Null(CaptureExclusion.Note(process.Id));
                return;
            }

            Assert.Contains("WDA_EXCLUDEFROMCAPTURE", CaptureExclusion.Note(process.Id));

            //Film or baseline: the step fails with the message.
            var film = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50, CloseAppAtEnd = false }).RunAsync(Attach("Glasstake Sample"));
            var step = Assert.Single(film.Steps);
            Assert.Equal(StepStatus.Failed, step.Status);
            Assert.Contains("WDA_EXCLUDEFROMCAPTURE", step.Error);
            Assert.Contains("Glasstake.Direct.SampleApp.WinForms.exe", step.Error);

            //Drift: the step plays, the run warns.
            var drift = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50, CloseAppAtEnd = false, ContinueOnError = true }).RunAsync(Attach("Glasstake Sample"));
            Assert.True(drift.Succeeded, string.Join("\n", drift.Steps.Select(s => $"{s.StepId}: {s.Status} {s.Error}")));
            Assert.Contains("WDA_EXCLUDEFROMCAPTURE", drift.Warning);
        }
        finally
        {
            process.Kill(true);
        }
    }

    [DesktopFact]
    public async Task A_window_that_renders_black_fails_the_step()
    {
        var list = new ShotList
        {
            Name = "capture-black",
            App = new AppTarget(SampleApp, "--black", "Glasstake Sample"),
            Steps = [new ShotStep("open", ShotAction.Launch)]
        };

        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50 }).RunAsync(list);
        var step = Assert.Single(run.Steps);

        Assert.Equal(StepStatus.Failed, step.Status);
        Assert.Contains("came out black", step.Error);
    }

    [DesktopFact]
    public async Task A_normal_window_passes_and_inspect_has_no_note()
    {
        var report = await AppInspector.RunAsync(new InspectRequest(SampleApp, null, null, null, 0));

        Assert.Null(report.CaptureNote);
    }

    private static async Task<IntPtr> MainWindow(Process process)
    {
        var watch = Stopwatch.StartNew();

        while (watch.ElapsedMilliseconds < 20_000)
        {
            process.Refresh();

            if (process.MainWindowHandle != IntPtr.Zero && process.MainWindowTitle.Length > 0)
                return process.MainWindowHandle;

            await Task.Delay(100);
        }

        throw new TimeoutException("The sample showed no window.");
    }
}
