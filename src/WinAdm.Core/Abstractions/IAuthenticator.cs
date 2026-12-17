namespace WinAdm.Core.Abstractions;

public enum ConnectionMode
{
    /// <summary>Built-in demo data. No network calls.</summary>
    Demo,

    /// <summary>A real tenant and AD forest.</summary>
    Live,
}

/// <summary>The signed-in admin and the environment they are connected to.</summary>
public sealed record Session(string AdminUpn, string AdminDisplayName, string TenantName, string? ForestName, ConnectionMode Mode);

public interface IAuthenticator
{
    ConnectionMode Mode { get; }

    Task<Session> SignInAsync(CancellationToken cancellationToken = default);

    Task SignOutAsync(CancellationToken cancellationToken = default);
}
