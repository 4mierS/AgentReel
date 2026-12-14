using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Glasstake.Direct.Processes;

namespace Glasstake.Direct;

/// <summary>
/// A live element together with what the matcher sees of it.
/// </summary>
/// <param name="ScreenBox">Set when the element was found by its picture (<see cref="Vision"/>): where it is on screen.
/// <see cref="Element"/> is then only what UI Automation has at that place, so clicks go there by mouse.</param>
public sealed record LiveElement(AutomationElement Element, ElementInfo Info, AutomationElement TopWindow, Rect? ScreenBox = null);

/// <summary>
/// UI Automation access for one app: its top-level windows (those of its own helper processes too, see
/// <see cref="ProcessFamily"/>), their element trees, and actions on elements. Actions use UIA patterns; real mouse and
/// keyboard input is the fallback and only goes to this app.
/// </summary>
public sealed class Uia
{
    /// <param name="processId">The app's process (the one launched or attached to).</param>
    /// <param name="followChildProcesses">Also take the windows of the helper processes the app starts from its own
    /// folder (7-Zip shows its benchmark from 7zG.exe). On by default.</param>
    public Uia(int processId, bool followChildProcesses = true)
    {
        ProcessId = processId;
        Family = followChildProcesses ? new ProcessFamily(processId) : null;
    }

    /// <summary>
    /// Stops walking huge trees (data grids with thousands of cells).
    /// </summary>
    public const int MaxElements = 4000;

    private const int MaxDepth = 40;

    public int ProcessId { get; }

    /// <summary>
    /// The app's process family; null when only <see cref="ProcessId"/> is followed.
    /// </summary>
    public ProcessFamily? Family { get; }

    /// <summary>
    /// The ids of the app's running processes, <see cref="ProcessId"/> first.
    /// </summary>
    public IReadOnlyList<int> ProcessIds => Family?.Ids() ?? [ProcessId];

    /// <summary>
    /// True when <paramref name="processId"/> is one of the app's processes, so input may go there.
    /// </summary>
    public bool Owns(int processId) => processId == ProcessId || ProcessIds.Contains(processId);

    /// <summary>
    /// The app's top-level windows, main window first (the one without an owner comes first in z-order rarely, so
    /// the biggest is taken as main), then its open popup menus.
    /// </summary>
    /// <remarks>
    /// The windows come from Win32 (EnumWindows), not from a search of the desktop's UIA children: such a search asks
    /// every program's windows, and one hung program (a suspended store app) adds seconds to every call.
    /// A Win32 popup menu (class <c>#32768</c>, control type Menu) is a top-level window of its own that UIA lists under
    /// the desktop, not under the menu item that opened it, so its items are only found when it is walked as well
    /// (Notepad++, docs/dogfood.md F14). Qt shows a <c>QMenu</c> in a top-level window of its own as well
    /// (<c>Qt5QWindowPopup…</c>, KeePassXC, F27): popups are told by their Win32 class too (<see cref="PopupWindows"/>).
    /// </remarks>
    public IReadOnlyList<AutomationElement> TopWindows()
    {
        var windows = new List<AutomationElement>();
        var menus = new List<AutomationElement>();

        foreach (var hwnd in Native.TopLevelWindowsOf(ProcessIds))
        {
            try
            {
                var window = AutomationElement.FromHandle(hwnd);
                var type = window.Current.ControlType;

                if (PopupWindows.IsPopupMenu(TypeName(type), Native.ClassOf(hwnd), window.Current.ClassName))
                    type = ControlType.Menu;

                if (type != ControlType.Window && type != ControlType.Menu)
                    continue;

                if (type == ControlType.Menu)
                {
                    //Taken whatever UIA calls its parent: the Win32 menu proxy also lists an opened submenu under the
                    //item that opened it, but not every way of opening it does (a real click instead of Expand). Items
                    //found twice score the same, and the first (under the item) wins.
                    menus.Add(window);
                    continue;
                }

                //Owned windows that UIA lists under their owner are walked from there (see Elements).
                if (Equals(TreeWalker.ControlViewWalker.GetParent(window), AutomationElement.RootElement))
                    windows.Add(window);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or ArgumentException or InvalidOperationException)
            {
                //Closed meanwhile.
            }
        }

        return windows.OrderByDescending(o => Area(o.Current.BoundingRectangle)).Concat(menus).ToList();
    }

