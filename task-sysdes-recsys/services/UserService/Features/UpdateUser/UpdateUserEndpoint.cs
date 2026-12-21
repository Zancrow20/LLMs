using PulseFeed.Shared.Endpoints;
using UserService.Infrastructure;

namespace UserService.Features.UpdateUser;

public sealed class UpdateUserEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/v1/users/{userId}", HandleAsync)
            .WithName("UpdateUserProfile")
            .WithTags("Users")
            .WithSummary("Update user display name, email, or preferred categories in PostgreSQL")
            .Produces<UserProfileDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> HandleAsync(
        string userId,
        UpdateUserRequest req,
        UserRepository repo,
        CancellationToken ct)
    {
        var updated = await repo.UpdateAsync(userId, req, ct);
        return updated is null
            ? Results.NotFound(new { error = "user_not_found", userId })
            : Results.Ok(updated);
    }
}
