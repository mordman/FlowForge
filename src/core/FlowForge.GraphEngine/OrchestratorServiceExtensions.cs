using FlowForge.Blocks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.GraphEngine;

/// <summary>Регистрация движка графа: RunExecutor + in-memory хранилища (PG — M1.3b).</summary>
public static class OrchestratorServiceExtensions
{
    public static IServiceCollection AddFlowForgeOrchestrator(
        this IServiceCollection services,
        Action<OrchestratorOptions>? configure = null)
    {
        var options = new OrchestratorOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IRunStore, InMemoryRunStore>();
        services.TryAddSingleton<IWorkflowRepository, InMemoryWorkflowRepository>();
        services.TryAddSingleton<RunExecutor>();
        return services;
    }
}

/// <summary>Настройки движка (позже лягут в settings сервиса Orchestrator).</summary>
public sealed class OrchestratorOptions;
