namespace VeganAdda.UI;

/// <summary>
/// Carries a forum quote to the chat it is meant for. It stays in memory so that
/// post text never appears in an address or in browser storage.
/// </summary>
public sealed class PrivateReplyDraft
{
    private string? key, quote;

    public void Set(string conversation, string text) => (key, quote) = (conversation, text);
    public string? For(string? conversation) => conversation == key ? quote : null;
    public void Clear() => key = quote = null;
}
