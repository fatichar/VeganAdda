using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Spotlight;

namespace VeganAdda.Tests;

// Its own database: the shared fixture's members all have a birthday today.
[Collection("Postgres")]
public sealed class SpotlightTests : IAsyncLifetime
{
    private readonly DatabaseFixture f = new();
    public Task InitializeAsync() => f.InitializeAsync();
    public Task DisposeAsync() => f.DisposeAsync();
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<Guid> Member(string name, bool birthday = false, bool exactDay = true, bool featured = false, bool pub = true)
    {
        var id = await f.Member(pub);
        await using var db = f.Db();
        var p = (await db.Profiles.FindAsync(id))!;
        p.Name = name;
        p.BirthDate = birthday ? Today.AddYears(-30) : Today.AddYears(-30).AddDays(Today.Day > 15 ? -10 : 10);
        p.HasExactBirthDate = exactDay;
        p.Featured = featured;
        (await db.Accounts.FindAsync(id))!.Name = name;
        await db.SaveChangesAsync();
        return id;
    }

    private Task<Spotlight> Get(Guid? viewer) => f.Feature<SpotlightService, Spotlight>(viewer, s => s.GetSpotlight());
    private Task<Ok> Wish(Guid? viewer, Guid person) => f.Feature<SpotlightService, Ok>(viewer, s => s.WishBirthday(person));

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
    public async Task A_member_can_wish_anyone_on_their_birthday_once_without_connecting()
    {
        var sender = await Member("Sam Sender");
        var recipient = await Member("Riya Recipient", birthday: true);
        await Wish(sender, recipient);
        await Wish(sender, recipient);

        await using (var db = f.Db())
        {
            var notice = Assert.Single(await db.Notifications.Where(n => n.UserId == recipient).ToListAsync());
            Assert.Equal(SpotlightService.WishNoticeKind, notice.Kind);
            Assert.Equal("Sam Sender wished you a happy birthday!", notice.Text);
            Assert.Equal(PublicLinks.Person(sender), notice.Url);
            Assert.Equal(1, await db.BirthdayWishes.CountAsync(w => w.RecipientId == recipient && w.Year == Today.Year));
            Assert.False(await db.Relationships.AnyAsync(r => r.A == sender || r.B == sender));
        }
        Assert.True(Assert.Single((await Get(sender)).Items).Wished);
        Assert.False(Assert.Single((await Get(recipient)).Items).Wished);
    }

    [Fact]
    public async Task Wishes_need_a_signed_in_member_another_person_and_their_birthday()
    {
        var sender = await Member("Sender", birthday: true);
        var ordinary = await Member("Ordinary");
        var monthOnly = await Member("Month Only", birthday: true, exactDay: false);
        var recipient = await Member("Recipient", birthday: true);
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
}
