using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Shared;
using VeganAdda.Web.Features.Spotlight;

namespace VeganAdda.Tests;

// Its own database: the shared fixture's members all have a birthday today.
[Collection("Postgres")]
public sealed class SpotlightTests : IAsyncLifetime
{
    private readonly DatabaseFixture f = new();
    public Task InitializeAsync() => f.InitializeAsync();
    public Task DisposeAsync() => f.DisposeAsync();
    private static readonly BirthdayWishInput Classic = new("classic");
    // Members default to Pune; birthdays follow that local calendar.
    private static DateOnly Today(string country = "India", string state = "Maharashtra", string city = "Pune")
        => TimeZoneCatalog.MemberToday(country, state, city, DateTimeOffset.UtcNow);

    private async Task<Guid> Member(string name, bool birthday = false, bool exactDay = true, bool featured = false, bool pub = true,
        (string Country, string State, string City)? place = null, DateOnly? birthDate = null)
    {
        var id = await f.Member(pub);
        await using var db = f.Db();
        var p = (await db.Profiles.FindAsync(id))!;
        p.Name = name;
        if (place is { } at) { p.Country = at.Country; p.State = at.State; p.City = at.City; }
        var today = Today(p.Country, p.State, p.City);
        p.BirthDate = birthDate ?? (birthday ? today.AddYears(-30) : today.AddYears(-30).AddDays(today.Day > 15 ? -10 : 10));
        p.HasExactBirthDate = exactDay;
        p.Featured = featured;
        (await db.Accounts.FindAsync(id))!.Name = name;
        await db.SaveChangesAsync();
        return id;
    }

    private Task<Spotlight> Get(Guid? viewer) => f.Feature<SpotlightService, Spotlight>(viewer, s => s.GetSpotlight());
    private Task<Ok> Wish(Guid? viewer, Guid person, BirthdayWishInput? input = null)
        => f.Feature<SpotlightService, Ok>(viewer, s => s.WishBirthday(person, input ?? Classic));

