using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Glasstake.Direct.Visual;

/// <summary>
/// Where the text caret was in a step frame, recorded when the frame was taken (steps.json <c>caret</c> and
/// <c>textFocus</c>). The caret blinks, so two frames of the same screen can differ by a 1–2 px wide vertical line in
/// the focused text field (dogfood F39: KeePassXC's password field). Visual drift ignores it: the recorded caret box is
/// masked in both frames, and as a fallback for apps without a Win32 caret, a thin vertical line of changed pixels
/// inside the focused text element counts as caret noise (<see cref="RemoveNoise"/>).
/// </summary>
public static partial class TextCaret
{
    /// <summary>
    /// The name of caret masks in visual.json's <c>masked</c> list.
    /// </summary>
    public const string MaskName = "text caret";

    /// <summary>
    /// Widest line that can be a caret, in pixels (1 px at 100 %, 2 px at 200 % scaling or a bold caret).
    /// </summary>
    public const int MaxWidth = 2;

    /// <summary>
    /// Shortest and tallest line that can be a caret, in pixels: about one text line from small fonts to large ones at
    /// high scaling.
    /// </summary>
    public const int MinHeight = 6;

    public const int MaxHeight = 64;

    /// <summary>
    /// The caret box masked in a compare: the recorded caret grown by one pixel on every side (anti-aliased caret edges,
    /// a caret drawn one pixel off its reported box), at least <see cref="MaxWidth"/> wide.
    /// </summary>
    public static Box Padded(Box caret) => new(caret.X - 1, caret.Y - 1, Math.Max(caret.Width, MaxWidth) + 2, caret.Height + 2);

    /// <summary>
    /// Clears caret noise from a map of changed pixels: every 8-connected group of changed pixels that is at most
    /// <see cref="MaxWidth"/> px wide, a text line tall (<see cref="MinHeight"/>..<see cref="MaxHeight"/> px, and no
    /// taller than the field) and lies inside one of <paramref name="textAreas"/> (the focused text element of either
    /// frame). A thin line that touches other changes is part of a wider group and stays a change.
    /// </summary>
    /// <returns>The boxes of the groups that were cleared, and how many pixels they had.</returns>
    public static (IReadOnlyList<Box> Lines, int Pixels) RemoveNoise(bool[] changed, int width, int height, IReadOnlyList<Box> textAreas)
    {
        var areas = textAreas.Where(w => !w.IsEmpty).ToList();

        if (areas.Count == 0)
            return ([], 0);

        var lines = new List<Box>();
        var removed = 0;
        var seen = new bool[changed.Length];
        var stack = new Stack<int>();
        var group = new List<int>();

        foreach (var area in areas)
        {
            for (var y = Math.Max(0, area.Y); y < Math.Min(height, area.Y + area.Height); y++)
            for (var x = Math.Max(0, area.X); x < Math.Min(width, area.X + area.Width); x++)
            {
                var start = y * width + x;

                if (!changed[start] || seen[start])
                    continue;

                //One group of 8-connected changed pixels (it may reach outside the area; then it is no caret).
                group.Clear();
                seen[start] = true;
                stack.Push(start);
                int left = x, right = x, top = y, bottom = y;

                while (stack.Count > 0)
                {
                    var index = stack.Pop();
                    group.Add(index);
                    var gx = index % width;
                    var gy = index / width;
                    left = Math.Min(left, gx);
                    right = Math.Max(right, gx);
                    top = Math.Min(top, gy);
                    bottom = Math.Max(bottom, gy);

                    for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = gx + dx;
                        var ny = gy + dy;

                        if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                            continue;

                        var next = ny * width + nx;

                        if (changed[next] && !seen[next])
                        {
                            seen[next] = true;
                            stack.Push(next);
                        }
                    }
                }

                var box = new Box(left, top, right - left + 1, bottom - top + 1);

                if (!IsCaretLine(box, areas))
                    continue;

                foreach (var index in group)
                    changed[index] = false;

                lines.Add(box);
                removed += group.Count;
            }
        }

