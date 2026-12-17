using System.Diagnostics;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace FlowForge.Gateway;

/// <summary>§11 Наблюдаемость: OpenTelemetry-трейсы/метрики Gateway (M5.2a).
/// Источник — ActivitySource/Meter "FlowForge.Blocks" (Telemetry §12-2: эмиссия
/// конвейера M1); метрики allow-list labels §11.3 (run.id/block.id — только в трейсы).
/// Экспорт: OTLP при заданном OTEL_EXPORTER_OTLP_ENDPOINT (протокол —
/// OTEL_EXPORTER_OTLP_PROTOCOL, по умолчанию grpc); без endpoint — без ридера
/// (dev/тесты: эмиссия не падает, ридеры подключает хост-окружение).
/// Хуки — для InMemory-тестов юнит-проверки эмиссии.</summary>
public static class TelemetrySetup
{
    public static IServiceCollection AddFlowForgeTelemetry(
        this IServiceCollection services,
        Action<TracerProviderBuilder>? tracingHook = null,
        Action<MeterProviderBuilder>? metricsHook = null)
    {
        var otlpEndpoint = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT");

        services.AddOpenTelemetry()
            .ConfigureResource(r => r
                .AddService(serviceName: "FlowForge.Gateway", serviceVersion: "1.0.0")
                .AddAttributes([new("flowforge.stage", "M5")]))
            .WithTracing(t =>
            {
                t.AddSource("FlowForge.Blocks")          // §12-2 spans "block {type}"
                    .AddAspNetCoreInstrumentation();      // §11.4: http-спаны REST/hub
                if (otlpEndpoint is not null) t.AddOtlpExporter();
                tracingHook?.Invoke(t);
            })
            .WithMetrics(m =>
            {
                m.AddMeter("FlowForge.Blocks")            // §12-2: executions/errors/duration/retries/timeouts
                    .AddMeter("Microsoft.AspNetCore.Hosting")
                    .AddMeter("Microsoft.AspNetCore.Server.Kestrel");
                if (otlpEndpoint is not null) m.AddOtlpExporter();
                metricsHook?.Invoke(m);
            });
        return services;
    }
}
