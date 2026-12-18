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

/// <summary>A spotlighted member. <see cref="Wished"/> says whether the viewer already wished them this year.</summary>
public record SpotlightProfile(Person Person, string Reason, bool Wished = false)
{
    public bool IsBirthday => Reason == SpotlightReasons.Birthday;
}

/// <summary>Profiles to show in the spotlight carousel; empty on most days, when nothing is shown.</summary>
public record Spotlight(List<SpotlightProfile> Items);

public interface ISpotlightApi
{
    Task<Spotlight> GetSpotlight();
    /// <summary>Sends a one-tap birthday wish. Repeating it the same year changes nothing.</summary>
    Task<Ok> WishBirthday(Guid personId);
}
