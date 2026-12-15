using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Editing.Cursor;
using Glasstake.Editing.Shots;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// The presentable cursor (A4) on a real take: films the WPF sample over stdio, switches the cursor on with set_cursor,
/// and checks that the ripple shows at the click frames. Then opens the take in Studio in English and German and saves
/// screenshots of the CURSOR panel. Every picture goes to <see cref="Screenshots.Folder"/> (a CI artifact).
/// </summary>
[Collection("Stdio")]
public sealed class StdioCursorTests
{
    private const string ListName = "stdio-cursor";

    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    private static readonly string[] ClickSteps = ["refresh", "export", "save"];

    private static string ShotListJson() => new JsonObject
    {
        ["name"] = ListName,
        ["description"] = "Export an invoice in the WPF sample app, with the presentable cursor (stdio test).",
        ["app"] = new JsonObject { ["path"] = SampleApp, ["windowTitle"] = "Glasstake Sample" },
        ["steps"] = new JsonArray
        {
            new JsonObject { ["id"] = "open", ["action"] = "launch" },
            new JsonObject { ["id"] = "refresh", ["action"] = "click", ["target"] = new JsonObject { ["automationId"] = "RefreshButton", ["name"] = "Refresh", ["controlType"] = "Button" } },
            new JsonObject { ["id"] = "customer", ["action"] = "type", ["target"] = new JsonObject { ["automationId"] = "CustomerBox", ["controlType"] = "Edit" }, ["text"] = "Acme Corp" },
            new JsonObject { ["id"] = "export", ["action"] = "click", ["target"] = new JsonObject { ["automationId"] = "ExportButton", ["controlType"] = "Button" }, ["expect"] = new JsonObject { ["windowTitle"] = "Export" } },
            new JsonObject { ["id"] = "format", ["action"] = "select", ["target"] = new JsonObject { ["automationId"] = "FormatBox", ["controlType"] = "ComboBox" }, ["text"] = "PNG" },
            new JsonObject { ["id"] = "save", ["action"] = "click", ["target"] = new JsonObject { ["name"] = "Save", ["controlType"] = "Button", ["window"] = "Export" } },
            new JsonObject { ["id"] = "saved", ["action"] = "waitFor", ["target"] = new JsonObject { ["name"] = "Saved invoice-acme-corp.png", ["controlType"] = "Text" }, ["ms"] = 5000 }
        }
    }.ToJsonString();

