using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Shared;

namespace VeganAdda.Web.Features.Notifications;

public sealed class NotificationsService(FeatureContext context) : FeatureService(context)
{
    private IQueryable<Notification> VisibleNotices(Account viewer)
    {
        var owned = db.Notifications.Where(n => n.UserId == viewer.Id);
        return viewer.Admin ? owned : owned.Where(n => n.Kind != ReportNotification.Kind
            || !n.Url.StartsWith(ReportNotification.AdminPathPrefix));
    }

    private IQueryable<Notification> ActiveNotices(Account viewer) =>
        VisibleNotices(viewer).Where(n => n.DeleteUndoId == null);

    private IQueryable<Notification> ListedNotices(Account viewer) =>
        ActiveNotices(viewer).Where(n => n.Kind != "message");

    public async Task<UnreadCounts> Unread()
    {
        var me = await User(allowIncomplete: true);
        var complete = await db.Profiles.Where(BasicProfile.Complete).AnyAsync(p => p.Id == me.Id);
        if (!complete && !me.Admin) throw new ApiException(409, "Complete your basic profile first to use VeganAdda.");
        var pending = me.Admin
            ? await VerificationReview.Awaiting(db).CountAsync()
                + await db.Events.CountAsync(e => e.PendingReview)
                + await db.Reports.CountAsync(r => !r.Resolved)
            : 0;
        if (!complete) return new(0, 0, pending);
        var messages = await (from message in db.Messages
                              join relationship in db.Relationships on message.Conversation equals relationship.Key
                              where message.SenderId != me.Id &&
                                  ((relationship.A == me.Id && message.Id > relationship.ReadA) ||
                                   (relationship.B == me.Id && message.Id > relationship.ReadB))
                              select message.Id).CountAsync();
        return new UnreadCounts(messages, await ListedNotices(me).CountAsync(n => !n.Read), pending);
    }

    public static NotificationSelection? ReadSelection(JsonElement? body) =>
        body is { ValueKind: not JsonValueKind.Null } ? Read<NotificationSelection>(body) : null;

    public async Task<Ok> MarkRead(NotificationSelection? selection)
    {
        var me = await User();
        var unread = ActiveNotices(me).Where(n => !n.Read);
        if (selection != null)
        {
            ValidateSelection(selection);
            if (!selection.All) unread = unread.Where(n => selection.Ids.Contains(n.Id));
        }
        if (await unread.ExecuteUpdateAsync(s => s.SetProperty(n => n.Read, true)) > 0)
            await changes.Changed(ChangeArea.Notifications, me.Id);
        return new Ok();
    }

    public async Task<Ok> MarkOneRead(Guid id)
    {
        var me = await User();
        if (await ActiveNotices(me).Where(n => n.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Read, true)) == 0)
            throw Missing();
        await changes.Changed(ChangeArea.Notifications, me.Id);
        return new Ok();
    }

    public async Task<NotificationDeletion> DeleteRead(NotificationSelection selection)
    {
        var me = await User();
        ValidateSelection(selection);
        var read = ListedNotices(me).Where(n => n.Read);
        if (!selection.All) read = read.Where(n => selection.Ids.Contains(n.Id));
        var undoId = Guid.NewGuid();
        var undoUntil = DateTimeOffset.UtcNow.AddMinutes(5);
        var deleted = await read.ExecuteUpdateAsync(s => s
            .SetProperty(n => n.DeleteUndoId, (Guid?)undoId)
            .SetProperty(n => n.DeleteUndoUntil, (DateTimeOffset?)undoUntil));
        if (deleted == 0) return new(0, null);
        await changes.Changed(ChangeArea.Notifications, me.Id);
        return new(deleted, undoId);
    }

    public async Task<NotificationRestore> Restore(Guid undoId)
    {
        var me = await User();
        var now = DateTimeOffset.UtcNow;
        var restored = await VisibleNotices(me)
            .Where(n => n.DeleteUndoId == undoId && n.DeleteUndoUntil > now)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.DeleteUndoId, (Guid?)null)
                .SetProperty(n => n.DeleteUndoUntil, (DateTimeOffset?)null));
        if (restored > 0) await changes.Changed(ChangeArea.Notifications, me.Id);
        return new(restored);
    }

    private static void ValidateSelection(NotificationSelection selection)
    {
        if (selection.Ids == null || selection.Ids.Length > 100 || (!selection.All && selection.Ids.Length == 0))
            throw new ApiException(400, "Select notifications to continue.");
    }

    public async Task<NotificationList> GetNotifications(int page = 1, string? filter = null)
    {
        var me = await User();
        var notifications = ListedNotices(me);
        var counts = await notifications.GroupBy(n => n.Read)
            .Select(g => new { Read = g.Key, Count = g.Count() }).ToListAsync();
        var unread = counts.SingleOrDefault(c => !c.Read)?.Count ?? 0;
        var read = counts.SingleOrDefault(c => c.Read)?.Count ?? 0;
        var filtered = filter switch
        {
            "read" => notifications.Where(n => n.Read),
            "unread" => notifications.Where(n => !n.Read),
            _ => notifications
        };
        var total = filter switch { "read" => read, "unread" => unread, _ => read + unread };
        const int pageSize = 20;
        page = Math.Clamp(page, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
        var notices = await filtered.OrderByDescending(n => n.Created).ThenByDescending(n => n.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(n => new Notice(n.Id, n.Kind, n.Text, n.Url, n.Read, n.Created)).ToListAsync();
        return new NotificationList(notices, unread, total, page, pageSize) { Read = read };
    }
}
