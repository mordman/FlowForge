using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using FlowForge.Blocks;
using Novell.Directory.Ldap;

namespace FlowForge.Blocks.Std;

/// <summary>Реализация ILdapProvider на Novell.DirectoryLdap (MIT) (§4.16 AUN-05).</summary>
public sealed class LdapProvider : ILdapProvider
{
    public async Task<LdapAuthResult> AuthenticateAsync(
        string host, int port, string baseDn, string username, string password,
        string? searchFilter, CancellationToken ct)
    {
        try
        {
            var connection = new LdapConnection();   // 2.2.1 не IDisposable — Disconnect вручную
            await Task.Run(() => connection.Connect(host, port), ct);
            connection.Constraints = new LdapConstraints
            {
                TimeLimit = 5_000,
            };
            var login = username.Contains(',', StringComparison.Ordinal) || username.Contains('\\', StringComparison.Ordinal)
                ? username   // полный DN или DOMAIN\user
                : $"uid={username},{baseDn}";
            await Task.Run(() => connection.Bind(login, password), ct);
            var result = new LdapAuthResult(connection.Bound,
                username.Contains(',') ? username : login, null);
            connection.Disconnect();
            return result;
        }
        catch (LdapException ex)
        {
            return new LdapAuthResult(false, null, ex.Message);
        }
    }
}
