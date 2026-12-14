using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Inspect;
using Glasstake.Direct.Visual;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Dogfood P16 (F21): inspect suggests element masks for values that look like they change, and leaves labels and
/// version strings alone. No desktop needed.
/// </summary>
public class InspectMaskTests
{
    private const string Dialog = "Benchmark";

    private static ElementInfo Text(string? id, string? name, string type = "Text", string window = Dialog, int x = 10, int y = 10) =>
        new(id, name, type, "Static", ["Pane#:"], new Box(x, y, 120, 16), window);

    /// <summary>
    /// What 7-Zip's benchmark dialog (in 7zG.exe) roughly shows: labels, settings, readings, and the machine lines.
    /// </summary>
    private static List<ElementInfo> Benchmark() =>
    [
        new(null, "Add", "Button", null, ["ToolBar#:"], new Box(0, 0, 900, 700), "7-Zip"),
        Text("1001", "Dictionary size:"),
        Text(null, "32 MB", "ComboBox", y: 30),
        Text("1010", "Elapsed time:", y: 50),
        Text("1011", "00:00:05", y: 50, x: 140),
        Text("1020", "Speed", y: 70),
        Text("1021", "12 345 KB/s", y: 90),
        Text("1022", "4321 MIPS", y: 90, x: 140),
        Text("1023", "98%", y: 90, x: 260),
        Text("1024", "CPU Usage", y: 110),
        Text("1030", "3", y: 130),
        Text("105", "7-Zip 24.08 (x64)", y: 150),
        Text("106", "AMD EPYC 7763 64-Core Processor (A00F11)", y: 170),
        Text("107", "Windows 10.0 20348 : f:0", y: 190),
        Text("65535", "Size:", y: 210),
        Text("65535", "Passes:", y: 230),
        Text(null, "Cancel", "Button", y: 250)
    ];

    [Theory]
    [InlineData("00:00:05", "clock")]
    [InlineData("Last saved 3:07 PM", "clock")]
    [InlineData("2026-12-14", "date")]
    [InlineData("12/14/2026", "date")]
    [InlineData("14.12.2026", "date")]
    [InlineData("14 Dez 2026", "date")]
    [InlineData("December 14, 2026", "date")]
    [InlineData("5 minutes ago", "date")]
    [InlineData("12 345 KB/s", "measurement")]
    [InlineData("4321 MIPS", "measurement")]
    [InlineData("98%", "measurement")]
    [InlineData("1.5 GB", "measurement")]
    [InlineData("120 ms", "measurement")]
    [InlineData("2.45 GHz", "measurement")]
    [InlineData("4321", "number")]
    [InlineData("0.98", "number")]
    [InlineData("AMD EPYC 7763 64-Core Processor (A00F11)", "machine")]
    [InlineData("Intel(R) Core(TM) i7-1185G7 @ 3.00GHz", "machine")]
    [InlineData("Windows 10.0 20348", "machine")]
    [InlineData("Microsoft Windows 10.0.22631", "machine")]
    public void Changing_values_are_classified(string text, string kind) =>
        Assert.Equal(kind, MaskSuggestions.Classify(text)?.Kind);

    [Theory]
    [InlineData("7-Zip 24.08 (x64)")]
    [InlineData("Notepad++ v8.6.9 (64-bit)")]
    [InlineData("Version 8.6.9")]
    [InlineData("Copyright (c) 1999-2024 Igor Pavlov")]
    [InlineData("Dictionary size:")]
    [InlineData("CPU Usage")]
    [InlineData("Windows 10 or later")]
    [InlineData("Item 44022")]
    [InlineData("Step 2 of 4")]
    [InlineData("Page 1")]
    [InlineData("")]
    [InlineData(null)]
    public void Labels_and_versions_are_not_volatile(string? text) =>
        Assert.Null(MaskSuggestions.Classify(text));

    [Fact]
    public void A_bare_number_in_an_edit_box_is_a_setting_not_a_reading()
    {
        Assert.Equal("number", MaskSuggestions.Classify("100", "Text")?.Kind);
        Assert.Null(MaskSuggestions.Classify("100", "Edit"));
        Assert.Equal("measurement", MaskSuggestions.Classify("100 %", "Edit")?.Kind);
    }

