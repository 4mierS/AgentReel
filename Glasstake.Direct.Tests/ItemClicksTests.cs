using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// M3, P25: which pattern clicks on items are checked, and when a window's content counts as changed
/// (docs/dogfood.md F45).
/// </summary>
public class ItemClicksTests
{
    [Theory]
    [InlineData("ListItem", ClickWays.Select, false, true)]
    [InlineData("ListItem", ClickWays.Invoke, false, true)]
    [InlineData("TabItem", ClickWays.Select, false, true)]
    [InlineData("TreeItem", ClickWays.Select, false, true)]
    [InlineData("DataItem", ClickWays.Invoke, false, true)]
    //Already selected: selecting again changes nothing, and should not.
    [InlineData("ListItem", ClickWays.Select, true, false)]
    //A second Expand or Toggle would undo the first.
    [InlineData("TreeItem", ClickWays.Expand, false, false)]
    [InlineData("ListItem", ClickWays.Toggle, false, false)]
    //Buttons and menu items have their own rules (M2 for popup leaves).
    [InlineData("Button", ClickWays.Invoke, false, false)]
    [InlineData("MenuItem", ClickWays.Invoke, false, false)]
    [InlineData("ListItem", ClickWays.Mouse, false, false)]
    public void Pattern_clicks_on_unselected_items_are_checked(string type, string way, bool wasSelected, bool check)
    {
        Assert.Equal(check, ItemClicks.NeedsCheck(type, way, wasSelected));
    }

    [Fact]
    public void The_same_content_in_another_order_is_unchanged()
    {
        var before = new[] { "hwnd|1", Entry("Text", "General"), Entry("ListItem", "Dark Mode") };

        Assert.False(ItemClicks.ContentChanged(before, [Entry("ListItem", "Dark Mode"), "hwnd|1", Entry("Text", "General")]));
    }

    [Fact]
    public void A_page_that_was_shown_or_hidden_is_a_change()
    {
        //Notepad++ Preferences: each page is a child dialog that is shown or hidden.
        var general = new[] { "hwnd|1", "hwnd|2", Entry("ListItem", "General"), Entry("ListItem", "Dark Mode"), Entry("CheckBox", "Show status bar") };
        var dark = new[] { "hwnd|1", "hwnd|3", Entry("ListItem", "General"), Entry("ListItem", "Dark Mode"), Entry("RadioButton", "Dark mode") };

        Assert.True(ItemClicks.ContentChanged(general, dark));
    }

    [Fact]
    public void A_new_element_a_duplicate_a_rename_or_a_disabled_button_is_a_change()
    {
        var before = new[] { Entry("Text", "Ready"), Entry("Button", "Delete", enabled: false) };

        Assert.True(ItemClicks.ContentChanged(before, [.. before, Entry("Text", "Ready")]));
        Assert.True(ItemClicks.ContentChanged(before, [Entry("Text", "Picked: Dark Mode"), Entry("Button", "Delete", enabled: false)]));
        Assert.True(ItemClicks.ContentChanged(before, [Entry("Text", "Ready"), Entry("Button", "Delete")]));
        Assert.True(ItemClicks.ContentChanged(before, [Entry("Text", "Ready"), Entry("Button", "Delete", enabled: false, offscreen: true)]));
        Assert.True(ItemClicks.ContentChanged(before, [Entry("Text", "Ready")]));
    }

    [Fact]
    public void The_way_names_both_steps_when_the_mouse_followed()
    {
        Assert.Equal("SelectionItem, then mouse (nothing in the window changed)", ClickWays.ThenMouse(ClickWays.Select, "nothing in the window changed"));
    }

    private static string Entry(string type, string name, bool enabled = true, bool offscreen = false) => ItemClicks.Entry(type, name, null, enabled, offscreen);
}
