using PulseFeed.Shared.Endpoints;
using UserService.Infrastructure;

namespace UserService.Features.ListUsers;

public sealed record ListUsersResponse(int Count, List<UserProfileDto> Items);

public sealed class ListUsersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users", HandleAsync)
            .WithName("ListUsers")
            .WithTags("Users")
            .WithSummary("List registered reader profiles stored in PostgreSQL")
            .Produces<ListUsersResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(int? limit, int? offset, UserRepository repo, CancellationToken ct)
    {
        var items = await repo.ListAsync(limit ?? 50, offset ?? 0, ct);
        return Results.Ok(new ListUsersResponse(items.Count, items));
    }
}