    [Fact]
    public void The_benchmark_readings_and_machine_lines_are_suggested_but_not_the_version_label()
    {
        //F21: the old script also masked #105 "7-Zip 24.08 (x64)", which hid a true change between releases.
        var masks = MaskSuggestions.Suggest(Benchmark());

        Assert.Equal(new[] { "1011", "1021", "1022", "1023", "1030", "106", "107" }, masks.Select(s => s.AutomationId));
        Assert.DoesNotContain(masks, m => m.AutomationId == "105");
        Assert.All(masks, m => Assert.True(m.Finds));

        var speed = masks.Single(s => s.AutomationId == "1021");
        Assert.Equal("measurement", speed.Kind);
        Assert.Equal("12 345 KB/s", speed.Value);
        Assert.Equal(Dialog, speed.Window);
        //The locator never names the value (it changes); the dialog names its window.
        Assert.Equal(new Locator("1021", ControlType: "Text", Window: Dialog), speed.Mask.Element);
        Assert.Equal(0, speed.Mask.Padding);
        Assert.Equal("Benchmark measurement #1021", speed.Mask.Name);
    }

    [Fact]
    public void A_value_without_an_id_is_masked_by_its_type_when_it_is_the_only_one_or_flagged()
    {
        //A main window's clock in a status bar: the only StatusBar, so its type finds it; the window is left out.
        var clock = Text(null, "12:41", "StatusBar", window: "Invoices");
        var masks = MaskSuggestions.Suggest([Text("Title", "Invoices", window: "Invoices"), clock]);

        Assert.Equal(new Locator(ControlType: "StatusBar"), Assert.Single(masks).Mask.Element);
        Assert.True(masks[0].Finds);

        //Two nameless dates in the same window: no locator without the value tells them apart.
        var a = Text(null, "2026-12-14 10:22", "DataItem", window: "Invoices");
        var b = Text(null, "2026-12-13 09:00", "DataItem", window: "Invoices", y: 40);
        var both = MaskSuggestions.Suggest([a, b]);

        Assert.Equal(2, both.Count);
        Assert.All(both, m => Assert.False(m.Finds));
        Assert.Contains("pixel mask", both[0].Reason);
    }

    [Fact]
    public void Shared_and_positional_ids_are_not_used_for_a_mask()
    {
        //Win32 static controls share 65535; such a reading falls back to the type (and fails when that is not unique).
        var a = Text("65535", "1 234 KB/s");
        var b = Text("65535", "Size:", y: 40);
        var mask = Assert.Single(MaskSuggestions.Suggest([a, b], mainWindow: "7-Zip"));

        Assert.Null(mask.Mask.Element.AutomationId);
        Assert.False(mask.Finds);
    }