    [StdioDesktopFact]
    public async Task A_filmed_take_shows_the_ripple_at_its_clicks_and_Studio_shows_the_cursor_panel()
    {
        using var desktop = DesktopLock.Take(TimeSpan.FromMinutes(10));
        using var scratch = new StdioScratch();
        var started = DateTime.Now;
        await using var client = StdioClient.Start(scratch.Recordings, scratch.ShotLists, scratch.Root);

        try
        {
            await client.InitializeAsync();
            Assert.Contains($"Saved \"{ListName}\"", StdioClient.Text(await client.CallOkAsync("save_shot_list", new JsonObject { ["shotList"] = ShotListJson() })));

            var film = StdioClient.Text(await client.CallOkAsync("film_shot_list", new JsonObject { ["name"] = ListName, ["stepDelayMs"] = 400, ["framerate"] = 15 }, TimeSpan.FromMinutes(5)));
            var filmed = Regex.Match(film, $"Filmed \"{ListName}\" as recording '([^']+)'");
            Assert.True(filmed.Success, film);
            var takeId = filmed.Groups[1].Value;

            //No settings yet: nothing drawn.
            Assert.Contains("none.", StdioClient.Text(await client.CallOkAsync("get_cursor", new JsonObject { ["shotList"] = ListName })));

            var set = await client.CallOkAsync("set_cursor", new JsonObject { ["shotList"] = ListName, ["scale"] = 2, ["previewWidth"] = 640 });
            var setText = StdioClient.Text(set);
            Assert.Contains("Cursor saved; every export draws it.", setText);
            Assert.Contains($"is a take: the cursor glides to its {ClickSteps.Length} clicks", setText);
            Screenshots.Save("cursor-set_cursor-preview.png", Image(set));
            Assert.True(File.Exists(Path.Combine(scratch.ShotLists, ListName, CursorSettings.FileName)));

            //The take knows where and when each click step clicked.
            using var store = RecordingStore.Use(scratch.Recordings);
            var recording = Recording.Load(RecordingStore.FolderOf(takeId))!;
            var take = ShotTake.Load(recording.Folder)!;
            //This process does not use the scratch shot list folder (only the server does): read its cursor.json.
            var settings = CursorSettings.Load(Path.Combine(scratch.ShotLists, ListName));
            Assert.NotNull(settings);
            Assert.Equal(2, settings.Scale);

            foreach (var id in ClickSteps)
            {
                var step = take.Find(id)!;
                var click = step.Click;
                Assert.True(click != null, $"Step {id} has no click: {JsonSerializer.Serialize(step)}");
                Assert.InRange(click.Ms, step.StartMs, step.EndMs);
                Assert.NotNull(step.Element);
                Assert.InRange(click.X, step.Element.Value.X, step.Element.Value.X + step.Element.Value.Width);
                Assert.InRange(click.Y, step.Element.Value.Y, step.Element.Value.Y + step.Element.Value.Height);

                //Just after the click the ripple shows around the click point; the take itself has no cursor there.
                var at = click.Ms + CursorMotion.EffectMs / 4;
                var raw = CursorPreview.Render(recording, null, recording.Width, at)!.Value;
                var drawn = CursorPreview.Render(recording, settings, recording.Width, at)!.Value;
                Assert.True(drawn.Drawn);

                var changed = Changed(Pixels(raw.Image), Pixels(drawn.Image), raw.Image.PixelWidth, click.X, click.Y, 60);
                Assert.True(changed > 200, $"Step {id}: only {changed} pixels around the click changed at {at} ms.");
                Assert.True(Orange(Pixels(drawn.Image), raw.Image.PixelWidth, click.X, click.Y, 60) > Orange(Pixels(raw.Image), raw.Image.PixelWidth, click.X, click.Y, 60) + 20, $"Step {id}: no ripple at {at} ms.");

                Screenshots.Save($"cursor-{id}-as-filmed.png", raw.Image);
                Screenshots.Save($"cursor-{id}-with-cursor.png", drawn.Image);
            }

            //The export draws it: more frames than the take (split where the cursor moves).
            var export = StdioClient.Json(await client.CallOkAsync("export", new JsonObject { ["recordingId"] = takeId, ["format"] = "gif" }, TimeSpan.FromMinutes(3)));
            var path = Prop(export, "path").GetString()!;
            Assert.True(File.Exists(path), path);
            Assert.True(Prop(export, "frames").GetInt32() > recording.Frames.Count, export.GetRawText());
            File.Copy(path, Path.Combine(Screenshots.Folder, "cursor-take.gif"), true);

            //Studio's CURSOR panel in both languages.
            StudioShot(recording.Folder, "en", "CURSOR", scratch);
            StudioShot(recording.Folder, "de", "MAUSZEIGER", scratch);
        }
        finally
        {
            SampleApps.KillStartedAfter(started);
            KillStudios(started);
        }
    }

    /// <summary>
    /// Opens the recording in Studio's editor in <paramref name="language"/>, scrolls the inspector to the CURSOR panel
    /// and saves the window and the panel as PNG.
    /// </summary>
    private static void StudioShot(string folder, string language, string section, StdioScratch scratch)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Glasstake.Studio.exe")) { UseShellExecute = false };
        info.ArgumentList.Add("edit");
        info.ArgumentList.Add(folder);
        info.Environment["GLASSTAKE_LANGUAGE"] = language;
        info.Environment["GLASSTAKE_RECORDINGS"] = scratch.Recordings;
        info.Environment["GLASSTAKE_SHOTLISTS"] = scratch.ShotLists;

        using var studio = Process.Start(info)!;

