using Microsoft.Kiota.Abstractions.Authentication;

namespace WinAdm.Graph;

/// <summary>Feeds MSAL tokens to the Graph SDK. Only ever sends a token to graph.microsoft.com.</summary>
public sealed class GraphAccessTokenProvider(IEntraTokenSource tokens) : IAccessTokenProvider
{
    public AllowedHostsValidator AllowedHostsValidator { get; } = new([GraphScopes.Host]);

    public Task<string> GetAuthorizationTokenAsync(Uri uri, Dictionary<string, object>? additionalAuthenticationContext = null, CancellationToken cancellationToken = default)
    {
        if (!AllowedHostsValidator.IsUrlHostValid(uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return Task.FromResult(string.Empty);
        }

        return tokens.GetAccessTokenAsync([GraphScopes.Default], cancellationToken);
    }

    /// <summary>A Graph client with the SDK's default middleware (retry, redirect, compression).</summary>
    public static Microsoft.Graph.GraphServiceClient CreateClient(IEntraTokenSource tokens, HttpClient? httpClient = null)
    {
        var auth = new BaseBearerTokenAuthenticationProvider(new GraphAccessTokenProvider(tokens));
        return httpClient is null
            ? new Microsoft.Graph.GraphServiceClient(auth)
            : new Microsoft.Graph.GraphServiceClient(httpClient, auth);
    }
}
