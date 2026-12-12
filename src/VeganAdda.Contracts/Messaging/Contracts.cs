namespace VeganAdda.Contracts;

public record Conversation(string Key, string Name, string Photo, string Latest, int Unread, DateTimeOffset? Updated, bool CanMessage, Guid? PersonId = null, bool BlockedByMe = false, bool CanReconnect = false, bool VeganVerified = false, bool ReferralOnly = false);
public record Message(long Id, Guid SenderId, Guid ClientId, string Text, DateTimeOffset SentAt, MessageQuote? Quote = null);
public record MessagePage(List<Message> Items, bool HasOlder, bool CanMessage, bool HasNewer = false);
public record MessageInput(Guid ClientId, string Text, MessageQuoteInput? Quote = null);
public record MessageQuoteInput(long MessageId, int? Start = null, int? Length = null);
public record MessageQuote(long MessageId, Guid? SenderId, string? Text);

public static class MessageQuoting
{
    public static string ReplyText(string message)
    {
        var blocks = ForumQuotes.Parse(message);
        return blocks.Any(block => block.Source is not null)
            ? string.Join("\n", blocks.Where(block => !block.IsQuote).Select(block => block.Text))
            : message;
    }

    public static string? Excerpt(string message, MessageQuoteInput quote)
    {
        var text = ReplyText(message);
        if (quote.Start is null && quote.Length is null) return text;
        if (quote.Start is not int start || quote.Length is not int length
            || start < 0 || length <= 0 || start > text.Length - length) return null;

        var end = start + length;
        if (char.IsLowSurrogate(text[start]) || char.IsHighSurrogate(text[end - 1])) return null;
        return text[start..end];
    }
}
public record ReadInput(long ThroughId);

public record Inbox(Page<Conversation> Chats, Page<ConnectionItem> Requests, Conversation? Selected, ConnectionItem? SelectedRequest);
public interface IMessagingApi
{
    Task<Inbox> GetInbox(int chatPage = 1, int requestPage = 1, string? key = null);
}
