using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Gateway;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M4.2 — маршрутизация IHardwareGateway на агентов: affinity,
/// failover, слияние перечислений, ошибки.</summary>
public sealed class AgentHardwareGatewayTests
{
    private sealed class FakeDispatcher : IAgentCommandDispatcher
    {
        public Func<string, HardwareCommand, HardwareCommandResult> Respond { get; set; }
            = (_, command) => new HardwareCommandResult(command.CommandId, true, new JsonObject(), null);
        public List<(string ConnectionId, HardwareCommand Command)> Sent { get; } = [];

        public Task<HardwareCommandResult> SendAsync(
            string connectionId, HardwareCommand command, CancellationToken ct = default)
        {
            Sent.Add((connectionId, command));
            return Task.FromResult(Respond(connectionId, command));
        }

        public Task CompleteAsync(HardwareCommandResult result) => Task.CompletedTask;
    }

    private static AgentRegistry TwoAgents()
    {
        var registry = new AgentRegistry();
        registry.Register("conn-a", "agent-a", "office-1",
        [
            new AgentDeviceInfo("HP LaserJet 4200", "printer", "HP"),
            new AgentDeviceInfo("04A9:1900", "usb", "Canon"),
        ]);
        registry.Register("conn-b", "agent-b", "office-1",
            [new AgentDeviceInfo("Microsoft Print to PDF", "printer", "PDF")]);
        return registry;
    }

    private static HardwareCommandResult PrintJob(string jobId, string printer) => new(
        "x", true, JsonNode.Parse($$"""
            { "jobId": "{{jobId}}", "printer": "{{printer}}", "status": "printed", "copies": 2 }
            """)!.AsObject(), null);

    [Fact]
    public async Task Print_routes_by_affinity_and_maps_result()
    {
        var registry = TwoAgents();
        var dispatcher = new FakeDispatcher
        {
            Respond = (_, command) => PrintJob("job-1", "HP LaserJet 4200"),
        };
        var gateway = new AgentHardwareGateway(registry, dispatcher);

        var job = await gateway.PrintAsync(
            new PrintRequest("HP LaserJet 4200", "bin-1", false, false, 2, null));

        Assert.Equal("job-1", job.JobId);
        var (connectionId, command) = dispatcher.Sent.Single();
        Assert.Equal("conn-a", connectionId);   // аффинити: владелец устройства
        Assert.Equal(HardwareCommandKinds.Print, command.Kind);
        Assert.Equal("HP LaserJet 4200", (string?)command.Payload["printer"]!);
    }

    [Fact]
    public async Task Failover_routes_to_next_live_agent()
    {
        var registry = TwoAgents();
        registry.Unregister("conn-a");
        var dispatcher = new FakeDispatcher
        {
            Respond = (_, command) => PrintJob("job-2", "HP LaserJet 4200"),
        };
        var gateway = new AgentHardwareGateway(registry, dispatcher);

        var job = await gateway.PrintAsync(
            new PrintRequest("HP LaserJet 4200", "bin-1", false, false, 1, null));

        Assert.Equal("job-2", job.JobId);
        Assert.Equal("conn-b", dispatcher.Sent.Single().ConnectionId);   // fallback
    }

    [Fact]
    public async Task Lists_merge_from_all_live_agents()
    {
        var registry = TwoAgents();
        var dispatcher = new FakeDispatcher
        {
            Respond = (connectionId, _) => new("x", true, JsonNode.Parse($$"""
                { "printers": [ { "name": "{{(connectionId == "conn-a" ? "HP LaserJet 4200" : "Microsoft Print to PDF")}}",
                                  "status": "ready", "queueJobs": 1, "isDefault": false } ] }
                """)!.AsObject(), null),
        };
        var gateway = new AgentHardwareGateway(registry, dispatcher);

        var printers = await gateway.ListPrintersAsync();

        Assert.Equal(2, printers.Count);
        Assert.Contains(printers, p => p.Name == "HP LaserJet 4200");
        Assert.Contains(printers, p => p.Name == "Microsoft Print to PDF");
        Assert.Equal(2, dispatcher.Sent.Count);   // по запросу каждому агенту
    }

    [Fact]
    public async Task Agent_error_and_no_agents_fail_clearly()
    {
        var dispatcher = new FakeDispatcher
        {
            Respond = (_, command) => new HardwareCommandResult(
                command.CommandId, false, null, "принтер «X» не найден"),
        };
        var gateway = new AgentHardwareGateway(TwoAgents(), dispatcher);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => gateway.PrintAsync(new PrintRequest("HP LaserJet 4200", "bin-1", false, false, 1, null)));
        Assert.Contains("принтер «X» не найден", error.Message);

        var empty = new AgentHardwareGateway(new AgentRegistry(), new FakeDispatcher());
        await Assert.ThrowsAsync<InvalidOperationException>(() => empty.ListPrintersAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => empty.PrintAsync(new PrintRequest("HP", "bin", false, false, 1, null)));
    }
}
