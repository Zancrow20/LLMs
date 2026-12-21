using ArticleService.Infrastructure;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;

namespace ArticleService.Features.BatchImportArticles;

public sealed record BatchImportResponse(int Imported);

public sealed class BatchImportArticlesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/articles/batch", HandleAsync)
            .WithName("BatchImportArticles")
            .WithTags("Articles")
            .WithSummary("Bulk upsert articles into PostgreSQL/Valkey and emit Kafka events")
            .Produces<BatchImportResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(
        BatchCreateArticlesRequest request,
        ArticleRepository repository,
        ArticleEventPublisher publisher,
        CancellationToken ct)
    {
        var created = new List<ArticleDto>(request.Articles.Count);
        foreach (var item in request.Articles)
        {
            created.Add(await repository.UpsertAsync(item, ct));
        }

        foreach (var dto in created.Take(50))
        {
            await publisher.PublishAsync(dto, ct);
        }

        return Results.Ok(new BatchImportResponse(created.Count));
    }
}
