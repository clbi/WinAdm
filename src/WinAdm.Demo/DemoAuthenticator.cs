using WinAdm.Core.Abstractions;

namespace WinAdm.Demo;

public sealed class DemoAuthenticator : IAuthenticator
{
    public ConnectionMode Mode => ConnectionMode.Demo;

    public Task<Session> SignInAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new Session($"admin@{DemoData.Domain}", "Demo Admin", DemoData.TenantName, DemoData.ForestName, ConnectionMode.Demo));

    public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
