using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Profiles;
using VeganAdda.Web.Features.Shared;

namespace VeganAdda.Web.Features.Forum;

public sealed record ForumSitemapEntry(Guid Id, string Title, DateTimeOffset Updated);

public sealed class ForumService(FeatureContext context, ProfileVisibility visibility) : FeatureService(context)
{
    private const int PageSize = 15;
    internal static string LockKey(Guid id) => "forum:" + id;

    public async Task<Page<ForumTopic>> ListTopics(string tag, int page, string category = "", string sort = ForumSorts.Latest,
        CancellationToken ct = default)
    {
        var me = await Reader();
        var authors = visibility.ForumAuthors();
        var threads = db.ForumThreads.Where(t => authors.Any(a => a.Id == t.AuthorId));
        if (!string.IsNullOrWhiteSpace(tag))
        {
            tag = NormalizeTag(tag);
            threads = threads.Where(t => t.Tags.Contains(tag));
        }
        if (!string.IsNullOrEmpty(category))
        {
            if (!ForumCategories.Exists(category)) throw new ApiException(400, "Choose a category from the list.");
            threads = threads.Where(t => t.Category == category);
        }
        if (sort == ForumSorts.Unanswered)
            threads = threads.Where(t => !t.Closed && !db.ForumPosts.Any(p => p.ThreadId == t.Id && authors.Any(a => a.Id == p.AuthorId)));

        var total = await threads.CountAsync(ct);
        page = PageWithin(page, total);
        // Only replies the viewer can see count, so a hidden member's reply never moves a discussion up.
        var ordered = sort switch
        {
            ForumSorts.Top => threads
                .OrderByDescending(t => db.ForumVotes.Where(v => v.TargetId == t.Id && authors.Any(voter => voter.Id == v.UserId)).Sum(v => v.Value))
                .ThenByDescending(t => t.Created),
            ForumSorts.Unanswered => threads.OrderByDescending(t => t.Created),
            _ => threads.OrderByDescending(t => db.ForumPosts.Where(p => p.ThreadId == t.Id && authors.Any(a => a.Id == p.AuthorId))
                .Max(p => (DateTimeOffset?)p.Created) ?? t.Created)
        };
        var ids = await ordered.ThenByDescending(t => t.Id).Skip((page - 1) * PageSize).Take(PageSize).Select(t => t.Id).ToListAsync(ct);
        var items = await Topics(db.ForumThreads.Where(t => ids.Contains(t.Id)), authors, me).ToListAsync(ct);
        return new(items.OrderBy(item => ids.IndexOf(item.Id)).ToList(), total, page, PageSize);
    }

    /// <summary>The most used tags that start with, or have a word starting with, what the member has typed.</summary>
    public async Task<string[]> SuggestTags(string prefix, CancellationToken ct = default)
    {
        await User();
        prefix = Regex.Replace((prefix ?? "").Trim(), @"[\s-]+", "-").ToLowerInvariant();
        if (prefix.Length is 0 or > 32) return [];
        var word = "-" + prefix;
        var authors = visibility.ForumAuthors();
        return await db.ForumThreads.Where(t => authors.Any(a => a.Id == t.AuthorId))
            .SelectMany(t => t.Tags)
            .Where(tag => tag.StartsWith(prefix) || tag.Contains(word))
            .GroupBy(tag => tag)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
            .Select(group => group.Key).Take(8).ToArrayAsync(ct);
    }

    /// <summary>A discussion by its public key, as in /forum/{slug}-{key}.</summary>
    public async Task<ForumDiscussion> GetDiscussion(string key, int page, Guid? post = null, CancellationToken ct = default) =>
        await GetDiscussion(await Resolve(PublicKeyTable.ForumThreads, key, ct), page, post, ct);