    /// <summary>
    /// True for an open popup menu among <see cref="TopWindows"/>.
    /// </summary>
    public static bool IsPopupMenu(AutomationElement top)
    {
        try
        {
            var current = top.Current;
            return PopupWindows.IsPopupMenu(TypeName(current.ControlType), Native.ClassOf(new IntPtr(current.NativeWindowHandle)), current.ClassName);
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
    }

    /// <summary>
    /// The visible top-level windows that tell why an element was not found, in one sentence: the app's own (with
    /// their UIA control type), popup windows of any program, the foreground window, and the cursor position.
    /// Never throws (it only adds to an error).
    /// </summary>
    public string DescribeWindows()
    {
        try
        {
            var foreground = Native.Foreground();
            var windows = new List<TopLevelWindow>();

            foreach (var hwnd in Native.TopLevelWindows(null))
            {
                var process = Native.ProcessIdOf(hwnd);
                var ours = Owns(process);
                var className = Native.ClassOf(hwnd);

                if (!ours && hwnd != foreground && !PopupWindows.IsPopupClass(className))
                    continue;

                string? type = null;

                //Only the app's own windows are asked through UI Automation: another program may hang.
                if (ours)
                {
                    try
                    {
                        type = TypeName(AutomationElement.FromHandle(hwnd).Current.ControlType);
                    }
                    catch (Exception ex) when (ex is ElementNotAvailableException or ArgumentException or InvalidOperationException or COMException)
                    {
                        type = "(no UIA element)";
                    }
                }

                windows.Add(new TopLevelWindow(className, type, process, Native.TitleOf(hwnd), ours, hwnd == foreground));
            }

            return PopupWindows.Describe(windows, Native.Cursor());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"The windows could not be listed ({ex.GetType().Name}).";
        }
    }

    /// <summary>
    /// Chromium-based apps (Electron, WebView2 hosts) build their accessibility tree only when a client asks, and a walk
    /// that asks right after the window appears, before the page is loaded, can leave the tree empty for good. So a
    /// freshly launched Chromium window gets a moment before the first walk (see also <see cref="FindAsync"/>).
    /// Other apps return at once.
    /// </summary>
    public async Task WaitForWebContentAsync(CancellationToken token)
    {
        if (Native.TopLevelWindowsOf(ProcessIds).Any(Native.IsChromium))
            await Task.Delay(1500, token);
    }

    /// <summary>
    /// True when a Chromium window of the app shows no page in UI Automation yet (no Document element).
    /// </summary>
    private bool WebTreeMissing(IReadOnlyList<LiveElement> elements) =>
        !elements.Any(a => a.Info.ControlType == "Document") && Native.TopLevelWindowsOf(ProcessIds).Any(Native.IsChromium);

    /// <summary>
    /// The titles of all the app's windows, including owned dialogs that UIA lists under their owner.
    /// </summary>
    public IReadOnlyList<string> WindowTitles()
    {
        var titles = new List<string>();
        var isWindow = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window);

        foreach (var window in TopWindows().Where(w => !IsPopupMenu(w)))
        {
            try
            {
                titles.Add(window.Current.Name ?? "");
                titles.AddRange(window.FindAll(TreeScope.Descendants, isWindow).Cast<AutomationElement>().Select(s => s.Current.Name ?? ""));
            }
            catch (ElementNotAvailableException)
            {
                //Closed meanwhile.
            }
        }

        return titles;
    }

    /// <summary>
    /// Every element of every top-level window of the app, with its ancestor path. Owned windows (dialogs) are
    /// found whether UIA lists them under the desktop or under their owner.
    /// </summary>
    public List<LiveElement> Elements()
    {
        var list = new List<LiveElement>();
        var cache = new CacheRequest { TreeScope = TreeScope.Element };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);

        string? mainTitle = null;

        foreach (var window in TopWindows())
        {
            var origin = window.Current.BoundingRectangle;
            var title = window.Current.Name ?? "";
            List<string> path = [];

            //A popup menu belongs to the window it was opened from: its items are in that window for a locator's
            //"window", and the menu (named after the item that opened it) starts their path, so "Options" in the
            //Tools menu and in the View menu stay apart.
            if (IsPopupMenu(window))
            {
                path.Add(Segment(InfoOf(window, title, origin, [], cached: false)));
                title = mainTitle ?? title;
            }
            else
            {
                mainTitle ??= title;
            }

            using (cache.Activate())
                Walk(TreeWalker.ControlViewWalker, window, window, title, origin, path, 0, list, cache);

            if (list.Count >= MaxElements)
                break;
        }

