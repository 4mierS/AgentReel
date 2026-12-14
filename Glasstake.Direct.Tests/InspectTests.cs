using System.IO;
using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Inspect;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// glasstake inspect / inspect_app without a desktop: locator suggestions, notes, depth, text and JSON, CLI options.
/// </summary>
public class InspectTests
{
    private const string Main = "Invoices";

    private static ElementInfo Element(string? id, string? name, string type = "Button", string window = Main, string? className = null, IReadOnlyList<string>? path = null, int x = 10) =>
        new(id, name, type, className, path ?? ["Pane#Toolbar:"], new Box(x, 40, 90, 26), window);

    private static InspectReport Report(params ElementInfo[] elements) =>
        Inspector.Build(42, "Invoices", elements.Select(s => new InspectedElement(s, true, false)).ToList());

    [Fact]
    public void A_unique_automation_id_is_suggested_with_the_control_type()
    {
        var export = Element("ExportButton", "Export…");
        var (locator, finds) = Inspector.Suggest(export, [Element(null, "Refresh"), export]);

        Assert.True(finds);
        Assert.Equal(new Locator("ExportButton", ControlType: "Button"), locator);
        Assert.Equal("""{"automationId":"ExportButton","controlType":"Button"}""", InspectFormat.LocatorText(locator));
    }

    [Fact]
    public void Without_an_id_the_name_is_suggested_and_a_dialog_names_its_window()
    {
        var main = Element("ExportButton", "Export…");
        var save = Element(null, "Save", window: "Export");
        var (locator, finds) = Inspector.Suggest(save, [main, save]);

        Assert.True(finds);
        Assert.Equal(new Locator(Name: "Save", ControlType: "Button", Window: "Export"), locator);
    }

    [Fact]
    public void An_id_used_twice_falls_back_to_the_name_and_is_noted()
    {
        var a = Element("Item", "Open");
        var b = Element("Item", "Close", x: 200);
        var report = Report(a, b);

        Assert.Equal(new Locator(Name: "Open", ControlType: "Button"), report.Elements[0].Locator);
        Assert.True(report.Elements[0].Finds);
        Assert.Contains("automation id shared by 2 elements", report.Elements[0].Notes);
    }

    [Fact]
    public void Positional_menu_ids_are_not_suggested()
    {
        //Dogfood F8/P5: Win32 menu bar items and items that open a submenu get "Item " + their position.
        string[] bar = ["MenuBar#:Application"];
        var file = Element("Item 1", "File", "MenuItem", path: bar);
        var view = Element("Item 2", "View", "MenuItem", path: bar, x: 60);
        var tools = Element("Item 3", "Tools", "MenuItem", path: bar, x: 110);
        var report = Report(file, view, tools);

        Assert.All(report.Elements, e => Assert.Null(e.Locator.AutomationId));
        Assert.Equal(new Locator(Name: "Tools", ControlType: "MenuItem"), report.Elements[2].Locator);
        Assert.Contains(report.Elements[2].Notes, n => n.Contains("position"));
        Assert.True(Inspector.IsPositionalId(tools, [file, view, tools]));

        Assert.False(Inspector.IsPositionalId("100", "Edit"));
        Assert.True(Inspector.IsPositionalId("Item 44022", "MenuItem"));
        Assert.True(Inspector.IsPositionalId("Separator 2", "MenuItem"));
        Assert.True(Inspector.IsPositionalId("3", "ListItem"));
        //Not the proxy's shape: a WPF/WinForms menu item's own id.
        Assert.False(Inspector.IsPositionalId("40012", "MenuItem"));
        Assert.False(Inspector.IsPositionalId("ExportItem", "MenuItem"));
    }

    [Fact]
    public void Win32_command_ids_are_suggested_where_they_cannot_be_positions()
    {
        //Dogfood F24/P12: Notepad++'s View > Word wrap is "Item 44022", the app's command id, stable across releases.
        string[] menu = ["Menu#:View"];
        var entries = new List<ElementInfo>
        {
            Element("Item 1", "Toggle Full Screen Mode", "MenuItem", path: menu),
            Element("Item 2", "Zoom", "MenuItem", path: menu),
            Element("Separator 3", null, "Separator", path: menu),
            Element("Item 44022", "Word wrap", "MenuItem", path: menu),
            Element("Item 44025", "Show Symbol", "MenuItem", path: menu)
        };
        var report = Report([.. entries]);
        var wrap = report.Elements[3];

        Assert.Equal(new Locator("Item 44022", ControlType: "MenuItem"), wrap.Locator);
        Assert.True(wrap.Finds);
        Assert.DoesNotContain(wrap.Notes, n => n.Contains("position"));
        Assert.False(Inspector.IsPositionalId(entries[3], entries));

        //"Zoom" opens a submenu: "Item 2" is its position (2 of 5 entries), so the name is suggested.
        Assert.Equal(new Locator(Name: "Zoom", ControlType: "MenuItem"), report.Elements[1].Locator);
        Assert.True(Inspector.IsPositionalId(entries[1], entries));
    }

