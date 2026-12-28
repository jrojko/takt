using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using Mosaic.Client;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>
/// Isolation from real Mosaic instances: discovery in the test process sees only the pipes the tests created themselves,
/// so no test can connect to a Bridge that happens to run on this machine.
/// </summary>
internal static class TestPipes
{
    private static readonly ConcurrentDictionary<string, byte> Own = new(StringComparer.Ordinal);

    [ModuleInitializer]
    internal static void Isolate() => InstanceDiscovery.PipeSource = () => PipeNative.EnumerateBridgePipes().Where(Own.ContainsKey).ToList();

    /// <summary>A new unique pipe name for a fake Bridge. Only names created here are visible to discovery.</summary>
    public static string NewName()
    {
        var name = PipeNative.Prefix + "test-" + Guid.NewGuid().ToString("N");
        Own[name] = 0;
        return name;
    }
}

[Collection("pipes")]
public sealed class PipeIsolationTests
{
    /// <summary>A test that ends before the fake Bridge runs must not leave its pipe behind: the next test would find it and
    /// wait for an answer that nobody sends.</summary>
    [Fact]
    public async Task FakeBridge_DisposedAtOnce_LeavesNoPipe()
    {
        for (int i = 0; i < 50; i++)
            await new SimulatorFlowTests.SimFake(() => [], (_, _) => new { }).DisposeAsync();
        Assert.Empty(InstanceDiscovery.PipeSource());
    }

    [Fact]
    public async Task Discovery_NeverConnectsToAPipeTheTestsDidNotCreate()
    {
        var name = PipeNative.Prefix + "foreign-" + Guid.NewGuid().ToString("N");
        await using var foreign = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        using var cts = new CancellationTokenSource();
        var connected = foreign.WaitForConnectionAsync(cts.Token);
        Assert.Contains(name, PipeNative.EnumerateBridgePipes());      // it looks like a Bridge to the real enumeration
        var found = await InstanceDiscovery.DiscoverAsync("test", "1");
        Assert.DoesNotContain(found, i => i.PipeName == name);
        Assert.False(connected.IsCompleted);                           // nobody even opened it
        cts.Cancel();
    }
}
