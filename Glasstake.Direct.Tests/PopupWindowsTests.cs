using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// U2: which top-level windows count as popup menus (Win32 and Qt, docs/dogfood.md P14), the window list a step error
/// carries when its element was not found (P11), and the cursor restore of a mouse click.
/// </summary>
public class PopupWindowsTests
{
    [Theory]
    [InlineData("#32768", true)]
    [InlineData("Qt5QWindowPopupDropShadowSaveBits", true)]
    [InlineData("Qt5152QWindowPopupSaveBits", true)]
    [InlineData("Qt6QWindowPopup", true)]
    [InlineData("Qt5QWindowToolTipSaveBits", false)]
    [InlineData("Qt5152QWindowIcon", false)]
    [InlineData("Notepad++", false)]
    [InlineData("#32770", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Popup_classes_are_win32_menus_and_qt_popups(string? win32Class, bool popup) =>
        Assert.Equal(popup, PopupWindows.IsPopupClass(win32Class));

    [Fact]
    public void A_popup_menu_is_told_by_its_control_type_its_class_or_qts_widget_class()
    {
        Assert.True(PopupWindows.IsPopupMenu("Menu", "#32768"));
        Assert.True(PopupWindows.IsPopupMenu("Menu", "SomeOwnPopupClass"));

        //Qt may give its popup window another control type; the window class still says what it is.
        Assert.True(PopupWindows.IsPopupMenu("Window", "Qt5QWindowPopupDropShadowSaveBits", "QMenu"));
        Assert.True(PopupWindows.IsPopupMenu("Pane", "Qt5152QWindowPopupDropShadowSaveBits"));
        Assert.True(PopupWindows.IsPopupMenu("Window", "SomethingElse", "QMenu"));

        Assert.False(PopupWindows.IsPopupMenu("Window", "Qt5152QWindowIcon", "MainWindow"));
        Assert.False(PopupWindows.IsPopupMenu("Window", "#32770", "#32770"));
        Assert.False(PopupWindows.IsPopupMenu("ToolTip", "Qt5QWindowToolTipSaveBits", "QTipLabel"));
    }

    [Fact]
    public void The_window_list_names_class_type_process_title_and_the_foreground()
    {
        var text = PopupWindows.Describe(
        [
            new TopLevelWindow("#32768", "Menu", 8520, "", true, false),
            new TopLevelWindow("Notepad++", "Window", 8520, "dogfood.txt - Notepad++ [Administrator]", true, true),
            new TopLevelWindow("#32768", null, 4242, "", false, false)
        ], (640, 360));

        Assert.Equal(
            "Top-level windows now, front first: #32768 Menu pid 8520 \"\"; Notepad++ Window pid 8520 \"dogfood.txt - Notepad++ [Administrator]\" foreground; " +
            "#32768 pid 4242 (another program) \"\"; cursor at 640,360.", text);
    }

    [Fact]
    public void The_window_list_says_when_another_program_has_the_foreground_and_stays_short()
    {
        var windows = Enumerable.Range(1, PopupWindows.MaxListed + 3).Select(s => new TopLevelWindow("Cls", "Window", 1, new string('x', 100), true, false)).ToList();
        var text = PopupWindows.Describe(windows, null);

        Assert.EndsWith("; 3 more; the foreground window is none of these.", text);
        Assert.Contains("\"" + new string('x', 60) + "…\"", text);
        Assert.DoesNotContain("cursor", text);

        Assert.Equal("Top-level windows now, front first: none of the app's; the foreground window is none of these.", PopupWindows.Describe([], null));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 1920, 1080, 0, 0)]
    [InlineData(1919, 1079, 0, 0, 1920, 1080, 65535, 65535)]
    [InlineData(960, 540, 0, 0, 1921, 1081, 32768, 32768)]
    //A second screen left of the primary one: the virtual desktop starts at -1920.
    [InlineData(-1920, 0, -1920, 0, 3840, 1080, 0, 0)]
    [InlineData(0, 0, -1920, 0, 3841, 1081, 32768, 0)]
    //Outside (a cursor read during a screen change) is clamped to the edge.
    [InlineData(5000, -10, 0, 0, 1920, 1080, 65535, 0)]
    public void A_cursor_restore_maps_to_absolute_virtual_desktop_coordinates(int x, int y, int left, int top, int width, int height, int dx, int dy) =>
        Assert.Equal((dx, dy), Native.Absolute(x, y, left, top, width, height));
}
