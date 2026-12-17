namespace WinAdm.Graph;

/// <summary>The technician who signed in, as reported by Entra ID.</summary>
public sealed record SignedInAccount(string UserPrincipalName, string DisplayName, string TenantId);

/// <summary>
/// Delegated tokens for the signed-in technician. The real implementation is <see cref="MsalTokenSource"/>;
/// tests use a fake so nothing here needs a tenant.
/// </summary>
public interface IEntraTokenSource
{
    /// <summary>Signs in, silently if a cached account exists, otherwise interactively.</summary>
    Task<SignedInAccount> SignInAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns an access token for the given scopes. Throws if <see cref="SignInAsync"/> has not succeeded.</summary>
    Task<string> GetAccessTokenAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default);

    Task SignOutAsync(CancellationToken cancellationToken = default);
}
