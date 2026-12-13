using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Style;
using Glasstake.Export;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// The look of a video (style.json): the model, where it is kept, the pixels it paints (synthetic frames, no desktop)
/// and the MCP tools.
/// </summary>
public sealed class StyleTests : IDisposable
{
    private const uint Window = 0xFF336699;

    private readonly List<string> _folders = [];

    public void Dispose()
    {
        foreach (var folder in _folders.Where(Directory.Exists))
            Directory.Delete(folder, true);
    }

    private static uint[] Flat(int width, int height, uint color = Window) => Enumerable.Repeat(color, width * height).ToArray();

    private static byte Red(uint pixel) => (byte)(pixel >> 16);

    private static int Brightness(uint pixel) => (byte)(pixel >> 16) + (byte)(pixel >> 8) + (byte)pixel;

    [Fact]
    public void The_style_round_trips_through_json_with_normalized_values()
    {
        var folder = NewFolder();
        var style = new VideoStyle("#abcdef", "112233", 405, 20, 8, 30, 12, -4, "32x18");

        style.Save(folder);
        var loaded = VideoStyle.Load(folder);

        Assert.Equal(new VideoStyle("#ABCDEF", "#112233", 45, 20, 8, 30, 12, -4, "16:9"), loaded);
        Assert.Contains("\"cornerRadius\": 8", File.ReadAllText(Path.Combine(folder, VideoStyle.FileName)));

        //A flat background stays flat: a missing backgroundTo would read as the default gradient end.
        new VideoStyle("#FFFFFF", null).Save(folder);
        Assert.Equal(new VideoStyle("#FFFFFF", null), VideoStyle.Load(folder));

        Assert.True(VideoStyle.Delete(folder));
        Assert.Null(VideoStyle.Load(folder));
        Assert.False(VideoStyle.Delete(folder));
    }

