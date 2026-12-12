using System.Net.Mail;
using VeganAdda.Web.Services;

namespace VeganAdda.Tests;

public class SanctionEmailTests
{
    [Fact]
    public void Suspension_email_states_the_end_date_and_reason_and_encodes_html()
    {
        var email = new SanctionEmail("Alex <b>", false, new DateTimeOffset(2027, 1, 12, 9, 30, 0, TimeSpan.Zero), "Sent <script>spam</script> links.");
        using var message = SanctionEmailSender.Compose(new MailAddress("hello@veganadda.test", "VeganAdda"), new MailAddress("member@example.com"), email, "https://veganadda.test");

        Assert.Equal("Your VeganAdda account has been suspended", message.Subject);
        Assert.Equal(["text/plain", "text/html"], message.AlternateViews.Select(v => v.ContentType.MediaType));
        var text = SanctionEmailSender.PlainText(email, "https://veganadda.test/signin");
        Assert.Contains("suspended until 12 January 2027, 09:30 UTC", text);
        Assert.Contains("Reason: Sent <script>spam</script> links.", text);
        Assert.Contains("https://veganadda.test/signin", text);
        var html = SanctionEmailSender.Html(email, "https://veganadda.test/signin");
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Sent &lt;script&gt;spam&lt;/script&gt; links.", html);
        Assert.Contains("Hello Alex &lt;b&gt;,", html);
    }

    [Fact]
    public void Ban_email_says_the_ban_is_permanent()
    {
        var email = new SanctionEmail("Alex", true, null, "Harassment.");
        Assert.Equal("Your VeganAdda account has been banned", SanctionEmailSender.Subject(email));
        Assert.Contains("permanently banned", SanctionEmailSender.PlainText(email, "https://veganadda.test/signin"));
    }
}
