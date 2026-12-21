using System.Diagnostics;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Endpoints;
using PulseFeed.Shared.Observability;

namespace InteractionService.Features.RecordInteraction;

public sealed class RecordInteractionEndpoint : IEndpoint
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/interactions", HandleAsync)
            .WithName("RecordInteraction")
            .WithTags("Interactions")
            .WithSummary("Publish a user interaction (click, read_complete, like, bookmark) to Kafka EDA pipeline")
            .Produces<UserInteractionEvent>(StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> HandleAsync(
        CreateInteractionRequest request,
        IProducer<string, string> producer,
        IOptions<KafkaOptions> kafkaOptions,
        ActivitySource activitySource,
        CancellationToken ct)
    {
        var topic = kafkaOptions.Value.InteractionsTopic;

        var evt = new UserInteractionEvent(
            EventId: Guid.NewGuid().ToString("N"),
            UserId: request.UserId,
            ArticleId: request.ArticleId,
            EventType: string.IsNullOrWhiteSpace(request.EventType) ? "click" : request.EventType.ToLowerInvariant(),
            Category: (request.Category ?? "general").ToLowerInvariant(),
            DwellTimeSec: Math.Max(0, request.DwellTimeSec),
            RecommendationStrategy: string.IsNullOrWhiteSpace(request.RecommendationStrategy)
                ? "organic"
                : request.RecommendationStrategy.ToLowerInvariant(),
            Timestamp: DateTime.UtcNow);

        using var activity = activitySource.StartActivity($"kafka.produce.{topic}", ActivityKind.Producer);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", topic);
        activity?.SetTag("user.id", evt.UserId);
        activity?.SetTag("article.id", evt.ArticleId);

        var sw = Stopwatch.StartNew();
        await producer.ProduceAsync(topic, new Message<string, string>
        {
            Key = evt.UserId,
            Value = JsonSerializer.Serialize(evt, JsonOpts)
        }, ct);
        sw.Stop();

        PulseFeedMetrics.KafkaProduceDuration.Record(sw.Elapsed.TotalSeconds,
            new KeyValuePair<string, object?>("topic", topic));
        PulseFeedMetrics.KafkaMessagesProduced.Add(1,
            new KeyValuePair<string, object?>("topic", topic));

        return Results.Accepted($"/api/v1/users/{evt.UserId}/history", evt);
    }
}
