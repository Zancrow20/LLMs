using PulseFeed.Shared.Endpoints;
using UserService.Infrastructure;

namespace UserService.Features.GetUser;

public sealed class GetUserEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users/{userId}", HandleAsync)
            .WithName("GetUserProfile")
            .WithTags("Users")
            .WithSummary("Get user profile by ID (Valkey cache-aside -> PostgreSQL)")
            .Produces<UserProfileDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> HandleAsync(string userId, UserRepository repo, CancellationToken ct)
    {
        var user = await repo.GetByIdAsync(userId, ct);
        return user is null
            ? Results.NotFound(new { error = "user_not_found", userId })
            : Results.Ok(user);
    }
}
