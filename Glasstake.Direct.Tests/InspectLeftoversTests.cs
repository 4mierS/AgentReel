using Glasstake.Direct.Inspect;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Wave 9, P9x: inspect leftovers from D6 (docs/dogfood.md Run 5). P29: the <c>generated</c> mask goes on the innermost
/// named field, never on a page that holds the entropy reading (F62). P30: popup items listed twice in inspect, both
/// under the main window (F61). No desktop needed.
/// </summary>
public class InspectLeftoversTests
{
    private const string KeePassXc = "KeePassXC";
    private const string Page = "MainWindow.centralwidget.stackedWidget.pagePasswordGenerator";
    private const string Widget = Page + ".passwordGeneratorWidget";

    private static ElementInfo Element(string type, string? id, string? name, Box bounds, string[] path, string window = KeePassXc) =>
        new(id, name, type, null, path, bounds, window);

    /// <summary>
    /// KeePassXC 2.7.9's Tools › Password Generator as D6 dumped it (run 49417135384): the page Group
    /// <c>…stackedWidget.pagePasswordGenerator</c> <c>[0,135 800×441]</c> holds the generator widget, which holds the
    /// "Generated password" Group <c>[69,186 584×29]</c> (a nameless line edit inside it, same bounds), the entropy and
    /// quality labels and the strength bar (D5's positions).
    /// </summary>
    private static List<ElementInfo> Generator()
    {
        string[] window = ["Window#:KeePassXC"];
        string[] page = [.. window, "Group#" + Page + ":"];
        string[] widget = [.. page, "Group#" + Widget + ":"];
        string[] group = [.. widget, "Group#" + Widget + ".editNewPassword:Generated password"];
        string[] edit = [.. group, "Edit#" + Widget + ".editNewPassword.passwordEdit:"];

        return
        [
            Element("Group", Page, null, new Box(0, 135, 800, 441), window),
            Element("Group", Widget, null, new Box(0, 135, 800, 441), page),
            Element("Text", Widget + ".strengthLabel", "Password Quality: Excellent", new Box(69, 232, 149, 21), widget),
            Element("Text", Widget + ".entropyLabel", "Entropy: 115.07 bit", new Box(550, 232, 103, 21), widget),
            Element("Group", Widget + ".editNewPassword", "Generated password", new Box(69, 186, 584, 29), widget),
            Element("Edit", Widget + ".editNewPassword.passwordEdit", null, new Box(69, 186, 584, 29), group),
            Element("CheckBox", null, "Toggle Password (Ctrl+H)", new Box(627, 191, 22, 18), edit),
            Element("ProgressBar", Widget + ".entropyProgressBar", null, new Box(69, 221, 584, 5), widget),
            Element("Button", Widget + ".buttonGenerate", null, new Box(659, 186, 33, 29), widget)
        ];
    }

    [Fact]
    public void P29_the_generated_mask_lands_on_the_password_field_not_on_the_page()
    {
        var masks = MaskSuggestions.Suggest(Generator());

        //D6: four suggestions, the generated one on the page (F62). Now on "Generated password".
        var generated = Assert.Single(masks, m => m.Kind == "generated");
        Assert.Equal(Widget + ".editNewPassword", generated.AutomationId);
        Assert.Equal("Group", generated.ControlType);
        Assert.True(generated.Optional);
        Assert.Contains("Entropy: 115.07 bit", generated.Reason);

        Assert.DoesNotContain(masks, m => m.AutomationId == Page || m.AutomationId == Widget);
        Assert.DoesNotContain(masks, m => m.AutomationId == Widget + ".editNewPassword.passwordEdit");
        Assert.Equal(4, masks.Count);
        Assert.Equal(new[] { "dependent", "measurement", "generated", "progress" }, masks.Select(s => s.Kind));
    }

    [Fact]
    public void P29_a_panel_holding_another_suggestion_is_never_suggested()
    {
        //A panel named for the password that holds the strength bar (a suggestion), the reading beside it.
        string[] window = ["Window#:KeePassXC"];
        List<ElementInfo> elements =
        [
            Element("Pane", "passwordPanel", "Password", new Box(10, 100, 600, 60), window),
            Element("ProgressBar", "strengthBar", null, new Box(20, 150, 580, 5), ["Window#:KeePassXC", "Pane#passwordPanel:Password"]),
            Element("Text", "entropyLabel", "Entropy: 80 bit", new Box(620, 120, 100, 20), window)
        ];

        Assert.DoesNotContain(MaskSuggestions.Suggest(elements), m => m.Kind == "generated");
    }

