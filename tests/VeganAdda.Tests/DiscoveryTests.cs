using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;

namespace VeganAdda.Tests;

[Collection("Postgres")]
public class DiscoveryTests(DatabaseFixture f)
{
    private readonly string marker = Guid.NewGuid().ToString("N");
    private Task<object> Search(Guid? viewer, DiscoveryInput input) { input.Search = marker; return f.Call(viewer, "people/search", input, "POST"); }
    private async Task<Guid> Located(string country, string state, string city, double? latitude = null, double? longitude = null, int? age = null)
    {
        var id = await f.Member();
        await using var db = f.Db(); var p = (await db.Profiles.FindAsync(id))!;
        p.Country = country; p.State = state; p.City = city; p.Latitude = latitude; p.Longitude = longitude; p.HasPreciseLocation = latitude.HasValue && longitude.HasValue; p.Bio = marker;
        if (age.HasValue) p.BirthDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-age.Value);
        await db.SaveChangesAsync(); return id;
    }

    [Fact]
    public async Task Age_and_distance_sort_before_paging_in_both_directions()
    {
        var viewer = await f.Member();
        var ids = new List<Guid>();
        for (var i = 0; i < 15; i++) ids.Add(await Located("Test", "Test", "Test", 0, i, 20 + i));
        await using (var db = f.Db())
        {
            for (var i = 0; i < ids.Count; i++) (await db.Profiles.FindAsync(ids[i]))!.Name = $"Member {i:D2}";
            await db.SaveChangesAsync();
        }
        foreach (var sort in new[] { DiscoverySort.Name, DiscoverySort.NameDescending, DiscoverySort.Age, DiscoverySort.AgeDescending, DiscoverySort.Distance, DiscoverySort.DistanceDescending })
        {
            var input = new DiscoveryInput { Sort = sort };
            if (DiscoverySort.IsDistance(sort)) { input.Latitude = 0; input.Longitude = 0; }
            var first = Assert.IsType<Page<Person>>(await Search(viewer, input));
            input.Page = 2;
            var second = Assert.IsType<Page<Person>>(await Search(viewer, input));
            var expected = sort is DiscoverySort.NameDescending or DiscoverySort.AgeDescending or DiscoverySort.DistanceDescending ? ids.AsEnumerable().Reverse() : ids;
            Assert.Equal(expected, first.Items.Concat(second.Items).Select(p => p.Id));
            Assert.Equal(15, first.Total); Assert.Equal(3, second.Items.Count);
        }
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => Search(viewer, new() { Sort = DiscoverySort.Distance }))).Status);
    }
    [Fact]
    public async Task Random_sort_is_stable_per_seed_across_pages_and_varies_by_seed()
    {
        var viewer = await f.Member();
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 15; i++) ids.Add(await Located("Test", "Test", "Test"));
        async Task<List<Guid>> All(int seed)
        {
            var first = Assert.IsType<Page<Person>>(await Search(viewer, new() { Sort = DiscoverySort.Random, Seed = seed }));
            var second = Assert.IsType<Page<Person>>(await Search(viewer, new() { Sort = DiscoverySort.Random, Seed = seed, Page = 2 }));
            Assert.Equal(15, first.Total);
            return first.Items.Concat(second.Items).Select(p => p.Id).ToList();
        }
        var a = await All(17);
        Assert.Equal(15, a.Count); Assert.True(ids.SetEquals(a));
        Assert.Equal(a, await All(17));
        var orders = new List<List<Guid>>();
        for (var seed = 1; seed <= 5; seed++) orders.Add(await All(seed));
        Assert.Contains(orders, order => !order.SequenceEqual(a));
    }
    [Fact]
    public async Task Connection_views_filter_before_paging_and_preserve_pending_requests_and_blocks()
    {
        var viewer = await f.Member();
        var accepted = new List<Guid>();
        for (var i = 0; i < 14; i++) accepted.Add(await Located("India", "Maharashtra", "Pune", 0, 0));
        var pending = await Located("India", "Maharashtra", "Pune", 0, 0);
        var stranger = await Located("India", "Maharashtra", "Pune", 0, 0);
        var removed = await Located("India", "Maharashtra", "Pune", 0, 0);
        await using (var db = f.Db())
        {
            foreach (var (peer, i) in accepted.Select((id, i) => (id, i)))
                db.Relationships.Add(new() { Key = VeganAdda.Web.Services.CommunityService.Pair(viewer, peer),
                    A = i % 2 == 0 ? viewer : peer, B = i % 2 == 0 ? peer : viewer, State = "accepted", RequestedBy = viewer });
            db.Relationships.Add(new() { Key = VeganAdda.Web.Services.CommunityService.Pair(viewer, pending), A = viewer, B = pending, State = "pending", RequestedBy = viewer });
            db.Relationships.Add(new() { Key = VeganAdda.Web.Services.CommunityService.Pair(viewer, removed), A = viewer, B = removed, State = "removed", RequestedBy = viewer });
            db.Blocks.Add(new() { Owner = accepted[0], Subject = viewer });
            await db.SaveChangesAsync();
        }
        var newPeople = Assert.IsType<Page<Person>>(await Search(viewer, new()));
        Assert.Equal(3, newPeople.Total);
        Assert.Equal(new[] { pending, stranger, removed }.Order(), newPeople.Items.Select(p => p.Id).Order());
        var first = Assert.IsType<Page<Person>>(await f.Call(viewer, $"people?connectionsOnly=true&search={marker}"));
        var second = Assert.IsType<Page<Person>>(await Search(viewer, new() { ConnectionsOnly = true, Page = 2, Latitude = 0, Longitude = 0, RadiusKm = 1 }));
        Assert.Equal(13, first.Total); Assert.Equal(13, second.Total);
        Assert.Equal(12, first.Items.Count); Assert.Single(second.Items);
        Assert.Equal(accepted.Skip(1).Order(), first.Items.Concat(second.Items).Select(p => p.Id).Order());
        Assert.All(first.Items, p => Assert.Equal("connected", p.Relationship));
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => f.Call(null, "people?connectionsOnly=true"))).Status);
    }

    [Fact]
    public async Task Location_filters_are_optional_scoped_and_case_insensitive()
    {
        var city = "City-" + Guid.NewGuid().ToString("N");
        var first = await Located("India", "Region A", city);
        var second = await Located("Canada", "Region A", city);
        var third = await Located("India", "Region B", city);
        var viewer = await f.Member();
        var all = Assert.IsType<Page<Person>>(await Search(viewer, new() { City = city.ToLowerInvariant() }));
        Assert.Equal(3, all.Total);
        var country = Assert.IsType<Page<Person>>(await Search(viewer, new() { Country = "india", City = city }));
        Assert.Equal(2, country.Total);
        var scoped = Assert.IsType<Page<Person>>(await Search(viewer, new() { Country = "India", State = "region a", City = city }));
        Assert.Equal(first, Assert.Single(scoped.Items).Id);
        var stateOnly = Assert.IsType<Page<Person>>(await Search(viewer, new() { State = "Region B", City = city }));
        Assert.Equal(third, Assert.Single(stateOnly.Items).Id);
        Assert.DoesNotContain(country.Items, p => p.Id == second);
    }

    [Fact]
    public async Task Radius_filters_before_pagination_excludes_missing_coordinates_and_never_updates_profile()
    {
        var viewer = await Located("India", "Maharashtra", "Pune", 19, 74);
        var inside = await Located("India", "Maharashtra", "Pune", 18.52, 73.85);
        var outside = await Located("India", "Maharashtra", "Mumbai", 19.07, 72.87);
        var unknown = await Located("India", "Maharashtra", "Pune");
        var page = Assert.IsType<Page<Person>>(await Search(viewer, new() { Latitude = 18.52, Longitude = 73.85, RadiusKm = 25 }));
        Assert.Contains(page.Items, p => p.Id == inside); Assert.DoesNotContain(page.Items, p => p.Id == outside || p.Id == unknown);
        Assert.Equal(page.Items.Count, page.Total);
        var json = JsonSerializer.Serialize(page, Wire.Json);
        Assert.DoesNotContain("latitude", json, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("longitude", json, StringComparison.OrdinalIgnoreCase);
        var own = Assert.IsType<ProfileInput>(await f.Call(viewer, "profile"));
        Assert.Equal(19d, own.Latitude); Assert.Equal(74d, own.Longitude); Assert.Equal("Pune", own.City);
    }

    [Theory]
    [InlineData(0, 179.95, 0, -179.95, 20)]
    [InlineData(89.99, 0, 89.99, 180, 5)]
    [InlineData(0, 0, 0, 0, 1)]
    public async Task Radius_handles_antimeridian_poles_and_zero_coordinates(double lat, double lon, double targetLat, double targetLon, int radius)
    {
        var viewer = await f.Member();
        var target = await Located("Test", "Test", "Test", targetLat, targetLon);
        var page = Assert.IsType<Page<Person>>(await Search(viewer, new() { Latitude = lat, Longitude = lon, RadiusKm = radius }));
        Assert.Contains(page.Items, p => p.Id == target);
    }

    [Fact]
    public async Task Radius_preserves_blocks_visibility_vegan_filters_and_mutual_dating()
    {
        var viewer = await f.Member(dating: true);
        var blocked = await Located("Test", "Test", "Test", 0, 0);
        var nonvegan = await Located("Test", "Test", "Test", 0, 0);
        var unapproved = await Located("Test", "Test", "Test", 0, 0);
        var dater = await Located("Test", "Test", "Test", 0, 0);
        await using (var db = f.Db())
        {
            db.Blocks.Add(new() { Owner = blocked, Subject = viewer });
            (await db.Profiles.FindAsync(nonvegan))!.IsVegan = false;
            (await db.Profiles.FindAsync(unapproved))!.VeganVerified = false;
            (await db.Profiles.FindAsync(dater))!.LookingFor = ["Dating"];
            await db.SaveChangesAsync();
        }
        var input = new DiscoveryInput { Latitude = 0, Longitude = 0, RadiusKm = 1 };
        var page = Assert.IsType<Page<Person>>(await Search(viewer, input));
        Assert.DoesNotContain(page.Items, p => p.Id == blocked || p.Id == nonvegan);
        Assert.Contains(page.Items, p => p.Id == unapproved && !p.VeganVerified);
        input.VerifiedVegansOnly = true;
        Assert.DoesNotContain(Assert.IsType<Page<Person>>(await Search(viewer, input)).Items, p => p.Id == unapproved);
        input.VerifiedVegansOnly = false;
        input.IncludeNonVegan = true;
        Assert.Contains(Assert.IsType<Page<Person>>(await Search(viewer, input)).Items, p => p.Id == nonvegan);
        input.Intent = "Dating";
        Assert.Equal(dater, Assert.Single(Assert.IsType<Page<Person>>(await Search(viewer, input)).Items).Id);
        var ordinary = await f.Member();
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => Search(ordinary, input))).Status);
    }

    [Theory]
    [InlineData(null, 0d, 25)]
    [InlineData(0d, null, 25)]
    [InlineData(91d, 0d, 25)]
    [InlineData(0d, 181d, 25)]
    [InlineData(0d, 0d, null)]
    [InlineData(0d, 0d, 0)]
    [InlineData(0d, 0d, 501)]
    public async Task Invalid_nearby_search_is_rejected(double? lat, double? lon, int? radius)
    {
        var viewer = await f.Member();
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => Search(viewer, new() { Latitude = lat, Longitude = lon, RadiusKm = radius }))).Status);
    }

    [Fact]
    public async Task Age_range_uses_birthdays_excludes_unknown_age_and_keeps_birth_date_private()
    {
        var viewer = await f.Member(); var city = Guid.NewGuid().ToString();
        var lower = await Located("Test", "Test", city, age: 25);
        var upper = await Located("Test", "Test", city, age: 30);
        var unknown = await Located("Test", "Test", city);
        await using (var db = f.Db()) { (await db.Profiles.FindAsync(unknown))!.BirthDate = null; await db.SaveChangesAsync(); }
        var older = await Located("Test", "Test", city, age: 31);
        var birthdayTomorrow = await Located("Test", "Test", city, age: 25);
        await using (var db = f.Db()) { (await db.Profiles.FindAsync(birthdayTomorrow))!.BirthDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-25).AddDays(1); await db.SaveChangesAsync(); }
        var input = new DiscoveryInput { City = city, MinAge = 25, MaxAge = 30 };
        var result = Assert.IsType<Page<Person>>(await Search(viewer, input));
        Assert.Equal(2, result.Total); Assert.Contains(result.Items, p => p.Id == lower && p.Age == 25); Assert.Contains(result.Items, p => p.Id == upper && p.Age == 30);
        Assert.DoesNotContain(result.Items, p => p.Id == unknown || p.Id == older || p.Id == birthdayTomorrow);
        Assert.DoesNotContain("birthDate", JsonSerializer.Serialize(result, Wire.Json), StringComparison.OrdinalIgnoreCase);
        input.MinAge = 30; input.MaxAge = 25;
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => Search(viewer, input))).Status);
        input.MinAge = 17; input.MaxAge = null;
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => Search(viewer, input))).Status);
    }

    [Fact]
    public async Task Nearby_and_age_filters_require_sign_in()
    {
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => Search(null, new() { Latitude = 0, Longitude = 0, RadiusKm = 25 }))).Status);
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => Search(null, new() { MinAge = 18 }))).Status);
    }

    [Fact]
    public async Task Radius_and_age_apply_before_counting_and_pagination()
    {
        var viewer = await f.Member();
        for (var i = 0; i < 15; i++) await Located("Test", "Test", "Test", 0, 0, 28);
        await Located("Test", "Test", "Test", 5, 5, 28);
        await Located("Test", "Test", "Test", 0, 0, 50);
        var input = new DiscoveryInput { Latitude = 0, Longitude = 0, RadiusKm = 5, MinAge = 25, MaxAge = 30 };
        var first = Assert.IsType<Page<Person>>(await Search(viewer, input));
        input.Page = 2;
        var second = Assert.IsType<Page<Person>>(await Search(viewer, input));
        Assert.Equal(15, first.Total); Assert.Equal(15, second.Total);
        Assert.Equal(12, first.Items.Count); Assert.Equal(3, second.Items.Count);
        Assert.Empty(first.Items.Select(p => p.Id).Intersect(second.Items.Select(p => p.Id)));
    }

    [Fact]
    public async Task Birth_month_and_year_are_required_and_reject_underage_values()
    {
        var id = await f.Member(); var input = Assert.IsType<ProfileInput>(await f.Call(id, "profile"));
        input.BirthYear = null;
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => f.Call(id, "profile", input, "POST"))).Status);
        input.BirthYear = DateTime.UtcNow.Year - 17;
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => f.Call(id, "profile", input, "POST"))).Status);
        input.BirthYear = DateTime.UtcNow.Year - 28; input.BirthMonth = 1; input.BirthDay = null;
        await f.Call(id, "profile", input, "POST");
        var saved = Assert.IsType<ProfileInput>(await f.Call(id, "profile"));
        Assert.Equal(input.BirthYear, saved.BirthYear); Assert.Equal(1, saved.BirthMonth); Assert.Null(saved.BirthDay);
    }
}
