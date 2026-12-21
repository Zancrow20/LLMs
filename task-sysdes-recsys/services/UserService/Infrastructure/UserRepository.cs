using System.Text.Json;
using Npgsql;
using PulseFeed.Shared.Observability;
using StackExchange.Redis;

namespace UserService.Infrastructure;

public sealed record UserProfileDto(
    string UserId,
    string DisplayName,
    string Email,
    List<string> PreferredCategories,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed record CreateUserRequest(
    string? UserId,
    string DisplayName,
    string? Email,
    List<string>? PreferredCategories);

public sealed record UpdateUserRequest(
    string? DisplayName,
    string? Email,
    List<string>? PreferredCategories);

public sealed class UserRepository(NpgsqlDataSource db, IConnectionMultiplexer redis)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    public async Task<List<UserProfileDto>> ListAsync(int limit, int offset, CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 200);
        var skip = Math.Max(offset, 0);

        await using var cmd = db.CreateCommand(
            "SELECT user_id, display_name, email, preferred_categories, created_at, updated_at FROM users ORDER BY created_at DESC LIMIT @limit OFFSET @offset");
        cmd.Parameters.AddWithValue("limit", take);
        cmd.Parameters.AddWithValue("offset", skip);

        var list = new List<UserProfileDto>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadUser(reader));
        }
        return list;
    }

    public async Task<UserProfileDto?> GetByIdAsync(string userId, CancellationToken ct)
    {
        var cacheKey = $"user:profile:{userId}";
        try
        {
            if (redis.IsConnected)
            {
                var cached = await redis.GetDatabase().StringGetAsync(cacheKey);
                if (cached.HasValue && JsonSerializer.Deserialize<UserProfileDto>(cached!, JsonOpts) is { } hit)
                {
                    PulseFeedMetrics.CacheOperations.Add(1,
                        new KeyValuePair<string, object?>("service", "user-service"),
                        new KeyValuePair<string, object?>("result", "hit"));
                    return hit;
                }
            }
        }
        catch { /* fall through to PostgreSQL */ }

        PulseFeedMetrics.CacheOperations.Add(1,
            new KeyValuePair<string, object?>("service", "user-service"),
            new KeyValuePair<string, object?>("result", "miss"));

        await using var cmd = db.CreateCommand(
            "SELECT user_id, display_name, email, preferred_categories, created_at, updated_at FROM users WHERE user_id = @id");
        cmd.Parameters.AddWithValue("id", userId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        var dto = ReadUser(reader);
        await CacheAsync(dto);
        return dto;
    }

    public async Task<UserProfileDto> UpsertAsync(CreateUserRequest req, CancellationToken ct)
    {
        var id = string.IsNullOrWhiteSpace(req.UserId) ? $"U{Random.Shared.Next(100000, 999999)}" : req.UserId.Trim();
        var name = string.IsNullOrWhiteSpace(req.DisplayName) ? "User" : req.DisplayName.Trim();
        var email = string.IsNullOrWhiteSpace(req.Email) ? $"{id.ToLowerInvariant()}@pulsefeed.local" : req.Email.Trim();
        var cats = req.PreferredCategories ?? [];

        const string sql = """
            INSERT INTO users (user_id, display_name, email, preferred_categories, created_at, updated_at)
            VALUES (@id, @name, @email, @cats, NOW(), NOW())
            ON CONFLICT (user_id) DO UPDATE SET
                display_name = EXCLUDED.display_name,
                email = EXCLUDED.email,
                preferred_categories = EXCLUDED.preferred_categories,
                updated_at = NOW()
            RETURNING user_id, display_name, email, preferred_categories, created_at, updated_at
            """;

        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("email", email);
        cmd.Parameters.AddWithValue("cats", cats.ToArray());

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var dto = ReadUser(reader);
        await CacheAsync(dto);
        return dto;
    }

    public async Task<UserProfileDto?> UpdateAsync(string userId, UpdateUserRequest req, CancellationToken ct)
    {
        var existing = await GetByIdAsync(userId, ct);
        if (existing is null) return null;

        var name = string.IsNullOrWhiteSpace(req.DisplayName) ? existing.DisplayName : req.DisplayName.Trim();
        var email = string.IsNullOrWhiteSpace(req.Email) ? existing.Email : req.Email.Trim();
        var cats = req.PreferredCategories ?? existing.PreferredCategories;

        const string sql = """
            UPDATE users
            SET display_name = @name, email = @email, preferred_categories = @cats, updated_at = NOW()
            WHERE user_id = @id
            RETURNING user_id, display_name, email, preferred_categories, created_at, updated_at
            """;

        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue("id", userId);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("email", email);
        cmd.Parameters.AddWithValue("cats", cats.ToArray());

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        var dto = ReadUser(reader);
        await CacheAsync(dto);
        return dto;
    }

    private async Task CacheAsync(UserProfileDto dto)
    {
        try
        {
            if (redis.IsConnected)
                await redis.GetDatabase().StringSetAsync($"user:profile:{dto.UserId}", JsonSerializer.Serialize(dto, JsonOpts), CacheTtl);
        }
        catch { /* non-fatal */ }
    }

    private static UserProfileDto ReadUser(NpgsqlDataReader r) => new(
        UserId: r.GetString(0),
        DisplayName: r.GetString(1),
        Email: r.GetString(2),
        PreferredCategories: r.IsDBNull(3) ? [] : r.GetFieldValue<string[]>(3).ToList(),
        CreatedAt: r.GetDateTime(4),
        UpdatedAt: r.GetDateTime(5));
}
