using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace VeganAdda.Web.Observability;

public static class BetterStackLogging
{
    public static void Configure(LoggerConfiguration logger, IConfiguration configuration)
    {
        var token = configuration["Monitoring:BetterStack:SourceToken"];
        var endpoint = configuration["Monitoring:BetterStack:Endpoint"];
        if (string.IsNullOrWhiteSpace(token) && string.IsNullOrWhiteSpace(endpoint)) return;
        if (string.IsNullOrWhiteSpace(token) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || !uri.Host.EndsWith(".betterstackdata.com", StringComparison.OrdinalIgnoreCase) ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.AbsolutePath != "/")
            throw new InvalidOperationException("Better Stack requires a source token and its HTTPS betterstackdata.com ingestion origin.");

        var destination = new LoggerConfiguration().MinimumLevel.Information()
            .WriteTo.BetterStack(sourceToken: token, betterStackEndpoint: uri.GetLeftPart(UriPartial.Authority),
                queueLimitBytes: 5 * 1024 * 1024, retries: 3, maxFlushTime: TimeSpan.FromSeconds(5))
            .CreateLogger();
        logger.WriteTo.Sink(new SafeOperationalLogSink(destination), LogEventLevel.Information);
    }
}

// Keep raw framework logs local. External operational events use a property
// allowlist and never include exception messages, data, or request scope values.
public sealed class SafeOperationalLogSink(Logger destination) : ILogEventSink, IDisposable
{
    private static readonly HashSet<string> Allowed =
    ["Application", "Environment", "SourceContext", "RequestId", "TraceId", "ExceptionType", "StackTrace", "Type", "FirebaseErrorCode",
     "StatusCode", "Elapsed", "RequestMethod"];

    public static LogEvent? Sanitize(LogEvent source)
    {
        var category = source.Properties.GetValueOrDefault("SourceContext") is ScalarValue { Value: string value } ? value : "";
        var request = category == "Serilog.AspNetCore.RequestLoggingMiddleware";
        var lifecycle = category == LifecycleEvents.Category;
        var startup = category == StartupReports.Category;
        var timedRequest = request && source.Level == LogEventLevel.Information && Profiled(source);
        if (source.Level < LogEventLevel.Information || (source.Level < LogEventLevel.Warning && !lifecycle && !startup && !timedRequest) ||
            !(category.StartsWith("VeganAdda.", StringComparison.Ordinal) || request || source.Level == LogEventLevel.Fatal)) return null;
        var properties = source.Properties
            .Where(p => Allowed.Contains(p.Key) || (request && (p.Key is "RequestPath" or "RequestKind" || p.Key.StartsWith("Page", StringComparison.Ordinal)))
                || (lifecycle && p.Key is "EventName" or "AccountId" or "ActorId" or "Sent" or "Skipped" or "Failed" or "Unconfirmed" or "SubjectKind" or "SubjectId")
                || (startup && p.Key.StartsWith("Startup", StringComparison.Ordinal)))
            .Select(p => new LogEventProperty(p.Key, p.Value)).ToList();
        if (source.Exception is not null && !source.Properties.ContainsKey("ExceptionType"))
            properties.Add(new("ExceptionType", new ScalarValue(source.Exception.GetType().Name)));
        return new LogEvent(source.Timestamp, source.Level, null, source.MessageTemplate, properties,
            source.TraceId ?? default, source.SpanId ?? default);
    }

    // Successful requests worth profiling: every page, and API calls or anything else when slow.
    public const double SlowApiMs = 250, SlowOtherMs = 1000;
    private static bool Profiled(LogEvent source)
    {
        var kind = source.Properties.GetValueOrDefault("RequestKind") is ScalarValue { Value: string k } ? k : "";
        var elapsed = source.Properties.GetValueOrDefault("Elapsed") is ScalarValue { Value: double e } ? e : 0;
        return kind == "page" || (kind == "api" && elapsed >= SlowApiMs) || elapsed >= SlowOtherMs;
    }

    public void Emit(LogEvent logEvent)
    {
        if (Sanitize(logEvent) is { } safe) destination.Write(safe);
    }

    public void Dispose() => destination.Dispose();
}
