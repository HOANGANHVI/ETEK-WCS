using System.Net;
using Microsoft.Extensions.DependencyInjection;
using WCS.Application.Abstractions;
using WCS.Application.Common;
using WCS.Application.RcsMaps;
using WCS.Domain.Users;
using WCS.Infrastructure.Persistence;
using WCS.Tests.Support;

namespace WCS.Tests.Integration;

/// <summary>CR-128: an Admin hides points of the WCS map (XML road points and positions only the Excel file names) and shows them again.</summary>
[Collection("Database")]
public class Cr128HideMapPointsTests(DatabaseFixture fixture)
{
    private static string Map(string x3) => "<MapCfg><MapID>M1</MapID><MapName>N</MapName><MapQRCode>CC</MapQRCode>"
        + "<PointInfo><id>1</id><xpos>1</xpos><ypos>1</ypos></PointInfo><PointInfo><id>2</id><xpos>2</xpos><ypos>1</ypos></PointInfo>"
        + $"<PointInfo><id>3</id><xpos>{x3}</xpos><ypos>1</ypos></PointInfo></MapCfg>";

    /// <summary>Row 1 matches point 1; 9000CC9000 and 8000CC8000 are positions without a road point.</summary>
    private sealed class FakeExcel : IMapDataReader
    {
        public IReadOnlyList<MapSheet> Read(byte[] content) =>
        [
            new MapSheet("Sheet1", [
                ["Map Data ID", "Call code", "Data type"],
                ["1000CC1000", "P1", "Working point"],
                ["9000CC9000", "X9", "Working point"],
                ["8000CC8000", "X8", "Working point"],
            ]),
        ];
    }

    private static Task<T> Maps<T>(RoutingKit kit, Func<RcsMapService, Task<T>> call) => kit.With(sp => call(new RcsMapService(sp.GetRequiredService<IUnitOfWork>(),
        sp.GetRequiredService<IRcsMapRepository>(), sp.GetRequiredService<ILocationRepository>(), sp.GetRequiredService<IClock>(), new FakeExcel())));

    private static RcsMapFiles Files(string x3) => new("m.xml", Map(x3), "d.xlsx", Convert.ToBase64String([1, 2, 3]));

    [Fact]
    public async Task An_Admin_hides_road_and_Excel_points_a_linked_point_is_refused_and_everything_is_shown_again()
    {
        await using var kit = await RoutingKit.CreateAsync(fixture);
        var sha = (await Maps(kit, s => s.ImportAsync(Files("3"), "t"))).Info.Sha256;
        await Maps(kit, s => s.SetPointAsync(1, new(sha, null, "A1"), "t"));                              // point 1 stands for location A1

        var r = await Maps(kit, s => s.HideAsync(new(sha, [1, 2, 3, 99], ["9000CC9000", "8000CC8000", "1000CC1000", "nope"]), "admin"));
        Assert.Equal(4, r.Hidden);                                                                         // points 2, 3 and both Excel-only positions
        Assert.Equal([("Point", "1", "LINKED", "A1"), ("Point", "99", "NOT_FOUND", null), ("Data", "1000CC1000", "HAS_ROAD", null), ("Data", "nope", "NOT_FOUND", null)],
            r.Refused.Select(x => (x.Kind, x.Key, x.Reason, x.LocationCode)));
        Assert.Equal([("Data", "8000CC8000"), ("Data", "9000CC9000"), ("Point", "2"), ("Point", "3")], r.HiddenPoints.Select(h => (h.Kind, h.Key)));
        Assert.All(r.HiddenPoints, h => Assert.True(h.Current));
        Assert.Equal("X9", r.HiddenPoints.Single(h => h.Key == "9000CC9000").Label);
        Assert.Equal((9000d, 9000d), r.HiddenPoints.Single(h => h.Key == "9000CC9000") is var d ? (d.X, d.Y) : default);

        Assert.Equal(0, (await Maps(kit, s => s.HideAsync(new(sha, [2], ["9000CC9000"]), "admin"))).Hidden);   // hiding again changes nothing
        Assert.Equal("RCS_MAP_CHANGED", (await Assert.ThrowsAsync<AppException>(() => Maps(kit, s => s.HideAsync(new("old", [2], null), "admin")))).Code);
        Assert.Equal("RCS_MAP_HIDE_EMPTY", (await Assert.ThrowsAsync<AppException>(() => Maps(kit, s => s.HideAsync(new(sha, [], [" "]), "admin")))).Code);

        // a new import of the same map keeps the list; point 3 moved, so it is kept but no longer current
        await Maps(kit, s => s.ImportAsync(Files("5"), "t"));
        var view = (await Maps(kit, s => s.GetAsync()))!;
        Assert.Equal([("Point", "2", true), ("Point", "3", false)], view.Hidden!.Where(h => h.Kind == "Point").Select(h => (h.Kind, h.Key, h.Current)));
        Assert.All(view.Geometry.Points, p => Assert.Contains(p.Id, new long[] { 1, 2, 3 }));                  // the imported map itself is unchanged

        var one = await Maps(kit, s => s.ShowAsync(new([new("Point", "2")], false)));
        Assert.Equal(1, one.Shown);
        Assert.DoesNotContain(one.HiddenPoints, h => h.Key == "2");
        var all = await Maps(kit, s => s.ShowAsync(new(null, true)));
        Assert.Equal(3, all.Shown);
        Assert.Empty(all.HiddenPoints);
    }

    [Fact]
    public async Task Only_an_Admin_hides_or_shows_points()
    {
        await using var f = new DbApiFactory(fixture);
        using (var scope = f.Services.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<WcsDbContext>();
            ctx.Users.Add(TestUsers.Make("admin1", UserRole.Admin)); ctx.Users.Add(TestUsers.Make("op1", UserRole.Operator));
            await ctx.SaveChangesAsync();
        }
        var admin = f.CreateClient().WithClientHeader(); Assert.Equal(200, await admin.LoginAsync("admin1"));
        var op = f.CreateClient().WithClientHeader(); Assert.Equal(200, await op.LoginAsync("op1"));
        Assert.Equal((int)HttpStatusCode.Forbidden, (await op.SendJsonAsync(HttpMethod.Post, "/api/config/rcs-map/hidden", new { mapSha256 = "x", pointIds = new[] { 1 } })).Status);
        Assert.Equal((int)HttpStatusCode.Forbidden, (await op.SendJsonAsync(HttpMethod.Post, "/api/config/rcs-map/hidden/show", new { all = true })).Status);
        // the Admin passes the permission check: no map, or another map file than "x"
        Assert.Contains((await admin.SendJsonAsync(HttpMethod.Post, "/api/config/rcs-map/hidden", new { mapSha256 = "x", pointIds = new[] { 1 } })).Status, new[] { 404, 409 });
    }
}
