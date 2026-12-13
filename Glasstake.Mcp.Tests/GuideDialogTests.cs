using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Guides;
using Glasstake.Editing.Privacy;
using Glasstake.Editing.Shots;
using Xunit;
using DirectBox = Glasstake.Direct.Box;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// Guide screenshots of steps inside a dialog are cropped to the dialog (Q1), so a change in the main window behind it
/// does not change the dialog's screenshot in the docs diff. Synthetic takes, no desktop.
/// </summary>
public sealed class GuideDialogTests : IDisposable
{
    private const int Width = 320;
    private const int Height = 200;
    private const int Margin = 12;

    private static readonly DirectBox Dialog = new(100, 50, 120, 80);

    private readonly string _folder = Path.Combine(TestFolders.Recordings, "GuideDialog-" + Guid.NewGuid().ToString("N")[..8]);

    public GuideDialogTests() => Directory.CreateDirectory(_folder);

    private static ShotList List() => new()
    {
        Name = "export-png",
        App = new AppTarget(@"C:\Apps\Invoices.exe"),
        Steps =
        [
            new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", ControlType: "Edit"), "Acme Corp"),
            new ShotStep("format", ShotAction.Select, new Locator("FormatBox", ControlType: "ComboBox", Window: "Export"), "PNG"),
            new ShotStep("save", ShotAction.Click, new Locator("SaveButton", "Save", "Button", Window: "Export"))
        ]
    };

    //customer 0-500 in the main window; format 500-1000 and save 1000-1500 in the Export dialog at 100, 50.
    private static ShotTake Take(bool dialogs = true) => new("export-png", new DateTime(2026, 12, 13), new DirectBox(0, 0, Width, Height),
    [
        new TakeStep("customer", ShotAction.Type, StepStatus.Done, 0, 500, new DirectBox(20, 20, 100, 20)),
        new TakeStep("format", ShotAction.Select, StepStatus.Done, 500, 1000, new DirectBox(110, 60, 40, 20), Dialog: dialogs ? Dialog : null),
        new TakeStep("save", ShotAction.Click, StepStatus.Done, 1000, 1500, new DirectBox(160, 100, 50, 20), Dialog: dialogs ? Dialog : null)
    ]);

    private static GuidePrivacy Clean() => new(Scanner: (frames, _) => Task.FromResult(new PrivacyScan([], frames.Count, frames.Count, "en-US", TimeSpan.Zero)));

    [Fact]
    public async Task A_dialog_step_shows_only_the_dialog_with_a_plain_margin()
    {
        var output = Path.Combine(_folder, "out");
        await GuideExport.ExportAsync(new GuideSource(List(), Take(), Frames("v1", 40), null, ShotEdits.Empty), output, new GuideOptions(Highlight: false), Clean());

        var format = GuidePixels.Load(Path.Combine(output, "images/02-format.png"));
        var customer = GuidePixels.Load(Path.Combine(output, "images/01-customer.png"));

        //The main-window step keeps the whole take area.
        Assert.Equal((Width, Height), (customer.Width, customer.Height));

        //The dialog step: the dialog plus the margin on every side, the margin in the plain background color.
        Assert.Equal((Dialog.Width + 2 * Margin, Dialog.Height + 2 * Margin), (format.Width, format.Height));
        Assert.Equal(GuideExport.DialogBackground, format.At(0, 0));
        Assert.Equal(GuideExport.DialogBackground, format.At(format.Width - 1, format.Height - 1));
        Assert.Equal(GuideExport.DialogBackground, format.At(Margin - 1, Margin + 10));
        Assert.Equal(DialogColor, format.At(Margin, Margin));
        Assert.Equal(DialogColor, format.At(Margin + Dialog.Width - 1, Margin + Dialog.Height - 1));
    }

    [Fact]
    public async Task A_change_in_the_main_window_does_not_change_the_dialog_screenshots()
    {
        var before = Path.Combine(_folder, "before");
        var after = Path.Combine(_folder, "after");

        //Same dialog, different main window (a new toolbar color): like v1 and v2 of the sample app.
        await GuideExport.ExportAsync(new GuideSource(List(), Take(), Frames("v1", 40), null, ShotEdits.Empty), before, privacy: Clean());
        var result = await GuideExport.ExportAsync(new GuideSource(List(), Take(), Frames("v2", 90), null, ShotEdits.Empty), after, privacy: Clean());

        Assert.NotEqual(Bytes(before, "images/01-customer.png"), Bytes(after, "images/01-customer.png"));
        Assert.Equal(Bytes(before, "images/02-format.png"), Bytes(after, "images/02-format.png"));
        Assert.Equal(Bytes(before, "images/03-save.png"), Bytes(after, "images/03-save.png"));

        //Exported over the v1 guide, only the main-window screenshot is rewritten.
        var again = await GuideExport.ExportAsync(new GuideSource(List(), Take(), Frames("v2b", 90), null, ShotEdits.Empty), before, privacy: Clean());
        Assert.Equal(["images/01-customer.png"], again.Changed);
        Assert.Equal(3, result.Images.Count);
    }

