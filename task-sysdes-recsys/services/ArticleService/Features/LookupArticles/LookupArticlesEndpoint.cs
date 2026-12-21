using ArticleService.Infrastructure;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;

namespace ArticleService.Features.LookupArticles;

public sealed class LookupArticlesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/articles/lookup", HandleAsync)
            .WithName("LookupArticlesByIds")
            .WithTags("Articles")
            .WithSummary("Batch hydrate articles by ordered list of IDs (Valkey MGET -> PostgreSQL)")
            .Produces<List<ArticleDto>>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(
        List<string> ids,
        ArticleRepository repository,
        CancellationToken ct)
    {
        var ordered = await repository.LookupByIdsAsync(ids, ct);
        return Results.Ok(ordered);
    }
}
