using Xunit;

namespace TaktAutomation.Tests;

/// <summary>An unknown option of `bridge` is refused before the command changes the Mosaic directory.</summary>
public sealed class BridgeOptionsTests : IDisposable
{
    private readonly DirectoryInfo mosaic = Directory.CreateTempSubdirectory("bridge-options-");

    public BridgeOptionsTests() => File.WriteAllText(Path.Combine(mosaic.FullName, "Mosaic.exe"), "not the real Mosaic");

    public void Dispose() => mosaic.Delete(recursive: true);

    private string[] Install(params string[] more) =>
        ["bridge", "install", "--mosaic", mosaic.FullName, "--accept-unknown-mosaic", "--dll", Path.Combine(mosaic.FullName, "missing.dll"), .. more];

    [Fact]
    public void Install_refuses_an_unknown_option_before_the_installer_runs()
    {
        // 1 = the installer ran and did not find the DLL, 2 = the command line was refused before it.
        Assert.Equal(1, Cli.Run(Install()));
        Assert.Equal(2, Cli.Run(Install("--timeout", "100s")));
        Assert.Equal(2, Cli.Run(Install("--no-wait")));
        Assert.Equal(["Mosaic.exe"], mosaic.EnumerateFileSystemInfos().Select(f => f.Name));
    }

    [Fact]
    public void Uninstall_with_an_unknown_option_removes_nothing()
    {
        var config = Path.Combine(mosaic.FullName, "TaktBridge.json");
        File.WriteAllText(config, "{}");
        Assert.Equal(2, Cli.Run(["bridge", "uninstall", "--mosaic", mosaic.FullName, "--timeout", "100s"]));
        Assert.True(File.Exists(config));
        Assert.Equal(0, Cli.Run(["bridge", "uninstall", "--mosaic", mosaic.FullName]));
        Assert.False(File.Exists(config));
    }
}
