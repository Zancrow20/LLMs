using PulseFeed.Shared.Contracts;
using StackExchange.Redis;

namespace FeedService.Infrastructure;

public sealed class ValkeyFallbackProvider(IConnectionMultiplexer redis)
{
    public async Task<List<RecSysItemScore>> GetHeuristicTrendingAsync(int take)
    {
        var list = new List<RecSysItemScore>();
        if (!redis.IsConnected) return list;

        try
        {
            var db = redis.GetDatabase();
            var trending = await db.SortedSetRangeByRankWithScoresAsync("trending:articles", 0, take - 1, Order.Descending);
            foreach (var entry in trending)
            {
                list.Add(new RecSysItemScore(entry.Element.ToString(), Math.Round(entry.Score, 3), "valkey_trending_fallback"));
            }

            if (list.Count == 0)
            {
                var fresh = await db.SortedSetRangeByRankWithScoresAsync("articles:fresh", 0, take - 1, Order.Descending);
                foreach (var entry in fresh)
                {
                    list.Add(new RecSysItemScore(entry.Element.ToString(), 1.0, "valkey_fresh_fallback"));
                }
            }
        }
        catch { /* best-effort fallback */ }

        return list;
    }
}
