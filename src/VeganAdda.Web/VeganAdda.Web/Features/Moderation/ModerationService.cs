using Microsoft.EntityFrameworkCore;
using VeganAdda.Web.Features.Verification;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Shared;
using VeganAdda.Web.Features.Referrals;
using VeganAdda.Web.Features.Events;
using VeganAdda.Web.Features.Forum;
using VeganAdda.Web.Observability;
using VeganAdda.Web.Services;

namespace VeganAdda.Web.Features.Moderation;

public sealed class ModerationService(FeatureContext context, ReferralTrust trust, EventsService eventService, LifecycleEvents lifecycle, ActivityRecorder activity, VerificationService verification, IProfileReminderEmailSender emailSender, ProfileReminderService reminders, SanctionService sanctions) : FeatureService(context)
{
    private IQueryable<Profile> ReviewableProfiles() => VerificationReview.Awaiting(db);

    public async Task<AdminData> Admin(string verification = "", string section = "Members", int page = 1, string country = "", string state = "", string city = "", string? requestedPageSize = null, string memberSort = "", string reportStatus = "open")
    {
        await User(admin: true);
        var pageSize = AdminPaging.DefaultPageSize;
        if (requestedPageSize != null &&
            (!int.TryParse(requestedPageSize, out pageSize) || !AdminPaging.PageSizes.Contains(pageSize)))
            throw new ApiException(400, "Choose a supported page size.");
        if (section is not ("Events" or "Members" or "Reports")) throw new ApiException(400, "Choose a supported administration section.");
        var eventsQuery = EventLocationCatalog.Filter(db.Events, Text(country, 80), Text(state, 80), Text(city, 80));
        var eventsTotal = await eventsQuery.CountAsync();
        var eventsPage = section == "Events" ? Math.Min(page, Math.Max(1, (eventsTotal + pageSize - 1) / pageSize)) : 1;
        var events = section == "Events" ? await eventsQuery.OrderBy(e => e.Start).ThenBy(e => e.Id).Skip((eventsPage - 1) * pageSize).Take(pageSize).Select(e => new EventInput { Id = e.Id, Title = e.Title, Cover = e.Cover, Description = e.Description, Start = e.Start, End = e.End, TimeZone = e.TimeZone, Country = e.Country, State = e.State, City = e.City, Venue = e.Venue, Organizer = e.Organizer, Registration = e.Registration, Published = e.Published, Featured = e.Featured, SubmissionStatus = e.PendingReview ? "Pending review" : e.Published ? "Approved" : e.ReviewNote != null ? "Changes requested" : "Draft", ReviewNote = e.ReviewNote }).ToListAsync() : [];
        await eventService.PopulateEventContacts(events);
        var reportsQuery = reportStatus switch
        {
            "open" => db.Reports.Where(r => !r.Resolved),
            "reviewed" => db.Reports.Where(r => r.Resolved && !r.Dismissed),
            "dismissed" => db.Reports.Where(r => r.Dismissed),
            "all" => db.Reports.AsQueryable(),
            _ => throw new ApiException(400, "Choose a supported report status.")
        };
        var reportsTotal = await reportsQuery.CountAsync();
        var reportsPage = section == "Reports" ? Math.Min(page, Math.Max(1, (reportsTotal + pageSize - 1) / pageSize)) : 1;
        var reports = section == "Reports"
            ? await reportsQuery.OrderByDescending(r => r.Created).ThenByDescending(r => r.Id)
                .Skip((reportsPage - 1) * pageSize).Take(pageSize)
                .Select(r => new ReportView(r.Id,
                    r.ReporterId == null ? "Deleted account" : db.Accounts.Where(a => a.Id == r.ReporterId).Select(a => a.Name.Trim() == "" ? "Member without a name" : a.Name).FirstOrDefault() ?? "Unavailable",
                    r.SubjectId ?? Guid.Empty,
                    r.SubjectId == null ? "Deleted account" : db.Accounts.Where(a => a.Id == r.SubjectId).Select(a => a.Name.Trim() == "" ? "Member without a name" : a.Name).FirstOrDefault() ?? "Unavailable",
                    r.Reason, r.Resolved, r.Created, r.Details, r.Screenshot,
                    r.ForumThreadId == null ? null : new ForumReportTarget(r.ForumThreadId.Value, r.ForumPostId != null,
                        r.ForumPostId == null
                            ? db.ForumThreads.Where(t => t.Id == r.ForumThreadId).Select(t => t.Body == "" ? t.Title : t.Body).FirstOrDefault()
                            : db.ForumPosts.Where(p => p.Id == r.ForumPostId && p.ThreadId == r.ForumThreadId).Select(p => p.Body).FirstOrDefault(),
                        r.ForumPostId == null
                            ? db.ForumThreads.Where(t => t.Id == r.ForumThreadId).Select(t => t.Images).FirstOrDefault()
                            : db.ForumPosts.Where(p => p.Id == r.ForumPostId && p.ThreadId == r.ForumThreadId).Select(p => p.Images).FirstOrDefault()),
                    r.ReporterId,
                    r.ReporterId != null && db.Profiles.Any(p => p.Id == r.ReporterId),
                    r.SubjectId != null && db.Profiles.Any(p => p.Id == r.SubjectId),
                    r.Dismissed))
                .ToListAsync()
            : [];
        var members = db.Accounts.AsQueryable();
        var reviewableProfiles = ReviewableProfiles();
        members = verification switch
        {
            "" or "all" => members,
            "verified" => members.Where(a => db.Profiles.Any(p => p.Id == a.Id && p.VeganVerified)),
            "pending" => members.Where(a => reviewableProfiles.Any(p => p.Id == a.Id)),
            "unverified" => members.Where(a => db.Profiles.Any(p => p.Id == a.Id && p.IsVegan == true && !p.VeganVerified)),
            "no-profile" => members.Where(a => !db.Profiles.Any(p => p.Id == a.Id)),
            _ => throw new ApiException(400, "Choose a supported vegan verification filter.")
        };
        var membersTotal = await members.CountAsync();
        var membersPage = section == "Members" ? Math.Min(page, Math.Max(1, (membersTotal + pageSize - 1) / pageSize)) : 1;
        var accounts = section == "Members" ? await SortMembers(members, memberSort)
            .Skip((membersPage - 1) * pageSize).Take(pageSize).ToListAsync() : [];
        var sanctionDetails = await sanctions.For(accounts.Where(a => a.Suspended).Select(a => a.Id).ToList());
        var people = new List<AdminPerson>();
        foreach (var a in accounts)
        {
            var profile = await db.Profiles.FindAsync(a.Id);
            people.Add(new(a.Id, a.Name, a.Suspended, profile?.Public ?? false, profile?.Featured ?? false, profile?.VeganVerified ?? false, profile?.TestProfile ?? false, a.Moderator, profile?.IsVegan, profile != null, a.Admin, BasicProfile.IsComplete(profile), profile?.Photo ?? "", sanctionDetails.GetValueOrDefault(a.Id)?.Banned == true, sanctionDetails.GetValueOrDefault(a.Id)?.Until));
        }
        var profilesTotal = await ReviewableProfiles().CountAsync();
        var profiles = await ReviewableProfiles().OrderBy(p => p.Name).ThenBy(p => p.Id).Take(pageSize).ToListAsync();
        var pendingProfiles = new List<ProfileReview>();
        foreach (var profile in profiles) pendingProfiles.Add(await ProfileReviewDto(profile));
        var activePage = section == "Events" ? eventsPage : section == "Reports" ? reportsPage : membersPage;
        var appeals = section == "Reports" ? await sanctions.OpenAppeals() : null;
        return new AdminData(events, reports, people, pendingProfiles, eventsTotal, reportsTotal, membersTotal, profilesTotal, activePage, pageSize, emailSender.IsConfigured, appeals);
    }