    [Fact]
    public void P29_of_nested_matches_the_innermost_named_one_wins_else_the_innermost()
    {
        string[] window = ["Window#:KeePassXC"];
        string[] outer = [.. window, "Group#secretBox:Secret"];
        string[] inner = [.. outer, "Group#secretBox.generatedPassword:Generated password"];
        var reading = Element("Text", "entropyLabel", "Entropy: 80 bit", new Box(400, 140, 100, 20), window);

        //Named outer and inner: the inner one.
        List<ElementInfo> named =
        [
            Element("Group", "secretBox", "Secret", new Box(10, 100, 380, 40), window),
            Element("Group", "secretBox.generatedPassword", "Generated password", new Box(12, 102, 376, 36), outer),
            Element("Edit", "secretBox.generatedPassword.passwordEdit", null, new Box(12, 102, 376, 36), inner),
            reading
        ];

        Assert.Equal(["secretBox.generatedPassword"], MaskSuggestions.Suggest(named).Where(w => w.Kind == "generated").Select(s => s.AutomationId));

        //Nothing named: the innermost.
        List<ElementInfo> nameless =
        [
            Element("Group", "passwordPanel", null, new Box(10, 100, 380, 40), window),
            Element("Edit", "passwordPanel.passwordEdit", null, new Box(12, 102, 376, 36), ["Window#:KeePassXC", "Group#passwordPanel:"]),
            reading
        ];

        Assert.Equal(["passwordPanel.passwordEdit"], MaskSuggestions.Suggest(nameless).Where(w => w.Kind == "generated").Select(s => s.AutomationId));
    }

    // P30. Boxes in screen pixels; the main window somewhere on the screen. Both copies were walked under it (D6).
    private static readonly Box Main = new(200, 100, 1200, 800);

    private static WalkedItem Item(string name, string? id, Box relative, Box window) =>
        new(new ElementInfo(id, name, "MenuItem", null, ["Window#:Main"], relative, "Main"), relative with { X = relative.X + window.X, Y = relative.Y + window.Y }, window);

    /// <summary>
    /// Notepad++ 8.6.9's View menu (D6): 29 items, the real ones at <c>[126,53 351×22]</c> and down, the copies at
    /// <c>[3,3 351×22]</c> and down, both relative to the main window. The <c>#32768</c> window with a 3 px frame.
    /// </summary>
    private static (List<WalkedItem> Items, OpenPopup Popup) NotepadView()
    {
        var items = new List<WalkedItem>();

        for (var i = 0; i < 29; i++)
            items.Add(Item($"Item {i}", null, new Box(126, 53 + i * 22, 351, 22), Main));

        for (var i = 0; i < 29; i++)
            items.Add(Item($"Item {i}", null, new Box(3, 3 + i * 22, 351, 22), Main));

        //The menu bar item that opened it stays.
        items.Add(Item("View", null, new Box(120, 30, 40, 20), Main));

        var window = new Box(Main.X + 123, Main.Y + 50, 357, 29 * 22 + 6);
        return (items, new OpenPopup(window, window with { X = window.X + 3, Y = window.Y + 3, Width = 351, Height = 29 * 22 }));
    }

    [Fact]
    public void P30_win32_menu_copies_under_the_same_window_are_dropped()
    {
        var (items, popup) = NotepadView();
        var dropped = PopupItems.SameWindowCopies(items, [popup]);

        Assert.Equal(Enumerable.Range(29, 29), dropped.Order());
        Assert.Empty(PopupItems.KeptSameWindowCopies(items, [popup]));
    }

    [Fact]
    public void P30_seven_zip_file_menu_copies_are_dropped()
    {
        //7-Zip 24.08 File menu (D6): real [11,516 243×22], copy [3,466 243×22]: the popup's corner at [8,50].
        var real = Item("Exit", null, new Box(11, 516, 243, 22), Main);
        var copy = Item("Exit", null, new Box(3, 466, 243, 22), Main);
        var popup = new OpenPopup(new Box(Main.X + 8, Main.Y + 50, 249, 500));

        Assert.Equal([1], PopupItems.SameWindowCopies([real, copy], [popup]));
    }

