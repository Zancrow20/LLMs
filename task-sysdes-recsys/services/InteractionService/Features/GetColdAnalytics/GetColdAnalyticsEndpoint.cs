using InteractionService.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using PulseFeed.Shared.Endpoints;

namespace InteractionService.Features.GetColdAnalytics;

public sealed record EventTypeCount(string EventType, int Count);
public sealed record CategoryCount(string Category, int Count);

public sealed record ColdAnalyticsResponse(
    string Storage,
    long TotalInteractions,
    long TotalArchivedArticles,
    List<EventTypeCount> ByEventType,
    List<CategoryCount> TopCategories);

public sealed class GetColdAnalyticsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/analytics/cold-stats", HandleAsync)
            .WithName("GetColdAnalytics")
            .WithTags("Analytics")
            .WithSummary("Aggregate interaction and article archive statistics from MongoDB cold storage")
            .Produces<ColdAnalyticsResponse>(StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleAsync(IMongoDatabase mongo, CancellationToken ct)
    {
        var interactions = mongo.GetCollection<InteractionColdDoc>("interactions_cold");
        var articles = mongo.GetCollection<BsonDocument>("articles_cold");

        var totalInteractions = await interactions.CountDocumentsAsync(FilterDefinition<InteractionColdDoc>.Empty, cancellationToken: ct);
        var totalArchivedArticles = await articles.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: ct);

        var byEventType = await interactions.Aggregate()
            .Group(x => x.EventType, g => new EventTypeCount(g.Key, g.Count()))
            .ToListAsync(ct);

        var byCategory = await interactions.Aggregate()
            .Group(x => x.Category, g => new CategoryCount(g.Key, g.Count()))
            .SortByDescending(x => x.Count)
            .Limit(15)
            .ToListAsync(ct);

        return Results.Ok(new ColdAnalyticsResponse(
            Storage: "mongodb_cold",
            TotalInteractions: totalInteractions,
            TotalArchivedArticles: totalArchivedArticles,
            ByEventType: byEventType,
            TopCategories: byCategory));
    }
}
