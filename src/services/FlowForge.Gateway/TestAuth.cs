using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FlowForge.Gateway;

// M7 (ADR-0008): тест-режим аутентификации для CI/локальной проверки RBAC без Keycloak.
// Включается ТОЛЬКО явно: Authentication:Mode=test (обычно в тестах WebApplicationFactory).
// Заголовки: X-Test-User (sub/логин) + X-Test-Roles (CSV ролей). Никогда не поднимать в прод-конфиге.

/// <summary>Схема тест-аутентификации (Authentication:Mode=test).</summary>
public sealed class TestAuthOptions : AuthenticationSchemeOptions;

/// <summary>Заголовки X-Test-User/X-Test-Roles → ClaimsPrincipal (роли ClaimTypes.Role).</summary>
public sealed class TestAuthHandler(
    IOptionsMonitor<TestAuthOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<TestAuthOptions>(options, logger, encoder)
{
    public const string Scheme = "TestScheme";
    public const string UserHeader = "X-Test-User";
    public const string RolesHeader = "X-Test-Roles";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers[UserHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(user))
            return Task.FromResult(AuthenticateResult.NoResult());

        var roles = Request.Headers[RolesHeader].FirstOrDefault() ?? "";
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user),
            new("preferred_username", user),
        };
        claims.AddRange(roles
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(role => new Claim(ClaimTypes.Role, role)));

        var identity = new ClaimsIdentity(claims, Scheme);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }
}
