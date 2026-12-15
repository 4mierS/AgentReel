using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Editing.Style;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// A3 on screen: starts the built Studio on a synthetic recording (English, then German), adds a caption, a highlight,
/// an arrow and a number badge through UI Automation and saves PNG screenshots of the editor with the new style controls
/// and the BRAND panel. CI uploads them (build.yml, artifact "screenshots") for Amir to look at; nobody has seen
/// these controls on screen otherwise. The test checks that each control is there and each screenshot was taken.
/// </summary>
[Collection("Stdio")]
public sealed class StudioOverlayScreenshotTests : IDisposable
{
    private const int FrameWidth = 960;
    private const int FrameHeight = 600;

    /// <summary>
    /// Where the screenshots go: RUNNER_TEMP\glasstake-screenshots on GitHub Actions (build.yml's "Upload screenshots"
    /// step, artifact "screenshots"), else the temp folder.
    /// </summary>
    public static string ScreenshotFolder => Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") is { Length: > 0 } runner ? runner : Path.Combine(Path.GetTempPath(), "Glasstake.Tests"), "glasstake-screenshots");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "Glasstake.Tests", "A3-shots-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [StdioDesktopFact]
    public void Studio_shows_the_overlay_style_and_brand_controls_in_english_and_german()
    {
        using var desktop = DesktopLock.Take(TimeSpan.FromMinutes(5));
        var studio = Path.Combine(AppContext.BaseDirectory, "Glasstake.Studio.exe");
        Assert.True(File.Exists(studio), $"Studio was not built next to the tests: {studio}");

        var recordings = Path.Combine(_root, "Recordings");
        var brands = Path.Combine(_root, "Brands");
        var recording = SaveRecording(Path.Combine(recordings, "A3 sample"));
        Directory.CreateDirectory(ScreenshotFolder);

        //A default brand, so captions and marks take its colors and the BRAND panel lists it.
        Brands.Save(new Brand("Acme", new VideoStyle("#0EA5E9", "#2563EB"), new OverlayStyle(Font: "Georgia", Color: "#14B8A6", FadeInMs: 200)), Path.Combine(brands, "default.json"));

        foreach (var language in new[] { "en", "de" })
        {
            var shots = Shoot(studio, recording.Folder, recordings, brands, language);
            Assert.All(shots, shot => Assert.True(new FileInfo(shot).Length > 10_000, $"{shot} looks empty."));
        }
    }

    private List<string> Shoot(string studio, string folder, string recordings, string brands, string language)
    {
        var info = new ProcessStartInfo(studio) { UseShellExecute = false };
        info.ArgumentList.Add("edit");
        info.ArgumentList.Add(folder);
        info.Environment["GLASSTAKE_RECORDINGS"] = recordings;
        info.Environment["GLASSTAKE_SHOTLISTS"] = Path.Combine(_root, "ShotLists");
        info.Environment["GLASSTAKE_BRANDS"] = brands;
        info.Environment["GLASSTAKE_LANGUAGE"] = language;

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Studio did not start.");
        var shots = new List<string>();

        try
        {
            var window = Wait(() => AutomationElement.RootElement.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id)), "the Studio window");

            if (window.TryGetCurrentPattern(WindowPattern.Pattern, out var pattern))
                ((WindowPattern)pattern).SetWindowVisualState(WindowVisualState.Maximized);

            var caption = Wait(() => Enabled(Find(window, "CaptionButton")), "the caption button");

            //Frames decode and the inspector fills.
            Thread.Sleep(2500);
            shots.Add(Save(window, language, "1-brand"));

            //A caption: the draft shows the caption and style panels; text through the value pattern.
            Invoke(caption);
            var box = Wait(() => Find(window, "CaptionBox"), "the caption text box");
            ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue(language == "de" ? "Klick auf Exportieren" : "Click Export");
            Thread.Sleep(800);
            shots.Add(Save(window, language, "2-caption"));
            Scroll(window, 45);
            shots.Add(Save(window, language, "3-caption-style"));

            Invoke(Wait(() => Enabled(Find(window, "HighlightButton")), "the highlight button"));
            Thread.Sleep(800);
            Scroll(window, 0);
            shots.Add(Save(window, language, "4-highlight-style"));

