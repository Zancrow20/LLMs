using ArticleService.Infrastructure;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;

namespace ArticleService.Features.PublishArticle;

public sealed class PublishArticleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/articles", HandleAsync)
            .WithName("PublishArticle")
            .WithTags("Articles")
            .WithSummary("Publish a news article into PostgreSQL, Valkey cache, and Kafka articles.published")
            .Produces<ArticleDto>(StatusCodes.Status201Created);
    }

    private static async Task<IResult> HandleAsync(
        CreateArticleRequest request,
        ArticleRepository repository,
        ArticleEventPublisher publisher,
        CancellationToken ct)
    {
        var dto = await repository.UpsertAsync(request, ct);
        await publisher.PublishAsync(dto, ct);
        return Results.Created($"/api/v1/articles/{dto.ArticleId}", dto);
    }
}
