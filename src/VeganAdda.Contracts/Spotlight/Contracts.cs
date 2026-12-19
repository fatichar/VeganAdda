namespace VeganAdda.Contracts;

/// <summary>
/// Why a profile is in the spotlight. Birthdays are automatic; featured profiles are chosen by
/// administrators. Further reasons (for example a paid promotion with an end date) extend this list.
/// </summary>
public static class SpotlightReasons
{
    public const string Birthday = "birthday";
    public const string Featured = "featured";
}

/// <summary>
/// A spotlighted member. <see cref="Wish"/> is the greeting the viewer sent them this birthday, if any.
/// </summary>
public record SpotlightProfile(Person Person, string Reason, string? Wish = null)
{
    public bool IsBirthday => Reason == SpotlightReasons.Birthday;
    public bool Wished => Wish != null;
}

public record BirthdayGreeting(string Id, string Text);
public record BirthdayWishInput(string Greeting);

/// <summary>
/// The greetings a member can choose from. A fixed list rather than free text, so a wish can't be
/// used to message someone who isn't a connection. Ids are stored; keep them stable.
/// </summary>
public static class BirthdayGreetings
{
    public static IReadOnlyList<BirthdayGreeting> All { get; } =
    [
        new("classic", "Happy birthday! 🎂"),
        new("year", "Wishing you a wonderful year ahead! ✨"),
        new("cake", "Hope your day is as sweet as vegan cake! 🧁"),
        new("kind", "Happy birthday to a kind soul! 💚"),
        new("thrive", "Here's to another year of growing and thriving! 🌱"),
        new("celebrate", "Have a fantastic celebration! 🎉"),
        new("adventures", "Cheers to new adventures this year! 🌍"),
        new("smiles", "Sending smiles your way today! 😊"),
    ];

    public static BirthdayGreeting? Find(string? id) => All.FirstOrDefault(g => g.Id == id);
}

/// <summary>Profiles to show in the spotlight carousel; empty on most days, when nothing is shown.</summary>
public record Spotlight(List<SpotlightProfile> Items);

public interface ISpotlightApi
{
    Task<Spotlight> GetSpotlight();
    /// <summary>Sends a chosen birthday greeting. Repeating it the same birthday changes nothing.</summary>
    Task<Ok> WishBirthday(Guid personId, BirthdayWishInput input);
}
