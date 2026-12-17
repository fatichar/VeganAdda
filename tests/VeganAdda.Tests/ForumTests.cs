using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Features.Forum;
using VeganAdda.Web.Features.Moderation;
using VeganAdda.Web.Features.Stats;

namespace VeganAdda.Tests;

[Collection("Postgres")]
public class ForumTests(DatabaseFixture database)
{
    [Fact]
    public async Task Tags_are_optional_and_suggested_by_popularity_from_visible_discussions()
    {
        var starter = await database.Member();
        var reader = await database.Member();
        var key = "z" + Guid.NewGuid().ToString("N")[..10];
        var untagged = Guid.NewGuid();
        await Call(starter, f => f.SaveTopic(untagged, new("No tags", "Body", "", false), true));
        Assert.Empty((await Call(reader, f => f.GetDiscussion(untagged, 1))).Topic.Tags);

        await Call(starter, f => f.SaveTopic(Guid.NewGuid(), new("One", "", $"{key}-rare, {key}-common", false), true));
        await Call(starter, f => f.SaveTopic(Guid.NewGuid(), new("Two", "", $"{key}-common, meal {key}", false), true));

        Assert.Equal(new[] { $"{key}-common", $"meal-{key}", $"{key}-rare" }, await Call(reader, f => f.SuggestTags(key.ToUpperInvariant())));
        Assert.Empty(await Call(reader, f => f.SuggestTags("  ")));
        await Fails(401, () => Call(null, f => f.SuggestTags(key)));

        await using var db = database.Db();
        db.Blocks.Add(new() { Owner = reader, Subject = starter });
        await db.SaveChangesAsync();
        Assert.Empty(await Call(reader, f => f.SuggestTags(key)));
    }

    [Fact]
    public async Task A_discussion_reopens_where_the_member_stopped_reading()
    {
        var starter = await database.Member();
        var reader = await database.Member();
        var id = Guid.NewGuid();
        await Call(starter, f => f.SaveTopic(id, new("Long one", "Body", "", false), true));
        var replies = Enumerable.Range(0, 18).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var (reply, number) in replies.Select((reply, number) => (reply, number)))
            await Call(starter, f => f.AddReply(id, new(reply, $"Reply {number}")));

        var first = await Call(reader, f => f.GetDiscussion(id, 0));
        Assert.Equal(1, first.Replies.PageNumber);
        Assert.Null(first.ResumeAt);

        await Call(reader, f => f.MarkRead(id, new(replies[15])));
        // Scrolling back up never moves the position backwards.
        await Call(reader, f => f.MarkRead(id, new(replies[2])));
        var resumed = await Call(reader, f => f.GetDiscussion(id, 0));
        Assert.Equal(2, resumed.Replies.PageNumber);
        Assert.Equal(replies[16], resumed.ResumeAt);
        Assert.True(resumed.ResumeIsNew);
        Assert.Null((await Call(starter, f => f.GetDiscussion(id, 0))).ResumeAt);

        await Call(reader, f => f.MarkRead(id, new(replies[17])));
        var caughtUp = await Call(reader, f => f.GetDiscussion(id, 0));
        Assert.Equal(replies[17], caughtUp.ResumeAt);
        Assert.False(caughtUp.ResumeIsNew);

        // A link to a reply opens its page, whatever was read.
        var linked = await Call(reader, f => f.GetDiscussion(id, 1, replies[16]));
        Assert.Equal(2, linked.Replies.PageNumber);
        Assert.Equal(replies[16], linked.ResumeAt);
        Assert.Null((await Call(reader, f => f.GetDiscussion(id, 1, Guid.NewGuid()))).ResumeAt);

