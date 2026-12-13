using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Services;
using WCS.Domain.Common;
using WCS.Domain.Inventory;
using WCS.Domain.Locations;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-159 – the rack list the stock screens draw. WCS keeps a record for every rack a PLC station asked to take away (hundreds in a few days); the list is oldest-first and limited, so the racks that
/// stand at a location (the newest ones) fell out of it and the location showed "has a rack" with nothing to add or remove. <c>placed</c> lists only the racks at a location.
/// </summary>
[Collection("Database")]
public class Cr159PlacedRacksTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Placed_racks_are_listed_even_when_more_old_unplaced_racks_than_the_limit_exist()
    {
        await using var h = await Harness.CreateAsync(fixture);
        var now = h.Clock.UtcNow;
        Guid locationId = default; Guid placedId = default;
        await h.Db(async db =>
        {
            var loc = new Location("T159", "T159", LocationType.Buffer, 1, AllowedRackKind.Any, false, now);
            db.Locations.Add(loc); locationId = loc.Id;
            for (var i = 0; i < 520; i++) db.Racks.Add(new Rack(RackStatus.Empty, null, null, null, now.AddMinutes(-1000 + i)));   // old history, no location
            var placed = new Rack(RackStatus.Full, locationId, null, null, now);                                                      // the newest rack, standing at the location
            db.Racks.Add(placed); placedId = placed.Id;
            await db.SaveChangesAsync();
            return 0;
        });

        var plain = await h.Scoped(sp => sp.GetRequiredService<WcsQueries>().ListRacksAsync(null, null, 500));
        Assert.DoesNotContain(plain, r => r.Id == placedId);                                   // what the screens used to get: the placed rack was cut off

        var placedList = await h.Scoped(sp => sp.GetRequiredService<WcsQueries>().ListRacksAsync(null, null, 1000, default, placedOnly: true));
        Assert.Contains(placedList, r => r.Id == placedId);
        Assert.Equal(placedId, placedList[0].Id);                                              // newest first: a limit drops the oldest placed racks, never the one just placed
        Assert.All(placedList, r => Assert.NotNull(r.CurrentLocationId));
        Assert.DoesNotContain(placedList, r => r.CurrentLocationId is null);
    }
}
