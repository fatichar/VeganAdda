using System.Text.Json;
using System.Text.RegularExpressions;
using VeganAdda.Contracts;

namespace VeganAdda.UI;

/// <summary>
/// What search engines read about a discussion: a short summary for the results page and
/// schema.org DiscussionForumPosting data, which lets them show it as a forum thread.
/// </summary>
public static partial class ForumStructuredData
{
    private const int SummaryLength = 160;

    /// <summary>The post's own words without formatting or quotes, cut to fit a search result.</summary>
    public static string Summary(string body, string fallback)
    {
        var text = Plain(body);
        if (text.Length == 0) return fallback;
        if (text.Length <= SummaryLength) return text;
        var cut = text.LastIndexOf(' ', SummaryLength - 1);
        return text[..(cut > SummaryLength / 2 ? cut : SummaryLength - 1)].TrimEnd(' ', ',', '.', ';', ':') + "…";
    }

    /// <summary>A JSON-LD script element for the discussion and the replies on the page.</summary>
    public static string Script(ForumDiscussion discussion, string url)
    {
        var topic = discussion.Topic;
        var data = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "DiscussionForumPosting",
            ["@id"] = url,
            ["url"] = url,
            ["headline"] = topic.Title,
            ["text"] = Plain(discussion.Body) is { Length: > 0 } text ? text : topic.Title,
            ["datePublished"] = topic.Created.ToString("O"),
            ["author"] = Person(topic.Author),
            ["keywords"] = topic.Tags.Length > 0 ? string.Join(", ", topic.Tags) : null,
            ["articleSection"] = ForumCategories.Name(topic.Category),
            ["image"] = discussion.Images.Length > 0 ? discussion.Images.Select(image => SiteAddress.Origin + image).ToArray() : null,
            ["interactionStatistic"] = new object[]
            {
                Counter("CommentAction", topic.ReplyCount),
                Counter("LikeAction", Math.Max(topic.Score, 0)),
            },
            ["comment"] = discussion.Replies.Items.Select(reply => new Dictionary<string, object?>
            {
                ["@type"] = "Comment",
                ["url"] = $"{url}?post={reply.Id:D}",
                ["text"] = Plain(reply.Body),
                ["datePublished"] = reply.Created.ToString("O"),
                ["author"] = Person(reply.Author),
            }).ToArray(),
        };
        if (topic.LastActivity is { } updated) data["dateModified"] = updated.ToString("O");
        // The default encoder escapes < and >, so no text can close the script element early.
        var json = JsonSerializer.Serialize(data.Where(entry => entry.Value is not null).ToDictionary());
        return $"<script type=\"application/ld+json\">{json}</script>";
    }

    private static Dictionary<string, object> Person(ForumAuthor author) => new() { ["@type"] = "Person", ["name"] = author.Name };

    private static Dictionary<string, object> Counter(string action, int count) => new()
    {
        ["@type"] = "InteractionCounter",
        ["interactionType"] = $"https://schema.org/{action}",
        ["userInteractionCount"] = count,
    };

    private static string Plain(string body) => Spaces().Replace(ForumFormat.ToPlain(ForumQuotes.OwnWords(body)), " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