    [Fact]
    public void Bad_values_are_refused_with_a_reason()
    {
        Assert.Throws<ArgumentException>(() => (VideoStyle.Default with { Padding = -1 }).Validate());
        Assert.Throws<ArgumentException>(() => (VideoStyle.Default with { CornerRadius = 501 }).Validate());
        Assert.Throws<ArgumentException>(() => (VideoStyle.Default with { Shadow = 101 }).Validate());
        Assert.Throws<ArgumentException>(() => (VideoStyle.Default with { Background = "blue-ish" }).Validate());
        Assert.Throws<ArgumentException>(() => (VideoStyle.Default with { Aspect = "wide" }).Validate());

        //A broken file counts as no look, it does not break exports.
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, VideoStyle.FileName), "{ \"padding\": -5 }");
        Assert.Null(VideoStyle.Load(folder));
    }

    [Fact]
    public void The_window_sits_centered_on_the_background_with_its_pixels_unchanged()
    {
        var style = new VideoStyle("#FFFFFF", null, Padding: 10, CornerRadius: 0, Shadow: 0);
        var renderer = new StyleRenderer(style);
        var source = Flat(40, 30);
        source[0] = 0xFFFF0000;

        var (pixels, width, height) = renderer.Render(source, 40, 30);

        Assert.Equal((60, 50), (width, height));
        Assert.Equal((10, 10), renderer.Offset(40, 30));
        Assert.Equal(0xFFFFFFFF, pixels[0]);
        Assert.Equal(0xFFFF0000, pixels[10 * width + 10]);
        Assert.Equal(Window, pixels[25 * width + 30]);
        Assert.Equal(Window, pixels[39 * width + 49]);
        Assert.Equal(0xFFFFFFFF, pixels[40 * width + 50]);
    }

    [Fact]
    public void Rounded_corners_show_the_background_and_blend_their_edge()
    {
        var renderer = new StyleRenderer(new VideoStyle("#FFFFFF", null, Padding: 0, CornerRadius: 10, Shadow: 0));
        var (pixels, width, height) = renderer.Render(Flat(40, 30), 40, 30);

        //The outermost corner pixel is background, the middle of the window is the window, the edge of the arc is mixed.
        foreach (var corner in new[] { 0, width - 1, (height - 1) * width, height * width - 1 })
            Assert.Equal(0xFFFFFFFF, pixels[corner]);

        Assert.Equal(Window, pixels[15 * width + 20]);
        Assert.Equal(Window, pixels[15 * width]);
        Assert.Equal(Window, pixels[10 * width + 10]);

        var edge = pixels[1 * width + 4];
        Assert.InRange(Red(edge), 0x34, 0xFE);

        //The four corners are mirror images.
        var mask = StyleRenderer.RoundedMask(40, 30, 10);
        for (var y = 0; y < 10; y++)
            for (var x = 0; x < 10; x++)
                Assert.Equal(mask[y * 40 + x], mask[(29 - y) * 40 + (39 - x)]);
    }

    [Fact]
    public void The_shadow_darkens_the_background_below_the_window_more_than_above()
    {
        var renderer = new StyleRenderer(new VideoStyle("#FFFFFF", null, Padding: 30, CornerRadius: 6, Shadow: 60, ShadowBlur: 12, ShadowOffset: 8));
        var (pixels, width, _) = renderer.Render(Flat(80, 40), 80, 40);
        var middle = 30 + 40;

        var below = pixels[(30 + 40 + 4) * width + middle];
        var above = pixels[(30 - 4) * width + middle];

        Assert.True(Brightness(below) < Brightness(above), $"below {below:X8}, above {above:X8}");
        Assert.True(Brightness(below) < 3 * 255);
        Assert.Equal(0xFFFFFFFFu, pixels[0]);
    }

    [Fact]
    public void The_gradient_runs_from_the_first_to_the_second_color()
    {
        var renderer = new StyleRenderer(new VideoStyle("#000000", "#FF0000", GradientAngle: 0, Padding: 50, CornerRadius: 0, Shadow: 0));
        var (pixels, width, _) = renderer.Render(Flat(10, 10), 10, 10);

        Assert.True(Red(pixels[0]) < 3, $"left {pixels[0]:X8}");
        Assert.True(Red(pixels[width - 1]) > 252, $"right {pixels[width - 1]:X8}");
        Assert.InRange(Red(pixels[width / 2]), 120, 136);

        //Left to right only: every row is the same.
        Assert.Equal(pixels.AsSpan(0, width).ToArray(), pixels.AsSpan(5 * width, width).ToArray());
    }

    [Theory]
    [InlineData("16:9", 100, 100, 356, 200)]
    [InlineData("16:9", 400, 100, 500, 282)]
    [InlineData("1:1", 300, 100, 400, 400)]
    [InlineData("4:3", 100, 100, 267, 200)]
    public void An_aspect_widens_the_padding_to_the_shape(string aspect, int w, int h, int width, int height)
    {
        var renderer = new StyleRenderer(VideoStyle.Default with { Padding = 50, Aspect = aspect });
        Assert.Equal((width, height), renderer.OutputSize(w, h));

        var (left, top) = renderer.Offset(w, h);
        Assert.True(left >= 50 && top >= 50);
    }

    [Fact]
    public void The_same_frame_and_style_give_the_same_pixels()
    {
        var source = new uint[120 * 80];
        var random = new Random(7);

        for (var i = 0; i < source.Length; i++)
            source[i] = 0xFF000000 | (uint)random.Next(0x1000000);

        var first = new StyleRenderer(VideoStyle.Default with { Aspect = "16:9" }).Render(source, 120, 80).Pixels;
        var again = new StyleRenderer(VideoStyle.Default with { Aspect = "16:9" }).Render(source, 120, 80).Pixels;
        Assert.Equal(first, again);

        //A known value pins the math down: a change in rounding shows up here.
        var renderer = new StyleRenderer(VideoStyle.Default);
        var flat = renderer.Render(Flat(120, 80), 120, 80);
        Assert.Equal(0xFF5B6CF9u, flat.Pixels[0]);
        Assert.Equal(0xFFA855F7u, flat.Pixels[^1]);
        Assert.Equal(Window, flat.Pixels[(48 + 40) * flat.Width + 48 + 60]);
    }

    [Fact]
    public void The_look_of_a_hand_recording_is_shared_by_its_edits()
    {
        var original = SaveRecording(40, 30);
        var edit = SaveRecording(40, 30);
        ReviewFiles.WriteEdit(edit.Folder, new EditRecord(original.Id, original.Id, "trim", ["Trimmed"], [new SourceSpan(0, 100)], [], DateTime.Now));

        Assert.Equal(new StyleLocation(original.Folder, null), StyleLocation.Of(original));
        Assert.Equal(new StyleLocation(original.Folder, null), StyleLocation.Of(edit));

        var root = NewFolder();
        var shotList = StyleLocation.ForShotList("invoice-export", new ShotListStore(root));
        Assert.Equal(new StyleLocation(Path.Combine(root, "invoice-export"), "invoice-export"), shotList);
    }

    [Fact]
    public void Exports_apply_the_look_then_the_preset_size()
    {
        var recording = SaveRecording(200, 100);
        var style = new VideoStyle("#FFFFFF", null, Padding: 20, CornerRadius: 0, Shadow: 0);

        var plain = RecordingExport.RequestFor(recording, new ExportSettings(ExportFormat.Gif), null, "out.gif");
        Assert.Null(plain.Painter);
        Assert.Equal((200, 100), plain.OutputSize);

        var styled = RecordingExport.RequestFor(recording, new ExportSettings(ExportFormat.Gif), style, "out.gif");
        Assert.Equal((240, 140), styled.OutputSize);

        var small = RecordingExport.RequestFor(recording, ExportChoices.Resolve(null, ExportFormat.Mp4, maxWidth: 121), style, "out.mp4");
        Assert.Equal((120, 70), small.OutputSize);

        //The default export picks up the recording's style.json.
        style.Save(recording.Folder);
        Assert.Equal((240, 140), RecordingExport.RequestFor(recording, ExportFormat.Gif, "out.gif").OutputSize);
    }

    [Fact]
    public void A_styled_gif_export_has_the_window_inside_the_background()
    {
        var recording = SaveRecording(60, 40);
        var output = Path.Combine(recording.Folder, "styled.gif");

        RecordingExport.ExportAsync(recording, new ExportSettings(ExportFormat.Gif), new VideoStyle("#FFFFFF", null, Padding: 10, CornerRadius: 0, Shadow: 0), output).GetAwaiter().GetResult();

        var frame = new GifBitmapDecoder(new Uri(output), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new uint[80 * 60];
        bitmap.CopyPixels(pixels, 80 * 4, 0);

        Assert.Equal((80, 60), (frame.PixelWidth, frame.PixelHeight));
        Assert.Equal(0xFFFFFFFFu, pixels[0]);
        Assert.Equal(Window, pixels[30 * 80 + 40]);
    }

    [Fact]
    public void The_tools_set_show_and_remove_the_look_of_a_recording()
    {
        var recording = SaveRecording(64, 48);
        var tools = new StyleTools(new RecordingSession(new NoCapture(), NullLogger<RecordingSession>.Instance));

        var none = tools.GetStyle(recording.Id).ToList();
        Assert.Contains("none", ((TextContentBlock)none[0]).Text);
        Assert.IsType<ImageContentBlock>(none[1]);

        var set = tools.SetStyle(recording.Id, background: "ocean", padding: 16, aspect: "16:9").ToList();
        Assert.Contains("Look saved", ((TextContentBlock)set[0]).Text);
        Assert.Equal(new VideoStyle("#0EA5E9", "#2563EB", Padding: 16, Aspect: "16:9"), VideoStyle.Load(recording.Folder));

        tools.SetStyle(recording.Id, background: "navy", cornerRadius: 0);
        Assert.Equal(new VideoStyle("#000080", null, Padding: 16, CornerRadius: 0, Aspect: "16:9"), VideoStyle.Load(recording.Folder));

        tools.SetStyle(recording.Id, backgroundTo: "#FFFFFF", aspect: "none");
        Assert.Equal(new VideoStyle("#000080", "#FFFFFF", Padding: 16, CornerRadius: 0), VideoStyle.Load(recording.Folder));

        Assert.Throws<McpException>(() => tools.SetStyle(recording.Id, padding: -3));
        Assert.Throws<McpException>(() => tools.SetStyle(recording.Id, background: "not a color"));

        tools.SetStyle(recording.Id, remove: true);
        Assert.Null(VideoStyle.Load(recording.Folder));
    }

    private string NewFolder()
    {
        var folder = Path.Combine(TestFolders.Recordings, "..", "Style-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        _folders.Add(Path.GetFullPath(folder));
        return folder;
    }

    /// <summary>
    /// A recording of two flat frames in the test recording folder.
    /// </summary>
    private Recording SaveRecording(int width, int height)
    {
        var folder = RecordingStore.FolderOf("Style " + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        _folders.Add(folder);

        var recording = new Recording(folder) { Width = width, Height = height };

        for (var i = 0; i < 2; i++)
        {
            var path = Path.Combine(folder, $"{i}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, Flat(width, height), width * 4)));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            recording.Frames.Add(new RecordedFrame(path, 100) { Index = i });
        }

        recording.Save();
        return recording;
    }

    private sealed class NoCapture : ICaptureService
    {
        public bool IsRecording => false;

        public IReadOnlyList<CaptureTarget> ListTargets() => [];

        public Task StartAsync(CaptureOptions options, string folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public CaptureProgress? GetProgress() => null;

        public Task<CaptureResult> StopAsync() => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
