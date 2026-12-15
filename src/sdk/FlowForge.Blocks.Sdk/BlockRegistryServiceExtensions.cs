using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.Blocks;

/// <summary>Регистрация runtime-реестра блоков (M1): AddBlockRegistry() собирает IEnumerable&lt;IBlock&gt;.</summary>
public static class BlockRegistryServiceExtensions
{
    public static IServiceCollection AddBlockRegistry(this IServiceCollection services)
    {
        services.TryAddSingleton<BlockRegistry>();
        return services;
    }
}
