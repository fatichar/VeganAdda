using VeganAdda.Contracts;
using static VeganAdda.Web.Features.Shared.EndpointSupport;

namespace VeganAdda.Web.Features.Forum;

public static class ForumEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var forum = api.MapGroup("/forum").RequireAuthorization();
        forum.MapGet("/", (HttpContext c, ForumService s) => Json(s.ListTopics(Q(c, "tag"), Page(c), Q(c, "category"), Q(c, "sort"), c.RequestAborted))).WithName("Forum_List").AllowAnonymous();
        forum.MapGet("/tags", (HttpContext c, ForumService s) => Json(s.SuggestTags(Q(c, "prefix"), c.RequestAborted))).WithName("Forum_Tags");
        forum.MapGet("/{id:guid}", (Guid id, HttpContext c, ForumService s) => Json(s.GetDiscussion(id, Q(c, "page") == "0" ? 0 : Page(c),
            Guid.TryParse(Q(c, "post"), out var post) ? post : null, c.RequestAborted))).WithName("Forum_Discussion").AllowAnonymous();
        forum.MapGet("/{key:length(12)}", (string key, HttpContext c, ForumService s) => Json(s.GetDiscussion(key, Q(c, "page") == "0" ? 0 : Page(c),
            Guid.TryParse(Q(c, "post"), out var post) ? post : null, c.RequestAborted))).WithName("Forum_DiscussionByKey").AllowAnonymous();
        forum.MapPut("/{id:guid}/read", (Guid id, HttpContext c, ForumService s) => Json(s.MarkRead(id, Body<ForumReadInput>(c), c.RequestAborted))).WithName("Forum_Read");
        forum.MapPost("/{id:guid}", (Guid id, HttpContext c, ForumService s) => Json(s.SaveTopic(id, Body<ForumTopicInput>(c), true, c.RequestAborted))).WithName("Forum_Create");
        forum.MapPut("/{id:guid}", (Guid id, HttpContext c, ForumService s) => Json(s.SaveTopic(id, Body<ForumTopicInput>(c), false, c.RequestAborted))).WithName("Forum_Edit");
        forum.MapPut("/{id:guid}/category", (Guid id, HttpContext c, ForumService s) => Json(s.MoveTopic(id, Body<ForumMoveInput>(c), c.RequestAborted))).WithName("Forum_Move");
        forum.MapPost("/{id:guid}/replies", (Guid id, HttpContext c, ForumService s) => Json(s.AddReply(id, Body<ForumReplyInput>(c), c.RequestAborted))).WithName("Forum_Reply");
        forum.MapPost("/{id:guid}/reports", (Guid id, HttpContext c, ForumService s) => Json(s.ReportPost(id, Body<ForumReportInput>(c), c.RequestAborted))).WithName("Forum_Report");
        forum.MapPut("/{id:guid}/vote", (Guid id, HttpContext c, ForumService s) => Json(s.Vote(id, Body<ForumVoteInput>(c), c.RequestAborted))).WithName("Forum_Vote");
        forum.MapDelete("/{id:guid}", (Guid id, HttpContext c, ForumService s) => Json(s.RemovePost(id, null, c.RequestAborted))).WithName("Forum_RemoveTopic");
        forum.MapDelete("/{id:guid}/replies/{replyId:guid}", (Guid id, Guid replyId, HttpContext c, ForumService s) => Json(s.RemovePost(id, replyId, c.RequestAborted))).WithName("Forum_RemoveReply");
    }
}