        return WithoutStrayCopies(list);
    }

    /// <summary>
    /// Drops the stray copies of an open popup menu's items (<see cref="PopupItems.StrayCopies"/>, docs/dogfood.md F34):
    /// UIA lists them again outside the popup with popup-relative bounds, and a click on such a copy does nothing.
    /// </summary>
    private static List<LiveElement> WithoutStrayCopies(List<LiveElement> list)
    {
        var windows = new Dictionary<AutomationElement, Box>(ReferenceEqualityComparer.Instance);
        var popups = new List<OpenPopup>();

        foreach (var top in list.Select(s => s.TopWindow).Distinct(ReferenceEqualityComparer.Instance).Cast<AutomationElement>())
        {
            try
            {
                var box = ScreenBox(top.Current.BoundingRectangle);
                windows[top] = box;

                if (IsPopupMenu(top))
                {
                    //The Win32 boxes of the popup window: Qt's popup element can report another box than its window
                    //(docs/dogfood.md F54, P27), so its items are told by the window they are shown in.
                    var hwnd = new IntPtr(top.Current.NativeWindowHandle);
                    var window = hwnd == IntPtr.Zero ? default : Native.WindowBox(hwnd);
                    var client = hwnd == IntPtr.Zero ? default : Native.ClientBox(hwnd);

                    if (!window.IsEmpty || !box.IsEmpty)
                        popups.Add(new OpenPopup(window.IsEmpty ? box : window, client, box));
                }
            }
            catch (ElementNotAvailableException)
            {
                windows[top] = default;
            }
        }

        if (popups.Count == 0)
            return list;

        //Info.Bounds are relative to the element's top-level window: back to the screen.
        var walked = list.Select(s =>
        {
            var window = windows[s.TopWindow];
            var bounds = s.Info.Bounds;
            return new WalkedItem(s.Info, bounds.IsEmpty ? default : bounds with { X = bounds.X + window.X, Y = bounds.Y + window.Y }, window);
        }).ToList();

        var stray = PopupItems.StrayCopies(walked, popups);
        LogKeptCopies(PopupItems.KeptCopies(walked, popups));
        return stray.Count == 0 ? list : list.Where((_, i) => !stray.Contains(i)).ToList();
    }

    private static readonly HashSet<string> LoggedCopies = [];

    /// <summary>
    /// Copies of popup items that look stray but are kept go to stderr once each, with the boxes they were judged by
    /// (docs/dogfood.md P27): stdout is the MCP server's protocol, stderr lands in the client's and the CLI's log.
    /// </summary>
    private static void LogKeptCopies(IReadOnlyList<string> kept)
    {
        foreach (var line in kept)
        {
            lock (LoggedCopies)
            {
                if (LoggedCopies.Count > 200 || !LoggedCopies.Add(line))
                    continue;
            }

            try
            {
                Console.Error.WriteLine("glasstake: " + line);
            }
            catch (System.IO.IOException)
            {
                //No stderr.
            }
        }
    }

    private static Box ScreenBox(Rect rect) =>
        rect.IsEmpty || double.IsInfinity(rect.Width) ? default : new Box((int)Math.Round(rect.X), (int)Math.Round(rect.Y), (int)Math.Round(rect.Width), (int)Math.Round(rect.Height));

    private static void Walk(TreeWalker walker, AutomationElement parent, AutomationElement top, string title, Rect origin, List<string> path, int depth, List<LiveElement> list, CacheRequest cache)
    {
        if (depth > MaxDepth)
            return;

        AutomationElement? child;

        try
        {
            child = walker.GetFirstChild(parent, cache);
        }
        catch (ElementNotAvailableException)
        {
            return;
        }

        while (child != null && list.Count < MaxElements)
        {
            ElementInfo info;

            try
            {
                info = InfoOf(child, title, origin, path, cached: true);
            }
            catch (ElementNotAvailableException)
            {
                break;
            }

            //A nested top-level window (owned dialog listed under its owner) starts its own coordinate space.
            if (info.ControlType == "Window")
            {
                var bounds = child.Cached.BoundingRectangle;
                var name = child.Cached.Name ?? "";
                list.Add(new LiveElement(child, info with { Path = [], Bounds = Relative(bounds, bounds), WindowTitle = name }, child));
                Walk(walker, child, child, name, bounds, [], depth + 1, list, cache);
            }
            else
            {
                list.Add(new LiveElement(child, info, top));
                path.Add(Segment(info));
                Walk(walker, child, top, title, origin, path, depth + 1, list, cache);
                path.RemoveAt(path.Count - 1);
            }

            try
            {
                child = walker.GetNextSibling(child, cache);
            }
            catch (ElementNotAvailableException)
            {
                break;
            }
        }
    }

    private static ElementInfo InfoOf(AutomationElement element, string title, Rect origin, List<string> path, bool cached)
    {
        var current = cached ? element.Cached : element.Current;
        var bounds = current.BoundingRectangle;

        return new ElementInfo(
            NullIfEmpty(current.AutomationId),
            NullIfEmpty(current.Name),
            TypeName(current.ControlType),
            NullIfEmpty(current.ClassName),
            path.ToList(),
            Relative(bounds, origin),
            title);
    }

    public static string Segment(ElementInfo info) => $"{info.ControlType}#{info.AutomationId}:{info.Name}";

    public static string TypeName(ControlType? type) => type?.ProgrammaticName.Replace("ControlType.", "") ?? "Custom";

    private static Box Relative(Rect bounds, Rect origin)
    {
        if (bounds.IsEmpty || double.IsInfinity(bounds.Width))
            return default;

        return new Box((int)Math.Round(bounds.X - origin.X), (int)Math.Round(bounds.Y - origin.Y), (int)Math.Round(bounds.Width), (int)Math.Round(bounds.Height));
    }

    private static double Area(Rect rect) => rect.IsEmpty || double.IsInfinity(rect.Width) ? 0 : rect.Width * rect.Height;

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    /// <summary>
    /// Finds the element that fits the locator best, retrying until it appears or the timeout ends. Then, if
    /// <paramref name="cropRoot"/> is given and the locator has a baseline crop, looks for its picture (<see cref="Vision"/>).
    /// </summary>
    /// <param name="exactName">For steps that wait for or expect something: names must fit near-exactly
    /// (<see cref="LocatorMatcher.ExactNameThreshold"/>), and no picture stands in for the element (a baseline taken from
    /// a wrong fuzzy match would show the wrong element, docs/dogfood.md F40).</param>
    public async Task<(LiveElement? Element, Match? Match)> FindAsync(Locator locator, int timeoutMs, CancellationToken token, string? cropRoot = null, bool exactName = false)
    {
        var watch = Stopwatch.StartNew();
        var nudged = 0L;

        while (true)
        {
            var elements = Elements();
            var match = LocatorMatcher.Best(locator, elements.Select(s => s.Info), exactName);

            //Offscreen duplicates (virtualized list items) lose to the visible one with the same score, which comes first.
            if (match != null)
                return (elements.First(f => ReferenceEquals(f.Info, match.Element)), match);

            //A Chromium page that stays empty is asked for its tree the way screen readers do (once a second).
            if (watch.ElapsedMilliseconds - nudged >= 1000 && WebTreeMissing(elements))
            {
                nudged = watch.ElapsedMilliseconds;
                foreach (var id in ProcessIds)
                    Native.NudgeChromium(id);
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                if (cropRoot != null && !exactName && Vision.Find(this, locator, cropRoot, elements) is { } seen)
                    return seen;

                return (null, null);
            }

            await Task.Delay(150, token);
        }
    }

    #region Actions

    /// <summary>
    /// Clicks the element: by a UIA pattern where it has one, else by the guarded mouse click.
    /// </summary>
    /// <returns>How it was clicked (<see cref="ClickWays"/>), for the step result's <c>via</c>.</returns>
    public string Click(LiveElement live)
    {
        var element = live.Element;

        //Found by its picture: the place is known, the element behind it is not.
        if (live.ScreenBox != null)
        {
            ClickWithMouse(live, 1);
            return ClickWays.Picture;
        }

        //WinForms answers Invoke only after the click handler returns, so a button that opens a modal dialog blocks
        //every further UI Automation call into the app until the dialog closes. Its buttons are windows of their own:
        //a posted BM_CLICK clicks them without waiting (and without real input). Other WinForms items get a mouse click.
        if (IsWinForms(element))
        {
            var hwnd = new IntPtr(element.Current.NativeWindowHandle);

            if (hwnd != IntPtr.Zero && (element.Current.ClassName ?? "").Contains("BUTTON", StringComparison.OrdinalIgnoreCase))
            {
                Native.PostClick(hwnd);
                return ClickWays.PostedClick;
            }

            ClickWithMouse(live, 1);
            return ClickWays.Mouse;
        }

        //Some providers refuse a pattern they list ("Operation cannot be performed"): Notepad++'s menu bar items
        //refuse Expand. A real click on the element does what a user does (guarded: only onto this app's window).
        var menu = MenuStateBefore(live);
        var content = ContentBefore(live);

        try
        {
            if (ClickByPattern(element) is { } way)
            {
                //A leaf of an open popup menu can report Invoke done and do nothing (Qt, KeePassXC's New Entry…,
                //docs/dogfood.md F36): the popup stays open. Then a real click on the item does what a user does.
                if (way == ClickWays.Invoke && menu != null && !MenuActionHappened(menu.Value))
                    return ClickWithMouseIfThere(live) ? ClickWays.ThenMouse(way, "the menu stayed open") : way;

                //A list item selected by its pattern changes nothing when the list's owner waits for the list's own
                //notification (Win32 LBN_SELCHANGE, Notepad++ Preferences, docs/dogfood.md F45): a real click sends it.
                if (content != null && ItemClicks.NeedsCheck(live.Info.ControlType, way, content.Value.WasSelected) && !ContentChangedAfter(live, content.Value.Entries))
                    return ClickWithMouseIfThere(live) ? ClickWays.ThenMouse(way, "nothing in the window changed") : way;

                return way;
            }
        }
        catch (InvalidOperationException ex) when (ex is not ElementNotEnabledException)
        {
            //Refused: clicked below.
        }

        ClickWithMouse(live, 1);
        return ClickWays.Mouse;
    }

    /// <summary>
    /// For an item whose pattern click is checked (<see cref="ItemClicks.NeedsCheck"/>): whether it was selected, and
    /// the content of its window before the click; null for other elements.
    /// </summary>
    private (bool WasSelected, List<string> Entries)? ContentBefore(LiveElement live)
    {
        try
        {
            if (!ItemClicks.NeedsCheck(live.Info.ControlType, ClickWays.Select, false))
                return null;

            var selected = live.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection) && ((SelectionItemPattern)selection).Current.IsSelected;
            return (selected, selected ? [] : ContentOf(live.TopWindow));
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Waits up to <see cref="ItemClicks.WaitMs"/> for the window's content to change.
    /// </summary>
    private static bool ContentChangedAfter(LiveElement live, List<string> before)
    {
        var watch = Stopwatch.StartNew();

        while (true)
        {
            Thread.Sleep(100);

            List<string> now;

            try
            {
                now = ContentOf(live.TopWindow);
            }
            catch (ElementNotAvailableException)
            {
                //The window closed: something happened.
                return true;
            }

            if (ItemClicks.ContentChanged(before, now))
                return true;

            if (watch.ElapsedMilliseconds >= ItemClicks.WaitMs)
                return false;
        }
    }

    /// <summary>
    /// What a window shows, for <see cref="ItemClicks.ContentChanged"/>: its visible Win32 child windows (a dialog's
    /// pages are child dialogs that are shown and hidden) and its UIA elements with name, enabled and offscreen state.
    /// </summary>
    private static List<string> ContentOf(AutomationElement window)
    {
        var entries = new List<string>();
        var hwnd = new IntPtr(window.Current.NativeWindowHandle);

        if (hwnd != IntPtr.Zero)
            entries.AddRange(Native.VisibleChildren(hwnd).Select(s => "hwnd|" + s.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var cache = new CacheRequest { TreeScope = TreeScope.Element | TreeScope.Descendants, AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);

        using (cache.Activate())
        {
            foreach (AutomationElement element in window.FindAll(TreeScope.Descendants, Automation.ControlViewCondition))
            {
                if (entries.Count > 5000)
                    break;

                var current = element.Cached;
                entries.Add(ItemClicks.Entry(TypeName(current.ControlType), current.Name, current.AutomationId, current.IsEnabled, current.IsOffscreen));
            }
        }

        return entries;
    }

    /// <summary>
    /// How long a click on a popup menu item may take to close the menu (or open a window) before it counts as not taken.
    /// </summary>
    private const int MenuActionWaitMs = 1000;

    /// <summary>
    /// For a menu item in an open popup menu window: the popup's handle, the foreground window and the app's top-level
    /// windows before the click; null for any other element.
    /// </summary>
    private (IntPtr Popup, IntPtr Foreground, HashSet<IntPtr> Windows)? MenuStateBefore(LiveElement live)
    {
        try
        {
            if (live.Info.ControlType != "MenuItem" || !IsPopupMenu(live.TopWindow))
                return null;

            var popup = new IntPtr(live.TopWindow.Current.NativeWindowHandle);

            if (popup == IntPtr.Zero)
                return null;

            return (popup, Native.Foreground(), Native.TopLevelWindowsOf(ProcessIds).ToHashSet());
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
    }

    /// <summary>
    /// Waits up to <see cref="MenuActionWaitMs"/> for the popup to close, the foreground window to change or a new
    /// window of the app to show (<see cref="PopupItems.ActionHappened"/>).
    /// </summary>
    private bool MenuActionHappened((IntPtr Popup, IntPtr Foreground, HashSet<IntPtr> Windows) before)
    {
        var watch = Stopwatch.StartNew();

        while (true)
        {
            var popupShown = Native.IsShown(before.Popup);
            var foregroundChanged = Native.Foreground() != before.Foreground;
            var newWindow = Native.TopLevelWindowsOf(ProcessIds).Any(a => !before.Windows.Contains(a) && !PopupWindows.IsPopupClass(Native.ClassOf(a)));

            if (PopupItems.ActionHappened(popupShown, foregroundChanged, newWindow) || watch.ElapsedMilliseconds >= MenuActionWaitMs)
                return PopupItems.ActionHappened(popupShown, foregroundChanged, newWindow);

            Thread.Sleep(50);
        }
    }

    /// <summary>
    /// The guarded mouse click on an item that may have gone meanwhile (the menu closed late): then nothing is left to
    /// click.
    /// </summary>
    /// <returns>False when nothing was left to click.</returns>
    private bool ClickWithMouseIfThere(LiveElement live)
    {
        try
        {
            if (live.Element.Current.IsOffscreen)
                return false;

            ClickWithMouse(live, 1);
            return true;
        }
        catch (ElementNotAvailableException)
        {
            //The menu closed after all.
            return false;
        }
    }

    /// <summary>
    /// Clicks through the element's first fitting pattern; returns the pattern's <see cref="ClickWays"/> name, or null
    /// when it has none.
    /// </summary>
    private static string? ClickByPattern(AutomationElement element)
    {
        //A menu item with a submenu opens it by Expand. Qt's menu bar items list Invoke as well, which runs the item's
        //action and leaves its menu closed (KeePassXC, docs/dogfood.md F27), so for menu items Expand comes first.
        if (OpensSubmenu(element) is { } submenu)
            return ExpandOrCollapse(submenu);

        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            Call(((InvokePattern)invoke).Invoke);
            return ClickWays.Invoke;
        }

        //Menu items with a submenu, combo boxes, tree nodes: a click opens them.
        if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand))
            return ExpandOrCollapse((ExpandCollapsePattern)expand);

        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
        {
            Call(((TogglePattern)toggle).Toggle);
            return ClickWays.Toggle;
        }

        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select))
        {
            ((SelectionItemPattern)select).Select();
            return ClickWays.Select;
        }

        return null;
    }

    private static string ExpandOrCollapse(ExpandCollapsePattern pattern)
    {
        if (pattern.Current.ExpandCollapseState == ExpandCollapseState.Expanded)
        {
            Call(pattern.Collapse);
            return ClickWays.Collapse;
        }

        Call(pattern.Expand);
        return ClickWays.Expand;
    }

    /// <summary>
    /// The Expand pattern of a menu item that has a submenu (not a leaf); null for other elements.
    /// </summary>
    private static ExpandCollapsePattern? OpensSubmenu(AutomationElement element)
    {
        if (element.Current.ControlType != ControlType.MenuItem || !element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand))
            return null;

        var pattern = (ExpandCollapsePattern)expand;
        return pattern.Current.ExpandCollapseState == ExpandCollapseState.LeafNode ? null : pattern;
    }

    /// <summary>
    /// How long a pattern call may take before it counts as having opened a modal window.
    /// </summary>
    private const int PatternWaitMs = 1500;

    /// <summary>
    /// Runs a pattern call that may open a modal window. Some frameworks (WinForms) only return from Invoke when the
    /// dialog it opened closes again, which would stall the run on the very step that opens it; such a call is left
    /// waiting on its own thread (it returns when the dialog closes) and the run goes on, so the next step can work in
    /// the dialog.
    /// </summary>
    private static void Call(Action call)
    {
        var task = Task.Factory.StartNew(call, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            if (!task.Wait(PatternWaitMs))
                task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (AggregateException ex) when (ex.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException);
        }
    }

    private static bool IsWinForms(AutomationElement element)
    {
        try
        {
            return string.Equals(element.Current.FrameworkId, "WinForm", StringComparison.OrdinalIgnoreCase);
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
    }

    public void DoubleClick(LiveElement live) => ClickWithMouse(live, 2);

    public void Type(LiveElement live, string text)
    {
        if (live.Element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && !((ValuePattern)value).Current.IsReadOnly)
        {
            var pattern = (ValuePattern)value;
            pattern.SetValue(text);

            //A password field does not give its value back (and must not): nothing to compare.
            if (live.Element.Current.IsPassword)
                return;

            //SetValue also gives the field the keyboard focus, so keys pressed on the real keyboard during a run land
            //in it. Reading the value back catches that (and fields that reformat their input) instead of filming it.
            Thread.Sleep(100);
            var now = pattern.Current.Value;

            if (!string.Equals(now, text, StringComparison.Ordinal))
                throw new InvalidOperationException($"{live.Info.ControlType} \"{live.Info.Name}\" holds \"{now}\" instead of \"{text}\". Was something typed on the keyboard during the run?");

            return;
        }

        throw new InvalidOperationException($"{live.Info.ControlType} \"{live.Info.Name}\" does not take text.");
    }

    /// <summary>
    /// The list items of an opened combo box or list. Some frameworks fill them in a moment after opening (Chromium),
    /// or show them in a popup window of their own instead of under the combo box.
    /// </summary>
    private List<AutomationElement> ItemsOf(AutomationElement element)
    {
        var isItem = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);
        var watch = Stopwatch.StartNew();

        while (true)
        {
            var items = element.FindAll(TreeScope.Descendants, isItem).Cast<AutomationElement>().ToList();

            if (items.Count == 0)
                items = TopWindows().SelectMany(s => s.FindAll(TreeScope.Descendants, isItem).Cast<AutomationElement>()).ToList();

            if (items.Count > 0 || watch.ElapsedMilliseconds > 1500)
                return items;

            Thread.Sleep(150);
        }
    }

    /// <summary>
    /// Picks the item named <paramref name="item"/>: opens the combo box or list, selects the item, closes it again.
    /// </summary>
    public void Select(LiveElement live, string item)
    {
        var element = live.Element;
        var expand = element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern) ? (ExpandCollapsePattern)pattern : null;

        try
        {
            expand?.Expand();
        }
        catch (InvalidOperationException)
        {
            //Already open, or not expandable right now.
        }

        var items = ItemsOf(element);
        var target = items.FirstOrDefault(f => string.Equals(LocatorMatcher.Normalize(f.Current.Name), LocatorMatcher.Normalize(item), StringComparison.OrdinalIgnoreCase))
            ?? items.Select(s => (Item: s, Similarity: LocatorMatcher.Similarity(s.Current.Name, item))).Where(w => w.Similarity >= LocatorMatcher.FuzzyThreshold).OrderByDescending(o => o.Similarity).Select(s => s.Item).FirstOrDefault()
            ?? throw new InvalidOperationException($"\"{item}\" is not in {live.Info.ControlType} \"{live.Info.Name}\". Items: {string.Join(", ", items.Select(s => s.Current.Name))}.");

        if (target.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll))
            ((ScrollItemPattern)scroll).ScrollIntoView();

        if (!target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
            throw new InvalidOperationException($"\"{item}\" cannot be selected.");

        ((SelectionItemPattern)selection).Select();

        try
        {
            if (expand?.Current.ExpandCollapseState == ExpandCollapseState.Expanded)
                expand.Collapse();
        }
        catch (InvalidOperationException)
        {
            //Closed by the selection.
        }
    }

    public void ScrollIntoView(LiveElement live)
    {
        if (live.Element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll))
            ((ScrollItemPattern)scroll).ScrollIntoView();
    }

    /// <summary>
    /// Sends keys like "Enter", "Ctrl+S" or "Alt+F4" to the element, after focusing it. Refused if the app does not
    /// have the foreground, so keys never land in another program.
    /// </summary>
    public void Keys(LiveElement live, string keys)
    {
        var codes = Native.ParseKeys(keys);

        live.Element.SetFocus();

        if (!IsPopupMenu(live.TopWindow))
            Native.BringToFront(new IntPtr(live.TopWindow.Current.NativeWindowHandle));

        if (!Owns(Native.ForegroundProcessId()))
            throw new InvalidOperationException("The app is not in the foreground, so no keys were sent.");

        Native.SendKeys(codes);
    }

    public void CloseWindow(AutomationElement window)
    {
        if (window.TryGetCurrentPattern(WindowPattern.Pattern, out var pattern))
            ((WindowPattern)pattern).Close();
    }

    /// <summary>
    /// Real mouse clicks, only when the point lies on a window of this app, so a click never lands in another program.
    /// </summary>
    internal void ClickWithMouse(LiveElement live, int clicks)
    {
        var bounds = live.ScreenBox ?? live.Element.Current.BoundingRectangle;

        if (bounds.IsEmpty)
            throw new InvalidOperationException($"{live.Info.ControlType} \"{live.Info.Name}\" has no visible area to click.");

        //Bringing a popup menu's window to the front would close the menu; it is on top already.
        if (!IsPopupMenu(live.TopWindow))
            Native.BringToFront(new IntPtr(live.TopWindow.Current.NativeWindowHandle));

        var x = (int)(bounds.X + bounds.Width / 2);
        var y = (int)(bounds.Y + bounds.Height / 2);

        if (!Owns(Native.ProcessIdAt(x, y)))
            throw new InvalidOperationException($"Another window covers {live.Info.ControlType} \"{live.Info.Name}\", so it was not clicked.");

        Native.Click(x, y, clicks);
    }

    #endregion

    /// <summary>
    /// The process whose window title contains <paramref name="title"/>, or null.
    /// </summary>
    public static int? FindProcessByTitle(string title)
    {
        //Win32 titles, so hung programs are not asked (GetWindowText of another process's window reads a cached copy).
        foreach (var hwnd in Native.TopLevelWindows(null))
        {
            if (Native.TitleOf(hwnd).Contains(title, StringComparison.OrdinalIgnoreCase))
                return Native.ProcessIdOf(hwnd);
        }

        return null;
    }
}

