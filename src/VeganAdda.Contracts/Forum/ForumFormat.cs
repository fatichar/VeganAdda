using System.Net;
using System.Text;

namespace VeganAdda.Contracts;

/// <summary>
/// Formatting in forum posts: **bold**, _italic_, ++underline++ and ~~strikethrough~~.
/// A backslash keeps the next of those characters as typed. Everything else is plain text,
/// and all of it is HTML-encoded before it is shown.
/// </summary>
public static class ForumFormat
{
    private const string Special = "\\*_+~";
    private static readonly (string Mark, string Tag)[] Styles = [("**", "strong"), ("_", "em"), ("++", "u"), ("~~", "s")];

    /// <summary>The text as HTML, keeping its line breaks.</summary>
    public static string ToHtml(string text) => string.Join('\n', Lines(text).Select(line => Render(line, ForumEmoji.ToHtml)));

    /// <summary>The words without their formatting.</summary>
    public static string ToPlain(string text) => string.Join('\n', Lines(text).Select(line => Render(line, null)));

    /// <summary>Makes ordinary text safe to put in a post without any of it turning into formatting.</summary>
    public static string Escape(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (Special.Contains(character)) result.Append('\\');
            result.Append(character);
        }
        return result.ToString();
    }

    /// <summary>A post as the contents of the formatted text box, with quotes shown inline.</summary>
    public static string ToEditorHtml(string post)
    {
        var html = new StringBuilder();
        var blocks = ForumQuotes.Parse(post);
        foreach (var block in blocks)
        {
            if (!block.IsQuote)
            {
                foreach (var line in Lines(block.Text))
                    html.Append("<div>").Append(line.Length == 0 ? "<br>" : Render(line, ForumEmoji.ToEditorHtml)).Append("</div>");
                continue;
            }
            var author = WebUtility.HtmlEncode(block.QuotedAuthor ?? "");
            var link = WebUtility.HtmlEncode(block.Source ?? "");
            html.Append($"<blockquote data-author=\"{author}\" data-link=\"{link}\"><div class=\"quote-title\" contenteditable=\"false\">")
                .Append(author.Length == 0 ? "<span>Quote</span>" : link.Length == 0 ? $"<span>{author} wrote:</span>" : $"<a href=\"{link}\">{author} wrote:</a>")
                .Append("<button type=\"button\" data-remove-quote aria-label=\"Remove quote\">×</button></div><div class=\"quote-text\">")
                .AppendJoin("<br>", Lines(block.Text).Select(line => Render(line, ForumEmoji.ToEditorHtml)))
                .Append("</div></blockquote>");
        }
        // Somewhere to type the answer.
        if (blocks.Count > 0 && blocks[^1].IsQuote) html.Append("<div><br></div>");
        return html.ToString();
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    /// <param name="draw">Turns a run of text into HTML, or null to leave out the formatting.</param>
    private static string Render(string line, Func<string, string>? draw)
    {
        // Split into text and style marks.
        var parts = new List<(string Text, string? Tag)>();
        var plain = new StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\' && i + 1 < line.Length && Special.Contains(line[i + 1]))
            {
                plain.Append(line[++i]);
                continue;
            }
            var style = Array.Find(Styles, s => string.CompareOrdinal(line, i, s.Mark, 0, s.Mark.Length) == 0);
            if (style.Mark is null)
            {
                plain.Append(line[i]);
                continue;
            }
            Flush();
            parts.Add((style.Mark, style.Tag));
            i += style.Mark.Length - 1;
        }
        Flush();

        var result = new StringBuilder();
        var open = new List<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            var (text, tag) = parts[i];
            if (tag is not null && open.LastIndexOf(tag) is var at and >= 0)
            {
                // Close anything opened inside this style, then open it again so tags stay nested.
                var inner = open.Skip(at + 1).ToArray();
                for (var j = open.Count - 1; j >= at; j--) Tag($"</{open[j]}>");
                open.RemoveRange(at, open.Count - at);
                foreach (var again in inner)
                {
                    Tag($"<{again}>");
                    open.Add(again);
                }
            }
            else if (tag is not null && parts.FindIndex(i + 1, part => part.Tag == tag) >= 0)
            {
                Tag($"<{tag}>");
                open.Add(tag);
            }
            else
            {
                // Ordinary text, including a mark that is never closed.
                result.Append(draw is null ? text : draw(text));
            }
        }
        return result.ToString();

        void Tag(string value)
        {
            if (draw is not null) result.Append(value);
        }

        void Flush()
        {
            if (plain.Length == 0) return;
            parts.Add((plain.ToString(), null));
            plain.Clear();
        }
    }
}
