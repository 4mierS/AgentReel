using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// M2 against the WinForms sample's "--menus" window (native Win32 menus): no item of an open popup is listed outside
/// it (P18, F34), a click on a leaf item closes the popup and runs its command (P19's check), and a waitFor takes no
/// fuzzy name (P23, F40).
/// </summary>
[Collection("Desktop")]
public class PopupMenuClickTests
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.WinForms.exe");

    [DesktopFact]
    public async Task Items_of_an_open_popup_are_only_listed_inside_it_and_a_click_on_a_leaf_closes_it()
    {
        using var process = Process.Start(new ProcessStartInfo(SampleApp, "--menus") { UseShellExecute = false })!;

        try
        {
            var uia = new Uia(process.Id);
            var tools = (await uia.FindAsync(new Locator(Name: "Tools", ControlType: "MenuItem"), 10_000, CancellationToken.None)).Element
                ?? throw new Xunit.Sdk.XunitException("No Tools menu. " + uia.DescribeWindows());

            uia.Click(tools);
            await Task.Delay(300);

            var options = (await uia.FindAsync(new Locator(Name: "Options…", ControlType: "MenuItem"), 3000, CancellationToken.None)).Element
                ?? throw new Xunit.Sdk.XunitException("The Tools menu did not open. " + uia.DescribeWindows());

            var popup = uia.TopWindows().FirstOrDefault(Uia.IsPopupMenu) ?? throw new Xunit.Sdk.XunitException("No popup window. " + uia.DescribeWindows());
            var popupBox = popup.Current.BoundingRectangle;

            //Every copy of the item that is still listed lies inside the open popup (stray copies are dropped).
            foreach (var copy in uia.Elements().Where(w => w.Info.ControlType == "MenuItem" && w.Info.Name == options.Info.Name))
            {
                var box = copy.Element.Current.BoundingRectangle;
                Assert.True(!box.IsEmpty && box.X >= popupBox.X - 4 && box.Y >= popupBox.Y - 4 && box.Right <= popupBox.Right + 4 && box.Bottom <= popupBox.Bottom + 4,
                    $"\"{copy.Info.Name}\" at {box} outside the popup at {popupBox}; path {string.Join(" / ", copy.Info.Path)}");
            }

            var hwnd = new IntPtr(popup.Current.NativeWindowHandle);
            uia.Click(options);

            var picked = (await uia.FindAsync(new Locator(Name: "Picked: Options", ControlType: "Text"), 5000, CancellationToken.None, exactName: true)).Element;
            Assert.True(picked != null, "The command did not run. " + uia.DescribeWindows());
            Assert.False(Native.IsShown(hwnd), "The popup is still open. " + uia.DescribeWindows());
        }
        finally
        {
            Kill(process);
        }
    }

    [DesktopFact]
    public async Task A_wait_for_a_similar_name_fails_and_names_the_near_miss()
    {
        var list = new ShotList
        {
            Name = "menus-near-miss",
            App = new AppTarget(SampleApp, "--menus", "Glasstake Sample – Menus"),
            Steps =
            [
                new ShotStep("open", ShotAction.Launch),
                new ShotStep("tools", ShotAction.Click, new Locator(Name: "Tools", ControlType: "MenuItem")),
                new ShotStep("options", ShotAction.Click, new Locator(Name: "Options…", ControlType: "MenuItem")),
                //"Picked: Options" is there, 80 % similar: found before P23, not now.
                new ShotStep("picked", ShotAction.WaitFor, new Locator(Name: "Picked: Optimum", ControlType: "Text"), Ms: 1500)
            ]
        };

        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 100 }).RunAsync(list);
        var picked = run.Steps.Single(s => s.StepId == "picked");

        Assert.Equal(StepStatus.Done, run.Steps.Single(s => s.StepId == "options").Status);
        Assert.Equal(StepStatus.Failed, picked.Status);
        Assert.Contains("The closest was Text \"Picked: Options\"", picked.Error);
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
