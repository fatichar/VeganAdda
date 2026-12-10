using VeganAdda.Contracts;
using Xunit;

namespace VeganAdda.Tests;

public sealed class ForumEmojiTests
{
    [Fact]
    public void Every_listed_emoji_has_its_picture_and_style_rule()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "VeganAdda.slnx"))) root = Path.GetDirectoryName(root)!;
        var wwwroot = Path.Combine(root, "src", "VeganAdda.UI", "wwwroot");
        var styles = File.ReadAllText(Path.Combine(wwwroot, "app.css"));

        Assert.All(ForumEmoji.All, emoji =>
        {
            Assert.True(File.Exists(Path.Combine(wwwroot, "emoji", ForumEmoji.Code(emoji) + ".svg")), emoji);
            Assert.Contains($".emoji-{ForumEmoji.Code(emoji)}{{", styles);
        });
    }

    [Fact]
    public void Listed_emoji_are_drawn_and_the_character_is_kept()
    {
        var html = ForumEmoji.ToHtml("<b> 🔥 ❤️");

        Assert.StartsWith("&lt;b&gt; <span class=\"emoji emoji-1f525\">", html);
        Assert.Contains("<span class=\"emoji emoji-2764_fe0f\">", html);
        Assert.DoesNotContain("<b>", html);
    }

    [Fact]
    public void Variations_without_their_own_picture_are_left_to_the_device()
    {
        Assert.DoesNotContain("<span", ForumEmoji.ToHtml("👍🏽"));
    }
}
