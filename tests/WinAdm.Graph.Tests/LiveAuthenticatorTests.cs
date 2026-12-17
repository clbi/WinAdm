using WinAdm.Core.Abstractions;

namespace WinAdm.Graph.Tests;

public class LiveAuthenticatorTests
{
    [Fact]
    public async Task Session_is_named_after_the_tenant()
    {
        var handler = new FakeGraphHandler().On("/v1.0/organization", """{ "value": [ { "id": "t1", "displayName": "Contoso AB" } ] }""");
        var tokens = new FakeTokenSource();
        var auth = new LiveAuthenticator(tokens, FakeGraph.Client(handler, tokens));

        var session = await auth.SignInAsync();

        Assert.Equal(ConnectionMode.Live, auth.Mode);
        Assert.Equal(ConnectionMode.Live, session.Mode);
        Assert.Equal("it.admin@contoso.com", session.AdminUpn);
        Assert.Equal("IT Admin", session.AdminDisplayName);
        Assert.Equal("Contoso AB", session.TenantName);
        Assert.Null(session.ForestName);
    }

    [Fact]
    public async Task Tenant_id_is_used_when_the_organization_cannot_be_read()
    {
        var handler = new FakeGraphHandler().Forbidden("/v1.0/organization");
        var tokens = new FakeTokenSource();

        var session = await new LiveAuthenticator(tokens, FakeGraph.Client(handler, tokens)).SignInAsync();

        Assert.Equal("11111111-2222-3333-4444-555555555555", session.TenantName);
    }

    [Fact]
    public async Task Sign_out_clears_the_token_source()
    {
        var tokens = new FakeTokenSource();

        await new LiveAuthenticator(tokens, FakeGraph.Client(new FakeGraphHandler(), tokens)).SignOutAsync();

        Assert.True(tokens.SignedOut);
    }
}