    [Fact]
    public void A_small_command_id_counts_as_a_position_and_other_menus_do_not_count()
    {
        //U1's sample: Tools > Recent > first.txt is "Item 301"; a command id as small as a position stays positional.
        string[] recent = ["MenuBar#:Application", "MenuItem#Item 1:Tools", "MenuItem#Item 1:Recent"];
        string[] tools = ["MenuBar#:Application", "MenuItem#Item 1:Tools"];
        var first = Element("Item 301", "first.txt", "MenuItem", path: recent);
        var small = Element("Item 2", "second.txt", "MenuItem", path: recent);
        List<ElementInfo> all =
        [
            Element("Item 1", "Recent", "MenuItem", path: tools),
            Element("Item 2", "Options…", "MenuItem", path: tools),
            Element("Item 3", "Benchmark", "MenuItem", path: tools),
            first,
            small
        ];

        Assert.False(Inspector.IsPositionalId(first, all));
        Assert.True(Inspector.IsPositionalId(small, all));
        //Same id in a menu of another window: only the element's own menu (window and path) is counted.
        var dialog = Element("Item 4", "Other", "MenuItem", window: "Export", path: tools);
        Assert.False(Inspector.IsPositionalId(dialog, [.. all, dialog]));
    }

    [Fact]
    public void A_nameless_element_gets_its_type_when_it_is_the_only_one_in_its_window()
    {
        //7-Zip's Create Folder dialog (dogfood F2): one edit box, no name, a numeric id.
        var edit = Element(null, null, "Edit", window: "Create Folder");
        var (locator, finds) = Inspector.Suggest(edit, [Element(null, "Files", "Edit"), Element(null, "OK", window: "Create Folder"), edit]);

        Assert.True(finds);
        Assert.Equal(new Locator(ControlType: "Edit", Window: "Create Folder"), locator);
    }

    [Fact]
    public void Same_names_are_told_apart_by_window_or_marked_ambiguous()
    {
        var inMain = Element(null, "OK");
        var inDialog = Element(null, "OK", window: "Invoices – Settings");

        //The dialog title contains the main title, so "window" alone tells the dialog's OK apart, not the main one's.
        var (dialogLocator, dialogFinds) = Inspector.Suggest(inDialog, [inMain, inDialog]);
        Assert.True(dialogFinds);
        Assert.Equal("Invoices – Settings", dialogLocator.Window);

        var plain = Element(null, "Next", className: "Button");
        var fancy = Element(null, "Next", className: "FancyButton", x: 300);
        var (classLocator, classFinds) = Inspector.Suggest(fancy, [plain, fancy]);
        Assert.False(classFinds);

        //Score ties go to the first element, so the second of two equal ones cannot be named apart.
        var twin = Element(null, "Next", className: "Button", x: 300);
        var report = Report(plain, twin);
        Assert.True(report.Elements[0].Finds);
        Assert.False(report.Elements[1].Finds);
        Assert.Contains(report.Elements[1].Notes, n => n.StartsWith("ambiguous"));
        Assert.Contains("name shared by 2 Button elements", report.Elements[1].Notes);
        Assert.Null(classLocator.ClassName);

        //Nameless elements of one type are told apart by their class (the matcher checks it for type-only locators).
        var edit = Element(null, null, "Edit", className: "Edit");
        var rich = Element(null, null, "Edit", className: "RichEdit20W", x: 300);
        var (richLocator, richFinds) = Inspector.Suggest(rich, [edit, rich]);
        Assert.True(richFinds);
        Assert.Equal(new Locator(ControlType: "Edit", ClassName: "RichEdit20W", Window: Main), richLocator);
    }

