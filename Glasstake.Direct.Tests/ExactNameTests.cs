using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// M2, P23: a waitFor or expect takes no fuzzy name below <see cref="LocatorMatcher.ExactNameThreshold"/>.
/// </summary>
public class ExactNameTests
{
    private static ElementInfo Element(string? id, string? name, string type = "ListItem", string? menuId = null) =>
        new(menuId ?? id, name, type, null, ["List#entries:"], new Box(10, 80, 300, 20), "dogfood.kdbx - KeePassXC");

    [Fact]
    public void Example_bank_does_not_find_example_mail_when_the_name_must_be_exact()
    {
        //F40: the entry was never made, yet the wait was "found" with fuzzyName 65.
        var locator = new Locator(Name: "Example bank");
        var mail = Element(null, "Example mail");

        Assert.Equal(MatchKind.FuzzyName, LocatorMatcher.Best(locator, [mail])!.Kind);
        Assert.Null(LocatorMatcher.Best(locator, [mail], exactName: true));

        var near = LocatorMatcher.NearMiss(locator, [mail]);
        Assert.Same(mail, near!.Element);
        Assert.Equal("The closest was ListItem \"Example mail\" (name 75 % similar), not taken: a waitFor or expect needs the exact name.",
            LocatorMatcher.DescribeNearMiss(locator, near));
    }

    [Fact]
    public void Exact_and_near_exact_names_and_ids_still_count()
    {
        var locator = new Locator(Name: "Example bank");

        Assert.Equal(MatchKind.Name, LocatorMatcher.Best(locator, [Element(null, "Example mail"), Element(null, "example bank")], exactName: true)!.Kind);
        Assert.Equal(MatchKind.Name, LocatorMatcher.Best(locator, [Element(null, "Example bank…")], exactName: true)!.Kind);
        //Two letters swapped in a long name is above the threshold.
        Assert.NotNull(LocatorMatcher.Best(new Locator(Name: "Saved invoice-acme-corp.png"), [Element(null, "Saved invoice-acme-corp.pgn")], exactName: true));
        //An automation id decides on its own.
        Assert.Equal(MatchKind.AutomationId, LocatorMatcher.Best(new Locator("Status", "Saved", "Text"), [Element("Status", "Saved invoice.png", "Text")], exactName: true)!.Kind);
        //Nothing to compare: as before.
        Assert.Null(LocatorMatcher.NearMiss(locator, [Element(null, "Example bank")]));
    }

    [Fact]
    public void A_win32_menu_item_found_only_by_its_position_id_is_not_taken()
    {
        var locator = new Locator("Item 4", "Export", "MenuItem");
        var moved = Element(null, "Recent files", "MenuItem", menuId: "Item 4");

        Assert.Equal(MatchKind.MenuItemId, LocatorMatcher.Best(locator, [moved])!.Kind);
        Assert.Null(LocatorMatcher.Best(locator, [moved], exactName: true));
    }

    [Fact]
    public void Without_exact_names_the_fuzzy_match_is_unchanged()
    {
        Assert.NotNull(LocatorMatcher.Best(new Locator(Name: "Example bank"), [Element(null, "Example mail")]));
    }
}
