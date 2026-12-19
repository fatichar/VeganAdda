using VeganAdda.Contracts;
using static VeganAdda.Web.Features.Shared.EndpointSupport;

namespace VeganAdda.Web.Features.Spotlight;

public static class SpotlightEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/spotlight", (SpotlightService service) => Json(service.GetSpotlight())).WithName("Spotlight_Get").AllowAnonymous();
        api.MapPost("/spotlight/{id:guid}/wish", (Guid id, HttpContext ctx, SpotlightService service) => Json(service.WishBirthday(id, Body<BirthdayWishInput>(ctx))))
            .WithName("Spotlight_Wish").RequireAuthorization();
    }
}
