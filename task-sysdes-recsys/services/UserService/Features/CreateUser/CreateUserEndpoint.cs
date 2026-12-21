using PulseFeed.Shared.Endpoints;
using UserService.Infrastructure;

namespace UserService.Features.CreateUser;

public sealed record BatchCreateUsersRequest(List<CreateUserRequest> Users);
public sealed record BatchCreateUsersResponse(int Imported);

public sealed class CreateUserEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/users", HandleCreateAsync)
            .WithName("CreateUser")
            .WithTags("Users")
            .WithSummary("Create or upsert a reader profile in PostgreSQL")
            .Produces<UserProfileDto>(StatusCodes.Status201Created);

        app.MapPost("/api/v1/users/batch", HandleBatchAsync)
            .WithName("BatchCreateUsers")
            .WithTags("Users")
            .WithSummary("Bulk upsert reader profiles into PostgreSQL")
            .Produces<BatchCreateUsersResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleCreateAsync(CreateUserRequest req, UserRepository repo, CancellationToken ct)
    {
        var dto = await repo.UpsertAsync(req, ct);
        return Results.Created($"/api/v1/users/{dto.UserId}", dto);
    }

    private static async Task<IResult> HandleBatchAsync(BatchCreateUsersRequest req, UserRepository repo, CancellationToken ct)
    {
        foreach (var item in req.Users)
        {
            await repo.UpsertAsync(item, ct);
        }
        return Results.Ok(new BatchCreateUsersResponse(req.Users.Count));
    }
}