        try
        {
            var window = Wait(() => AutomationElement.RootElement.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, studio.Id)), "Studio's window");
            var toggle = Wait(() => window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "CursorSwitch")), "the cursor switch");
            Wait(() => window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, section)), $"the section title \"{section}\"");

            //Shot list settings exist and are on, so the controls show.
            Assert.True(toggle.TryGetCurrentPattern(TogglePattern.Pattern, out var toggled) && ((TogglePattern)toggled).Current.ToggleState == ToggleState.On, "The cursor switch is off.");
            Assert.NotNull(window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "CursorScaleSlider")));

            ScrollTo(toggle);
            Thread.Sleep(1500);

            var hwnd = new IntPtr(window.Current.NativeWindowHandle);
            var image = WindowShot.Capture(hwnd);
            Assert.NotNull(image);
            Screenshots.Save($"studio-cursor-{language}.png", image);

            //The panel: from a little above the switch down to its hints, inspector wide.
            var windowBox = window.Current.BoundingRectangle;
            var box = toggle.Current.BoundingRectangle;
            var scale = image.PixelWidth / windowBox.Width;
            var left = (int)Math.Max(0, (box.X - windowBox.X - 24) * scale);
            var top = (int)Math.Max(0, (box.Y - windowBox.Y - 90) * scale);
            var width = (int)Math.Min(image.PixelWidth - left, 420 * scale);
            var height = (int)Math.Min(image.PixelHeight - top, 560 * scale);

            if (width > 0 && height > 0)
                Screenshots.Save($"studio-cursor-panel-{language}.png", new CroppedBitmap(image, new Int32Rect(left, top, width, height)));
        }
        finally
        {
            try
            {
                studio.Kill(true);
                studio.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    /// <summary>
    /// Scrolls the nearest scrolling ancestor until the element is on screen in its upper part.
    /// </summary>
    private static void ScrollTo(AutomationElement element)
    {
        var walker = TreeWalker.ControlViewWalker;
        var parent = walker.GetParent(element);

        while (parent != null && !parent.TryGetCurrentPattern(ScrollPattern.Pattern, out _))
            parent = walker.GetParent(parent);

        if (parent == null || !parent.TryGetCurrentPattern(ScrollPattern.Pattern, out var found))
            return;

        var scroll = (ScrollPattern)found;

        if (!scroll.Current.VerticallyScrollable)
            return;

        var view = parent.Current.BoundingRectangle;

        for (var percent = 0.0; percent <= 100; percent += 5)
        {
            scroll.SetScrollPercent(ScrollPattern.NoScroll, percent);
            Thread.Sleep(80);
            var box = element.Current.BoundingRectangle;

            if (!element.Current.IsOffscreen && box.Y >= view.Y && box.Y < view.Y + view.Height / 3)
                return;
        }
    }

    private static T Wait<T>(Func<T?> find, string what) where T : class
    {
        var until = DateTime.UtcNow.AddSeconds(45);

        while (DateTime.UtcNow < until)
        {
            try
            {
                if (find() is { } found)
                    return found;
            }
            catch (ElementNotAvailableException)
            {
            }

            Thread.Sleep(300);
        }

        throw new TimeoutException($"Studio did not show {what}.");
    }

    private static void KillStudios(DateTime started)
    {
        foreach (var process in Process.GetProcessesByName("Glasstake.Studio"))
        {
            try
            {
                if (process.StartTime >= started.AddSeconds(-1))
                    process.Kill(true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    private static JsonElement Prop(JsonElement element, string name) =>
        element.EnumerateObject().First(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static BitmapSource Image(JsonElement result)
    {
        var image = StdioClient.Blocks(result).First(f => f.GetProperty("type").GetString() == "image");
        var bytes = Convert.FromBase64String(image.GetProperty("data").GetString()!);
        return BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
    }

    private static uint[] Pixels(BitmapSource image)
    {
        var source = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new uint[source.PixelWidth * source.PixelHeight];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return pixels;
    }

    private static IEnumerable<int> Around(int length, int width, int x, int y, int radius)
    {
        var height = length / width;

        for (var py = Math.Max(0, y - radius); py < Math.Min(height, y + radius); py++)
            for (var px = Math.Max(0, x - radius); px < Math.Min(width, x + radius); px++)
                yield return py * width + px;
    }

    private static int Changed(uint[] a, uint[] b, int width, int x, int y, int radius) => Around(a.Length, width, x, y, radius).Count(c => a[c] != b[c]);

    /// <summary>
    /// Pixels near the click color (#FFB020) blended over anything: much more red than blue.
    /// </summary>
    private static int Orange(uint[] pixels, int width, int x, int y, int radius) =>
        Around(pixels.Length, width, x, y, radius).Count(c => ((pixels[c] >> 16) & 0xFF) > 170 && ((pixels[c] >> 16) & 0xFF) - (pixels[c] & 0xFF) > 70);
}

/// <summary>
/// Where desktop tests save screenshots for people to look at: GLASSTAKE_SCREENSHOTS, else
/// RUNNER_TEMP\glasstake-screenshots on GitHub Actions (uploaded as an artifact), else the temp folder.
/// </summary>
internal static class Screenshots
{
    public static string Folder
    {
        get
        {
            var folder = Environment.GetEnvironmentVariable("GLASSTAKE_SCREENSHOTS") is { Length: > 0 } configured
                ? configured
                : Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") is { Length: > 0 } runner ? runner : Path.Combine(Path.GetTempPath(), "Glasstake.Tests"), "glasstake-screenshots");

            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    public static void Save(string name, BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));

        using var stream = File.Create(Path.Combine(Folder, name));
        encoder.Save(stream);
    }
}

/// <summary>
/// A window as it shows, also when other windows cover it (PrintWindow with full content).
/// </summary>
internal static class WindowShot
{
    public static BitmapSource? Capture(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return null;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);

        try
        {
            if (!PrintWindow(hwnd, memory, 2))
                return null;

            SelectObject(memory, old);
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);
}
