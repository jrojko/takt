namespace Mosaic.Client;

/// <summary>A verified Bridge instance found by discovery.</summary>
public sealed record DiscoveredInstance(string PipeName, InstanceInfo Info, InstanceStatus? Status);

/// <summary>Instance selector: --instance, --group, (extension) --pid, otherwise the only instance.</summary>
public sealed record InstanceSelector(string? InstanceId = null, string? GroupPath = null, int? Pid = null)
{
    public bool IsEmpty => InstanceId is null && GroupPath is null && Pid is null;
}

public static class InstanceDiscovery
{
    /// <summary>Canonical comparison key of a group path: full path, invariant upper case.</summary>
    public static string GroupKey(string groupPath)
    {
        var full = Path.GetFullPath(groupPath);
        return full.TrimEnd('\\', '/').ToUpperInvariant();
    }

    /// <summary>Candidate pipes of discovery. Only the test assembly replaces it (deliberately no setting or variable), so that
    /// tests cannot reach a real Mosaic.</summary>
    internal static Func<List<string>> PipeSource = PipeNative.EnumerateBridgePipes;

    /// <summary>Enumerates \\.\pipe\TaktAutomation.v1.*, connects (1 s), calls hello and instance.status and verifies the server.</summary>
    public static async Task<List<DiscoveredInstance>> DiscoverAsync(string clientName, string clientVersion, Action<string>? log = null,
                                                                    CancellationToken ct = default)
    {
        var tasks = PipeSource().Select(async pipe =>
        {
            try
            {
                await using var c = await MosaicConnection.OpenAsync(pipe, clientName, clientVersion, 1000, true, ct).ConfigureAwait(false);
                InstanceStatus? st = null;
                try { st = await c.StatusAsync(ct).ConfigureAwait(false); } catch (MosaicException) { }
                return new DiscoveredInstance(pipe, c.Instance!, st);
            }
            catch (MosaicException e)
            {
                log?.Invoke(Tr($"instance {pipe} skipped: {e.Message}"));
                return null;
            }
        });
        var all = await Task.WhenAll(tasks).ConfigureAwait(false);
        return all.Where(x => x is not null).Select(x => x!).OrderBy(x => x.Info.Pid).ToList();
    }

    /// <summary>Applies the selection rules. Throws InstanceNotFound / InstanceAmbiguous.</summary>
    public static DiscoveredInstance Select(IReadOnlyList<DiscoveredInstance> found, InstanceSelector sel)
    {
        IEnumerable<DiscoveredInstance> c = found;
        string what = "";
        if (sel.InstanceId is not null) { c = c.Where(i => string.Equals(i.Info.InstanceId, sel.InstanceId, StringComparison.OrdinalIgnoreCase)); what += $" instance {sel.InstanceId}"; }
        if (sel.Pid is not null) { c = c.Where(i => i.Info.Pid == sel.Pid); what += $" PID {sel.Pid}"; }
        if (sel.GroupPath is not null)
        {
            var key = GroupKey(sel.GroupPath);
            c = c.Where(i => i.Status?.Project is { } p && GroupKey(p.GroupPath) == key);
            what += Tr($" group {sel.GroupPath}");
        }
        var list = c.ToList();
        if (list.Count == 1) return list[0];
        if (list.Count == 0)
            throw new MosaicException(ErrorCodes.InstanceNotFound,
                found.Count == 0 ? Tr("No Mosaic instance with an active Bridge was found.") : Tr($"No instance matches the selection:{what}."));
        throw new MosaicException(ErrorCodes.InstanceAmbiguous,
            Tr($"{list.Count} instances match the selection; pass --group, --instance or --pid. {(string.Join("; ", list.Select(i => $"PID {i.Info.Pid} {i.Status?.Project?.GroupPath ?? Tr("(no project)")} [{i.Info.InstanceId}]")))}"),
            data: list);
    }

    public static async Task<(DiscoveredInstance Instance, MosaicConnection Connection)> ConnectAsync(InstanceSelector sel, string clientName, string clientVersion,
                                                                                                      Action<string>? log = null, CancellationToken ct = default)
    {
        var found = await DiscoverAsync(clientName, clientVersion, log, ct).ConfigureAwait(false);
        var inst = Select(found, sel);
        var conn = await MosaicConnection.OpenAsync(inst.PipeName, clientName, clientVersion, 1000, true, ct).ConfigureAwait(false);
        return (inst, conn);
    }

    /// <summary>Is the process of the instance still alive (same PID and start time)?</summary>
    public static bool IsAlive(InstanceInfo info)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(info.Pid);
            if (p.HasExited) return false;
            return DateTime.TryParse(info.ProcessStartTime, System.Globalization.CultureInfo.InvariantCulture,
                       System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t) &&
                   Math.Abs((p.StartTime.ToUniversalTime() - t).TotalSeconds) <= 1;
        }
        catch (Exception) { return false; }
    }
}
