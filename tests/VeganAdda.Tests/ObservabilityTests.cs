using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;
using Serilog;
using Serilog.Events;
using Serilog.Parsing;
using VeganAdda.Web.Observability;

namespace VeganAdda.Tests;

public class ObservabilityTests
{
    [Fact]
    public void Lifecycle_information_reaches_external_sink_with_account_correlation_only()
    {
        var accountId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var source = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("Lifecycle {EventName} for account {AccountId} by actor {ActorId}"),
            [new("SourceContext", new ScalarValue(LifecycleEvents.Category)),
             new("EventName", new ScalarValue("ProfileApproved")),
             new("AccountId", new ScalarValue(accountId)),
             new("ActorId", new ScalarValue(actorId)),
             new("Name", new ScalarValue("private-name")),
             new("RequestPath", new ScalarValue("/referrals/private-code"))]);
        var safe = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(source));
        Assert.Equal(accountId, ((ScalarValue)safe.Properties["AccountId"]).Value);
        Assert.Equal(actorId, ((ScalarValue)safe.Properties["ActorId"]).Value);
        Assert.Contains("ProfileApproved", safe.RenderMessage());
        Assert.DoesNotContain("private", string.Join(" ", safe.Properties));
        foreach (var category in new[] { "VeganAdda.Web.Features.Profiles.ProfilesService", "Serilog.AspNetCore.RequestLoggingMiddleware", "Microsoft.Hosting.Lifetime" })
        {
            source.AddOrUpdateProperty(new("SourceContext", new ScalarValue(category)));
            Assert.Null(SafeOperationalLogSink.Sanitize(source));
        }
    }

    [Fact]
    public void Profile_reminder_summary_reaches_external_sink_with_counts_only()
    {
        var actorId = Guid.NewGuid();
        var source = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("Lifecycle {EventName} by actor {ActorId}: {Sent} sent, {Skipped} skipped, {Failed} failed"),
            [new("SourceContext", new ScalarValue(LifecycleEvents.Category)),
             new("EventName", new ScalarValue("ProfileRemindersSent")),
             new("ActorId", new ScalarValue(actorId)),
             new("Sent", new ScalarValue(19)),
             new("Skipped", new ScalarValue(2)),
             new("Failed", new ScalarValue(1)),
             new("Recipient", new ScalarValue("private@example.com"))]);
        var safe = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(source));
        Assert.Contains("19 sent, 2 skipped, 1 failed", safe.RenderMessage());
        Assert.DoesNotContain("private", string.Join(" ", safe.Properties));
    }

    [Fact]
    public void Subject_lifecycle_events_reach_external_sink_with_subject_identifiers()
    {
        var eventId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var source = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("Lifecycle {EventName} for {SubjectKind} {SubjectId} by actor {ActorId}"),
            [new("SourceContext", new ScalarValue(LifecycleEvents.Category)),
             new("EventName", new ScalarValue("EventApproved")),
             new("SubjectKind", new ScalarValue("event")),
             new("SubjectId", new ScalarValue(eventId)),
             new("ActorId", new ScalarValue(actorId)),
             new("Title", new ScalarValue("private-title"))]);
        var safe = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(source));
        Assert.Contains($"EventApproved\" for \"event\" {eventId}", safe.RenderMessage());
        Assert.DoesNotContain("private", string.Join(" ", safe.Properties));
    }

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value)).Build();

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public void Analytics_does_not_load_outside_production(string environment) =>
        Assert.Null(AnalyticsSettings.FromConfiguration(Config(("Analytics:Umami:ScriptUrl", "https://analytics.example/script.js"),
            ("Analytics:Umami:WebsiteId", Guid.NewGuid().ToString())), new TestEnvironment(environment)));

    [Fact]
    public void Analytics_requires_explicit_configuration_and_validates_csp_origin()
    {
        var environment = new TestEnvironment("Production");
        Assert.Null(AnalyticsSettings.FromConfiguration(Config(), environment));
        var website = Guid.NewGuid().ToString();
        var settings = AnalyticsSettings.FromConfiguration(Config(("Analytics:Umami:ScriptUrl", "https://analytics.example/script.js"),
            ("Analytics:Umami:WebsiteId", website)), environment);
        Assert.Equal("https://analytics.example", settings!.Origin);
        foreach (var url in new[] { "http://analytics.example/script.js", "https://user:pass@analytics.example/script.js", "https://analytics.example/script.js?token=private", "https://analytics.example/script.js#value" })
            Assert.Throws<InvalidOperationException>(() => AnalyticsSettings.FromConfiguration(Config(
                ("Analytics:Umami:ScriptUrl", url), ("Analytics:Umami:WebsiteId", website)), environment));
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.6778.81 Mobile Safari/537.36", "Chrome 131 Android")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/26.0 Chrome/122.0.0.0 Mobile Safari/537.36", "Samsung Internet 26 Android")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1", "Safari 18 iOS")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0", "Edge 131 Windows")]
    [InlineData(null, "other other")]
    public void Startup_reports_keep_only_the_browser_family_version_and_platform(string? userAgent, string browser)
        => Assert.Equal(browser, StartupReports.Browser(userAgent));

    [Fact]
    public void Startup_report_file_names_must_be_the_apps_own_start_up_files()
    {
        var files = StartupReports.Files.From(["_framework/dotnet.native.brtyf2p7t5.wasm", "_framework/dotnet.native.brtyf2p7t5.wasm.br", "/_framework/App.Contracts.j0fq6sflid.wasm", "_content/VeganAdda.UI/app.5b6wj7h75h.css"]);
        Assert.Contains("dotnet.native.brtyf2p7t5.wasm", files.Exact);
        Assert.Contains("App.Contracts.wasm", files.Unversioned);
        Assert.DoesNotContain("dotnet.native.brtyf2p7t5.wasm.br", files.Exact);
        Assert.DoesNotContain(files.Exact, name => name.EndsWith(".css", StringComparison.Ordinal));
    }

    [Fact]
    public void Startup_reports_reach_the_external_sink_with_their_own_fields_only()
    {
        var source = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("Startup {StartupOutcome} after {StartupSeconds}s"),
            [new("SourceContext", new ScalarValue(StartupReports.Category)),
             new("StartupOutcome", new ScalarValue("recovered")),
             new("StartupSeconds", new ScalarValue(12)),
             new("AccountId", new ScalarValue(Guid.NewGuid())),
             new("RequestPath", new ScalarValue("/people/private"))]);
        var safe = Assert.IsType<LogEvent>(SafeOperationalLogSink.Sanitize(source));
        Assert.Equal("recovered", ((ScalarValue)safe.Properties["StartupOutcome"]).Value);
        Assert.False(safe.Properties.ContainsKey("AccountId"));
        Assert.False(safe.Properties.ContainsKey("RequestPath"));
    }

    [Theory]
    [InlineData("people?page=1", "people")]
    [InlineData("people/3f2c9a8e-0000-0000-0000-000000000000/events?page=1", "people")]
    [InlineData("admin/stats?days=7", "admin")]
    [InlineData("profile", "profile")]
    [InlineData("someone@example.com", "other")]
    [InlineData(null, "unnamed")]
    public void Page_reads_are_named_by_their_first_path_segment_only(string? path, string name)
        => Assert.Equal(name, PageTimings.ReadName(path));

    [Theory]
    [InlineData("page", 5.0, true)]
    [InlineData("api", 100.0, false)]
    [InlineData("api", 400.0, true)]
    [InlineData("static", 400.0, false)]
    [InlineData("static", 1500.0, true)]
    public void Successful_requests_reach_the_external_log_when_they_are_pages_or_slow(string kind, double elapsed, bool kept)
    {
        var source = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms"),
            [new("SourceContext", new ScalarValue("Serilog.AspNetCore.RequestLoggingMiddleware")),
             new("RequestPath", new ScalarValue("/")), new("RequestKind", new ScalarValue(kind)), new("Elapsed", new ScalarValue(elapsed)),
             new("PageReads", new ScalarValue(2)), new("AccountId", new ScalarValue(Guid.NewGuid()))]);
        var safe = SafeOperationalLogSink.Sanitize(source);
        Assert.Equal(kept, safe != null);
        if (safe != null)
        {
            Assert.True(safe.Properties.ContainsKey("PageReads"));
            Assert.False(safe.Properties.ContainsKey("AccountId"));
        }
    }

    [Fact]
    public void External_logs_drop_framework_events_exception_messages_and_unknown_properties()
    {
        var source = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Error, new Exception("private-token"),
            new MessageTemplateParser().Parse("Failure {ExceptionType}"),
            [new("SourceContext", new ScalarValue("VeganAdda.Web.Services.Example")),
             new("ExceptionType", new ScalarValue("Exception")),
             new("RequestPath", new ScalarValue("/referrals/private-code")),
             new("FirebaseError", new ScalarValue("private-token")),
             new("UserId", new ScalarValue("member-id"))]);
        var safe = SafeOperationalLogSink.Sanitize(source)!;
        Assert.NotNull(safe);
        Assert.Null(safe.Exception);
        Assert.DoesNotContain("private", string.Join(" ", safe.Properties));
        Assert.False(safe.Properties.ContainsKey("UserId"));
        source.AddOrUpdateProperty(new("SourceContext", new ScalarValue("Microsoft.EntityFrameworkCore.Database.Command")));
        Assert.Null(SafeOperationalLogSink.Sanitize(source));
    }

    [Fact]
    public void Better_stack_is_optional_and_rejects_wrong_or_partial_ingestion_settings()
    {
        BetterStackLogging.Configure(new LoggerConfiguration(), Config());
        Assert.Throws<InvalidOperationException>(() => BetterStackLogging.Configure(new LoggerConfiguration(),
            Config(("Monitoring:BetterStack:SourceToken", "test-token"))));
        Assert.Throws<InvalidOperationException>(() => BetterStackLogging.Configure(new LoggerConfiguration(),
            Config(("Monitoring:BetterStack:SourceToken", "test-token"), ("Monitoring:BetterStack:Endpoint", "https://unrelated.example"))));
    }

    private sealed class TestEnvironment(string environment) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environment;
        public string ApplicationName { get; set; } = "VeganAdda.Web";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
