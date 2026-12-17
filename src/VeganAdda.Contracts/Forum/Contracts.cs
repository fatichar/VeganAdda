namespace VeganAdda.Contracts;

public record ForumAuthor(Guid Id, string Name, bool VeganVerified, string Photo, PhotoFocus? PhotoFocus);
public record ForumTopic(Guid Id, string Title, string[] Tags, ForumAuthor Author,
    DateTimeOffset Created, bool VerifiedOnly, bool Closed, int ReplyCount, int Score, int MyVote,
    string Category = ForumCategories.Random, DateTimeOffset? LastActivity = null, bool Unread = false);
public record ForumReply(Guid Id, string Body, ForumAuthor Author, DateTimeOffset Created, string[] Images, int Score, int MyVote);
/// <param name="ResumeAt">The reply to open at: the one linked to, or where the viewer stopped reading.</param>
/// <param name="ResumeIsNew">True when that reply is the first one the viewer has not read.</param>
public record ForumDiscussion(ForumTopic Topic, string Body, Page<ForumReply> Replies, bool CanReply, string[] Images,
    Guid? ResumeAt = null, bool ResumeIsNew = false);
/// <param name="ReplyId">The reply read, or the discussion's own id for its opening post.</param>
public record ForumReadInput(Guid ReplyId);
// Null images or category leave an edited discussion's own unchanged.
public record ForumTopicInput(string Title, string? Body, string Tags, bool VerifiedOnly, bool Closed = false, string[]? Images = null,
    string? Category = null);
/// <summary>Moves a discussion to another category; allowed for its author, administrators and moderators.</summary>
public record ForumMoveInput(string Category);
public record ForumReplyInput(Guid Id, string? Body, string[]? Images = null);
/// <summary>1 votes up, -1 votes down and 0 clears the vote.</summary>
public record ForumVoteInput(Guid? ReplyId, int Value);
public record ForumScore(int Score, int MyVote);

public static class ForumLimits
{
    public const int ImagesPerPost = 4;
    // Leaves room for quoted passages alongside the reply itself.
    public const int ReplyLength = 4000;
    /// <summary>A reply as saved, with room for the links added under its quotes.</summary>
    public const int StoredReplyLength = 6000;
}
public record ForumReportInput(Guid? ReplyId, string Reason, string? Details);

public interface IForumApi
{
    Task<Page<ForumTopic>> ListTopics(string tag, int page, string category = "", string sort = ForumSorts.Latest);
    Task<string[]> SuggestForumTags(string prefix);
    /// <summary>Page 0 opens where the viewer stopped reading; a post opens the page that holds it.</summary>
    Task<ForumDiscussion> GetDiscussion(Guid id, int page, Guid? post = null);
    /// <summary>The same, by the discussion's public key (see <see cref="PublicLinks"/>).</summary>
    Task<ForumDiscussion> GetDiscussion(string key, int page, Guid? post = null);
    Task<Ok> MarkForumRead(Guid id, ForumReadInput input);
    Task<Ok> SaveTopic(Guid id, ForumTopicInput input, bool create);
    Task<Ok> AddReply(Guid id, ForumReplyInput input);
    Task<Ok> MoveForumTopic(Guid id, ForumMoveInput input);
    Task<Ok> RemoveForumPost(Guid id, Guid? replyId);
    Task<Ok> ReportForumPost(Guid id, ForumReportInput input);
    Task<ForumScore> VoteOnForumPost(Guid id, ForumVoteInput input);
}
