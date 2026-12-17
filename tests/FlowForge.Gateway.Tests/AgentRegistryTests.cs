using FlowForge.Blocks;
using FlowForge.Gateway;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M4.2 — реестр DeviceAgent-ов: affinity, reconnect, failover, TTL.</summary>
public sealed class AgentRegistryTests
{
    private static AgentDeviceInfo Dev(string key) => new(key, "device", key);

    [Fact]
    public void Device_affinity_routes_to_owner()
    {
        var registry = new AgentRegistry();
        registry.Register("conn-a", "agent-a", "office-1", [Dev("HP LaserJet 4200")]);
        registry.Register("conn-b", "agent-b", "office-1", [Dev("PDF")]);

        Assert.Equal("conn-a", registry.FindByDevice("HP LaserJet 4200")!.ConnectionId);
        Assert.Equal("conn-b", registry.FindByDevice("PDF")!.ConnectionId);
        Assert.Null(registry.FindByDevice("нет такого"));
    }

    [Fact]
    public void Reconnect_of_same_agent_replaces_old_connection()
    {
        var registry = new AgentRegistry();
        registry.Register("conn-old", "agent-a", "office-1", [Dev("HP")]);
        registry.Register("conn-new", "agent-a", "office-1", [Dev("HP")]);

        Assert.Equal("conn-new", registry.FindByDevice("HP")!.ConnectionId);
        Assert.Single(registry.ListLive());
    }

    [Fact]
    public void Failover_falls_back_to_first_live_agent()
    {
        var registry = new AgentRegistry();
        registry.Register("conn-a", "agent-a", "office-1", [Dev("HP")]);
        registry.Register("conn-b", "agent-b", "office-1", [Dev("PDF")]);

        registry.Unregister("conn-a");   // основной агент ушёл
        Assert.Equal("conn-b", registry.FindPrimary()!.ConnectionId);
        Assert.Null(registry.FindByDevice("HP"));   // устройство ушло вместе с агентом
    }

    [Fact]
    public void Stale_agents_without_heartbeat_are_excluded()
    {
        var registry = new AgentRegistry(TimeSpan.FromSeconds(-1));   // всё сразу протухло
        registry.Register("conn-a", "agent-a", "office-1", [Dev("HP")]);

        Assert.Empty(registry.ListLive());
        Assert.Null(registry.FindPrimary());
        Assert.Null(registry.FindByDevice("HP"));

        var live = new AgentRegistry(TimeSpan.FromMinutes(5));
        live.Register("conn-a", "agent-a", "office-1", [Dev("HP")]);
        live.Heartbeat("conn-a");
        Assert.Single(live.ListLive());
    }
}
