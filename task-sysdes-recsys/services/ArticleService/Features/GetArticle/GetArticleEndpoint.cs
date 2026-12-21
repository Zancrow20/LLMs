using ArticleService.Infrastructure;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;

namespace ArticleService.Features.GetArticle;

public sealed class GetArticleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/articles/{id}", HandleAsync)
            .WithName("GetArticleById")
            .WithTags("Articles")
            .WithSummary("Get a single news article by ID (Valkey cache-aside -> PostgreSQL)")
            .Produces<ArticleDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> HandleAsync(
        string id,
        ArticleRepository repository,
        CancellationToken ct)
    {
        var dto = await repository.GetByIdAsync(id, ct);
        return dto is null
            ? Results.NotFound(new { error = "article_not_found", articleId = id })
            : Results.Ok(dto);
    }
}