    [Fact]
    public void Every_suggestion_that_finds_its_element_is_found_by_the_matcher()
    {
        ElementInfo[] all =
        [
            Element("MenuExport", "Export…", "MenuItem"), Element("ExportButton", "Export…"), Element(null, "Refresh"),
            Element("CustomerBox", null, "Edit"), Element(null, "Customer", "Text"), Element(null, null, "Pane"),
            Element(null, "Save", window: "Export"), Element("FormatBox", null, "ComboBox", window: "Export"), Element(null, null, "Edit", window: "Export")
        ];

        foreach (var entry in Report(all).Elements.Where(w => w.Finds))
        {
            var match = LocatorMatcher.Best(entry.Locator, all);
            Assert.Equal((entry.ControlType, entry.Name, entry.AutomationId, entry.Window), (match!.Element.ControlType, match.Element.Name, match.Element.AutomationId, match.Element.WindowTitle));
        }
    }

    [Fact]
    public void The_biggest_window_is_the_main_one_even_when_a_modal_dialog_is_walked_first()
    {
        //CI (WPF sample with its Export dialog open): the walk listed the dialog first.
        var dialog = new ElementInfo("FormatBox", "Format", "ComboBox", null, [], new Box(24, 67, 160, 22), "Export");
        var title = new ElementInfo("TitleBar", "Invoices", "TitleBar", null, [], new Box(8, 8, 624, 23), Main);
        var export = Element("ExportButton", "Export…");
        var report = Report(dialog, title, export);

        Assert.Equal(new[] { Main, "Export" }, report.Windows);
        Assert.Equal(Main, report.Elements[0].Window);
        Assert.Equal(new Locator("ExportButton", ControlType: "Button"), report.Elements.Single(s => s.AutomationId == "ExportButton").Locator);
        Assert.Equal(new Locator("FormatBox", ControlType: "ComboBox", Window: "Export"), report.Elements.Single(s => s.AutomationId == "FormatBox").Locator);
    }

    [Fact]
    public void Depth_limits_the_levels_and_notes_flag_empty_and_disabled_elements()
    {
        var top = Element(null, null, "Pane", path: []);
        var deep = Element("Deep", "Deep", path: ["Pane#:", "Group#:", "Pane#:"]);
        var elements = new List<InspectedElement> { new(top), new(deep, Enabled: false, Offscreen: true) };

        var all = Inspector.Build(1, null, elements);
        var shallow = Inspector.Build(1, null, elements, depth: 1);

        Assert.Equal(2, all.Elements.Count);
        Assert.Single(shallow.Elements);
        Assert.Equal(2, shallow.Total);
        Assert.Contains("no name and no automation id", all.Elements[0].Notes);
        Assert.Contains("disabled", all.Elements[1].Notes);
        Assert.Contains("offscreen", all.Elements[1].Notes);
        Assert.Equal(3, all.Elements[1].Depth);
    }

    [Fact]
    public void The_text_shows_windows_indented_elements_locators_and_notes()
    {
        var report = Inspector.Build(42, "Invoices", [
            new(Element(null, null, "Pane", path: [])),
            new(Element("ExportButton", "Export…", className: "Button", path: ["Pane#:"])),
            new(Element(null, "Save", window: "Export", path: []), Enabled: false)
        ], clicked: ["File", "Export…"]);

        var text = InspectFormat.ToText(report);
        var lines = text.Split('\n').Select(s => s.TrimEnd('\r')).ToList();

        Assert.StartsWith("Process 42 (Invoices): 2 windows, 3 elements", lines[0]);
        Assert.Contains("Clicked first: File > Export…", lines);
        Assert.Contains("Window \"Invoices\"", lines);
        Assert.Contains("Window \"Export\"", lines);
        Assert.Contains("    Button \"Export…\" #ExportButton .Button [10,40 90×26]  → {\"automationId\":\"ExportButton\",\"controlType\":\"Button\"}", lines);
        Assert.Contains(lines, l => l.StartsWith("  Button \"Save\"", StringComparison.Ordinal) && l.Contains("\"window\":\"Export\"") && l.EndsWith("! disabled", StringComparison.Ordinal));

        var cut = InspectFormat.ToText(report, maxLines: 1);
        Assert.Contains("… 2 more elements", cut);
    }

