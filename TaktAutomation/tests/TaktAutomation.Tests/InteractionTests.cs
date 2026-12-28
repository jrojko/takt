using System.Text.Json;
using Mosaic.Client;
using Xunit;

namespace TaktAutomation.Tests;

public class InteractionTests
{
    [Fact]
    public void TextsOfUnknownDialogAreReadAndDescribed()
    {
        var json = """
            {"state":"idle","modal":true,"interaction":{"windowClass":"#32770","caption":"Cannot open project",
             "texts":[{"windowClass":"Static","text":"Trying to open project maintained by IoConfigurator\r\nwhile SelectPlc is active."},
                      {"windowClass":"Button","text":"OK"}]},
             "project":null,"activeOperationId":null,"activeBuildId":null}
            """;
        var st = MosaicJson.Deserialize<InstanceStatus>(JsonDocument.Parse(json).RootElement);
        Assert.Equal(2, st.Interaction!.Texts.Count);
        Assert.Equal("#32770 'Cannot open project': Trying to open project maintained by IoConfigurator while SelectPlc is active. | OK",
                     st.Interaction.Describe());
    }

    [Fact]
    public void OlderBridgeWithoutTextsStillWorks()
    {
        var st = MosaicJson.Deserialize<InstanceStatus>(JsonDocument.Parse(
            """{"state":"idle","modal":true,"interaction":{"windowClass":"TForm","caption":"X"}}""").RootElement);
        Assert.Empty(st.Interaction!.Texts);
        Assert.Equal("TForm 'X'", st.Interaction.Describe());
        Assert.Null(st.IoConfigMode);
    }

    [Theory]
    [InlineData("\"selectPlc\"", "selectPlc")]
    [InlineData("\"ioConfigurator\"", "ioConfigurator")]
    [InlineData("null", null)]
    public void IoConfigModeOfStatusIsRead(string value, string? expected)
    {
        var st = MosaicJson.Deserialize<InstanceStatus>(JsonDocument.Parse(
            $$"""{"state":"idle","modal":false,"ioConfigMode":{{value}}}""").RootElement);
        Assert.Equal(expected, st.IoConfigMode);
    }
}
