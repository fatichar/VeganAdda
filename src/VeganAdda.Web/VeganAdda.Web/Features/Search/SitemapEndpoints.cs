using System.Xml.Linq;
using VeganAdda.Contracts;
using VeganAdda.Web.Features.Forum;

namespace VeganAdda.Web.Features.Search;

/// <summary>
/// The sitemap search engines read: the public pages, each Forum category and every discussion
/// a signed-out visitor can open. Each address matches the canonical link its page renders.
/// </summary>
public static class SitemapEndpoints
{
    private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private static readonly string[] FixedPages = ["/", "/events", "/forum", "/help", "/privacy", "/terms"];

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/sitemap.xml", async (HttpContext c, ForumService forum) =>
        {
            var discussions = await forum.PublicDiscussions(c.RequestAborted);
            var urls = FixedPages.Select(path => Url(path))
                .Concat(ForumCategories.All.Select(category => Url($"/forum?category={category.Id}")))
                .Concat(discussions.Select(d => Url(PublicLinks.Discussion(d.Id, d.Title), d.Updated)));
            var xml = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement(Ns + "urlset", urls));
            c.Response.Headers.CacheControl = "public, max-age=3600";
            return Results.Text(xml.Declaration + "\n" + xml.Root, "application/xml; charset=utf-8");
        }).WithName("Search_Sitemap").AllowAnonymous();

    private static XElement Url(string path, DateTimeOffset? updated = null) => new(Ns + "url",
        new XElement(Ns + "loc", SiteAddress.Origin + path),
        updated is { } when ? new XElement(Ns + "lastmod", when.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ")) : null);
}
