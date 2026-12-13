using System.Diagnostics;
using System.Globalization;

namespace VeganAdda.Web.Observability;

/// <summary>
/// Times a server-rendered page: how long until its first byte (the prerender, since the page is
/// written once rendering finishes) and how much of that went to API reads. The totals go to the
/// browser in a Server-Timing header, which startup.js reports, and to the request log. A read is
/// named by the first segment of its API path, such as "people", never by its ids or query.
/// </summary>
public sealed class PageTimings
{
    private const string Key = "VeganAdda.PageTimings";
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly Lock gate = new();

    public int Reads { get; private set; }
    public double ReadsMs { get; private set; }
    public string SlowestRead { get; private set; } = "";
    public double SlowestReadMs { get; private set; }
    public double? FirstByteMs { get; private set; }

    public static PageTimings? Of(HttpContext? context) => context?.Items[Key] as PageTimings;

    /// <summary>A browser asking for a page, as opposed to the API, live updates or a static file.</summary>
    public static bool IsPage(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)) return false;
        var path = request.Path;
        if (path.StartsWithSegments("/api") || path.StartsWithSegments("/auth") || path.StartsWithSegments("/hubs")
            || path.StartsWithSegments("/media") || path.StartsWithSegments("/health")
            || path.StartsWithSegments("/_framework") || path.StartsWithSegments("/_content")) return false;
        var last = path.Value?[(path.Value.LastIndexOf('/') + 1)..] ?? "";
        return !last.Contains('.') && request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    public static void Begin(HttpContext context)
    {
        var timings = new PageTimings();
        context.Items[Key] = timings;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["Server-Timing"] = timings.Started();
            return Task.CompletedTask;
        });
    }

    public void Read(string? path, TimeSpan elapsed)
    {
        var name = ReadName(path);
        lock (gate)
        {
            Reads++;
            ReadsMs += elapsed.TotalMilliseconds;
            if (elapsed.TotalMilliseconds > SlowestReadMs) { SlowestReadMs = elapsed.TotalMilliseconds; SlowestRead = name; }
        }
    }

    /// <summary>"people" for "people/{id}?page=1", "unnamed" for a read with no replay path.</summary>
    public static string ReadName(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "unnamed";
        var end = path.IndexOfAny(['/', '?']);
        var segment = end < 0 ? path : path[..end];
        return segment.Length is > 0 and <= 32 && segment.All(c => c is >= 'a' and <= 'z' or '-') ? segment : "other";
    }

    private string Started()
    {
        lock (gate)
        {
            FirstByteMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return string.Create(CultureInfo.InvariantCulture,
                $"render;dur={FirstByteMs:0.0}, reads;dur={ReadsMs:0.0};desc=\"{Reads}\"");
        }
    }
}
