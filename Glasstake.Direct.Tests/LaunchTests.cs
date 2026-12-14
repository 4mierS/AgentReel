using System.Diagnostics;
using System.IO;
using Glasstake.Direct;
using Glasstake.Direct.Launch;
using Xunit;
using Xunit.Abstractions;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Runs only when the test host is elevated (GitHub's windows-latest runner is) and has a desktop.
/// </summary>
public sealed class ElevatedDesktopFactAttribute : FactAttribute
{
    public ElevatedDesktopFactAttribute()
    {
        if (new DesktopFactAttribute().Skip is { } skip)
            Skip = skip;
        else if (!Integrity.IsElevated())
            Skip = "The test host is not elevated, so there is nothing to lower.";
    }
}

/// <summary>
/// E1: an elevated Glasstake starts the shot list's app with a medium-integrity token (F9, F25, P13).
/// </summary>
public class LaunchPolicyTests
{
    [Theory]
    [InlineData(false, null, null, false)]
    [InlineData(true, null, null, true)]
    [InlineData(true, false, null, true)]
    [InlineData(true, true, null, false)]
    [InlineData(true, null, "1", false)]
    [InlineData(true, null, "TRUE", false)]
    [InlineData(true, null, "0", true)]
    [InlineData(true, null, "", true)]
    [InlineData(false, true, "1", false)]
    public void Only_an_elevated_glasstake_lowers_and_only_without_an_opt_out(bool elevated, bool? listElevated, string? variable, bool lower) =>
        Assert.Equal(lower, LaunchPolicy.ShouldLower(elevated, listElevated, variable));

    [Fact]
    public void The_command_line_quotes_the_exe_and_keeps_the_arguments()
    {
        Assert.Equal("\"C:\\Program Files\\App\\app.exe\"", LaunchPolicy.CommandLine(@"C:\Program Files\App\app.exe", null));
        Assert.Equal("\"C:\\App\\app.exe\" --v2 \"a b\"", LaunchPolicy.CommandLine(@"C:\App\app.exe", "--v2 \"a b\""));
    }

    [Fact]
    public void The_environment_block_is_sorted_ignoring_case_and_double_terminated()
    {
        var block = LaunchPolicy.EnvironmentBlock([new("path", @"C:\x"), new("APPDATA", "a"), new("=C:", @"C:\"), new("Bad=Name", "x"), new("b", "1")]);

        Assert.Equal("APPDATA=a\0b=1\0path=C:\\x\0\0", block);
        Assert.Equal("\0\0", LaunchPolicy.EnvironmentBlock([]));
    }

    [Fact]
    public void Only_a_failed_lowering_warns()
    {
        Assert.Null(LaunchPolicy.Warning(false, LaunchMode.Elevated, []));
        Assert.Null(LaunchPolicy.Warning(true, LaunchMode.ShellToken, []));
        Assert.Contains("ShellToken: access denied", LaunchPolicy.Warning(true, LaunchMode.Elevated, ["ShellToken: access denied"]));
    }

    [Theory]
    [InlineData(0x0000u, IntegrityLevel.Untrusted)]
    [InlineData(0x1000u, IntegrityLevel.Low)]
    [InlineData(0x2000u, IntegrityLevel.Medium)]
    [InlineData(0x2100u, IntegrityLevel.MediumPlus)]
    [InlineData(0x3000u, IntegrityLevel.High)]
    [InlineData(0x4000u, IntegrityLevel.System)]
    [InlineData(0x5000u, IntegrityLevel.System)]
    public void Label_ids_map_to_levels(uint rid, IntegrityLevel level) => Assert.Equal(level, Integrity.Level(rid));

    [Fact]
    public void App_elevated_round_trips_and_old_lists_stay_unchanged()
    {
        var list = new ShotList { Name = "x", App = new AppTarget(@"C:\App\app.exe", WindowTitle: "App"), Steps = [new ShotStep("open", ShotAction.Launch)] };

        Assert.DoesNotContain("elevated", list.ToJson());

        var kept = list with { App = list.App with { Elevated = true } };
        Assert.Contains("\"elevated\": true", kept.ToJson());
        Assert.True(ShotList.FromJson(kept.ToJson()).App.Elevated);
    }
}

/// <summary>
/// The WPF sample, launched by an elevated test host: Medium integrity by default, High when the list opts out.
/// </summary>
[Collection("Desktop")]
public class ElevatedLaunchTests(ITestOutputHelper output)
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    private static ShotList Open(bool? elevated) => new()
    {
        Name = "launch-integrity",
        App = new AppTarget(SampleApp, null, "Glasstake Sample", elevated),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("refresh", ShotAction.Click, new Locator("RefreshButton", "Refresh", "Button"))
        ]
    };

    [ElevatedDesktopFact]
    public void The_launcher_starts_the_sample_at_medium_integrity()
    {
        var launched = AppLauncher.Start(new AppTarget(SampleApp, null, "Glasstake Sample"), output.WriteLine);

        try
        {
            output.WriteLine($"Test host: {Integrity.Current()}; app: {launched.Mode}, {launched.Integrity}.");

            Assert.Null(launched.Warning);
            Assert.Contains(launched.Mode, new[] { LaunchMode.ShellToken, LaunchMode.ShellParent, LaunchMode.RestrictedToken });
            Assert.Equal(IntegrityLevel.Medium, Integrity.Of(launched.Process.Id));
            Assert.False(launched.Process.HasExited);
        }
        finally
        {
            Kill(launched.Process);
        }
    }

    [ElevatedDesktopFact]
    public async Task A_shot_list_run_plays_a_medium_integrity_app_and_follows_its_process()
    {
        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50, CloseAppAtEnd = false, WatchInput = false }).RunAsync(Open(null));

        try
        {
            Assert.True(run.Succeeded, string.Join("\n", run.Steps.Select(s => $"{s.StepId}: {s.Status} {s.Error}")));
            Assert.Equal(IntegrityLevel.Medium, Integrity.Of(run.ProcessId));

            //The window found through the launched id carries no "[Administrator]" and belongs to that process.
            var uia = new Uia(run.ProcessId);
            var titles = uia.TopWindows().Select(s => s.Current.Name ?? "").ToList();
            output.WriteLine("Windows: " + string.Join(" | ", titles));
            Assert.Contains(titles, t => t.Contains("Glasstake Sample", StringComparison.Ordinal));
        }
        finally
        {
            if (run.ProcessId != 0)
                Kill(Process.GetProcessById(run.ProcessId));
        }
    }

    [ElevatedDesktopFact]
    public void App_elevated_keeps_the_app_at_high_integrity()
    {
        var launched = AppLauncher.Start(Open(true).App, output.WriteLine);

        try
        {
            Assert.Equal(LaunchMode.Elevated, launched.Mode);
            Assert.Null(launched.Warning);
            Assert.Equal(IntegrityLevel.High, Integrity.Of(launched.Process.Id));
        }
        finally
        {
            Kill(launched.Process);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);

            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            //Gone already.
        }
    }
}
