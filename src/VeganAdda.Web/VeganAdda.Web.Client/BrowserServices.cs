using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.SignalR.Client;
using VeganAdda.Contracts;

namespace VeganAdda.Web.Client;

public class BrowserApi(HttpClient http, PrerenderedReads prerendered) : ICommunityApi
{
    public Task<T> Get<T>(string path) => prerendered.Replay(path, async () => await Result<T>(await http.GetAsync("api/" + path)));
    public async Task<T> Send<T>(string path, object? body = null, string method = "POST")
    {
        var token = await http.GetFromJsonAsync<Csrf>("api/csrf");
        var request = new HttpRequestMessage(new HttpMethod(method), path.StartsWith("auth/") ? path : "api/" + path);
        request.Headers.Add("X-CSRF-TOKEN", token!.Token);
        request.Content = JsonContent.Create(body, options: Wire.Json);
        return await Result<T>(await http.SendAsync(request));
    }
    public async Task<string> Upload(Stream stream, string filename, string contentType, bool reportScreenshot = false)
    {
        var token = await http.GetFromJsonAsync<Csrf>("api/csrf");
        using var form = new MultipartFormDataContent(); using var content = new StreamContent(stream);
        content.Headers.ContentType = new(contentType); form.Add(content, "file", filename);
        using var request = new HttpRequestMessage(HttpMethod.Post, reportScreenshot ? "api/upload?purpose=report" : "api/upload") { Content = form };
        request.Headers.Add("X-CSRF-TOKEN", token!.Token);
        return (await Result<UploadResult>(await http.SendAsync(request))).Path;
    }
    private static async Task<T> Result<T>(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            string error = "Please try again. Your connection may have been interrupted.";
            Failure? failure = null;
            try { failure = await response.Content.ReadFromJsonAsync<Failure>(Wire.Json); error = failure?.Error ?? error; } catch (JsonException) { }
            if (failure?.Sanction is { } sanction) throw new AccountSanctionedException(sanction, error);
            throw new ApiException((int)response.StatusCode, error);
        }
        return (await response.Content.ReadFromJsonAsync<T>(Wire.Json))!;
    }
    private record Csrf(string Token);
    private record UploadResult(string Path);
    private record Failure(string Error, AccountSanction? Sanction = null);
}
public class BrowserPlatform(NavigationManager navigation, ICommunityApi api, IJSRuntime js, ILogger<BrowserPlatform> logger, IWebAssemblyHostEnvironment environment) : IPlatform, IAsyncDisposable
{
    private HubConnection? hub;
    private IJSObjectReference? firebaseModule;
    private IJSObjectReference? lifecycleModule;
    private DotNetObjectReference<BrowserPlatform>? lifecycleReference;
    private bool starting;
    private bool disposed;
    private CancellationTokenSource? invalidation;
    private ChangeArea pendingChanges;
    public ChangeArea LastChange { get; private set; } = ChangeArea.All;
    public async Task<bool> IsVisible()
    {
        try { return await js.InvokeAsync<bool>("veganAddaVisible"); }
        catch (JSException) { return true; }
    }
    private async Task Notify(ChangeArea area)
    {
        if (disposed) return;
        pendingChanges |= area;
        invalidation?.Cancel();
        invalidation?.Dispose();
        invalidation = new CancellationTokenSource();
        var token = invalidation.Token;
        try
        {
            await Task.Delay(150, token);
            if (disposed) return;
            LastChange = pendingChanges; pendingChanges = 0;
            Changed?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    public event Action? Changed;
    public Task<string> Upload(Stream stream, string filename, string contentType, bool reportScreenshot = false) => ((BrowserApi)api).Upload(stream, filename, contentType, reportScreenshot);
    public void SignIn(string returnTo) => navigation.NavigateTo("/signin?returnUrl=" + Uri.EscapeDataString(returnTo));
    public async Task SignInWithGoogle(string returnTo)
    {
        try
        {
            firebaseModule ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/firebase-auth.js");
            var idToken = await firebaseModule.InvokeAsync<string>("signInWithGoogle");
            await api.Send<Ok>("auth/firebase", new FirebaseLoginInput(idToken));
            var session = await api.Get<Session>("session");
            var target = ProfileSetup.SignInDestination(session.BasicProfileComplete, returnTo);
            navigation.NavigateTo(target, forceLoad: true);
        }
        catch (AccountSanctionedException) { throw; }
        catch (ApiException ex) when (ex.Status != 429)
        {
            logger.LogWarning(ex, "Firebase Google sign-in failed at the server with HTTP {Status}.", ex.Status);
            var message = environment.IsDevelopment()
                ? $"Google sign-in failed (HTTP {ex.Status}): {ex.Message}"
                : "Google sign-in couldn't be completed. Please try again.";
            throw new ApiException(400, message);
        }
        catch (JSException ex)
        {
            logger.LogWarning(ex, "Firebase Google sign-in failed in the browser.");
            var message = environment.IsDevelopment()
                ? $"Google sign-in failed in the browser: {ex.Message}"
                : "Google sign-in was closed or couldn't be completed. Please try again.";
            throw new ApiException(400, message);
        }
    }
    public async Task ClearFirebaseSession()
    {
        try
        {
            firebaseModule ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/firebase-auth.js");
            await firebaseModule.InvokeVoidAsync("signOut");
        }
        catch (JSException) { }
    }
    public async Task StartRealtime()
    {
        if (starting || disposed) return;
        starting = true;
        try
        {
            if (lifecycleModule == null)
            {
                lifecycleModule = await js.InvokeAsync<IJSObjectReference>("import", "./js/realtime.js");
                lifecycleReference = DotNetObjectReference.Create(this);
                await lifecycleModule.InvokeVoidAsync("attach", lifecycleReference);
            }
            if (hub != null)
            {
                if (hub.State == HubConnectionState.Disconnected)
                {
                    await hub.StartAsync();
                    await Notify(ChangeArea.All);
                }
                return;
            }
            if ((await api.Get<Session>("session")).Id == null) return;
            hub = new HubConnectionBuilder().WithUrl(navigation.ToAbsoluteUri("/hubs/community")).WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)]).Build();
            hub.On<string>("Changed", area => Notify(Enum.TryParse<ChangeArea>(area, out var parsed) ? parsed : ChangeArea.All));
            hub.Reconnected += _ => Notify(ChangeArea.All);
            hub.Closed += _ => Notify(ChangeArea.All);
            await hub.StartAsync();
            // Recover changes made between the page's initial query and hub startup.
            await Notify(ChangeArea.All);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Realtime connection could not start: {Type}", ex.GetType().Name);
            if (hub != null) await hub.DisposeAsync(); hub = null;
        }
        finally { starting = false; }
    }
    [JSInvokable]
    public async Task ResumeRealtime()
    {
        if (disposed) return;
        await StartRealtime();
        await Notify(ChangeArea.All);
    }
    public async ValueTask DisposeAsync()
    {
        disposed = true;
        invalidation?.Cancel(); invalidation?.Dispose();
        if (lifecycleModule != null)
        {
            await lifecycleModule.InvokeVoidAsync("detach");
            await lifecycleModule.DisposeAsync();
        }
        lifecycleReference?.Dispose();
        if (hub != null) await hub.DisposeAsync();
        if (firebaseModule != null) await firebaseModule.DisposeAsync();
    }
}