    public async Task<ForumDiscussion> GetDiscussion(Guid id, int page, Guid? post = null, CancellationToken ct = default)
    {
        var me = await Reader();
        var member = Viewer.HasValue;
        var authors = visibility.ForumAuthors();
        var thread = await (from t in db.ForumThreads
                            join a in authors on t.AuthorId equals a.Id
                            where t.Id == id
                            select new
                            {
                                t,
                                Author = new ForumAuthor(a.Id, a.Name, a.VeganVerified, PeopleProjection.ForumPhoto(a, member), PeopleProjection.GetPhotoFocus(a)),
                                Score = db.ForumVotes.Where(v => v.TargetId == t.Id && authors.Any(voter => voter.Id == v.UserId)).Sum(v => v.Value),
                                MyVote = db.ForumVotes.Where(v => v.TargetId == t.Id && v.UserId == me).Select(v => v.Value).FirstOrDefault()
                            })
            .AsNoTracking().SingleOrDefaultAsync(ct) ?? throw Missing();
        var replies = from p in db.ForumPosts
                      join a in authors on p.AuthorId equals a.Id
                      where p.ThreadId == id
                      select new { Post = p, Author = a };
        var total = await replies.CountAsync(ct);

        (Guid Id, DateTimeOffset Created)? resume = null;
        var resumeIsNew = false;
        if (post is { } wanted)
        {
            var linked = await replies.Where(r => r.Post.Id == wanted).Select(r => new { r.Post.Id, r.Post.Created }).SingleOrDefaultAsync(ct);
            if (linked is not null) resume = (linked.Id, linked.Created);
        }
        else if (page == 0)
        {
            var through = await db.ForumReads.Where(r => r.UserId == me && r.ThreadId == id)
                .Select(r => (DateTimeOffset?)r.PostCreated).SingleOrDefaultAsync(ct);
            if (through is { } read)
            {
                var next = await replies.Where(r => r.Post.Created > read).OrderBy(r => r.Post.Created).ThenBy(r => r.Post.Id)
                    .Select(r => new { r.Post.Id, r.Post.Created }).FirstOrDefaultAsync(ct);
                resumeIsNew = next is not null;
                // With nothing new, return to the last reply that was read.
                next ??= await replies.Where(r => r.Post.Created <= read).OrderByDescending(r => r.Post.Created).ThenByDescending(r => r.Post.Id)
                    .Select(r => new { r.Post.Id, r.Post.Created }).FirstOrDefaultAsync(ct);
                if (next is not null) resume = (next.Id, next.Created);
            }
        }
        if (resume is { } target)
            page = await replies.CountAsync(r => r.Post.Created < target.Created, ct) / PageSize + 1;
        page = PageWithin(page, total);
        var items = await replies.OrderBy(p => p.Post.Created).ThenBy(p => p.Post.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(p => new ForumReply(p.Post.Id, p.Post.Body, new(p.Author.Id, p.Author.Name, p.Author.VeganVerified, PeopleProjection.ForumPhoto(p.Author, member), PeopleProjection.GetPhotoFocus(p.Author)), p.Post.Created,
                p.Post.Images,
                db.ForumVotes.Where(v => v.TargetId == p.Post.Id && authors.Any(voter => voter.Id == v.UserId)).Sum(v => v.Value),
                db.ForumVotes.Where(v => v.TargetId == p.Post.Id && v.UserId == me).Select(v => v.Value).FirstOrDefault())).ToListAsync(ct);
        var topic = thread.t;
        return new(new(topic.Id, topic.Title, topic.Tags, thread.Author, topic.Created, topic.VerifiedOnly, topic.Closed, total, thread.Score, thread.MyVote, topic.Category),
            topic.Body, new(items, total, page, PageSize), member && !topic.Closed && (!topic.VerifiedOnly || await Verified(me, ct)), topic.Images,
            resume?.Id, resumeIsNew);
    }

    public async Task<Ok> SaveTopic(Guid id, ForumTopicInput input, bool create, CancellationToken ct = default)
    {
        if (id == Guid.Empty) throw new ApiException(400, "Start a new discussion and try again.");
        var title = Text(input.Title, 120, required: true);
        var body = Text(input.Body, 4000);
        var tags = Text(input.Tags, 250).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizeTag).Distinct().ToArray();
        if (tags.Length > 5) throw new ApiException(400, "Enter up to five tags.");
        if (input.Category is not null && !ForumCategories.Exists(input.Category))
            throw new ApiException(400, "Choose a category from the list.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var me = await LockWriter(ct);
        await PairLock(LockKey(id));
        var thread = await db.ForumThreads.SingleOrDefaultAsync(t => t.Id == id, ct);
        if (thread is not null && thread.AuthorId != me.Id) throw Denied();
        if (create && thread is not null) return new();
        if (thread is null)
        {
            if (!create) throw Missing();
            thread = new() { Id = id, AuthorId = me.Id, Created = DateTimeOffset.UtcNow };
            db.ForumThreads.Add(thread);
        }
        var previous = thread.Images;
        if (input.Images is not null) thread.Images = Attachments(input.Images, me.Id, previous);
        thread.Title = title;
        thread.Body = body;
        thread.Tags = tags;
        thread.Category = input.Category ?? thread.Category;
        thread.VerifiedOnly = input.VerifiedOnly;
        thread.Closed = !create && input.Closed;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ForumImageFiles.DeleteUnused(db, config, previous.Except(thread.Images), ct);
        return new();
    }

    /// <summary>Moves a discussion to another category. Its author, administrators and active moderators may do this.</summary>
    public async Task<Ok> MoveTopic(Guid id, ForumMoveInput input, CancellationToken ct = default)
    {
        if (!ForumCategories.Exists(input.Category)) throw new ApiException(400, "Choose a category from the list.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var me = await LockWriter(ct);
        await PairLock(LockKey(id));
        var thread = await VisibleThread(id, ct);
        var moderating = thread.AuthorId != me.Id;
        if (moderating && !me.Admin && !await ActiveModerator(me, ct)) throw Denied();
        if (thread.Category == input.Category) return new();
        thread.Category = input.Category;
        if (moderating)
            Notice(thread.AuthorId, "forum_moved", $"Your forum discussion was moved to {ForumCategories.Name(input.Category)}.", PublicLinks.Discussion(id, thread.Title));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (moderating) await changes.Changed(ChangeArea.Notifications, thread.AuthorId);
        return new();
    }

    public async Task<Ok> AddReply(Guid id, ForumReplyInput input, CancellationToken ct = default)
    {
        if (input.Id == Guid.Empty) throw new ApiException(400, "Refresh the discussion and try again.");
        var body = Text(input.Body, ForumLimits.StoredReplyLength);
        if (ForumQuotes.LengthWithoutLinks(body) > ForumLimits.ReplyLength)
            throw new ApiException(400, $"Please enter up to {ForumLimits.ReplyLength} characters.");
        if (body.Length == 0 && input.Images is not { Length: > 0 }) throw new ApiException(400, "Write a reply or attach an image.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var me = await LockWriter(ct);
        await PairLock(LockKey(id));
        var thread = await VisibleThread(id, ct);
        if (thread.AuthorId != me.Id)
        {
            await PairLock(Pair(me.Id, thread.AuthorId));
            if (await Blocked(me.Id, thread.AuthorId)) throw Missing();
        }
        await PairLock("forum-reply:" + input.Id);
        var existing = await db.ForumPosts.SingleOrDefaultAsync(p => p.Id == input.Id, ct);
        if (existing is not null)
        {
            if (existing.ThreadId == id && existing.AuthorId == me.Id) return new();
            throw new ApiException(409, "This reply could not be saved. Refresh and try again.");
        }
        if (thread.Closed) throw new ApiException(403, "This discussion is closed to new replies.");
        if (thread.VerifiedOnly && !await Verified(me.Id, ct))
            throw new ApiException(403, "Only verified vegans can reply to this discussion.");

        db.ForumPosts.Add(new() { Id = input.Id, ThreadId = id, AuthorId = me.Id, Body = body, Images = Attachments(input.Images, me.Id, []), Created = DateTimeOffset.UtcNow });
        if (thread.AuthorId != me.Id)
            Notice(thread.AuthorId, "forum_reply", "Someone replied to your forum discussion.", PublicLinks.Discussion(id, thread.Title));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (thread.AuthorId != me.Id) await changes.Changed(ChangeArea.Notifications, thread.AuthorId);
        return new();
    }

    public async Task<Ok> RemovePost(Guid id, Guid? replyId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var me = await LockWriter(ct);
        await PairLock(LockKey(id));
        var thread = await VisibleThread(id, ct);
        string[] images;
        if (replyId is { } postId)
        {
            var post = await VisibleReply(id, postId, ct);
            if (!me.Admin && post.AuthorId != me.Id) throw Denied();
            images = post.Images;
            db.ForumPosts.Remove(post);
        }
        else
        {
            if (!me.Admin && thread.AuthorId != me.Id) throw Denied();
            images = await ForumImageFiles.InDiscussion(db, id, ct);
            db.ForumThreads.Remove(thread);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await ForumImageFiles.DeleteUnused(db, config, images, ct);
        return new();
    }

    public async Task<Ok> ReportPost(Guid id, ForumReportInput input, CancellationToken ct = default)
    {
        var reason = Text(input.Reason, 80, required: true);
        if (!ReportReasons.All.Contains(reason)) throw new ApiException(400, "Choose a report reason.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var me = await LockWriter(ct);
        await PairLock(LockKey(id));
        var thread = await VisibleThread(id, ct);
        var subject = input.ReplyId is { } replyId ? (await VisibleReply(id, replyId, ct)).AuthorId : thread.AuthorId;
        if (subject == me.Id) throw Denied();
        if (await db.Reports.AnyAsync(r => r.ReporterId == me.Id && r.ForumThreadId == id && r.ForumPostId == input.ReplyId && !r.Resolved, ct))
            return new();
        db.Reports.Add(new() { ReporterId = me.Id, SubjectId = subject, ForumThreadId = id,
            ForumPostId = input.ReplyId, Reason = reason, Details = Text(input.Details, 1000) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var admins = await db.Accounts.Where(a => a.Admin && !a.Suspended).Select(a => a.Id).ToArrayAsync(ct);
        await changes.Changed(ChangeArea.Notifications, admins);
        return new();
    }

    public async Task<ForumScore> Vote(Guid id, ForumVoteInput input, CancellationToken ct = default)
    {
        if (input.Value is < -1 or > 1) throw new ApiException(400, "Vote up or down.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var me = await LockWriter(ct);
        await PairLock(LockKey(id));
        await VisibleThread(id, ct);
        if (input.ReplyId is { } replyId) await VisibleReply(id, replyId, ct);
        var target = input.ReplyId ?? id;
        var vote = await db.ForumVotes.SingleOrDefaultAsync(v => v.TargetId == target && v.UserId == me.Id, ct);
        if (input.Value == 0)
        {
            if (vote is not null) db.ForumVotes.Remove(vote);
        }
        else
        {
            if (vote is null)
            {
                vote = new() { TargetId = target, UserId = me.Id, ThreadId = id, PostId = input.ReplyId };
                db.ForumVotes.Add(vote);
            }
            vote.Value = input.Value;
        }
        await db.SaveChangesAsync(ct);
        var authors = visibility.ForumAuthors();
        var score = await db.ForumVotes.Where(v => v.TargetId == target && authors.Any(a => a.Id == v.UserId)).SumAsync(v => v.Value, ct);
        await tx.CommitAsync(ct);
        return new(score, input.Value);
    }

    /// <summary>Remembers the furthest reply the member has read in a discussion.</summary>
    public async Task<Ok> MarkRead(Guid id, ForumReadInput input, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var me = await LockWriter(ct);
        await PairLock(LockKey(id));
        var thread = await VisibleThread(id, ct);
        // Opening a discussion counts as reading its first post, so that later replies show as new.
        var readThrough = input.ReplyId == id ? thread.Created : (await VisibleReply(id, input.ReplyId, ct)).Created;
        var read = await db.ForumReads.SingleOrDefaultAsync(r => r.UserId == me.Id && r.ThreadId == id, ct);
        if (read is null)
        {
            read = new() { UserId = me.Id, ThreadId = id };
            db.ForumReads.Add(read);
        }
        else if (readThrough <= read.PostCreated)
        {
            return new();
        }
        read.PostId = input.ReplyId;
        read.PostCreated = readThrough;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new();
    }

    /// <summary>Whether the viewer may open an image because it is attached to a post they can read.</summary>
    public async Task<bool> CanReadImage(string url, CancellationToken ct = default)
    {
        // Forum posts are public, so signed-out visitors may open their images; members need a complete profile.
        if (Viewer is { } viewer && !await db.Profiles.Where(BasicProfile.Complete).AnyAsync(p => p.Id == viewer, ct)) return false;
        var authors = visibility.ForumAuthors();
        var threads = db.ForumThreads.Where(t => authors.Any(a => a.Id == t.AuthorId));
        return await threads.AnyAsync(t => t.Images.Contains(url), ct)
            || await db.ForumPosts.AnyAsync(p => p.Images.Contains(url) && authors.Any(a => a.Id == p.AuthorId)
                && threads.Any(t => t.Id == p.ThreadId), ct);
    }

    // Members may attach only their own uploads, so a guessed address never exposes someone else's file.
    private string[] Attachments(string[]? images, Guid owner, string[] existing)
    {
        var list = (images ?? []).Distinct().ToArray();
        if (list.Length > ForumLimits.ImagesPerPost) throw new ApiException(400, $"Attach up to {ForumLimits.ImagesPerPost} images.");
        foreach (var url in list)
            if (!existing.Contains(url) && (Photo(url).Length == 0 || !ForumImageFiles.UploadedBy(config, url, owner)))
                throw new ApiException(400, "Please upload a supported photo.");
        return list;
    }

    private IQueryable<ForumTopic> Topics(IQueryable<ForumThread> threads, IQueryable<Profile> authors, Guid viewer)
    {
        var member = Viewer.HasValue;
        return from t in threads
        join a in authors on t.AuthorId equals a.Id
        select new ForumTopic(t.Id, t.Title, t.Tags, new(a.Id, a.Name, a.VeganVerified, PeopleProjection.ForumPhoto(a, member), PeopleProjection.GetPhotoFocus(a)), t.Created, t.VerifiedOnly, t.Closed,
            db.ForumPosts.Count(p => p.ThreadId == t.Id && authors.Any(author => author.Id == p.AuthorId)),
            db.ForumVotes.Where(v => v.TargetId == t.Id && authors.Any(voter => voter.Id == v.UserId)).Sum(v => v.Value),
            db.ForumVotes.Where(v => v.TargetId == t.Id && v.UserId == viewer).Select(v => v.Value).FirstOrDefault(),
            t.Category,
            db.ForumPosts.Where(p => p.ThreadId == t.Id && authors.Any(author => author.Id == p.AuthorId))
                .Max(p => (DateTimeOffset?)p.Created) ?? t.Created,
            // New to this viewer: someone else has replied since they last read a discussion they had opened.
            db.ForumReads.Any(r => r.UserId == viewer && r.ThreadId == t.Id
                && db.ForumPosts.Any(p => p.ThreadId == t.Id && p.AuthorId != viewer && p.Created > r.PostCreated
                    && authors.Any(author => author.Id == p.AuthorId))));
    }

    /// <summary>Every discussion a signed-out reader can open, for the sitemap.</summary>
    public async Task<List<ForumSitemapEntry>> PublicDiscussions(CancellationToken ct = default)
    {
        var authors = visibility.ForumAuthors(asVisitor: true);
        var entries = await db.ForumThreads.Where(t => authors.Any(a => a.Id == t.AuthorId))
            .Select(t => new
            {
                t.Id,
                t.Title,
                Updated = db.ForumPosts.Where(p => p.ThreadId == t.Id && authors.Any(a => a.Id == p.AuthorId)).Max(p => (DateTimeOffset?)p.Created) ?? t.Created,
            })
            .OrderByDescending(e => e.Updated).ThenBy(e => e.Id).Take(SitemapLimit).ToListAsync(ct);
        return entries.Select(e => new ForumSitemapEntry(e.Id, e.Title, e.Updated)).ToList();
    }

    // A sitemap file holds at most 50,000 addresses; the fixed pages take a few.
    private const int SitemapLimit = 49_000;

    // Anyone may read the forum. Members must still have a complete profile; visitors read as nobody.
    private async Task<Guid> Reader() => Viewer.HasValue ? (await User()).Id : Guid.Empty;

    private async Task<ForumThread> VisibleThread(Guid id, CancellationToken ct) =>
        await db.ForumThreads.SingleOrDefaultAsync(t => t.Id == id && visibility.ForumAuthors().Any(a => a.Id == t.AuthorId), ct)
        ?? throw Missing();

    private async Task<ForumPost> VisibleReply(Guid threadId, Guid id, CancellationToken ct) =>
        await db.ForumPosts.SingleOrDefaultAsync(p => p.ThreadId == threadId && p.Id == id
            && visibility.ForumAuthors().Any(a => a.Id == p.AuthorId), ct) ?? throw Missing();

    // Matches the moderator check for every other moderation action: appointed and still a verified vegan.
    private async Task<bool> ActiveModerator(Account me, CancellationToken ct) => me.Moderator && await Verified(me.Id, ct);

    private Task<bool> Verified(Guid member, CancellationToken ct) =>
        db.Profiles.AnyAsync(p => p.Id == member && p.IsVegan == true && p.VeganVerified && !p.TestProfile, ct);

    private async Task<Account> LockWriter(CancellationToken ct)
    {
        if (Viewer is { } id) await UserLock(id);
        ct.ThrowIfCancellationRequested();
        return await User();
    }

    private static int PageWithin(int requested, int total) => Math.Clamp(requested, 1, Math.Max(1, (total + PageSize - 1) / PageSize));

    private static string NormalizeTag(string value)
    {
        value = Text(value, 32, required: true);
        var tag = Regex.Replace(value, @"[\s-]+", "-").Trim('-').ToLowerInvariant();
        if (!Regex.IsMatch(tag, @"^[\p{L}\p{M}\p{N}]+(?:-[\p{L}\p{M}\p{N}]+)*$"))
            throw new ApiException(400, "Use letters, numbers, spaces or hyphens in tags.");
        return tag;
    }
}
