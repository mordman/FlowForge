using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Порт LDAP/AD (§4.16 AUN-05): реализация на Novell.DirectoryLdap — в Std.</summary>
public interface ILdapProvider
{
    Task<LdapAuthResult> AuthenticateAsync(
        string host, int port, string baseDn, string username, string password,
        string? searchFilter, CancellationToken ct);
}

public sealed record LdapAuthResult(bool Authenticated, string? DistinguishedName, string? Error);
