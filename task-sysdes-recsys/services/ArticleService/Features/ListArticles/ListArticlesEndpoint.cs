using ArticleService.Infrastructure;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;

namespace ArticleService.Features.ListArticles;

public sealed record ListArticlesResponse(int Count, List<ArticleDto> Items);

public sealed class ListArticlesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/articles", HandleAsync)
            .WithName("ListArticles")
            .WithTags("Articles")
            .WithSummary("List news articles with optional category filter and pagination")
            .Produces<ListArticlesResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(
        string? category,
        int? limit,
        int? offset,
        ArticleRepository repository,
        CancellationToken ct)
    {
        var items = await repository.ListAsync(category, limit ?? 20, offset ?? 0, ct);
        return Results.Ok(new ListArticlesResponse(items.Count, items));
    }
}
