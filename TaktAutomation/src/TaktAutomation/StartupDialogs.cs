using System.Runtime.InteropServices;
using System.Text;

namespace TaktAutomation;

/// <summary>
/// Handles the startup dialogs of a newly launched, qualified Mosaic: closes the known ones (with dismiss) and, with a
/// <see cref="PickerTarget"/>, opens that project in "Otevřít - Projekt/Skupinu projektů" (row of "Předchozí projekty"
/// checked, "Nepřipojovat PLC" checked, OK). When the dialog does not show the target, it is cancelled with dismiss and
/// <see cref="PickFailure"/> says why (the caller then opens the project over COM).
/// </summary>
internal sealed class StartupDialogs(int pid, bool dismiss = true, PickerTarget? pick = null)
{
    private readonly HashSet<nint> clicked = [];
    internal bool ProjectPickerDismissed { get; private set; }
    /// <summary>OK was clicked in the startup dialog for the target project.</summary>
    internal bool ProjectPicked { get; private set; }
    /// <summary>The last closed dialog opened the target project.</summary>
    internal bool LastWasPick { get; private set; }
    internal string? PickFailure { get; private set; }
    /// <summary>A project is to be picked and the startup dialog has not been handled yet.</summary>
    internal bool AwaitsPicker => pick is not null && !ProjectPicked && !ProjectPickerDismissed && PickFailure is null;

    internal static string[] ButtonsFor(string windowClass, string caption) => (windowClass, caption) switch
    {
        ("TAboutBox", "O programu Mosaic" or "About Mosaic") => ["OK"],
        ("TSelectProjectDlg", "Otevřít - Projekt/Skupinu projektů") => ["Storno"],
        ("TSelectProjectDlg", "Open - Project/Project group") => ["Storno", "Cancel"],
        _ => [],
    };

