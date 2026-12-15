using FlowForge.Blocks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.Storage;

/// <summary>Регистрация хранилищ M1.2: LocalFileStorage (root-jail) + FsBinaryStore.</summary>
public static class StorageServiceExtensions
{
    public static IServiceCollection AddFlowForgeStorage(this IServiceCollection services, StorageOptions? options = null)
    {
        var opts = options ?? new StorageOptions();
        services.TryAddSingleton(opts);
        services.TryAddSingleton<LocalFileStorage>();
        services.TryAddSingleton<IFileStorage>(sp => sp.GetRequiredService<LocalFileStorage>());
        services.TryAddSingleton<FsBinaryStore>();
        services.TryAddSingleton<IBinaryStore>(sp => sp.GetRequiredService<FsBinaryStore>().AsPort());
        return services;
    }
}