    private IQueryable<Account> SortMembers(IQueryable<Account> members, string sort)
    {
        // New profiles record their first save in AdultConfirmedAt. Older rows may lack it.
        var datedMembers = members.Select(a => new
        {
            Account = a,
            Date = db.Profiles.Where(p => p.Id == a.Id && p.AdultConfirmedAt != default)
                .Select(p => (DateTimeOffset?)p.AdultConfirmedAt).FirstOrDefault() ?? a.Created
        });

        return sort switch
        {
            "" or AdminMemberSort.Newest => datedMembers.OrderByDescending(m => m.Date).ThenBy(m => m.Account.Id).Select(m => m.Account),
            AdminMemberSort.Oldest => datedMembers.OrderBy(m => m.Date).ThenBy(m => m.Account.Id).Select(m => m.Account),
            AdminMemberSort.NameAscending => members.OrderBy(a => a.Name.ToLower()).ThenBy(a => a.Id),
            AdminMemberSort.NameDescending => members.OrderByDescending(a => a.Name.ToLower()).ThenBy(a => a.Id),
            _ => throw new ApiException(400, "Choose a supported member sort order.")
        };
    }
    public async Task<BulkMemberActionResult> BulkMemberAction(BulkMemberActionInput input, CancellationToken cancellationToken = default)
    {
        if (input.Action == "profile-reminder")
        {
            var receipt = await reminders.Queue(new(input.RequestId ?? Guid.NewGuid(), input.MemberIds));
            return new(input.Action, 0, 0, 0, receipt.BatchId);
        }
        await User(admin: true);
        if (input.MemberIds is null || input.MemberIds.Count is < 1 or > 100)
            throw new ApiException(400, "Select between 1 and 100 members.");
        var ids = input.MemberIds.Distinct().ToArray();
        var duplicateCount = input.MemberIds.Count - ids.Length;
        if (input.Action != "verify-vegan") throw new ApiException(400, "Choose an available bulk member action.");

        var verified = 0;
        var skipped = duplicateCount;
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var account = await db.Accounts.FindAsync([id], cancellationToken);
            var profile = await db.Profiles.FindAsync([id], cancellationToken);
            if (account == null || account.Suspended || profile == null || !BasicProfile.IsComplete(profile) || profile.IsVegan != true || profile.VeganVerified)
            {
                skipped++;
                continue;
            }
            try
            {
                await ReviewProfile(new VeganVerificationInput(id, true));
                verified++;
            }
            catch (ApiException ex) when (ex.Status is 404 or 409)
            {
                skipped++;
            }
        }
        return new(input.Action, verified, skipped, 0);
    }

    public async Task<ProfileReview> AdminMemberProfile(Guid id)
    {
        await User(admin: true);
        var profile = await db.Profiles.FindAsync(id) ?? throw Missing();
        return await ProfileReviewDto(profile);
    }
    public async Task<ModerationData> Moderation(string section, int page)
    {
        await User(moderator: true);
        const int pageSize = 20;
        if (section is not ("Profiles" or "Events")) throw new ApiException(400, "Choose a supported review section.");
        var profilesQuery = ReviewableProfiles().Where(p => !p.TestProfile);
        var eventsQuery = db.Events.Where(e => e.PendingReview && !e.Demo);
        var profilesTotal = await profilesQuery.CountAsync();
        var eventsTotal = await eventsQuery.CountAsync();
        var sectionTotal = section == "Profiles" ? profilesTotal : eventsTotal;
        page = Math.Min(page, Math.Max(1, (sectionTotal + pageSize - 1) / pageSize));
        var profiles = section == "Profiles" ? await ProfileQueue(includeTestProfiles: false, page, pageSize) : [];
        var events = section == "Events" ? await eventService.EventQueue(includeTestEvents: false, page, pageSize) : [];
        return new ModerationData(profiles, events, profilesTotal, eventsTotal, page, pageSize);
    }
    private async Task<ProfileReview> ProfileReviewDto(Profile p)
    {
        var referral = await db.Referrals.FindAsync(p.Id);
        var referrer = referral == null ? null : await db.Accounts.FindAsync(referral.ReferrerId);
        var referrerCanRefer = referral != null && await trust.CanCreateReferral(referral.ReferrerId);
        return new(p.Id, p.Name, p.City, p.Bio, p.Interests, p.LookingFor, p.Photo, p.Instagram, p.LinkedIn, p.Website, p.Public, p.TestProfile,
            referral == null ? null : referrer?.Name ?? "Deleted member", referrerCanRefer, p.ReviewNote, p.Country, p.State, p.IsVegan, p.VeganVerified, p.Profession, await verification.Details(p.Id));
    }
    private async Task<List<ProfileReview>> ProfileQueue(bool includeTestProfiles, int page = 1, int pageSize = 20)
    {
        if (includeTestProfiles) await User(admin: true); else await User(moderator: true);
        var reviewRows = await ReviewableProfiles().Where(p => includeTestProfiles || !p.TestProfile).OrderBy(p => p.Name).ThenBy(p => p.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var profileReviews = new List<ProfileReview>();
        foreach (var p in reviewRows) profileReviews.Add(await ProfileReviewDto(p));
        return profileReviews;
    }
    public async Task<Ok> Moderate(ModerateInput input)
    {
        var me = await User(admin: true);
        if (input.Action == "confirm-vegan") return await ReviewProfile(new(input.Id, true));
        if (input.Action == "remove-vegan-verification") return await ReviewProfile(new(input.Id, false, "Vegan verification removed by an administrator."));
        var affected = new HashSet<Guid> { input.Id };
        if (input.Action == "remove-forum-post") return await RemoveReportedForumPost(input.Id, me.Id);
        var reportAction = input.Action is "resolve" or "dismiss";
        if (reportAction)
        {
            var report = await db.Reports.FindAsync(input.Id) ?? throw Missing();
            var dismiss = input.Action == "dismiss";
            if (report.Resolved && report.Dismissed == dismiss) return new Ok();
            if (report.Resolved) throw new ApiException(409, report.Dismissed ? "This report was already dismissed." : "This report was already reviewed.");
            report.Resolved = true; report.Dismissed = dismiss; report.ResolvedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            var u = await db.Accounts.FindAsync(input.Id) ?? throw Missing();
            if (u.Admin && input.Action == "suspend") throw new ApiException(400, "Administrator suspension requires an owner database review.");
            if (input.Action is "grant-admin" or "revoke-admin")
            {
                var appoint = input.Action == "grant-admin";
                if (appoint == u.Admin) throw new ApiException(409, appoint ? "This member is already an administrator." : "This member is not an administrator.");
                if (appoint && u.Suspended) throw new ApiException(409, "Restore this member's access before appointing them as an administrator.");
                if (!appoint && (u.Id == me.Id || await db.Accounts.CountAsync(a => a.Admin) <= 1)) throw new ApiException(409, "Another administrator must revoke this access.");
                u.Admin = appoint;
                u.Moderator = appoint ? false : u.Moderator;
                Notice(u.Id, appoint ? "admin-appointed" : "admin-revoked", appoint ? "You have been appointed as a VeganAdda administrator." : "Your VeganAdda administrator access has been revoked.", appoint ? "/admin" : "/");
            }
            else if (input.Action == "suspend") throw new ApiException(400, "Choose a suspension length or a ban, and give the member a reason.");
            else if (input.Action == "restore") { u.Suspended = false; await sanctions.Restore(u.Id); }
            else if (input.Action is "grant-moderator" or "revoke-moderator")
            {
                if (u.Admin) throw new ApiException(409, "Administrators already have profile review access.");
                if (input.Action == "grant-moderator" && !await db.Profiles.Where(BasicProfile.Complete).AnyAsync(p => p.Id == u.Id && p.IsVegan == true && p.VeganVerified && !p.TestProfile && !u.Suspended)) throw new ApiException(409, "Only a verified vegan member can become a moderator.");
                u.Moderator = input.Action == "grant-moderator";
            }
            else if (input.Action is "feature" or "unfeature")
            {
                var p = await db.Profiles.FindAsync(u.Id) ?? throw Missing();
                if (input.Action == "feature" && (!p.Public || p.TestProfile || u.Suspended)) throw new ApiException(400, "Only active public non-test profiles can be featured.");
                p.Featured = input.Action == "feature";
            }
            else if (input.Action is "test-profile" or "normal-profile")
            {
                var p = await db.Profiles.FindAsync(u.Id) ?? throw Missing();
                p.TestProfile = input.Action == "test-profile";
                if (p.TestProfile) { p.Featured = false; p.VeganVerified = false; u.Moderator = false; }
            }
            else throw Missing();
        }
        await db.SaveChangesAsync();
        if (reportAction) lifecycle.RecordSubject(input.Action == "dismiss" ? LifecycleEvent.ReportDismissed : LifecycleEvent.ReportResolved, "report", input.Id, me.Id);
        else lifecycle.Record(ModerationEvent(input.Action), input.Id, me.Id);
        affected.UnionWith(await db.Accounts.Where(a => a.Admin && !a.Suspended).Select(a => a.Id).ToListAsync()); await changes.Changed(affected.ToArray()); return new Ok();
    }

    private async Task<Ok> RemoveReportedForumPost(Guid reportId, Guid adminId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var discussionId = await db.Reports.Where(r => r.Id == reportId).Select(r => r.ForumThreadId).SingleOrDefaultAsync();
        if (discussionId is not { } threadId) throw Missing();
        await PairLock(ForumService.LockKey(threadId));
        var report = await db.Reports.SingleOrDefaultAsync(r => r.Id == reportId && r.ForumThreadId == threadId && !r.Resolved)
            ?? throw Missing();
        report.Resolved = true;
        report.ResolvedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var images = report.ForumPostId is { } reported
            ? await db.ForumPosts.Where(p => p.Id == reported && p.ThreadId == threadId).Select(p => p.Images).SingleOrDefaultAsync() ?? []
            : await ForumImageFiles.InDiscussion(db, threadId, CancellationToken.None);
        if (report.ForumPostId is { } replyId)
            await db.ForumPosts.Where(p => p.Id == replyId && p.ThreadId == threadId).ExecuteDeleteAsync();
        else
            await db.ForumThreads.Where(t => t.Id == threadId).ExecuteDeleteAsync();
        await tx.CommitAsync();
        await ForumImageFiles.DeleteUnused(db, config, images, CancellationToken.None);
        lifecycle.RecordSubject(LifecycleEvent.ReportResolved, "report", reportId, adminId);
        var admins = await db.Accounts.Where(a => a.Admin && !a.Suspended).Select(a => a.Id).ToArrayAsync();
        await changes.Changed(ChangeArea.Notifications, admins);
        return new();
    }
    private static LifecycleEvent ModerationEvent(string action) => action switch
    {
        "suspend" => LifecycleEvent.MemberSuspended, "restore" => LifecycleEvent.MemberRestored,
        "grant-admin" => LifecycleEvent.AdminGranted, "revoke-admin" => LifecycleEvent.AdminRevoked,
        "grant-moderator" => LifecycleEvent.ModeratorGranted, "revoke-moderator" => LifecycleEvent.ModeratorRevoked,
        "feature" => LifecycleEvent.ProfileFeatured, "unfeature" => LifecycleEvent.ProfileUnfeatured,
        "test-profile" => LifecycleEvent.TestProfileMarked, "normal-profile" => LifecycleEvent.TestProfileCleared,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
    public async Task<Ok> RequestProfileChanges(ProfileFeedbackInput input)
    {
        var admin = await User(admin: true);
        var note = Text(input.Note, 500, true);
        await using var tx = await db.Database.BeginTransactionAsync();
        await UserLock(input.Id);
        var profile = await db.Profiles.FindAsync(input.Id) ?? throw Missing();
        profile.ReviewNote = note;
        profile.ReviewedBy = admin.Id;
        profile.ReviewedAt = DateTimeOffset.UtcNow;
        Notice(profile.Id, "profile-changes-requested", "The community team requested changes to your profile: " + note, "/settings/profile");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        lifecycle.Record(LifecycleEvent.ProfileChangesRequested, profile.Id, admin.Id);
        await changes.Changed(ChangeArea.Profiles | ChangeArea.Notifications, new[] { profile.Id, admin.Id }.Distinct().ToArray());
        return new Ok();
    }

    public async Task<Ok> ReviewProfile(VeganVerificationInput input, bool moderator = false)
    {
        var reviewer = await User(admin: !moderator, moderator: moderator);
        await using var tx = await db.Database.BeginTransactionAsync();
        await UserLock(input.Id);
        var profile = await db.Profiles.FindAsync(input.Id) ?? throw Missing();
        if (!reviewer.Admin && profile.TestProfile) throw Denied();
        var account = await db.Accounts.FindAsync(profile.Id) ?? throw Missing();
        if (input.Confirm && (profile.IsVegan != true || account.Suspended || !BasicProfile.IsComplete(profile)))
            throw new ApiException(409, "Only an active member with a complete profile and vegan status can be confirmed.");
        var request = await db.VerificationRequests.SingleOrDefaultAsync(r => r.ApplicantId == profile.Id && r.Status == VerificationState.UnderReview);
        if ((!reviewer.Admin || input.RequestId.HasValue) && (request == null || request.Id != input.RequestId))
            throw new ApiException(409, "This request has changed. Refresh the review queue.");
        if (!reviewer.Admin && !await ReviewableProfiles().AnyAsync(p => p.Id == profile.Id))
            throw new ApiException(409, "This request needs a social profile or a confirmation from a verified vegan before review.");
        if (!input.Confirm && !profile.VeganVerified && request == null)
            throw new ApiException(409, "There is no active verification request to review.");
        if (request != null)
        {
            request.Status = input.Confirm ? VerificationState.Verified : VerificationState.ChangesRequested;
            request.Feedback = input.Confirm ? null : Text(input.Note, 500, true);
            request.Resolved = DateTimeOffset.UtcNow; request.ReviewedBy = reviewer.Id;
        }
        var wasVerified = profile.VeganVerified;
        profile.VeganVerified = input.Confirm;
        profile.ReviewNote = input.Confirm ? null : Text(input.Note, 500, true);
        profile.ReviewedBy = reviewer.Id; profile.ReviewedAt = DateTimeOffset.UtcNow;
        if (!input.Confirm) account.Moderator = false;
        Notice(profile.Id, input.Confirm ? "vegan-confirmed" : "vegan-verification-removed",
            input.Confirm ? "Your vegan status has been verified." : "Your vegan status is unverified: " + profile.ReviewNote, "/settings/profile");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        lifecycle.Record(input.Confirm ? LifecycleEvent.VeganConfirmed : wasVerified ? LifecycleEvent.VeganVerificationRemoved : LifecycleEvent.VeganVerificationFeedback, profile.Id, reviewer.Id);
        if (input.Confirm && !wasVerified) await activity.Count(ActivityKind.VeganVerified, profile.Id);
        var recipients = await verification.Reviewers(profile.TestProfile);
        if (request != null) recipients.AddRange(await db.VerificationReferrals.Where(r => r.RequestId == request.Id && r.ReferrerId != null).Select(r => r.ReferrerId!.Value).ToListAsync());
        await changes.Changed(ChangeArea.Profiles | ChangeArea.Notifications | ChangeArea.Messaging, recipients.Append(input.Id).Distinct().ToArray());
        return new Ok();
    }
}
