using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Zoom;
using Xunit;
using Xunit.Abstractions;
using DirectBox = Glasstake.Direct.Box;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// Studio's ZOOM panel on screen (A2), in English and German, for a take filmed from a shot list and for a hand
/// recording: starts the built Studio with GLASSTAKE_SCREENSHOT, which saves the window and the panel as PNG and quits.
/// The PNGs go to screenshots/ at the repository root (uploaded by the Build workflow) so Amir can look at the control
/// without running it. Needs a desktop (Windows CI has one); takes the desktop lock.
/// </summary>
public sealed class ZoomStudioScreenshotTests(ITestOutputHelper output)
{
    private const int Width = 960;
    private const int Height = 600;

    [Theory]
    [InlineData("en", true)]
    [InlineData("de", true)]
    [InlineData("en", false)]
    [InlineData("de", false)]
    public void The_zoom_panel_is_shown_and_saved_as_screenshots(string language, bool shotList)
    {
        var studio = StudioPath() ?? throw new FileNotFoundException("Glasstake.Studio.exe is not built (build Glasstake.sln first).");

        using var desktop = DesktopLock.Take(TimeSpan.FromMinutes(10));
        var scratch = Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "ZoomShots-" + Guid.NewGuid().ToString("N")[..8]);
        var recordings = Path.Combine(scratch, "Recordings");
        var shotLists = Path.Combine(scratch, "ShotLists");
        Directory.CreateDirectory(recordings);

        try
        {
            var recording = shotList ? Take(recordings, shotLists) : Hand(recordings);
            var name = $"a2-zoom-{(shotList ? "shotlist" : "hand")}-{language}.png";
            var target = Path.Combine(ScreenshotFolder(), name);
            File.Delete(target);

            var start = new ProcessStartInfo(studio) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(studio)! };
            start.ArgumentList.Add("edit");
            start.ArgumentList.Add(recording.Folder);
            start.Environment["GLASSTAKE_RECORDINGS"] = recordings;
            start.Environment["GLASSTAKE_SHOTLISTS"] = shotLists;
            start.Environment["GLASSTAKE_LANGUAGE"] = language;
            start.Environment["GLASSTAKE_SCREENSHOT"] = target;
            start.Environment["GLASSTAKE_SCREENSHOT_PANEL"] = "ZoomPanel";

            using var process = Process.Start(start)!;

            if (!process.WaitForExit(90_000))
            {
                process.Kill(true);
                throw new TimeoutException("Studio did not save the screenshot within 90 s.");
            }

            Assert.False(File.Exists(target + ".error.txt"), File.Exists(target + ".error.txt") ? File.ReadAllText(target + ".error.txt") : "");
            Assert.True(File.Exists(target), $"No screenshot at {target} (exit code {process.ExitCode}).");

