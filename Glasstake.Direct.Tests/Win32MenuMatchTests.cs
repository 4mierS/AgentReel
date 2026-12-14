using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// P5 (U1): Win32 menu items get their automation id from the UIA menu proxy: "Item " + the command id, or, for an
/// item that opens a submenu, "Item " + its position. A new entry above shifts the positions, so the name decides.
/// </summary>
public class Win32MenuMatchTests
{
    private static ElementInfo Item(string id, string name, int y, string menu = "Tools") =>
        new(id, name, "MenuItem", null, ["MenuBar#MenuBar:Application", $"MenuItem#Item 1:{menu}", $"Menu#MenuPopup:{menu}"], new Box(4, y, 160, 22), "Sample");

    private static Locator Baseline(ElementInfo element) => new(element.AutomationId, element.Name, element.ControlType, Snapshot: LocatorMatcher.SnapshotOf(element));

    [Theory]
    [InlineData("Item 1", true)]
    [InlineData("Item 40001", true)]
    [InlineData("Separator 3", true)]
    [InlineData("Item", false)]
    [InlineData("Item ", false)]
    [InlineData("Item 3a", false)]
    [InlineData("MenuExport", false)]
    [InlineData("item 3", false)]
    [InlineData(null, false)]
    public void Win32_menu_ids_are_recognized_by_shape(string? id, bool expected) =>
        Assert.Equal(expected, LocatorMatcher.LooksLikeWin32MenuId(id));

    [Fact]
    public void A_shifted_position_id_does_not_pick_the_wrong_item()
    {
        //v1: "Recent" opens a submenu and is the first entry, so it is "Item 1". v2 adds "Export" above it: "Export"
        //is now "Item 1" and "Recent" is "Item 2". Before U1 the id match picked "Export" with full confidence.
        var recentV1 = Item("Item 1", "Recent", 2);
        var exportV2 = Item("Item 1", "Export", 2);
        var recentV2 = Item("Item 2", "Recent", 24);

        var locator = Baseline(recentV1);
        var match = LocatorMatcher.Best(locator, [exportV2, recentV2]);

        Assert.Same(recentV2, match!.Element);
        Assert.Equal(MatchKind.Name, match.Kind);
        Assert.Equal(Drift.Moved, LocatorMatcher.Classify(locator, match));
    }

    [Fact]
    public void The_id_alone_finds_a_renamed_item_but_as_changed()
    {
        //A command id ("Item 101") usually stays when the item is renamed; a position may not. Either way a person
        //should look, so it is found but reported as changed.
        var before = Item("Item 101", "Options…", 24);
        var renamed = Item("Item 101", "Settings…", 24);

        var locator = Baseline(before);
        var match = LocatorMatcher.Best(locator, [renamed]);

        Assert.Same(renamed, match!.Element);
        Assert.Equal(MatchKind.MenuItemId, match.Kind);
        Assert.Equal(Drift.Changed, LocatorMatcher.Classify(locator, match));
    }

    [Fact]
    public void The_same_name_and_id_is_unchanged()
    {
        var item = Item("Item 102", "Benchmark", 60);
        var locator = Baseline(item);

        var match = LocatorMatcher.Best(locator, [Item("Item 101", "Options…", 24), item]);

        Assert.Same(item, match!.Element);
        Assert.Equal(Drift.Unchanged, LocatorMatcher.Classify(locator, match));
    }

    [Fact]
    public void A_locator_with_only_a_menu_id_is_taken_as_written()
    {
        var item = Item("Item 101", "Options…", 24);
        var locator = new Locator("Item 101", ControlType: "MenuItem");

        var match = LocatorMatcher.Best(locator, [item]);

        Assert.Equal(MatchKind.AutomationId, match!.Kind);
        Assert.Equal(Drift.Unchanged, LocatorMatcher.Classify(locator, match));
    }

    [Fact]
    public void A_name_only_locator_finds_a_win32_menu_item_by_name()
    {
        var match = LocatorMatcher.Best(new Locator(Name: "Benchmark", ControlType: "MenuItem"), [Item("Item 101", "Options…", 24), Item("Item 102", "Benchmark", 60)]);

        Assert.Equal("Benchmark", match!.Element.Name);
        Assert.Equal(MatchKind.Name, match.Kind);
    }

    [Fact]
    public void The_path_tells_apart_items_with_the_same_name_in_two_menus()
    {
        //Same command id in both menus, same place in each: only the path (which menu) tells them apart.
        var inTools = Item("Item 201", "Options", 24, "Tools");
        var inView = Item("Item 201", "Options", 24, "View");
        var locator = Baseline(inView);

        Assert.Same(inView, LocatorMatcher.Best(locator, [inTools, inView])!.Element);
    }

    [Fact]
    public void Other_menu_items_keep_the_strong_id_match()
    {
        //WPF and WinForms menu items carry ids their authors chose; those still win over a name elsewhere.
        var byId = new ElementInfo("MenuExport", "Export file", "MenuItem", null, [], new Box(0, 0, 10, 10), "Sample");
        var byName = new ElementInfo("MenuOther", "Export…", "MenuItem", null, [], new Box(0, 30, 10, 10), "Sample");

        var match = LocatorMatcher.Best(new Locator("MenuExport", "Export…", "MenuItem"), [byName, byId]);

        Assert.Same(byId, match!.Element);
        Assert.Equal(MatchKind.AutomationId, match.Kind);
    }
}
