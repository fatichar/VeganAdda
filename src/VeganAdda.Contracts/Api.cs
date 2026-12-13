using System.Text.Json;

namespace VeganAdda.Contracts;

public static class Wire
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly string[] Intents = ["Friendship", "Business & networking", "Dating", "Activism"];
    public static readonly string[] Genders = ["Man", "Woman", "Other"];
    public static readonly string[] GenderFilters = ["Man", "Woman", "Other", "Unspecified"];
    public static string GenderFilterLabel(string value) => value switch { "Man" => "Men", "Woman" => "Women", "Other" => "Others", _ => value };
    public static readonly string[] Cities = ["All India", "Pune", "Bengaluru", "Mumbai", "Delhi NCR", "Hyderabad", "Chennai"];
}
public interface ICommunityApi
{
    Task<T> Get<T>(string path);
    Task<T> Send<T>(string path, object? body = null, string method = "POST");
}
public interface IPlatform
{
    void SignIn(string returnTo);
    Task SignInWithGoogle(string returnTo);
    Task ClearFirebaseSession();
    Task StartRealtime();
    Task<string> Upload(Stream stream, string filename, string contentType, bool reportScreenshot = false);
    ChangeArea LastChange => ChangeArea.All;
    Task<bool> IsVisible() => Task.FromResult(true);
    // A cookie of the page request, while the server renders the page; null in the browser.
    string? RequestCookie(string name) => null;
    event Action? Changed;
}
public class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
public record Ok(bool Success = true);
public record Page<T>(List<T> Items, int Total, int PageNumber, int PageSize = 12);
[Flags]
public enum ChangeArea
{
    Profiles = 1, Connections = 2, Messaging = 4, Notifications = 8, Events = 16, ReportDiscussions = 32,
    All = Profiles | Connections | Messaging | Notifications | Events | ReportDiscussions
}
