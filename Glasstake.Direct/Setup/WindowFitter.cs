using System.Runtime.InteropServices;

namespace Glasstake.Direct.Setup;

/// <summary>
/// Resizes the app's main window to the baseline's client size before the shot list plays (and measures it, so a
/// baseline can record it). The math is in <see cref="WindowPlacement"/>; this is the Win32 part.
/// </summary>
public static partial class WindowFitter
{
    /// <summary>
    /// Measures the window and, when <paramref name="wanted"/> is set, fits it: restores a maximized or minimized
    /// window, moves it to a screen that holds it (see <see cref="WindowPlacement.Plan"/>) and sets its size so the
    /// client area matches. Never throws for a window that went away; the fit then says so.
    /// </summary>
    public static WindowFit Fit(IntPtr hwnd, WindowSize? wanted, bool avoidPrimary = true)
    {
        if (hwnd == IntPtr.Zero)
            return new WindowFit(FitStatus.Failed, wanted, null, wanted == null ? null : "The app has no window to resize.");

        //Physical pixels for every call, whatever DPI awareness the host process has.
        var previous = SetThreadDpiAwarenessContext(PerMonitorAwareV2);

        try
        {
            if (wanted == null)
                return new WindowFit(FitStatus.Measured, null, Measure(hwnd));

            if (IsZoomed(hwnd) || IsIconic(hwnd))
            {
                ShowWindow(hwnd, Restore);
                Thread.Sleep(200);
            }

            var screens = Screens();
            var (window, client) = Rects(hwnd);
            var outer = WindowPlacement.OuterSize(wanted, window, client);
            var current = WindowPlacement.ScreenOf(window, screens);
            var plan = WindowPlacement.Plan(outer, window, screens, current, avoidPrimary, wanted.Dpi);

            if (plan == null)
                return new WindowFit(FitStatus.TooSmall, wanted, Measure(hwnd), WindowPlacement.TooSmallNote(wanted, outer, screens));

            //A move to a screen with another scale makes a per-monitor aware app resize itself (WM_DPICHANGED), and its
            //frame changes with it: move first, then measure the frame again and size the window.
            if (plan.Moved)
            {
                SetWindowPos(hwnd, IntPtr.Zero, plan.Outer.X, plan.Outer.Y, 0, 0, NoSize | NoZOrder | NoActivate);
                Thread.Sleep(250);
                (window, client) = Rects(hwnd);
                outer = WindowPlacement.OuterSize(wanted, window, client);
                plan = WindowPlacement.Plan(outer, window, screens, WindowPlacement.ScreenOf(window, screens), avoidPrimary, wanted.Dpi) ?? plan;
            }

            SetWindowPos(hwnd, IntPtr.Zero, plan.Outer.X, plan.Outer.Y, plan.Outer.Width, plan.Outer.Height, NoZOrder | NoActivate);
            Thread.Sleep(150);

            //A menu bar that wraps at the new width changes the frame; one correction by the difference settles it.
            var actual = Measure(hwnd);

            if (actual.Width != wanted.Width || actual.Height != wanted.Height)
            {
                (window, _) = Rects(hwnd);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, window.Width + wanted.Width - actual.Width, window.Height + wanted.Height - actual.Height, NoMove | NoZOrder | NoActivate);
                Thread.Sleep(150);
                actual = Measure(hwnd);
            }

            return WindowPlacement.Verdict(wanted, actual);
        }
        finally
        {
            if (previous != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previous);
        }
    }

    /// <summary>
    /// The window's client size in physical pixels and its DPI.
    /// </summary>
    public static WindowSize Measure(IntPtr hwnd)
    {
        var (_, client) = Rects(hwnd);
        var dpi = (int)GetDpiForWindow(hwnd);
        return new WindowSize(client.Width, client.Height, dpi > 0 ? dpi : null);
    }

    private static (Box Window, Box Client) Rects(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var window);
        GetClientRect(hwnd, out var client);
        return (ToBox(window), new Box(0, 0, client.Right - client.Left, client.Bottom - client.Top));
    }

    private static List<ScreenArea> Screens()
    {
        var screens = new List<ScreenArea>();
        var handle = GCHandle.Alloc(screens);

        try
        {
            unsafe
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, &OnMonitor, GCHandle.ToIntPtr(handle));
            }
        }
        finally
        {
            handle.Free();
        }

        return screens;
    }

    [UnmanagedCallersOnly]
    private static int OnMonitor(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr state)
    {
        var screens = (List<ScreenArea>)GCHandle.FromIntPtr(state).Target!;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };

        if (GetMonitorInfo(monitor, ref info))
        {
            var dpi = GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? (int)x : 96;
            screens.Add(new ScreenArea(ToBox(info.Work), (info.Flags & PrimaryMonitor) != 0, dpi));
        }

        return 1;
    }

    private static Box ToBox(Rect rect) => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    private const uint PrimaryMonitor = 1;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    private const int Restore = 9;
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(IntPtr hwnd, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, int> callback, IntPtr state);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
