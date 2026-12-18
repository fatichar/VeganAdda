using static VeganAdda.Web.Features.Shared.EndpointSupport;

namespace VeganAdda.Web.Features.Spotlight;

public static class SpotlightEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/spotlight", (SpotlightService service) => Json(service.GetSpotlight())).WithName("Spotlight_Get").AllowAnonymous();
        api.MapPost("/spotlight/{id:guid}/wish", (Guid id, SpotlightService service) => Json(service.WishBirthday(id)))
            .WithName("Spotlight_Wish").RequireAuthorization();
    }
}
