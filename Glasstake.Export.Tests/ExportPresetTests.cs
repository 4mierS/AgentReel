using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;
using Xunit;

namespace Glasstake.Export.Tests;

public class ExportPresetTests
{
    [Fact]
    public void Every_preset_has_a_stable_id_and_mp4_presets_give_even_sizes()
    {
        Assert.Equal(["youtube", "help-center", "email", "gif-docs"], ExportPresets.All.Select(s => s.Id));

        foreach (var preset in ExportPresets.All.Where(w => w.Settings.Format == ExportFormat.Mp4))
        {
            foreach (var (w, h) in new[] { (3840, 2160), (2561, 1441), (1366, 768), (1001, 701), (333, 999), (1280, 720), (101, 75) })
            {
                var (width, height) = preset.Settings.SizeFor(w, h);
                Assert.True(width % 2 == 0 && height % 2 == 0, $"{preset.Id}: {w}x{h} gave {width}x{height}");
                Assert.True(width <= preset.Settings.MaxWidth && height <= preset.Settings.MaxHeight, $"{preset.Id}: {width}x{height} is too big");
                Assert.True(width <= w && height <= h, $"{preset.Id}: {w}x{h} was scaled up to {width}x{height}");
            }
        }
    }

    [Theory]
    [InlineData("youtube", 2560, 1440, 1920, 1080)]
    [InlineData("youtube", 1280, 800, 1280, 800)]
    [InlineData("help-center", 1920, 1080, 1280, 720)]
    [InlineData("help-center", 1366, 768, 1280, 718)]
    [InlineData("email", 1920, 1080, 854, 480)]
    [InlineData("email", 1200, 800, 720, 480)]
    [InlineData("gif-docs", 1920, 1080, 800, 450)]
    [InlineData("gif-docs", 1001, 701, 800, 560)]
    public void Presets_scale_down_to_fit_keeping_the_aspect_ratio(string id, int w, int h, int width, int height) =>
        Assert.Equal((width, height), ExportPresets.Find(id)!.Settings.SizeFor(w, h));

    [Fact]
    public void Presets_are_found_by_loose_names_and_explicit_values_override_them()
    {
        Assert.Same(ExportPresets.HelpCenter, ExportPresets.Find("Help center"));
        Assert.Same(ExportPresets.GifDocs, ExportPresets.Find("gif_docs"));
        Assert.Null(ExportPresets.Find("vimeo"));

        var settings = ExportChoices.Resolve("youtube", maxWidth: 1280, fps: 60, bitrateKbps: 5000);
        Assert.Equal(new ExportSettings(ExportFormat.Mp4, 1280, 1080, 60, 5_000_000), settings);

        //Another format keeps size and frame rate, drops the MP4 bitrate.
        Assert.Equal(new ExportSettings(ExportFormat.Gif, 1920, 1080, 30), ExportChoices.Resolve("youtube", ExportFormat.Gif));
        Assert.Equal(new ExportSettings(ExportFormat.Apng), ExportChoices.Resolve(null, ExportFormat.Apng));
        Assert.Equal(ExportFormat.Gif, ExportChoices.Resolve(null).Format);

        Assert.Throws<ArgumentException>(() => ExportChoices.Resolve("vimeo"));
        Assert.Throws<ArgumentException>(() => ExportChoices.Resolve("gif-docs", bitrateKbps: 1000));
        Assert.Throws<ArgumentException>(() => ExportChoices.Resolve(null, fps: 0));
        Assert.Throws<ArgumentException>(() => ExportChoices.Resolve(null, maxWidth: 4));
    }

    [Fact]
    public void Resize_averages_the_covered_pixels_exactly()
    {
        //2x2 blocks of white and black, halved: every block becomes one pixel of its color.
        var checker = new uint[16];

        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
                checker[y * 4 + x] = (x / 2 + y / 2) % 2 == 0 ? 0xFFFFFFFF : 0xFF000000;

        var half = new uint[4];
        new Resize(2, null).Paint(checker, 4, 4, half);
        Assert.Equal([0xFFFFFFFF, 0xFF000000, 0xFF000000, 0xFFFFFFFF], half);

        //Three pixels into two: each target pixel covers 1.5 source pixels (black, half white): 255 / 3 = 85.
        var three = new uint[] { 0xFF000000, 0xFFFFFFFF, 0xFF000000 };
        var two = new uint[2];
        new Resize(2, null).Paint(three, 3, 1, two);
        Assert.Equal([0xFF555555, 0xFF555555], two);

        //A flat color stays exactly the same at any scale.
        var flat = Enumerable.Repeat(0xFF336699u, 37 * 23).ToArray();
        var (w, h) = new Resize(16, null).OutputSize(37, 23);
        var small = new uint[w * h];
        new Resize(16, null).Paint(flat, 37, 23, small);
        Assert.All(small, a => Assert.Equal(0xFF336699u, a));
    }

