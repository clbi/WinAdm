using Microsoft.Extensions.DependencyInjection;
using WinAdm.Composition;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Configuration;
using WinAdm.Core.Reports;
using WinAdm.Demo;
using WinAdm.Graph;
using WinAdm.Presentation.ViewModels.Reports;

namespace WinAdm.Core.Tests.Reports;

/// <summary>Both report windows must open in demo and live mode, since they only read.</summary>
public sealed class ReportCompositionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winadm-report-composition-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private ServiceProvider Build(WinAdmSettings settings) =>
        new ServiceCollection()
            .AddWinAdm(settings, new WinAdmPaths(Path.Combine(_root, "local"), Path.Combine(_root, "roaming")))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

    [Fact]
    public void Demo_mode_uses_the_demo_source_for_both_reports()
    {
        using var sp = Build(new WinAdmSettings());

        Assert.IsType<DemoReportSource>(sp.GetRequiredService<ISecurityReportSource>());
        Assert.IsType<DemoReportSource>(sp.GetRequiredService<ILicenseReportSource>());
        Assert.NotNull(sp.GetRequiredService<SecurityOverviewViewModel>());
        Assert.NotNull(sp.GetRequiredService<LicenseOptimizationViewModel>());
        Assert.EndsWith(Path.Combine("LicensePrices", "demo.json"), sp.GetRequiredService<JsonLicensePriceStore>().Path);
    }

    [Fact]
    public void Live_mode_uses_graph_and_keeps_prices_per_tenant()
    {
        using var sp = Build(new WinAdmSettings
        {
            Mode = ConnectionMode.Live,
            Entra = new EntraSettings { ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", TenantId = "contoso.onmicrosoft.com", UseBroker = false },
        });

        Assert.IsType<GraphReportSource>(sp.GetRequiredService<ISecurityReportSource>());
        Assert.Same(sp.GetRequiredService<ISecurityReportSource>(), sp.GetRequiredService<ILicenseReportSource>());
        Assert.NotNull(sp.GetRequiredService<SecurityOverviewViewModel>());
        Assert.NotNull(sp.GetRequiredService<LicenseOptimizationViewModel>());
        Assert.EndsWith(Path.Combine("LicensePrices", "contoso.onmicrosoft.com.json"), sp.GetRequiredService<JsonLicensePriceStore>().Path);
    }
}