    [Fact]
    public void Long_names_are_cut_to_one_line()
    {
        //Scintilla reports the editor's whole text as its name (dogfood F13).
        var editor = Element(null, "line one\nline two " + new string('x', 200), "Pane");
        var text = InspectFormat.ToText(Report(editor));

        Assert.Contains("Pane \"line one line two xxx", text);
        Assert.DoesNotContain(new string('x', 100), text.Split("→")[0]);
    }

    [Fact]
    public void The_json_has_every_field_and_locators_as_in_a_shot_list()
    {
        var report = Report(Element("ExportButton", "Export…", className: "Button"));
        using var json = JsonDocument.Parse(InspectFormat.ToJson(report));
        var root = json.RootElement;
        var element = root.GetProperty("elements")[0];

        Assert.Equal(42, root.GetProperty("processId").GetInt32());
        Assert.Equal("Invoices", root.GetProperty("windows")[0].GetString());
        Assert.Equal("ExportButton", element.GetProperty("automationId").GetString());
        Assert.Equal("Pane#Toolbar:", element.GetProperty("path")[0].GetString());
        Assert.Equal(90, element.GetProperty("bounds").GetProperty("width").GetInt32());
        Assert.True(element.GetProperty("enabled").GetBoolean());
        Assert.True(element.GetProperty("finds").GetBoolean());

        //The locator reads back as a shot list locator.
        var locator = JsonSerializer.Deserialize<Locator>(element.GetProperty("locator").GetRawText(), ShotList.Json);
        Assert.Equal(new Locator("ExportButton", ControlType: "Button"), locator);
    }

    [Theory]
    [InlineData("View>Word wrap", new[] { "View", "Word wrap" })]
    [InlineData(" Tools > Options… ", new[] { "Tools", "Options…" })]
    [InlineData("#ExportButton", new[] { "#ExportButton" })]
    public void Click_paths_split_at_the_arrow(string path, string[] segments)
    {
        Assert.Equal(segments, Inspector.ParsePath(path));
    }

    [Fact]
    public void Click_segments_try_menu_items_first_and_hash_means_an_id()
    {
        Assert.Equal(new[] { new Locator(Name: "File", ControlType: "MenuItem"), new Locator(Name: "File") }, Inspector.SegmentLocators("File"));
        Assert.Equal(new[] { new Locator(AutomationId: "ExportButton") }, Inspector.SegmentLocators("#ExportButton"));
        Assert.Throws<ArgumentException>(() => Inspector.ParsePath(" > "));
    }

    [Fact]
    public void Cli_options_are_parsed_and_bad_ones_refused()
    {
        var (request, json, output, keepOpen, saved) = InspectCommand.Parse(["App.exe", "--args", "--v2", "--click", "File>Export…", "--click", "#Ok", "--depth", "3", "--json", "--keep-open"]);
        Assert.False(request.Masks);
        Assert.True(InspectCommand.Parse(["App.exe", "--masks", "--json"]).Request.Masks);
        Assert.Null(saved);

        var fromReport = InspectCommand.Parse(["--report", "old.json", "--masks", "--json", "--out", "new.json"]);
        Assert.Equal(Path.GetFullPath("old.json"), fromReport.Report);
        Assert.True(fromReport.Request.Masks);
        Assert.True(fromReport.Json);
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["--report", "old.json", "--click", "View"]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["App.exe", "--report", "old.json"]));

        Assert.Equal(("App.exe", "--v2", (string?)null, 3), (request.App, request.Arguments, request.Attach, request.Depth));
        Assert.Equal(new[] { "File>Export…", "#Ok" }, request.Clicks!);
        Assert.True(json);
        Assert.True(keepOpen);
        Assert.Null(output);

        Assert.Equal("notepad++", InspectCommand.Parse(["--attach", "notepad++"]).Request.Attach);

        Assert.Throws<ArgumentException>(() => InspectCommand.Parse([]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["App.exe", "--attach", "1"]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["App.exe", "Other.exe"]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["App.exe", "--depth", "-1"]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["App.exe", "--click", ">"]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["--attach", "1", "--args", "x"]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["App.exe", "--wat"]));
    }

    [Fact]
    public async Task Cli_inspect_dispatches_and_reports_a_missing_app()
    {
        Assert.Equal(Program.Ok, await Program.RunAsync(["inspect", "--help"]));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Program.RunAsync(["inspect", Path.Combine(Path.GetTempPath(), "no-such-app-" + Guid.NewGuid().ToString("N") + ".exe")]));
    }
}