    [Fact]
    public void Masks_are_only_in_the_report_when_asked_and_round_trip_as_visual_masks()
    {
        var elements = Benchmark().Select(s => new InspectedElement(s, true, false)).ToList();

        Assert.Null(Inspector.Build(7, "7zG", elements).Masks);
        Assert.DoesNotContain("\"masks\"", InspectFormat.ToJson(Inspector.Build(7, "7zG", elements)));

        //Depth limits the listed elements, not the masks.
        var report = Inspector.Build(7, "7zG", elements, depth: 0, masks: true);
        Assert.Equal(7, report.Masks!.Count);

        using var json = JsonDocument.Parse(InspectFormat.ToJson(report));
        var first = json.RootElement.GetProperty("masks")[0];
        Assert.Equal("clock", first.GetProperty("kind").GetString());
        Assert.Equal("00:00:05", first.GetProperty("value").GetString());

        //The "mask" object is a shot list masks entry as it stands: padding written, no nulls.
        var entry = first.GetProperty("mask");
        Assert.Equal("""{"element":{"automationId":"1011","controlType":"Text","window":"Benchmark"},"padding":0,"name":"Benchmark clock #1011"}""", JsonSerializer.Serialize(entry));

        var visual = JsonSerializer.Deserialize<VisualMask>(entry.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Null(visual.Problem());
        Assert.Equal(new Locator("1011", ControlType: "Text", Window: Dialog), visual.Element);
        Assert.Equal("Benchmark clock #1011", visual.Name);
        Assert.Equal(report.Masks[0].Mask.ToVisualMask("running"), visual with { Step = "running" });
    }

    [Fact]
    public void The_text_lists_the_suggestions_after_the_elements()
    {
        var elements = Benchmark().Select(s => new InspectedElement(s, true, false)).ToList();
        var text = InspectFormat.ToText(Inspector.Build(7, "7zG", elements, masks: true));

        Assert.Contains("Suggested element masks (7)", text);
        Assert.Contains("""Text "4321 MIPS" #1022 in "Benchmark": measurement, a number with a measuring unit  → {"element":{"automationId":"1022","controlType":"Text","window":"Benchmark"},"padding":0,"name":"Benchmark measurement #1022"}""", text);
        Assert.DoesNotContain("7-Zip 24.08 (x64)\" #105 in", text);
        Assert.True(text.IndexOf("Suggested element masks", StringComparison.Ordinal) > text.IndexOf("Window \"Benchmark\"", StringComparison.Ordinal));

        var none = InspectFormat.ToText(Inspector.Build(7, "7zG", [new InspectedElement(Text("1", "OK", "Button"))], masks: true));
        Assert.Contains("Suggested element masks: none", none);
        Assert.DoesNotContain("Suggested element masks", InspectFormat.ToText(Inspector.Build(7, "7zG", elements)));
    }

    [Fact]
    public void A_saved_report_is_rebuilt_with_masks_and_todays_rules()
    {
        var elements = Benchmark().Select(s => new InspectedElement(s, true, false)).ToList();
        var saved = InspectFormat.ToJson(Inspector.Build(7, "7zG", elements, clicked: ["Tools", "Benchmark"]));

        var rebuilt = Inspector.Rebuild(InspectFormat.FromJson(saved), masks: true);

        Assert.Equal(7, rebuilt.Masks!.Count);
        Assert.Equal(new[] { "Tools", "Benchmark" }, rebuilt.Clicked);
        Assert.Equal(Benchmark().Count, rebuilt.Elements.Count);
        Assert.Equal(InspectFormat.ToJson(Inspector.Build(7, "7zG", elements, clicked: ["Tools", "Benchmark"], masks: true)), InspectFormat.ToJson(rebuilt));

        //A report written with a depth limit misses elements: uniqueness cannot be judged.
        var shallow = InspectFormat.FromJson(InspectFormat.ToJson(Inspector.Build(7, "7zG", elements, depth: 1)));
        Assert.Throws<ArgumentException>(() => Inspector.Rebuild(shallow, masks: true));
    }

    [Fact]
    public void A_report_saved_before_P12_gets_the_command_id_when_rebuilt()
    {
        //A D3 report: Notepad++'s Word wrap was listed with its name and "looks like a position" (F24).
        const string old = """
            {"processId":1,"processName":"notepad++","windows":["new 1 - Notepad++"],"clicked":["View"],"total":2,"truncated":false,
             "elements":[
              {"window":"new 1 - Notepad++","depth":1,"controlType":"MenuItem","name":"Zoom","automationId":"Item 1","path":["Menu#:View"],"bounds":{"x":0,"y":0,"width":200,"height":20},
               "locator":{"name":"Zoom","controlType":"MenuItem"},"finds":true,"notes":["automation id looks like a position (not suggested)"]},
              {"window":"new 1 - Notepad++","depth":1,"controlType":"MenuItem","name":"Word wrap","automationId":"Item 44022","path":["Menu#:View"],"bounds":{"x":0,"y":20,"width":200,"height":20},
               "locator":{"name":"Word wrap","controlType":"MenuItem"},"finds":true,"notes":["automation id looks like a position (not suggested)"]}
             ]}
            """;

        var rebuilt = Inspector.Rebuild(InspectFormat.FromJson(old));

        Assert.Equal(new Locator("Item 44022", ControlType: "MenuItem"), rebuilt.Elements[1].Locator);
        Assert.Empty(rebuilt.Elements[1].Notes);
        Assert.Equal(new Locator(Name: "Zoom", ControlType: "MenuItem"), rebuilt.Elements[0].Locator);
        Assert.Null(rebuilt.Masks);
    }
}
