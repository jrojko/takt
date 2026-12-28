using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TaktAutomation;

internal static class EditorWindow
{
    internal static (nint Window, uint Pid) Foreground()
    {
        nint window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out uint pid);
        return (window, pid);
    }

    internal static bool IsEditorWindow(nint window, uint pid)
    {
        if (window == 0 || pid == 0 || GetWindowThreadProcessId(window, out var owner) == 0 || owner != pid || !IsWindowVisible(window)) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName is "Code" or "Code - Insiders" or "VSCodium";
        }
        catch (ArgumentException) { return false; }
    }

    internal static bool ReturnToEditor(nint window, uint pid, int mosaicPid)
    {
        if (!IsEditorWindow(window, pid)) return false;
        var foreground = Foreground();
        bool canFocus = foreground.Window == window || foreground.Pid == mosaicPid;
        const uint reorder = 0x0213; // No owner reorder, activation, move or resize.
        const uint asyncPlacement = 0x4000;
        var above = MosaicAbove(window, mosaicPid);
        foreach (nint mosaic in above)
        {
            if ((GetWindowLong(mosaic, -20) & 0x8) != 0) SetWindowPos(mosaic, -2, 0, 0, 0, 0, reorder | asyncPlacement); // HWND_NOTOPMOST
            SetWindowPos(mosaic, window, 0, 0, 0, 0, reorder | asyncPlacement);
        }
        if (!canFocus) return true; // Keep the window the user switched to in front.
        if (above.Count != 0) SetWindowPos(window, 0, 0, 0, 0, 0, reorder); // HWND_TOP
        if (foreground.Window != window) SetForegroundWindow(window);
        var wait = Stopwatch.StartNew();
        do
        {
            if (Foreground().Window == window && MosaicAbove(window, mosaicPid).Count == 0) return true;
            Thread.Sleep(50);
        } while (wait.Elapsed < TimeSpan.FromMilliseconds(500));
        return false;
    }

    private static List<nint> MosaicAbove(nint window, int mosaicPid)
    {
        var above = new List<nint>();
        nint next = GetTopWindow(0);
        for (int i = 0; i < 512 && next != 0 && next != window; i++, next = GetWindow(next, 2)) // GW_HWNDNEXT
        {
            GetWindowThreadProcessId(next, out var owner);
            if (owner == mosaicPid && IsWindowVisible(next)) above.Add(next);
        }
        return above;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