internal static partial class Native
{
    private const int InputMouse = 0;
    private const int InputKeyboard = 1;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseMove = 0x0001;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseVirtualDesk = 0x4000;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint KeyUp = 0x0002;
    private const uint GaRoot = 2;
    private const int SwRestore = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public int Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, [In] Input[] inputs, int size);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);

    [LibraryImport("user32.dll")]
    private static partial IntPtr WindowFromPoint(Point point);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    private const uint BmClick = 0x00F5;

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// Clicks a Win32 button through its message queue; returns at once, whatever the click opens.
    /// </summary>
    public static void PostClick(IntPtr hwnd)
    {
        if (!PostMessage(hwnd, BmClick, IntPtr.Zero, IntPtr.Zero))
            throw new InvalidOperationException("The button did not take the click message.");
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr state);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    private static unsafe partial int GetWindowText(IntPtr hwnd, char* text, int count);

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static int OnWindow(IntPtr hwnd, IntPtr state)
    {
        ((List<IntPtr>)GCHandle.FromIntPtr(state).Target!).Add(hwnd);
        return 1;
    }

    /// <summary>
    /// Visible top-level windows in z-order of several processes (an app and its helper processes).
    /// </summary>
    public static List<IntPtr> TopLevelWindowsOf(IReadOnlyCollection<int> processIds) =>
        processIds.Count == 1 ? TopLevelWindows(processIds.First()) : TopLevelWindows(null).Where(w => processIds.Contains(ProcessIdOf(w))).ToList();

    /// <summary>
    /// Visible top-level windows in z-order, of one process or (null) of all.
    /// </summary>
    public static unsafe List<IntPtr> TopLevelWindows(int? processId)
    {
        var all = new List<IntPtr>();
        var handle = GCHandle.Alloc(all);

        try
        {
            EnumWindows(&OnWindow, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return all.Where(w => IsWindowVisible(w) && (processId == null || ProcessIdOf(w) == processId)).ToList();
    }

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(IntPtr hwnd, char* name, int count);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? title);

    public static unsafe string ClassOf(IntPtr hwnd)
    {
        var buffer = stackalloc char[256];
        var length = GetClassName(hwnd, buffer, 256);
        return new string(buffer, 0, Math.Max(0, length));
    }

    /// <summary>
    /// A Chromium top-level window (Electron, Chrome, Edge, WebView2 hosts use this class).
    /// </summary>
    public static bool IsChromium(IntPtr hwnd) => ClassOf(hwnd).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);

    [LibraryImport("oleacc.dll")]
    private static partial int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId, in Guid iid, out IntPtr accessible);

    private static readonly Guid IAccessible = new("618736E0-3C3D-11CF-810C-00AA00389B71");
    private const uint ObjidClient = 0xFFFFFFFC;

    /// <summary>
    /// Asks each page window (Chrome_RenderWidgetHostHWND) of the app's Chromium windows for its MSAA object, which
    /// makes Chromium switch its accessibility tree on.
    /// </summary>
    public static void NudgeChromium(int processId)
    {
        foreach (var top in TopLevelWindows(processId).Where(IsChromium))
        {
            Ask(top);

            for (var child = FindWindowEx(top, IntPtr.Zero, "Chrome_RenderWidgetHostHWND", null); child != IntPtr.Zero; child = FindWindowEx(top, child, "Chrome_RenderWidgetHostHWND", null))
                Ask(child);
        }

        static void Ask(IntPtr hwnd)
        {
            if (AccessibleObjectFromWindow(hwnd, ObjidClient, IAccessible, out var accessible) == 0 && accessible != IntPtr.Zero)
                Marshal.Release(accessible);
        }
    }

    public static int ProcessIdOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var id);
        return (int)id;
    }

    public static unsafe string TitleOf(IntPtr hwnd)
    {
        var buffer = stackalloc char[512];
        var length = GetWindowText(hwnd, buffer, 512);
        return new string(buffer, 0, Math.Max(0, length));
    }

    public static int ProcessIdAt(int x, int y)
    {
        var hwnd = GetAncestor(WindowFromPoint(new Point { X = x, Y = y }), GaRoot);
        GetWindowThreadProcessId(hwnd, out var id);
        return (int)id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(IntPtr hwnd, out Rect32 rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(IntPtr hwnd, ref Point point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumChildWindows(IntPtr parent, delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr state);

    /// <summary>
    /// The window's box on screen (Win32, with any frame and system shadow area the window has); empty when unknown.
    /// </summary>
    public static Box WindowBox(IntPtr hwnd) =>
        GetWindowRect(hwnd, out var rect) ? new Box(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top) : default;

    /// <summary>
    /// The window's client area on screen; empty when unknown.
    /// </summary>
    public static Box ClientBox(IntPtr hwnd)
    {
        var corner = new Point();

        if (!GetClientRect(hwnd, out var rect) || !ClientToScreen(hwnd, ref corner))
            return default;

        return new Box(corner.X, corner.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    /// <summary>
    /// The visible descendant windows of a window (child controls, a dialog's pages).
    /// </summary>
    public static unsafe List<IntPtr> VisibleChildren(IntPtr hwnd)
    {
        var all = new List<IntPtr>();
        var handle = GCHandle.Alloc(all);

        try
        {
            EnumChildWindows(hwnd, &OnWindow, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return all.Where(IsWindowVisible).ToList();
    }

    public static IntPtr Foreground() => GetForegroundWindow();

    /// <summary>
    /// True while the window exists and is visible (a closed popup menu is hidden or destroyed).
    /// </summary>
    public static bool IsShown(IntPtr hwnd) => IsWindowVisible(hwnd);

    /// <summary>
    /// Where the cursor is now; null when it cannot be read (a secure desktop).
    /// </summary>
    public static (int X, int Y)? Cursor() => GetCursorPos(out var point) ? (point.X, point.Y) : null;

    public static int ForegroundProcessId()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        return (int)id;
    }

    public static void BringToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;

        if (IsIconic(hwnd))
            ShowWindow(hwnd, SwRestore);

        SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// Clicks at a screen point and puts the cursor back where it was.
    /// </summary>
    /// <remarks>
    /// The button events carry no position: the system clicks where the cursor is when it takes them from the input
    /// queue, which can be well after <c>SendInput</c> returns (every low-level mouse hook, such as the run's own
    /// <see cref="InputWatch"/>, sees each event first). So the cursor goes back by a move in the same batch, after the
    /// button events, and not by <c>SetCursorPos</c> a moment later: that moved the cursor away before the events were
    /// taken, so the click landed at the old place, or the release outside the menu the press had just opened, which
    /// closes it again (Notepad++'s menu bar in a shot list run, while <c>glasstake inspect</c>, without the hook,
    /// worked: docs/dogfood.md F23, P11).
    /// </remarks>
    public static void Click(int x, int y, int clicks)
    {
        var restore = GetCursorPos(out var before) && (before.X != x || before.Y != y);
        SetCursorPos(x, y);

        var inputs = new List<Input>();

        for (var i = 0; i < clicks; i++)
        {
            inputs.Add(Mouse(MouseLeftDown));
            inputs.Add(Mouse(MouseLeftUp));
        }

        var screen = (X: GetSystemMetrics(SmXVirtualScreen), Y: GetSystemMetrics(SmYVirtualScreen), Width: GetSystemMetrics(SmCxVirtualScreen), Height: GetSystemMetrics(SmCyVirtualScreen));

        if (restore && screen.Width > 1 && screen.Height > 1)
        {
            var (dx, dy) = Absolute(before.X, before.Y, screen.X, screen.Y, screen.Width, screen.Height);
            inputs.Add(new Input { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Dx = dx, Dy = dy, Flags = MouseMove | MouseAbsolute | MouseVirtualDesk } } });
        }

        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
    }

    /// <summary>
    /// A screen point as the normalized coordinates of an absolute <c>SendInput</c> move over the virtual desktop
    /// (0..65535 from its left/top edge to its right/bottom pixel).
    /// </summary>
    internal static (int Dx, int Dy) Absolute(int x, int y, int left, int top, int width, int height)
    {
        static int Scale(int value, int origin, int size) => (int)Math.Round(Math.Clamp(value - origin, 0, size - 1) * 65535.0 / (size - 1));

        return (Scale(x, left, width), Scale(y, top, height));
    }

    private static Input Mouse(uint flags) => new() { Type = InputMouse, Data = new InputUnion { Mouse = new MouseInput { Flags = flags } } };

    private static Input Key(ushort vk, bool up) => new() { Type = InputKeyboard, Data = new InputUnion { Keyboard = new KeyboardInput { Vk = vk, Flags = up ? KeyUp : 0 } } };

    /// <summary>
    /// Presses the modifiers, then the key, then releases all in reverse order.
    /// </summary>
    public static void SendKeys(IReadOnlyList<ushort> codes)
    {
        var inputs = codes.Select(s => Key(s, false)).Concat(codes.Reverse().Select(s => Key(s, true))).ToArray();
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pagedown"] = 0x22, ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27
    };

    /// <summary>
    /// "Ctrl+Shift+S" → virtual-key codes. Letters, digits, F1–F24 and the names above.
    /// </summary>
    public static IReadOnlyList<ushort> ParseKeys(string keys)
    {
        var codes = new List<ushort>();

        foreach (var part in keys.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Named.TryGetValue(part, out var code))
                codes.Add(code);
            else if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0]))
                codes.Add(char.ToUpperInvariant(part[0]));
            else if (part.Length is 2 or 3 && (part[0] is 'F' or 'f') && int.TryParse(part[1..], out var number) && number is >= 1 and <= 24)
                codes.Add((ushort)(0x70 + number - 1));
            else
                throw new ArgumentException($"Unknown key '{part}' in '{keys}'.", nameof(keys));
        }

        if (codes.Count == 0)
            throw new ArgumentException("No keys given.", nameof(keys));

        return codes;
    }
}