    [Fact]
    public void Mp4_rounding_to_even_crops_instead_of_scaling()
    {
        var source = Enumerable.Range(0, 5 * 3).Select(s => 0xFF000000 | (uint)s).ToArray();
        var resize = new Resize(1920, 1080, Even: true);
        Assert.Equal((4, 2), resize.OutputSize(5, 3));

        var target = new uint[8];
        resize.Paint(source, 5, 3, target);
        Assert.Equal([source[0], source[1], source[2], source[3], source[5], source[6], source[7], source[8]], target);
    }

    [Fact]
    public void A_lower_frame_rate_merges_short_frames_and_keeps_the_duration()
    {
        var frames = new List<ExportFrame> { new("a", 30), new("b", 30), new("c", 30), new("d", 30), new("e", 3000) };
        var limited = FrameRates.Limit(frames, 10);

        Assert.Equal(frames.Sum(s => s.DelayMs), limited.Sum(s => s.DelayMs));
        Assert.All(limited, a => Assert.True(a.DelayMs >= 100));
        Assert.Equal("e", limited[^1].Path);
        Assert.Equal(3020, limited[^1].DelayMs);

        //Frames already longer than a tick stay as they are.
        var slow = new List<ExportFrame> { new("a", 200), new("b", 300), new("c", 500) };
        Assert.Equal(slow, FrameRates.Limit(slow, 10));

        //Everything shorter than half a tick still leaves one frame.
        var single = FrameRates.Limit([new("a", 10), new("b", 20)], 10);
        Assert.Equal([new ExportFrame("b", 30)], single);
    }

    [Fact]
    public void An_mp4_preset_writes_an_even_scaled_video_with_the_full_duration()
    {
        using var files = new TestFrames();
        const int w = 403, h = 301;

        var frames = new List<ExportFrame>
        {
            new(files.Save(TestFrames.Ui(w, h, 10, 4), w, h), 400),
            new(files.Save(TestFrames.Ui(w, h, 60, 6), w, h), 2600) //A long last frame: CFR keeps the duration.
        };

        var settings = ExportChoices.Resolve("email", maxWidth: 201);
        var output = files.Output("small.mp4");
        Exporter.Export(new ExportRequest(frames, w, h, settings.Format, output) { Painter = settings.Painter, Mp4 = new Mp4Options(settings.Fps ?? 30, settings.BitsPerSecond) });

        Assert.Equal((200, 150), TrackSize(output));
        Assert.InRange(Mp4Tests.Duration(output), 3.0 - 1 / 15.0, 3.0 + 1 / 15.0);
    }

    [Fact]
    public void A_gif_preset_writes_a_smaller_gif_with_fewer_frames()
    {
        using var files = new TestFrames();
        const int w = 1000, h = 640;
        var frames = Enumerable.Range(0, 12).Select(s => new ExportFrame(files.Save(TestFrames.Ui(w, h, 10 + s * 20, 3 + s % 4), w, h), 33)).ToList();
        frames.Add(new ExportFrame(frames[^1].Path, 1000));

        var settings = ExportPresets.GifDocs.Settings;
        var limited = FrameRates.Limit(frames, settings.Fps!.Value);
        var output = files.Output("docs.gif");
        Exporter.Export(new ExportRequest(limited, w, h, settings.Format, output) { Painter = settings.Painter });

        var decoder = new GifBitmapDecoder(new Uri(output), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        //The first frame is stored whole.
        Assert.Equal(800, decoder.Frames[0].PixelWidth);
        Assert.Equal(512, decoder.Frames[0].PixelHeight);
        Assert.True(decoder.Frames.Count < frames.Count, $"{decoder.Frames.Count} frames");
        Assert.Equal(frames.Sum(s => s.DelayMs), limited.Sum(s => s.DelayMs));
    }

    [Fact]
    public void A_painter_sets_the_size_of_the_file()
    {
        using var files = new TestFrames();
        const int w = 64, h = 48;
        var output = files.Output("painted.png");

        Exporter.Export(new ExportRequest([new(files.Save(TestFrames.Photo(w, h, 3), w, h), 100)], w, h, ExportFormat.Apng, output) { Painter = new Resize(32, null) });

        var decoder = BitmapDecoder.Create(new Uri(output), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Assert.Equal(32, decoder.Frames[0].PixelWidth);
        Assert.Equal(24, decoder.Frames[0].PixelHeight);
    }

    /// <summary>
    /// Width and height of the video track (tkhd, 16.16 fixed point), versions 0 and 1.
    /// </summary>
    private static (int Width, int Height) TrackSize(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var tkhd = bytes.AsSpan().IndexOf("tkhd"u8);
        Assert.True(tkhd > 0, "No tkhd box.");

        var body = bytes.AsSpan(tkhd + 4);
        var at = body[0] == 1 ? 88 : 76;
        return ((int)(BinaryPrimitives.ReadUInt32BigEndian(body[at..]) >> 16), (int)(BinaryPrimitives.ReadUInt32BigEndian(body[(at + 4)..]) >> 16));
    }
}
