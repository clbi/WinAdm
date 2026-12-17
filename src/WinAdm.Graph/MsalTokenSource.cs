using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using Microsoft.Identity.Client.Extensions.Msal;
using WinAdm.Core.Configuration;

namespace WinAdm.Graph;

/// <summary>MSAL.NET public client: Windows broker (WAM) when available, system browser otherwise.</summary>
public sealed class MsalTokenSource : IEntraTokenSource
{
    private readonly IPublicClientApplication _app;
    private readonly Lazy<Task> _cacheReady;
    private IAccount? _account;
    private string? _tenantId;

    public MsalTokenSource(IPublicClientApplication app, string? cacheDirectory = null)
    {
        _app = app;
        _cacheReady = new Lazy<Task>(() => cacheDirectory is null ? Task.CompletedTask : RegisterCacheAsync(app, cacheDirectory));
    }

    /// <summary>Builds the MSAL client from settings. <paramref name="parentWindow"/> is required by WAM to place its dialog.</summary>
    public static MsalTokenSource Create(EntraSettings settings, Func<IntPtr>? parentWindow, string? cacheDirectory)
    {
        var builder = PublicClientApplicationBuilder
            .Create(settings.ClientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, settings.TenantId)
            .WithClientName("WinAdm");

        if (settings.UseBroker && OperatingSystem.IsWindows())
        {
            builder = builder.WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { Title = "WinAdm" });
            if (parentWindow is not null)
            {
                builder = builder.WithParentActivityOrWindow(parentWindow);
            }
        }
        else
        {
            builder = builder.WithRedirectUri("http://localhost");
        }

        return new MsalTokenSource(builder.Build(), cacheDirectory);
    }

    public async Task<SignedInAccount> SignInAsync(CancellationToken cancellationToken = default)
    {
        await _cacheReady.Value.ConfigureAwait(false);

        var scopes = new[] { GraphScopes.Default };
        var cached = (await _app.GetAccountsAsync().ConfigureAwait(false)).FirstOrDefault();
        AuthenticationResult result;
        try
        {
            result = cached is null
                ? throw new MsalUiRequiredException("no_account", "No cached account.")
                : await _app.AcquireTokenSilent(scopes, cached).ExecuteAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (MsalUiRequiredException)
        {
            result = await _app.AcquireTokenInteractive(scopes)
                .WithPrompt(Prompt.SelectAccount)
                .ExecuteAsync(cancellationToken).ConfigureAwait(false);
        }

        _account = result.Account;
        _tenantId = result.TenantId;
        var name = result.ClaimsPrincipal?.FindFirst("name")?.Value;
        return new SignedInAccount(result.Account.Username, string.IsNullOrEmpty(name) ? result.Account.Username : name, result.TenantId);
    }

    public async Task<string> GetAccessTokenAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default)
    {
        var account = _account ?? throw new InvalidOperationException("Not signed in.");
        try
        {
            // Pin the tenant after sign-in, so a technician with guest access elsewhere gets tokens for the tenant they chose.
            var silent = _app.AcquireTokenSilent(scopes, account);
            if (_tenantId is not null)
            {
                silent = silent.WithTenantId(_tenantId);
            }

            return (await silent.ExecuteAsync(cancellationToken).ConfigureAwait(false)).AccessToken;
        }
        catch (MsalUiRequiredException)
        {
            var result = await _app.AcquireTokenInteractive(scopes)
                .WithAccount(account)
                .ExecuteAsync(cancellationToken).ConfigureAwait(false);
            return result.AccessToken;
        }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        foreach (var account in await _app.GetAccountsAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _app.RemoveAsync(account).ConfigureAwait(false);
        }

        _account = null;
        _tenantId = null;
    }

    private static async Task RegisterCacheAsync(IPublicClientApplication app, string directory)
    {
        // DPAPI-protected file on Windows. With WAM the broker keeps its own cache; this one covers the browser fallback.
        Directory.CreateDirectory(directory);
        var properties = new StorageCreationPropertiesBuilder("msal.cache", directory).Build();
        var helper = await MsalCacheHelper.CreateAsync(properties).ConfigureAwait(false);
        helper.RegisterCache(app.UserTokenCache);
    }
}
