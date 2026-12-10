using Microsoft.EntityFrameworkCore;
using VeganAdda.Web.Data;

namespace VeganAdda.Web.Features.Forum;

/// <summary>The uploaded files behind forum attachments.</summary>
internal static class ForumImageFiles
{
    private static string Root(IConfiguration config) => config["Storage:MediaPath"] ?? "uploads";

    public static bool UploadedBy(IConfiguration config, string url, Guid owner) =>
        File.Exists(Path.Combine(Root(config), Path.GetFileName(url) + ".owner-" + owner.ToString("N")));

    /// <summary>Every image in a discussion, including its replies.</summary>
    public static async Task<string[]> InDiscussion(CommunityDb db, Guid id, CancellationToken ct)
    {
        var own = await db.ForumThreads.Where(t => t.Id == id).Select(t => t.Images).ToListAsync(ct);
        var replies = await db.ForumPosts.Where(p => p.ThreadId == id).Select(p => p.Images).ToListAsync(ct);
        return own.Concat(replies).SelectMany(images => images).Distinct().ToArray();
    }

    /// <summary>Deletes files that no post, profile or event uses any more. Call after the change is committed.</summary>
    public static async Task DeleteUnused(CommunityDb db, IConfiguration config, IEnumerable<string> urls, CancellationToken ct)
    {
        foreach (var url in urls)
        {
            if (await db.ForumThreads.AnyAsync(t => t.Images.Contains(url), ct)
                || await db.ForumPosts.AnyAsync(p => p.Images.Contains(url), ct)
                || await db.Profiles.AnyAsync(p => p.Photo == url, ct)
                || await db.Events.AnyAsync(e => e.Cover == url, ct)) continue;
            var root = Root(config);
            if (!Directory.Exists(root)) return;
            var name = Path.GetFileName(url);
            File.Delete(Path.Combine(root, name));
            foreach (var marker in Directory.EnumerateFiles(root, name + ".owner-*")) File.Delete(marker);
        }
    }
}
