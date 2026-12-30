using DNTU.SkillBridge.Application.AiAssistant.Tools;

namespace DNTU.SkillBridge.UnitTests;

public sealed class NetLabToolAvailabilityTests
{
    private static readonly IAiTool[] NetTools =
    [
        new NetReadTool(),
        new NetCatalogTool(),
        new NetHardwareTool(),
        new NetTopologyTool(),
        new NetCliTool(),
        new NetDesktopTool(),
        new NetPhysical3dTool(),
        new NetSimTool(),
    ];

    [Fact]
    public void Net_tools_are_blocked_on_skillbridge_portal_and_non_net_surfaces()
    {
        foreach (var tool in NetTools)
        {
            Assert.False(AiClientToolAvailability.IsAvailable(tool, "skillbridge", ["net-lab"]));
            Assert.False(AiClientToolAvailability.IsAvailable(tool, "teamworkspace", []));
            Assert.False(AiClientToolAvailability.IsAvailable(tool, "teamworkspace", ["iot-lab"]));
        }
    }

    [Fact]
    public void Net_tools_are_enabled_on_teamworkspace_net_lab_surface_or_when_already_used()
    {
        foreach (var tool in NetTools)
        {
            Assert.True(AiClientToolAvailability.IsBrowserTool(tool.Name));
            Assert.True(AiClientToolAvailability.IsNetTool(tool.Name));
            Assert.True(AiClientToolAvailability.IsAvailable(tool, "teamworkspace", ["net-lab"]));
            Assert.True(AiClientToolAvailability.IsAvailable(tool, "teamworkspace", [], netAlreadyUsedInRun: true));
        }
    }
}
