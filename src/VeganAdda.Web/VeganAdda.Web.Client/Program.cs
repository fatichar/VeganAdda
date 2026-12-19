using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using VeganAdda.Contracts;
using VeganAdda.Web.Client;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped(s => PrerenderedReads.Replaying(s.GetRequiredService<PersistentComponentState>()));
builder.Services.AddScoped<BrowserApi>();
builder.Services.AddScoped<VeganAdda.UI.PrivateReplyDraft>();
builder.Services.AddScoped<BrowserFeatures>();
builder.Services.AddScoped<IMessagingApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<ISavedApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<IVerificationApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<IEventsApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<IProfilePhoneApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<IModerationApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<IStatsApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<IForumApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<IProfilesApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<ISpotlightApi>(s => s.GetRequiredService<BrowserFeatures>());
builder.Services.AddScoped<ICommunityApi>(s => s.GetRequiredService<BrowserApi>());
builder.Services.AddScoped<IPlatform, BrowserPlatform>();

var host = builder.Build();
// Start-up profiling: the runtime has loaded and the app's own code is running (see startup.js).
try { ((IJSInProcessRuntime)host.Services.GetRequiredService<IJSRuntime>()).InvokeVoid("veganAddaStartup.mark", "runtime"); } catch (JSException) { }
await host.RunAsync();
