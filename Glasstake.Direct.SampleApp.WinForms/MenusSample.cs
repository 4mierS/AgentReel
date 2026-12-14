using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Glasstake.Direct.SampleApp.WinForms;

/// <summary>
/// "--menus": a window with a native Win32 menu bar (an HMENU, not a WinForms MenuStrip) and a button that opens a
/// native popup menu (TrackPopupMenu, a top-level <c>#32768</c> window of its own). Tools > Benchmark starts this exe
/// again with "--benchmark", so the Benchmark dialog lives in a child process, as 7-Zip's does in 7zG.exe.
/// With "--v2" a File menu is added in front of Tools and an Export submenu above Recent: the Win32 menu proxy gives
/// submenu items their position as automation id, so "Item 1" means another item in v2.
/// </summary>
internal sealed partial class MenusForm : Form
{
    public const string Title = "Glasstake Sample – Menus (Win32)";

    private const int CmdOptions = 101;
    private const int CmdBenchmark = 102;
    private const int CmdFirstFile = 301;
    private const int CmdCsv = 302;
    private const int CmdQuit = 303;
    private const int CmdCut = 401;
    private const int CmdCopy = 402;
    private const int CmdPaste = 403;

    private const uint MfString = 0x0;
    private const uint MfPopup = 0x10;
    private const uint MfSeparator = 0x800;
    private const uint TpmLeftAlign = 0x0;
    private const uint TpmTopAlign = 0x0;
    private const int WmCommand = 0x0111;

    private readonly bool _v2;
    private readonly Label _status;
    private readonly Button _editMenu;
    private IntPtr _bar;
    private IntPtr _edit;

    public MenusForm(bool v2)
    {
        _v2 = v2;
        Text = Title + (v2 ? " (v2)" : "");
        ClientSize = new Size(520, 260);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 9f);

        _editMenu = new Button { Name = "EditMenuButton", Text = "Edit menu", AutoSize = true, Location = new Point(16, 24), Padding = new Padding(8, 2, 8, 2) };
        _editMenu.Click += (_, _) => ShowEditMenu();

        _status = new Label { Name = "StatusText", Text = "Ready", Dock = DockStyle.Bottom, Height = 28, Padding = new Padding(12, 0, 12, 6) };

        Controls.AddRange([_editMenu, _status]);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        _bar = CreateMenu();

        if (_v2)
        {
            var file = CreatePopupMenu();
            AppendMenu(file, MfString, CmdQuit, "&Quit");
            AppendMenu(_bar, MfPopup, file, "&File");
        }

        var tools = CreatePopupMenu();

        if (_v2)
        {
            var export = CreatePopupMenu();
            AppendMenu(export, MfString, CmdCsv, "As &CSV");
            AppendMenu(tools, MfPopup, export, "&Export");
        }

        var recent = CreatePopupMenu();
        AppendMenu(recent, MfString, CmdFirstFile, "first.txt");
        AppendMenu(tools, MfPopup, recent, "&Recent");
        AppendMenu(tools, MfString, CmdOptions, "&Options…");
        AppendMenu(tools, MfSeparator, 0, null);
        AppendMenu(tools, MfString, CmdBenchmark, "&Benchmark");
        AppendMenu(_bar, MfPopup, tools, "&Tools");

        SetMenu(Handle, _bar);

        _edit = CreatePopupMenu();
        AppendMenu(_edit, MfString, CmdCut, "Cu&t");
        AppendMenu(_edit, MfString, CmdCopy, "&Copy");
        AppendMenu(_edit, MfString, CmdPaste, "&Paste");
    }

    private void ShowEditMenu()
    {
        //As documented for TrackPopupMenu: the owner must be the foreground window, or the menu does not close
        //when the user clicks elsewhere. The command arrives as WM_COMMAND.
        SetForegroundWindow(Handle);
        var at = _editMenu.PointToScreen(new Point(0, _editMenu.Height));
        TrackPopupMenu(_edit, TpmLeftAlign | TpmTopAlign, at.X, at.Y, 0, Handle, IntPtr.Zero);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmCommand && ((long)m.WParam >> 16 & 0xFFFF) == 0)
        {
            switch ((int)((long)m.WParam & 0xFFFF))
            {
                case CmdOptions: _status.Text = "Picked: Options"; return;
                case CmdFirstFile: _status.Text = "Opened first.txt"; return;
                case CmdCsv: _status.Text = "Exported as CSV"; return;
                case CmdQuit: Close(); return;
                case CmdCut: _status.Text = "Picked: Cut"; return;
                case CmdCopy: _status.Text = "Picked: Copy"; return;
                case CmdPaste: _status.Text = "Picked: Paste"; return;
                case CmdBenchmark:
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--benchmark") { UseShellExecute = false });
                    _status.Text = "Benchmark started";
                    return;
            }
        }

        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_edit != IntPtr.Zero)
            DestroyMenu(_edit);

        base.OnFormClosed(e);
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr CreateMenu();

    [LibraryImport("user32.dll")]
    private static partial IntPtr CreatePopupMenu();

    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenu(IntPtr menu, uint flags, nint idOrSubmenu, string? text);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMenu(IntPtr hwnd, IntPtr menu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(IntPtr menu);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);
}

/// <summary>
/// "--benchmark": the dialog Tools > Benchmark opens in a second process. It stays open until closed, like 7-Zip's.
/// </summary>
internal sealed class BenchmarkForm : Form
{
    public BenchmarkForm()
    {
        Text = "Benchmark";
        ClientSize = new Size(320, 140);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        Font = new Font("Segoe UI", 9f);

        var result = new Label { Name = "ResultText", Text = "Not run", AutoSize = true, Location = new Point(16, 64) };
        var start = new Button { Name = "StartButton", Text = "Start", AutoSize = true, Location = new Point(16, 20) };
        start.Click += (_, _) => result.Text = "Done: 4242 MIPS";

        Controls.AddRange([start, result]);
    }

    /// <summary>
    /// "--with-helper": a window titled "Helper host" that starts the Benchmark dialog in a child process at once, so
    /// the process family can be tested without clicking through menus.
    /// </summary>
    public static Form WithHelper()
    {
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--benchmark") { UseShellExecute = false });
        return new Form { Text = "Helper host", ClientSize = new Size(240, 80), StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) };
    }
}