            Invoke(Wait(() => Enabled(Find(window, "ArrowButton")), "the arrow button"));
            Thread.Sleep(800);
            Scroll(window, 0);
            shots.Add(Save(window, language, "5-arrow"));

            Invoke(Wait(() => Enabled(Find(window, "BadgeButton")), "the number button"));
            Thread.Sleep(800);
            Scroll(window, 0);
            shots.Add(Save(window, language, "6-badge"));
        }
        finally
        {
            //Unsaved edits would ask before closing; the test's recording is thrown away anyway.
            if (!process.HasExited)
                process.Kill(true);

            process.WaitForExit(10_000);
        }

        return shots;
    }

    private static AutomationElement? Find(AutomationElement window, string id) =>
        window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    private static AutomationElement? Enabled(AutomationElement? element) => element is { Current.IsEnabled: true } ? element : null;

    private static void Invoke(AutomationElement element) => ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static void Scroll(AutomationElement window, double percent)
    {
        if (Find(window, "InspectorScroll") is { } scroll && scroll.TryGetCurrentPattern(ScrollPattern.Pattern, out var pattern) && ((ScrollPattern)pattern).Current.VerticallyScrollable)
        {
            ((ScrollPattern)pattern).SetScrollPercent(ScrollPattern.NoScroll, percent);
            Thread.Sleep(400);
        }
    }

    private static AutomationElement Wait(Func<AutomationElement?> find, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            try
            {
                if (find() is { } found)
                    return found;
            }
            catch (ElementNotAvailableException)
            {
            }

            if (DateTime.UtcNow > until)
                throw new TimeoutException($"Studio did not show {what} within 30 s.");

            Thread.Sleep(250);
        }
    }

    /// <summary>
    /// The window as PNG (PrintWindow, so other windows never show), named A3-&lt;language&gt;-&lt;name&gt;.png.
    /// </summary>
    private static string Save(AutomationElement window, string language, string name)
    {
        var hwnd = new IntPtr(window.Current.NativeWindowHandle);
        var path = Path.Combine(ScreenshotFolder, $"A3-{language}-{name}.png");
        var bitmap = Render(hwnd) ?? throw new InvalidOperationException($"The window could not be rendered for {name}.");

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using (var stream = File.Create(path))
            encoder.Save(stream);

        return path;
    }

    /// <summary>
    /// A recording that looks a little like an app window: a title bar, a toolbar with buttons, a list.
    /// </summary>
    private static Recording SaveRecording(string folder)
    {
        Directory.CreateDirectory(folder);
        var recording = new Recording(folder) { Width = FrameWidth, Height = FrameHeight };

        for (var i = 0; i < 3; i++)
        {
            var visual = new DrawingVisual();

            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6)), null, new Rect(0, 0, FrameWidth, FrameHeight));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)), null, new Rect(0, 0, FrameWidth, 40));

                for (var b = 0; b < 4; b++)
                    dc.DrawRoundedRectangle(new SolidColorBrush(b == i ? Color.FromRgb(0x3B, 0x82, 0xF6) : Colors.White), new Pen(Brushes.LightGray, 1), new Rect(20 + b * 130, 60, 110, 34), 4, 4);

                for (var r = 0; r < 8; r++)
                    dc.DrawRectangle(r % 2 == 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)), null, new Rect(20, 120 + r * 50, FrameWidth - 40, 50));
            }

            var bitmap = new RenderTargetBitmap(FrameWidth, FrameHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);

            var path = Path.Combine(folder, $"{i}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            recording.Frames.Add(new RecordedFrame(path, 1500) { Index = i });
        }

        recording.Save();
        return recording;
    }

    #region PrintWindow

    private static BitmapSource? Render(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect))
            return null;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;

        if (width <= 0 || height <= 0)
            return null;

        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(dc, bitmap);

        try
        {
            if (!PrintWindow(hwnd, dc, 2))
                return null;

            SelectObject(dc, old);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

            //PrintWindow leaves alpha at 0; a screenshot is opaque.
            var opaque = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return opaque;
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    #endregion
}
