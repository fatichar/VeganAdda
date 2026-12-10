namespace VeganAdda.Contracts;

public record ForumCategory(string Id, string Name, string Description);

/// <summary>Every discussion belongs to exactly one of these.</summary>
public static class ForumCategories
{
    public const string Philosophy = "philosophy";
    public const string Food = "food";
    public const string Activism = "activism";
    public const string Pets = "pets";
    public const string Events = "events";
    public const string Meet = "meet";
    /// <summary>Where a discussion goes when none is chosen.</summary>
    public const string Random = "random";

    /// <summary>Requests for money attract scams, so this applies to the whole forum.</summary>
    public const string DonationRule = "Don't post payment details or donation links.";

    public static readonly IReadOnlyList<ForumCategory> All =
    [
        new(Philosophy, "Philosophy", "Ethics, beliefs and why we're vegan"),
        new(Food, "Food", "Recipes, eating out and products"),
        new(Activism, "Animal Rights & Activism", "Campaigns, news and speaking up for animals"),
        new(Pets, "Pets, Strays & Rescue", "Pet care, feeding strays, fostering and adoption"),
        new(Events, "Events", "Meetups, potlucks and festivals"),
        new(Meet, "Meet & Chat", "Introduce yourself and make friends"),
        new(Random, "Random", "Anything that doesn't fit elsewhere")
    ];

    public static bool Exists(string? id) => All.Any(category => category.Id == id);

    /// <summary>The category with this id, or null if there is none.</summary>
    public static ForumCategory? Find(string? id) => All.FirstOrDefault(category => category.Id == id);

    public static string Name(string id) => (Find(id) ?? All[^1]).Name;
}

public static class ForumSorts
{
    /// <summary>Most recently started or replied to first.</summary>
    public const string Latest = "latest";
    public const string Top = "top";
    /// <summary>Open discussions that nobody has replied to yet.</summary>
    public const string Unanswered = "unanswered";
}
