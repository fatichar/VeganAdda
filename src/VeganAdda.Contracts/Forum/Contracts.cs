namespace VeganAdda.Contracts;

public record ForumAuthor(Guid Id, string Name, bool VeganVerified, string Photo, PhotoFocus? PhotoFocus);
public record ForumTopic(Guid Id, string Title, string[] Tags, ForumAuthor Author,
    DateTimeOffset Created, bool VerifiedOnly, bool Closed, int ReplyCount, int Score, int MyVote);
public record ForumReply(Guid Id, string Body, ForumAuthor Author, DateTimeOffset Created, string[] Images, int Score, int MyVote);
/// <param name="ResumeAt">The reply to open at: the one linked to, or where the viewer stopped reading.</param>
/// <param name="ResumeIsNew">True when that reply is the first one the viewer has not read.</param>
public record ForumDiscussion(ForumTopic Topic, string Body, Page<ForumReply> Replies, bool CanReply, string[] Images,
    Guid? ResumeAt = null, bool ResumeIsNew = false);
public record ForumReadInput(Guid ReplyId);
// Null images leave an edited discussion's attachments unchanged.
public record ForumTopicInput(string Title, string? Body, string Tags, bool VerifiedOnly, bool Closed = false, string[]? Images = null);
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
    Task<Page<ForumTopic>> ListTopics(string tag, int page);
    Task<string[]> SuggestForumTags(string prefix);
    /// <summary>Page 0 opens where the viewer stopped reading; a post opens the page that holds it.</summary>
    Task<ForumDiscussion> GetDiscussion(Guid id, int page, Guid? post = null);
    Task<Ok> MarkForumRead(Guid id, ForumReadInput input);
    Task<Ok> SaveTopic(Guid id, ForumTopicInput input, bool create);
    Task<Ok> AddReply(Guid id, ForumReplyInput input);
    Task<Ok> RemoveForumPost(Guid id, Guid? replyId);
    Task<Ok> ReportForumPost(Guid id, ForumReportInput input);
    Task<ForumScore> VoteOnForumPost(Guid id, ForumVoteInput input);
}