    [Fact]
    public void Member_dates_follow_their_city_then_country_then_utc()
    {
        var now = new DateTimeOffset(2026, 12, 18, 20, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 19), TimeZoneCatalog.MemberToday("India", "Maharashtra", "Pune", now));
        Assert.Equal(new DateOnly(2026, 12, 18), TimeZoneCatalog.MemberToday("United States", "California", "Los Angeles", now));
        // An unlisted city in a single-zone country uses the country's zone.
        Assert.Equal(new DateOnly(2026, 12, 19), TimeZoneCatalog.MemberToday("India", "Maharashtra", "Unlisted town", now));
        Assert.Equal(new DateOnly(2026, 12, 18), TimeZoneCatalog.MemberToday("Nowhere", "", "", now));
    }

    [Fact]
    public async Task Birthdays_follow_each_members_local_date()
    {
        var viewer = await Member("Viewer");
        var la = ("United States", "California", "Los Angeles");
        var laBirthday = await Member("LA Birthday", place: la, birthDate: Today(la.Item1, la.Item2, la.Item3).AddYears(-30));
        var puneBirthday = await Member("Pune Birthday", birthday: true);
        var puneYesterday = await Member("Pune Yesterday", birthDate: Today().AddDays(-1).AddYears(-30));
        var ids = (await Get(viewer)).Items.Select(i => i.Person.Id).ToList();
        Assert.Contains(laBirthday, ids);
        Assert.Contains(puneBirthday, ids);
        Assert.DoesNotContain(puneYesterday, ids);
        Assert.True((await f.Feature<VeganAdda.Web.Features.Profiles.ProfilesService, Person>(viewer, s => s.GetPerson(laBirthday))).IsBirthday);
    }

    [Fact]
    public async Task Nothing_is_spotlighted_on_an_ordinary_day()
    {
        var viewer = await Member("Viewer");
        await Member("Someone else");
        Assert.Empty((await Get(viewer)).Items);
        Assert.Empty((await Get(null)).Items);
    }

    [Fact]
    public async Task Birthdays_come_first_then_featured_public_profiles()
    {
        var viewer = await Member("Viewer");
        var birthday = await Member("Zara Birthday", birthday: true);
        var both = await Member("Bea Both", birthday: true, featured: true);
        var featured = await Member("Ana Featured", featured: true);
        var privateFeatured = await Member("Private Featured", featured: true, pub: false);
        var monthOnly = await Member("Month Only", birthday: true, exactDay: false);

        var items = (await Get(viewer)).Items;
        Assert.Equal([both, birthday, featured], items.Select(i => i.Person.Id));
        Assert.Equal([SpotlightReasons.Birthday, SpotlightReasons.Birthday, SpotlightReasons.Featured], items.Select(i => i.Reason));
        Assert.All(items, i => Assert.False(i.Wished));
        Assert.DoesNotContain(items, i => i.Person.Id == privateFeatured || i.Person.Id == monthOnly);
        // Visitors see only public profiles, with the usual teaser projection.
        var visitor = (await Get(null)).Items;
        Assert.Equal([both, birthday, featured], visitor.Select(i => i.Person.Id));
        Assert.Equal("Zara", visitor.Single(i => i.Person.Id == birthday).Person.Name);
    }

    [Fact]
    public async Task Members_see_their_own_birthday_and_blocked_members_are_hidden()
    {
        var viewer = await Member("Viewer", birthday: true);
        var blocked = await Member("Blocked", birthday: true);
        await using (var db = f.Db()) { db.Blocks.Add(new Block { Owner = blocked, Subject = viewer }); await db.SaveChangesAsync(); }
        var item = Assert.Single((await Get(viewer)).Items);
        Assert.Equal(viewer, item.Person.Id);
        Assert.Equal("self", item.Person.Relationship);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => Wish(viewer, blocked))).Status);
    }

    [Fact]
    public async Task A_member_can_wish_anyone_on_their_birthday_once_with_a_chosen_greeting()
    {
        var sender = await Member("Sam Sender");
        var recipient = await Member("Riya Recipient", birthday: true);
        await Wish(sender, recipient, new("cake"));
        await Wish(sender, recipient, new("smiles"));

        await using (var db = f.Db())
        {
            var notice = Assert.Single(await db.Notifications.Where(n => n.UserId == recipient).ToListAsync());
            Assert.Equal(SpotlightService.WishNoticeKind, notice.Kind);
            Assert.Equal($"Sam Sender wished you: “{BirthdayGreetings.Find("cake")!.Text}”", notice.Text);
            Assert.Equal(PublicLinks.Person(sender), notice.Url);
            var wish = Assert.Single(await db.BirthdayWishes.Where(w => w.RecipientId == recipient).ToListAsync());
            Assert.Equal(("cake", Today().Year), (wish.Greeting, wish.Year));
            Assert.False(await db.Relationships.AnyAsync(r => r.A == sender || r.B == sender));
        }
        Assert.Equal("cake", Assert.Single((await Get(sender)).Items).Wish);
        Assert.False(Assert.Single((await Get(recipient)).Items).Wished);
    }

    [Fact]
    public async Task Wishes_need_a_listed_greeting_a_signed_in_member_another_person_and_their_birthday()
    {
        var sender = await Member("Sender", birthday: true);
        var ordinary = await Member("Ordinary");
        var monthOnly = await Member("Month Only", birthday: true, exactDay: false);
        var recipient = await Member("Recipient", birthday: true);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => Wish(sender, recipient, new("Hey, call me")))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => Wish(sender, ordinary))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => Wish(sender, monthOnly))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => Wish(sender, sender))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => Wish(sender, Guid.NewGuid()))).Status);
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => Wish(null, recipient))).Status);
        await using var db = f.Db();
        Assert.False(await db.Notifications.AnyAsync(n => n.Kind == SpotlightService.WishNoticeKind));
    }

    [Fact]
    public async Task Wishes_are_removed_with_either_account()
    {
        var sender = await Member("Sender");
        var recipient = await Member("Recipient", birthday: true);
        await Wish(sender, recipient);
        await f.Feature<VeganAdda.Web.Features.Profiles.ProfilesService, Ok>(sender, s => s.DeleteAccount());
        await using var db = f.Db();
        Assert.False(await db.BirthdayWishes.AnyAsync());
    }

    [Fact]
    public void Greeting_ids_are_unique()
        => Assert.Equal(BirthdayGreetings.All.Count, BirthdayGreetings.All.Select(g => g.Id).Distinct().Count());
}
