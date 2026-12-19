using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Formatting.Compact;
using VeganAdda.Web.Observability;
using VeganAdda.Contracts;
using VeganAdda.Web.Components;
using VeganAdda.Web.Data;
using VeganAdda.Web.Services;
using VeganAdda.Web.Features;
using VeganAdda.Web.Features.Moderation;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateBootstrapLogger();
try
{
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSerilog((services, logger) =>
{
    logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "VeganAdda")
    .Enrich.WithProperty("Environment", builder.Environment.EnvironmentName)
    .WriteTo.Console(new CompactJsonFormatter());
    BetterStackLogging.Configure(logger, builder.Configuration);
    AspireDashboardLogging.Configure(logger, builder.Configuration, builder.Environment);
});
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 3 * 1024 * 1024);
var dev = builder.Environment.IsDevelopment();
var analytics = AnalyticsSettings.FromConfiguration(builder.Configuration, builder.Environment);
builder.Services.AddSingleton(analytics ?? new AnalyticsSettings("", "", ""));
if (dev)
    Environment.SetEnvironmentVariable("GOOGLE_APPLICATION_CREDENTIALS", Environment.GetEnvironmentVariable("FIREBASE_ADMIN_CREDENTIALS_VEGANADDA"));
if (!dev && (builder.Configuration.GetValue<bool>("Development:Enabled") || builder.Configuration.GetValue<bool>("Development:Seed")))
    throw new InvalidOperationException("Development authentication and fixtures are forbidden outside Development.");
