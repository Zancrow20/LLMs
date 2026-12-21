using System.Text.Json;
using Npgsql;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Observability;
using StackExchange.Redis;

namespace ArticleService.Infrastructure;

public sealed class ArticleRepository(NpgsqlDataSource db, IConnectionMultiplexer redis)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    public async Task<List<ArticleDto>> ListAsync(string? category, int limit, int offset, CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 200);
        var skip = Math.Max(offset, 0);

        var sql = string.IsNullOrWhiteSpace(category)
            ? "SELECT article_id, title, abstract, category, subcategory, author, tags, published_at FROM articles ORDER BY published_at DESC LIMIT @limit OFFSET @offset"
            : "SELECT article_id, title, abstract, category, subcategory, author, tags, published_at FROM articles WHERE category = @category ORDER BY published_at DESC LIMIT @limit OFFSET @offset";

        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue("limit", take);
        cmd.Parameters.AddWithValue("offset", skip);
        if (!string.IsNullOrWhiteSpace(category))
            cmd.Parameters.AddWithValue("category", category.ToLowerInvariant());

        var list = new List<ArticleDto>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadArticle(reader));
        }

        return list;
    }

    public async Task<ArticleDto?> GetByIdAsync(string id, CancellationToken ct)
    {
        var cacheKey = $"article:{id}";
        try
        {
            if (redis.IsConnected)
            {
                var cached = await redis.GetDatabase().StringGetAsync(cacheKey);
                if (cached.HasValue)
                {
                    PulseFeedMetrics.CacheOperations.Add(1,
                        new KeyValuePair<string, object?>("service", "article-service"),
                        new KeyValuePair<string, object?>("result", "hit"));
                    return JsonSerializer.Deserialize<ArticleDto>(cached!, JsonOpts);
                }
            }
        }
        catch { /* fall through to PostgreSQL */ }

        PulseFeedMetrics.CacheOperations.Add(1,
            new KeyValuePair<string, object?>("service", "article-service"),
            new KeyValuePair<string, object?>("result", "miss"));

        await using var cmd = db.CreateCommand(
            "SELECT article_id, title, abstract, category, subcategory, author, tags, published_at FROM articles WHERE article_id = @id");
        cmd.Parameters.AddWithValue("id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        var dto = ReadArticle(reader);
        await CacheAsync(dto);
        return dto;
    }

    public async Task<List<ArticleDto>> LookupByIdsAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];

        var results = new Dictionary<string, ArticleDto>();
        var missing = new List<string>();

        try
        {
            if (redis.IsConnected)
            {
                var keys = ids.Select(i => (RedisKey)$"article:{i}").ToArray();
                var values = await redis.GetDatabase().StringGetAsync(keys);
                for (var i = 0; i < ids.Count; i++)
                {
                    if (values[i].HasValue && JsonSerializer.Deserialize<ArticleDto>(values[i]!, JsonOpts) is { } dto)
                    {
                        results[ids[i]] = dto;
                        continue;
                    }
                    missing.Add(ids[i]);
                }
            }
            else
            {
                missing.AddRange(ids);
            }
        }
        catch
        {
            missing.Clear();
            missing.AddRange(ids);
        }

        if (missing.Count > 0)
        {
            await using var cmd = db.CreateCommand(
                "SELECT article_id, title, abstract, category, subcategory, author, tags, published_at FROM articles WHERE article_id = ANY(@ids)");
            cmd.Parameters.AddWithValue("ids", missing.ToArray());

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var dto = ReadArticle(reader);
                results[dto.ArticleId] = dto;
                await CacheAsync(dto);
            }
        }

        return ids.Where(results.ContainsKey).Select(id => results[id]).ToList();
    }

    public async Task<ArticleDto> UpsertAsync(CreateArticleRequest req, CancellationToken ct)
    {
        var id = string.IsNullOrWhiteSpace(req.ArticleId)
            ? $"N{Random.Shared.Next(100000, 999999)}"
            : req.ArticleId;
        var cat = (req.Category ?? "general").ToLowerInvariant();
        var subcat = (req.Subcategory ?? cat).ToLowerInvariant();
        var author = string.IsNullOrWhiteSpace(req.Author) ? "editorial" : req.Author;
        var tags = req.Tags ?? [cat, subcat];
        var publishedAt = req.PublishedAt?.ToUniversalTime() ?? DateTime.UtcNow;

        const string sql = """
            INSERT INTO articles (article_id, title, abstract, category, subcategory, author, tags, published_at)
            VALUES (@id, @title, @abstract, @category, @subcategory, @author, @tags, @published_at)
            ON CONFLICT (article_id) DO UPDATE SET
                title = EXCLUDED.title,
                abstract = EXCLUDED.abstract,
                category = EXCLUDED.category,
                subcategory = EXCLUDED.subcategory,
                author = EXCLUDED.author,
                tags = EXCLUDED.tags,
                published_at = EXCLUDED.published_at
            """;

        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("title", req.Title);
        cmd.Parameters.AddWithValue("abstract", req.Abstract ?? "");
        cmd.Parameters.AddWithValue("category", cat);
        cmd.Parameters.AddWithValue("subcategory", subcat);
        cmd.Parameters.AddWithValue("author", author);
        cmd.Parameters.AddWithValue("tags", tags.ToArray());
        cmd.Parameters.AddWithValue("published_at", publishedAt);
        await cmd.ExecuteNonQueryAsync(ct);

        var dto = new ArticleDto(id, req.Title, req.Abstract ?? "", cat, subcat, author, tags, publishedAt);
        await CacheAsync(dto);
        return dto;
    }

    private async Task CacheAsync(ArticleDto dto)
    {
        try
        {
            if (redis.IsConnected)
                await redis.GetDatabase().StringSetAsync($"article:{dto.ArticleId}", JsonSerializer.Serialize(dto, JsonOpts), CacheTtl);
        }
        catch { /* non-fatal cache write error */ }
    }

    private static ArticleDto ReadArticle(NpgsqlDataReader reader) => new(
        ArticleId: reader.GetString(0),
        Title: reader.GetString(1),
        Abstract: reader.GetString(2),
        Category: reader.GetString(3),
        Subcategory: reader.GetString(4),
        Author: reader.GetString(5),
        Tags: reader.IsDBNull(6) ? [] : reader.GetFieldValue<string[]>(6).ToList(),
        PublishedAt: reader.GetDateTime(7));
}