        await Call(starter, f => f.RemovePost(id, replies[17]));
        Assert.Equal(replies[16], (await Call(reader, f => f.GetDiscussion(id, 0))).ResumeAt);
        await Call(starter, f => f.RemovePost(id, null));
        await using var db = database.Db();
        Assert.False(await db.ForumReads.AnyAsync(r => r.ThreadId == id));
    }

    [Fact]
    public async Task Discussions_are_filtered_by_category_and_sorted_by_activity_score_or_lack_of_replies()
    {
        var starter = await database.Member();
        var reader = await database.Member();
        var blocked = await database.Member();
        var tag = "c" + Guid.NewGuid().ToString("N")[..10];
        Guid older = Guid.NewGuid(), newer = Guid.NewGuid();
        await Call(starter, f => f.SaveTopic(older, new("Why vegan?", "", tag, false, Category: ForumCategories.Philosophy), true));
        await Call(starter, f => f.SaveTopic(newer, new("Dinner", "", tag, false, Category: ForumCategories.Food), true));
        async Task<Guid[]> List(string category = "", string sort = ForumSorts.Latest) =>
            (await Call(reader, f => f.ListTopics(tag, 1, category, sort))).Items.Select(t => t.Id).ToArray();

        Assert.Equal(new[] { newer, older }, await List());
        Assert.Equal(new[] { older }, await List(ForumCategories.Philosophy));
        Assert.Empty(await List(ForumCategories.Events));
        await Fails(400, () => Call(reader, f => f.ListTopics(tag, 1, "nonsense")));
        await Fails(400, () => Call(starter, f => f.SaveTopic(Guid.NewGuid(), new("Bad", "", "", false, Category: "nonsense"), true)));

        // An edit that names no category keeps the one there is.
        await Call(starter, f => f.SaveTopic(older, new("Why be vegan?", "", tag, false), false));
        Assert.Equal(ForumCategories.Philosophy, (await Call(reader, f => f.GetDiscussion(older, 1))).Topic.Category);

        await Call(reader, f => f.Vote(newer, new(null, 1)));
        await Call(blocked, f => f.AddReply(older, new(Guid.NewGuid(), "Because")));
        Assert.Equal(new[] { older, newer }, await List());
        Assert.Equal(new[] { newer, older }, await List(sort: ForumSorts.Top));
        Assert.Equal(new[] { newer }, await List(sort: ForumSorts.Unanswered));

        // A reply from someone the viewer has blocked neither moves a discussion up nor counts as an answer.
        await using var db = database.Db();
        db.Blocks.Add(new() { Owner = reader, Subject = blocked });
        await db.SaveChangesAsync();
        Assert.Equal(new[] { newer, older }, await List());
        Assert.Equal(new[] { newer, older }, await List(sort: ForumSorts.Unanswered));
    }

    [Fact]
    public async Task A_discussion_is_unread_when_someone_else_replies_after_the_member_last_read_it()
    {
        var starter = await database.Member();
        var reader = await database.Member();
        var tag = "u" + Guid.NewGuid().ToString("N")[..10];
        var id = Guid.NewGuid();
        await Call(starter, f => f.SaveTopic(id, new("Hello", "", tag, false), true));
        async Task<bool> Unread() => Assert.Single((await Call(reader, f => f.ListTopics(tag, 1))).Items).Unread;

        await Call(starter, f => f.AddReply(id, new(Guid.NewGuid(), "Before the reader arrived")));
        // Never opened, so there is nothing the reader is following.
        Assert.False(await Unread());

        await Call(reader, f => f.MarkRead(id, new(id)));
        Assert.True(await Unread());

        var latest = Guid.NewGuid();
        await Call(starter, f => f.AddReply(id, new(latest, "More")));
        await Call(reader, f => f.MarkRead(id, new(latest)));
        Assert.False(await Unread());
        // Opening the discussion again does not forget how far the reader got.
        await Call(reader, f => f.MarkRead(id, new(id)));
        Assert.False(await Unread());

        await Call(reader, f => f.AddReply(id, new(Guid.NewGuid(), "My own words")));
        Assert.False(await Unread());
        await Call(starter, f => f.AddReply(id, new(Guid.NewGuid(), "An answer")));
        Assert.True(await Unread());
    }

    [Fact]
    public async Task Posts_and_replies_can_use_their_full_length_plus_quote_links()
    {
        var member = await database.Member();
        var id = Guid.NewGuid();
        await Call(member, f => f.SaveTopic(id, new("Long", new string('a', 4000), "", false), true));
        var link = ForumQuotes.PostLink(id, id);
        var body = $"> Asha wrote ({link}):\n> Hi\n" + new string('b', ForumLimits.ReplyLength - 19);

        await Call(member, f => f.AddReply(id, new(Guid.NewGuid(), body)));

        var saved = await Call(member, f => f.GetDiscussion(id, 1));
        Assert.Equal(4000, saved.Body.Length);
        Assert.Equal(body, Assert.Single(saved.Replies.Items).Body);
        await Fails(400, () => Call(member, f => f.AddReply(id, new(Guid.NewGuid(), body + "bb"))));
    }

    [Fact]
    public async Task Tags_are_normalized_and_permissions_follow_current_verification_and_blocks()
    {
        var starter = await database.Member(pub: false);
        var reader = await database.Member();
        var verified = await database.Member();
        var id = Guid.NewGuid();
        var tag = Guid.NewGuid().ToString("N")[..12];
        var input = new ForumTopicInput("Recipes", "What are you cooking?", $"Meals and Snacks, {tag.ToUpperInvariant()}, {tag}", true);
        await using var db = database.Db();
        await db.Profiles.Where(p => p.Id == reader).ExecuteUpdateAsync(s => s.SetProperty(p => p.VeganVerified, false));
        await db.Profiles.Where(p => p.Id == starter).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Photo, "/media/starter.jpg").SetProperty(p => p.PhotoFocusX, 40).SetProperty(p => p.PhotoFocusY, 60));
        await Call(starter, f => f.SaveTopic(id, input, true));

        // The Forum is public, but a visitor can only read: this author keeps a private profile, so no photo.
        var visitorView = await Call(null, f => f.GetDiscussion(id, 1));
        Assert.Equal("Test Member", visitorView.Topic.Author.Name);
        Assert.Equal("", visitorView.Topic.Author.Photo);
        Assert.False(visitorView.CanReply);
        var listing = await Call(reader, f => f.ListTopics(tag.ToUpperInvariant(), 1));
        Assert.Equal(new[] { "meals-and-snacks", tag }, Assert.Single(listing.Items).Tags);
        var discussion = await Call(reader, f => f.GetDiscussion(id, 1));
        Assert.False(discussion.CanReply);
        Assert.Equal(input.Body, discussion.Body);
        foreach (var author in new[] { Assert.Single(listing.Items).Author, discussion.Topic.Author })
        {
            Assert.Equal("/media/starter.jpg", author.Photo);
            Assert.Equal(new PhotoFocus(40, 60), author.PhotoFocus);
        }
        await Fails(403, () => Call(reader, f => f.AddReply(id, new(Guid.NewGuid(), "I can still read."))));
        await Fails(403, () => Call(reader, f => f.SaveTopic(id, input with { VerifiedOnly = false }, false)));

        var draft = new ForumReplyInput(Guid.NewGuid(), "Bean tacos.");
        await Call(verified, f => f.AddReply(id, draft));
        await Call(verified, f => f.AddReply(id, draft));
        Assert.Single((await Call(reader, f => f.GetDiscussion(id, 1))).Replies.Items);
        Assert.Single(await db.Notifications.Where(n => n.UserId == starter && n.Kind == "forum_reply").ToListAsync());
        await db.Profiles.Where(p => p.Id == verified).ExecuteUpdateAsync(s => s.SetProperty(p => p.VeganVerified, false));
        await Fails(403, () => Call(verified, f => f.AddReply(id, new(Guid.NewGuid(), "After removal."))));
        await Call(starter, f => f.SaveTopic(id, input with { VerifiedOnly = false }, false));
        Assert.True((await Call(reader, f => f.GetDiscussion(id, 1))).CanReply);
        await Call(reader, f => f.AddReply(id, new(Guid.NewGuid(), "Dal.")));

        db.Blocks.Add(new() { Owner = verified, Subject = reader });
        await db.SaveChangesAsync();
        Assert.Equal(reader, Assert.Single((await Call(reader, f => f.GetDiscussion(id, 1))).Replies.Items).Author.Id);
        Assert.Equal(1, Assert.Single((await Call(reader, f => f.ListTopics(tag, 1))).Items).ReplyCount);
        db.Blocks.Add(new() { Owner = reader, Subject = starter });
        await db.SaveChangesAsync();
        Assert.Empty((await Call(reader, f => f.ListTopics(tag, 1))).Items);
        await Fails(404, () => Call(reader, f => f.AddReply(id, new(Guid.NewGuid(), "Blocked."))));
    }

    [Fact]
    public async Task Description_can_be_omitted_or_cleared()
    {
        var starter = await database.Member();
        var id = Guid.NewGuid();
        var input = new ForumTopicInput("Where do you buy tofu?", null, "food", false);
        await Call(starter, f => f.SaveTopic(id, input, true));
        Assert.Empty((await Call(starter, f => f.GetDiscussion(id, 1))).Body);

        await Call(starter, f => f.SaveTopic(id, input with { Body = "Looking for a shop in Pune." }, false));
        await Call(starter, f => f.SaveTopic(id, input with { Body = "  " }, false));
        Assert.Empty((await Call(starter, f => f.GetDiscussion(id, 1))).Body);
    }

    [Fact]
    public async Task Forum_statistics_count_distinct_real_contributors_and_replies_from_others()
    {
        var isolated = new DatabaseFixture();
        await isolated.InitializeAsync();
        try
        {
            var admin = await isolated.Member(admin: true);
            var starter = await isolated.Member();
            var responder = await isolated.Member();
            var demo = await isolated.Member();
            var id = Guid.NewGuid();
            var other = Guid.NewGuid();
            Task<Ok> Forum(Guid id, Func<ForumService, Task<Ok>> action) => isolated.Feature(id, action);
            await using var db = isolated.Db();
            await db.Accounts.Where(a => a.Id == demo).ExecuteUpdateAsync(s => s.SetProperty(a => a.Demo, true));
            await Forum(starter, f => f.SaveTopic(id, new("Cooking", "Recipes", "food", false), true));
            await Forum(starter, f => f.SaveTopic(other, new("Travel", "Recommendations", "travel", false), true));
            await Forum(starter, f => f.AddReply(other, new(Guid.NewGuid(), "Adding detail.")));
            await Forum(responder, f => f.AddReply(id, new(Guid.NewGuid(), "Try dal.")));
            await Forum(responder, f => f.AddReply(id, new(Guid.NewGuid(), "Or tacos.")));
            await Forum(demo, f => f.AddReply(other, new(Guid.NewGuid(), "Demo reply.")));

            var stats = await isolated.Feature<StatsService, StatsReport>(admin, f => f.GetStats(7));
            Assert.Equal(new ForumStats(2, 1), stats.Forum);
            Assert.Equal(2, stats.Series.Single(s => s.Key == "forum_discussions").Total);
            Assert.Equal(3, stats.Series.Single(s => s.Key == "forum_replies").Total);
        }
        finally { await isolated.DisposeAsync(); }
    }

    [Fact]
    public async Task Forum_report_identifies_the_reply_and_admin_removal_leaves_the_discussion_intact()
    {
        var starter = await database.Member();
        var responder = await database.Member();
        var admin = await database.Member(admin: true);
        var discussion = Guid.NewGuid();
        var reply = Guid.NewGuid();
        await Call(starter, f => f.SaveTopic(discussion, new("Travel", "Where did you go?", "travel", false), true));
        await Call(responder, f => f.AddReply(discussion, new(reply, "Reported reply")));
        await Call(starter, f => f.ReportPost(discussion, new(reply, "Spam", null)));
        await Call(starter, f => f.ReportPost(discussion, new(reply, "Spam", null)));
        var reports = await database.Feature<ModerationService, AdminData>(admin, f => f.Admin(section: "Reports"));
        var report = Assert.Single(reports.Reports, r => r.ForumTarget?.DiscussionId == discussion);
        Assert.Equal(new ForumReportTarget(discussion, true, "Reported reply"), report.ForumTarget! with { Images = null });
        await Fails(403, () => database.Feature<ModerationService, Ok>(starter, f => f.Moderate(new(report.Id, "remove-forum-post"))));
        await database.Feature<ModerationService, Ok>(admin, f => f.Moderate(new(report.Id, "remove-forum-post")));
        Assert.Empty((await Call(starter, f => f.GetDiscussion(discussion, 1))).Replies.Items);
        await using var db = database.Db();
        Assert.True(await db.Reports.Where(r => r.Id == report.Id).Select(r => r.Resolved).SingleAsync());
    }

    [Fact]
    public async Task Authors_admins_and_active_moderators_can_move_a_discussion_to_another_category()
    {
        var starter = await database.Member();
        var other = await database.Member();
        var admin = await database.Member(admin: true);
        var moderator = await database.Member();
        var lapsedModerator = await database.Member();
        await using (var db = database.Db())
        {
            (await db.Accounts.FindAsync(moderator))!.Moderator = true;
            (await db.Accounts.FindAsync(lapsedModerator))!.Moderator = true;
            (await db.Profiles.FindAsync(lapsedModerator))!.VeganVerified = false;
            await db.SaveChangesAsync();
        }
        var id = Guid.NewGuid();
        await Call(starter, f => f.SaveTopic(id, new("Why vegan?", "Body", "", false), true));
        async Task<string> Category() => (await Call(other, f => f.GetDiscussion(id, 1))).Topic.Category;
        Assert.Equal(ForumCategories.Random, await Category());

        await Fails(403, () => Call(other, f => f.MoveTopic(id, new(ForumCategories.Philosophy))));
        await Fails(403, () => Call(lapsedModerator, f => f.MoveTopic(id, new(ForumCategories.Philosophy))));
        await Fails(400, () => Call(admin, f => f.MoveTopic(id, new("nonsense"))));
        await Fails(401, () => Call(null, f => f.MoveTopic(id, new(ForumCategories.Philosophy))));
        await Fails(404, () => Call(admin, f => f.MoveTopic(Guid.NewGuid(), new(ForumCategories.Philosophy))));
        Assert.Equal(ForumCategories.Random, await Category());

        await Call(moderator, f => f.MoveTopic(id, new(ForumCategories.Philosophy)));
        Assert.Equal(ForumCategories.Philosophy, await Category());
        await Call(admin, f => f.MoveTopic(id, new(ForumCategories.Food)));
        Assert.Equal(ForumCategories.Food, await Category());
        await Call(starter, f => f.MoveTopic(id, new(ForumCategories.Activism)));
        Assert.Equal(ForumCategories.Activism, await Category());
        Assert.Contains(id, (await Call(other, f => f.ListTopics("", 1, ForumCategories.Activism))).Items.Select(t => t.Id));

        await using var check = database.Db();
        // The author hears about moves by others, not their own.
        Assert.Equal(2, await check.Notifications.CountAsync(n => n.UserId == starter && n.Kind == "forum_moved"));
    }

    [Fact]
    public async Task Images_must_be_own_uploads_follow_post_visibility_and_are_deleted_with_the_post()
    {
        var starter = await database.Member();
        var responder = await database.Member();
        var reader = await database.Member();
        var id = Guid.NewGuid();
        var cover = Upload(starter);
        var photo = Upload(responder);
        var input = new ForumTopicInput("Dinner", null, "food", false, Images: [cover]);

        await Fails(400, () => Call(starter, f => f.SaveTopic(id, input with { Images = [photo] }, true)));
        await Fails(400, () => Call(starter, f => f.SaveTopic(id, input with { Images = ["https://example.com/a.jpg"] }, true)));
        await Fails(400, () => Call(starter, f => f.SaveTopic(id, input with { Images = Enumerable.Range(0, 5).Select(_ => Upload(starter)).ToArray() }, true)));
        await Call(starter, f => f.SaveTopic(id, input, true));
        await Call(starter, f => f.SaveTopic(id, input with { Title = "Supper", Images = null }, false));

        var reply = Guid.NewGuid();
        await Fails(400, () => Call(responder, f => f.AddReply(id, new(Guid.NewGuid(), " "))));
        await Call(responder, f => f.AddReply(id, new(reply, null, [photo])));
        var discussion = await Call(reader, f => f.GetDiscussion(id, 1));
        Assert.Equal(new[] { cover }, discussion.Images);
        Assert.Equal(new[] { photo }, Assert.Single(discussion.Replies.Items).Images);
        Assert.True(await Call(reader, f => f.CanReadImage(cover)));
        Assert.True(await Call(reader, f => f.CanReadImage(photo)));
        // Forum posts are public, so their images are too.
        Assert.True(await Call(null, f => f.CanReadImage(cover)));

        await using var db = database.Db();
        db.Blocks.Add(new() { Owner = reader, Subject = starter });
        await db.SaveChangesAsync();
        Assert.False(await Call(reader, f => f.CanReadImage(cover)));
        Assert.False(await Call(reader, f => f.CanReadImage(photo)));

        await Call(starter, f => f.RemovePost(id, null));
        Assert.False(File.Exists(Path.Combine("uploads", Path.GetFileName(cover))));
        Assert.False(File.Exists(Path.Combine("uploads", Path.GetFileName(photo))));
    }

    [Fact]
    public async Task Each_member_has_one_vote_per_post_and_blocked_voters_are_not_counted()
    {
        var starter = await database.Member();
        var first = await database.Member();
        var second = await database.Member();
        var id = Guid.NewGuid();
        var reply = Guid.NewGuid();
        var tag = Guid.NewGuid().ToString("N")[..12];
        await Call(starter, f => f.SaveTopic(id, new("Votes", null, tag, true), true));
        await Call(starter, f => f.AddReply(id, new(reply, "A reply")));

        await Call(first, f => f.Vote(id, new(null, 1)));
        Assert.Equal(new ForumScore(1, 1), await Call(first, f => f.Vote(id, new(null, 1))));
        Assert.Equal(new ForumScore(2, 1), await Call(second, f => f.Vote(id, new(null, 1))));
        Assert.Equal(new ForumScore(0, -1), await Call(second, f => f.Vote(id, new(null, -1))));
        Assert.Equal(new ForumScore(-1, -1), await Call(second, f => f.Vote(id, new(reply, -1))));
        await Fails(400, () => Call(first, f => f.Vote(id, new(null, 2))));
        await Fails(404, () => Call(first, f => f.Vote(id, new(Guid.NewGuid(), 1))));
        await Fails(401, () => Call(null, f => f.Vote(id, new(null, 1))));

        var discussion = await Call(first, f => f.GetDiscussion(id, 1));
        Assert.Equal((0, 1), (discussion.Topic.Score, discussion.Topic.MyVote));
        var item = Assert.Single(discussion.Replies.Items);
        Assert.Equal((-1, 0), (item.Score, item.MyVote));
        var listed = Assert.Single((await Call(second, f => f.ListTopics(tag, 1))).Items);
        Assert.Equal((0, -1), (listed.Score, listed.MyVote));

        await using var db = database.Db();
        db.Blocks.Add(new() { Owner = first, Subject = second });
        await db.SaveChangesAsync();
        Assert.Equal(1, (await Call(first, f => f.GetDiscussion(id, 1))).Topic.Score);
        Assert.Equal(new ForumScore(0, 0), await Call(second, f => f.Vote(id, new(reply, 0))));

        await Call(starter, f => f.RemovePost(id, null));
        Assert.False(await db.ForumVotes.AnyAsync(v => v.ThreadId == id));
    }

    // Stands in for the upload endpoint: the file plus the marker that records who uploaded it.
    private static string Upload(Guid owner)
    {
        Directory.CreateDirectory("uploads");
        var name = Guid.NewGuid().ToString("N") + ".jpg";
        File.WriteAllText(Path.Combine("uploads", name), "");
        File.WriteAllText(Path.Combine("uploads", name + ".owner-" + owner.ToString("N")), "");
        return "/media/" + name;
    }

    [Fact]
    public async Task Signed_out_visitors_read_every_real_members_posts_with_photos_only_from_public_profiles()
    {
        var open = await database.Member();
        var reserved = await database.Member(pub: false);
        var tester = await database.Member();
        var suspended = await database.Member();
        var category = ForumCategories.Pets;
        var id = Guid.NewGuid();
        var key = "v" + Guid.NewGuid().ToString("N")[..10];
        await using (var db = database.Db())
        {
            await db.Profiles.Where(p => p.Id == open).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "Asha Rao").SetProperty(p => p.Photo, "/media/" + new string('a', 32) + ".jpg"));
            await db.Profiles.Where(p => p.Id == reserved).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "Ravi Iyer").SetProperty(p => p.Photo, "/media/" + new string('b', 32) + ".jpg"));
        }
        await Call(reserved, f => f.SaveTopic(id, new("Feeding strays", "Where do you buy food?", key, false, Category: category), true));
        await Call(open, f => f.AddReply(id, new(Guid.NewGuid(), "Our local shop")));
        await Call(tester, f => f.AddReply(id, new(Guid.NewGuid(), "From a test profile")));
        await Call(suspended, f => f.AddReply(id, new(Guid.NewGuid(), "From a suspended account")));
        await using (var db = database.Db())
        {
            await db.Profiles.Where(p => p.Id == tester).ExecuteUpdateAsync(s => s.SetProperty(p => p.TestProfile, true));
            await db.Accounts.Where(a => a.Id == suspended).ExecuteUpdateAsync(s => s.SetProperty(a => a.Suspended, true));
        }

        var topic = Assert.Single((await Call(null, f => f.ListTopics(key, 1, category))).Items);
        Assert.Equal("Ravi Iyer", topic.Author.Name);
        Assert.Equal("", topic.Author.Photo);
        Assert.False(topic.Unread);
        var discussion = await Call(null, f => f.GetDiscussion(id, 0));
        Assert.False(discussion.CanReply);
        var reply = Assert.Single(discussion.Replies.Items);
        Assert.Equal("Asha Rao", reply.Author.Name);
        Assert.Equal("/media/preview/" + new string('a', 32) + ".jpg", reply.Author.Photo);
        Assert.Equal(1, discussion.Topic.ReplyCount);
        // Members still see the original photo.
        Assert.Equal("/media/" + new string('a', 32) + ".jpg", Assert.Single((await Call(reserved, f => f.GetDiscussion(id, 1))).Replies.Items, r => r.Author.Id == open).Author.Photo);

        Assert.Contains(await Call(null, f => f.PublicDiscussions()), d => d.Id == id && d.Title == "Feeding strays");
        await Fails(401, () => Call(null, f => f.AddReply(id, new(Guid.NewGuid(), "Hello"))));
        await Fails(401, () => Call(null, f => f.MarkRead(id, new(id))));
        await Fails(401, () => Call(null, f => f.SaveTopic(Guid.NewGuid(), new("Visitor", "", "", false), true)));

        // A discussion started from a test profile stays hidden from visitors and the sitemap.
        var hidden = Guid.NewGuid();
        await using (var db = database.Db())
            await db.Profiles.Where(p => p.Id == tester).ExecuteUpdateAsync(s => s.SetProperty(p => p.TestProfile, false));
        await Call(tester, f => f.SaveTopic(hidden, new("Test only", "", key, false), true));
        await using (var db = database.Db())
            await db.Profiles.Where(p => p.Id == tester).ExecuteUpdateAsync(s => s.SetProperty(p => p.TestProfile, true));
        await Fails(404, () => Call(null, f => f.GetDiscussion(hidden, 1)));
        Assert.DoesNotContain(await Call(null, f => f.PublicDiscussions()), d => d.Id == hidden);
    }

    [Theory]
    [InlineData("How do you get tofu crisp?", "how-do-you-get-tofu-crisp")]
    [InlineData("Café & mithai — Pune!", "café-mithai-pune")]
    [InlineData("शाकाहारी भोजन", "शाकाहारी-भोजन")]
    [InlineData("!!!", "")]
    public void Discussion_addresses_carry_a_readable_title_and_still_find_the_discussion(string title, string slug)
    {
        var id = Guid.NewGuid();
        Assert.Equal(slug, PublicLinks.Slug(title));
        var link = PublicLinks.Discussion(id, title);
        var key = id.ToString("N")[^12..];
        Assert.Equal(key, PublicLinks.Key(id));
        Assert.Equal(slug.Length == 0 ? $"/forum/{key}" : $"/forum/{slug}-{key}", link);
        Assert.Equal(key, PublicLinks.KeyFrom(link["/forum/".Length..]));
        // Addresses that end in the whole id name the same discussion.
        Assert.Equal(key, PublicLinks.KeyFrom(id.ToString("D").ToUpperInvariant()));
        Assert.Equal(key, PublicLinks.KeyFrom($"old-title-{id:D}"));
        Assert.Null(PublicLinks.KeyFrom("new"));
        Assert.Null(PublicLinks.KeyFrom("x" + key));
        Assert.Null(PublicLinks.KeyFrom("crisp-tofu-" + key[..11] + "g"));
        Assert.True(PublicLinks.Slug(new string('a', 30) + " " + new string('b', 40)).Length <= 60);
    }

    private Task<T> Call<T>(Guid? member, Func<ForumService, Task<T>> operation) => database.Feature(member, operation);

    private static async Task Fails(int status, Func<Task> action) =>
        Assert.Equal(status, (await Assert.ThrowsAsync<ApiException>(action)).Status);
}
