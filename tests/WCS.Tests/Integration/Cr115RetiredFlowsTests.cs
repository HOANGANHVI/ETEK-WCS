using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Common;
using WCS.Application.Config;
using WCS.Application.Flows;
using WCS.Application.RuntimeSettings;
using WCS.Application.Services;
using Microsoft.Extensions.Configuration;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-115: with the production default (ProcessFlows:LegacyEnabled = false) the Phase 1 flows are retired: none is loaded or offered, no BP task is created (by a person or a
/// PLC station request), and they no longer take part in the RCS location list or the location warnings. The tests of earlier changes switch them on (Harness).
/// </summary>
[Collection("Database")]
public class Cr115RetiredFlowsTests(DatabaseFixture fixture)
{
    private static readonly Dictionary<string, string?> Retired = new() { ["ProcessFlows:LegacyEnabled"] = "false" };

    [Fact]
    public void The_production_configuration_retires_the_Phase_1_flows()
    {
        var deployed = new ConfigurationBuilder().AddJsonFile("api.appsettings.json", optional: false).Build();
        Assert.Equal("False", deployed["ProcessFlows:LegacyEnabled"], ignoreCase: true);   // appsettings.json, as deployed
        Assert.False(new ProcessFlowOptions().LegacyEnabled);                                             // and the code default
    }

    [Fact]
    public async Task Retired_flows_are_not_offered_and_no_BP_task_is_created()
    {
        await using var h = await Harness.CreateAsync(fixture, extraConfig: Retired);
        await h.SeedStandardAsync();
        await h.StockAsync("A1", RackKind.Full, 1);

        var catalog = await h.Scoped(sp => Task.FromResult(sp.GetRequiredService<IFlowCatalog>()));
        Assert.False(catalog.Enabled);
        Assert.Empty(catalog.All);
        Assert.Empty(await h.Scoped(sp => sp.GetRequiredService<TaskFlowAvailability>().ListAsync()));
        var ex = await Assert.ThrowsAsync<AppException>(() => h.CreateTaskAsync("BP01", "A1"));
        Assert.Equal("LEGACY_FLOWS_RETIRED", ex.Code);
        Assert.Equal(0, await h.Db(db => Task.FromResult(db.Tasks.Count())));
        Assert.Equal(0, await h.IntakeAsync());                                                          // a station request is never turned into a BP task
    }

    [Fact]
    public async Task Retired_flows_keep_no_location_in_the_configuration_views()
    {
        await using var h = await Harness.CreateAsync(fixture, extraConfig: Retired);
        await h.SeedStandardAsync();
        var ops = await h.Scoped(sp => sp.GetRequiredService<OperationalConfigService>().GetAsync());
        Assert.Empty(ops.Flows);
        var removal = await h.Scoped(sp => sp.GetRequiredService<OperationalConfigService>().RemovalAsync("A1"));
        Assert.DoesNotContain(removal.Warnings, w => w.Code.StartsWith("LOCATION_WARN_FLOW", StringComparison.Ordinal));
        var settings = await h.Scoped(sp => sp.GetRequiredService<RuntimeSettingsService>().GetAsync());
        Assert.Empty(settings.FlowLocations);
    }

    [Fact]
    public async Task Switched_on_again_the_flows_work_as_before()
    {
        await using var h = await Harness.CreateAsync(fixture);   // the harness switches them on, like a rollback of CR-115
        await h.SeedStandardAsync();
        await h.StockAsync("A1", RackKind.Full, 1);
        Assert.NotEmpty(await h.Scoped(sp => Task.FromResult(sp.GetRequiredService<IFlowCatalog>().All)));
        Assert.NotEqual(Guid.Empty, (await h.CreateTaskAsync("BP01", "A1")).Task.Id);
    }
}
