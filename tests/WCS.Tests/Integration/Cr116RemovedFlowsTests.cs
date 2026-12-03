using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using WCS.Application.Flows;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-116: the Phase 1 flow definitions BP-01..BP-06 are removed from the product configuration. Even switched on again (LegacyEnabled = true) the deployed
/// configuration defines no flow, so no Phase 1 task can be created. The definitions live on only in the test fixture used by the Phase 1 engine tests.
/// </summary>
public class Cr116RemovedFlowsTests
{
    private static IConfigurationRoot Deployed() => new ConfigurationBuilder().AddJsonFile("api.appsettings.json", optional: false).Build();

    [Fact]
    public void The_product_configuration_defines_no_Phase_1_flow()
    {
        var config = Deployed();
        Assert.False(config.GetSection("ProcessFlows:Flows").Exists());
        Assert.DoesNotContain("Bp0", File.ReadAllText("api.appsettings.json"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Switched_on_again_the_deployed_configuration_still_offers_no_flow()
    {
        var options = Deployed().GetSection("ProcessFlows").Get<ProcessFlowOptions>() ?? new ProcessFlowOptions();
        options.LegacyEnabled = true;
        var catalog = new FlowCatalog(Options.Create(options));
        Assert.Empty(catalog.All);
    }

    [Fact]
    public void The_definitions_are_kept_only_for_the_tests()
    {
        var fixture = new ConfigurationBuilder().AddJsonFile("legacy-flows.json", optional: false).Build();
        var keys = fixture.GetSection("ProcessFlows:Flows").GetChildren().Select(c => c.Key).Order().ToArray();
        Assert.Equal(["Bp01", "Bp02", "Bp03", "Bp05", "Bp06"], keys);
    }
}
