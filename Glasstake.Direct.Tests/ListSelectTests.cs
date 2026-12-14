using System.Diagnostics;
using System.IO;
using Glasstake.Direct;
using Xunit;
using Xunit.Abstractions;

namespace Glasstake.Direct.Tests;

/// <summary>
/// M3, P25 against the WinForms sample's "--lists" window: a native Win32 list box whose owner switches the page only
/// on <c>LBN_SELCHANGE</c> (Notepad++ Preferences, docs/dogfood.md F45). A click on a list item must switch the page,
/// whichever way it was done, and the step result says how.
/// </summary>
[Collection("Desktop")]
public class ListSelectTests(ITestOutputHelper output)
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.WinForms.exe");

    [DesktopFact]
    public async Task A_click_on_a_win32_list_item_switches_the_page()
    {
        using var process = Process.Start(new ProcessStartInfo(SampleApp, "--lists") { UseShellExecute = false })!;

        try
        {
            var uia = new Uia(process.Id);
            var dark = (await uia.FindAsync(new Locator(Name: "Dark Mode", ControlType: "ListItem"), 10_000, CancellationToken.None)).Element
                ?? throw new Xunit.Sdk.XunitException("No Dark Mode item. " + uia.DescribeWindows());

            var via = uia.Click(dark);
            output.WriteLine("Dark Mode clicked by " + via);

            var radio = (await uia.FindAsync(new Locator(Name: "Dark mode", ControlType: "RadioButton"), 3000, CancellationToken.None, exactName: true)).Element;
            Assert.True(radio != null, $"The page did not switch (clicked by {via}). " + uia.DescribeWindows());

            //A pattern alone cannot switch this page: the list box proxy does not send LBN_SELCHANGE.
            if (via.StartsWith(ClickWays.Select, StringComparison.Ordinal) || via.StartsWith(ClickWays.Invoke, StringComparison.Ordinal))
                Assert.Contains("then mouse", via);

            //The item that is selected now: clicking it again changes nothing and is not followed by the mouse.
            var again = (await uia.FindAsync(new Locator(Name: "Dark Mode", ControlType: "ListItem"), 3000, CancellationToken.None)).Element!;
            var second = uia.Click(again);
            output.WriteLine("Dark Mode clicked again by " + second);
            Assert.DoesNotContain("then mouse", second);
        }
        finally
        {
            Kill(process);
        }
    }

    [DesktopFact]
    public async Task A_shot_list_reaches_a_control_on_the_page_a_list_item_opens()
    {
        var list = new ShotList
        {
            Name = "lists-dark-mode",
            App = new AppTarget(SampleApp, "--lists", "Glasstake Sample – Preferences"),
            Steps =
            [
                new ShotStep("open", ShotAction.Launch),
                new ShotStep("category", ShotAction.Click, new Locator(Name: "Dark Mode", ControlType: "ListItem")),
                new ShotStep("dark", ShotAction.Click, new Locator(Name: "Dark mode", ControlType: "RadioButton")),
                new ShotStep("color", ShotAction.Click, new Locator(Name: "Green", ControlType: "ListItem")),
                new ShotStep("picked", ShotAction.WaitFor, new Locator(Name: "Color: Green", ControlType: "Text"), Ms: 3000)
            ]
        };

        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 100 }).RunAsync(list);

        foreach (var step in run.Steps)
            output.WriteLine($"{step.StepId}: {step.Status} via {step.Match}, clicked by {step.Via} {step.Error}");

        Assert.All(run.Steps, a => Assert.Equal(StepStatus.Done, a.Status));
        Assert.NotNull(run.Steps.Single(s => s.StepId == "category").Via);
        Assert.NotNull(run.Steps.Single(s => s.StepId == "dark").Via);
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(true);
        }
        catch (InvalidOperationException)
        {
            //Gone already.
        }
    }
}
