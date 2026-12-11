using System.Text.RegularExpressions;

namespace VeganAdda.Contracts;

public static class SiteAddress
{
    /// <summary>The address search engines and shared links should use.</summary>
    public const string Origin = "https://veganadda.com";
}

/// <summary>
/// Readable addresses for discussions, such as /forum/crisp-tofu-979dfce9-…. The id at the end is what
/// finds the discussion, so a renamed discussion keeps working at its old address.
/// </summary>
public static partial class ForumLinks
{
    private const int SlugLength = 60;

    public static string Discussion(Guid id, string title)
    {
        var slug = Slug(title);
        return slug.Length == 0 ? $"/forum/{id:D}" : $"/forum/{slug}-{id:D}";
    }

    public static string Slug(string title)
    {
        var slug = NotWordCharacters().Replace((title ?? "").ToLowerInvariant(), "-").Trim('-');
        if (slug.Length <= SlugLength) return slug;
        // Cut at a word boundary so the address doesn't end mid-word.
        var cut = slug.LastIndexOf('-', SlugLength);
        return (cut > 0 ? slug[..cut] : slug[..SlugLength]).Trim('-');
    }

    /// <summary>The discussion an address part names: a bare id, or a slug followed by the id.</summary>
    public static Guid? IdFrom(string? key)
    {
        if (key is null || key.Length < 36) return null;
        if (key.Length > 36 && key[^37] != '-') return null;
        return Guid.TryParseExact(key[^36..], "D", out var id) ? id : null;
    }

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")]
    private static partial Regex NotWordCharacters();
}
