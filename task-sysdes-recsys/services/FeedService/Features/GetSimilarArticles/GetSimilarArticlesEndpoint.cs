using FeedService.Infrastructure;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;

namespace FeedService.Features.GetSimilarArticles;

public sealed record SimilarArticlesResponse(
    string ArticleId,
    string StrategyUsed,
    bool FallbackUsed,
    List<FeedItemDto> Items);

public sealed class GetSimilarArticlesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/articles/{articleId}/similar", HandleAsync)
            .WithName("GetSimilarArticles")
            .WithTags("Feed")
            .WithSummary("Get similar news articles using content (TF-IDF), collaborative (Item-CF), or category strategy")
            .Produces<SimilarArticlesResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(
        string articleId,
        string? strategy,
        int? limit,
        RecSysClient recSysClient,
        ArticleCatalogClient articleClient,
        ValkeyFallbackProvider fallbackProvider,
        ILogger<GetSimilarArticlesEndpoint> logger,
        CancellationToken ct)
    {
        var strat = string.IsNullOrWhiteSpace(strategy) ? "content" : strategy.ToLowerInvariant();
        var take = Math.Clamp(limit ?? 5, 1, 20);

        var recItems = new List<RecSysItemScore>();
        var fallbackUsed = false;
        var strategyUsed = strat;

        try
        {
            var recPayload = await recSysClient.GetSimilarAsync(articleId, strat, take, ct);
            if (recPayload is not null)
            {
                recItems = recPayload.Items;
                strategyUsed = recPayload.StrategyUsed;
            }
        }
        catch (Exception ex)
        {
            fallbackUsed = true;
            strategyUsed = "heuristic_valkey_trending";
            PulseFeedMetrics.FeedRecSysFallbacks.Add(1, new KeyValuePair<string, object?>("reason", "similar_recsys_failed"));
            logger.LogWarning(ex, "RecSys similar failed for {ArticleId}, falling back to Valkey trending", articleId);
            recItems = await fallbackProvider.GetHeuristicTrendingAsync(take);
        }

        var hydrated = await articleClient.HydrateAsync(recItems, ct);
        return Results.Ok(new SimilarArticlesResponse(articleId, strategyUsed, fallbackUsed, hydrated));
    }
}
