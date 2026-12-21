using System.Diagnostics;
using Microsoft.Extensions.Options;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Observability;
using StackExchange.Redis;

namespace GatewayService.Middleware;

public sealed class ValkeyRateLimitingMiddleware(
    IConnectionMultiplexer redis,
    IOptions<RateLimitOptions> options,
    ILogger<ValkeyRateLimitingMiddleware> logger) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path.Value ?? "/";
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var cfg = options.Value;
        var routeGroup = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(2) ?? "api";
        var clientId = context.Request.Headers["X-Client-Id"].FirstOrDefault()
                       ?? context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',').FirstOrDefault()?.Trim()
                       ?? context.Connection.RemoteIpAddress?.ToString()
                       ?? "anonymous";

        var limit = context.Request.Headers["X-RateLimit-Tier"].FirstOrDefault() == "strict"
            ? cfg.StrictRequestsPerWindow
            : cfg.RequestsPerWindow;

        var windowBucket = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / cfg.WindowSeconds;
        var redisKey = $"ratelimit:{clientId}:{windowBucket}";

        try
        {
            if (redis.IsConnected)
            {
                var db = redis.GetDatabase();
                var count = await db.StringIncrementAsync(redisKey);
                if (count == 1)
                {
                    await db.KeyExpireAsync(redisKey, TimeSpan.FromSeconds(cfg.WindowSeconds + 2));
                }

                var remaining = Math.Max(0, limit - (int)count);
                context.Response.Headers["X-RateLimit-Limit"] = limit.ToString();
                context.Response.Headers["X-RateLimit-Remaining"] = remaining.ToString();
                context.Response.Headers["X-RateLimit-Window"] = $"{cfg.WindowSeconds}s";

                if (count > limit)
                {
                    PulseFeedMetrics.GatewayRateLimiterRequests.Add(1,
                        new KeyValuePair<string, object?>("decision", "rejected"),
                        new KeyValuePair<string, object?>("route", routeGroup));

                    context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                    context.Response.Headers["Retry-After"] = cfg.WindowSeconds.ToString();
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "rate_limit_exceeded",
                        clientId,
                        limit,
                        windowSeconds = cfg.WindowSeconds,
                        traceId = Activity.Current?.TraceId.ToString()
                    });
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Valkey rate limiter unavailable, failing open for {ClientId}", clientId);
        }

        PulseFeedMetrics.GatewayRateLimiterRequests.Add(1,
            new KeyValuePair<string, object?>("decision", "allowed"),
            new KeyValuePair<string, object?>("route", routeGroup));

        await next(context);
    }
}
