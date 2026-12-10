using VeganAdda.Contracts;

namespace VeganAdda.Tests;

public sealed class ForumQuoteTests
{
    [Fact]
    public void Quotes_can_be_answered_one_by_one()
    {
        var draft = "My take:\n";
        draft = ForumQuotes.Append(draft, "Asha", "Tofu is best.\r\n\r\nAlways.") + "Agreed.";
        draft = ForumQuotes.Append(draft, "Ben", "Try tempeh") + "I will.";

        Assert.Equal(new ForumTextBlock[]
        {
            new(false, null, "My take:"),
            new(true, "Asha", "Tofu is best.\n\nAlways."),
            new(false, null, "Agreed."),
            new(true, "Ben", "Try tempeh"),
            new(false, null, "I will.")
        }, ForumQuotes.Parse(draft));
        Assert.Equal("My take:\n\nAgreed.\n\nI will.", ForumQuotes.OwnWords(draft));
    }

    [Fact]
    public void A_private_reply_links_back_to_the_quoted_post()
    {
        var link = ForumQuotes.PostLink(Guid.NewGuid(), Guid.NewGuid());
        var message = ForumQuotes.ForPrivateMessage("Asha", new string('a', 900), link, "Crisp tofu?") + "\n\nCan I have the recipe?";

        var blocks = ForumQuotes.Parse(message);
        Assert.Equal(link, blocks[0].Source);
        Assert.Equal("Asha", blocks[0].QuotedAuthor);
        Assert.Equal("Crisp tofu?", blocks[0].Thread);
        Assert.Equal(501, blocks[0].Text.Length);
        Assert.Equal("Can I have the recipe?", ForumQuotes.Preview(message));
    }

    [Fact]
    public void A_quote_carries_its_link_through_any_edit()
    {
        var link = ForumQuotes.PostLink(Guid.NewGuid(), Guid.NewGuid());
        var draft = ForumQuotes.Append("", "Asha", "Press the tofu", link) + "Agreed.";
        var edited = draft.Replace("Press the tofu", "**Press** all of the tofu");

        var quote = ForumQuotes.Parse(edited)[0];

        Assert.Equal(link, quote.Source);
        Assert.Equal("Asha", quote.QuotedAuthor);
        Assert.Equal("**Press** all of the tofu", quote.Text);
        Assert.Equal(edited.Length - link.Length - 3, ForumQuotes.LengthWithoutLinks(edited));
    }

    [Theory]
    [InlineData("**bold** _italic_ ++under++ ~~gone~~", "<strong>bold</strong> <em>italic</em> <u>under</u> <s>gone</s>")]
    [InlineData("**_both_**", "<strong><em>both</em></strong>")]
    [InlineData("**a _b** c_", "<strong>a <em>b</em></strong><em> c</em>")]
    [InlineData("2 ** 3 is eight", "2 ** 3 is eight")]
    [InlineData("<img src=x onerror=alert(1)> **<b>**", "&lt;img src=x onerror=alert(1)&gt; <strong>&lt;b&gt;</strong>")]
    public void Formatting_is_rendered_safely(string stored, string html) => Assert.Equal(html, ForumFormat.ToHtml(stored));

    [Fact]
    public void Typed_symbols_stay_as_typed_and_formatting_can_be_removed()
    {
        const string typed = @"C++ and snake_case_name cost ~~5 * 2 \ 1";

        Assert.Equal(typed, ForumFormat.ToPlain(ForumFormat.Escape(typed)));
        Assert.Equal("bold and italic", ForumFormat.ToPlain("**bold** and _italic_"));
    }

    [Fact]
    public void The_editor_shows_quotes_inline_with_the_address_hidden()
    {
        var link = ForumQuotes.PostLink(Guid.NewGuid(), Guid.NewGuid());

        var html = ForumFormat.ToEditorHtml(ForumQuotes.Append("", "<Asha>", "**Hi**", link));

        Assert.Contains($"data-link=\"{link}\"", html);
        Assert.Contains($"<a href=\"{link}\">&lt;Asha&gt; wrote:</a>", html);
        Assert.Contains("<div class=\"quote-text\"><strong>Hi</strong></div></blockquote><div><br></div>", html);
    }

    [Theory]
    [InlineData("> Asha wrote:\n> Hi\n> https://example.com/forum")]
    [InlineData("> Asha wrote:\n> Hi\n> /forum/../signin?post=1")]
    public void Only_forum_post_addresses_become_quote_links(string message)
    {
        Assert.Null(Assert.Single(ForumQuotes.Parse(message)).Source);
        Assert.Equal(message, ForumQuotes.Preview(message));
    }

    [Fact]
    public void Ordinary_text_is_not_treated_as_a_quote()
    {
        var block = Assert.Single(ForumQuotes.Parse(">:( 2 > 1"));

        Assert.False(block.IsQuote);
        Assert.Equal(">:( 2 > 1", block.Text);
    }
}
