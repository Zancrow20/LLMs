using Microsoft.Extensions.Options;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Endpoints;

namespace GatewayService.Features.SwaggerAggregation;

public sealed class SwaggerProxyEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/swagger/docs/{service}.json", HandleAsync)
            .ExcludeFromDescription();
    }

    private static async Task<IResult> HandleAsync(
        string service,
        IOptions<DownstreamServicesOptions> downstreamOptions,
        IHttpClientFactory httpFactory,
        CancellationToken ct)
    {
        var opts = downstreamOptions.Value;
        var targetUrl = service.ToLowerInvariant() switch
        {
            "articles" => $"{opts.ArticleServiceUrl.TrimEnd('/')}/swagger/v1/swagger.json",
            "interactions" => $"{opts.InteractionServiceUrl.TrimEnd('/')}/swagger/v1/swagger.json",
            "feed" => $"{opts.FeedServiceUrl.TrimEnd('/')}/swagger/v1/swagger.json",
            "users" => $"{opts.UserServiceUrl.TrimEnd('/')}/swagger/v1/swagger.json",
            "recsys" => $"{opts.RecSysServiceUrl.TrimEnd('/')}/openapi.json",
            _ => null
        };

        if (targetUrl is null)
            return Results.NotFound(new { error = "unknown_service", service });

        var client = httpFactory.CreateClient("swagger-proxy");
        using var resp = await client.GetAsync(targetUrl, ct);
        if (!resp.IsSuccessStatusCode)
            return Results.StatusCode((int)resp.StatusCode);

        var json = await resp.Content.ReadAsStringAsync(ct);
        return Results.Content(json, "application/json");
    }
}
