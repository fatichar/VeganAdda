using System.Text.RegularExpressions;

namespace VeganAdda.Contracts;

/// <summary>
/// Short public addresses. A key is the last 12 hex digits (48 bits) of an id, kept unique per table by
/// a database index, so addresses need no stored slug and old links that end in the full id still work.
/// </summary>
public static partial class PublicLinks
{
    public const int KeyLength = 12;
    private const int SlugLength = 60;

    public static string Key(Guid id) => id.ToString("N")[^KeyLength..];

    /// <summary>Profiles carry no name: names change, and a shared link shouldn't reveal one.</summary>
    public static string Person(Guid id) => $"/people/{Key(id)}";

    public static string Event(Guid id, string title) => WithSlug("/events/", id, title);

    public static string Discussion(Guid id, string title) => WithSlug("/forum/", id, title);

    /// <summary>
    /// The key an address part names: a bare key, or anything ending in a hyphen and a key, which
    /// includes a slug and key, a bare id and a slug followed by an id.
    /// </summary>
    public static string? KeyFrom(string? part)
    {
        if (part is null || part.Length < KeyLength) return null;
        if (part.Length > KeyLength && part[^(KeyLength + 1)] != '-') return null;
        var key = part[^KeyLength..].ToLowerInvariant();
        return Hex().IsMatch(key) ? key : null;
    }

    public static string Slug(string title)
    {
        var slug = NotWordCharacters().Replace((title ?? "").ToLowerInvariant(), "-").Trim('-');
        if (slug.Length <= SlugLength) return slug;
        // Cut at a word boundary so the address doesn't end mid-word.
        var cut = slug.LastIndexOf('-', SlugLength);
        return (cut > 0 ? slug[..cut] : slug[..SlugLength]).Trim('-');
    }

    private static string WithSlug(string prefix, Guid id, string title)
    {
        var slug = Slug(title);
        return slug.Length == 0 ? prefix + Key(id) : $"{prefix}{slug}-{Key(id)}";
    }

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")]
    private static partial Regex NotWordCharacters();

    [GeneratedRegex("^[0-9a-f]{12}$")]
    private static partial Regex Hex();
}
