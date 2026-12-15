using FlowForge.Blocks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.Credentials;

/// <summary>Регистрация CredentialHub M1.2 (single-tenant; сервис и персистентность — M1.3).</summary>
public static class CredentialHubServiceExtensions
{
    public static IServiceCollection AddFlowForgeCredentialHub(
        this IServiceCollection services,
        string tenantId = "default",
        CredentialHubOptions? options = null)
    {
        services.TryAddSingleton(new InMemoryCredentialHub(tenantId, options));
        services.TryAddSingleton<ICredentialResolver>(sp => sp.GetRequiredService<InMemoryCredentialHub>());
        return services;
    }
}
