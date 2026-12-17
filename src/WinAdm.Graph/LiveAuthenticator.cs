using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;
using WinAdm.Core.Abstractions;

namespace WinAdm.Graph;

/// <summary>Signs the technician in with MSAL and names the session after the tenant.</summary>
public sealed class LiveAuthenticator(IEntraTokenSource tokens, GraphServiceClient graph) : IAuthenticator
{
    public ConnectionMode Mode => ConnectionMode.Live;

    public async Task<Session> SignInAsync(CancellationToken cancellationToken = default)
    {
        var account = await tokens.SignInAsync(cancellationToken).ConfigureAwait(false);
        var tenantName = await GetTenantNameAsync(cancellationToken).ConfigureAwait(false) ?? account.TenantId;

        // The AD forest is filled in once the LDAP connector exists.
        return new Session(account.UserPrincipalName, account.DisplayName, tenantName, ForestName: null, ConnectionMode.Live);
    }

    public Task SignOutAsync(CancellationToken cancellationToken = default) => tokens.SignOutAsync(cancellationToken);

    private async Task<string?> GetTenantNameAsync(CancellationToken cancellationToken)
    {
        try
        {
            // GET /organization needs only User.Read.
            var orgs = await graph.Organization.GetAsync(r => r.QueryParameters.Select = ["id", "displayName"], cancellationToken).ConfigureAwait(false);
            return orgs?.Value?.FirstOrDefault()?.DisplayName;
        }
        catch (ODataError)
        {
            return null;
        }
    }
}
