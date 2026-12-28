using System.Text;
using Xunit;

namespace TaktAutomation.Tests;

public sealed class StartupPickerTests
{
    [Fact]
    public void ActiveProjectIsTheMarkedOneElseTheFirst()
    {
        Assert.Equal("Takt_dum", PickerTarget.ActiveProject("[ProjectGroup]\r\n*Takt_dum\\Takt_dum.plc\r\n"));
        Assert.Equal("K_C1_MIX", PickerTarget.ActiveProject("[ProjectGroup]\r\nK_D2_TON\\K_D2_TON.plc\r\n*K_C1_MIX\\K_C1_MIX.plc\r\n"));
        Assert.Equal("K_D2_TON", PickerTarget.ActiveProject("[ProjectGroup]\r\nK_D2_TON\\K_D2_TON.plc\r\nK_E1_CAI\\K_E1_CAI.plc\r\n"));
        Assert.Null(PickerTarget.ActiveProject("[ProjectGroup]\r\n"));
    }

    [Fact]
    public void MruGetsTheTargetFirstWithoutDuplicatesAndKeepsItsLength()
    {
        Assert.Equal(["x", "a", "c"], PickerTarget.WithFirst(["a", "X", "c"], "x"));
        Assert.Equal(["x", "a", "b"], PickerTarget.WithFirst(["a", "b", "c"], "x"));
        Assert.Equal(["x"], PickerTarget.WithFirst([], "x"));
    }

    [Fact]
    public void ResolveFindsThePlcAndRowMatchIgnoresCaseAndTrailingBackslash()
    {
        var root = Path.Combine(Path.GetTempPath(), "picker-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "dum", "Takt_dum"));
            File.WriteAllText(Path.Combine(root, "dum", "Takt_dum", "Takt_dum.PLC"), "");
            File.WriteAllText(Path.Combine(root, "dum.mpr"), "[ProjectGroup]\r\n*Takt_dum\\Takt_dum.plc\r\n", Encoding.ASCII);
            var t = PickerTarget.Resolve(Path.Combine(root, "dum.mpr"), null);
            Assert.Equal("Takt_dum", t.Project);
            Assert.Equal("dum", t.GroupName);
            Assert.Equal(Path.Combine(root, "dum", "Takt_dum", "Takt_dum.plc"), t.PlcPath);
            Assert.True(t.Matches("DUM", "takt_dum", root + "\\"));
            Assert.False(t.Matches("dum", "Takt_dum", root + "x"));
            Assert.Throws<UserException>(() => PickerTarget.Resolve(Path.Combine(root, "dum.mpr"), "Nic"));
        }
        finally { Directory.Delete(root, true); }
    }
}
