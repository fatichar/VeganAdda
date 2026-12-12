using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Shared;
using VeganAdda.Web.Observability;

namespace VeganAdda.Web.Features.Moderation;

public sealed class ReportDiscussionService(FeatureContext context, LifecycleEvents lifecycle) : FeatureService(context)
{
    private const int PageSize = 20;
    private const int ReporterReplyLimit = 200;

    public async Task<Page<ReportSummary>> MyReports(int page)
    {
        var reporter = await User();
        var reports = db.Reports.Where(r => r.ReporterId == reporter.Id);
        var total = await reports.CountAsync();
        page = Math.Clamp(page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var rows = await reports.OrderByDescending(r => r.Created).ThenByDescending(r => r.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(r => new ReportSummary(r.Id, r.Reason, r.Resolved, r.Created)).ToListAsync();
        return new(rows, total, page, PageSize);
    }

    public async Task<ReportDiscussion> Get(Guid id, int page, bool asAdmin)
    {
        var actor = await User(admin: asAdmin);
        var report = await FindReport(id, actor.Id, asAdmin);
        Account? reporter = asAdmin ? await db.Accounts.FindAsync(report.ReporterId) : actor;
        var reporterName = reporter == null ? "Deleted account"
            : string.IsNullOrWhiteSpace(reporter.Name) ? "Member without a name" : reporter.Name;
        var messages = db.ReportMessages.Where(m => m.ReportId == id);
        var total = await messages.CountAsync();
        page = Math.Clamp(page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var rows = await messages.OrderByDescending(m => m.Created).ThenByDescending(m => m.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(m => new ReportMessageView(m.Id, m.FromTeam, m.Message, m.Created)).ToListAsync();
        rows.Reverse();
        return new(new(report.Id, report.Reason, report.Resolved, report.Created, asAdmin && report.Dismissed),
            new(rows, total, page, PageSize), reporter is { Suspended: false }, asAdmin ? reporterName : null);
    }

    public async Task<Ok> MarkRead(Guid id, ReportReadInput input, bool asAdmin)
    {
        var actor = await User(admin: asAdmin);
        var report = await FindReport(id, actor.Id, asAdmin);
        if (report.ReporterId is not { } reporterId) return new Ok();

        await using var tx = await db.Database.BeginTransactionAsync();
        await UserLock(reporterId);
        var url = NoticeUrl(id, asAdmin);
        var seenThrough = input.SeenThrough.ToUniversalTime();
        var marked = await db.Notifications
            .Where(n => n.UserId == actor.Id && n.ReportId == id && n.Kind == ReportNotification.Kind
                && n.Url == url && !n.Read
                && !db.ReportMessages.Any(m => m.ReportId == id && m.Created > seenThrough))
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.Read, true));
        await tx.CommitAsync();
        if (marked > 0) await changes.Changed(ChangeArea.Notifications, actor.Id);
        return new Ok();
    }

    public async Task<Ok> Reply(Guid id, ReportReplyInput input, bool asAdmin)
    {
        var actor = await User(admin: asAdmin);
        var message = Text(input.Message, ReportReplyInput.MaxLength, true);
        if (input.RequestId == Guid.Empty) throw new ApiException(400, "Send the reply from the report form.");

        var report = await FindReport(id, actor.Id, asAdmin);
        if (report.ReporterId is not { } reporterId) throw ReporterUnavailable();
        await using var tx = await db.Database.BeginTransactionAsync();
        await UserLock(reporterId);
        // Match account deletion's lock order and hold the report through the message insert.
        report = await db.Reports.FromSqlInterpolated($"""
            SELECT * FROM "Reports" WHERE "Id" = {id} FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync() ?? throw Missing();
        if (report.ReporterId != reporterId) throw ReporterUnavailable();

        var existing = await db.ReportMessages.SingleOrDefaultAsync(m =>
            m.ReportId == id && m.FromTeam == asAdmin && m.RequestId == input.RequestId);
        if (existing != null)
        {
            if (existing.Message != message) throw new ApiException(409, "This reply request has already been used.");
            return new Ok();
        }
        if (!await db.Accounts.AnyAsync(a => a.Id == reporterId && !a.Suspended))
            throw ReporterUnavailable();

        if (!asAdmin && await db.ReportMessages.Where(m => m.ReportId == id && !m.FromTeam)
            .CountAsync() >= ReporterReplyLimit)
            throw new ApiException(409, "This report has reached its reply limit.");

        db.ReportMessages.Add(new()
        {
            ReportId = id, RequestId = input.RequestId, FromTeam = asAdmin,
            AdminId = asAdmin ? actor.Id : null, Message = message
        });
        var otherAdmins = await db.Accounts.Where(a => a.Admin && !a.Suspended && a.Id != actor.Id)
            .Select(a => a.Id).ToArrayAsync();
        Guid[] recipients = asAdmin ? (reporterId == actor.Id ? [] : [reporterId]) : otherAdmins;
        var url = NoticeUrl(id, asAdmin: !asAdmin);
        var pending = await db.Notifications.Where(n => n.ReportId == id && n.Kind == ReportNotification.Kind
                && n.Url == url && !n.Read && recipients.Contains(n.UserId))
            .Select(n => n.UserId).ToListAsync();
        var notice = asAdmin ? $"Community team replied to your report ({report.Reason})."
            : $"A reporter replied to a report ({report.Reason}).";
        db.Notifications.AddRange(recipients.Except(pending).Select(recipient => new Notification
        {
            UserId = recipient, ReportId = id, Kind = ReportNotification.Kind, Text = notice, Url = url
        }));
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        if (asAdmin) lifecycle.RecordSubject(LifecycleEvent.ReportReplied, "report", id, actor.Id);
        await changes.Changed(ChangeArea.ReportDiscussions, [.. otherAdmins.Append(reporterId).Distinct()]);
        if (recipients.Length > 0) await changes.Changed(ChangeArea.Notifications, recipients);
        return new Ok();
    }

    private async Task<Report> FindReport(Guid id, Guid actor, bool asAdmin) =>
        await db.Reports.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && (asAdmin || r.ReporterId == actor))
        ?? throw Missing();

    private static string NoticeUrl(Guid id, bool asAdmin) =>
        asAdmin ? ReportNotification.AdminPathPrefix + id : $"/settings/reports/{id}";

    private static ApiException ReporterUnavailable() => new(409, "The reporter’s account is unavailable.");
}