    /// <summary>
    /// KeePassXC's Entries menu (D6): "New Entry…" <c>[62,26]</c>/<c>[0,0]</c>, "Clone Entry…" <c>[62,72]</c>/<c>[0,46]</c>,
    /// 264×23; Tools "Password Generator" <c>[163,26]</c>/<c>[0,0]</c> 184×23. The copies are relative to the first
    /// item's corner; the Qt popup window here has a 6 px margin, more than the tolerance.
    /// </summary>
    [Fact]
    public void P30_qt_copies_relative_to_the_first_item_are_dropped()
    {
        var newReal = Item("New Entry…", "actionEntryNew", new Box(62, 26, 264, 23), Main);
        var editReal = Item("Edit Entry…", "actionEntryEdit", new Box(62, 49, 264, 23), Main);
        var cloneReal = Item("Clone Entry…", "actionEntryClone", new Box(62, 72, 264, 23), Main);
        var newCopy = Item("New Entry…", "actionEntryNew", new Box(0, 0, 264, 23), Main);
        var editCopy = Item("Edit Entry…", "actionEntryEdit", new Box(0, 23, 264, 23), Main);
        var cloneCopy = Item("Clone Entry…", "actionEntryClone", new Box(0, 46, 264, 23), Main);
        var popup = new OpenPopup(new Box(Main.X + 56, Main.Y + 20, 276, 300));

        List<WalkedItem> items = [newReal, editReal, cloneReal, newCopy, editCopy, cloneCopy];

        Assert.Equal([3, 4, 5], PopupItems.SameWindowCopies(items, [popup]).Order());

        //The player's rule is unchanged: it knows no first-item corner, so only the first item's copy is its own corner.
        Assert.Equal([3], PopupItems.StrayCopies(items, [popup]).Order());

        //Tools › Password Generator.
        var tools = new OpenPopup(new Box(Main.X + 157, Main.Y + 20, 196, 200));
        Assert.Equal([1], PopupItems.SameWindowCopies(
            [Item("Password Generator", "actionPasswordGenerator", new Box(163, 26, 184, 23), Main), Item("Password Generator", "actionPasswordGenerator", new Box(0, 0, 184, 23), Main)], [tools]));
    }

    [Fact]
    public void P30_a_copy_under_another_window_or_elsewhere_is_kept_and_said_why()
    {
        var popup = new OpenPopup(new Box(Main.X + 123, Main.Y + 50, 357, 100));
        var real = Item("Word wrap", null, new Box(126, 53, 351, 22), Main);

        //Walked under a dialog: not the twin's window.
        var dialog = new Box(900, 500, 400, 300);
        var underDialog = Item("Word wrap", null, new Box(3, 3, 351, 22), dialog);

        Assert.Empty(PopupItems.SameWindowCopies([real, underDialog], [popup]));
        Assert.Contains("walked under another window than its twin", Assert.Single(PopupItems.KeptSameWindowCopies([real, underDialog], [popup])));

        //Same window, but not at a shifted place.
        var elsewhere = Item("Word wrap", null, new Box(500, 400, 351, 22), Main);
        Assert.Empty(PopupItems.SameWindowCopies([real, elsewhere], [popup]));
        Assert.Contains("not at a shifted place", Assert.Single(PopupItems.KeptSameWindowCopies([real, elsewhere], [popup])));

        //No popup: nothing judged.
        Assert.Empty(PopupItems.SameWindowCopies([real, underDialog], []));
    }

    [Fact]
    public void P30_the_report_says_which_popups_inspect_sees()
    {
        var (items, popup) = NotepadView();
        SeenPopup[] seen =
        [
            new("#32768", 4242, true, popup.Bounds, popup.Client, 0),
            new("Qt5QWindowPopupDropShadowSaveBits", 77, false, new Box(10, 10, 100, 100), new Box(10, 10, 100, 100), 0)
        ];

        var notes = InspectPopups.Notes(seen, items, clicked: true, out var dropped);

        Assert.Equal(29, dropped.Count);
        Assert.Equal($"Popup window: #32768 pid 4242 window [{popup.Bounds.X},{popup.Bounds.Y} 357×644] client [{popup.Client.X},{popup.Client.Y} 351×638], not walked as a top-level window", notes[0]);
        Assert.StartsWith("Popup window: Qt5QWindowPopupDropShadowSaveBits pid 77 (another program)", notes[1]);
        Assert.Equal("Dropped 29 stray copies of popup items found again outside the popup (\"Item 0\", \"Item 1\", \"Item 2\", …).", notes[2]);
        Assert.Equal(3, notes.Count);

        //Another program's popup is listed but not used.
        InspectPopups.Notes([seen[1]], items, clicked: true, out var none);
        Assert.Empty(none);

        //No popup after a click path: said; without one: nothing to say.
        Assert.Equal(["No popup window (#32768, QWindowPopup) is open."], InspectPopups.Notes([], items, clicked: true, out _));
        Assert.Empty(InspectPopups.Notes([], items, clicked: false, out _));
        Assert.EndsWith("walked as a top-level window (12 elements)", InspectPopups.Describe(seen[0] with { Walked = 12 }));
    }

    [Fact]
    public void P30_popup_lines_are_in_the_text_and_survive_json()
    {
        var info = new ElementInfo(null, "OK", "Button", null, ["Window#:Main"], new Box(1, 2, 3, 4), "Main");
        var report = Inspector.Build(9, "notepad++", [new InspectedElement(info, true, false)], ["View"]) with { Popups = ["Popup window: #32768 pid 9 window [1,2 3×4] client [none], not walked as a top-level window"] };

        Assert.Contains("Popup window: #32768 pid 9", InspectFormat.ToText(report));

        var again = Inspector.Rebuild(InspectFormat.FromJson(InspectFormat.ToJson(report)));
        Assert.Equal(report.Popups, again.Popups);
    }
}
