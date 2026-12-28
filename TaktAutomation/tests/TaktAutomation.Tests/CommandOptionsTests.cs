using Mosaic.Client;
using TaktAutomation.Config;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>
/// Every command refuses an unknown option before it does anything. The commands name an instance that does not exist
/// and use their own settings, so that even a failing test touches neither a running Mosaic nor the settings of the user.
/// </summary>
public sealed class CommandOptionsTests : IDisposable
{
    private const string Id = "11111111-1111-1111-1111-111111111111";
    private const string Target = " --instance 00000000-0000-0000-0000-000000000000";
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("command-options-");

    public void Dispose() => folder.Delete(recursive: true);

    /// <summary>Each command with all its options.</summary>
    public static TheoryData<string> Commands =>
    [
        "help", "version", "instances", "roots",
        "allow-root MISSING", "deny-root MISSING",
        "doctor --group MISSING.mpr --mosaic MISSING",
        "bridge install --mosaic MISSING --accept-unknown-mosaic --dll MISSING.dll",
        "bridge uninstall --mosaic MISSING", "bridge status --mosaic MISSING",
        "bridge _apply --staging MISSING --mosaic MISSING",
        "info" + Target, "info --pid 1 --group MISSING.mpr" + Target,
        "start --mosaic MISSING --group MISSING.mpr --project P --dismiss-startup-dialogs --monitor primary --timeout 1s",
        "project open MISSING.mpr --project P --timeout 1s" + Target,
        "project select P --timeout 1s" + Target, "project info" + Target, "project close --timeout 1s" + Target,
        "editor current", "editor restore --editor-window 1 --editor-pid 1" + Target, "editor reload a.st --timeout 1s" + Target,
        "build --all --no-wait --timeout 1s --changed a.st" + Target,
        "build for MISSING.mpr P --all --no-wait --timeout 1s --changed a.st" + Target,
        $"build status {Id}" + Target, "build list --limit 3" + Target,
        $"diagnostics {Id}" + Target, $"cancel {Id}" + Target, "quit --timeout 1s" + Target,
        $"simulator status --operation {Id}" + Target, "simulator status" + Target,
        "simulator connect --no-wait --timeout 1s" + Target,
        $"simulator deploy {Id} --restart cold --method online --if-online-unavailable fail --if-program-name-differs fail --no-run --no-wait --timeout 1s" + Target,
        "simulator run --restart cold --no-wait --timeout 1s" + Target, "simulator halt --no-wait --timeout 1s" + Target,
        "simulator read x" + Target,
        $"plc status --operation {Id}" + Target, "plc status" + Target,
        $"plc deploy {Id} --target-address 127.0.0.1 --restart cold --method standard --if-program-name-differs fail --no-run --no-wait --timeout 1s" + Target,
    ];

    private Exception? Run(string command, params string[] more)
    {
        var words = command.Split(' ').Select(w => w.StartsWith("MISSING", StringComparison.Ordinal) ? Path.Combine(folder.FullName, w) : w);
        var paths = new AppPaths(Path.Combine(folder.FullName, "settings"));
        return Record.Exception(() => { Cli.Dispatch(new Args([.. words, .. more]), paths, new Output(command, true)); });
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void An_unknown_option_is_refused_first(string command)
    {
        foreach (string[] unknown in new string[][] { ["--nonsense", "1"], ["--yes"] })
        {
            var e = Assert.IsType<UserException>(Run(command, unknown));
            Assert.Equal((2, $"Unknown option: {unknown[0]}"), (e.ExitCode, e.Message));
        }
        Assert.Empty(folder.EnumerateFileSystemInfos());
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void Its_own_options_are_accepted(string command) =>
        Assert.DoesNotContain("Unknown option", Run(command)?.Message ?? "");
}
