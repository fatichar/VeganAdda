using VeganAdda.Contracts;
using static VeganAdda.Web.Features.Shared.EndpointSupport;

namespace VeganAdda.Web.Features.Notifications;

public static class NotificationsEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/notifications", (HttpContext ctx, NotificationsService service) =>
            Json(service.GetNotifications(Page(ctx), Q(ctx, "filter")))).WithName("Notifications_Get_0").RequireAuthorization();
        api.MapGet("/unread", (NotificationsService service) =>
            Json(service.Unread())).WithName("Notifications_Get_1").RequireAuthorization();
        api.MapPost("/notifications/read", (HttpContext ctx, NotificationsService service) =>
            Json(service.MarkRead(NotificationsService.ReadSelection(RawBody(ctx))))).WithName("Notifications_Post_2").RequireAuthorization();
        api.MapPost("/notifications/{id}/read", (string id, NotificationsService service) =>
            Json(service.MarkOneRead(Guid.Parse(id)))).WithName("Notifications_Post_3").RequireAuthorization();
        api.MapDelete("/notifications", (HttpContext ctx, NotificationsService service) =>
            Json(service.DeleteRead(Body<NotificationSelection>(ctx)))).WithName("Notifications_Delete_4").RequireAuthorization();
        api.MapPost("/notifications/undo/{id:guid}", (Guid id, NotificationsService service) =>
            Json(service.Restore(id))).WithName("Notifications_UndoDelete").RequireAuthorization();
    }
}
