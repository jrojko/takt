using System.Diagnostics;
using System.Text;

namespace TaktAutomation.Hooks;

/// <summary>A hook with all string fields expanded and paths resolved.</summary>
internal sealed class ResolvedHook
{
    public required string Id { get; init; }
    public required string FieldPath { get; init; }
    public required string Run { get; init; }          // absolute path
    public required IReadOnlyList<string> Args { get; init; }
    public required string Cwd { get; init; }          // absolute path
    public required IReadOnlyList<KeyValuePair<string, string>> Env { get; init; }
    public required int TimeoutMs { get; init; }
    public required Config.OnFailure OnFailure { get; init; }
    public required Config.HookProtocol Protocol { get; init; }
    public required IReadOnlyList<string> Reload { get; init; }  // globs relative to BaseDir
    /// <summary>Folder of the configuration: the group directory, or the project folder.</summary>
    public required string BaseDir { get; init; }
    /// <summary>Name in request, result and log files; hooks of both configurations may share an id.</summary>
    public required string FileId { get; init; }
}

internal sealed class RunResult
{
    public int? ExitCode { get; set; }
    public bool TimedOut { get; set; }
    public string? StartError { get; set; }
    public string Stdout { get; set; } = "";
    public string Stderr { get; set; } = "";
    public bool StdoutTruncated { get; set; }
    public bool StderrTruncated { get; set; }
    public long DurationMs { get; set; }
}

/// <summary>Starts one hook process: no shell, no PATH search, arguments passed unchanged,
/// stdout/stderr read asynchronously with a 1 MiB cap each, process tree killed on timeout.</summary>
internal static class HookRunner
{
    public const int OutputCap = 1024 * 1024;

    public static RunResult Run(ResolvedHook hook, IReadOnlyDictionary<string, string> extraEnv, int timeoutMs, int codePage)
    {
        var r = new RunResult();
        var psi = new ProcessStartInfo(hook.Run)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = hook.Cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in hook.Args) psi.ArgumentList.Add(a);
        foreach (var kv in hook.Env) psi.Environment[kv.Key] = kv.Value;
        foreach (var kv in extraEnv) psi.Environment[kv.Key] = kv.Value;

        var sw = Stopwatch.StartNew();
        Process p;
        try
        {
            p = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null");
        }
        catch (Exception e)
        {
            r.StartError = e.Message;
            r.DurationMs = sw.ElapsedMilliseconds;
            return r;
        }
        using (p)
        {
            try { p.StandardInput.Close(); } catch (IOException) { }
            var outBuf = new CappedBuffer(OutputCap);
            var errBuf = new CappedBuffer(OutputCap);
            var tOut = outBuf.PumpAsync(p.StandardOutput.BaseStream);
            var tErr = errBuf.PumpAsync(p.StandardError.BaseStream);
            bool exited = p.WaitForExit(timeoutMs);
            if (!exited)
            {
                r.TimedOut = true;
                try { p.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
                p.WaitForExit(2000);
            }
            // Readers end when every writer of the pipes is gone; a process that escaped the tree kill keeps the
            // pipe open, so wait only briefly (the Bridge kills the whole job at the end of the phase).
            Task.WaitAll([tOut, tErr], exited ? 5000 : 1000);
            if (p.HasExited) r.ExitCode = p.ExitCode;
            r.DurationMs = sw.ElapsedMilliseconds;
            (r.Stdout, r.StdoutTruncated) = outBuf.Snapshot(codePage);
            (r.Stderr, r.StderrTruncated) = errBuf.Snapshot(codePage);
        }
        return r;
    }

    private sealed class CappedBuffer(int cap)
    {
        private readonly MemoryStream ms = new();
        private bool truncated;
        private readonly Lock gate = new();

        public async Task PumpAsync(Stream s)
        {
            var buf = new byte[16384];
            try
            {
                int n;
                while ((n = await s.ReadAsync(buf).ConfigureAwait(false)) > 0)
                {
                    lock (gate)
                    {
                        int take = (int)Math.Min(n, cap - ms.Length);
                        if (take > 0) ms.Write(buf, 0, take);
                        if (take < n) truncated = true;
                    }
                }
            }
            catch (Exception) { /* pipe broken */ }
        }

        public (string, bool) Snapshot(int codePage)
        {
            lock (gate) return (Decode(ms.ToArray(), codePage), truncated);
        }
    }

    /// <summary>UTF-8 when the bytes are valid UTF-8, otherwise the ANSI code page of Mosaic.</summary>
    public static string Decode(byte[] bytes, int codePage)
    {
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            try { return Encoding.GetEncoding(codePage).GetString(bytes); }
            catch (Exception) { return Encoding.Latin1.GetString(bytes); }
        }
    }
}
