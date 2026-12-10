using System.Globalization;
using System.Net;
using System.Text;

namespace VeganAdda.Contracts;

/// <summary>
/// The emoji that VeganAdda draws with its own artwork: Google's Noto emoji (CC BY 4.0), kept in
/// the UI project's wwwroot/emoji. Posts and messages still store the ordinary characters; any
/// other emoji is drawn by the reader's device.
/// </summary>
public static class ForumEmoji
{
    public static readonly IReadOnlyList<string> All =
    [
        "🙂", "😀", "😂", "🥰", "😍", "😋", "😎", "🤔", "😅", "😢", "😮", "🙄",
        "👍", "👎", "👏", "🙏", "🙌", "💪", "👀", "🤝", "❤️", "💚", "🔥", "✨",
        "🎉", "✅", "❓", "💡", "🌱", "🌿", "🥦", "🥑", "🥕", "🍲", "🍰", "🐮"
    ];

    private static readonly HashSet<string> Known = [.. All];

    /// <summary>The name of an emoji's files and style rule.</summary>
    public static string Code(string emoji) => string.Join('_', emoji.EnumerateRunes().Select(rune => rune.Value.ToString("x")));

    /// <summary>The motionless picture, used while choosing and writing.</summary>
    public static string StillImage(string emoji) => $"/_content/VeganAdda.UI/emoji/{Code(emoji)}.svg";

    /// <summary>
    /// Text as HTML with its emoji animated. The character stays in the page under the picture,
    /// so selecting, copying and screen readers still get it.
    /// </summary>
    public static string ToHtml(string text) =>
        Replace(text, emoji => $"<span class=\"emoji emoji-{Code(emoji)}\">{WebUtility.HtmlEncode(emoji)}</span>");

    /// <summary>Text as HTML for the text box, where each emoji is a single picture the cursor moves past.</summary>
    internal static string ToEditorHtml(string text) =>
        Replace(text, emoji => $"<img class=\"emoji\" src=\"{StillImage(emoji)}\" alt=\"{WebUtility.HtmlEncode(emoji)}\">");

    private static string Replace(string text, Func<string, string> draw)
    {
        var html = new StringBuilder();
        var plain = new StringBuilder();
        // Whole symbols, so that variations such as skin tones are left as they are.
        var symbols = StringInfo.GetTextElementEnumerator(text);
        while (symbols.MoveNext())
        {
            var symbol = symbols.GetTextElement();
            if (!Known.Contains(symbol))
            {
                plain.Append(symbol);
                continue;
            }
            html.Append(WebUtility.HtmlEncode(plain.ToString())).Append(draw(symbol));
            plain.Clear();
        }
        return html.Append(WebUtility.HtmlEncode(plain.ToString())).ToString();
    }
}
