namespace VeganAdda.Web.Data;

public sealed class ForumThread
{
    public Guid Id { get; set; }
    public Guid AuthorId { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Category { get; set; } = VeganAdda.Contracts.ForumCategories.Random;
    public string[] Tags { get; set; } = [];
    public string[] Images { get; set; } = [];
    public bool VerifiedOnly { get; set; }
    public bool Closed { get; set; }
    public DateTimeOffset Created { get; set; }
}

public sealed class ForumPost
{
    public Guid Id { get; set; }
    public Guid ThreadId { get; set; }
    public Guid AuthorId { get; set; }
    public string Body { get; set; } = "";
    public string[] Images { get; set; } = [];
    public DateTimeOffset Created { get; set; }
}

/// <summary>One member's up or down vote on a discussion or a reply.</summary>
public sealed class ForumVote
{
    /// <summary>The reply voted on, or the discussion when there is no reply.</summary>
    public Guid TargetId { get; set; }
    public Guid UserId { get; set; }
    public Guid ThreadId { get; set; }
    public Guid? PostId { get; set; }
    public int Value { get; set; }
}

/// <summary>How far a member has read in a discussion.</summary>
public sealed class ForumRead
{
    public Guid UserId { get; set; }
    public Guid ThreadId { get; set; }
    public Guid PostId { get; set; }
    /// <summary>Kept with the reply's id so the position survives that reply being deleted.</summary>
    public DateTimeOffset PostCreated { get; set; }
}
