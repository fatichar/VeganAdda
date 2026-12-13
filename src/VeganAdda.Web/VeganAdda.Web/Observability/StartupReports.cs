using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;

namespace VeganAdda.Web.Observability;

/// <summary>
/// What a browser reports about starting the app, sent by startup.js once per page load.
/// </summary>
/// <param name="Outcome">ok, recovered, slow, reloading, stuck or failed.</param>
/// <param name="Seconds">Seconds from page load to the outcome.</param>
/// <param name="Retries">Downloads that needed another attempt.</param>
/// <param name="Reloads">Automatic reloads before this page.</param>
/// <param name="Reason">For reloading or failed: missing (a file from an earlier release), network or start.</param>
/// <param name="File">The app file that could not be downloaded, such as dotnet.native.brtyf2p7t5.wasm.
/// Logged only when it names one of the app's own files.</param>
/// <param name="Connection">The browser's estimate of the connection: slow-2g, 2g, 3g or 4g.</param>
/// <param name="Phases">When each start-up step finished, for profiling.</param>
public sealed record StartupReportInput(string? Outcome, int Seconds, int Retries, int Reloads,
    string? Reason = null, string? File = null, string? Connection = null, StartupPhases? Phases = null);

/// <summary>
/// Start-up timings in milliseconds since the browser began loading the page, unless named as a
/// duration (Dns, Connect, Server*, SlowestFile, ContentApi). Each is missing when the browser
/// could not measure it or the step has not happened.
/// </summary>
/// <param name="Navigation">navigate, reload, back_forward or prerender.</param>
/// <param name="Standalone">Launched as an installed app rather than in a browser tab.</param>
/// <param name="Worker">When the service worker started handling the page request, or 0 without one.</param>
/// <param name="FirstByte">The page's first byte arrived.</param>
/// <param name="Html">The page finished arriving.</param>
/// <param name="ServerRender">Server time from request to first byte, from Server-Timing.</param>
/// <param name="ServerReadsMs">Server time spent on the page's data reads, which may overlap.</param>
/// <param name="FirstPaint">The browser first painted content: the loading screen.</param>
/// <param name="BlazorStart">startup.js asked Blazor to start.</param>
/// <param name="Files">App files the runtime requested; NetworkFiles of them came over the network
/// rather than from the browser cache, totalling NetworkKb. DuplicateFiles were requested more than once.</param>
/// <param name="Downloads">The last app file finished downloading.</param>
/// <param name="Runtime">The .NET runtime had loaded and the app's Main began running.</param>
/// <param name="FullScreen">The tap guard over the server-rendered page became the full loading screen,
/// because start-up was slow or something went wrong. Missing when the page responded first.</param>
/// <param name="BlockedTaps">Taps on the page before it could respond.</param>
/// <param name="Interactive">The first interactive render removed the tap guard or loading screen.</param>
/// <param name="Content">The page showed its main content, such as the first people on Discover.</param>
/// <param name="ContentApi">The longest API request between Interactive and Content.</param>
public sealed record StartupPhases(string? Navigation = null, bool? Standalone = null, int? Worker = null, int? Dns = null,
    int? Connect = null, int? FirstByte = null, int? Html = null, int? ServerRender = null, int? ServerReadsMs = null,
    int? ServerReads = null, int? FirstPaint = null, int? DomReady = null, int? BlazorStart = null, int? Files = null,
    int? NetworkFiles = null, int? NetworkKb = null, int? DuplicateFiles = null, int? SlowestFile = null, int? Downloads = null,
    int? Runtime = null, int? Interactive = null, int? Content = null, int? ContentApi = null, double? DeviceMemory = null,
    int? Cores = null, int? FullScreen = null, int? BlockedTaps = null);

