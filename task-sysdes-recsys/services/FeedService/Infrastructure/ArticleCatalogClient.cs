using System.Net.Http.Json;
using System.Text.Json;
using PulseFeed.Shared.Contracts;

namespace FeedService.Infrastructure;

public sealed class ArticleCatalogClient(HttpClient httpClient, ILogger<ArticleCatalogClient> logger)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<List<FeedItemDto>> HydrateAsync(IReadOnlyList<RecSysItemScore> recItems, CancellationToken ct)
    {
        if (recItems.Count == 0) return [];

        var ids = recItems.Select(r => r.ArticleId).Distinct().ToList();
        var articleMap = new Dictionary<string, ArticleDto>();

        try
        {
            using var resp = await httpClient.PostAsJsonAsync("/api/v1/articles/lookup", ids, JsonOpts, ct);
            if (resp.IsSuccessStatusCode)
            {
                var articles = await resp.Content.ReadFromJsonAsync<List<ArticleDto>>(JsonOpts, ct);
                if (articles is not null)
                {
                    foreach (var a in articles)
                        articleMap[a.ArticleId] = a;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Article hydration failed; returning minimal hydrated feed");
        }

        var result = new List<FeedItemDto>(recItems.Count);
        foreach (var rec in recItems)
        {
            if (articleMap.TryGetValue(rec.ArticleId, out var a))
            {
                result.Add(new FeedItemDto(
                    a.ArticleId, a.Title, a.Abstract, a.Category, a.Subcategory, a.Author, a.PublishedAt,
                    Math.Round(rec.Score, 4), rec.Reason));
            }
            else
            {
                result.Add(new FeedItemDto(
                    rec.ArticleId, $"Article {rec.ArticleId}", "", "unknown", "", "editorial", DateTime.UtcNow,
                    Math.Round(rec.Score, 4), rec.Reason));
            }
        }

        return result;
    }
}
