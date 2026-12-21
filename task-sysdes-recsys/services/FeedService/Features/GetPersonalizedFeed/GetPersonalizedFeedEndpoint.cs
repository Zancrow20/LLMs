using System.Text.Json;
using FeedService.Infrastructure;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;
using StackExchange.Redis;

namespace FeedService.Features.GetPersonalizedFeed;

public sealed class GetPersonalizedFeedEndpoint : IEndpoint
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/feed/{userId}", HandleAsync)
            .WithName("GetPersonalizedFeed")
            .WithTags("Feed")
            .WithSummary("Get personalized news feed (Valkey cache -> RecSysService via Istio CB -> Valkey heuristic fallback)")
            .Produces<FeedResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(
        string userId,
        string? strategy,
        int? limit,
        bool? nocache,
        IConnectionMultiplexer redis,
        RecSysClient recSysClient,
        ArticleCatalogClient articleClient,
        ValkeyFallbackProvider fallbackProvider,
        ILogger<GetPersonalizedFeedEndpoint> logger,
        CancellationToken ct)
    {
        var strat = string.IsNullOrWhiteSpace(strategy) ? "hybrid" : strategy.ToLowerInvariant();
        var take = Math.Clamp(limit ?? 10, 1, 50);
        var cacheKey = $"feed:{userId}:{strat}:{take}";

        if (nocache != true && redis.IsConnected)
        {
            try
            {
                var cached = await redis.GetDatabase().StringGetAsync(cacheKey);
                if (cached.HasValue && JsonSerializer.Deserialize<FeedResponse>(cached!, JsonOpts) is { } hit)
                {
                    PulseFeedMetrics.CacheOperations.Add(1,
                        new KeyValuePair<string, object?>("service", "feed-service"),
                        new KeyValuePair<string, object?>("result", "hit"));
                    PulseFeedMetrics.FeedRequests.Add(1,
                        new KeyValuePair<string, object?>("strategy", hit.StrategyUsed),
                        new KeyValuePair<string, object?>("cache_hit", "true"),
                        new KeyValuePair<string, object?>("fallback", "false"));
                    return Results.Ok(hit with { CacheHit = true });
                }
            }
            catch { /* fall through on cache error */ }
        }

        PulseFeedMetrics.CacheOperations.Add(1,
            new KeyValuePair<string, object?>("service", "feed-service"),
            new KeyValuePair<string, object?>("result", "miss"));

        var recItems = new List<RecSysItemScore>();
        var strategyUsed = strat;
        var fallbackUsed = false;
        string? fallbackReason = null;

        try
        {
            var recPayload = await recSysClient.RecommendAsync(userId, strat, take, ct);
            if (recPayload is not null && recPayload.Items.Count > 0)
            {
                recItems = recPayload.Items;
                strategyUsed = recPayload.StrategyUsed;
            }
            else
            {
                fallbackUsed = true;
                fallbackReason = "empty_recsys_response";
            }
        }
        catch (Exception ex)
        {
            fallbackUsed = true;
            fallbackReason = ex is TaskCanceledException ? "recsys_timeout" : "recsys_unavailable_or_circuit_open";
            logger.LogWarning(ex, "RecSys call failed for {UserId}, activating Valkey heuristic fallback ({Reason})", userId, fallbackReason);
        }

        if (fallbackUsed)
        {
            PulseFeedMetrics.FeedRecSysFallbacks.Add(1, new KeyValuePair<string, object?>("reason", fallbackReason));
            strategyUsed = "heuristic_valkey_trending";
            recItems = await fallbackProvider.GetHeuristicTrendingAsync(take);
        }

        var feedItems = await articleClient.HydrateAsync(recItems, ct);
        var response = new FeedResponse(
            UserId: userId,
            StrategyRequested: strat,
            StrategyUsed: strategyUsed,
            CacheHit: false,
            FallbackUsed: fallbackUsed,
            FallbackReason: fallbackReason,
            Items: feedItems);

        PulseFeedMetrics.FeedRequests.Add(1,
            new KeyValuePair<string, object?>("strategy", strategyUsed),
            new KeyValuePair<string, object?>("cache_hit", "false"),
            new KeyValuePair<string, object?>("fallback", fallbackUsed ? "true" : "false"));

        if (!fallbackUsed && redis.IsConnected && feedItems.Count > 0)
        {
            try
            {
                await redis.GetDatabase().StringSetAsync(cacheKey, JsonSerializer.Serialize(response, JsonOpts), TimeSpan.FromSeconds(20));
            }
            catch { /* non-fatal */ }
        }

        return Results.Ok(response);
    }
}