/// <summary>
/// Records start-up reports so problems on members' phones show in the server logs. A report holds
/// no address, account, page or free text: only the fixed values above and the browser's family,
/// major version and platform, so nothing in it identifies a person or what they were viewing.
/// </summary>
public sealed partial class StartupReports(ILogger<StartupReports> logger, EndpointDataSource endpoints)
{
    public const string Category = "VeganAdda.Web.Observability.StartupReports";
    private static readonly HashSet<string> Outcomes = ["ok", "recovered", "slow", "reloading", "stuck", "failed"];
    private static readonly HashSet<string> Navigations = ["navigate", "reload", "back_forward", "prerender"];
    private static readonly HashSet<string> Reasons = ["missing", "network", "start"];
    private static readonly HashSet<string> Connections = ["slow-2g", "2g", "3g", "4g"];

    public static void Map(WebApplication app) =>
        // Outside the /api feature group: a page that could not start has no CSRF token, and a
        // report changes nothing but the logs. Reports have their own rate limit (see Program.cs).
        app.MapPost(Path, async (HttpContext ctx, StartupReports reports) =>
            {
                // A real report is under 1 KB; read at most 2 KB, whatever size the request claims.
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
        var level = outcome is "ok" or "recovered" or "slow" ? LogLevel.Information : LogLevel.Warning;
        var p = input.Phases ?? new StartupPhases();
        logger.Log(level,
            "Startup {StartupOutcome} after {StartupSeconds}s, {StartupRetries} retries, {StartupReloads} reloads, reason {StartupReason}, file {StartupFile}, connection {StartupConnection}, browser {StartupBrowser}; " +
            "{StartupNavigation} standalone {StartupStandalone}, worker {StartupWorkerMs}, dns {StartupDnsMs}, connect {StartupConnectMs}, first byte {StartupFirstByteMs}, html {StartupHtmlMs}, " +
            "server render {StartupServerRenderMs} with {StartupServerReads} reads taking {StartupServerReadsMs}, first paint {StartupFirstPaintMs}, dom ready {StartupDomReadyMs}, blazor start {StartupBlazorStartMs}, " +
            "{StartupFiles} files ({StartupNetworkFiles} from network, {StartupNetworkKb} KB, {StartupDuplicateFiles} duplicates, slowest {StartupSlowestFileMs}), downloads done {StartupDownloadsMs}, " +
            "runtime started {StartupRuntimeMs}, full loading screen {StartupFullScreenMs}, {StartupBlockedTaps} taps blocked, interactive {StartupInteractiveMs}, content {StartupContentMs} (api {StartupContentApiMs}), memory {StartupDeviceMemoryGb} GB, cores {StartupCores}",
            outcome, Math.Clamp(input.Seconds, 0, 3600), Math.Clamp(input.Retries, 0, 10000), Math.Clamp(input.Reloads, 0, 10),
            reason, file, connection, Browser(userAgent),
            p.Navigation is { } n && Navigations.Contains(n) ? n : "unknown", p.Standalone ?? false, Ms(p.Worker), Ms(p.Dns), Ms(p.Connect),
            Ms(p.FirstByte), Ms(p.Html), Ms(p.ServerRender), Count(p.ServerReads), Ms(p.ServerReadsMs), Ms(p.FirstPaint), Ms(p.DomReady),
            Ms(p.BlazorStart), Count(p.Files), Count(p.NetworkFiles), p.NetworkKb is { } kb ? Math.Clamp(kb, 0, 1_000_000) : (int?)null,
            Count(p.DuplicateFiles), Ms(p.SlowestFile), Ms(p.Downloads), Ms(p.Runtime), Ms(p.FullScreen), Count(p.BlockedTaps), Ms(p.Interactive), Ms(p.Content), Ms(p.ContentApi),
            p.DeviceMemory is { } memory ? Math.Clamp(memory, 0, 1024) : (double?)null, Count(p.Cores));
        return true;
    }

    // Ten minutes bounds any start-up worth reading; counts are bounded the same way.
    private static int? Ms(int? value) => value is { } v ? Math.Clamp(v, 0, 600_000) : null;
    private static int? Count(int? value) => value is { } v ? Math.Clamp(v, 0, 10_000) : null;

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