            var panel = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target) + "-panel.png");
            Assert.True(File.Exists(panel), "The panel was not saved on its own.");

            //A real picture, not an empty bitmap.
            var (w, h, colors) = Inspect(panel);
            Assert.True(w > 100 && h > 200, $"The panel is {w}x{h}.");
            Assert.True(colors > 8, "The panel screenshot has almost no colors (nothing drawn?).");
            output.WriteLine($"{target} ({w}x{h} panel)");
        }
        finally
        {
            try
            {
                Directory.Delete(scratch, true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// A take of the shot list "invoice-export" with a zoom on the Export button, held until "saved".
    /// </summary>
    private static Recording Take(string recordings, string shotLists)
    {
        var store = new ShotListStore(shotLists);
        store.Save(new ShotList
        {
            Name = "invoice-export",
            App = new AppTarget(@"C:\Apps\Invoices.exe"),
            Steps =
            [
                new ShotStep("open", ShotAction.Launch, Caption: "Open the invoices"),
                new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", "Customer", "Edit"), "Acme Corp", Caption: "Enter the customer"),
                new ShotStep("export", ShotAction.Click, new Locator("ExportButton", "Export", "Button"), Caption: "Export the invoice"),
                new ShotStep("saved", ShotAction.Pause, Ms: 800, Caption: "Saved")
            ]
        });

        new ShotEdits(
        [
            new AnchoredEdit("zoom-export", AnchorKind.Zoom, new StepAnchor("export", EndStepId: "saved"), FollowElement: true, Padding: 40, ZoomLevel: 2, EaseMs: 500),
            new AnchoredEdit("caption-customer", AnchorKind.Caption, new StepAnchor("customer"), "Enter the customer")
        ]).Save(store.FolderOf("invoice-export"));

        var recording = Frames(recordings, "Take 2026-12-15 10-00-00", 30);
        new ShotTake("invoice-export", new DateTime(2026, 12, 15), new DirectBox(0, 0, Width, Height),
        [
            new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 600, Caption: "Open the invoices"),
            new TakeStep("customer", ShotAction.Type, StepStatus.Done, 600, 1500, new DirectBox(120, 140, 300, 32), Caption: "Enter the customer"),
            new TakeStep("export", ShotAction.Click, StepStatus.Done, 1500, 2200, new DirectBox(760, 520, 140, 40), Caption: "Export the invoice"),
            new TakeStep("saved", ShotAction.Pause, StepStatus.Done, 2200, 3000, Caption: "Saved")
        ]).Save(recording.Folder);

        return Recording.Load(recording.Folder)!;
    }

    /// <summary>
    /// A hand recording with one manual zoom.
    /// </summary>
    private static Recording Hand(string recordings)
    {
        var recording = Frames(recordings, "2026-12-15 10-05-00", 30);
        new ManualZooms([new ManualZoom("zoom-1", 500, 2000, new DirectBox(600, 380, 300, 180), Level: null, EaseMs: 400, Padding: 20)]).Save(recording.Folder);
        return recording;
    }

    /// <summary>
    /// <paramref name="count"/> frames of 100 ms of a made-up invoice window (a title bar, a box, a button), so the
    /// preview shows something to zoom on.
    /// </summary>
    private static Recording Frames(string recordings, string id, int count)
    {
        var recording = new Recording(Path.Combine(recordings, id)) { Width = Width, Height = Height };
        Directory.CreateDirectory(recording.Folder);

        for (var n = 0; n < count; n++)
        {
            var visual = new DrawingVisual();

            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, new System.Windows.Rect(0, 0, Width, Height));
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x5E, 0xC8)), null, new System.Windows.Rect(0, 0, Width, 48));
                context.DrawRectangle(Brushes.White, new Pen(Brushes.Gray, 1), new System.Windows.Rect(120, 140, 300, 32));
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x10, 0x7C, 0x10)), null, new System.Windows.Rect(760, 520, 140, 40));
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)), null, new System.Windows.Rect(120 + n * 8, 300, 40, 40));
            }

            var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);

            var path = Path.Combine(recording.Folder, $"{n}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            recording.Frames.Add(new RecordedFrame(path, 100) { Index = n });
        }

        recording.Save();
        return Recording.Load(recording.Folder)!;
    }

    private static (int Width, int Height, int Colors) Inspect(string path)
    {
        using var stream = File.OpenRead(path);
        BitmapSource source = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];

        if (source.Format != PixelFormats.Bgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var pixels = new uint[source.PixelWidth * source.PixelHeight];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return (source.PixelWidth, source.PixelHeight, pixels.Distinct().Count());
    }

    /// <summary>
    /// screenshots/ at the repository root (next to Glasstake.sln), else in the temp folder.
    /// </summary>
    internal static string ScreenshotFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Glasstake.sln")))
                return Directory.CreateDirectory(Path.Combine(folder.FullName, "screenshots")).FullName;

        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "screenshots")).FullName;
    }

    /// <summary>
    /// The built Studio: Glasstake.Studio/bin of the same configuration (a full app folder), else its exe next to the
    /// tests. Null when none is there.
    /// </summary>
    private static string? StudioPath()
    {
        //bin/<Configuration>/<tfm>/ of the test project → Glasstake.Studio/bin/<Configuration>/<tfm>/.
        var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var configuration = tfm.Parent;
        var root = configuration?.Parent?.Parent?.Parent;

        if (root != null && configuration != null)
        {
            var own = Path.Combine(root.FullName, "Glasstake.Studio", "bin", configuration.Name, tfm.Name, "Glasstake.Studio.exe");

            if (File.Exists(own))
                return own;
        }

        var local = Path.Combine(AppContext.BaseDirectory, "Glasstake.Studio.exe");
        return File.Exists(local) ? local : null;
    }
}