        return (lines, removed);
    }

    /// <summary>
    /// A thin vertical line, about a text line tall, inside one of the text areas (2 px of slack for a caret drawn on
    /// the field's inner edge).
    /// </summary>
    internal static bool IsCaretLine(Box line, IReadOnlyList<Box> textAreas) =>
        line.Width <= MaxWidth && line.Height >= MinHeight && line.Height <= MaxHeight && line.Height >= 3 * line.Width &&
        textAreas.Any(a => line.Height <= a.Height + 2 &&
                           line.X >= a.X - 2 && line.Y >= a.Y - 2 &&
                           line.X + line.Width <= a.X + a.Width + 2 && line.Y + line.Height <= a.Y + a.Height + 2);

    /// <summary>
    /// The caret and the focused text element of the app in the window a step frame shows (its top-left corner at
    /// <paramref name="frameX"/>, <paramref name="frameY"/> on screen), in frame pixels. The caret comes from the
    /// window thread's Win32 caret (GetGUIThreadInfo; Win32 edits, WPF and Qt text fields keep one, visible or not);
    /// the text element from UI Automation's focus (an Edit or Document of the app in that window). Either is null when
    /// there is none. Needs a desktop; never throws.
    /// </summary>
    internal static (Box? Caret, Box? TextFocus) Locate(Uia uia, IntPtr frameWindow, int frameX, int frameY)
    {
        Box? caret = null, focus = null;

        try
        {
            caret = Win32Caret(frameWindow, frameX, frameY);
        }
        catch (Exception ex) when (ex is ExternalException or EntryPointNotFoundException or DllNotFoundException)
        {
            //No caret recorded.
        }

        try
        {
            focus = FocusedText(uia, frameWindow, frameX, frameY);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ExternalException or ArgumentException)
        {
            //No focused text recorded.
        }

        return (caret, focus);
    }

    private static Box? Win32Caret(IntPtr frameWindow, int frameX, int frameY)
    {
        var thread = GetWindowThreadProcessId(frameWindow, out _);

        if (thread == 0)
            return null;

        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };

        if (!GetGUIThreadInfo(thread, ref info) || info.Caret == IntPtr.Zero)
            return null;

        //The caret must be in the window the frame shows (the window itself or one of its children).
        if (info.Caret != frameWindow && GetAncestor(info.Caret, GaRoot) != frameWindow)
            return null;

        var height = info.CaretRect.Bottom - info.CaretRect.Top;

        if (height <= 0)
            return null;

        //rcCaret is in the client coordinates of the caret's window.
        var corner = new Point32 { X = info.CaretRect.Left, Y = info.CaretRect.Top };

        if (!ClientToScreen(info.Caret, ref corner))
            return null;

        return new Box(corner.X - frameX, corner.Y - frameY, Math.Max(1, info.CaretRect.Right - info.CaretRect.Left), height);
    }

    private static Box? FocusedText(Uia uia, IntPtr frameWindow, int frameX, int frameY)
    {
        var focused = AutomationElement.FocusedElement;

        if (focused == null)
            return null;

        var current = focused.Current;

        if (!uia.Owns(current.ProcessId) || (current.ControlType != ControlType.Edit && current.ControlType != ControlType.Document))
            return null;

        //Only when it is in the window the frame shows: its top-level ancestor (a direct child of the desktop).
        var walker = TreeWalker.RawViewWalker;
        var root = AutomationElement.RootElement;
        var top = focused;

        for (var depth = 0; depth < 64; depth++)
        {
            var parent = walker.GetParent(top);

            if (parent == null || parent == root)
                break;

            top = parent;
        }

        if (top.Current.NativeWindowHandle != frameWindow.ToInt32())
            return null;

        var screen = current.BoundingRectangle;

        if (screen.IsEmpty || double.IsInfinity(screen.Width))
            return null;

        return new Box((int)Math.Round(screen.X) - frameX, (int)Math.Round(screen.Y) - frameY, (int)Math.Round(screen.Width), (int)Math.Round(screen.Height));
    }

    private const uint GaRoot = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public Rect32 CaretRect;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(IntPtr hwnd, ref Point32 point);
}
