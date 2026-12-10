using System.Text.RegularExpressions;

namespace VeganAdda.Contracts;

/// <param name="Source">The forum post a quote came from, as an in-app link.</param>
/// <param name="Thread">The title of that post's discussion, when the quote carries it.</param>
public record ForumTextBlock(bool IsQuote, string? QuotedAuthor, string Text, string? Source = null, string? Thread = null);

/// <summary>
/// Posts are stored as text. Lines starting with "&gt; " are a quote, and a first quoted line
/// such as "&gt; Asha wrote (/forum/…?post=…):" names who is being quoted and links to their post.
/// A quote in a private message instead ends with a quoted line holding the link and the
/// discussion's title. Formatting within the lines is described by <see cref="ForumFormat"/>.
/// </summary>
public static partial class ForumQuotes
{
    private const int PrivateExcerptLength = 500;

    // Only these exact shapes become links, so a quote can never disguise another address.
    [GeneratedRegex(@"^(?<author>.+?) wrote(?: \((?<link>/forum/[0-9a-fA-F-]{36}\?post=[0-9a-fA-F-]{36})\))?:$")]
    private static partial Regex HeaderPattern();

    [GeneratedRegex(@"^(?<link>/forum/[0-9a-fA-F-]{36}\?post=[0-9a-fA-F-]{36})(?: (?<thread>.+))?$")]
    private static partial Regex PostLinkPattern();

    public static string PostLink(Guid discussion, Guid post) => $"/forum/{discussion:D}?post={post:D}";

    /// <summary>A short quote of a forum post to put at the top of a private message.</summary>
    public static string ForPrivateMessage(string author, string text, string link, string thread)
    {
        text = text.Trim();
        if (text.Length > PrivateExcerptLength)
        {
            var end = char.IsHighSurrogate(text[PrivateExcerptLength - 1]) ? PrivateExcerptLength - 1 : PrivateExcerptLength;
            text = text[..end].TrimEnd() + "…";
        }
        return $"{Append("", author, text).TrimEnd()}\n> {link} {thread.ReplaceLineEndings(" ").Trim()}".TrimEnd();
    }

    /// <summary>What to show for a message in the inbox: the reply itself rather than the post it quotes.</summary>
    public static string Preview(string message)
    {
        var blocks = Parse(message);
        if (!blocks.Any(block => block.Source is not null)) return message;
        var reply = string.Join(' ', blocks.Where(block => !block.IsQuote).Select(block => block.Text));
        return reply.Length > 0 ? reply : "Quoted a forum post";
    }

    public static IReadOnlyList<ForumTextBlock> Parse(string body)
    {
        var blocks = new List<ForumTextBlock>();
        var lines = new List<string>();
        var quoting = false;
        foreach (var line in body.ReplaceLineEndings("\n").Split('\n'))
        {
            var quoted = IsQuoted(line);
            if (quoted != quoting)
            {
                Finish();
                quoting = quoted;
            }
            lines.Add(!quoted ? line : line.Length > 1 ? line[2..] : "");
        }
        Finish();
        return blocks;

        void Finish()
        {
            string? author = null, source = null, thread = null;
            if (quoting && lines.Count > 1 && PostLinkPattern().Match(lines[^1]) is { Success: true } link)
            {
                source = link.Groups["link"].Value;
                if (link.Groups["thread"].Success) thread = link.Groups["thread"].Value;
                lines.RemoveAt(lines.Count - 1);
            }
            if (quoting && lines.Count > 1 && HeaderPattern().Match(lines[0]) is { Success: true } header)
            {
                author = header.Groups["author"].Value;
                if (header.Groups["link"].Success) source = header.Groups["link"].Value;
                lines.RemoveAt(0);
            }
            var text = string.Join('\n', lines).Trim('\n');
            if (!string.IsNullOrWhiteSpace(text)) blocks.Add(new(quoting, author, text, source, thread));
            lines.Clear();
        }
    }

    /// <summary>How much of a post counts towards its length limit: everything but the quote links.</summary>
    public static int LengthWithoutLinks(string body) =>
        body.Length - body.Split('\n').Select(line => line.TrimEnd('\r'))
            .Where(line => IsQuoted(line) && line.Length > 2)
            .Select(line => HeaderPattern().Match(line[2..]).Groups["link"])
            .Sum(link => link.Success ? link.Length + " ()".Length : 0);

    private static bool IsQuoted(string line) => line == ">" || line.StartsWith("> ", StringComparison.Ordinal);

    /// <summary>The post without the passages it quoted from others.</summary>
    public static string OwnWords(string body) =>
        string.Join("\n\n", Parse(body).Where(block => !block.IsQuote).Select(block => block.Text));

    /// <summary>Adds a quote to the end of a draft, leaving the cursor line free for the answer.</summary>
    public static string Append(string draft, string author, string text, string? link = null)
    {
        var quote = string.Join('\n', text.ReplaceLineEndings("\n").Trim().Split('\n')
            .Select(line => string.IsNullOrWhiteSpace(line) ? ">" : "> " + line.TrimEnd()));
        var before = draft.TrimEnd();
        var address = link is null ? "" : $" ({link})";
        return $"{(before.Length == 0 ? "" : before + "\n\n")}> {author.ReplaceLineEndings(" ")} wrote{address}:\n{quote}\n\n";
    }
}