    [Fact]
    public async Task The_highlight_follows_the_element_into_the_cropped_dialog()
    {
        var output = Path.Combine(_folder, "out");
        await GuideExport.ExportAsync(new GuideSource(List(), Take(), Frames("v1", 40), null, ShotEdits.Empty), output, privacy: Clean());

        var save = GuidePixels.Load(Path.Combine(output, "images/03-save.png"));

        //Save at 160, 100 in the take is at 60 + 12, 50 + 12 in the crop; padding 6 and a 2 px outline outside.
        var x = 160 - Dialog.X + Margin;
        var y = 100 - Dialog.Y + Margin;
        Assert.Equal(HighlightItem.Color, save.At(x - 7, y + 10));
        Assert.Equal(HighlightItem.Color, save.At(x + 20, y - 7));
        Assert.Equal(DialogColor, save.At(x + 20, y + 10));
    }

    [Fact]
    public async Task Dialog_crops_can_be_turned_off_and_takes_without_dialogs_are_not_cropped()
    {
        var off = Path.Combine(_folder, "off");
        var old = Path.Combine(_folder, "old");

        await GuideExport.ExportAsync(new GuideSource(List(), Take(), Frames("v1", 40), null, ShotEdits.Empty), off, new GuideOptions(CropDialogs: false), Clean());
        await GuideExport.ExportAsync(new GuideSource(List(), Take(dialogs: false), Frames("v1", 40), null, ShotEdits.Empty), old, privacy: Clean());

        Assert.Equal((Width, Height), Size(off, "images/02-format.png"));
        Assert.Equal((Width, Height), Size(old, "images/02-format.png"));
    }

    [Fact]
    public void The_crop_area_is_the_dialog_clipped_to_the_frame_and_never_the_main_window()
    {
        Assert.Equal(new DirectBox(100, 50, 120, 80), GuideExport.CropArea(Dialog, Width, Height));
        Assert.Equal(new DirectBox(250, 150, 70, 50), GuideExport.CropArea(new DirectBox(250, 150, 200, 200), Width, Height));
        Assert.Null(GuideExport.CropArea(new DirectBox(400, 300, 50, 50), Width, Height));
        //Nearly the whole frame: the main window under another title.
        Assert.Null(GuideExport.CropArea(new DirectBox(-8, 0, Width + 16, Height + 8), Width, Height));
    }

    [Fact]
    public void A_take_without_dialogs_reads_as_before()
    {
        var folder = Path.Combine(_folder, "take");
        Directory.CreateDirectory(folder);
        Take().Save(folder);

        var json = File.ReadAllText(Path.Combine(folder, ShotTake.FileName));
        Assert.Contains("\"dialog\"", json);

        //shots.json written before Q1 has no "dialog".
        File.WriteAllText(Path.Combine(folder, ShotTake.FileName), json.Replace("\"dialog\"", "\"unknownOld\""));
        var loaded = ShotTake.Load(folder)!;
        Assert.NotNull(loaded);
        Assert.All(loaded.Steps, a => Assert.Null(a.Dialog));
    }

    private static readonly Color DialogColor = Color.FromRgb(200, 220, 240);

    /// <summary>
    /// 15 frames of 100 ms: the main window in gray <paramref name="main"/> (plus the frame number in the first row, so
    /// frames differ), and from 500 ms on the dialog in <see cref="DialogColor"/>.
    /// </summary>
    private List<RecordedFrame> Frames(string name, byte main)
    {
        var folder = Path.Combine(_folder, name);
        Directory.CreateDirectory(folder);

        return Enumerable.Range(0, 15).Select(n =>
        {
            var pixels = new byte[Width * Height * 4];

            for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var inDialog = n >= 5 && x >= Dialog.X && x < Dialog.X + Dialog.Width && y >= Dialog.Y && y < Dialog.Y + Dialog.Height;
                var color = inDialog ? DialogColor : Color.FromRgb(main, (byte)(main + n), main);
                var i = (y * Width + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (color.B, color.G, color.R, 255);
            }

            var path = Path.Combine(folder, $"{n}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, Width * 4)));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            return new RecordedFrame(path, 100) { Index = n };
        }).ToList();
    }

    private static string Bytes(string folder, string image) => Convert.ToHexString(File.ReadAllBytes(Path.Combine(folder, image)));

    private static (int, int) Size(string folder, string image)
    {
        var pixels = GuidePixels.Load(Path.Combine(folder, image));
        return (pixels.Width, pixels.Height);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }
}
