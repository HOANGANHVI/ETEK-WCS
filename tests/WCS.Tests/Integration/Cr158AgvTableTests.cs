using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Common;
using WCS.Application.RcsAgvs;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-158 – the AGV table: robot code ↔ number sent to the PLC (Mission_Feedback) ↔ display name. Test data only.</summary>
[Collection("Database")]
public class Cr158AgvTableTests(DatabaseFixture fixture)
{
    private static Task<T> Agvs<T>(Harness h, Func<RcsAgvService, Task<T>> f) => h.Scoped(sp => f(sp.GetRequiredService<RcsAgvService>()));

    [Fact]
    public async Task An_Admin_adds_edits_and_deletes_AGVs_and_the_lookups_follow_the_table()
    {
        await using var h = await Harness.CreateAsync(fixture);
        var one = await Agvs(h, s => s.AddAsync(new(" 22444 ", 1, "AGV1"), "admin"));
        await Agvs(h, s => s.AddAsync(new("22445", 2, "AGV2"), "admin"));
        Assert.Equal("AGV1 (22444)", one.Label);
        Assert.Equal(1, await h.Scoped(sp => sp.GetRequiredService<RcsAgvService>().NumberOfAsync("22444", default)));
        Assert.Equal(2, await h.Scoped(sp => sp.GetRequiredService<RcsAgvService>().NumberOfAsync("22445", default)));
        Assert.Equal(10, await h.Scoped(sp => sp.GetRequiredService<RcsAgvService>().NumberOfAsync("99999", default)));   // not listed: error value
        Assert.Equal("99999", await h.Scoped(sp => sp.GetRequiredService<RcsAgvService>().LabelOfAsync("99999", default)));
        Assert.Equal("AGV2 (22445)", await h.Scoped(sp => sp.GetRequiredService<RcsAgvService>().LabelOfAsync("22445", default)));

        var changed = await Agvs(h, s => s.UpdateAsync(one.Id, new("22444", 1, "Robot one"), "admin"));   // the name changes freely
        Assert.Equal("Robot one (22444)", changed.Label);
        await Agvs(h, async s => { await s.DeleteAsync(one.Id); return 0; });
        Assert.Equal(10, await h.Scoped(sp => sp.GetRequiredService<RcsAgvService>().NumberOfAsync("22444", default)));
        Assert.Single(await Agvs(h, s => s.ListAsync()));
    }

    [Theory]
    [InlineData("", 1, "X", "AGV_ROBOT_CODE_REQUIRED")]
    [InlineData("1", 1, "", "AGV_NAME_REQUIRED")]
    [InlineData("1", 0, "X", "AGV_NUMBER_RANGE")]
    [InlineData("1", 10, "X", "AGV_NUMBER_RANGE")]           // 10 is the error value
    [InlineData("22444", 3, "X", "AGV_CODE_DUPLICATE")]
    [InlineData("1", 1, "X", "AGV_NUMBER_DUPLICATE")]
    [InlineData("1", 3, "agv1", "AGV_NAME_DUPLICATE")]
    public async Task The_table_refuses_an_empty_out_of_range_or_duplicate_entry(string code, int number, string name, string error)
    {
        await using var h = await Harness.CreateAsync(fixture);
        await Agvs(h, s => s.AddAsync(new("22444", 1, "AGV1"), "admin"));
        var e = await Assert.ThrowsAsync<AppException>(() => Agvs(h, s => s.AddAsync(new(code, number, name), "admin")));
        Assert.Equal(error, e.Code);
    }
}
