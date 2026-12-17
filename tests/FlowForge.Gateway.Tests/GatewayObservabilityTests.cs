using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M5.2a — §11 наблюдаемость: OTel-эмиссия Gateway + as-code стек.</summary>
public sealed class GatewayObservabilityTests
{
    [Fact]
    public async Task Metrics_emission_visible_to_inmemory_reader()
    {
        var exported = new List<Metric>();
        var host = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        host.Services.AddFlowForgeTelemetry(metricsHook: m => m.AddInMemoryExporter(exported));
        using var app = host.Build();
        await app.StartAsync();

        FlowForge.Blocks.Telemetry.BlockExecutions.Add(1,
            new("outcome", "ok"), new("block.type", "FLW.NoOp"));   // §11.3: allow-list labels
        var provider = app.Services.GetRequiredService<MeterProvider>();
        Assert.True(provider.ForceFlush(10_000), "MeterProvider.ForceFlush");

        var names = exported.Select(m => m.Name).ToHashSet();
        Assert.Contains("flowforge.block.executions", names);
        await app.StopAsync();
    }

    [Fact]
    public async Task Traces_emission_visible_to_inmemory_reader()
    {
        var exported = new List<Activity>();
        var host = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        host.Services.AddFlowForgeTelemetry(tracingHook: t => t.AddInMemoryExporter(exported));
        using var app = host.Build();
        await app.StartAsync();

        using var activity = FlowForge.Blocks.Telemetry.Blocks.StartActivity("block FLW.NoOp");
        activity?.SetTag("tenant.id", "t1");
        activity?.Stop();                        // span попадает в экспортёр по завершении
        var provider = app.Services.GetRequiredService<TracerProvider>();
        provider.ForceFlush();

        Assert.Contains(exported, a => a.DisplayName == "block FLW.NoOp");
        await app.StopAsync();
    }

    [Fact]
    public async Task Gateway_starts_with_otel_and_healthz_ok()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void Observability_as_code_files_are_valid()
    {
        var root = Path.Combine(FindRepoRoot(), "infra", "observability");
        string[] expected =
        [
            "docker-compose.yml", "otel-collector.yaml", "prometheus.yml",
            "grafana/provisioning/datasources/prometheus.yml",
            "grafana/provisioning/dashboards/provider.yml",
            "grafana/dashboards/flowforge.json",
        ];
        foreach (var file in expected)
            Assert.True(File.Exists(Path.Combine(root, file)), $"нет {file}");

        var dashboard = JsonNode.Parse(
            File.ReadAllText(Path.Combine(root, "grafana", "dashboards", "flowforge.json")))!;
        var panels = dashboard["panels"]!.AsArray();
        Assert.True(panels.Count >= 6, $"панелей {panels.Count}");
        var expressions = string.Join("\n", panels
            .SelectMany(p => p!["targets"]!.AsArray().Select(t => t!["expr"]!.GetValue<string>())));
        string[] metrics =
        [
            "flowforge_block_executions_total", "flowforge_block_errors_total",
            "flowforge_block_duration_bucket", "flowforge_block_retries_total",
            "flowforge_block_timeouts_total",
        ];
        foreach (var metric in metrics)
            Assert.Contains(metric, expressions);

        var compose = File.ReadAllText(Path.Combine(root, "docker-compose.yml"));
        Assert.Contains("OTEL_EXPORTER_OTLP_ENDPOINT", compose);
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "FlowForge.sln")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("корень репозитория не найден");
    }
}
