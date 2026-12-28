using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Mosaic.Client;

/// <summary>Named pipe helpers.</summary>
public static partial class PipeNative
{
    public const string Prefix = "TaktAutomation.v1.";

    private const uint FILE_READ_DATA = 0x0001, FILE_WRITE_DATA = 0x0002, FILE_READ_ATTRIBUTES = 0x0080, FILE_WRITE_ATTRIBUTES = 0x0100,
        SYNCHRONIZE = 0x00100000, READ_CONTROL = 0x00020000;
    private const uint OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000, SECURITY_SQOS_PRESENT = 0x00100000, SECURITY_IDENTIFICATION = 0x00010000;
    private const int ERROR_PIPE_BUSY = 231, ERROR_FILE_NOT_FOUND = 2, ERROR_SEM_TIMEOUT = 121;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafePipeHandle CreateFile(string name, uint access, uint share, nint sa, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WaitNamedPipe(string name, uint timeoutMs);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    /// <summary>Names (without \\.\pipe\) of all pipes with the protocol prefix.</summary>
    public static List<string> EnumerateBridgePipes()
    {
        var list = new List<string>();
        try
        {
            foreach (var p in Directory.GetFiles(@"\\.\pipe\"))
            {
                var name = p.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase) ? p[9..] : Path.GetFileName(p);
                if (name.StartsWith(Prefix, StringComparison.Ordinal)) list.Add(name);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>
    /// Opens a client end with exactly read/write data access. GENERIC_WRITE would also request FILE_APPEND_DATA, which for a
    /// pipe is FILE_CREATE_PIPE_INSTANCE and is intentionally not granted by the Bridge DACL (4.1).
    /// </summary>
    public static NamedPipeClientStream Connect(string pipeName, int timeoutMs)
    {
        var full = @"\\.\pipe\" + pipeName;
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var h = CreateFile(full, FILE_READ_DATA | FILE_WRITE_DATA | FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | SYNCHRONIZE | READ_CONTROL,
                0, 0, OPEN_EXISTING, FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, 0);
            if (!h.IsInvalid)
                return new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, h);
            int err = Marshal.GetLastPInvokeError();
            h.Dispose();
            int left = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (err == ERROR_PIPE_BUSY && left > 0)
            {
                if (!WaitNamedPipe(full, (uint)Math.Min(left, 1000)))
                {
                    int e2 = Marshal.GetLastPInvokeError();
                    if (e2 != ERROR_SEM_TIMEOUT && e2 != ERROR_PIPE_BUSY) throw new IOException($"pipe {pipeName}: {new Win32Exception(e2).Message}");
                }
                continue;
            }
            if (err == ERROR_FILE_NOT_FOUND) throw new FileNotFoundException(Tr($"the pipe {pipeName} does not exist"));
            throw new IOException($"pipe {pipeName}: {new Win32Exception(err).Message} ({err})");
        }
    }

    public static int? ServerProcessId(NamedPipeClientStream stream) =>
        GetNamedPipeServerProcessId(stream.SafePipeHandle, out var pid) ? (int)pid : null;
}
