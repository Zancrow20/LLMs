using System.Net.Http.Json;
using System.Text.Json;
using PulseFeed.Shared.Contracts;

namespace FeedService.Infrastructure;

public sealed class RecSysClient(HttpClient httpClient)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<RecSysRecommendResponse?> RecommendAsync(
        string userId,
        string strategy,
        int limit,
        CancellationToken ct)
    {
        var url = $"/recommend/{Uri.EscapeDataString(userId)}?strategy={Uri.EscapeDataString(strategy)}&limit={limit}";
        using var resp = await httpClient.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<RecSysRecommendResponse>(JsonOpts, ct);
    }

    public async Task<RecSysRecommendResponse?> GetSimilarAsync(
        string articleId,
        string strategy,
        int limit,
        CancellationToken ct)
    {
        var url = $"/similar/{Uri.EscapeDataString(articleId)}?strategy={Uri.EscapeDataString(strategy)}&limit={limit}";
        using var resp = await httpClient.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<RecSysRecommendResponse>(JsonOpts, ct);
    }
}
