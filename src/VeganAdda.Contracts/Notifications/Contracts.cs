namespace VeganAdda.Contracts;

public record Notice(Guid Id, string Kind, string Text, string Url, bool Read, DateTimeOffset Created);
public record NotificationList(List<Notice> Items, int Unread, int Total = 0, int PageNumber = 1, int PageSize = 20)
{
    public int Read { get; init; }
}
public record NotificationDeletion(int Deleted, Guid? UndoId) : Ok();
public record NotificationRestore(int Restored);
public record NotificationSelection(Guid[] Ids, bool All = false);
public record UnreadCounts(int Messages, int Notifications, int PendingAdminActions = 0);