    public string? CloseKnownDialog()
    {
        LastWasPick = false;
        var windows = new List<nint>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner == pid && IsWindowVisible(window)) windows.Add(window);
            return true;
        }, 0);
        var main = windows.Find(window => WindowText(window, GetClassName) == "TMainForm");
        if (main == 0 || IsWindowEnabled(main)) return null;
        var uiThread = GetWindowThreadProcessId(main, out _);
        foreach (var dialog in windows)
        {
            if (clicked.Contains(dialog) || !IsWindowEnabled(dialog) || GetWindowThreadProcessId(dialog, out _) != uiThread) continue;
            var kind = WindowText(dialog, GetClassName);
            var caption = WindowText(dialog, InternalGetWindowText);
            var accepted = ButtonsFor(kind, caption);
            if (accepted.Length == 0) continue;
            if (kind == "TSelectProjectDlg" && pick is not null && !ProjectPicked && PickFailure is null)
            {
                if (TryPick(dialog, main, uiThread, out var why))
                {
                    clicked.Add(dialog);
                    ProjectPicked = LastWasPick = true;
                    return Tr($"{caption}: opening {pick.GroupName} : {pick.Project}");
                }
                PickFailure = why;
            }
            if (!dismiss) continue;
            var buttons = Children(dialog, uiThread, "TButton").Where(b => IsWindowEnabled(b) &&
                accepted.Contains(WindowText(b, InternalGetWindowText).Replace("&", ""))).ToList();
            if (buttons.Count != 1 || !IsWindowVisible(dialog) || !IsWindowEnabled(dialog) || IsWindowEnabled(main) ||
                GetWindowThreadProcessId(buttons[0], out uint buttonOwner) != uiThread || buttonOwner != pid ||
                WindowText(dialog, GetClassName) != kind || WindowText(dialog, InternalGetWindowText) != caption ||
                !accepted.Contains(WindowText(buttons[0], InternalGetWindowText).Replace("&", ""))) continue;
            if (!PostMessage(buttons[0], BM_CLICK, 0, 0)) return null;
            clicked.Add(dialog);
            if (kind == "TSelectProjectDlg") ProjectPickerDismissed = true;
            return caption;
        }
        return null;
    }

    /// <summary>Clicks OK when the selected row of the visible project list is the target. Nothing is clicked otherwise.</summary>
    private bool TryPick(nint dialog, nint main, uint uiThread, out string why)
    {
        var lists = RecentList(dialog, uiThread);
        if (lists.Count == 0 && Children(dialog, uiThread, "TPageControl") is [var pages])
        {
            // the dialog may open on "Skupiny projektů": select the first tab ("Předchozí projekty"); TCM_SETCURFOCUS notifies VCL
            Send(pages, TCM_SETCURFOCUS, 0, 0);
            for (int i = 0; i < 15 && lists.Count == 0; i++)   // the tab sheet becomes visible a moment later
            {
                Thread.Sleep(100);
                lists = RecentList(dialog, uiThread);
            }
        }
        if (lists.Count != 1) { why = Tr($"the list of recent projects was not found ({lists.Count})"); return false; }
        var list = lists[0];
        long selected = Send(list, LVM_GETNEXTITEM, -1, LVNI_SELECTED);
        if (selected < 0) { why = Tr("no row is selected in the list of recent projects"); return false; }
        if (!TryReadRow(list, (int)selected, out var group, out var project, out var location, out why)) return false;
        if (!pick!.Matches(group, project, location))
        {
            why = Tr($"the selected row is {group} : {project} ({location}), not {pick.GroupName} : {pick.Project} ({pick.Location})");
            return false;
        }
        var checks = Children(dialog, uiThread, "TCheckBox");
        if (checks.Count != 1) { why = Tr($"the check box \"Do not connect PLC\" was not found ({checks.Count})"); return false; }
        if (Send(checks[0], BM_GETCHECK, 0, 0) != 1) Send(checks[0], BM_CLICK, 0, 0);
        if (Send(checks[0], BM_GETCHECK, 0, 0) != 1) { why = Tr("the check box \"Do not connect PLC\" cannot be checked"); return false; }
        var ok = Children(dialog, uiThread, "TButton").Where(b => IsWindowEnabled(b) && WindowText(b, InternalGetWindowText).Replace("&", "") == "OK").ToList();
        if (ok.Count != 1) { why = Tr($"the OK button was not found ({ok.Count})"); return false; }
        if (!IsWindowVisible(dialog) || !IsWindowEnabled(dialog) || IsWindowEnabled(main) ||
            Send(list, LVM_GETNEXTITEM, -1, LVNI_SELECTED) != selected) { why = Tr("the startup window changed in the meantime"); return false; }
        if (!PostMessage(ok[0], BM_CLICK, 0, 0)) { why = Tr("the click on OK could not be sent"); return false; }
        why = "";
        return true;
    }

    /// <summary>Visible list view directly on a tab sheet: "Předchozí projekty" (the groups list sits on a panel).</summary>
    private List<nint> RecentList(nint dialog, uint uiThread) =>
        Children(dialog, uiThread, "TListView").Where(l => WindowText(GetParent(l), GetClassName) == "TTabSheet").ToList();

    /// <summary>Columns 1–3 (Skupina, Projekt, Umístění; column 0 is the narrow sort column) of a list view row in the
    /// 32-bit Mosaic (LVITEMW of a WOW64 process, 60 bytes).</summary>
    private bool TryReadRow(nint list, int row, out string group, out string project, out string location, out string why)
    {
        group = project = location = "";
        var process = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_INFORMATION, false, (uint)pid);
        if (process == 0) { why = Tr("the Mosaic process cannot be opened to read the list"); return false; }
        try
        {
            if (!IsWow64Process(process, out bool wow) || !wow) { why = Tr("Mosaic is not a 32-bit process"); return false; }
            var remote = VirtualAllocEx(process, 0, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remote == 0 || (ulong)remote > uint.MaxValue) { why = Tr("the memory to read the list cannot be allocated"); return false; }
            try
            {
                var texts = new string[4];
                for (int column = 1; column < 4; column++)
                {
                    var item = new byte[60];
                    BitConverter.GetBytes(LVIF_TEXT).CopyTo(item, 0);
                    BitConverter.GetBytes(row).CopyTo(item, 4);
                    BitConverter.GetBytes(column).CopyTo(item, 8);
                    BitConverter.GetBytes((uint)remote + 256).CopyTo(item, 20);
                    BitConverter.GetBytes(512).CopyTo(item, 24);
                    if (!WriteProcessMemory(process, remote, item, item.Length, out _)) { why = Tr("the list cannot be read (write)"); return false; }
                    long length = Send(list, LVM_GETITEMTEXTW, row, remote);
                    if (length < 0 || length > 511) { why = Tr("the list cannot be read (length)"); return false; }
                    var buffer = new byte[length * 2];
                    if (length > 0 && !ReadProcessMemory(process, remote + 256, buffer, buffer.Length, out _)) { why = Tr("the list cannot be read (read)"); return false; }
                    texts[column] = Encoding.Unicode.GetString(buffer);
                }
                (group, project, location) = (texts[1], texts[2], texts[3]);
                why = "";
                return true;
            }
            finally { VirtualFreeEx(process, remote, 0, MEM_RELEASE); }
        }
        finally { CloseHandle(process); }
    }

    private List<nint> Children(nint dialog, uint uiThread, string windowClass)
    {
        var found = new List<nint>();
        EnumChildWindows(dialog, (child, _) =>
        {
            if (GetWindowThreadProcessId(child, out uint owner) == uiThread && owner == pid && IsWindowVisible(child) &&
                WindowText(child, GetClassName) == windowClass) found.Add(child);
            return true;
        }, 0);
        return found;
    }

    /// <summary>SendMessage with a 2 s limit: a hung Mosaic must not hang the CLI. -1 on timeout.</summary>
    private static long Send(nint window, uint message, nint wParam, nint lParam) =>
        SendMessageTimeout(window, message, wParam, lParam, SMTO_ABORTIFHUNG, 2000, out var result) == 0 ? -1 : (long)(int)result;

    private const uint BM_CLICK = 0x00F5, BM_GETCHECK = 0x00F0, LVM_GETNEXTITEM = 0x100C, LVM_GETITEMTEXTW = 0x1073, TCM_SETCURFOCUS = 0x1330;
    private const int LVNI_SELECTED = 2, LVIF_TEXT = 1;
    private const uint SMTO_ABORTIFHUNG = 2, MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 4;
    private const uint PROCESS_VM_OPERATION = 0x8, PROCESS_VM_READ = 0x10, PROCESS_VM_WRITE = 0x20, PROCESS_QUERY_INFORMATION = 0x400;

    private delegate bool EnumWindow(nint window, nint parameter);
    private delegate int ReadText(nint window, StringBuilder buffer, int length);

    private static string WindowText(nint window, ReadText read)
    {
        var buffer = new StringBuilder(512);
        return read(window, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, EnumWindow callback, nint parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder buffer, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int InternalGetWindowText(nint window, StringBuilder buffer, int length);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern bool IsWow64Process(nint process, out bool wow64);
    [DllImport("kernel32.dll")] private static extern nint VirtualAllocEx(nint process, nint address, nint size, uint type, uint protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(nint process, nint address, nint size, uint type);
    [DllImport("kernel32.dll")] private static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint written);
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);
}
