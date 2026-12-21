using System.Diagnostics;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using PulseFeed.Shared.Configuration;
using PulseFeed.Shared.Contracts;
using PulseFeed.Shared.Observability;

namespace ArticleService.Infrastructure;

public sealed class ArticleEventPublisher(
    IProducer<string, string> producer,
    IOptions<KafkaOptions> kafkaOptions,
    ActivitySource activitySource,
    ILogger<ArticleEventPublisher> logger)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly string _topic = kafkaOptions.Value.ArticlesTopic;

    public async Task PublishAsync(ArticleDto dto, CancellationToken ct)
    {
        using var activity = activitySource.StartActivity($"kafka.produce.{_topic}", ActivityKind.Producer);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", _topic);
        activity?.SetTag("article.id", dto.ArticleId);

        var evt = new ArticlePublishedEvent(
            EventId: Guid.NewGuid().ToString("N"),
            ArticleId: dto.ArticleId,
            Title: dto.Title,
            Abstract: dto.Abstract,
            Category: dto.Category,
            Subcategory: dto.Subcategory,
            Author: dto.Author,
            Tags: dto.Tags,
            PublishedAt: dto.PublishedAt,
            ProducedAt: DateTime.UtcNow);

        var sw = Stopwatch.StartNew();
        try
        {
            await producer.ProduceAsync(_topic, new Message<string, string>
            {
                Key = dto.ArticleId,
                Value = JsonSerializer.Serialize(evt, JsonOpts)
            }, ct);

            sw.Stop();
            PulseFeedMetrics.KafkaProduceDuration.Record(sw.Elapsed.TotalSeconds,
                new KeyValuePair<string, object?>("topic", _topic));
            PulseFeedMetrics.KafkaMessagesProduced.Add(1,
                new KeyValuePair<string, object?>("topic", _topic));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to publish {Topic} for {ArticleId}", _topic, dto.ArticleId);
        }
    }
}
