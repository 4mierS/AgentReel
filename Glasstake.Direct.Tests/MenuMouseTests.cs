using System.Diagnostics;
using System.IO;
using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// U2, P11: a real mouse click on a Win32 menu bar item opens its popup menu while the run's input watch (a low-level
/// mouse hook) is active, the menu stays open for the next step, and the cursor goes back where it was. Notepad++'s menu
/// bar refuses Expand, so its menus are opened this way (docs/dogfood.md F23).
/// </summary>
[Collection("Desktop")]
public class MenuMouseTests
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.WinForms.exe");

    [DesktopFact]
    public async Task A_mouse_click_on_a_menu_bar_item_opens_its_menu_while_the_input_watch_runs()
    {
        using var process = Process.Start(new ProcessStartInfo(SampleApp, "--menus") { UseShellExecute = false })!;

        try
        {
            var uia = new Uia(process.Id);
            var tools = (await uia.FindAsync(new Locator(Name: "Tools", ControlType: "MenuItem"), 10_000, CancellationToken.None)).Element
                ?? throw new Xunit.Sdk.XunitException("No Tools menu. " + uia.DescribeWindows());

            //A slow first hook callback (as the player's own watch) used to let the cursor restore overtake the click.
            using var watch = InputWatch.Start();
            var before = Native.Cursor();

            uia.ClickWithMouse(tools, 1);
            await Task.Delay(300);

            var item = (await uia.FindAsync(new Locator(Name: "Benchmark", ControlType: "MenuItem"), 3000, CancellationToken.None)).Element
                ?? throw new Xunit.Sdk.XunitException("The Tools menu did not open (or closed again). " + uia.DescribeWindows());
            Assert.True(Uia.IsPopupMenu(item.TopWindow) || item.Info.Path.Any(a => a.StartsWith("Menu", StringComparison.Ordinal)), string.Join(" / ", item.Info.Path));

            //The restore travels after the click, as an absolute move: the cursor ends where it was (a pixel off at most).
            if (before is var (x, y) && Native.Cursor() is var (nx, ny))
                Assert.True(Math.Abs(nx - x) <= 1 && Math.Abs(ny - y) <= 1, $"Cursor at {nx},{ny}, was {x},{y}.");
        }
        finally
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
}
