using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace TaktAutomation;

internal static class MosaicStartupPlacement
{
    internal static bool TryPlace(int pid, string monitor, out string reason)
    {
        reason = Tr("the monitor is not connected");
        // Use one coordinate space even when the monitors have different scaling.
        nint previousDpi = SetThreadDpiAwarenessContext(-4); // Per-monitor v2
        try
        {
            var displays = new List<Display>();
            EnumDisplayMonitors(0, 0, (candidate, _, _, _) =>
            {
                var info = NewMonitorInfo();
                if (GetMonitorInfo(candidate, ref info))
                    displays.Add(new Display(candidate, info.Device, (info.Flags & 1) != 0, info.Bounds, info.Work));
                return true;
            }, 0);
            var targetInfo = SelectDisplay(monitor, displays);
            nint target = targetInfo.Handle;
            if (target == 0) return false;

            reason = Tr("the main window of Mosaic is not available");
            nint main = 0;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out uint owner);
                if (owner != pid || !IsWindowVisible(window)) return true;
                var cls = new StringBuilder(32);
                if (GetClassName(window, cls, cls.Capacity) == 0 || cls.ToString() != "TMainForm") return true;
                main = window;
                return false;
            }, 0);
            if (main == 0) return false;
            nint source = MonitorFromWindow(main, 2); // MONITOR_DEFAULTTONEAREST
            if (source == target) return true;

            reason = Tr("Windows did not confirm the position of the window");
            var sourceInfo = NewMonitorInfo();
            var placement = new Placement { Size = Marshal.SizeOf<Placement>() };
            if (!GetMonitorInfo(source, ref sourceInfo) || !GetWindowPlacement(main, ref placement)) return false;

            // WINDOWPLACEMENT uses workspace coordinates. Move the normal window in screen
            // coordinates before maximizing again so Windows uses the target monitor's work area.
            var screenRect = placement.Normal.Offset(sourceInfo.Work.Left - sourceInfo.Bounds.Left, sourceInfo.Work.Top - sourceInfo.Bounds.Top);
            screenRect = MoveBetweenWorkAreas(screenRect, sourceInfo.Work, targetInfo.Work);
            var original = placement;
            bool maximized = IsZoomed(main);
            bool minimized = IsIconic(main);
            if (minimized)
            {
                placement.Normal = screenRect.Offset(targetInfo.Bounds.Left - targetInfo.Work.Left, targetInfo.Bounds.Top - targetInfo.Work.Top);
                placement.Flags |= 4; // WPF_ASYNCWINDOWPLACEMENT
                return SetWindowPlacement(main, ref placement) && WaitFor(() => MonitorFromWindow(main, 2) == target);
            }
            if (maximized)
            {
                placement.Show = 4; // SW_SHOWNOACTIVATE, normal size
                placement.Flags = 4;
                if (!SetWindowPlacement(main, ref placement)) return false;
            }
            const uint positionOnly = 0x4015; // Async, no resize, no z-order change, no activation.
            bool moved = (!maximized || WaitFor(() => !IsZoomed(main))) &&
                         SetWindowPos(main, 0, screenRect.Left, screenRect.Top, 0, 0, positionOnly) &&
                         WaitFor(() => MonitorFromWindow(main, 2) == target);
            if (moved && (!maximized || (ShowWindowAsync(main, 3) && WaitFor(() => IsZoomed(main) && MonitorFromWindow(main, 2) == target))))
                return true;
            original.Flags |= 4;
            SetWindowPlacement(main, ref original);
            return false;
        }
        finally { if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi); }
    }

    internal static bool Matches(string requested, string device, bool primary) =>
        requested.Equals("primary", StringComparison.OrdinalIgnoreCase) ? primary :
        requested.Equals(device, StringComparison.OrdinalIgnoreCase) ||
        (device.StartsWith(@"\\.\", StringComparison.Ordinal) && requested.Equals(device[4..], StringComparison.OrdinalIgnoreCase));

    internal static Display SelectDisplay(string requested, IReadOnlyList<Display> displays)
    {
        if (requested.Equals("secondary", StringComparison.OrdinalIgnoreCase)) requested = "2";
        if (!int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out int ordinal))
            return displays.FirstOrDefault(display => Matches(requested, display.Device, display.Primary));
        if (ordinal < 1 || ordinal > displays.Count) return default;
        return displays.OrderByDescending(display => display.Primary)
            .ThenBy(display => display.Bounds.Left).ThenBy(display => display.Bounds.Top)
            .ThenBy(display => display.Device, StringComparer.OrdinalIgnoreCase).ElementAt(ordinal - 1);
    }

    internal readonly record struct Display(nint Handle, string Device, bool Primary, Rect Bounds, Rect Work);

    internal static Rect MoveBetweenWorkAreas(Rect window, Rect source, Rect target)
    {
        int x = Math.Clamp(target.Left + window.Left - source.Left, target.Left, Math.Max(target.Left, target.Right - (window.Right - window.Left)));
        int y = Math.Clamp(target.Top + window.Top - source.Top, target.Top, Math.Max(target.Top, target.Bottom - (window.Bottom - window.Top)));
        return window.Offset(x - window.Left, y - window.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal Rect Offset(int x, int y) => new(Left + x, Top + y, Right + x, Bottom + y);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        internal int Size, Flags, Show;
        internal Point Minimum, Maximum;
        internal Rect Normal;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Rect Bounds, Work;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device;
    }

    private static MonitorInfo NewMonitorInfo() => new() { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
    private static bool WaitFor(Func<bool> condition) => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(3));
    private delegate bool MonitorCallback(nint monitor, nint dc, nint bounds, nint data);
    private delegate bool WindowCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int show);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint window, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint window, ref Placement placement);
}
