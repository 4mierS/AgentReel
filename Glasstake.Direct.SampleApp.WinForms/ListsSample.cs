using System.Runtime.InteropServices;

namespace Glasstake.Direct.SampleApp.WinForms;

/// <summary>
/// "--lists": a preferences window like Notepad++'s (docs/dogfood.md F45). On the left a native Win32 list box (class
/// <c>LISTBOX</c>, made with CreateWindowEx, not a WinForms ListBox) with the pages General, Dark Mode and Editing; on the
/// right the page, switched only when the list sends <c>LBN_SELCHANGE</c> to its owner, as Win32 dialogs do. UI
/// Automation's Select on a list item does not send that notification, a user's click does.
/// Below it a WinForms ListBox ("ColorList") whose SelectedIndexChanged writes the picked color into the status line.
/// </summary>
internal sealed partial class ListsForm : Form
{
    public const string Title = "Glasstake Sample – Preferences (Win32 list)";

    private static readonly string[] Pages = ["General", "Dark Mode", "Editing"];

    private const int ListId = 1001;
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsBorder = 0x00800000;
    private const int WsVScroll = 0x00200000;
    private const int WsTabStop = 0x00010000;
    private const int LbsNotify = 0x0001;
    private const int LbAddString = 0x0180;
    private const int LbSetCurSel = 0x0186;
    private const int LbGetCurSel = 0x0188;
    private const int LbnSelChange = 1;
    private const int WmCommand = 0x0111;
    private const int WmSetFont = 0x0030;

    private readonly Panel[] _pages;
    private readonly Label _status;
    private IntPtr _list;

    public ListsForm()
    {
        Text = Title;
        ClientSize = new Size(560, 340);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 9f);

        _pages =
        [
            Page("GeneralPage", new CheckBox { Name = "StatusBarCheck", Text = "Show status bar", AutoSize = true, Checked = true }),
            Page("DarkModePage", new RadioButton { Name = "DarkModeRadio", Text = "Dark mode", AutoSize = true }, new RadioButton { Name = "LightModeRadio", Text = "Light mode", AutoSize = true, Checked = true }),
            Page("EditingPage", new CheckBox { Name = "LineNumbersCheck", Text = "Show line numbers", AutoSize = true })
        ];

        var colors = new ListBox { Name = "ColorList", Location = new Point(16, 160), Size = new Size(150, 80), IntegralHeight = false };
        colors.Items.AddRange(new object[] { "Blue", "Green", "Orange" });

        _status = new Label { Name = "StatusText", Text = "Page: General", Dock = DockStyle.Bottom, Height = 28, Padding = new Padding(12, 0, 12, 6) };
        colors.SelectedIndexChanged += (_, _) => _status.Text = "Color: " + colors.SelectedItem;

        Controls.AddRange(_pages);
        Controls.Add(colors);
        Controls.Add(_status);
        ShowPage(0);
    }

    private static Panel Page(string name, params Control[] controls)
    {
        var page = new Panel { Name = name, Location = new Point(190, 16), Size = new Size(340, 220), Visible = false };
        var top = 8;

        foreach (var control in controls)
        {
            control.Location = new Point(8, top);
            top += 32;
        }

        page.Controls.AddRange(controls);
        return page;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        //The list's owner is the form, so LBN_SELCHANGE arrives here as WM_COMMAND.
        _list = CreateWindowEx(0, "LISTBOX", null, WsChild | WsVisible | WsBorder | WsVScroll | WsTabStop | LbsNotify,
            LogicalToDeviceUnits(16), LogicalToDeviceUnits(16), LogicalToDeviceUnits(150), LogicalToDeviceUnits(120), Handle, ListId, IntPtr.Zero, IntPtr.Zero);

        SendMessage(_list, WmSetFont, Font.ToHfont(), 1);

        foreach (var page in Pages)
            SendMessage(_list, LbAddString, IntPtr.Zero, page);

        SendMessage(_list, LbSetCurSel, 0, 0);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmCommand && ((long)m.WParam & 0xFFFF) == ListId && ((long)m.WParam >> 16 & 0xFFFF) == LbnSelChange)
        {
            var index = (int)SendMessage(_list, LbGetCurSel, 0, 0);

            if (index >= 0 && index < Pages.Length)
                ShowPage(index);

            return;
        }

        base.WndProc(ref m);
    }

    private void ShowPage(int index)
    {
        for (var i = 0; i < _pages.Length; i++)
            _pages[i].Visible = i == index;

        _status.Text = "Page: " + Pages[index];
    }

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial IntPtr CreateWindowEx(int exStyle, string className, string? title, int style, int x, int y, int width, int height, IntPtr parent, nint menu, IntPtr instance, IntPtr param);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial IntPtr SendMessage(IntPtr hwnd, int message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, string lParam);
}