var connection = builder.Configuration.GetConnectionString("Database") ?? throw new InvalidOperationException("ConnectionStrings__Database is required.");
var firebaseProjectId = builder.Configuration["Authentication:Firebase:ProjectId"];
var firebaseApiKey = builder.Configuration["Authentication:Firebase:ApiKey"];
var firebaseAuthDomain = builder.Configuration["Authentication:Firebase:AuthDomain"];
var firebaseAppId = builder.Configuration["Authentication:Firebase:AppId"];
var firebaseConfigured = new[] { firebaseProjectId, firebaseApiKey, firebaseAuthDomain, firebaseAppId }.All(x => !string.IsNullOrWhiteSpace(x));
var profilePhoneEnabled = firebaseConfigured && builder.Configuration.GetValue<bool>("Authentication:Firebase:ProfilePhoneVerificationEnabled");
var migrationOnly = args.Contains("--migrate", StringComparer.Ordinal) || args.Contains("--check-migrations", StringComparer.Ordinal);
if (!dev && !migrationOnly && !firebaseConfigured) throw new InvalidOperationException("Authentication:Firebase project ID, API key, auth domain and app ID are required.");
if (!dev && !migrationOnly && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GOOGLE_APPLICATION_CREDENTIALS")))
    throw new InvalidOperationException("GOOGLE_APPLICATION_CREDENTIALS must point to a mounted Firebase Admin service-account file.");
builder.Services.AddDbContext<CommunityDb>(o => o.UseNpgsql(connection));
builder.Services.AddSingleton(s => ChatEncryption.LoadForHost(
    s.GetRequiredService<IConfiguration>(), s.GetRequiredService<IWebHostEnvironment>()));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IActor, HttpActor>(); builder.Services.AddCommunityFeatures();
builder.Services.AddScoped(s =>
{
    var http = s.GetRequiredService<IHttpContextAccessor>();
    return VeganAdda.Web.Client.PrerenderedReads.Recording(s.GetRequiredService<Microsoft.AspNetCore.Components.PersistentComponentState>(),
        (path, elapsed) => PageTimings.Of(http.HttpContext)?.Read(path, elapsed));
});
builder.Services.AddScoped<ICommunityApi, ServerApi>();
builder.Services.AddScoped<ServerFeatures>();
builder.Services.AddScoped<VeganAdda.UI.PrivateReplyDraft>();
builder.Services.AddScoped<IMessagingApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<ISavedApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<IVerificationApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<IEventsApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<IProfilePhoneApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<IModerationApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<IStatsApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<IForumApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<ISpotlightApi>(s => s.GetRequiredService<ServerFeatures>());
builder.Services.AddScoped<IProfilesApi>(s => s.GetRequiredService<ServerFeatures>()); builder.Services.AddScoped<IPlatform, ServerPlatform>();
builder.Services.AddScoped<IChangeBus, ChangeBus>();
builder.Services.AddSingleton<FirebaseIdentityVerifier>();
builder.Services.AddSingleton<IFirebaseIdentityVerifier>(s => s.GetRequiredService<FirebaseIdentityVerifier>());
builder.Services.AddSingleton<IFirebaseUserEmailLookup>(s => s.GetRequiredService<FirebaseIdentityVerifier>());
builder.Services.AddSingleton<SmtpMailer>();
builder.Services.AddSingleton<IProfileReminderEmailSender, ProfileReminderEmailSender>();
builder.Services.AddSingleton<ISanctionEmailSender, SanctionEmailSender>();
builder.Services.AddHostedService<ChatPushWorker>();
builder.Services.AddHostedService<ProfileReminderWorker>();
builder.Services.AddSingleton<SanctionWorker>();
builder.Services.AddHostedService(s => s.GetRequiredService<SanctionWorker>());
builder.Services.AddHostedService<DataRetentionWorker>();
builder.Services.AddSingleton<IChatPushSender, FirebaseChatPushSender>();
builder.Services.AddRazorComponents().AddInteractiveWebAssemblyComponents();
builder.Services.AddSignalR(o => { o.EnableDetailedErrors = false; o.MaximumReceiveMessageSize = 4096; });
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(o => { o.HeaderName = "X-CSRF-TOKEN"; o.Cookie.SecurePolicy = dev ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always; });
var keys = builder.Configuration["Storage:KeysPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "keys");
Directory.CreateDirectory(keys);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keys)).SetApplicationName("VeganAdda");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = dev ? "VeganAdda.Dev.Session" : "__Host-VeganAdda.Session";
    o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = dev ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromDays(7); o.SlidingExpiration = true; o.LoginPath = "/signin";
    o.Events.OnRedirectToLogin = c => { if (c.Request.Path.StartsWithSegments("/api") || c.Request.Path.StartsWithSegments("/hubs")) c.Response.StatusCode = 401; else c.Response.Redirect(c.RedirectUri); return Task.CompletedTask; };
    o.Events.OnValidatePrincipal = async c =>
    {
        var db = c.HttpContext.RequestServices.GetRequiredService<CommunityDb>();
        if (!Guid.TryParse(c.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) || !await db.Accounts.AnyAsync(a => a.Id == id && !a.Suspended))
        { c.RejectPrincipal(); await c.HttpContext.SignOutAsync(); }
    };
});
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    var proxy = builder.Configuration["Hosting:TrustedProxy"];
    if (!string.IsNullOrEmpty(proxy)) o.KnownProxies.Add(IPAddress.Parse(proxy));
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        var member = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier);
        // Signed-out visitors browsing people or blurred previews get a tighter per-IP budget to deter scraping.
        if (member == null && (ctx.Request.Path.StartsWithSegments("/api/people") || ctx.Request.Path.StartsWithSegments("/media/preview")))
        {
            var preview = ctx.Request.Path.StartsWithSegments("/media/preview");
            return RateLimitPartition.GetFixedWindowLimiter((ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous") + (preview ? ":anonymous-preview" : ":anonymous-people"),
                _ => new() { PermitLimit = preview ? 120 : 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        }
        // Start-up reports get their own small budget, so they can never use up the one for sign-in and other writes.
        if (ctx.Request.Path.Equals(StartupReports.Path, StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter((member ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous") + ":startup-report",
                _ => new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        if (!ctx.Request.Path.StartsWithSegments("/api") && !ctx.Request.Path.StartsWithSegments("/auth") && !ctx.Request.Path.StartsWithSegments("/hubs"))
            return RateLimitPartition.GetNoLimiter("static-and-pages");
        if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path.StartsWithSegments("/api/reports")
            && ctx.Request.Path.Value!.EndsWith("/reply", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter((member ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous") + ":report-reply",
                _ => new() { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        var sensitive = HttpMethods.IsPost(ctx.Request.Method) || HttpMethods.IsPut(ctx.Request.Method) || HttpMethods.IsDelete(ctx.Request.Method);
        var message = sensitive && ctx.Request.Path.Value?.EndsWith("/messages", StringComparison.Ordinal) == true;
        var transport = ctx.Request.Path.StartsWithSegments("/hubs");
        var readmark = sensitive && ctx.Request.Path.StartsWithSegments("/api/conversations") && ctx.Request.Path.Value!.EndsWith("/read", StringComparison.Ordinal);
        var request = sensitive && ctx.Request.Path == "/api/connections";
        var bucket = transport ? "transport" : readmark ? "readmark" : message ? "message" : request ? "request" : sensitive ? "write" : "read";
        var identity = member ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous";
        return RateLimitPartition.GetFixedWindowLimiter(identity + ":" + bucket, _ => new() { PermitLimit = transport ? 300 : readmark ? 240 : message ? 60 : request ? 15 : sensitive ? 30 : 240, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
    o.OnRejected = async (c, ct) => await c.HttpContext.Response.WriteAsJsonAsync(new { error = "Please slow down and try again in a minute." }, ct);
});
var app = builder.Build();
var diagnosticLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("VeganAdda.Web.Hosting");
app.UseForwardedHeaders();
app.UseSerilogRequestLogging(RequestLogging.Configure);
// Times server-rendered pages for the request log and, through Server-Timing, the browser's start-up report.
app.Use((ctx, next) => { if (PageTimings.IsPage(ctx.Request)) PageTimings.Begin(ctx); return next(); });
if (dev) app.UseWebAssemblyDebugging(); else { app.UseHsts(); app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/health"), branch => branch.UseHttpsRedirection()); }
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/hubs") && ctx.Request.Headers.Origin.Count > 0 && ctx.Request.Headers.Origin.ToString() != $"{ctx.Request.Scheme}://{ctx.Request.Host}")
    { ctx.Response.StatusCode = 403; return; }
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    var cspNonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    ctx.Items["VeganAdda.CspNonce"] = cspNonce;
    // The free reverse-geocoding endpoint can redirect to BigDataCloud's api-bdc.io host.
    var analyticsOrigin = analytics is null ? "" : " " + analytics.Origin;
    var recaptcha = profilePhoneEnabled ? " https://www.google.com/recaptcha/" : "";
    var recaptchaScript = profilePhoneEnabled ? " https://www.gstatic.com/recaptcha/" : "";
    var recaptchaFrame = profilePhoneEnabled ? " https://recaptcha.google.com/recaptcha/" : "";
    ctx.Response.Headers["Content-Security-Policy"] = $"default-src 'self'; script-src 'self' 'wasm-unsafe-eval' 'nonce-{cspNonce}' https://apis.google.com{analyticsOrigin}{recaptcha}{recaptchaScript}; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self' https://api.bigdatacloud.net https://api-bdc.io https://identitytoolkit.googleapis.com https://securetoken.googleapis.com https://www.googleapis.com https://firebaseinstallations.googleapis.com https://fcmregistrations.googleapis.com https://fcm.googleapis.com ws: wss:{analyticsOrigin}{recaptcha}; frame-src 'self' https://accounts.google.com https://*.firebaseapp.com{recaptcha}{recaptchaFrame}; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    if (!ctx.Request.Path.StartsWithSegments("/_framework") && !ctx.Request.Path.StartsWithSegments("/_content")) ctx.Response.Headers.CacheControl = "no-cache, no-store";
    try { await next(); }
    catch (AccountSanctionedException ex) when (!ctx.Response.HasStarted) { ctx.Response.StatusCode = ex.Status; await ctx.Response.WriteAsJsonAsync(new { error = ex.Message, sanction = ex.Sanction }, Wire.Json); }
    catch (ApiException ex) when (!ctx.Response.HasStarted) { ctx.Response.StatusCode = ex.Status; await ctx.Response.WriteAsJsonAsync(new { error = ex.Message }); }
    catch (AntiforgeryValidationException) when (!ctx.Response.HasStarted) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = "Your session changed. Refresh this page and try again." }); }
    catch (Exception ex) when (!ctx.Response.HasStarted)
    {
        diagnosticLog.LogError("Request failed. Type={ExceptionType} RequestId={RequestId} Stack={StackTrace}", ex.GetType().Name, ctx.TraceIdentifier, ex.StackTrace);
        ctx.Response.StatusCode = 500; await ctx.Response.WriteAsJsonAsync(new { error = "Something went wrong. Please try again.", traceId = ctx.TraceIdentifier });
    }
});
app.UseStaticFiles();
app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.UseAntiforgery();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (CommunityDb db) =>
{
    try
    {
        if (await db.Database.CanConnectAsync()) return Results.Ok(new { status = "ready" });
        diagnosticLog.LogWarning("Readiness check failed: PostgreSQL is not reachable.");
    }
    catch (Exception ex)
    {
        diagnosticLog.LogError(ex, "Readiness check failed while connecting to PostgreSQL.");
    }
    return Results.StatusCode(503);
});
app.MapGet("/api/csrf", (HttpContext ctx, IAntiforgery csrf) => Results.Ok(new { token = csrf.GetAndStoreTokens(ctx).RequestToken }));
app.MapGet("/api/auth/config", () => Results.Json(new FirebaseClientConfig(firebaseApiKey ?? "", firebaseAuthDomain ?? "", firebaseProjectId ?? "", firebaseAppId ?? "", firebaseConfigured), Wire.Json));
app.MapPost("/auth/firebase", async (HttpContext ctx, CommunityDb db, IAntiforgery csrf, IFirebaseIdentityVerifier verifier, LifecycleEvents lifecycle, ActivityRecorder activity, IDataProtectionProvider protection, FirebaseLoginInput? input) =>
{
    await csrf.ValidateRequestAsync(ctx);
    if (!firebaseConfigured) return Results.Json(new { error = "Firebase Authentication is not configured for this environment." }, statusCode: StatusCodes.Status503ServiceUnavailable);
    if (input?.IdToken is not { Length: > 0 and <= 16000 } idToken) throw new ApiException(400, "Google sign-in couldn't be completed. Please try again.");
    var identity = await verifier.Verify(idToken);
    if (identity?.Provider != "google.com") return Results.Unauthorized();
    var subject = $"firebase:{firebaseProjectId}:{identity.Uid}";
    await using var tx = await db.Database.BeginTransactionAsync();
    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({subject}, 0))");
    var account = await db.Accounts.SingleOrDefaultAsync(a => a.Subject == subject);
    var registered = account == null;
    if (account == null)
    {
        var name = CommunityService.Text(identity.Name, 80);
        account = new() { Subject = subject, Name = name.Length == 0 ? "New member" : name, Admin = builder.Configuration["Authentication:AdminFirebaseUid"] == identity.Uid };
        db.Accounts.Add(account); await db.SaveChangesAsync();
    }
    if (await SanctionService.BlockedMessage(db, account) != null) throw await SanctionService.Refusal(db, protection, account);
    await tx.CommitAsync();
    if (registered) lifecycle.Record(LifecycleEvent.AccountRegistered, account.Id);
    await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(account), new AuthenticationProperties { IsPersistent = true });
    lifecycle.Record(LifecycleEvent.AccountSignedIn, account.Id);
    await activity.Touch(account.Id); await activity.Count(ActivityKind.SignIn, account.Id);
    return Results.Ok(new Ok());
});
app.MapChatPush();
app.MapPost("/auth/signout", async (HttpContext ctx, IAntiforgery csrf, CommunityDb db) => {
    await csrf.ValidateRequestAsync(ctx);
    if (Guid.TryParse(ctx.Request.Cookies[ChatPushEndpoints.DeviceCookie], out var device) && Guid.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier), out var user))
        await db.PushDevices.Where(d => d.Id == device && d.UserId == user).ExecuteDeleteAsync();
    ctx.Response.Cookies.Delete(ChatPushEndpoints.DeviceCookie);
    await ctx.SignOutAsync(); return Results.Ok(new Ok());
});
if (dev && builder.Configuration.GetValue<bool>("Development:Enabled"))
{
    app.MapPost("/auth/dev/{persona}", async (string persona, HttpContext ctx, CommunityDb db, IAntiforgery csrf, IDataProtectionProvider protection) =>
    {
        await csrf.ValidateRequestAsync(ctx);
        if (!DevelopmentSeed.Subjects.Contains(persona)) return Results.NotFound();
        var account = await db.Accounts.SingleAsync(a => a.Subject == "dev:" + persona);
        if (await SanctionService.BlockedMessage(db, account) != null) throw await SanctionService.Refusal(db, protection, account);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(account), new AuthenticationProperties { IsPersistent = true }); return Results.Ok(new Ok());
    });
}
app.MapCommunityFeatures();
app.MapMedia();
StartupReports.Map(app);
app.MapHub<CommunityHub>("/hubs/community").RequireAuthorization();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveWebAssemblyRenderMode().AddAdditionalAssemblies(typeof(VeganAdda.Web.Client._Imports).Assembly, typeof(VeganAdda.UI._Imports).Assembly);
if (args.Contains("--check-migrations"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CommunityDb>();
    var knownMigrations = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
    var applied = (await db.Database.GetAppliedMigrationsAsync()).ToHashSet(StringComparer.Ordinal);
    if (applied.Any(id => !knownMigrations.Contains(id)))
        throw new InvalidOperationException("The database contains migrations unknown to this image.");
    var encryption = scope.ServiceProvider.GetRequiredService<ChatEncryption>();
    var pending = knownMigrations.Except(applied).Any();
    if (ChatEncryptionMigration.Includes(applied, ChatEncryptionMigration.Contract))
        await ChatEncryptionMigration.AuthenticateKeys(db, encryption);
    else if (ChatEncryptionMigration.Includes(applied, ChatEncryptionMigration.Expand))
    {
        // Fails before maintenance on a missing key or an unexplained mismatch; legacy rows and
        // recorded repairs are rebuilt from plaintext by --migrate before it verifies again under lock.
        await ChatEncryptionMigration.NeedsBackfill(db, encryption);
        await ChatEncryptionMigration.VerifyAllPlaintext(db, encryption, allowRepairable: true);
    }
    Environment.ExitCode = pending ? 10 : 0;
    return;
}
if (args.Contains("--migrate"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CommunityDb>();
    diagnosticLog.LogInformation("Database migrations started.");
    await ChatEncryptionMigration.MigrateEncryptedOnly(db, scope.ServiceProvider.GetRequiredService<ChatEncryption>(),
        allowLegacyContractCompatibility: dev);
    diagnosticLog.LogInformation("Database migrations completed.");
    return;
}
if (dev)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CommunityDb>();
    diagnosticLog.LogInformation("Database migrations started.");
    await ChatEncryptionMigration.MigrateEncryptedOnly(db, scope.ServiceProvider.GetRequiredService<ChatEncryption>(),
        allowLegacyContractCompatibility: true);
    diagnosticLog.LogInformation("Database migrations completed.");
    if (builder.Configuration.GetValue<bool>("Development:Seed"))
    {
        await DevelopmentSeed.Run(db, builder.Configuration, builder.Environment.ContentRootPath);
        diagnosticLog.LogInformation("Development fixtures seeded.");
    }
}
else
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<CommunityDb>();
    var encryption = scope.ServiceProvider.GetRequiredService<ChatEncryption>();
    if (!ChatEncryptionMigration.Includes(await db.Database.GetAppliedMigrationsAsync(), ChatEncryptionMigration.Contract))
        throw new InvalidOperationException("Apply the chat encryption migration before starting the web server.");
    await ChatEncryptionMigration.AuthenticateKeys(db, encryption);
    if (await db.Accounts.AnyAsync(a => a.Demo) || await db.Events.AnyAsync(e => e.Demo)) throw new InvalidOperationException("Production cannot use a database containing development fixtures.");
}
await app.RunAsync();
}
catch (Exception ex)
{
    // Exception messages can contain connection strings or member data.
    Log.Fatal("Host terminated unexpectedly. Type={ExceptionType} Stack={StackTrace}", ex.GetType().Name, ex.StackTrace);
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static ClaimsPrincipal Principal(Account account) => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, account.Id.ToString()), new(ClaimTypes.Name, account.Name)], CookieAuthenticationDefaults.AuthenticationScheme));
public partial class Program;
