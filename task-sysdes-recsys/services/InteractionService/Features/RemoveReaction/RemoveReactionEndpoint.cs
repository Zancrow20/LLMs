using System.Text.Json;
using Confluent.Kafka;
using InteractionService.Infrastructure;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;

namespace InteractionService.Features.RemoveReaction;

public sealed record RemoveReactionResponse(string UserId, string EventType, string ArticleId, long RemovedCount);

public sealed class RemoveReactionEndpoint : IEndpoint
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> AllowedTypes = ["like", "bookmark"];

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("/api/v1/users/{userId}/reactions/{eventType}/{articleId}", HandleAsync)
            .WithName("RemoveUserReaction")
            .WithTags("Users")
            .WithSummary("Remove a user's like or bookmark reaction from MongoDB and emit undo event to Kafka")
            .Produces<RemoveReactionResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest);
    }

    private static async Task<IResult> HandleAsync(
        string userId,
        string eventType,
        string articleId,
        IMongoDatabase mongo,
        IProducer<string, string> producer,
        IOptions<KafkaOptions> kafkaOptions,
        CancellationToken ct)
    {
        var normalized = eventType.Trim().ToLowerInvariant();
        if (!AllowedTypes.Contains(normalized))
            return Results.BadRequest(new { error = "invalid_reaction_type", allowed = AllowedTypes });

        var col = mongo.GetCollection<InteractionColdDoc>("interactions_cold");
        var filter = Builders<InteractionColdDoc>.Filter.And(
            Builders<InteractionColdDoc>.Filter.Eq(d => d.UserId, userId),
            Builders<InteractionColdDoc>.Filter.Eq(d => d.EventType, normalized),
            Builders<InteractionColdDoc>.Filter.Eq(d => d.ArticleId, articleId));

        var res = await col.DeleteManyAsync(filter, ct);

        // Emit audit event to Kafka EDA stream
        var topic = kafkaOptions.Value.InteractionsTopic;
        var undoEvt = new UserInteractionEvent(
            EventId: Guid.NewGuid().ToString("N"),
            UserId: userId,
            ArticleId: articleId,
            EventType: $"un{normalized}",
            Category: "general",
            DwellTimeSec: 0,
            RecommendationStrategy: "user_action",
            Timestamp: DateTime.UtcNow);

        try
        {
            await producer.ProduceAsync(topic, new Message<string, string>
            {
                Key = userId,
                Value = JsonSerializer.Serialize(undoEvt, JsonOpts)
            }, ct);
            PulseFeedMetrics.KafkaMessagesProduced.Add(1, new KeyValuePair<string, object?>("topic", topic));
        }
        catch { /* non-fatal audit emit */ }

        return Results.Ok(new RemoveReactionResponse(userId, normalized, articleId, res.DeletedCount));
    }
}
