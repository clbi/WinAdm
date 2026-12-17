namespace WinAdm.Graph.Tests;

public class GraphAccessTokenProviderTests
{
    [Fact]
    public async Task Graph_gets_a_token_for_the_default_scope()
    {
        var tokens = new FakeTokenSource();

        var token = await new GraphAccessTokenProvider(tokens).GetAuthorizationTokenAsync(new Uri("https://graph.microsoft.com/v1.0/me"));

        Assert.Equal(FakeTokenSource.Token, token);
        Assert.Equal([GraphScopes.Default], Assert.Single(tokens.RequestedScopes));
    }

    [Theory]
    [InlineData("https://evil.example.com/v1.0/me")]
    [InlineData("http://graph.microsoft.com/v1.0/me")]
    public async Task Other_hosts_and_plain_http_get_no_token(string url)
    {
        var tokens = new FakeTokenSource();

        var token = await new GraphAccessTokenProvider(tokens).GetAuthorizationTokenAsync(new Uri(url));

        Assert.Equal(string.Empty, token);
        Assert.Empty(tokens.RequestedScopes);
    }
}
