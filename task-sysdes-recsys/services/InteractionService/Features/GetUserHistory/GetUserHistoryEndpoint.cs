using InteractionService.Infrastructure;
using MongoDB.Driver;
using PulseFeed.Shared.Endpoints;
using StackExchange.Redis;

namespace InteractionService.Features.GetUserHistory;

public sealed record UserHistoryResponse(string UserId, string Source, int Count, List<string> ArticleIds);

public sealed class GetUserHistoryEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/users/{userId}/history", HandleAsync)
            .WithName("GetUserHistory")
            .WithTags("Users")
            .WithSummary("Get user's article history with optional eventType filter (click, read_complete, like, bookmark)")
            .Produces<UserHistoryResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(
        string userId,
        string? eventType,
        int? limit,
        IConnectionMultiplexer redis,
        IMongoDatabase mongo,
        CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 20, 1, 100);
        var normalizedType = string.IsNullOrWhiteSpace(eventType) ? null : eventType.Trim().ToLowerInvariant();
        var recent = new List<string>();
        var source = "valkey";

        if (normalizedType is null)
        {
            try
            {
                if (redis.IsConnected)
                {
                    var vals = await redis.GetDatabase().ListRangeAsync($"user:{userId}:recent", 0, take - 1);
                    recent = vals.Select(v => v.ToString()).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
                }
            }
            catch { /* fall through to MongoDB cold archive */ }
        }

        if (recent.Count == 0 || normalizedType is not null)
        {
            source = "mongodb_cold";
            var col = mongo.GetCollection<InteractionColdDoc>("interactions_cold");

            if (normalizedType is "like" or "bookmark")
            {
                // Event-sourced active state: latest event per article between (like/unlike) or (bookmark/unbookmark)
                var undoType = $"un{normalizedType}";
                var filter = Builders<InteractionColdDoc>.Filter.And(
                    Builders<InteractionColdDoc>.Filter.Eq(d => d.UserId, userId),
                    Builders<InteractionColdDoc>.Filter.In(d => d.EventType, [normalizedType, undoType]));

                var docs = await col.Find(filter)
                    .SortByDescending(d => d.Timestamp)
                    .Limit(take * 6)
                    .ToListAsync(ct);

                var decided = new HashSet<string>();
                foreach (var doc in docs)
                {
                    if (!decided.Add(doc.ArticleId)) continue;
                    if (doc.EventType == normalizedType)
                    {
                        recent.Add(doc.ArticleId);
                        if (recent.Count >= take) break;
                    }
                }
            }
            else
            {
                var filter = normalizedType is null
                    ? Builders<InteractionColdDoc>.Filter.And(
                        Builders<InteractionColdDoc>.Filter.Eq(d => d.UserId, userId),
                        Builders<InteractionColdDoc>.Filter.Nin(d => d.EventType, ["unlike", "unbookmark"]))
                    : Builders<InteractionColdDoc>.Filter.And(
                        Builders<InteractionColdDoc>.Filter.Eq(d => d.UserId, userId),
                        Builders<InteractionColdDoc>.Filter.Eq(d => d.EventType, normalizedType));

                var docs = await col.Find(filter)
                    .SortByDescending(d => d.Timestamp)
                    .Limit(take * 3)
                    .ToListAsync(ct);
                recent = docs.Select(d => d.ArticleId).Distinct().Take(take).ToList();
            }
        }

        return Results.Ok(new UserHistoryResponse(userId, source, recent.Count, recent));
    }
}
