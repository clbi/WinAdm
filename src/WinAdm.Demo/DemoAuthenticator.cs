using WinAdm.Core.Abstractions;

namespace WinAdm.Demo;

public sealed class DemoAuthenticator(DemoCompany company) : IAuthenticator
{
    public DemoAuthenticator()
        : this(DemoCompany.Fabrikam)
    {
    }

    public ConnectionMode Mode => ConnectionMode.Demo;

    public Task<Session> SignInAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new Session($"admin@{company.Domain}", "Demo Admin", company.TenantName, company.ForestName, ConnectionMode.Demo));

    public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
