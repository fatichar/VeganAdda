using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Events;
using VeganAdda.Web.Features.Forum;
using VeganAdda.Web.Features.Profiles;

namespace VeganAdda.Tests;

[Collection("Postgres")]
public class PublicLinkTests(DatabaseFixture database)
{
    [Fact]
    public async Task Short_keys_find_members_events_and_discussions_only_where_the_viewer_could_already()
    {
        var viewer = await database.Member();
        var member = await database.Member();
        var key = PublicLinks.Key(member);
        Assert.Equal(member, (await database.Feature<ProfilesService, Person>(viewer, s => s.GetPerson(key))).Id);
        Assert.Equal(member, (await database.Feature<ProfilesService, Person>(viewer, s => s.GetPerson(PublicLinks.Person(member)[8..]))).Id);
        await Fails(401, () => database.Feature<ProfilesService, Person>(null, s => s.GetPerson(key)));
        await Fails(404, () => database.Feature<ProfilesService, Person>(viewer, s => s.GetPerson("000000000000")));
        await Fails(404, () => database.Feature<ProfilesService, Person>(viewer, s => s.GetPerson("not-a-key")));
        await using (var db = database.Db())
        {
            db.Blocks.Add(new() { Owner = member, Subject = viewer });
            await db.SaveChangesAsync();
        }
        await Fails(404, () => database.Feature<ProfilesService, Person>(viewer, s => s.GetPerson(key)));

        Guid published, draft;
        await using (var db = database.Db())
        {
            var shown = new Gathering { Title = "Potluck", City = "Pune", Published = true, Start = DateTimeOffset.UtcNow.AddDays(2) };
            var hidden = new Gathering { Title = "Draft", City = "Pune", Start = DateTimeOffset.UtcNow.AddDays(2) };
            db.Events.AddRange(shown, hidden);
            await db.SaveChangesAsync();
            (published, draft) = (shown.Id, hidden.Id);
        }
        var link = PublicLinks.Event(published, "Potluck");
        Assert.Equal($"/events/potluck-{PublicLinks.Key(published)}", link);
        Assert.Equal(published, (await database.Feature<EventsService, EventCard>(null, s => s.GetEvent(link["/events/".Length..]))).Id);
        await Fails(404, () => database.Feature<EventsService, EventCard>(null, s => s.GetEvent(PublicLinks.Key(draft))));

        var discussion = Guid.NewGuid();
        await database.Feature<ForumService, Ok>(member, s => s.SaveTopic(discussion, new("Tofu", "", "", false), true));
        Assert.Equal(discussion, (await database.Feature<ForumService, ForumDiscussion>(null, s => s.GetDiscussion(PublicLinks.Key(discussion), 1))).Topic.Id);
        // Blocking hides the discussion by key exactly as it does by id.
        await Fails(404, () => database.Feature<ForumService, ForumDiscussion>(viewer, s => s.GetDiscussion(PublicLinks.Key(discussion), 1)));
    }

    [Fact]
    public async Task Two_rows_can_never_share_a_short_key()
    {
        var member = await database.Member();
        var clash = Guid.Parse(Guid.NewGuid().ToString("D")[..24] + PublicLinks.Key(member));
        await using var db = database.Db();
        db.Accounts.Add(new() { Id = clash, Subject = Guid.NewGuid().ToString(), Name = "Clash" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    private static async Task Fails(int status, Func<Task> action) =>
        Assert.Equal(status, (await Assert.ThrowsAsync<ApiException>(action)).Status);
}
