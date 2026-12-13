using Glasstake.Direct.Visual;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Visual drift on synthetic window frames: no desktop, no app. The frames look like a small app window (title bar,
/// toolbar icons, text lines with anti-aliased edges, a clock in the corner).
/// </summary>
public class VisualDriftTests
{
    private const int Width = 320;
    private const int Height = 200;

    private static readonly (byte R, byte G, byte B) Blue = (0, 120, 215);

    /// <summary>
    /// A window: light background, dark title bar, three toolbar icons, four lines of "text", a clock top right.
    /// </summary>
    private static Picture Window(Action<Picture>? change = null, int textShift = 0, int clock = 1)
    {
        var frame = Picture.Filled(Width, Height, 243, 243, 243);
        frame.Fill(0, 0, Width, 24, 32, 32, 36);

        //Toolbar icons: 16×16 at y 34.
        Icon(frame, 12, 34, Blue);
        Icon(frame, 36, 34, (16, 124, 16));
        Icon(frame, 60, 34, (200, 60, 40));

        //Text lines: glyph-like dark bars with a gray anti-aliased right edge.
        for (var line = 0; line < 4; line++)
        {
            for (var glyph = 0; glyph < 22; glyph++)
            {
                var x = 12 + textShift + glyph * 9 + (glyph % 3);
                var y = 70 + line * 18;
                frame.Fill(x, y, 5, 9, 30, 30, 30);
                frame.Fill(x + 5, y, 1, 9, 150, 150, 150);
            }
        }

        //Clock: "digits" that differ per run.
        for (var digit = 0; digit < 4; digit++)
            frame.Fill(Width - 60 + digit * 12, 6, 8, 12, 230, 230, 230);

        frame.Fill(Width - 60 + clock % 4 * 12 + 2, 8, 4, 8, 32, 32, 36);

        change?.Invoke(frame);
        return frame;
    }

    /// <summary>
    /// A rounded square with a white glyph inside.
    /// </summary>
    private static void Icon(Picture frame, int x, int y, (byte R, byte G, byte B) color, bool cross = false)
    {
        frame.Fill(x + 1, y, 14, 16, color.R, color.G, color.B);
        frame.Fill(x, y + 1, 16, 14, color.R, color.G, color.B);

        if (cross)
        {
            frame.Fill(x + 7, y + 3, 2, 10, 255, 255, 255);
            frame.Fill(x + 3, y + 7, 10, 2, 255, 255, 255);
        }
        else
        {
            frame.Fill(x + 4, y + 4, 8, 8, 255, 255, 255);
        }
    }

    private static VisualOptions Options(params VisualMask[] masks) => new() { Masks = masks };

    [Fact]
    public void IdenticalFramesAreUnchanged()
    {
        var result = VisualDrift.Compare(Window(), Window(), Options());

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(0, result.Score);
        Assert.Equal(0, result.ChangedPixels);
        Assert.Empty(result.Regions);
    }

    [Fact]
    public void NoiseOnlyIsUnchanged()
    {
        var random = new Random(7);
        var noisy = Window(f =>
        {
            for (var i = 0; i < f.Pixels.Length; i++)
            {
                if (i % 4 != 3)
                    f.Pixels[i] = (byte)Math.Clamp(f.Pixels[i] + random.Next(-10, 11), 0, 255);
            }
        });

        var result = VisualDrift.Compare(Window(), noisy, Options());

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(0, result.ChangedPixels);
    }

    [Fact]
    public void OnePixelShiftIsUnchanged()
    {
        var result = VisualDrift.Compare(Window(), Window(textShift: 1), Options());

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(0, result.ChangedPixels);
    }

    [Fact]
    public void OtherAntiAliasingIsUnchanged()
    {
        //The glyphs' gray edges rendered with other blends of ink and paper.
        var blended = Window(f =>
        {
            for (var line = 0; line < 4; line++)
            for (var glyph = 0; glyph < 22; glyph++)
            {
                var x = 12 + glyph * 9 + (glyph % 3);
                var gray = (byte)(60 + glyph * 8);
                f.Fill(x + 5, 70 + line * 18, 1, 9, gray, gray, gray);
            }
        });

        var result = VisualDrift.Compare(Window(), blended, Options());

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(0, result.ChangedPixels);
    }

    [Fact]
    public void ChangedIconIsChanged()
    {
        var after = Window(f => Icon(f, 12, 34, Blue, cross: true));

        var result = VisualDrift.Compare(Window(), after, Options());

        Assert.Equal(VisualStatus.Changed, result.Status);
        var region = Assert.Single(result.Regions);
        Assert.InRange(region.X, 12, 20);
        Assert.InRange(region.Y, 34, 42);
        Assert.True(region.X + region.Width <= 28 && region.Y + region.Height <= 50, region.ToString());

        //Far below 1 % of the window: a global percentage would call this unchanged.
        Assert.True(result.ChangedPixels < Width * Height / 100, $"{result.ChangedPixels} pixels");
    }

    [Fact]
    public void ChangedColorIsChanged()
    {
        //Same shape, the accent color shifted (a new brand blue).
        var after = Window(f => Icon(f, 12, 34, (0, 95, 184)));

        var result = VisualDrift.Compare(Window(), after, Options());

        Assert.Equal(VisualStatus.Changed, result.Status);
        Assert.Single(result.Regions);
        Assert.True(result.Score > 25, $"score {result.Score}");
    }

    [Fact]
    public void SmallChangedSpotIsChanged()
    {
        //A 4×4 badge on an icon: tiny, but all of it in one place.
        var after = Window(f => f.Fill(70, 34, 4, 4, 255, 200, 0));

        var result = VisualDrift.Compare(Window(), after, Options());

        Assert.Equal(VisualStatus.Changed, result.Status);
    }

    [Fact]
    public void MaskedChangeIsUnchanged()
    {
        var before = Window(clock: 1);
        var after = Window(clock: 3);

        Assert.Equal(VisualStatus.Changed, VisualDrift.Compare(before, after, Options()).Status);

        var clock = new VisualMask(Width - 64, 2, 64, 20, Name: "clock");
        var result = VisualDrift.Compare(before, after, Options(clock));

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(0, result.ChangedPixels);
    }

    [Fact]
    public void MaskForAnotherStepDoesNotApply()
    {
        var mask = new VisualMask(Width - 64, 2, 64, 20, Step: "export");

        Assert.Equal(VisualStatus.Unchanged, VisualDrift.Compare(Window(clock: 1), Window(clock: 2), Options(mask), "export").Status);
        Assert.Equal(VisualStatus.Changed, VisualDrift.Compare(Window(clock: 1), Window(clock: 2), Options(mask), "open").Status);
    }

    [Fact]
    public void MaskedChangeNextToARealChangeStillCounts()
    {
        var after = Window(f => Icon(f, 36, 34, Blue), clock: 2);
        var result = VisualDrift.Compare(Window(), after, Options(new VisualMask(Width - 64, 2, 64, 20)));

        Assert.Equal(VisualStatus.Changed, result.Status);
        var region = Assert.Single(result.Regions);
        Assert.InRange(region.X, 36, 52);
    }

    [Fact]
    public void SizeMismatchIsReportedNotThrown()
    {
        var bigger = Picture.Filled(Width + 40, Height, 243, 243, 243);

        var result = VisualDrift.Compare(Window(), bigger, Options());

        Assert.Equal(VisualStatus.SizeChanged, result.Status);

        var diff = VisualDrift.DiffPicture(Window(), bigger, result);
        Assert.Equal(Width + 8 + Width + 40, diff.Width);
    }

    [Fact]
    public void ThresholdIsConfigurable()
    {
        //A 3×3 spot: 9 of 256 pixels (3.5 %) in its area.
        var after = Window(f => f.Fill(150, 40, 3, 3, 255, 0, 0));

        Assert.Equal(VisualStatus.Changed, VisualDrift.Compare(Window(), after, new VisualOptions { Threshold = 3 }).Status);
        Assert.Equal(VisualStatus.Unchanged, VisualDrift.Compare(Window(), after, new VisualOptions { Threshold = 10 }).Status);
    }

    [Fact]
    public void DiffPictureMarksChangedPixels()
    {
        var after = Window(f => Icon(f, 12, 34, Blue, cross: true));
        var result = VisualDrift.Compare(Window(), after, Options());

        var diff = VisualDrift.DiffPicture(Window(), after, result);

        Assert.Equal(2 * Width + 8, diff.Width);
        Assert.Equal(Height, diff.Height);

        //Left: the baseline as it is (white glyph); right: the pixel, blue now, in magenta.
        Assert.Equal(((byte)255, (byte)255, (byte)255), diff[17, 39]);
        Assert.Equal(((byte)255, (byte)0, (byte)255), diff[Width + 8 + 17, 39]);
    }
}
