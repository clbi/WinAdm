using System.Net;
using System.Text;
using Microsoft.Graph;
using WinAdm.Graph;

namespace WinAdm.Graph.Tests;

/// <summary>Answers Graph requests from canned JSON keyed by path, so the real SDK serialization and paging run.</summary>
internal sealed class FakeGraphHandler : HttpMessageHandler
{
    private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _routes = new(StringComparer.OrdinalIgnoreCase);

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Every request as "METHOD /path" with its body, captured before the SDK disposes the content.</summary>
    public List<(string Call, string? Body)> Calls { get; } = [];

    /// <summary>Routes one method only, for example On("PATCH", "/v1.0/users/u1", ""). Checked before path-only routes.</summary>
    public FakeGraphHandler On(string method, string path, string json, HttpStatusCode status = HttpStatusCode.OK) =>
        On($"{method} {path}", json, status);

    public FakeGraphHandler NoContent(string method, string path) => On(method, path, string.Empty, HttpStatusCode.NoContent);

    public FakeGraphHandler Error(string method, string path, HttpStatusCode status, string code, string message) =>
        On(method, path, $$$"""{"error":{"code":"{{{code}}}","message":"{{{message}}}"}}""", status);

    /// <summary>Path is matched without query string, for example "/v1.0/users" or "/v1.0/users/u1/memberOf".</summary>
    public FakeGraphHandler On(string path, string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes[path] = (status, json);
        return this;
    }

    public FakeGraphHandler Forbidden(string path) =>
        On(path, """{"error":{"code":"Authorization_RequestDenied","message":"Insufficient privileges to complete the operation."}}""", HttpStatusCode.Forbidden);

    public FakeGraphHandler NotFound(string path) =>
        On(path, """{"error":{"code":"Request_ResourceNotFound","message":"Resource does not exist."}}""", HttpStatusCode.NotFound);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Calls.Add(($"{request.Method} {path}", body));
        var key = KeyFor(request.RequestUri);
        var method = request.Method.Method;
        if (!_routes.TryGetValue($"{method} {key}", out var route) && !_routes.TryGetValue($"{method} {path}", out route)
            && !_routes.TryGetValue(key, out route) && !_routes.TryGetValue(path, out route))
        {
            route = (HttpStatusCode.NotFound, $$$"""{"error":{"code":"NoRoute","message":"No fake for {{{key}}}"}}""");
        }

        return new HttpResponseMessage(route.Status)
        {
            Content = new StringContent(route.Body, Encoding.UTF8, "application/json"),
            RequestMessage = request,
        };
    }

    /// <summary>Lets a test route a specific query (such as the signInActivity select) separately: "path?select=...".</summary>
    private static string KeyFor(Uri uri)
    {
        var query = Uri.UnescapeDataString(uri.Query);
        var select = query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("$select=", StringComparison.Ordinal));
        return select is null ? uri.AbsolutePath : $"{uri.AbsolutePath}?{select[1..]}";
    }
}

internal sealed class FakeTokenSource : IEntraTokenSource
{
    public const string Token = "fake-access-token";

    public List<IReadOnlyList<string>> RequestedScopes { get; } = [];

    public bool SignedOut { get; private set; }

    public Task<SignedInAccount> SignInAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new SignedInAccount("it.admin@contoso.com", "IT Admin", "11111111-2222-3333-4444-555555555555"));

    public Task<string> GetAccessTokenAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default)
    {
        RequestedScopes.Add(scopes);
        return Task.FromResult(Token);
    }

    public Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        SignedOut = true;
        return Task.CompletedTask;
    }
}

internal static class FakeGraph
{
    public static GraphServiceClient Client(FakeGraphHandler handler, IEntraTokenSource? tokens = null) =>
        GraphAccessTokenProvider.CreateClient(tokens ?? new FakeTokenSource(), new HttpClient(handler));
}
