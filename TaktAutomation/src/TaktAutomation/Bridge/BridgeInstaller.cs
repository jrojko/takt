using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaktAutomation.Bridge;

/// <summary>
/// bridge install / uninstall / status. Copies TaktBridge.dll and writes TaktBridge.json into the
/// Mosaic application directory. Never writes to the registry.
/// </summary>
internal sealed class BridgeInstaller(Output output)
{
    public const string OwnProduct = "Takt Automation";
    public const string OwnInternalName = "TaktBridge";

    public sealed record DllInfo(bool Exists, bool Own, string? Version, string? Product, string? Comments);

    public static DllInfo InspectDll(string path)
    {
        if (!File.Exists(path)) return new(false, false, null, null, null);
        var vi = FileVersionInfo.GetVersionInfo(path);
        bool own = vi.ProductName == OwnProduct && vi.InternalName == OwnInternalName;
        return new(true, own, vi.FileVersion, vi.ProductName, vi.Comments);
    }

    public static string ResolveMosaicDir(string dir)
    {
        var d = Util.NormalizePath(dir);
        if (!File.Exists(Path.Combine(d, "Mosaic.exe"))) throw new UserException(Tr($"There is no Mosaic.exe in the directory {d}."));
        return d;
    }

    public static bool MosaicRunningFrom(string mosaicDir, out int pid)
    {
        foreach (var p in Native.MosaicProcesses())
        {
            if (p.Path is not null && Path.GetDirectoryName(p.Path)!.Equals(mosaicDir, StringComparison.OrdinalIgnoreCase)) { pid = p.Pid; return true; }
        }
        pid = 0;
        return false;
    }

    public int Install(string mosaicDirArg, bool acceptUnknown, string? dllArg)
    {
        var dir = ResolveMosaicDir(mosaicDirArg);
        var exe = Path.Combine(dir, "Mosaic.exe");
        var sha = Util.Sha256File(exe);
        bool known = Known.MosaicSha256.ContainsKey(sha);
        if (!known && !acceptUnknown)
            throw new UserException(Tr($"Mosaic.exe has an unknown SHA-256 {sha}. Installation refused (use --accept-unknown-mosaic if you accept this version)."));
        if (MosaicRunningFrom(dir, out var pid))
            throw new UserException(Tr($"Mosaic from {dir} is running (PID {pid}). Close it and repeat the installation."), 10);

        var src = dllArg is not null ? Path.GetFullPath(dllArg) : Path.Combine(AppContext.BaseDirectory, Known.BridgeDll);
        var srcInfo = InspectDll(src);
        if (!srcInfo.Exists) throw new UserException(Tr($"The source {Known.BridgeDll} was not found: {src}"), 1);
        if (!srcInfo.Own) throw new UserException(Tr($"{src} is not TaktBridge.dll of Takt Automation (version resource)."), 1);

        var target = Path.Combine(dir, Known.BridgeDll);
        var existing = InspectDll(target);
        if (existing.Exists && !existing.Own)
            throw new UserException(Tr($"{target} exists and does not belong to Takt Automation (ProductName '{existing.Product}'). Installation refused."), 11);

        var hostPath = Environment.ProcessPath ?? throw new UserException(Tr("The path to TaktAutomation.exe is not known."), 1);
        var json = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["hostPath"] = hostPath,
            ["acceptedMosaicSha256"] = known ? new JsonArray() : new JsonArray(sha),
            ["gateHardTimeoutMs"] = Known.DefaultGateHardTimeoutMs,
        };
        var jsonText = Util.ToJson(json, indented: true);

        // Stage the files, then copy. Only the copy step may need elevation (Program Files).
        var staging = Path.Combine(Path.GetTempPath(), "TaktAutomation", "install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            File.Copy(src, Path.Combine(staging, Known.BridgeDll));
            File.WriteAllText(Path.Combine(staging, Known.BridgeJson), jsonText, Util.Utf8NoBom);
            try
            {
                ApplyStaged(staging, dir);
            }
            catch (UnauthorizedAccessException) when (!Native.CurrentProcessElevated())
            {
                output.Info(Tr($"Writing to {dir} requires administrator rights, asking for elevation only for the copying…"));
                RunElevated(["bridge", "_apply", "--staging", staging, "--mosaic", dir]);
            }
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch (IOException) { }
        }

