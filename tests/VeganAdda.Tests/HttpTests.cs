using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiaSharp;
using VeganAdda.Contracts;
using VeganAdda.Web.Observability;
using Serilog.Core;
using Serilog.Events;

namespace VeganAdda.Tests;

[Collection("Postgres")]
public class HttpTests : IDisposable
{
    private readonly DatabaseFixture f;
    private readonly WebApplicationFactory<Program> factory;
    private readonly string storage = Path.Combine(Path.GetTempPath(), "veganadda-http-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> oldFirebaseEnvironment = new();
    private readonly CapturedLogs logs = new();
    public HttpTests(DatabaseFixture database)
    {
        f = database;
        SetFirebaseEnvironment("Authentication__Firebase__ProjectId", "test-firebase");
        SetFirebaseEnvironment("Authentication__Firebase__ApiKey", "public-test-key");
        SetFirebaseEnvironment("Authentication__Firebase__AuthDomain", "test-firebase.firebaseapp.com");
        SetFirebaseEnvironment("Authentication__Firebase__AppId", "1:test:web:test");
        SetFirebaseEnvironment("Authentication__Firebase__ProfilePhoneVerificationEnabled", "true");
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            { ["ConnectionStrings:Database"] = f.Connection, ["Development:Enabled"] = "false", ["Development:Seed"] = "false", ["Storage:MediaPath"] = storage, ["Storage:KeysPath"] = Path.Combine(storage, "keys"), ["Authentication:Firebase:ProjectId"] = "test-firebase", ["Authentication:Firebase:ApiKey"] = "public-test-key", ["Authentication:Firebase:AuthDomain"] = "test-firebase.firebaseapp.com", ["Authentication:Firebase:AppId"] = "1:test:web:test" }));
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton(f.ChatEncryption);
                s.AddSingleton<ILogEventSink>(logs);
                var pushWorker = s.FirstOrDefault(d => d.ImplementationType == typeof(VeganAdda.Web.Services.ChatPushWorker));
                if (pushWorker != null) s.Remove(pushWorker);
                s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", _ => { });
                s.PostConfigure<AuthenticationOptions>(o => { o.DefaultAuthenticateScheme = "Test"; o.DefaultChallengeScheme = "Test"; });
                Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.RemoveAll<VeganAdda.Web.Services.IFirebaseIdentityVerifier>(s);
                s.AddSingleton<VeganAdda.Web.Services.IFirebaseIdentityVerifier, TestFirebaseVerifier>();
                Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.RemoveAll<Microsoft.EntityFrameworkCore.DbContextOptions<VeganAdda.Web.Data.CommunityDb>>(s);
                s.AddDbContext<VeganAdda.Web.Data.CommunityDb>(o => Microsoft.EntityFrameworkCore.NpgsqlDbContextOptionsBuilderExtensions.UseNpgsql(o, f.Connection));
            });
        });
    }
    void SetFirebaseEnvironment(string key, string value)
    {
        oldFirebaseEnvironment[key] = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, value);
    }
    HttpClient Client(Guid? id = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (id.HasValue) client.DefaultRequestHeaders.Add("X-Test-User", id.ToString()); return client;
    }
    async Task<HttpResponseMessage> Post(HttpClient c, string path, object body)
    {
        var token = await c.GetFromJsonAsync<Csrf>("/api/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", token!.Token); var response = await c.SendAsync(request); if (!response.IsSuccessStatusCode) throw new Exception($"HTTP {response.StatusCode}: {await response.Content.ReadAsStringAsync()}"); return response;
    }
    [Theory]
    [InlineData("/?utm_source=search", "https://veganadda.com/")]
    [InlineData("/help?utm_source=search", "https://veganadda.com/help")]
    [InlineData("/events", "https://veganadda.com/events")]
    [InlineData("/forum", "https://veganadda.com/forum")]
    [InlineData("/forum?category=food&utm_source=search", "https://veganadda.com/forum?category=food")]
    [InlineData("/forum?sort=top", null)]
    [InlineData("/forum?tag=tofu", null)]
    [InlineData("/forum/new", null)]
    [InlineData("/signin?returnUrl=%2Fmessages", null)]
    [InlineData("/people/00000000-0000-0000-0000-000000000000", null)]
    [InlineData("/events/00000000-0000-0000-0000-000000000000", null)]
    public async Task Search_metadata_canonicalizes_public_pages_and_excludes_member_screens(string path, string? canonical)
    {
        using var client = Client();
        var html = await client.GetStringAsync(path);
        if (canonical is null)
        {
            Assert.Contains("name=\"robots\" content=\"noindex, follow\"", html);
            Assert.DoesNotContain("rel=\"canonical\"", html);
        }
        else
        {
            Assert.Contains($"rel=\"canonical\" href=\"{canonical}\"", html);
            Assert.DoesNotContain("noindex", html);
        }
    }

    [Fact]
    public async Task Search_metadata_canonicalizes_available_events()
    {
        Guid id;
        await using (var db = f.Db())
        {
            var e = new VeganAdda.Web.Data.Gathering { Title = "Canonical test", City = "Pune", Published = true, Start = DateTimeOffset.UtcNow.AddDays(2), End = DateTimeOffset.UtcNow.AddDays(3) };
            db.Events.Add(e); await db.SaveChangesAsync(); id = e.Id;
        }
        using var client = Client();
        var html = await client.GetStringAsync($"/events/{id.ToString("D").ToUpperInvariant()}?utm_source=search");
        Assert.Contains($"rel=\"canonical\" href=\"https://veganadda.com/events/canonical-test-{PublicLinks.Key(id)}\"", html);
        Assert.DoesNotContain("noindex", html);
    }

    [Fact]
    public async Task Signed_out_visitors_and_search_engines_can_read_a_forum_discussion()
    {
        var author = await f.Member(pub: false);
        var id = Guid.NewGuid();
        await f.Feature<VeganAdda.Web.Features.Forum.ForumService, Ok>(author, s => s.SaveTopic(id,
            new("Crispy tofu at home?", "> Someone wrote:\n> quoted words\n\nHow do you get **tofu** crisp without frying </script> it?", "tofu", false, Category: ForumCategories.Food), true));
        using var client = Client();
        var api = await client.GetFromJsonAsync<ForumDiscussion>($"/api/forum/{id}?page=1");
        Assert.Equal("Test Member", api!.Topic.Author.Name);
        Assert.False(api.CanReply);
        var key = PublicLinks.Key(id);
        Assert.Equal(id, (await client.GetFromJsonAsync<ForumDiscussion>($"/api/forum/{key}?page=1"))!.Topic.Id);

        var canonical = $"https://veganadda.com/forum/crispy-tofu-at-home-{key}";
        foreach (var path in new[] { $"/forum/{key}", $"/forum/{id}", $"/forum/old-title-{id}?post={id}", canonical[21..] })
        {
            var html = await client.GetStringAsync(path);
            Assert.Contains($"rel=\"canonical\" href=\"{canonical}\"", html);
            Assert.DoesNotContain("noindex", html);
            Assert.Contains("<title>Crispy tofu at home? · VeganAdda</title>", html);
            Assert.Contains("name=\"description\" content=\"How do you get tofu crisp without frying &lt;/script&gt; it?\"", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "name=\"description\""));
            Assert.Contains("property=\"og:title\" content=\"Crispy tofu at home?\"", html);
            var json = System.Text.RegularExpressions.Regex.Match(html, "<script type=\"application/ld\\+json\">(.*?)</script>").Groups[1].Value;
            using var data = System.Text.Json.JsonDocument.Parse(json);
            Assert.Equal("DiscussionForumPosting", data.RootElement.GetProperty("@type").GetString());
            Assert.Equal(canonical, data.RootElement.GetProperty("url").GetString());
            Assert.Equal("Test Member", data.RootElement.GetProperty("author").GetProperty("name").GetString());
            Assert.Equal("How do you get tofu crisp without frying </script> it?", data.RootElement.GetProperty("text").GetString());
            Assert.Contains("Sign in to reply", html);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/forum/tags?prefix=to")).StatusCode);
        Assert.Contains($"<loc>{canonical}</loc>", await client.GetStringAsync("/sitemap.xml"));
    }

    [Fact]
    public async Task Admin_can_dismiss_a_report_as_unfounded_and_reporter_sees_it_as_reviewed()
    {
        var reporter = await f.Member();
        var subject = await f.Member();
        var reviewer = await f.Member(admin: true);
        using var reportingClient = Client(reporter);
        using var admin = Client(reviewer);
        await Post(reportingClient, $"/api/people/{subject}/report", new ReportInput(subject, "Harassment", "Unfounded claim."));

        const string reportsPath = "/api/admin?section=Reports";
        var report = Assert.Single((await admin.GetFromJsonAsync<AdminData>(reportsPath, Wire.Json))!.Reports, r => r.SubjectId == subject);
        Assert.Equal(reporter, report.ReporterId);
        Assert.True(report.ReporterHasProfile);
        Assert.True(report.SubjectHasProfile);

        await Post(admin, "/api/admin/moderate", new ModerateInput(report.Id, "dismiss"));
        await Post(admin, "/api/admin/moderate", new ModerateInput(report.Id, "dismiss"));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAllowFailure(admin, "/api/admin/moderate", new ModerateInput(report.Id, "resolve"))).StatusCode);

        Assert.DoesNotContain((await admin.GetFromJsonAsync<AdminData>(reportsPath, Wire.Json))!.Reports, r => r.Id == report.Id);
        var dismissed = Assert.Single((await admin.GetFromJsonAsync<AdminData>($"{reportsPath}&reportStatus=dismissed", Wire.Json))!.Reports, r => r.Id == report.Id);
        Assert.True(dismissed.Resolved);
        Assert.True(dismissed.Dismissed);
        Assert.True((await admin.GetFromJsonAsync<ReportDiscussion>($"/api/admin/reports/{report.Id}", Wire.Json))!.Report.Dismissed);
        Assert.Single(logs.Events, e => Name(e) == "ReportDismissed" && e.Properties["SubjectId"] is ScalarValue { Value: Guid id } && id == report.Id);

        var mine = Assert.Single((await reportingClient.GetFromJsonAsync<Page<ReportSummary>>("/api/reports", Wire.Json))!.Items);
        Assert.True(mine.Resolved);
        Assert.False(mine.Dismissed);
        Assert.False((await reportingClient.GetFromJsonAsync<ReportDiscussion>($"/api/reports/{report.Id}", Wire.Json))!.Report.Dismissed);
    }

    [Fact]
    public async Task Reporter_and_multiple_admins_share_a_private_conversation_under_one_team_identity()
    {
        var reporter = await f.Member();
        var subject = await f.Member();
        var reviewer = await f.Member(admin: true);
        var secondReviewer = await f.Member(admin: true);
        var moderator = await f.Member();
        await using (var db = f.Db())
        {
            (await db.Accounts.FindAsync(reporter))!.Name = "Reporting member";
            (await db.Accounts.FindAsync(subject))!.Name = "Reported member";
            (await db.Accounts.FindAsync(moderator))!.Moderator = true;
            await db.SaveChangesAsync();
        }

        using var reportingClient = Client(reporter);
        using var reportedClient = Client(subject);
        using var admin = Client(reviewer);
        using var secondAdmin = Client(secondReviewer);
        using var moderatorClient = Client(moderator);
        await Post(reportingClient, $"/api/people/{subject}/report", new ReportInput(subject, "Spam", "Repeated unsolicited links."));

        const string reportsPath = "/api/admin?section=Reports";
        var reports = await admin.GetFromJsonAsync<AdminData>(reportsPath, Wire.Json);
        var report = Assert.Single(reports!.Reports, r => r.SubjectId == subject);
        Assert.Equal("Reporting member", report.Reporter);
        Assert.Equal("Reported member", report.Subject);
        Assert.Equal("Repeated unsolicited links.", report.Details);
        Assert.Equal(reporter, report.ReporterId);
        Assert.False(report.Dismissed);
        var submitted = await reportingClient.GetFromJsonAsync<Page<ReportSummary>>("/api/reports", Wire.Json);
        Assert.Equal(report.Id, Assert.Single(submitted!.Items).Id);
        var memberPath = $"/api/reports/{report.Id}";
        var adminPath = $"/api/admin/reports/{report.Id}";
        Assert.Equal(HttpStatusCode.NotFound, (await reportedClient.GetAsync(memberPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await moderatorClient.GetAsync(adminPath)).StatusCode);

        await Post(admin, "/api/admin/moderate", new ModerateInput(report.Id, "resolve"));
        var reply = new ReportReplyInput(Guid.NewGuid(), "Thanks for sending this. Can you clarify when it happened?");
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAllowFailure(moderatorClient, adminPath + "/reply", reply)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAllowFailure(reportedClient, memberPath + "/reply", reply)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(admin, adminPath + "/reply", reply with { Message = "  " })).StatusCode);
        await Post(admin, adminPath + "/reply", reply);
        await Post(admin, adminPath + "/reply", reply);

        var received = await reportingClient.GetFromJsonAsync<NotificationList>("/api/notifications", Wire.Json);
        var notice = Assert.Single(received!.Items, n => n.Kind == "report-reply");
        Assert.False(notice.Read);
        Assert.Contains("Spam", notice.Text);
        Assert.DoesNotContain(reply.Message, notice.Text);
        Assert.Equal($"/settings/reports/{report.Id}", notice.Url);

        var followUp = new ReportReplyInput(Guid.NewGuid(), new string('x', ReportReplyInput.MaxLength));
        await Post(reportingClient, memberPath + "/reply", followUp);
        var queueNotice = await secondAdmin.GetFromJsonAsync<NotificationList>("/api/notifications", Wire.Json);
        Assert.Contains(queueNotice!.Items, n => n.Url == $"/admin/reports/{report.Id}");
        var adminThread = await secondAdmin.GetFromJsonAsync<ReportDiscussion>(adminPath, Wire.Json);
        Assert.Equal(followUp.Message, adminThread!.Messages.Items.Last().Message);
        var response = new ReportReplyInput(Guid.NewGuid(), "Thank you for clarifying.");
        await Post(secondAdmin, adminPath + "/reply", response);

        var json = await reportingClient.GetStringAsync(memberPath);
        Assert.DoesNotContain(reviewer.ToString(), json);
        Assert.DoesNotContain(secondReviewer.ToString(), json);
        Assert.DoesNotContain(report.Details, json);
        var memberThread = System.Text.Json.JsonSerializer.Deserialize<ReportDiscussion>(json, Wire.Json)!;
        Assert.True(memberThread.Report.Resolved);
        Assert.Equal(new[] { true, false, true }, memberThread.Messages.Items.Select(m => m.FromTeam));
        Assert.Equal(new[] { reply.Message, followUp.Message, response.Message }, memberThread.Messages.Items.Select(m => m.Message));
        var subjectNotifications = await reportedClient.GetFromJsonAsync<NotificationList>("/api/notifications", Wire.Json);
        Assert.DoesNotContain(subjectNotifications!.Items, n => n.Kind == "report-reply");
        var audit = logs.Events.Where(e => Name(e) == "ReportReplied").ToArray();
        Assert.Equal(2, audit.Length);
        Assert.Contains(audit, e => e.Properties["ActorId"] is ScalarValue { Value: Guid id } && id == reviewer);
        Assert.Contains(audit, e => e.Properties["ActorId"] is ScalarValue { Value: Guid id } && id == secondReviewer);
        Assert.All(audit, e => Assert.DoesNotContain(reply.Message, e.RenderMessage()));

        await Post(admin, $"/api/admin/members/{reporter}/sanction", new SanctionInput(SanctionKind.Suspend, 7, "Test suspension."));
        await Post(admin, adminPath + "/reply", reply);
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostAllowFailure(admin, adminPath + "/reply", reply with { RequestId = Guid.NewGuid() })).StatusCode);
        var afterSuspension = await admin.GetFromJsonAsync<ReportDiscussion>(adminPath, Wire.Json);
        Assert.False(afterSuspension!.CanReply);
        Assert.Equal(3, afterSuspension.Messages.Total);
        await using var dbAfter = f.Db();
        await dbAfter.Reports.Where(r => r.Id == report.Id).ExecuteDeleteAsync();
        Assert.False(await dbAfter.ReportMessages.AnyAsync(m => m.ReportId == report.Id));
        Assert.False(await dbAfter.Notifications.AnyAsync(n => n.ReportId == report.Id));
    }

    [Fact]
    public async Task Report_conversation_handles_unnamed_and_deleted_reporters()
    {
        var reviewer = await f.Member(admin: true);
        var reporter = await f.Member();
        var report = new VeganAdda.Web.Data.Report { ReporterId = reporter, Reason = "Other" };
        await using (var db = f.Db())
        {
            (await db.Accounts.FindAsync(reporter))!.Name = "    ";
            db.Reports.Add(report);
            await db.SaveChangesAsync();
        }

        using var admin = Client(reviewer);
        var reports = await admin.GetFromJsonAsync<AdminData>("/api/admin?section=Reports", Wire.Json);
        Assert.Equal("Member without a name", Assert.Single(reports!.Reports, r => r.Id == report.Id).Reporter);
        var path = $"/api/admin/reports/{report.Id}";
        await Post(admin, path + "/reply", new ReportReplyInput(Guid.NewGuid(), "Thanks."));
        await f.Call(reporter, "account", new DeleteInput("DELETE"), "DELETE");
        var deleted = await admin.GetFromJsonAsync<ReportDiscussion>(path, Wire.Json);
        Assert.Equal("Deleted account", deleted!.Reporter);
        Assert.False(deleted.CanReply);
        Assert.Empty(deleted.Messages.Items);
        var response = await PostAllowFailure(admin, path + "/reply", new ReportReplyInput(Guid.NewGuid(), "Thanks."));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Report_alerts_coalesce_until_read_and_follow_the_viewers_access()
    {
        var reporter = await f.Member(admin: true);
        var reviewer = await f.Member(admin: true);
        var report = new VeganAdda.Web.Data.Report { ReporterId = reporter, Reason = "Spam" };
        await using (var db = f.Db())
        {
            db.Reports.Add(report);
            await db.SaveChangesAsync();
        }
        using var reporterClient = Client(reporter);
        using var admin = Client(reviewer);
        var memberPath = $"/api/reports/{report.Id}";
        var adminPath = $"/api/admin/reports/{report.Id}";
        var adminUrl = $"/admin/reports/{report.Id}";
        var reporterUrl = $"/settings/reports/{report.Id}";
        async Task<List<Notice>> Alerts(HttpClient client, string url) =>
            (await client.GetFromJsonAsync<NotificationList>("/api/notifications", Wire.Json))!.Items
                .Where(n => n.Url == url).ToList();
        async Task<DateTimeOffset> Latest(HttpClient client, string path) =>
            (await client.GetFromJsonAsync<ReportDiscussion>(path, Wire.Json))!.Messages.Items.Last().Created;
        static ReportReplyInput Reply(string text) => new(Guid.NewGuid(), text);

        await Post(reporterClient, memberPath + "/reply", Reply("First follow-up."));
        var first = await Latest(admin, adminPath);
        var alert = Assert.Single(await Alerts(admin, adminUrl));
        await Post(reporterClient, memberPath + "/reply", Reply("Another detail."));
        Assert.Equal(alert.Id, Assert.Single(await Alerts(admin, adminUrl)).Id);
        Assert.Empty(await Alerts(reporterClient, adminUrl));
        await Post(admin, adminPath + "/read", new ReportReadInput(first));
        Assert.False(Assert.Single(await Alerts(admin, adminUrl)).Read);

        await Post(admin, adminPath + "/read", new ReportReadInput(await Latest(admin, adminPath)));
        Assert.True(Assert.Single(await Alerts(admin, adminUrl)).Read);
        await Post(reporterClient, memberPath + "/reply", Reply("New detail after reading."));
        var adminAlerts = await Alerts(admin, adminUrl);
        Assert.Equal(2, adminAlerts.Count);
        Assert.Single(adminAlerts, n => !n.Read);

        await Post(admin, adminPath + "/reply", Reply("Thanks for sending this."));
        await Post(admin, adminPath + "/reply", Reply("We will look into it."));
        Assert.False(Assert.Single(await Alerts(reporterClient, reporterUrl)).Read);
        await Post(reporterClient, memberPath + "/read", new ReportReadInput(await Latest(reporterClient, memberPath)));
        Assert.True(Assert.Single(await Alerts(reporterClient, reporterUrl)).Read);

        await Post(reporterClient, "/api/admin/moderate", new ModerateInput(reviewer, "revoke-admin"));
        Assert.Empty(await Alerts(admin, adminUrl));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(adminPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAllowFailure(admin, $"/api/notifications/{alert.Id}/read", new { })).StatusCode);

        await Post(reporterClient, memberPath + "/reply", Reply("Fourth follow-up."));
        await Post(reporterClient, memberPath + "/reply", Reply("Fifth follow-up."));
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await PostAllowFailure(reporterClient, memberPath + "/reply", Reply("Send too quickly."))).StatusCode);
    }

    [Fact]
    public async Task Reporter_reply_cap_still_allows_retries_and_team_replies()
    {
        var reporter = await f.Member();
        var reviewer = await f.Member(admin: true);
        var report = new VeganAdda.Web.Data.Report { ReporterId = reporter, Reason = "Other" };
        var first = new ReportReplyInput(Guid.NewGuid(), "Original reply.");
        await using (var db = f.Db())
        {
            db.Reports.Add(report);
            db.ReportMessages.Add(new() { ReportId = report.Id, RequestId = first.RequestId, Message = first.Message });
            db.ReportMessages.AddRange(Enumerable.Range(1, 199).Select(_ => new VeganAdda.Web.Data.ReportMessage
            {
                ReportId = report.Id, RequestId = Guid.NewGuid(), Message = "Prior reply."
            }));
            await db.SaveChangesAsync();
        }
        using var reporterClient = Client(reporter);
        using var admin = Client(reviewer);
        var replyPath = $"/api/reports/{report.Id}/reply";
        await Post(reporterClient, replyPath, first);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAllowFailure(reporterClient, replyPath,
            new ReportReplyInput(Guid.NewGuid(), "Beyond the cap."))).StatusCode);
        await Post(admin, $"/api/admin/reports/{report.Id}/reply", new ReportReplyInput(Guid.NewGuid(), "Team follow-up."));
    }

    [Fact]
    public async Task Browsers_can_report_start_up_problems_without_a_session_and_only_known_values_are_logged()
    {
        using var client = Client();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36");
        var marker = Random.Shared.Next(1000, 3000);
        var response = await client.PostAsJsonAsync("/api/startup-reports", new
        {
            outcome = "reloading", seconds = marker, retries = 3, reloads = 1, reason = "missing",
            file = "../../etc/passwd?member=someone", connection = "3g", page = "/people/private"
        });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var entry = Assert.Single(logs.Events, e => e.Properties.GetValueOrDefault("StartupSeconds") is ScalarValue { Value: int s } && s == marker);
        Assert.Equal(LogEventLevel.Warning, entry.Level);
        Assert.Equal("reloading", ((ScalarValue)entry.Properties["StartupOutcome"]).Value);
        Assert.Equal("", ((ScalarValue)entry.Properties["StartupFile"]).Value);
        Assert.Equal("Chrome 131 Android", ((ScalarValue)entry.Properties["StartupBrowser"]).Value);
        Assert.DoesNotContain("private", entry.RenderMessage());

        // Only the app's own start-up files are logged by name; an account id dressed up as one is dropped.
        var home = await client.GetStringAsync("/");
        var realFile = System.Text.RegularExpressions.Regex.Match(home, @"_framework/(blazor\.web\.[a-z0-9]{10}\.js)").Groups[1].Value;
        Assert.NotEmpty(realFile);
        var account = Guid.NewGuid();
        foreach (var (reported, logged) in new[] { (realFile, realFile), ("blazor.web.zzzzzzzzzz.js", "blazor.web.js"), ($"{account:N}.wasm", ""), ($"{account}.wasm", "") })
        {
            var seconds = Random.Shared.Next(3001, 3600);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/startup-reports", new { outcome = "failed", seconds, file = reported })).StatusCode);
            var logEntry = Assert.Single(logs.Events, e => e.Properties.GetValueOrDefault("StartupSeconds") is ScalarValue { Value: int s } && s == seconds);
            Assert.Equal(logged, ((ScalarValue)logEntry.Properties["StartupFile"]).Value);
        }
        Assert.DoesNotContain(logs.Events, e => e.RenderMessage().Contains(account.ToString("N")) || e.RenderMessage().Contains(account.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/startup-reports", new { outcome = "anything" })).StatusCode);
        var tooLarge = await client.PostAsync("/api/startup-reports", new StringContent($"{{\"outcome\":\"slow\",\"reason\":\"{new string('x', 5000)}\"}}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/startup-reports", new StringContent("not json", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
    }

    [Fact]
    public async Task Start_up_reports_log_each_step_and_drop_values_out_of_range()
    {
        using var client = Client();
        var marker = Random.Shared.Next(100_000, 200_000);
        var response = await client.PostAsJsonAsync("/api/startup-reports", new
        {
            outcome = "ok", seconds = 5, retries = 0, reloads = 0, connection = "4g",
            phases = new
            {
                navigation = "navigate", standalone = true, worker = 0, firstByte = 2400, html = 2500, serverRender = 812,
                serverReads = 3, serverReadsMs = 640, firstPaint = 2600, blazorStart = 2700, files = 61, networkFiles = 0,
                networkKb = 0, duplicateFiles = 0, slowestFile = 90, downloads = 4100, runtime = 8800, interactive = marker,
                content = 9900_000, contentApi = 350, deviceMemory = 4.0, cores = 8, fullScreen = 3000, blockedTaps = 2, page = "/people/private"
            }
        });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var entry = Assert.Single(logs.Events, e => e.Properties.GetValueOrDefault("StartupInteractiveMs") is ScalarValue { Value: int ms } && ms == marker);
        Assert.Equal(LogEventLevel.Information, entry.Level);
        Assert.Equal("ok", ((ScalarValue)entry.Properties["StartupOutcome"]).Value);
        Assert.Equal(812, ((ScalarValue)entry.Properties["StartupServerRenderMs"]).Value);
        Assert.Equal(true, ((ScalarValue)entry.Properties["StartupStandalone"]).Value);
        Assert.Equal(600_000, ((ScalarValue)entry.Properties["StartupContentMs"]).Value);
        Assert.Equal(3000, ((ScalarValue)entry.Properties["StartupFullScreenMs"]).Value);
        Assert.Equal(2, ((ScalarValue)entry.Properties["StartupBlockedTaps"]).Value);
        Assert.DoesNotContain("private", entry.RenderMessage());
        var safe = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(entry));
        Assert.True(safe.Properties.ContainsKey("StartupDownloadsMs"));

        // A navigation type the browser should never send is not passed through.
        var odd = Random.Shared.Next(200_001, 300_000);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/startup-reports",
            new { outcome = "ok", seconds = 1, phases = new { navigation = "/people/private", interactive = odd } })).StatusCode);
        Assert.Equal("unknown", ((ScalarValue)Assert.Single(logs.Events, e => e.Properties.GetValueOrDefault("StartupInteractiveMs") is ScalarValue { Value: int ms } && ms == odd).Properties["StartupNavigation"]).Value);
    }

    [Fact]
    public async Task Pages_tell_the_browser_and_the_external_log_how_long_they_took_to_render()
    {
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/forum");
        request.Headers.Accept.ParseAdd("text/html");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var timing = string.Join(",", response.Headers.GetValues("Server-Timing"));
        Assert.Matches(@"^render;dur=\d+\.\d, reads;dur=\d+\.\d;desc=""[1-9]\d*""$", timing);

        // The request log is written once the response completes, which can be just after the client has it.
        LogEvent? entry = null;
        for (var i = 0; i < 50 && entry == null; i++)
        {
            entry = logs.Events.LastOrDefault(e => e.Properties.GetValueOrDefault("RequestKind") is ScalarValue { Value: "page" }
                && e.Properties.GetValueOrDefault("RequestPath") is ScalarValue { Value: "/forum" });
            if (entry == null) await Task.Delay(20);
        }
        var safe = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(Assert.IsType<LogEvent>(entry)));
        Assert.Matches("^[a-z-]+$", (string)((ScalarValue)safe.Properties["PageSlowestRead"]).Value!);
        Assert.True(safe.Properties["PageReads"] is ScalarValue { Value: int reads } && reads > 0);

        // Static files and API calls carry no page timing.
        using var api = await client.GetAsync("/api/auth/config");
        Assert.False(api.Headers.Contains("Server-Timing"));
    }

    [Fact]
    public async Task Discover_renders_the_members_saved_search_into_the_page_and_ignores_other_accounts_views()
    {
        var viewer = await f.Member();
        var other = await f.Member();
        var city = "Prerender" + Guid.NewGuid().ToString("N")[..8];
        var name = "Listed " + Guid.NewGuid().ToString("N")[..8];
        await using (var db = f.Db())
        {
            var profile = await db.Profiles.SingleAsync(p => p.Id == other);
            profile.City = city; profile.Name = name;
            // Not a birthday, so only the people search (not the spotlight) can put the name in the page.
            profile.HasExactBirthDate = false;
            await db.SaveChangesAsync();
        }
        static string Cookie(object value) => Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(value));
        var place = Cookie(new { country = "", state = "", city });
        async Task<string> Home(Guid? member, string cookies)
        {
            using var client = Client(member);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Accept.ParseAdd("text/html");
            request.Headers.Add("Cookie", cookies);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        // The saved place alone is enough: the member's people are in the page before the app starts.
        Assert.Contains(name, await Home(viewer, $"veganadda-discover-place={place}"));

        // The tab's view wins over the place, but only for the account that saved it.
        var tooOld = new { sort = "random", seed = 7, city, minAge = 60, genders = Array.Empty<string>() };
        Assert.DoesNotContain(name, await Home(viewer,
            $"veganadda-discover-place={place}; veganadda-discover-view={Cookie(new { account = viewer.ToString(), view = tooOld })}"));
        Assert.Contains(name, await Home(viewer,
            $"veganadda-discover-place={place}; veganadda-discover-view={Cookie(new { account = other.ToString(), view = tooOld })}"));

        // Signed-out visitors are left to the browser, whose people searches are rate limited.
        Assert.DoesNotContain(name, await Home(null, $"veganadda-discover-place={place}"));
        // A damaged cookie is ignored rather than failing the page.
        Assert.Contains("data-startup-awaits-content", await Home(viewer, "veganadda-discover-place=%7Bnot-json"));
    }

    [Fact]
    public async Task Discover_shuffles_afresh_on_each_launch_even_with_a_saved_view_cookie()
    {
        var viewer = await f.Member();
        var city = "Shuffle" + Guid.NewGuid().ToString("N")[..8];
        var names = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            var member = await f.Member();
            var name = $"Shuffled{i} " + Guid.NewGuid().ToString("N")[..8];
            names.Add(name);
            await using var db = f.Db();
            var profile = await db.Profiles.SingleAsync(p => p.Id == member);
            profile.City = city; profile.Name = name;
            await db.SaveChangesAsync();
        }
        // A view cookie saved before the fix still carries a seed; it must not pin the order.
        var view = Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new
        {
            account = viewer.ToString(),
            view = new { sort = "random", seed = 7, city, genders = Array.Empty<string>() }
        }));
        async Task<string> Order()
        {
            using var client = Client(viewer);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Accept.ParseAdd("text/html");
            request.Headers.Add("Cookie", $"veganadda-discover-view={view}");
            using var response = await client.SendAsync(request);
            var html = await response.Content.ReadAsStringAsync();
            Assert.All(names, name => Assert.Contains(name, html));
            return string.Join(",", names.OrderBy(name => html.IndexOf(name, StringComparison.Ordinal)));
        }

        var first = await Order();
        var orders = new List<string>();
        for (var i = 0; i < 4; i++) orders.Add(await Order());
        Assert.Contains(orders, order => order != first);
    }

    [Fact]
    public async Task Chat_header_links_to_the_other_members_profile_until_they_are_blocked()
    {
        var a = await f.Member(); var b = await f.Member();
        await f.Call(a, "connections", new ConnectionInput(b), "POST");
        await f.Call(b, "connections/accept", new ConnectionInput(a), "POST");
        var chat = "/messages/" + VeganAdda.Web.Features.Shared.FeatureService.Pair(a, b);
        using var client = Client(a);
        Assert.Contains($"<a class=\"chat-person\" href=\"/people/{PublicLinks.Key(b)}\"", await client.GetStringAsync(chat));

        // A blocked member's profile is hidden, so the header is no longer a link.
        await f.Call(a, $"people/{b}/block", new { }, "POST");
        var blocked = await client.GetStringAsync(chat);
        Assert.Contains("<div class=\"chat-person\"", blocked);
        Assert.DoesNotContain($"href=\"/people/{PublicLinks.Key(b)}\"", blocked);
    }

    [Fact]
    public async Task Start_up_reports_have_their_own_rate_limit_that_leaves_sign_in_alone()
    {
        // A member of its own, so no other test shares these budgets.
        using var client = Client(await f.Member());
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
            statuses.Add((await client.PostAsJsonAsync("/api/startup-reports", new { outcome = "slow", seconds = 9 })).StatusCode);
        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.NoContent));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
        // The 30-a-minute write budget, which sign-in also uses, is untouched by the reports above.
        for (var i = 0; i < 30; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/rate-limit-probe", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/rate-limit-probe", new { })).StatusCode);
    }

    [Fact]
    public async Task App_is_installable_with_an_offline_page()
    {
        using var client = Client();
        var html = await client.GetStringAsync("/");
        var manifestUrl = System.Text.RegularExpressions.Regex.Match(html, "<link rel=\"manifest\" href=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(manifestUrl);
        Assert.Contains("_content/VeganAdda.UI/pwa", html);
        Assert.Contains("apple-mobile-web-app-title", html);
        using var manifest = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/" + manifestUrl.TrimStart('/')));
        var root = manifest.RootElement;
        Assert.Equal("/", root.GetProperty("id").GetString());
        Assert.Equal("/", root.GetProperty("start_url").GetString());
        Assert.Equal("standalone", root.GetProperty("display").GetString());
        var icons = root.GetProperty("icons").EnumerateArray().ToList();
        foreach (var (size, purpose) in new[] { ("192x192", "any"), ("512x512", "any"), ("192x192", "maskable"), ("512x512", "maskable") })
            Assert.Contains(icons, i => i.GetProperty("sizes").GetString() == size && i.GetProperty("purpose").GetString() == purpose);
        foreach (var url in icons.Select(i => i.GetProperty("src").GetString()!)
            .Concat(root.GetProperty("shortcuts").EnumerateArray().Select(s => s.GetProperty("url").GetString()!))
            .Concat(["/offline.html", "/offline.css", "/offline.js", "/js/app-worker.js", "/sw.js"]))
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Public_sitemap_is_discoverable_and_unknown_routes_stay_not_found()
    {
        using var client = Client();
        Assert.Contains("Sitemap: https://veganadda.com/sitemap.xml", await client.GetStringAsync("/robots.txt"));
        var sitemap = System.Xml.Linq.XDocument.Parse(await client.GetStringAsync("/sitemap.xml"));
        System.Xml.Linq.XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
        foreach (var location in sitemap.Descendants(ns + "loc"))
        {
            var uri = new Uri(location.Value);
            Assert.Equal("https", uri.Scheme);
            Assert.Equal("veganadda.com", uri.Host);
            var html = await client.GetStringAsync(uri.PathAndQuery);
            Assert.Contains($"rel=\"canonical\" href=\"{location.Value}\"", html);
            Assert.DoesNotContain("noindex", html);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/not-a-real-search-page")).StatusCode);
    }

    [Fact]
    public async Task Profile_feedback_requires_admin_and_csrf_and_keeps_the_note_private()
    {
        var admin = await f.Member(admin: true);
        var member = await f.Member();
        var other = await f.Member();
        using var reviewer = Client(admin);
        using var owner = Client(member);
        using var outsider = Client(other);
        using var anonymous = Client();
        var input = new ProfileFeedbackInput(member, "Private request: please add your profession.");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/admin/profile-feedback", input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reviewer.PostAsJsonAsync("/api/admin/profile-feedback", input)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAllowFailure(outsider, "/api/admin/profile-feedback", input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(reviewer, "/api/admin/profile-feedback", input with { Note = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(reviewer, "/api/admin/profile-feedback", input with { Note = new string('x', 501) })).StatusCode);
        await Post(reviewer, "/api/admin/profile-feedback", input);
        Assert.Equal(input.Note, (await owner.GetFromJsonAsync<ProfileInput>("/api/profile"))!.ReviewNote);
        Assert.DoesNotContain(input.Note, await outsider.GetStringAsync($"/api/people/{member}"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/people/{member}")).StatusCode);
        Assert.True((await owner.GetFromJsonAsync<ProfileInput>("/api/profile"))!.VeganVerified);
    }

    [Fact]
    public async Task Deleting_a_member_profile_requires_admin_csrf_and_confirmation_and_removes_account_data()
    {
        var admin = await f.Member(admin: true);
        var member = await f.Member();
        var peer = await f.Member();
        var moderator = await f.Member();
        var suspendedAdmin = await f.Member(admin: true);
        var conversation = VeganAdda.Web.Features.Shared.FeatureService.Pair(member, peer);
        await using (var db = f.Db())
        {
            (await db.Accounts.FindAsync(moderator))!.Moderator = true;
            (await db.Accounts.FindAsync(suspendedAdmin))!.Suspended = true;
            db.Relationships.Add(new() { Key = conversation, A = member, B = peer, State = "accepted", RequestedBy = member });
            db.Messages.Add(f.Message(conversation, peer, "Test conversation"));
            db.Saved.Add(new() { UserId = peer, TargetId = member, Kind = "person" });
            await db.SaveChangesAsync();
        }
        Directory.CreateDirectory(storage);
        var photo = Path.Combine(storage, Guid.NewGuid().ToString("N") + ".jpg");
        var marker = photo + ".owner-" + member.ToString("N");
        await File.WriteAllTextAsync(photo, "fixture");
        await File.WriteAllTextAsync(marker, "");
        using var anonymous = Client();
        using var reviewer = Client(admin);
        using var suspended = Client(suspendedAdmin);
        using var owner = Client(member);
        using var communityModerator = Client(moderator);
        var path = $"/api/admin/members/{member}";
        var confirm = new DeleteInput("DELETE");

        async Task<HttpStatusCode> Delete(HttpClient client, string url, DeleteInput input, bool csrf = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, url) { Content = JsonContent.Create(input) };
            if (csrf)
                request.Headers.Add("X-CSRF-TOKEN", (await client.GetFromJsonAsync<Csrf>("/api/csrf"))!.Token);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await Delete(anonymous, path, confirm, csrf: false));
        Assert.Equal(HttpStatusCode.BadRequest, await Delete(reviewer, path, confirm, csrf: false));
        Assert.Equal(HttpStatusCode.Forbidden, await Delete(owner, path, confirm));
        Assert.Equal(HttpStatusCode.Forbidden, await Delete(communityModerator, path, confirm));
        Assert.Equal(HttpStatusCode.Forbidden, await Delete(suspended, path, confirm));
        Assert.Equal(HttpStatusCode.BadRequest, await Delete(reviewer, path, new DeleteInput("delete")));
        Assert.Equal(HttpStatusCode.Conflict, await Delete(reviewer, $"/api/admin/members/{admin}", confirm));
        Assert.Equal(HttpStatusCode.Conflict, await Delete(reviewer, $"/api/admin/members/{suspendedAdmin}", confirm));
        using var peerClient = Client(peer);
        var preview = Path.Combine(storage, "previews", Path.GetFileName(photo));
        Directory.CreateDirectory(Path.GetDirectoryName(preview)!);
        await File.WriteAllTextAsync(preview, "fixture");
        Assert.Equal(HttpStatusCode.OK, (await peerClient.GetAsync($"/api/people/{member}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Delete(reviewer, path, confirm));
        Assert.Equal(HttpStatusCode.NotFound, await Delete(reviewer, path, confirm));
        Assert.Equal(HttpStatusCode.NotFound, (await peerClient.GetAsync($"/api/people/{member}")).StatusCode);
        Assert.False(File.Exists(preview));
        Assert.Equal(HttpStatusCode.OK, (await reviewer.GetAsync($"/api/admin/members/{admin}")).StatusCode);
        await using var verify = f.Db();
        Assert.Null(await verify.Accounts.FindAsync(member));
        Assert.False(await verify.Messages.AnyAsync(m => m.Conversation == conversation));
        Assert.Null(await verify.Saved.FindAsync(peer, member, "person"));
        Assert.False(File.Exists(photo));
        Assert.False(File.Exists(marker));
        AssertLifecycle("AccountDeleted", member, admin);
    }

    [Fact]
    public async Task Prerendered_pages_hand_their_reads_to_webassembly_for_the_same_member_only()
    {
        static Dictionary<string, List<string>> Reads(string html)
        {
            var match = System.Text.RegularExpressions.Regex.Match(html, "<!--Blazor-WebAssembly-Component-State:([^-]*)-->");
            Assert.True(match.Success, "The page has no persisted WebAssembly state.");
            var state = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(Convert.FromBase64String(match.Groups[1].Value))!;
            return state.TryGetValue("veganadda.prerendered-reads", out var reads)
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(Convert.FromBase64String(reads))!
                : [];
        }

        var member = await f.Member();
        using var client = Client(member);
        var reads = Reads(await client.GetStringAsync("/settings"));
        // Shell and screen each read the session; the browser replays both in order.
        Assert.Equal(2, reads["session"].Count);
        Assert.All(reads["session"], json => Assert.Equal(member, System.Text.Json.JsonSerializer.Deserialize<Session>(json, Wire.Json)!.Id));
        Assert.Single(reads["profile"]);
        Assert.Single(reads["blocked"]);

        using var anonymous = Client();
        var anonymousReads = Reads(await anonymous.GetStringAsync("/settings"));
        Assert.All(anonymousReads["session"], json => Assert.Null(System.Text.Json.JsonSerializer.Deserialize<Session>(json, Wire.Json)!.Id));
        Assert.False(anonymousReads.ContainsKey("profile"));
    }

    [Fact]
    public async Task A_member_can_delete_their_own_account_before_finishing_onboarding()
    {
        var member = await f.Member();
        await using (var db = f.Db())
        {
            db.Profiles.Remove((await db.Profiles.FindAsync(member))!);
            await db.SaveChangesAsync();
        }
        using var client = Client(member);
        var settings = await client.GetStringAsync("/settings");
        Assert.Contains("href=\"/settings#delete-account\"", settings);
        Assert.Contains("Delete my account", settings);
        var csrf = (await client.GetFromJsonAsync<Csrf>("/api/csrf"))!.Token;

        async Task<HttpResponseMessage> Delete(string confirmation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/account")
            {
                Content = JsonContent.Create(new DeleteInput(confirmation))
            };
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            return await client.SendAsync(request);
        }

        using var rejected = await Delete("delete");
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var deleted = await Delete("DELETE");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.True(deleted.Headers.Contains("Set-Cookie"));
        await using var verify = f.Db();
        Assert.Null(await verify.Accounts.FindAsync(member));
        AssertLifecycle("AccountDeleted", member, member);
    }

    [Fact]
    public async Task Verification_routes_enforce_csrf_and_keep_evidence_out_of_public_and_chat_projections()
    {
        var applicant = await f.Member(); var referrer = await f.Member(); var admin = await f.Member(admin: true);
        await using (var db = f.Db())
        {
            (await db.Profiles.FindAsync(applicant))!.VeganVerified = false;
            db.Relationships.Add(new() { Key = VeganAdda.Web.Features.Shared.FeatureService.Pair(applicant, referrer), A = applicant, B = referrer, State = "accepted", RequestedBy = applicant });
            await db.SaveChangesAsync();
        }
        using var member = Client(applicant); using var connection = Client(referrer); using var reviewer = Client(admin); using var anon = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/verification")).StatusCode);
        var input = new VerificationSubmission("Private verification explanation", ["https://example.org/private-evidence"], referrer, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await member.PostAsJsonAsync("/api/verification", input)).StatusCode);
        var initial = await member.GetFromJsonAsync<VerificationStatus>("/api/verification");
        Assert.Equal(VerificationState.NotRequested, initial!.Status);
        await Post(member, "/api/verification", input);
        var owner = (await member.GetFromJsonAsync<VerificationStatus>("/api/verification"))!;
        var html = await member.GetStringAsync($"/people/{applicant}");
        Assert.Contains("Under review", html);
        Assert.DoesNotContain("This screen couldn&#x27;t be loaded", html);
        var cards = await connection.GetStringAsync($"/api/verification/referrals/{applicant}");
        Assert.DoesNotContain(input.Explanation, cards); Assert.DoesNotContain(input.EvidenceUrls[0], cards);
        var chat = await connection.GetStringAsync("/messages/" + VeganAdda.Web.Features.Shared.FeatureService.Pair(applicant, referrer));
        Assert.Contains("I confirm this person is vegan", chat);
        Assert.DoesNotContain(input.Explanation, chat);
        using var stranger = Client(await f.Member());
        var publicPerson = await stranger.GetStringAsync($"/api/people/{applicant}");
        Assert.DoesNotContain(input.Explanation, publicPerson); Assert.DoesNotContain(input.EvidenceUrls[0], publicPerson);
        var review = await reviewer.GetFromJsonAsync<ProfileReview>($"/api/admin/members/{applicant}");
        Assert.Equal(input.Explanation, review!.Verification!.Explanation);
        await Post(connection, $"/api/verification/referrals/{owner.Request!.Id}/respond", new VerificationResponse(true));
        Assert.False((await member.GetFromJsonAsync<ProfileInput>("/api/profile"))!.VeganVerified);
        await Post(reviewer, "/api/admin/profile-review", new VeganVerificationInput(applicant, true, RequestId: owner.Request.Id));
        Assert.Equal(VerificationState.Verified, (await member.GetFromJsonAsync<VerificationStatus>("/api/verification"))!.Status);
    }

    [Fact]
    public async Task Edit_profile_keeps_social_links_optional_and_gender_required_below_name()
    {
        var member = await f.Member();
        await using (var db = f.Db()) { (await db.Profiles.FindAsync(member))!.Gender = ""; await db.SaveChangesAsync(); }
        using var client = Client(member);
        var html = await client.GetStringAsync("/settings/profile");
        Assert.Contains("gender is now required", html);
        var basicStart = html.IndexOf("id=\"profile-panel-0\"", StringComparison.Ordinal);
        var optionalStart = html.IndexOf("id=\"profile-panel-1\"", StringComparison.Ordinal);
        var preferencesStart = html.IndexOf("id=\"profile-panel-2\"", StringComparison.Ordinal);
        var basic = html[basicStart..optionalStart];
        var optional = html[optionalStart..preferencesStart];
        Assert.True(basic.IndexOf("id=\"name\"", StringComparison.Ordinal) < basic.IndexOf("id=\"gender\"", StringComparison.Ordinal));
        Assert.Contains("id=\"gender\" required", basic);
        Assert.Contains("Fields marked", basic);
        Assert.DoesNotContain("id=\"instagram\"", basic);
        Assert.Contains("<legend>Phone number</legend>", basic);
        Assert.DoesNotContain("Phone number", optional);
        Assert.Contains("Social Links", optional);
        Assert.Contains("id=\"instagram\"", optional);
        Assert.Contains("id=\"linkedin\"", optional);
        Assert.Contains("id=\"website\"", optional);
        Assert.DoesNotContain("Fields marked", optional);
        Assert.DoesNotContain("(optional)", optional);
    }

    [Fact]
    public async Task Edit_profile_keeps_social_links_editable_while_verification_is_under_review()
    {
        var member = await f.Member();
        await using (var db = f.Db())
        {
            var profile = (await db.Profiles.FindAsync(member))!;
            profile.VeganVerified = false; profile.Instagram = "https://www.instagram.com/vegan.member/";
            db.VerificationRequests.Add(new() { ApplicantId = member, ClientId = Guid.NewGuid(), Explanation = "" });
            await db.SaveChangesAsync();
        }
        using var client = Client(member);
        var html = await client.GetStringAsync("/settings/profile");
        var basic = html[html.IndexOf("id=\"profile-panel-0\"", StringComparison.Ordinal)..html.IndexOf("id=\"profile-panel-1\"", StringComparison.Ordinal)];
        var optional = html[html.IndexOf("id=\"profile-panel-1\"", StringComparison.Ordinal)..html.IndexOf("id=\"profile-panel-2\"", StringComparison.Ordinal)];
        Assert.Contains("Under review", basic, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Social profiles moderators can check", basic);
        Assert.Contains("instagram.com/vegan.member", basic);
        Assert.DoesNotContain("type=\"url\"", basic);
        Assert.Contains("id=\"instagram\"", optional);
        Assert.Contains("id=\"linkedin\"", optional);
    }

    [Fact] public async Task Http_requires_csrf_and_member_identity_and_public_html_prerenders()
    {
        using var anon = Client(); using var c = Client(await f.Member());
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/connections")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/connections", new ConnectionInput(await f.Member()))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(c, "/api/connections", new ConnectionInput(await f.Member()))).StatusCode);
        var html = await c.GetStringAsync("/"); Assert.Contains("Find your vegan people.", html); Assert.DoesNotContain("This screen couldn&#x27;t be loaded", html);
        Assert.Contains("no-store", (await c.GetAsync("/settings")).Headers.CacheControl!.ToString());
    }
    [Fact] public async Task Location_lookup_policy_allows_the_providers_redirect_host()
    {
        using var client = Client();
        using var response = await client.GetAsync("/settings/profile");
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        var connect = policy.Split(';', StringSplitOptions.TrimEntries).Single(d => d.StartsWith("connect-src "));
        var origins = connect.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("https://api.bigdatacloud.net", origins);
        Assert.Contains("https://api-bdc.io", origins);
        Assert.DoesNotContain("*", connect);
    }
    [Fact] public async Task Profile_edits_keep_verification_and_moderation_actions_change_only_vegan_status()
    {
        var member = await f.Member();
        using var client = Client(member);
        var html = await client.GetStringAsync("/settings/profile");
        Assert.DoesNotContain("Profile changes may need another review.", html);
        Assert.DoesNotContain("Allow my public profile to be featured", html);
        var profile = (await client.GetFromJsonAsync<ProfileInput>("/api/profile"))!;
        profile.Bio = "Updated profile without losing verification";
        await Post(client, "/api/profile", profile);
        Assert.True((await client.GetFromJsonAsync<ProfileInput>("/api/profile"))!.VeganVerified);
        AssertLifecycle("ProfileUpdated", member, member);
        var admin = await f.Member(admin: true);
        using var reviewer = Client(admin);
        await Post(reviewer, "/api/admin/moderate", new ModerateInput(member, "remove-vegan-verification"));
        Assert.False((await client.GetFromJsonAsync<ProfileInput>("/api/profile"))!.VeganVerified);
        AssertLifecycle("VeganVerificationRemoved", member, admin);
        await Post(reviewer, "/api/admin/moderate", new ModerateInput(member, "confirm-vegan"));
        Assert.True((await client.GetFromJsonAsync<ProfileInput>("/api/profile"))!.VeganVerified);
        AssertLifecycle("VeganConfirmed", member, admin);
    }
    [Fact] public async Task Incomplete_profiles_show_a_prominent_gate_and_api_access_resumes_after_basic_setup()
    {
        var id = await f.Member();
        await using (var db = f.Db())
        {
            db.Profiles.Remove((await db.Profiles.FindAsync(id))!);
            await db.SaveChangesAsync();
        }
        using var client = Client(id);
        foreach (var route in new[] { "/", "/events", "/messages", "/saved" })
        {
            var html = await client.GetStringAsync(route);
            Assert.Contains("Complete your basic profile to use VeganAdda", html);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync("/api/people")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync("/api/events")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/privacy")).StatusCode);
        var onboarding = await client.GetStringAsync("/onboarding");
        Assert.Contains("Basic info", onboarding);
        Assert.Contains("Optional details", onboarding);
        Assert.Contains("Preferences", onboarding);
        Assert.DoesNotContain("I confirm I am at least 18 years old", onboarding);
        Assert.DoesNotContain("Allow my public profile to be featured", onboarding);
        // Old clients may still send removed fields. Neither consent nor verification is client-controlled.
        await Post(client, "/api/profile", new
        {
            Name = "Basic HTTP member", Gender = "Man", IsVegan = true, BirthYear = 1990, BirthMonth = 1,
            Country = "India", State = "Maharashtra", City = "Pune",
            FeatureConsent = false, VeganVerified = true
        });
        var session = (await client.GetFromJsonAsync<Session>("/api/session"))!;
        Assert.True(session.BasicProfileComplete);
        Assert.False(session.VeganVerified);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/people")).StatusCode);
        await using var check = f.Db();
        var profile = (await check.Profiles.FindAsync(id))!;
        Assert.True(profile.FeatureConsent);
        Assert.False(profile.Featured);
    }

    [Fact] public async Task Production_analytics_scripts_and_csp_are_enabled_only_with_configuration()
    {
        SetFirebaseEnvironment("GOOGLE_APPLICATION_CREDENTIALS", "unused-in-this-render-test.json");
        // Program validates these before WebApplicationFactory applies its late
        // ConfigureAppConfiguration callback. Supply startup inputs explicitly.
        SetFirebaseEnvironment("ConnectionStrings__Database", f.Connection);
        SetFirebaseEnvironment("Storage__KeysPath", Path.Combine(storage, "keys"));
        SetFirebaseEnvironment("Analytics__Umami__ScriptUrl", "https://analytics.greenfit.in/script.js");
        SetFirebaseEnvironment("Analytics__Umami__WebsiteId", "29d3948e-23fe-4394-b433-799a76a4b09d");
        using var production = factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Analytics:Umami:ScriptUrl"] = "https://analytics.greenfit.in/script.js",
                ["Analytics:Umami:WebsiteId"] = "29d3948e-23fe-4394-b433-799a76a4b09d"
            }));
        });
        using var client = production.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        using var response = await client.GetAsync("/privacy");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("data-before-send=\"veganAddaAnalyticsBeforeSend\"", html);
        Assert.Contains("data-exclude-search=\"true\"", html);
        Assert.True(html.IndexOf("js/analytics", StringComparison.Ordinal) < html.IndexOf("https://analytics.greenfit.in/script.js", StringComparison.Ordinal));
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("https://analytics.greenfit.in", policy.Split(';').Single(d => d.TrimStart().StartsWith("script-src ")));
        Assert.Contains("https://analytics.greenfit.in", policy.Split(';').Single(d => d.TrimStart().StartsWith("connect-src ")));
        using var development = Client();
        var developmentHtml = await development.GetStringAsync("/privacy");
        Assert.DoesNotContain("data-website-id", developmentHtml);
    }
    [Fact] public async Task Push_registration_requires_identity_csrf_and_moves_token_to_one_owner()
    {
        SetFirebaseEnvironment("Push__SenderId", "test-sender");
        SetFirebaseEnvironment("Push__VapidKey", "public-test-vapid");
        var a = await f.Member(); var b = await f.Member();
        using var anon = Client(); using var first = Client(a); using var second = Client(b);
        var registration = new { token = "test-token-" + Guid.NewGuid().ToString("N") };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/push/device")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/push/device", registration)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostAsJsonAsync("/api/push/device", registration)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(first, "/api/push/device", registration)).StatusCode);
        Assert.True((await first.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/push/device")).GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await Post(second, "/api/push/device", registration)).StatusCode);
        Assert.False((await first.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/push/device")).GetProperty("enabled").GetBoolean());
        Assert.True((await second.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/push/device")).GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await second.DeleteAsync("/api/push/device")).StatusCode);
        var csrf = await second.GetFromJsonAsync<Csrf>("/api/csrf");
        using var delete = new HttpRequestMessage(HttpMethod.Delete, "/api/push/device"); delete.Headers.Add("X-CSRF-TOKEN", csrf!.Token);
        Assert.Equal(HttpStatusCode.OK, (await second.SendAsync(delete)).StatusCode);
        Assert.False((await second.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/push/device")).GetProperty("enabled").GetBoolean());
        await Post(second, "/api/push/device", registration);
        await Post(second, "/auth/signout", new { });
        Assert.False((await second.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/push/device")).GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(first, "/api/push/device", new { token = new string('a', 2001) })).StatusCode);
        var sw = await anon.GetAsync("/firebase-messaging-sw.js");
        Assert.Equal("application/javascript", sw.Content.Headers.ContentType!.MediaType);
        var legacyWorker = await sw.Content.ReadAsStringAsync();
        Assert.Contains("/js/push-worker.js", legacyWorker);
        // Push and the installed-app worker share scope "/", so both URLs serve the same script.
        var appWorker = await anon.GetAsync("/sw.js");
        Assert.Equal("application/javascript", appWorker.Content.Headers.ContentType!.MediaType);
        Assert.Equal(legacyWorker, await appWorker.Content.ReadAsStringAsync());
        Assert.Contains("/js/app-worker.js", legacyWorker);
    }
    [Fact] public async Task Firebase_login_requires_csrf_rejects_invalid_tokens_and_creates_one_account_per_uid()
    {
        using var c = Client();
        var authConfig = await c.GetFromJsonAsync<FirebaseClientConfig>("/api/auth/config");
        Assert.True(authConfig?.Configured, $"Firebase test config was {System.Text.Json.JsonSerializer.Serialize(authConfig)}");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/auth/firebase", new FirebaseLoginInput("good-google"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAllowFailure(c, "/auth/firebase", new FirebaseLoginInput("bad-token"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAllowFailure(c, "/auth/firebase", new FirebaseLoginInput("other-provider"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAllowFailure(c, "/auth/firebase", new FirebaseLoginInput("phone-proof"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(c, "/auth/firebase", new FirebaseLoginInput("good-google"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(c, "/auth/firebase", new FirebaseLoginInput("good-google"))).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VeganAdda.Web.Data.CommunityDb>();
            Assert.Equal(1, await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.Accounts.Where(a => a.Subject == "firebase:test-firebase:test-google-uid")));
            var account = db.Accounts.Single(a => a.Subject == "firebase:test-firebase:test-google-uid");
            AssertLifecycle("AccountRegistered", account.Id, account.Id);
            Assert.Equal(2, logs.Events.Count(e => e.Properties.GetValueOrDefault("EventName") is ScalarValue { Value: "AccountSignedIn" }));
        }
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await c.PostAsJsonAsync("/auth/dev/aarav", new { })).StatusCode);
    }
    private sealed record SanctionFailure(string Error, AccountSanction? Sanction);
    async Task<SanctionFailure> RefusedSignIn(HttpClient c)
    {
        var response = await PostAllowFailure(c, "/auth/firebase", new FirebaseLoginInput("sanctioned-google"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SanctionFailure>(Wire.Json))!;
    }

    [Fact]
    public async Task Suspended_and_banned_members_see_why_at_sign_in_and_can_appeal_once()
    {
        using var anon = Client();
        await Post(anon, "/auth/firebase", new FirebaseLoginInput("sanctioned-google"));
        Guid member;
        using (var scope = factory.Services.CreateScope())
            member = scope.ServiceProvider.GetRequiredService<VeganAdda.Web.Data.CommunityDb>().Accounts.Single(a => a.Subject == "firebase:test-firebase:sanctioned-uid").Id;
        var reviewer = await f.Member(admin: true);
        var secondReviewer = await f.Member(admin: true);
        using var admin = Client(reviewer);
        using var secondAdmin = Client(secondReviewer);
        var path = $"/api/admin/members/{member}/sanction";

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(admin, "/api/admin/moderate", new ModerateInput(member, "suspend"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(admin, path, new SanctionInput(SanctionKind.Suspend, 3, "Spam"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(admin, path, new SanctionInput(SanctionKind.Ban, 0, "  "))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(admin, $"/api/admin/members/{secondReviewer}/sanction", new SanctionInput(SanctionKind.Ban, 0, "No"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAllowFailure(Client(await f.Member()), path, new SanctionInput(SanctionKind.Ban, 0, "No"))).StatusCode);

        await Post(admin, path, new SanctionInput(SanctionKind.Suspend, 30, "Repeated unwanted messages."));
        var suspended = await RefusedSignIn(anon);
        Assert.False(suspended.Sanction!.Banned);
        Assert.Equal("Repeated unwanted messages.", suspended.Sanction.Reason);
        Assert.InRange(suspended.Sanction.Until!.Value, DateTimeOffset.UtcNow.AddDays(29), DateTimeOffset.UtcNow.AddDays(31));
        Assert.False(suspended.Sanction.Appealed);
        Assert.Contains("suspended until", suspended.Error);

        // A ban supersedes the suspension, and an appeal token from the suspension no longer works.
        await Post(admin, path, new SanctionInput(SanctionKind.Ban, 0, "Harassment of several members."));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAllowFailure(anon, "/api/appeals", new SanctionAppealInput(suspended.Sanction.AppealToken, "Please reconsider."))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAllowFailure(admin, path, new SanctionInput(SanctionKind.Suspend, 7, "Lighter"))).StatusCode);
        var banned = await RefusedSignIn(anon);
        Assert.True(banned.Sanction!.Banned);
        Assert.Null(banned.Sanction.Until);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(anon, "/api/appeals", new SanctionAppealInput("forged", "Please reconsider."))).StatusCode);

        await Post(anon, "/api/appeals", new SanctionAppealInput(banned.Sanction.AppealToken, "I was defending myself. Please reconsider."));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAllowFailure(anon, "/api/appeals", new SanctionAppealInput(banned.Sanction.AppealToken, "Again"))).StatusCode);
        Assert.True((await RefusedSignIn(anon)).Sanction!.Appealed);
        Assert.Contains((await secondAdmin.GetFromJsonAsync<NotificationList>("/api/notifications", Wire.Json))!.Items, n => n.Kind == "sanction-appeal");

        var appeal = Assert.Single((await admin.GetFromJsonAsync<AdminData>("/api/admin?section=Reports", Wire.Json))!.Appeals!, a => a.MemberId == member);
        Assert.True(appeal.Banned);
        Assert.True(appeal.StillSanctioned);
        Assert.Equal("Harassment of several members.", appeal.Reason);
        Assert.Equal("I was defending myself. Please reconsider.", appeal.Message);
        var people = await admin.GetFromJsonAsync<AdminData>("/api/admin?section=Members&verification=all&pageSize=100&memberSort=newest", Wire.Json);
        Assert.Contains(people!.People, p => p.Id == member && p.Banned && p.Suspended);

        await Post(admin, $"/api/admin/appeals/{appeal.Id}/uphold", new { });
        Assert.DoesNotContain((await admin.GetFromJsonAsync<AdminData>("/api/admin?section=Reports", Wire.Json))!.Appeals!, a => a.MemberId == member);
        await RefusedSignIn(anon);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VeganAdda.Web.Data.CommunityDb>();
            Assert.Equal(2, await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.SanctionNotices.Where(n => n.AccountId == member)));
        }
        AssertLifecycleSeen("MemberSuspended", member, reviewer);
        AssertLifecycleSeen("MemberBanned", member, reviewer);
        foreach (var entry in logs.Events.Select(SafeOperationalLogSink.Sanitize).OfType<LogEvent>())
            Assert.DoesNotContain("Harassment of several", entry.RenderMessage() + string.Join(" ", entry.Properties));

        await Post(admin, "/api/admin/moderate", new ModerateInput(member, "restore"));
        Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/auth/firebase", new FirebaseLoginInput("sanctioned-google"))).StatusCode);

        // A suspension ends on its own once its period is over.
        await Post(admin, path, new SanctionInput(SanctionKind.Suspend, 7, "Spam links."));
        await RefusedSignIn(anon);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VeganAdda.Web.Data.CommunityDb>();
            var sanction = db.MemberSanctions.Single(s => s.AccountId == member);
            sanction.Until = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/auth/firebase", new FirebaseLoginInput("sanctioned-google"))).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VeganAdda.Web.Data.CommunityDb>();
            Assert.False(db.Accounts.Single(a => a.Id == member).Suspended);
            Assert.False(db.MemberSanctions.Any(s => s.AccountId == member));
        }
    }

    async Task<HttpResponseMessage> PostAllowFailure(HttpClient c, string path, object body)
    {
        var token = await c.GetFromJsonAsync<Csrf>("/api/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", token!.Token); return await c.SendAsync(request);
    }

    [Fact]
    public async Task Profile_phone_requires_the_owners_current_firebase_number_and_shares_only_on_request()
    {
        const string profilePhone = "/api/profile/phone";
        const string verifiedNumber = "+12025550105";
        var owner = await f.Member();
        var viewer = await f.Member();
        await using (var db = f.Db())
        {
            (await db.Accounts.FindAsync(owner))!.Subject = "firebase:test-firebase:profile-phone-uid";
            await db.SaveChangesAsync();
        }
        using var me = Client(owner);
        using var other = Client(viewer);
        var details = $"/api/people/{owner}";
        Assert.True((await me.GetFromJsonAsync<ProfilePhone>(profilePhone))!.CanVerify);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAllowFailure(me, profilePhone + "/verify", new ProfilePhoneProof("good-google", "phone-proof"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAllowFailure(me, profilePhone + "/verify", new ProfilePhoneProof("profile-google", "stale-phone-proof"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(me, profilePhone + "/authorize", new FirebaseLoginInput("profile-google"))).StatusCode);

        var saved = await (await Post(me, profilePhone + "/verify", new ProfilePhoneProof("profile-google", "phone-proof"))).Content.ReadFromJsonAsync<ProfilePhone>();
        Assert.Equal(verifiedNumber, saved!.Number);
        Assert.False(saved.Shared);
        var verifier = Assert.IsType<TestFirebaseVerifier>(factory.Services.GetRequiredService<VeganAdda.Web.Services.IFirebaseIdentityVerifier>());
        Assert.Equal("phone-only-uid", Assert.Single(verifier.CleanedUids));
        Assert.Null((await other.GetFromJsonAsync<Person>(details))!.PhoneNumber);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAllowFailure(me, profilePhone + "/visibility", new ProfilePhoneVisibility(true, "+12025550106"))).StatusCode);
        await Post(me, profilePhone + "/visibility", new ProfilePhoneVisibility(true, verifiedNumber));
        Assert.Equal(verifiedNumber, (await other.GetFromJsonAsync<Person>(details))!.PhoneNumber);
        using var anon = Client();
        Assert.DoesNotContain(verifiedNumber, await anon.GetStringAsync("/api/people"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(details)).StatusCode);

        await Post(me, $"/api/people/{viewer}/block", new { });
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(details)).StatusCode);
        using var remove = new HttpRequestMessage(HttpMethod.Delete, profilePhone);
        remove.Headers.Add("X-CSRF-TOKEN", (await me.GetFromJsonAsync<Csrf>("/api/csrf"))!.Token);
        var removed = await (await me.SendAsync(remove)).Content.ReadFromJsonAsync<ProfilePhone>();
        Assert.Null(removed!.Number);
        Assert.False(removed.Shared);
    }
    [Fact] public async Task Static_downloads_do_not_exhaust_api_limits_but_connection_requests_are_limited()
    {
        using var c=Client(await f.Member());
        for(int i=0;i<250;i++) Assert.Equal(HttpStatusCode.OK,(await c.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await c.GetAsync("/api/session")).StatusCode);
        var recipient=await f.Member();
        for(int i=0;i<15;i++) await Post(c,"/api/connections",new ConnectionInput(recipient));
        var token=await c.GetFromJsonAsync<Csrf>("/api/csrf");
        using var req=new HttpRequestMessage(HttpMethod.Post,"/api/connections"){Content=JsonContent.Create(new ConnectionInput(recipient))}; req.Headers.Add("X-CSRF-TOKEN",token!.Token);
        Assert.Equal(HttpStatusCode.TooManyRequests,(await c.SendAsync(req)).StatusCode);
    }
    [Fact] public async Task Upload_rejects_fake_images_and_normalizes_valid_images_to_owned_jpeg()
    {
        var user = await f.Member(); using var c = Client(user);
        async Task<HttpResponseMessage> Upload(byte[] bytes)
        {
            var token = await c.GetFromJsonAsync<Csrf>("/api/csrf"); using var form = new MultipartFormDataContent();
            var content = new ByteArrayContent(bytes); content.Headers.ContentType = new("image/png"); form.Add(content, "file", "../../fake.png");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/upload") { Content = form }; req.Headers.Add("X-CSRF-TOKEN", token!.Token); return await c.SendAsync(req);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload("not an image"u8.ToArray())).StatusCode);
        using var bitmap = new SKBitmap(8, 8); bitmap.Erase(SKColors.Green); using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
        var result = await Upload(encoded.ToArray()); Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var path = (await result.Content.ReadFromJsonAsync<UploadResult>())!.Path;
        Assert.Matches("^/media/[a-f0-9]{32}\\.jpg$", path);
        Assert.Equal("image/jpeg", (await c.GetAsync(path)).Content.Headers.ContentType!.MediaType);
        using var other = Client(await f.Member()); Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        var profile = await c.GetFromJsonAsync<ProfileInput>("/api/profile"); profile!.Photo = path;
        Assert.Null(profile.PhotoFocus);
        profile.PhotoFocus = new PhotoFocus(101, 20);
        var csrf = await c.GetFromJsonAsync<Csrf>("/api/csrf");
        using var invalidFocus = new HttpRequestMessage(HttpMethod.Post, "/api/profile") { Content = JsonContent.Create(profile) };
        invalidFocus.Headers.Add("X-CSRF-TOKEN", csrf!.Token);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(invalidFocus)).StatusCode);
        profile.PhotoFocus = new PhotoFocus(75, 20);
        Assert.Equal(HttpStatusCode.OK,(await Post(c,"/api/profile",profile)).StatusCode);
        var saved = (await c.GetFromJsonAsync<ProfileInput>("/api/profile"))!;
        Assert.True(saved.VeganVerified);
        Assert.Equal(profile.PhotoFocus, saved.PhotoFocus);
        using var anon = Client();
        var preview = "/media/preview/" + path[7..];
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(path)).StatusCode);
        using (var response = await anon.GetAsync(preview))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType!.MediaType);
            using var thumbnail = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync());
            Assert.True(thumbnail.Width <= 320 && thumbnail.Height <= 320);
        }
        Assert.Equal(profile.PhotoFocus, (await other.GetFromJsonAsync<Person>($"/api/people/{user}"))!.PhotoFocus);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"/api/people/{user}")).StatusCode);
        using var admin = Client(await f.Member(admin: true));
        Assert.Equal(HttpStatusCode.OK, (await Post(admin, "/api/admin/profile-review", new VeganVerificationInput(user, true))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync(preview)).StatusCode);
        saved.Public = false;
        Assert.Equal(HttpStatusCode.OK, (await Post(c, "/api/profile", saved)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(preview)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(path)).StatusCode);
        saved.Public = true;

        saved.PhotoFocus = null;
        Assert.Equal(HttpStatusCode.OK, (await Post(c, "/api/profile", saved)).StatusCode);
        Assert.Equal(profile.PhotoFocus, (await c.GetFromJsonAsync<ProfileInput>("/api/profile"))!.PhotoFocus);
        saved.Photo = "";
        Assert.Equal(HttpStatusCode.OK, (await Post(c, "/api/profile", saved)).StatusCode);
        Assert.Null((await c.GetFromJsonAsync<ProfileInput>("/api/profile"))!.PhotoFocus);
    }
    [Theory]
    [InlineData("", HttpStatusCode.OK, AdminPaging.DefaultPageSize)]
    [InlineData("?pageSize=50", HttpStatusCode.OK, 50)]
    [InlineData("?pageSize=7", HttpStatusCode.BadRequest)]
    [InlineData("?pageSize=abc", HttpStatusCode.BadRequest)]
    [InlineData("?pageSize=2147483648", HttpStatusCode.BadRequest)]
    [InlineData("?pageSize=", HttpStatusCode.BadRequest)]
    public async Task Admin_validates_explicit_page_size(string query, HttpStatusCode status, int? expectedSize = null)
    {
        using var admin = Client(await f.Member(admin: true));
        using var response = await admin.GetAsync("/api/admin" + query);

        Assert.Equal(status, response.StatusCode);
        if (expectedSize.HasValue)
            Assert.Equal(expectedSize.Value, (await response.Content.ReadFromJsonAsync<AdminData>())!.PageSize);
    }

    [Fact] public async Task Reports_validate_reasons_and_keep_screenshots_private_and_owned()
    {
        var reporter = await f.Member(); var subject = await f.Member(); var stranger = await f.Member();
        using var member = Client(reporter); using var target = Client(subject); using var other = Client(stranger);
        using var admin = Client(await f.Member(admin: true)); using var anonymous = Client();
        using var bitmap = new SKBitmap(8, 8); bitmap.Erase(SKColors.Blue);
        using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
        var token = await member.GetFromJsonAsync<Csrf>("/api/csrf");
        using var form = new MultipartFormDataContent(); var content = new ByteArrayContent(encoded.ToArray());
        content.Headers.ContentType = new("image/png"); form.Add(content, "file", "screenshot.png");
        using var upload = new HttpRequestMessage(HttpMethod.Post, "/api/upload?purpose=report") { Content = form };
        upload.Headers.Add("X-CSRF-TOKEN", token!.Token);
        var response = await member.SendAsync(upload); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var path = (await response.Content.ReadFromJsonAsync<UploadResult>())!.Path;
        Assert.Matches("^/report-media/[a-f0-9]{32}\\.jpg$", path);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync(path)).StatusCode);
        foreach (var viewer in new[] { anonymous, target, other, admin }) Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(path)).StatusCode);

        async Task<HttpResponseMessage> Report(HttpClient client, ReportInput input)
        {
            var csrf = await client.GetFromJsonAsync<Csrf>("/api/csrf");
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/people/{subject}/report") { Content = JsonContent.Create(input) };
            request.Headers.Add("X-CSRF-TOKEN", csrf!.Token); return await client.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Report(member, new(subject, ""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Report(member, new(subject, "Unsupported"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Report(member, new(subject, "Other", new string('a', 1001)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Report(member, new(subject, "Other", Screenshot: "/media/" + path[14..]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Report(other, new(subject, "Spam", Screenshot: path))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Report(member, new(subject, "Harassment", "  Private details  ", path))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Report(member, new(subject, "Not a vegan"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Report(member, new(subject, "Appears to be under 18"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);
        var cache = (await admin.GetAsync(path)).Headers.CacheControl!;
        Assert.True(cache.Private); Assert.True(cache.NoStore);
        foreach (var viewer in new[] { anonymous, target, other }) Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(path)).StatusCode);
        var reports = await admin.GetFromJsonAsync<AdminData>("/api/admin?section=Reports");
        var report = Assert.Single(reports!.Reports, r => r.Screenshot == path);
        Assert.Equal("Harassment", report.Reason); Assert.Equal("Private details", report.Details);
        Assert.DoesNotContain(path, await (await target.GetAsync($"/api/people/{reporter}")).Content.ReadAsStringAsync());
        var profile = await member.GetFromJsonAsync<ProfileInput>("/api/profile"); profile!.Photo = path;
        var csrfToken = await member.GetFromJsonAsync<Csrf>("/api/csrf");
        using var save = new HttpRequestMessage(HttpMethod.Post, "/api/profile") { Content = JsonContent.Create(profile) };
        save.Headers.Add("X-CSRF-TOKEN", csrfToken!.Token);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.SendAsync(save)).StatusCode);
    }
    [Fact] public async Task SignalR_authenticates_origin_and_delivers_invalidation_after_persisted_message()
    {
        var a = await f.Member(); var b = await f.Member(); using var ca = Client(a); using var cb = Client(b);
        await Post(ca,"/api/connections",new ConnectionInput(b)); await Post(cb,"/api/connections/accept",new ConnectionInput(a));
        using var anon = Client(); Assert.Equal(HttpStatusCode.Unauthorized,(await anon.PostAsync("/hubs/community/negotiate?negotiateVersion=1",null)).StatusCode);
        ca.DefaultRequestHeaders.Add("Origin","https://evil.test"); Assert.Equal(HttpStatusCode.Forbidden,(await ca.PostAsync("/hubs/community/negotiate?negotiateVersion=1",null)).StatusCode); ca.DefaultRequestHeaders.Remove("Origin");
        await using var hub = new HubConnectionBuilder().WithUrl("http://localhost/hubs/community", o => { o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler(); o.Transports = HttpTransportType.LongPolling; o.Headers["X-Test-User"] = b.ToString(); }).Build();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); hub.On<string>("Changed", area => { Assert.Equal("Messaging", area); changed.TrySetResult(); }); await hub.StartAsync();
        var key = CommunityServicePair(a,b);
        var response = await Post(ca,$"/api/conversations/{key}/messages",new MessageInput(Guid.NewGuid(),"Realtime integration test")); Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(8));
        var history = await cb.GetFromJsonAsync<MessagePage>($"/api/conversations/{key}/messages"); Assert.Single(history!.Items);
        await hub.StopAsync();
    }
    [Fact] public async Task Safety_connection_and_moderation_transitions_are_recorded_with_identifiers_only()
    {
        var a = await f.Member(); var b = await f.Member(); var admin = await f.Member(admin: true);
        using var ca = Client(a); using var cb = Client(b); using var ad = Client(admin);
        await Post(ca, "/api/connections", new ConnectionInput(b, "Private introduction"));
        await Post(cb, "/api/connections/accept", new ConnectionInput(a));
        AssertLifecycleSeen("ConnectionRequested", a, a);
        AssertLifecycleSeen("ConnectionAccepted", b, b);

        Assert.Equal(HttpStatusCode.OK, (await Post(ca, $"/api/people/{b}/report", new ReportInput(b, "Spam", "Private report details"))).StatusCode);
        AssertLifecycleSeen("MemberReported", b, a);
        await Post(ca, $"/api/people/{b}/block", new { });
        await Post(ca, $"/api/people/{b}/unblock", new { });
        AssertLifecycleSeen("MemberBlocked", a, a);
        AssertLifecycleSeen("MemberUnblocked", a, a);

        await Post(ad, $"/api/admin/members/{b}/sanction", new SanctionInput(SanctionKind.Suspend, 7, "Private sanction reason"));
        await Post(ad, "/api/admin/moderate", new ModerateInput(b, "restore"));
        AssertLifecycleSeen("MemberSuspended", b, admin);
        AssertLifecycleSeen("MemberRestored", b, admin);

        var report = (await ad.GetFromJsonAsync<AdminData>("/api/admin?section=Reports"))!.Reports.First(r => r.SubjectId == b && !r.Resolved);
        await Post(ad, "/api/admin/moderate", new ModerateInput(report.Id, "resolve"));
        var resolved = Assert.Single(logs.Events, e => Name(e) == "ReportResolved" && e.Properties["SubjectId"] is ScalarValue { Value: Guid id } && id == report.Id);
        var safeResolved = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(resolved));
        Assert.Equal(admin, ((ScalarValue)safeResolved.Properties["ActorId"]).Value);
        Assert.Contains("report", safeResolved.RenderMessage());

        foreach (var entry in logs.Events.Where(e => Name(e) != null).Select(SafeOperationalLogSink.Sanitize).OfType<LogEvent>())
            Assert.DoesNotContain("Private", entry.RenderMessage() + string.Join(" ", entry.Properties));
    }
    static string? Name(LogEvent e) => e.Properties.GetValueOrDefault("EventName") is ScalarValue { Value: string name } ? name : null;
    void AssertLifecycleSeen(string eventName, Guid accountId, Guid actorId)
    {
        var safe = logs.Events.Where(e => Name(e) == eventName).Select(SafeOperationalLogSink.Sanitize).OfType<LogEvent>()
            .Where(e => e.Properties.GetValueOrDefault("AccountId") is ScalarValue { Value: Guid id } && id == accountId).ToList();
        var entry = Assert.Single(safe);
        Assert.Equal(actorId, ((ScalarValue)entry.Properties["ActorId"]).Value);
    }
    [Fact]
    public async Task Authenticated_api_requests_record_one_activity_day_and_stats_route_is_admin_only()
    {
        var admin = await f.Member(admin: true); var member = await f.Member();
        var anonymous = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/stats")).StatusCode);
        var memberClient = Client(member);
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await memberClient.GetAsync("/api/unread")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.GetAsync("/api/admin/stats")).StatusCode);
        var response = await Client(admin).GetAsync("/api/admin/stats?days=7");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await response.Content.ReadFromJsonAsync<StatsReport>(Wire.Json);
        Assert.Equal(7, report!.DailyActive.Count);
        await using var db = f.Db();
        Assert.Equal(1, await db.AccountActivity.CountAsync(x => x.AccountId == member));
        Assert.Equal(0, await db.AccountActivity.CountAsync(x => x.AccountId == Guid.Empty));
    }
    static string CommunityServicePair(Guid a, Guid b) => VeganAdda.Web.Features.Shared.FeatureService.Pair(a,b);
    public void Dispose() { factory.Dispose(); foreach (var item in oldFirebaseEnvironment) Environment.SetEnvironmentVariable(item.Key, item.Value); if (Directory.Exists(storage)) Directory.Delete(storage, true); }
    record Csrf(string Token);
    record UploadResult(string Path);
    void AssertLifecycle(string eventName, Guid accountId, Guid actorId)
    {
        var entry = Assert.Single(logs.Events, e => e.Properties.GetValueOrDefault("EventName") is ScalarValue { Value: string name } && name == eventName);
        var safe = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(entry));
        Assert.Equal(accountId, ((ScalarValue)safe.Properties["AccountId"]).Value);
        Assert.Equal(actorId, ((ScalarValue)safe.Properties["ActorId"]).Value);
        Assert.DoesNotContain("Updated profile for review", safe.RenderMessage());
    }
    private sealed class CapturedLogs : ILogEventSink
    {
        public System.Collections.Concurrent.ConcurrentQueue<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }
    private sealed class TestFirebaseVerifier : VeganAdda.Web.Services.IFirebaseIdentityVerifier
    {
        public List<string> CleanedUids { get; } = [];
        public Task<VeganAdda.Web.Services.VerifiedFirebaseIdentity?> Verify(string idToken) => Task.FromResult<VeganAdda.Web.Services.VerifiedFirebaseIdentity?>(idToken switch
        {
            "good-google" => new("test-google-uid", "Test Member", "google.com"),
            "profile-google" => new("profile-phone-uid", "Test Member", "google.com"),
            "sanctioned-google" => new("sanctioned-uid", "Sanctioned Member", "google.com"),
            "phone-proof" => new("phone-only-uid", "", "phone", "+12025550105", DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            "stale-phone-proof" => new("phone-only-uid", "", "phone", "+12025550105", DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds()),
            "other-provider" => new("test-other-uid", "Other Provider", "password"),
            _ => null
        });
        public Task<string?> GetCurrentPhoneNumber(string uid) => Task.FromResult<string?>(uid == "phone-only-uid" ? "+12025550105" : null);
        public Task TryDeletePhoneVerificationUser(VeganAdda.Web.Services.VerifiedFirebaseIdentity identity)
        {
            CleanedUids.Add(identity.Uid);
            return Task.CompletedTask;
        }
    }
    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-User"],out var id)) return Task.FromResult(AuthenticateResult.NoResult());
            return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString())],"Test")),"Test")));
        }
    }
}

