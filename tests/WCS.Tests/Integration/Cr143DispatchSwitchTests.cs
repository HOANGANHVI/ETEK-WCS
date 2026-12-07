using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WCS.Application.Common;
using WCS.Application.Fleet;
using WCS.Application.RuntimeSettings;
using WCS.Domain.Common;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-143 – the Admin switch of the dispatch mode (Legacy / RcsManaged) and of the task limit: live, audited, refused while the old mode still has active work.</summary>
[Collection("Database")]
public class Cr143DispatchSwitchTests(DatabaseFixture fixture)
{
    private static RuntimeSettingsService Settings(Harness h) => h.Services.GetRequiredService<RuntimeSettingsService>();
    private static DispatchOptions Live(Harness h) => h.Services.GetRequiredService<IOptions<DispatchOptions>>().Value;

    [Fact]
    public async Task The_mode_and_the_limit_are_switched_live_audited_and_survive_a_restart()
    {
        await using var h = await Harness.CreateAsync(fixture);
        Assert.False(Live(h).IsRcsManaged);

        await Settings(h).SaveDispatchAsync(new DispatchSettings("RcsManaged", 0), "RCS chooses the AMR", "admin");

        Assert.True(Live(h).IsRcsManaged); Assert.Equal(0, Live(h).MaxInFlightTasks);                  // used at once, no restart
        Assert.False(h.Services.GetRequiredService<DispatchModeState>().RestartPending);
        Assert.Equal("RcsManaged", h.Services.GetRequiredService<DispatchModeState>().EffectiveMode);
        var audit = await h.Db(db => db.AuditLog.SingleAsync(a => a.Action == "RUNTIME_SETTINGS_SAVE" && a.TargetId == "Dispatch"));
        Assert.Equal("admin", audit.Actor); Assert.Contains("RCS chooses the AMR", audit.Detail);
        Assert.Equal("RcsManaged", (await Settings(h).GetAsync()).Dispatch!.Values.Mode);

        await h.RestartAsync();
        await Settings(h).EnsureLoadedAsync();
        Assert.True(Live(h).IsRcsManaged);

        await Settings(h).SaveDispatchAsync(new DispatchSettings("RcsManaged", 3), "limit", "admin");   // the limit alone needs no guard
        Assert.Equal(3, Live(h).MaxInFlightTasks);
    }

    [Fact]
    public async Task The_switch_is_refused_while_the_old_mode_still_has_active_work_and_changes_nothing()
    {
        await using var h = await Harness.CreateAsync(fixture);
        await h.SeedStandardAsync(bufferCapacity: 10, stationCapacity: 1);
        await h.StockAsync("F1", RackKind.Full, 3);
        await h.CreateTaskAsync("BP05", "F5", "m3");                                                   // an active Legacy task

        var ex = await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveDispatchAsync(new DispatchSettings("RcsManaged", 0), "try", "admin"));

        Assert.Equal("DISPATCH_MODE_CHANGE_REFUSED", ex.Code);
        Assert.False(Live(h).IsRcsManaged);
        Assert.Equal(0, await h.Db(db => db.RuntimeSettings.CountAsync(r => r.Kind == "Dispatch")));
    }

    [Fact]
    public async Task Invalid_values_and_a_missing_reason_are_refused()
    {
        await using var h = await Harness.CreateAsync(fixture);
        Assert.Equal("SETTINGS_INVALID", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveDispatchAsync(new DispatchSettings("Other", 0), "x", "admin"))).Code);
        Assert.Equal("SETTINGS_INVALID", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveDispatchAsync(new DispatchSettings("Legacy", -1), "x", "admin"))).Code);
        Assert.Equal("REASON_REQUIRED", (await Assert.ThrowsAsync<AppException>(() => Settings(h).SaveDispatchAsync(new DispatchSettings("Legacy", 0), " ", "admin"))).Code);
        Assert.Equal(0, await h.Db(db => db.RuntimeSettings.CountAsync(r => r.Kind == "Dispatch")));
    }
}
