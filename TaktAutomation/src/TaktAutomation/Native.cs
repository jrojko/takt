using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace TaktAutomation;

internal static partial class Native
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenElevation = 20;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint h, uint flags, [Out] char[] buffer, ref uint size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int cls, out int info, int len, out int retLen);

    public sealed record MosaicProcess(int Pid, string? Path, bool? Elevated, DateTime? StartTime);

    /// <summary>Running Mosaic.exe processes of this session with their image path and elevation (null = unknown).</summary>
    public static List<MosaicProcess> MosaicProcesses()
    {
        var list = new List<MosaicProcess>();
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("Mosaic"))
        {
            using (p)
            {
                try { if (p.SessionId != session) continue; } catch (Exception) { continue; }
                DateTime? start = null;
                try { start = p.StartTime; } catch (Exception) { }
                list.Add(new MosaicProcess(p.Id, ImagePath(p.Id), IsElevated(p.Id), start));
            }
        }
        return list;
    }

    public static string? ImagePath(int pid)
    {
        nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return null;
        try
        {
            var buf = new char[32768];
            uint size = (uint)buf.Length;
            return QueryFullProcessImageName(h, 0, buf, ref size) ? new string(buf, 0, (int)size) : null;
        }
        finally { CloseHandle(h); }
    }

    public static bool? IsElevated(int pid)
    {
        nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return null;
        try
        {
            if (!OpenProcessToken(h, TOKEN_QUERY, out var tok)) return null;
            try { return GetTokenInformation(tok, TokenElevation, out int e, 4, out _) ? e != 0 : null; }
            finally { CloseHandle(tok); }
        }
        finally { CloseHandle(h); }
    }

    public static bool CurrentProcessElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
