using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;

namespace VeganAdda.Web.Observability;

/// <summary>
/// What a browser reports about starting the app, sent by startup.js only when start-up was
/// slow, needed retries, reloaded itself or failed.
/// </summary>
/// <param name="Outcome">recovered, slow, reloading, stuck or failed.</param>
/// <param name="Seconds">Seconds from page load to the outcome.</param>
/// <param name="Retries">Downloads that needed another attempt.</param>
/// <param name="Reloads">Automatic reloads before this page.</param>
/// <param name="Reason">For reloading or failed: missing (a file from an earlier release), network or start.</param>
/// <param name="File">The app file that could not be downloaded, such as dotnet.native.brtyf2p7t5.wasm.
/// Logged only when it names one of the app's own files.</param>
/// <param name="Connection">The browser's estimate of the connection: slow-2g, 2g, 3g or 4g.</param>
public sealed record StartupReportInput(string? Outcome, int Seconds, int Retries, int Reloads,
    string? Reason = null, string? File = null, string? Connection = null);

/// <summary>
/// Records start-up reports so problems on members' phones show in the server logs. A report holds
/// no address, account, page or free text: only the fixed values above and the browser's family,
/// major version and platform, so nothing in it identifies a person or what they were viewing.
/// </summary>
public sealed partial class StartupReports(ILogger<StartupReports> logger, EndpointDataSource endpoints)
{
    public const string Category = "VeganAdda.Web.Observability.StartupReports";
    private static readonly HashSet<string> Outcomes = ["recovered", "slow", "reloading", "stuck", "failed"];
    private static readonly HashSet<string> Reasons = ["missing", "network", "start"];
    private static readonly HashSet<string> Connections = ["slow-2g", "2g", "3g", "4g"];

    public static void Map(WebApplication app) =>
        // Outside the /api feature group: a page that could not start has no CSRF token, and a
        // report changes nothing but the logs. Reports have their own rate limit (see Program.cs).
        app.MapPost(Path, async (HttpContext ctx, StartupReports reports) =>
            {
                // A real report is about 200 bytes; read at most 2 KB, whatever size the request claims.
                if (ctx.Request.ContentLength > MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                var buffer = new byte[MaxBytes + 1];
                var length = 0;
                while (length < buffer.Length && await ctx.Request.Body.ReadAsync(buffer.AsMemory(length), ctx.RequestAborted) is var read and > 0)
                    length += read;
                if (length > MaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                StartupReportInput? input;
                try { input = System.Text.Json.JsonSerializer.Deserialize<StartupReportInput>(buffer.AsSpan(0, length), System.Text.Json.JsonSerializerOptions.Web); }
                catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
                return input is not null && reports.Record(input, ctx.Request.Headers.UserAgent.ToString(), reports.AppFile)
                    ? Results.NoContent() : Results.BadRequest();
            })
            .WithName("Observability_StartupReport")
            .AllowAnonymous()
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxBytes));

    private const int MaxBytes = 2048;

    public const string Path = "/api/startup-reports";

    /// <param name="appFile">Turns a reported file name into one of the app's own file names, or "" for anything else.</param>
    public bool Record(StartupReportInput input, string? userAgent, Func<string, string> appFile)
    {
        if (input.Outcome is not { } outcome || !Outcomes.Contains(outcome)) return false;
        var reason = input.Reason is { } r && Reasons.Contains(r) ? r : "";
        var file = input.File is { } f ? appFile(f) : "";
        var connection = input.Connection is { } c && Connections.Contains(c) ? c : "unknown";
        var level = outcome is "recovered" or "slow" ? LogLevel.Information : LogLevel.Warning;
        logger.Log(level,
            "Startup {StartupOutcome} after {StartupSeconds}s, {StartupRetries} retries, {StartupReloads} reloads, reason {StartupReason}, file {StartupFile}, connection {StartupConnection}, browser {StartupBrowser}",
            outcome, Math.Clamp(input.Seconds, 0, 3600), Math.Clamp(input.Retries, 0, 10000), Math.Clamp(input.Reloads, 0, 10),
            reason, file, connection, Browser(userAgent));
        return true;
    }

    /// <summary>The browser family, major version and platform, such as "Chrome 131 Android".</summary>
    public static string Browser(string? userAgent)
    {
        var ua = userAgent ?? "";
        var platform = ua.Contains("Android") ? "Android" : Regex.IsMatch(ua, "iPhone|iPad|iPod") ? "iOS"
            : ua.Contains("Windows") ? "Windows" : ua.Contains("Mac OS X") ? "macOS" : ua.Contains("Linux") ? "Linux" : "other";
        foreach (var (name, pattern) in new[] {
            ("Samsung Internet", @"SamsungBrowser/(\d+)"), ("Edge", @"Edg[A-Z]?/(\d+)"), ("Opera", @"OPR/(\d+)"),
            ("Firefox", @"(?:Firefox|FxiOS)/(\d+)"), ("Chrome", @"(?:Chrome|CriOS)/(\d+)"), ("Safari", @"Version/(\d+).*Safari/") })
        {
            if (Regex.Match(ua, pattern) is { Success: true } match) return $"{name} {match.Groups[1].Value} {platform}";
        }
        return $"other {platform}";
    }

    private Files? files;

    /// <summary>
    /// The reported name when it is one of the start-up files this release serves under /_framework.
    /// A file from an earlier release is reduced to its name without the version part
    /// (App.wasm for App.abc123defg.wasm) when this release has a file of that name. Anything
    /// else, such as an identifier dressed up as a file name, is dropped.
    /// </summary>
    public string AppFile(string reported)
    {
        files ??= Files.From(endpoints);
        if (files.Exact.Contains(reported)) return reported;
        var unversioned = Fingerprint().Replace(reported, "");
        return files.Unversioned.Contains(unversioned) ? unversioned : "";
    }

    public sealed record Files(HashSet<string> Exact, HashSet<string> Unversioned)
    {
        public static Files From(EndpointDataSource source) =>
            From(source.Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? ""));

        public static Files From(IEnumerable<string> routes)
        {
            var exact = routes.Where(route => route.TrimStart('/').StartsWith("_framework/", StringComparison.Ordinal))
                .Select(route => route[(route.LastIndexOf('/') + 1)..])
                .Where(name => name.Length > 0 && !name.EndsWith(".br", StringComparison.Ordinal) && !name.EndsWith(".gz", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            return new(exact, exact.Select(name => Fingerprint().Replace(name, "")).ToHashSet(StringComparer.Ordinal));
        }
    }

    // The version part ASP.NET Core adds to static file names, such as ".brtyf2p7t5" in dotnet.native.brtyf2p7t5.wasm.
    [GeneratedRegex(@"\.[a-z0-9]{10}(?=\.(?:wasm|dat|js|pdb|json)$)")]
    private static partial Regex Fingerprint();
}