        output.Result["mosaicDir"] = dir;
        output.Result["mosaicSha256"] = sha;
        output.Result["mosaicKnown"] = known;
        output.Result["dll"] = target;
        output.Result["dllVersion"] = srcInfo.Version;
        output.Result["hostPath"] = hostPath;
        output.Result["backup"] = existing.Exists;
        output.Info(Tr($"Installed: {target} ({srcInfo.Version}{(srcInfo.Comments is { Length: > 0 } c ? ", " + c : "")})"));
        output.Info(Tr($"Configuration: {Path.Combine(dir, Known.BridgeJson)}, host {hostPath}"));
        if (!known) output.Info(Tr($"The unknown Mosaic hash {sha} was accepted into acceptedMosaicSha256."));
        return 0;
    }

    /// <summary>Copy step (also run elevated as "bridge _apply"): previous own DLL -> .bak, then DLL and JSON.</summary>
    public static void ApplyStaged(string staging, string dir)
    {
        var stDll = Path.Combine(staging, Known.BridgeDll);
        var stJson = Path.Combine(staging, Known.BridgeJson);
        if (!InspectDll(stDll).Own) throw new UserException(Tr("The staging directory does not contain TaktBridge.dll of Takt Automation."), 11);
        using (JsonDocument.Parse(File.ReadAllBytes(stJson))) { }
        if (Directory.EnumerateFileSystemEntries(staging).Count() != 2) throw new UserException(Tr("The staging directory contains unexpected files."), 11);

        var target = Path.Combine(dir, Known.BridgeDll);
        var existing = InspectDll(target);
        if (existing.Exists && !existing.Own) throw new UserException(Tr($"{target} does not belong to Takt Automation."), 11);
        if (existing.Exists)
        {
            var bak = target + ".bak";
            if (File.Exists(bak)) File.Delete(bak);
            File.Move(target, bak);
        }
        File.Copy(stDll, target, overwrite: false);
        File.Copy(stJson, Path.Combine(dir, Known.BridgeJson), overwrite: true);
    }

    public int Uninstall(string mosaicDirArg)
    {
        var dir = ResolveMosaicDir(mosaicDirArg);
        if (MosaicRunningFrom(dir, out var pid))
            throw new UserException(Tr($"Mosaic from {dir} is running (PID {pid}). Close it and repeat the uninstallation."), 10);
        var removed = new JsonArray();
        var target = Path.Combine(dir, Known.BridgeDll);
        var info = InspectDll(target);
        if (info.Exists && !info.Own)
            throw new UserException(Tr($"{target} does not belong to Takt Automation, nothing is removed."), 11);
        var files = new List<string>();
        if (info.Exists) files.Add(target);
        var bak = target + ".bak";
        if (File.Exists(bak) && InspectDll(bak).Own) files.Add(bak);
        var json = Path.Combine(dir, Known.BridgeJson);
        if (File.Exists(json)) files.Add(json);
        try
        {
            foreach (var f in files) { File.Delete(f); removed.Add(f); }
        }
        catch (UnauthorizedAccessException) when (!Native.CurrentProcessElevated())
        {
            output.Info(Tr("The removal requires administrator rights, asking for elevation…"));
            RunElevated(["bridge", "uninstall", "--mosaic", dir]);
            foreach (var f in files) if (!File.Exists(f)) removed.Add(f);
        }
        output.Result["mosaicDir"] = dir;
        output.Result["removed"] = removed;
        output.Info(removed.Count == 0 ? Tr("Nothing to remove.") : Tr($"Removed: {string.Join(", ", removed.Select(x => x!.GetValue<string>()))}"));
        return 0;
    }

    public int Status(string? mosaicDirArg)
    {
        var dirs = new List<string>();
        if (mosaicDirArg is not null) dirs.Add(ResolveMosaicDir(mosaicDirArg));
        else
        {
            foreach (var p in Native.MosaicProcesses())
                if (p.Path is not null && !dirs.Contains(Path.GetDirectoryName(p.Path)!, StringComparer.OrdinalIgnoreCase)) dirs.Add(Path.GetDirectoryName(p.Path)!);
            if (dirs.Count == 0) throw new UserException(Tr("Pass --mosaic <directory> (no Mosaic is running)."));
        }
        var arr = new JsonArray();
        bool allOk = true;
        foreach (var d in dirs)
        {
            var st = Inspect(d);
            arr.Add(st.Json);
            allOk &= st.Ok;
            foreach (var l in st.Lines) output.Info(l);
        }
        output.Result["installations"] = arr;
        return allOk ? 0 : 1;
    }

    public sealed record InstallState(bool Ok, JsonObject Json, List<string> Lines);

    public static InstallState Inspect(string dir)
    {
        var lines = new List<string> { $"Mosaic: {dir}" };
        var j = new JsonObject { ["mosaicDir"] = dir };
        bool ok = true;
        var exe = Path.Combine(dir, "Mosaic.exe");
        string? sha = File.Exists(exe) ? Util.Sha256File(exe) : null;
        j["mosaicSha256"] = sha;
        bool known = sha is not null && Known.MosaicSha256.ContainsKey(sha);
        j["mosaicKnown"] = known;
        lines.Add($"  Mosaic.exe SHA-256: {sha ?? Tr("missing")} ({(known ? Tr($"qualified version {Known.MosaicSha256[sha!]}") : Tr("unknown##f"))})");

        var dll = InspectDll(Path.Combine(dir, Known.BridgeDll));
        j["installed"] = dll.Exists && dll.Own;
        j["dllVersion"] = dll.Version;
        j["dllOwn"] = dll.Own;
        lines.Add(dll.Exists ? $"  {Known.BridgeDll}: {dll.Version} ({(dll.Own ? "Takt Automation" : Tr($"FOREIGN: {dll.Product}"))}{(dll.Comments is { Length: > 0 } c ? ", " + c : "")})"
                             : Tr($"  {Known.BridgeDll}: not installed"));
        if (dll.Exists && !dll.Own) ok = false;
        j["backup"] = File.Exists(Path.Combine(dir, Known.BridgeDll + ".bak"));

        var jsonPath = Path.Combine(dir, Known.BridgeJson);
        if (File.Exists(jsonPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
                var r = doc.RootElement;
                var host = r.TryGetProperty("hostPath", out var hp) ? hp.GetString() : null;
                var accepted = r.TryGetProperty("acceptedMosaicSha256", out var acc) && acc.ValueKind == JsonValueKind.Array
                    ? acc.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
                bool hostOk = host is not null && Path.IsPathFullyQualified(host) && File.Exists(host);
                bool accOk = known || (sha is not null && accepted.Contains(sha, StringComparer.OrdinalIgnoreCase));
                j["configValid"] = hostOk;
                j["hostPath"] = host;
                j["hostExists"] = hostOk;
                j["mosaicAccepted"] = accOk;
                j["gateHardTimeoutMs"] = r.TryGetProperty("gateHardTimeoutMs", out var g) && g.TryGetInt32(out var gi) ? gi : null;
                lines.Add($"  {Known.BridgeJson}: hostPath {host} ({(hostOk ? "existuje" : "NEEXISTUJE")}), gateHardTimeoutMs {j["gateHardTimeoutMs"]}");
                if (!accOk) lines.Add(Tr("  Mosaic.exe is neither qualified nor accepted: the Bridge will be inactive."));
                ok &= !dll.Exists || (hostOk && accOk);
            }
            catch (JsonException e)
            {
                j["configValid"] = false;
                lines.Add(Tr($"  {Known.BridgeJson}: invalid JSON ({e.Message})"));
                ok = false;
            }
        }
        else
        {
            j["configValid"] = false;
            lines.Add(Tr($"  {Known.BridgeJson}: missing"));
            if (dll.Exists) ok = false;
        }
        j["ok"] = ok;
        return new(ok, j, lines);
    }

    private static void RunElevated(string[] args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            if (p.ExitCode != 0) throw new UserException(Tr($"The elevated step failed (exit {p.ExitCode})."), 1);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new UserException(Tr("The elevation was refused."), 11);
        }
    }
}
